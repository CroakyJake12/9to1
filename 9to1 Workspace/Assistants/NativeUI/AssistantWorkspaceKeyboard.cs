using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using WorkFocus = HavenOS.Apps.Assistants.NativeUI.AssistantsCuiBindings.AssistantWorkFocus;
using NavigationTarget = HavenOS.Apps.Assistants.NativeUI.AssistantsCuiBindings.NavigationTarget;

namespace HavenOS.Apps.Assistants.NativeUI;

/// <summary>Responsive disclosure and keyboard ownership of this exact retained Assistant shell.</summary>
internal sealed class AssistantWorkspaceKeyboard : IDisposable
{
    private readonly Control _work;
    private readonly AssistantsCuiBindings _bindings;
    private const double NavigationCompactWidth = 760;
    private const double NavigationNarrowWidth = 1000;
    private const double NavigationWidth = 232;
    private const double NarrowNavigationWidth = 210;
    private const double WorkspaceSplitMinWidth = 820; // 360px Workspace + 460px conversation after navigation.
    private const double PaneWidth = 360;
    private const double BackdropTargetWidth = 48;
    private CuiContainerControl? _shellLayout, _layout, _pane, _navigation;
    private Control? _shellMain, _main, _backdrop, _navigationBackdrop, _activeOverlay;
    private bool _arranging, _arrangePosted, _disposed;
    private const string BackdropOwner = "Assistant workspace compact backdrop";
    private const string LayoutOwner = "Assistant responsive work layout";
    private IDisposable? _coveredConversation, _coveredShell, _scaleSubscription;
    private double? _spaceViewportWidth;
    private double _lastScale = double.NaN;
    private string? _shellColumns, _workColumns;
    private int _paneColumn = -1, _navigationColumn = -1;
    private int _focusGeneration;

    internal AssistantWorkspaceKeyboard(Control work, AssistantsCuiBindings bindings)
    {
        _work = work; _bindings = bindings;
        _work.KeyDown += OnWorkKeyDown;
        _work.AttachedToVisualTree += OnAttached;
        _work.DetachedFromVisualTree += OnDetached;
        WireLayout();
        WatchScale();
        _bindings.WorkDisclosureChanged += OnDisclosureChanged;
        _bindings.PropertyChanged += OnBindingsChanged;
    }

    internal void SetSpaceViewportWidth(double? width)
    {
        var actual = width is > 0 && double.IsFinite(width.Value) ? width : null;
        if (_spaceViewportWidth == actual || _disposed) return;
        _spaceViewportWidth = actual;
        ArrangeWorkspace();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        WireLayout();
        WatchScale();
        ArrangeWorkspace();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _scaleSubscription?.Dispose(); _scaleSubscription = null;
        ++_focusGeneration;
    }

    private double InterfaceScale => CuiInterfaceScale.For(_shellLayout ?? _work);

    private void WatchScale()
    {
        _scaleSubscription?.Dispose();
        _scaleSubscription = (_shellLayout ?? _work).GetResourceObservable(CuiInterfaceScale.ResourceKey).Subscribe(new ScaleObserver(this));
    }

    private sealed class ScaleObserver(AssistantWorkspaceKeyboard owner) : IObserver<object?>
    {
        public void OnNext(object? value)
        {
            if (!owner._disposed && owner._lastScale != owner.InterfaceScale) owner.ScheduleArrange();
        }
        public void OnCompleted() { }
        public void OnError(Exception error) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private void WireLayout()
    {
        if (_layout is not null ||
            Find<CuiContainerControl>("assistant-shell-layout") is not { Layout: Grid } shell ||
            Find<CuiContainerControl>("assistant-work-layout") is not { Layout: Grid } layout ||
            Find<CuiContainerControl>("assistant-work-pane") is not { } pane ||
            Find<CuiContainerControl>("assistant-navigation") is not { } navigation ||
            Find<Control>("assistant-shell-main") is not { } shellMain ||
            Find<Control>("assistant-work-main") is not { } main ||
            Find<Control>("assistant-workspace-backdrop") is not { } backdrop ||
            Find<Control>("assistant-navigation-backdrop") is not { } navigationBackdrop) return;

        _shellLayout = shell; _layout = layout; _pane = pane; _navigation = navigation;
        _shellMain = shellMain; _main = main; _backdrop = backdrop; _navigationBackdrop = navigationBackdrop;
        backdrop.Tapped += OnBackdropTapped;
        navigationBackdrop.Tapped += OnBackdropTapped;
        // Dismiss the authored pane before its CUI root can consume Escape for a
        // keyboard tooltip. More-specific child controls still keep handled keys.
        shell.KeyDown += OnWorkKeyDown;
        layout.KeyDown += OnWorkKeyDown;
        shell.SizeChanged += OnLayoutSizeChanged;
        layout.SizeChanged += OnLayoutSizeChanged;
        pane.PropertyChanged += OnPaneChanged;
        navigation.PropertyChanged += OnPaneChanged;
        ArrangeWorkspace();
    }

