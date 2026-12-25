using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Infrastructure.Games.Unreal;
using Haven.SceneGraph;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Shared-CUI Content Browser creation gallery and Entity/Entity Prefab template
/// chooser for UE6 canonical projects. All Scene Graph data comes from the shared
/// Haven.SceneGraph registry and templates; asset creation goes through the canonical
/// project store and never creates placeholder records.</summary>
internal sealed partial class GamesWorkspacePage
{
    private sealed record StudioTile(string Id, string Title, string Description, string IconKey, string? Badge = null);

    private sealed record StudioLeaf(string Id, string Title, string Description, string IconKey, string Kind,
        string? Language = null, string? AssetTileId = null, string? Badge = null, bool NeedsSource = false,
        string? SourceHint = null);

    private sealed record StudioSection(string Id, string Title, string Subtitle, StudioTile[] Tiles);

    private static readonly Dictionary<string, StudioLeaf> StudioLeaves = BuildStudioLeaves();
    private static readonly Dictionary<string, string[]> StudioCategories = new(StringComparer.Ordinal)
    {
        ["script"] = ["script.9sharp", "script.verse", "script.cpp", "script.rust", "script.python", "script.visual", "script.csharp"],
        ["material"] = ["material.base", "material.object"],
        ["sound"] = ["sound.effect", "sound.looping", "sound.pgc"],
        ["mesh"] = ["mesh.imported", "mesh.modelled"],
        ["animation"] = ["animation.skeletal", "animation.object", "animation.graph", "animation.sequence"],
        ["other"] = ["other.video", "other.font", "other.data-asset", "other.physical-material"]
    };

    private static readonly StudioSection[] StudioCreationSections =
    [
        new("scene-graph", "Scene Graph", "Compose shared entities, prefabs, components and scripts.",
        [
            new("scene", "Scene", "Create a new scene in this project.", "layers"),
            new("entity-prefab", "Entity Prefab", "Create a reusable prefab asset from an ordinary Scene Graph template.", "copy"),
            new("entity", "Entity", "Create an independently editable Scene Graph entity from a template.", "square-plus"),
            new("component", "Component", "Choose a reusable, versioned component capability and attach it to an entity.", "puzzle"),
            new("script", "Script", "Create a source or visual scripting resource stored with the project.", "code")
        ]),
        new("assets", "Assets", "Create or import engine resources alongside the Scene Graph.",
        [
            new("material", "Material", "Base materials and material instances.", "palette"),
            new("sound", "Sound", "Sound effects, looping audio and procedural MetaSound resources.", "volume"),
            new("vfx", "Visual Effect", "Niagara-powered particles, trails and bursts.", "sparkles", "Niagara"),
            new("mesh", "Mesh", "Import a mesh or create a modelled mesh resource.", "box"),
            new("animation", "Animation & Sequences", "Skeletal and object animation, graphs and timed sequences.", "play"),
            new("data", "Data", "Structured data tables for items, dialogue and tuning.", "table"),
            new("texture", "2D Texture", "Texture images for materials, sprites and UI.", "image"),
            new("other", "Other Asset Types", "Video, fonts, data assets and physical materials.", "apps")
        ])
    ];

    private static Dictionary<string, StudioLeaf> BuildStudioLeaves()
    {
        var leaves = new Dictionary<string, StudioLeaf>(StringComparer.Ordinal);
        void Add(StudioLeaf leaf) => leaves[leaf.Id] = leaf;
        Add(new("scene", "Scene", "Create a named 2D or 3D scene in the project.", "layers", "scene"));
        Add(new("material.base", "Base Material", "Reusable material with a shading model and editable scalar parameters.", "palette", "asset", AssetTileId: "material.base", Badge: "UE material"));
        Add(new("material.object", "Object of Material", "Material instance that overrides a parent base material.", "palette", "asset", AssetTileId: "material.object"));
        Add(new("sound.effect", "Sound Effect", "One-shot audio resource. Choose an audio file or create a starter tone.", "volume", "asset", AssetTileId: "sound.effect", SourceHint: "Optional: choose an audio file to import."));
        Add(new("sound.looping", "Looping Audio", "Seamless loopable audio. Choose a file or create a starter loop.", "wave", "asset", AssetTileId: "sound.looping", SourceHint: "Optional: choose an audio file to import."));
        Add(new("sound.pgc", "PGC Audio (MetaSound)", "Procedural MetaSound resource with exposed numeric and text parameters.", "wave", "asset", AssetTileId: "sound.pgc", Badge: "MetaSound"));
        Add(new("mesh.imported", "Imported Mesh", "Import an existing 3D mesh file into project assets.", "box", "asset", AssetTileId: "mesh.imported", NeedsSource: true, SourceHint: "Choose a mesh file (.obj, .fbx, .glb, .gltf, .usd)."));
        Add(new("mesh.modelled", "Modelled Mesh", "Create a modelled primitive mesh resource ready for editing and engine import.", "box", "asset", AssetTileId: "mesh.modelled"));
        Add(new("animation.skeletal", "Skeletal Animation", "Skeletal animation resource. Choose a file or create a structured animation resource.", "rotate-right", "asset", AssetTileId: "animation.skeletal", SourceHint: "Optional: choose an animation file to import."));
        Add(new("animation.object", "Object Animation", "Transform animation channels usable by any Scene Graph entity.", "move", "asset", AssetTileId: "animation.object"));
        Add(new("animation.graph", "Animation Graph", "Parameter-driven animation graph for state machines and blending.", "transition", "asset", AssetTileId: "animation.graph"));
        Add(new("animation.sequence", "Sequence", "Timed sequence resource with cues for cinematics and scripted moments.", "add-slide", "asset", AssetTileId: "animation.sequence"));
        Add(new("data.table", "Data", "Structured data table resource with typed columns and rows.", "table", "asset", AssetTileId: "data.table"));
        Add(new("texture.2d", "2D Texture", "Texture for materials, sprites and UI. Without a source file a 32×32 starter texture is created.", "image", "asset", AssetTileId: "texture.2d", SourceHint: "Optional: choose an image file to import."));
        Add(new("vfx.niagara", "Visual Effect", "Niagara-powered visual effect system for particles, trails and bursts.", "sparkles", "asset", AssetTileId: "vfx.niagara", Badge: "Niagara"));
        Add(new("other.video", "Video", "Import a video file as a project asset.", "play", "asset", AssetTileId: "other.video", NeedsSource: true, SourceHint: "Choose a video file (.mp4, .webm, .mov)."));
        Add(new("other.font", "Font", "Import a font file for game content. Interface fonts remain owned by CUI themes.", "font-increase", "asset", AssetTileId: "other.font", NeedsSource: true, SourceHint: "Choose a font file (.ttf, .otf)."));
        Add(new("other.data-asset", "Data Asset", "Typed data asset with an editable property payload.", "data", "asset", AssetTileId: "other.data-asset"));
        Add(new("other.physical-material", "Physical Material", "Friction and restitution settings for physics surfaces.", "cpu", "asset", AssetTileId: "other.physical-material"));
        Add(new("script.9sharp", "9#", "9# source resource on the shared language infrastructure.", "code", "script", Language: "9sharp", Badge: "Source resource"));
        Add(new("script.verse", "Verse", "Verse source resource for Unreal Engine 6 entity and gameplay code.", "code", "script", Language: "verse"));
        Add(new("script.cpp", "C++", "C++ source resource for modular UE6 extensions.", "code", "script", Language: "cpp"));
        Add(new("script.rust", "Rust", "Rust source resource on the shared language infrastructure.", "code", "script", Language: "rust"));
        Add(new("script.python", "Python", "Python editor automation source for UE6 and 9to1 tooling.", "code", "script", Language: "python"));
        Add(new("script.visual", "Visual", "Visual script resource using the shared Automations Graph foundations.", "sparkles", "script", Language: "visual"));
        Add(new("script.csharp", "C#", "C# source compiled and executed by the 9to1 C# host when attached.", "code", "script", Language: "csharp"));
        return leaves;
    }

