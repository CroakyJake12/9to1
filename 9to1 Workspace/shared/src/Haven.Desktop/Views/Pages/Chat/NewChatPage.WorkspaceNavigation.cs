using Haven.Application;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    // Presentation eligibility only: a retained workspace must still have its original
    // live page owner. This neither reopens a sealed lifetime nor grants store access.
    internal bool CanRestoreWorkspace => !_disposed && !_originalWork.IsRetiring;

    // Preserve the exact current draft through its existing original write chain;
    // navigating to another shared workspace neither clears it nor retires Chat.
    internal async Task PrepareWorkspaceNavigationAsync()
    {
        var refusal = await RunChatOriginalAsync<ConversationDraftConflictException?>(async () =>
        {
            var outgoing = CaptureOriginalDraftTransition();
            try { await FlushOriginalConversationDraftAsync(outgoing); return null; }
            catch (ConversationDraftConflictException conflict) { return conflict; }
        });
        // Expected draft conflict is a reversible navigation refusal, not a
        // permanently faulted original lifetime or a successful transition.
        if (refusal is not null) throw refusal;
    }

    internal bool HasSharedDraftCloseOwner => CanRestoreWorkspace && UsesExactOriginalDraftWrite(OriginalDraftInputOwner);
    internal sealed record SharedDraftCloseReceipt(Guid ConversationId, long PresentationGeneration, long ComposerRevision, long WriteVersion);

    internal async Task<SharedDraftCloseReceipt?> PrepareSharedDraftCloseAsync()
    {
        SharedDraftCloseReceipt? receipt = null;
        var refusal = await RunChatOriginalAsync<ConversationDraftConflictException?>(async () =>
        {
            if (!HasSharedDraftCloseOwner) throw new InvalidOperationException("The original draft owner changed before close.");
            var outgoing = CaptureOriginalDraftTransition();
            var generation = _originalPresentationGeneration;
            try { await FlushOriginalConversationDraftAsync(outgoing); }
            catch (ConversationDraftConflictException conflict) { return conflict; }
            if (Volatile.Read(ref _originalComposerRevision) != outgoing.Revision ||
                OriginalDraftInputOwner.Id != outgoing.Outgoing.Target.Id || _originalPresentationGeneration != generation ||
                Volatile.Read(ref _originalDraftDetachInFlight) != 0)
                return null;
            receipt = new(outgoing.Outgoing.Target.Id, generation, outgoing.Revision, Volatile.Read(ref _originalDraftWriteVersion));
            return null;
        });
        if (refusal is not null) throw refusal;
        return receipt;
    }

    internal bool IsSharedDraftCloseCurrent(SharedDraftCloseReceipt receipt) =>
        HasSharedDraftCloseOwner && OriginalDraftInputOwner.Id == receipt.ConversationId &&
        _originalPresentationGeneration == receipt.PresentationGeneration &&
        Volatile.Read(ref _originalComposerRevision) == receipt.ComposerRevision &&
        Volatile.Read(ref _originalDraftWriteVersion) == receipt.WriteVersion &&
        Volatile.Read(ref _originalDraftDetachInFlight) == 0;
}
