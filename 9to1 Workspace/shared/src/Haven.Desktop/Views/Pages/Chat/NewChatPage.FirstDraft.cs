using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    // Only regular, locally minted drafts reach this timer. It owns no store
    // or branch. A departure or close still flushes the exact current mirror.
    private readonly DispatcherTimer _firstDraftTimer = new();
    private OriginalDraftMutation? _firstDraftCandidate;
    private long _firstDraftStarted;
    private Task? _firstDraftWrite;

    private void ObserveDraftChange(OriginalDraftMutation change)
    {
        if (_originalWork.IsRetiring || change.Target.IsTemporary) return;
        if (!_unpublishedFreshChat.TryGetValue(change.Target.Id, out var state))
        {
            _ = EnqueueOriginalDraftMutationAsync(change);
            return;
        }
        if (state == FreshChatOwnership.Temporary || !change.LocallyMinted ||
            !UsesExactOriginalDraftWrite(change.Target)) return;
        if (_firstDraftCandidate?.Target.Id != change.Target.Id) _firstDraftStarted = Environment.TickCount64;
        _firstDraftCandidate = change;
        _firstDraftTimer.Stop();
        // Keep a bound even while typing continuously.
        _firstDraftTimer.Interval = TimeSpan.FromMilliseconds(
            Math.Clamp(1500L - (Environment.TickCount64 - _firstDraftStarted), 1, 350));
        _firstDraftTimer.Start();
    }

    private void CheckpointFirstDraft(object? sender, EventArgs args)
    {
        _firstDraftTimer.Stop();
        var candidate = _firstDraftCandidate;
        _firstDraftCandidate = null;
        if (candidate is null || _disposed || _originalWork.IsRetiring ||
            candidate.Target.Id != _conversation.Id || candidate.Target.Id != OriginalDraftInputOwner.Id ||
            _conversation.IsTemporary || OriginalDraftInputOwner.IsTemporary) return;

        lock (_originalSendGate)
        {
            // Never publish a root between first-input reservation and commit.
            // The terminal observer retries only an unchanged, unsent draft.
            if (_originalSend is { IsCompleted: false })
            {
                _firstDraftCandidate = candidate;
                return;
            }
            if (candidate.Content != _originalComposerText || candidate.CatalogueReferences != _draftCatalogue ||
                !candidate.AttachmentIds.SequenceEqual(_pendingAttachmentIds.Order())) return;
            candidate.PublishRegularDraft = true;
            candidate.NotifyCheckpoint = true;
            _firstDraftWrite = EnqueueOriginalDraftMutationAsync(candidate);
        }
    }

    private void CancelFirstDraftCheckpoint()
    {
        _firstDraftTimer.Stop();
        _firstDraftCandidate = null;
    }
}