    private readonly ContentControl _creationGalleryHost = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly ContentControl _componentDirectoryHost = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private bool _creationGalleryOpen;
    private string _creationView = "root";
    private string _creationCategory = "";
    private string _creationLeaf = "";
    private string _creationSearch = "";
    private string _templateSearch = "";
    private string _templateMode = "entity";
    private string? _selectedTemplateId = "main.blank";
    private string _creationName = "";
    private string _creationSourcePath = "";
    private string _creationDimension = "3d";
    private string? _creationAttachEntityId;
    private string _creationNotice = "";
    private bool _creationNoticeIsError;
    private string _studioResourcePath = "";
    private string _studioResourceText = "";
    private string _studioResourceNotice = "";
    private string _directoryTab = "components";
    private string _directoryCategory = "all";
    private string _directorySearch = "";
    private string? _directorySelectedId;
    private string _directoryNotice = "";
    private GamesCapabilityState? _studioCapabilities;

    private void MountAuthoringStudioControls()
    {
        Mount("creation-gallery-host", _creationGalleryHost);
        Mount("component-directory-host", _componentDirectoryHost);
        Mount("ue6-editor-host", _ue6EditorHost);
        foreach (var (key, action) in new[]
        {
            ("open-creation", "gallery"),
            ("open-components", "directory"),
            ("canonical-open-creation", "gallery"),
            ("canonical-open-components", "directory"),
            ("canonical-open-ue6", "ue6"),
            ("open-ue6", "ue6")
        })
        {
            var button = new Button();
            Mount(key, button);
            button.Click += (_, _) =>
            {
                if (action == "gallery") OpenCreationGallery();
                else if (action == "ue6") _ = OpenUe6EditorSessionAsync();
                else OpenComponentDirectory();
            };
        }
    }

    private void OpenCreationGallery()
    {
        if (_canonicalProject is null || _canonicalProjectRoot is null || _busy || _retiring || _disposed) return;
        _componentDirectoryOpen = false;
        _componentDirectoryHost.Content = null;
        _creationGalleryOpen = true;
        _creationView = "root";
        _creationCategory = "";
        _creationLeaf = "";
        _creationSearch = "";
        _templateSearch = "";
        _creationNotice = "";
        _creationNoticeIsError = false;
        _studioResourcePath = "";
        _studioResourceText = "";
        _studioCapabilities = TryLoadStudioCapabilities();
        BuildCreationGallery();
        Present();
        FocusStudioSearch();
    }

    private void CloseCreationGallery()
    {
        _creationGalleryOpen = false;
        _creationGalleryHost.Content = null;
        _creationNotice = "";
        Present();
    }

