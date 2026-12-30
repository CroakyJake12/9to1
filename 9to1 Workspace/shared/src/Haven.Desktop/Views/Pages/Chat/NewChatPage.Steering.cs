using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record PendingSteering(Guid Receipt, string Draft, long Revision);
    private sealed record SteeringOwner(ChatTurnSteering Turn, OriginalConversationTarget Target,
        CancellationTokenSource Send);

    private SteeringOwner? _steering;
    private PendingSteering? _pendingSteering;

    private bool OwnsSteering(SteeringOwner scope)
    {
        if (_disposed || _originalWork.IsRetiring || !_isSending || _safetyLocked || scope.Send.IsCancellationRequested ||
            !ReferenceEquals(_sendCancellation, scope.Send) || CaptureOriginalConversationTarget() != scope.Target ||
            !_progressOperations.TryGetValue(scope.Turn.Reply, out var current) || current != scope.Turn.Operation ||
            scope.Turn.Conversation != _conversation.Id || !_streamingMessages.Contains(scope.Turn.Reply) ||
            !_messages.Any(m => m.Id == scope.Turn.Input && m.ConversationId == scope.Turn.Conversation &&
                m.Role == MessageRole.User)) return false;
        lock (_originalDraftGate)
            return _originalDraftBranches.GetValueOrDefault(scope.Turn.Conversation) == scope.Turn.Branch;
    }

    private void StartSteering(ChatStreamEvent started)
    {
        _steering = started.Steering is { } turn && started.MessageId == turn.Reply &&
            started.ProgressOperation == turn.Operation && _sendCancellation is { } send
            ? new(turn, CaptureOriginalConversationTarget(), send) : null;
        _pendingSteering = null;
        _scene.ComposerView.RefreshSurface();
    }

    private bool SameSteeringDraft() => _pendingSteering is { } pending &&
        pending.Revision == Volatile.Read(ref _originalComposerRevision) && pending.Draft == _composerInput.Text;

    private bool CanOfferSteering() => _steering is { } scope && scope.Turn.Available && OwnsSteering(scope);

    private bool CanSendSteering() => !_queueBusy && CanOfferSteering() && _pendingSteering is null && _steering!.Turn.CanAccept &&
        _pendingAttachmentIds.Count == 0 && _attachedImages.Count == 0 && _appReferences.Count == 0 &&
        _attachedContext.Count == 0 && !_taskAttachments.Files.Any() && !string.IsNullOrWhiteSpace(_composerInput.Text);

    private ValueTask SteerOrdinaryAsync() => new(RunChatOriginalAsync(() =>
    {
        if (!CanSendSteering() || _steering is not { } scope)
        {
            SetProjectionStatus("Steering is no longer available. Your draft is still here.");
            return Task.CompletedTask;
        }
        var draft = _composerInput.Text;
        if (scope.Turn.Offer(draft) is not { } receipt)
        {
            SetProjectionStatus(draft.Length > 4096 ? "Shorten the steering message to 4,096 characters or queue it." :
                "The next step has already finished. Your draft is still here.");
            return Task.CompletedTask;
        }
        _pendingSteering = new(receipt, draft, Volatile.Read(ref _originalComposerRevision));
        SetProjectionStatus("Steering at the next step. Your draft stays until the model responds.");
        _scene.ComposerView.RefreshSurface();
        return Task.CompletedTask;
    }));

    private void AcknowledgeSteering(ChatStreamEvent message)
    {
        if (_steering is not { } scope || !ReferenceEquals(scope.Turn, message.Steering) ||
            message.MessageId != scope.Turn.Reply || message.ProgressOperation != scope.Turn.Operation ||
            _pendingSteering is not { } pending || message.SteeringReceipt != pending.Receipt || !OwnsSteering(scope)) return;
        var consumed = SameSteeringDraft();
        _pendingSteering = null;
        // Use the regular draft writer. A later edit, attachment or queued item
        // belongs to its author and must never be consumed by this receipt.
        if (consumed && _pendingAttachmentIds.Count == 0 && _attachedImages.Count == 0 && _appReferences.Count == 0 &&
            _attachedContext.Count == 0 && !_taskAttachments.Files.Any())
            _composerInput.Text = string.Empty;
        SetProjectionStatus("The model received your steering message.");
        _scene.ComposerView.RefreshSurface();
    }

    private void EndSteering(CancellationTokenSource? actual)
    {
        if (_steering is not { } scope || !ReferenceEquals(scope.Send, actual)) return;
        var retained = SameSteeringDraft();
        _steering = null;
        _pendingSteering = null;
        if (retained && !_originalWork.IsRetiring && scope.Target == CaptureOriginalConversationTarget())
            _scene.SetStatus("The turn ended before confirmation. Your steering message remains in the draft.");
    }
}
