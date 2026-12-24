using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.SceneGraph;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>The Component and Feature Directory replaces the traditional plugin
/// browser with a capability library backed by the shared Scene Graph registry. One
/// metadata source powers tiles, details, API documentation, dependency state and
/// project-level enablement.</summary>
internal sealed partial class GamesWorkspacePage
{
    private bool _componentDirectoryOpen;

    private void OpenComponentDirectory()
    {
        if (_canonicalProjectRoot is null || _canonicalProject is null || _busy || _retiring || _disposed) return;
        _creationGalleryOpen = false;
        _creationGalleryHost.Content = null;
        _componentDirectoryOpen = true;
        _directoryTab = "components";
        _directoryCategory = "all";
        _directorySearch = "";
        _directorySelectedId = null;
        _directoryNotice = "";
        _studioCapabilities = TryLoadStudioCapabilities();
        BuildComponentDirectory();
        Present();
    }

    private void CloseComponentDirectory()
    {
        _componentDirectoryOpen = false;
        _componentDirectoryHost.Content = null;
        _directoryNotice = "";
        Present();
    }

    private void BuildComponentDirectory()
    {
        if (!_componentDirectoryOpen) { _componentDirectoryHost.Content = null; return; }
        var root = StudioSurface(BuildDirectorySurface(), new Thickness(0), 20);
        root.BorderThickness = new Thickness(1);
        root.HorizontalAlignment = HorizontalAlignment.Stretch;
        root.VerticalAlignment = VerticalAlignment.Stretch;
        root.BoxShadow = new BoxShadows(new BoxShadow { Blur = 42, OffsetY = 18, Color = Color.FromArgb(120, 0, 0, 0) });
        root.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            CloseComponentDirectory();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _componentDirectoryHost.Content = root;
    }

