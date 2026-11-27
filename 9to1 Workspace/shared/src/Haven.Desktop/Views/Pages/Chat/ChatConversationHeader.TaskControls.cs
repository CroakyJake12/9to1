using System.Runtime.ExceptionServices;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatConversationHeaderBindings
{
    private sealed record IssuedTaskTarget(IssuedTarget Conversation, IChatComposerSource Source, object Identity);
    private sealed record TaskControlState(bool Applicable = false, bool Pause = false, bool Stop = false,
        bool Resume = false, bool EndPass = false, bool Paused = false);
    private readonly object _unavailableTaskTarget = new();
    private readonly HashSet<(IssuedTaskTarget Target, string Command)> _taskAdmissions = [];
    private IChatComposerSource? _taskSource;
    private Func<bool>? _taskApplicable;
    private IssuedTaskTarget? _taskTarget;
    private TaskControlState _taskControls = new();

    internal void BindTaskControls(IChatComposerSource source, Func<bool> applicable)
    {
        _taskSource = source;
        _taskApplicable = applicable;
        RefreshTaskControls();
    }

    internal void RefreshTaskControls(bool notify = true)
    {
        if (_retired) return;
        var source = _taskSource;
        var applicable = source is not null && _taskApplicable?.Invoke() == true;
        var identity = applicable ? source!.ActionIdentity : null;
        applicable &= identity is not null;
        var target = applicable && _taskTarget is { } old &&
            ReferenceEquals(old.Conversation, _target) && ReferenceEquals(old.Source, source) &&
            Equals(old.Identity, identity) ? old :
            applicable ? new IssuedTaskTarget(_target, source!, identity!) : null;
        var state = applicable
            ? new TaskControlState(true, source!.CanPause, source.CanStop, source.CanResume,
                source.CanEndPass, source.IsPassPaused)
            : new TaskControlState();
        var changed = !ReferenceEquals(target, _taskTarget) || state != _taskControls;
        _taskTarget = target;
        _taskControls = state;
        if (changed && notify) Refresh();
    }

    private object? TaskControlValue(string path) => path switch
    {
        "Header.TaskTarget" => (object?)_taskTarget ?? _unavailableTaskTarget,
        "Header.HasTaskControls" => _taskControls.Applicable,
        "Header.PauseVisible" => _taskControls.Applicable && !_taskControls.Paused && !_taskControls.Resume,
        "Header.ResumeVisible" => _taskControls.Applicable && (_taskControls.Paused || _taskControls.Resume),
        "Header.EndPassVisible" => _taskControls.Applicable && (_taskControls.Paused || _taskControls.EndPass),
        "Header.CanPauseTask" => TaskControlAvailable("chat.header.task-pause"),
        "Header.CanStopTask" => TaskControlAvailable("chat.header.task-stop"),
        "Header.CanResumeTask" => TaskControlAvailable("chat.header.task-resume"),
        "Header.CanEndPass" => TaskControlAvailable("chat.header.task-end-pass"),
        "Header.PauseLabel" => TaskAdmissionPending("chat.header.task-pause") ? "Pausing…" : "Pause",
        "Header.StopLabel" => TaskAdmissionPending("chat.header.task-stop") ? "Stopping…" : "Stop",
        "Header.ResumeLabel" => TaskAdmissionPending("chat.header.task-resume") ? "Resuming…" : "Resume",
        "Header.EndPassLabel" => TaskAdmissionPending("chat.header.task-end-pass") ? "Ending pass…" : "End pass",
        "Header.ControlHeight" => _narrow ? 44 : 36,
        _ => null
    };

    private static bool IsTaskControl(string command) => command is
        "chat.header.task-pause" or "chat.header.task-stop" or "chat.header.task-resume" or "chat.header.task-end-pass";

    private bool TaskAdmissionPending(string command) =>
        _taskTarget is { } target && _taskAdmissions.Contains((target, command));

    private bool TaskControlAvailable(string command) => !_retired && _taskTarget is not null &&
        _taskControls.Applicable && !TaskAdmissionPending(command) && (command switch
        {
            "chat.header.task-pause" => _taskControls.Pause,
            "chat.header.task-stop" => _taskControls.Stop,
            "chat.header.task-resume" => _taskControls.Resume,
            "chat.header.task-end-pass" => _taskControls.EndPass,
            _ => false
        });

    private static bool SourceAllows(IChatComposerSource source, string command) => command switch
    {
        "chat.header.task-pause" => source.CanPause,
        "chat.header.task-stop" => source.CanStop,
        "chat.header.task-resume" => source.CanResume,
        "chat.header.task-end-pass" => source.CanEndPass,
        _ => false
    };

    private static ValueTask InvokeOriginalTaskControl(IChatComposerSource source, string command) => command switch
    {
        "chat.header.task-pause" => source.Pause(),
        "chat.header.task-stop" => source.Stop(),
        "chat.header.task-resume" => source.Resume(),
        "chat.header.task-end-pass" => source.EndPass(),
        _ => ValueTask.FromException(new InvalidOperationException("Unknown task control."))
    };

    private async ValueTask DispatchTaskControlAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
        // Snapshot identity is not an authority grant. Check the live conversation, task/lease,
        // source and exact command again before acquiring the actual owner's operation.
        if (parameter is not IssuedTaskTarget issued || !ReferenceEquals(issued, _taskTarget) ||
            !ReferenceEquals(issued.Conversation, _target) ||
            !ReferenceEquals(issued.Source, _taskSource) ||
            IsCurrentContext?.Invoke(issued.Conversation.Context) == false ||
            _taskApplicable?.Invoke() != true || !Equals(issued.Identity, issued.Source.ActionIdentity) ||
            !SourceAllows(issued.Source, command) || !_taskAdmissions.Add((issued, command)))
        {
            _notice = "The task changed or this control is unavailable. Use its current controls.";
            RefreshTaskControls(false);
            Refresh();
            return;
        }

        var failures = new List<Exception>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Acquire before publishing. A failing presentation must not abandon an admitted
            // pause/stop/resume operation, nor let close report completion before its real ACK.
            var actual = InvokeOriginalTaskControl(issued.Source, command).AsTask();
            try { _notice = ""; RefreshTaskControls(false); Refresh(); }
            catch (Exception failure) { failures.Add(failure); }
            try { await actual; }
            catch (Exception failure) { failures.Add(failure); }
        }
        catch (Exception failure) { failures.Add(failure); }
        finally
        {
            _taskAdmissions.Remove((issued, command));
            try { RefreshTaskControls(false); Refresh(); }
            catch (Exception failure) { failures.Add(failure); }
        }

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException(failures);
    }
}
