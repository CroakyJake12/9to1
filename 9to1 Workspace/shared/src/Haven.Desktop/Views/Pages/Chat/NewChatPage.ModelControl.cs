using Avalonia.Threading;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private sealed record ModelWork(Guid Id, OriginalConversationTarget Target, string Label, bool Comparison);
    private ModelWork? _modelWork;
    private readonly HashSet<Guid> _stoppedResponses = [];

    private void FinishInterruptedResponses(bool cancelled)
    {
        if (_modelWork is not { } work || work.Target != CaptureOriginalConversationTarget()) return;
        foreach (var id in _streamingMessages.ToArray())
        {
            if (!_messages.Any(row => row.Id == id && row.ConversationId == work.Target.ConversationId)) continue;
            _streamingMessages.Remove(id);
            _thinkingEndTick.TryAdd(id, Environment.TickCount64);
            if (cancelled) _stoppedResponses.Add(id);
        }
    }

    private void CaptureModelWork(ModelDescriptor admitted, string? second = null)
    {
        // Both the display and the request refer to the admitted descriptor.
        // A later click in the picker cannot rename this turn.
        var name = MessageModelLabel(admitted.Name) ??
            (admitted.ProviderIdentity?.IsLocal == true ? "Local model" : "Model");
        if (second is not null) name += " + " + (MessageModelLabel(second) ?? "Second model");
        _modelWork = new(Guid.NewGuid(), CaptureOriginalConversationTarget(), name, second is not null);
    }

    internal ModelWorkSnapshot? ObserveModelWork()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanRestoreWorkspace || _modelWork is not { } work ||
            work.Target != CaptureOriginalConversationTarget()) return null;

        var task = _conversation.Mode == HavenMode.Tasks && !IsFinishedTaskDiscussion;
        var controls = task ? new NativeTaskComposerActions(this) : null;
        var resumed = task ? LiveNativeTaskResume() : null;
        var waiting = task && CanonicalPermissionWaiting is not null;
        bool pausing, resuming, stopping;
        lock (_originalSendGate)
        {
            pausing = task && _nativeTaskPauseAdmissions.Contains(work.Target);
            resuming = task && resumed is null && _nativeTaskResumeAdmissions.Contains(work.Target);
            stopping = task ? _originalTaskStopAdmissionReserved || _actualOriginalTaskStop is { IsCompleted: false }
                : _isSending && _sendCancellation?.IsCancellationRequested is true;
        }
        var canResume = controls?.CanResume is true;
        var canStop = task ? controls!.CanStop : _isSending && _sendCancellation is { IsCancellationRequested: false };
        var paused = controls?.IsPassPaused == true && (canResume || canStop);
        if (!_isSending && resumed is null && !canResume && !paused && !waiting &&
            !pausing && !resuming && !stopping) return null;

        var status = stopping ? "Stopping" : pausing ? "Pausing" : resuming ? "Resuming" :
            waiting ? "Needs approval" : paused ? canResume ? "Paused" : "Paused · Review in task" :
            resumed is not null ? "Continuing task" :
            !_isSending && canResume ? "Ready to resume" : task ? "Working on task" :
            work.Comparison ? "Comparing replies" : "Replying";
        var title = _conversation.IsTemporary ? "Temporary chat" : _conversation.Title;
        if (string.IsNullOrWhiteSpace(title)) title = task ? "Task" : "Conversation";
        var changing = stopping || pausing || resuming;
        return new(work.Id, work.Label, title, status, !changing && controls?.CanPause == true,
            !changing && canResume, !changing && canStop, CaptureOriginalComposerActionIdentity());
    }

    internal Task? ControlModelWork(ModelWorkSnapshot expected, ModelWorkCommand command)
    {
        Dispatcher.UIThread.VerifyAccess();
        // A delayed click cannot stop the next send, or use a command from
        // before a pause on a newly resumed lease.
        if (ObserveModelWork() != expected) return null;
        return command switch
        {
            ModelWorkCommand.Pause when expected.CanPause => PauseNativeComposerTaskAsync(),
            ModelWorkCommand.Resume when expected.CanResume => ResumeNativeComposerTaskAsync(),
            ModelWorkCommand.Stop when expected.CanStop && _conversation.Mode == HavenMode.Tasks && !IsFinishedTaskDiscussion =>
                StopNativeComposerTask().AsTask(),
            ModelWorkCommand.Stop when expected.CanStop && TryStopResponse() => Task.CompletedTask,
            _ => null
        };
    }
}
