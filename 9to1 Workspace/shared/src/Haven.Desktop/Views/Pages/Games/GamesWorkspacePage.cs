using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Infrastructure.Games;
using HavenOS.Files.Browsing;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Native Games project, scene, HUD and source authoring. Godot is an owned
/// execution backend; navigation never delegates the editor interface to another application.</summary>
internal sealed partial class GamesWorkspacePage : UserControl, IDisposable
{
    private sealed record ProjectChoice(string Root, string Name, bool Pinned, string? Scene = null, string? Node = null, string View = "auto")
    { public override string ToString() => (Pinned ? "★ " : "") + Name + " · " + Root; }
    private sealed record FileChoice(GodotProjectFile File)
    { public override string ToString() => (IsGraphPath(File.RelativePath) ? "Visual script" : File.Kind.ToString()) + " · " + File.RelativePath; }
    private sealed record Preferences(int Schema = 1, string? Executable = null,
        ProjectChoice[]? Projects = null, string? SelectedRoot = null, string? SelectedFile = null,
        double? HierarchyWidth = null, double? InspectorWidth = null, double? AssetDrawerHeight = null,
        bool? AssetDrawer = null, bool? TreePinned = null, string? TreeSide = null,
        bool? DetailsVisible = null, bool? TreeVisible = null,
        bool? SnapMoveEnabled = null, double? SnapMoveIncrement = null,
        bool? SnapRotateEnabled = null, double? SnapRotateIncrement = null,
        bool? SnapScaleEnabled = null, double? SnapScaleIncrement = null,
        double? CameraSpeed = null, double? CameraFieldOfViewDegrees = null,
        string[]? ContentsPinned = null, string[]? ContentsRecent = null,
        string[]? CanonicalProjects = null, string? CanonicalRoot = null, string[]? PinnedNativeGames = null, string[]? LevelPanels = null);
    private readonly IGodotProjectWorkspace _workspace;
    private readonly IGameEngineCatalog _engineCatalog;
    private readonly GodotProcessRunner _runner;
    private readonly string _statePath;
    private readonly string _dataDirectory;
    private readonly Func<string>? _managedProjectsParentOverride;
    private readonly Func<CancellationToken, Task> _authorize;
    private readonly Func<string, Task, bool>? _navigate;
    private readonly Func<string, string, CancellationToken, Task<GamesBuildScriptHandoff.OpenDecision>>? _resolveBuildScript;
    private readonly Func<GodotHelpRequest, CancellationToken, Task<string>>? _prepareHelp;
    private readonly GamesLevelDocumentRoute? _levelDocument;
    private readonly GamesCodeDocumentRoute? _codeDocument;
    private readonly GamesPictureDocumentRoute? _pictureDocument;
    private readonly CancellationTokenSource _lifetime;
    private readonly CuiControlLoader _loader = new(CreateGamesAtlasRegistry());
    private readonly GamesCodeEditor _codePresentation;
    private readonly CuiViewModel _bindings = new();
    private readonly Dictionary<string, Control> _controls = [];
    private Preferences _preferences = new();
    private GodotProjectSnapshot? _project;
    private GodotSourceSnapshot? _source;
    private GamesDraftStore? _draftStore;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private string _draftState = "";
    private string _settingsSummary = "";
    private bool _showOutput;
    private bool _showSceneCreation;
    private readonly HashSet<ContextMenu> _openGamesMenus = [];
    private bool _menuOcclusionUpdateQueued;
    private bool _busy, _loadingProject, _assigning, _disposed, _retiring, _initialized, _discardArmed;
    private long _sourceRevision, _statusRevision;
    private string _statusMessage = "";
    private Task? _action;
    internal bool HasDirtySource => _source is not null && Input("source").Text != _source.Text;
    internal bool IsContentsEmpty => _project is null;
    internal bool IsSceneCreationOpen => _showSceneCreation;
    internal bool IsContentsViewOpen => _activeView == "assets";
    internal bool IsEmbeddedSurfaceOccluded => _embeddedHost.IsSurfaceOccluded;
    internal bool IsEmbeddedSurfaceInputTransparent => _embeddedHost.IsSurfaceInputTransparent;
    internal bool IsRetiring => _retiring;
    internal bool HasActiveWork => AssistantWorking || _busy || _loadingProject || _runner.IsRunning || _action is { IsCompleted: false }
        || _authoringStop is { IsCompleted: false } || _projectTaskStop is { IsCompleted: false };

    private readonly Func<string, GodotSourceSnapshot, Guid, CancellationToken, Task<HomeCompletedGamesHudReview>>? _qualifyCompletedHud;

