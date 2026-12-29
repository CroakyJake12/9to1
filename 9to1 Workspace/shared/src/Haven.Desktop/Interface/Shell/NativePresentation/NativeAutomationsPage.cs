using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Automations;

namespace Haven.Desktop.Views.Shell.NativePresentation;

/// <summary>
/// Compatibility host for the Automations route. Every visible control is owned by Haven.UI
/// through one HavenSceneControl; this class only bridges repositories and runtime services.
/// </summary>
internal sealed class NativeAutomationsPage : ContentControl, IDisposable
{
    private const string GraphHistorySettingsKey = "automations.graph-run-history.v1";
    private const string DefinitionWriteRefusal =
        "Save, pause/resume and delete are unavailable in this legacy view. Review definitions in the protected Automations library on a supported Home host.";
    private readonly IWorkspaceStateRepository _tasks;
    private readonly IAutomationRepository _automations;
    private readonly Guid? _containerId;
    private readonly Func<Task> _startOneTimeTask;
    private readonly Func<string, Task> _runTask;
    private readonly DeviceActionRouter? _deviceActions;
    private readonly IAutomationGraphAiEditor? _graphAiEditor;
    private readonly ReusableDeviceWorkflowRunner? _workflowRunner;
    private readonly IVersionedSettingsStore? _historySettings;
    private readonly AutomationsHavenScene _scene;
    private readonly HavenSceneControl _sceneHost;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private AutomationGraphHistoryState _history = new(AutomationGraphHistoryJournal.CurrentVersion, []);
    private bool _historyLoaded;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _disposed;
    private IReadOnlyList<ReusableTaskDefinition> _workflows = [];
    private IReadOnlyList<AutomationDefinition> _scheduled = [];

    public NativeAutomationsPage(
        IWorkspaceStateRepository tasks,
        IAutomationRepository automations,
        Guid? containerId,
        Func<Task> startOneTimeTask,
        Func<string, Task> runTask,
        IVersionedSettingsStore? versionedSettings = null)
    {
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _automations = automations ?? throw new ArgumentNullException(nameof(automations));
        _containerId = containerId;
        _startOneTimeTask = startOneTimeTask ?? throw new ArgumentNullException(nameof(startOneTimeTask));
        _runTask = runTask ?? throw new ArgumentNullException(nameof(runTask));
        _historySettings = versionedSettings ?? Haven.Desktop.App.Services?.GetService(typeof(IVersionedSettingsStore)) as IVersionedSettingsStore;
        _deviceActions = Haven.Desktop.App.Services?.GetService(typeof(DeviceActionRouter)) as DeviceActionRouter;
        _graphAiEditor = Haven.Desktop.App.Services?.GetService(typeof(IAutomationGraphAiEditor)) as IAutomationGraphAiEditor;
        var deviceExecutor = Haven.Desktop.App.Services?.GetService(typeof(DeviceAutomationNodeExecutor)) as DeviceAutomationNodeExecutor;
        var builtInExecutor = Haven.Desktop.App.Services?.GetService(typeof(BuiltInAutomationActionNodeExecutor)) as BuiltInAutomationActionNodeExecutor;
        _workflowRunner = deviceExecutor is null && builtInExecutor is null ? null : new ReusableDeviceWorkflowRunner(deviceExecutor, builtInExecutor);

        // This compatibility presentation has no canonical definition writer,
        // exact protected ownership read or atomic paired reusable/schedule commit.
        _scene = new AutomationsHavenScene(DefinitionWriteRefusal);
        _sceneHost = new HavenSceneControl { Root = _scene.Root };
        Content = _sceneHost;
        Background = Brushes.Transparent;

        _scene.RefreshRequested += OnRefreshRequested;
        _scene.OpenTasksRequested += OnOpenTasksRequested;
        _scene.NewWorkflowRequested += OnNewWorkflowRequested;
        _scene.RunWorkflowRequested += OnRunWorkflowRequested;
        _scene.EditWorkflowRequested += OnEditWorkflowRequested;
        _scene.TestWorkflowRequested += OnTestWorkflowRequested;
        _scene.DeleteWorkflowRequested += OnDeleteWorkflowRequested;
        _scene.SetWorkflowEnabledRequested += OnSetWorkflowEnabledRequested;
        _scene.OpenScheduledRequested += OnOpenScheduledRequested;
        _scene.BackRequested += OnBackRequested;
        _scene.SaveRequested += OnSaveRequested;
        _scene.TestGraphRequested += OnTestGraphRequested;
        _scene.AiEditRequested += OnAiEditRequested;
        AttachedToVisualTree += OnAttached;
    }

