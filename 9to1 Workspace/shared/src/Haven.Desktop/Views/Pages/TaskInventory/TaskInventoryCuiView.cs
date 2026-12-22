using System.ComponentModel;
using System.Globalization;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.TaskInventory;

/// <summary>Renders authored TaskInventory.cui through the real CUI scene host.
/// Task list rows, read-only filters, persisted Spaces workbenches and scheduled
/// next-check state are owned by canonical ITaskInventoryService.</summary>
internal sealed class TaskInventoryCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10TaskInventoryService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _taskId = "task-1", _taskTitle = "Synthetic document review", _objectiveSummary = "Review the synthetic document", _responsibleAgent = "agent-writer", _currentState = "in_progress", _executionLocation = "spaces", _latestActivity = "Synthetic checkpoint saved", _workbenchId = "", _scheduledWork = "false", _nextCheck = "";
    private string _goalId = "goal-1", _goalObjective = "Review synthetic document", _completionConditions = "draft reviewed,feedback captured", _goalState = "active", _goalControl = "automatic";
    private string _planStepsSpec = "step-1|1|Draft review plan|completed||true|; step-2|2|Capture feedback|in_progress|step-1|true|";
    private string _questionsSpec = "q-1|Which synthetic section needs revision?|answered|Section 2";
    private string _historySpec = "h-1|activity|Started synthetic review";
    private string _checkpointsSpec = "cp-1|rev-1|Synthetic checkpoint saved";
    private string _outputsSpec = "out-1|Synthetic review card|review|synthetic://outputs/review-1|ready|v1";
    private string _search = "", _stateFilter = "", _openTaskId = "task-1";
    private string _status = "Synthetic-only task inventory. Search and state filters are read-only and no real task or schedule is changed.";
    private string _registerMessage = "No task registered yet.", _listMessage = "No task list loaded yet.", _workbenchMessage = "No Spaces workbench opened yet.";

    public TaskInventoryCuiView(V10TaskInventoryService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(TaskInventoryCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.TaskInventory.Manage.cui")
                ?? throw new InvalidDataException("The authored task-inventory CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "TaskInventory.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("manage.task-inventory", "Manage task inventory", "Manage", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Task inventory unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Manage task inventory (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string TaskId { get => _taskId; set { _taskId = value; Notify(); } }
    public string TaskTitle { get => _taskTitle; set { _taskTitle = value; Notify(); } }
    public string ObjectiveSummary { get => _objectiveSummary; set { _objectiveSummary = value; Notify(); } }
    public string ResponsibleAgent { get => _responsibleAgent; set { _responsibleAgent = value; Notify(); } }
    public string CurrentState { get => _currentState; set { _currentState = value; Notify(); } }
    public string ExecutionLocation { get => _executionLocation; set { _executionLocation = value; Notify(); } }
    public string LatestActivity { get => _latestActivity; set { _latestActivity = value; Notify(); } }
    public string WorkbenchId { get => _workbenchId; set { _workbenchId = value; Notify(); } }
    public string ScheduledWork { get => _scheduledWork; set { _scheduledWork = value; Notify(); } }
    public string NextCheck { get => _nextCheck; set { _nextCheck = value; Notify(); } }
    public string GoalId { get => _goalId; set { _goalId = value; Notify(); } }
    public string GoalObjective { get => _goalObjective; set { _goalObjective = value; Notify(); } }
    public string CompletionConditions { get => _completionConditions; set { _completionConditions = value; Notify(); } }
    public string GoalState { get => _goalState; set { _goalState = value; Notify(); } }
    public string GoalControl { get => _goalControl; set { _goalControl = value; Notify(); } }
    public string PlanStepsSpec { get => _planStepsSpec; set { _planStepsSpec = value; Notify(); } }
    public string QuestionsSpec { get => _questionsSpec; set { _questionsSpec = value; Notify(); } }
    public string HistorySpec { get => _historySpec; set { _historySpec = value; Notify(); } }
    public string CheckpointsSpec { get => _checkpointsSpec; set { _checkpointsSpec = value; Notify(); } }
    public string OutputsSpec { get => _outputsSpec; set { _outputsSpec = value; Notify(); } }
    public string Search { get => _search; set { _search = value; Notify(); } }
    public string StateFilter { get => _stateFilter; set { _stateFilter = value; Notify(); } }
    public string OpenTaskId { get => _openTaskId; set { _openTaskId = value; Notify(); } }
    public string RegisterMessage { get => _registerMessage; private set { _registerMessage = value; Notify(); } }
    public string ListMessage { get => _listMessage; private set { _listMessage = value; Notify(); } }
    public string WorkbenchMessage { get => _workbenchMessage; private set { _workbenchMessage = value; Notify(); } }
    public bool CanRegister => _service is not null && NotBlank(TaskId, TaskTitle, ObjectiveSummary, ResponsibleAgent, CurrentState, ExecutionLocation, LatestActivity, GoalId, GoalObjective, GoalState, CompletionConditions, PlanStepsSpec);
    public bool CanList => _service is not null;
    public bool CanOpen => _service is not null && OpenTaskId.Trim().Length > 0;

    private static bool NotBlank(params string[] values) => values.All(value => value.Trim().Length > 0);

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Tasks.TaskId": TaskId = text; return true;
            case "Tasks.TaskTitle": TaskTitle = text; return true;
            case "Tasks.ObjectiveSummary": ObjectiveSummary = text; return true;
            case "Tasks.ResponsibleAgent": ResponsibleAgent = text; return true;
            case "Tasks.CurrentState": CurrentState = text; return true;
            case "Tasks.ExecutionLocation": ExecutionLocation = text; return true;
            case "Tasks.LatestActivity": LatestActivity = text; return true;
            case "Tasks.WorkbenchId": WorkbenchId = text; return true;
            case "Tasks.ScheduledWork": ScheduledWork = text; return true;
            case "Tasks.NextCheck": NextCheck = text; return true;
            case "Tasks.GoalId": GoalId = text; return true;
            case "Tasks.GoalObjective": GoalObjective = text; return true;
            case "Tasks.CompletionConditions": CompletionConditions = text; return true;
            case "Tasks.GoalState": GoalState = text; return true;
            case "Tasks.GoalControl": GoalControl = text; return true;
            case "Tasks.PlanStepsSpec": PlanStepsSpec = text; return true;
            case "Tasks.QuestionsSpec": QuestionsSpec = text; return true;
            case "Tasks.HistorySpec": HistorySpec = text; return true;
            case "Tasks.CheckpointsSpec": CheckpointsSpec = text; return true;
            case "Tasks.OutputsSpec": OutputsSpec = text; return true;
            case "Tasks.Search": Search = text; return true;
            case "Tasks.StateFilter": StateFilter = text; return true;
            case "Tasks.OpenTaskId": OpenTaskId = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Tasks.PanelOpen" => PanelOpen,
            "Tasks.Title" => Title,
            "Tasks.Status" => Status,
            "Tasks.TaskId" => TaskId,
            "Tasks.TaskTitle" => TaskTitle,
            "Tasks.ObjectiveSummary" => ObjectiveSummary,
            "Tasks.ResponsibleAgent" => ResponsibleAgent,
            "Tasks.CurrentState" => CurrentState,
            "Tasks.ExecutionLocation" => ExecutionLocation,
            "Tasks.LatestActivity" => LatestActivity,
            "Tasks.WorkbenchId" => WorkbenchId,
            "Tasks.ScheduledWork" => ScheduledWork,
            "Tasks.NextCheck" => NextCheck,
            "Tasks.GoalId" => GoalId,
            "Tasks.GoalObjective" => GoalObjective,
            "Tasks.CompletionConditions" => CompletionConditions,
            "Tasks.GoalState" => GoalState,
            "Tasks.GoalControl" => GoalControl,
            "Tasks.PlanStepsSpec" => PlanStepsSpec,
            "Tasks.QuestionsSpec" => QuestionsSpec,
            "Tasks.HistorySpec" => HistorySpec,
            "Tasks.CheckpointsSpec" => CheckpointsSpec,
            "Tasks.OutputsSpec" => OutputsSpec,
            "Tasks.Search" => Search,
            "Tasks.StateFilter" => StateFilter,
            "Tasks.OpenTaskId" => OpenTaskId,
            "Tasks.RegisterMessage" => RegisterMessage,
            "Tasks.ListMessage" => ListMessage,
            "Tasks.WorkbenchMessage" => WorkbenchMessage,
            "Tasks.CanRegister" => CanRegister,
            "Tasks.CanList" => CanList,
            "Tasks.CanOpen" => CanOpen,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "tasks.toggle" or "tasks.close" => true,
        "tasks.register" => CanRegister,
        "tasks.list" => CanList,
        "tasks.open" => CanOpen,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical task-inventory service is not bound."; return; }
        try
        {
            if (command == "tasks.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "tasks.close") { PanelOpen = false; return; }
            if (command == "tasks.register")
            {
                var scheduled = ParseBool(ScheduledWork, "Scheduled work");
                var goal = new TaskInventoryGoal(GoalId.Trim(), GoalObjective.Trim(), ParseList(CompletionConditions), GoalState.Trim(),
                    string.IsNullOrWhiteSpace(GoalControl) ? null : GoalControl.Trim());
                var row = await _service.RegisterAsync(new TaskInventoryRegisterRequest(
                    TaskId.Trim(), TaskTitle.Trim(), ObjectiveSummary.Trim(), ResponsibleAgent.Trim(), CurrentState.Trim(),
                    ExecutionLocation.Trim(), LatestActivity.Trim(), goal, ParsePlanSteps(PlanStepsSpec), ParseQuestions(QuestionsSpec),
                    ParseHistory(HistorySpec), ParseCheckpoints(CheckpointsSpec), ParseOutputs(OutputsSpec), scheduled,
                    string.IsNullOrWhiteSpace(NextCheck) ? null : NextCheck.Trim(),
                    string.IsNullOrWhiteSpace(WorkbenchId) ? null : WorkbenchId.Trim()), token);
                OpenTaskId = row.TaskId;
                RegisterMessage = FormatRow(row);
                Status = "Registered a synthetic task inventory record with its Spaces workbench Goal, Plan, questions, history, checkpoints and outputs.";
            }
            else if (command == "tasks.list")
            {
                var filter = new TaskInventoryFilter(
                    string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
                    string.IsNullOrWhiteSpace(StateFilter) ? null : StateFilter.Trim());
                var list = await _service.ListAsync(filter, token);
                ListMessage = FormatList(list);
                Status = "Listed owner-scoped synthetic task rows; search and state filters narrowed the view without changing any task.";
            }
            else if (command == "tasks.open")
            {
                var workbench = await _service.OpenAsync(OpenTaskId.Trim(), token);
                WorkbenchMessage = FormatWorkbench(workbench);
                Status = "Opened the task in the same synthetic Spaces workbench with Goal, Plan, questions, history, checkpoints and outputs.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private static string FormatRow(TaskInventoryRowView row) =>
        $"{row.TaskId} · {row.Title} · objective '{row.ObjectiveSummary}' · agent {row.ResponsibleAgent} · state {row.CurrentState} · location {row.ExecutionLocation} · latest {row.LatestActivity} · scheduled {row.IsScheduledWork} · next check {row.NextCheck ?? "none"} · workbench {row.WorkbenchId}";

    private static string FormatList(TaskInventoryListView list)
    {
        var rows = list.Tasks.Count == 0
            ? "  (no rows)"
            : string.Join("\n", list.Tasks.Select(row => "  - " + FormatRow(row)));
        return $"{list.Message}\nRows returning {list.ReturnedCount} of {list.TotalCount} · search {list.Search ?? "none"} · state filter {list.StateFilter ?? "none"}:\n{rows}";
    }

    private static string FormatWorkbench(TaskInventoryWorkbenchView wb)
    {
        var conditions = string.Join(", ", wb.Goal.CompletionConditions);
        var plan = string.Join("\n", wb.PlanSteps.Select(step =>
            $"  - {step.StepId} order {step.Order} · {step.Title} · {step.State} · dependencies [{string.Join(",", step.Dependencies)}] · action available {step.ActionAvailable} · waiting {step.WaitingReason ?? "none"}"));
        var questions = wb.Questions.Count == 0
            ? "  (none)"
            : string.Join("\n", wb.Questions.Select(q => $"  - {q.QuestionId} · {q.Prompt} · {q.State} · answer {q.Answer ?? "none"}"));
        var history = wb.History.Count == 0
            ? "  (none)"
            : string.Join("\n", wb.History.Select(h => $"  - {h.EntryId} · {h.Kind} · {h.Summary}"));
        var checkpoints = wb.Checkpoints.Count == 0
            ? "  (none)"
            : string.Join("\n", wb.Checkpoints.Select(c => $"  - {c.CheckpointId} · revision {c.Revision} · {c.Summary}"));
        var outputs = wb.Outputs.Count == 0
            ? "  (none)"
            : string.Join("\n", wb.Outputs.Select(o => $"  - {o.OutputId} · {o.Title} · {o.Kind} · {o.Reference} · {o.State} · version {o.Version ?? "none"}"));
        return $"{wb.TaskId} · {wb.Title} · state {wb.CurrentState} · agent {wb.ResponsibleAgent} · location {wb.ExecutionLocation} · latest {wb.LatestActivity} · scheduled {wb.IsScheduledWork} · next check {wb.NextCheck ?? "none"}\n" +
               $"Workbench {wb.WorkbenchId} · surface {wb.WorkbenchSurface}\n" +
               $"Goal {wb.Goal.GoalId} · '{wb.Goal.Objective}' · state {wb.Goal.State} · control {wb.Goal.Control ?? "none"} · completion conditions [{conditions}]\n" +
               $"Plan ({wb.PlanSteps.Count}):\n{plan}\n" +
               $"Questions ({wb.Questions.Count}):\n{questions}\n" +
               $"History ({wb.History.Count}):\n{history}\n" +
               $"Checkpoints ({wb.Checkpoints.Count}):\n{checkpoints}\n" +
               $"Outputs ({wb.Outputs.Count}):\n{outputs}\n" +
               $"Message: {wb.Message}";
    }

    private static string[] ParseList(string spec) =>
        spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string[]> Entries(string spec) =>
        string.IsNullOrWhiteSpace(spec)
            ? []
            : spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(entry => entry.Split('|', StringSplitOptions.TrimEntries));

    private static List<TaskInventoryPlanStep> ParsePlanSteps(string spec)
    {
        var steps = new List<TaskInventoryPlanStep>();
        foreach (var parts in Entries(spec))
        {
            if (parts.Length < 6) throw new FormatException("Each Plan step must be id|order|title|state|dependencies|actionAvailable|waitingReason.");
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var order))
                throw new FormatException("Plan step order must be an integer.");
            steps.Add(new TaskInventoryPlanStep(parts[0], order, parts[2], parts[3],
                string.IsNullOrWhiteSpace(parts[4]) ? [] : parts[4].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                ParseBool(parts[5], "Plan step action available"),
                parts.Length > 6 && parts[6].Length > 0 ? parts[6] : null));
        }
        if (steps.Count == 0) throw new FormatException("A workbench requires at least one Plan step.");
        return steps;
    }

    private static List<TaskInventoryQuestion> ParseQuestions(string spec) =>
        Entries(spec).Select(parts =>
        {
            if (parts.Length < 3) throw new FormatException("Each question must be id|prompt|state|answer.");
            return new TaskInventoryQuestion(parts[0], parts[1], parts[2], parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null);
        }).ToList();

    private static List<TaskInventoryHistoryEntry> ParseHistory(string spec) =>
        Entries(spec).Select(parts =>
        {
            if (parts.Length < 3) throw new FormatException("Each history entry must be id|kind|summary.");
            return new TaskInventoryHistoryEntry(parts[0], parts[1], parts[2], DateTimeOffset.UtcNow);
        }).ToList();

    private static List<TaskInventoryCheckpoint> ParseCheckpoints(string spec) =>
        Entries(spec).Select(parts =>
        {
            if (parts.Length < 3) throw new FormatException("Each checkpoint must be id|revision|summary.");
            return new TaskInventoryCheckpoint(parts[0], parts[1], parts[2], DateTimeOffset.UtcNow);
        }).ToList();

    private static List<TaskInventoryOutput> ParseOutputs(string spec) =>
        Entries(spec).Select(parts =>
        {
            if (parts.Length < 5) throw new FormatException("Each output must be id|title|kind|reference|state|version.");
            return new TaskInventoryOutput(parts[0], parts[1], parts[2], parts[3], parts[4], parts.Length > 5 && parts[5].Length > 0 ? parts[5] : null);
        }).ToList();

    private static bool ParseBool(string value, string label) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : throw new FormatException($"{label} must be true or false.");

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
