using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private const string NewProjectScene = "scenes/main.tscn";
    private const string NewProjectScript = "scripts/Main.cs";
    private const string NewProjectHud = "Hud/main.cui";
    private const string NewProjectSceneText = "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n"
        + GodotLevelStyle.LevelProperty + " = true\n" + GodotLevelStyle.LightingProperty + " = \"in_world\"\n";
    private const string NewProjectScene3dText = "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node3D\"]\n"
        + GodotLevelStyle.LevelProperty + " = true\n" + GodotLevelStyle.LightingProperty + " = \"in_world\"\n";

    private sealed record NewProjectDimensionChoice(string Label, string View)
    { public override string ToString() => Label; }

    /// <summary>One selectable engine for a new game. <see cref="CanCreate"/> is
    /// true only when this build can actually create and open a project on that
    /// engine; a legacy engine is never silently substituted for UE6.</summary>
    private sealed record NewProjectEngineChoice(string Label, GameEngineKind Kind, bool CanCreate, string Detail)
    { public override string ToString() => Label; }

    private static readonly NewProjectDimensionChoice[] NewProjectDimensions =
    [
        new("2D scene", "2d"),
        new("3D scene", "3d")
    ];

    private sealed record NewProjectRequest(string Name, string Parent, string View);

    private bool _showNewProject;
    private string? _newProjectParent;
    private string _filesRegistrationNote = "";
    private string? _managedProjectsParentCache;
    private NewProjectEngineChoice[] _newProjectEngines = [];
    private bool _presentingNewProject;
    private string _newProjectError = "";
    internal bool IsNewProjectOpen => _showNewProject;

    private NewProjectEngineChoice[] BuildNewProjectEngines()
    {
        var ue6 = _engineCatalog.Get(GameEngineKind.Unreal);
        var legacy = _engineCatalog.Get(GameEngineKind.GodotLegacy);
        var ue6Label = ue6.CanAuthorProjects
            ? "Unreal Engine 6"
            : ue6.CanCreateCanonicalProject ? "Unreal Engine 6 — canonical only (editor not built)"
            : ue6.IsAvailable ? "Unreal Engine 6 — editor built, bridge pending" : "Unreal Engine 6 — not available";
        var ue6CanCreate = ue6.CanAuthorProjects || ue6.CanCreateCanonicalProject;
        var ue6Detail = ue6CanCreate
            ? ""
            : ue6.UnavailableReason ?? "The Unreal Engine 6 editor is unavailable in this build.";
        var legacyLabel = legacy.IsAvailable
            ? "Godot 4.7 — legacy compatibility"
            : "Godot 4.7 — not installed";
        return
        [
            new(ue6Label, GameEngineKind.Unreal, ue6CanCreate, ue6Detail),
            new(legacyLabel, GameEngineKind.GodotLegacy, legacy.CanAuthorProjects, legacy.UnavailableReason ?? "")
        ];
    }

    private void MountNewProjectControls()
    {
        Mount("new-project-name", new TextBox());
        Mount("new-project-destination", new TextBlock());
        Mount("new-project-dimension", new ComboBox { ItemsSource = NewProjectDimensions, SelectedIndex = 0 });
        _newProjectEngines = BuildNewProjectEngines();
        // Unreal Engine 6 is listed first because it is the new-work target; an
        // unavailable engine is shown with its real reason, never hidden behind
        // a silent fallback to the legacy engine.
        Mount("new-project-engine", new ComboBox { ItemsSource = _newProjectEngines, SelectedIndex = 0 });
        Select("new-project-engine").SelectionChanged += (_, _) =>
        {
            if (_showNewProject && !_disposed)
            {
                _newProjectError = "";
                PresentNewProject();
            }
        };
        Mount("new-project-notice", new TextBlock());
        Mount("new-project-help", new TextBlock());
        foreach (var key in new[] { "project-create", "project-create-cancel", "new-project-browse", "new-project-close" })
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key == "new-project-close" ? "project-create-cancel" : key);
        }
        Input("new-project-name").KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await ActAsync("project-create"); }
        };
        Input("new-project-name").TextChanged += (_, _) =>
        {
            if (_showNewProject && !_busy && !_disposed)
            {
                _newProjectError = "";
                PresentNewProject();
            }
        };
    }

    private void RefreshNewProjectEngines()
    {
        var combo = Select("new-project-engine");
        var previousKind = (combo.SelectedItem as NewProjectEngineChoice)?.Kind;
        _newProjectEngines = BuildNewProjectEngines();
        combo.ItemsSource = _newProjectEngines;
        combo.SelectedItem = previousKind is { } kind
            ? _newProjectEngines.FirstOrDefault(engine => engine.Kind == kind) ?? _newProjectEngines.FirstOrDefault()
            : _newProjectEngines.FirstOrDefault();
    }

    /// <summary>The managed parent every new game defaults to: the Games folder
    /// inside the canonical 9to1 Files workspace (Documents/9to1/Games, with the
    /// canonical fallback when Documents is unusable), so a created project is
    /// visible in Files and in Games without any manual folder preparation.</summary>
    private string ManagedProjectsParent() =>
        _managedProjectsParentOverride?.Invoke()
        ?? (_managedProjectsParentCache ??= Path.Combine(
            LocalWorkspaceFolders.ResolveDefaultRoot(_dataDirectory).RootDirectory,
            LocalWorkspaceFolders.KnownAppFolders.First(folder => folder.AppId == "games").FolderName));

    private static string ValidateNewProjectName(string? raw)
    {
        var name = raw?.Trim() ?? "";
        if (name.Length == 0)
            throw new InvalidDataException("Enter a name for the new game.");
        if (name.Length > 80)
            throw new InvalidDataException("The game name is too long. Use at most 80 characters.");
        if (name is "." or ".." || name.StartsWith('.')
            || name.EndsWith('.')
            || name.Any(character => char.IsControl(character)
                || character is '/' or '\\' or '"' or '*' or '?' or '<' or '>' or '|' or ':'
                || Path.GetInvalidFileNameChars().Contains(character)))
            throw new InvalidDataException("Choose a name without / \\ \" * ? < > | : or control characters. The name also becomes the project folder name, so it cannot start or end with a dot.");
        return name;
    }

    private string ResolveNewProjectParent(string? parentPath)
    {
        var managed = ManagedProjectsParent();
        var candidate = string.IsNullOrWhiteSpace(parentPath) ? managed : parentPath.Trim();
        if (!Path.IsPathFullyQualified(candidate))
            throw new InvalidDataException("Choose a folder on this device to create the game in.");
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        if (File.Exists(parent))
            throw new InvalidDataException(parent + " is a file, not a folder. Choose a folder to create the game in.");
        if (!Directory.Exists(parent))
        {
            // Only the managed default chain may be created implicitly: it is
            // Games' own workspace provisioning, not a user-chosen location.
            if (!string.Equals(parent, Path.TrimEndingDirectorySeparator(Path.GetFullPath(managed)), StringComparison.Ordinal))
                throw new InvalidDataException("That destination folder does not exist. Choose an existing folder, or use the default Games folder.");
            Directory.CreateDirectory(parent);
        }
        if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose a folder that is not a symbolic link to create the game in.");
        return parent;
    }

    private void OpenNewProjectDialog()
    {
        if (_disposed || _retiring) return;
        _newProjectParent ??= ManagedProjectsParent();
        _newProjectError = "";
        RefreshNewProjectEngines();
        NewProjectNotice("");
        _showNewProject = true;
        Present();
        FocusNewProjectName();
        Label("status", HasDirtySource
            ? "Save the current draft before creating a new game."
            : "Name the game and choose where it lives. Games creates the project folder and its first scene, starter C# script and starter CUI HUD.");
    }

    private void CloseNewProjectDialog(bool created = false)
    {
        _showNewProject = false;
        _newProjectError = "";
        NewProjectNotice("");
        if (created) Input("new-project-name").Text = "";
        Present();
        if (!created) Label("status", "New game cancelled. No project was created.");
        FocusWhenAvailable("new-project", () => !_showNewProject);
    }

    private void NewProjectNotice(string message)
    {
        Label("new-project-notice", message);
        _bindings.Set("Games.NewProjectNoticeVisible", !string.IsNullOrWhiteSpace(message));
    }

    private void SetNewProjectError(string message)
    {
        _newProjectError = message ?? "";
        NewProjectNotice(_newProjectError);
    }

    private static string NewProjectNameProblem(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { ValidateNewProjectName(raw); return ""; }
        catch (InvalidDataException error) { return error.Message; }
    }

    private void FocusNewProjectName()
    {
        FocusWhenAvailable("new-project-name", () => _showNewProject && !_disposed);
    }

    private void PresentNewProject()
    {
        if (_presentingNewProject) return;
        _presentingNewProject = true;
        try
        {
            _bindings.Set("Games.NewProject", _initialized && _showNewProject);
            var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed;
            var engine = Select("new-project-engine").SelectedItem as NewProjectEngineChoice
                ?? _newProjectEngines.FirstOrDefault()
                ?? new("Unreal Engine 6 — not available", GameEngineKind.Unreal, false,
                    "The Unreal Engine 6 editor is unavailable in this build.");
            // UE6 creates the canonical .9to1game/.scene project and its derived
            // staging only. Godot legacy creates its own compatible project.
            // Neither selection may fall through to the other engine's path.
            var canCreate = engine.CanCreate;
            var canonicalUe6 = engine.Kind == GameEngineKind.Unreal && canCreate;
            Enabled("new-project-name", ready);
            Input("new-project-name").IsReadOnly = !ready;
            Enabled("new-project-dimension", ready);
            Enabled("new-project-engine", ready);
            Enabled("new-project-browse", ready);
            Enabled("project-create", ready && !HasDirtySource && canCreate);
            Enabled("project-create-cancel", ready);
            Enabled("new-project-close", ready);
            var parent = _newProjectParent ?? ManagedProjectsParent();
            Label("new-project-destination", parent);
            var availability = canonicalUe6
                ? "Canonical project only. No UE6 editor binary is built, so it cannot open in the editor or Play yet."
                : canCreate ? "" : engine.Detail;
            if (_newProjectError.Length > 0) NewProjectNotice(_newProjectError);
            else NewProjectNotice(availability);
            var typed = Input("new-project-name").Text?.Trim() ?? "";
            var nameProblem = NewProjectNameProblem(typed);
            Label("new-project-help", HasDirtySource
                ? "Save the current draft before creating a new game."
                : nameProblem.Length > 0 ? nameProblem
                : engine.Kind == GameEngineKind.Unreal
                    ? (canCreate
                        ? "This creates the canonical .9to1game/.scene project and stages it. Canonical files remain editable here."
                        : "Choose the legacy compatibility engine or retry when UE6 is qualified.")
                    : "Legacy compatibility: creates " + parent + Path.DirectorySeparatorChar + typed +
                      " with its main scene, a starter C# script and a starter CUI HUD.");
        }
        finally { _presentingNewProject = false; }
    }

    private NewProjectRequest CaptureNewProject() => new(
        Input("new-project-name").Text ?? "",
        _newProjectParent ?? ManagedProjectsParent(),
        (Select("new-project-dimension").SelectedItem as NewProjectDimensionChoice)?.View ?? "2d");

    private async Task ChooseNewProjectParentAsync(CancellationToken token)
    {
        var picker = Picker();
        if (!picker.CanPickFolder) throw new NotSupportedException("The native folder picker is unavailable.");
        var folders = await picker.OpenFolderPickerAsync(new FolderPickerOpenOptions
        { Title = "Choose the folder to create the new game in", AllowMultiple = false });
        try
        {
            // Cancelling the picker keeps the destination already shown; nothing
            // is created and no typed name is lost.
            if (folders.Count == 0) return;
            if (folders.Count != 1) throw new InvalidOperationException("Choose one destination folder.");
            _newProjectParent = folders[0].TryGetLocalPath()
                ?? throw new NotSupportedException("Games project creation needs a local folder selected by the native picker.");
            _newProjectError = "";
            NewProjectNotice("");
            Present();
        }
        finally { foreach (var folder in folders) folder.Dispose(); }
    }

    private async Task CreateProjectFromDialogAsync(NewProjectRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The dialog's disabled Create button is not the only guard: Enter in the
        // name field reaches this method directly. Refuse before any folder or
        // project file is created, so a UE6 selection never becomes a Godot project.
        var engine = Select("new-project-engine").SelectedItem as NewProjectEngineChoice
            ?? _newProjectEngines.FirstOrDefault();
        if (engine is { Kind: GameEngineKind.Unreal } && engine.CanCreate)
        {
            // This path writes only canonical .9to1game/.scene files and GFA staging.
            // It never falls through to the Godot project scaffold below.
            await CreateCanonicalProjectFromDialogAsync(request, token);
            return;
        }
        if (engine is { Kind: GameEngineKind.Unreal })
            throw new InvalidDataException(
                "Creating a new game on Unreal Engine 6 is not available in this build. The reason is shown in the New game dialog.");
        if (engine is not null && !engine.CanCreate)
            throw new InvalidDataException(
                "The selected engine is not available in this build. The reason is shown in the New game dialog.");
        var created = await CreateNamedProjectAsync(request.Name, request.Parent, request.View, token);
        _showNewProject = false;
        Input("new-project-name").Text = "";
        _signalListingChange?.Invoke(created.Root);
        Present();
        Label("status", "Created a game project with its main scene, a starter C# script and a starter CUI HUD in " + created.Root +
            ". It is listed in Games." + _filesRegistrationNote +
            " Start from Contents to add or import content.");
    }

    /// <summary>The one New Game flow: a name and a parent destination. Games
    /// creates the managed project folder itself (no folder prepared in Files,
    /// no external editor, no hand-created engine files), writes the engine
    /// project and 9to1 manifest together, adds the main scene in the chosen
    /// dimension, a starter C# script and a starter CUI HUD, and only then
    /// opens and registers the project. A folder Games created is removed
    /// again when scaffolding fails part-way, so no half project remains.</summary>
    internal async Task<GodotProjectSnapshot> CreateNamedProjectAsync(string? rawName, string? parentPath, string dimensionView, CancellationToken token)
    {
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        var name = ValidateNewProjectName(rawName);
        if (dimensionView is not ("2d" or "3d"))
            throw new InvalidDataException("Choose a 2D or 3D main scene for the new game.");
        var parent = ResolveNewProjectParent(parentPath);
        var child = Path.Combine(parent, name);
        var childExisted = Directory.Exists(child);
        if (File.Exists(child))
            throw new InvalidDataException(child + " already exists as a file. Choose another name or destination.");
        if (childExisted && Directory.EnumerateFileSystemEntries(child).Any())
            throw new InvalidDataException(File.Exists(Path.Combine(child, "project.godot"))
                ? "A game project already exists in " + child + ". Use Open existing project to open it."
                : child + " already exists and is not empty. Choose another name or destination; Games will not overwrite anything in it.");
        if (!childExisted)
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(child);
        }
        return await CreateProjectInFolderAsync(child, name, dimensionView, ownsFolder: !childExisted, token);
    }

    /// <summary>Folder-based creation used by the dialog flow and by tests that
    /// already selected an empty folder. The folder must be empty; Games writes
    /// the whole initial structure through the ordinary non-overwriting writers
    /// and registers the project only after it opens as an admitted project.</summary>
    internal async Task<GodotProjectSnapshot> CreateProjectAsync(string path, string? name, CancellationToken token) =>
        await CreateProjectInFolderAsync(path, name, "2d", ownsFolder: false, token);

    private async Task<GodotProjectSnapshot> CreateProjectInFolderAsync(string path, string? name, string dimensionView, bool ownsFolder, CancellationToken token)
    {
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Choose an existing local folder for the new project.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(root))
            throw new InvalidDataException("Choose an existing empty folder. Games writes the project inside the folder you selected.");
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidDataException(File.Exists(Path.Combine(root, "project.godot"))
                ? "That folder already contains a game project. Use Open existing project to read it."
                : "Choose an empty folder. Games creates the new game project inside it without overwriting anything.");
        var operations = FileOperations();
        var bootstrap = _workspace as IGodotProjectBootstrap
            ?? throw new InvalidOperationException("This project provider cannot create a new project.");
        var projectName = name is null ? SafeProjectName(Path.GetFileName(root)) : ValidateNewProjectName(name);
        var sceneText = dimensionView == "3d" ? NewProjectScene3dText : NewProjectSceneText;
        var createdFiles = new List<(string Relative, string Sha256)>();
        var createdDirectories = new List<string>();
        var scaffoldComplete = false;
        try
        {
            token.ThrowIfCancellationRequested();
            // The writer publishes only project.godot and its manifest into the
            // empty folder (rolling both back itself if the manifest fails).
            // The initial structure is added afterwards through the ordinary
            // additions, which now see a real project.
            var engineProject = await bootstrap.CreateProjectAsync(root, projectName, NewProjectScene, token);
            createdFiles.Add(("project.godot", engineProject.Sha256));
            var manifestPath = Path.Combine(root, "project.9to1game");
            createdFiles.Add(("project.9to1game",
                Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(manifestPath, token)))));
            foreach (var directory in new[] { "scenes", "scripts", "Hud" })
            {
                token.ThrowIfCancellationRequested();
                await operations.CreateDirectoryAsync(root, directory, token);
                createdDirectories.Add(directory);
            }
            async Task CreateInitial(string relative, string text)
            {
                token.ThrowIfCancellationRequested();
                var created = await operations.CreateSourceAsync(root, relative, text, token);
                createdFiles.Add((relative, created.Sha256));
            }
            await CreateInitial(NewProjectScene, sceneText);
            // The starter script derives from the main scene root's type so
            // owner code written in it can use the chosen dimension's APIs.
            await CreateInitial(NewProjectScript,
                GodotGameplayScript.Template(NewProjectScript, dimensionView == "3d" ? "Node3D" : "Node2D"));
            await CreateInitial(NewProjectHud, NewProjectHudText(projectName));
            scaffoldComplete = true;
        }
        catch (OperationCanceledException)
        {
            RollbackNewProject(root, createdFiles, createdDirectories, ownsFolder);
            throw;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!scaffoldComplete)
            {
                var removed = RollbackNewProject(root, createdFiles, createdDirectories, ownsFolder);
                throw new InvalidOperationException(removed
                    ? "Games could not finish creating the new project in " + root + ". The files it had written there were removed and no project was registered. " + error.Message
                    : "Games could not finish creating the new project in " + root + ". Some files it wrote there could not be removed; check that folder before choosing another name. No project was registered. " + error.Message, error);
            }
            throw new InvalidOperationException("Created the new project files in " + root +
                ", but could not finish opening it. The complete project files remain there; use Open existing project to open them. " + error.Message, error);
        }

        var runtimeNote = "";
        try
        {
            token.ThrowIfCancellationRequested();
            await EnsureLevelRuntimeAsync(root, token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The project itself is already durable. Keep it usable and report the
            // missing runtime honestly; applying a level lighting style retries.
            runtimeNote = " The level runtime could not be installed: " + error.Message;
        }
        await OpenProjectAsync(root, token);
        token.ThrowIfCancellationRequested();
        var csharpNote = await ScaffoldCsharpProjectAsync(NewProjectScript, token);
        token.ThrowIfCancellationRequested();
        await RefreshFilesAsync(token);
        _signalListingChange?.Invoke(root);
        var filesNote = await RegisterCreatedProjectInFilesAsync(root, token);
        _filesRegistrationNote = filesNote;
        Label("status", "Created a game project with its main scene, a starter C# script and a starter CUI HUD. " +
            "It is listed in Games." + filesNote +
            " Start from Contents to add or import content." + runtimeNote + csharpNote);
        return Project();
    }

    /// <summary>Best-effort Files registration of the just-created project through
    /// the same Build registration the script handoff uses. Creation has already
    /// succeeded and the project is listed in Games either way; the returned note
    /// states the actual Files outcome and never claims a registration that did
    /// not happen. Declining the approvals keeps the declined journal semantics
    /// of the registration owner.</summary>
    private async Task<string> RegisterCreatedProjectInFilesAsync(string root, CancellationToken token)
    {
        if (_resolveBuildScript is null) return "";
        try
        {
            var decision = await _resolveBuildScript(root, NewProjectScript, token);
            if (decision.Address is not null) return " Registered in Files.";
            if (decision.FilesNotInitialized)
                return " " + Haven.Desktop.Services.GamesBuildScriptHandoff.FilesSetupNotice;
            if (decision.Declined != Haven.Desktop.Services.GamesBuildScriptHandoff.DeclinedApproval.None)
                return " " + Haven.Desktop.Services.GamesBuildScriptHandoff.DeclineNotice(decision.Declined)
                    + " Open its script in Build to register its files in Files.";
            return "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return " Files registration was cancelled; open its script in Build to register its files in Files.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            return " Files registration could not complete: " + error.Message;
        }
    }

    private static bool RollbackNewProject(string root, List<(string Relative, string Sha256)> files,
        List<string> directories, bool ownsFolder)
    {
        var removed = true;
        foreach (var (relative, sha256) in files)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (!File.Exists(path)) continue;
                var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
                if (!string.Equals(hash, sha256, StringComparison.Ordinal)) { removed = false; continue; }
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { removed = false; }
        }
        foreach (var directory in directories.OrderByDescending(static value => value.Length))
        {
            var path = Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { removed = false; }
        }
        if (ownsFolder)
        {
            try
            {
                if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root);
                else if (Directory.Exists(root)) removed = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { removed = false; }
        }
        return removed;
    }

    private static string NewProjectHudText(string projectName)
    {
        var escaped = projectName
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
        // The starter HUD follows the canonical new-page CUI template shape
        // (one top-level Page, literal attributes): the shared UI editor's
        // static preview refuses a bare Container root (DEVCP003), while the
        // Games HUD runtime mounts the same Page document.
        return "<Cui version=\"1\">\n" +
            "  <Page id=\"page\" accessible-name=\"Game HUD\">\n" +
            "    <Container id=\"content\" Type=\"Vertical Stack\" margin=\"16\" CellGap=\"12\">\n" +
            "      <Text id=\"title\" text=\"" + escaped + "\" font-size=\"20\" font-weight=\"Bold\" />\n" +
            "      <Text id=\"hint\" text=\"Your game HUD. Edit this CUI document in the UI editor.\" font-size=\"12\" />\n" +
            "    </Container>\n" +
            "  </Page>\n" +
            "</Cui>\n";
    }

    /// <summary>The native Open picker distinguishes a native 9to1 game project
    /// from a compatible engine project. A returned 9to1 manifest or project.godot
    /// resolves to the same canonical root; only the returned local file is admitted.</summary>
    internal async Task OpenProjectFromPickerAsync(
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> pick, CancellationToken token)
    {
        var projects = await pick(new FilePickerOpenOptions
        {
            Title = "Open existing game project",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Native game project") { Patterns = ["project.9to1game"] },
                new FilePickerFileType("Compatible engine project") { Patterns = ["project.godot"] }
            ]
        });
        try
        {
            if (projects.Count == 1)
            {
                await OpenProjectAsync(projects[0].TryGetLocalPath()
                    ?? throw new InvalidDataException("Choose a local game project."), token);
            }
        }
        finally { foreach (var file in projects) file.Dispose(); }
    }

    private static string SafeProjectName(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            if (character is '"' or '\\' or '\n' or '\r' or '\t' || char.IsControl(character)) continue;
            builder.Append(character);
            if (builder.Length == 80) break;
        }
        return builder.Length == 0 ? "Game" : builder.ToString();
    }
}