    private GamesCapabilityState? TryLoadStudioCapabilities()
    {
        if (_canonicalProjectRoot is null) return null;
        try { return _canonicalStore.GetCapabilitiesAsync(_canonicalProjectRoot, _lifetime.Token).GetAwaiter().GetResult(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException) { return null; }
    }

    private void FocusStudioSearch()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_creationGalleryOpen) return;
            var searchable = _creationGalleryHost.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => AutomationProperties.GetName(box) is "Search creation tiles" or "Search templates" or "Search components");
            Control? target = searchable;
            target ??= _creationGalleryHost.GetVisualDescendants().OfType<Border>().FirstOrDefault(card => card.Focusable);
            target?.Focus();
            if (searchable is not null) searchable.CaretIndex = searchable.Text?.Length ?? 0;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private static string StudioCleanTitle(string title)
    {
        var cut = title.IndexOf('(');
        var clean = cut > 0 ? title[..cut].Trim() : title;
        return string.IsNullOrWhiteSpace(clean) ? title : clean;
    }

    private static string StudioIdentifier(string value)
    {
        var text = new string(value.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray()).Trim('_');
        if (text.Length == 0) text = "NewComponent";
        if (!char.IsAsciiLetter(text[0]) && text[0] != '_') text = "C" + text;
        return text.Length > 60 ? text[..60] : text;
    }

    private StudioLeaf? LeafFor(string tileId)
    {
        if (StudioLeaves.TryGetValue(tileId, out var leaf)) return leaf;
        if (tileId.StartsWith("component:", StringComparison.Ordinal))
        {
            var definition = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true).Resolve(tileId["component:".Length..]);
            if (definition is not null)
                return new StudioLeaf(tileId, definition.DisplayName, definition.Summary, definition.IconKey, "component", Badge: definition.Category);
        }
        return null;
    }

    private void SetCreationNotice(string message, bool error = false)
    {
        _creationNotice = message;
        _creationNoticeIsError = error;
    }

    private void BuildCreationGallery()
    {
        if (!_creationGalleryOpen) { _creationGalleryHost.Content = null; return; }
        var root = StudioSurface(BuildCreationSurface(), new Thickness(0), 20, subtle: false);
        root.HorizontalAlignment = HorizontalAlignment.Stretch;
        root.VerticalAlignment = VerticalAlignment.Stretch;
        root.BorderThickness = new Thickness(1);
        root.BoxShadow = new BoxShadows(new BoxShadow { Blur = 42, OffsetY = 18, Color = Color.FromArgb(120, 0, 0, 0) });
        root.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            if (_creationView == "resource") { _creationView = "root"; BuildCreationGallery(); }
            else if (_creationView == "root") CloseCreationGallery();
            else NavigateCreationBack();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _creationGalleryHost.Content = root;
    }

    private Control BuildCreationSurface()
    {
        return _creationView switch
        {
            "templates" => BuildTemplateChooser(),
            "create" => BuildCreationForm(),
            "category" when _creationCategory == "components" => BuildComponentGallery(),
            "category" => BuildCategoryGallery(),
            "resource" => BuildResourceEditor(),
            _ => BuildRootGallery()
        };
    }

    private Grid BuildGalleryFrame(Control header, Control body, Control? footer = null)
    {
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions(footer is null ? "Auto,*" : "Auto,*,Auto")
        };
        grid.Children.Add(header);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        if (footer is not null)
        {
            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);
        }
        return grid;
    }

    private Border BuildGalleryHeader(string? eyebrow, string heading, string subtitle, bool showBack, bool showSearch, bool templates)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        var titleStack = new StackPanel { Spacing = 3 };
        if (showBack)
        {
            var back = StudioButton("Back", false, NavigateCreationBack, "arrow-left", compact: true);
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(0, 0, 0, 8);
            titleStack.Children.Add(back);
        }
        if (!string.IsNullOrWhiteSpace(eyebrow))
            titleStack.Children.Add(StudioText(eyebrow!, 12, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        titleStack.Children.Add(StudioText(heading, templates ? 27 : 22, FontWeight.Bold, "CuiTextBrush", true));
        titleStack.Children.Add(StudioText(subtitle, 13, FontWeight.Normal, "CuiTextSoftBrush", true, maxWidth: 760));
        grid.Children.Add(titleStack);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right };
        if (showSearch)
        {
            var search = StudioInput(templates ? "Search templates" : _creationCategory == "components" ? "Search components" : "Search creation tiles",
                templates ? _templateSearch : _creationSearch,
                value =>
                {
                    if (templates) _templateSearch = value; else _creationSearch = value;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!_creationGalleryOpen) return;
                        BuildCreationGallery();
                        FocusStudioSearch();
                    }, Avalonia.Threading.DispatcherPriority.Background);
                }, width: 280);
            right.Children.Add(search);
        }
        var close = StudioButton("Close", false, CloseCreationGallery, "close", compact: true);
        right.Children.Add(close);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var outer = new StackPanel { Spacing = 8 };
        outer.Children.Add(grid);
        if (!string.IsNullOrWhiteSpace(_creationNotice))
        {
            var notice = new Border
            {
                Child = StudioText(_creationNotice, 12.5, FontWeight.SemiBold, _creationNoticeIsError ? "CuiAccentPrimaryForegroundBrush" : "CuiTextBrush", true),
                Padding = new Thickness(12, 8),
                CornerRadius = new CornerRadius(10)
            };
            BindStudioBrush(notice, Border.BackgroundProperty, _creationNoticeIsError ? "CuiAccentNegativeBrush" : "CuiAccentSoftBrush");
            notice.Opacity = 0.92;
            var noticeText = (TextBlock)notice.Child!;
            BindStudioBrush(noticeText, TextBlock.ForegroundProperty, _creationNoticeIsError ? "CuiAccentPrimaryForegroundBrush" : "CuiTextBrush");
            outer.Children.Add(notice);
        }
        var frame = new Border { Child = outer, Padding = new Thickness(22, 18, 22, 10) };
        BindStudioBrush(frame, Border.BorderBrushProperty, "CuiLineBrush");
        frame.BorderThickness = new Thickness(0, 0, 0, 1);
        return frame;
    }

    private Control BuildRootGallery()
    {
        var content = new StackPanel { Spacing = 22, Margin = new Thickness(22, 16, 22, 22) };
        var search = _creationSearch.Trim();
        var any = false;
        foreach (var section in StudioCreationSections)
        {
            var tiles = section.Tiles.Where(tile => StudioTileMatches(tile, search)).ToArray();
            if (tiles.Length == 0) continue;
            any = true;
            var sectionStack = new StackPanel { Spacing = 10 };
            sectionStack.Children.Add(StudioCategoryHeading(section.Title));
            sectionStack.Children.Add(StudioText(section.Subtitle, 12.5, FontWeight.Normal, "CuiTextSoftBrush", true));
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var tile in tiles)
            {
                var card = StudioCard(tile.Title, tile.Description, tile.IconKey, false, () => ActivateStudioTile(tile), width: 266, badge: tile.Badge);
                card.Margin = new Thickness(0, 0, 12, 12);
                wrap.Children.Add(card);
            }
            sectionStack.Children.Add(wrap);
            content.Children.Add(sectionStack);
        }
        if (!any)
            content.Children.Add(StudioText("No creation tiles match \"" + search + "\". Clear the search to see Scene Graph and Assets.", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        AppendProjectResources(content);
        var header = BuildGalleryHeader("Content Browser", "Create", "Choose a Scene Graph resource or an engine asset. Import, marketplace and folder management remain separate Content Browser actions.",
            false, true, false);
        return BuildGalleryFrame(header, StudioScroll(content));
    }

    private static bool StudioTileMatches(StudioTile tile, string search)
    {
        if (search.Length == 0) return true;
        if (tile.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || tile.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (tile.Badge?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)) return true;
        if (StudioCategories.TryGetValue(tile.Id, out var children))
            return children.Any(child => StudioLeaves.TryGetValue(child, out var leaf)
                && (leaf.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || leaf.Description.Contains(search, StringComparison.OrdinalIgnoreCase)));
        return false;
    }

    private void ActivateStudioTile(StudioTile tile)
    {
        _creationNotice = "";
        _creationNoticeIsError = false;
        switch (tile.Id)
        {
            case "entity": OpenTemplateChooser(false); break;
            case "entity-prefab": OpenTemplateChooser(true); break;
            case "component": NavigateCreationCategory("components"); break;
            case "scene": SetupCreationLeaf("scene"); break;
            case "vfx": SetupCreationLeaf("vfx.niagara"); break;
            case "data": SetupCreationLeaf("data.table"); break;
            case "texture": SetupCreationLeaf("texture.2d"); break;
            default:
                if (StudioCategories.ContainsKey(tile.Id)) NavigateCreationCategory(tile.Id);
                else SetupCreationLeaf(tile.Id);
                break;
        }
    }

    private void NavigateCreationCategory(string category)
    {
        _creationView = "category";
        _creationCategory = category;
        _creationSearch = "";
        _creationNotice = "";
        _creationNoticeIsError = false;
        BuildCreationGallery();
        FocusStudioSearch();
    }

    private void NavigateCreationBack()
    {
        _creationNotice = "";
        _creationNoticeIsError = false;
        _creationSearch = "";
        switch (_creationView)
        {
            case "resource": _creationView = "root"; break;
            case "templates": _creationView = "root"; break;
            case "category": _creationView = "root"; break;
            case "create": _creationView = _creationCategory.Length > 0 ? "category" : "root"; break;
            default: _creationView = "root"; break;
        }
        BuildCreationGallery();
        FocusStudioSearch();
    }

    private Control BuildCategoryGallery()
    {
        var singleton = StudioLeaves["scene"];
        _ = singleton;
        var heading = _creationCategory switch
        {
            "script" => ("Script", "Create a real source or visual scripting resource in this project. Runtime capabilities differ by language and are stated on each resource."),
            "material" => ("Material", "Create a base material or an instance that overrides a parent material."),
            "sound" => ("Sound", "Create one-shot audio, looping audio or a MetaSound-backed procedural resource."),
            "mesh" => ("Mesh", "Import a mesh from disk or create a modelled mesh resource."),
            "animation" => ("Animation & Sequences", "Create skeletal animation, object animation, animation graphs and timed sequences."),
            "other" => ("Other Asset Types", "Additional supported engine asset types remain available outside the primary categories."),
            _ => (_creationCategory, "Choose a resource to create.")
        };
        var content = new StackPanel { Spacing = 14, Margin = new Thickness(22, 16, 22, 22) };
        var search = _creationSearch.Trim();
        var leaves = StudioCategories.GetValueOrDefault(_creationCategory, [])
            .Select(id => StudioLeaves[id])
            .Where(leaf => search.Length == 0 || leaf.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || leaf.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var leaf in leaves)
        {
            var card = StudioCard(leaf.Title, leaf.Description, leaf.IconKey, false, () => SetupCreationLeaf(leaf.Id), width: 266, badge: leaf.Badge);
            card.Margin = new Thickness(0, 0, 12, 12);
            wrap.Children.Add(card);
        }
        if (leaves.Length == 0)
            content.Children.Add(StudioText("No tiles in this category match \"" + search + "\".", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        else content.Children.Add(wrap);
        content.Children.Add(StudioText("Every tile creates a real project resource. Import, marketplace and folder management are separate Content Browser actions.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        var header = BuildGalleryHeader("Create", heading.Item1, heading.Item2, true, true, false);
        return BuildGalleryFrame(header, StudioScroll(content));
    }

    private Control BuildComponentGallery()
    {
        var registry = GamesUe6NativeCapabilities.CreateRegistry();
        var capabilities = _studioCapabilities ?? (_studioCapabilities = TryLoadStudioCapabilities());
        var enabled = capabilities?.EnabledComponents.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var search = _creationSearch.Trim();
        var definitions = registry.List(includeHidden: false)
            .Where(definition => search.Length == 0 || definition.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || definition.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)
                || definition.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
                || definition.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var content = new StackPanel { Spacing = 14, Margin = new Thickness(22, 16, 22, 22) };
        var enabledCount = definitions.Count(definition => enabled.Contains(definition.Id));
        content.Children.Add(StudioText("Showing " + definitions.Length + " components · " + enabledCount + " enabled for this project. Attaching a component is a separate operation from enabling it.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var definition in definitions.OrderBy(definition => SceneGraphComponentCategories.Find(definition.Category)?.Order ?? 999).ThenBy(definition => definition.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var category = SceneGraphComponentCategories.Find(definition.Category)?.DisplayName ?? definition.Category;
            var badge = enabled.Contains(definition.Id) ? "Enabled · " + category : "Available · " + category;
            var card = StudioCard(definition.DisplayName, definition.Summary, definition.IconKey, false, () =>
            {
                _creationCategory = "components";
                SetupCreationLeaf("component:" + definition.Id);
            }, width: 266, badge: badge);
            card.Margin = new Thickness(0, 0, 12, 12);
            wrap.Children.Add(card);
        }
        if (definitions.Length == 0)
            content.Children.Add(StudioText("No components match \"" + search + "\".", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        else content.Children.Add(wrap);
        var header = BuildGalleryHeader("Create", "Component", "Choose a reusable, versioned capability from the shared Scene Graph registry. Presented APIs, dependencies and bindings come from the same metadata as the Component and Feature Directory.", true, true, false);
        return BuildGalleryFrame(header, StudioScroll(content));
    }

    private void OpenTemplateChooser(bool prefab)
    {
        _creationView = "templates";
        _templateMode = prefab ? "prefab" : "entity";
        _templateSearch = "";
        _selectedTemplateId = "main.blank";
        var blank = SceneGraphBuiltInTemplates.Find("main.blank");
        _creationName = blank?.DefaultEntityName ?? "Entity";
        SetCreationNotice("");
        BuildCreationGallery();
        FocusStudioSearch();
    }

    private void SelectTemplate(SceneGraphTemplateDefinition template)
    {
        var previousDefault = SceneGraphBuiltInTemplates.Find(_selectedTemplateId ?? "")?.DefaultEntityName;
        _selectedTemplateId = template.Id;
        if (string.IsNullOrWhiteSpace(_creationName) || string.Equals(_creationName, previousDefault, StringComparison.Ordinal))
            _creationName = template.DefaultEntityName ?? template.Name;
        _creationNotice = "";
        _creationNoticeIsError = false;
        BuildCreationGallery();
        FocusSelectedTemplate();
    }

    private void FocusSelectedTemplate()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_creationGalleryOpen) return;
            var selected = _creationGalleryHost.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => AutomationProperties.GetName(border)?.StartsWith("Template " + CurrentTemplate()?.Name + ":", StringComparison.Ordinal) == true);
            selected?.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private SceneGraphTemplateDefinition? CurrentTemplate() =>
        SceneGraphBuiltInTemplates.Find(_selectedTemplateId ?? "main.blank");

    private Control BuildTemplateChooser()
    {
        var prefab = _templateMode == "prefab";
        var templates = SceneGraphBuiltInTemplates.Visible()
            .Where(template => !template.Hidden && !string.Equals(template.Id, "systems.fort-character", StringComparison.Ordinal))
            .ToArray();
        var search = _templateSearch.Trim();
        var matching = templates.Where(template => search.Length == 0
            || template.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || template.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
            || template.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
            || template.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase))
            || template.Components.Any(component =>
            {
                var definition = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true).Resolve(component.DefinitionId);
                return definition is not null && (definition.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || definition.Summary.Contains(search, StringComparison.OrdinalIgnoreCase));
            })).ToArray();
        var selected = matching.FirstOrDefault(template => string.Equals(template.Id, _selectedTemplateId, StringComparison.Ordinal))
            ?? templates.FirstOrDefault(template => string.Equals(template.Id, _selectedTemplateId, StringComparison.Ordinal));
        if (selected is not null && !string.Equals(selected.Id, _selectedTemplateId, StringComparison.Ordinal))
            _selectedTemplateId = selected.Id;

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,1*"),
            Margin = new Thickness(22, 14, 22, 12)
        };
        var left = new StackPanel { Spacing = 14 };
        var any = false;
        foreach (var category in SceneGraphBuiltInTemplates.CategoryOrder)
        {
            var inCategory = matching.Where(template => string.Equals(template.Category, category, StringComparison.Ordinal)).ToArray();
            if (inCategory.Length == 0) continue;
            any = true;
            var section = new StackPanel { Spacing = 8 };
            section.Children.Add(StudioText(category, 16, FontWeight.Bold, "CuiTextBrush"));
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var template in inCategory)
            {
                var tile = StudioTemplateTile(template, string.Equals(template.Id, _selectedTemplateId, StringComparison.Ordinal),
                    () => SelectTemplate(template), () => { _selectedTemplateId = template.Id; _creationName = template.DefaultEntityName ?? template.Name; _ = CreateFromTemplateAsync(); },
                    width: 208);
                tile.Margin = new Thickness(0, 0, 10, 10);
                wrap.Children.Add(tile);
            }
            section.Children.Add(wrap);
            left.Children.Add(section);
        }
        if (!any)
            left.Children.Add(StudioText("No templates match \"" + search + "\". Clear the search to see Main, Systems, Inventory and Utilities.", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        var leftScroll = StudioScroll(left);
        Grid.SetColumn(leftScroll, 0);
        body.Children.Add(leftScroll);
        var preview = BuildTemplatePreview(selected, prefab);
        Grid.SetColumn(preview, 1);
        body.Children.Add(preview);

        var header = BuildGalleryHeader("Content Browser", prefab ? "Create Entity Prefab" : "Create Entity",
            prefab ? "Choose a template for a reusable prefab asset. The prefab expands to ordinary editable entities, components and event bindings."
                    : "Choose a template for an independently editable entity. Every template is ordinary Scene Graph composition you can inspect, rebuild and extend.",
            true, true, true);

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(22, 6, 22, 18) };
        var nameArea = new StackPanel { Spacing = 5, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        nameArea.Children.Add(StudioText(prefab ? "Prefab name" : "Entity name", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        var nameInput = StudioInput("Name", _creationName, value => _creationName = value, width: 260);
        nameInput.Margin = new Thickness(8, 0, 0, 0);
        nameArea.Children.Add(nameInput);
        footer.Children.Add(nameArea);
        var destination = new StackPanel { Spacing = 2, Margin = new Thickness(18, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
        destination.Children.Add(StudioText("Destination", 12, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        destination.Children.Add(StudioText(prefab ? "Project resources · assets/prefabs/<name>.prefab"
            : "Scene · " + (_canonicalPreviewSceneName?.Length > 0 ? _canonicalPreviewSceneName : "main") + " · scenes/", 12, FontWeight.Normal, "CuiTextBrush", false));
        Grid.SetColumn(destination, 1);
        footer.Children.Add(destination);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(StudioButton("Cancel", false, CloseCreationGallery));
        actions.Children.Add(StudioButton(prefab ? "Create Prefab" : "Create", true, () => _ = CreateFromTemplateAsync(),
            enabled: selected is not null && !_busy));
        Grid.SetColumn(actions, 2);
        footer.Children.Add(actions);
        return BuildGalleryFrame(header, body, footer);
    }

    private Control BuildTemplatePreview(SceneGraphTemplateDefinition? template, bool prefab)
    {
        if (template is null)
            return StudioSurface(StudioText("Select a template to preview its components.", 13, FontWeight.Normal, "CuiTextSoftBrush"), new Thickness(18), 16);
        var registry = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true);
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(new GamesTemplateIllustration
        {
            IllustrationKey = template.IllustrationKey ?? "template-blank",
            Height = 228,
            HorizontalAlignment = HorizontalAlignment.Stretch
        });
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(StudioText(template.Name, 23, FontWeight.Bold, "CuiTextBrush", true));
        var chip = new Border
        {
            Child = StudioText((prefab ? "Entity Prefab" : "Entity") + " · " + template.Category, 12, FontWeight.SemiBold, "CuiAccentPrimaryForegroundBrush", false),
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        BindStudioBrush(chip, Border.BackgroundProperty, "CuiAccentPrimaryBrush");
        Grid.SetColumn(chip, 1);
        titleRow.Children.Add(chip);
        stack.Children.Add(titleRow);
        stack.Children.Add(StudioText(template.Description, 13, FontWeight.Normal, "CuiTextSoftBrush", true));
        stack.Children.Add(StudioText("Constituent Scene Graph components", 14, FontWeight.SemiBold, "CuiTextBrush"));
        if (template.Components.Length == 0)
            stack.Children.Add(StudioText("No components are exposed yet for this template.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        foreach (var component in template.Components)
        {
            var definition = registry.Resolve(component.DefinitionId);
            var row = new Border
            {
                Child = BuildPreviewComponentRow(component, definition),
                Padding = new Thickness(10, 8),
                CornerRadius = new CornerRadius(10)
            };
            BindStudioBrush(row, Border.BackgroundProperty, "CuiInputSurfaceBrush");
            BindStudioBrush(row, Border.BorderBrushProperty, "CuiLineBrush");
            row.BorderThickness = new Thickness(1);
            stack.Children.Add(row);
        }
        if (template.Bindings.Length > 0)
        {
            stack.Children.Add(StudioText("Typed event bindings · " + template.Bindings.Length, 14, FontWeight.SemiBold, "CuiTextBrush"));
            foreach (var binding in template.Bindings)
            {
                var args = binding.Arguments.Length == 0 ? "" : "(" + string.Join(", ", binding.Arguments.Select(argument => argument.ParameterName + " = " + argument.Source)) + ")";
                stack.Children.Add(StudioText(binding.SourceComponentName + "." + binding.SourceEvent + " → " +
                    binding.TargetComponentName + "." + binding.TargetMethod + args, 12, FontWeight.Normal, "CuiTextSoftBrush", true));
            }
        }
        stack.Children.Add(StudioText("Assemble manually", 14, FontWeight.SemiBold, "CuiTextBrush"));
        stack.Children.Add(StudioText("Every template is a convenience made from ordinary components and bindings. Start from Blank and add these components in the Inspector to reproduce it, then remove, replace or extend any part.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        if (template.RequiredFeatures.Length > 0)
        {
            var names = template.RequiredFeatures.Select(id => registry.FindFeature(id)?.DisplayName ?? id).ToArray();
            stack.Children.Add(StudioText("Enables capabilities: " + string.Join(", ", names), 12, FontWeight.Medium, "CuiTextSoftBrush"));
        }
        return StudioSurface(StudioScroll(stack), new Thickness(14), 16);
    }

    private Control BuildPreviewComponentRow(SceneGraphTemplateComponentSpec component, SceneGraphComponentDefinition? definition)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var badge = StudioIconBadge(definition?.IconKey ?? "puzzle", 32);
        grid.Children.Add(badge);
        var text = new StackPanel { Spacing = 2, Margin = new Thickness(10, 0, 0, 0) };
        var title = definition?.DisplayName ?? component.DefinitionId;
        text.Children.Add(StudioText(component.Name + " · " + title, 13, FontWeight.SemiBold, "CuiTextBrush", true));
        if (definition is null)
            text.Children.Add(StudioText("Definition " + component.DefinitionId + " is not registered; enable its capability.", 12, FontWeight.Medium, "CuiAccentNegativeBrush", true));
        else
        {
            text.Children.Add(StudioText(definition.Summary, 12, FontWeight.Normal, "CuiTextSoftBrush", true));
            text.Children.Add(StudioText(definition.Properties.Length + " properties · " + definition.Methods.Length + " methods · " +
                definition.Events.Length + " events · v" + definition.Version, 12, FontWeight.Medium, "CuiTextSoftBrush", true));
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private void SetupCreationLeaf(string tileId)
    {
        var leaf = LeafFor(tileId);
        if (leaf is null) { SetCreationNotice("That creation tile is not available.", true); BuildCreationGallery(); return; }
        _creationLeaf = tileId;
        _creationView = "create";
        _creationNotice = "";
        _creationNoticeIsError = false;
        _creationSourcePath = "";
        switch (leaf.Kind)
        {
            case "scene": _creationName = "New Scene"; _creationDimension = _canonicalPreviewScene?.Dimension ?? "3d"; break;
            case "script": _creationName = "NewScript"; break;
            case "asset": _creationName = "New " + StudioCleanTitle(leaf.Title); break;
            case "component":
            {
                var definition = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true).Resolve(tileId["component:".Length..]);
                _creationName = StudioIdentifier(definition?.DisplayName ?? "NewComponent");
                _creationAttachEntityId = _canonicalSelectedEntity?.EntityId ?? _canonicalEntities.FirstOrDefault()?.EntityId;
                break;
            }
            default: _creationName = "New"; break;
        }
        BuildCreationGallery();
        FocusCreationName();
    }

    private void FocusCreationName()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_creationGalleryOpen) return;
            var name = _creationGalleryHost.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => AutomationProperties.GetName(box) == "Name");
            name?.Focus();
            if (name is not null) name.CaretIndex = name.Text?.Length ?? 0;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private Control BuildCreationForm()
    {
        var leaf = LeafFor(_creationLeaf);
        if (leaf is null) return BuildRootGallery();
        var stack = new StackPanel { Spacing = 14, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 18, 22, 22) };
        stack.Children.Add(StudioText(leaf.Badge is null ? leaf.Title : leaf.Title + " · " + leaf.Badge, 18, FontWeight.Bold, "CuiTextBrush"));
        stack.Children.Add(StudioText(leaf.Description, 13, FontWeight.Normal, "CuiTextSoftBrush"));
        stack.Children.Add(StudioText("Name", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        stack.Children.Add(StudioInput("Name", _creationName, value => _creationName = value, width: 420));
        if (leaf.Kind == "scene")
        {
            stack.Children.Add(StudioText("Dimension", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
            var dimension = new ComboBox
            {
                ItemsSource = new[] { "3d", "2d" },
                SelectedItem = _creationDimension,
                MinWidth = 180,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            dimension.SelectionChanged += (_, _) => { if (dimension.SelectedItem is string value) _creationDimension = value; };
            stack.Children.Add(dimension);
            stack.Children.Add(StudioText("Stored as scenes/<name>.scene and listed in project.9to1game. The main scene stays unchanged.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        }
        else if (leaf.Kind == "component")
        {
            var definition = GamesUe6NativeCapabilities.CreateRegistry(includeHidden: true).Resolve(_creationLeaf["component:".Length..]);
            stack.Children.Add(StudioText("Entity", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
            var entities = _canonicalEntities ?? [];
            var entityChoices = entities.Select(entity => new StudioEntityOption(entity.EntityId, entity.Name)).ToArray();
            var entitySelect = new ComboBox
            {
                ItemsSource = entityChoices,
                SelectedItem = entityChoices.FirstOrDefault(option => option.Id == _creationAttachEntityId) ?? entityChoices.FirstOrDefault(),
                MinWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            entitySelect.SelectionChanged += (_, _) => { if (entitySelect.SelectedItem is StudioEntityOption option) _creationAttachEntityId = option.Id; };
            stack.Children.Add(entitySelect);
            if (definition is not null)
            {
                var detail = StudioSurface(BuildComponentFactSheet(definition, _studioCapabilities), new Thickness(14), 12);
                stack.Children.Add(detail);
                stack.Children.Add(StudioText("Creates a project component reference to definition " + definition.Id + "@" + definition.Version +
                    " with its default properties. No source is copied into the project; edit properties and event bindings in the Inspector.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            }
        }
        else if (leaf.Kind == "script")
        {
            var status = ScriptRuntimeStatus(leaf.Language ?? "");
            stack.Children.Add(StudioText("Runtime capability", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
            stack.Children.Add(StudioText(status, 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            stack.Children.Add(StudioText("Saved under scripts/ and immediately available in Content Browser source resources.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        }
        else if (leaf.Kind == "asset")
        {
            if (leaf.SourceHint is not null)
            {
                stack.Children.Add(StudioText("Source file", 12.5, FontWeight.SemiBold, "CuiTextSoftBrush", false));
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                row.Children.Add(StudioInput("Path to source file", _creationSourcePath, value => _creationSourcePath = value));
                var browse = StudioButton("Choose file…", false, () => _ = ChooseStudioSourceAsync(), "folder-open", compact: true);
                Grid.SetColumn(browse, 1);
                row.Children.Add(browse);
                stack.Children.Add(row);
                stack.Children.Add(StudioText(leaf.SourceHint, 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            stack.Children.Add(StudioText("Stored under assets/ as a project resource and listed in project.9to1game.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        }
        if (!string.IsNullOrWhiteSpace(_creationNotice)) { /* notice is rendered in the shared header */ }
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        footer.Children.Add(StudioButton("Cancel", false, NavigateCreationBack));
        footer.Children.Add(StudioButton("Create", true, () => _ = CreateFromCurrentLeafAsync(), enabled: !_busy));
        stack.Children.Add(footer);
        var header = BuildGalleryHeader("Content Browser", "Create " + leaf.Title, "Name the resource and choose any source or placement options, then Create.", true, false, false);
        return BuildGalleryFrame(header, StudioScroll(stack));
    }

    private sealed record StudioEntityOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private Control BuildComponentFactSheet(SceneGraphComponentDefinition definition, GamesCapabilityState? capabilities)
    {
        var enabled = capabilities?.EnabledComponents.Contains(definition.Id, StringComparer.OrdinalIgnoreCase) == true;
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(StudioText((enabled ? "Enabled" : "Available") + " · " + (SceneGraphComponentCategories.Find(definition.Category)?.DisplayName ?? definition.Category) +
            " · version " + definition.Version, 12.5, FontWeight.SemiBold, "CuiTextBrush"));
        stack.Children.Add(StudioText(definition.ProvidersText(), 12, FontWeight.Normal, "CuiTextSoftBrush"));
        stack.Children.Add(StudioText(definition.Properties.Length + " properties · " + definition.Methods.Length + " methods · " +
            definition.Events.Length + " events · " + definition.Dependencies.Length + " dependencies", 12, FontWeight.Normal, "CuiTextSoftBrush"));
        return stack;
    }

    private static string ScriptRuntimeStatus(string language) => language switch
    {
        "csharp" => "C# source compiled and executed by the 9to1 C# host when attached to an entity.",
        "9sharp" => "9# source resource on the shared language infrastructure; no UE6 runtime binding is claimed yet.",
        "verse" => "Verse source resource; UE6 Verse compilation and entity integration are engine-backed when the project enables Verse.",
        "cpp" => "C++ source resource for a modular UE6 extension; build integration is required before execution.",
        "rust" => "Rust source resource on the shared language infrastructure; runtime host integration is required before execution.",
        "python" => "Python editor automation source; runs in the UE6 Python editor environment.",
        "visual" => "Shared Automations Graph visual script resource; opens in the shared graph editor.",
        _ => "Source resource."
    };

    private async Task ChooseStudioSourceAsync()
    {
        if (_busy || _disposed || _canonicalProjectRoot is null) return;
        try
        {
            var picker = Picker();
            if (!picker.CanOpen)
            {
                SetCreationNotice("The native file picker is unavailable. Type the source file path, then Create.", true);
                BuildCreationGallery();
                return;
            }
            var picked = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a source file for " + (_canonicalProject?.Name ?? "the project"),
                AllowMultiple = false
            });
            try
            {
                if (picked.Count != 1) return;
                var path = picked[0].TryGetLocalPath() ?? "";
                if (string.IsNullOrWhiteSpace(path)) { SetCreationNotice("Choose a local file.", true); BuildCreationGallery(); return; }
                _creationSourcePath = path;
                SetCreationNotice("");
                BuildCreationGallery();
            }
            finally { foreach (var file in picked) file.Dispose(); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or OperationCanceledException)
        {
            SetCreationNotice(error.Message, true);
            BuildCreationGallery();
        }
    }

    private async Task CreateFromTemplateAsync()
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null) return;
        var template = CurrentTemplate();
        if (template is null) { SetCreationNotice("Choose a template.", true); BuildCreationGallery(); return; }
        var name = _creationName.Trim();
        if (name.Length == 0) { SetCreationNotice(template.CreatesPrefab || _templateMode == "prefab" ? "Enter a prefab name." : "Enter an entity name.", true); BuildCreationGallery(); return; }
        var root = _canonicalProjectRoot;
        var scenePath = (_canonicalSceneChoices.FirstOrDefault(choice => choice.Id == _canonicalSelectedSceneId)
            ?? _canonicalSceneChoices.FirstOrDefault())?.Path ?? "scenes/main.scene";
        var prefab = _templateMode == "prefab";
        await RunGalleryOperationAsync(async token =>
        {
            if (prefab)
            {
                var result = await _canonicalStore.CreateEntityPrefabAsync(root, template.Id, name, token);
                var enabled = result.EnabledCapabilities.Length > 0 ? " Enabled capabilities: " + string.Join(", ", result.EnabledCapabilities) + "." : "";
                return "Created Entity Prefab " + name + " from " + template.Name + " at " + result.Asset.Path + "." + enabled;
            }
            var entity = await _canonicalStore.ApplyEntityTemplateAsync(root, scenePath, template.Id, name, null, token);
            var bindings = entity.Entity.Components.Sum(component => component.EventBindings?.Length ?? 0);
            var caps = entity.EnabledCapabilities.Length > 0 ? " Enabled capabilities: " + string.Join(", ", entity.EnabledCapabilities) + "." : "";
            var resources = entity.CreatedResources.Length > 0 ? " Created resources: " + string.Join(", ", entity.CreatedResources) + "." : "";
            return "Created Entity " + entity.Entity.Name + " in " + scenePath + " from " + template.Name + " with " +
                entity.Entity.Components.Length + " components and " + bindings + " typed event bindings." + caps + resources;
        });
        _ = root;
    }

    private async Task CreateFromCurrentLeafAsync()
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null) return;
        var leaf = LeafFor(_creationLeaf);
        if (leaf is null) { SetCreationNotice("Choose a creation tile.", true); BuildCreationGallery(); return; }
        var name = _creationName.Trim();
        if (name.Length == 0) { SetCreationNotice("Enter a name.", true); BuildCreationGallery(); return; }
        var root = _canonicalProjectRoot;
        var source = _creationSourcePath.Trim();
        if (leaf.Kind == "component" && _creationAttachEntityId is null)
        {
            SetCreationNotice("Add an entity to the scene before attaching a component.", true);
            BuildCreationGallery();
            return;
        }
        if (leaf.Kind == "component")
        {
            var definitionId = _creationLeaf["component:".Length..];
            var entityId = _creationAttachEntityId!;
            var entityName = _canonicalEntities.FirstOrDefault(item => item.EntityId == entityId)?.Name ?? "entity";
            var scenePath = _canonicalSceneChoices.FirstOrDefault(choice => choice.Id == _canonicalSelectedSceneId)?.Path
                ?? _canonicalSceneChoices.FirstOrDefault()?.Path ?? "scenes/main.scene";
            await RunGalleryOperationAsync(async token =>
            {
                var component = await _canonicalStore.AttachBuiltInComponentAsync(root, scenePath, entityId, definitionId, name, null, token);
                return "Attached shared component " + component.Name + " (" + component.Definition + "@" + component.DefinitionVersion +
                    ") to " + entityName + " in " + scenePath + ". Default properties: " + (component.Properties?.Count ?? 0) + ".";
            });
            return;
        }
        if (leaf.Kind == "scene")
        {
            var dimension = _creationDimension;
            await RunGalleryOperationAsync(async token =>
            {
                var scene = await _canonicalStore.AddSceneAsync(root, name, dimension, token);
                _canonicalSelectedSceneId = scene.Id;
                return "Created " + scene.Dimension + " scene " + scene.Name + " at " + scene.Path +
                    ". The new scene is selected in the canonical panel; the other scenes are unchanged.";
            });
            return;
        }
        if (leaf.Kind == "script")
        {
            var language = leaf.Language!;
            await RunGalleryOperationAsync(async token =>
            {
                var script = await _canonicalStore.CreateScriptAsync(root, name, language, "scripts", token);
                return "Created " + script.Language + " script " + script.Name + " at " + script.Path + ". " + script.RuntimeStatus;
            });
            return;
        }
        if (leaf.Kind == "asset")
        {
            var tileId = leaf.AssetTileId ?? leaf.Id;
            if (leaf.NeedsSource && source.Length == 0)
            {
                SetCreationNotice(leaf.SourceHint ?? "Choose a source file first.", true);
                BuildCreationGallery();
                return;
            }
            await RunGalleryOperationAsync(async token =>
            {
                var asset = await _canonicalStore.CreateAssetResourceAsync(root, tileId, name, source.Length == 0 ? null : source, token);
                var nativeNote = await TryCreateUe6NativeAssetAsync(asset, tileId, name, token);
                return "Created " + asset.Kind + " asset " + asset.Name + " at " + asset.Path + ". " + nativeNote;
            });
            return;
        }
        SetCreationNotice("This tile cannot create a resource yet.", true);
        BuildCreationGallery();
    }

    private async Task RunGalleryOperationAsync(Func<CancellationToken, Task<string>> operation)
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null) return;
        var root = _canonicalProjectRoot;
        var token = _lifetime.Token;
        _busy = true;
        _creationNotice = "Working…";
        _creationNoticeIsError = false;
        BuildCreationGallery();
        Present();
        try
        {
            await _authorize(token);
            var message = await operation(token);
            await RefreshCanonicalAsync(root, token);
            _canonicalNotice = message;
            _creationNotice = "";
            _creationGalleryOpen = false;
            _creationGalleryHost.Content = null;
            Label("status", message);
            _creationNoticeIsError = false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or GamesHudWiringException
            or UnauthorizedAccessException or NotSupportedException)
        {
            _creationNotice = "Could not create: " + error.Message;
            _creationNoticeIsError = true;
            Label("status", _creationNotice);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { _creationGalleryOpen = false; }
        finally
        {
            _busy = false;
            if (_creationGalleryOpen) BuildCreationGallery();
            else _creationGalleryHost.Content = null;
            Present();
        }
    }

    private void AppendProjectResources(StackPanel content)
    {
        if (_canonicalProjectRoot is null) return;
        var root = _canonicalProjectRoot;
        var resources = new List<string>();
        foreach (var (folder, extensions) in new[]
        {
            ("scripts", new[] { ".cs", ".9s", ".verse", ".cpp", ".rs", ".py", ".json" }),
            ("ui", new[] { ".cui" }),
            ("assets", new[] { ".json", ".obj", ".prefab" })
        })
        {
            var folderPath = Path.Combine(root, folder);
            if (!Directory.Exists(folderPath)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories)
                    .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith(".", StringComparison.Ordinal))
                        && extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(120))
                    resources.Add(Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (resources.Count == 0) return;
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(StudioCategoryHeading("Project source resources"));
        section.Children.Add(StudioText("Scripts, CUI and text-based assets stored directly in this project. Open one to inspect or edit its source in the shared code editor.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var resource in resources)
        {
            var icon = resource.EndsWith(".cui", StringComparison.OrdinalIgnoreCase) ? "ui"
                : resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "data" : "code";
            var card = StudioCard(Path.GetFileName(resource), resource, icon, false, () => _ = OpenStudioResourceAsync(resource), width: 266, badge: resource.Split('/')[0]);
            card.Margin = new Thickness(0, 0, 12, 12);
            wrap.Children.Add(card);
        }
        section.Children.Add(wrap);
        content.Children.Add(section);
    }

    private async Task OpenStudioResourceAsync(string relativePath)
    {
        if (_busy || _disposed || _canonicalProjectRoot is null) return;
        var root = _canonicalProjectRoot;
        try
        {
            var text = await _canonicalStore.ReadResourceAsync(root, relativePath, _lifetime.Token);
            _studioResourcePath = relativePath;
            _studioResourceText = text;
            _studioResourceNotice = "";
            _creationView = "resource";
            BuildCreationGallery();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or UnauthorizedAccessException)
        {
            SetCreationNotice(error.Message, true);
            BuildCreationGallery();
        }
    }

    private Control BuildResourceEditor()
    {
        var editable = _studioResourcePath.StartsWith("scripts/", StringComparison.Ordinal) || _studioResourcePath.StartsWith("ui/", StringComparison.Ordinal);
        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(22, 16, 22, 22) };
        stack.Children.Add(StudioText(_studioResourcePath, 13, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        var editor = new GamesCodeEditor();
        editor.SetLanguage(_studioResourcePath);
        editor.Text = _studioResourceText;
        editor.IsReadOnly = !editable;
        editor.MinHeight = 360;
        editor.Height = 420;
        editor.TextChanged += (_, _) => { if (editor.Text is { } text) _studioResourceText = text; };
        stack.Children.Add(editor);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(StudioButton("Back", false, NavigateCreationBack, "arrow-left"));
        if (editable) actions.Children.Add(StudioButton("Save source", true, () => _ = SaveStudioResourceAsync(), enabled: !_busy));
        stack.Children.Add(actions);
        stack.Children.Add(StudioText(editable ? "Saving writes atomically to the project source resource." : "This asset resource is read-only in the source editor.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
        if (!string.IsNullOrWhiteSpace(_studioResourceNotice))
            stack.Children.Add(StudioText(_studioResourceNotice, 12.5, FontWeight.SemiBold, "CuiTextBrush"));
        var header = BuildGalleryHeader("Project resources", "Source resource", "Inspect and edit project source without leaving the Content Browser.", true, false, false);
        return BuildGalleryFrame(header, StudioScroll(stack));
    }

    private async Task SaveStudioResourceAsync()
    {
        if (_busy || _disposed || _canonicalProjectRoot is null || _studioResourcePath.Length == 0) return;
        var root = _canonicalProjectRoot;
        var path = _studioResourcePath;
        var text = _studioResourceText;
        _busy = true;
        try
        {
            await _authorize(_lifetime.Token);
            await _canonicalStore.WriteResourceAsync(root, path, text, _lifetime.Token);
            await RefreshCanonicalAsync(root, _lifetime.Token);
            _studioResourceNotice = "Saved " + path + ".";
            _canonicalNotice = "Saved source resource " + path + ".";
            Label("status", _canonicalNotice);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or UnauthorizedAccessException or OperationCanceledException)
        {
            _studioResourceNotice = "Could not save " + path + ": " + error.Message;
        }
        finally
        {
            _busy = false;
            if (_creationGalleryOpen) BuildCreationGallery();
            Present();
        }
    }
}

internal static class SceneGraphDefinitionStudioText
{
    public static string ProvidersText(this SceneGraphComponentDefinition definition) =>
        definition.SourceKind switch
        {
            SceneGraphSourceKind.BuiltIn => "Built-in 9to1 capability · " + definition.ProviderId,
            SceneGraphSourceKind.Native => "Native Epic capability · " + definition.ProviderId,
            SceneGraphSourceKind.ThirdParty => "Third-party capability · " + definition.ProviderId,
            _ => "User-authored capability · " + definition.ProviderId
        };
}