    private Control BuildDirectorySurface()
    {
        var registry = SceneGraphBuiltInCatalog.CreateRegistry();
        var capabilities = _studioCapabilities ??= TryLoadStudioCapabilities();
        var enabledFeatures = capabilities?.EnabledFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enabledComponents = capabilities?.EnabledComponents.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var search = _directorySearch.Trim();
        var available = registry.Providers;

        var components = registry.List(includeHidden: false).Where(definition =>
            search.Length == 0 || DirectoryMatchesComponent(definition, search)).ToArray();
        var features = registry.Features.Where(feature => !feature.Hidden).Where(feature =>
            search.Length == 0 || DirectoryMatchesFeature(feature, search)).ToArray();
        var categories = _directoryTab == "components"
            ? SceneGraphComponentCategories.All.Where(category => !category.Hidden && components.Any(definition => definition.Category == category.Id))
                .Select(category => (category.Id, category.DisplayName)).ToArray()
            : features.Select(feature => feature.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(category => category, StringComparer.OrdinalIgnoreCase)
                .Select(category => (category, category)).ToArray();
        if (_directoryCategory != "all" && categories.All(category => category.Item1 != _directoryCategory))
            _directoryCategory = "all";
        var visibleComponents = _directoryCategory == "all" ? components
            : components.Where(definition => definition.Category == _directoryCategory).ToArray();
        var visibleFeatures = _directoryCategory == "all" ? features
            : features.Where(feature => string.Equals(feature.Category, _directoryCategory, StringComparison.OrdinalIgnoreCase)).ToArray();

        var headerStack = new StackPanel { Spacing = 10 };
        var headingGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleArea = new StackPanel { Spacing = 3 };
        titleArea.Children.Add(StudioText("Project capabilities", 12, FontWeight.SemiBold, "CuiTextSoftBrush", false));
        titleArea.Children.Add(StudioText("Component & Feature Directory", 22, FontWeight.Bold, "CuiTextBrush"));
        titleArea.Children.Add(StudioText("Discover reusable capabilities, inspect their API and enable what this project needs. Enabling a component makes it available; attaching it to an entity is a separate operation.", 13, FontWeight.Normal, "CuiTextSoftBrush", true, maxWidth: 780));
        headingGrid.Children.Add(titleArea);
        var headerActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        headerActions.Children.Add(StudioInput("Search directory", _directorySearch, value =>
        {
            _directorySearch = value;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_componentDirectoryOpen) return;
                BuildComponentDirectory();
                FocusDirectorySearch();
            }, Avalonia.Threading.DispatcherPriority.Background);
        }, width: 270));
        headerActions.Children.Add(StudioButton("Close", false, CloseComponentDirectory, "close", compact: true));
        Grid.SetColumn(headerActions, 1);
        headingGrid.Children.Add(headerActions);
        headerStack.Children.Add(headingGrid);

        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tabRow.Children.Add(DirectoryChip("Components", _directoryTab == "components", () => { _directoryTab = "components"; _directoryCategory = "all"; _directorySelectedId = null; _directoryNotice = ""; BuildComponentDirectory(); }));
        tabRow.Children.Add(DirectoryChip("Features", _directoryTab == "features", () => { _directoryTab = "features"; _directoryCategory = "all"; _directorySelectedId = null; _directoryNotice = ""; BuildComponentDirectory(); }));
        var countText = _directoryTab == "components"
            ? components.Length + " components · " + enabledComponents.Count + " enabled for this project"
            : features.Length + " features · " + enabledFeatures.Count + " enabled for this project";
        var count = StudioText(countText, 12.5, FontWeight.Medium, "CuiTextSoftBrush", false, new Thickness(10, 0, 0, 0));
        tabRow.Children.Add(count);
        headerStack.Children.Add(tabRow);

        var categoryRow = new WrapPanel { Orientation = Orientation.Horizontal };
        categoryRow.Children.Add(DirectoryChip("All", _directoryCategory == "all", () => { _directoryCategory = "all"; BuildComponentDirectory(); }));
        foreach (var (id, label) in categories)
        {
            var categoryId = id;
            var chip = DirectoryChip(label, string.Equals(_directoryCategory, categoryId, StringComparison.OrdinalIgnoreCase), () =>
            {
                _directoryCategory = categoryId;
                BuildComponentDirectory();
            });
            chip.Margin = new Thickness(0, 0, 6, 6);
            categoryRow.Children.Add(chip);
        }
        headerStack.Children.Add(categoryRow);
        if (!string.IsNullOrWhiteSpace(_directoryNotice))
        {
            var notice = StudioSurface(StudioText(_directoryNotice, 12.5, FontWeight.SemiBold, "CuiTextBrush", true), new Thickness(10, 6), 9, accent: true);
            headerStack.Children.Add(notice);
        }
        var headerFrame = new Border { Child = headerStack, Padding = new Thickness(22, 18, 22, 10) };
        BindStudioBrush(headerFrame, Border.BorderBrushProperty, "CuiLineBrush");
        headerFrame.BorderThickness = new Thickness(0, 0, 0, 1);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("4*,3*"), Margin = new Thickness(22, 14, 22, 20), ColumnSpacing = 16 };
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        if (_directoryTab == "components")
        {
            foreach (var definition in visibleComponents.OrderBy(definition => SceneGraphComponentCategories.Find(definition.Category)?.Order ?? 999).ThenBy(definition => definition.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var id = definition.Id;
                var isEnabled = enabledComponents.Contains(definition.Id);
                var categoryName = SceneGraphComponentCategories.Find(definition.Category)?.DisplayName ?? definition.Category;
                var card = StudioCard(definition.DisplayName, definition.Summary, definition.IconKey,
                    string.Equals(_directorySelectedId, definition.Id, StringComparison.Ordinal),
                    () => { _directorySelectedId = id; _directoryNotice = ""; BuildComponentDirectory(); FocusSelectedDirectoryTile(); },
                    width: 285, badge: (isEnabled ? "Enabled" : "Available") + " · " + categoryName);
                card.Margin = new Thickness(0, 0, 10, 10);
                wrap.Children.Add(card);
            }
            if (visibleComponents.Length == 0)
                wrap.Children.Add(StudioText("No components match this search or category. Clear the search or choose All.", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        }
        else
        {
            foreach (var feature in visibleFeatures.OrderBy(feature => feature.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var id = feature.Id;
                var isEnabled = enabledFeatures.Contains(feature.Id);
                var card = StudioCard(feature.DisplayName, feature.Summary, feature.IconKey,
                    string.Equals(_directorySelectedId, feature.Id, StringComparison.Ordinal),
                    () => { _directorySelectedId = id; _directoryNotice = ""; BuildComponentDirectory(); FocusSelectedDirectoryTile(); },
                    width: 285, badge: isEnabled ? "Enabled · " + feature.Category : "Available · " + feature.Category);
                card.Margin = new Thickness(0, 0, 10, 10);
                wrap.Children.Add(card);
            }
            if (visibleFeatures.Length == 0)
                wrap.Children.Add(StudioText("No features match this search or category. Clear the search or choose All.", 14, FontWeight.Normal, "CuiTextSoftBrush"));
        }
        var leftScroll = StudioScroll(wrap);
        Grid.SetColumn(leftScroll, 0);
        grid.Children.Add(leftScroll);
        var detail = BuildDirectoryDetail(registry, capabilities, enabledFeatures, enabledComponents);
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        body.Children.Add(headerFrame);
        Grid.SetRow(grid, 1);
        body.Children.Add(grid);
        return body;
    }

    private void FocusDirectorySearch()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_componentDirectoryOpen) return;
            var search = _componentDirectoryHost.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => AutomationProperties.GetName(box) == "Search directory");
            search?.Focus();
            if (search is not null) search.CaretIndex = search.Text?.Length ?? 0;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void FocusSelectedDirectoryTile()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !_componentDirectoryOpen) return;
            var registry = SceneGraphBuiltInCatalog.CreateRegistry();
            var name = registry.Resolve(_directorySelectedId ?? "")?.DisplayName
                ?? registry.FindFeature(_directorySelectedId ?? "")?.DisplayName;
            if (string.IsNullOrWhiteSpace(name)) return;
            var card = _componentDirectoryHost.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => AutomationProperties.GetName(border)?.StartsWith(name + ":", StringComparison.Ordinal) == true);
            card?.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private Border DirectoryChip(string text, bool selected, Action activate)
    {
        var chip = new Border
        {
            Child = StudioText(text, 12.5, FontWeight.SemiBold, selected ? "CuiAccentPrimaryForegroundBrush" : "CuiTextSoftBrush", false),
            Padding = new Thickness(11, 6),
            CornerRadius = new CornerRadius(10),
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        BindStudioBrush(chip, Border.BackgroundProperty, selected ? "CuiAccentPrimaryBrush" : "CuiPanelBrush");
        BindStudioBrush(chip, Border.BorderBrushProperty, selected ? "CuiAccentPrimaryBrush" : "CuiLineBrush");
        chip.BorderThickness = new Thickness(selected ? 1.5 : 1);
        AutomationProperties.SetName(chip, text + " filter");
        void Default()
        {
            BindStudioBrush(chip, Border.BackgroundProperty, selected ? "CuiAccentPrimaryBrush" : "CuiPanelBrush");
            BindStudioBrush(chip, Border.BorderBrushProperty, selected ? "CuiAccentPrimaryBrush" : "CuiLineBrush");
            chip.BorderThickness = new Thickness(selected ? 1.5 : 1);
        }
        chip.PointerEntered += (_, _) => BindStudioBrush(chip, Border.BackgroundProperty, "CuiButtonHoverBrush");
        chip.PointerExited += (_, _) => Default();
        chip.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) { e.Handled = true; activate(); } };
        chip.GotFocus += (_, _) => { BindStudioBrush(chip, Border.BorderBrushProperty, "CuiFocusBrush"); chip.BorderThickness = new Thickness(2); };
        chip.LostFocus += (_, _) => Default();
        chip.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; activate(); } };
        return chip;
    }

    private static bool DirectoryMatchesComponent(SceneGraphComponentDefinition definition, string search) =>
        definition.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || definition.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
        || definition.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)
        || definition.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
        || definition.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase))
        || definition.Properties.Any(property => property.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || property.Summary.Contains(search, StringComparison.OrdinalIgnoreCase))
        || definition.Methods.Any(method => method.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || method.Summary.Contains(search, StringComparison.OrdinalIgnoreCase))
        || definition.Events.Any(item => item.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || item.Summary.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static bool DirectoryMatchesFeature(SceneGraphFeatureDefinition feature, string search) =>
        feature.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || feature.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
        || feature.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)
        || feature.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
        || feature.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase));

    private Control BuildDirectoryDetail(SceneGraphComponentRegistry registry, GamesCapabilityState? capabilities,
        HashSet<string> enabledFeatures, HashSet<string> enabledComponents)
    {
        var stack = new StackPanel { Spacing = 11 };
        if (_directoryTab == "components")
        {
            var definition = registry.Resolve(_directorySelectedId ?? "");
            if (definition is null)
            {
                stack.Children.Add(StudioText("Select a component", 18, FontWeight.Bold, "CuiTextBrush"));
                stack.Children.Add(StudioText("Choose a tile on the left to inspect its description, API, dependencies and project state.", 13, FontWeight.Normal, "CuiTextSoftBrush"));
                stack.Children.Add(StudioText("The directory is powered by one shared reflection registry. The Inspector, template chooser, Content Browser, script bindings, Automations Graph and Freefall read these same definitions.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
                return StudioSurface(StudioScroll(stack), new Thickness(16), 16);
            }
            var enabled = enabledComponents.Contains(definition.Id);
            var provider = registry.FindProvider(definition.ProviderId);
            var installed = provider?.Installed ?? false;
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            header.Children.Add(StudioIconBadge(definition.IconKey, 50));
            var title = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0, 0, 0) };
            title.Children.Add(StudioText(definition.DisplayName, 21, FontWeight.Bold, "CuiTextBrush"));
            title.Children.Add(StudioText(definition.ProvidersText() + " · version " + definition.Version, 12.5, FontWeight.Medium, "CuiTextSoftBrush"));
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            stack.Children.Add(header);
            var states = new WrapPanel { Orientation = Orientation.Horizontal };
            states.Children.Add(StatePill("Available", true));
            states.Children.Add(StatePill("Installed", installed));
            states.Children.Add(StatePill("Enabled for project", enabled));
            stack.Children.Add(states);
            stack.Children.Add(StudioText(definition.Summary, 13, FontWeight.Normal, "CuiTextBrush"));
            stack.Children.Add(StudioText(definition.Documentation, 13, FontWeight.Normal, "CuiTextSoftBrush"));
            var toggle = StudioButton(enabled ? "Disable for project" : "Enable for project", !enabled, () => _ = ToggleDirectoryCapabilityAsync(definition.Id, enabled),
                enabled ? "close" : "check", compact: true, enabled: !_busy && _canonicalProjectRoot is not null);
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(toggle);
            stack.Children.Add(DirectorySection("Dependencies"));
            if (definition.Dependencies.Length == 0)
                stack.Children.Add(StudioText("No component dependencies.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            foreach (var dependency in definition.Dependencies)
            {
                var resolved = registry.Resolve(dependency.DefinitionId, dependency.VersionRange);
                var state = resolved is null ? "not available" : enabledComponents.Contains(resolved.Id) ? "enabled" : "available";
                stack.Children.Add(StudioText((dependency.Kind == SceneGraphDependencyKind.Required ? "Required" : "Optional") + " · " +
                    (resolved?.DisplayName ?? dependency.DefinitionId) + (dependency.VersionRange is null ? "" : " " + dependency.VersionRange) +
                    " · " + state + (dependency.Reason is null ? "" : " — " + dependency.Reason), 12.5, FontWeight.Normal,
                    resolved is null && dependency.Kind == SceneGraphDependencyKind.Required ? "CuiAccentNegativeBrush" : "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Properties · " + definition.Properties.Length));
            foreach (var property in definition.Properties)
            {
                var flags = property.Runtime ? "runtime" : property.Editable ? "configurable" : "read-only";
                stack.Children.Add(StudioText(property.Name + " · " + property.Type.DisplayName + " · " + property.Group + " · " + flags +
                    (property.DefaultValue is { } defaultValue ? " · default " + Truncate(defaultValue.GetRawText(), 48) : ""), 12.5, FontWeight.SemiBold, "CuiTextBrush"));
                stack.Children.Add(StudioText(property.Summary + (property.Unit is null ? "" : " Unit: " + property.Unit + "."), 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Public methods · " + definition.Methods.Length));
            foreach (var method in definition.Methods)
            {
                var signature = method.Name + "(" + string.Join(", ", method.Parameters.Select(parameter => parameter.Type.DisplayName + " " + parameter.Name +
                    (parameter.Required ? "" : (parameter.DefaultValue is null ? " optional" : " = " + Truncate(parameter.DefaultValue.Value.GetRawText(), 24))))) + ")" +
                    (method.Returns is null ? "" : " → " + method.Returns.DisplayName);
                stack.Children.Add(StudioText(signature, 12.5, FontWeight.SemiBold, "CuiTextBrush"));
                stack.Children.Add(StudioText(method.Summary, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Typed events · " + definition.Events.Length));
            foreach (var eventDefinition in definition.Events)
            {
                stack.Children.Add(StudioText(eventDefinition.Name + (eventDefinition.Payload.Length == 0 ? "" : "(" +
                    string.Join(", ", eventDefinition.Payload.Select(payload => payload.Type.DisplayName + " " + payload.Name)) + ")"),
                    12.5, FontWeight.SemiBold, "CuiTextBrush"));
                stack.Children.Add(StudioText(eventDefinition.Summary, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Language bindings"));
            foreach (var binding in definition.LanguageBindings)
            {
                var capabilitiesText = string.Join(" · ", new[]
                {
                    binding.CanCreateType ? "type" : null,
                    binding.CanDerive ? "derive" : null,
                    binding.CanBindEvents ? "events" : null,
                    binding.CanImplementMethods ? "methods" : null
                }.Where(item => item is not null));
                stack.Children.Add(StudioText(binding.Language + " — " + (capabilitiesText.Length == 0 ? "reference only" : capabilitiesText), 12.5, FontWeight.SemiBold, "CuiTextBrush"));
                stack.Children.Add(StudioText(binding.Notes, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            if (definition.NativeMapping is not null)
            {
                stack.Children.Add(DirectorySection("Native Unreal Engine 6 integration"));
                stack.Children.Add(StudioText(definition.NativeMapping, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            if (definition.Examples is { Length: > 0 })
            {
                stack.Children.Add(DirectorySection("Examples"));
                foreach (var example in definition.Examples) stack.Children.Add(StudioText("• " + example, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            stack.Children.Add(StudioText("Execution environments: " + string.Join(", ", definition.Environments), 12, FontWeight.Medium, "CuiTextSoftBrush"));
            stack.Children.Add(StudioText("Tags: " + string.Join(", ", definition.Tags), 12, FontWeight.Normal, "CuiTextSoftBrush"));
            return StudioSurface(StudioScroll(stack), new Thickness(16), 16);
        }
        else
        {
            var feature = registry.FindFeature(_directorySelectedId ?? "");
            if (feature is null)
            {
                stack.Children.Add(StudioText("Select a feature", 18, FontWeight.Bold, "CuiTextBrush"));
                stack.Children.Add(StudioText("Features bundle larger engine capabilities, integrations and systems that may provide multiple components. Select one to inspect its components, dependencies and plugin requirements.", 13, FontWeight.Normal, "CuiTextSoftBrush"));
                return StudioSurface(StudioScroll(stack), new Thickness(16), 16);
            }
            var enabled = enabledFeatures.Contains(feature.Id);
            var provider = registry.FindProvider(feature.ProviderId);
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            header.Children.Add(StudioIconBadge(feature.IconKey, 50));
            var title = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0, 0, 0) };
            title.Children.Add(StudioText(feature.DisplayName, 21, FontWeight.Bold, "CuiTextBrush"));
            title.Children.Add(StudioText((feature.SourceKind == SceneGraphSourceKind.Native ? "Native Epic capability" : "First-party 9to1 capability") + " · " + feature.ProviderId + " · version " + feature.Version, 12.5, FontWeight.Medium, "CuiTextSoftBrush"));
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            stack.Children.Add(header);
            var states = new WrapPanel { Orientation = Orientation.Horizontal };
            states.Children.Add(StatePill("Available", true));
            states.Children.Add(StatePill("Installed", feature.RequiredPlugins.Length == 0 || provider?.Installed == true));
            states.Children.Add(StatePill("Enabled for project", enabled));
            stack.Children.Add(states);
            stack.Children.Add(StudioText(feature.Summary, 13, FontWeight.Normal, "CuiTextBrush"));
            stack.Children.Add(StudioText(feature.Documentation, 13, FontWeight.Normal, "CuiTextSoftBrush"));
            var toggle = StudioButton(enabled ? "Disable for project" : "Enable for project", !enabled, () => _ = ToggleDirectoryCapabilityAsync(feature.Id, enabled),
                enabled ? "close" : "check", compact: true, enabled: !_busy && _canonicalProjectRoot is not null);
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(toggle);
            stack.Children.Add(DirectorySection("Provided components · " + feature.ProvidedComponents.Length));
            foreach (var componentId in feature.ProvidedComponents)
            {
                var dependency = registry.Resolve(componentId);
                stack.Children.Add(StudioText((dependency?.DisplayName ?? componentId) + (dependency is null ? " · unregistered" : " · " + dependency.Summary), 12.5, FontWeight.Normal,
                    dependency is null ? "CuiAccentNegativeBrush" : "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Dependencies · " + feature.Dependencies.Length));
            if (feature.Dependencies.Length == 0)
                stack.Children.Add(StudioText("No feature dependencies.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            foreach (var dependency in feature.Dependencies)
            {
                var resolved = registry.FindFeature(dependency.DefinitionId, dependency.VersionRange);
                stack.Children.Add(StudioText((dependency.Kind == SceneGraphDependencyKind.Required ? "Required" : "Optional") + " · " +
                    (resolved?.DisplayName ?? dependency.DefinitionId) + (dependency.VersionRange is null ? "" : " " + dependency.VersionRange), 12.5, FontWeight.Normal,
                    resolved is null && dependency.Kind == SceneGraphDependencyKind.Required ? "CuiAccentNegativeBrush" : "CuiTextSoftBrush"));
            }
            stack.Children.Add(DirectorySection("Engine plugin requirements"));
            if (feature.RequiredPlugins.Length == 0)
                stack.Children.Add(StudioText("No additional engine plugin is required.", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            foreach (var plugin in feature.RequiredPlugins)
                stack.Children.Add(StudioText("Plugin · " + plugin + " · installed and enabled in the Unreal Engine 6 project when available", 12.5, FontWeight.Normal, "CuiTextSoftBrush"));
            if (feature.Examples is { Length: > 0 })
            {
                stack.Children.Add(DirectorySection("Examples"));
                foreach (var example in feature.Examples) stack.Children.Add(StudioText("• " + example, 12, FontWeight.Normal, "CuiTextSoftBrush"));
            }
            return StudioSurface(StudioScroll(stack), new Thickness(16), 16);
        }
    }

    private Border StatePill(string text, bool active)
    {
        var pill = new Border
        {
            Child = StudioText((active ? "● " : "○ ") + text, 12, FontWeight.SemiBold, active ? "CuiAccentPrimaryForegroundBrush" : "CuiTextSoftBrush", false),
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 0, 6, 6)
        };
        BindStudioBrush(pill, Border.BackgroundProperty, active ? "CuiAccentPrimaryBrush" : "CuiInputSurfaceBrush");
        BindStudioBrush(pill, Border.BorderBrushProperty, active ? "CuiAccentPrimaryBrush" : "CuiLineBrush");
        pill.BorderThickness = new Thickness(1);
        return pill;
    }

    private Control DirectorySection(string title) => StudioText(title, 14, FontWeight.Bold, "CuiTextBrush", true, new Thickness(0, 8, 0, 0));

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private async Task ToggleDirectoryCapabilityAsync(string capabilityId, bool currentlyEnabled)
    {
        if (_busy || _disposed || _canonicalProjectRoot is null) return;
        var root = _canonicalProjectRoot;
        _busy = true;
        _directoryNotice = "Updating project capabilities…";
        BuildComponentDirectory();
        Present();
        try
        {
            await _authorize(_lifetime.Token);
            var state = await _canonicalStore.SetCapabilityAsync(root, capabilityId, !currentlyEnabled, _lifetime.Token);
            _studioCapabilities = state;
            await RefreshCanonicalAsync(root, _lifetime.Token);
            var registry = SceneGraphBuiltInCatalog.CreateRegistry();
            var name = registry.Resolve(capabilityId)?.DisplayName ?? registry.FindFeature(capabilityId)?.DisplayName ?? capabilityId;
            var message = currentlyEnabled
                ? "Disabled " + name + " for this project. Attach/creation of dependent capabilities is refused until it is enabled again."
                : "Enabled " + name + " for this project. " + (registry.Resolve(capabilityId) is null
                    ? "Its provided components are now available to attach and use in templates."
                    : "The component is now available; attach it to an entity separately through the Inspector or Content Browser.");
            _directoryNotice = message;
            _canonicalNotice = message;
            Label("status", message);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or GamesCanonicalException or UnauthorizedAccessException or OperationCanceledException)
        {
            _directoryNotice = "Could not change " + capabilityId + ": " + error.Message;
        }
        finally
        {
            _busy = false;
            if (_componentDirectoryOpen) BuildComponentDirectory();
            Present();
        }
    }
}
