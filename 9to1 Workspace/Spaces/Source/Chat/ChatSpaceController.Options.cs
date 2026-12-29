using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

/// <summary>Only the selected branch and its restrictive preferences. No copy
/// of the transcript, draft, attachment payloads or operational grants.</summary>
public sealed record ChatBranchOptions(Conversation Conversation, ConversationBranch Branch,
    ConversationComposerOptions Saved);

/// <summary>Both Chat surfaces use the original repository and live Home owner.
/// A request for All actions only affects the current in-memory selection.</summary>
public sealed class ChatBranchOptionsOwner(IConversationRepository conversations,
    AuthenticatedResourceActor actor, Func<CancellationToken, Task<AuthenticatedResourceActor>> observe)
{
    public ChatBranchOptions? Read(ConversationPresentationSnapshot? snapshot)
    {
        if (snapshot is not { CanonicalBranchSequence: true,
            Conversation: { Mode: HavenMode.Chat, Kind: ConversationKind.Chat, IsTemporary: false } }) return null;
        var saved = snapshot.ComposerOptions ?? throw new InvalidDataException("Chat options are unavailable.");
        saved.DemandOwner(actor, snapshot.Conversation.Id, snapshot.CurrentBranch.Id);
        return new(snapshot.Conversation, snapshot.CurrentBranch, saved);
    }

    private async Task<AuthenticatedResourceActor> DemandActorAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (await observe(token).ConfigureAwait(false) != actor)
            throw new UnauthorizedAccessException("The current profile changed. Reopen this chat.");
        return actor;
    }

    public async Task DemandCurrentAsync(ChatBranchOptions original, CancellationToken token)
    {
        await DemandActorAsync(token).ConfigureAwait(false);
        original.Saved.DemandOwner(actor, original.Conversation.Id, original.Branch.Id);
        if (conversations is not IConversationPresentationSnapshotRepository reader)
            throw new InvalidOperationException("The saved chat is unavailable.");
        var current = await reader.ReadCurrentPresentationSnapshotAsync(
            original.Conversation, original.Branch, token).ConfigureAwait(false);
        if (current.ComposerOptions != original.Saved) throw new ConversationComposerOptionsConflictException();
        await DemandActorAsync(token).ConfigureAwait(false);
    }

    public async Task<ChatBranchOptions> SaveAsync(ChatBranchOptions original, ChatActionMode requested,
        GenerativeUiResponseMode presentation, CancellationToken token)
    {
        if (!Enum.IsDefined(requested) || !Enum.IsDefined(presentation) ||
            conversations is not IConversationComposerOptionsRepository writer)
            throw new InvalidOperationException("This chat cannot save those options.");
        var saved = original.Saved;
        var durable = requested == ChatActionMode.AllowAllActions ? saved.ActionMode : requested;
        if (saved.ActionMode == durable && saved.ResponseMode == presentation)
        {
            // A session-only expansion still needs a fresh original observation.
            await DemandCurrentAsync(original, token).ConfigureAwait(false);
            return original;
        }
        var updated = await writer.CompareExchangeComposerOptionsAsync(
            new(original.Conversation, original.Branch, actor, saved, durable, presentation),
            DemandActorAsync, token).ConfigureAwait(false);
        await DemandActorAsync(token).ConfigureAwait(false);
        updated.DemandOwner(actor, original.Conversation.Id, original.Branch.Id);
        return original with { Saved = updated };
    }
}

public sealed partial class ChatSpaceController
{
    private ChatBranchOptionsOwner? _optionsOwner;

    public void BindOriginalOptions(ChatBranchOptionsOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_gate)
        {
            if (_optionsOwner is not null || _navigationVersion != 0)
                throw new InvalidOperationException("The Team chat already has an options owner.");
            _optionsOwner = owner;
        }
    }

    private ChatSpaceThreadSettings ResolveThreadSettings(ChatSpaceConversationData? data, bool locked, bool bindNewComposer)
    {
        var target = _optionsOwner?.Read(data?.PresentationSnapshot);
        var settings = CurrentSettings;
        if (target is null)
        {
            if (!_state.IsLoading && !locked && _state.Conversation?.Id == data?.Conversation.Id &&
                settings.Original is null) return settings;
            return DefaultOptions;
        }
        var saved = target.Saved;
        if (!_state.IsLoading && !locked && settings.Original is { } prior &&
            prior.Branch == target.Branch && prior.Saved == saved) return settings;
        // Creating the very first saved chat from an unbound draft must not
        // loosen Just chat. Do not transfer All actions or write implicitly.
        if (bindNewComposer && saved.Revision == 0 && settings.Original is null)
            return new(settings.ActionMode == ChatActionMode.JustChat ? ChatActionMode.JustChat : saved.ActionMode,
                settings.ResponseMode) { Original = target };
        return new(saved.ActionMode, saved.ResponseMode) { Original = target };
    }

    private Task CheckTurnOptionsAsync(ChatBranchOptions? observed, CancellationToken token) =>
        observed is null ? Task.CompletedTask :
        (_optionsOwner ?? throw new ConversationComposerOptionsConflictException()).DemandCurrentAsync(observed, token);

    public async Task SaveThreadOptionsAsync(ChatBranchOptions expected, ChatActionMode requested,
        GenerativeUiResponseMode response, CancellationToken token)
    {
        var view = CurrentView();
        if (_optionsOwner is not { } owner || view.ConversationId != expected.Conversation.Id ||
            view.BranchId != expected.Branch.Id || !TryBeginMutation(view))
            throw new ConversationComposerOptionsConflictException();
        try
        {
            lock (_gate)
                if (!ReferenceEquals(CurrentSettings.Original, expected))
                    throw new ConversationComposerOptionsConflictException();
            var updated = await owner.SaveAsync(expected, requested, response, token).ConfigureAwait(false);
            Change(state =>
            {
                if (!ReferenceEquals(CurrentSettings.Original, expected) || state.IsSafetyLocked)
                    throw new ConversationComposerOptionsConflictException();
                return state with { ThreadSettings = new(requested, updated.Saved.ResponseMode) { Original = updated } };
            }, view);
        }
        finally { EndMutation(view); }
    }
}
