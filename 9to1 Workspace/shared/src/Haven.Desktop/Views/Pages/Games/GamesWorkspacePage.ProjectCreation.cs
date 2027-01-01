using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private string _newDimension = "2d";
    private sealed record NewProjectRequest(string Name, string Parent, string View, GameEngineKind Engine);

    private bool _showNewProject;
    private string? _newProjectParent;
    private string? _managedProjectsParentCache;
    private bool _presentingNewProject;
    private string _newProjectError = "";
    internal bool IsNewProjectOpen => _showNewProject;

    private void MountNewProjectControls()
    {
        Mount("new-project-name", new TextBox());
        Mount("new-project-destination", new TextBlock());
        foreach (var key in new[] { "dimension-flat", "dimension-depth" })
        {
            var option = new Button();
            Mount(key, option);
            option.Click += (_, _) =>
            {
                if (!_showNewProject || _disposed || _retiring || _busy) return;
                switch (key)
                {
                    case "dimension-flat": _newDimension = "2d"; break;
                    case "dimension-depth": _newDimension = "3d"; break;
                }
                _newProjectError = "";
                PresentNewProject();
            };
        }
        AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (!_showNewProject || _disposed || _retiring || _busy ||
                _controls["new-project-name"].GetVisualAncestors().OfType<Control>()
                    .FirstOrDefault(c => c.Name == "games-new-project-dialog") is not { } panel) return;
            if (new Avalonia.Rect(panel.Bounds.Size).Contains(args.GetPosition(panel))) return;
            args.Handled = true;
            CloseNewProjectDialog();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
            if (e.Key == Key.Enter && _showNewProject)
            {
                e.Handled = true;
                if (string.IsNullOrWhiteSpace(Input("new-project-name").Text)) NewProjectNotice("Enter a game name.");
                else if (_controls["project-create"].IsEnabled) await ActAsync("project-create");
            }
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
            throw new InvalidDataException("Choose a valid folder name without slashes or leading or trailing dots.");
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
        NewProjectNotice("");
        _showNewProject = true;
        Present();
        FocusNewProjectName();
        Label("status", "");
    }

    private void CloseNewProjectDialog(bool created = false)
    {
        _showNewProject = false;
        _newProjectError = "";
        NewProjectNotice("");
        if (created) Input("new-project-name").Text = "";
        if (!created) Label("status", "");
        Present();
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
        Avalonia.Threading.Dispatcher.UIThread.Post(TryApplyPendingFocus, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void PresentNewProject()
    {
        if (_presentingNewProject) return;
        _presentingNewProject = true;
        try
        {
            _bindings.Set("Games.NewProject", _initialized && _showNewProject);
            var ready = _initialized && !_busy && !_loadingProject && !_retiring && !_disposed;
            _bindings.Set("Games.NoDialog", !_showNewProject);
            if (!_showNewProject) return;
            var engine = _engineCatalog.Get(GameEngineKind.Unreal);
            var canCreate = engine.CanCreateCanonicalProject;
            _bindings.Set("Games.FlatGame", _newDimension == "2d");
            _bindings.Set("Games.SpatialGame", _newDimension == "3d");
            Enabled("new-project-name", ready);
            Input("new-project-name").IsReadOnly = !ready;
            foreach (var key in new[] { "dimension-flat", "dimension-depth",
                "new-project-browse", "project-create-cancel", "new-project-close" }) Enabled(key, ready);
            var parent = _newProjectParent ?? ManagedProjectsParent();
            _bindings.Set("Games.DestinationFull", parent);
            Label("new-project-destination", ShortGamePath(parent));
            var typed = Input("new-project-name").Text?.Trim() ?? "";
            var nameProblem = NewProjectNameProblem(typed);
            Enabled("project-create", ready && !HasDirtySource && canCreate && typed.Length > 0 && nameProblem.Length == 0);
            NewProjectNotice(HasDirtySource ? "Save your current draft first." :
                nameProblem.Length > 0 ? nameProblem : _newProjectError);
            Label("new-project-help", !canCreate
                ? engine.UnavailableReason ?? "Project creation is unavailable."
                : !engine.CanAuthorProjects
                    ? "Create and edit locally. Play requires a qualified UE6 editor."
                    : "The local UE6 editor is available.");
        }
        finally { _presentingNewProject = false; }
    }

    private NewProjectRequest CaptureNewProject() => new(
        Input("new-project-name").Text ?? "",
        _newProjectParent ?? ManagedProjectsParent(),
        _newDimension, GameEngineKind.Unreal);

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
        DemandSaved();
        if (request.Engine != GameEngineKind.Unreal || !_engineCatalog.Get(request.Engine).CanCreateCanonicalProject)
            throw new InvalidDataException("This installation cannot create a UE6 project.");
        await CreateCanonicalProjectFromDialogAsync(request, token);
    }

    internal async Task OpenProjectFromPickerAsync(
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> pick, CancellationToken token)
    {
        var projects = await pick(new FilePickerOpenOptions
        {
            Title = "Open existing game project",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("9to1 game project") { Patterns = [GamesCanonicalFormat.ProjectFileName] }
            ]
        });
        try
        {
            if (projects.Count == 1)
            {
                var path = projects[0].TryGetLocalPath() ?? throw new InvalidDataException("Choose a local game project.");
                if (Path.GetFileName(path) == GamesCanonicalFormat.ProjectFileName &&
                    Path.GetDirectoryName(path) is { } root && await _canonicalStore.DescribeAsync(root, token) is { } listing)
                {
                    if (!listing.IsValid) throw new InvalidDataException(listing.Error ?? "Check this game's project file.");
                    await OpenCanonicalAsync(listing.Root, token, savePreference: true, restored: false);
                    Label("status", "");
                }
                else throw new InvalidDataException("Choose a current project.9to1game file. Other formats have been left unchanged.");
            }
        }
        finally { foreach (var file in projects) file.Dispose(); }
    }

    private (string Key, Func<bool> StillRelevant)? _pendingFocus;
    private void FocusWhenAvailable(string key, Func<bool> stillRelevant)
    {
        _pendingFocus = (key, stillRelevant);
        Avalonia.Threading.Dispatcher.UIThread.Post(TryApplyPendingFocus,
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal void TryApplyPendingFocus()
    {
        if (_pendingFocus is not { } pending) return;
        if (_disposed || _retiring || !pending.StillRelevant()) { _pendingFocus = null; return; }
        if (!_controls.TryGetValue(pending.Key, out var control)
            || !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled) return;
        if (control.Focus()) _pendingFocus = null;
    }
}
