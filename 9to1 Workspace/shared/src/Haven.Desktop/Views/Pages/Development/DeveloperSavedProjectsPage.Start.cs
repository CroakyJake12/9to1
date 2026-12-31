using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>Atlas 284–287 presentation over the existing project/setup owners. Switching these
/// views preserves the candidate folder and issued template review; it creates no project or task.</summary>
public sealed partial class DeveloperSavedProjectsPage
{
    internal Func<Task, Task>? OpenSites { get; set; }
    internal Func<Task, Task>? OpenGames { get; set; }

    private string _startSurface = "projects";
    private string? _expandedProject;
    private bool _showStartDiagnostics, _showTemplateFilters, _startFolderPicking;
    private double _startWidth = 1440;
    private double _startBodyWidth = double.PositiveInfinity;
    private string _projectBrief = "";
    private string _stacksActionStatus = "";
    private Func<DeveloperProjectReference, CancellationToken, Task<string>>? _stacksNavigator;

    internal void BindStacksNavigator(Func<DeveloperProjectReference, CancellationToken, Task<string>> navigator)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        lock (_gate)
        {
            if (_active || _stacksNavigator is not null)
                throw new InvalidOperationException("Bind the canonical Stacks opener once before landing activation.");
            _stacksNavigator = navigator;
        }
    }

    private ValueTask OpenProjectStacksAsync(object? parameter, CancellationToken caller)
    {
        long generation; DeveloperProjectReference? reference;
        lock (_gate)
        {
            generation = _generation;
            reference = parameter is string key
                ? MergeProjectItems().OfType<ManualProjectItem>().SingleOrDefault(item => item.SelectionKey == key)?.Reference
                : null;
            if (reference is null) throw new InvalidOperationException("Choose a saved project from the current filtered list.");
        }
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _connectionLifetime, _windowLifetime);
            try
            {
                original.DemandPublication();
                var navigator = _stacksNavigator;
                if (navigator is null)
                {
                    await PublishAsync(original, () => _stacksActionStatus = "Stacks navigation is unavailable in this window. Open Files, select the registered project folder and choose Open in Stacks.").ConfigureAwait(false);
                    return;
                }
                var message = await InvokeOriginalSource(() => navigator(reference, linked.Token));
                await PublishAsync(original, () => _stacksActionStatus = message).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch
            {
                await PublishAsync(original, () => _stacksActionStatus = "Stacks couldn’t be opened from here. Try again, or open Files and select the registered project folder.").ConfigureAwait(false);
            }
        }));
    }
    private bool HasBuiltInStarters => _templateOptions.Any(option => option.Template.ProviderId == "9to1.starters");
    private bool ShowAdvancedTemplates => _showTemplateFilters || !HasBuiltInStarters;
    private bool IsAiStarter => _selectedTemplateProviderId == "9to1.starters" && _selectedTemplateId == "start-ai";
    private bool HasValidProjectBrief => !IsAiStarter || (!string.IsNullOrWhiteSpace(_projectBrief) && _projectBrief.Length <= 16000);

    private bool TryGetStartValue(string path, out object? value)
    {
        var rail = _startWidth <= 520 ? 0 : _startWidth <= 850 ? 72 : 210;
        var content = Math.Min(_startBodyWidth, Math.Max(0, _startWidth - rail));
        var compactCards = content <= 700;
        // The icon, arrow and text all occupy real width. Switch to a single
        // column before the three first actions or the project row compete.
        var stackActions = content < 975;
        var stackRow = content < 900;
        var editing = _startSurface == "new";
        // Atlas v5b setup grid: two equal cards when the actual form can accommodate them.
        // Reserve the vertical scroll gutter; this is presentation only.
        var starterSpace = Math.Max(120, content - (_startWidth <= 520 ? 32 : content <= 900 ? 56 : 76)
            - (editing && !compactCards ? 24 + (content <= 900 ? 240 : 290) : 0) - 18);
        value = path switch
        {
            "StartColumns" => rail + " 1fr",
            "StartSidebarVisible" => rail != 0,
            "StartSidebarLabels" => _startWidth > 850,
            "StartSidebarPadding" => _startWidth <= 850 ? "11 22 11 16" : "16 25 16 16",
            "StartPagePadding" => _startWidth <= 520 ? "16 18 16 26" : content <= 900 ? "28" : "38 34 38 36",
            "StartTitleSize" => _startWidth <= 520 ? 28d : 34d,
            "StartActionColumns" => stackActions ? "1fr" : OpenSites is null ? "1fr 1fr" : "1fr 1fr 1fr",
            "StartActionRows" => !stackActions ? "Auto" : OpenSites is null ? "Auto Auto" : "Auto Auto Auto",
            "ShowSites" => OpenSites is not null && _operationLiveTestRoot is null,
            "StartOpenColumn" => stackActions ? 0 : 1,
            "StartOpenRow" => stackActions ? 1 : 0,
            "StartSitesColumn" => stackActions ? 0 : 2,
            "StartSitesRow" => stackActions ? 2 : 0,
            "StartActionPadding" => stackActions ? "14 12" : "18",
            "StartActionMinimum" => stackActions ? 72d : 112d,
            "StartQueryWidth" => Math.Clamp(content - 152, 110, 250),
            "StartHeadingColumns" => compactCards ? "1fr" : "1fr Auto",
            "StartHeadingRows" => compactCards ? "Auto Auto" : "Auto",
            "StartHeadingActionColumn" => compactCards ? 0 : 1,
            "StartHeadingActionRow" => compactCards ? 1 : 0,
            "StartHeadingActionAlignment" => compactCards ? "Left" : "Right",
            "StartTitle" => _startSurface switch { "workforce" => "Workforce", "new" => _editingSetupDraftWasSaved ? SetupDraftTitle() : "New project", "open" => "Open project", "extension" => "9to1 Extension", _ => "Build" },
            "StartDescription" => _startSurface switch
            {
                "new" => _editingSetupDraftWasSaved ? SetupDraftDescription() : "Name the project, choose the location that will contain it and pick a starting point.",
                "open" => "Choose a saved project or open existing source.",
                "workforce" => "Plan, edit and review a linked Git worktree without changing your main checkout.",
                "extension" => "An extension needs a target SDK and a compatible contribution.",
                _ => "Create a project or return to your work."
            },
            "StartProjectsSelected" => _startSurface == "projects",
            "StartIsProjects" => _startSurface == "projects",
            "StartIsOpen" => _startSurface == "open",
            "StartIsNew" => editing,
            "StartIsExtension" => _startSurface == "extension",
            "StartShowsProjects" => _startSurface is "projects" or "open",
            "StartShowsFolder" => editing || _startSurface == "open",
            "StartShowsBack" => _startSurface != "projects",
            "StartSetupColumns" => !editing || compactCards ? "1fr" : content <= 900 ? "1fr 240" : "1fr 290",
            "StartSetupRows" => editing && compactCards ? "Auto Auto Auto" : "Auto Auto",
            "StartSummaryColumn" => compactCards ? 0 : 1,
            "StartSummaryRow" => compactCards ? 2 : 0,
            "StartSummaryRowSpan" => compactCards ? 1 : 2,
            "StartProjectRowColumns" => stackRow ? "1fr" : "1fr 124 Auto",
            "StartProjectRowRows" => stackRow ? "Auto Auto Auto Auto" : "Auto Auto",
            "StartProjectStateColumn" => stackRow ? 0 : 1,
            "StartProjectStateRow" => stackRow ? 1 : 0,
            "StartProjectToolsColumn" => stackRow ? 0 : 2,
            "StartProjectToolsRow" => stackRow ? 2 : 0,
            "StartProjectDetailsRow" => stackRow ? 3 : 1,
            "StartProjectDetailsSpan" => stackRow ? 1 : 3,
            "StartHasProjects" => MergeProjectItems().Length != 0,
            "HasProjectQuery" => _projectQuery.Length > 0,
            "StacksActionStatus" => _stacksActionStatus,
            "StacksActionStatusVisible" => _stacksActionStatus.Length > 0,
            "StartEmptyProjects" => _projectView != "drafts" && MergeProjectItems().Length == 0 && FilteredSetupDrafts().Length == 0,
            "StartEmptyTitle" => !_metadataAvailable ? "Projects couldn’t be loaded" : !_manualMetadataAvailable ? "Project storage is unavailable" :
                _projectView == "pinned" ? "Nothing pinned yet" :
                _projectQuery.Trim().Length > 0 ? "No matching projects" : "Start your first project",
            "StartEmptyMessage" => !_metadataAvailable ? _status : !_manualMetadataAvailable ? _manualCatalogStatus :
                _projectView == "pinned" ? "Pin a project or setup draft to keep it here. Pinning never changes its files." :
                _projectQuery.Trim().Length > 0 ? "No saved project or setup draft matches this search. Clear it to see all projects again." :
                "Projects you create or open will appear here.",
            "StartEmptyCanStart" => _metadataAvailable && _manualMetadataAvailable && _projectView != "pinned",
            "StartEmptyIsSearch" => _metadataAvailable && _projectView != "pinned" && _projectQuery.Trim().Length > 0,
            "StartDiagnosticsVisible" => _showStartDiagnostics,
            "StartDiagnosticsLabel" => _showStartDiagnostics ? "Hide project details" : "Project details",
            "StartTemplateFiltersVisible" => ShowAdvancedTemplates,
            "AiStarterSelected" => IsAiStarter,
            "ProjectBrief" => _projectBrief,
            "GeneralStarters" => StarterTiles("blank", "start-ai"),
            "AppStarters" => StarterTiles("csharp-console", "csharp-cui", "python"),
            "OtherStarters" => StarterTiles("website-html"),
            "ShowGames" => OpenGames is not null && _operationLiveTestRoot is null,
            "AdvancedTemplates" => FilteredTemplateItems(),
            "StartTemplateFiltersLabel" => ShowAdvancedTemplates ? "Hide advanced templates" : "Advanced templates",
            "StartInputsEnabled" => !_manualBusy && !_templateBusy && !_startFolderPicking,
            "StartCanNavigate" => WorktreeTeam?.Busy != true && !_manualBusy && !_templateBusy && !_startFolderPicking,
            "StartCanBrowseFolder" => IsStartActionAvailable("dev.start.browse-folder"),
            "StartFolderTitle" => editing ? "Project details" : "Open an existing folder or repository",
            "StartFolderHelp" => editing
                ? "Enter a project name and choose the location that will contain it."
                : "Normal projects must be inside Files; linked Git worktrees use Open in Workforce.",
            "StartProjectName" => _templateProjectName.Length > 0 ? _templateProjectName : "Your new project",
            "TemplateProjectName" => _templateProjectName,
            "TemplateDestinationParent" => _templateDestinationParent,
            "StartCreationHint" => ValidateCreationTarget().Message,
            "CanCheckAndCreate" => IsActionAvailable("dev.templates.check-and-create") == true,
            "StartDestination" => _manualFolderPath.Length > 0
                ? (Path.IsPathFullyQualified(_manualFolderPath) ? _manualFolderPath : "(choose a destination location) \u00b7 " + _manualFolderPath)
                : editing && _templateDestinationParent.Length > 0 ? _templateDestinationParent : "No destination selected",
            "StartTemplateReadiness" => StartTemplateReadiness(),
            "StartTemplateColumns" => StartTemplateColumnCount() == 2 ? "1fr 1fr" : "1fr",
            "StartStarterTileWidth" => Math.Floor(starterSpace >= 500 ? (starterSpace - 11) / 2 : starterSpace),
            "StartTemplateRows" => string.Join(" ", Enumerable.Repeat("Auto", Math.Max(1,
                (int)Math.Ceiling(FilteredTemplateItems().Length / (double)StartTemplateColumnCount())))),
            _ => null
        };
        return value is not null;
    }

    private bool TryGetStartItemValue(object item, string path, out object? value)
    {
        value = path switch
        {
            "DisplaySummary" when item is ManualProjectItem manual => manual.Location,
            "DisplaySummary" when item is ProjectItem task => task.Original.SpaceName,
            "StateLabel" when item is ManualProjectItem => "Saved project",
            "StateLabel" when item is ProjectItem => "Existing task",
            "EnvironmentLabel" when item is ManualProjectItem manual => manual.Environment,
            "EnvironmentLabel" when item is ProjectItem => "Continue in the same project",
            "DetailsVisible" when item is ManualProjectItem or ProjectItem => SelectionKey(item) == _expandedProject,
            "DetailsLabel" when item is ManualProjectItem or ProjectItem => SelectionKey(item) == _expandedProject ? "Hide details" : "Details",
            "TileEnabled" when item is TemplateItem template => IsActionAvailable("dev.templates.select") == true,
            "CardRow" when item is TemplateItem template => template.Index / StartTemplateColumnCount(),
            "CardColumn" when item is TemplateItem template => template.Index % StartTemplateColumnCount(),
            "Selected" when item is TemplateItem template => template.ProviderId == _selectedTemplateProviderId && template.TemplateId == _selectedTemplateId,
            "SelectedMark" when item is TemplateItem template => template.ProviderId == _selectedTemplateProviderId && template.TemplateId == _selectedTemplateId ? "Selected" : "",
            "SelectLabel" when item is TemplateItem template => template.ProviderId == _selectedTemplateProviderId && template.TemplateId == _selectedTemplateId ? "Selected" : "Select template",
            "CanOpenStacks" when item is ManualProjectItem => _stacksNavigator is not null,
            "CanOpenStacks" when item is ProjectItem => false,
            _ => null
        };
        return value is not null;
    }

    private TemplateItem[] StarterTiles(params string[] ids) => ids.SelectMany(id =>
        FilteredTemplateItems().Where(item => item.ProviderId == "9to1.starters" && item.TemplateId == id)).ToArray();

    private int StartTemplateColumnCount()
    {
        var content = Math.Min(_startBodyWidth, _startWidth - (_startWidth <= 520 ? 0 : _startWidth <= 850 ? 72 : 210));
        var available = content - (_startWidth <= 520 ? 32 : content <= 900 ? 56 : 76);
        if (_startSurface == "new" && content > 700) available -= 24 + (content <= 900 ? 240 : 290);
        return available >= 500 ? 2 : 1;
    }

    private string StartTemplateReadiness()
    {
        if (!_templateCatalogAvailable) return "Template discovery is unavailable. Refresh to check the installed providers.";
        var option = _templateOptions.SingleOrDefault(IsSelectedTemplate);
        if (option is null) return "Select a template to inspect its required toolchains.";
        if (option.CanCreate) return "";
        return string.Join("\n", option.Readiness.Where(item => item.State != HavenOS.Apps.Dev.DeveloperToolchainState.Ready)
            .Select(item => item.Message ?? item.RequirementId + ": " + item.State));
    }

    private static bool IsStartCommand(string command) => command is "dev.start.projects" or "dev.start.new" or
        "dev.start.open" or "dev.start.extension" or "dev.start.details" or "dev.start.diagnostics" or
        "dev.start.template-filters" or "dev.start.browse-folder" or "dev.start.sites" or "dev.start.games" or "dev.start.open-stacks" or "dev.references.open-stacks";

    private bool IsStartActionAvailable(string command) => WorktreeTeam?.Busy != true && !_manualBusy && !_templateBusy && !_startFolderPicking &&
        (_operationLiveTestRoot is null || command is "dev.start.projects" or "dev.start.new" or "dev.start.open" or "dev.start.extension") &&
        (command switch
    {
        "dev.start.games" => OpenGames is not null,
        "dev.start.sites" => OpenSites is not null,
        "dev.start.details" => MergeProjectItems().Length > 0,
        "dev.references.open-stacks" => _stacksNavigator is not null && MergeProjectItems().OfType<ManualProjectItem>().Any(),
        "dev.start.browse-folder" => TopLevel.GetTopLevel(this)?.StorageProvider.CanPickFolder == true,
        _ => IsStartCommand(command)
    });

    private ValueTask DispatchStartActionAsync(string command, object? parameter, CancellationToken token)
    {
        if (command is "dev.start.games" or "dev.start.sites")
        {
            var launch = command == "dev.start.games" ? OpenGames : OpenSites;
            if (!IsStartActionAvailable(command) || launch is null) return ValueTask.CompletedTask;
            var current = _generation;
            return new(_work.RunAsync(async original =>
            {
                token.ThrowIfCancellationRequested();
                original.BindPublicationGuard(() => IsCurrent(current));
                original.DemandPublication();
                await original.AwaitAsync(InvokeOriginalSource(() => launch(original.Task))).ConfigureAwait(false);
            }));
        }
        if (command == "dev.start.browse-folder") return BrowseStartFolderAsync(token);
        if (command == "dev.start.open-stacks") return OpenFilesForStacksAsync(token);
        if (command == "dev.references.open-stacks") return OpenProjectStacksAsync(parameter, token);
        long generation;
        lock (_gate)
        {
            generation = _generation;
            if (command == "dev.start.details" && (parameter is not string key || !MergeProjectItems().Any(item => SelectionKey(item) == key)))
                throw new InvalidOperationException("Choose a project from the current filtered list.");
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (command is "dev.start.projects" or "dev.start.new" or "dev.start.open" or "dev.start.extension")
                    _setupNavigationRevision = checked(_setupNavigationRevision + 1);
                switch (command)
                {
                    case "dev.start.projects": _startSurface = "projects"; break;
                    case "dev.start.new": _startSurface = "new"; _setupInputRevision = checked(_setupInputRevision + 1); break;
                    case "dev.start.open": _startSurface = "open"; break;
                    case "dev.start.extension": _startSurface = "extension"; _setupInputRevision = checked(_setupInputRevision + 1); break;
                    case "dev.start.diagnostics": _showStartDiagnostics = !_showStartDiagnostics; break;
                    case "dev.start.template-filters": _showTemplateFilters = !_showTemplateFilters; break;
                    case "dev.start.details":
                        if (parameter is not string key || !MergeProjectItems().Any(item => SelectionKey(item) == key))
                            throw new InvalidOperationException("Choose a project from the current filtered list.");
                        _expandedProject = _expandedProject == key ? null : key;
                        break;
                }
            }
            NotifyOriginal(original);
        });
        // Specification s5.B.a.i.1: New project places focus in Project name.
        if (command is "dev.start.new" or "dev.start.extension") FocusProjectNameInput();
        return ValueTask.CompletedTask;
    }

    private void FocusProjectNameInput()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var input = this.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => Avalonia.Automation.AutomationProperties.GetAutomationId(control) == "dev-project-name");
            input?.Focus();
        });
    }

    private ValueTask OpenFilesForStacksAsync(CancellationToken caller)
    {
        long generation; lock (_gate) generation = _generation;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _connectionLifetime, _windowLifetime);
            try
            {
                original.DemandPublication();
                var shell = TopLevel.GetTopLevel(this)?.DataContext as Haven.Desktop.Views.Shell.MainView;
                if (shell is null)
                {
                    await PublishAsync(original, () => _stacksActionStatus = "Open Files from the sidebar, select this project’s registered folder, then choose Open in Stacks.").ConfigureAwait(false);
                    return;
                }
                await original.AwaitAsync(InvokeOriginalSource(() => shell.OpenFilesAsync(false, linked.Token))).ConfigureAwait(false);
                await PublishAsync(original, () => _stacksActionStatus = "Files opened. Select this project’s registered folder and choose Open in Stacks.").ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch
            {
                await PublishAsync(original, () => _stacksActionStatus = "Open Files from the sidebar, select this project’s registered folder, then choose Open in Stacks.").ConfigureAwait(false);
            }
        }));
    }

    private ValueTask BrowseStartFolderAsync(CancellationToken caller, string? teamChoice = null)
    {
        var team = teamChoice != null ? WorktreeTeam : null;
        void Report(string message)
        {
            if (team != null) team.DraftFeedback(message);
            else _manualStatus = message;
        }
        long generation, revision;
        lock (_gate) { generation = _generation; revision = _templateInputRevision; _startFolderPicking = true; }
        try { return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller, _connectionLifetime, _windowLifetime);
            try
            {
                NotifyOriginal(original);
                var readiness = await ObserveOriginalHomeAsync(original, linked.Token);
                if (readiness.State != CuiSceneAvailabilityState.Ready)
                { await PublishAsync(original, () => Report(readiness.Message)); return; }
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (team != null && teamChoice == "add")
                {
                    if (storage?.CanOpen != true)
                    { await PublishAsync(original, () => Report("Choose Edit paths to add your files.")); return; }
                    var files = await ChooseSourcesAsync(original, storage, team.Folder, linked.Token);
                    if (files.Length == 0) return;
                    var available = await ObserveOriginalHomeAsync(original, linked.Token);
                    await PublishAsync(original, () =>
                    {
                        if (available.State != CuiSceneAvailabilityState.Ready) Report(available.Message);
                        else if (team is { Busy: false, TaskState: null } && _startSurface == "workforce")
                            AddSourcePaths(team, files);
                    });
                    return;
                }
                if (storage?.CanPickFolder != true) throw new NotSupportedException("The native folder picker is unavailable. Type an existing project folder instead.");
                var selected = await original.AwaitAsync(InvokeOriginalSource(() => storage.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions
                    {
                        Title = team == null ? "Choose a project folder" : "Choose a linked Git worktree",
                        AllowMultiple = false
                    })));
                string path;
                try
                {
                    if (selected.Count == 0) return;
                    if (selected.Count != 1) throw new InvalidOperationException("Choose one project folder.");
                    path = selected[0].TryGetLocalPath() ?? throw new NotSupportedException("Choose a local folder for this workspace.");
                }
                finally { foreach (var folder in selected) folder.Dispose(); }
                var after = await ObserveOriginalHomeAsync(original, linked.Token);
                if (after.State != CuiSceneAvailabilityState.Ready)
                { await PublishAsync(original, () => Report(after.Message)); return; }
                await PublishAsync(original, () =>
                {
                    if (team != null)
                    {
                        if (team.Busy || team.TaskState != null || _startSurface != "workforce") return;
                        team.SelectFolder(path);
                        return;
                    }
                    if (_templateInputRevision != revision) return; // Preserve a newer typed destination.
                    if (_startSurface == "new")
                    {
                        // A285: on New project the picker selects the PARENT location; the
                        // project's own child folder is derived from the entered name.
                        _templateDestinationParent = path;
                        DeriveTemplateFolderLocked();
                    }
                    else
                    {
                        _manualFolderPath = path;
                        _templateProjectName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                        _templateDestinationParent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? "";
                        _templateInputRevision = checked(_templateInputRevision + 1); _templateReview = null;
                        _templateReviewStatus = "The folder changed. Review the exact template files again before creation.";
                    }
                });
            }
            catch (OperationCanceledException) when (team != null && linked.IsCancellationRequested) { }
            catch (Exception ex) when (team != null && ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
            {
                if (original.IsPublicationCurrent)
                    await PublishAsync(original, () => Report(ex is InvalidDataException
                        ? "Choose a local worktree folder and files on this device."
                        : "The picker couldn’t open that location. Use Edit paths to enter it instead."));
            }
            finally
            {
                // Retire private picker state even when the view was withdrawn. Publishing into
                // a newer activation is forbidden; the original picker itself is still joined.
                lock (_gate) _startFolderPicking = false;
                if (original.IsPublicationCurrent) await PublishAsync(original, () => { });
            }
        })); }
        catch { lock (_gate) _startFolderPicking = false; throw; }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        UpdateStartLayout(e.NewSize.Width, body: false);
    }

    private void OnStartBodySizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && e.NewSize.Width > 0) UpdateStartLayout(e.NewSize.Width, body: true);
    }

    private void UpdateStartLayout(double width, bool body)
    {
        long generation;
        lock (_gate)
        {
            if (body) _startBodyWidth = width;
            else _startWidth = width;
            if (!_active || _work.IsRetiring) return;
            generation = _generation;
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            if (original.IsPublicationCurrent) NotifyOriginal(original);
        });
    }
}

/// <summary>The same bounded packaged artwork and canonical glyphs used by Home. This supplies
/// only image resolution; the Dev compiled document and original scene owner remain unchanged.</summary>
internal static class DeveloperBuildCuiControls
{
    internal static CuiControlRegistry Create() => HomeAppsCuiDocument.CreateControlRegistry();
}
