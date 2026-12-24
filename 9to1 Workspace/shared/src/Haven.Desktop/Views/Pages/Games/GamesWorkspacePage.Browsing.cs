using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Infrastructure.Games;
using HavenOS.Files.Browsing;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private sealed record KindChoice(string Label, string? Key)
    { public override string ToString() => Label; }
    private sealed record DiagnosticChoice(GodotDiagnostic Diagnostic)
    {
        public override string ToString() => $"{Diagnostic.Severity}: " +
            (Diagnostic.DisplayLocation is { } location ? location + " · " : "") + Diagnostic.Message;
    }
    private sealed record NodeChoice(GodotSceneNode Node)
    { public override string ToString() => (Node.NodePath == "." ? Node.Name : Node.NodePath) + (Node.Type is { } type ? " · " + type : " · instance"); }
    // Keep at most one pending UI callback and one latest output snapshot. A noisy
    // project must not enqueue a separate large string and callback for every read.
    private sealed class CoalescedRunProgress(Action<string> present) : IProgress<string>, IDisposable
    {
        private readonly object _gate = new();
        private string? _latest;
        private bool _pending, _closed;
        public void Report(string value)
        {
            lock (_gate)
            {
                if (_closed) return;
                _latest = value;
                if (_pending) return;
                _pending = true;
            }
            Avalonia.Threading.Dispatcher.UIThread.Post(Deliver, Avalonia.Threading.DispatcherPriority.Background);
        }
        private void Deliver()
        {
            string? value;
            lock (_gate)
            {
                value = _latest; _latest = null; _pending = false;
                if (_closed) return;
            }
            if (value is not null) present(value);
        }
        public void Dispose()
        { lock (_gate) { _closed = true; _latest = null; } }
    }

    private readonly Image _assetImage = new() { Stretch = Stretch.Uniform, MaxHeight = 420 };
    private Bitmap? _assetBitmap;
    // The picture document tab shows its own decoded image, separate from the
    // Contents preview so closing either one never clears the other's pixels.
    private Bitmap? _pictureBitmap;
    private GodotProjectFile? _assetFile;
    // Contents-list selection, tracked separately from _assetFile (the
    // in-place asset preview): selecting a file reveals the assignment
    // panel without claiming a source/preview document is open.
    private GodotProjectFile? _contentsSelectedFile;
    private string? _sceneRelative;
    private long _runGeneration;
    private bool _receivingRunOutput;
    // Manage Game and the Scene drawer share one Files-based browser foundation.
    // Search, kind, folder, sort, selection and generated visibility are never
    // duplicated between the destination and the compact drawer.
    private ScopedFileBrowser? _contentsBrowser;
    // The Contents destination offers a real list and grid over the same browser
    // state, plus one details surface. The selection is shared, so switching views
    // never loses the user's place.
    private Bitmap? _contentsPreviewBitmap;
    private string? _contentsPreviewPath;
    private static readonly KindChoice[] ContentsKindChoices =
    [
        new("All files", null), new("Scripts", "script"), new("Scenes", "scene"),
        new("Visual scripts", "visual-script"), new("Resources", "resource"),
        new("Media", "asset"), new("Project", "project")
    ];
    private string? _contentsFolder => _contentsBrowser?.Folder;
    private bool _presentingContentsBrowser;
    private bool _showContentsCreate;
    internal bool IsContentsCreateOpen => _showContentsCreate;
    private sealed record ContentsRelocation(string Mode, string Source);
    private ContentsRelocation? _contentsRelocation;

    private sealed record SortChoice(string Label, FileBrowserSortKey Key, bool Descending)
    { public override string ToString() => Label; }
    private static readonly SortChoice[] ContentsSortChoices =
    [
        new("Name A–Z", FileBrowserSortKey.Name, false), new("Name Z–A", FileBrowserSortKey.Name, true),
        new("Type", FileBrowserSortKey.Kind, false), new("Size", FileBrowserSortKey.Size, true),
        new("Recently modified", FileBrowserSortKey.Modified, true)
    ];

    private void InitializeBrowsing()
    {
        foreach (var key in new[] { "file-kind", "asset-kind" })
        {
            var kind = Select(key);
            kind.ItemsSource = ContentsKindChoices;
            kind.SelectedIndex = 0;
            kind.SelectionChanged += (_, _) => SetContentsKind(kind.SelectedIndex);
        }
        var sort = Select("file-sort");
        sort.ItemsSource = ContentsSortChoices;
        sort.SelectedIndex = 0;
        sort.SelectionChanged += (_, _) =>
        {
            if (_presentingContentsBrowser || sort.SelectedItem is not SortChoice choice) return;
            _contentsBrowser?.SetSort(choice.Key, choice.Descending);
            PresentContentsBrowser();
        };
        foreach (var key in new[] { "file-search", "asset-search" })
            Input(key).TextChanged += (_, _) => SetContentsQuery(Input(key).Text ?? "");
        foreach (var key in new[] { "contents-folders", "asset-folders" })
        {
            var folder = Select(key);
            folder.SelectionChanged += (_, _) =>
            { if (folder.SelectedItem is FolderChoice choice) SetContentsFolder(choice.Path); };
        }
        Select("files").SelectionChanged += (_, _) =>
            SetContentsSelection((Select("files").SelectedItem as FileChoice)?.File.RelativePath);
        Select("contents-list").SelectionChanged += (_, _) =>
        {
            if (_presentingContentsBrowser) return;
            SetContentsSelection((Select("contents-list").SelectedItem as FileChoice)?.File.RelativePath);
        };
        AttachContentsContextMenu(Select("files"));
        AttachContentsContextMenu(Select("contents-list"));
        // The drawer thumbnail grid is the persistent browser surface; it offers
        // the identical contextual commands as the destination.
        AttachContentsContextMenu(Select("asset-tiles"));
        // A real file-manager drop imports into the shown folder through the same
        // non-overwriting writer and conflict review as the native multi-file picker.
        foreach (var key in new[] { "files", "contents-list", "asset-tiles" })
        {
            var target = Select(key);
            DragDrop.SetAllowDrop(target, true);
            target.AddHandler(DragDrop.DragOverEvent, OnContentsDragOver);
            target.AddHandler(DragDrop.DropEvent, OnContentsDrop);
        }
        foreach (var key in new[] { "files", "contents-list" })
        {
            var target = Select(key);
            target.DoubleTapped += async (_, _) => await ActAsync("open-file");
            target.KeyDown += async (_, e) =>
            { if (e.Key == Key.Enter) { e.Handled = true; await ActAsync("open-file"); } };
        }
        Select("asset-tiles").SelectionChanged += (_, _) =>
            SetContentsSelection((Select("asset-tiles").SelectedItem as AssetTile)?.RelativePath);
        Input("source").PropertyChanged += (_, e) =>
        { if (e.Property == TextBox.CaretIndexProperty) PresentPosition(); };
        KeyDown += async (_, e) =>
        {
            var editingText = e.Source is TextBox;
            var control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (control && e.Key == Key.C && !editingText)
            { e.Handled = true; await CopySelectedContentsPathAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); return; }
            if (control && e.Key == Key.S)
            { e.Handled = true; await ActAsync(IsSceneSource ? "save-scene" : "save"); return; }
            // The scene toolbar advertises New scene (Ctrl+N) and Open a scene
            // (Ctrl+O); both must actually work, including while a draft is typed.
            // Neither shortcut discards a draft: New only reveals its panel, and
            // Open refuses through the same saved-draft gate as its button.
            if (control && e.Key == Key.N)
            { e.Handled = true; await ActAsync("new-scene"); return; }
            if (control && e.Key == Key.O)
            { e.Handled = true; await ActAsync("open-scene"); return; }
            if (control && e.Key == Key.Z && !editingText)
            { e.Handled = true; await ActAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "history-redo" : "history-undo"); return; }
            if (control && e.Key == Key.Y && !editingText)
            { e.Handled = true; await ActAsync("history-redo"); return; }
            if (e.Key is Key.F5 or Key.F6 or Key.Escape)
            {
                if (await HandleEditorShortcutAsync(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
                    e.Handled = true;
                return;
            }
            if (control && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key == Key.M)
            { e.Handled = true; await ActAsync("viewport-maximise"); return; }
            // HUD authoring can give keyboard focus to the embedded native child.
            // Its toolbar does not advertise these Avalonia world-tool shortcuts.
            if (!editingText && IsAuthoring && !IsPreview && _activeView != "ui" && e.KeyModifiers == KeyModifiers.None)
            {
                var tool = e.Key switch
                {
                    Key.Q => "tool-select", Key.W => "tool-move", Key.E => "tool-rotate", Key.R => "tool-scale", _ => null
                };
                if (tool is not null)
                { e.Handled = true; await ActAsync(tool); }
            }
        };
        Select("diagnostics").SelectionChanged += (_, _) => PresentBrowsing();
        Select("scene-nodes").SelectionChanged += (_, _) => PresentBrowsing();
        Label("diagnostic-summary", "Run or check the project to collect diagnostics.");
        Label("scene-info", "Open a scene to inspect its scene hierarchy.");
        if (_controls["contents-icon"] is Image contentsIcon)
            contentsIcon.Source = ResolveGamesAtlasIcon("icon:puzzle", contentsIcon);
        PresentBrowsing();
        PresentContentsBrowser();
    }

    /// <summary>F5/F6/Escape handling shared by the Avalonia KeyDown path and
    /// the embedded host's grabbed-key path (the native game child owns X
    /// focus then, so no KeyDown reaches this page). Returns true when the
    /// shortcut was handled.</summary>
    private async Task<bool> HandleEditorShortcutAsync(Key key, bool shift)
    {
        if (key == Key.F5) { await ActAsync(shift ? "stop-preview" : "preview-toggle"); return true; }
        if (key == Key.F6) { await ActAsync("preview-restart"); return true; }
        if (key != Key.Escape) return false;
        if (_componentDirectoryOpen) { CloseComponentDirectory(); return true; }
        if (_creationGalleryOpen)
        {
            if (_creationView == "resource") { _creationView = "root"; BuildCreationGallery(); }
            else if (_creationView == "root") CloseCreationGallery();
            else NavigateCreationBack();
            return true;
        }
        if (_pendingHudReview is not null) { CancelPreparedHudReview(); return true; }
        if (_showNewProject) { CloseNewProjectDialog(); return true; }
        if (_cameraSettingsVisible) { DismissCameraSettingsPanel(); return true; }
        if (IsPreview || _enginePreview) { await ActAsync("stop-preview"); return true; }
        if (_treeFloating && !_treePinned) { _sceneTreePopup?.Dismiss(); OnSceneTreeDismissed(); return true; }
        if (_showContentsCreate) { CloseContentsCreate(); return true; }
        if (_showComponentDialog) { CloseComponentDialog(); return true; }
        if (_showSceneCreation) { CloseSceneCreation(); Present(); return true; }
        if (_maximisedViewport) { await ActAsync("viewport-maximise"); return true; }
        if (_assetDrag is not null) { CancelAssetDrag(); return true; }
        return false;
    }

    private void SetContentsQuery(string query)
    {
        if (string.Equals(_contentsBrowser?.Query ?? "", query, StringComparison.Ordinal)) return;
        _contentsBrowser?.SetQuery(query);
        if (!string.Equals(Input("file-search").Text ?? "", query, StringComparison.Ordinal))
            Input("file-search").Text = query;
        if (!string.Equals(Input("asset-search").Text ?? "", query, StringComparison.Ordinal))
            Input("asset-search").Text = query;
        PresentContentsBrowser();
    }

    private void SetContentsKind(int index)
    {
        if (_presentingContentsBrowser || index < 0) return;
        index = Math.Clamp(index, 0, ContentsKindChoices.Length - 1);
        _contentsBrowser?.SetKindFilter(ContentsKindChoices[index].Key);
        _presentingContentsBrowser = true;
        try
        {
            if (Select("file-kind").SelectedIndex != index) Select("file-kind").SelectedIndex = index;
            if (Select("asset-kind").SelectedIndex != index) Select("asset-kind").SelectedIndex = index;
        }
        finally { _presentingContentsBrowser = false; }
        PresentContentsBrowser();
    }

    private void SetContentsFolder(string? folder)
    {
        if (_presentingContentsBrowser) return;
        if (string.Equals(_contentsFolder, folder, StringComparison.Ordinal)) return;
        try { _contentsBrowser?.Navigate(folder); }
        catch (InvalidDataException error) { Label("status", error.Message); return; }
        PresentContentsFolders();
        PresentContentsBrowser();
        // A Create level dialog opened from Contents follows the folder the owner
        // moves to while it is still open, so its destination never goes stale.
        PresentSceneCreation();
    }

    private void SetContentsSelection(string? relative)
    {
        if (relative is null) return;
        if (string.Equals(_contentsBrowser?.SelectedPath, relative, StringComparison.Ordinal)) return;
        try { _contentsBrowser?.Select(relative); }
        catch (InvalidDataException) { return; }
        // Selecting a file in Contents is what reveals the assignment panel:
        // track the selection immediately, not only after opening the file.
        _contentsSelectedFile = _project?.Files.FirstOrDefault(file =>
            string.Equals(file.RelativePath, relative, StringComparison.Ordinal));
        _bindings.Set("Games.HasAsset", _assetFile is not null || _contentsSelectedFile is not null);
        if (_presentingContentsBrowser) return;
        _presentingContentsBrowser = true;
        try
        {
            var files = Select("files");
            if ((files.SelectedItem as FileChoice)?.File.RelativePath != relative)
                files.SelectedItem = files.Items.Cast<FileChoice>()
                    .FirstOrDefault(choice => choice.File.RelativePath == relative);
            var tiles = Select("asset-tiles");
            if ((tiles.SelectedItem as AssetTile)?.RelativePath != relative)
                tiles.SelectedItem = tiles.Items.Cast<AssetTile>()
                    .FirstOrDefault(tile => tile.RelativePath == relative);
            var list = Select("contents-list");
            if ((list.SelectedItem as FileChoice)?.File.RelativePath != relative)
                list.SelectedItem = list.Items.Cast<FileChoice>()
                    .FirstOrDefault(choice => choice.File.RelativePath == relative);
        }
        finally { _presentingContentsBrowser = false; }
        // The grid/list selection moved without a PresentFiles pass (for example
        // when reopening a project). Refresh the details so the selected tile and
        // the details surface never name different files.
        PresentContentsDetails();
    }

    private void PresentContentsBrowser()
    {
        PresentFiles();
        PresentAssetTiles();
    }

    private Image ContentsDetailPreview() => (Image)_controls["contents-detail-preview"];
    private Image ContentsDetailIcon() => (Image)_controls["contents-detail-icon"];

    /// <summary>Switches the shared browser between its real list and thumbnail
    /// grid without resetting folder, search, filter or selection.</summary>
    private void SetContentsView(FileBrowserViewMode mode)
    {
        _contentsBrowser?.SetViewMode(mode);
        PresentContentsBrowser();
    }

    private async Task CopySelectedContentsPathAsync(bool absolute)
    {
        var relative = _contentsBrowser?.SelectedPath;
        if (relative is null) { Label("status", "Select a project file before copying its path."); return; }
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = absolute ? _contentsBrowser!.Scope.FullPath(relative) : relative;
        await clipboard.SetTextAsync(text);
        Label("status", "Copied " + text + " to the clipboard.");
    }

    /// <summary>Populates the details surface from the selected project item. Image
    /// bytes are read through the owning project operation and disposed on change;
    /// unsupported formats keep an honest text-only detail.</summary>
    private void PresentContentsDetails()
    {
        var browser = _contentsBrowser;
        var selected = browser?.SelectedPath;
        var file = selected is null ? null : ContentsFiles().FirstOrDefault(item =>
            string.Equals(item.RelativePath, selected, StringComparison.Ordinal));
        var folder = file is null && selected is not null && browser?.Folders().Any(row =>
            string.Equals(row.Path, selected, StringComparison.Ordinal)) == true;
        _bindings.Set("Games.HasContentsSelection", file is not null || folder);
        if (selected is null || (file is null && !folder))
        {
            _contentsPreviewPath = null;
            _contentsPreviewBitmap?.Dispose(); _contentsPreviewBitmap = null;
            ContentsDetailPreview().Source = null;
            _bindings.Set("Games.HasContentsPreview", false);
            Label("contents-detail-name", ""); Label("contents-detail-kind", "");
            Label("contents-detail-path", ""); Label("contents-detail-meta", "");
            return;
        }
        var item = browser!.Item(selected);
        var isFolder = folder || item?.IsFolder == true;
        var name = isFolder ? Path.GetFileName(selected) : Path.GetFileName(selected);
        Label("contents-detail-name", name.Length == 0 ? browser.Scope.ScopeLabel : name);
        Label("contents-detail-kind", isFolder ? "Folder" : ContentsKindLabel(file!));
        Label("contents-detail-path", selected);
        var meta = isFolder
            ? "Project folder"
            : $"{file!.Bytes:N0} bytes · {(file.CanEdit ? "Editable source" : "Binary asset")}";
        if (file is not null && IsGeneratedContentsFile(file)) meta = $"{file.Bytes:N0} bytes · Generated file";
        if (item?.IsMainLevel == true) meta += " · Main level";
        Label("contents-detail-meta", meta);
        ContentsDetailIcon().Source = file is null
            ? ResolveGamesAtlasIcon("icon:folder", ContentsDetailIcon())
            : ResolveGamesAtlasIcon("icon:" + AssetIcon(file), ContentsDetailIcon());
        var previewable = file is not null && !isFolder && Path.GetExtension(file.RelativePath).ToLowerInvariant()
            is ".png" or ".jpg" or ".jpeg" or ".webp";
        _bindings.Set("Games.HasContentsPreview", previewable);
        if (!previewable)
        {
            _contentsPreviewPath = null;
            _contentsPreviewBitmap?.Dispose(); _contentsPreviewBitmap = null;
            ContentsDetailPreview().Source = null;
            return;
        }
        if (string.Equals(_contentsPreviewPath, selected, StringComparison.Ordinal) && _contentsPreviewBitmap is not null)
        {
            ContentsDetailPreview().Source = _contentsPreviewBitmap;
            return;
        }
        _contentsPreviewPath = selected;
        _ = LoadContentsPreviewAsync(selected!, _lifetime.Token);
    }

    private async Task LoadContentsPreviewAsync(string relative, CancellationToken token)
    {
        Bitmap? bitmap = null;
        try
        {
            var operations = _workspace as IGodotProjectFileOperations;
            if (operations is null) return;
            var project = _project;
            if (project is null) return;
            var preview = await operations.ReadAssetPreviewAsync(project.Root, relative, token);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(preview.Bytes, writable: false);
            bitmap = Bitmap.DecodeToWidth(stream, Math.Min(360, preview.Width));
            if (_disposed || _retiring || _contentsPreviewPath != relative)
            { bitmap.Dispose(); return; }
            _contentsPreviewBitmap?.Dispose();
            _contentsPreviewBitmap = bitmap; bitmap = null;
            if (_controls.ContainsKey("contents-detail-preview")) ContentsDetailPreview().Source = _contentsPreviewBitmap;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            bitmap?.Dispose();
            if (_disposed || _retiring) return;
            _bindings.Set("Games.HasContentsPreview", false);
            ContentsDetailPreview().Source = null;
            Label("contents-detail-meta", "Preview unavailable: " + error.Message);
        }
        finally { bitmap?.Dispose(); }
    }

    private GodotProjectFile[] ContentsFiles()
    {
        var project = _project;
        var browser = _contentsBrowser;
        if (project is null || browser is null) return [];
        var byPath = project.Files.ToDictionary(file => file.RelativePath, StringComparer.Ordinal);
        return browser.VisibleFiles()
            .Select(item => byPath.GetValueOrDefault(item.RelativePath))
            .Where(file => file is not null).Select(file => file!).ToArray();
    }

    /// <summary>Publishes the project snapshot into the shared Files browser foundation.
    /// The same model backs the Manage Game destination, the Scene drawer and the
    /// scene asset picker, so navigation and selection never diverge.</summary>
    private void SyncContentsBrowser(GodotProjectSnapshot project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (_contentsBrowser is null
            || !string.Equals(_contentsBrowser.Scope.RootPath, project.Root, StringComparison.Ordinal))
        {
            _contentsBrowser = new ScopedFileBrowser(new FileBrowserScope(
                "games", "Games", "games", "games-accent", project.Name, project.Root,
                FileBrowserPresentation.Full));
            // Contents opens as the thumbnail grid; the list remains one click away
            // and both share the identical browser state.
            _contentsBrowser.SetViewMode(FileBrowserViewMode.Grid);
        }
        ScheduleHudGeneratedContents(project);
        var main = project.MainScene is { } declared ? GodotDiagnostics.SafeProjectRelativePath(declared) : null;
        _contentsBrowser.SetItems(project.Files.Select(file => new FileBrowserItem(
            file.RelativePath,
            Path.GetFileName(file.RelativePath),
            ContentsKindKey(file),
            ContentsKindLabel(file),
            AssetIcon(file),
            file.Bytes,
            IsFolder: false,
            IsGenerated: IsGeneratedContentsFile(file),
            CanOpen: true,
            CanEdit: file.CanEdit,
            IsMainLevel: main is not null && string.Equals(main, file.RelativePath, StringComparison.Ordinal))),
            project.Directories ?? []);
        _presentingContentsBrowser = true;
        try
        {
            Select("file-sort").SelectedItem = ContentsSortChoices.FirstOrDefault(choice =>
                choice.Key == _contentsBrowser.SortKey && choice.Descending == _contentsBrowser.SortDescending)
                ?? ContentsSortChoices[0];
        }
        finally { _presentingContentsBrowser = false; }
    }

    /// <summary>Nested-folder label for the Contents folder list: the folder's own
    /// name indented by depth, never a flat slash-separated path. The complete
    /// project path stays available as the item tooltip / details path.</summary>
    internal static string ContentsFolderDisplayLabel(FileBrowserFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.IsRoot) return "Project root";
        var indent = folder.Depth > 1 ? new string(' ', (folder.Depth - 1) * 2) : "";
        return indent + folder.Label;
    }

    private static string ContentsKindKey(GodotProjectFile file)
    {
        if (IsGraphPath(file.RelativePath)) return "visual-script";
        return file.Kind switch
        {
            GodotFileKind.Scene => "scene",
            GodotFileKind.Script => "script",
            GodotFileKind.Resource => "resource",
            GodotFileKind.Asset => "asset",
            GodotFileKind.Project => "project",
            _ => "file"
        };
    }

    /// <summary>Engine-generated metadata (resource UIDs, import stubs and save
    /// journals) is not game content. It stays available behind the explicit
    /// Generated reveal so file aliases remain truthful.</summary>
    internal static bool IsGeneratedProjectFile(GodotProjectFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (string.Equals(file.RelativePath, "addons/9to1_level_runtime/level_runtime.gd", StringComparison.Ordinal)) return true;
        var name = Path.GetFileName(file.RelativePath);
        if (name is ".gdignore" or ".DS_Store") return true;
        if (name.StartsWith(".9to1-save-", StringComparison.Ordinal)) return true;
        var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
        return extension is ".uid" or ".import" or ".tmp" or ".bak";
    }

    private void ShowContentsCreate()
    {
        BeginContentsDialog(null);
        Input("new-path").Text = _contentsFolder is { Length: > 0 } folder ? folder + "/" : "";
        Present();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_showContentsCreate) return;
            Input("new-path").Focus();
            Input("new-path").CaretIndex = Input("new-path").Text!.Length;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        Label("status", "Add a folder or a real source file in Contents. Imported files keep their originals and are never overwritten.");
    }

    /// <summary>Opens the same contextual dialog for a rename or move, so the
    /// owner types one path instead of facing a permanent form. The selected
    /// item keeps its real bytes; saved references are checked before it moves.</summary>
    private void BeginContentsRelocation(string mode)
    {
        if (_contentsBrowser?.SelectedPath is not { } source) return;
        BeginContentsDialog(new ContentsRelocation(mode, source));
        Input("new-path").Text = source;
        Present();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_contentsRelocation?.Source != source) return;
            var input = Input("new-path");
            input.Focus();
            // Rename starts with the last name selected so typing replaces it;
            // Move keeps the whole path for a folder change.
            var slash = mode == "rename" ? source.LastIndexOf('/') : -1;
            input.SelectionStart = slash + 1;
            input.SelectionEnd = source.Length;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        Label("status", (mode == "rename"
                ? "Type the new name or path for " + source + "."
                : "Type the destination path for " + source + ".")
            + " Content is never overwritten and saved references are checked first.");
    }

    private void BeginContentsDialog(ContentsRelocation? relocation)
    {
        _contentsRelocation = relocation;
        _showContentsCreate = true;
        ContentsNotice("");
        _bindings.Set("Games.ContentsRelocate", relocation is not null);
        Label("contents-create-title", relocation is null ? "Add to Contents"
            : relocation.Mode == "rename" ? "Rename in Contents" : "Move in Contents");
        Label("contents-create-folder", relocation is null
            ? (_contentsFolder is { Length: > 0 } target ? "Creating inside " + target + "." : "Creating at the project root.")
            : "Relocating " + relocation.Source + ".");
        foreach (var key in new[] { "new-folder", "new-script", "new-material", "new-prefab", "new-scene-from-contents",
            "new-interface-from-contents", "contents-import-files", "import-asset", "graph-new" })
            if (_controls.TryGetValue(key, out var creation)) creation.IsVisible = relocation is null;
        if (_controls.TryGetValue("contents-relocate", out var relocate) && relocate is Button button)
        {
            button.Content = relocation?.Mode == "move" ? "Move" : "Rename";
            ToolTip.SetTip(button, relocation?.Mode == "move"
                ? "Move this item without overwriting content"
                : "Rename this item without changing its bytes");
        }
    }

    private void CloseContentsCreate(bool restoreFocus = true)
    {
        _showContentsCreate = false;
        _contentsRelocation = null;
        ContentsNotice("");
        _bindings.Set("Games.ContentsRelocate", false);
        Present();
        if (!restoreFocus) return;
        // The dialog's name field owns keyboard focus while it is open. Hiding
        // the dialog must return focus to the visible control that opens it,
        // not leave focus on a now-invisible text field. Closing is itself an
        // action, so wait until the action clears its busy state and re-enables
        // the opener rather than trying to focus a transiently disabled button.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _showContentsCreate) return;
            if (_controls.TryGetValue("contents-add", out var opener) && opener is Button button
                && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)
                button.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Renames or moves one project item without overwriting. A saved
    /// project file that still names the old path stops the operation, because
    /// Games does not rewrite owner references and a partial rewrite would corrupt
    /// a real project. The old bytes move unchanged; nothing is re-encoded.</summary>
    private async Task RelocateContentsAsync(CancellationToken token)
    {
        var relocation = _contentsRelocation
            ?? throw new InvalidOperationException("Choose Rename or Move from the Contents context menu first.");
        var project = Project();
        var source = relocation.Source;
        var typed = Input("new-path").Text?.Trim() ?? "";
        if (typed.Length == 0) throw new InvalidDataException("Enter the new name or project path.");
        // A typed bare name stays in the selected folder; a path uses its own folders.
        var currentFolder = AssetFolder(source);
        var destination = typed.Contains('/') ? typed
            : currentFolder != "/" ? currentFolder + "/" + typed : typed;
        if (string.Equals(destination, source, StringComparison.Ordinal))
            throw new InvalidDataException("Enter a different path; the selected item would not change.");
        // The engine and 9to1 open the project through these files. Moving either
        // one leaves a folder that can no longer be opened, so it is refused here
        // as well as in the project writer.
        if (IsProjectEntryPoint(source) || IsProjectEntryPoint(destination))
            throw new InvalidDataException("Games cannot rename or move " +
                (IsProjectEntryPoint(source) ? source : destination) +
                " because the engine and 9to1 open the project through that file. Relocate other project content.");
        // The embedded engine reads the saved file by path; moving it mid-run would
        // leave a stale world. Stop the owned run first.
        if (_runner.IsRunning || _previewDocument is not null)
            throw new InvalidOperationException("Stop the scene preview and its engine before renaming or moving project content.");
        if (_workspace is not IGodotProjectFileRelocation operations)
            throw new InvalidOperationException("This project provider cannot rename or move content.");
        if (project.Truncated)
            throw new InvalidOperationException("The project file list is incomplete, so Games cannot check every saved reference. Rename or move the item in the engine.");
        DemandSaved();
        var references = await operations.FindReferencesAsync(project.Root, source, token);
        if (references.Count > 0)
        {
            var shown = references.Count <= 5 ? string.Join(", ", references)
                : string.Join(", ", references.Take(5)) + " and " + (references.Count - 5) + " more";
            throw new InvalidDataException("Games refused to " + (relocation.Mode == "rename" ? "rename " : "move ") +
                source + " because saved project files still reference it: " + shown +
                ". Update those references first, or " + (relocation.Mode == "rename" ? "rename it" : "move it") + " in the engine.");
        }
        var result = await operations.MoveAsync(project.Root, source, destination, token);
        _contentsRelocation = null; _showContentsCreate = false;
        await RefreshFilesAsync(token);
        // Renaming the open file keeps the editor on the same asset at its new
        // path, so a later Save cannot recreate the old path. DemandSaved above
        // means the moved bytes are exactly the saved version.
        var followed = FollowRelocatedSource(result.OldRelativePath, result.NewRelativePath);
        if (followed) await SavePreferencesAsync(token);
        var target = AssetFolder(result.NewRelativePath);
        try { _contentsBrowser?.Navigate(target == "/" ? "" : target); }
        catch (InvalidDataException) { }
        PresentContentsFolders(); PresentContentsBrowser();
        SetContentsSelection(result.NewRelativePath);
        _bindings.Set("Games.ContentsRelocate", false);
        Present();
        Label("status", (relocation.Mode == "rename" ? "Renamed " : "Moved ") + result.OldRelativePath +
            " to " + result.NewRelativePath + ". Existing bytes were kept, nothing was overwritten, and no saved project file references the old path." +
            (followed ? " The editor followed the open file to its new path." : ""));
    }

    /// <summary>The two files through which one project is opened. Relocating either
    /// would leave a folder that can no longer be opened, so Games refuses it.</summary>
    private static bool IsProjectEntryPoint(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        return string.Equals(normalized, "project.godot", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "project.9to1game", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps the open editor on the same asset when its file or containing
    /// folder is relocated: the source path, recovery journal, level classification
    /// and remembered scene follow the new path. The bytes are unchanged.</summary>
    private bool FollowRelocatedSource(string oldPath, string newPath)
    {
        if (_source is not { } open) return false;
        var followed = open.RelativePath == oldPath ? newPath
            : open.RelativePath.StartsWith(oldPath + "/", StringComparison.Ordinal)
                ? newPath + open.RelativePath[oldPath.Length..] : null;
        if (followed is null) return false;
        var root = Project().Root;
        ReleaseCleanDraft();
        _source = open with { RelativePath = followed };
        _draftStore = new GamesDraftStore(_statePath, root, followed);
        foreach (var known in _sceneLevels.Where(pair => pair.Key == oldPath
            || pair.Key.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            _sceneLevels.Remove(known.Key);
            _sceneLevels[followed + known.Key[oldPath.Length..]] = known.Value;
        }
        _preferences = _preferences with { SelectedFile = followed,
            Projects = (_preferences.Projects ?? []).Select(choice => choice.Root == root
                && (choice.Scene == oldPath
                    || choice.Scene?.StartsWith(oldPath + "/", StringComparison.Ordinal) == true)
                ? choice with { Scene = followed + choice.Scene![oldPath.Length..] } : choice).ToArray() };
        AssignSource();
        UpdateAuthoringDocument();
        return true;
    }

    private async Task ActBrowsingAsync(string action, CancellationToken token)
    {
        switch (action)
        {
            case "new-script":
            {
                DemandSaved();
                var relative = NewScriptPath(NewPath());
                var text = Path.GetExtension(relative).ToLowerInvariant() switch
                {
                    GodotGameplayScript.Extension => GodotGameplayScript.Template(relative),
                    ".tscn" => "[gd_scene format=3]\n\n[node name=\"Root\" type=\"Node\"]\n",
                    _ => ""
                };
                await FileOperations().CreateSourceAsync(Project().Root, relative, text, token);
                var paired = await ScaffoldCsharpProjectAsync(relative, token);
                await RefreshFilesAsync(token);
                GamesBuildScriptHandoff.OpenDecision handoff = default;
                if (_navigate is not null && GamesCodeDocumentRoute.IsCodePath(relative))
                {
                    // The file is already saved. Release the originating modal
                    // before handing off so the scene remains usable on return.
                    // Leave focus to the document tab, not the scene's + Add.
                    if (GamesCsharpGameplay.IsScript(relative) && _showContentsCreate)
                        CloseContentsCreate(restoreFocus: false);
                    handoff = await OpenEditableCodeDocumentAsync(relative, token);
                }
                else await OpenSourceAsync(relative, token);
                var summary = "Created " + relative + (handoff.Declined != GamesBuildScriptHandoff.DeclinedApproval.None
                    ? ". " + GamesBuildScriptHandoff.DeclineNotice(handoff.Declined) : ". Existing files were preserved.") + paired;
                if (handoff.FilesNotInitialized) summary = GamesBuildScriptHandoff.FilesSetupNotice + " " + summary;
                Input("new-path").Text = "";
                if (_showContentsCreate)
                {
                    ContentsNotice(summary);
                    FocusContentsPath();
                }
                Label("status", summary);
                break;
            }
            case "new-folder":
            {
                DemandSaved();
                var relative = NewPath().TrimEnd('/');
                await FileOperations().CreateDirectoryAsync(Project().Root, relative, token);
                await RefreshFilesAsync(token);
                try { _contentsBrowser?.Navigate(relative); }
                catch (InvalidDataException) { }
                PresentContentsFolders(); PresentContentsBrowser();
                Input("new-path").Text = relative + "/";
                ContentsNotice("Created folder " + relative + ". Add content here or type another path.");
                FocusContentsPath();
                Label("status", "Created folder " + relative + ". Import a file here or create a source file.");
                break;
            }
            case "new-scene-from-contents":
            case "new-interface-from-contents":
            {
                if (!HasDirtySource && _project is not null)
                {
                    OpenSceneCreationFromContents(
                        action == "new-interface-from-contents" ? "new_interface" : "new_scene",
                        action == "new-interface-from-contents" ? 1 : 0,
                        returnFocus: "contents-add");
                    Label("status", "Choose the scene root and create it in the project. Games never leaves a placeholder scene.");
                }
                else Label("status", "Save the current source before creating a scene.");
                break;
            }
            case "contents-new-scene":
            {
                // The contextual creation route reuses the real Create level panel,
                // because the level type and lighting are explicit owner choices.
                if (!HasDirtySource && _project is not null)
                {
                    var relative = UniqueContentsPath("new_scene", ".tscn", underscore: true);
                    var folder = _contentsFolder;
                    var file = folder is { Length: > 0 } current
                        && relative.StartsWith(current + "/", StringComparison.Ordinal)
                        ? relative[(current.Length + 1)..] : relative;
                    // Prefill with the bare level name; creation adds the
                    // scene extension and the browsed folder itself.
                    file = Path.GetFileNameWithoutExtension(file);
                    OpenSceneCreationFromContents(file, 0);
                    Label("status", "Choose the new level's dimensionality and lighting, then create it.");
                }
                else Label("status", "Save the current source before creating a level.");
                break;
            }
            case "contents-new-folder":
            {
                DemandSaved();
                var project = Project();
                var relative = UniqueContentsPath("New folder", "", underscore: false);
                await FileOperations().CreateDirectoryAsync(project.Root, relative, token);
                await RefreshFilesAsync(token);
                try { _contentsBrowser?.Navigate(relative); }
                catch (InvalidDataException) { }
                PresentContentsFolders(); PresentContentsBrowser();
                Label("status", "Created folder " + relative + " in " + project.Name
                    + ". Add content here or drag it into the scene.");
                break;
            }
            case "contents-new-script":
                // This context command opens the same named dialog as + Add.
                // The new-script button is the only confirmation and write route.
                DemandSaved();
                ShowContentsCreate();
                ContentsNotice("Name the C# script, then choose New C# script.");
                break;
            case "contents-new-material":
            {
                DemandSaved();
                var project = Project();
                var relative = UniqueContentsPath("new_material", ".tres", underscore: true);
                const string text = "[gd_resource type=\"StandardMaterial3D\" format=3]\n\n[resource]\nalbedo_color = Color(1, 1, 1, 1)\n";
                await FileOperations().CreateSourceAsync(project.Root, relative, text, token);
                await RefreshFilesAsync(token);
                await OpenSourceAsync(relative, token);
                Label("status", "Created " + relative + " in " + project.Name
                    + " and opened it. Existing files were preserved.");
                break;
            }
            case "contents-new-prefab":
            {
                DemandSaved();
                var project = Project();
                var relative = UniqueContentsPath("new_prefab", ".tscn", underscore: true);
                await CreatePrefabAsync(project, relative, token);
                Label("status", "Created prefab " + relative + " in " + project.Name
                    + ". Drag it into a scene to place a copy of its entities.");
                break;
            }
            case "contents-new-graph":
            {
                if (!HasDirtySource && _project is not null)
                {
                    Input("new-path").Text = UniqueContentsPath("new_gameplay", ".9to1graph.json", underscore: true);
                    await CreateGraphAsync(CaptureGraphAction("graph-new"), token);
                }
                else Label("status", "Save the current source before creating a visual script.");
                break;
            }
            case "new-material":
            {
                DemandSaved();
                var relative = NewPath();
                if (relative.EndsWith('/')) relative += "new_material.tres";
                else if (!relative.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)
                    && !relative.EndsWith(".material", StringComparison.OrdinalIgnoreCase)
                    && !relative.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
                    relative += ".tres";
                const string text = "[gd_resource type=\"StandardMaterial3D\" format=3]\n\n[resource]\nalbedo_color = Color(1, 1, 1, 1)\n";
                await FileOperations().CreateSourceAsync(Project().Root, relative, text, token);
                await RefreshFilesAsync(token);
                await OpenSourceAsync(relative, token);
                Input("new-path").Text = "";
                ContentsNotice("Created " + relative + " and opened it.");
                FocusContentsPath();
                Label("status", "Created " + relative + " as a real project resource. Edit its saved properties or open it in the engine.");
                break;
            }
            case "new-prefab":
            {
                DemandSaved();
                var project = Project();
                var relative = NewPrefabPath(NewPath());
                await CreatePrefabAsync(project, relative, token);
                Input("new-path").Text = "";
                CloseContentsCreate();
                Label("status", "Created prefab " + relative + " in " + project.Name
                    + ". Open it to edit its entities; placing it copies them into the scene.");
                break;
            }
            case "import-asset":
            {
                await ImportAssetFromPickerAsync(options => Picker().OpenFilePickerAsync(options), token);
                break;
            }
            case "contents-import":
            case "contents-import-files":
            case "asset-import":
            {
                await ImportFilesFromPickerAsync(options => Picker().OpenFilePickerAsync(options), token);
                break;
            }
            case "contents-add":
            case "asset-add":
            {
                ShowContentsCreate();
                break;
            }
            case "contents-view-list":
            {
                SetContentsView(FileBrowserViewMode.List);
                break;
            }
            case "contents-view-grid":
            {
                SetContentsView(FileBrowserViewMode.Grid);
                break;
            }
            case "contents-create-close":
            {
                CloseContentsCreate();
                break;
            }
            case "contents-rename":
            {
                BeginContentsRelocation("rename");
                break;
            }
            case "contents-move":
            {
                BeginContentsRelocation("move");
                break;
            }
            case "contents-relocate":
            {
                await RelocateContentsAsync(token);
                break;
            }
            case "contents-generated":
            case "asset-generated":
            {
                _contentsBrowser?.SetShowGenerated(!(_contentsBrowser?.ShowGenerated ?? false));
                PresentContentsBrowser();
                Label("status", _contentsBrowser?.ShowGenerated == true
                    ? "Showing generated engine files. They are engine metadata, not game content."
                    : "Hiding generated engine files. Project content is unchanged.");
                break;
            }
            case "contents-up":
            {
                if (_contentsBrowser?.GoUp() != true)
                { Label("status", "Showing all project contents."); break; }
                PresentContentsFolders();
                PresentContentsBrowser();
                break;
            }
            case "open-diagnostic":
            {
                if (Select("diagnostics").SelectedItem is not DiagnosticChoice { Diagnostic.RelativePath: { } relative } choice) break;
                DemandSaved();
                if (IsCsharpDiagnosticPath(relative))
                {
                    // The scene tab retains its own saved source and revision.
                    // The Build document address does not carry a caret position.
                    var location = choice.Diagnostic.DisplayLocation ?? relative;
                    var position = choice.Diagnostic.Line is int row && row > 0
                        ? choice.Diagnostic.Column is int column && column > 0
                            ? FormattableString.Invariant($"{row}:{column}")
                            : row.ToString(CultureInfo.InvariantCulture)
                        : null;
                    await OpenEditableCodeDocumentAsync(relative, token,
                        buildDiagnosticLocation: location, buildDiagnosticPosition: position);
                    break;
                }
                await OpenSourceAsync(relative, token);
                if (choice.Diagnostic.Line is { } line) SelectSourceLine(line);
                _showProjects = false;
                break;
            }
            case "open-node-script":
            {
                if (Select("scene-nodes").SelectedItem is not NodeChoice { Node.ScriptPath: { } relative }) break;
                DemandSaved();
                // The node's script is a code document of its own; the level
                // document keeps its scene rather than becoming that script.
                if (_navigate is not null && GamesCodeDocumentRoute.IsCodePath(relative))
                    await OpenEditableCodeDocumentAsync(relative, token);
                else await OpenSourceAsync(relative, token);
                break;
            }
            case "view-scene":
            {
                if (_sceneRelative is null) break;
                DemandSaved(); await OpenSourceAsync(_sceneRelative, token);
                if (Select("scene-nodes").SelectedItem is NodeChoice node) SelectSourceLine(node.Node.SourceLine);
                break;
            }
            case "go-to-line":
                if (!int.TryParse(Input("go-line").Text, NumberStyles.None, CultureInfo.InvariantCulture, out var target) || target <= 0)
                    throw new InvalidDataException("Enter a positive source line number.");
                SelectSourceLine(target); break;
        }
    }

    private string NewPath() => !string.IsNullOrWhiteSpace(Input("new-path").Text)
        ? Input("new-path").Text!.Trim()
        : throw new InvalidOperationException("Enter a path inside this project, such as scripts/new_script.cs or assets.");

    /// <summary>A bare name typed for New script is the script name; append the
    /// C# gameplay extension so the owner does not have to remember it. Existing
    /// GDScript files stay readable, but New script never creates one: it reports
    /// the unsupported gameplay language instead of silently writing new .gd.</summary>
    private static string NewScriptPath(string typed)
    {
        var path = typed.Trim();
        if (path.EndsWith('/') || path.EndsWith('\\'))
            throw new InvalidDataException("Enter a name for the C# script after the folder path.");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension.Length == 0) return GodotGameplayScript.DefaultPath(path);
        if (extension == GodotGameplayScript.Extension) return path;
        if (GodotGameplayScript.IsDefinition(path))
            throw new InvalidDataException(GodotGameplayScript.UnsupportedLanguage + " Name a .cs file for a new gameplay script.");
        throw new InvalidDataException("New script creates C# .cs source. Enter a script name, or use New scene or New material for another file type.");
    }

    private async Task CreatePrefabAsync(GodotProjectSnapshot project, string relative, CancellationToken token)
    {
        await EnsureProjectDirectoryAsync(project.Root, Path.GetDirectoryName(relative), token);
        var text = PrefabTemplateText(Path.GetFileNameWithoutExtension(relative));
        await FileOperations().CreateSourceAsync(project.Root, relative, text, token);
        _signalListingChange?.Invoke(project.Root);
        await RefreshFilesAsync(token);
        // Creation selects an asset. Opening its source here would replace the
        // current scene and take the document tab's exclusive recovery lease.
        RememberSceneLevel(_project, relative, text);
        SetContentsSelection(relative);
    }

    /// <summary>A bare prefab name goes to the prefabs folder; an explicit
    /// project path is respected. Prefabs are format-3 .tscn templates, so a
    /// different extension is refused instead of written as a misnamed file.</summary>
    private static string NewPrefabPath(string typed)
    {
        var path = typed.Trim().Replace('\\', '/');
        if (path.EndsWith('/')) path += "new_prefab.tscn";
        else if (!path.Contains('/'))
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension.Length == 0) path += ".tscn";
            else if (extension != ".tscn")
                throw new InvalidDataException("New prefab creates a .tscn prefab. Enter a prefab name, or a .tscn path such as prefabs/Door.");
            path = "prefabs/" + path;
        }
        else
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension.Length == 0) path += ".tscn";
            else if (extension != ".tscn")
                throw new InvalidDataException("New prefab creates a .tscn prefab. Enter a prefab name, or a .tscn path such as prefabs/Door.");
        }
        var stem = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(stem) || stem.Any(c => char.IsControl(c) || c is '"' or '%' or '@' or ':'))
            throw new InvalidDataException("Name the prefab with letters, numbers, spaces, dashes or underscores.");
        return path;
    }

    /// <summary>The starting prefab: a dimension-agnostic template root with
    /// one plain entity, marked as a prefab and deliberately not a level.
    /// Placing it retypes the root to the target scene's dimension.</summary>
    private static string PrefabTemplateText(string rootName)
    {
        var quoted = "\"" + rootName.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return "[gd_scene format=3]\n\n[node name=" + quoted + " type=\"Node\"]\n"
            + GodotLevelStyle.PrefabProperty + " = true\n\n[node name=\"Entity\" type=\"Node\" parent=\".\"]\n";
    }

    private async Task EnsureProjectDirectoryAsync(string root, string? relativeDirectory, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(relativeDirectory)) return;
        var directory = relativeDirectory.Replace('\\', '/').Trim('/');
        if (directory.Length == 0 || Directory.Exists(Path.Combine(root, directory))) return;
        await FileOperations().CreateDirectoryAsync(root, directory, token);
    }

    /// <summary>One refusal or confirmation line inside the Add to Contents dialog.
    /// It stays beside the name field so a refused path is visible while the modal
    /// is open, instead of disappearing behind it in the page status bar.</summary>
    private void ContentsNotice(string message)
    {
        Label("contents-create-notice", message);
    }

    /// <summary>Restores keyboard focus to the dialog's name field after a create
    /// or a refusal, keeping the owner's typed input and making the next action
    /// reachable without a second click.</summary>
    private void FocusContentsPath()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_showContentsCreate) return;
            var input = Input("new-path");
            if (!input.IsEffectivelyVisible) return;
            input.Focus();
            input.CaretIndex = input.Text?.Length ?? 0;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Picks an unused project path in the folder shown by Contents. The
    /// owner can create from the context menu without typing, and an existing file
    /// or folder is never replaced. The real writer still validates the path and
    /// rejects anything outside the project.</summary>
    private string UniqueContentsPath(string stem, string extension, bool underscore)
    {
        var project = Project();
        var folder = _contentsFolder;
        var prefix = folder is { Length: > 0 } ? folder + "/" : "";
        for (var index = 1; index <= 999; index++)
        {
            var name = index == 1 ? stem : stem + (underscore ? "_" : " ") + index.ToString(CultureInfo.InvariantCulture);
            var relative = prefix + name + extension;
            if (project.Files.Any(file => string.Equals(file.RelativePath, relative, StringComparison.Ordinal))) continue;
            if (Directory.Exists(Path.Combine(project.Root, relative))
                || File.Exists(Path.Combine(project.Root, relative))) continue;
            return relative;
        }
        throw new InvalidDataException("This folder already has too many similarly named items. Enter an exact path in the Add dialog.");
    }

    // The native picker has no cancellation token and may stay open while the
    // original Home actor or selected editor changes. Its returned path is data,
    // not permission to write after that wait. Keep this continuation in the
    // existing page action and admit it through the same original actor again.
    internal async Task ImportAssetFromPickerAsync(
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> openPicker, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(openPicker);
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        var project = Project();
        var source = _source;
        var revision = _sourceRevision;
        var destination = Input("new-path").Text?.Trim() ?? "";
        var picked = await openPicker(new FilePickerOpenOptions
        { Title = "Import an asset into " + project.Name, AllowMultiple = false });
        try
        {
            if (picked.Count != 1) return;
            token.ThrowIfCancellationRequested();
            await _authorize(token);
            token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || !ReferenceEquals(_project, project) || !ReferenceEquals(_source, source))
                throw new InvalidOperationException("The project or source changed while the asset picker was open. The selected file was not imported; retry in the intended project.");
            DemandUnchangedSource(revision); DemandSaved();
            var path = picked[0].TryGetLocalPath() ?? throw new InvalidDataException("Choose a local asset file.");
            if (destination.Length == 0 || destination.EndsWith('/')) destination += Path.GetFileName(path);
            var imported = await FileOperations().ImportAssetAsync(project.Root, path, destination, token);
            _signalListingChange?.Invoke(project.Root);
            await RefreshFilesAsync(token);
            try
            {
                await OpenFileAsync(imported, token);
                Label("status", "Imported " + imported.RelativePath + ". The original file was retained. Use Import / check to process it in the game engine.");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { Label("status", "Imported " + imported.RelativePath + ", but its preview could not open: " + e.Message); }
            Input("new-path").Text = "";
        }
        finally { foreach (var file in picked) file.Dispose(); }
    }

    // Multi-file import into the folder currently shown in Contents. Each file is
    // copied through the same non-overwriting writer; collisions are counted and
    // kept rather than replaced, and a partial failure reports what was imported.
    internal async Task ImportFilesFromPickerAsync(
        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> openPicker, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(openPicker);
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        var project = Project();
        var source = _source;
        var revision = _sourceRevision;
        var folder = ContentsFolder();
        var picked = await openPicker(new FilePickerOpenOptions
        {
            Title = folder.Length == 0 ? "Import files into " + project.Name : "Import files into " + folder,
            AllowMultiple = true
        });
        try
        {
            if (picked.Count == 0) return;
            token.ThrowIfCancellationRequested();
            await _authorize(token);
            token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || !ReferenceEquals(_project, project) || !ReferenceEquals(_source, source))
                throw new InvalidOperationException("The project or source changed while the file picker was open. The selected files were not imported; retry in the intended project.");
            DemandUnchangedSource(revision); DemandSaved();
            var imported = new List<GodotProjectFile>();
            var kept = 0;
            string? firstFailure = null;
            foreach (var file in picked)
            {
                token.ThrowIfCancellationRequested();
                var path = file.TryGetLocalPath();
                if (path is null) { firstFailure ??= "A picked item was not a local file."; continue; }
                var relative = folder.Length == 0 ? Path.GetFileName(path) : folder + "/" + Path.GetFileName(path);
                if (_project!.Files.Any(existing => string.Equals(existing.RelativePath, relative, StringComparison.Ordinal))
                    || File.Exists(Path.Combine(project.Root, relative)))
                { kept++; continue; }
                try
                {
                    imported.Add(await FileOperations().ImportAssetAsync(project.Root, path, relative, token));
                    _signalListingChange?.Invoke(project.Root);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                { firstFailure ??= error.Message; }
            }
            await RefreshFilesAsync(token);
            PresentContentsFolders();
            var message = "Imported " + imported.Count + (imported.Count == 1 ? " file" : " files")
                + (kept == 0 ? "" : "; kept " + kept + (kept == 1 ? " existing file unchanged" : " existing files unchanged")) + ".";
            if (firstFailure is not null) message += " " + firstFailure;
            Label("status", message);
        }
        finally { foreach (var file in picked) file.Dispose(); }
    }

    // The dropped items come from the desktop file manager, so only their local
    // paths are read after the original actor admits the continuation. The copy,
    // conflict review, refresh and status reporting are exactly the picker's.
    private async void OnContentsDrop(object? sender, DragEventArgs args)
    {
        if (args.DataTransfer.TryGetFiles() is not { } picked) return;
        var paths = picked.OfType<IStorageFile>().Select(file => file.TryGetLocalPath())
            .Where(path => path is not null).Select(path => path!).ToArray();
        if (paths.Length == 0) { Label("status", "Only local files can be imported into the project contents."); return; }
        args.Handled = true;
        try { await ImportDroppedFilesAsync(paths, _lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_disposed && !_retiring) Label("status", error.Message); }
    }

    private static DragDropEffects OnContentsDragOver(object? sender, DragEventArgs args) =>
        args.DataTransfer.TryGetFiles()?.Any(file => file is IStorageFile) == true
            ? DragDropEffects.Copy : DragDropEffects.None;

    internal async Task ImportDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(paths);
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring) throw new ObjectDisposedException(nameof(GamesWorkspacePage));
        DemandSaved();
        var project = Project();
        var source = _source;
        var revision = _sourceRevision;
        var folder = ContentsFolder();
        token.ThrowIfCancellationRequested();
        await _authorize(token);
        token.ThrowIfCancellationRequested();
        if (_disposed || _retiring || !ReferenceEquals(_project, project) || !ReferenceEquals(_source, source))
            throw new InvalidOperationException("The project or source changed while the files were held. The dropped files were not imported; retry in the intended project.");
        DemandUnchangedSource(revision); DemandSaved();
        var imported = new List<GodotProjectFile>();
        var kept = 0;
        string? firstFailure = null;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) { firstFailure ??= "A dropped item was not a local file."; continue; }
            var relative = folder.Length == 0 ? Path.GetFileName(path) : folder + "/" + Path.GetFileName(path);
            if (_project!.Files.Any(existing => string.Equals(existing.RelativePath, relative, StringComparison.Ordinal))
                || File.Exists(Path.Combine(project.Root, relative)))
            { kept++; continue; }
            try
            {
                imported.Add(await FileOperations().ImportAssetAsync(project.Root, path, relative, token));
                _signalListingChange?.Invoke(project.Root);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { firstFailure ??= error.Message; }
        }
        await RefreshFilesAsync(token);
        PresentContentsFolders();
        var message = "Imported " + imported.Count + (imported.Count == 1 ? " dropped file" : " dropped files")
            + (kept == 0 ? "" : "; kept " + kept + (kept == 1 ? " existing file unchanged" : " existing files unchanged")) + ".";
        if (firstFailure is not null) message += " " + firstFailure;
        Label("status", message);
    }

    private IGodotProjectFileOperations FileOperations() => _workspace as IGodotProjectFileOperations
        ?? throw new InvalidOperationException("This project provider does not support file creation or asset imports.");

    private async Task RefreshFilesAsync(CancellationToken token)
    {
        var project = Project(); var revision = _sourceRevision;
        var version = _observeListingVersion?.Invoke(project.Root) ?? 0;
        var refreshed = await _workspace.OpenAsync(project.Root, token);
        DemandUnchangedSource(revision);
        PublishRefreshedListing(refreshed, version);
        await RefreshAssetTilesAsync(token);
        Label("status", "Project listing refreshed. The selected source was retained.");
    }

    private async Task OpenRememberedFileAsync(string relative, CancellationToken token)
    {
        // In Manage Game a level is its own document tab. Opening the file in
        // place here would hold the same level's exclusive recovery lease twice
        // and would leave Manage Game on a second editor of that document.
        if (RoutesLevelsToDocuments && relative.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
        {
            TryOpenLevelDocument(relative);
            return;
        }
        // A remembered project script or shader belongs in its own Code
        // document too; it must not be loaded in place over this tab.
        if (RoutesLevelsToDocuments && GamesCodeDocumentRoute.IsCodePath(relative))
        {
            TryOpenCodeDocument(relative);
            return;
        }
        var file = Project().Files.FirstOrDefault(x => x.RelativePath == relative);
        if (file is not null) await OpenFileAsync(file, token);
        else await OpenSourceAsync(relative, token);
    }

    private async Task OpenFileAsync(GodotProjectFile file, CancellationToken token)
    {
        if (file.Kind == GodotFileKind.Scene && TryOpenLevelDocument(file.RelativePath)) return;
        // Code is its own document. A navigation-capable host opens it there;
        // a test or host without navigation keeps the in-place fallback.
        if (file.CanEdit && _navigate is not null && GamesCodeDocumentRoute.IsCodePath(file.RelativePath))
        {
            TryOpenCodeDocument(file.RelativePath);
            return;
        }
        if (file.CanEdit) { await OpenSourceAsync(file.RelativePath, token); return; }
        DemandSaved();
        var revision = _sourceRevision;
        Bitmap? bitmap = null;
        var description = $"{file.RelativePath} · {file.Bytes:N0} bytes";
        try
        {
            var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
            if (extension is ".png" or ".jpg" or ".jpeg" or ".webp")
            {
                try
                {
                    var preview = await FileOperations().ReadAssetPreviewAsync(Project().Root, file.RelativePath, token);
                    using var stream = new MemoryStream(preview.Bytes, writable: false);
                    bitmap = Bitmap.DecodeToWidth(stream, Math.Min(1024, preview.Width));
                    description += $" · {preview.Width} × {preview.Height} · {preview.MimeType}";
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
                { description += " · Preview unavailable: " + e.Message + " This asset remains available in the project."; }
            }
            else description += " · No native preview is available for this asset type.";
            DemandUnchangedSource(revision); DemandSaved();
            ReleaseCleanDraft(); ClearAssetPreview();
            _source = null; _assetFile = file;
            _assetBitmap = bitmap; bitmap = null;
            _assetImage.Source = _assetBitmap;
            AssignSource();
            Label("file-heading", file.RelativePath);
            Label("asset-info", description);
            _selectionPreferenceChanged = true;
            _preferences = _preferences with { SelectedRoot = Project().Root, SelectedFile = file.RelativePath };
            await SavePreferencesAsync(token);
            PresentBrowsing();
        }
        finally { bitmap?.Dispose(); }
    }

    private void PresentSourceContext(string relative, string text)
    {
        ClearAssetPreview();
        if (Path.GetExtension(relative).Equals(".tscn", StringComparison.OrdinalIgnoreCase))
        {
            var selected = (Select("scene-nodes").SelectedItem as NodeChoice)?.Node.NodePath;
            var outline = GodotSceneOutline.Parse(text, relative);
            _sceneRelative = relative;
            var nodes = outline.Nodes.Select(x => new NodeChoice(x)).ToArray();
            Select("scene-nodes").ItemsSource = nodes;
            Select("scene-nodes").SelectedItem = nodes.FirstOrDefault(x => x.Node.NodePath == selected) ?? nodes.FirstOrDefault();
            Label("scene-info", $"{relative} · {nodes.Length} declared nodes" +
                (outline.Truncated ? " · outline capped" : "") +
                (outline.Warnings.Count > 0 ? " · " + string.Join(" ", outline.Warnings) : ""));
        }
        UpdateAuthoringDocument();
        PresentAuthoring();
        PresentBrowsing();
    }

    private void BeginRunOutput()
    {
        _runGeneration++; _receivingRunOutput = true;
        Input("output").Text = "";
        Select("diagnostics").ItemsSource = Array.Empty<DiagnosticChoice>();
        Label("diagnostic-summary", "Collecting run output…");
        Present();
    }

    /// <summary>A scene that references a file the engine has not imported still
    /// launches, but draws nothing. Run the existing headless import once so the
    /// first Play shows the saved scene; a repeat Play does no work because the
    /// sidecar and the generated cache then exist, and a failed import reports
    /// its own error instead of leaving a blank viewport.</summary>
    private async Task PrepareImportedAssetsAsync(string sceneRelativePath, CancellationToken token)
    {
        var outstanding = GodotAssetImports.Outstanding(Project().Root, sceneRelativePath);
        if (outstanding.Count == 0) return;
        var named = string.Join(", ", outstanding.Take(2));
        if (outstanding.Count > 2) named += $" and {outstanding.Count - 2} more";
        Label("status", $"Preparing {named} for Play. The engine imports a new asset once…");
        BeginRunOutput();
        var generation = _runGeneration;
        using var progress = new CoalescedRunProgress(value =>
        { if (!_disposed && _receivingRunOutput && generation == _runGeneration) Input("output").Text = value; });
        var result = await _runner.RunAsync(Executable(), Project().Root, GodotLaunchMode.Check, progress, token);
        if (result.Stopped)
            throw new InvalidOperationException("Importing the project's assets was stopped. Play again when ready.");
        if (result.ExitCode != 0)
        {
            PresentRunResult(result);
            throw new InvalidOperationException("The project's imported assets could not be prepared. Fix the reported error, then Play again.");
        }
        var remaining = GodotAssetImports.Outstanding(Project().Root, sceneRelativePath);
        if (remaining.Count > 0)
        {
            PresentRunResult(result);
            throw new InvalidOperationException(
                $"{remaining[0]} still has no engine import. Use Import / check on that file, then Play again.");
        }
    }

    private void PresentRunResult(GodotRunResult result)
    {
        _receivingRunOutput = false;
        Input("output").Text = result.ExpectedStopExit
            ? result.Output + $"\n[9to1] Games stopped the owned process (exit code {result.ExitCode}).\n"
            : result.Output;
        var report = GodotDiagnostics.Parse(result.Output);
        var diagnostics = report.Diagnostics.Select(x => new DiagnosticChoice(x)).ToArray();
        Select("diagnostics").ItemsSource = diagnostics;
        Select("diagnostics").SelectedIndex = diagnostics.Length > 0 ? 0 : -1;
        var summary = diagnostics.Length == 0
            ? "No diagnostic entries recognised. Review the output and test the game."
            : $"{report.ErrorCount} errors · {report.WarningCount} warnings. Select a located diagnostic to open its source.";
        if (report.Truncated) summary += " Diagnostic list capped; counts are incomplete.";
        if (result.OutputTruncated) summary += " Output capture is incomplete; some diagnostics may be absent.";
        Label("diagnostic-summary", summary);
        var completion = result.ExpectedStopExit
            ? $"Run output ({result.Mode}): stopped on request."
            : result.Stopped
                ? $"Run output ({result.Mode}): engine exited with code {result.ExitCode}; a Stop was requested."
                : $"Run output ({result.Mode}): exited with code {result.ExitCode}.";
        Label("status", completion + " " +
            (report.ErrorCount > 0 ? $"{report.ErrorCount} reported errors require attention."
                : result.Stopped ? "The owned run has ended." : "Review diagnostics and the actual game behaviour."));
    }

    private void SelectSourceLine(int line)
    {
        if (_source is null) throw new InvalidOperationException("Open a source file first.");
        var input = Input("source"); var text = input.Text ?? "";
        var start = 0;
        for (var current = 1; current < line; current++)
        {
            var next = text.IndexOf('\n', start);
            if (next < 0) throw new InvalidDataException("That line is beyond the current source.");
            start = next + 1;
        }
        var end = text.IndexOf('\n', start);
        if (end < 0) end = text.Length;
        if (end > start && text[end - 1] == '\r') end--;
        input.Focus(); input.CaretIndex = start; input.SelectionStart = start; input.SelectionEnd = end;
        PresentPosition();
    }

    private void PresentPosition()
    {
        if (_source is null) { Label("position", ""); return; }
        var text = Input("source").Text ?? "";
        var index = Math.Clamp(Input("source").CaretIndex, 0, text.Length);
        var line = 1; var lastNewline = -1;
        for (var i = 0; i < index; i++) if (text[i] == '\n') { line++; lastNewline = i; }
        Label("position", $"Line {line}, column {index - lastNewline}");
    }

    private void PresentBrowsing()
    {
        var ready = _initialized && !_busy && !_loadingProject && !_retiring;
        var writable = ready && _project is not null && !HasDirtySource && _workspace is IGodotProjectFileOperations;
        foreach (var key in new[] { "new-script", "new-folder", "import-asset", "new-material", "new-prefab" }) Enabled(key, writable);
        foreach (var key in new[] { "new-scene-from-contents", "new-interface-from-contents" })
            Enabled(key, ready && _project is not null && !HasDirtySource);
        Enabled("open-diagnostic", ready && Select("diagnostics").SelectedItem is DiagnosticChoice { Diagnostic.RelativePath: not null });
        Enabled("open-node-script", ready && Select("scene-nodes").SelectedItem is NodeChoice { Node.ScriptPath: not null });
        Enabled("view-scene", ready && _sceneRelative is not null);
        Enabled("go-to-line", ready && _source is not null);
        Enabled("clear-search", ready);
        Enabled("file-sort", ready);
        Enabled("prepare-help", ready && _source is not null && _prepareHelp is not null && _navigate is not null);
        _bindings.Set("Games.HasAsset", _assetFile is not null || _contentsSelectedFile is not null);
        _bindings.Set("Games.HasSource", _assetFile is null);
        _bindings.Set("Games.HasScene", _sceneRelative is not null);
    }

    internal GodotHelpRequest CaptureHelpRequest()
    {
        var project = Project();
        var source = _source ?? throw new InvalidOperationException("Open the source you want help with first.");
        return new(project.Root, project.Name, source.RelativePath, source.Sha256,
            Input("source").Text ?? "", HasDirtySource, _sourceRevision, SelectedDiagnosticText());
    }

    internal bool IsHelpRequestCurrent(GodotHelpRequest request) => !_disposed && !_retiring
        && _project?.Root == request.ProjectRoot && _project.Name == request.ProjectName
        && _source?.RelativePath == request.RelativePath && _source.Sha256 == request.BaselineSha256
        && _sourceRevision == request.SourceRevision && HasDirtySource == request.HasUnsavedChanges
        && (Input("source").Text ?? "") == request.SourceText && SelectedDiagnosticText() == request.Diagnostics;

    private string? SelectedDiagnosticText() => (Select("diagnostics").SelectedItem as DiagnosticChoice)?.ToString();

    private void ClearAssetPreview()
    {
        _assetImage.Source = null;
        _assetBitmap?.Dispose(); _assetBitmap = null; _assetFile = null;
    }

    private void ClearPicturePreview()
    {
        PicturePreview().Source = null;
        _pictureBitmap?.Dispose(); _pictureBitmap = null;
    }

    private void ResetBrowsing()
    {
        ClearAssetPreview(); _contentsSelectedFile = null; _sceneRelative = null;
        Select("scene-nodes").ItemsSource = Array.Empty<NodeChoice>();
        Select("diagnostics").ItemsSource = Array.Empty<DiagnosticChoice>();
        Label("scene-info", "Open a scene to inspect its scene hierarchy.");
        Label("diagnostic-summary", "Run or check the project to collect diagnostics.");
        Input("output").Text = "";
        Input("new-path").Text = "";
        _contentsBrowser = null;
        _contentsPreviewPath = null;
        _contentsPreviewBitmap?.Dispose(); _contentsPreviewBitmap = null;
        _bindings.Set("Games.HasContentsSelection", false);
        _bindings.Set("Games.HasContentsPreview", false);
        _sceneLevels.Clear();
        _showContentsCreate = false;
        _contentsRelocation = null;
        _bindings.Set("Games.ContentsRelocate", false);
        _presentingContentsBrowser = true;
        try
        {
            Input("file-search").Text = ""; Input("asset-search").Text = "";
            Select("file-kind").SelectedIndex = 0; Select("asset-kind").SelectedIndex = 0;
            Select("file-sort").SelectedIndex = 0;
        }
        finally { _presentingContentsBrowser = false; }
        PresentBrowsing(); PresentContentsFolders(); PresentContentsBrowser();
    }
}
