using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatConversationHeaderBindings
{
    private Func<TaskExecutionSnapshot?>? _readScopedTask;
    private TaskExecutionSnapshot? _toolTask;
    private IReadOnlyList<Dictionary<string, object?>> _planRows = [], _delegatedRows = [];
    private ChatActionGraphProjection _actionGraph = ChatActionGraphProjection.Empty;
    private ChatActionGraphPalette? _graphPalette;
    private ChatActionGraphImage? _graphImage;
    private double _graphWidth = 300, _graphScale = 1;
    private bool _summaryPinned, _toolPanelFocusRequested;
    internal string? PanelKey => _panel;
    internal string ToolBubble => _panel is "pinned" ? "pinned" : _panel is "options" ? "options" : "advanced";
    internal Func<ValueTask>? OpenConversationOptions { get; set; }
    internal Func<ValueTask>? OpenOwnerDetails { get; set; }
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
            task.ContextId == _toolTask.ContextId &&
            task.PersistenceRevision == _toolTask.PersistenceRevision && task.State == _toolTask.State) return;
        _toolTask = task;
        _actionGraph = ChatActionGraphProjection.Create(task);
        _graphImage = null;
        _planRows = _actionGraph.Steps.Select(node => new Dictionary<string, object?>
        {
            ["Id"] = node.ActionId, ["Key"] = node.Key, ["Title"] = node.Title, ["Number"] = node.Number,
            ["GraphLabel"] = node.Label, ["State"] = node.State, ["Dependency"] = node.Relationship,
            ["Diagnostic"] = node.Diagnostic, ["HasDiagnostic"] = node.Diagnostic.Length > 0,
            ["AccessibleName"] = node.AccessibleName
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

    internal void SetGraphRenderingContext(ChatActionGraphPalette? palette, double width, double scale)
    {
        if (_retired) return;
        width = double.IsFinite(width) && width > 0 ? Math.Round(width, 2) : 300;
        scale = double.IsFinite(scale) && scale > 0 ? scale : 1;
        if (Equals(_graphPalette, palette) && _graphWidth == width && _graphScale == scale) return;
        _graphPalette = palette; _graphWidth = width; _graphScale = scale;
        _graphImage = null;
        // Rendering changes do not alter panel selection, its focus request or the
        // canonical records. The retained CUI Image receives a new vector source.
        Refresh();
    }

    private object GraphImage => _panel == "graph" && _actionGraph.Steps.Count > 0 && _graphPalette is { } palette
        ? _graphImage ??= _actionGraph.Draw(palette, _graphWidth, _graphScale)
        : ChatActionGraphImage.Empty;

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

    private bool _showToolLabels;
    internal double ToolsWidth => _showToolLabels ? 260 : 124;

    internal void FitToolLabels(double width)
    {
        var show = width >= 600;
        if (show == _showToolLabels) return;
        _showToolLabels = show;
        Refresh();
    }

    private object? ToolValue(string path) => path switch
    {
        "Tools.Columns" => "Auto Auto Auto",
        "Tools.Rows" => "Auto",
        "Tools.OptionsColumn" => 1,
        "Tools.AdvancedColumn" => 2,
        "Tools.OptionsRow" => 0,
        "Tools.AdvancedRow" => 0,
        "Tools.BubbleSize" => 36,
        "Tools.ShowLabels" => _showToolLabels,
        "Tools.SummaryWidth" => _showToolLabels ? 110 : 36,
        "Tools.OptionsWidth" => _showToolLabels ? 98 : 36,
        "Tools.PinnedSelected" => _panel == "pinned",
        "Tools.OptionsSelected" => _panel == "options",
        "Tools.AdvancedSelected" => _panel is "advanced" or "graph" or "work" or "summary" or "delegated" or "outputs",
        "Tools.PinnedVisible" => _panel == "pinned",
        "Tools.AdvancedVisible" => _panel == "advanced",
        "Tools.GraphVisible" => _panel == "graph",
        "Tools.HasGraph" => _actionGraph.Steps.Count > 0 && _graphPalette is not null,
        "Tools.GraphImage" => GraphImage,
        "Tools.GraphHeight" => _actionGraph.Height,
        "Tools.GraphDescription" => $"Recorded parent links for {_toolTask?.PromptSummary ?? _title}. " +
            $"{_actionGraph.Steps.Count} steps and {_actionGraph.Links.Count} links. Full step descriptions and link notes follow.",
        "Tools.GraphEmptyMessage" => _toolTask is null
            ? "No task is linked to this conversation. No action graph is recorded here."
            : "This task has no recorded plan steps or parent links yet.",
        "Tools.GraphRenderUnavailable" => _actionGraph.Steps.Count > 0 && _graphPalette is null,
        "Tools.GraphHasProblems" => _actionGraph.ProblemCount > 0,
        "Tools.GraphProblemSummary" => $"{_actionGraph.ProblemCount} recorded steps have unavailable or invalid parent links. Their details are retained below.",
        "Tools.DelegatedVisible" => _panel == "delegated",
        "Tools.OutputsVisible" => _panel == "outputs",
        "Tools.ShowBack" => _panel is "graph" or "work" or "summary" or "delegated" or "outputs",
        "Tools.PanelTitle" => _panel switch
        {
            "pinned" => "Pinned summary", "options" => "Conversation options", "graph" => "Action graph",
            "work" => "Recorded work", "summary" => "Saved context summaries", "delegated" => "Delegated work",
            "outputs" => "Outputs", _ => "More options"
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
            case "chat.tools.options" when OpenOwnerDetails is { } details:
                DismissToolPanel(false);
                await details();
                return true;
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
