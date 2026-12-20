using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Tasks;

namespace Haven.Desktop.Views.Pages.Tasks;

public sealed partial class SpaceTaskWidgetPage
{
    private sealed class TaskHistoryPanel
    {
        internal bool Pending;
        internal Task? Read;
        internal long PublishedGeneration = -1;
        internal bool Failed;
        internal string Status = "";
        internal TaskContextEventPage? Page;
        internal IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows = [];
    }

    private readonly TaskHistoryPanel _actionLog = new(), _outputs = new();

    private TaskHistoryPanel? HistoryPanel(string command) => command switch
    {
        "task.load-action-log" or "task.inspect-action-log" or "task.earlier-action-log" => _actionLog,
        "task.load-outputs" or "task.inspect-outputs" or "task.earlier-outputs" => _outputs,
        _ => null
    };
    private bool HasTaskEventHistory => _source.HasTaskEventHistory && _observation?.Snapshot?.OwnerBinding is not null;
    private bool IsTaskHistoryActionAvailable(string command)
    {
        var panel = HistoryPanel(command);
        if (panel is null) return false;
        // Local view entry can join an existing read or display its observed page.
        if (command.StartsWith("task.load-", StringComparison.Ordinal)) return true;
        return !panel.Pending &&
            (!command.StartsWith("task.earlier-", StringComparison.Ordinal) || IsHistoryPublished(panel) && panel.Page?.Next is not null);
    }

    private bool TryGetTaskHistoryValue(string path, out object? value)
    {
        value = path switch
        {
            "HasTaskEventHistory" => HasTaskEventHistory,
            "ActionLogRows" => HistoryRows(_actionLog),
            "OutputsRows" => HistoryRows(_outputs),
            "ActionLogStatus" => HistoryStatus(_actionLog, "Action Log"),
            "OutputsStatus" => HistoryStatus(_outputs, "Tool results"),
            "CanRefreshActionLog" => HasTaskEventHistory && IsActionAvailable("task.inspect-action-log") == true,
            "CanRefreshOutputs" => HasTaskEventHistory && IsActionAvailable("task.inspect-outputs") == true,
            "CanReadEarlierActionLog" => IsActionAvailable("task.earlier-action-log") == true,
            "CanReadEarlierOutputs" => IsActionAvailable("task.earlier-outputs") == true,
            "TaskHistoryDetails" => HistoryDetails(_actionLog, "Action Log") + "\n\n" + HistoryDetails(_outputs, "Tool results"),
            _ => null
        };
        return path is "HasTaskEventHistory" or "ActionLogRows" or "OutputsRows" or "ActionLogStatus" or "OutputsStatus" or
            "CanRefreshActionLog" or "CanRefreshOutputs" or "CanReadEarlierActionLog" or "CanReadEarlierOutputs" or "TaskHistoryDetails";
    }

    private string HistoryStatus(TaskHistoryPanel panel, string label) =>
        !HasTaskEventHistory ? ReferenceEquals(panel, _outputs) ? "Tool results are unavailable for this task." : "Action Log is unavailable for this task."
        : panel.Pending ? "Loading saved " + label.ToLowerInvariant() + "…"
        : IsHistoryPublished(panel) || panel.Failed ? panel.Status
        : "Select this view to read its saved records.";

    private string HistoryDetails(TaskHistoryPanel panel, string label) => !IsHistoryPublished(panel) || panel.Page is not { } page
        ? label + ": no current history observation."
        : $"{label}: task {page.Task.Snapshot.TaskId:D}; run {page.Task.Snapshot.ExecutionId:D}; context {page.Task.ContextId:D}; observed task revision {page.Task.Snapshot.PersistenceRevision}.\n" +
          $"{page.Rows.Count} records; {(page.IsLatestPage ? "latest page" : "earlier page")}; older records {(page.Next is null ? "not reported" : "available")}.\n" +
          string.Join("\n", page.Rows.Select(row => $"Sequence {row.Sequence}; event {row.Event.EventId:D}; action {row.Event.ActionId:D}; {row.Event.Timestamp:O}."));

    private bool IsHistoryPublished(TaskHistoryPanel panel) =>
        !panel.Pending && IsCurrent(panel.PublishedGeneration);

    private IReadOnlyList<IReadOnlyDictionary<string, object?>> HistoryRows(TaskHistoryPanel panel) =>
        IsHistoryPublished(panel) ? panel.Rows : [];