    internal AutomationsHavenScene Scene => _scene;
    internal HavenSceneControl SceneHost => _sceneHost;

    private async void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        await LoadDeviceCapabilityAsync();
        await RefreshAsync();
    }

    private void OnRefreshRequested(object? sender, EventArgs e) => _ = RefreshAsync();
    private void OnOpenTasksRequested(object? sender, EventArgs e) => _ = OpenTasksAsync();
    private void OnNewWorkflowRequested(object? sender, EventArgs e) => _scene.ShowEditor(null);
    private void OnRunWorkflowRequested(Guid id) => _ = RunWorkflowAsync(id);
    private void OnEditWorkflowRequested(Guid id) => OpenWorkflow(id);
    private void OnTestWorkflowRequested(Guid id) => _ = TestWorkflowAsync(id);
    private void OnDeleteWorkflowRequested(Guid id) => RefuseDefinitionWrite();
    private void OnSetWorkflowEnabledRequested(Guid id, bool enabled) => RefuseDefinitionWrite();
    private void OnOpenScheduledRequested(Guid id) => _ = OpenScheduled(id);
    private void OnBackRequested(object? sender, EventArgs e) => _scene.ShowDashboard();
    private void OnSaveRequested(object? sender, EventArgs e) => RefuseDefinitionWrite();
    private void OnTestGraphRequested(object? sender, EventArgs e) => _ = TestEditorAsync();
    private void OnAiEditRequested(string instruction) => _ = ApplyAiEditAsync(instruction);

    private void RefuseDefinitionWrite()
    {
        // The ordinary repositories omit protected owner descriptors and
        // disabled reusable rows. Even a fresh detached read cannot grant a
        // subsequent blind Upsert/Delete or prove a linked atomic commit.
        if (!_disposed) _scene.SetStatus(DefinitionWriteRefusal + " No definition was changed.", true);
    }

    private async Task RefreshAsync()
    {
        if (_disposed) return;
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }
        _refreshing = true;
        try
        {
            _scene.SetStatus("Loading Automations…");
            await EnsureHistoryLoadedAsync(_lifetime.Token);
            var workflowTask = _tasks.GetReusableTasksAsync(_containerId, _lifetime.Token);
            var scheduledTask = _automations.GetAllAsync(_lifetime.Token);
            await Task.WhenAll(workflowTask, scheduledTask);
            _workflows = workflowTask.Result;
            _scheduled = scheduledTask.Result.Where(item => item.ContainerId == _containerId).ToArray();

            var runs = new List<AutomationsRunCard>();
            foreach (var definition in _scheduled)
            {
                foreach (var run in await _automations.GetRunsAsync(definition.Id, 50, _lifetime.Token))
                {
                    var active = run.Status is AutomationRunStatus.Pending or AutomationRunStatus.Running;
                    var timestamp = run.CompletedAt ?? run.StartedAt ?? run.ScheduledFor;
                    var status = run.Status == AutomationRunStatus.SkippedDuplicate ? "Skipped duplicate" : run.Status.ToString();
                    var detail = run.Status switch
                    {
                        AutomationRunStatus.Pending => "Scheduled " + run.ScheduledFor.LocalDateTime.ToString("g"),
                        AutomationRunStatus.Running => "Started " + (run.StartedAt ?? run.ScheduledFor).LocalDateTime.ToString("g"),
                        AutomationRunStatus.Succeeded when !string.IsNullOrWhiteSpace(run.Result) => run.Result!,
                        AutomationRunStatus.Failed when !string.IsNullOrWhiteSpace(run.Error) => run.Error!,
                        _ => status + " " + timestamp.LocalDateTime.ToString("g")
                    };
                    runs.Add(new AutomationsRunCard(definition.Id, definition.Name, status, detail, active));
                }
            }

            var scheduledById = _scheduled.ToDictionary(item => item.Id);
            var workflowCards = _workflows.Select(workflow =>
            {
                var hasSchedule = scheduledById.TryGetValue(workflow.Id, out var automation) && ScheduledGraphAutomationPayloadCodec.IsPayload(automation.Instruction);
                var detail = !hasSchedule ? string.Empty : automation!.NextRunAt is null ? "Waiting for trigger" : "Next " + automation.NextRunAt.Value.LocalDateTime.ToString("g");
                return new AutomationsWorkflowCard(workflow.Id, workflow.Name, workflow.Description, workflow.IsEnabled, hasSchedule, detail);
            }).ToArray();
            var scheduledCards = _scheduled.Select(item => new AutomationsScheduledCard(
                item.Id, item.Name, item.NextRunAt is null ? "Waiting for trigger" : "Next " + item.NextRunAt.Value.LocalDateTime.ToString("g"), item.IsEnabled)
                { GraphReviewNotice = ScheduledGraphReviewNotice(item, out _) }).ToArray();
            var graphHistory = AutomationGraphHistoryJournal.ForContainer(_history, _containerId, 50);
            _scene.SetDashboardData(workflowCards, scheduledCards, runs.OrderByDescending(item => item.IsActive), graphHistory);
            _scene.SetStatus($"{_workflows.Count} reusable workflow{(_workflows.Count == 1 ? string.Empty : "s")} · {_scheduled.Count} scheduled automation{(_scheduled.Count == 1 ? string.Empty : "s")}");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _scene.SetStatus("Automations could not be loaded: " + ex.Message, true);
        }
        finally
        {
            _refreshing = false;
            if (_refreshPending && !_disposed)
            {
                _refreshPending = false;
                _ = RefreshAsync();
            }
        }
    }

    private async Task LoadDeviceCapabilityAsync()
    {
        if (_deviceActions is null || !OperatingSystem.IsWindows())
        {
            _scene.SetDeviceCapability(null);
            return;
        }
        var target = new DeviceTargetDescriptor("current", "This PC", CapabilityPlatform.Windows, DeviceTargetKind.CurrentDevice);
        try
        {
            _scene.SetDeviceCapability(await _deviceActions.GetSnapshotAsync(target, _lifetime.Token));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _scene.SetDeviceCapability(null);
            _scene.SetStatus("Device capabilities could not be discovered: " + ex.Message, true);
        }
    }

    private void OpenWorkflow(Guid id)
    {
        var workflow = _workflows.FirstOrDefault(item => item.Id == id);
        if (workflow is null)
        {
            _scene.SetStatus("That workflow no longer exists. Refresh Automations and try again.", true);
            return;
        }
        _scene.ShowEditor(workflow);
    }

    private async Task TestWorkflowAsync(Guid id)
    {
        OpenWorkflow(id);
        if (_scene.EditingWorkflow?.Id == id) await TestEditorAsync();
    }

    private async Task TestEditorAsync()
    {
        if (!_scene.TryGetGraph(out var graph, out var error))
        {
            _scene.SetStatus(error ?? "The graph is not ready to test.", true);
            return;
        }
        if (graph.Nodes.Count == 0)
        {
            _scene.SetStatus("Add at least one node before testing this workflow.", true);
            return;
        }
        _scene.SetStatus("Running non-destructive graph test…");
        var result = await AutomationGraphTestRunner.RunAsync(graph, _lifetime.Token);
        var graphJson = AutomationGraphCodec.Serialize(graph);
        var now = DateTimeOffset.UtcNow;
        var existing = _scene.EditingWorkflow;
        var draft = new ReusableTaskDefinition(
            existing?.Id ?? Guid.Empty,
            string.IsNullOrWhiteSpace(_scene.WorkflowName) ? "Unsaved workflow" : _scene.WorkflowName,
            _scene.WorkflowGoal,
            _scene.BuildInstructions(),
            _containerId,
            true,
            existing?.CreatedAt ?? now,
            now,
            graphJson);
        await RecordGraphHistoryAsync(draft, graphJson, result);
        _scene.SetGraphTestResult(result);
        _scene.SetStatus(result.Succeeded
            ? $"Test passed: {result.Trace.Count} node{(result.Trace.Count == 1 ? string.Empty : "s")} traced without external side effects."
            : result.FailureMessage ?? result.ValidationIssues.FirstOrDefault()?.Message ?? "Graph test failed.",
            !result.Succeeded);
    }

    private async Task ApplyAiEditAsync(string instruction)
    {
        if (_graphAiEditor is null)
        {
            _scene.SetStatus("The Automation graph AI editor is unavailable in this host.", true);
            return;
        }
        if (!_scene.TryGetGraph(out var current, out var validationError))
        {
            _scene.SetStatus(validationError ?? "Fix the current graph before applying an AI edit.", true);
            return;
        }
        _scene.SetStatus("Asking 9to1 for a typed graph edit…");
        try
        {
            var result = await _graphAiEditor.ProposeEditAsync(current, instruction, _lifetime.Token);
            if (!result.Succeeded || result.Graph is null)
            {
                _scene.SetStatus(result.Status, true);
                return;
            }
            _scene.ApplyAiGraph(result.Graph, result.Status);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _scene.SetStatus("The graph edit failed: " + ex.Message, true);
        }
    }

    private async Task RunWorkflowAsync(Guid id)
    {
        var workflow = _workflows.FirstOrDefault(item => item.Id == id);
        if (workflow is null)
        {
            _scene.SetStatus("That workflow no longer exists.", true);
            return;
        }
        if (!workflow.IsEnabled)
        {
            _scene.SetStatus($"{workflow.Name} is paused. Resume it before running.", true);
            return;
        }
        if (_workflowRunner is null)
        {
            if (string.IsNullOrWhiteSpace(workflow.GraphJson))
            {
                await InvokeTaskAsync(workflow.Instruction);
                return;
            }
            _scene.SetStatus("The graph runtime is unavailable. 9to1 did not route this graph to Tasks or perform a substitute instruction.", true);
            return;
        }

        _scene.SetStatus($"Running {workflow.Name}…");
        try
        {
            var run = await _workflowRunner.RunAsync(workflow, permissionGranted: false, _lifetime.Token);
            if (!run.Handled)
            {
                await InvokeTaskAsync(workflow.Instruction);
                return;
            }
            if (run.GraphResult is not null && !string.IsNullOrWhiteSpace(workflow.GraphJson))
                await RecordGraphHistoryAsync(workflow, workflow.GraphJson, run.GraphResult);
            _scene.SetStatus(FormatWorkflowRunStatus(run), run.GraphResult is { Succeeded: false });
            await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _scene.SetStatus("The workflow could not run: " + ex.Message, true);
        }
    }

    private static string? ScheduledGraphReviewNotice(AutomationDefinition automation, out ScheduledGraphAutomationPayload? payload)
    {
        payload = null;
        if (CanonicalAutomationGraphReferenceCodec.IsReference(automation.Instruction))
            return "This graph belongs to the protected Automations library. Review it on a supported Home host.";
        if (!ScheduledGraphAutomationPayloadCodec.IsPayload(automation.Instruction))
            return "This is a saved scheduled instruction, not an editable graph. Use the protected Automations review on a supported Home host.";
        if (!ScheduledGraphAutomationPayloadCodec.TryDeserialize(automation.Instruction, out var legacy))
            return "This scheduled graph payload is invalid. Review the saved automation.";
        if (automation.Id == Guid.Empty || legacy.WorkflowId != automation.Id)
            return "The scheduled graph and workflow identities do not match. Review the saved automation.";
        payload = legacy;
        return null;
    }

    private async Task OpenScheduled(Guid id)
    {
        if (_disposed) return;
        var observedSchedules = _scheduled.Where(item => item.Id == id).Take(2).ToArray();
        if (observedSchedules.Length != 1 || observedSchedules[0].ContainerId != _containerId)
        {
            _scene.SetStatus("The exact scoped scheduled automation is unavailable.", true);
            return;
        }
        var automation = observedSchedules[0];
        // Opening is inspection only, not a Run or an invitation to submit a
        // stored instruction. The canonical graph owner never falls back here.
        var refusal = ScheduledGraphReviewNotice(automation, out var payload);
        if (refusal is not null || payload is null)
        {
            _scene.SetStatus((refusal ?? "This scheduled graph is unavailable.") + " Opening did not start a task.", true);
            return;
        }

        var observedLinked = _workflows.Where(workflow => workflow.Id == id).Take(2).ToArray();
        try
        {
            if (observedLinked.Length > 1 || observedLinked.Any(row => row.ContainerId != automation.ContainerId))
                throw new InvalidOperationException("The linked workflow does not belong to this exact scheduled graph scope.");
            async Task<bool> SameScheduleAsync()
            {
                var rows = (await _automations.GetAllAsync(_lifetime.Token))
                    .Where(row => row.Id == id).Take(2).ToArray();
                return !_disposed && rows.Length == 1 && rows[0] == automation &&
                    _scheduled.Where(row => row.Id == id).Take(2).SequenceEqual(observedSchedules);
            }

            if (!await SameScheduleAsync())
                throw new InvalidOperationException("This saved schedule changed. Refresh Automations before inspecting it.");
            var currentLinked = (await _tasks.GetReusableTasksAsync(_containerId, _lifetime.Token))
                .Where(row => row.Id == id).Take(2).ToArray();
            if (!currentLinked.SequenceEqual(observedLinked) ||
                !await SameScheduleAsync() ||
                !_workflows.Where(row => row.Id == id).Take(2).SequenceEqual(observedLinked))
                throw new InvalidOperationException("This saved schedule or linked workflow changed. Refresh before inspecting it.");

            if (_disposed) return;
            if (currentLinked.Length == 1)
            {
                var linked = currentLinked[0];
                if (linked.Id != payload.WorkflowId || linked.ContainerId != automation.ContainerId ||
                    linked.GraphJson != payload.GraphJson)
                    throw new InvalidOperationException("The scheduled graph and linked workflow no longer match.");
                _scene.ShowEditor(linked);
                _scene.SetStatus($"Inspecting scheduled graph {linked.Name}. Definition changes are unavailable here.");
                return;
            }

            // The actual validated schedule contains this captured graph.
            // An enabled-row list proves no absence of a disabled workflow;
            // show only the stored snapshot, without a definition write path.
            var captured = new ReusableTaskDefinition(
                payload.WorkflowId,
                string.IsNullOrWhiteSpace(payload.WorkflowName) ? automation.Name : payload.WorkflowName,
                "Captured scheduled graph snapshot",
                string.Empty,
                automation.ContainerId,
                automation.IsEnabled,
                automation.CreatedAt,
                automation.UpdatedAt,
                payload.GraphJson);
            _scene.ShowEditor(captured);
            _scene.SetStatus($"Inspecting captured scheduled graph {captured.Name}. Definition changes are unavailable here.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            if (!_disposed) _scene.SetStatus(error.Message + " Opening did not start a task.", true);
        }
    }

    private async Task EnsureHistoryLoadedAsync(CancellationToken cancellationToken)
    {
        if (_historyLoaded) return;
        await _historyGate.WaitAsync(cancellationToken);
        try
        {
            if (_historyLoaded) return;
            var stored = _historySettings is null ? null : await _historySettings.GetAsync<AutomationGraphHistoryState>(GraphHistorySettingsKey, cancellationToken);
            _history = AutomationGraphHistoryJournal.Normalize(stored);
            _historyLoaded = true;
        }
        finally { _historyGate.Release(); }
    }

    private async Task RecordGraphHistoryAsync(ReusableTaskDefinition workflow, string graphJson, AutomationGraphRunResult result)
    {
        await EnsureHistoryLoadedAsync(_lifetime.Token);
        var entry = AutomationGraphHistoryJournal.Capture(workflow.Id, workflow.ContainerId, workflow.Name, workflow.Instruction, graphJson, result);
        await _historyGate.WaitAsync(_lifetime.Token);
        try
        {
            _history = AutomationGraphHistoryJournal.Append(_history, entry);
            if (_historySettings is not null) await _historySettings.SetAsync(GraphHistorySettingsKey, _history, _lifetime.Token);
        }
        finally { _historyGate.Release(); }
    }

    private async Task OpenTasksAsync()
    {
        try { await _startOneTimeTask(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _scene.SetStatus("The one-time task could not be opened: " + ex.Message, true); }
    }

    private async Task InvokeTaskAsync(string instruction)
    {
        try { await _runTask(instruction); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _scene.SetStatus("The task could not be opened: " + ex.Message, true); }
    }

    private static string FormatWorkflowRunStatus(ReusableDeviceWorkflowRunResult run)
    {
        if (run.Kind != ReusableDeviceWorkflowRunKind.DeviceAction || run.DeviceResult is null) return run.Message;
        var result = run.DeviceResult;
        var prefix = result.Status switch
        {
            DeviceActionResultStatus.Success => "DEVICE completed",
            DeviceActionResultStatus.Unsupported => "Unsupported",
            DeviceActionResultStatus.PermissionRequired => "Permission required",
            DeviceActionResultStatus.DeviceUnavailable => "Device unavailable",
            DeviceActionResultStatus.ConnectionLost => "Connection lost",
            DeviceActionResultStatus.ActionRejected => "Action rejected",
            DeviceActionResultStatus.PlatformError => "Platform error",
            _ => "DEVICE result"
        };
        return string.IsNullOrWhiteSpace(result.Output) ? $"{prefix}: {result.Message}" : $"{prefix}: {result.Message} {result.Output}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        AttachedToVisualTree -= OnAttached;
        _scene.RefreshRequested -= OnRefreshRequested;
        _scene.OpenTasksRequested -= OnOpenTasksRequested;
        _scene.NewWorkflowRequested -= OnNewWorkflowRequested;
        _scene.RunWorkflowRequested -= OnRunWorkflowRequested;
        _scene.EditWorkflowRequested -= OnEditWorkflowRequested;
        _scene.TestWorkflowRequested -= OnTestWorkflowRequested;
        _scene.DeleteWorkflowRequested -= OnDeleteWorkflowRequested;
        _scene.SetWorkflowEnabledRequested -= OnSetWorkflowEnabledRequested;
        _scene.OpenScheduledRequested -= OnOpenScheduledRequested;
        _scene.BackRequested -= OnBackRequested;
        _scene.SaveRequested -= OnSaveRequested;
        _scene.TestGraphRequested -= OnTestGraphRequested;
        _scene.AiEditRequested -= OnAiEditRequested;
        _scene.Dispose();
        _lifetime.Dispose();
        _historyGate.Dispose();
    }
}
