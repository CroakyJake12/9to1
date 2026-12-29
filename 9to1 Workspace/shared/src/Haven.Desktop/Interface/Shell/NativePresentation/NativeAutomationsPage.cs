using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Automations;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Automations;

namespace Haven.Desktop.Views.Shell.NativePresentation;

/// <summary>
/// Compatibility host for the Automations route. Every visible control is owned by Haven.UI
/// through one HavenSceneControl; this class only bridges repositories and runtime services.
/// </summary>
internal sealed class NativeAutomationsPage : ContentControl, IDisposable,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private const string GraphHistorySettingsKey = "automations.graph-run-history.v1";
    private const string DefinitionWriteRefusal =
        "Save, pause/resume and delete are unavailable in this legacy view. Review definitions in the protected Automations library on a supported Home host.";
    private readonly IWorkspaceStateRepository _tasks;
    private readonly IAutomationRepository _automations;
    private readonly Guid? _containerId;
    private readonly Func<Task> _startOneTimeTask;
    private readonly Func<string, Task> _runTask;
    private readonly Func<NativeAutomationsPage, Func<bool>, Task<string?>>? _openOriginalTasks;
    private readonly DeviceActionRouter? _deviceActions;
    private readonly IAutomationGraphAiEditor? _graphAiEditor;
    private readonly ReusableDeviceWorkflowRunner? _workflowRunner;
    private readonly IVersionedSettingsStore? _historySettings;
    // The actual production shell supplies its original local history owner.
    // An opportunistic compatibility fallback is not an admitted Test journal.
    private readonly IVersionedSettingsStore? _originalTestHistorySettings;
    private sealed record OriginalTestHistoryAdmission(IVersionedSettingsStore Owner, Guid? ContainerId);
    private readonly AutomationsHavenScene _scene;
    private readonly HavenSceneControl _sceneHost;
    private readonly DesktopOriginalWorkLifetime _work;
    [ThreadStatic] private static List<NativeAutomationsPage>? _physicalSources;
    private CancellationTokenSource? _presentationRead;
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private sealed class PresentationReadWithdrawn : Exception { }
    private AutomationGraphHistoryState _history = new(AutomationGraphHistoryJournal.CurrentVersion, []);
    private bool _historyLoaded;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _deviceReadPending;
    private bool _disposed;
    private long _editorMountEpoch, _testSequence, _aiProposalSequence;
    private IReadOnlyList<ReusableTaskDefinition> _workflows = [];
    private IReadOnlyList<AutomationDefinition> _scheduled = [];

    public NativeAutomationsPage(
        IWorkspaceStateRepository tasks,
        IAutomationRepository automations,
        Guid? containerId,
        Func<Task> startOneTimeTask,
        Func<string, Task> runTask,
        IVersionedSettingsStore? versionedSettings = null)
        : this(tasks, automations, containerId, startOneTimeTask, runTask, versionedSettings, null) { }

    internal NativeAutomationsPage(
        IWorkspaceStateRepository tasks,
        IAutomationRepository automations,
        Guid? containerId,
        Func<Task> startOneTimeTask,
        Func<string, Task> runTask,
        IVersionedSettingsStore? versionedSettings,
        Func<NativeAutomationsPage, Func<bool>, Task<string?>>? openOriginalTasks)
    {
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _automations = automations ?? throw new ArgumentNullException(nameof(automations));
        _containerId = containerId;
        _startOneTimeTask = startOneTimeTask ?? throw new ArgumentNullException(nameof(startOneTimeTask));
        _runTask = runTask ?? throw new ArgumentNullException(nameof(runTask));
        _openOriginalTasks = openOriginalTasks;
        _originalTestHistorySettings = versionedSettings;
        _historySettings = versionedSettings ?? Haven.Desktop.App.Services?.GetService(typeof(IVersionedSettingsStore)) as IVersionedSettingsStore;
        _deviceActions = Haven.Desktop.App.Services?.GetService(typeof(DeviceActionRouter)) as DeviceActionRouter;
        _graphAiEditor = Haven.Desktop.App.Services?.GetService(typeof(IAutomationGraphAiEditor)) as IAutomationGraphAiEditor;
        var deviceExecutor = Haven.Desktop.App.Services?.GetService(typeof(DeviceAutomationNodeExecutor)) as DeviceAutomationNodeExecutor;
        var builtInExecutor = Haven.Desktop.App.Services?.GetService(typeof(BuiltInAutomationActionNodeExecutor)) as BuiltInAutomationActionNodeExecutor;
        _workflowRunner = deviceExecutor is null && builtInExecutor is null ? null : new ReusableDeviceWorkflowRunner(deviceExecutor, builtInExecutor);

        // This compatibility presentation has no canonical definition writer,
        // exact protected ownership read or atomic paired reusable/schedule commit.
        _work = new(StopOriginalPresentationAsync, DetachOriginalPresentationAsync);
        _scene = new AutomationsHavenScene(DefinitionWriteRefusal, OwnOriginalSceneCallback,
            DemandOriginalScenePublication, CanConfirmLocalDiscard, _openOriginalTasks is not null);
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
        _scene.DiscardLocalRequested += OnDiscardLocalRequested;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    internal AutomationsHavenScene Scene => _scene;
    internal HavenSceneControl SceneHost => _sceneHost;

    private bool IsCurrentMount(long epoch) => !_disposed && !_work.IsRetiring &&
        epoch == Volatile.Read(ref _editorMountEpoch) && this.IsAttachedToVisualTree() &&
        ReferenceEquals(Content, _sceneHost) && ReferenceEquals(_sceneHost.Root, _scene.Root);

    private bool IsCurrentEditorMount(long epoch) => IsCurrentMount(epoch) && IsEffectivelyVisible;
    private bool CanPublish() => _work.Executing?.IsPublicationCurrent == true;
    private DesktopOriginalWorkLifetime.Original RequireOriginal() => _work.Executing ??
        throw new InvalidOperationException("No original Automations operation owns this source.");
    private CancellationToken OriginalToken => RequireOriginal().Token;

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_work.IsRetiring) return;
        Interlocked.Increment(ref _editorMountEpoch);
        RequestRefresh(includeDevice: true);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Dispatcher.UIThread.VerifyAccess();
        Interlocked.Increment(ref _editorMountEpoch);
        _refreshPending = _deviceReadPending = false;
        // Only presentation reads are withdrawn. An already admitted real
        // Run, local Test/history or AI proposal still owns its actual result.
        Interlocked.Exchange(ref _presentationRead, null)?.Cancel();
    }

    private void OnRefreshRequested(object? sender, EventArgs e) => RequestRefresh();
    private void OnOpenTasksRequested(object? sender, EventArgs e) => StartOriginalAction(OpenTasksAsync);
    private void OnNewWorkflowRequested(object? sender, EventArgs e)
    {
        if (CanReplaceEditor()) _scene.ShowEditor(null);
    }
    private void OnRunWorkflowRequested(Guid id) => StartOriginalAction(() => RunWorkflowAsync(id));
    private void OnEditWorkflowRequested(Guid id) => OpenWorkflow(id);
    private void OnTestWorkflowRequested(Guid id) => StartOriginalAction(() => TestWorkflowAsync(id));
    private void OnDeleteWorkflowRequested(Guid id) => RefuseDefinitionWrite();
    private void OnSetWorkflowEnabledRequested(Guid id, bool enabled) => RefuseDefinitionWrite();
    private void OnOpenScheduledRequested(Guid id) => StartOriginalAction(() => OpenScheduled(id));
    private void OnBackRequested(object? sender, EventArgs e)
    {
        if (CanPublish()) _scene.ShowDashboard(); // A dirty editor refuses ordinary Back.
    }
    private void OnSaveRequested(object? sender, EventArgs e) => RefuseDefinitionWrite();
    private void OnTestGraphRequested(object? sender, EventArgs e) => StartOriginalAction(TestEditorAsync);
    private void OnAiEditRequested(string instruction) => StartOriginalAction(() => ApplyAiEditAsync(instruction));
    private void OnDiscardLocalRequested(AutomationsHavenScene.EditorDraftWitness witness) =>
        StartOriginalAction(() => ConfirmLocalDiscardAsync(witness));

    private bool CanReplaceEditor()
    {
        if (!CanPublish()) return false;
        if (_scene.HasDirtyOriginalEditor)
        {
            _scene.SetStatus(_scene.DirtyEditorStatus, true);
            return false;
        }
        return _scene.IsCurrentDashboard(_scene.DashboardEpoch);
    }

    private MainView? CurrentDiscardShell() =>
        this.IsAttachedToVisualTree() && TopLevel.GetTopLevel(this) is Window { DataContext: MainView shell } &&
        shell.CanConfirmOriginalNativeAutomationDiscard(this) ? shell : null;

    private bool CanConfirmLocalDiscard() => CurrentDiscardShell() is not null;

    private async Task ConfirmLocalDiscardAsync(AutomationsHavenScene.EditorDraftWitness witness)
    {
        var original = RequireOriginal();
        bool Current() => original.IsPublicationCurrent && _scene.IsCurrentDirtyWitness(witness);
        if (!Current()) return;
        var shell = CurrentDiscardShell();
        if (shell is null)
        {
            _scene.SetStatus("Local graph edits are kept. Discard confirmation is unavailable on this host.", true);
            return;
        }
        var accepted = await ObserveAsync(() => shell.ConfirmOriginalNativeAutomationDiscardAsync(this, Current));
        await PublishAsync(original, () =>
        {
            if (accepted && Current() && ReferenceEquals(CurrentDiscardShell(), shell))
                _scene.DiscardConfirmedLocalEditor(witness);
        });
    }

    private void StartOriginalAction(Func<Task> action)
    {
        Dispatcher.UIThread.VerifyAccess();
        var epoch = Volatile.Read(ref _editorMountEpoch);
        if (!IsCurrentEditorMount(epoch)) return;
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrentEditorMount(epoch));
            if (!original.IsPublicationCurrent) return;
            // The selected action's actual driver and independently captured
            // raw sources remain owned even after this mount is withdrawn.
            await original.AwaitAsync(InvokePhysicalSource(action));
        });
    }

    private void RefuseDefinitionWrite()
    {
        // The ordinary repositories omit protected owner descriptors and
        // disabled reusable rows. Even a fresh detached read cannot grant a
        // subsequent blind Upsert/Delete or prove a linked atomic commit.
        if (CanPublish()) _scene.SetStatus(DefinitionWriteRefusal + " No definition was changed.", true);
    }

    private void RequestRefresh(bool includeDevice = false)
    {
        Dispatcher.UIThread.VerifyAccess();
        var epoch = Volatile.Read(ref _editorMountEpoch);
        if (!IsCurrentMount(epoch)) return;
        _refreshPending = true;
        _deviceReadPending |= includeDevice;
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            _ = _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrentMount(epoch));
                var read = original.CreateOwnedLinkedScope();
                var token = read.Token;
                try
                {
                    if (!original.IsPublicationCurrent) return;
                    _presentationRead = read;
                    while (original.IsPublicationCurrent && !token.IsCancellationRequested && _refreshPending)
                    {
                        _refreshPending = false;
                        var loadDevice = _deviceReadPending;
                        _deviceReadPending = false;
                        if (loadDevice) await LoadDeviceCapabilityAsync(token);
                        if (original.IsPublicationCurrent && !token.IsCancellationRequested)
                            await RefreshAsync(token);
                    }
                }
                catch (PresentationReadWithdrawn) { /* exact canceled read, no projection */ }
                catch (Exception error)
                {
                    original.Retain(error);
                    await PublishAsync(original, () => _scene.SetStatus("Automations could not be loaded: " + error.Message, true));
                }
                finally
                {
                    Interlocked.CompareExchange(ref _presentationRead, null, read);
                    read.Dispose();
                    _refreshing = false;
                    // An attachment/request that arrived during the prior
                    // genuine read can acquire a fresh current owner. Never
                    // replay an old mount's pending request after retirement.
                    if (_refreshPending && IsCurrentMount(Volatile.Read(ref _editorMountEpoch)))
                        RequestRefresh();
                }
            });
        }
        catch { _refreshing = false; throw; }
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        var original = RequireOriginal();
        bool Current() => original.IsPublicationCurrent && !token.IsCancellationRequested;
        if (!Current()) return;
        await PublishAsync(original, () => _scene.SetStatus("Loading Automations…"));
        if (!Current()) return;
        await EnsureHistoryLoadedAsync(token, presentationRead: true);
        if (!Current()) return;
        // Both independently acquired repository sources are actual originals.
        // The helper retains even synchronous acquisition failure, and the
        // sibling join settles both before any rows can be published.
        var workflowTask = ReadPresentationAsync(() => _tasks.GetReusableTasksAsync(_containerId, token), token);
        var scheduledTask = ReadPresentationAsync(() => _automations.GetAllAsync(token), token);
        var both = Task.WhenAll(workflowTask, scheduledTask);
        try { await both; }
        catch
        {
            var faults = both.Exception?.InnerExceptions.Where(cause => cause is not PresentationReadWithdrawn).ToList() ?? [];
            // WhenAll can omit a canceled sibling from its fault payload.
            // A directly canceled wrapper is not our typed withdrawn-read
            // observation; retain its actual cause as well.
            foreach (var actual in new Task[] { workflowTask, scheduledTask }.Where(task => task.IsCanceled))
                try { await actual; }
                catch (Exception error) { original.Retain(error); faults.Add(error); }
            if (faults.Count != 0) throw new AggregateException("Original Automations read sources failed.", faults);
            throw new PresentationReadWithdrawn();
        }
        if (!Current()) return;
        var workflows = await workflowTask;
        var scheduled = (await scheduledTask).Where(item => item.ContainerId == _containerId).ToArray();

        var runs = new List<AutomationsRunCard>();
        foreach (var definition in scheduled)
        {
            if (!Current()) return;
            foreach (var run in await ReadPresentationAsync(() => _automations.GetRunsAsync(definition.Id, 50, token), token))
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

        var scheduledById = scheduled.ToDictionary(item => item.Id);
        var workflowCards = workflows.Select(workflow =>
        {
            var hasSchedule = scheduledById.TryGetValue(workflow.Id, out var automation) && ScheduledGraphAutomationPayloadCodec.IsPayload(automation.Instruction);
            var detail = !hasSchedule ? string.Empty : automation!.NextRunAt is null ? "Waiting for trigger" : "Next " + automation.NextRunAt.Value.LocalDateTime.ToString("g");
            return new AutomationsWorkflowCard(workflow.Id, workflow.Name, workflow.Description, workflow.IsEnabled, hasSchedule, detail);
        }).ToArray();
        var scheduledCards = scheduled.Select(item => new AutomationsScheduledCard(
            item.Id, item.Name, item.NextRunAt is null ? "Waiting for trigger" : "Next " + item.NextRunAt.Value.LocalDateTime.ToString("g"), item.IsEnabled)
            { GraphReviewNotice = ScheduledGraphReviewNotice(item, out _) }).ToArray();
        var graphHistory = AutomationGraphHistoryJournal.ForContainer(_history, _containerId, 50);
        await PublishAsync(original, () =>
        {
            if (!Current()) return;
            // No detached/reentrant old dashboard row may resolve to a
            // replacement source during physical scene reconciliation.
            _workflows = []; _scheduled = [];
            _scene.SetDashboardData(workflowCards, scheduledCards, runs.OrderByDescending(item => item.IsActive), graphHistory);
            if (!Current()) return;
            _workflows = workflows; _scheduled = scheduled;
            _scene.RefreshLocalDiscardAvailability();
            if (!_scene.IsEditorVisible)
                _scene.SetStatus($"{_workflows.Count} reusable workflow{(_workflows.Count == 1 ? string.Empty : "s")} · {_scheduled.Count} scheduled automation{(_scheduled.Count == 1 ? string.Empty : "s")}");
        });
    }

    private async Task LoadDeviceCapabilityAsync(CancellationToken token)
    {
        var original = RequireOriginal();
        if (_deviceActions is null || !OperatingSystem.IsWindows())
        {
            await PublishAsync(original, () => _scene.SetDeviceCapability(null));
            return;
        }
        var target = new DeviceTargetDescriptor("current", "This PC", CapabilityPlatform.Windows, DeviceTargetKind.CurrentDevice);
        try
        {
            var snapshot = await ReadPresentationAsync(() => _deviceActions.GetSnapshotAsync(target, token), token);
            await PublishAsync(original, () => _scene.SetDeviceCapability(snapshot));
        }
        catch (PresentationReadWithdrawn) { throw; }
        catch (Exception error)
        {
            original.Retain(error);
            await PublishAsync(original, () =>
            {
                _scene.SetDeviceCapability(null);
                _scene.SetStatus("Device capabilities could not be discovered: " + error.Message, true);
            });
            // This actual discovery failure does not prevent an independent
            // current catalogue read. It is still retained by the owner.
        }
    }

    private bool OpenWorkflow(Guid id)
    {
        if (!CanReplaceEditor()) return false;
        var workflow = _workflows.FirstOrDefault(item => item.Id == id);
        if (workflow is null)
        {
            _scene.SetStatus("That workflow no longer exists. Refresh Automations and try again.", true);
            return false;
        }
        _scene.ShowEditor(workflow);
        return ReferenceEquals(_scene.EditingWorkflow, workflow);
    }

    private async Task TestWorkflowAsync(Guid id)
    {
        if (OpenWorkflow(id)) await TestEditorAsync();
    }

    private async Task TestEditorAsync()
    {
        var mountEpoch = Volatile.Read(ref _editorMountEpoch);
        if (!IsCurrentEditorMount(mountEpoch) || !_scene.IsEditorVisible) return;
        if (!_scene.TryCaptureEditorWork(out var observed, out var error) || observed is null)
        {
            if (IsCurrentEditorMount(mountEpoch) && _scene.IsEditorVisible)
                _scene.SetStatus(error ?? "The graph is not ready to test.", true);
            return;
        }
        if (observed.Graph.Nodes.Count == 0)
        {
            _scene.SetStatus("Add at least one node before testing this workflow.", true);
            return;
        }
        var sequence = Interlocked.Increment(ref _testSequence);
        bool IsCurrent() => CanPublish() && IsCurrentEditorMount(mountEpoch) &&
            sequence == Volatile.Read(ref _testSequence) && _scene.IsCurrentEditorWork(observed);
        // The complete metadata belongs to the graph that the user actually
        // submitted to the local Test, not whatever editor exists at return.
        var existing = observed.Workflow;
        var now = DateTimeOffset.UtcNow;
        var name = observed.NameText.Trim();
        var draft = new ReusableTaskDefinition(
            existing?.Id ?? Guid.Empty,
            string.IsNullOrWhiteSpace(name) ? "Unsaved workflow" : name,
            observed.GoalText.Trim(),
            observed.Instructions,
            existing is null ? _containerId : existing.ContainerId,
            true,
            existing?.CreatedAt ?? now,
            now,
            observed.GraphJson);
        // Global reusable items can be displayed from a container dashboard.
        // That does not assign their Test history to this container or grant a
        // new journal owner. Only the explicit original local history scope
        // can retain an accepted snapshot after the editor is withdrawn.
        OriginalTestHistoryAdmission? history = _originalTestHistorySettings is { } owner &&
            ReferenceEquals(owner, _historySettings) && draft.ContainerId == _containerId &&
            (existing is null || existing.Id != Guid.Empty)
            ? new(owner, _containerId) : null;

        if (!IsCurrent()) return;
        _scene.SetStatus("Running non-destructive graph test…");
        if (!IsCurrent()) return;
        try
        {
            var result = await ObserveAsync(() => AutomationGraphTestRunner.RunAsync(observed.Graph, OriginalToken));
            if (_disposed || _work.IsRetiring || OriginalToken.IsCancellationRequested) return;
            if (result.Mode != AutomationGraphRunMode.Test)
            {
                if (IsCurrent()) _scene.SetStatus("The result did not acknowledge a local graph test. No test history was recorded.", true);
                return;
            }
            var recorded = history is not null &&
                await RecordGraphHistoryAsync(draft, observed.GraphJson, result, history);
            // Recording the actual captured result does not grant permission to
            // paint it on a replacement editor, another mount or a newer Test.
            if (!IsCurrent()) return;
            _scene.SetGraphTestResult(result);
            if (!IsCurrent()) return;
            var status = result.Succeeded
                ? $"Test passed: {result.Trace.Count} node{(result.Trace.Count == 1 ? string.Empty : "s")} traced without external side effects."
                : result.FailureMessage ?? result.ValidationIssues.FirstOrDefault()?.Message ?? "Graph test failed.";
            if (!recorded) status += " This result was not recorded in this view's history.";
            _scene.SetStatus(status, !result.Succeeded);
        }
        catch (Exception testError)
        {
            RequireOriginal().Retain(testError);
            if (IsCurrent()) _scene.SetStatus("The graph test or its history could not be confirmed: " + testError.Message, true);
        }
    }

    private async Task ApplyAiEditAsync(string instruction)
    {
        var mountEpoch = Volatile.Read(ref _editorMountEpoch);
        if (!IsCurrentEditorMount(mountEpoch) || !_scene.IsEditorVisible) return;
        if (_graphAiEditor is null)
        {
            _scene.SetStatus("The Automation graph AI editor is unavailable in this host.", true);
            return;
        }
        if (!_scene.TryCaptureEditorWork(out var observed, out var validationError) || observed is null)
        {
            if (IsCurrentEditorMount(mountEpoch) && _scene.IsEditorVisible)
                _scene.SetStatus(validationError ?? "Fix the current graph before applying an AI edit.", true);
            return;
        }
        if (!string.Equals(observed.AiText.Trim(), instruction, StringComparison.Ordinal)) return;
        var sequence = Interlocked.Increment(ref _aiProposalSequence);
        bool IsCurrent() => CanPublish() && IsCurrentEditorMount(mountEpoch) &&
            sequence == Volatile.Read(ref _aiProposalSequence) &&
            _scene.IsCurrentEditorWork(observed, includeAiInstruction: true);
        if (!IsCurrent()) return;
        _scene.SetStatus("Asking 9to1 for a typed graph edit…");
        try
        {
            if (!IsCurrent()) return;
            var result = await ObserveAsync(() => _graphAiEditor.ProposeEditAsync(observed.Graph, instruction, OriginalToken));
            // A newer proposal, local edit, text change, Back/reopen or detached
            // mount withdraws this presentation, even when the same ID returns.
            if (!IsCurrent()) return;
            if (!result.Succeeded || result.Graph is null)
            {
                _scene.SetStatus(result.Status, true);
                return;
            }
            _scene.ApplyAiGraph(result.Graph, result.Status);
        }
        catch (Exception error)
        {
            RequireOriginal().Retain(error);
            if (IsCurrent()) _scene.SetStatus("The graph edit failed: " + error.Message, true);
        }
    }

    private async Task RunWorkflowAsync(Guid id)
    {
        var epoch = _scene.DashboardEpoch;
        var workflow = _workflows.FirstOrDefault(item => item.Id == id);
        bool Current() => CanPublish() && _scene.IsCurrentDashboard(epoch) &&
            workflow is not null && _workflows.Any(row => ReferenceEquals(row, workflow));
        if (workflow is null)
        {
            if (CanPublish()) _scene.SetStatus("That workflow no longer exists.", true);
            return;
        }
        if (!Current()) return;
        if (!workflow.IsEnabled)
        {
            _scene.SetStatus($"{workflow.Name} is paused. Resume it before running.", true);
            return;
        }
        if (_workflowRunner is null)
        {
            if (string.IsNullOrWhiteSpace(workflow.GraphJson))
            {
                await InvokeTaskAsync(workflow.Instruction, Current);
                return;
            }
            _scene.SetStatus("The graph runtime is unavailable. 9to1 did not route this graph to Tasks or perform a substitute instruction.", true);
            return;
        }

        _scene.SetStatus($"Running {workflow.Name}…");
        try
        {
            if (!Current()) return;
            // Same explicit real Run, same actual runner, original business
            // token and existing permission decision. Hiding this page does
            // not cancel its accepted real graph operation or history.
            var run = await ObserveAsync(() => _workflowRunner.RunAsync(workflow, permissionGranted: false, OriginalToken));
            if (!run.Handled)
            {
                // A not-yet-issued shell handoff cannot start from a withdrawn
                // source. A handoff already acquired must still be joined.
                if (Current()) await InvokeTaskAsync(workflow.Instruction, Current);
                return;
            }
            if (run.GraphResult is not null && !string.IsNullOrWhiteSpace(workflow.GraphJson))
                await RecordGraphHistoryAsync(workflow, workflow.GraphJson, run.GraphResult);
            if (Current())
            {
                _scene.SetStatus(FormatWorkflowRunStatus(run), run.GraphResult is { Succeeded: false });
                RequestRefresh();
            }
        }
        catch (Exception error)
        {
            RequireOriginal().Retain(error);
            if (Current()) _scene.SetStatus("The workflow could not run: " + error.Message, true);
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
        var epoch = _scene.DashboardEpoch;
        bool CurrentView() => CanPublish() && _scene.IsCurrentDashboard(epoch) && !_scene.HasDirtyOriginalEditor;
        void Refuse(string reason)
        {
            if (CurrentView()) _scene.SetStatus(reason + " Opening did not start a task.", true);
        }
        if (!CurrentView()) return;
        var observedSchedules = _scheduled.Where(item => item.Id == id).Take(2).ToArray();
        if (observedSchedules.Length != 1 || observedSchedules[0].ContainerId != _containerId)
        {
            Refuse("The exact scoped scheduled automation is unavailable.");
            return;
        }
        var automation = observedSchedules[0];
        // Opening remains inspection only. The canonical graph owner never
        // falls back to the reusable legacy store or an instruction Run.
        var refusal = ScheduledGraphReviewNotice(automation, out var payload);
        if (refusal is not null || payload is null)
        {
            Refuse(refusal ?? "This scheduled graph is unavailable.");
            return;
        }

        var observedLinked = _workflows.Where(workflow => workflow.Id == id).Take(2).ToArray();
        try
        {
            if (observedLinked.Length > 1 || observedLinked.Any(row => row.ContainerId != automation.ContainerId))
            {
                Refuse("The linked workflow does not belong to this exact scheduled graph scope.");
                return;
            }
            async Task<bool> SameScheduleAsync()
            {
                if (!CurrentView()) return false;
                var rows = (await ObserveAsync(() => _automations.GetAllAsync(OriginalToken)))
                    .Where(row => row.Id == id).Take(2).ToArray();
                return CurrentView() && rows.Length == 1 && rows[0] == automation &&
                    _scheduled.Where(row => row.Id == id).Take(2).SequenceEqual(observedSchedules);
            }

            if (!await SameScheduleAsync())
            {
                Refuse("This saved schedule changed. Refresh Automations before inspecting it.");
                return;
            }
            var currentLinked = (await ObserveAsync(() => _tasks.GetReusableTasksAsync(_containerId, OriginalToken)))
                .Where(row => row.Id == id).Take(2).ToArray();
            if (!currentLinked.SequenceEqual(observedLinked) || !await SameScheduleAsync() ||
                !_workflows.Where(row => row.Id == id).Take(2).SequenceEqual(observedLinked))
            {
                Refuse("This saved schedule or linked workflow changed. Refresh before inspecting it.");
                return;
            }

            if (!CurrentView()) return;
            if (currentLinked.Length == 1)
            {
                var linked = currentLinked[0];
                if (linked.Id != payload.WorkflowId || linked.ContainerId != automation.ContainerId ||
                    linked.GraphJson != payload.GraphJson)
                {
                    Refuse("The scheduled graph and linked workflow no longer match.");
                    return;
                }
                _scene.ShowEditor(linked);
                if (CanPublish() && ReferenceEquals(_scene.EditingWorkflow, linked))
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
            if (CanPublish() && ReferenceEquals(_scene.EditingWorkflow, captured))
                _scene.SetStatus($"Inspecting captured scheduled graph {captured.Name}. Definition changes are unavailable here.");
        }
        catch (Exception error)
        {
            RequireOriginal().Retain(error);
            Refuse(error.Message);
        }
    }

    private async Task EnsureHistoryLoadedAsync(CancellationToken cancellationToken, bool presentationRead = false)
    {
        if (_historyLoaded) return;
        if (presentationRead)
            await ReadPresentationAsync(() => _historyGate.WaitAsync(cancellationToken), cancellationToken);
        else await ObserveAsync(() => _historyGate.WaitAsync(cancellationToken));
        try
        {
            if (_historyLoaded || presentationRead && cancellationToken.IsCancellationRequested) return;
            AutomationGraphHistoryState? stored = null;
            if (_historySettings is not null)
                stored = presentationRead
                    ? await ReadPresentationAsync(() => _historySettings.GetAsync<AutomationGraphHistoryState>(GraphHistorySettingsKey, cancellationToken), cancellationToken)
                    : await ObserveAsync(() => _historySettings.GetAsync<AutomationGraphHistoryState>(GraphHistorySettingsKey, cancellationToken));
            if (presentationRead && cancellationToken.IsCancellationRequested) return;
            _history = AutomationGraphHistoryJournal.Normalize(stored);
            _historyLoaded = true;
        }
        finally { _historyGate.Release(); } // Only after the genuine wait acquired this gate.
    }

    private async Task<bool> RecordGraphHistoryAsync(ReusableTaskDefinition workflow, string graphJson,
        AutomationGraphRunResult result, OriginalTestHistoryAdmission? testAdmission = null)
    {
        var token = OriginalToken;
        bool IsCurrentTestOwner() => testAdmission is not null && !_disposed && !_work.IsRetiring && !token.IsCancellationRequested &&
            result.Mode == AutomationGraphRunMode.Test && testAdmission.ContainerId == _containerId &&
            workflow.ContainerId == testAdmission.ContainerId &&
            ReferenceEquals(testAdmission.Owner, _originalTestHistorySettings) &&
            ReferenceEquals(testAdmission.Owner, _historySettings);
        if (testAdmission is not null && !IsCurrentTestOwner()) return false;
        await EnsureHistoryLoadedAsync(token);
        if (testAdmission is not null && !IsCurrentTestOwner()) return false;
        var entry = AutomationGraphHistoryJournal.Capture(workflow.Id, workflow.ContainerId, workflow.Name, workflow.Instruction, graphJson, result);
        await ObserveAsync(() => _historyGate.WaitAsync(token));
        try
        {
            if (testAdmission is not null)
            {
                if (!IsCurrentTestOwner()) return false;
                // The actual captured Test result and the explicit original
                // journal owner are unchanged by withdrawal of its editor.
                var next = AutomationGraphHistoryJournal.Append(_history, entry);
                await ObserveAsync(() => testAdmission.Owner.SetAsync(GraphHistorySettingsKey, next, token));
                _history = next;
                return true;
            }

            // Existing explicit Run history semantics remain unchanged.
            _history = AutomationGraphHistoryJournal.Append(_history, entry);
            if (_historySettings is not null)
                await ObserveAsync(() => _historySettings.SetAsync(GraphHistorySettingsKey, _history, token));
            return true;
        }
        finally { _historyGate.Release(); }
    }

    private async Task OpenTasksAsync()
    {
        var epoch = _scene.DashboardEpoch;
        bool Current() => CanPublish() && _scene.IsCurrentDashboard(epoch);
        if (!Current()) return;
        try
        {
            if (_openOriginalTasks is { } open)
            {
                // This explicitly named navigation only opens the genuine Tasks
                // dashboard; its own Blank/Delegate actions retain new-work
                // admission. Never substitute the old raw task handoff after
                // this bound owner's refusal or loss of source.
                var refusal = await ObserveAsync(() => open(this, Current));
                if (refusal is not null && Current()) _scene.SetStatus(refusal, true);
            }
            else await ObserveAsync(_startOneTimeTask); // Unbound legacy behavior is unchanged.
        }
        catch (Exception error)
        {
            RequireOriginal().Retain(error);
            if (Current()) _scene.SetStatus((_openOriginalTasks is null
                ? "The one-time task could not be opened: " : "The Tasks dashboard could not be opened: ") + error.Message, true);
        }
    }

    private async Task InvokeTaskAsync(string instruction, Func<bool> current)
    {
        if (!current()) return;
        try { await ObserveAsync(() => _runTask(instruction)); }
        catch (Exception error)
        {
            RequireOriginal().Retain(error);
            if (current()) _scene.SetStatus("The task could not be opened: " + error.Message, true);
        }
    }

    private void OwnOriginalSceneCallback(Action callback)
    {
        Dispatcher.UIThread.VerifyAccess();
        var epoch = Volatile.Read(ref _editorMountEpoch);
        if (!IsCurrentMount(epoch)) return;
        InvokePhysicalSource(() =>
        {
            if (_work.Executing is { } admitted)
                admitted.RunAcceptedPublicationCallback(callback);
            else _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrentMount(epoch));
                original.RunAcceptedPublicationCallback(callback);
            });
            return true;
        });
    }

    private void DemandOriginalScenePublication()
    {
        Dispatcher.UIThread.VerifyAccess();
        RequireOriginal().DemandPublication();
    }

    private Task PublishAsync(DesktopOriginalWorkLifetime.Original original, Action callback)
    {
        var actual = InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() =>
            InvokePhysicalSource(() => { original.RunAcceptedPublicationCallback(callback); return true; })).GetTask());
        return original.AwaitAsync(actual);
    }

    private Task ObserveAsync(Func<Task> source)
    {
        var original = RequireOriginal();
        try { return original.AwaitAsync(InvokePhysicalSource(source)); }
        catch (Exception error) { original.Retain(error); throw; }
    }

    private Task<T> ObserveAsync<T>(Func<Task<T>> source)
    {
        var original = RequireOriginal();
        try { return original.AwaitAsync(InvokePhysicalSource(source)); }
        catch (Exception error) { original.Retain(error); throw; }
    }

    private async Task ReadPresentationAsync(Func<Task> source, CancellationToken token)
    {
        var original = RequireOriginal();
        Task? actual = null;
        try
        {
            actual = InvokePhysicalSource(source);
            await original.AwaitAsync(actual);
        }
        catch (OperationCanceledException error) when (actual?.IsCanceled == true &&
            token.IsCancellationRequested && error.CancellationToken == token)
        {
            original.ClearCooperativeOwnerCancellation();
            throw new PresentationReadWithdrawn();
        }
        catch (Exception error) { original.Retain(error); throw; }
    }

    private async Task<T> ReadPresentationAsync<T>(Func<Task<T>> source, CancellationToken token)
    {
        var original = RequireOriginal();
        Task<T>? actual = null;
        try
        {
            actual = InvokePhysicalSource(source);
            return await original.AwaitAsync(actual);
        }
        catch (OperationCanceledException error) when (actual?.IsCanceled == true &&
            token.IsCancellationRequested && error.CancellationToken == token)
        {
            original.ClearCooperativeOwnerCancellation();
            throw new PresentationReadWithdrawn();
        }
        catch (Exception error) { original.Retain(error); throw; }
    }

    private T InvokePhysicalSource<T>(Func<T> source)
    {
        var stack = _physicalSources ??= [];
        stack.Add(this);
        try { return source(); }
        finally { stack.RemoveAt(stack.Count - 1); }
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

    internal Task? OriginalClose => _work.OriginalClose;
    internal bool IsOriginalClosePrepared
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            return !_work.IsRetiring && _work.HasQuiescentOriginalLedger && !_scene.HasDirtyOriginalEditor;
        }
    }

    internal Task<bool> PrepareToCloseAsync(CancellationToken caller = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        caller.ThrowIfCancellationRequested();
        if (IsOriginalClosePrepared) return Task.FromResult(true);
        // Ordinary closing never prompts for, performs, or infers discard.
        // Return to the actual editor and explicitly confirm discard instead.
        if (IsCurrentMount(Volatile.Read(ref _editorMountEpoch)))
            OwnOriginalSceneCallback(() => _scene.SetStatus(_scene.HasDirtyOriginalEditor
                ? _scene.DirtyEditorStatus
                : "An Automations operation is pending or unresolved. Wait for it to settle before closing.", true));
        return Task.FromResult(false);
    }

    public void DemandExternalOriginalRetirementJoin()
    {
        if (_physicalSources?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An actual Automations source cannot join its encompassing retirement.");
        _work.DemandExternalClose();
    }

    public void RequestRetirement()
    {
        if (_work.IsRetiring) return;
        if (!IsOriginalClosePrepared)
            throw new InvalidOperationException("The original Automations editor or operation is not prepared for close.");
        _work.RequestRetirement();
    }

    public Task CloseAndDrainAsync()
    {
        DemandExternalOriginalRetirementJoin();
        RequestRetirement();
        return _work.CloseAndDrainAsync();
    }

    private Task StopOriginalPresentationAsync() =>
        InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() => _work.RunCloseCallback(() =>
        {
            _disposed = true;
            Interlocked.Increment(ref _editorMountEpoch);
            _refreshPending = _deviceReadPending = false;
            AttachedToVisualTree -= OnAttached;
            DetachedFromVisualTree -= OnDetached;
            _sceneHost.IsEnabled = false;
            Interlocked.Exchange(ref _presentationRead, null)?.Cancel();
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
            _scene.DiscardLocalRequested -= OnDiscardLocalRequested;
        })).GetTask());

    private Task DetachOriginalPresentationAsync() =>
        InvokePhysicalSource(() => Dispatcher.UIThread.InvokeAsync(() => _work.RunCloseCallback(() =>
        {
            // The same actual raw reads, gate waits/writes, explicit Run and
            // local editor actions are terminal before gate/scene destruction.
            if (ReferenceEquals(_sceneHost.Root, _scene.Root)) _sceneHost.Root = null;
            _scene.Dispose();
            if (ReferenceEquals(Content, _sceneHost)) Content = null;
            _workflows = []; _scheduled = [];
            _historyGate.Dispose();
        })).GetTask());

    public void Dispose() => RequestRetirement();
}
