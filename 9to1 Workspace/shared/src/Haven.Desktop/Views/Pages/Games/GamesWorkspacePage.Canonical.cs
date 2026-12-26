using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Haven.SceneGraph;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Projects view support for the engine-independent canonical UE6 project
/// format and GFA staging. Projects are discovered/listed across relaunch and can
/// be reopened; entities and C# source are edited through the canonical store.
/// This is not a UE6 editor, viewport, renderer or Play session.</summary>
internal sealed partial class GamesWorkspacePage
{
    private sealed record CanonicalPropertyChoice(
        string ScenePath,
        string EntityId,
        string EntityName,
        string ComponentId,
        string ComponentName,
        string Key,
        JsonElement Value)
    {
        public override string ToString() => EntityName + " · " + ComponentName + "." + Key + " = " + CanonicalScalarText(Value);
    }

    private sealed record CanonicalEntityChoice(
        string ScenePath,
        string EntityId,
        string Name,
        string? ParentId,
        string? ParentName,
        double X,
        double Y,
        double Z,
        double RotationX,
        double RotationY,
        double RotationZ,
        double ScaleX,
        double ScaleY,
        double ScaleZ)
    {
        public override string ToString() => Name + (ParentName is null ? " · root" : " · child of " + ParentName) +
            " · pos x " + FormatPreviewNumber(X) + " y " + FormatPreviewNumber(Y) + " z " + FormatPreviewNumber(Z);
    }

    private sealed record CanonicalComponentChoice(
        string ScenePath,
        string EntityId,
        string EntityName,
        string ComponentId,
        string Name,
        string Type,
        string? Reference,
        int PropertyCount,
        int BindingCount)
    {
        public override string ToString() => Name + " · " + Type +
            (Reference is null ? "" : " · " + Reference) +
            (PropertyCount > 0 ? " · " + PropertyCount + " properties" : "") +
            (BindingCount > 0 ? " · " + BindingCount + " bindings" : "");
    }

