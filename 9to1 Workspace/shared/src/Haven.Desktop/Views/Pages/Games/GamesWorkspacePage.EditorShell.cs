using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CakeOS.Cui.Runtime;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.HavenUI.Components;
using Haven.Desktop.Services;
using HavenOS.Files.Browsing;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>The editor shell around the scene: live draft application with undo,
/// a contextual add dialog, the docked asset browser and resizable panes.</summary>
internal sealed partial class GamesWorkspacePage
{
    private string? _livePendingKey;
    // A scene's own root marker decides whether Contents names an ordinary
    // non-startup scene as a level. The cache is keyed by the project file
    // identity (path and byte length) so a routine refresh lists the real saved
    // classification without re-reading every scene, and a saved or created
    // scene is re-read when its bytes change.
    private sealed record SceneLevelState(long Bytes, bool IsLevel, bool IsPrefab = false);
    private readonly Dictionary<string, SceneLevelState> _sceneLevels = new(StringComparer.OrdinalIgnoreCase);
    private bool _restoringLayout;
    private readonly DispatcherTimer _layoutSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private static string AssetIcon(GodotProjectFile file) => file.Kind switch
    {
        GodotFileKind.Scene => Path.GetExtension(file.RelativePath).ToLowerInvariant()
            is ".glb" or ".gltf" or ".obj" or ".fbx" or ".dae" ? "shape" : "layers",
        GodotFileKind.Script => "code",
        GodotFileKind.Asset => AssetExtensionIcon(file.RelativePath),
        GodotFileKind.Resource => "file",
        GodotFileKind.Project => "settings",
        _ => "file"
    };

