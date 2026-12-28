using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private async Task ShowMessageSourcesOriginalBodyAsync(ChatMessage message)
    {
        if (message.ConversationId != _conversation.Id) return;
        if (_conversationProduction is null)
        {
            SetProjectionStatus("Source records are unavailable for this conversation. The message and draft are retained.");
            return;
        }
        var original = RequireChatOriginal();
        var reference = SourceInputFor(message);
        ConversationBranch? branch;
        IReadOnlyList<MessageAttachment> attachments;
        if (UsesSharedPersistedChatSnapshot(_conversation))
        {
            var snapshot = await original.AwaitAsync(ReadOriginalPersistedChatSnapshotAsync(_conversation, waitForDraftWrites: false));
            // An old selected message or previous branch's supplying input does not
            // authorize reading an unrelated attachment, even if the id is reused.
            if (!snapshot.Messages.Any(item => item.Id == reference.Id && item.Role == reference.Role &&
                item.Content == reference.Content && item.ConversationId == reference.ConversationId))
                return;
            branch = snapshot.CurrentBranch;
            attachments = snapshot.VisibleAttachments().Where(item => item.MessageId == reference.Id).ToArray();
            await original.AwaitAsync(DemandOriginalPersistedSnapshotCurrentAsync(snapshot, _conversation, requireDraftRevision: false));
        }
        else
        {
            // Compatibility for still-owned non-Chat and injected legacy sources.
            branch = await original.AwaitAsync(_conversationProduction.GetCurrentBranchAsync(message.ConversationId, original.Token));
            attachments = await original.AwaitAsync(_conversationProduction.GetAttachmentsAsync(message.ConversationId, reference.Id, original.Token));
            var currentBranch = await original.AwaitAsync(_conversationProduction.GetCurrentBranchAsync(message.ConversationId, original.Token));
            if (branch?.Id != currentBranch?.Id) return;
        }
        if (attachments.Any(item => item.ConversationId != message.ConversationId || item.MessageId != reference.Id))
            throw new InvalidOperationException("The selected message's source identities could not be confirmed.");
        var description = new StringBuilder(message.Role == MessageRole.Assistant
            ? "Files supplied with the user message for this response. These records describe supplied context; they do not establish that the response cited each file."
            : "Files attached to this message.");
        if (attachments.Count == 0) description.Append("\n\nNo attached file references are recorded for this message.");
        foreach (var attachment in attachments)
        {
            description.Append("\n\n").Append(attachment.OriginalName)
                .Append("\n").Append(attachment.Kind).Append(" · ").Append(attachment.ProcessingState)
                .Append(" · ").Append(attachment.AnalysisMethod)
                .Append("\nSource SHA-256: ").Append(attachment.Sha256);
        }
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() => original.RunAcceptedPublicationCallback(() =>
        {
            // Content editing or a branch replacement can keep the conversation id. The
            // selected row, supplying input and branch must still be the inspected records.
            if (_messages.FirstOrDefault(item => item.Id == message.Id) != message || SourceInputFor(message) != reference) return;
            lock (_originalDraftGate)
                if (_originalDraftBranches.TryGetValue(message.ConversationId, out var shownBranch) && shownBranch != branch?.Id) return;
            _scene.ShowChoicePrompt("Message sources", description.ToString(), []);
        })).GetTask());
    }

    // A branch destination must not cross a Space, group, subject or lesson boundary.
    // The picker and its delayed confirmation both use the same predicate.
    internal static bool IsEligibleBranchDestination(Conversation source, Conversation target) =>
        !source.IsTemporary && !target.IsTemporary && !target.IsArchived &&
        source.Id != target.Id && source.Mode == target.Mode && source.Kind == target.Kind &&
        source.SpaceId == target.SpaceId && source.ContainerId == target.ContainerId &&
        source.LessonId == target.LessonId;

    internal static bool CanFillBranchDestinationDraft(string? text, int pendingAttachments, bool otherPendingWork) =>
        string.IsNullOrEmpty(text) && pendingAttachments == 0 && !otherPendingWork;

    internal static bool HasNoSavedBranchDraftAttachments(string? attachmentIdsJson)
    {
        if (string.IsNullOrWhiteSpace(attachmentIdsJson)) return true;
        try { return JsonSerializer.Deserialize<Guid[]>(attachmentIdsJson) is { Length: 0 }; }
        catch (JsonException) { return false; }
    }

    private ChatMessage SourceInputFor(ChatMessage message)
    {
        if (message.Role != MessageRole.Assistant) return message;
        var index = _messages.FindIndex(item => item.Id == message.Id);
        return _messages.Take(Math.Max(0, index)).LastOrDefault(item => item.Role == MessageRole.User) ?? message;
    }
}