    private void OnLayoutSizeChanged(object? sender, SizeChangedEventArgs e) => ScheduleArrange();

    private void ScheduleArrange()
    {
        if (_arrangePosted || _disposed) return;
        _arrangePosted = true;
        // Size/resource notifications may occur in a layout pass. Reconcile the retained
        // cells once after that pass; no LayoutUpdated listener or tree-wide polling.
        Dispatcher.UIThread.Post(() =>
        {
            _arrangePosted = false;
            ArrangeWorkspace();
        }, DispatcherPriority.Input);
    }

    private void OnBindingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "ShowWork" or "AssistantNavigationTarget" or "WorkspaceAssistantIdentity")
        {
            WireLayout();
            ArrangeWorkspace();
        }
    }

    private void OnPaneChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty) ArrangeWorkspace();
    }

    private void ArrangeWorkspace()
    {
        if (_disposed || _arranging || _shellLayout?.Layout is not Grid || _layout?.Layout is not Grid ||
            _shellMain is not { } shellMain || _main is not { } main || _pane is not { } pane ||
            _navigation is not { } navigation || _backdrop is not { } backdrop ||
            _navigationBackdrop is not { } navigationBackdrop) return;

        _arranging = true;
        try
        {
            var focused = TopLevel.GetTopLevel(_work)?.FocusManager?.GetFocusedElement() as Control;
            var focusedInNavigation = focused is not null &&
                (ReferenceEquals(focused, navigation) || focused.GetVisualAncestors().Contains(navigation));
            var focusedNavigationToggle = focused?.Name is "assistant-navigation-toggle" or "assistant-shell-navigation-toggle";
            var focusedInMain = shellMain.IsKeyboardFocusWithin;
            var previousOverlay = _activeOverlay;
            var scale = _lastScale = InterfaceScale;
            // The common Spaces owner uses its actual viewport for these bands. Its rail
            // is already excluded from our shell, so the mounted bridge supplies that width.
            var viewport = _spaceViewportWidth ?? _shellLayout.Bounds.Width;
            var compactNavigation = viewport > 0 && viewport < NavigationCompactWidth;
            var navigationWidth = (viewport < NavigationNarrowWidth ? NarrowNavigationWidth : NavigationWidth) * scale;
            _bindings.SetAssistantWorkCompact(compactNavigation);

            var navigationOpen = _bindings.IsAssistantNavigationOpen;
            var navigationDocked = !compactNavigation && _bindings.HasAssistantNavigationRoute;
            var centreWidth = Math.Max(0, _shellLayout.Bounds.Width - (navigationDocked ? navigationWidth : 0));
            _bindings.SetOverviewWidth(centreWidth / scale);
            var workspaceOpen = _bindings.VisibleWorkspaceIdentity is not null && !navigationOpen;
            var workspaceSplit = workspaceOpen && centreWidth >= WorkspaceSplitMinWidth * scale;
            var workspaceOverlay = workspaceOpen && !workspaceSplit;
            _activeOverlay = navigationOpen ? navigation : workspaceOverlay ? pane : null;
            var navigationFocusWillHide = focused is not null &&
                (compactNavigation && !navigationOpen && focusedInNavigation || !compactNavigation &&
                    (focusedNavigationToggle || focused.Name is "assistant-navigation-close" or "assistant-navigation-to-workspace"));

            var shellColumns = FormattableString.Invariant($"{(navigationDocked ? navigationWidth : 0)} 1fr");
            if (_shellColumns != shellColumns)
            {
                _shellColumns = shellColumns;
                CuiLayoutProperties.SetLiteral(_shellLayout, "ColumnSizes", shellColumns, CuiPropertyLevel.Overlay, LayoutOwner);
            }
            var workColumns = FormattableString.Invariant($"1fr {(workspaceSplit ? PaneWidth * scale : 0)}");
            if (_workColumns != workColumns)
            {
                _workColumns = workColumns;
                CuiLayoutProperties.SetLiteral(_layout, "ColumnSizes", workColumns, CuiPropertyLevel.Overlay, LayoutOwner);
            }
            var navigationColumn = compactNavigation ? 1 : 0;
            if (_navigationColumn != navigationColumn)
            {
                _navigationColumn = navigationColumn;
                CuiLayoutProperties.SetLiteral(navigation, "Column", navigationColumn.ToString(), CuiPropertyLevel.Overlay, LayoutOwner);
            }
            var paneColumn = workspaceSplit ? 1 : 0;
            if (_paneColumn != paneColumn)
            {
                _paneColumn = paneColumn;
                CuiLayoutProperties.SetLiteral(pane, "Column", paneColumn.ToString(), CuiPropertyLevel.Overlay, LayoutOwner);
            }
            navigation.HorizontalAlignment = compactNavigation ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            navigation.Width = compactNavigation
                ? Math.Max(0, Math.Min(NavigationWidth * scale, _shellLayout.Bounds.Width - BackdropTargetWidth * scale))
                : navigationWidth;
            pane.HorizontalAlignment = workspaceOverlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            pane.Width = workspaceOverlay ? Math.Max(0, Math.Min(PaneWidth * scale, centreWidth - BackdropTargetWidth * scale)) : PaneWidth * scale;
            if (navigationOpen) KeyboardNavigation.SetTabNavigation(navigation, KeyboardNavigationMode.Cycle);
            else navigation.ClearValue(KeyboardNavigation.TabNavigationProperty);
            if (workspaceOverlay) KeyboardNavigation.SetTabNavigation(pane, KeyboardNavigationMode.Cycle);
            else pane.ClearValue(KeyboardNavigation.TabNavigationProperty);

            if (navigationOpen) _coveredShell ??= CuiLifecycleProperties.RestrictInteraction(shellMain);
            else { _coveredShell?.Dispose(); _coveredShell = null; }
            if (workspaceOverlay) _coveredConversation ??= CuiLifecycleProperties.RestrictInteraction(main);
            else { _coveredConversation?.Dispose(); _coveredConversation = null; }
            CuiLifecycleProperties.SetLiteral(navigationBackdrop, "Active", navigationOpen ? "True" : "False", CuiPropertyLevel.Overlay, BackdropOwner);
            CuiLifecycleProperties.SetLiteral(backdrop, "Active", workspaceOverlay ? "True" : "False", CuiPropertyLevel.Overlay, BackdropOwner);

            if (_bindings.CurrentNavigationTarget is not { } target) return;
            if (previousOverlay is null && _activeOverlay is not null && focusedInMain)
                ScheduleDisclosureFocus(target, navigationOpen ? WorkFocus.NavigationClose : WorkFocus.WorkspaceClose);
            else if (navigationFocusWillHide)
                ScheduleDisclosureFocus(target, navigationOpen ? WorkFocus.NavigationClose : workspaceOverlay ? WorkFocus.WorkspaceClose :
                    compactNavigation ? WorkFocus.NavigationToggle : WorkFocus.Home);
            else if (ReferenceEquals(previousOverlay, navigation) && !navigation.IsVisible && focused is null)
                ScheduleDisclosureFocus(target, workspaceOverlay ? WorkFocus.WorkspaceClose : WorkFocus.NavigationToggle);
        }
        finally { _arranging = false; }
    }

    private void OnBackdropTapped(object? sender, TappedEventArgs e)
    {
        var backdrop = _bindings.IsAssistantNavigationOpen ? _navigationBackdrop : _backdrop;
        if (e.Handled || _activeOverlay is null || !ReferenceEquals(sender, backdrop)) return;
        e.Handled = CloseActivePane();
    }

    private void OnWorkKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None ||
            _bindings.CurrentNavigationTarget is null || e.Source is not Visual source) return;

        var navigation = _bindings.IsAssistantNavigationOpen;
        var pane = navigation ? _navigation : Find<Control>("assistant-workspace");
        var toggle = Find<Button>(navigation ? NavigationToggleId : "assistant-workspace-toggle");
        if (pane is null || !pane.IsEffectivelyVisible || !ReferenceEquals(source, toggle) &&
            !ReferenceEquals(source, pane) && !source.GetVisualAncestors().Contains(pane)) return;
        e.Handled = CloseActivePane();
    }

    private string NavigationToggleId => _bindings.HasAssistantWorkRoute
        ? "assistant-navigation-toggle" : "assistant-shell-navigation-toggle";

    private bool CloseActivePane()
    {
        var command = _bindings.IsAssistantNavigationOpen ? "assistants.navigation.close" : "assistants.workspace.close";
        if (_bindings.IsActionAvailable(command) != true) return false;
        object? target = _bindings.IsAssistantNavigationOpen ? _bindings.CurrentNavigationTarget : _bindings.WorkRouteIdentity;
        _bindings.DispatchAsync(command, target).GetAwaiter().GetResult();
        return true;
    }

    private void OnDisclosureChanged(NavigationTarget target, WorkFocus focus)
    {
        WireLayout();
        ArrangeWorkspace();
        ScheduleDisclosureFocus(target, focus);
    }

    private void ScheduleDisclosureFocus(NavigationTarget target, WorkFocus focus)
    {
        var generation = ++_focusGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || generation != _focusGeneration || !ReferenceEquals(_bindings.CurrentNavigationTarget, target)) return;
            var active = _bindings.IsAssistantNavigationOpen ? WorkFocus.NavigationClose :
                _bindings.VisibleWorkspaceIdentity is not null ? WorkFocus.WorkspaceClose : (WorkFocus?)null;
            if (active is { } current ? current != focus : focus is WorkFocus.WorkspaceClose or WorkFocus.NavigationClose) return;
            var id = focus switch
            {
                WorkFocus.WorkspaceClose => "assistant-workspace-close",
                WorkFocus.NavigationClose => "assistant-navigation-close",
                WorkFocus.NavigationToggle => NavigationToggleId,
                WorkFocus.Home => "work-home",
                _ => "assistant-workspace-toggle"
            };
            var control = Find<Button>(id);
            if (control is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) control.Focus();
        }, DispatcherPriority.Input);
    }

    private T? Find<T>(string id) where T : Control =>
        RetainedContent(_work).OfType<T>().FirstOrDefault(control => control.Name == id);

    private static IEnumerable<Control> RetainedContent(Control root)
    {
        yield return root;
        IEnumerable<Control> children = root switch
        {
            CuiContainerControl container => container.AuthoredChildren,
            ContentControl { Content: Control child } => [child],
            Decorator { Child: Control child } => [child],
            Panel panel => panel.Children,
            ItemsControl items => items.Items.OfType<Control>(),
            _ => []
        };
        foreach (var child in children)
            foreach (var descendant in RetainedContent(child)) yield return descendant;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _work.KeyDown -= OnWorkKeyDown;
        _work.AttachedToVisualTree -= OnAttached;
        _work.DetachedFromVisualTree -= OnDetached;
        _scaleSubscription?.Dispose(); _scaleSubscription = null;
        if (_shellLayout is not null)
        {
            _shellLayout.KeyDown -= OnWorkKeyDown;
            _shellLayout.SizeChanged -= OnLayoutSizeChanged;
        }
        if (_layout is not null)
        {
            _layout.KeyDown -= OnWorkKeyDown;
            _layout.SizeChanged -= OnLayoutSizeChanged;
        }
        foreach (var panel in new[] { _navigation, _pane })
        {
            if (panel is null) continue;
            panel.PropertyChanged -= OnPaneChanged;
            panel.ClearValue(KeyboardNavigation.TabNavigationProperty);
            if (CuiPropertyPresentation.TryGetExisting(panel, out var properties))
                properties?.Remove("Column", CuiPropertyLevel.Overlay, LayoutOwner);
        }
        foreach (var layout in new[] { _shellLayout, _layout })
            if (layout is not null && CuiPropertyPresentation.TryGetExisting(layout, out var properties))
                properties?.Remove("ColumnSizes", CuiPropertyLevel.Overlay, LayoutOwner);
        _activeOverlay = null;
        _coveredConversation?.Dispose(); _coveredConversation = null;
        _coveredShell?.Dispose(); _coveredShell = null;
        foreach (var backdrop in new[] { _backdrop, _navigationBackdrop })
        {
            if (backdrop is null) continue;
            backdrop.Tapped -= OnBackdropTapped;
            if (CuiPropertyPresentation.TryGetExisting(backdrop, out var properties))
                properties?.Remove("Active", CuiPropertyLevel.Overlay, BackdropOwner);
        }
        _bindings.WorkDisclosureChanged -= OnDisclosureChanged;
        _bindings.PropertyChanged -= OnBindingsChanged;
    }
}
