using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record ProjectTaskAction(string Action, GamesProjectTaskSelection? Selection,
        ProviderModelDescriptor? Model, string Instruction);
    private sealed record ProjectTaskModelChoice(ProviderModelDescriptor Model)
    { public override string ToString() => Model.Label + " · " + Model.ProviderId; }
    private readonly IGamesProjectTaskSession? _projectTasks;
    private readonly string _projectTasksUnavailable;
    private GamesProjectTaskSelection? _pendingProjectTaskSelection;
    private Task? _projectTaskStop;

    private void MountProjectTaskControls()
    {
        Mount("agent-status", new TextBlock()); Mount("agent-instruction", new TextBox());
        Mount("agent-output", new TextBox { IsReadOnly = true }); Mount("agent-model", new ComboBox());
        foreach (var key in new[] { "agent-bind", "agent-models", "agent-submit", "agent-stop", "agent-open" })
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
    }

    private void InitializeProjectTasks()
    {
        Input("agent-instruction").PropertyChanged += (_, change) =>
        { if (change.Property == TextBox.TextProperty) PresentProjectTasks(); };
        Select("agent-model").SelectionChanged += (_, _) => PresentProjectTasks();
        Select("authoring-nodes").SelectionChanged += (_, _) => InvalidateChangedProjectTaskSelection();
        if (_projectTasks is not null) _projectTasks.StateChanged += OnProjectTaskStateChanged;
        PresentProjectTasks();
    }

    private void OnProjectTaskStateChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed && !_retiring && ReferenceEquals(sender, _projectTasks)) PresentProjectTasks();
    });

    private string? CurrentProjectTaskNode => _sceneDocument is { } document && _source is { } source
        && document.SceneRelativePath == source.RelativePath && document.SourceText == source.Text
            ? _selectedSceneNode : null;

    private ProjectTaskAction? CaptureProjectTaskAction(string action)
    {
        if (action is not ("agent-bind" or "agent-models" or "agent-submit" or "agent-open")) return null;
        GamesProjectTaskSelection? selection = null;
        if (action is "agent-bind" or "agent-submit" && _project is not null && _source is not null)
        {
            _pendingProjectTaskSelection?.PendingAdmission.Invalidate();
            selection = new(_project, _source, _sourceRevision, _graphSourceSession, CurrentProjectTaskNode);
            _pendingProjectTaskSelection = selection;
        }
        return new(action, selection, (Select("agent-model").SelectedItem as ProjectTaskModelChoice)?.Model,
            Input("agent-instruction").Text ?? "");
    }

    internal bool IsProjectTaskSelectionCurrent(GamesProjectTaskSelection selection) => !_disposed && !_retiring
        && selection.PendingAdmission.IsPending && ReferenceEquals(_project, selection.Project)
        && ReferenceEquals(_source, selection.Source) && _sourceRevision == selection.SourceRevision
        && _graphSourceSession == selection.SourceSession && !HasDirtySource
        && CurrentProjectTaskNode == selection.NodePath;

    private void DemandProjectTaskSelection(GamesProjectTaskSelection selection)
    {
        if (!IsProjectTaskSelectionCurrent(selection))
            throw new InvalidOperationException("The captured Games project, saved source or scene selection changed. Review the current source before submitting a project task.");
    }

    internal async Task AdmitProjectTaskSelectionAsync(GamesProjectTaskSelection selection, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess(); DemandProjectTaskSelection(selection);
        GamesProjectTaskContext.Validate(selection);
        var actual = await _workspace.ReadAsync(selection.Project.Root, selection.Source.RelativePath, token);
        token.ThrowIfCancellationRequested(); DemandProjectTaskSelection(selection);
        if (actual != selection.Source)
            throw new InvalidOperationException("The selected source changed on disk. Reload and review it before submitting a project task.");
    }

    private void InvalidateChangedProjectTaskSelection()
    {
        if (_pendingProjectTaskSelection is not { } pending) return;
        if (!IsProjectTaskSelectionCurrent(pending))
        {
            pending.PendingAdmission.Invalidate(); _pendingProjectTaskSelection = null;
        }
    }

    private async Task ActProjectTaskAsync(ProjectTaskAction request, CancellationToken token)
    {
        var tasks = _projectTasks ?? throw new InvalidOperationException(_projectTasksUnavailable);
        try
        {
            switch (request.Action)
            {
                case "agent-models":
                    var models = await tasks.ReadModelsAsync(token);
                    var selected = (Select("agent-model").SelectedItem as ProjectTaskModelChoice)?.Model.Key;
                    var choices = models.Select(model => new ProjectTaskModelChoice(model)).ToArray();
                    Select("agent-model").ItemsSource = choices;
                    Select("agent-model").SelectedItem = choices.SingleOrDefault(choice => choice.Model.Key == selected);
                    break;
                case "agent-bind":
                    var binding = request.Selection ?? throw new InvalidOperationException("Open the saved scene or script that should identify this project task.");
                    DemandSaved(); await AdmitProjectTaskSelectionAsync(binding, token);
                    await tasks.BindProjectAsync(binding, token);
                    break;
                case "agent-submit":
                    var selection = request.Selection ?? throw new InvalidOperationException("Open the saved scene or script for this project task.");
                    var model = request.Model ?? throw new InvalidOperationException("Load the configured models and select one before submitting a task.");
                    DemandSaved(); await AdmitProjectTaskSelectionAsync(selection, token);
                    await tasks.SubmitAsync(new(selection, model, request.Instruction), token);
                    break;
                case "agent-open":
                    var route = tasks.State.TaskRoute ?? $"9to1://spaces/selected/{Haven.Application.SpaceRegistry.TasksSpaceId:D}";
                    if (_navigate is null || !_navigate(route, _action!))
                        throw new InvalidOperationException("The task remains with its original owner, but this host could not open Tasks.");
                    break;
            }
        }
        finally
        {
            request.Selection?.PendingAdmission.Invalidate();
            if (ReferenceEquals(_pendingProjectTaskSelection, request.Selection)) _pendingProjectTaskSelection = null;
            if (!_disposed && !_retiring) PresentProjectTasks();
        }
    }

    private Task StopProjectTaskAsync()
    {
        if (_projectTaskStop is { IsCompleted: false }) return _projectTaskStop;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _projectTaskStop = StopDriverAsync(start.Task); var actual = _projectTaskStop;
        start.SetResult(); PresentProjectTasks(); return actual;
        async Task StopDriverAsync(Task entered)
        {
            await entered;
            try
            {
                var tasks = _projectTasks ?? throw new InvalidOperationException(_projectTasksUnavailable);
                await tasks.StopAsync(_lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) { if (!_disposed) Label("status", error.Message); }
            finally { _projectTaskStop = null; if (!_disposed) PresentProjectTasks(); }
        }
    }

    private void PresentProjectTasks()
    {
        InvalidateChangedProjectTaskSelection();
        var state = _projectTasks?.State;
        Label("agent-status", state?.PresentationText ?? _projectTasksUnavailable);
        if (Input("agent-output").Text != (state?.Transcript ?? "")) Input("agent-output").Text = state?.Transcript ?? "";
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed && _projectTasks is not null;
        Input("agent-instruction").IsReadOnly = !ready;
        Enabled("agent-model", ready && state?.Preparing != true);
        Enabled("agent-models", ready && state?.Preparing != true);
        Enabled("agent-bind", ready && _source is not null && !HasDirtySource && state?.Preparing != true
            && state?.Observing != true && state?.Stopping != true);
        Enabled("agent-submit", ready && _source is not null && !HasDirtySource && state?.CanSubmit == true
            && GamesProjectTaskContext.SameRoot(state.BoundRoot, _project?.Root)
            && Select("agent-model").SelectedItem is ProjectTaskModelChoice && !string.IsNullOrWhiteSpace(Input("agent-instruction").Text));
        Enabled("agent-stop", !_disposed && !_retiring && state?.Observing == true
            && state.AcknowledgedContext is not null && _projectTaskStop is not { IsCompleted: false });
        Enabled("agent-open", ready && _navigate is not null);
    }

    private void DisposeProjectTaskPresentation()
    {
        _pendingProjectTaskSelection?.PendingAdmission.Invalidate(); _pendingProjectTaskSelection = null;
        if (_projectTasks is not null) _projectTasks.StateChanged -= OnProjectTaskStateChanged;
        // The route session externally joins the real task borrower. Page disposal never
        // disposes shared services or treats detaching this view as stopping a business task.
    }
}
