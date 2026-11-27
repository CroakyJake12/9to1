using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatConversationHeaderBindings
{
    private Func<TaskExecutionSnapshot?>? _readScopedTask;
    private TaskExecutionSnapshot? _toolTask;
    private IReadOnlyList<Dictionary<string, object?>> _planRows = [], _delegatedRows = [];
    private bool _toolsHorizontal, _summaryPinned, _toolPanelFocusRequested;
    internal string? PanelKey => _panel;
    internal string ToolBubble => _panel is "pinned" ? "pinned" : _panel is "options" ? "options" : "advanced";
    internal Func<ValueTask>? OpenConversationOptions { get; set; }
    internal event EventHandler? ConversationOptionsDismissed;
    internal Func<TaskExecutionSnapshot, ValueTask>? OpenTaskWorkspace { get; set; }
    internal bool CanOpenTaskWorkspace => OpenTaskWorkspace is not null;

    internal void BindScopedTaskSummary(Func<TaskExecutionSnapshot?> source)
    {
        _readScopedTask = source;
        RefreshScopedTaskSummary();
    }

    internal void RefreshScopedTaskSummary(bool notify = true)
    {
        if (_retired) return;
        var task = _readScopedTask?.Invoke();
        if (ReferenceEquals(task, _toolTask) || task is not null && _toolTask is not null &&
            task.TaskId == _toolTask.TaskId && task.ExecutionId == _toolTask.ExecutionId &&
            task.PersistenceRevision == _toolTask.PersistenceRevision && task.State == _toolTask.State) return;
        _toolTask = task;
        var plan = task?.Plan ?? [];
        var ordinals = plan.Select((node, index) => (node.ActionId, Number: index + 1))
            .GroupBy(item => item.ActionId).ToDictionary(group => group.Key, group => group.First().Number);
        _planRows = plan.Select((node, index) => new Dictionary<string, object?>
        {
            ["Id"] = node.ActionId, ["Title"] = node.Summary, ["Number"] = index + 1,
            ["State"] = PlanState(node.State),
            ["Dependency"] = node.ParentActionId is { } parent
                ? ordinals.TryGetValue(parent, out var number) ? $"Step {number} → Step {index + 1}" : "Parent step is outside this recorded plan."
                : "No recorded parent step"
        }).ToArray();
        _delegatedRows = (task?.Delegations ?? []).Select(item => new Dictionary<string, object?>
        {
            ["Id"] = item.Id, ["Title"] = item.PromptSummary,
            ["State"] = item.ObservedChildState is { } state ? TaskState(state) : item.State switch
            {
                TaskRunDelegationState.IntentAcknowledged => "Requested",
                TaskRunDelegationState.ChildLinked => "Linked",
                TaskRunDelegationState.ChildCompleted => "Completed",
                _ => "State unavailable"
            }
        }).ToArray();
        if (notify) Refresh();
    }

    internal void SetToolsGeometry(double width, double height)
    {
        var horizontal = width < 620 || height < 150;
        if (_toolsHorizontal == horizontal) return;
        _toolsHorizontal = horizontal;
        Refresh();
    }

    internal void ObserveConversationOptions(bool open)
    {
        if (_retired) return;
        if (open && _panel != "options") { _panel = "options"; Refresh(); }
        else if (!open && _panel == "options") { _panel = null; Refresh(); }
    }

    internal void ResumePinnedSummary()
    {
        if (_retired || !_summaryPinned || _panel is not null) return;
        _panel = "pinned";
        _toolPanelFocusRequested = false;
        RefreshScopedTaskSummary(false);
        Refresh();
    }

    internal bool ConsumeToolPanelFocusRequest()
    {
        var requested = _toolPanelFocusRequested;
        _toolPanelFocusRequested = false;
        return requested;
    }

    internal void DismissToolPanel(bool restoreFocus)
    {
        var previous = ToolBubble;
        var options = _panel == "options";
        _panel = null;
        _toolPanelFocusRequested = false;
        Refresh();
        if (options) ConversationOptionsDismissed?.Invoke(this, EventArgs.Empty);
        if (restoreFocus) RestoreFocusRequested?.Invoke(this, previous);
    }

    private object? ToolValue(string path) => path switch
    {
        "Tools.Columns" => _toolsHorizontal ? "Auto Auto Auto" : "Auto",
        "Tools.Rows" => _toolsHorizontal ? "Auto" : "Auto Auto Auto",
        "Tools.OptionsColumn" => _toolsHorizontal ? 1 : 0,
        "Tools.AdvancedColumn" => _toolsHorizontal ? 2 : 0,
        "Tools.OptionsRow" => _toolsHorizontal ? 0 : 1,
        "Tools.AdvancedRow" => _toolsHorizontal ? 0 : 2,
        "Tools.BubbleSize" => _toolsHorizontal ? 36 : 40,
        "Tools.PinnedSelected" => _panel == "pinned",
        "Tools.OptionsSelected" => _panel == "options",
        "Tools.AdvancedSelected" => _panel is "advanced" or "graph" or "work" or "summary" or "delegated" or "outputs",
        "Tools.PinnedVisible" => _panel == "pinned",
        "Tools.AdvancedVisible" => _panel == "advanced",
        "Tools.GraphVisible" => _panel == "graph",
        "Tools.DelegatedVisible" => _panel == "delegated",
        "Tools.OutputsVisible" => _panel == "outputs",
        "Tools.ShowBack" => _panel is "graph" or "work" or "summary" or "delegated" or "outputs",
        "Tools.PanelTitle" => _panel switch
        {
            "pinned" => "Pinned Summary", "options" => "Conversation Options", "graph" => "Action graph",
            "work" => "Recorded work", "summary" => "Saved context summaries", "delegated" => "Delegated work",
            "outputs" => "Outputs", _ => "Advanced Options"
        },
        "Tools.SummaryTitle" => _toolTask?.PromptSummary ?? _title,
        "Tools.SummaryPinned" => _summaryPinned,
        "Tools.PinLabel" => _summaryPinned ? "Unpin" : "Pin",
        "Tools.PinAccessibleName" => _summaryPinned ? "Unpin summary" : "Keep summary open when returning to a conversation",
        "Tools.HasTask" => _toolTask is not null,
        "Tools.HasPlan" => _planRows.Count > 0,
        "Tools.NoPlan" => _planRows.Count == 0,
        "Tools.PlanRows" => _planRows,
        "Tools.DelegatedRows" => _delegatedRows,
        "Tools.NoDelegated" => _delegatedRows.Count == 0,
        "Tools.CanOpenTaskWorkspace" => CanOpenTaskWorkspace && _toolTask is not null,
        "Tools.OutputsNote" => _toolTask is null
            ? "No task output is linked to this conversation."
            : "Output references remain available in their originating messages.",
        _ => null
    };

    private static string PlanState(TaskPlanNodeState state) => state switch
    {
        TaskPlanNodeState.Pending => "Pending", TaskPlanNodeState.Running => "Recorded: running",
        TaskPlanNodeState.Completed => "Completed", TaskPlanNodeState.Failed => "Failed",
        TaskPlanNodeState.Superseded => "Replaced", TaskPlanNodeState.Cancelled => "Stopped",
        TaskPlanNodeState.WaitingSafeBoundary => "Waiting", TaskPlanNodeState.RequiresReexecution => "Needs re-execution", _ => state.ToString()
    };
    private static string TaskState(TaskExecutionLifecycle state) => state switch
    {
        TaskExecutionLifecycle.Completed => "Completed", TaskExecutionLifecycle.Cancelled => "Stopped",
        TaskExecutionLifecycle.Failed => "Failed", TaskExecutionLifecycle.Suspended => "Suspended",
        TaskExecutionLifecycle.Blocked => "Blocked", TaskExecutionLifecycle.WaitingSafeBoundary => "Waiting",
        TaskExecutionLifecycle.Running => "Recorded as running", _ => "State unavailable"
    };

    private bool IsToolActionAvailable(string command) => command switch
    {
        "chat.tools.pinned" or "chat.tools.options" or "chat.tools.advanced" or "chat.tools.graph" or
        "chat.tools.back" or "chat.tools.close" or "chat.tools.pin" or "chat.tools.delegated" or "chat.tools.outputs" => true,
        "chat.tools.task-workspace" => CanOpenTaskWorkspace && _toolTask is not null,
        _ => false
    };

    private async ValueTask<bool> DispatchToolActionAsync(string command)
    {
        var previous = _panel;
        switch (command)
        {
            case "chat.tools.pinned": _panel = _panel == "pinned" ? null : "pinned"; break;
            case "chat.tools.options": _panel = _panel == "options" ? null : "options"; break;
            case "chat.tools.advanced": _panel = _panel == "advanced" ? null : "advanced"; break;
            case "chat.tools.graph": _panel = "graph"; break;
            case "chat.tools.back": _panel = "advanced"; break;
            case "chat.tools.delegated": _panel = "delegated"; break;
            case "chat.tools.outputs": _panel = "outputs"; break;
            case "chat.tools.close": DismissToolPanel(true); return true;
            case "chat.tools.pin": _summaryPinned = !_summaryPinned; break;
            case "chat.tools.task-workspace" when OpenTaskWorkspace is { } openTask:
                var current = _readScopedTask?.Invoke();
                if (current is null || _toolTask is null || current.TaskId != _toolTask.TaskId ||
                    current.ExecutionId != _toolTask.ExecutionId || current.ContextId != _toolTask.ContextId)
                    throw new InvalidOperationException("The linked task changed. Reopen its current controls.");
                await openTask(current);
                return true;
            default: return false;
        }
        // The old options owner closes before a replacement card can be published.
        if (previous == "options" && _panel != "options")
        {
            try { ConversationOptionsDismissed?.Invoke(this, EventArgs.Empty); }
            catch { _panel = previous; Refresh(); throw; }
        }
        _toolPanelFocusRequested = previous != _panel && _panel is not null and not "options";
        RefreshScopedTaskSummary(false);
        Refresh();
        if (_panel == "options" && OpenConversationOptions is { } open) await open();
        return true;
    }
}
