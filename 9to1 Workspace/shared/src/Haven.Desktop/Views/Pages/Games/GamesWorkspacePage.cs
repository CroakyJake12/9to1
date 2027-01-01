using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Canonical project authoring. Execution requires a separately qualified
/// Unreal Engine 6 installation and an explicit editor action.</summary>
internal sealed partial class GamesWorkspacePage : UserControl, IDisposable
{
    private sealed record Preferences(int Schema = 1, string[]? CanonicalProjects = null, string? CanonicalRoot = null,
        string[]? PinnedNativeGames = null, string[]? LevelPanels = null)
    {
        // Keep unrelated settings from existing profiles intact, without loading
        // executable paths or granting access to unregistered projects.
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; init; }
    }

    private readonly IGameEngineCatalog _engineCatalog;
    private readonly string _statePath;
    private readonly string _dataDirectory;
    private readonly Func<string>? _managedProjectsParentOverride;
    private readonly Func<CancellationToken, Task> _authorize;
    private readonly Func<string, Task, bool>? _navigate;
    private readonly Func<string, string, CancellationToken, Task<GamesBuildScriptHandoff.OpenDecision>>? _resolveBuildScript;
    private readonly Func<GamesSourceHelpRequest, CancellationToken, Task<string>>? _prepareHelp;
    private readonly GamesLevelDocumentRoute? _levelDocument;
    private readonly GamesCodeDocumentRoute? _codeDocument;
    private readonly GamesPictureDocumentRoute? _pictureDocument;
    private readonly CancellationTokenSource _lifetime;
    private readonly CuiControlLoader _loader = new(CreateGamesAtlasRegistry());
    private readonly CuiViewModel _bindings = new();
    private readonly Dictionary<string, Control> _controls = [];
    private Preferences _preferences = new();
    private readonly Func<string, long>? _observeListingVersion, _signalListingChange;
    private bool _busy, _loadingProject, _disposed, _retiring, _initialized;
    private long _sourceRevision, _sourceSession;
    private string _statusMessage = "";
    private Task? _action;

    internal bool HasDirtySource => _source is not null && _studioResourceText != _source.Text;
    internal bool IsRetiring => _retiring;
    internal bool HasActiveWork => AssistantWorking || _busy || _loadingProject || _ue6Busy || _ue6Starting ||
        _ue6Closing || _action is { IsCompleted: false } || _projectTaskStop is { IsCompleted: false };

    internal GamesWorkspacePage(IAppPaths paths, string profile, Func<CancellationToken, Task> authorize,
        CancellationToken lifetime, CuiThemePreferenceContext? theme = null,
        Func<string, Task, bool>? navigate = null,
        Func<GamesSourceHelpRequest, CancellationToken, Task<string>>? prepareHelp = null,
        IGamesProjectTaskSession? projectTasks = null, string? projectTasksUnavailable = null,
        GamesLevelDocumentRoute? levelDocument = null, GamesCodeDocumentRoute? codeDocument = null,
        GamesPictureDocumentRoute? pictureDocument = null,
        Func<string, string, CancellationToken, Task<GamesBuildScriptHandoff.OpenDecision>>? resolveBuildScript = null,
        Func<string, long>? observeListingVersion = null, Func<string, long>? signalListingChange = null,
        Func<string>? managedProjectsParent = null,
        IGameEngineCatalog? engineCatalog = null)
    {
        _managedProjectsParentOverride = managedProjectsParent;
        // Engine availability is observed from the machine. An unconfigured UE6
        // root reports unavailable; no UE6 capability is inferred from the spec.
        _engineCatalog = engineCatalog ?? new DefaultGameEngineCatalog(
            Ue6EngineProbe.Discover());
        _dataDirectory = paths.DataDirectory;
        _authorize = authorize; _navigate = navigate; _prepareHelp = prepareHelp; _resolveBuildScript = resolveBuildScript;
        _canonicalStore = new GamesCanonicalProjectStore(check =>
            Avalonia.Threading.Dispatcher.UIThread.InvokeAsync<Task>(() => _authorize(check)).GetTask().Unwrap());
        _observeListingVersion = observeListingVersion;
        _signalListingChange = signalListingChange;
        _levelDocument = levelDocument;
        _codeDocument = codeDocument;
        _pictureDocument = pictureDocument;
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
        Mount("status", new TextBlock());
        Mount("project-search", new TextBox());
        foreach (var key in new[] { "build", "new-project", "open", "create-project", "clear-search", "agent-back" })
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
        MountNewProjectControls();
        MountCanonicalControls();
        MountGameLibrary();
        MountAuthoringStudioControls();
        MountProjectTaskControls();
        MountResourceControls();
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
        _draftTimer.Tick += (_, _) => PersistDraftNow();
        InitializeProjectTasks();
        Input("project-search").TextChanged += (_, _) => PresentProjects();
        SizeChanged += (_, _) => Layout();
        PresentProjects();
        Layout(); Present();
    }

    internal async Task InitializeAsync(CancellationToken token)
    {
        await _authorize(token);
        await LoadPreferencesAsync(token);
        _loadingProject = true;
        try
        {
            await RestoreCanonicalProjectsAsync(token);
            await _authorize(token);
            if (_levelDocument != null || _codeDocument != null || _pictureDocument != null)
                await OpenSavedDocumentAsync(token);
            await _authorize(token);
            _initialized = true;
            PresentProjects();
        }
        finally
        {
            _loadingProject = false;
            Present();
        }
    }

    internal Task ActAsync(string action)
    {
        if (_disposed || _retiring) return Task.CompletedTask;
        if (action == "agent-stop") return StopProjectTaskAsync();
        if (!_initialized || _ue6Starting || _ue6Closing) return Task.CompletedTask;
        if (_busy || _loadingProject) return Task.CompletedTask;
        if (_showNewProject && action is not ("project-create" or "project-create-cancel" or "new-project-browse"))
            return Task.CompletedTask;
        var newProject = action == "project-create" ? CaptureNewProject() : null;
        var projectTask = CaptureProjectTaskAction(action);
        _busy = true; Present();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _action = RunActionAsync(action, start.Task, projectTask, newProject);
        start.SetResult();
        return _action;
    }

    private async Task RunActionAsync(string action, Task start, ProjectTaskAction? projectTask, NewProjectRequest? newProject)
    {
        await start;
        var token = _lifetime.Token;
        try
        {
            await _authorize(token);
            if (projectTask is not null) { await ActProjectTaskAsync(projectTask, token); return; }
            switch (action)
            {
                case "level.undo": case "level.redo": case "level.copy": case "level.delete":
                case "level.place": case "level.persist":
                    await ApplyLevelActionAsync(action, token);
                    break;
                case "game.pin":
                case "game.open":
                    await UseGameAsync(action == "game.pin", token);
                    break;
                case "clear-search": Input("project-search").Text = ""; Input("project-search").Focus(); break;
                case "agent-back":
                    _bindings.Set("Games.ResourceTasks", false);
                    break;
                case "projects":
                    DemandSaved();
                    await CloseUe6EditorSessionAsync();
                    _managingNative = false;
                    Label("status", "");
                    PresentProjects();
                    break;
                case "new-project": case "contents-new-project": OpenNewProjectDialog(); break;
                case "project-create":
                    if (newProject is null) throw new InvalidOperationException("The new game details were not captured. Retry creating the game.");
                    await CreateProjectFromDialogAsync(newProject, token); break;
                case "project-create-cancel": CloseNewProjectDialog(); break;
                case "new-project-browse": await ChooseNewProjectParentAsync(token); break;
                case "open":
                    DemandSaved();
                    await OpenProjectFromPickerAsync(options => Picker().OpenFilePickerAsync(options), token);
                    break;
                case "source-help": await PrepareSourceHelpAsync(token); break;
                case "source-build": await OpenSourceInBuildAsync(token); break;
                case "create-project": case "build": case "open-chat":
                    if (_navigate is null || !_navigate(action is "build" or "create-project" ? "9to1://dev" : "9to1://spaces", _action!))
                        throw new InvalidOperationException("The host could not open that workspace.");
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { if (!_disposed) Label("status", "Games operation cancelled."); }
        catch (Exception error)
        {
            if (_disposed) return;
            Label("status", error.Message);
            if (_showNewProject) SetNewProjectError(error.Message);
            if (ShowNativeGame) _canonicalNotice = error.Message;
            if (_creationGalleryOpen)
            {
                _studioResourceNotice = error.Message;
                BuildCreationGallery();
            }
        }
        finally
        {
            projectTask?.Selection?.PendingAdmission.Invalidate();
            _busy = false;
            if (!_disposed && !_retiring) Present();
        }
    }

    private IStorageProvider Picker() => TopLevel.GetTopLevel(this)?.StorageProvider
        ?? throw new InvalidOperationException("The native file picker is unavailable.");
    private void DemandSaved()
    { if (HasDirtySource) throw new InvalidOperationException("Save the current draft before leaving it or running the disk version. If saving conflicts, copy your draft to preserve it before resolving the external change."); }
    private void Mount(string key, Control control) { _controls[key] = control; _loader.BindAuthoredControl("games-" + key, _ => control); }
    private TextBox Input(string key) => (TextBox)_controls[key];
    private SelectingItemsControl Select(string key) => (SelectingItemsControl)_controls[key];
    private void Label(string key, string text)
    {
        CuiPropertyPresentation.Set(_controls[key], "Text", text, CuiPropertyLevel.Instance, "Games", order: 2);
        if (key == "status") { _statusMessage = text; PresentStatus(); }
    }
    private void Enabled(string key, bool value) => CuiPropertyPresentation.Set(_controls[key], "IsEnabled", value, CuiPropertyLevel.Instance, "Games", order: 2);

    private bool IsNarrowLayout => Bounds.Width is > 0 and < 850;

    private void Layout()
    {
        var narrow = IsNarrowLayout;
        _bindings.Set("Games.Padding", narrow ? "12" : "24");
        var pageHeight = Bounds.Height > 0 ? Bounds.Height : 900;
        var width = Bounds.Width > 0 ? Bounds.Width : 1440;
        var stackedHeading = width <= 500;
        _bindings.Set("Games.LibraryHeadingColumns", stackedHeading ? "1fr" : "1fr Auto");
        _bindings.Set("Games.LibraryHeadingRows", stackedHeading ? "Auto Auto" : "Auto");
        _bindings.Set("Games.LibraryHeadingColumn", stackedHeading ? 0 : 1);
        _bindings.Set("Games.LibraryHeadingRow", stackedHeading ? 1 : 0);
        var available = Math.Max(0, width - (narrow ? 24 : 48) - 20);
        _bindings.Set("Games.LibrarySearchWidth", stackedHeading ? available : Math.Min(280, available));
        _bindings.Set("Games.LibraryProjectWidth", Math.Min(980, available));
        _bindings.Set("Games.RoomForOpen", width >= 560);
        _bindings.Set("Games.NewGameWidth", Math.Min(464, Math.Max(220, width - 30)));
        _bindings.Set("Games.NewGameHeight", Math.Max(160, pageHeight - 32));
        LayoutLevel();
    }

    private void PresentProjects()
    {
        if (!_disposed) PresentLibrary(Input("project-search").Text?.Trim() ?? "");
    }

    private void Present()
    {
        if (_disposed) return;
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_showNewProject && !HasDirtySource;
        Enabled("open", ready);
        Enabled("new-project", ready && _engineCatalog.Get(GameEngineKind.Unreal).CanCreateCanonicalProject);
        Enabled("clear-search", ready);
        Enabled("build", ready && _navigate != null);
        Enabled("create-project", ready && _navigate != null);
        _bindings.Set("Games.Library", !ShowNativeGame);
        _bindings.Set("Games.LibraryPage", !ShowNativeGame);
        PresentStatus();
        PresentNewProject();
        PresentCanonical();
        PresentLevel();
        PresentProjectTasks();
    }

    private void PresentStatus()
    {
        var notice = !ShowNativeGame && !_showNewProject && !string.IsNullOrWhiteSpace(_statusMessage);
        _bindings.Set("Games.OperationNotice", ShowNativeGame && !string.IsNullOrWhiteSpace(_statusMessage));
        _bindings.Set("Games.ProjectNotice", notice ? _statusMessage : "");
        _bindings.Set("Games.ProjectNoticeVisible", notice);
        _bindings.Set("Games.TaskNotice", _statusMessage);
    }

    private sealed record CloseSnapshot(GamesWorkspacePage Owner, GamesCanonicalProject? Project,
        GamesSourceSnapshot? Source, long Revision);
    internal object? CaptureCloseSnapshot() => _initialized && !_disposed && !_retiring && PrepareToClose()
        ? new CloseSnapshot(this, _canonicalProject, _source, _sourceRevision) : null;
    internal bool IsCloseSnapshotCurrent(object snapshot) => snapshot is CloseSnapshot captured
        && ReferenceEquals(captured.Owner, this) && ReferenceEquals(captured.Project, _canonicalProject)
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
        { Label("status", "Finish the current operation and save or discard the source draft before closing Games."); return false; }
        return true;
    }
    public void Dispose()
    {
        if (_disposed) return;
        if (HasActiveWork || HasDirtySource) throw new InvalidOperationException("Settle Games work and save its draft before retirement.");
        ReleaseResource();
        DisposeProjectTaskPresentation();
        ReleaseCanonicalHudSessions();
        DisposeUe6EditorSession();
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _loader.Dispose();
    }
}
