using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Tasks;

namespace Haven.Desktop.Views.Pages.Tasks;

public sealed partial class SpaceTaskWidgetPage
{
    private sealed record WorkspaceWriteFileChoice(WorkspaceOriginalWriteFileReview File)
    {
        public override string ToString() => (File.Existed ? "Update · " : "Create · ") + File.RelativePath;
    }

    private readonly ComboBox _workspaceWriteFiles = new();
    private readonly TextBox _workspaceWriteBefore = WorkspaceReviewTextBox();
    private readonly TextBox _workspaceWriteAfter = WorkspaceReviewTextBox();
    private TaskRunWorkspaceWriteReview? _workspaceWriteAvailable;
    private TaskRunWorkspaceWriteReview? _workspaceWriteReview;
    private IDisposable? _workspaceWriteChanges;
    private bool _workspaceWriteOpen, _workspaceWritePending, _assigningWorkspaceWriteFile;
    private long _workspaceWriteRefreshSequence;
    private string _workspaceWriteStatus = "";

    // These are observations of the actual owner-issued object and reply. Neither
    // property admits a write, recreates a request or substitutes for native review.
    internal TaskRunWorkspaceWriteReview? OriginalWorkspaceWriteReview => _workspaceWriteReview;
    internal TaskRunWorkspaceWriteDecision? AcknowledgedWorkspaceWriteDecision { get; private set; }

