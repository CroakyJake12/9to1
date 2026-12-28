using Avalonia.Controls;
using Avalonia.Layout;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class NewDashboardPage
{
    private readonly StackPanel PageTabsPanel = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly StackPanel DynamicRowsPanel = new() { Spacing = 24 };
    private readonly WrapPanel PinnedPanel = new() { ItemWidth = 220, ItemHeight = 148 };
    private readonly TextBlock WelcomeText = new();
    private readonly TextBlock DateText = new();
    private readonly TextBlock PinnedEmptyText = new();
    private readonly Button ConfigurePageButton = new();
    private readonly Button AddPageButton = new();
    private readonly Button EditPinnedButton = new();
    private readonly Button EditWithHavenButton = new();
    private readonly Button DiscoverModelsButton = new();
    private readonly Button AddWidgetButton = new();
    private readonly Button _overviewButton = new();
    private readonly Button RefreshWidgetsButton = new();
    private CuiContainerControl? _widgetControls;
    private CuiControlLoader? _dashboardLoader;
    private CuiThemePreferenceContext? _dashboardTheme;
    private readonly List<CuiControlLoader> _shortcutLoaders = [];
    private CuiContainerControl? _dashboardRoot, _dashboardScroll;
    private readonly CuiViewModel _dashboardBindings = new();

    private void LoadDashboardCui(CuiThemePreferenceContext? interfaceTheme)
    {
        _dashboardTheme = interfaceTheme;
        var document = DashboardCuiDocument.Fragment("home-dashboard");
        var loader = _dashboardLoader = DashboardCuiDocument.CreateLoader(interfaceTheme);
        _dashboardBindings.Set("IsCustomizing", false);
        _dashboardBindings.Set("ShowDashboardContent", true);
        _dashboardBindings.Set("CustomiseLabel", "Customise");
        _dashboardBindings.Set("ShowPageTabs", false);
        ConfigureModelBindings();
        loader.SetBindingContext(_dashboardBindings);
        loader.SetActionDispatcher(new DashboardActions(this));
        loader.BindAuthoredControl("dashboard-root", _ => _dashboardRoot = new CuiContainerControl("Grid"));
        loader.BindAuthoredControl("dashboard-scroll", _ => _dashboardScroll = new CuiContainerControl("Vertical Stack"));
        loader.BindAuthoredControl("dashboard-widget-controls", _ => _widgetControls = new CuiContainerControl("Wrap"));
        loader.BindAuthoredControl("dashboard-model-browser", _ => _modelBrowserHost = new CuiContainerControl("Vertical Stack"));
        // Reuse the same live widget canvas, page state and typed callbacks. CUI owns their
        // layout; these retained host controls preserve the existing editing behavior.
        loader.BindAuthoredControl("dashboard-page-tabs", _ => PageTabsPanel);
        loader.BindAuthoredControl("dashboard-live-widgets", _ => DynamicRowsPanel);
        loader.BindAuthoredControl("dashboard-pinned-apps", _ => PinnedPanel);
        loader.BindAuthoredControl("dashboard-library-host", _ => _briefingLibraryHost);
        loader.BindAuthoredControl("dashboard-welcome", _ => WelcomeText);
        loader.BindAuthoredControl("dashboard-date", _ => DateText);
        loader.BindAuthoredControl("dashboard-pinned-empty", _ => PinnedEmptyText);
        loader.BindAuthoredControl("dashboard-edit-page", _ => ConfigurePageButton);
        loader.BindAuthoredControl("dashboard-add-page", _ => AddPageButton);
        loader.BindAuthoredControl("dashboard-edit-pinned", _ => EditPinnedButton);
        loader.BindAuthoredControl("dashboard-edit-with-ai", _ => EditWithHavenButton);
        loader.BindAuthoredControl("dashboard-discover", _ => DiscoverModelsButton);
        loader.BindAuthoredControl("dashboard-add-widget", _ => AddWidgetButton);
        loader.BindAuthoredControl("dashboard-overview", _ => _overviewButton);
        loader.BindAuthoredControl("dashboard-refresh-widgets", _ => RefreshWidgetsButton);
        loader.BindAuthoredControl("dashboard-undo-layout", _ => _widgetUndoButton = new Button());
        loader.BindAuthoredControl("dashboard-redo-layout", _ => _widgetRedoButton = new Button());
        loader.BindAuthoredControl("dashboard-arrange-widgets", _ => _widgetArrangeButton = new Button());
        loader.BindAuthoredControl("dashboard-widget-status", _ => _widgetStatus = new TextBlock());
        var loaded = loader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Home dashboard CUI surface could not be rendered: " +
                string.Join("; ", loaded.Diagnostics.Select(item => item.Message)));
        Content = loaded.Root;
        loader.WireBindings(loaded.Root);
        SizeChanged += (_, args) => ApplyDashboardWidth(args.NewSize.Width);
        if (interfaceTheme is not null)
        {
            _dashboardRoot!.ResourcesChanged += (_, _) => ApplyDashboardScale();
            ApplyDashboardScale();
        }
    }

    private void ApplyDashboardScale()
    {
        if (_disposed || _dashboardRoot is null) return;
        var scale = CuiInterfaceScale.For(_dashboardRoot);
        if (_widgetCanvas.InterfaceScale == scale) return;
        _widgetCanvas.SetInterfaceScale(scale);
        ApplyDashboardWidth(Bounds.Width);
    }

    private void ApplyDashboardWidth(double physicalWidth)
    {
        var width = CuiInterfaceScale.LogicalWidth(physicalWidth, _widgetCanvas.InterfaceScale);
        if (_homeBriefingEnabled) ApplyBriefingWidth(width);
        var columns = width >= 1000 ? 3 : width >= 680 ? 2 : 1;
        if (columns == _modelColumns) return;
        _modelColumns = columns;
        PublishRecommendedModelRows();
    }

    private Control CreateShortcutCard(string iconKey, string title, string detail, string? tooltip, Action invoke)
    {
        var resolvedIcon = string.IsNullOrWhiteSpace(iconKey) ? "chat" : iconKey.Trim();
        var values = new CuiViewModel();
        values.Set("Icon", "icon:" + resolvedIcon);
        values.Set("Title", title);
        values.Set("Detail", detail);
        values.Set("AccessibleName", string.IsNullOrWhiteSpace(detail) ? title : $"{title}, {detail}");
        values.Set("Tooltip", tooltip ?? title);
        values.On("OpenShortcut", _ => { if (!_disposed && !_homeWork.IsRetiring) invoke(); });
        var loader = DashboardCuiDocument.CreateLoader(_dashboardTheme);
        _shortcutLoaders.Add(loader);
        loader.SetBindingContext(values);
        loader.SetActionDispatcher(values);
        var loaded = loader.TryLoad(DashboardCuiDocument.Fragment("dashboard-shortcut-card"));
        if (loaded.Root is not { } card || loaded.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Home dashboard shortcut card CUI could not be rendered: " +
                string.Join("; ", loaded.Diagnostics.Select(item => item.Message)));
        loader.WireBindings(card);
        return card;
    }

    private CuiControlLoader[] DrainShortcutLoaders()
    {
        var loaders = _shortcutLoaders.ToArray();
        _shortcutLoaders.Clear();
        foreach (var loader in loaders) loader.Dispose();
        return loaders;
    }

    private static void SetDashboardValue(Control control, string property, object? value) =>
        CuiPropertyPresentation.Set(control, property, value, CuiPropertyLevel.Instance, "Home dashboard state", order: 1);
}
