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
        internal string Status = "";
        internal TaskContextEventPage? Page;
        internal IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows = [];
    }

    private readonly TaskHistoryPanel _actionLog = new(), _outputs = new();

    private TaskHistoryPanel? HistoryPanel(string command) => command switch
    {
        "task.inspect-action-log" or "task.earlier-action-log" => _actionLog,
        "task.inspect-outputs" or "task.earlier-outputs" => _outputs,
        _ => null
    };
    private bool HasTaskEventHistory => _source.HasTaskEventHistory && _observation?.Snapshot?.OwnerBinding is not null;
    private bool IsTaskHistoryActionAvailable(string command)
    {
        var panel = HistoryPanel(command);
        return panel is not null && !panel.Pending &&
            (!command.StartsWith("task.earlier-", StringComparison.Ordinal) || panel.Page?.Next is not null);
    }

    private bool TryGetTaskHistoryValue(string path, out object? value)
    {
        value = path switch
        {
            "HasTaskEventHistory" => HasTaskEventHistory,
            "ActionLogRows" => _actionLog.Rows,
            "OutputsRows" => _outputs.Rows,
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
        : panel.Status.Length == 0 ? "Select this view to read its saved records." : panel.Status;

    private static string HistoryDetails(TaskHistoryPanel panel, string label) => panel.Page is not { } page
        ? label + ": no event page has been read."
        : $"{label}: task {page.Task.Snapshot.TaskId:D}; run {page.Task.Snapshot.ExecutionId:D}; context {page.Task.ContextId:D}; observed task revision {page.Task.Snapshot.PersistenceRevision}.\n" +
          $"{page.Rows.Count} records; {(page.IsLatestPage ? "latest page" : "earlier page")}; older records {(page.Next is null ? "not reported" : "available")}.\n" +
          string.Join("\n", page.Rows.Select(row => $"Sequence {row.Sequence}; event {row.Event.EventId:D}; action {row.Event.ActionId:D}; {row.Event.Timestamp:O}."));

    private ValueTask DispatchTaskHistoryAsync(string command, CancellationToken callerToken)
    {
        var panel = HistoryPanel(command) ?? throw new InvalidOperationException("Unknown task history view.");
        var results = ReferenceEquals(panel, _outputs);
        var older = command.StartsWith("task.earlier-", StringComparison.Ordinal);
        TaskContextEventCursor? cursor;
        TaskContextSelection? selected;
        TaskExecutionSnapshot? captured;
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || panel.Pending) throw new InvalidOperationException("This task history read is unavailable.");
            cursor = older ? panel.Page?.Next : null;
            if (older && cursor is null) throw new InvalidOperationException("No earlier event page was observed.");
            selected = older ? panel.Page!.Task.Selection : _selection;
            captured = _observation?.Snapshot;
            generation = _generation;
            panel.Pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                using var scope = CancellationTokenSource.CreateLinkedTokenSource(original.Token, callerToken);
                try
                {
                    await PublishTaskHistoryAsync(original, generation, () =>
                    {
                        panel.Page = null; panel.Rows = []; panel.Status = "";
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
                        var page = await original.AwaitAsync(InvokeOriginalSource(() =>
                            _source.ReadSelectedTaskEventsAsync(selected, results ? TaskExecutionEventFilter.ToolResults : TaskExecutionEventFilter.AllEvents,
                                results ? 20 : 40, cursor, scope.Token, OwnNestedOriginalSource))).ConfigureAwait(false);
                        if (page.Task.Snapshot.TaskId != captured.TaskId || page.Task.Snapshot.ExecutionId != captured.ExecutionId || page.Task.ContextId != captured.ContextId)
                            throw new InvalidDataException("The task-history source returned a different original task.");
                        var rows = page.Rows.Select(row => ProjectHistoryRow(row.Event)).ToArray();
                        await PublishTaskHistoryAsync(original, generation, () =>
                        {
                            panel.Page = page; panel.Rows = Array.AsReadOnly(rows);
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
                                panel.Page = null; panel.Rows = [];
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
            }));
        }
        catch
        {
            lock (_gate) panel.Pending = false;
            throw;
        }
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