    private void WithholdTaskHistoryPublications()
    {
        _v10ActionLogView = null;
        _actionLog.PublishedGeneration = _outputs.PublishedGeneration = -1;
        _actionLog.Failed = _outputs.Failed = false;
        _actionLog.Status = _outputs.Status = "";
    }

    private Task WithholdTaskHistoryForActivationAsync(DesktopOriginalWorkLifetime.Original original, long generation)
    {
        var retained = _actionLog.Page is not null || _outputs.Page is not null ||
            _actionLog.Rows.Count != 0 || _outputs.Rows.Count != 0;
        // Keep observed pages privately for a later authorized read, but never let a
        // failed reactivation leave the earlier principal's published history mounted.
        if (!retained) { WithholdTaskHistoryPublications(); return Task.CompletedTask; }
        if (Dispatcher.UIThread.CheckAccess())
        {
            original.DemandPublication(); DemandCurrent(generation);
            WithholdTaskHistoryPublications(); NotifyOriginal(original, generation);
            return Task.CompletedTask;
        }
        return PublishTaskHistoryAsync(original, generation, WithholdTaskHistoryPublications);
    }

    private ValueTask DispatchTaskHistoryAsync(string command, CancellationToken callerToken)
    {
        var panel = HistoryPanel(command) ?? throw new InvalidOperationException("Unknown task history view.");
        var results = ReferenceEquals(panel, _outputs);
        var load = command.StartsWith("task.load-", StringComparison.Ordinal);
        var older = command.StartsWith("task.earlier-", StringComparison.Ordinal);
        TaskCompletionSource start;
        Task actual;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _viewCloseLease is not null)
                throw new InvalidOperationException("This task history read is unavailable.");
            if (load && panel.Pending)
                return new(panel.Read ?? throw new InvalidOperationException("The original pending history read was not published."));
            if (load && !HasTaskEventHistory)
                return ValueTask.CompletedTask;
            if (panel.Pending) throw new InvalidOperationException("This task history read is already pending.");
            var cursor = older ? panel.Page?.Next : null;
            if (older && cursor is null) throw new InvalidOperationException("No earlier event page was observed.");
            var cached = load ? panel.Page : null;
            var cachedRows = panel.Rows;
            var selected = cached?.Task.Selection ?? (older ? panel.Page!.Task.Selection : _selection);
            var captured = _observation?.Snapshot;
            var generation = _generation;
            start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // Publish the SAME owned driver and pending state before any source or UI
            // callback. The private start gate opens only after this lock is released.
            actual = _work.RunAsync(original => ReadTaskHistoryAsync(original, panel, results,
                captured, selected, cursor, cached, cachedRows, generation, callerToken, start.Task));
            panel.Read = actual;
            panel.Pending = true;
        }
        start.SetResult();
        return new(actual);
    }

    private async Task ReadTaskHistoryAsync(DesktopOriginalWorkLifetime.Original original,
        TaskHistoryPanel panel, bool results, TaskExecutionSnapshot? captured, TaskContextSelection? selected,
        TaskContextEventCursor? cursor, TaskContextEventPage? cached,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> cachedRows,
        long generation, CancellationToken callerToken, Task start)
    {
        await start.ConfigureAwait(false);
        original.BindPublicationGuard(() => IsCurrent(generation));
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, callerToken);
        try
        {
            await PublishTaskHistoryAsync(original, generation, () =>
            {
                // Both detail sections share this task principal. Revalidation of one
                // view must not leave its sibling's old public observation available.
                WithholdTaskHistoryPublications();
                if (cached is null) { panel.Page = null; panel.Rows = []; }
            }).ConfigureAwait(false);
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            if (_source.HasTaskEventHistory && captured?.OwnerBinding is not null)
            {
                if (selected is null)
                {
                    var context = await original.AwaitAsync(InvokeOriginalSource(() =>
                        _source.ReadTaskAsync(captured.TaskId, scope.Token, OwnNestedOriginalSource))).ConfigureAwait(false);
                    selected = context.Selection;
                }
                if (selected.TaskId != captured.TaskId || selected.ExecutionId != captured.ExecutionId || selected.ContextId != captured.ContextId)
                    throw new UnauthorizedAccessException("The selected task history changed its exact Task/Run/context.");
                TaskContextEventPage page;
                if (cached is not null)
                {
                    // Reuse event data only after a fresh exact selection read. Cached
                    // snapshots and an earlier actor observation cannot grant this display.
                    var authorized = await original.AwaitAsync(InvokeOriginalSource(() =>
                        _source.ReadSelectionAsync(selected, scope.Token, OwnNestedOriginalSource))).ConfigureAwait(false);
                    page = cached with { Task = authorized };
                }
                else
                    page = await original.AwaitAsync(InvokeOriginalSource(() =>
                        _source.ReadSelectedTaskEventsAsync(selected, results ? TaskExecutionEventFilter.ToolResults : TaskExecutionEventFilter.AllEvents,
                            results ? 20 : 40, cursor, scope.Token, OwnNestedOriginalSource))).ConfigureAwait(false);
                if (page.Task.Snapshot.TaskId != captured.TaskId || page.Task.Snapshot.ExecutionId != captured.ExecutionId || page.Task.ContextId != captured.ContextId)
                    throw new InvalidDataException("The task-history source returned a different original task.");
                var canonicalActionLog = await SyncV10ActionLogAsync(original, page, results, scope.Token).ConfigureAwait(false);
                var rows = cached is not null ? cachedRows
                    : Array.AsReadOnly(page.Rows.Select(row => ProjectHistoryRow(row.Event)).ToArray());
                await PublishTaskHistoryAsync(original, generation, () =>
                {
                    panel.Page = page; panel.Rows = rows; panel.PublishedGeneration = generation; panel.Failed = false;
                    if (!results) _v10ActionLogView = canonicalActionLog;
                    panel.Status = page.Rows.Count == 0
                        ? !page.IsLatestPage ? "No older saved records are available."
                            : results ? "No saved tool results are recorded for this task." : "No saved execution events are recorded for this task."
                        : $"{(page.IsLatestPage ? "Latest" : "Earlier")} saved {(results ? "tool results" : "events")} · {page.Rows.Count} records";
                }).ConfigureAwait(false);
            }
        }
        catch (Exception failure)
        {
            original.Retain(failure);
            if (IsCurrent(generation))
                try
                {
                    await PublishTaskHistoryAsync(original, generation, () =>
                    {
                        WithholdTaskHistoryPublications();
                        panel.Page = null; panel.Rows = []; panel.Failed = true;
                        panel.Status = (results ? "Tool results" : "Action Log") + " could not be loaded. Try Refresh.";
                    }).ConfigureAwait(false);
                }
                catch (Exception publication) { original.Retain(publication); }
        }
        finally
        {
            lock (_gate) panel.Pending = false;
            if (IsCurrent(generation))
                try { await PublishTaskHistoryAsync(original, generation, () => { }).ConfigureAwait(false); }
                catch (Exception publication) { original.Retain(publication); }
        }
        original.ThrowRetained();
    }

    private Task PublishTaskHistoryAsync(DesktopOriginalWorkLifetime.Original original, long generation, Action change) =>
        original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            // A completed read remains joined when this view is withdrawn. Only the
            // obsolete presentation is skipped; source and observer failures stay retained.
            if (!original.IsPublicationCurrent || !IsCurrent(generation)) return;
            change(); NotifyOriginal(original, generation);
        }).GetTask());

    private static IReadOnlyDictionary<string, object?> ProjectHistoryRow(ExecutionEvent entry) => new Dictionary<string, object?>
    {
        ["Id"] = entry.EventId.ToString("D"),
        ["Title"] = entry.Name,
        ["Metadata"] = $"{entry.Timestamp:dd MMM yyyy HH:mm zzz} · {entry.ComponentId ?? entry.Origin.ToString()}",
        ["State"] = entry.Status switch
        {
            ExecutionActionStatus.UserActionRequired => "Action required",
            ExecutionActionStatus.PendingSafeBoundary => "Waiting for a safe boundary",
            ExecutionActionStatus.Cancelled => "Stopped",
            _ => entry.Status.ToString()
        },
        ["Detail"] = entry.SafeDetail ?? entry.SafeReasoningSummary ?? "",
        ["HasDetail"] = !string.IsNullOrWhiteSpace(entry.SafeDetail ?? entry.SafeReasoningSummary),
        ["Failure"] = entry.Failure is { } failure ? failure.Title + ": " + failure.Message : "",
        ["HasFailure"] = entry.Failure is not null
    };
}