    private sealed record CanonicalParentChoice(string? ParentId, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record CanonicalBindingEventChoice(string Event, string Summary)
    {
        public override string ToString() => Event;
    }

    private sealed record CanonicalBindingTargetChoice(string ComponentId, string Name, string DefinitionId)
    {
        public override string ToString() => Name;
    }

    private sealed record CanonicalBindingMethodChoice(string Method, string Summary)
    {
        public override string ToString() => Method;
    }

    private sealed record CanonicalBindingRow(string BindingId, string Summary)
    {
        public override string ToString() => Summary;
    }

    private sealed record CanonicalComponentTypeChoice(string Type, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record CanonicalSceneChoice(
        string Id,
        string Name,
        string Path,
        string Dimension,
        GamesCanonicalScene Scene)
    {
        public override string ToString() => Name + " · " + Dimension + " · " + Scene.Entities.Length + " entities";
    }

    private readonly IGamesCanonicalProjectStore _canonicalStore = new GamesCanonicalProjectStore();
    private readonly GamesCsharpHostContract _canonicalCsharp = new(
        GamesInteropManifest.Unqualified, new UnsupportedGameEngineTransactionalBridge());
    private string? _canonicalProjectRoot;
    private GamesCanonicalProject? _canonicalProject;
    private GamesCanonicalStageDocument? _canonicalStage;
    private string _canonicalNotice = "";
    private string _canonicalListNotice = "";
    private int _canonicalEntityCount;
    private int _canonicalComponentCount;
    private List<GamesCanonicalProjectListing> _canonicalListings = [];
    private GamesCanonicalScene? _canonicalPreviewScene;
    private string? _canonicalPreviewSceneName;
    private readonly ContentControl _canonicalScenePreview = new()
    {
        MinHeight = 220,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        ClipToBounds = true
    };
    private GamesCanonicalScene? _canonicalScenePreviewShown;
    private string? _canonicalScenePreviewShownName;
    private GamesCanonicalHudButton[] _canonicalHudButtons = [];
    private GamesCanonicalHudButton? _canonicalHud => _canonicalHudButtons.FirstOrDefault();
    private string? _canonicalHudError;
    private readonly ContentControl _canonicalHudPreview = new()
    {
        IsVisible = false,
        MinHeight = 120,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch
    };
    private List<CuiControlLoader> _canonicalHudLoaders = [];
    private Control? _canonicalHudRendered;
    private int _canonicalHudAssetCount;
    private readonly Dictionary<string, GamesCsharpComponentSession> _canonicalHudSessions = new(StringComparer.Ordinal);
    private GamesCsharpStateStore? _canonicalCsharpStateStore;
    private List<CanonicalPropertyChoice> _canonicalProperties = [];
    private List<CanonicalPropertyChoice> _canonicalPropertiesShown = [];
    private static bool SameCanonicalProperties(List<CanonicalPropertyChoice> left, List<CanonicalPropertyChoice> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (var index = 0; index < left.Count; index++)
            if (!ReferenceEquals(left[index], right[index])) return false;
        return true;
    }
    private CanonicalPropertyChoice? _canonicalSelectedProperty;
    private CanonicalPropertyChoice? _canonicalPropertyShown;
    private List<CanonicalSceneChoice> _canonicalSceneChoices = [];
    private string? _canonicalSelectedSceneId;
    private List<CanonicalEntityChoice> _canonicalEntities = [];
    private CanonicalEntityChoice? _canonicalSelectedEntity;
    private CanonicalEntityChoice? _canonicalEntityShown;
    private List<CanonicalParentChoice> _canonicalParentChoices = [];
    private List<CanonicalComponentChoice> _canonicalComponentChoices = [];
    private CanonicalEntityChoice? _canonicalComponentChoicesEntity;
    private CanonicalComponentChoice? _canonicalSelectedComponent;
    private readonly List<CanonicalComponentTypeChoice> _canonicalComponentTypes =
    [
        new("csharp", "C# script (csharp)"),
        new("cui", "CUI HUD resource (cui)")
    ];
    private CanonicalComponentTypeChoice? _canonicalSelectedComponentType;
    private string? _canonicalPendingComponentId;
    private List<CanonicalBindingRow> _canonicalBindingRows = [];
    private CanonicalBindingRow? _canonicalSelectedBindingRow;
    private List<CanonicalBindingEventChoice> _canonicalBindingEvents = [];
    private List<CanonicalBindingTargetChoice> _canonicalBindingTargets = [];
    private List<CanonicalBindingMethodChoice> _canonicalBindingMethods = [];
    private CanonicalBindingEventChoice? _canonicalSelectedBindingEvent;
    private CanonicalBindingTargetChoice? _canonicalSelectedBindingTarget;
    private CanonicalBindingMethodChoice? _canonicalSelectedBindingMethod;
    private readonly SceneGraphComponentRegistry _canonicalSharedRegistry = SceneGraphBuiltInCatalog.CreateRegistry(includeHidden: true);
    private bool _presentingCanonical;

    private void MountCanonicalControls()
    {
        // CUI Text elements are plain text until mounted as the control the
        // presenter updates; without these the panel throws KeyNotFoundException.
        foreach (var key in new[]
        {
            "canonical-name", "canonical-path", "canonical-scenes", "canonical-stage",
            "canonical-notice", "canonical-list-notice", "canonical-hud", "canonical-csharp"
        })
            Mount(key, new TextBlock());
        Mount("canonical-hud-preview", _canonicalHudPreview);
        Mount("canonical-scene-preview", _canonicalScenePreview);
        Mount("canonical-preview-note", new TextBlock());
        if (!string.IsNullOrWhiteSpace(_dataDirectory))
            _canonicalCsharpStateStore = new GamesCsharpStateStore(Path.Combine(_dataDirectory, "Games", "RuntimeState"));
        Mount("canonical-projects", new ListBox());
        Mount("canonical-scene-select", new ComboBox());
        Mount("canonical-properties", new ListBox());
        Mount("canonical-property-value", new TextBox());
        Mount("canonical-entities", new ListBox());
        foreach (var axis in new[] { "position", "rotation", "scale" })
            foreach (var component in new[] { "x", "y", "z" })
                Mount("canonical-" + axis + "-" + component, new TextBox());
        Mount("canonical-transform-note", new TextBlock());
        Mount("canonical-entity-name", new TextBox());
        Mount("canonical-entity-parent", new ComboBox());
        Mount("canonical-prefab-name", new TextBox());
        Mount("canonical-hierarchy-note", new TextBlock());
        Mount("canonical-components", new ListBox());
        Mount("canonical-components-note", new TextBlock());
        Mount("canonical-bindings", new ListBox());
        Mount("canonical-bindings-note", new TextBlock());
        Mount("canonical-binding-event", new ComboBox());
        Mount("canonical-binding-target", new ComboBox());
        Mount("canonical-binding-method", new ComboBox());
        Select("canonical-binding-event").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedBindingEvent = Select("canonical-binding-event").SelectedItem as CanonicalBindingEventChoice;
            Present();
        };
        Select("canonical-binding-target").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedBindingTarget = Select("canonical-binding-target").SelectedItem as CanonicalBindingTargetChoice;
            _canonicalSelectedBindingMethod = null;
            Present();
        };
        Select("canonical-binding-method").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedBindingMethod = Select("canonical-binding-method").SelectedItem as CanonicalBindingMethodChoice;
            Present();
        };
        Mount("canonical-component-type", new ComboBox());
        Mount("canonical-component-name", new TextBox());
        Mount("canonical-component-reference", new TextBox());
        Mount("canonical-add-component-note", new TextBlock());
        Mount("canonical-asset-path", new TextBox());
        Select("canonical-projects").SelectionChanged += async (_, _) =>
        {
            if (_presentingCanonical || _disposed || _retiring) return;
            if (Select("canonical-projects").SelectedItem is GamesCanonicalProjectListing listing)
                await OpenCanonicalListingAsync(listing);
        };
        Select("canonical-properties").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            SelectCanonicalProperty();
        };
        Select("canonical-entities").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            SelectCanonicalEntity();
            Present();
        };
        Select("canonical-bindings").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedBindingRow = Select("canonical-bindings").SelectedItem as CanonicalBindingRow;
            Enabled("canonical-remove-binding", _initialized && !_busy && !_retiring && !_disposed
                && _canonicalProjectRoot is not null && _canonicalSelectedBindingRow is not null);
        };
        Select("canonical-components").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedComponent = Select("canonical-components").SelectedItem as CanonicalComponentChoice;
            Present();
        };
        Select("canonical-component-type").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed) return;
            _canonicalSelectedComponentType = Select("canonical-component-type").SelectedItem as CanonicalComponentTypeChoice;
            Present();
        };
        Select("canonical-scene-select").SelectionChanged += (_, _) =>
        {
            if (_presentingCanonical || _disposed || _retiring) return;
            if (Select("canonical-scene-select").SelectedItem is CanonicalSceneChoice choice)
            {
                _canonicalSelectedSceneId = choice.Id;
                ApplyCanonicalSceneChoice(choice);
                Present();
            }
        };
        foreach (var (key, action) in new[]
        {
            ("canonical-add-entity", "add-entity"),
            ("canonical-attach", "attach-csharp"),
            ("canonical-stage-again", "stage"),
            ("canonical-set-property", "set-property"),
            ("canonical-set-position", "set-position"),
            ("canonical-set-rotation", "set-rotation"),
            ("canonical-set-scale", "set-scale"),
            ("canonical-rename-entity", "rename-entity"),
            ("canonical-reparent-entity", "reparent-entity"),
            ("canonical-save-prefab", "save-prefab"),
            ("canonical-remove-component", "remove-component"),
            ("canonical-add-component", "add-component"),
            ("canonical-add-binding", "add-binding"),
            ("canonical-remove-binding", "remove-binding"),
            ("canonical-create-visual-graph", "create-visual-graph"),
            ("canonical-choose-asset", "choose-asset"),
            ("canonical-import-asset", "import-asset"),
            ("canonical-add-hud", "add-hud-button"),
            ("canonical-click-hud", "click-hud-button"),
            ("canonical-reset-state", "reset-state"),
            ("canonical-check-tib", "check-tib"),
            ("canonical-close", "close")
        })
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) =>
            {
                if (action == "close") await CloseCanonicalProjectAsync();
                else if (action == "check-tib") CheckCanonicalTib();
                else if (action == "choose-asset") await ChooseCanonicalAssetAsync();
                else if (action == "click-hud-button") await ClickCanonicalHudAsync();
                else if (action == "reset-state") ResetCanonicalRuntimeState();
                else await ActCanonicalAsync(action);
            };
        }
    }

    /// <summary>Runs on page initialization after preferences are loaded. Lists
    /// canonical projects from the saved roots plus the managed Games folder and
    /// reopens the last open canonical project when it is still valid. A listing
    /// problem does not prevent the rest of Games from opening.</summary>
    private async Task<bool> RestoreCanonicalProjectsAsync(CancellationToken token)
    {
        try
        {
            var listings = new List<GamesCanonicalProjectListing>();
            foreach (var root in _preferences.CanonicalProjects ?? [])
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var listing = await _canonicalStore.DescribeAsync(root, token);
                    if (listing is not null) AddCanonicalListing(listings, listing);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException) { }
            }
            var managed = ManagedProjectsParent();
            if (Directory.Exists(managed))
            {
                try
                {
                    foreach (var listing in await _canonicalStore.ListAsync(managed, token))
                        AddCanonicalListing(listings, listing);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
                {
                    _canonicalListNotice = "Some canonical projects could not be listed: " + error.Message;
                }
            }
            _canonicalListings = listings.OrderBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(listing => listing.Root, StringComparer.Ordinal).ToList();
            if (_preferences.CanonicalRoot is { } last)
            {
                var listing = _canonicalListings.FirstOrDefault(item => SameCanonicalRoot(item.Root, last));
                if (listing is { IsValid: true })
                {
                    await OpenCanonicalAsync(listing.Root, token, savePreference: false, restored: true);
                    _canonicalListNotice = "Reopened " + listing.Name + " from the saved canonical projects.";
                    return true;
                }
                if (listing is { IsValid: false })
                    _canonicalListNotice = "The last canonical project could not be reopened: " + (listing.Error ?? "its manifest is invalid.");
                else
                    _canonicalListNotice = "The last canonical project is no longer in its saved location. Its files were not deleted.";
            }
            return false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GamesCanonicalException)
        {
            _canonicalListNotice = "Canonical project discovery failed: " + error.Message;
            return false;
        }
    }

    private static void AddCanonicalListing(List<GamesCanonicalProjectListing> listings, GamesCanonicalProjectListing listing)
    {
        if (listings.All(existing => !SameCanonicalRoot(existing.Root, listing.Root)))
            listings.Add(listing);
    }

    private static bool SameCanonicalRoot(string left, string right)
    {
        try
        {
            return string.Equals(CanonicalRootKey(left), CanonicalRootKey(right),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string CanonicalRootKey(string root) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private async Task OpenCanonicalListingAsync(GamesCanonicalProjectListing listing)
    {
        if (_busy || _retiring || _disposed) return;
        if (!listing.IsValid)
        {
            _canonicalNotice = listing.Error ?? "This canonical project cannot be opened.";
            Label("status", _canonicalNotice);
            Present();
            return;
        }
        _busy = true;
        Present();
        try
        {
            await OpenCanonicalAsync(listing.Root, _lifetime.Token, savePreference: true, restored: false);
            Label("status", _canonicalNotice);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            _canonicalNotice = "Could not open the canonical project " + listing.Name + ": " + error.Message;
            Label("status", _canonicalNotice);
        }
        finally
        {
            _busy = false;
            Present();
        }
    }

    private async Task OpenCanonicalAsync(string root, CancellationToken token, bool savePreference, bool restored)
    {
        var project = await _canonicalStore.OpenProjectAsync(root, token);
        var stage = await _canonicalStore.StageAsync(root, token);
        await RefreshCanonicalAsync(root, token);
        _canonicalProjectRoot = root;
        _canonicalStage = stage;
        _canonicalNotice = (restored ? "Reopened after relaunch. " : "Opened the canonical UE6 project. ") +
            "Staged " + stage.Map.Length + " items; materialized=false (no engine object) and no UE6 editor is available.";
        await RenderCanonicalHudAsync(token);
        AddCanonicalListing(_canonicalListings, new GamesCanonicalProjectListing(root, project.Name, project.Id, true, null));
        _canonicalListings = _canonicalListings.OrderBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.Root, StringComparer.Ordinal).ToList();
        if (savePreference) await RememberCanonicalAsync(root, token);
        _activeView = "projects";
    }

    private async Task RefreshCanonicalAsync(string root, CancellationToken token)
    {
        var project = await _canonicalStore.OpenProjectAsync(root, token);
        var entities = 0;
        var components = 0;
        var properties = new List<CanonicalPropertyChoice>();
        var sceneChoices = new List<CanonicalSceneChoice>();
        foreach (var sceneRef in project.Scenes)
        {
            var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
            sceneChoices.Add(new CanonicalSceneChoice(sceneRef.Id, sceneRef.Name, sceneRef.Path, sceneRef.Dimension, scene));
            entities += scene.Entities.Length;
            foreach (var entity in scene.Entities)
                foreach (var component in entity.Components)
                {
                    if (string.Equals(component.Type, "csharp", StringComparison.Ordinal)) components++;
                    if (component.Properties is null) continue;
                    var sharedDefinition = string.Equals(component.Type, "component", StringComparison.Ordinal)
                        ? _canonicalSharedRegistry.Resolve(component.Definition ?? "", component.DefinitionVersion)
                        : null;
                    foreach (var (key, value) in component.Properties)
                    {
                        if (sharedDefinition is not null)
                        {
                            var sharedProperty = sharedDefinition.Properties.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.Ordinal));
                            if (sharedProperty is null || !sharedProperty.Editable) continue;
                        }
                        properties.Add(new CanonicalPropertyChoice(sceneRef.Path, entity.Id, entity.Name, component.Id,
                            component.Name, key, value.Clone()));
                    }
                }
        }
        _canonicalProject = project;
        _canonicalEntityCount = entities;
        _canonicalComponentCount = components;
        var selectedScene = sceneChoices.FirstOrDefault(choice => choice.Id == _canonicalSelectedSceneId)
            ?? sceneChoices.FirstOrDefault(choice => choice.Id == project.MainScene)
            ?? sceneChoices.FirstOrDefault();
        _canonicalSceneChoices = sceneChoices;
        _canonicalSelectedSceneId = selectedScene?.Id;
        _canonicalPreviewScene = selectedScene?.Scene;
        _canonicalPreviewSceneName = selectedScene?.Name ?? "";
        _canonicalProperties = properties;
        if (_canonicalSelectedProperty is { } selected)
            _canonicalSelectedProperty = _canonicalProperties.FirstOrDefault(choice =>
                choice.ScenePath == selected.ScenePath && choice.EntityId == selected.EntityId
                && choice.ComponentId == selected.ComponentId && choice.Key == selected.Key);
        _canonicalEntities = selectedScene is null ? [] :
            BuildCanonicalEntityChoices(selectedScene.Path, selectedScene.Scene);
        _canonicalParentChoices = BuildCanonicalParentChoices();
        if (_canonicalSelectedEntity is { } selectedEntity)
            _canonicalSelectedEntity = _canonicalEntities.FirstOrDefault(choice =>
                choice.EntityId == selectedEntity.EntityId && choice.ScenePath == selectedEntity.ScenePath);
        try
        {
            _canonicalHudButtons = (await _canonicalStore.GetHudButtonsAsync(root, token)).ToArray();
            _canonicalHudError = null;
        }
        catch (Exception error) when (error is GamesHudWiringException or GamesCanonicalException)
        {
            _canonicalHudButtons = [];
            _canonicalHudError = error.Message;
        }
    }

    private static List<CanonicalEntityChoice> BuildCanonicalEntityChoices(string scenePath, GamesCanonicalScene scene) =>
        scene.Entities.Select(entity => new CanonicalEntityChoice(scenePath, entity.Id, entity.Name,
            entity.Parent,
            entity.Parent is null ? null : scene.Entities.FirstOrDefault(item => item.Id == entity.Parent)?.Name,
            entity.Transform.Position[0], entity.Transform.Position[1], entity.Transform.Position[2],
            entity.Transform.Rotation[0], entity.Transform.Rotation[1], entity.Transform.Rotation[2],
            entity.Transform.Scale[0], entity.Transform.Scale[1], entity.Transform.Scale[2])).ToList();

    private List<CanonicalParentChoice> BuildCanonicalParentChoices()
    {
        var choices = new List<CanonicalParentChoice> { new(null, "No parent (scene root)") };
        foreach (var entity in _canonicalEntities)
            choices.Add(new CanonicalParentChoice(entity.EntityId, entity.Name));
        return choices;
    }

    private List<CanonicalComponentChoice> BuildCanonicalComponentChoices(CanonicalEntityChoice? selected)
    {
        if (selected is null || _canonicalPreviewScene is null) return [];
        var sceneEntity = _canonicalPreviewScene.Entities.FirstOrDefault(entity => entity.Id == selected.EntityId);
        if (sceneEntity is null) return [];
        return sceneEntity.Components.Select(component => new CanonicalComponentChoice(
            selected.ScenePath, selected.EntityId, selected.Name, component.Id, component.Name, component.Type,
            component.Script ?? component.Resource, component.Properties?.Count ?? 0,
            component.Bindings?.Length ?? 0)).ToList();
    }

    private void ApplyCanonicalSceneChoice(CanonicalSceneChoice choice)
    {
        _canonicalPreviewScene = choice.Scene;
        _canonicalPreviewSceneName = choice.Name;
        _canonicalEntities = BuildCanonicalEntityChoices(choice.Path, choice.Scene);
        _canonicalParentChoices = BuildCanonicalParentChoices();
        if (_canonicalSelectedEntity is { } selected)
            _canonicalSelectedEntity = _canonicalEntities.FirstOrDefault(entity =>
                entity.EntityId == selected.EntityId && entity.ScenePath == selected.ScenePath);
        _canonicalComponentChoicesEntity = null;
        _canonicalComponentChoices = [];
        _canonicalSelectedComponent = null;
    }

    private async Task RememberCanonicalAsync(string? root, CancellationToken token)
    {
        var roots = new List<string>();
        if (root is not null) roots.Add(CanonicalRootKey(root));
        foreach (var existing in _preferences.CanonicalProjects ?? [])
            if (root is null || !SameCanonicalRoot(existing, root)) roots.Add(existing);
        _preferences = _preferences with
        {
            CanonicalProjects = roots.Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Take(100).ToArray(),
            CanonicalRoot = root is null ? null : CanonicalRootKey(root)
        };
        try { await SavePreferencesAsync(token); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _canonicalNotice += " The canonical project list could not be saved: " + error.Message;
        }
    }

    private async Task CloseCanonicalProjectAsync()
    {
        if (_canonicalProjectRoot is null || _busy || _retiring || _disposed) return;
        var root = _canonicalProjectRoot;
        _canonicalProjectRoot = null;
        _canonicalProject = null;
        _canonicalStage = null;
        _canonicalProperties = [];
        _canonicalPreviewScene = null;
        _canonicalPreviewSceneName = "";
        _canonicalSceneChoices = [];
        _canonicalSelectedSceneId = null;
        _canonicalEntities = [];
        _canonicalSelectedEntity = null;
        _canonicalEntityShown = null;
        _canonicalParentChoices = [];
        _canonicalComponentChoices = [];
        _canonicalComponentChoicesEntity = null;
        _canonicalSelectedComponent = null;
        _canonicalSelectedComponentType = null;
        _canonicalPendingComponentId = null;
        _canonicalHudButtons = [];
        _canonicalHudError = null;
        ClearCanonicalHudRender();
        _canonicalSelectedProperty = null;
        _canonicalPropertyShown = null;
        _canonicalNotice = "";
        Input("canonical-asset-path").Text = "";
        _canonicalEntityCount = 0;
        _canonicalComponentCount = 0;
        await RememberCanonicalAsync(null, _lifetime.Token);
        Present();
        Label("status", "Closed the canonical UE6 project panel. Its files remain in " + root +
            " and it stays in the canonical project list; no editor was opened.");
    }

    private async Task<GamesCanonicalProject> CreateCanonicalProjectFromDialogAsync(NewProjectRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = ValidateNewProjectName(request.Name);
        if (request.View is not ("2d" or "3d"))
            throw new InvalidDataException("Choose a 2D or 3D main scene for the canonical UE6 project.");
        // Validate all packaged bridge/extension sources before creating any folder or file.
        // A package missing its bundled Unreal content fails in the New game dialog with no partial project.
        await GamesUe6ProjectScaffold.PreflightSourcesAsync(null, token);
        var parent = ResolveNewProjectParent(request.Parent);
        var root = Path.Combine(parent, name);
        var recovered = false;
        GamesCanonicalProject project;
        if (Directory.Exists(root))
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCanonicalException("A folder named " + name + " already exists in the destination and is a link. Choose another folder or name; no files were changed.");
            GamesCanonicalProject existing;
            try { existing = await _canonicalStore.OpenProjectAsync(root, token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or GamesCanonicalException or System.Text.Json.JsonException)
            {
                throw new GamesCanonicalException("A folder named " + name + " already exists in " + parent +
                    " and is not an unfinished 9to1 project Games can safely complete. Choose another name or destination; no files were changed. " + error.Message, error);
            }
            if (!string.Equals(existing.Name, name, StringComparison.Ordinal))
                throw new GamesCanonicalException("The folder " + root + " already contains a different 9to1 project named " + existing.Name +
                    ". Choose another name or destination; no files were changed.");
            var existingMain = existing.Scenes.FirstOrDefault(scene => scene.Id == existing.MainScene) ?? existing.Scenes.FirstOrDefault();
            if (existingMain is null)
                throw new GamesCanonicalException("The unfinished project " + root + " has no main scene to complete. Choose another name or destination; no files were changed.");
            if (!string.Equals(existingMain.Dimension, request.View, StringComparison.Ordinal))
                throw new GamesCanonicalException("An unfinished project named " + name + " already contains a " + existingMain.Dimension +
                    " main scene. Choose the same Main scene type to finish it, or choose another name; no files were changed.");
            if (!GamesUe6ProjectScaffold.NeedsScaffoldRecovery(root, existing))
                throw new GamesCanonicalException("A game project named " + name + " already exists in " + root +
                    ". Open it from Saved projects instead of creating it again, or choose another name; no files were changed.");
            project = existing;
            recovered = true;
        }
        else
        {
            if (File.Exists(root))
                throw new GamesCanonicalException(root + " already exists as a file. Choose another name or destination; no files were changed.");
            project = await _canonicalStore.CreateAsync(parent, name, request.View,
                GameEngineFoundation.PinnedUe6Revision, token);
        }
        GamesUe6ProjectLayout ue6Project;
        GamesCanonicalStageDocument stage;
        try
        {
            ue6Project = await GamesUe6ProjectScaffold.EnsureAsync(root, null, token);
            stage = await _canonicalStore.StageAsync(root, token);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or GamesCanonicalException or System.Text.Json.JsonException or NotSupportedException)
        {
            var retained = recovered
                ? "The existing unfinished project at " + root + " was left in place; existing files were not replaced."
                : "The unfinished project folder remains at " + root + "; existing files were not replaced.";
            throw new GamesCanonicalException("Could not finish the UE6 project scaffold: " + error.Message + " " + retained +
                " Fix the cause and choose Create game with the same name to complete it.", error);
        }
        _canonicalProjectRoot = root;
        _canonicalProject = project;
        _canonicalStage = stage;
        _canonicalEntityCount = 1;
        _canonicalComponentCount = 0;
        _canonicalPreviewScene = null;
        _canonicalPreviewSceneName = "";
        _canonicalSceneChoices = [];
        _canonicalSelectedSceneId = null;
        _canonicalEntities = [];
        _canonicalSelectedEntity = null;
        _canonicalEntityShown = null;
        _canonicalProperties = [];
        _canonicalHudButtons = [];
        _canonicalHudError = null;
        ClearCanonicalHudRender();
        _canonicalSelectedProperty = null;
        _canonicalPropertyShown = null;
        Input("canonical-asset-path").Text = "";
        var skeleton = Path.GetFileName(ue6Project.ProjectFile) + " + /" + ue6Project.ContentPluginName + "/";
        _canonicalNotice = (recovered
            ? "Completed the unfinished canonical .9to1game project at " + root + " without replacing existing files. "
            : "Created the canonical .9to1game project, its UE6 project skeleton (" + skeleton + ") and staged ") +
            (recovered ? "Its UE6 project skeleton (" + skeleton + ") and staging now contain " : "") +
            stage.Map.Length + " items.";
        AddCanonicalListing(_canonicalListings, new GamesCanonicalProjectListing(root, project.Name, project.Id, true, null));
        _canonicalListings = _canonicalListings.OrderBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.Root, StringComparer.Ordinal).ToList();
        await RememberCanonicalAsync(root, token);
        _newProjectError = "";
        _showNewProject = false;
        Input("new-project-name").Text = "";
        _activeView = "projects";
        Present();
        Label("status", (recovered
            ? "Recovered unfinished UE6 canonical project " + name + " in " + root + " without replacing existing files."
            : "Created UE6 canonical project " + name + " in " + root + ".") +
            " Canonical files are staged as derived data.");
        return project;
    }

    private async Task ChooseCanonicalAssetAsync()
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null) return;
        try
        {
            var picker = Picker();
            if (!picker.CanOpen)
                throw new NotSupportedException("The native file picker is unavailable. Type the asset file path in the Import asset field.");
            var picked = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose an asset to import into " + (_canonicalProject?.Name ?? "the canonical project"),
                AllowMultiple = false
            });
            try
            {
                if (picked.Count != 1) return;
                var path = picked[0].TryGetLocalPath()
                    ?? throw new InvalidDataException("Choose a local asset file. A cloud-only or remote file was not selected.");
                if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("Choose a local asset file.");
                Input("canonical-asset-path").Text = path;
                _canonicalNotice = "Selected " + Path.GetFileName(path) + " to import. Choose Import asset to copy it into the project.";
                Label("status", _canonicalNotice);
                Present();
            }
            finally { foreach (var file in picked) file.Dispose(); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            _canonicalNotice = error.Message;
            Label("status", _canonicalNotice);
            Present();
        }
    }

    private async Task ActCanonicalAsync(string action)
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null || _action is { IsCompleted: false }) return;
        var root = _canonicalProjectRoot;
        var token = _lifetime.Token;
        _busy = true;
        Present();
        try
        {
            var project = await _canonicalStore.OpenProjectAsync(root, token);
            if (project.MainScene is null)
                throw new GamesCanonicalException("This canonical project has no main scene.");
            var sceneRef = project.Scenes.FirstOrDefault(scene => scene.Id == _canonicalSelectedSceneId)
                ?? project.Scenes.FirstOrDefault(scene => scene.Id == project.MainScene)
                ?? throw new GamesCanonicalException("The main scene is missing from this project.");
            string message;
            string? selectComponentId = null;
            if (action == "add-entity")
            {
                var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
                var index = scene.Entities.Length + 1;
                var name = "Entity " + index;
                while (scene.Entities.Any(entity => string.Equals(entity.Name, name, StringComparison.OrdinalIgnoreCase)))
                    name = "Entity " + (++index);
                var entity = await _canonicalStore.AddEntityAsync(root, sceneRef.Path, name, null, token);
                message = "Added entity " + entity.Name + " to " + sceneRef.Name + ".";
            }
            else if (action == "attach-csharp")
            {
                var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
                if (scene.Entities.Length == 0)
                    throw new GamesCanonicalException("Add an entity to " + sceneRef.Name + " before attaching a C# component.");
                var entity = scene.Entities.FirstOrDefault(item => string.Equals(item.Name, "Player", StringComparison.Ordinal))
                    ?? scene.Entities[0];
                var index = 1;
                var name = "Spinner";
                while (entity.Components.Any(component => string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase)))
                    name = "Spinner" + (++index);
                var script = "scripts/" + name + ".cs";
                var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["RotationSpeedDegreesPerSecond"] = JsonSerializer.SerializeToElement(180),
                    ["Label"] = JsonSerializer.SerializeToElement("Orbit"),
                    ["Enabled"] = JsonSerializer.SerializeToElement(true)
                };
                var component = await _canonicalStore.AttachCsharpComponentAsync(root, sceneRef.Path, entity.Id,
                    name, script, properties, token);
                message = "Attached C# component " + component.Name + " to " + entity.Name + " (" + script +
                    "). The source is saved as canonical data; no C# host compiled or executed it.";
            }
            else if (action == "save-prefab")
            {
                var selectedEntity = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity to save as a reusable prefab.");
                var prefabName = Input("canonical-prefab-name").Text?.Trim() ?? "";
                if (prefabName.Length == 0) prefabName = selectedEntity.Name + "Prefab";
                var createdPrefab = await _canonicalStore.CreatePrefabFromEntityAsync(root, selectedEntity.ScenePath,
                    selectedEntity.EntityId, prefabName, token);
                message = "Saved " + selectedEntity.Name + " (and its descendants) as reusable prefab " + createdPrefab.Asset.Name +
                    " at " + createdPrefab.Asset.Path + " with fresh ids and remapped typed event bindings.";
            }
            else if (action == "set-property")
            {
                var selected = _canonicalSelectedProperty
                    ?? throw new GamesCanonicalException("Choose an exposed C# property to edit, then set its value.");
                var value = ParseCanonicalScalar(Input("canonical-property-value").Text);
                await _canonicalStore.SetPropertyAsync(root, selected.ScenePath, selected.EntityId, selected.ComponentId,
                    selected.Key, value, token);
                message = "Set " + selected.EntityName + " in " + selected.ScenePath + " · " + selected.ComponentName + "." + selected.Key +
                    " to " + CanonicalScalarText(value) + ".";
            }
            else if (action == "set-position")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, enter its X, Y and Z position, then Set position.");
                if (!TryParsePreviewPosition(Input("canonical-position-x").Text, out var positionX)
                    || !TryParsePreviewPosition(Input("canonical-position-y").Text, out var positionY)
                    || !TryParsePreviewPosition(Input("canonical-position-z").Text, out var positionZ))
                    throw new GamesCanonicalException("Entity transform position X, Y and Z must be finite numbers within ±1000000.");
                var moved = await _canonicalStore.SetEntityPositionAsync(root, selected.ScenePath, selected.EntityId,
                    positionX, positionY, positionZ, token);
                message = "Moved " + moved.Name + " in " + selected.ScenePath + " to x " +
                    FormatPreviewNumber(moved.Transform.Position[0]) + " y " + FormatPreviewNumber(moved.Transform.Position[1]) +
                    " z " + FormatPreviewNumber(moved.Transform.Position[2]) + ".";
            }
            else if (action == "set-rotation")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, enter its rotation X, Y and Z, then Set rotation.");
                if (!TryParsePreviewPosition(Input("canonical-rotation-x").Text, out var rotationX)
                    || !TryParsePreviewPosition(Input("canonical-rotation-y").Text, out var rotationY)
                    || !TryParsePreviewPosition(Input("canonical-rotation-z").Text, out var rotationZ))
                    throw new GamesCanonicalException("Entity transform rotation X, Y and Z must be finite numbers within ±1000000.");
                var rotated = await _canonicalStore.SetEntityRotationAsync(root, selected.ScenePath, selected.EntityId,
                    rotationX, rotationY, rotationZ, token);
                message = "Set rotation of " + rotated.Name + " in " + selected.ScenePath + " to x " +
                    FormatPreviewNumber(rotated.Transform.Rotation[0]) + " y " + FormatPreviewNumber(rotated.Transform.Rotation[1]) +
                    " z " + FormatPreviewNumber(rotated.Transform.Rotation[2]) + ".";
            }
            else if (action == "set-scale")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, enter its scale X, Y and Z, then Set scale.");
                if (!TryParsePreviewPosition(Input("canonical-scale-x").Text, out var scaleX)
                    || !TryParsePreviewPosition(Input("canonical-scale-y").Text, out var scaleY)
                    || !TryParsePreviewPosition(Input("canonical-scale-z").Text, out var scaleZ))
                    throw new GamesCanonicalException("Entity transform scale X, Y and Z must be finite numbers within ±1000000.");
                var scaled = await _canonicalStore.SetEntityScaleAsync(root, selected.ScenePath, selected.EntityId,
                    scaleX, scaleY, scaleZ, token);
                message = "Set scale of " + scaled.Name + " in " + selected.ScenePath + " to x " +
                    FormatPreviewNumber(scaled.Transform.Scale[0]) + " y " + FormatPreviewNumber(scaled.Transform.Scale[1]) +
                    " z " + FormatPreviewNumber(scaled.Transform.Scale[2]) + ".";
            }
            else if (action == "rename-entity")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, enter a new name, then Rename entity.");
                var requestedName = Input("canonical-entity-name").Text?.Trim() ?? "";
                var renamed = await _canonicalStore.SetEntityNameAsync(root, selected.ScenePath, selected.EntityId,
                    requestedName, token);
                message = "Renamed entity " + selected.EntityId + " in " + selected.ScenePath + " from \"" +
                    selected.Name + "\" to \"" + renamed.Name + "\". The canonical id and all other entity data were preserved.";
            }
            else if (action == "reparent-entity")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, choose its parent, then Set parent.");
                var parentChoice = Select("canonical-entity-parent").SelectedItem as CanonicalParentChoice
                    ?? throw new GamesCanonicalException("Choose a parent entity or No parent (scene root), then Set parent.");
                var reparented = await _canonicalStore.SetEntityParentAsync(root, selected.ScenePath, selected.EntityId,
                    parentChoice.ParentId, token);
                message = "Set parent of " + reparented.Name + " (id " + reparented.Id + ") in " + selected.ScenePath +
                    " to " + (parentChoice.ParentId is null ? "no parent (scene root)" :
                        parentChoice.Name + " (id " + parentChoice.ParentId + ")") + ".";
            }
            else if (action == "create-visual-graph")
            {
                var graphEntity = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose the entity whose typed event bindings should become a visual graph.");
                var graphStem = "Visual" + new string(graphEntity.Name.Where(char.IsAsciiLetterOrDigit).ToArray());
                if (graphStem.Length > 56) graphStem = graphStem[..56];
                if (graphStem.Length <= "Visual".Length) graphStem += "Entity";
                var graphRef = await _canonicalStore.CreateVisualGraphAsync(root, graphEntity.ScenePath, graphEntity.EntityId,
                    graphStem, "scripts", token);
                message = "Created shared Automations Graph visual script " + graphRef.Name + " at " + graphRef.Path + " from " +
                    graphEntity.Name + "'s typed event bindings. " + graphRef.RuntimeStatus;
            }
            else if (action == "remove-binding")
            {
                var bindingEntity = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose the entity that owns the binding, then its shared component.");
                var bindingComponent = _canonicalSelectedComponent
                    ?? throw new GamesCanonicalException("Choose the shared component that owns the binding.");
                var selectedBinding = _canonicalSelectedBindingRow
                    ?? throw new GamesCanonicalException("Choose a typed event binding in the list to remove.");
                var removedBinding = await _canonicalStore.RemoveEventBindingAsync(root, bindingEntity.ScenePath,
                    bindingEntity.EntityId, bindingComponent.ComponentId, selectedBinding.BindingId, token);
                _canonicalSelectedBindingRow = null;
                message = "Removed event binding " + removedBinding.SourceEvent + " → " + removedBinding.TargetMethod +
                    " from " + bindingComponent.Name + " on " + bindingEntity.Name + " in " + bindingEntity.ScenePath + ".";
            }
            else if (action == "add-binding")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, choose its shared component, source event, target component and method, then Add binding.");
                var sourceComponent = _canonicalSelectedComponent is { Type: "component" } inspected
                    ? inspected
                    : throw new GamesCanonicalException("Choose a shared Scene Graph component on the selected entity, then Add binding.");
                var eventChoice = _canonicalSelectedBindingEvent
                    ?? throw new GamesCanonicalException("Choose a source event on " + sourceComponent.Name + ", then Add binding.");
                var targetChoice = _canonicalSelectedBindingTarget
                    ?? throw new GamesCanonicalException("Choose a target component on the same entity, then Add binding.");
                var methodChoice = _canonicalSelectedBindingMethod
                    ?? throw new GamesCanonicalException("Choose a target method, then Add binding.");
                var binding = await _canonicalStore.AddEventBindingAsync(root, selected.ScenePath, selected.EntityId,
                    sourceComponent.ComponentId, eventChoice.Event, targetChoice.ComponentId, methodChoice.Method, null, token);
                message = "Added typed event binding " + sourceComponent.Name + "." + binding.SourceEvent + " → " +
                    targetChoice.Name + "." + binding.TargetMethod + " on " + selected.Name + " in " + selected.ScenePath +
                    ". Arguments: " + (binding.Arguments.Length == 0 ? "none" : string.Join(", ", binding.Arguments.Select(argument =>
                        argument.ParameterName + " = " + argument.Source))) + ". The binding is stored in the canonical .scene file; Play uses the shared runtime.";
            }
            else if (action == "add-component")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, choose a supported component type, enter its name and reference, then Add component.");
                var typeChoice = _canonicalSelectedComponentType
                    ?? throw new GamesCanonicalException("Choose a supported component type (csharp or cui), then Add component.");
                var componentName = Input("canonical-component-name").Text?.Trim() ?? "";
                var componentReference = Input("canonical-component-reference").Text?.Trim() ?? "";
                if (componentName.Length == 0)
                    throw new GamesCanonicalException("Enter a component name (letters, digits or '_', starting with a letter or '_'), then Add component.");
                if (componentReference.Length == 0)
                    throw new GamesCanonicalException(typeChoice.Type == "cui"
                        ? "Enter an existing UI resource path under ui/ ending in .cui (for example ui/main.cui), then Add component."
                        : "Enter a C# script path under scripts/ ending in .cs (for example scripts/Spinner.cs), then Add component.");
                var added = await _canonicalStore.AddComponentAsync(root, selected.ScenePath, selected.EntityId,
                    typeChoice.Type, componentName, componentReference, token);
                message = "Added " + added.Type + " component " + added.Name + " (id " + added.Id + ") with " +
                    (added.Script ?? added.Resource ?? "") + " to entity " + selected.Name + " (id " + selected.EntityId +
                    ") in " + selected.ScenePath + ". The entity id, parent, transform and other components were preserved; " +
                    "the source is saved as canonical data; no UE6 object exists.";
                Input("canonical-component-name").Text = "";
                Input("canonical-component-reference").Text = "";
                selectComponentId = added.Id;
            }
            else if (action == "remove-component")
            {
                var selected = _canonicalSelectedEntity
                    ?? throw new GamesCanonicalException("Choose an entity in the selected scene, then choose a component on it, then Remove component.");
                var component = _canonicalSelectedComponent
                    ?? throw new GamesCanonicalException("Choose a component on the selected entity, then Remove component.");
                var updatedEntity = await _canonicalStore.RemoveComponentAsync(root, selected.ScenePath,
                    selected.EntityId, component.ComponentId, token);
                message = "Removed component " + component.Name + " (" + component.ComponentId + ", type " + component.Type +
                    ") from entity " + updatedEntity.Name + " (id " + updatedEntity.Id + ") in " + selected.ScenePath +
                    ". The entity id and all other components were preserved.";
            }
            else if (action == "import-asset")
            {
                var assetPath = Input("canonical-asset-path").Text?.Trim() ?? "";
                if (assetPath.Length == 0)
                    throw new GamesCanonicalException("Choose an asset file or type its path in the Import asset field, then choose Import asset.");
                var name = Path.GetFileNameWithoutExtension(assetPath);
                if (string.IsNullOrWhiteSpace(name)) name = "Asset";
                var asset = await _canonicalStore.ImportAssetAsync(root, assetPath, name,
                    CanonicalAssetKind(assetPath), token);
                message = "Imported " + asset.Name + " (" + asset.Kind + ") as " + asset.Path +
                    " with sha256 " + ShortDigest(asset.Sha256) + ". The original file was retained.";
                Input("canonical-asset-path").Text = "";
            }
            else if (action == "add-hud-button")
            {
                var hudButton = await _canonicalStore.AddHudButtonAsync(root, token);
                message = "Added HUD button " + hudButton.ButtonId + " (" + hudButton.ButtonText + ") in " +
                    hudButton.UiPath + "; wired Clicked to " + hudButton.TargetComponentName + "." +
                    hudButton.TargetMethod + ".";
            }
            else
            {
                message = "Regenerated the derived GFA staging from canonical files.";
            }
            _canonicalStage = await _canonicalStore.StageAsync(root, token);
            await RefreshCanonicalAsync(root, token);
            if (selectComponentId is not null) _canonicalPendingComponentId = selectComponentId;
            _canonicalNotice = message + " Staged " + _canonicalStage.Map.Length +
                " items; materialized=false (no engine object).";
            await RenderCanonicalHudAsync(token);
            Label("status", _canonicalNotice);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            _canonicalNotice = error.Message;
            Label("status", error.Message);
        }
        finally
        {
            _busy = false;
            Present();
        }
    }

    private void SelectCanonicalProperty()
    {
        _canonicalSelectedProperty = Select("canonical-properties").SelectedItem as CanonicalPropertyChoice;
        if (_canonicalSelectedProperty is { } selected)
        {
            Input("canonical-property-value").Text = CanonicalScalarText(selected.Value);
            _canonicalPropertyShown = selected;
        }
        else _canonicalPropertyShown = null;
        Enabled("canonical-set-property", _initialized && !_busy && !_retiring && !_disposed
            && _canonicalProjectRoot is not null && _canonicalSelectedProperty is not null);
    }

    private void SelectCanonicalEntity()
    {
        _canonicalSelectedEntity = Select("canonical-entities").SelectedItem as CanonicalEntityChoice;
        if (_canonicalSelectedEntity is { } selected)
        {
            Input("canonical-position-x").Text = FormatPreviewNumber(selected.X);
            Input("canonical-position-y").Text = FormatPreviewNumber(selected.Y);
            Input("canonical-position-z").Text = FormatPreviewNumber(selected.Z);
            Input("canonical-rotation-x").Text = FormatPreviewNumber(selected.RotationX);
            Input("canonical-rotation-y").Text = FormatPreviewNumber(selected.RotationY);
            Input("canonical-rotation-z").Text = FormatPreviewNumber(selected.RotationZ);
            Input("canonical-scale-x").Text = FormatPreviewNumber(selected.ScaleX);
            Input("canonical-scale-y").Text = FormatPreviewNumber(selected.ScaleY);
            Input("canonical-scale-z").Text = FormatPreviewNumber(selected.ScaleZ);
            Input("canonical-entity-name").Text = selected.Name;
            Input("canonical-prefab-name").Text = selected.Name + "Prefab";
            var parentSelect = Select("canonical-entity-parent");
            if (!ReferenceEquals(parentSelect.ItemsSource, _canonicalParentChoices))
                parentSelect.ItemsSource = _canonicalParentChoices;
            parentSelect.SelectedItem = _canonicalParentChoices.FirstOrDefault(choice => choice.ParentId == selected.ParentId)
                ?? _canonicalParentChoices.FirstOrDefault();
            _canonicalEntityShown = selected;
        }
        else
        {
            Input("canonical-prefab-name").Text = "";
            _canonicalEntityShown = null;
        }
        var canEdit = _initialized && !_busy && !_retiring && !_disposed
            && _canonicalProjectRoot is not null && _canonicalSelectedEntity is not null;
        Enabled("canonical-set-position", canEdit);
        Enabled("canonical-set-rotation", canEdit);
        Enabled("canonical-set-scale", canEdit);
        Enabled("canonical-rename-entity", canEdit);
        Enabled("canonical-reparent-entity", canEdit);
        Enabled("canonical-entity-parent", canEdit);
    }

    private static bool TryParsePreviewPosition(string? text, out double value) =>
        double.TryParse(text?.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value) && Math.Abs(value) <= 1_000_000d;

    /// <summary>Wires the TIB contract into the canonical panel's non-engine
    /// boundary check. It uses the production unqualified manifest/bridge: an
    /// unlisted call fails closed, a deferred effect is discarded by Abort and
    /// nothing is dispatched. No engine state is touched.</summary>
    private void ShowCanonicalHudPreview(bool visible)
    {
        // CUI owns IsVisible at built-in precedence and reverts raw native writes
        // through CuiPropertyPresentation, so drive it through the typed store.
        if (!CuiPropertyPresentation.Set(_canonicalHudPreview, "IsVisible", visible,
            CuiPropertyLevel.Instance, "Games canonical HUD preview", order: 2))
            _canonicalHudPreview.IsVisible = visible;
    }

    private void ReleaseCanonicalHudSessions()
    {
        if (_canonicalHudSessions.Count == 0) return;
        foreach (var session in _canonicalHudSessions.Values)
        {
            try { session.Dispose(); } catch { }
        }
        _canonicalHudSessions.Clear();
    }

    private static string CanonicalScenePreviewNote(GamesCanonicalScene? scene, string? sceneName)
    {
        if (scene is null) return "No canonical main scene loaded. Create or open a canonical project to preview its scene graph.";
        var links = scene.Entities.Count(entity => entity.Parent is not null);
        var axes = scene.Dimension == "2d" ? "X/Y" : "X/Z";
        var verticalIndex = scene.Dimension == "2d" ? 1 : 2;
        var sharedGroups = scene.Entities.GroupBy(entity =>
                (entity.Transform.Position[0], entity.Transform.Position[verticalIndex]))
            .Where(group => group.Count() > 1).ToArray();
        var wraps = sharedGroups.Any(group => group.Count() > 4);
        var sharedNote = sharedGroups.Length == 0 ? "" : " · " +
            sharedGroups.Sum(group => group.Count()) + " entities share " + sharedGroups.Length +
            " transform position" + (sharedGroups.Length == 1 ? "" : "s") +
            (wraps ? " and wrap side by side at 4 per row" : " and are offset side by side") +
            " (marked shared N/M)";
        var markerAxes = scene.Dimension == "2d" ? "marker rotation Z / scale X,Y" : "marker rotation Y / scale X,Z";
        return sceneName + " · " + scene.Dimension + " · " + scene.Entities.Length + " entities · " + links +
            " parent link" + (links == 1 ? "" : "s") + " · positions mapped " + axes + " · " + markerAxes + sharedNote +
            " into a 9to1 canonical data preview. This is not a UE6 render, engine Scene Graph object or Play session.";
    }

    /// <summary>Read-only 9to1 data preview of the canonical main scene graph:
    /// each entity appears as a box at its mapped transform position with its
    /// component list, and parent-child links are drawn between boxes. 2D maps
    /// X/Y and 3D maps X/Z (top-down). Entities sharing a transform position
    /// are offset side by side and wrap at four per row with a visible shared
    /// N/M marker, so none is hidden under another or clipped by the fixed
    /// width. The canvas height grows when wrapped rows need more space. This is
    /// not a UE6 viewport, renderer, material/lighting preview or Play session.</summary>
    private static Control BuildCanonicalScenePreview(GamesCanonicalScene? scene, string? sceneName)
    {
        if (scene is null)
        {
            return new Border
            {
                Background = new SolidColorBrush(Color.Parse("#23262D")),
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(14),
                Height = 220,
                Child = new TextBlock
                {
                    Text = "No canonical main scene loaded. Create or open a canonical project to preview its scene graph.",
                    Foreground = new SolidColorBrush(Color.Parse("#9AA4B2")),
                    TextWrapping = TextWrapping.Wrap
                }
            };
        }
        if (scene.Entities.Length == 0)
        {
            return new Border
            {
                Background = new SolidColorBrush(Color.Parse("#23262D")),
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(14),
                Height = 220,
                Child = new TextBlock
                {
                    Text = (sceneName ?? "Scene") + " · " + scene.Dimension + " · 0 entities. Add an entity to see the canonical scene graph preview.",
                    Foreground = new SolidColorBrush(Color.Parse("#9AA4B2")),
                    TextWrapping = TextWrapping.Wrap
                }
            };
        }
        const double canvasWidth = 820;
        const double nodeWidth = 190;
        const double nodeHeight = 100;
        const double nodeGap = 8;
        const double rowGap = 10;
        const double margin = 14;
        var verticalIndex = scene.Dimension == "2d" ? 1 : 2;
        var horizontal = scene.Entities.Select(entity => entity.Transform.Position[0]).ToArray();
        var vertical = scene.Entities.Select(entity => entity.Transform.Position[verticalIndex]).ToArray();
        var groups = new Dictionary<(double H, double V), List<int>>();
        for (var index = 0; index < scene.Entities.Length; index++)
        {
            var key = (horizontal[index], vertical[index]);
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups[key] = group;
            }
            group.Add(index);
        }
        var maxColumns = Math.Max(1, (int)Math.Floor((canvasWidth - 2 * margin + nodeGap) / (nodeWidth + nodeGap)));
        var levels = vertical.Distinct().OrderByDescending(value => value).ToArray();
        var levelBands = new Dictionary<double, (double Top, double Height)>();
        var totalHeight = margin * 2;
        foreach (var level in levels)
        {
            var rows = groups.Where(pair => pair.Key.V == level)
                .Max(pair => (pair.Value.Count + maxColumns - 1) / maxColumns);
            var height = rows * nodeHeight + (rows - 1) * nodeGap;
            levelBands[level] = (0, height);
            totalHeight += height;
        }
        totalHeight += rowGap * Math.Max(0, levels.Length - 1);
        var canvasHeight = Math.Max(220, totalHeight);
        var bandCursor = margin + (canvasHeight - totalHeight) / 2;
        foreach (var level in levels)
        {
            var height = levelBands[level].Height;
            levelBands[level] = (bandCursor, height);
            bandCursor += height + rowGap;
        }
        var canvas = new Avalonia.Controls.Canvas
        {
            Width = canvasWidth,
            Height = canvasHeight,
            Background = new SolidColorBrush(Color.Parse("#1B1E24")),
            ClipToBounds = true
        };
        var minH = horizontal.Min(); var maxH = horizontal.Max();
        var centers = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        var sharedOrder = new Dictionary<string, (int Index, int Count)>(StringComparer.Ordinal);
        for (var index = 0; index < scene.Entities.Length; index++)
        {
            var centerX = MapPreviewValue(horizontal[index], minH, maxH, margin + nodeWidth / 2,
                canvasWidth - margin - nodeWidth / 2);
            var group = groups[(horizontal[index], vertical[index])];
            var rows = (group.Count + maxColumns - 1) / maxColumns;
            var band = levelBands[vertical[index]];
            var groupHeight = rows * nodeHeight + (rows - 1) * nodeGap;
            var groupTop = band.Top + (band.Height - groupHeight) / 2;
            var slot = group.IndexOf(index);
            var row = slot / maxColumns;
            var column = slot % maxColumns;
            if (group.Count > 1)
            {
                var columnsInRow = Math.Min(maxColumns, group.Count - row * maxColumns);
                var totalWidth = columnsInRow * nodeWidth + (columnsInRow - 1) * nodeGap;
                var maxLeft = Math.Max(margin, canvasWidth - margin - totalWidth);
                var left = Math.Clamp(centerX - totalWidth / 2, margin, maxLeft);
                centerX = left + nodeWidth / 2 + column * (nodeWidth + nodeGap);
                sharedOrder[scene.Entities[index].Id] = (slot + 1, group.Count);
            }
            var centerY = groupTop + nodeHeight / 2 + row * (nodeHeight + nodeGap);
            centers[scene.Entities[index].Id] = (centerX, centerY);
        }
        // Connector lines are added first so node boxes paint above them.
        foreach (var entity in scene.Entities)
        {
            if (entity.Parent is null || !centers.TryGetValue(entity.Parent, out var parentCenter)
                || !centers.TryGetValue(entity.Id, out var childCenter)) continue;
            canvas.Children.Add(new Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Avalonia.Point(parentCenter.X, parentCenter.Y),
                EndPoint = new Avalonia.Point(childCenter.X, childCenter.Y),
                Stroke = new SolidColorBrush(Color.Parse("#5B8DEF")),
                StrokeThickness = 2,
                Opacity = 0.8
            });
        }
        foreach (var entity in scene.Entities)
        {
            var center = centers[entity.Id];
            var components = entity.Components.Length == 0 ? "no components" :
                string.Join(" · ", entity.Components.Select(component => component.Name + ":" + component.Type));
            (int Index, int Count)? shared = null;
            if (sharedOrder.TryGetValue(entity.Id, out var sharedMarker)) shared = sharedMarker;
            var rotationMarker = scene.Dimension == "2d" ? entity.Transform.Rotation[2] : entity.Transform.Rotation[1];
            var scaleMarkerX = Math.Clamp(entity.Transform.Scale[0], 0.35, 2.25);
            var scaleMarkerY = Math.Clamp(scene.Dimension == "2d" ? entity.Transform.Scale[1] : entity.Transform.Scale[2],
                0.35, 2.25);
            var markerTransform = new TransformGroup();
            markerTransform.Children.Add(new ScaleTransform(scaleMarkerX, scaleMarkerY));
            markerTransform.Children.Add(new RotateTransform(rotationMarker));
            var markerBar = new Border
            {
                Width = 26,
                Height = 8,
                Background = new SolidColorBrush(Color.Parse(shared is not null ? "#E5B567" :
                    entity.Parent is null ? "#7AA2F7" : "#9AA4B2")),
                CornerRadius = new Avalonia.CornerRadius(4),
                RenderTransformOrigin = Avalonia.RelativePoint.Center,
                RenderTransform = markerTransform
            };
            var markerCanvas = new Avalonia.Controls.Canvas
            {
                Width = nodeWidth - 16,
                Height = 26,
                ClipToBounds = false
            };
            Avalonia.Controls.Canvas.SetLeft(markerBar, (nodeWidth - 16 - 26) / 2);
            Avalonia.Controls.Canvas.SetTop(markerBar, 9);
            markerCanvas.Children.Add(markerBar);
            var node = new Border
            {
                Width = nodeWidth,
                Height = nodeHeight,
                Background = new SolidColorBrush(Color.Parse(shared is not null ? "#343B48" : "#2B303A")),
                BorderBrush = new SolidColorBrush(Color.Parse(shared is not null ? "#E5B567" :
                    entity.Parent is null ? "#7AA2F7" : "#4A5568")),
                BorderThickness = new Avalonia.Thickness(1),
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(8, 5),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = entity.Name, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.Bold,
                            Foreground = new SolidColorBrush(Color.Parse("#F5F7FA")),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        new TextBlock
                        {
                            Text = components, FontSize = 10,
                            Foreground = new SolidColorBrush(Color.Parse("#B8C1D1")),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        new TextBlock
                        {
                            Text = "x " + FormatPreviewNumber(entity.Transform.Position[0]) +
                                   "  y " + FormatPreviewNumber(entity.Transform.Position[1]) +
                                   "  z " + FormatPreviewNumber(entity.Transform.Position[2]) +
                                   (shared is { } marker ? " · shared " + marker.Index + "/" + marker.Count : ""),
                            FontSize = 10,
                            Foreground = new SolidColorBrush(Color.Parse(shared is not null ? "#F2D49B" : "#8FA0B8")),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        new TextBlock
                        {
                            Text = "r " + FormatPreviewNumber(entity.Transform.Rotation[0]) + " " +
                                   FormatPreviewNumber(entity.Transform.Rotation[1]) + " " +
                                   FormatPreviewNumber(entity.Transform.Rotation[2]) + " · s " +
                                   FormatPreviewNumber(entity.Transform.Scale[0]) + " " +
                                   FormatPreviewNumber(entity.Transform.Scale[1]) + " " +
                                   FormatPreviewNumber(entity.Transform.Scale[2]),
                            FontSize = 9,
                            Foreground = new SolidColorBrush(Color.Parse("#9FB0C7")),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        markerCanvas
                    }
                }
            };
            Avalonia.Controls.Canvas.SetLeft(node, center.X - nodeWidth / 2);
            Avalonia.Controls.Canvas.SetTop(node, center.Y - nodeHeight / 2);
            canvas.Children.Add(node);
        }
        return canvas;
    }

    private static double MapPreviewValue(double value, double min, double max, double low, double high)
    {
        if (max - min < 1e-6) return (low + high) / 2;
        return low + (value - min) / (max - min) * (high - low);
    }

    private static string FormatPreviewNumber(double value) =>
        value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Visible recovery action for the open project: releases live
    /// component sessions (running OnExit), then deletes the profile-owned saved
    /// runtime state for this project. Canonical files and staging are untouched;
    /// the next click starts fresh component instances.</summary>
    private void ResetCanonicalRuntimeState()
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null || _canonicalProject is not { } project) return;
        try
        {
            ReleaseCanonicalHudSessions();
            var removed = _canonicalCsharpStateStore?.ResetProjectState(project.Id) ?? 0;
            _canonicalNotice = "Reset runtime C# state for " + project.Name + ": removed " + removed +
                " saved component state file" + (removed == 1 ? "" : "s") +
                " from the profile RuntimeState folder. Canonical files and staging were not changed; the next click starts fresh component instances.";
            Label("status", _canonicalNotice);
            Present();
        }
        catch (Exception error) when (error is GamesCsharpHostException or IOException or UnauthorizedAccessException)
        {
            _canonicalNotice = "Could not reset runtime C# state: " + error.Message;
            Label("status", _canonicalNotice);
            Present();
        }
    }

    private void ClearCanonicalHudRender()
    {
        _canonicalHudPreview.Content = null;
        ShowCanonicalHudPreview(false);
        _canonicalHudRendered = null;
        ReleaseCanonicalHudSessions();
        foreach (var loader in _canonicalHudLoaders)
        {
            try { loader.Dispose(); } catch { }
        }
        _canonicalHudLoaders = [];
        _canonicalHudAssetCount = 0;
    }

    /// <summary>Renders every listed CUI HUD asset through the shared CUI runtime
    /// (one CuiControlLoader and one rendered root per listed UI asset) inside
    /// the canonical panel, stacking the roots in path order, and wires every
    /// rendered Button's own Click event to its binding's host event contract /
    /// 9to1 C# host. Invalid CUI, a missing root or a missing button disables
    /// the preview and shows the exact diagnostic with the asset path; no failure
    /// is rendered as success.</summary>
    private async Task RenderCanonicalHudAsync(CancellationToken token)
    {
        ClearCanonicalHudRender();
        if (_canonicalProjectRoot is null) return;
        IReadOnlyList<GamesCanonicalHudAsset> assets;
        try
        {
            assets = await _canonicalStore.GetHudAssetsAsync(_canonicalProjectRoot, token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _canonicalHudError = error.GetType().Name + ": " + error.Message;
            return;
        }
        _canonicalHudAssetCount = assets.Count;
        if (assets.Count == 0) return;
        var stack = new StackPanel { Spacing = 12 };
        var loaders = new List<CuiControlLoader>();
        try
        {
            var matched = new List<(Button Button, GamesCanonicalHudButton Hud)>();
            foreach (var asset in assets)
            {
                var loader = new CuiControlLoader(CreateGamesAtlasRegistry());
                loaders.Add(loader);
                var loaded = loader.LoadMarkup(asset.Markup, asset.UiPath);
                if (loaded.Root is null)
                {
                    var errors = loaded.Diagnostics.Where(diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error)
                        .Select(diagnostic => diagnostic.Message).ToArray();
                    throw new InvalidOperationException("The HUD asset " + asset.UiPath + " could not be rendered: " +
                        (errors.Length == 0 ? "the CUI loader produced no root." : string.Join("; ", errors)));
                }
                var rendered = loaded.Root.GetLogicalDescendants().Prepend(loaded.Root)
                    .Concat(loaded.Root.GetVisualDescendants().Prepend(loaded.Root)).Distinct();
                var renderedButtons = rendered.OfType<Button>().ToArray();
                foreach (var buttonHud in asset.Buttons)
                {
                    Button? button = null;
                    foreach (var candidate in renderedButtons)
                        if (candidate.Name == buttonHud.ButtonId || AutomationProperties.GetAutomationId(candidate) == buttonHud.ButtonId)
                        { button = candidate; break; }
                    if (button is null)
                        throw new InvalidOperationException("The rendered HUD asset " + asset.UiPath +
                            " has no Button with id '" + buttonHud.ButtonId + "'.");
                    if (matched.Any(item => ReferenceEquals(item.Button, button)))
                        throw new InvalidOperationException("More than one HUD binding uses rendered Button '" +
                            buttonHud.ButtonId + "' in " + asset.UiPath + ".");
                    matched.Add((button, buttonHud));
                }
                stack.Children.Add(loaded.Root);
            }
            // Each rendered CUI Button's own Click event dispatches to its
            // explicit binding's C# component. A real pointer click on the visible
            // button reaches the same handler as the panel's canonical test event,
            // but only this path is a rendered-button click.
            foreach (var (button, buttonHud) in matched)
            {
                var bound = buttonHud;
                button.Click += (_, _) => _ = ClickCanonicalHudAsync(bound, pressedRenderedButton: true);
            }
            _canonicalHudLoaders = loaders;
            _canonicalHudRendered = stack;
            _canonicalHudPreview.Content = stack;
            ShowCanonicalHudPreview(true);
            _canonicalHudError = null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            foreach (var loader in loaders)
            {
                try { loader.Dispose(); } catch { }
            }
            _canonicalHudLoaders = [];
            _canonicalHudAssetCount = 0;
            _canonicalHudRendered = null;
            ShowCanonicalHudPreview(false);
            _canonicalHudPreview.Content = null;
            _canonicalHudError = "The HUD could not be rendered: " + error.GetType().Name + ": " + error.Message;
        }
    }

    /// <summary>Sends one canonical HUD button's Clicked event through the
    /// explicit host event-wiring contract and invokes that binding's C# component
    /// method in that component's persistent 9to1 C# host session, so successive
    /// clicks on the same component reuse its instance. Each target component has
    /// its own session; the sessions are released when the project is closed,
    /// another canonical action changes the files, the HUD is re-rendered or the
    /// host call fails. pressedRenderedButton is true only when the event came
    /// from the shared CUI runtime's rendered Button; otherwise this is the
    /// panel's canonical test event for the first wired button.</summary>
    private async Task ClickCanonicalHudAsync(GamesCanonicalHudButton? binding = null, bool pressedRenderedButton = false)
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null || _action is { IsCompleted: false }) return;
        var root = _canonicalProjectRoot;
        var token = _lifetime.Token;
        _busy = true;
        Present();
        try
        {
            var hud = binding ?? _canonicalHud
                ?? (await _canonicalStore.GetHudButtonsAsync(root, token)).FirstOrDefault()
                ?? throw new GamesHudWiringException("unwired", "Add a HUD button and its event wiring first.");
            var project = await _canonicalStore.OpenProjectAsync(root, token);
            if (project.MainScene is null)
                throw new GamesHudWiringException("no_main_scene", "The canonical project has no main scene.");
            var sceneRef = project.Scenes.First(scene => scene.Id == project.MainScene);
            var scene = await _canonicalStore.OpenSceneAsync(root, sceneRef.Path, token);
            GamesCanonicalComponent? target = null;
            foreach (var entity in scene.Entities)
                foreach (var component in entity.Components)
                    if (component.Id == hud.TargetComponentId) target = component;
            if (target is null)
                throw new GamesHudWiringException("unknown_target", "The wired C# component is missing from the scene.");
            if (!_canonicalHudSessions.TryGetValue(target.Id, out var session) || session.IsDisposed)
            {
                session = new GamesCsharpComponentHost(root, _canonicalCsharpStateStore, project.Id)
                    .StartSession(target, hud.TargetMethod, token);
                _canonicalHudSessions[target.Id] = session;
            }
            var run = session.Invoke(hud.TargetMethod, token);
            var values = string.Join(", ", run.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + " = " + CanonicalScalarText(pair.Value)));
            _canonicalNotice = (pressedRenderedButton ? "Rendered HUD button clicked. " : "") +
                "HUD event " + hud.ButtonId + "." + GamesHudHostContract.ClickedEvent +
                " ran " + hud.TargetComponentName + "." + hud.TargetMethod + " in the persistent 9to1 C# host (transactional=" +
                run.Transactional.ToString().ToLowerInvariant() + ", session invocation " + run.SessionInvocations +
                ", ready=" + run.ReadyInvoked.ToString().ToLowerInvariant() +
                ", stateRestored=" + run.StateRestored.ToString().ToLowerInvariant() +
                ", stateStale=" + run.StateStale.ToString().ToLowerInvariant() + "): " +
                values + ". No UE6 engine state was touched.";
            Label("status", _canonicalNotice);
        }
        catch (Exception error) when (error is IOException or GamesCanonicalException or GamesHudWiringException
            or GamesCsharpHostException or UnauthorizedAccessException or OperationCanceledException)
        {
            ReleaseCanonicalHudSessions();
            _canonicalNotice = error.Message;
            Label("status", _canonicalNotice);
        }
        finally
        {
            _busy = false;
            Present();
        }
    }

    private void CheckCanonicalTib()
    {
        if (_busy || _retiring || _disposed || _canonicalProjectRoot is null) return;
        try
        {
            var codes = new List<string>();
            var host = _canonicalCsharp;
            var attempt = host.BeginAttempt("canonical panel boundary check");
            try { attempt.Call("9to1.csharp.engine.write", GamesTransactionPhase.InsideAttempt); }
            catch (GamesInteropException error) { codes.Add(error.Code.ToString()); }
            var effect = attempt.DeferEffect("9to1 Wave", "play click", "panel-check");
            attempt.Abort();
            _canonicalNotice = "TIB boundary check: code=" + string.Join("/", codes) +
                "; bridgeQualified=" + host.BridgeQualified.ToString().ToLowerInvariant() +
                "; manifestEntries=" + host.Manifest.Entries.Count +
                "; deferred=" + effect.Status.ToString().ToLowerInvariant() +
                "; dispatched=" + (effect.Status == GamesDeferredStatus.Dispatched).ToString().ToLowerInvariant() + ".";
            Label("status", _canonicalNotice);
            Present();
        }
        catch (Exception error) when (error is GamesInteropException or GamesCanonicalException)
        {
            _canonicalNotice = "TIB boundary check failed: " + error.Message;
            Label("status", _canonicalNotice);
            Present();
        }
    }

    private void PresentCanonical()
    {
        if (_presentingCanonical) return;
        _presentingCanonical = true;
        try
        {
            var open = _canonicalProjectRoot is not null && _canonicalProject is not null;
            if (!open)
            {
                _creationGalleryOpen = false;
                _componentDirectoryOpen = false;
                _creationGalleryHost.Content = null;
                _componentDirectoryHost.Content = null;
                _studioCapabilities = null;
                if (_ue6EditorOpen || _ue6Launch is not null || _ue6Bridge is not null) _ = CloseUe6EditorSessionAsync();
            }
            _bindings.Set("Games.CreationGallery", _creationGalleryOpen);
            _bindings.Set("Games.ComponentDirectory", _componentDirectoryOpen);
            _bindings.Set("Games.Ue6Editor", _ue6EditorOpen);
            _bindings.Set("Games.CanonicalProject", open);
            _bindings.Set("Games.CanonicalProjectList", _canonicalListings.Count > 0);
            var projectList = Select("canonical-projects");
            if (!ReferenceEquals(projectList.ItemsSource, _canonicalListings))
                projectList.ItemsSource = _canonicalListings;
            var selectedListing = _canonicalProjectRoot is null ? null :
                _canonicalListings.FirstOrDefault(listing => SameCanonicalRoot(listing.Root, _canonicalProjectRoot));
            if (!ReferenceEquals(projectList.SelectedItem, selectedListing)) projectList.SelectedItem = selectedListing;
            Label("canonical-list-notice", _canonicalListNotice);

            var ready = _initialized && !_busy && !_retiring && !_disposed;
            var propertyList = Select("canonical-properties");
            if (!open)
            {
                _canonicalSelectedProperty = null;
                propertyList.SelectedItem = null;
                Label("canonical-csharp", "");
                Label("canonical-hud", "");
                _canonicalScenePreview.Content = null;
                Label("canonical-preview-note", "");
                Label("canonical-transform-note", "");
                _canonicalScenePreviewShown = null;
                _canonicalScenePreviewShownName = null;
                _canonicalSceneChoices = [];
                _canonicalSelectedSceneId = null;
                var sceneSelect = Select("canonical-scene-select");
                if (!ReferenceEquals(sceneSelect.ItemsSource, _canonicalSceneChoices)) sceneSelect.ItemsSource = _canonicalSceneChoices;
                if (sceneSelect.SelectedItem is not null) sceneSelect.SelectedItem = null;
                Enabled("canonical-scene-select", false);
                _canonicalEntities = [];
                _canonicalSelectedEntity = null;
                _canonicalEntityShown = null;
                var entityList = Select("canonical-entities");
                if (!ReferenceEquals(entityList.ItemsSource, _canonicalEntities)) entityList.ItemsSource = _canonicalEntities;
                if (entityList.SelectedItem is not null) entityList.SelectedItem = null;
                foreach (var axis in new[] { "position", "rotation", "scale" })
                    foreach (var component in new[] { "x", "y", "z" })
                    {
                        Input("canonical-" + axis + "-" + component).Text = "";
                        Input("canonical-" + axis + "-" + component).IsReadOnly = true;
                    }
                Enabled("canonical-set-position", false);
                Enabled("canonical-set-rotation", false);
                Enabled("canonical-set-scale", false);
                Enabled("canonical-rename-entity", false);
                Enabled("canonical-save-prefab", false);
                Input("canonical-prefab-name").Text = "";
                Enabled("canonical-reparent-entity", false);
                Enabled("canonical-entity-parent", false);
                Input("canonical-entity-name").Text = "";
                Input("canonical-entity-name").IsReadOnly = true;
                var hierarchyParent = Select("canonical-entity-parent");
                if (!ReferenceEquals(hierarchyParent.ItemsSource, _canonicalParentChoices)) hierarchyParent.ItemsSource = _canonicalParentChoices;
                if (hierarchyParent.SelectedItem is not null) hierarchyParent.SelectedItem = null;
                Label("canonical-hierarchy-note", "");
                var closedComponentList = Select("canonical-components");
                _canonicalComponentChoices = [];
                _canonicalComponentChoicesEntity = null;
                _canonicalSelectedComponent = null;
                if (!ReferenceEquals(closedComponentList.ItemsSource, _canonicalComponentChoices)) closedComponentList.ItemsSource = _canonicalComponentChoices;
                if (closedComponentList.SelectedItem is not null) closedComponentList.SelectedItem = null;
                Enabled("canonical-components", false);
                Enabled("canonical-remove-component", false);
                Label("canonical-components-note", "");
                var closedComponentType = Select("canonical-component-type");
                if (!ReferenceEquals(closedComponentType.ItemsSource, _canonicalComponentTypes))
                    closedComponentType.ItemsSource = _canonicalComponentTypes;
                if (closedComponentType.SelectedItem is not null) closedComponentType.SelectedItem = null;
                _canonicalSelectedComponentType = null;
                _canonicalPendingComponentId = null;
                Enabled("canonical-component-type", false);
                Input("canonical-component-name").Text = "";
                Input("canonical-component-name").IsReadOnly = true;
                Input("canonical-component-reference").Text = "";
                Input("canonical-component-reference").IsReadOnly = true;
                Enabled("canonical-add-component", false);
                Label("canonical-add-component-note", "");
                ShowCanonicalHudPreview(false);
                Enabled("canonical-add-entity", false);
                Enabled("canonical-attach", false);
                Enabled("canonical-stage-again", false);
                Enabled("canonical-set-property", false);
                Enabled("canonical-choose-asset", false);
                Enabled("canonical-import-asset", false);
                Enabled("canonical-add-hud", false);
                Enabled("canonical-click-hud", false);
                Enabled("canonical-reset-state", false);
                Enabled("canonical-check-tib", false);
                Enabled("canonical-close", false);
                Input("canonical-asset-path").IsReadOnly = true;
                return;
            }
            var project = _canonicalProject!;
            Label("canonical-name", project.Name + " · " + project.Id);
            Label("canonical-path", _canonicalProjectRoot!);
            Label("canonical-scenes", "Scenes " + project.Scenes.Length + " (" +
                string.Join(", ", project.Scenes.Select(scene => scene.Name + " · " + scene.Dimension)) +
                ") · entities " + _canonicalEntityCount + " · C# components " + _canonicalComponentCount +
                " · assets " + project.Assets.Length);
            Label("canonical-stage", _canonicalStage is { } stage
                ? "Staging " + stage.Map.Length + " items · digest " + ShortDigest(stage.CanonicalDigest) +
                  " · materialized false · no UE6 editor object exists"
                : "Staging has not been written.");
            Label("canonical-notice", _canonicalNotice);
            var canonicalSceneSelect = Select("canonical-scene-select");
            if (!ReferenceEquals(canonicalSceneSelect.ItemsSource, _canonicalSceneChoices))
                canonicalSceneSelect.ItemsSource = _canonicalSceneChoices;
            var selectedSceneChoice = _canonicalSceneChoices.FirstOrDefault(choice => choice.Id == _canonicalSelectedSceneId);
            if (!ReferenceEquals(canonicalSceneSelect.SelectedItem, selectedSceneChoice))
                canonicalSceneSelect.SelectedItem = selectedSceneChoice;
            Enabled("canonical-scene-select", ready);
            if (!ReferenceEquals(_canonicalPreviewScene, _canonicalScenePreviewShown)
                || !string.Equals(_canonicalPreviewSceneName, _canonicalScenePreviewShownName, StringComparison.Ordinal))
            {
                _canonicalScenePreview.Content = BuildCanonicalScenePreview(_canonicalPreviewScene, _canonicalPreviewSceneName);
                Label("canonical-preview-note", CanonicalScenePreviewNote(_canonicalPreviewScene, _canonicalPreviewSceneName));
                _canonicalScenePreviewShown = _canonicalPreviewScene;
                _canonicalScenePreviewShownName = _canonicalPreviewSceneName;
            }
            var canonicalEntityList = Select("canonical-entities");
            if (!ReferenceEquals(canonicalEntityList.ItemsSource, _canonicalEntities))
                canonicalEntityList.ItemsSource = _canonicalEntities;
            if (_canonicalSelectedEntity is not null &&
                !_canonicalEntities.Any(choice => choice.EntityId == _canonicalSelectedEntity.EntityId
                    && choice.ScenePath == _canonicalSelectedEntity.ScenePath))
            {
                _canonicalSelectedEntity = null;
                _canonicalEntityShown = null;
            }
            if (!ReferenceEquals(canonicalEntityList.SelectedItem, _canonicalSelectedEntity))
                canonicalEntityList.SelectedItem = _canonicalSelectedEntity;
            var hierarchySelect = Select("canonical-entity-parent");
            if (!ReferenceEquals(hierarchySelect.ItemsSource, _canonicalParentChoices))
                hierarchySelect.ItemsSource = _canonicalParentChoices;
            if (!ReferenceEquals(_canonicalSelectedEntity, _canonicalEntityShown))
            {
                if (_canonicalSelectedEntity is { } chosenEntity)
                {
                    Input("canonical-position-x").Text = FormatPreviewNumber(chosenEntity.X);
                    Input("canonical-position-y").Text = FormatPreviewNumber(chosenEntity.Y);
                    Input("canonical-position-z").Text = FormatPreviewNumber(chosenEntity.Z);
                    Input("canonical-rotation-x").Text = FormatPreviewNumber(chosenEntity.RotationX);
                    Input("canonical-rotation-y").Text = FormatPreviewNumber(chosenEntity.RotationY);
                    Input("canonical-rotation-z").Text = FormatPreviewNumber(chosenEntity.RotationZ);
                    Input("canonical-scale-x").Text = FormatPreviewNumber(chosenEntity.ScaleX);
                    Input("canonical-scale-y").Text = FormatPreviewNumber(chosenEntity.ScaleY);
                    Input("canonical-scale-z").Text = FormatPreviewNumber(chosenEntity.ScaleZ);
                    Input("canonical-entity-name").Text = chosenEntity.Name;
                    Input("canonical-prefab-name").Text = chosenEntity.Name + "Prefab";
                    hierarchySelect.SelectedItem = _canonicalParentChoices.FirstOrDefault(choice => choice.ParentId == chosenEntity.ParentId)
                        ?? _canonicalParentChoices.FirstOrDefault();
                }
                else
                {
                    foreach (var axis in new[] { "position", "rotation", "scale" })
                        foreach (var component in new[] { "x", "y", "z" })
                            Input("canonical-" + axis + "-" + component).Text = "";
                    Input("canonical-entity-name").Text = "";
                    Input("canonical-prefab-name").Text = "";
                    hierarchySelect.SelectedItem = null;
                }
                _canonicalEntityShown = _canonicalSelectedEntity;
            }
            foreach (var axis in new[] { "position", "rotation", "scale" })
                foreach (var component in new[] { "x", "y", "z" })
                    Input("canonical-" + axis + "-" + component).IsReadOnly = !ready;
            Input("canonical-entity-name").IsReadOnly = !ready;
            var componentList = Select("canonical-components");
            if (!ReferenceEquals(_canonicalComponentChoicesEntity, _canonicalSelectedEntity))
            {
                var previousComponentId = _canonicalPendingComponentId ?? _canonicalSelectedComponent?.ComponentId;
                _canonicalComponentChoices = BuildCanonicalComponentChoices(_canonicalSelectedEntity);
                _canonicalComponentChoicesEntity = _canonicalSelectedEntity;
                _canonicalPendingComponentId = null;
                _canonicalSelectedComponent = previousComponentId is null ? null :
                    _canonicalComponentChoices.FirstOrDefault(component => component.ComponentId == previousComponentId);
            }
            if (!ReferenceEquals(componentList.ItemsSource, _canonicalComponentChoices))
                componentList.ItemsSource = _canonicalComponentChoices;
            if (!ReferenceEquals(componentList.SelectedItem, _canonicalSelectedComponent))
                componentList.SelectedItem = _canonicalSelectedComponent;
            Enabled("canonical-components", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-remove-component", ready && _canonicalSelectedComponent is not null);
            Label("canonical-components-note", _canonicalSelectedComponent is { } inspectedComponent
                ? "Component " + inspectedComponent.Name + " · id " + inspectedComponent.ComponentId + " · type " +
                  inspectedComponent.Type + (inspectedComponent.Reference is null ? "" : " · " + inspectedComponent.Reference) +
                  (inspectedComponent.PropertyCount > 0 ? " · " + inspectedComponent.PropertyCount + " exposed properties" : "") +
                  (inspectedComponent.BindingCount > 0 ? " · " + inspectedComponent.BindingCount + " HUD bindings" : "") +
                  " on " + inspectedComponent.EntityName + " in " + inspectedComponent.ScenePath +
                  ". Remove component deletes only this component from the canonical .scene file; the entity id and other components are preserved; materialized=false and no UE6 object exists."
                : _canonicalSelectedEntity is null
                    ? "Choose an entity to inspect its components."
                    : _canonicalComponentChoices.Count == 0
                        ? "Selected entity has no components. Add component adds one to this entity."
                        : "Choose a component on the selected entity to inspect or remove it. HUD-bound targets are refused while referenced.");
            // Typed event binding inspector for the selected shared Scene Graph component.
            var bindingList = Select("canonical-bindings");
            GamesCanonicalComponent? selectedSharedComponent = null;
            if (_canonicalSelectedEntity is { } bindingEntity && _canonicalSelectedComponent is { Type: "component" } bindingChoice)
                selectedSharedComponent = _canonicalPreviewScene?.Entities.FirstOrDefault(entity => entity.Id == bindingEntity.EntityId)?
                    .Components.FirstOrDefault(component => component.Id == bindingChoice.ComponentId);
            if (selectedSharedComponent is not null && _canonicalSelectedEntity is { } bindingOwner)
            {
                var sourceDefinition = _canonicalSharedRegistry.Resolve(selectedSharedComponent.Definition ?? "", selectedSharedComponent.DefinitionVersion);
                _canonicalBindingEvents = sourceDefinition?.Events.Select(item => new CanonicalBindingEventChoice(item.Name, item.Summary)).ToList() ?? [];
                var entityComponents = _canonicalPreviewScene?.Entities.FirstOrDefault(entity => entity.Id == bindingOwner.EntityId)?.Components ?? [];
                _canonicalBindingRows = (selectedSharedComponent.EventBindings ?? []).Select(binding =>
                {
                    var target = entityComponents.FirstOrDefault(component => component.Id == binding.TargetComponentId);
                    return new CanonicalBindingRow(binding.Id, binding.SourceEvent + " → " + (target?.Name ?? binding.TargetComponentId) + "." + binding.TargetMethod +
                        (binding.Arguments.Length == 0 ? "" : "(" + string.Join(", ", binding.Arguments.Select(argument => argument.ParameterName + " = " + argument.Source)) + ")"));
                }).ToList();
                _canonicalBindingTargets = entityComponents.Where(component => component.Type == "component"
                    && !string.Equals(component.Id, selectedSharedComponent.Id, StringComparison.Ordinal))
                    .Select(component =>
                    {
                        var targetDefinition = _canonicalSharedRegistry.Resolve(component.Definition ?? "", component.DefinitionVersion);
                        return new CanonicalBindingTargetChoice(component.Id, component.Name, targetDefinition?.Id ?? component.Definition ?? "");
                    }).ToList();
                _canonicalSelectedBindingRow = _canonicalSelectedBindingRow is null ? null
                    : _canonicalBindingRows.FirstOrDefault(row => row.BindingId == _canonicalSelectedBindingRow.BindingId);
                _canonicalSelectedBindingEvent = _canonicalBindingEvents.FirstOrDefault(choice => choice.Event == _canonicalSelectedBindingEvent?.Event);
                _canonicalSelectedBindingTarget = _canonicalBindingTargets.FirstOrDefault(choice => choice.ComponentId == _canonicalSelectedBindingTarget?.ComponentId)
                    ?? _canonicalBindingTargets.FirstOrDefault();
                var targetDef = _canonicalSelectedBindingTarget is null ? null : _canonicalSharedRegistry.Resolve(_canonicalSelectedBindingTarget.DefinitionId);
                _canonicalBindingMethods = targetDef?.Methods.Select(item => new CanonicalBindingMethodChoice(item.Name, item.Summary)).ToList() ?? [];
                _canonicalSelectedBindingMethod = _canonicalBindingMethods.FirstOrDefault(choice => choice.Method == _canonicalSelectedBindingMethod?.Method)
                    ?? _canonicalBindingMethods.FirstOrDefault();
                var eventSelect = Select("canonical-binding-event");
                if (!ReferenceEquals(eventSelect.ItemsSource, _canonicalBindingEvents)) eventSelect.ItemsSource = _canonicalBindingEvents;
                if (!ReferenceEquals(eventSelect.SelectedItem, _canonicalSelectedBindingEvent)) eventSelect.SelectedItem = _canonicalSelectedBindingEvent;
                var targetSelect = Select("canonical-binding-target");
                if (!ReferenceEquals(targetSelect.ItemsSource, _canonicalBindingTargets)) targetSelect.ItemsSource = _canonicalBindingTargets;
                if (!ReferenceEquals(targetSelect.SelectedItem, _canonicalSelectedBindingTarget)) targetSelect.SelectedItem = _canonicalSelectedBindingTarget;
                var methodSelect = Select("canonical-binding-method");
                if (!ReferenceEquals(methodSelect.ItemsSource, _canonicalBindingMethods)) methodSelect.ItemsSource = _canonicalBindingMethods;
                if (!ReferenceEquals(methodSelect.SelectedItem, _canonicalSelectedBindingMethod)) methodSelect.SelectedItem = _canonicalSelectedBindingMethod;
                var canBind = ready && _canonicalBindingEvents.Count > 0 && _canonicalBindingTargets.Count > 0 && _canonicalBindingMethods.Count > 0;
                Enabled("canonical-binding-event", ready && _canonicalBindingEvents.Count > 0);
                Enabled("canonical-binding-target", ready && _canonicalBindingTargets.Count > 0);
                Enabled("canonical-binding-method", ready && _canonicalBindingMethods.Count > 0);
                Enabled("canonical-add-binding", canBind);
                Label("canonical-bindings-note", "Typed bindings connect " + selectedSharedComponent.Name + " events to methods on other shared components of " +
                    bindingOwner.Name + ". Arguments map automatically from matching event payload fields, with configured defaults for optional parameters. " +
                    "Bindings persist in the canonical .scene and are validated by the shared Scene Graph planner; " +
                    (_canonicalBindingTargets.Count == 0 ? "add another shared component to this entity to bind a target." : "select an event, target and method, then Add binding."));
            }
            else
            {
                _canonicalBindingRows = [];
                _canonicalSelectedBindingRow = null;
                _canonicalBindingEvents = [];
                _canonicalBindingTargets = [];
                _canonicalBindingMethods = [];
                _canonicalSelectedBindingEvent = null;
                _canonicalSelectedBindingTarget = null;
                _canonicalSelectedBindingMethod = null;
                Select("canonical-binding-event").ItemsSource = _canonicalBindingEvents;
                Select("canonical-binding-target").ItemsSource = _canonicalBindingTargets;
                Select("canonical-binding-method").ItemsSource = _canonicalBindingMethods;
                Select("canonical-binding-event").SelectedItem = null;
                Select("canonical-binding-target").SelectedItem = null;
                Select("canonical-binding-method").SelectedItem = null;
                Enabled("canonical-binding-event", false);
                Enabled("canonical-binding-target", false);
                Enabled("canonical-binding-method", false);
                Enabled("canonical-add-binding", false);
                Label("canonical-bindings-note", "Choose a shared Scene Graph component on the selected entity to inspect and add typed event bindings. " +
                    "C# and CUI components use their own wiring contracts.");
            }
            if (!ReferenceEquals(bindingList.ItemsSource, _canonicalBindingRows)) bindingList.ItemsSource = _canonicalBindingRows;
            if (!ReferenceEquals(bindingList.SelectedItem, _canonicalSelectedBindingRow)) bindingList.SelectedItem = _canonicalSelectedBindingRow;
            Enabled("canonical-bindings", _canonicalBindingRows.Count > 0);
            Enabled("canonical-remove-binding", ready && _canonicalSelectedBindingRow is not null);
            Enabled("canonical-create-visual-graph", ready && _canonicalSelectedEntity is not null);
            var componentTypeSelect = Select("canonical-component-type");
            if (!ReferenceEquals(componentTypeSelect.ItemsSource, _canonicalComponentTypes))
                componentTypeSelect.ItemsSource = _canonicalComponentTypes;
            var chosenComponentType = _canonicalComponentTypes.FirstOrDefault(choice =>
                    string.Equals(choice.Type, _canonicalSelectedComponentType?.Type, StringComparison.Ordinal))
                ?? _canonicalComponentTypes[0];
            if (!ReferenceEquals(componentTypeSelect.SelectedItem, chosenComponentType))
                componentTypeSelect.SelectedItem = chosenComponentType;
            _canonicalSelectedComponentType = chosenComponentType;
            var canAddComponent = ready && _canonicalSelectedEntity is not null;
            Enabled("canonical-component-type", canAddComponent);
            Input("canonical-component-name").IsReadOnly = !canAddComponent;
            Input("canonical-component-reference").IsReadOnly = !canAddComponent;
            Enabled("canonical-add-component", canAddComponent);
            Label("canonical-add-component-note", _canonicalSelectedEntity is { } addTarget
                ? "Adds one " + chosenComponentType.Type + " component to " + addTarget.Name + " (id " + addTarget.EntityId +
                  ") in " + addTarget.ScenePath + ". " +
                  (chosenComponentType.Type == "cui"
                      ? "Reference must be an existing UI asset listed in project.9to1game (for example ui/main.cui)."
                      : "Reference is a scripts/… .cs path; an existing script is reused and a missing one gets a starter template with OnSpinClicked.") +
                  " The new component gets its own stable id; the entity id, parent, transform and other components stay unchanged; materialized=false and no UE6 object exists."
                : "Choose an entity to add a supported component (csharp or cui) to it.");
            Label("canonical-hierarchy-note", _canonicalSelectedEntity is { } hierarchyChosen
                ? "Selected " + hierarchyChosen.Name + " · id " + hierarchyChosen.EntityId + " · parent " +
                  (hierarchyChosen.ParentId is null ? "none (scene root)" :
                      hierarchyChosen.ParentName + " (id " + hierarchyChosen.ParentId + ")") +
                  ". Rename keeps this canonical id; Set parent only within " + hierarchyChosen.ScenePath +
                  "; both write only the canonical .scene file; materialized=false and no UE6 object exists."
                : _canonicalEntities.Count == 0
                    ? "No entities in this scene. Add entity creates one."
                    : "Choose an entity to rename it or change its parent within this scene. Canonical ids stay stable.");
            Label("canonical-transform-note", _canonicalSelectedEntity is { } chosen
                ? "Editing " + chosen.Name + " in " + chosen.ScenePath + ": position x " +
                  FormatPreviewNumber(chosen.X) + " y " + FormatPreviewNumber(chosen.Y) + " z " + FormatPreviewNumber(chosen.Z) +
                  " · rotation x " + FormatPreviewNumber(chosen.RotationX) + " y " + FormatPreviewNumber(chosen.RotationY) +
                  " z " + FormatPreviewNumber(chosen.RotationZ) + " · scale x " + FormatPreviewNumber(chosen.ScaleX) +
                  " y " + FormatPreviewNumber(chosen.ScaleY) + " z " + FormatPreviewNumber(chosen.ScaleZ) +
                  ". Position/rotation/scale buttons write only the canonical .scene file; materialized=false and no UE6 object exists."
                : _canonicalEntities.Count == 0
                    ? "No entities in the main scene. Add entity creates one."
                    : "Choose an entity to edit its canonical position, rotation and scale. The scene preview maps position from the .scene file.");
            // Show only the editable configuration properties of the component selected in the
            // Inspector list. Listing every property from every scene made the list long and made
            // it impossible to tell which component an edit would target.
            var visibleProperties = _canonicalSelectedComponent is { } propertyOwnerComponent
                ? _canonicalProperties.Where(choice =>
                    string.Equals(choice.ScenePath, propertyOwnerComponent.ScenePath, StringComparison.Ordinal) &&
                    string.Equals(choice.EntityId, propertyOwnerComponent.EntityId, StringComparison.Ordinal) &&
                    string.Equals(choice.ComponentId, propertyOwnerComponent.ComponentId, StringComparison.Ordinal)).ToList()
                : [];
            if (!SameCanonicalProperties(_canonicalPropertiesShown, visibleProperties))
            {
                _canonicalPropertiesShown = visibleProperties;
                propertyList.ItemsSource = visibleProperties;
                if (_canonicalSelectedProperty is not null && !visibleProperties.Any(choice =>
                        string.Equals(choice.ScenePath, _canonicalSelectedProperty.ScenePath, StringComparison.Ordinal) &&
                        string.Equals(choice.EntityId, _canonicalSelectedProperty.EntityId, StringComparison.Ordinal) &&
                        string.Equals(choice.ComponentId, _canonicalSelectedProperty.ComponentId, StringComparison.Ordinal) &&
                        string.Equals(choice.Key, _canonicalSelectedProperty.Key, StringComparison.Ordinal)))
                    _canonicalSelectedProperty = null;
                propertyList.SelectedItem = _canonicalSelectedProperty;
            }
            if (_canonicalSelectedProperty is not null &&
                !_canonicalPropertiesShown.Any(choice => ReferenceEquals(choice, _canonicalSelectedProperty)
                    || (string.Equals(choice.ScenePath, _canonicalSelectedProperty.ScenePath, StringComparison.Ordinal) &&
                        string.Equals(choice.EntityId, _canonicalSelectedProperty.EntityId, StringComparison.Ordinal) &&
                        string.Equals(choice.ComponentId, _canonicalSelectedProperty.ComponentId, StringComparison.Ordinal) &&
                        string.Equals(choice.Key, _canonicalSelectedProperty.Key, StringComparison.Ordinal))))
                _canonicalSelectedProperty = null;
            if (!ReferenceEquals(propertyList.SelectedItem, _canonicalSelectedProperty))
                propertyList.SelectedItem = _canonicalSelectedProperty;
            Input("canonical-property-value").IsReadOnly = !(ready && _canonicalSelectedProperty is not null);
            // Populate the value field only when the selected property object
            // changed, never on an unrelated Present: a Present caused by focus
            // or layout must not overwrite the owner's typed value.
            if (!ReferenceEquals(_canonicalSelectedProperty, _canonicalPropertyShown))
            {
                Input("canonical-property-value").Text = _canonicalSelectedProperty is { } property
                    ? CanonicalScalarText(property.Value) : "";
                _canonicalPropertyShown = _canonicalSelectedProperty;
            }
            Label("canonical-csharp", "C# gameplay bridge: not qualified (TIB-05). " +
                "Engine writes and deferred effects fail closed. Panel edits change canonical files only.");
            var hudUiAssets = _canonicalHudButtons.Select(item => item.UiPath).Distinct(StringComparer.Ordinal).Count();
            Label("canonical-hud", _canonicalHudError is { } hudError
                ? "HUD wiring/rendering error: " + hudError
                : _canonicalHud is { } hud
                    ? "HUD button " + hud.ButtonId + " (" + hud.ButtonText + ") in " + hud.UiPath + ": " +
                      hud.ButtonId + ".Clicked → " + hud.TargetComponentName + "." + hud.TargetMethod +
                      (_canonicalHudButtons.Length > 1
                          ? " (+" + (_canonicalHudButtons.Length - 1) + " more wired button" +
                            (_canonicalHudButtons.Length > 2 ? "s" : "") + ")"
                          : "") +
                      (hudUiAssets > 1 ? " across " + hudUiAssets + " UI assets" : "") +
                      ". Wiring resolved; click a rendered button or Click HUD button for " + hud.ButtonId +
                      "; each target component has its own persistent 9to1 C# session."
                    : _canonicalHudAssetCount > 0
                        ? "HUD rendered (" + _canonicalHudAssetCount + " UI asset" +
                          (_canonicalHudAssetCount == 1 ? "" : "s") +
                          ") with no wired button events. Add HUD button creates ui/main.cui, a C# handler and explicit Clicked wiring."
                        : "No HUD button yet. Add HUD button creates ui/main.cui, a C# handler and the explicit Clicked wiring.");
            ShowCanonicalHudPreview(_canonicalHudRendered is not null);
            Enabled("canonical-add-entity", ready);
            Enabled("canonical-attach", ready);
            Enabled("canonical-stage-again", ready);
            Enabled("canonical-set-property", ready && _canonicalSelectedProperty is not null);
            Enabled("canonical-set-position", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-set-rotation", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-set-scale", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-rename-entity", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-reparent-entity", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-save-prefab", ready && _canonicalSelectedEntity is not null);
            Input("canonical-prefab-name").IsReadOnly = !(ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-entity-parent", ready && _canonicalSelectedEntity is not null);
            Enabled("canonical-choose-asset", ready);
            Enabled("canonical-import-asset", ready);
            Input("canonical-asset-path").IsReadOnly = !ready;
            Enabled("canonical-add-hud", ready);
            Enabled("canonical-click-hud", ready && _canonicalHudButtons.Length > 0 && _canonicalHudError is null);
            Enabled("canonical-reset-state", ready);
            Enabled("canonical-check-tib", ready);
            Enabled("canonical-close", ready);
        }
        finally { _presentingCanonical = false; }
    }

    private static string CanonicalAssetKind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".tga" or ".gif" or ".tif" or ".tiff" or ".hdr" or ".exr" => "texture",
        ".glb" or ".gltf" or ".fbx" or ".obj" or ".dae" or ".usd" or ".usdz" => "mesh",
        ".wav" or ".mp3" or ".ogg" or ".flac" or ".aiff" or ".m4a" => "audio",
        ".mat" or ".mtl" => "material",
        _ => "asset"
    };

    private static string CanonicalScalarText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        _ => value.GetRawText()
    };

    private static JsonElement ParseCanonicalScalar(string? raw)
    {
        var text = raw?.Trim() ?? "";
        if (text.Length == 0) throw new GamesCanonicalException("Enter a value for the selected property.");
        if (text.Length > GamesCanonicalFormat.MaximumPropertyValueBytes)
            throw new GamesCanonicalException("The property value is too long.");
        try
        {
            var parsed = JsonSerializer.Deserialize<JsonElement>(text);
            if (parsed.ValueKind is JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Object or JsonValueKind.Array) return parsed;
            throw new GamesCanonicalException("Property values accept JSON text, numbers, booleans, arrays or objects.");
        }
        catch (JsonException)
        {
            // Unquoted plain text is the human-friendly path; a numeric or
            // boolean-looking value above already parsed as its typed scalar.
            return JsonSerializer.SerializeToElement(text);
        }
    }

    private static string ShortDigest(string digest) => digest.Length > 12 ? digest[..12] : digest;
}