    private static TextBox WorkspaceReviewTextBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("monospace")
    };

    private void MountWorkspaceWriteReview(CuiControlRegistry controls)
    {
        controls.BindAuthoredControl("task-workspace-write-files", _ => _workspaceWriteFiles);
        controls.BindAuthoredControl("task-workspace-write-before", _ => _workspaceWriteBefore);
        controls.BindAuthoredControl("task-workspace-write-after", _ => _workspaceWriteAfter);
        _workspaceWriteFiles.SelectionChanged += (_, _) =>
        {
            if (_assigningWorkspaceWriteFile) return;
            long generation;
            lock (_gate)
            {
                if (!_active || _work.IsRetiring || !_workspaceWriteOpen || _workspaceWriteReview is null) return;
                generation = _generation;
            }
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
                PresentWorkspaceWriteFile(); NotifyOriginal(original, generation);
            });
        };
    }

    private void SubscribeWorkspaceWriteChanges() =>
        _workspaceWriteChanges = _canonical.WatchOriginalTaskWorkspaceWriteChanges(OnWorkspaceWriteInvalidated);

    private void DisposeWorkspaceWriteChanges()
    {
        var changes = Interlocked.Exchange(ref _workspaceWriteChanges, null);
        InvokeOriginalSource(() => { changes?.Dispose(); return true; });
    }

    private void OnWorkspaceWriteInvalidated(TaskRunWorkspaceWriteReviewInvalidation hint)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || hint.TaskId != _originalTaskId || hint.ExecutionId != _originalRunId) return;
            generation = _generation;
        }
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            await RefreshOriginalAsync(original, generation, original.Token).ConfigureAwait(false);
        });
    }

    private async Task RefreshWorkspaceWriteReviewAsync(DesktopOriginalWorkLifetime.Original original,
        long generation, ITaskContextObservation observation, CancellationToken token)
    {
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        long sequence; lock (_gate) sequence = ++_workspaceWriteRefreshSequence;
        TaskRunWorkspaceWriteReview? available = null;
        if (_source.HasConfiguredCommandOwner && observation.HasCurrentCommandIdentity
            && observation.Snapshot is { OwnerBinding: not null } snapshot)
        {
            original.DemandPublication();
            available = await original.AwaitAsync(InvokeOriginalSource(() =>
                _canonical.ReadOriginalTaskWorkspaceWriteReviewAsync(snapshot.TaskId, snapshot.ExecutionId, CancellationToken.None))).ConfigureAwait(false);
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            if (available is not null) DemandWorkspaceWriteContext(available, snapshot);
        }
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            original.DemandPublication(); DemandCurrent(generation);
            if (_workspaceWriteRefreshSequence != sequence) return;
            if (available is not null)
            {
                var current = _observation?.Snapshot ?? throw new InvalidOperationException("The original Task selection was withdrawn.");
                DemandWorkspaceWriteContext(available, current);
            }
            if (available is { CanRespond: true } && available.RequestId != _workspaceWriteAvailable?.RequestId
                && _workspaceWriteReview is null)
                _workspaceWriteStatus = "The task is waiting for review of proposed file changes.";
            _workspaceWriteAvailable = available;
            if (_workspaceWriteReview is { } displayed
                && (available is null || !available.CanRespond || !SameWorkspaceWriteRequest(displayed, available)))
            {
                CloseWorkspaceWriteReview();
                _workspaceWriteStatus = AcknowledgedWorkspaceWriteDecision is { } acknowledged
                    && acknowledged.RequestId == displayed.RequestId
                    ? WorkspaceWriteDecisionStatus(acknowledged.State)
                    : "The displayed file request ended or changed. Review the current request before responding.";
            }
            NotifyOriginal(original, generation);
        }).GetTask()).ConfigureAwait(false);
    }

    private static bool IsWorkspaceWriteCommand(string command) => command is
        "task.review-workspace-write" or "task.allow-workspace-write" or "task.deny-workspace-write" or "task.close-workspace-write";

    private bool IsWorkspaceWriteActionAvailable(string command)
    {
        if (_workspaceWritePending) return false;
        return command switch
        {
            "task.review-workspace-write" => _workspaceWriteAvailable is { CanRespond: true }
                && _observation is { HasCurrentCommandIdentity: true, Snapshot.OwnerBinding: not null },
            "task.allow-workspace-write" or "task.deny-workspace-write" => _workspaceWriteOpen
                && _workspaceWriteReview is { CanRespond: true } displayed
                && _workspaceWriteAvailable is { CanRespond: true } current && SameWorkspaceWriteRequest(displayed, current)
                && _observation is { HasCurrentCommandIdentity: true, Snapshot: { OwnerBinding: not null } snapshot }
                && snapshot.PersistenceRevision == displayed.CanonicalTaskContext.PersistenceRevision,
            "task.close-workspace-write" => _workspaceWriteOpen,
            _ => false
        };
    }

    private ValueTask DispatchWorkspaceWriteAsync(string command, CancellationToken caller)
    {
        long generation;
        TaskRunWorkspaceWriteReview? captured;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _viewCloseLease is not null || !IsWorkspaceWriteActionAvailable(command))
                throw new InvalidOperationException("This original file review is unavailable.");
            generation = _generation;
            captured = command == "task.review-workspace-write" ? _workspaceWriteAvailable : _workspaceWriteReview;
            _workspaceWritePending = true; // Reserve before the prepublished driver or native callbacks run.
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                try
                {
                    original.BindPublicationGuard(() => IsCurrent(generation));
                    if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
                    original.DemandPublication();
                    using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
                    await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
                        NotifyOriginal(original, generation);
                    }).GetTask()).ConfigureAwait(false);
                    if (command == "task.close-workspace-write")
                    {
                        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
                            original.DemandPublication(); CloseWorkspaceWriteReview(); NotifyOriginal(original, generation);
                        }).GetTask()).ConfigureAwait(false);
                    }
                    else if (command == "task.review-workspace-write")
                        await OpenWorkspaceWriteReviewAsync(original, generation, captured!, scope.Token).ConfigureAwait(false);
                    else
                        await RespondWorkspaceWriteReviewAsync(original, generation, captured!,
                            command == "task.allow-workspace-write", scope.Token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    if (IsCurrent(generation))
                        try
                        {
                            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
                                var acknowledged = AcknowledgedWorkspaceWriteDecision;
                                _workspaceWriteStatus = captured is not null && acknowledged?.RequestId == captured.RequestId
                                    ? WorkspaceWriteDecisionStatus(acknowledged.State) + " The decision was recorded, but the view could not refresh."
                                    : "The file-review outcome could not be confirmed. Refresh and review the current request. " + error.Message;
                                NotifyOriginal(original, generation);
                            }).GetTask()).ConfigureAwait(false);
                        }
                        catch (Exception publishError) { original.Retain(publishError); }
                }
                finally
                {
                    lock (_gate) _workspaceWritePending = false;
                    if (IsCurrent(generation))
                        try
                        {
                            await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
                                NotifyOriginal(original, generation);
                            }).GetTask()).ConfigureAwait(false);
                        }
                        catch (Exception publishError) { original.Retain(publishError); }
                }
                original.ThrowRetained();
            }));
        }
        catch { lock (_gate) _workspaceWritePending = false; throw; }
    }

    private async Task OpenWorkspaceWriteReviewAsync(DesktopOriginalWorkLifetime.Original original,
        long generation, TaskRunWorkspaceWriteReview captured, CancellationToken token)
    {
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        original.DemandPublication();
        var task = captured.CanonicalTaskContext;
        var actual = await original.AwaitAsync(InvokeOriginalSource(() =>
            _canonical.ReadOriginalTaskWorkspaceWriteReviewAsync(task.TaskId, task.ExecutionId, CancellationToken.None))).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        if (actual is null || !actual.CanRespond || !SameWorkspaceWriteRequest(captured, actual))
            throw new InvalidOperationException("The exact pending file request changed before it could be displayed.");
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            original.DemandPublication(); DemandCurrent(generation);
            if (_workspaceWriteAvailable is not { CanRespond: true } available
                || !SameWorkspaceWriteRequest(captured, available)
                || _observation is not { HasCurrentCommandIdentity: true, Snapshot: { } snapshot }
                || snapshot.PersistenceRevision != actual.CanonicalTaskContext.PersistenceRevision)
                throw new InvalidOperationException("The current Task or file request changed while its preview was opening. Refresh and review it again.");
            DemandWorkspaceWriteContext(actual, snapshot);
            _workspaceWriteAvailable = actual;
            _workspaceWriteReview = actual; // The exact opaque instance displayed is later passed to the same owner.
            _workspaceWriteOpen = true;
            _workspaceWriteStatus = "Review every file below. Allow once continues only this pending write; the source is checked again before it changes.";
            _assigningWorkspaceWriteFile = true;
            try
            {
                _workspaceWriteFiles.ItemsSource = actual.Files.Select(file => new WorkspaceWriteFileChoice(file)).ToArray();
                _workspaceWriteFiles.SelectedIndex = actual.Files.Count == 0 ? -1 : 0;
            }
            finally { _assigningWorkspaceWriteFile = false; }
            PresentWorkspaceWriteFile(); NotifyOriginal(original, generation);
        }).GetTask()).ConfigureAwait(false);
    }

    private async Task RespondWorkspaceWriteReviewAsync(DesktopOriginalWorkLifetime.Original original,
        long generation, TaskRunWorkspaceWriteReview captured, bool approve, CancellationToken token)
    {
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        original.DemandPublication();
        var current = await original.AwaitAsync(InvokeOriginalSource(() =>
            ReadOriginalTaskContextAsync(CancellationToken.None, OwnNestedOriginalSource))).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        token.ThrowIfCancellationRequested();
        if (!current.HasCurrentCommandIdentity || current.Snapshot is not { } snapshot)
            throw new InvalidOperationException("The original Task no longer admits this file decision.");
        DemandWorkspaceWriteContext(captured, snapshot);
        if (snapshot.PersistenceRevision != captured.CanonicalTaskContext.PersistenceRevision)
            throw new InvalidOperationException("The Task changed after this file request was displayed. Review it again before responding.");
        original.DemandPublication();
        token.ThrowIfCancellationRequested();
        // The explicit decision is now admitted. Join its actual owner reply even if this view closes.
        var response = await original.AwaitAsync(InvokeOriginalSource(() =>
            _canonical.RespondOriginalTaskWorkspaceWriteReviewAsync(captured, approve, CancellationToken.None))).ConfigureAwait(false);
        // Keep the actual returned decision before any later presentation callback.
        AcknowledgedWorkspaceWriteDecision = response;
        if (response.RequestId != captured.RequestId || response.ActionId != captured.ActionId
            || response.CanonicalTaskContext.TaskId != captured.CanonicalTaskContext.TaskId
            || response.CanonicalTaskContext.ExecutionId != captured.CanonicalTaskContext.ExecutionId
            || response.CanonicalTaskContext.ContextId != captured.CanonicalTaskContext.ContextId
            || response.CanonicalTaskContext.AttemptId != captured.CanonicalTaskContext.AttemptId
            || !Enum.IsDefined(response.State) || response.State == TaskRunWorkspaceWriteReviewState.Pending)
            throw new InvalidDataException("The original file owner returned a different request, action or Task decision.");
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            original.DemandPublication(); DemandCurrent(generation);
            CloseWorkspaceWriteReview(); _workspaceWriteStatus = WorkspaceWriteDecisionStatus(response.State);
            NotifyOriginal(original, generation);
        }).GetTask()).ConfigureAwait(false);
        if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
        await RefreshOriginalAsync(original, generation, token).ConfigureAwait(false);
    }

    private void PresentWorkspaceWriteFile()
    {
        Dispatcher.UIThread.VerifyAccess();
        var file = (_workspaceWriteFiles.SelectedItem as WorkspaceWriteFileChoice)?.File;
        if (file is not null && _workspaceWriteReview?.Files.Any(value => ReferenceEquals(value, file)) != true)
            throw new InvalidOperationException("The selected preview is not from the displayed original file request.");
        _workspaceWriteBefore.Text = file?.BeforeText ?? "";
        _workspaceWriteAfter.Text = file?.AfterText ?? "";
    }

    private void CloseWorkspaceWriteReview()
    {
        Dispatcher.UIThread.VerifyAccess();
        _workspaceWriteOpen = false; _workspaceWriteReview = null;
        _assigningWorkspaceWriteFile = true;
        try { _workspaceWriteFiles.ItemsSource = null; _workspaceWriteFiles.SelectedIndex = -1; }
        finally { _assigningWorkspaceWriteFile = false; }
        _workspaceWriteBefore.Text = ""; _workspaceWriteAfter.Text = "";
    }

    private static void DemandWorkspaceWriteContext(TaskRunWorkspaceWriteReview review, TaskExecutionSnapshot snapshot)
    {
        var context = review.CanonicalTaskContext;
        if (context.TaskId != snapshot.TaskId || context.ExecutionId != snapshot.ExecutionId || context.ContextId != snapshot.ContextId
            || context.AttemptId is not { } attempt || !snapshot.Attempts.Any(value => value.Id == attempt)
            || snapshot.OwnerBinding is null || review.Owner != snapshot.OwnerBinding)
            throw new InvalidOperationException("The file review belongs to a different original Task, Run, attempt or actor.");
    }

    private static bool SameWorkspaceWriteRequest(TaskRunWorkspaceWriteReview first, TaskRunWorkspaceWriteReview second) =>
        first.RequestId == second.RequestId && first.ActionId == second.ActionId
        && first.CanonicalTaskContext.TaskId == second.CanonicalTaskContext.TaskId
        && first.CanonicalTaskContext.ExecutionId == second.CanonicalTaskContext.ExecutionId
        && first.CanonicalTaskContext.ContextId == second.CanonicalTaskContext.ContextId
        && first.CanonicalTaskContext.AttemptId == second.CanonicalTaskContext.AttemptId
        && first.CanonicalTaskContext.PersistenceRevision == second.CanonicalTaskContext.PersistenceRevision
        && first.Owner == second.Owner && first.ToolName == second.ToolName
        && first.CanonicalWorkspaceRoot == second.CanonicalWorkspaceRoot
        && first.OriginalCallSha256 == second.OriginalCallSha256 && first.SourceManifestSha256 == second.SourceManifestSha256
        && first.Files.SequenceEqual(second.Files);

    private static string WorkspaceWriteDecisionStatus(TaskRunWorkspaceWriteReviewState state) => state switch
    {
        TaskRunWorkspaceWriteReviewState.Approved => "Allowed once. The same task may now apply the reviewed changes; check its result below.",
        TaskRunWorkspaceWriteReviewState.Denied => "The file changes were denied. This decision permits no write.",
        TaskRunWorkspaceWriteReviewState.Retired => "The file request retired without permission to write. Review a new request if the task produces one.",
        _ => "This file request has no acknowledged decision."
    };

    private bool TryGetWorkspaceWriteValue(string path, out object? value)
    {
        var selected = (_workspaceWriteFiles.SelectedItem as WorkspaceWriteFileChoice)?.File;
        value = path switch
        {
            "HasWorkspaceWriteReview" => _workspaceWriteAvailable is { CanRespond: true },
            "WorkspaceWriteOpen" => _workspaceWriteOpen,
            "WorkspaceWriteStatus" => _workspaceWriteStatus,
            "HasWorkspaceWriteNotice" => !string.IsNullOrWhiteSpace(_workspaceWriteStatus),
            "CanReviewWorkspaceWrite" => IsActionAvailable("task.review-workspace-write") == true,
            "CanRespondWorkspaceWrite" => IsActionAvailable("task.allow-workspace-write") == true,
            "CanCloseWorkspaceWrite" => IsActionAvailable("task.close-workspace-write") == true,
            "WorkspaceWriteSummary" => _workspaceWriteReview is { } review
                ? $"This task requests changes to {review.Files.Count} file{(review.Files.Count == 1 ? "" : "s")}. Review the complete before and after text before allowing this action once."
                : "Open the current file request to review its exact changes.",
            "WorkspaceWriteRoot" => _workspaceWriteReview?.CanonicalWorkspaceRoot ?? "",
            "WorkspaceWriteTool" => _workspaceWriteReview?.ToolName ?? "",
            "WorkspaceWriteBeforeLabel" => selected is null ? "Before" : selected.Existed
                ? $"Before · {selected.BeforeBytes} UTF-8 bytes{(selected.BeforeHasUtf8Bom ? " · BOM present" : "")}" : "Before · file does not exist",
            "WorkspaceWriteAfterLabel" => selected is null ? "After" : $"After · {selected.AfterBytes} UTF-8 bytes",
            "WorkspaceWriteColumns" => _reviewWide ? "1fr 1fr" : "1fr",
            "WorkspaceWriteAfterColumn" => _reviewWide ? 1 : 0,
            "WorkspaceWriteAfterRow" => _reviewWide ? 0 : 1,
            _ => null
        };
        return path is "HasWorkspaceWriteReview" or "WorkspaceWriteOpen" or "WorkspaceWriteStatus" or "HasWorkspaceWriteNotice"
            or "CanReviewWorkspaceWrite" or "CanRespondWorkspaceWrite" or "CanCloseWorkspaceWrite" or "WorkspaceWriteSummary"
            or "WorkspaceWriteRoot" or "WorkspaceWriteTool" or "WorkspaceWriteBeforeLabel" or "WorkspaceWriteAfterLabel"
            or "WorkspaceWriteColumns" or "WorkspaceWriteAfterColumn" or "WorkspaceWriteAfterRow";
    }
}
