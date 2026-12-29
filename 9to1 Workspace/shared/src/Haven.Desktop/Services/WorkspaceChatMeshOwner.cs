#if !ANDROID
using System.Security.Cryptography;
using System.Text;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;

namespace Haven.Desktop.Services;

/// <summary>One explicitly reviewed snapshot of the active branch of a saved general Chat.
/// The receiving device gets an independent copy. Never replay a tool, import a system role,
/// or carry draft, attachment, model, memory, approval or hidden transcript metadata.</summary>
internal sealed class WorkspaceChatMeshOwner(WorkspaceMeshAccess authority, IConversationRepository conversations,
    IConversationProductionRepository production, ConversationRepository writer, SpaceRegistry spaces)
    : WorkspaceMeshOwner(authority, MeshSyncScope.Chat, "spaces.chat-text.v1")
{
    private sealed record Line(MessageRole Role, string Text);
    private sealed record ChatCopy(string Title, Line[] Lines);
    private const int MaxLines = 256;

    private static bool LocalChat(Conversation? chat) => chat is
        { IsTemporary: false, IsArchived: false, Mode: HavenMode.Chat, Kind: ConversationKind.Chat,
          ContainerId: null, LessonId: null, ParentConversationId: null } &&
        chat.SpaceId == SpaceRegistry.ChatSpaceId;

    private static bool CanShare(ChatCopy copy) =>
        copy.Title is { Length: > 0 and <= 256 } && !copy.Title.Any(char.IsControl) &&
        copy.Lines is { Length: > 0 and <= MaxLines } &&
        copy.Lines.All(line => line is { Role: MessageRole.User or MessageRole.Assistant,
            Text.Length: > 0 } && !string.IsNullOrWhiteSpace(line.Text)) &&
        copy.Lines[0].Role == MessageRole.User && copy.Lines[^1].Role == MessageRole.Assistant;

    private async Task<bool> HasChatAsync(CancellationToken token) =>
        await spaces.ReadExistingAsync(SpaceRegistry.ChatSpaceId, token).ConfigureAwait(false)
            is { IsBuiltIn: true, IsArchived: false };

    public override async ValueTask<bool> IsAllowedAsync(Guid peerDeviceId, Guid resourceId, bool outbound,
        CancellationToken cancellationToken)
    {
        if (peerDeviceId == Guid.Empty || resourceId == Guid.Empty) return false;
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await HasChatAsync(cancellationToken).ConfigureAwait(false)) return false;
        var current = await conversations.GetAsync(resourceId, cancellationToken).ConfigureAwait(false);
        await Access.CheckActorAsync(session, cancellationToken).ConfigureAwait(false);
        return outbound ? LocalChat(current) : current == null;
    }

    public override async Task<IReadOnlyList<MeshSyncChoice>> ListChoicesAsync(Guid peerDeviceId, CancellationToken cancellationToken)
    {
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (peerDeviceId == Guid.Empty || !await HasChatAsync(cancellationToken).ConfigureAwait(false)) return [];
        var choices = new List<MeshSyncChoice>();
        var chats = await conversations.GetBySpaceAsync(SpaceRegistry.ChatSpaceId, 12, cancellationToken).ConfigureAwait(false);
        foreach (var chat in chats.Where(LocalChat))
        {
            var capture = await CaptureChatAsync(chat, cancellationToken).ConfigureAwait(false);
            if (capture != null) choices.Add(new(chat.Id, $"{chat.Title} · {chat.Id.ToString("N")[^6..]}",
                capture.Revision, capture.ContentHash));
        }
        await Access.CheckActorAsync(session, cancellationToken).ConfigureAwait(false);
        return choices;
    }

    public override async Task<MeshSyncMutation?> CaptureAsync(Guid resourceId, CancellationToken cancellationToken)
    {
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await HasChatAsync(cancellationToken).ConfigureAwait(false)) return null;
        var row = await conversations.GetAsync(resourceId, cancellationToken).ConfigureAwait(false);
        var capture = row != null && LocalChat(row)
            ? await CaptureChatAsync(row, cancellationToken).ConfigureAwait(false) : null;
        await Access.CheckActorAsync(session, cancellationToken).ConfigureAwait(false);
        return capture;
    }

    private async Task<MeshSyncMutation?> CaptureChatAsync(Conversation row, CancellationToken token)
    {
        if (conversations is not IConversationPresentationSnapshotRepository source ||
            await production.GetCurrentBranchAsync(row.Id, token).ConfigureAwait(false) is not { } branch) return null;
        var snapshot = await source.ReadCurrentPresentationSnapshotAsync(row, branch, token).ConfigureAwait(false);
        if (!snapshot.CanonicalBranchSequence || snapshot.Conversation != row || snapshot.CurrentBranch != branch ||
            snapshot.Messages.Count > MaxLines || snapshot.Messages.Any(m => m.ConversationId != row.Id)) return null;
        var copy = new ChatCopy(row.Title, snapshot.Messages
            .Where(m => m.Role is MessageRole.User or MessageRole.Assistant)
            .Select(m => new Line(m.Role, m.Content)).ToArray());
        if (!CanShare(copy) || copy.Lines.Sum(m => (long)m.Text.Length) > MeshCoordinator.MaximumSyncPayloadBytes) return null;
        try { return Describe(row.Id, Math.Max(1, row.UpdatedAt.UtcTicks), copy); }
        catch (InvalidDataException) { return null; } // Never truncate a chat to fit a frame.
    }

    public override async Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken)
    {
        var copy = Read<ChatCopy>(mutation);
        if (!CanShare(copy)) return false;
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await HasChatAsync(cancellationToken).ConfigureAwait(false)) return false;
        // The sender cannot choose the ID of a local conversation. A repeated delivery of
        // exactly the same version can never replace or append to a previously received copy.
        var identity = $"mesh.chat.v1/{session.Actor.ProfileId}/{mutation.OriginDeviceId:N}/{mutation.ResourceId:N}/{mutation.ContentHash.ToUpperInvariant()}";
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
        var title = $"Mesh · {mutation.OriginDeviceId.ToString("N")[^6..]} · {copy.Title}";
        return await writer.TryCreateMeshTextCopyAsync(id, title,
            copy.Lines.Select(line => (line.Role, line.Text)).ToArray(),
            token => Access.CheckActorAsync(session, token), cancellationToken).ConfigureAwait(false);
    }
}
#endif