    private static string AssetExtensionIcon(string relative) => Path.GetExtension(relative).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".bmp" or ".tga" or ".exr" or ".hdr" or ".ktx" => "image",
        ".wav" or ".ogg" or ".mp3" or ".flac" => "volume",
        ".ttf" or ".otf" or ".woff" or ".woff2" or ".fnt" => "text",
        ".uid" or ".import" => "cpu",
        ".glb" or ".gltf" or ".obj" or ".fbx" or ".dae" or ".blend" or ".stl" => "shape",
        ".ogv" or ".mp4" or ".webm" or ".avi" or ".mkv" => "play",
        ".json" or ".csv" or ".cfg" or ".ini" => "table",
        _ => "file"
    };

    private static string AssetKindLabel(GodotProjectFile file) => FileKindLabel(file);

    /// <summary>The scene the engine actually starts is the main level. Contents
    /// names it truthfully in both the destination and the docked drawer. Other
    /// scenes that carry the saved level marker are levels too; an imported
    /// engine scene without the marker remains a reusable scene. Only the tile
    /// label changes; the real file, its references and its engine format are
    /// untouched.</summary>
    private string ContentsKindLabel(GodotProjectFile file)
    {
        var main = _project?.MainScene is { } declared ? GodotDiagnostics.SafeProjectRelativePath(declared) : null;
        if (file.Kind == GodotFileKind.Scene
            && Path.GetExtension(file.RelativePath).Equals(".tscn", StringComparison.OrdinalIgnoreCase))
        {
            if (main is not null && string.Equals(main, file.RelativePath, StringComparison.Ordinal))
                return "Main scene";
            if (_sceneLevels.TryGetValue(file.RelativePath, out var known) && known.IsPrefab) return "Prefab";
            if (known is { IsLevel: true }) return "Scene";
            return "Reusable scene";
        }
        return FileKindLabel(file);
    }

    /// <summary>Records the level marker read from a scene the page has just
    /// saved or created, so Contents names it immediately rather than waiting
    /// for a later reindex.</summary>
    private void RememberSceneLevel(GodotProjectSnapshot? project, string relative, string text)
    {
        var file = project?.Files.FirstOrDefault(x =>
            string.Equals(x.RelativePath, relative, StringComparison.OrdinalIgnoreCase));
        if (file is null || file.Kind != GodotFileKind.Scene
            || !Path.GetExtension(relative).Equals(".tscn", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var document = GodotSceneDocument.Parse(project!.Root, relative, text);
            _sceneLevels[relative] = new(file.Bytes, GodotLevelStyle.IsLevel(document), GodotLevelStyle.IsPrefab(document));
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
        { _sceneLevels[relative] = new(file.Bytes, false); }
    }

    private static string AssetFolder(string relative)
    {
        var slash = relative.LastIndexOf('/');
        return slash <= 0 ? "/" : relative[..slash];
    }

    // Prefab .tscn templates are placeable (their entities are copied in);
    // an ordinary scene dropped this way is refused at the drop with a
    // message to open it instead, never silently instanced.
    private static bool IsPlaceableAsset(string relative) => Path.GetExtension(relative).ToLowerInvariant()
        is ".png" or ".jpg" or ".jpeg" or ".webp" or ".tscn" or GodotGameplayScript.Extension or GodotGameplayScript.DefinitionExtension;

    private sealed record FolderChoice(string? Path, string Label)
    { public override string ToString() => Label; }

    private static string FileKindLabel(GodotProjectFile file)
    {
        var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
        if (IsGraphPath(file.RelativePath)) return "Visual script";
        if (extension == ".cui") return "UI layout";
        return file.Kind switch
        {
            GodotFileKind.Scene => extension is ".glb" or ".gltf" or ".obj" ? "Model" : "Scene",
            GodotFileKind.Script => extension is ".gdshader" or ".shader" or ".glsl" ? "Shader" : "Script",
            GodotFileKind.Resource => "Resource",
            GodotFileKind.Asset => extension switch
            {
                ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".bmp" or ".tga" or ".exr" or ".hdr" or ".ktx" => "Image",
                ".wav" or ".ogg" or ".mp3" or ".flac" => "Audio",
                ".glb" or ".gltf" or ".obj" or ".fbx" or ".dae" or ".blend" or ".stl" => "Model",
                ".ogv" or ".mp4" or ".webm" or ".avi" or ".mkv" => "Video",
                ".ttf" or ".otf" or ".woff" or ".woff2" or ".fnt" => "Font",
                ".uid" or ".import" => "Generated",
                ".json" or ".csv" or ".cfg" or ".ini" => "Data",
                _ => "File"
            },
            GodotFileKind.Project => "Project",
            _ => "File"
        };
    }

    private static FontFamily EditorInterfaceFont(Control? scope) =>
        Haven.Desktop.HavenUI.Tokens.HavenUiFont.Resolve("Montserrat", scope);

    private ListBox CreateContentsList() => new()
    {
        Name = "games-contents-list",
        ItemTemplate = new FuncDataTemplate<FileChoice>((choice, _) =>
        {
            var file = choice?.File;
            var icon = new Image
            {
                Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center,
                Source = file is null ? null : ResolveGamesAtlasIcon("icon:" + AssetIcon(file), _controls["contents-list"])
            };
            var name = new TextBlock
            {
                FontFamily = EditorInterfaceFont(_controls["contents-list"]),
                Text = file is null ? "" : Path.GetFileName(file.RelativePath), FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            };
            var kind = new TextBlock
            {
                FontFamily = EditorInterfaceFont(_controls["contents-list"]),
                Text = file is null ? "" : ContentsKindLabel(file), FontSize = 10, Opacity = .68,
                VerticalAlignment = VerticalAlignment.Center
            };
            var size = new TextBlock
            {
                Text = file is null ? "" : FormatContentsSize(file.Bytes), FontSize = 10, Opacity = .68,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,110,80"), Margin = new Thickness(4, 3) };
            Grid.SetColumn(icon, 0); Grid.SetColumn(name, 1); Grid.SetColumn(kind, 2); Grid.SetColumn(size, 3);
            grid.Children.Add(icon); grid.Children.Add(name); grid.Children.Add(kind); grid.Children.Add(size);
            ToolTip.SetTip(grid, file?.RelativePath ?? "");
            return grid;
        })
    };

    private static string FormatContentsSize(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
    };

    private ListBox CreateFileTileList()
    {
        ListBox? list = null;
        list = new ListBox
        {
            Name = "games-files",
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<FileChoice>((choice, _) =>
            {
                var file = choice?.File;
                var image = new Image
                {
                    Width = 48, Height = 36, Stretch = Stretch.Uniform,
                    Source = file is null ? null : ResolveGamesAtlasIcon("icon:" + AssetIcon(file), list!)
                };
                var name = new TextBlock
                {
                    FontFamily = EditorInterfaceFont(list),
                    Text = file is null ? "" : Path.GetFileName(file.RelativePath), FontSize = 11, MaxWidth = 94,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var kind = new TextBlock
                {
                    FontFamily = EditorInterfaceFont(list),
                    Text = file is null ? "" : ContentsKindLabel(file), FontSize = 10, Opacity = .68,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                // The full-page grid keeps the same compact rhythm as the docked
                // drawer, so scanning a large game project needs less scrolling.
                var stack = new StackPanel { Spacing = 1, Children = { image, name, kind } };
                var border = new Border { Width = 102, Padding = new Thickness(4, 3), Child = stack };
                ToolTip.SetTip(border, file?.RelativePath ?? "");
                return border;
            })
        };
        return list;
    }

    private MenuItem? _hierarchyMenuAdd, _hierarchyMenuBranch, _hierarchyMenuSource,
        _hierarchyMenuDuplicate, _hierarchyMenuCopy, _hierarchyMenuDelete, _hierarchyMenuRename, _hierarchyMenuMove, _hierarchyMenuEmpty,
        _hierarchyMenuMoveUp, _hierarchyMenuMoveDown;

    /// <summary>One contextual command's outline icon, drawn from the same
    /// canonical catalog as the toolbar and the hierarchy rows. Without it the
    /// menu reserves an empty icon column and the action stays unnamed for a
    /// scanning eye, so every real command carries its own glyph.</summary>
    private static Control? GamesMenuIcon(string key, Control target) =>
        ResolveGamesAtlasIcon("icon:" + key, target) is { } source
            ? new Image { Width = 14, Height = 14, Source = source } : null;

    /// <summary>The shared menu component keeps a 40 px touch rhythm. A game
    /// editor menu is a dense list of short file and scene commands, so Games
    /// lowers the canonical menu metrics on its own menu scope. The values are
    /// the same resources the shared component already reads, so submenus and
    /// keyboard focus inherit one compact row without a one-off item style.</summary>
    private static void CompactMenu(HavenContextMenu menu)
    {
        menu.Resources["CuiFloatingMenuItemMinHeight"] = 30d;
        menu.Resources["CuiFloatingMenuItemPadding"] = new Thickness(10, 5);
    }

    /// <summary>A contextual command list is drawn in the page, but the engine
    /// surface is a raised native child that would cover it. Removing the native
    /// surface while the menu is open makes the menu actually visible and
    /// clickable. Opening is immediate; closing waits one dispatcher turn so a
    /// command that opens a dialog and closes the menu never restores the
    /// engine between the two reasons.</summary>
    private void TrackMenuOcclusion(HavenContextMenu menu, Control? nativeMenuAnchor = null)
    {
        menu.Opened += (_, _) =>
        {
            // The nested menu has its own real window. Hiding the live scene is
            // only needed for an Avalonia overlay sharing the engine's top level.
            if (nativeMenuAnchor is not null
                && TopLevel.GetTopLevel(nativeMenuAnchor) is PopupRoot anchor
                && TopLevel.GetTopLevel(menu) is PopupRoot popupRoot && popupRoot != anchor
                && popupRoot.TryGetPlatformHandle()?.HandleDescriptor == "XID")
                return;
            _openGamesMenus.Add(menu);
            UpdateSurfaceOcclusion();
        };
        menu.Closed += (_, _) =>
        {
            _openGamesMenus.Remove(menu);
            QueueSurfaceOcclusionUpdate();
        };
    }

    private void QueueSurfaceOcclusionUpdate()
    {
        if (_menuOcclusionUpdateQueued || _disposed) return;
        _menuOcclusionUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _menuOcclusionUpdateQueued = false;
            if (_disposed) return;
            UpdateSurfaceOcclusion();
        }, DispatcherPriority.Background);
    }

    private void UpdateSurfaceOcclusion()
    {
        var modal = _showContentsCreate || _showSceneCreation || _showComponentDialog || _pendingHudReview is not null;
        _embeddedHost.SetSurfaceOccluded(SurfaceOcclusionReason.Modal, modal);
        _embeddedHost.SetSurfaceOccluded(SurfaceOcclusionReason.Menu, _openGamesMenus.Count > 0);
        if (modal) _sceneViewport.InvalidateVisual();
    }

    private static void ConfigureHierarchyMenuPopup(HavenContextMenu menu, Popup popup)
    {
        CuiPopupPresentation.RequestTransparency(popup);
        popup.BeforeShow += (_, args) =>
        {
            var root = args.Destination;
            if (root.TryGetPlatformHandle()?.HandleDescriptor != "XID" || root.PlatformImpl is not IPopupImpl native)
                return;
            (PixelRect Bounds, int Radius)? previous = null;
            void Clip(object? sender, EventArgs e)
            {
                if (root.Bounds.Size == default) return;
                var scale = root.RenderScaling;
                var bounds = new PixelRect(0, 0, (int)Math.Round(root.Bounds.Width * scale), (int)Math.Round(root.Bounds.Height * scale));
                var radius = menu.TryFindResource("CuiPopupRadius", out var resource) && resource is CornerRadius corners
                    ? (int)Math.Round(corners.TopLeft * scale) : 8;
                if (previous != (bounds, radius) && native.TrySetRoundedClip(bounds, radius))
                    previous = (bounds, radius);
            }
            void Closed(object? sender, EventArgs e)
            {
                root.LayoutUpdated -= Clip;
                popup.Closed -= Closed;
            }
            root.LayoutUpdated += Clip;
            popup.Closed += Closed;
        };
    }

    private void AttachHierarchyContextMenu(SelectingItemsControl list)
    {
        var menu = new HavenContextMenu();
        var empty = new HavenMenuItem { Header = "Select an entity in the Scene Tree", IsEnabled = false };
        var add = new HavenMenuItem { Header = "Add child entity…", Icon = GamesMenuIcon("square-plus", list) };
        add.Click += (_, _) =>
        {
            EnsureRootSelectionForAddDialog();
            if (!IsSceneSource || IsPreview || SelectedSceneNode()?.IsEditable != true)
            { Label("status", "Select an editable object in the scene first."); return; }
            ShowComponentDialog();
        };
        var branch = new HavenMenuItem
        { Header = "Collapse branch", Icon = GamesMenuIcon("chevron-down", list) };
        branch.Click += async (_, _) => await ActAsync("toggle-branch");
        var source = new HavenMenuItem
        { Header = "Open script or source", Icon = GamesMenuIcon("code", list) };
        source.Click += async (_, _) => await ActAsync("entity-source");
        // A real scene-draft edit, not a copied path. The copy becomes the
        // selection and is published only by the ordinary Save scene action.
        var duplicate = new HavenMenuItem
        { Header = "Duplicate entity", Icon = GamesMenuIcon("duplicate", list) };
        duplicate.Click += async (_, _) => await ActAsync("duplicate-entity");
        var copy = new HavenMenuItem { Header = "Copy entity path", Icon = GamesMenuIcon("copy", list) };
        copy.Click += async (_, _) =>
        {
            var path = SelectedSceneNode()?.NodePath;
            if (string.IsNullOrEmpty(path)) return;
            // A node path is project-relative identity, not a machine path. The
            // clipboard is a convenience only; a host without one stays honest.
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) { Label("status", "This host has no clipboard for the entity path."); return; }
            try
            {
                await clipboard.SetTextAsync(path);
                Label("status", "Copied " + path + " to the clipboard.");
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException or ObjectDisposedException)
            { Label("status", "The entity path could not be copied: " + error.Message); }
        };
        var delete = new HavenMenuItem { Header = "Delete from scene", IsVisible = false };
        delete.Click += async (_, _) => await ActAsync("delete-scene-leaf");
        var rename = new HavenMenuItem { Header = "Rename entity…", Icon = GamesMenuIcon("pen", list), IsVisible = false };
        rename.Click += async (_, _) => await ActAsync("rename-scene-leaf");
        var move = new HavenMenuItem { Header = "Move to parent…", Icon = GamesMenuIcon("move", list), IsVisible = false };
        move.Click += async (_, _) => await ActAsync("reparent-scene-node");
        var moveUp = new HavenMenuItem { Header = "Move up", Icon = GamesMenuIcon("move", list), IsVisible = false };
        moveUp.Click += async (_, _) => await ActAsync("reorder-scene-node-up");
        var moveDown = new HavenMenuItem { Header = "Move down", Icon = GamesMenuIcon("move", list), IsVisible = false };
        moveDown.Click += async (_, _) => await ActAsync("reorder-scene-node-down");
        _hierarchyMenuRename = rename;
        _hierarchyMenuDelete = delete;
        _hierarchyMenuMove = move;
        _hierarchyMenuMoveUp = moveUp; _hierarchyMenuMoveDown = moveDown;
        _hierarchyMenuEmpty = empty; _hierarchyMenuAdd = add; _hierarchyMenuBranch = branch;
        _hierarchyMenuSource = source; _hierarchyMenuDuplicate = duplicate; _hierarchyMenuCopy = copy;
        menu.ItemsSource = new Control[] { empty, add, new Separator(), branch, source, new Separator(), duplicate, rename, move, moveUp, moveDown, copy, delete };
        CompactMenu(menu);
        menu.Resources["CuiPopupShadowMargin"] = default(Thickness);
        menu.Resources["CuiPopupShadow"] = default(BoxShadows);
        menu.ConfigurePopup = popup => ConfigureHierarchyMenuPopup(menu, popup);
        TrackMenuOcclusion(menu, list);
        menu.Opening += (_, _) => UpdateHierarchyContextMenu();
        list.ContextMenu = menu;
        UpdateHierarchyContextMenu();
    }

    /// <summary>Keeps the hierarchy commands in step with the real selection,
    /// including when a host opens the menu without raising its Opening event.
    /// A linked scene instance is not presented as an editable object, and a
    /// leaf has no branch command rather than a dead control.</summary>
    private void UpdateHierarchyContextMenu()
    {
        if (_hierarchyMenuAdd is not { } add || _hierarchyMenuEmpty is not { } empty
            || _hierarchyMenuBranch is not { } branch || _hierarchyMenuSource is not { } source
            || _hierarchyMenuDuplicate is not { } duplicate || _hierarchyMenuCopy is not { } copy
            || _hierarchyMenuDelete is not { } delete || _hierarchyMenuRename is not { } rename
            || _hierarchyMenuMove is not { } move
            || _hierarchyMenuMoveUp is not { } moveUp || _hierarchyMenuMoveDown is not { } moveDown) return;
        var selected = SelectedSceneNode();
        var ready = _initialized && !_busy && !_loadingProject && !_retiring && !IsPreview
            && IsSceneSource && _sceneDocument is not null;
        var editable = ready && selected?.IsEditable == true;
        var hasChildren = selected is not null
            && _sceneDocument!.Nodes.Any(node => node.Parent == selected.NodePath);
        empty.IsVisible = selected is null;
        add.IsVisible = selected is not null;
        add.IsEnabled = editable;
        branch.IsVisible = hasChildren;
        var expanding = selected is not null && _collapsedSceneNodes.Contains(selected.NodePath);
        branch.Header = expanding ? "Expand branch" : "Collapse branch";
        branch.IsEnabled = ready;
        source.IsVisible = selected is not null;
        source.IsEnabled = ready;
        duplicate.IsVisible = selected is not null;
        var duplicateBlocker = editable && _sceneDocument is not null
            ? _sceneDocument.DuplicateBlocker(selected!.NodePath) : null;
        duplicate.IsEnabled = editable && duplicateBlocker is null;
        ToolTip.SetTip(duplicate, duplicateBlocker ?? "Duplicate this entity and its child hierarchy in the scene draft");
        var canChangeLeaf = editable && _sceneDocument!.CanChangePlainSceneLeaf(selected!.NodePath);
        delete.IsVisible = delete.IsEnabled = canChangeLeaf;
        rename.IsVisible = rename.IsEnabled = canChangeLeaf;
        var canReparent = editable && selected is not null
            && _sceneDocument!.CanReparentSceneNodeToAnyParent(selected.NodePath);
        move.IsVisible = move.IsEnabled = canReparent;
        // Boundary moves are absent, not disabled, matching this menu's
        // contract (a leaf offers no branch command rather than a dead one).
        var canMoveUp = editable && selected is not null
            && _sceneDocument!.CanReorderSceneNode(selected.NodePath, -1);
        moveUp.IsVisible = moveUp.IsEnabled = canMoveUp;
        var canMoveDown = editable && selected is not null
            && _sceneDocument!.CanReorderSceneNode(selected.NodePath, 1);
        moveDown.IsVisible = moveDown.IsEnabled = canMoveDown;
        copy.IsVisible = selected is not null;
        copy.IsEnabled = selected is not null;
        // The canonical glyphs are resolved here as well as at construction: the
        // hierarchy control only lives in the attached scene surface, so this is
        // the point where the shared icon catalog is actually reachable.
        var target = _controls["authoring-nodes"];
        add.Icon = GamesMenuIcon("square-plus", target);
        branch.Icon = GamesMenuIcon(expanding ? "chevron-right" : "chevron-down", target);
        source.Icon = GamesMenuIcon("code", target);
        duplicate.Icon = GamesMenuIcon("duplicate", target);
        copy.Icon = GamesMenuIcon("copy", target);
    }

    private async Task<string?> PromptSceneNameAsync(string title, string label, string command, string current, CancellationToken token)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var input = new HavenTextInput { Text = current, MaxLength = 256, PlaceholderText = label };
        var apply = new HavenButton { Content = command, IsDefault = true };
        apply.Classes.Add("accent");
        var cancel = new HavenButton { Content = "Cancel", IsCancel = true };
        var dialog = new Window { Title = title, Width = 420, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
                input, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, apply } }
            } } };
        // Native child windows do not inherit the routed owner's theme
        // resources. Use the same canonical CUI surface as its other popups.
        using var themeSurface = dialog.Bind(Window.BackgroundProperty, this.GetResourceObservable("CuiPopupSurfaceBrush"));
        string? answer = null;
        apply.Click += (_, _) => { answer = input.Text?.Trim() ?? ""; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        token.ThrowIfCancellationRequested();
        await dialog.ShowDialog(owner);
        token.ThrowIfCancellationRequested();
        return answer;
    }

    private sealed record SavedSceneCopyRequest(GodotProjectSnapshot Project, string SourcePath, long Revision);

    private SavedSceneCopyRequest? CaptureSavedSceneCopy()
    {
        var path = _contentsBrowser?.SelectedPath;
        return _project is { Truncated: false } project && path is not null && !HasDirtySource
            && !IsPreview && _workspace is IGodotProjectSceneCopy
            && path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
            && project.Files.Any(file => file.RelativePath == path && file.Kind == GodotFileKind.Scene && file.CanEdit)
            ? new(project, path, _sourceRevision) : null;
    }

    private async Task CopySavedSceneAsync(SavedSceneCopyRequest? captured, CancellationToken token)
    {
        if (captured is null || _workspace is not IGodotProjectSceneCopy copier)
            throw new InvalidOperationException("Select a saved text scene in Manage Game Contents.");
        void DemandCurrentSelection()
        {
            token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || IsPreview || HasDirtySource || !ReferenceEquals(_project, captured.Project)
                || _sourceRevision != captured.Revision || _contentsBrowser?.SelectedPath != captured.SourcePath)
                throw new InvalidOperationException("The selected scene or project changed. Nothing was copied.");
        }
        DemandCurrentSelection();
        var expected = await _workspace.ReadAsync(captured.Project.Root, captured.SourcePath, token);
        DemandCurrentSelection();
        var example = Path.GetFileNameWithoutExtension(captured.SourcePath) + " Copy";
        var name = await PromptSceneNameAsync("Duplicate saved scene", "New scene name", "Duplicate", example, token);
        if (name is null) return;
        DemandCurrentSelection();
        if (name.Length == 0 || name.Any(character => char.IsControl(character)
                || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            throw new InvalidDataException("Enter a new scene name, not a folder or path.");
        var filename = name.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? name : name + ".tscn";
        var slash = captured.SourcePath.LastIndexOf('/');
        var relative = (slash < 0 ? "" : captured.SourcePath[..(slash + 1)]) + filename;
        var copy = await copier.CopySceneAsync(captured.Project.Root, expected, relative, token);
        // Publication is already complete here. Do not remove owner data just
        // because a later refresh or navigation became unavailable.
        _signalListingChange?.Invoke(captured.Project.Root);
        try { await RefreshFilesAsync(token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            if (!_disposed) Label("status", "Scene copied to " + copy.RelativePath + ". Refresh Contents to see it.");
            return;
        }
        Label("status", "Duplicated the saved scene to " + copy.RelativePath + ". The original is unchanged.");
    }

    private sealed record ProjectAssetCopyRequest(GodotProjectSnapshot Project, GodotProjectFile File, long Revision);

    private ProjectAssetCopyRequest? CaptureProjectAssetCopy()
    {
        var path = _contentsBrowser?.SelectedPath;
        return _project is { Truncated: false } project && path is not null && !HasDirtySource
            && !IsPreview && _workspace is IGodotProjectAssetCopy copier
            && project.Files.FirstOrDefault(file => file.RelativePath == path) is { } file
            && copier.CanCopyAsset(file) ? new(project, file, _sourceRevision) : null;
    }

    private async Task CopyProjectAssetAsync(ProjectAssetCopyRequest? captured, CancellationToken token)
    {
        if (captured is null || _workspace is not IGodotProjectAssetCopy copier)
            throw new InvalidOperationException("Select a supported asset in Manage Game Contents.");
        void DemandCurrentSelection()
        {
            token.ThrowIfCancellationRequested();
            if (_disposed || _retiring || IsPreview || HasDirtySource || !ReferenceEquals(_project, captured.Project)
                || _sourceRevision != captured.Revision || _contentsBrowser?.SelectedPath != captured.File.RelativePath)
                throw new InvalidOperationException("The selected file or project changed. Nothing was copied.");
        }
        DemandCurrentSelection();
        await using var operation = copier.OpenAssetCopy(captured.Project.Root, captured.File, token);
        var suffix = Path.GetExtension(captured.File.RelativePath);
        var example = Path.GetFileNameWithoutExtension(captured.File.RelativePath) + " Copy";
        var name = await PromptSceneNameAsync("Copy file", "New file name", "Copy", example, token);
        if (name is null) return;
        DemandCurrentSelection();
        if (name.Length == 0 || name is "." or ".." || name.Any(character => char.IsControl(character)
                || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            throw new InvalidDataException("Enter a new filename, not a folder or path.");
        var filename = name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name : name + suffix;
        var copy = await operation.CopyAsync(filename, token);
        _signalListingChange?.Invoke(captured.Project.Root);
        try { await RefreshFilesAsync(token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            if (!_disposed) Label("status", "File copied to " + copy.RelativePath + ". Refresh Contents to see it.");
            return;
        }
        Label("status", "Copied the file to " + copy.RelativePath + ". The original is unchanged.");
    }

    /// <summary>Shared browser commands use the current real Contents selection.</summary>
    private void AttachContentsContextMenu(SelectingItemsControl list)
    {
        var menu = new HavenContextMenu();
        var open = new HavenMenuItem { Header = "Open", Icon = GamesMenuIcon("folder-open", list) };
        open.Click += async (_, _) => await ActAsync("open-file");
        var copy = new HavenMenuItem
        { Header = "Copy project path", Icon = GamesMenuIcon("copy", list) };
        copy.Click += async (_, _) => await CopySelectedContentsPathAsync(absolute: false);
        var copyAbsolute = new HavenMenuItem
        { Header = "Copy absolute path", Icon = GamesMenuIcon("copy", list) };
        copyAbsolute.Click += async (_, _) => await CopySelectedContentsPathAsync(absolute: true);
        var reveal = new HavenMenuItem
        { Header = "Show in folder", Icon = GamesMenuIcon("folder", list) };
        reveal.Click += (_, _) =>
        {
            var relative = _contentsBrowser?.SelectedPath;
            if (relative is null) return;
            var folder = AssetFolder(relative);
            SetContentsFolder(folder == "/" ? "" : folder);
            SetContentsSelection(relative);
        };
        // Import and creation live in the browser's own context menu so the owner
        // never has to hunt another destination for the way to add content. Each
        // command routes to the same real writer and canonical editor as the
        // visible + Add dialog; nothing is a placeholder.
        var importFiles = new HavenMenuItem
        { Header = "Import files…", Icon = GamesMenuIcon("plus", list) };
        importFiles.Click += async (_, _) => await ActAsync("contents-import-files");
        var newFolder = new HavenMenuItem { Header = "Folder", Icon = GamesMenuIcon("folder", list) };
        newFolder.Click += async (_, _) => await ActAsync("contents-new-folder");
        var newScript = new HavenMenuItem { Header = "C# script…", Icon = GamesMenuIcon("code", list) };
        newScript.Click += async (_, _) => await ActAsync("contents-new-script");
        var newMaterial = new HavenMenuItem { Header = "Material", Icon = GamesMenuIcon("palette", list) };
        newMaterial.Click += async (_, _) => await ActAsync("contents-new-material");
        var newPrefab = new HavenMenuItem { Header = "Prefab", Icon = GamesMenuIcon("layers", list) };
        newPrefab.Click += async (_, _) => await ActAsync("contents-new-prefab");
        var newGraph = new HavenMenuItem { Header = "Visual script", Icon = GamesMenuIcon("puzzle", list) };
        newGraph.Click += async (_, _) => await ActAsync("contents-new-graph");
        var newScene = new HavenMenuItem { Header = "Scene…", Icon = GamesMenuIcon("layers", list) };
        newScene.Click += async (_, _) => await ActAsync("contents-new-scene");
        var create = new HavenMenuItem { Header = "New", Icon = GamesMenuIcon("plus", list) };
        create.ItemsSource = new Control[] { newFolder, newScript, newMaterial, newPrefab, newGraph, new Separator(), newScene };
        var mainLevel = new HavenMenuItem
        { Header = "Set as main scene", Icon = GamesMenuIcon("pin", list) };
        mainLevel.Click += async (_, _) =>
        {
            var relative = _contentsBrowser?.SelectedPath;
            if (relative is null) return;
            await ActAsync("open-file");
            if (_contentsBrowser?.SelectedPath == relative) await ActAsync("set-main-level");
        };
        // Relocation is a real file-browser action. It refuses while a saved
        // project file still names the old path rather than rewriting references.
        var rename = new HavenMenuItem { Header = "Rename…", Icon = GamesMenuIcon("pen", list) };
        rename.Click += async (_, _) => await ActAsync("contents-rename");
        var duplicateScene = new HavenMenuItem { Header = "Duplicate saved scene…", Icon = GamesMenuIcon("duplicate", list), IsVisible = false };
        duplicateScene.Click += async (_, _) => await ActAsync("copy-saved-scene");
        var copyAsset = new HavenMenuItem { Header = "Copy file…", Icon = GamesMenuIcon("copy", list), IsVisible = false };
        copyAsset.Click += async (_, _) => await ActAsync("copy-project-asset");
        var move = new HavenMenuItem
        { Header = "Move to folder…", Icon = GamesMenuIcon("move", list) };
        move.Click += async (_, _) => await ActAsync("contents-move");
        var attachHud = new HavenMenuItem { Header = "Attach HUD…", Icon = GamesMenuIcon("layers", list) };
        attachHud.Click += async (_, _) => await ActAsync(CanReviewPreparedHud(_contentsBrowser?.SelectedPath)
            ? "hud-attach-review" : "hud-attach-existing");
        menu.ItemsSource = new Control[]
        {
            open, mainLevel, attachHud, new Separator(), rename, move, duplicateScene, copyAsset, new Separator(), importFiles, create, new Separator(),
            copy, copyAbsolute, reveal
        };
        CompactMenu(menu);
        TrackMenuOcclusion(menu);
        menu.Opening += (_, _) =>
        {
            var relative = _contentsBrowser?.SelectedPath;
            var commands = relative is null ? [] : _contentsBrowser?.CommandsFor(relative) ?? [];
            var selected = relative is not null;
            attachHud.IsVisible = CanReviewPreparedHud(relative) || CanReviewExistingHud(relative);
            attachHud.IsEnabled = attachHud.IsVisible && !_busy && !_loadingProject;
            open.IsVisible = selected;
            copy.IsVisible = selected;
            copyAbsolute.IsVisible = selected;
            reveal.IsVisible = selected;
            mainLevel.IsVisible = selected
                && commands.Any(command => command.Id == FileBrowserCommandIds.SetMainLevel);
            open.IsEnabled = commands.Any(command => command.Id == FileBrowserCommandIds.Open && command.Enabled);
            copy.IsEnabled = commands.Any(command => command.Id == FileBrowserCommandIds.CopyPath && command.Enabled);
            copyAbsolute.IsEnabled = copy.IsEnabled;
            mainLevel.IsEnabled = commands.Any(command => command.Id == FileBrowserCommandIds.SetMainLevel && command.Enabled);
            reveal.IsEnabled = copy.IsEnabled;
            // Import and New stay available whenever a project is open, even with
            // no file selected, so adding content is never hidden behind a click.
            var writable = _initialized && !_busy && !_loadingProject && !_retiring
                && _project is not null && !HasDirtySource && _workspace is IGodotProjectFileOperations;
            importFiles.IsEnabled = writable;
            create.IsEnabled = writable;
            var relocatable = selected && writable && _workspace is IGodotProjectFileRelocation
                && _project is { Truncated: false };
            rename.IsVisible = selected; move.IsVisible = selected;
            rename.IsEnabled = relocatable; move.IsEnabled = relocatable;
            duplicateScene.IsEnabled = duplicateScene.IsVisible = writable && CaptureSavedSceneCopy() is not null;
            copyAsset.IsEnabled = copyAsset.IsVisible = writable && CaptureProjectAssetCopy() is not null;
            newScene.IsEnabled = _initialized && !_busy && !_loadingProject && !_retiring
                && _project is not null && !HasDirtySource;
        };
        list.ContextMenu = menu;
    }

    private string ContentsFolder() => _contentsBrowser?.Folder ?? "";

    private void PresentContentsFolders()
    {
        if (_project is not null) SyncContentsBrowser(_project);
        var choices = new List<FolderChoice> { new(null, "All contents") };
        foreach (var folder in _contentsBrowser?.Folders() ?? [])
            choices.Add(new(folder.Path, ContentsFolderDisplayLabel(folder)));
        _presentingContentsBrowser = true;
        try
        {
            foreach (var key in new[] { "contents-folders", "asset-folders" })
            {
                var select = Select(key);
                if (select is null || !_controls.ContainsKey(key)) continue;
                select.ItemsSource = choices;
                select.SelectedItem = choices.FirstOrDefault(choice => choice.Path == _contentsFolder) ?? choices[0];
            }
        }
        finally { _presentingContentsBrowser = false; }
        PresentContentsPath();
    }

    private void PresentContentsPath()
    {
        var project = _project;
        string label;
        if (project is null) label = "Contents";
        else if (_contentsFolder is null) label = project.Name + " · all contents";
        else if (_contentsFolder.Length == 0) label = project.Name + " / Project root";
        else
        {
            var breadcrumbs = _contentsBrowser?.Breadcrumbs();
            label = breadcrumbs is { Count: > 1 }
                ? string.Join(" / ", breadcrumbs.Select(crumb => crumb.Label))
                : project.Name + " / " + _contentsFolder.Replace("/", " / ", StringComparison.Ordinal);
        }
        Label("contents-path", label);
        Label("contents-create-folder", _contentsRelocation is { } relocation
            ? "Relocating " + relocation.Source + "."
            : _contentsFolder is { Length: > 0 } target
                ? "Creating inside " + target + "."
                : "Creating at the project root.");
    }

    /// <summary>Contents lists folders at every depth. A long relative path is
    /// trimmed with an ellipsis instead of being cut mid-word, and the complete
    /// label stays available as the item's tooltip. The list is height-bounded by
    /// the authored page so the kind filter, sort order and search under it stay
    /// reachable without scrolling the whole browser body.</summary>
    private static ListBox CreateFolderChoiceList() => new()
    {
        ItemTemplate = new FuncDataTemplate<FolderChoice>((choice, _) =>
        {
            var label = choice?.Label ?? "";
            var text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            // The visible label is the indented folder name; the tooltip keeps
            // the complete project path so nesting never hides where it lives.
            if (choice?.Path is { Length: > 0 } path) ToolTip.SetTip(text, path);
            else if (label.Length > 0) ToolTip.SetTip(text, label);
            return text;
        })
    };

    private ListBox CreateAssetTileList() => new()
    {
        Name = "games-asset-tiles",
        ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
        ItemTemplate = new FuncDataTemplate<AssetTile>((tile, _) =>
        {
            var image = new Image { Width = 52, Height = 38, Stretch = Stretch.Uniform, Source = tile?.Preview };
            var name = new TextBlock
            {
                FontFamily = EditorInterfaceFont(this),
                Text = tile?.Name ?? "", FontSize = 11, MaxWidth = 84, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center
            };
            var kind = new TextBlock
            {
                FontFamily = EditorInterfaceFont(this),
                Text = tile?.Kind ?? "", FontSize = 10, Opacity = .68,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            // A docked browser fits more real projects per row without shrinking
            // the label below legibility. The tile stays a comfortable drop target.
            var stack = new StackPanel { Spacing = 1, Children = { image, name, kind } };
            var border = new Border { Width = 90, Padding = new Thickness(4, 3), Child = stack };
            ToolTip.SetTip(border, tile?.Detail ?? "");
            return border;
        })
    };

    private async Task RefreshAssetTilesAsync(CancellationToken token)
    {
        ClearAssetTiles();
        var project = _project;
        if (project is null) { PresentAssetTiles(); return; }
        var iconTarget = _controls["asset-tiles"];
        var operations = _workspace as IGodotProjectFileOperations;
        var thumbnailBudget = 36;
        // Reading every scene on every refresh would make a large project slow.
        // Re-read only scenes whose identity changed, within a bounded budget.
        var sceneBudget = 64;
        var files = project.Files.Take(400).ToArray();
        var tiles = new List<AssetTile>(files.Length);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_project, project)) return;
            IImage? preview = null;
            var extension = Path.GetExtension(file.RelativePath).ToLowerInvariant();
            if (extension == ".tscn" && sceneBudget > 0
                && (!_sceneLevels.TryGetValue(file.RelativePath, out var known) || known.Bytes != file.Bytes))
            {
                sceneBudget--;
                try
                {
                    var source = await _workspace.ReadAsync(project.Root, file.RelativePath, token);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(_project, project)) return;
                    var document = GodotSceneDocument.Parse(project.Root, file.RelativePath, source.Text);
                    _sceneLevels[file.RelativePath] = new(file.Bytes, GodotLevelStyle.IsLevel(document), GodotLevelStyle.IsPrefab(document));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                    or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
                {
                    // An unreadable scene stays an ordinary scene label; do not
                    // cache the failure, so a later refresh can read it again.
                }
            }
            if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" && operations is not null && thumbnailBudget > 0)
            {
                thumbnailBudget--;
                try
                {
                    var data = await operations.ReadAssetPreviewAsync(project.Root, file.RelativePath, token);
                    token.ThrowIfCancellationRequested();
                    using var stream = new MemoryStream(data.Bytes, writable: false);
                    var bitmap = Bitmap.DecodeToWidth(stream, 96);
                    _assetTileBitmaps.Add(bitmap);
                    preview = bitmap;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                    or NotSupportedException or InvalidOperationException) { preview = null; }
            }
            preview ??= ResolveGamesAtlasIcon("icon:" + AssetIcon(file), iconTarget);
            tiles.Add(new AssetTile(file.RelativePath, Path.GetFileName(file.RelativePath),
                AssetKindLabel(file), AssetFolder(file.RelativePath), preview, file.RelativePath));
        }
        if (!ReferenceEquals(_project, project)) return;
        _assetTiles.Clear(); _assetTiles.AddRange(tiles);
        PresentAssetTiles();
    }

    private void PresentAssetTiles()
    {
        var tiles = Select("asset-tiles");
        if (tiles is null || !_controls.ContainsKey("asset-tiles")) return;
        var iconTarget = _controls["asset-tiles"];
        var lookup = _assetTiles.ToDictionary(tile => tile.RelativePath, StringComparer.OrdinalIgnoreCase);
        var shown = ContentsFiles().Select(file => (lookup.TryGetValue(file.RelativePath, out var tile)
                ? tile
                : new AssetTile(file.RelativePath, Path.GetFileName(file.RelativePath), AssetKindLabel(file),
                    AssetFolder(file.RelativePath), ResolveGamesAtlasIcon("icon:" + AssetIcon(file), iconTarget), file.RelativePath))
            with { Kind = ContentsKindLabel(file) })
            .ToArray();
        _presentingContentsBrowser = true;
        try
        {
            tiles.ItemsSource = shown;
            var selectedPath = _contentsBrowser?.SelectedPath;
            tiles.SelectedItem = shown.FirstOrDefault(tile => tile.RelativePath == selectedPath);
        }
        finally { _presentingContentsBrowser = false; }
        Enabled("asset-drawer-close", _initialized && !_busy && !_retiring);
    }

    private void ClearAssetTiles()
    {
        _assetTiles.Clear();
        Select("asset-tiles").ItemsSource = Array.Empty<AssetTile>();
        foreach (var bitmap in _assetTileBitmaps) bitmap.Dispose();
        _assetTileBitmaps.Clear();
    }

    internal async Task OpenSelectedAssetAsync()
    {
        if (_busy || _loadingProject || _retiring || IsPreview) return;
        if (Select("asset-tiles").SelectedItem is not AssetTile tile) return;
        RecordRecentAsset(tile.RelativePath);
        var extension = Path.GetExtension(tile.RelativePath).ToLowerInvariant();
        if (extension == ".tscn")
        {
            // A level opened from the current level's drawer is still its own
            // project-bound document, not another scene in this tab. Hosts
            // without navigation keep the in-place fallback below.
            if (TryOpenLevelDocument(tile.RelativePath)) return;
            try
            {
                DemandSaved();
                await OpenSourceAsync(tile.RelativePath, _lifetime.Token);
                await ShowSceneViewAsync("return", _lifetime.Token);
                Label("status", "Opened " + tile.RelativePath + ".");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            { Label("status", error.Message); }
            return;
        }
        // A CUI layout uses the shared UI editor from both Contents and the
        // level drawer. Scripts and shaders keep their canonical Code tab.
        if (GamesBuildScriptHandoff.IsCuiDocument(tile.RelativePath) ||
            (_navigate is not null && GamesCodeDocumentRoute.IsCodePath(tile.RelativePath)))
        {
            try { await OpenEditableCodeDocumentAsync(tile.RelativePath, _lifetime.Token); }
            catch (HavenOS.Home.NativeUI.HomeInlineReviewExpiredException) when (!_retiring && !_disposed)
            { Label("status", "Build review expired. Open the script again."); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or FormatException)
            { Label("status", error.Message); }
            return;
        }
        // An image keeps its canonical Picture document instead of replacing
        // this level or Manage Game tab with an in-place Contents preview.
        if (TryOpenPictureDocument(tile.RelativePath)) return;
        if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".wav" or ".ogg" or ".mp3")
        {
            var file = _project?.Files.FirstOrDefault(candidate => candidate.RelativePath == tile.RelativePath);
            if (file is null) { Label("status", "Refresh the project contents before opening this file."); return; }
            try
            {
                await OpenFileAsync(file, _lifetime.Token);
                SetWorkspaceView("assets");
                // A tile-open is not an ActAsync command, so it must present the
                // destination itself; otherwise the status changes while the old
                // surface stays on screen.
                Present();
                Label("status", "Showing " + tile.RelativePath + " in Assets.");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            { Label("status", error.Message); }
            return;
        }
        try
        {
            DemandSaved();
            await OpenSourceAsync(tile.RelativePath, _lifetime.Token);
            SetWorkspaceView("development");
            // Present the source destination from the tile gesture itself. The
            // level document must actually show the opened script or shader,
            // not only report it in the status line.
            Present();
            Label("status", "Opened " + tile.RelativePath + " in the project source editor.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { Label("status", error.Message); }
    }

    private bool PlacementIsTwoDimensional =>
        _sceneDocument?.Nodes.FirstOrDefault()?.TransformKind == GodotSceneTransformKind.Canvas2D;

    /// <summary>Converts a viewport-space drop point to a snapped world
    /// placement (Games V3.1 §9/D11: Move increment quantises the absolute
    /// placement when Move snapping is enabled, in any mode).</summary>
    private bool TryAssetDropWorld(Point viewportPoint, out System.Numerics.Vector3 world, out Point snappedScreen)
    {
        world = default; snappedScreen = viewportPoint;
        if (!_sceneViewport.TryScreenToWorld(viewportPoint, PlacementIsTwoDimensional, out var raw))
            return false;
        var snap = _sceneViewport.SnapSettings;
        world = snap.MoveEnabled
            ? new System.Numerics.Vector3(
                (float)GamesSnapSettings.Quantize(raw.X, snap.MoveIncrement),
                (float)GamesSnapSettings.Quantize(raw.Y, snap.MoveIncrement),
                (float)GamesSnapSettings.Quantize(raw.Z, snap.MoveIncrement))
            : raw;
        if (_sceneViewport.TryWorldToScreen(world, PlacementIsTwoDimensional, out var projected))
            snappedScreen = projected;
        return true;
    }

    private void UpdateAssetDragPreview(PointerEventArgs args)
    {
        if (_assetDrag is not { } drag)
        {
            _sceneViewport.AssetPlacementPoint = null;
            _sceneViewport.AssetPlacementLabel = null;
            return;
        }
        var target = AssetDropSurface(_authoringVisible, _embeddedHost, _sceneViewportHost);
        Point? preview = null;
        if (target.IsEffectivelyVisible)
        {
            var inTarget = args.GetPosition(target);
            if (new Rect(default(Point), target.Bounds.Size).Contains(inTarget))
            {
                var viewportPoint = target.TranslatePoint(inTarget, _sceneViewport) ?? inTarget;
                preview = TryAssetDropWorld(viewportPoint, out _, out var snapped)
                    ? snapped : viewportPoint;
            }
        }
        _sceneViewport.AssetPlacementPoint = preview;
        _sceneViewport.AssetPlacementLabel = preview is null ? null : drag.Tile.Name;
    }

    private void BeginAssetDrag(PointerPressedEventArgs args)
    {
        if (_busy || _loadingProject || _retiring || _project is null || _sceneDocument is null
            || IsPreview || !IsSceneSource) return;
        var source = args.Source as Visual;
        while (source is not null && source.DataContext is not AssetTile) source = source.GetVisualParent();
        if (source?.DataContext is not AssetTile tile || !IsPlaceableAsset(tile.RelativePath)) return;
        // Drags may start on drawer tiles or contents-strip slots; the host
        // control owns capture and coordinates for the gesture.
        var host = _contentsStripControl is not null && _contentsStripControl.GetVisualDescendants().Contains(source as Visual)
            ? _contentsStripControl : Select("asset-tiles");
        if (!args.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
        CancelAssetDrag();
        _assetDrag = new(tile, _project.Root, _sceneDocument.SceneRelativePath, _sceneDocument.SourceSha256,
            _sourceRevision, args.Pointer, args.GetPosition(host), host);
        host.Focus();
        args.Pointer.Capture(host);
        // The authoring viewport draws the raised native engine child, which
        // otherwise consumes the pointer across its whole visible area. Release
        // only that child's input region for the drag so the page sees the
        // motion and release; the engine keeps rendering and the region returns
        // with the drop or cancel.
        _embeddedHost.SetSurfaceInputTransparent(true);
        if (_embeddedHost.IsSurfaceShapeUnavailable && _embeddedHost.HasAttachedGame)
            Label("status", "The engine surface owns the pointer in this window, so the drag cannot reach the viewport. "
                + "Use Assign to object for " + tile.Name + ".");
        else
            Label("status", "Drag " + tile.Name + " onto the viewport to place it there.");
    }

    /// <summary>A drop belongs to the surface the pointer actually sees.
    /// Native authoring hides the managed viewport, so measuring the drop
    /// there reported every real drop as outside the scene. Prefer the
    /// raised engine surface while it is the visible projection, and keep the
    /// managed fallback for ordinary renderer-free authoring.</summary>
    internal static Control AssetDropSurface(bool authoringVisible, Control authoring, Control fallback) =>
        authoringVisible && authoring.IsEffectivelyVisible ? authoring : fallback;

    private void EndAssetDrag(PointerReleasedEventArgs args)
    {
        if (_assetDrag is not { } drag || drag.Pointer != args.Pointer) return;
        var end = args.GetPosition(drag.Host);
        var moved = Math.Abs(end.X - drag.Start.X) + Math.Abs(end.Y - drag.Start.Y) > 4;
        var target = AssetDropSurface(_authoringVisible, _embeddedHost, _sceneViewportHost);
        var inTarget = args.GetPosition(target);
        var overViewport = target.IsEffectivelyVisible
            && new Rect(default(Point), target.Bounds.Size).Contains(inTarget);
        Point? viewportPoint = null;
        System.Numerics.Vector3? worldPosition = null;
        if (overViewport)
        {
            viewportPoint = target.TranslatePoint(inTarget, _sceneViewport) ?? inTarget;
            if (TryAssetDropWorld(viewportPoint.Value, out var world, out _))
                worldPosition = world;
        }
        CancelAssetDrag();
        if (!moved || !overViewport) return;
        args.Handled = true;
        // A real drag can outlast the action that started it. Dropping the
        // request without saying so left the drag hint on screen and placed
        // nothing. Report the wait instead of silently discarding the drop.
        if (_busy || _loadingProject)
        {
            Label("status", "Wait for the current Games action to finish, then drag " + drag.Tile.Name
                + " onto the viewport again.");
            return;
        }
        _pendingAssetDrop = new(drag.Tile, drag.ProjectRoot, drag.SourceSha, drag.Revision, viewportPoint, worldPosition);
        _ = ActAsync("place-asset");
    }

    private void CancelAssetDrag()
    {
        var drag = _assetDrag; _assetDrag = null;
        _sceneViewport.AssetPlacementPoint = null;
        _sceneViewport.AssetPlacementLabel = null;
        _embeddedHost.SetSurfaceInputTransparent(false);
        drag?.Pointer.Capture(null);
    }

    private async Task PlaceAssetAsync(CancellationToken token)
    {
        var drop = _pendingAssetDrop; _pendingAssetDrop = null;
        var project = _project ?? throw new InvalidOperationException("Open a game project first.");
        if (drop is null || !IsSceneSource || IsPreview || _sceneDocument is null)
            throw new InvalidOperationException("Open a scene before placing an asset.");
        if (drop.ProjectRoot != project.Root || drop.Revision != _sourceRevision
            || drop.SourceSha != _sceneDocument.SourceSha256)
            throw new InvalidOperationException("The scene changed during the drag. The source draft was preserved; try again.");
        if (!project.Files.Any(file => file.RelativePath == drop.Tile.RelativePath))
            throw new InvalidOperationException("Refresh the project contents before placing this file.");
        var extension = Path.GetExtension(drop.Tile.RelativePath).ToLowerInvariant();
        // A drag is the same gameplay assignment as Assign to object. GDScript is not a
        // Games gameplay language, so dropping it must not silently attach it either.
        if (GodotGameplayScript.IsDefinition(drop.Tile.RelativePath))
            throw new InvalidDataException(GodotGameplayScript.UnsupportedLanguage + " Drop a C# .cs file on a registered object instead.");
        var selected = DemandEditableSceneNode();
        // A drop on a specific entity assigns to that entity (Games V3.1 §9
        // placement parent rules keep the existing selected-object fallback).
        if (drop.ViewportPoint is { } dropPoint
            && _sceneViewport.HitTestNode(dropPoint) is { } hitPath && hitPath != selected.NodePath
            && _sceneDocument.Nodes.FirstOrDefault(node => node.NodePath == hitPath) is { IsEditable: true } hitNode)
        {
            _selectedSceneNode = hitPath;
            selected = hitNode;
            PresentAuthoringSelection();
        }
        if (extension == ".tscn")
        {
            // A prefab drop places a copy of its entities; an ordinary scene
            // cannot be placed inside another scene.
            var prefabSource = await _workspace.ReadAsync(project.Root, drop.Tile.RelativePath, token);
            token.ThrowIfCancellationRequested();
            DemandUnchangedSource(drop.Revision);
            if (_selectedSceneNode != selected.NodePath || _project?.Root != project.Root
                || _sceneDocument?.SourceSha256 != drop.SourceSha)
                throw new InvalidOperationException("The scene or object changed during the drop. Its draft was preserved.");
            var prefab = GodotSceneDocument.Parse(project.Root, drop.Tile.RelativePath, prefabSource.Text);
            if (!GodotLevelStyle.IsPrefab(prefab))
                throw new InvalidDataException(drop.Tile.RelativePath + " is a scene, not a prefab. "
                    + "Open it as a scene instead of placing it inside another scene; use New prefab in Add to Contents for a reusable template.");
            var prefabName = Path.GetFileNameWithoutExtension(drop.Tile.RelativePath);
            if (string.IsNullOrWhiteSpace(prefabName)) prefabName = "Prefab";
            string? placedPath = null;
            EditScene((document, node) =>
            {
                var placed = document.ExpandPrefabNodes(document.SourceText, node.Identity, prefab, prefabName);
                placedPath = placed.NodePath;
                var text = placed.Text;
                if (drop.WorldPosition is not { } world) return text;
                var parentWorld = node.LocalTransform;
                var ancestor = node;
                while (!ancestor.TopLevel && ancestor.Parent is { } parentPath
                    && document.Nodes.FirstOrDefault(candidate => candidate.NodePath == parentPath) is { } parentNode)
                {
                    parentWorld *= parentNode.LocalTransform;
                    ancestor = parentNode;
                }
                var local = System.Numerics.Matrix4x4.Invert(parentWorld, out var inverse)
                    ? System.Numerics.Vector3.Transform(world, inverse) : world;
                var expanded = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
                var rootNode = expanded.GetNode(placed.NodePath);
                return rootNode.TransformKind == GodotSceneTransformKind.Canvas2D
                    ? expanded.SetPosition(text, rootNode.Identity, new System.Numerics.Vector2(local.X, local.Y))
                    : expanded.SetPosition(text, rootNode.Identity, local);
            });
            if (placedPath is null) throw new InvalidOperationException("The prefab placement did not produce an entity. Its draft was preserved.");
            _selectedSceneNode = placedPath;
            PresentAuthoringSelection();
            Label("status", "Placed prefab " + drop.Tile.RelativePath + " as " + placedPath + ". Save scene to publish it.");
            RecordRecentAsset(drop.Tile.RelativePath);
            return;
        }
        if (extension == GodotGameplayScript.Extension || selected.Type is "Sprite2D" or "TextureRect")
        {
            await AssignSceneAssetAsync(drop.Tile.RelativePath, currentChoice: null, token);
            RecordRecentAsset(drop.Tile.RelativePath);
            return;
        }
        _ = await FileOperations().ReadAssetPreviewAsync(project.Root, drop.Tile.RelativePath, token);
        DemandUnchangedSource(drop.Revision);
        if (_selectedSceneNode != selected.NodePath || _project?.Root != project.Root
            || _sceneDocument?.SourceSha256 != drop.SourceSha)
            throw new InvalidOperationException("The scene or object changed during the drop. Its draft was preserved.");
        // A texture dropped on any other object becomes a new Sprite2D child of that object.
        var name = Path.GetFileNameWithoutExtension(drop.Tile.RelativePath);
        if (string.IsNullOrWhiteSpace(name)) name = "Sprite";
        var path = selected.NodePath == "." ? name : selected.NodePath + "/" + name;
        var index = 1;
        while (_sceneDocument.Nodes.Any(node => node.NodePath == path)) path = (selected.NodePath == "." ? "" : selected.NodePath + "/")
            + name + (++index).ToString(CultureInfo.InvariantCulture);
        EditScene((document, node) =>
        {
            var text = document.AddNode(document.SourceText, node.Identity, path[(path.LastIndexOf('/') + 1)..], "Sprite2D");
            var next = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, text);
            var assigned = next.AssignExternalResource(text, next.GetNode(path).Identity, next.SourceSha256, drop.Tile.RelativePath);
            if (drop.WorldPosition is not { } world) return assigned;
            // The new entity's position property is parent-local; convert the
            // snapped drop point through the parent's composed world transform
            // (row-vector: world = local * parentWorld, TopLevel detaches).
            var parentWorld = node.LocalTransform;
            var ancestor = node;
            while (!ancestor.TopLevel && ancestor.Parent is { } parentPath
                && document.Nodes.FirstOrDefault(candidate => candidate.NodePath == parentPath) is { } parentNode)
            {
                parentWorld *= parentNode.LocalTransform;
                ancestor = parentNode;
            }
            var local = System.Numerics.Matrix4x4.Invert(parentWorld, out var inverse)
                ? System.Numerics.Vector3.Transform(world, inverse) : world;
            var twoDimensional = document.Nodes.FirstOrDefault()?.TransformKind == GodotSceneTransformKind.Canvas2D;
            var local2D = new System.Numerics.Vector2(local.X, twoDimensional ? local.Y : local.Z);
            var placed = GodotSceneDocument.Parse(document.ProjectRoot, document.SceneRelativePath, assigned);
            return placed.SetPosition(assigned, placed.GetNode(path).Identity, local2D);
        });
        _selectedSceneNode = path;
        Label("status", "Added " + path + " with " + drop.Tile.RelativePath + ". Save scene to publish it.");
        RecordRecentAsset(drop.Tile.RelativePath);
    }

    /// <summary>Root-default parent for the Add dialog (OWNER-1223 P0, lane 03
    /// half; lane 01 owns the Present*/DemandEditable selection invariant):
    /// with no same-document selection, the scene root becomes the parent and
    /// is made visible in the tree, instead of disabling Add with "Select a
    /// parent object in the hierarchy first." Never invents a parent in a
    /// different document — IsSceneSource and the live document guard that.</summary>
    private void EnsureRootSelectionForAddDialog()
    {
        if (!IsSceneSource || IsPreview || _sceneDocument is null) return;
        if (SelectedSceneNode() is not null) return;
        var root = _sceneDocument.Nodes.FirstOrDefault(node => node.NodePath == ".")
            ?? _sceneDocument.Nodes.FirstOrDefault();
        if (root is null) return;
        _selectedSceneNode = root.NodePath;
        _collapsedSceneNodes.Remove(root.NodePath);
        _inspectorIdentity = null;
    }

    private void ShowComponentDialog(string? requestedType = null)
    {
        if (!IsSceneSource || IsPreview) { Label("status", "Open a scene before adding an object."); return; }
        EnsureRootSelectionForAddDialog();
        _showComponentDialog = true;
        var type = requestedType ?? Select("component-type").SelectedItem as string ?? ComponentDefaultFor(_activeView);
        Input("component-name").Text = "";
        ResetComponentPicker(_activeView, type);
        SuggestComponentName();
        Present();
        FocusWhenAvailable("component-query", () => _showComponentDialog);
    }

    private void CloseComponentDialog()
    {
        _showComponentDialog = false;
        Present();
        // The dialog's name field owns keyboard focus while it is open. Closing
        // must return focus to the hierarchy button that opened it once the
        // action re-enables that button, rather than leave focus on a control
        // the layout just hid.
        FocusWhenAvailable("hierarchy-add", () => !_showComponentDialog);
    }

    /// <summary>Closes the Create level panel and returns the owner to the
    /// destination and action that opened it. A dialog opened from Contents
    /// keeps Contents visible; only a dialog opened from Projects reveals Scene,
    /// as before.</summary>
    private void CloseSceneCreation()
    {
        var returnFocus = _sceneCreationReturnFocus;
        var origin = _sceneCreationOrigin;
        var fromContents = origin == "assets";
        _showSceneCreation = false;
        ForgetContentsDestination();
        FocusWhenAvailable(returnFocus, () => !_showSceneCreation);
        if (origin == "projects" && _activeView == "projects") ShowSceneDestination();
        else if (fromContents)
            Label("status", "Create scene closed. "
                + (_contentsFolder is { Length: > 0 } folder ? folder : "Project root")
                + " stays open in Contents.");
    }

    /// <summary>Returns keyboard focus to the toolbar action that reopened the
    /// Create level panel, after that action leaves its busy state.</summary>
    private void RestoreSceneCreationFocus()
        => FocusWhenAvailable("new-scene", () => !_showSceneCreation);

    // Closing a dialog is often itself an action, so the opener is still
    // transiently disabled when the dialog hides. Keep one pending focus
    // request and apply it from the action's completion path.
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
        _pendingFocus = null;
        control.Focus();
    }

    private void PushUndo(string previous, string? coalesceKey = null)
    {
        var now = DateTime.UtcNow;
        if (coalesceKey is not null && coalesceKey == _liveEditKey && (now - _liveEditAt).TotalSeconds < 1.5
            && _undo.Count > 0)
        { _liveEditAt = now; _redo.Clear(); return; }
        _undo.Add(previous);
        if (_undo.Count > 80) _undo.RemoveAt(0);
        _redo.Clear();
        _liveEditKey = coalesceKey ?? "";
        _liveEditAt = now;
    }

    private void UndoScene()
    {
        if (!IsSceneSource || _undo.Count == 0) { Label("status", "Nothing to undo in this scene."); return; }
        var current = Input("source").Text ?? "";
        var previous = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(current);
        ApplySceneHistory(previous, "Undid the last scene edit.");
    }

    private void RedoScene()
    {
        if (!IsSceneSource || _redo.Count == 0) { Label("status", "Nothing to redo in this scene."); return; }
        var current = Input("source").Text ?? "";
        var next = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(current);
        ApplySceneHistory(next, "Redid the scene edit.");
    }

    private void ApplySceneHistory(string text, string message)
    {
        Input("source").Text = text;
        UpdateAuthoringDocument();
        if (_selectedSceneNode is { } selected && _sceneDocument?.Nodes.Any(node => node.NodePath == selected) != true)
            _selectedSceneNode = _sceneDocument?.Nodes.FirstOrDefault()?.NodePath;
        _inspectorIdentity = null;
        PresentAuthoring(); PresentSource();
        Label("status", message + (HasDirtySource
            ? " Save scene to keep these changes."
            : " Matches saved scene."));
    }

    private void QueueLiveEdit(string key)
    {
        if (_applyingInspector || _presentingAuthoring || !_initialized || _busy || _loadingProject
            || _retiring || IsPreview || !IsSceneSource) return;
        _livePendingKey = key;
        _liveTimer.Stop(); _liveTimer.Start();
    }

    private void FlushLiveEdit()
    {
        _liveTimer.Stop();
        var key = _livePendingKey; _livePendingKey = null;
        if (key is null || _applyingInspector || _presentingAuthoring || !_initialized || _busy
            || _loadingProject || _retiring || IsPreview || !IsSceneSource || _sceneDocument is null) return;
        try
        {
            if (key.StartsWith("transform:", StringComparison.Ordinal))
                ApplyTransform(NumberVector("position"), NumberVector("rotation"), NumberVector("scale"), key);
            else if (key.StartsWith("hud:", StringComparison.Ordinal))
                ApplyHud(key);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException
            or ArgumentException or FormatException)
        { Label("status", error.Message); }
    }

    private void ResizePane(bool horizontal, double value)
    {
        if (_restoringLayout) return;
        if (horizontal) _hierarchyWidth = value; else _inspectorWidth = value;
        LayoutAuthoring(IsNarrowLayout);
        PersistLayoutPreference();
    }

    private void PersistLayoutPreference()
    {
        if (_restoringLayout) return;
        _preferences = _preferences with
        {
            HierarchyWidth = _hierarchyWidth, InspectorWidth = _inspectorWidth,
            AssetDrawerHeight = _assetDrawerHeight, AssetDrawer = _showAssetDrawer,
            TreePinned = _treePinned, TreeSide = _treeSide,
            DetailsVisible = _showDetails, TreeVisible = _showOutliner,
            SnapMoveEnabled = _sceneViewport.SnapSettings.MoveEnabled, SnapMoveIncrement = _sceneViewport.SnapSettings.MoveIncrement,
            SnapRotateEnabled = _sceneViewport.SnapSettings.RotateEnabled, SnapRotateIncrement = _sceneViewport.SnapSettings.RotateIncrement,
            SnapScaleEnabled = _sceneViewport.SnapSettings.ScaleEnabled, SnapScaleIncrement = _sceneViewport.SnapSettings.ScaleIncrement,
            CameraSpeed = _sceneViewport.CameraSpeed, CameraFieldOfViewDegrees = _sceneViewport.FieldOfViewDegrees,
            ContentsPinned = _contentsPinned.ToArray(), ContentsRecent = _contentsRecent.ToArray()
        };
        _layoutSaveTimer.Stop(); _layoutSaveTimer.Start();
    }

    private void RestoreLayoutPreferences()
    {
        _restoringLayout = true;
        try
        {
            _hierarchyWidth = Math.Clamp(_preferences.HierarchyWidth ?? _hierarchyWidth, 170, 460);
            _inspectorWidth = Math.Clamp(_preferences.InspectorWidth ?? _inspectorWidth, 300, 520);
            _assetDrawerHeight = Math.Clamp(_preferences.AssetDrawerHeight ?? _assetDrawerHeight, 120, 400);
            _showAssetDrawer = _preferences.AssetDrawer ?? _showAssetDrawer;
            _treePinned = _preferences.TreePinned ?? _treePinned;
            _treeSide = _preferences.TreeSide is "right" ? "right" : "left";
            // P0 (OWNER-P0-INSPECTOR): on the native viewport-first surface the
            // inspector and Scene Tree were hidden until an explicit toggle —
            // "properties are missing, buttons are not visible". Both panes now
            // start visible (explicit, so viewport-first cannot gate them off);
            // a saved collapse is honoured, and the labelled Scene Tree /
            // Properties toggles remain the way to collapse them again.
            _showDetails = _preferences.DetailsVisible ?? true;
            _detailsExplicit = true;
            _showOutliner = _preferences.TreeVisible ?? true;
            _treeExplicit = true;
            _contentsPinned.Clear(); _contentsPinned.AddRange(_preferences.ContentsPinned ?? []);
            _contentsRecent.Clear(); _contentsRecent.AddRange(_preferences.ContentsRecent ?? []);
            if (_preferences.CameraSpeed is { } cameraSpeed) _sceneViewport.CameraSpeed = cameraSpeed;
            if (_preferences.CameraFieldOfViewDegrees is { } cameraFov) _sceneViewport.FieldOfViewDegrees = cameraFov;
            _sceneViewport.SnapSettings.Restore(_preferences.SnapMoveEnabled, _preferences.SnapMoveIncrement,
                _preferences.SnapRotateEnabled, _preferences.SnapRotateIncrement,
                _preferences.SnapScaleEnabled, _preferences.SnapScaleIncrement);
            ((GamesPanelSplitter)_controls["hierarchy-resize"]).SetValue(_hierarchyWidth);
            ((GamesPanelSplitter)_controls["inspector-resize"]).SetValue(_inspectorWidth);
            ((GamesPanelSplitter)_controls["asset-drawer-resize"]).SetValue(_assetDrawerHeight);
        }
        finally { _restoringLayout = false; }
        LayoutAuthoring(IsNarrowLayout);
    }

    private void SetComponentDialogHelp()
    {
        var parent = SelectedSceneNode();
        Label("component-dialog-help", parent is null
            ? "No scene object is available in this scene yet. Open a scene, then add an object."
            : parent.NodePath == "." ? "The new object becomes a child of the scene root."
            : "The new object becomes a child of " + parent.Name + ".");
    }

    private async Task SaveLayoutPreferenceAsync(CancellationToken token)
    {
        _layoutSaveTimer.Stop();
        try { await SavePreferencesAsync(token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or OperationCanceledException or System.Text.Json.JsonException)
        { if (!_disposed && !_retiring) Label("status", "The editor layout could not be saved: " + error.Message); }
    }
}