    internal GamesWorkspacePage(IAppPaths paths, string profile, Func<CancellationToken, Task> authorize,
        CancellationToken lifetime, CuiThemePreferenceContext? theme = null,
        Func<string, Task, bool>? navigate = null, IGodotProjectWorkspace? workspace = null,
        GodotProcessRunner? runner = null,
        Func<GodotHelpRequest, CancellationToken, Task<string>>? prepareHelp = null,
        IGamesProjectTaskSession? projectTasks = null, string? projectTasksUnavailable = null,
        GamesLevelDocumentRoute? levelDocument = null, GamesCodeDocumentRoute? codeDocument = null,
        GamesPictureDocumentRoute? pictureDocument = null,
        Func<string, string, CancellationToken, Task<GamesBuildScriptHandoff.OpenDecision>>? resolveBuildScript = null,
        Func<string, long>? observeListingVersion = null, Func<string, long>? signalListingChange = null,
        Func<string, GodotSourceSnapshot, Guid, CancellationToken, Task<HomeCompletedGamesHudReview>>? qualifyCompletedHud = null,
        Func<string, GodotSourceSnapshot, string, string, Action, CancellationToken, Task<GodotSourceSnapshot?>>? attachExistingHud = null,
        Func<string>? managedProjectsParent = null,
        IGameEngineCatalog? engineCatalog = null)
    {
        _managedProjectsParentOverride = managedProjectsParent;
        // Engine availability is observed from the machine. An unconfigured UE6
        // root reports unavailable; no UE6 capability is inferred from the spec.
        _engineCatalog = engineCatalog ?? new DefaultGameEngineCatalog(
            Ue6EngineProbe.Discover());
        _dataDirectory = paths.DataDirectory;
        _workspace = workspace ?? new LocalGodotProjectWorkspace(); _runner = runner ?? new();
        _authorize = authorize; _navigate = navigate; _prepareHelp = prepareHelp; _resolveBuildScript = resolveBuildScript;
        _observeListingVersion = observeListingVersion;
        _signalListingChange = signalListingChange;
        _qualifyCompletedHud = qualifyCompletedHud;
        _attachExistingHud = attachExistingHud;
        _levelDocument = levelDocument;
        _codeDocument = codeDocument;
        _pictureDocument = pictureDocument;
        // A level document is an editor tab, not Manage Game. Hide the Manage Game
        // destination header and start on the scene editor; the project opens below.
        if (levelDocument is not null) _activeView = "scene";
        // A code document is the same project-bound identity under the Code
        // surface: start in the source editor with the project library behind it.
        if (codeDocument is not null) _activeView = "development";
        // A picture document is the same project-bound identity under the
        // Picture surface: start on the picture view, not Manage Game.
        if (pictureDocument is not null) _activeView = "picture";
        _projectTasks = projectTasks;
        _projectTasksUnavailable = projectTasksUnavailable ?? "Project agents are not configured in this native host. Saved help drafts remain available separately.";
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _statePath = Path.Combine(paths.DataDirectory, "Games", "workspace-" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile))).ToLowerInvariant() + ".json");
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        using var stream = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.GamesWorkspace.cui")
            ?? throw new InvalidDataException("The Games CUI document is missing.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser(); var document = parser.Parse(reader.ReadToEnd(), "GamesWorkspace.cui");
        foreach (var key in "project location file-count file-heading file-state runtime status asset-info scene-info diagnostic-summary position card-name card-scene card-preview empty-title empty-description settings-summary component-dialog-help contents-path contents-create-title contents-create-folder contents-create-notice hud-attach-detail contents-detail-name contents-detail-kind contents-detail-path contents-detail-meta".Split(' ')) Mount(key, new TextBlock());
        foreach (var key in "output project-search file-search new-path go-line hierarchy-search asset-search".Split(' ')) Mount(key, new TextBox());
        _loader.ObserveAuthoredControl<TextBox>("games-source", input => _controls["source"] = input);
        foreach (var key in "recent file-kind diagnostics scene-nodes asset-kind asset-folders file-sort".Split(' ')) Mount(key, new ComboBox());
        Mount("files", CreateFileTileList());
        Mount("contents-list", CreateContentsList());
        Mount("contents-icon", new Image { Width = 18, Height = 18 });
        Mount("contents-detail-icon", new Image { Width = 20, Height = 20 });
        Mount("contents-detail-preview", new Image { Stretch = Stretch.Uniform, MaxHeight = 180 });
        Mount("picture-preview", new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });
        foreach (var key in "picture-heading picture-info".Split(' ')) Mount(key, new TextBlock());
        Mount("contents-folders", CreateFolderChoiceList());
        Mount("asset-tiles", CreateAssetTileList());
        MountSettingsControls();
        foreach (var key in ("build create-project new-project projects 3d 2d ui development play open reopen pin save reload refresh editor check stop " +
            "open-file choose-runtime copy-help open-chat prepare-help new-script new-folder import-asset open-diagnostic open-node-script view-scene go-to-line clear-search card-development card-3d card-2d card-ui card-dev card-play contents-view-list contents-view-grid picture-refresh").Split(' '))
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
        foreach (var key in "save-native scene assets contents settings assets-refresh settings-refresh open-project-config open-export-config output-toggle open-scene-creation contents-create-level new-scene history-undo history-redo hierarchy-add asset-drawer-toggle asset-drawer-close asset-refresh component-dialog-close scene-create-close output-close output-toggle-source component-add-ui contents-add contents-import contents-up contents-create-close contents-import-files asset-add asset-import contents-generated asset-generated new-scene-from-contents new-interface-from-contents new-material new-prefab contents-relocate hud-attach-apply hud-attach-cancel contents-new-project contents-open-project".Split(' '))
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
        var projectArt = new Button();
        Mount("card-art", projectArt);
        projectArt.Click += async (_, _) => await ActAsync("reopen");
        Mount("asset-preview", _assetImage);
        MountAuthoringControls();
        MountSceneCreationControls();
        MountNewProjectControls();
        MountCanonicalControls();
        MountGameLibrary();
        MountAuthoringStudioControls();
        MountGraphControls();
        MountProjectTaskControls();
        Mount("level-assistant", _levelAssistantAnchor);
        _loader.SetBindingContext(_bindings);
        var result = _loader.TryLoad(document);
        if (result.Root is null || parser.Diagnostics.Diagnostics.Concat(result.Diagnostics).Any(d => d.Severity == CuiDiagnosticSeverity.Error))
        {
            var diagnostics = parser.Diagnostics.Diagnostics.Concat(result.Diagnostics).ToArray();
            // This scene is an embedded resource. Only include diagnostic codes and authored lines.
            Console.Error.WriteLine("GamesWorkspace.cui: " + string.Join(", ", diagnostics
                .Where(d => d.Severity == CuiDiagnosticSeverity.Error).Take(8).Select(d => d.Code + "@" + d.Span.Start.Line)));
            throw new InvalidDataException("The Games CUI document could not be rendered: " +
                string.Join("; ", diagnostics.Select(d => d.Message)));
        }
        _loader.WireBindings(result.Root); Content = result.Root;
        _codePresentation = new GamesCodeEditor(Input("source"));
        InitializeBrowsing();
        InitializeSettings();
        InitializeAuthoring();
        InitializeGraphs();
        InitializeProjectTasks();
        Input("source").AcceptsTab = true; Input("output").IsReadOnly = true;
        _draftTimer.Tick += (_, _) => PersistDraftNow();
        // Observe the actual property mutation synchronously. TextChanged is posted
        // by Avalonia and can arrive after a captured save/help revision or assignment.
        Input("source").PropertyChanged += (_, change) =>
        {
            if (_assigning || change.Property != TextBox.TextProperty) return;
            _sourceRevision++; _discardArmed = false;
            _draftState = "Recovery copy pending";
            if (!_draftTimer.IsEnabled) _draftTimer.Start();
            PresentSource();
        };
        Input("project-search").TextChanged += (_, _) => PresentProjects();
        Select("recent").SelectionChanged += (_, _) =>
        { PresentProjectCard(); };
        SizeChanged += (_, _) => Layout();
        Label("project", "Projects");
        PresentProjects();
        Label("status", "Opening a project reads its files. Scene and HUD authoring stay inside Games. Engine execution is an explicit action.");
        Label("file-heading", "Choose a source file");
        Layout(); Present();
    }

    internal async Task InitializeAsync(CancellationToken token)
    {
        await _authorize(token);
        await LoadPreferencesAsync(token);
        _preferences = _preferences with { Executable = _preferences.Executable ?? GodotProcessRunner.FindExecutable() };
        RestoreLayoutPreferences();
        _initialized = true;
        var restoredCanonical = await RestoreCanonicalProjectsAsync(token);
        PresentProjects(); Present();
        if (restoredCanonical) return;
        if (_levelDocument is not null)
        {
            await OpenLevelDocumentAsync(token);
            return;
        }
        if (_codeDocument is not null)
        {
            await OpenCodeDocumentAsync(token);
            return;
        }
        if (_pictureDocument is not null)
        {
            await OpenPictureDocumentAsync(token);
            return;
        }
        if (_preferences.SelectedRoot is { } root)
        {
            try
            {
                var selectedFile = _preferences.SelectedFile;
                await OpenProjectAsync(root, token, selectedFile);
                if (selectedFile is not null)
                {
                    _loadingProject = true; Present();
                    try { await OpenRememberedFileAsync(selectedFile, token); }
                    finally { _loadingProject = false; Present(); }
                    // Restoring a source document shows that document; a project
                    // without a remembered document opens at Contents.
                    if (_source is not null && !_source.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                    { SetWorkspaceView("development"); Present(); }
                }
                var restoredView = (_preferences.Projects ?? []).FirstOrDefault(x => x.Root == root)?.View;
                if ((restoredView is "3d" or "2d" or "ui") && _sceneDocument is not null)
                    await ShowSceneViewAsync("auto", token);
                else if (restoredView is "assets" or "settings" or "development")
                {
                    SetWorkspaceView(restoredView);
                    // The saved route is the owner's last normal destination. Present it
                    // after restore; opening the project last presented Contents, so a
                    // saved Project Settings or source route would otherwise not appear.
                    Present();
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or EncoderFallbackException)
            { Label("status", "The saved project could not reopen: " + e.Message + " Select another project or retry."); }
        }
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_levelDocument is null || !_treePinned || _sceneDocument is not { } scene || HasDirtySource) return;
        var revision = _sourceRevision;
        // Native sessions open their scene before Browse mounts their original view.
        // The X11 parent only exists after mount. Use the ordinary admitted action
        // and its lifetime so this never starts a duplicate renderer or a game run.
        Dispatcher.UIThread.Post(async () =>
        {
            if (_initialized && !_busy && !_loadingProject && !_disposed && !_retiring
                && IsCurrentMountedAuthoringScene(scene, revision))
                await ActAsync("authoring-mounted");
        }, DispatcherPriority.Loaded);
    }

    private bool IsCurrentMountedAuthoringScene(GodotSceneDocument scene, long revision) =>
        !_disposed && !_retiring && _levelDocument is not null && _treePinned && !HasDirtySource
        && _authoringBridge is null && WantsEngineAuthoring && HasNativeAuthoringPlatform
        && this.IsAttachedToVisualTree() && IsEffectivelyVisible && _sourceRevision == revision
        && ReferenceEquals(_sceneDocument, scene) && _project?.Root == scene.ProjectRoot;

    internal Task ActAsync(string action)
    {
        if (_disposed || _retiring) return Task.CompletedTask;
        if (action == "agent-stop") return StopProjectTaskAsync();
        if (action == "focus-game") return FocusEngineAsync();
        if (action == "preview-toggle")
        {
            if (_runner.IsRunning) return ToggleEnginePauseAsync();
            action = "run-engine";
        }
        // These toolbar actions are aliases for an existing action. Rewrite
        // at entry: the previous nested ActAsync dispatch from inside
        // RunActionAsync returned immediately on _busy and silently did
        // nothing (entity-delete never deleted, strip-folder never toggled).
        if (action == "entity-delete") action = "delete-scene-leaf";
        else if (action == "strip-folder") action = "asset-drawer-toggle";
        if ((action is "stop-preview" or "preview-restart") && _ownedRunCancellation is not null)
        {
            _leavePreviewAfterEngine = action == "stop-preview";
            _restartAfterEngine = action == "preview-restart";
            _ownedRunCancellation.Cancel(); _runner.Stop();
            Label("status", action == "preview-restart"
                ? "Restarting the game from its saved scene; waiting for the engine to exit first."
                : "Stopping the engine and waiting for its actual exit.");
            return Task.CompletedTask;
        }
        if (action == "stop")
        {
            // Stop ends the preview, whether or not the owned run has already
            // finished. Returning to the editable view keeps the hierarchy and
            // inspector usable instead of leaving them inert in the preview.
            _leavePreviewAfterEngine = IsPreview;
            _restartAfterEngine = false;
            _ownedRunCancellation?.Cancel(); _runner.Stop();
            Label("status", "Stopping the game run; waiting for its actual exit.");
            // Without an owned run there is no completing action to do the
            // switch, so leave the preview here.
            if (_ownedRunCancellation is null) ReturnToAuthoringAfterRun();
            return Task.CompletedTask;
        }
        if (_busy || _loadingProject) return Task.CompletedTask;
        if (_showNewProject && action is not ("project-create" or "project-create-cancel" or "new-project-browse"))
            return Task.CompletedTask;
        var leafAction = action is "rename-scene-leaf" or "delete-scene-leaf" ? CapturePlainSceneLeafAction() : null;
        var reparentAction = action == "reparent-scene-node" ? CaptureSceneReparentAction() : null;
        var reorderAction = action == "reorder-scene-node-up" ? CaptureSceneReorderAction(-1)
            : action == "reorder-scene-node-down" ? CaptureSceneReorderAction(1) : null;
        var sceneCopy = action == "copy-saved-scene" ? CaptureSavedSceneCopy() : null;
        var assetCopy = action == "copy-project-asset" ? CaptureProjectAssetCopy() : null;
        var exportAction = action is "inspect-csharp-exports" or "apply-csharp-export" ? CaptureCsharpExportAction(action) : null;
        var sceneCreation = action == "create-scene" ? CaptureSceneCreation() : null;
        var newProject = action == "project-create" ? CaptureNewProject() : null;
        var graphAttachment = CaptureGraphAttachmentAction(action);
        var graphAction = graphAttachment is null && action.StartsWith("graph-", StringComparison.Ordinal) ? CaptureGraphAction(action) : null;
        var projectTask = CaptureProjectTaskAction(action);
        _busy = true; Present();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _action = RunActionAsync(action, start.Task, sceneCreation, graphAction, graphAttachment, projectTask, leafAction, sceneCopy, assetCopy, exportAction, newProject, reparentAction, reorderAction); start.SetResult(); return _action;
    }
    private async Task RunActionAsync(string action, Task start, SceneCreationRequest? sceneCreation, GraphActionRequest? graphAction, GraphAttachmentRequest? graphAttachment,
        ProjectTaskAction? projectTask, PlainSceneLeafAction? leafAction, SavedSceneCopyRequest? sceneCopy, ProjectAssetCopyRequest? assetCopy, CsharpExportAction? exportAction, NewProjectRequest? newProject, SceneReparentAction? reparentAction = null, SceneReorderAction? reorderAction = null)
    {
        var mountedScene = action == "authoring-mounted" ? _sceneDocument : null;
        var mountedRevision = _sourceRevision;
        await start;
        var token = _lifetime.Token;
        try
        {
            await _authorize(token);
            if (projectTask is not null) { await ActProjectTaskAsync(projectTask, token); return; }
            if (action is "create-scene" or "graph-new" or "graph-attach-open-scene" or "project-create" || ChangesAuthoringContext(action))
            { CancelUiPaletteDrag(); _pendingUiDrop = null; await StopEngineAuthoringAsync(); }
            if (graphAttachment is not null) { await ActGraphAttachmentAsync(graphAttachment, token); return; }
            if (graphAction is not null) { await ActGraphAsync(graphAction, token); return; }
            switch (action)
            {
                case "inspect-csharp-exports": case "apply-csharp-export":
                    await ActCsharpExportsAsync(action, exportAction, token); break;
                case "copy-project-asset":
                    await CopyProjectAssetAsync(assetCopy, token); break;
                case "copy-saved-scene":
                    await CopySavedSceneAsync(sceneCopy, token); break;
                case "rename-scene-leaf": case "delete-scene-leaf":
                    if (leafAction is null) throw new InvalidOperationException("Select an eligible scene entity first.");
                    if (action == "delete-scene-leaf") ApplyPlainSceneLeafAction(leafAction, null, token);
                    else if (await PromptSceneNameAsync("Rename entity", "Entity name", "Rename", leafAction.Node.Name, token) is { } name)
                        ApplyPlainSceneLeafAction(leafAction, name, token);
                    break;
                case "reparent-scene-node":
                    if (reparentAction is null) throw new InvalidOperationException("Select an eligible scene entity first.");
                    if (await PromptSceneNameAsync("Move entity", "New parent path (for example . for the scene root)", "Move", reparentAction.Node.Parent ?? ".", token) is { } parentPath
                        && parentPath.Length > 0)
                        ApplySceneReparentAction(reparentAction, parentPath, token);
                    break;
                case "reorder-scene-node-up": case "reorder-scene-node-down":
                    if (reorderAction is null) throw new InvalidOperationException("Select an eligible scene entity first.");
                    ApplySceneReorderAction(reorderAction, token);
                    break;
                case "authoring-mounted":
                    token.ThrowIfCancellationRequested();
                    if (mountedScene is not null && IsCurrentMountedAuthoringScene(mountedScene, mountedRevision))
                        await SynchronizeEngineAuthoringSafelyAsync(token);
                    break;
                case "create-scene": await CreateSceneAsync(sceneCreation!, token); break;
                case "level.undo": case "level.redo": case "level.copy": case "level.delete":
                case "level.place": case "level.persist":
                    await ApplyLevelActionAsync(action, token);
                    break;
                case "game.pin":
                case "game.open":
                    await UseGameAsync(action == "game.pin", token);
                    break;
                case "clear-search": Input("project-search").Text = ""; Input("project-search").Focus(); break;
                case "hud-attach-review": await ReviewPreparedHudAsync(token); break;
                case "hud-attach-existing": await AttachExistingHudAsync(token); break;
                case "hud-attach-apply": await ApplyPreparedHudReviewAsync(token); break;
                case "hud-attach-cancel": CancelPreparedHudReview(); break;
                case "new-script": case "new-folder": case "import-asset":
                case "new-scene-from-contents": case "new-interface-from-contents": case "new-material": case "new-prefab":
                case "contents-new-folder": case "contents-new-script": case "contents-new-material": case "contents-new-prefab":
                case "contents-new-graph": case "contents-new-scene":
                case "contents-rename": case "contents-move": case "contents-relocate":
                case "contents-add": case "contents-import": case "contents-up":
                case "contents-create-close": case "contents-import-files": case "asset-add": case "asset-import":
                case "contents-generated": case "asset-generated":
                case "contents-view-list": case "contents-view-grid":
                case "open-diagnostic": case "open-node-script": case "view-scene": case "go-to-line":
                    await ActBrowsingAsync(action, token); break;
                case "projects":
                    DismissSceneCreationForDestination("projects");
                    _managingNative = false;
                    SetWorkspaceView("projects");
                    Label("status", "");
                    PresentProjects();
                    break;
                case "scene":
                    DismissSceneCreationForDestination("scene");
                    await ShowSceneViewAsync("auto", token); break;
                case "assets": case "contents":
                    DismissSceneCreationForDestination("assets"); SetWorkspaceView("assets");
                    ScheduleChangedContentsListing();
                    break;
                case "settings":
                    DismissSceneCreationForDestination("settings"); SetWorkspaceView("settings");
                    await RefreshSettingsAsync(token); break;
                case "source-pane":
                    if (_activeView == "development") { _showOutput = false; SetWorkspaceView(_lastSceneView == GamesSceneViewKind.Hud ? "ui" : _lastSceneView == GamesSceneViewKind.Top2D ? "2d" : "3d"); }
                    else SetWorkspaceView("development");
                    await RememberSceneSelectionAsync(); break;
                case "toggle-outliner":
                    _showOutliner = !ShowEditorTree;
                    _treeExplicit = true;
                    _maximisedViewport = false;
                    // A deliberate pill open presents the tree as a transient
                    // overlay (Atlas immersive) instead of reflowing the
                    // editor into a docked column; outside click/Escape
                    // dismisses it, the header pin keeps it. Narrow layouts
                    // keep the stacked docked panes. Prefs-restored initial
                    // visibility (owner P0) is unchanged.
                    if (_showOutliner && !IsNarrowLayout) _treeFloatTransient = true;
                    if (!_showOutliner)
                    {
                        // An explicit close clears the pin (Games V3.1 §8/D04);
                        // the next open starts transient, never pinned-stale.
                        _treePinned = false; _treeFloatTransient = false;
                        PersistLayoutPreference();
                    }
                    break;
                case "toggle-details": case "selected-properties":
                    _showDetails = !ShowEditorDetails;
                    _detailsExplicit = true;
                    _maximisedViewport = false;
                    break;
                case "toggle-output": case "output-toggle": case "output-toggle-source":
                    _showOutput = !_showOutput; break;
                case "projection-perspective":
                case "projection-orthographic":
                    _topProjection = false;
                    _sceneViewport.Orthographic = action == "projection-orthographic";
                    PresentAuthoring();
                    break;
                case "picture-refresh":
                {
                    var project = Project();
                    var file = _pictureDocument is null ? null : project.Files.FirstOrDefault(item =>
                        string.Equals(item.RelativePath, _pictureDocument.RelativePath, StringComparison.Ordinal));
                    if (file is null)
                        throw new InvalidDataException("This picture is no longer in its project. Open it again from Contents.");
                    await ShowPictureAsync(project, file, token);
                    Label("status", "Read " + file.RelativePath + " again from the project. The file was not modified.");
                    break;
                }
                case "assets-refresh":
                    DemandSaved(); if (_project is not null) await RefreshFilesAsync(token); break;
                case "settings-refresh": await RefreshSettingsAsync(token); break;
                case "settings-apply": await ApplySettingAsync(token); break;
                case "settings-revert":
                    PresentSettingsEditor();
                    Label("settings-status", "Reverted the field to the saved project value. No file was written.");
                    break;
                case "settings-open-preset-source":
                    DemandSaved();
                    if (_project is not null && _project.Files.Any(x => x.RelativePath == "export_presets.cfg"))
                    { await OpenSourceAsync("export_presets.cfg", token); SetWorkspaceView("development"); }
                    else Label("settings-status", "This project has no export_presets.cfg. The game engine creates it with an export preset.");
                    break;
                case "open-project-config":
                    DemandSaved(); await OpenSourceAsync("project.godot", token); SetWorkspaceView("development"); break;
                case "open-export-config":
                    DemandSaved();
                    if (_project is not null && _project.Files.Any(x => x.RelativePath == "export_presets.cfg"))
                    { await OpenSourceAsync("export_presets.cfg", token); SetWorkspaceView("development"); }
                    else Label("status", "This project has no export_presets.cfg. Export settings appear after the game engine creates the file.");
                    break;
                case "development": SetWorkspaceView("development"); await RememberSceneSelectionAsync(); break;
                case "2d" when _activeView == "3d" && IsSceneSource && SceneViewFromDefinition() == "3d":
                    // Top is an X/Z projection. Keep 3D tools and the original scene.
                    _topProjection = true;
                    PresentAuthoring();
                    _sceneViewport.FitToScene();
                    break;
                case "3d" when _activeView == "ui" && IsSceneSource:
                    await ShowSceneViewAsync(SceneViewFromDefinition(), token); break;
                case "3d": case "2d": case "ui":
                    await ShowSceneViewAsync(action, token); break;
                case "editor": await ShowSceneViewAsync("return", token); break;
                case "play": case "play-scene": case "stop-preview": case "preview-toggle": case "preview-restart":
                case "scene-source": case "entity-source": case "open-scene": case "fit-scene": case "inspect-asset": case "assign-asset": case "attach-script":
                case "toggle-branch": case "tool-select": case "tool-pan": case "tool-move": case "tool-rotate": case "tool-scale": case "tool-resize": case "zoom-in": case "zoom-out":
                case "apply-transform": case "apply-hud": case "apply-property": case "apply-viewport": case "add-component":
                case "set-main-level": case "mark-level": case "apply-level-lighting": case "setup-level-runtime":
                case "history-undo": case "history-redo": case "duplicate-entity": case "hierarchy-add": case "component-dialog-close": case "component-add-ui":
                case "asset-drawer-toggle": case "asset-drawer-close": case "asset-refresh": case "scene-create-close": case "output-close": case "place-asset":
                case "viewport-maximise":
                case "snap-toggle": case "entity-properties": case "entity-copy": case "entity-delete": case "entity-overflow":
                case "camera-settings": case "camera-close": case "strip-folder":
                case "camera-attach-apply": case "camera-detach": case "camera-reset": case "update-saved-hud":
                    await ActAuthoringAsync(action, token); break;
                case "apply-engine-proposal": await ApplyEngineProposalAsync(); break;
                case "apply-style": ApplyUiStyle(); break;
                case "place-ui-component": PlaceUiComponent(); await RememberSceneSelectionAsync(); break;
                case "new-project": case "contents-new-project": OpenNewProjectDialog(); break;
                case "project-create":
                    if (newProject is null) throw new InvalidOperationException("The new game details were not captured. Retry creating the game.");
                    await CreateProjectFromDialogAsync(newProject, token); break;
                case "project-create-cancel": CloseNewProjectDialog(); break;
                case "new-project-browse": await ChooseNewProjectParentAsync(token); break;
                case "contents-open-project":
                    DemandSaved();
                    await OpenProjectFromPickerAsync(options => Picker().OpenFilePickerAsync(options), token);
                    break;
                case "open-scene-creation": case "contents-create-level":
                    OpenSceneCreationPanel(prefill: true);
                    await RememberSceneSelectionAsync(); break;
                case "new-scene":
                    if (_showSceneCreation) CloseSceneCreation();
                    else OpenSceneCreationPanel(prefill: false);
                    await RememberSceneSelectionAsync(); break;
                case "open":
                    DemandSaved();
                    await OpenProjectFromPickerAsync(options => Picker().OpenFilePickerAsync(options), token);
                    break;
                case "card-development": case "card-dev": case "card-3d": case "card-2d": case "card-ui": case "card-play":
                    DemandSaved();
                    if (Select("recent").SelectedItem is ProjectChoice card)
                    {
                        await OpenProjectAsync(card.Root, token);
                        if (action is "card-development" or "card-dev") SetWorkspaceView("development");
                        else
                        {
                            // The card's scene opens as a project-bound level document,
                            // not inside this Manage Game tab.
                            var level = _project is { } opened ? LevelForCard(opened, card) : null;
                            if (level is not null && TryOpenLevelDocument(level)) break;
                            if (action == "card-play") { await ShowSceneViewAsync("auto", token, startRenderer: false); await ActAuthoringAsync("play", token); }
                            else await ShowSceneViewAsync(action[5..], token);
                        }
                    }
                    break;
                case "reopen":
                    DemandSaved();
                    if (Select("recent").SelectedItem is ProjectChoice recent)
                        await OpenProjectAsync(recent.Root, token);
                    break;
                case "refresh": DemandSaved(); if (_project is not null) await RefreshFilesAsync(token); break;
                case "open-file":
                    DemandSaved();
                    if (_project is not null && Select("files").SelectedItem is FileChoice choice)
                    {
                        if (choice.File.Kind == GodotFileKind.Scene && TryOpenLevelDocument(choice.File.RelativePath))
                        { await RememberSceneSelectionAsync(); break; }
                        // An image is its own project-bound Picture document,
                        // not a Contents preview that replaces this tab.
                        if (TryOpenPictureDocument(choice.File.RelativePath))
                        { await RememberSceneSelectionAsync(); break; }
                        // A CUI document uses the exact same editor as Build, not the
                        // game terrain/HUD authoring view for native scene Controls.
                        if (choice.File.CanEdit && (GamesBuildScriptHandoff.IsCuiDocument(choice.File.RelativePath) ||
                            (_navigate is not null && GamesCodeDocumentRoute.IsCodePath(choice.File.RelativePath))))
                        {
                            await OpenEditableCodeDocumentAsync(choice.File.RelativePath, token);
                            await RememberSceneSelectionAsync();
                            break;
                        }
                        await OpenFileAsync(choice.File, token);
                        SetWorkspaceView("development");
                        await RememberSceneSelectionAsync();
                    }
                    break;
                case "save-scene": case "save":
                    if (_project is not null && _source is not null)
                    {
                        PersistDraftNow();
                        var revision = _sourceRevision;
                        var saved = _source;
                        var draft = Input("source").Text ?? "";
                        try { await DemandPreparedHudDraftSaveAsync(saved, draft, token); }
                        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        { RevealPreparedHudFailure(error); throw; }
                        _source = await _workspace.SaveAsync(_project.Root, saved, draft, token);
                        RetirePreparedHudReviews();
                        if (_source.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                            _signalListingChange?.Invoke(_project.Root);
                        RememberSceneLevel(_project, _source.RelativePath, Input("source").Text ?? "");
                        Label("status", "Source saved to the existing project.");
                        if (_sourceRevision == revision)
                        {
                            try { ClearDraft(); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                            { _draftState = "Recovery cleanup failed"; Label("status", "Source saved, but recovery cleanup failed: " + e.Message); }
                        }
                        else PersistDraftNow();
                        PresentSource();
                        PresentSourceContext(_source.RelativePath, Input("source").Text ?? "");
                    }
                    break;
                case "reload":
                    if (HasDirtySource && !_discardArmed)
                    {
                        _discardArmed = true;
                        Label("status", "Reload again to discard this unsaved draft and read the disk version. Copy the draft first if you want to retain it.");
                        break;
                    }
                    _discardArmed = false;
                    if (_project is not null && _source is not null)
                    {
                        var revision = _sourceRevision;
                        var reloaded = await _workspace.ReadAsync(_project.Root, _source.RelativePath, token);
                        DemandUnchangedSource(revision);
                        ClearDraft();
                        _source = reloaded; AssignSource();
                        PresentSourceContext(reloaded.RelativePath, reloaded.Text);
                    }
                    break;
                case "choose-runtime":
                    var executables = await Picker().OpenFilePickerAsync(new FilePickerOpenOptions
                    { Title = "Choose installed game engine executable", AllowMultiple = false });
                    try
                    {
                        if (executables.Count == 1)
                        {
                            var executable = executables[0].TryGetLocalPath() ?? throw new InvalidDataException("Choose a local executable.");
                            _preferences = _preferences with { Executable = executable };
                            await SavePreferencesAsync(token);
                        }
                    }
                    finally { foreach (var file in executables) file.Dispose(); }
                    break;
                case "run-engine": case "check":
                {
                    DemandSaved();
                    IDisposable? engineLease = null;
                    GamesSavedHudPlayCapture? savedHud = null;
                    using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _ownedRunCancellation = runCancellation;
                    try
                    {
                        GodotEmbeddedWindow? embedded = null;
                        string? qualifiedHudRoot = null, qualifiedHudScene = null;
                        HomeCompletedGamesHudReview? completedHud = null;
                        Guid? hudSetup = null;
                        if (action == "run-engine")
                        {
                            await StartScenePreviewAsync(token);
                            DemandSaved();
                            var launchRevision = _sourceRevision;
                            var displayed = _source ?? throw new InvalidOperationException("The preview source is unavailable.");
                            var saved = await _workspace.ReadAsync(Project().Root, displayed.RelativePath, runCancellation.Token);
                            if (saved.Sha256 != displayed.Sha256)
                                throw new InvalidOperationException("The scene changed on disk. Reload and review it before starting the engine.");
                            try
                            {
                                var hudRoot = Project().Root;
                                if (GamesSavedHudPlayDeclaration.HasCanonicalOptIn(saved.Text))
                                    hudSetup = GodotSceneDocument.Parse(hudRoot, saved.RelativePath, saved.Text)
                                        .ReadCanonicalSavedHud().SetupOperationId;
                                if (hudSetup is { } original)
                                    completedHud = await (_qualifyCompletedHud ?? throw new UnauthorizedAccessException(
                                        "The original completed HUD review is unavailable in this Games window."))
                                        (hudRoot, saved, original, runCancellation.Token);
                                DemandUnchangedSource(launchRevision);
                                if (!ReferenceEquals(_source, displayed) || Project().Root != hudRoot)
                                    throw new UnauthorizedAccessException("The original game scene changed during HUD review.");
                                savedHud = await GamesSavedHudPlayCapture.CaptureAsync(hudRoot, saved, runCancellation.Token, completedHud);
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                            {
                                RevealSavedHudPlayRefusal(error);
                                throw;
                            }
                            _leavePreviewAfterEngine = false;
                            _enginePreview = true; Present();
                            // C# gameplay loads from a built assembly, so a first
                            // Play builds the project before the engine starts.
                            await PrepareCsharpGameplayAsync(runCancellation.Token, savedHud);
                            var deadline = DateTime.UtcNow.AddSeconds(8);
                            while (!_embeddedHost.IsReady && DateTime.UtcNow < deadline)
                                await Task.Delay(25, runCancellation.Token);
                            runCancellation.Token.ThrowIfCancellationRequested();
                            saved = await _workspace.ReadAsync(Project().Root, displayed.RelativePath, runCancellation.Token);
                            if (saved.Sha256 != displayed.Sha256)
                                throw new InvalidOperationException("The scene changed on disk while the game host was opening. Reload and review it before starting the engine.");
                            DemandUnchangedSource(launchRevision); DemandSaved();
                            if (!ReferenceEquals(_source, displayed)) throw new InvalidOperationException("The preview source changed before engine launch.");
                            await PrepareImportedAssetsAsync(displayed.RelativePath, runCancellation.Token);
                            if (savedHud is not null)
                            {
                                DemandSaved(); DemandUnchangedSource(launchRevision);
                                if (!ReferenceEquals(_source, displayed))
                                    throw new InvalidOperationException("The preview source changed before engine launch.");
                                qualifiedHudRoot = Project().Root;
                                qualifiedHudScene = _previewDocument?.SceneRelativePath
                                    ?? throw new InvalidOperationException("The saved Play scene is unavailable.");
                                try
                                {
                                    if (hudSetup is { } original)
                                    {
                                        var finalReview = await _qualifyCompletedHud!(qualifiedHudRoot, saved, original, runCancellation.Token);
                                        if (finalReview.Checkpoint.IntentSha256 != completedHud!.Checkpoint.IntentSha256
                                            || !finalReview.Checkpoint.Receipts.SequenceEqual(completedHud.Checkpoint.Receipts))
                                            throw new UnauthorizedAccessException("The completed game HUD review changed while C# was building.");
                                        DemandSaved(); DemandUnchangedSource(launchRevision);
                                        if (!ReferenceEquals(_source, displayed))
                                            throw new UnauthorizedAccessException("The game scene changed while confirming its HUD setup.");
                                    }
                                    await savedHud.RecheckAfterBuildAsync(qualifiedHudRoot, qualifiedHudScene, runCancellation.Token);
                                }
                                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                                {
                                    RevealSavedHudPlayRefusal(error);
                                    throw;
                                }
                                // The admission used these exact values. Do not start whatever
                                // happens to be current after awaited byte checks finish.
                                DemandUnchangedSource(launchRevision); DemandSaved();
                                if (!ReferenceEquals(_source, displayed) || Project().Root != qualifiedHudRoot
                                    || _previewDocument?.SceneRelativePath != qualifiedHudScene)
                                    throw new InvalidOperationException("The saved HUD project or scene changed before Play.");
                            }
                            engineLease = _embeddedHost.AcquireRun(out var target);
                            embedded = target;
                        }
                        Label("status", action == "run-engine" ? "Running the saved project inside Games…" : "Checking/importing the project with its engine…");
                        BeginRunOutput();
                        var generation = _runGeneration;
                        using var progress = new CoalescedRunProgress(value =>
                        { if (!_disposed && _receivingRunOutput && generation == _runGeneration) Input("output").Text = value; });
                        var result = await _runner.RunAsync(Executable(), qualifiedHudRoot ?? Project().Root,
                            action == "run-engine" ? GodotLaunchMode.Run : GodotLaunchMode.Check, progress, runCancellation.Token,
                            embeddedWindow: embedded,
                            ensureEmbeddedAsync: embedded is null ? null : async (owned, cancellation) =>
                            {
                                await _embeddedHost.EnsureAttachedAsync(owned, cancellation);
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                {
                                    if (!_disposed && ReferenceEquals(_ownedRunCancellation, runCancellation) && _enginePreview)
                                        PresentAuthoring();
                                });
                            },
                            sceneRelativePath: embedded is null ? null : qualifiedHudScene ?? _previewDocument?.SceneRelativePath);
                        PresentRunResult(result);
                    }
                    finally
                    {
                        try { engineLease?.Dispose(); }
                        finally { savedHud?.Dispose(); }
                        _enginePreview = false; _receivingRunOutput = false; _ownedRunCancellation = null;
                        if (_leavePreviewAfterEngine) ReturnToAuthoringAfterRun();
                        else if (IsPreview) ResetScenePreview();
                        if (_restartAfterEngine)
                        {
                            // Restart means a fresh engine run from the saved
                            // scene, not merely stopping into the paused draft.
                            _restartAfterEngine = false; _leavePreviewAfterEngine = false;
                            Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                            {
                                try { await ActAsync("run-engine"); }
                                catch (Exception error) { if (!_disposed) Label("status", error.Message); }
                            });
                        }
                    }
                    break;
                }
                case "pin":
                    if (Select("recent").SelectedItem is ProjectChoice pin)
                    { _preferences = _preferences with { Projects = (_preferences.Projects ?? []).Select(x => x.Root == pin.Root ? x with { Pinned = !x.Pinned } : x).ToArray() }; await SavePreferencesAsync(token); PresentProjects(); }
                    break;
                case "save-native":
                    DemandSaved();
                    var manifestWriter = _workspace as IGodotProjectManifestWriter
                        ?? throw new InvalidOperationException("This project provider cannot write a 9to1 project manifest.");
                    var manifestProject = Project();
                    var manifest = await manifestWriter.CreateManifestAsync(manifestProject.Root, manifestProject.Name, token);
                    await RefreshFilesAsync(token);
                    Label("status", "Saved " + manifest.RelativePath + " for this game project. " +
                        "Open either project file to reach the same project; the engine settings were not modified.");
                    break;
                case "prepare-help":
                    var prepare = _prepareHelp ?? throw new InvalidOperationException("Saved AI help is unavailable for this profile.");
                    if (_navigate is null) throw new InvalidOperationException("The host cannot open Spaces from this workspace.");
                    var request = CaptureHelpRequest();
                    var route = await prepare(request, token);
                    if (!IsHelpRequestCurrent(request))
                        throw new InvalidOperationException("The source changed after the help draft was saved. The draft remains in Spaces; prepare a new one for the latest source.");
                    if (!_navigate(route, _action!))
                        throw new InvalidOperationException("The help draft was saved in Spaces, but the tab could not open. Retry to open the same draft.");
                    Label("status", "AI help draft saved and opened in Spaces. Review it, choose your model and send when ready.");
                    break;
                case "copy-help":
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable in this host.");
                    var source = _source ?? throw new InvalidOperationException("Open the source file you want explained.");
                    await clipboard.SetTextAsync("Help me understand and debug my own game project. Explain the relevant concepts and ask guiding questions. " +
                        "This may be assessed coursework: do not complete it for me. Identify suggestions so I can record and acknowledge assistance.\n\n" +
                        "File: " + source.RelativePath + "\n\n" + (Input("source").Text ?? ""));
                    Label("status", "Explanation request copied. Open AI chat and review the prompt before sending it.");
                    break;
                case "create-project": case "build": case "open-chat":
                    if (_navigate is null || !_navigate(action is "build" or "create-project" ? "9to1://dev" : "9to1://spaces", _action!))
                        throw new InvalidOperationException("The host could not open that workspace.");
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { if (!_disposed) Label("status", "Games operation cancelled."); }
        catch (Exception e)
        {
            if (!_disposed)
            {
                // A refusal raised by an action in the Add to Contents dialog must
                // be visible where the owner typed. The page status bar can sit
                // behind the modal, so reporting only there looked like a dead
                // button. Both places carry the same honest message.
                Label("status", e.Message);
                if (action.StartsWith("level.", StringComparison.Ordinal)) _canonicalNotice = e.Message;
                // Run refusals (unsaved draft, C# build failure, missing engine)
                // also belong in the diagnostic summary with the output pane
                // shown: the status row alone is easy to miss below the asset
                // drawer, and the pane otherwise stays closed for exactly the
                // failures the owner needs to read. The run output text itself
                // is left untouched - it remains evidence of an actual run or
                // compiler invocation, never of a refusal that prevented both.
                if (action is "run-engine" or "check")
                {
                    _showOutput = true;
                    Label("diagnostic-summary", e.Message);
                }
                if (_showNewProject) { SetNewProjectError(e.Message); FocusNewProjectName(); }
                else if (_showContentsCreate) { ContentsNotice(e.Message); FocusContentsPath(); }
                else if (_showSceneCreation) { SceneCreateNotice(e.Message); FocusSceneCreatePath(); }
            }
        }
        finally
        {
            // Mounted startup synchronizes only inside the admitted action. Do
            // not try to launch the renderer in finally if admission refused it.
            if (action != "authoring-mounted" && !_disposed && !_retiring && !token.IsCancellationRequested
                && (action != "hud-attach-existing" || IsEffectivelyVisible))
                await SynchronizeEngineAuthoringSafelyAsync(token);
            _busy = false;
            if (!_disposed) Present();
            TryApplyPendingFocus();
            ScheduleEngineProposalDispatch();
        }
    }

    internal Task OpenProjectAsync(string path, CancellationToken token) => OpenProjectAsync(path, token, null);
    private async Task OpenProjectAsync(string path, CancellationToken token, string? restoreFile)
    {
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        if (_loadingProject) throw new InvalidOperationException("Wait for the current project to finish opening.");
        await StopEngineAuthoringAsync();
        _loadingProject = true; Present();
        var revision = _sourceRevision;
        try
        {
            var project = await _workspace.OpenAsync(path, token);
            token.ThrowIfCancellationRequested(); await _authorize(token);
            DemandUnchangedSource(revision); DemandSaved();
            ReleaseCleanDraft();
            _project = project; _source = null; ResetBrowsing(); ResetAuthoring(); AssignSource();
            _showSceneCreation = false;
            var previous = (_preferences.Projects ?? []).FirstOrDefault(x => x.Root == project.Root);
            _selectionPreferenceChanged = true;
            _preferences = _preferences with { SelectedRoot = project.Root, SelectedFile = restoreFile,
                Projects = new[] { new ProjectChoice(project.Root, project.Name, previous?.Pinned ?? false, previous?.Scene, previous?.Node, previous?.View ?? "auto") }
                    .Concat((_preferences.Projects ?? []).Where(x => x.Root != project.Root)).Take(100).ToArray() };
            // The visible identity and file list must match the admitted project even
            // when durable preference publication fails. Run/Open use this same root.
            _managingNative = false;
            _showProjects = false;
            SetWorkspaceView("assets");
            Label("project", project.Name); Label("location", project.Root);
            PresentProjects(project.Root); PresentFiles(); PresentContentsFolders();
            // The remembered file is the one the owner last worked in. It must be
            // the selected Contents item too, so the grid, details and Open action
            // do not silently point at the first file in the project.
            if (restoreFile is not null) SetContentsSelection(restoreFile);
            await SavePreferencesAsync(token);
            PresentProjects(project.Root);
            await RefreshSettingsAsync(token);
            await RefreshAssetTilesAsync(token);
            Label("status", "Project opened. No project code was executed.");
        }
        finally { _loadingProject = false; Present(); }
    }
    private async Task OpenLevelDocumentAsync(CancellationToken token)
    {
        var route = _levelDocument ?? throw new InvalidOperationException("This tab is not a scene document.");
        var root = (_preferences.Projects ?? []).FirstOrDefault(project =>
                string.Equals(GamesLevelDocumentRoute.ProjectIdentityOf(project.Root), route.ProjectIdentity, StringComparison.Ordinal))?.Root
            ?? throw new InvalidDataException("This scene's project is not in your saved game projects. Open the project from Projects, then open the scene again.");
        await OpenProjectAsync(root, token, route.RelativePath);
        _loadingProject = true; Present();
        try
        {
            var project = Project();
            var file = project.Files.FirstOrDefault(item =>
                string.Equals(item.RelativePath, route.RelativePath, StringComparison.Ordinal));
            if (file is null || file.Kind != GodotFileKind.Scene || !file.CanEdit
                || !file.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This scene is no longer an editable text scene in its project. It was not opened.");
            await OpenSourceAsync(file.RelativePath, token);
            await ShowSceneViewAsync("auto", token);
            Label("status", "Editing " + file.RelativePath + " as its own scene document. Save applies to the project file, not a copy.");
        }
        finally { _loadingProject = false; Present(); }
    }

    /// <summary>Only a real host navigation turns a level into its own document.
    /// Tests and hosts without navigation keep the in-place editor fallback.</summary>
    private bool RoutesLevelsToDocuments => _navigate is not null;

    private bool TryOpenLevelDocument(string relative)
    {
        if (!RoutesLevelsToDocuments || _project is null
            || !relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)) return false;
        // The current level document already owns this level file. Opening it
        // again is a no-op, not a reason to replace the tab with another scene.
        if (_levelDocument is not null
            && string.Equals(_levelDocument.RelativePath, relative, StringComparison.Ordinal)) return true;
        var address = GamesLevelDocumentRoute.For(_project.Root, relative);
        // Restoring saved tabs has no current action; the host still owns the
        // tab lifetime, and the document's own session publishes when ready.
        if (!_navigate!(address.Value, _action ?? Task.CompletedTask))
        {
            if (_action is null)
            {
                // The host may hold the saved level's own tab already. Manage
                // Game must still publish on Contents instead of failing the
                // whole saved tab, so the level stays reachable from Contents.
                Label("status", "Manage Game stays on Contents. " + relative
                    + " keeps its own saved scene tab; open it from Contents.");
                return false;
            }
            throw new InvalidOperationException("The scene could not open in its own document tab. Manage Game remains on Contents.");
        }
        var main = _project.MainScene is { } declared ? GodotDiagnostics.SafeProjectRelativePath(declared) : null;
        _sceneLevels.TryGetValue(relative, out var known);
        var kind = main is not null && string.Equals(main, relative, StringComparison.Ordinal) ? "main scene"
            : known is { IsPrefab: true } ? "prefab"
            : known is { IsLevel: true } ? "scene" : "reusable scene";
        Label("status", "Opened " + relative + " (" + kind + ") in its own document tab. Manage Game stays on Contents.");
        return true;
    }

    private async Task OpenCodeDocumentAsync(CancellationToken token)
    {
        var route = _codeDocument ?? throw new InvalidOperationException("This tab is not a code document.");
        var root = SavedProjectRoot(route.ProjectIdentity)
            ?? throw new InvalidDataException("This code file's project is not in your saved game projects. Open the project from Projects, then open the file again.");
        await OpenProjectAsync(root, token);
        _loadingProject = true; Present();
        try
        {
            var project = Project();
            var file = project.Files.FirstOrDefault(item =>
                string.Equals(item.RelativePath, route.RelativePath, StringComparison.Ordinal));
            if (file is null || !file.CanEdit || !GamesCodeDocumentRoute.IsCodePath(file.RelativePath))
                throw new InvalidDataException("This file is no longer an editable project script. It was not opened.");
            await OpenSourceAsync(file.RelativePath, token);
            SetWorkspaceView("development");
            Label("status", "Editing " + file.RelativePath + " as its own code document. Save applies to the project file, not a copy.");
        }
        finally { _loadingProject = false; Present(); }
    }

    private async Task OpenPictureDocumentAsync(CancellationToken token)
    {
        var route = _pictureDocument ?? throw new InvalidOperationException("This tab is not a picture document.");
        var root = SavedProjectRoot(route.ProjectIdentity)
            ?? throw new InvalidDataException("This picture's project is not in your saved game projects. Open the project from Projects, then open the picture again.");
        await OpenProjectAsync(root, token);
        _loadingProject = true; Present();
        try
        {
            var project = Project();
            var file = project.Files.FirstOrDefault(item =>
                string.Equals(item.RelativePath, route.RelativePath, StringComparison.Ordinal));
            if (file is null || !GamesPictureDocumentRoute.IsPicturePath(file.RelativePath))
                throw new InvalidDataException("This picture is no longer a supported image in its project. It was not opened.");
            await ShowPictureAsync(project, file, token);
            SetWorkspaceView("picture");
            Label("status", "Viewing " + file.RelativePath + " as its own picture document. The project file is unchanged.");
        }
        finally { _loadingProject = false; Present(); }
    }

    /// <summary>Reads the picture's real bytes through the project file owner
    /// and presents the decoded pixels plus their measured metadata. A format
    /// the decoder refuses is reported honestly instead of shown blank.</summary>
    private async Task ShowPictureAsync(GodotProjectSnapshot project, GodotProjectFile file, CancellationToken token)
    {
        var preview = await FileOperations().ReadAssetPreviewAsync(project.Root, file.RelativePath, token);
        token.ThrowIfCancellationRequested();
        Bitmap bitmap;
        try
        {
            using var stream = new MemoryStream(preview.Bytes, writable: false);
            bitmap = Bitmap.DecodeToWidth(stream, Math.Min(2048, Math.Max(1, preview.Width)));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException("The picture could not be decoded: " + error.Message, error);
        }
        _pictureBitmap?.Dispose();
        _pictureBitmap = bitmap;
        _assetFile = file;
        Label("picture-heading", file.RelativePath);
        Label("picture-info", $"{preview.Width} × {preview.Height} · {preview.MimeType} · {file.Bytes:N0} bytes in the project");
        PicturePreview().Source = _pictureBitmap;
        Label("file-heading", file.RelativePath);
        Label("asset-info", $"Image · {preview.Width} × {preview.Height} · {preview.MimeType}");
    }

    private Image PicturePreview() => (Image)_controls["picture-preview"];

    /// <summary>Opening a project image keeps its canonical Picture document
    /// tab rather than replacing a level, code or Manage Game tab with an
    /// in-place Contents preview. Hosts without navigation keep that fallback.</summary>
    private bool TryOpenPictureDocument(string relative)
    {
        if (_navigate is null || _project is null || !GamesPictureDocumentRoute.IsPicturePath(relative)) return false;
        if (_pictureDocument is not null
            && string.Equals(_pictureDocument.RelativePath, relative, StringComparison.Ordinal)) return true;
        var address = GamesPictureDocumentRoute.For(_project.Root, relative);
        if (!_navigate(address.Value, _action ?? Task.CompletedTask))
        {
            if (_action is null)
            {
                // The host may already hold this picture's own tab. The
                // current tab must stay useful, so say where the picture lives.
                Label("status", "Manage Game stays on Contents. " + relative
                    + " keeps its own saved picture tab; open it from Contents.");
                return false;
            }
            throw new InvalidOperationException("The picture could not open in its own document tab. Manage Game remains on Contents.");
        }
        Label("status", "Opened " + relative + " in its own picture document tab. Manage Game stays on Contents.");
        return true;
    }

    private string? SavedProjectRoot(string identity) => (_preferences.Projects ?? [])
        .FirstOrDefault(project => string.Equals(GamesLevelDocumentRoute.ProjectIdentityOf(project.Root),
            identity, StringComparison.Ordinal))?.Root;

    // An explicit decline is ordinary feedback, not a fallback-open or an error.
    private async Task<GamesBuildScriptHandoff.OpenDecision> OpenEditableCodeDocumentAsync(string relative, CancellationToken token,
        string? buildDiagnosticLocation = null, string? buildDiagnosticPosition = null)
    {
        var project = _project;
        var isUiDocument = GamesBuildScriptHandoff.IsCuiDocument(relative);
        if (_navigate is not null && _resolveBuildScript is not null && project is not null
            && GamesBuildScriptHandoff.SupportsSharedDocument(relative)
            && project.Files.Any(file => file.CanEdit && file.Kind == (isUiDocument ? GodotFileKind.Resource : GodotFileKind.Script)
                && string.Equals(file.RelativePath, relative, StringComparison.Ordinal))
            && (_preferencesBaseline.Projects ?? []).Any(saved => string.Equals(saved.Root, project.Root,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
        {
            var decision = await _resolveBuildScript(project.Root, relative, token);
            token.ThrowIfCancellationRequested();
            if (_retiring || !ReferenceEquals(project, _project)) return default;
            if (decision.Declined != GamesBuildScriptHandoff.DeclinedApproval.None)
            {
                Label("status", buildDiagnosticLocation is not null
                    ? "Build access was declined. The scene stays open; the error is at " + buildDiagnosticLocation + "."
                    : (isUiDocument ? "The UI editor wasn’t opened." : GamesBuildScriptHandoff.DeclineNotice(decision.Declined))
                        + " " + relative + " stays in your game project.");
                return decision;
            }
            if (decision.FilesNotInitialized)
            {
                if (buildDiagnosticLocation is null)
                    TryOpenCodeDocument(relative);
                Label("status", GamesBuildScriptHandoff.FilesSetupNotice
                    + (buildDiagnosticLocation is null ? "" : " The error is at " + buildDiagnosticLocation + "."));
                return decision;
            }
            if (decision.Address is { } address && _navigate(address.Value, _action ?? Task.CompletedTask))
            {
                Label("status", buildDiagnosticLocation is not null
                    ? "Opened " + relative + " in Build." + (buildDiagnosticPosition is not null
                        ? " In Find and go to, enter " + buildDiagnosticPosition + "."
                        : "")
                    : "Opened " + relative + (isUiDocument ? " in the shared UI editor." : " in Build.") + " The Games scene stays open.");
                return default;
            }
        }
        if (isUiDocument)
            Label("status", "The shared UI editor couldn’t open " + relative + ". Open the same game folder in Build, then try again.");
        else if (buildDiagnosticLocation is not null)
            Label("status", "Build couldn’t open " + relative + ". The scene stays open; the error is at "
                + buildDiagnosticLocation + ".");
        else
            TryOpenCodeDocument(relative);
        return default;
    }

    /// <summary>Opening a project script or shader keeps its canonical Code
    /// document tab rather than replacing a level or Manage Game. Hosts without
    /// navigation keep the in-place editor fallback.</summary>
    private bool TryOpenCodeDocument(string relative)
    {
        if (_navigate is null || _project is null || !GamesCodeDocumentRoute.IsCodePath(relative)) return false;
        // The current code document already owns this file. Opening it again is
        // a no-op, not a reason to replace the tab with another document.
        if (_codeDocument is not null
            && string.Equals(_codeDocument.RelativePath, relative, StringComparison.Ordinal)) return true;
        var address = GamesCodeDocumentRoute.For(_project.Root, relative);
        // Restoring saved tabs has no current action; the host still owns the
        // tab lifetime, and the document's own session publishes when ready.
        if (!_navigate(address.Value, _action ?? Task.CompletedTask))
        {
            if (_action is null)
            {
                // The host may hold the saved code file's own tab already. The
                // current level or Manage Game tab must stay useful, so report
                // the existing tab instead of opening a second editor.
                Label("status", "Manage Game stays on Contents. " + relative
                    + " keeps its own saved code tab; open it from Contents.");
                return false;
            }
            throw new InvalidOperationException("The code file could not open in its own document tab. Manage Game remains on Contents.");
        }
        Label("status", "Opened " + relative + " in its own code document tab. Manage Game stays on Contents.");
        return true;
    }

    private string? LevelForCard(GodotProjectSnapshot project, ProjectChoice card)
    {
        foreach (var candidate in new[] { card.Scene,
            (_preferences.Projects ?? []).FirstOrDefault(item => item.Root == card.Root)?.Scene, project.MainScene })
        {
            var relative = candidate is null || candidate.Length == 0 ? null
                : GodotDiagnostics.SafeProjectRelativePath(candidate);
            if (relative is not null && relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
                && project.Files.Any(file => file.RelativePath == relative
                    && file.Kind == GodotFileKind.Scene && file.CanEdit)) return relative;
        }
        return project.Files.FirstOrDefault(file => file.Kind == GodotFileKind.Scene && file.CanEdit
            && file.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))?.RelativePath;
    }
    private async Task OpenSourceAsync(string relative, CancellationToken token, GodotSourceSnapshot? expectedCreatedSource = null,
        Action? sourceAdmitted = null)
    {
        var project = Project();
        var createdKind = relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? "scene" : "source file";
        var sameSelectedSource = _source?.RelativePath == relative;
        if (sameSelectedSource && expectedCreatedSource is null)
        { FollowOpenedScene(relative); sourceAdmitted?.Invoke(); return; }
        var previousSource = _source;
        var revision = _sourceRevision;
        var opened = await _workspace.ReadAsync(project.Root, relative, token);
        token.ThrowIfCancellationRequested();
        DemandSceneCreationContext(project, previousSource, revision);
        if (expectedCreatedSource is not null && (opened.RelativePath != expectedCreatedSource.RelativePath
            || opened.Sha256 != expectedCreatedSource.Sha256 || opened.Text != expectedCreatedSource.Text))
            throw new InvalidOperationException($"The created {createdKind} changed before it could open. The current source was retained; refresh and review the new {createdKind}.");
        GamesDraftStore? candidate = null;
        // A deleted current file can be explicitly recreated. Its new bytes must
        // pass the same admission checks, while its editor keeps the exclusive
        // journal lease until the replacement snapshot is accepted.
        var reuseDraftStore = sameSelectedSource && _draftStore is not null;
        try
        {
            candidate = reuseDraftStore ? _draftStore! : new GamesDraftStore(_statePath, project.Root, relative);
            var recovered = candidate.Read();
            // A crash between successful source publication and journal deletion is harmless.
            if (recovered is not null && recovered.Text == opened.Text)
            { candidate.Clear(); recovered = null; }
            if (expectedCreatedSource is not null && recovered is not null)
                throw new InvalidOperationException($"A recovery draft already exists for this {createdKind}. The current source and recovery draft were retained; open it in Development to review it.");
            if (reuseDraftStore) ClearDraft();
            else ReleaseCleanDraft();
            RetirePreparedHudReviews();
            _draftStore = candidate; candidate = null;
            _source = recovered?.Base ?? opened;
            FollowOpenedScene(relative);
            AssignSource();
            if (recovered is not null)
            {
                _assigning = true;
                try { Input("source").Text = recovered.Text; }
                finally { _assigning = false; }
                _sourceRevision++;
                _draftState = "Recovery copy saved";
                Label("status", recovered.Base.Sha256 == opened.Sha256
                    ? "Recovered an unsaved draft. Review and save it explicitly."
                    : "Recovered an unsaved draft, but the disk source changed. Saving will refuse the conflict; copy your draft before resolving it.");
            }
            _contentsBrowser?.Select(relative);
            PresentContentsBrowser();
            PresentSourceContext(relative, Input("source").Text ?? "");
            _selectionPreferenceChanged = true;
            _preferences = _preferences with { SelectedRoot = project.Root, SelectedFile = relative };
            // Callers that continue an explicit source-bound operation capture the
            // admitted editor session here, before preference publication can yield.
            sourceAdmitted?.Invoke();
            await SavePreferencesAsync(token);
            PresentSource();
        }
        finally { if (!reuseDraftStore) candidate?.Dispose(); }
    }
    // Bounded coalescing avoids a journal write for every keystroke without
    // postponing recovery indefinitely during continuous typing. An abrupt
    // process exit can lose edits not yet flushed by the UI dispatcher.
    internal void PersistDraftNow()
    {
        _draftTimer.Stop();
        if (_disposed || _draftStore is null || _source is null) return;
        try
        {
            if (HasDirtySource)
            {
                _draftStore.Write(_source, Input("source").Text ?? "");
                _draftState = "Recovery copy saved";
            }
            else ClearDraft();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or EncoderFallbackException)
        {
            _draftState = "Recovery copy failed";
            Label("status", "The unsaved draft is still in the editor, but recovery storage failed: " + e.Message);
        }
        PresentSource();
    }
    private void ClearDraft()
    {
        _draftTimer.Stop();
        _draftStore?.Clear();
        _draftState = "";
    }
    private void ReleaseCleanDraft()
    {
        DemandSaved();
        ClearDraft();
        _draftStore?.Dispose(); _draftStore = null;
    }
    private IStorageProvider Picker() => TopLevel.GetTopLevel(this)?.StorageProvider
        ?? throw new InvalidOperationException("The native file picker is unavailable.");
    private GodotProjectSnapshot Project() => _project ?? throw new InvalidOperationException("Open a game project first.");
    private string Executable()
    {
        // C# gameplay needs a distribution with its managed runtime, while an
        // ordinary project keeps the saved engine choice. Resolution never rewrites
        // that saved choice, and a missing compatible engine is reported here.
        var requiresCsharp = _project is { } project && GamesCsharpGameplay.IsGameplayProject(project);
        var executable = GodotProcessRunner.FindCompatibleExecutable(_preferences.Executable, requiresCsharp);
        if (executable is not null) return executable;
        throw new InvalidOperationException(requiresCsharp
            ? "This project has C# gameplay, but no .NET-enabled game engine is installed. " +
                "Install the .NET build of the game engine, or choose one from Engine override in the Run output drawer, then Play again."
            : "No installed game engine was found automatically. Choose one from Engine override in the Run output drawer, then run the project.");
    }
    private void DemandSaved()
    { if (HasDirtySource) throw new InvalidOperationException("Save the current draft before leaving it or running the disk version. If saving conflicts, copy your draft to preserve it before resolving the external change."); }
    private void DemandUnchangedSource(long revision)
    {
        if (_sourceRevision != revision)
            throw new InvalidOperationException("The source changed while files were loading. Your draft was preserved; save it before retrying.");
    }
    private void Mount(string key, Control control) { _controls[key] = control; _loader.BindAuthoredControl("games-" + key, _ => control); }
    private TextBox Input(string key) => (TextBox)_controls[key];
    private SelectingItemsControl Select(string key) => (SelectingItemsControl)_controls[key];
    private void Label(string key, string text)
    {
        CuiPropertyPresentation.Set(_controls[key], "Text", text, CuiPropertyLevel.Instance, "Games", order: 2);
        if (key == "status") { _statusRevision++; _statusMessage = text; }
    }
    private void RevealSavedHudPlayRefusal(Exception error)
    {
        if (_disposed) return;
        _showOutput = true;
        Label("diagnostic-summary", "Play did not start. Review the saved HUD attachment and try again.");
        Input("output").Text = error.Message;
    }
    private void Enabled(string key, bool value) => CuiPropertyPresentation.Set(_controls[key], "IsEnabled", value, CuiPropertyLevel.Instance, "Games", order: 2);
    // Run and Stop are host-mounted buttons. Their picture gate is applied
    // through the CUI property store, which owns the moved native control.
    private void Visible(string key, bool value)
    {
        var control = _controls[key];
        if (value) CuiPropertyPresentation.Remove(control, "IsVisible", CuiPropertyLevel.Overlay, "Games picture document");
        else CuiPropertyPresentation.Set(control, "IsVisible", false, CuiPropertyLevel.Overlay, "Games picture document", order: 2);
    }
    private void AssignSource()
    {
        CancelUiPaletteDrag(); _pendingUiDrop = null;
        _assigning = true;
        try
        {
            _codePresentation.SetLanguage(_source?.RelativePath);
            Input("source").Text = _source?.Text ?? "";
            Input("source").IsReadOnly = _source is null || _busy || _loadingProject || _retiring;
        }
        finally { _assigning = false; }
        PresentSource();
    }
    private void PresentSource()
    {
        Input("source").IsReadOnly = _source is null || _busy || _loadingProject || _retiring;
        Label("file-heading", _source?.RelativePath ?? _assetFile?.RelativePath ?? "Choose a source file");
        Label("file-state", _source is null ? (_assetFile is null ? "No source selected" : "Asset preview · read only") :
            $"UTF-8{(_source.Utf8Bom ? " BOM" : "")} · {(Input("source").Text ?? "").Count(c => c == '\n') + 1} lines · {(HasDirtySource ? "Unsaved draft" : "Saved source")}" +
            (string.IsNullOrEmpty(_draftState) ? "" : " · " + _draftState) +
            (_codePresentation.HighlightingLimited ? " · Highlighting limited for this file; all source remains editable" : ""));
        Enabled("save", _initialized && !_busy && !_loadingProject && !_retiring && HasDirtySource);
        Enabled("reload", _initialized && !_busy && !_loadingProject && !_retiring && _source is not null);
        PresentSceneCreation();
        PresentPosition();
        PresentGraphs();
        PresentProjectTasks();
    }
    private void PresentFiles()
    {
        if (_project is not null) SyncContentsBrowser(_project);
        var files = ContentsFiles().Select(file => new FileChoice(file)).ToArray();
        _presentingContentsBrowser = true;
        try
        {
            Select("files").ItemsSource = files;
            Select("contents-list").ItemsSource = files;
            var selectedPath = _contentsBrowser?.SelectedPath;
            var selected = files.FirstOrDefault(choice => choice.File.RelativePath == selectedPath)
                ?? files.FirstOrDefault();
            Select("files").SelectedItem = selected;
            Select("contents-list").SelectedItem = selected;
            if (selected is not null) _contentsBrowser?.Select(selected.File.RelativePath);
        }
        finally { _presentingContentsBrowser = false; }
        var listView = _contentsBrowser?.ViewMode != FileBrowserViewMode.Grid;
        _bindings.Set("Games.ContentsListView", listView);
        _bindings.Set("Games.ContentsGridView", !listView);
        PresentContentsDetails();
        var scope = _contentsFolder is null ? "in this project" : _contentsFolder.Length == 0 ? "in the project root" : "in " + _contentsFolder;
        Label("file-count", $"{files.Length} matching files {scope}" + (_project?.Truncated == true ? " · listing capped at the supported file limit" : ""));
        PresentContentsPath();
    }
    private void PresentProjects(string? openedRoot = null)
    {
        var selected = openedRoot ?? (Select("recent").SelectedItem as ProjectChoice)?.Root ?? _preferences.SelectedRoot;
        var query = Input("project-search").Text?.Trim() ?? "";
        var projects = (_preferences.Projects ?? []).Where(x => (x.Name + " " + x.Root).Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Pinned).ToArray();
        Select("recent").ItemsSource = projects;
        Select("recent").SelectedItem = projects.FirstOrDefault(x => x.Root == selected) ?? projects.FirstOrDefault();
        PresentLibrary(query);
        PresentProjectCard();
    }
    private void PresentProjectCard()
    {
        var card = Select("recent").SelectedItem as ProjectChoice;
        Label("card-name", card?.Name ?? "");
        Label("card-preview", card?.Name ?? "");
        Label("card-scene", card is null ? "" : (card.Scene ?? "Project") + " · Saved locally");
        Label("location", card?.Root ?? "");
        _bindings.Set("Games.LibraryViewsTitle", card is null ? "Project views" : card.Name + " views");
        Enabled("card-art", _initialized && !_busy && !_loadingProject && !_retiring && card is not null && !HasDirtySource);
        CuiPropertyPresentation.Set(_controls["pin"], "Content", card?.Pinned == true ? "Unpin" : "Pin", CuiPropertyLevel.Instance, "Games", order: 2);
    }
    private bool IsNarrowLayout => Bounds.Width is > 0 and < 850;

    private void Layout()
    {
        var narrow = IsNarrowLayout;
        _bindings.Set("Games.Padding", narrow ? "12" : "24");
        // Bound the selected-file context to a compact band so the thumbnail grid
        // keeps the larger share of the page. The Contents destination then has
        // independently scrolling regions instead of one long document scrolled
        // as a whole.
        var pageHeight = Bounds.Height > 0 ? Bounds.Height : 900;
        _bindings.Set("Games.ContentsSecondaryHeight",
            Math.Clamp((int)pageHeight - 520, 0, 220).ToString(System.Globalization.CultureInfo.InvariantCulture));
        // Match Atlas container breakpoints against the actual app width, not the display.
        var width = Bounds.Width > 0 ? Bounds.Width : 1440;
        var stackedProject = width <= 760;
        var stackedHeading = width <= 500;
        var viewColumns = width <= 500 ? 2 : width <= 1000 ? 3 : 5;
        _bindings.Set("Games.LibraryHeadingColumns", stackedHeading ? "1fr" : "1fr Auto");
        _bindings.Set("Games.LibraryHeadingRows", stackedHeading ? "Auto Auto" : "Auto");
        _bindings.Set("Games.LibraryHeadingColumn", stackedHeading ? 0 : 1);
        _bindings.Set("Games.LibraryHeadingRow", stackedHeading ? 1 : 0);
        var available = Math.Max(0, width - (narrow ? 24 : 48) - 20);
        _bindings.Set("Games.LibrarySearchWidth", stackedHeading ? available : Math.Min(280, available));
        _bindings.Set("Games.LibraryProjectWidth", Math.Min(980, available));
        _bindings.Set("Games.RoomForOpen", width >= 560);
        _bindings.Set("Games.HeroSpace", Math.Clamp((int)(pageHeight * .27 - 92), 0, 270));
        _bindings.Set("Games.NewGameWidth", Math.Min(464, Math.Max(220, width - 30)));
        _bindings.Set("Games.NewGameHeight", Math.Max(160, pageHeight - 32));
        _bindings.Set("Games.LibraryProjectColumns", stackedProject ? "1fr" : "4fr 5fr");
        _bindings.Set("Games.LibraryProjectRows", stackedProject ? "Auto Auto" : "Auto");
        _bindings.Set("Games.LibraryInfoColumn", stackedProject ? 0 : 1);
        _bindings.Set("Games.LibraryInfoRow", stackedProject ? 1 : 0);
        _bindings.Set("Games.LibraryArtHeight", stackedProject ? 185 : 210);
        _bindings.Set("Games.LibraryInfoPadding", stackedHeading ? "19" : "23");
        _bindings.Set("Games.LibraryViewColumns", string.Join(" ", Enumerable.Repeat("1fr", viewColumns)));
        _bindings.Set("Games.LibraryViewRows", string.Join(" ", Enumerable.Repeat("Auto", (5 + viewColumns - 1) / viewColumns)));
        _bindings.Set("Games.LibraryViewPadding", stackedHeading ? "15" : "18");
        for (var index = 0; index < 5; index++)
        {
            _bindings.Set("Games.LibraryViewColumn" + index, index % viewColumns);
            _bindings.Set("Games.LibraryViewRow" + index, index / viewColumns);
        }
        _bindings.Set("Games.Columns", narrow ? "1fr" : "240 1fr");
        _bindings.Set("Games.Rows", narrow ? "Auto Auto" : "Auto");
        _bindings.Set("Games.EditorColumn", narrow ? 0 : 1); _bindings.Set("Games.EditorRow", narrow ? 1 : 0);
        LayoutLevel();
        LayoutAuthoring(narrow);
        LayoutGraphs(Bounds.Width is > 0 and < 1180);
    }
    private void Present()
    {
        var destination = _activeView is "assets" or "settings" ? _activeView : _activeView == "projects" ? "projects" : "scene";
        // The picture document is a project-bound document tab: only its own
        // picture view is shown, never a Manage Game destination behind it.
        var pictureDocument = _pictureDocument is not null && _activeView == "picture";
        _bindings.Set("Games.EngineStatus", _project is not null || _ownedRunCancellation is not null || _runner.IsRunning);
        // Run starts a saved scene, never the open picture, graph or script.
        // Keep the existing Manage Game and scene routes, and never hide an owned Stop.
        var sourceDocument = _codeDocument is not null
            || _activeView == "development" && !IsSceneSource;
        Visible("run-engine", !pictureDocument && !sourceDocument);
        Visible("stop", !pictureDocument && !sourceDocument
            || _ownedRunCancellation is not null || _runner.IsRunning);
        _bindings.Set("Games.EngineRunning", _ownedRunCancellation is not null || _runner.IsRunning || _authoringVisible || _enginePreview);
        _bindings.Set("Games.EngineDiagnostics", !_showProjects);
        _bindings.Set("Games.Library", !ShowNativeGame);
        _bindings.Set("Games.LegacyProjectActions", _project != null && !ShowNativeGame);
        _bindings.Set("Games.LibraryPage", !pictureDocument && !ShowNativeGame && destination == "projects");
        _bindings.Set("Games.ManageGameHeader", !pictureDocument && !ShowNativeGame && destination != "projects"
            && _levelDocument is null && _codeDocument is null);
        _bindings.Set("Games.PictureDocument", pictureDocument);
        _bindings.Set("Games.Projects", !pictureDocument && destination == "projects");
        _bindings.Set("Games.Scene", !pictureDocument && destination == "scene");
        _bindings.Set("Games.ContentsView", !pictureDocument && destination == "assets");
        _bindings.Set("Games.SettingsView", !pictureDocument && destination == "settings");
        _bindings.Set("Games.ContentsCreate", _showContentsCreate);
        PresentNewProject();
        PresentCanonical();
        PresentLevel();
        if (ShowNativeGame) Label("project", _canonicalProject!.Name);
        else if (_project != null) Label("project", _project.Name);
        _bindings.Set("Games.HudAttachReview", _pendingHudReview is not null);
        Enabled("hud-attach-apply", _pendingHudReview is not null && !_busy);
        Enabled("hud-attach-cancel", _pendingHudReview is not null && !_busy);
        // The native engine surface is a raised child window, not page content.
        // A CUI modal or menu cannot cover it, so remove the surface while either
        // is open and restore the same visible region when the last one closes.
        // The fallback declarative viewport paints underneath in the meantime.
        UpdateSurfaceOcclusion();
        _bindings.Set("Games.Generated", _contentsBrowser?.ShowGenerated == true);
        _bindings.Set("Games.SourcePane", _activeView == "development");
        // The engine status row belongs to an open project. A refusal while choosing a
        // project (no folder picked, no native picker, no open project) is reported
        // beside the project actions instead, so the click is never a silent no-op.
        var notice = destination == "projects" && !ShowNativeGame && !_showNewProject && !string.IsNullOrWhiteSpace(_statusMessage)
            && !_statusMessage.StartsWith("Opening a project reads its files.", StringComparison.Ordinal);
        _bindings.Set("Games.ProjectNotice", notice ? _statusMessage : "");
        _bindings.Set("Games.ProjectNoticeVisible", notice);
        // Contents is a project-scoped browser. When no project is open it shows a
        // short empty state and keeps file creation/import actions disabled rather
        // than presenting a blank grid that looks like an empty project.
        _bindings.Set("Games.ContentsReady", _project is not null);
        _bindings.Set("Games.ContentsEmpty", _project is null);
        _bindings.Set("Games.CanSaveNative", _initialized && !_busy && !_loadingProject && !_retiring
            && _project is not null
            && !_project.Files.Any(file => file.RelativePath == "project.9to1game"));
        _bindings.Set("Games.Development", _activeView == "development");
        _bindings.Set("Games.Output", _showOutput);
        foreach (var key in "open reopen pin save-native new-project projects scene assets contents settings development refresh open-file choose-runtime copy-help open-chat build create-project assets-refresh settings-refresh open-project-config open-export-config output-toggle open-scene-creation contents-create-level new-scene contents-add contents-import contents-up contents-create-close contents-import-files asset-add asset-import contents-generated asset-generated settings-apply settings-revert settings-open-preset-source settings-filter settings-keys settings-value settings-choice".Split(' '))
            Enabled(key, _initialized && !_busy && !_loadingProject && !_retiring);
        foreach (var key in "3d 2d ui editor play".Split(' ')) Enabled(key, _initialized && !_busy && !_loadingProject && !_retiring && _project is not null && (!HasDirtySource || IsSceneSource));
        foreach (var key in "card-development card-3d card-2d card-ui card-dev card-play".Split(' '))
            Enabled(key, _initialized && !_busy && !_loadingProject && !_retiring && Select("recent").SelectedItem is ProjectChoice && !HasDirtySource);
        Enabled("card-art", _initialized && !_busy && !_loadingProject && !_retiring && Select("recent").SelectedItem is ProjectChoice && !HasDirtySource);
        Enabled("check", _initialized && !_busy && !_loadingProject && !_retiring && _project is not null && !HasDirtySource);
        Enabled("stop", _ownedRunCancellation is not null || _receivingRunOutput || _runner.IsRunning);
        Enabled("contents-relocate", _contentsRelocation is not null && _initialized && !_busy && !_loadingProject && !_retiring);
        var projectScopedActions = _project is not null && _initialized && !_busy && !_loadingProject && !_retiring;
        foreach (var key in "contents-add contents-import contents-create-level contents-create-folder contents-import-files contents-up contents-generated asset-add asset-import asset-generated new-folder new-script new-material new-prefab new-scene-from-contents new-interface-from-contents".Split(' '))
            Enabled(key, projectScopedActions);
        if (string.IsNullOrEmpty(_settingsSummary))
            _settingsSummary = _project is null
                ? "Open a project to read its saved input, rendering, physics, dependency and export settings."
                : "Reading the saved project settings…";
        Label("settings-summary", _settingsSummary);
        ToolTip.SetTip(_controls["settings-summary"], _settingsSummary);
        PresentSource(); PresentBrowsing(); PresentAuthoring(); LayoutAuthoring(IsNarrowLayout);
        PresentGraphAttachment();
        PresentProjectTasks();
    }
    private sealed record CloseSnapshot(GamesWorkspacePage Owner, GodotProjectSnapshot? Project,
        GodotSourceSnapshot? Source, long Revision);
    internal object? CaptureCloseSnapshot() => _initialized && !_disposed && !_retiring && PrepareToClose()
        ? new CloseSnapshot(this, _project, _source, _sourceRevision) : null;
    internal bool IsCloseSnapshotCurrent(object snapshot) => snapshot is CloseSnapshot captured
        && ReferenceEquals(captured.Owner, this) && ReferenceEquals(captured.Project, _project)
        && ReferenceEquals(captured.Source, _source) && captured.Revision == _sourceRevision
        && _initialized && !_disposed && !_retiring && !HasDirtySource && !HasActiveWork;
    internal void BeginPreparedClose(object snapshot)
    {
        if (!IsCloseSnapshotCurrent(snapshot)) throw new InvalidOperationException("Games changed after close preparation. Keep the draft open and prepare again.");
        _retiring = true; Present();
    }
    internal bool PrepareToClose()
    {
        if (HasDirtySource || HasActiveWork)
        { Label("status", "Save the current source and stop the owned run before closing Games. The project and draft remain open."); return false; }
        return true;
    }
    public void Dispose()
    {
        if (_disposed) return;
        if (HasActiveWork || HasDirtySource) throw new InvalidOperationException("Settle Games work and save its draft before retirement.");
        if (_authoringBridge is not null || _authoringLease is not null)
            throw new InvalidOperationException("Drain the trusted authoring renderer before retiring its native surface.");
        ReleaseCleanDraft();
        CancelUiPaletteDrag();
        CancelAssetDrag();
        _liveTimer.Stop(); _layoutSaveTimer.Stop();
        ClearAssetTiles();
        ClearAssetPreview();
        ClearPicturePreview();
        _runner.StateChanged -= OnEngineStateChanged;
        RetirePreparedHudReviews();
        _sceneTreePopup?.Dispose();
        _sceneTreePopup = null;
        _embeddedHost.Dispose();
        _graphCanvas.SetGraph(null, null, new());
        DisposeProjectTaskPresentation();
        ReleaseCsharpExportInspection();
        ReleaseCanonicalHudSessions();
        DisposeUe6EditorSession();
        _disposed = true; _draftTimer.Stop(); _lifetime.Cancel(); _lifetime.Dispose(); _loader.Dispose();
    }
}
