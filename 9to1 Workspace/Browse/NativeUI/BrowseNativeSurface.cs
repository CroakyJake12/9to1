using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.LogicalTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace HavenOS.Apps.Browse;

/// <summary>A real installed engine adapter supplies its SAME native view.
/// Neither this interface nor the view grants Home/profile permissions.</summary>
public interface IBrowseNativeEngineTab : IBrowseEngineTab
{
    Control OriginalNativeView { get; }
    bool CanRetireOriginalView { get; }

    /// <summary>Reports whether this tab is the page the user can actually see. The Chromium engine
    /// uses it to stop streaming screencast frames for tabs that are hidden: every open web tab kept
    /// producing full-window JPEG frames that were decoded on the UI thread, which is the whole-app
    /// lag the owner reported on 29 October (17 tabs open, window measured 2850x1820). Engines without
    /// a streaming capture path keep the default no-op, so this adds no requirement to other backends.
    /// </summary>
    void SetBrowsePageVisible(bool visible) { }
}

// Optional extension for renderers whose process-level foreground target is
// different from a visible capture pane. Existing native engines still receive
// precisely the old visibility signal and need not implement this interface.
public interface IBrowseNativeSelectedEnginePresentation
{
    void SetBrowsePagePresentation(bool visible, bool selected);
}

public static class BrowseNativeSurface
{
    /// <summary>Input reserved for the host while a web renderer has focus.</summary>
    public static bool IsBrowserShortcut(Key key, KeyModifiers modifiers) => modifiers switch
    {
        KeyModifiers.Control => key is Key.L or Key.T or Key.W or Key.R or Key.F or Key.Tab,
        KeyModifiers.Control | KeyModifiers.Shift => key is Key.T or Key.P or Key.Tab or Key.R,
        KeyModifiers.Alt => key is Key.Left or Key.Right or Key.D1 or Key.D2 or Key.D3 or Key.D4,
        KeyModifiers.None or KeyModifiers.Shift => key == Key.F3,
        _ => false
    };

    public static CuiNativeScene CreateScene(BrowseNativeWorkspace workspace, ICuiSceneReadiness originalReadiness, CuiAppearance? appearance = null)
        => CreateScene(workspace, originalReadiness, appearance, themePreference: null);

    public static CuiNativeScene CreateScene(BrowseNativeWorkspace workspace, ICuiSceneReadiness originalReadiness,
        CuiAppearance? appearance, CuiThemePreferenceContext? themePreference)
    {
        ArgumentNullException.ThrowIfNull(workspace); ArgumentNullException.ThrowIfNull(originalReadiness);
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = workspace.IsEmbeddedHost };
        registry.RegisterObjectRenderer("browse.engine", _ => new BrowseEngineViewport(workspace, themePreference));
        registry.RegisterObjectRenderer("contextual.agent", _ => workspace.ContextualAgentView);
        registry.RegisterObjectRenderer("organise.conversation", _ => workspace.OrganiseConversationView);
        registry.RegisterObjectRenderer("task.effects", _ => workspace.TaskEffectsView);
        registry.RegisterObjectRenderer("blitz.workspace", _ => workspace.BlitzView);
        registry.RegisterObjectRenderer("create.workspace", _ => workspace.CreateView);
        registry.RegisterObjectRenderer("work.document", _ => workspace.WorkView);
        registry.RegisterObjectRenderer("editable.outputs", _ => workspace.OutputsView);
        registry.RegisterObjectRenderer("experiments.trials", _ => workspace.ExperimentsView);
        registry.RegisterObjectRenderer("manage.tasks", _ => workspace.ManageView);
        registry.RegisterObjectRenderer("dev.contextual-agent", _ => workspace.DevAgentView);
        registry.RegisterObjectRenderer("organise.actions", _ => workspace.ActionsView);
        registry.RegisterObjectRenderer("intel.integrations", _ => workspace.IntegrationsView);
        return new("browse", "Browse", "Browse", BrowseNativeWorkspace.LoadDocument(), workspace, workspace, originalReadiness)
            { ControlRegistry = registry, Appearance = appearance, ThemePreference = themePreference, IsPublicationCurrent = () => workspace.IsOriginalPublicationCurrent };
    }
    public static BrowseNativeWindow CreateWindow(BrowseNativeWorkspace workspace, ICuiSceneReadiness originalReadiness, CuiAppearance? appearance = null)
        => new(workspace, CreateScene(workspace, originalReadiness, appearance));
}

/// <summary>Retains the actual initialization/action/retirement sources. Chrome
/// owns the native engines; this window owns their CUI presentation only.</summary>
public sealed class BrowseNativeWindow : Window
{
    private readonly BrowseNativeWorkspace _workspace;
    private readonly CuiNativeScene _originalScene;
    private readonly CuiSceneHost _scene;
    private Task<CuiSceneAvailability>? _initialization;
    private Task? _originalClose, _originalSceneClose, _originalWorkspaceClose;
    private Task<bool>? _originalClosePreparation;
    private readonly List<Task<bool>> _closePreparations = [];
    private bool _allowClose;
    public CuiSceneHost SceneHost => _scene;
    public Task? OriginalInitialization => _initialization;
    public Task? OriginalClose => _originalClose;
    public Task<bool>? OriginalClosePreparation => _originalClosePreparation;
    public IReadOnlyList<Task<bool>> OriginalClosePreparations => _closePreparations.ToArray();
    internal BrowseNativeWindow(BrowseNativeWorkspace workspace, CuiNativeScene originalScene)
    {
        _workspace = workspace; _originalScene = originalScene;
        _scene = new(originalScene.ControlRegistry, failure =>
            _workspace.OriginalChrome.IsVerifiedSettledActionFailure(failure));
        Content = _scene; Title = "9to1 Haven"; Width = 1180; Height = 800; MinWidth = 360; MinHeight = 520;
        Closing += OnClosing; KeyDown += OnKeyDown;
        // Ctrl+Tab must be claimed in the tunnel phase: Avalonia focus navigation
        // consumes Tab in its bubble-phase KeyDown handler on the TopLevel.
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }
    public Task<CuiSceneAvailability> InitializeAsync(CancellationToken token = default)
    {
        if (_initialization is not null) return _initialization;
        if (_originalClose is not null || _allowClose) throw new InvalidOperationException("Browse cannot initialize after retirement.");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _initialization = InitializeCoreAsync(start.Task, token); start.SetResult(); return _initialization;
    }
    private async Task<CuiSceneAvailability> InitializeCoreAsync(Task start, CancellationToken token)
    {
        await start;
        var actualAvailability = await _scene.ShowAsync(_originalScene, token);
        _workspace.ObserveReadiness(actualAvailability);
        if (_scene.TryFindResource("CuiBackgroundBrush", out var value) && value is IBrush brush) Background = brush;
        return actualAvailability;
    }
    public bool CanAdmitOriginalClose()
    { _workspace.DemandOriginalFilesExternalJoin(); return _originalClose is not null || _workspace.CanAdmitClose(); }
    private void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_allowClose) return; args.Cancel = true;
        _workspace.DemandOriginalFilesExternalJoin();
        if (_originalClose is null && !_workspace.CanAdmitClose()) return;
        if (_originalClose is null && _workspace.OriginalChrome.HasAppContent)
        {
            if (_originalClosePreparation is { IsCompleted: false } or { IsFaulted: true }) return;
            var original = _workspace.OriginalChrome.TryPrepareToCloseAsync();
            _originalClosePreparation = original; _closePreparations.Add(original);
            ObserveClosePreparation(original); return;
        }
        BeginOriginalClose();
    }
    private async void ObserveClosePreparation(Task<bool> original)
    {
        try
        {
            if (!await original || _originalClose is not null || !_workspace.CanAdmitClose()) return;
            BeginOriginalClose();
        }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse retained native close preparation failure: {0}", failure); }
    }
    private void BeginOriginalClose()
    {
        if (_originalClose is null)
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _originalClose = CloseAsync(start.Task); start.SetResult();
        }
        ObserveOriginalClose(_originalClose);
    }
    private async void ObserveOriginalClose(Task original)
    {
        try { await original; }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse retained its same original close failure: {0}", failure); }
    }
    private async Task CloseAsync(Task start)
    {
        await start; var failures = new List<Exception>();
        async Task Join(Task? source) { if (source is null) return; try { await source; } catch (Exception failure) { failures.Add(failure); } }
        // Ready native engines retire while their views still belong to this
        // scene. A pending readiness attempt has no mounted engine surface;
        // withdrawing that original scene first releases its actual attempt.
        var originalReady = _initialization is { IsCompletedSuccessfully: true } &&
            _initialization.Result.State == CuiSceneAvailabilityState.Ready;
        if (!originalReady)
            try { _originalSceneClose = _scene.CloseOriginalAsync(); } catch (Exception failure) { failures.Add(failure); }
        await Join(_initialization);
        try { _originalWorkspaceClose = _workspace.DisposeAsync().AsTask(); } catch (Exception failure) { failures.Add(failure); }
        await Join(_originalWorkspaceClose);
        foreach (var source in _workspace.OriginalCommands) await Join(source);
        // A failed actual app close keeps its native view and scene mounted.
        if (originalReady && _originalWorkspaceClose is { IsCompletedSuccessfully: true })
            try { _originalSceneClose = _scene.CloseOriginalAsync(); } catch (Exception failure) { failures.Add(failure); }
        await Join(_originalSceneClose);
        if (failures.Count != 0) throw new AggregateException("Browse retained its actual original source failures.", failures);
        _allowClose = true; Close();
    }
    private async void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _originalClose is not null || _initialization is not { IsCompletedSuccessfully: true } ||
            _initialization.Result.State != CuiSceneAvailabilityState.Ready) return;
        if (args.Key == Key.Escape && _workspace.TryGetValue("ProfileMenuOpen", out var open) && open is true)
        {
            args.Handled = true;
            try { await _workspace.DispatchAsync("9to1.Browse.CloseProfileMenu", null); }
            catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse retained its profile-menu close task: {0}", failure); }
            return;
        }
        var command = args.Key switch
        {
            Key.T when args.KeyModifiers.HasFlag(KeyModifiers.Control) && !args.KeyModifiers.HasFlag(KeyModifiers.Alt) => args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "9to1.Browse.ReopenClosedTab" : "9to1.Browse.NewTab",
            Key.P when args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) => "9to1.Browse.NewPrivateTab",
            Key.W when args.KeyModifiers.HasFlag(KeyModifiers.Control) => "9to1.Browse.CloseTab",
            Key.Tab when args.KeyModifiers.HasFlag(KeyModifiers.Control) =>
                args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "9to1.Browse.PreviousTab" : "9to1.Browse.NextTab",
            Key.R when args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) => "9to1.Browse.HardReload",
            Key.R when args.KeyModifiers.HasFlag(KeyModifiers.Control) => "9to1.Browse.Reload",
            Key.Right when args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift) &&
                _workspace.State.SplitOrientation == Haven.Core.SplitOrientation.Vertical => "9to1.Browse.WidenPrimaryPane",
            Key.Left when args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift) &&
                _workspace.State.SplitOrientation == Haven.Core.SplitOrientation.Vertical => "9to1.Browse.NarrowPrimaryPane",
            Key.Down when args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift) &&
                _workspace.State.SplitOrientation == Haven.Core.SplitOrientation.Horizontal => "9to1.Browse.WidenPrimaryPane",
            Key.Up when args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift) &&
                _workspace.State.SplitOrientation == Haven.Core.SplitOrientation.Horizontal => "9to1.Browse.NarrowPrimaryPane",
            Key.Left when args.KeyModifiers.HasFlag(KeyModifiers.Alt) => "9to1.Browse.Back",
            Key.Right when args.KeyModifiers.HasFlag(KeyModifiers.Alt) => "9to1.Browse.Forward",
            Key.Enter when args.Source is TextBox { Name: "BrowseAddressBox", IsFocused: true } => "9to1.Browse.Navigate",
            _ => null
        };
        if (command is null || _workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        await DispatchKeyboardCommandAsync(command);
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Key != Key.Tab || !args.KeyModifiers.HasFlag(KeyModifiers.Control) ||
            args.KeyModifiers.HasFlag(KeyModifiers.Alt) ||
            _originalClose is not null || _initialization is not { IsCompletedSuccessfully: true } ||
            _initialization.Result.State != CuiSceneAvailabilityState.Ready) return;
        var command = args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "9to1.Browse.PreviousTab" : "9to1.Browse.NextTab";
        if (_workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        _ = DispatchKeyboardCommandAsync(command);
    }

    private async Task DispatchKeyboardCommandAsync(string command)
    {
        try { await _workspace.DispatchAsync(command, null); }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse retained its original keyboard task: {0}", failure); }
    }
}

internal sealed partial class BrowseEngineViewport : ContentControl
{
    private readonly BrowseNativeWorkspace _workspace;
    private CuiSceneHost? _findKeyScope;
    private CuiContainerControl? _tabStrip;
    private Control[] _historyButtons = [];
    private Window? _menuWindow;
    private readonly CuiMaterialPanel _root = new();
    private readonly Grid _surfaces = new();
    private readonly Canvas _dragAnchorLayer = new() { ClipToBounds = false, IsHitTestVisible = false };
    private readonly CuiMaterialBorder _paneSplitDropPreview = new() { Name = "BrowsePaneSplitDropPreview",
        IsHitTestVisible = false, IsVisible = false, Opacity = .22, CornerRadius = new CornerRadius(12) };
    private readonly CuiMaterialBorder _tabDragAnchor = new() { Name = "BrowseTabDragAnchor", Width = 1, Height = 1, Background = Brushes.Transparent,
        IsHitTestVisible = false };
    private const double DividerWidth = 8;
    private readonly CuiContainerControl _splitDivider = new("Overlay")
        { Name = "BrowseSplitDivider", IsVisible = false, Focusable = true };
    private IPointer? _resizePointer;
    private (Guid First, Guid Second, Haven.Core.SplitOrientation Orientation, double Ratio) _resizeStart;
    private double _dragRatio;
    private readonly Dictionary<IBrowseEngineTab, Control> _originalViews = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IBrowseAppContentSession, Border> _originalAppViews = new(ReferenceEqualityComparer.Instance);
    private BrowseNativeWorkspace.TabRow? _tabDragSource;
    private IPointer? _tabDragPointer;
    private IInputElement? _tabDragCapture;
    private Point _tabDragStart;
    private bool _tabDragActive;
    private BrowseNativeWorkspace.TabRow? _tabDropTarget;
    private BrowseNativeWorkspace.TabDropZone _tabDropZone;
    private Popup? _tabDragPreview;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly CuiMaterialBorder _unavailableCard = new() { IsHitTestVisible = false };
    private CuiControlLoader? _cardLoader, _dragLoader;
    private readonly CuiViewModel _cardState = new();
    private BrowseNativeWorkspace.SavedBoardLocationAction? _savedBoardLocationAction;

    public BrowseEngineViewport(BrowseNativeWorkspace workspace, CuiThemePreferenceContext? theme = null)
    {
        _theme = theme;
        _workspace = workspace; _root.Children.Add(_surfaces); _root.Children.Add(_dragAnchorLayer);
        _dragAnchorLayer.Children.Add(_paneSplitDropPreview);
        _dragAnchorLayer.Children.Add(_tabDragAnchor); Content = _root;
        _surfaces.ColumnDefinitions = new ColumnDefinitions("*,1,*");
        _surfaces.RowDefinitions = new RowDefinitions("*,1,*");
        // Before real pane placement is known, center across the whole viewport.
        Grid.SetColumnSpan(_unavailableCard, 3); Grid.SetRowSpan(_unavailableCard, 3);
        _splitDivider.Bind(Border.BackgroundProperty, _splitDivider.GetResourceObservable("CuiLineBrush"));
        _splitDivider.Classes.Add("cui-hover-surface");
        Avalonia.Automation.AutomationProperties.SetName(_splitDivider, "Resize split panes");
        Avalonia.Automation.AutomationProperties.SetHelpText(_splitDivider, "Drag to resize or use the arrow keys. Double-click for equal panes.");
        _splitDivider.PointerPressed += BeginResize;
        _splitDivider.PointerMoved += PreviewResize;
        _splitDivider.PointerReleased += EndResize;
        _splitDivider.PointerCaptureLost += (_, _) => CancelResize();
        _splitDivider.KeyDown += ResizeKey;
        _surfaces.Children.Add(_unavailableCard); _surfaces.Children.Add(_splitDivider);
        AttachedToVisualTree += OnAttached; DetachedFromVisualTree += OnDetached;
    }
    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        _cardState.Set("Heading", "Opening your workspace…");
        _cardState.Set("Message", "Getting the selected tab ready.");
        ShowSavedBoardLocationAction(null);
        _workspace.ToolbarAnchor = ToolbarAnchor;
        _workspace.GroupAnchor = GroupAnchor;
        _workspace.TabClipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        _workspace.PropertyChanged += OnChanged; RefreshOriginalViews();
        // The same CUI scene owns standalone Browse and embedded Haven. Scope the
        // keyboard adapter here, rather than only to the standalone window.
        _findKeyScope = this.GetVisualAncestors().OfType<CuiSceneHost>().FirstOrDefault();
        if (_findKeyScope is not null)
        {
            var rows = _findKeyScope.GetVisualDescendants().OfType<CuiContainerControl>()
                .Where(control => control.Name is "BrowseTabStrip" or "BrowseNavigationBar").Take(2).ToArray();
            if (rows.Length == 2)
            {
                CuiToolTips.KeepClear(rows[0], rows[1]);
                CuiToolTips.KeepClear(rows[1], rows[0]);
            }
            // Even a button hidden by the initial narrow layout is retained by
            // its authored grid and must work after the window grows.
            var grid = rows.FirstOrDefault(row => row.Name == "BrowseNavigationBar")?.AuthoredChildren
                .OfType<CuiContainerControl>().FirstOrDefault(child => child.Name == "BrowseToolbarGrid");
            _historyButtons = grid?.AuthoredChildren.Where(button =>
                button.Name is "BrowseBackButton" or "BrowseForwardButton").ToArray() ?? [];
            foreach (var button in _historyButtons) button.ContextRequested += OnHistoryRequested;
            _findKeyScope.AddHandler(Button.ClickEvent, OnWindowAction, RoutingStrategies.Bubble);
            _findKeyScope.SizeChanged += OnSceneSizeChanged;
            UpdateHostChromeWidth(_findKeyScope.Bounds.Width);
            if (_workspace.IsEmbeddedHost)
            {
                _findKeyScope.ResourcesChanged += OnSceneResourcesChanged;
                RefreshHostTabColours();
            }
            _workspace.CaptureTabTransitionFocus = CaptureTabTransitionFocus;
            _findKeyScope.AddHandler(KeyDownEvent, OnTabStripKeyDown, RoutingStrategies.Tunnel);
            _findKeyScope.AddHandler(KeyDownEvent, OnAddressHintKey, RoutingStrategies.Tunnel);
            _workspace.AddressEditRequested += OnAddressEditRequested;
            _workspace.AddressCommitted += OnAddressCommitted;
            _findKeyScope.AddHandler(KeyDownEvent, OnTabSearchKeyDown, RoutingStrategies.Bubble);
            _findKeyScope.AddHandler(InputElement.PointerPressedEvent, OnCaptionPointerPressed, RoutingStrategies.Bubble);
            _findKeyScope.AddHandler(GotFocusEvent, OnTabStripGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
            _findKeyScope.AddHandler(LostFocusEvent, OnAddressLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
            UpdateTabStops(CurrentSceneFocus());
        }
        _findKeyScope?.AddHandler(KeyDownEvent, OnFindKeyDown, RoutingStrategies.Tunnel);
        _findKeyScope?.AddHandler(KeyDownEvent, OnHostedFindKey, RoutingStrategies.Bubble);
        _findKeyScope?.AddHandler(InputElement.PointerPressedEvent, OnTransientMenuPointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _menuWindow = TopLevel.GetTopLevel(this) as Window;
        if (_menuWindow is not null)
        {
            _menuWindow.PropertyChanged += OnMenuWindowChanged;
            _menuWindow.AddHandler(KeyDownEvent, OnAddressShortcut, RoutingStrategies.Bubble);
        }
        else _findKeyScope?.AddHandler(KeyDownEvent, OnAddressShortcut, RoutingStrategies.Bubble);
        _findKeyScope?.AddHandler(InputElement.PointerPressedEvent, OnTabPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _findKeyScope?.AddHandler(InputElement.PointerMovedEvent, OnTabPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _findKeyScope?.AddHandler(InputElement.PointerReleasedEvent, OnTabPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        _workspace.PropertyChanged -= OnChanged;
        _savedBoardLocationAction = null;
        _unavailableCard.Child = null;
        _cardLoader?.Dispose();
        _cardLoader = null;
        foreach (var original in _originalViews.Keys.OfType<IBrowseNativeSelectedEnginePresentation>())
            original.SetBrowsePagePresentation(false, false);
        CancelResize();
        foreach (var button in _historyButtons) button.ContextRequested -= OnHistoryRequested;
        _historyButtons = [];
        _workspace.ToolbarAnchor = null;
        _workspace.GroupAnchor = null;
        _workspace.TabClipboard = null;
        _workspace.SetHostChromeWidth(0);
        foreach (var source in _originalAppViews.Keys.OfType<IBrowseNativePageCommandSource>()) source.PageCommandSlot.SetHosted(false);
        if (_workspace.CaptureTabTransitionFocus == CaptureTabTransitionFocus)
            _workspace.CaptureTabTransitionFocus = null;
        _workspace.DismissTransientMenus();
        if (_menuWindow is not null)
        {
            _menuWindow.PropertyChanged -= OnMenuWindowChanged;
            _menuWindow.RemoveHandler(KeyDownEvent, OnAddressShortcut);
        }
        _workspace.AddressEditRequested -= OnAddressEditRequested;
        _workspace.AddressCommitted -= OnAddressCommitted;
        _menuWindow = null;
        if (_findKeyScope is not null)
        {
            _findKeyScope.RemoveHandler(Button.ClickEvent, OnWindowAction);
            _findKeyScope.SizeChanged -= OnSceneSizeChanged;
            _findKeyScope.ResourcesChanged -= OnSceneResourcesChanged;
        }
        _findKeyScope?.RemoveHandler(InputElement.PointerPressedEvent, OnTransientMenuPointerPressed);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnFindKeyDown);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnHostedFindKey);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnTabStripKeyDown);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnAddressHintKey);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnAddressShortcut);
        _findKeyScope?.RemoveHandler(KeyDownEvent, OnTabSearchKeyDown);
        _findKeyScope?.RemoveHandler(InputElement.PointerPressedEvent, OnCaptionPointerPressed);
        _findKeyScope?.RemoveHandler(GotFocusEvent, OnTabStripGotFocus);
        _findKeyScope?.RemoveHandler(LostFocusEvent, OnAddressLostFocus);
        _findKeyScope?.RemoveHandler(InputElement.PointerPressedEvent, OnTabPointerPressed);
        _findKeyScope?.RemoveHandler(InputElement.PointerMovedEvent, OnTabPointerMoved);
        _findKeyScope?.RemoveHandler(InputElement.PointerReleasedEvent, OnTabPointerReleased);
        ClearTabDrag();
        _tabStrip = null;
        _findKeyScope = null;
    }
    private void OnSceneSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateHostChromeWidth(args.NewSize.Width);

    private void OnSceneResourcesChanged(object? sender, ResourcesChangedEventArgs args)
    {
        if (_findKeyScope is { } scope) UpdateHostChromeWidth(scope.Bounds.Width);
        RefreshHostTabColours();
    }

    private void UpdateHostChromeWidth(double width)
    {
        var scale = _workspace.IsEmbeddedHost && _findKeyScope is { } scope ? CuiInterfaceScale.For(scope) : 1;
        _workspace.SetHostChromeWidth(CuiInterfaceScale.LogicalWidth(width, scale));
        if (_findKeyScope is { } actualScope)
            _workspace.SetSearchViewport(CuiInterfaceScale.LogicalWidth(width, scale),
                CuiInterfaceScale.LogicalWidth(actualScope.Bounds.Height, scale));
    }

    private TextBox? AddressControl()
    {
        var toolbar = _findKeyScope?.GetVisualDescendants().OfType<CuiContainerControl>()
            .FirstOrDefault(control => control.Name == "BrowseNavigationBar");
        return toolbar?.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(control => control.Name == "BrowseAddressBox" && control.IsEffectivelyVisible &&
                control.IsEffectivelyEnabled && !control.IsReadOnly);
    }

    private void OnAddressCommitted()
    {
        var tab = _workspace.State.SelectedTabId;
        Dispatcher.UIThread.Post(() =>
        {
            if (_findKeyScope is null || !_workspace.IsReady || _workspace.State.SelectedTabId != tab ||
                _workspace.HasOpenTransientMenu || AddressControl() is not { IsFocused: true } current ||
                !_workspace.TryGetValue("HasAddressDraft", out var draft) || draft is not false) return;
            current.SelectionStart = current.SelectionEnd = current.Text?.Length ?? 0;
            // Never steal focus from a newly mounted app, a dialog or a newer edit.
            if (_workspace.State.SelectedTab.Address.IsWeb &&
                _workspace.OriginalChrome.ObserveOriginalEngine(tab) is IBrowseNativeEngineTab engine &&
                engine.OriginalNativeView.Focus()) return;
            TopLevel.GetTopLevel(current)?.FocusManager?.Focus(null);
        }, DispatcherPriority.Loaded);
    }

    private void OnAddressEditRequested()
    {
        var tab = _workspace.State.SelectedTabId;
        // Allow the menu to release its focus scope before returning to the draft.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_workspace.IsReady || _workspace.HasOpenTransientMenu || _workspace.State.SelectedTabId != tab ||
                AddressControl() is not { } address || address.IsFocused || !address.Focus()) return;
            if (_workspace.TryGetValue("HasAddressDraft", out var draft) && draft is true)
                address.SelectionStart = address.SelectionEnd = address.CaretIndex = address.Text?.Length ?? 0;
            else address.SelectAll();
        }, DispatcherPriority.Input);
    }

    private async void OnAddressHintKey(object? sender, KeyEventArgs args)
    {
        if (!args.Handled && args.KeyModifiers == KeyModifiers.None && _workspace.HasAskPicker &&
            args.Source is TextBox { Name: "BrowseAddressBox", IsFocused: true } query &&
            ReferenceEquals(query, AddressControl()) && _workspace.HandleAskPickerKey(args.Key))
        {
            args.Handled = true;
            return;
        }
        if (!args.Handled && _workspace.IsEmbeddedHost && _workspace.CanUseHostShortcuts &&
            _workspace.State.SelectedTab.Address.IsWeb && args.Source is not TextBox && _workspace.AddressGesture(args))
        {
            OnAddressShortcut(sender, args);
            return;
        }
        if (!args.Handled && _workspace.IsEmbeddedHost && _workspace.CanUseHostShortcuts &&
            _workspace.TabGesture(args) is { } switchTab)
        {
            if (_workspace.IsActionAvailable(switchTab) != true) return;
            args.Handled = true;
            try { await _workspace.DispatchAsync(switchTab, null); }
            catch (Exception failure) { System.Diagnostics.Trace.TraceError("Could not switch tabs: {0}", failure); }
            return;
        }
        if (args.Handled || args.KeyModifiers != KeyModifiers.None || args.Key is not (Key.Tab or Key.Escape) ||
            !_workspace.OffersWeb || _workspace.HasOpenTransientMenu ||
            args.Source is not TextBox { Name: "BrowseAddressBox", IsFocused: true } input ||
            !ReferenceEquals(input, AddressControl())) return;
        if (args.Key == Key.Escape)
        {
            args.Handled = _workspace.DismissAddressSuggestion();
            return;
        }
        const string command = "9to1.Browse.SearchWeb";
        if (_workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        try { await _workspace.DispatchAsync(command, null); }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Could not switch to Web: {0}", failure); }
    }

    private async void OnAddressShortcut(object? sender, KeyEventArgs args)
    {
        var focusAddress = _workspace.AddressGesture(args);
        var discardDraft = args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None &&
            args.Source is TextBox { Name: "BrowseAddressBox", IsFocused: true };
        var mode = args.KeyModifiers == KeyModifiers.Alt ? args.Key switch
        {
            Key.D1 => "9to1.Browse.SearchHome",
            Key.D2 => "9to1.Browse.SearchWeb",
            Key.D3 => "9to1.Browse.SearchFiles",
            Key.D4 => "9to1.Browse.SearchAsk",
            _ => null
        } : null;
        if (args.Handled || !(focusAddress || discardDraft || mode is not null) || !_workspace.IsReady ||
            _workspace.HasOpenTransientMenu || _findKeyScope is not { } scope ||
            args.Source is not Control source) return;
        // Respect focussed child controls, popups and independent scopes. A new
        // tab can also receive a shortcut on the active window before first focus.
        if (source is Window window)
        {
            if (!ReferenceEquals(window, _menuWindow) || !window.IsActive || CurrentSceneFocus() is not (null or Window)) return;
        }
        else if (!scope.IsVisualAncestorOf(source) || !ReferenceEquals(source, CurrentSceneFocus()) ||
            source.GetSelfAndVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, scope))
                .Any(ancestor => ancestor is IFocusScope or OverlayPopupHost)) return;
        if (AddressControl() is not { } address) return;
        if (mode is not null)
        {
            if (_workspace.IsActionAvailable(mode) != true) return;
            args.Handled = true;
            try { await _workspace.DispatchAsync(mode, null); }
            catch (Exception failure) { System.Diagnostics.Trace.TraceError("Could not change address mode: {0}", failure); }
            return;
        }
        if (discardDraft)
        {
            const string discard = "9to1.Browse.DiscardAddress";
            if (!ReferenceEquals(source, address) || _workspace.IsActionAvailable(discard) != true) return;
            args.Handled = true;
            try
            {
                await _workspace.DispatchAsync(discard, null);
                if (address.IsFocused)
                    TabTitles().FirstOrDefault(title => TabStableKey(title) == _workspace.State.SelectedTabId.ToString("D"))?.Focus();
            }
            catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse could not discard the address draft: {0}", failure); }
            return;
        }
        if (!address.IsFocused && !address.Focus(NavigationMethod.Tab)) return;
        // CUI reveals its editable value on focus. Select the real route or the retained draft.
        address.SelectAll();
        args.Handled = true;
    }

    private void RefreshHostTabColours()
    {
        if (_findKeyScope is not { } scope ||
            !scope.TryFindResource("CuiPanelBrush", out var chrome) || chrome is not ISolidColorBrush backing ||
            !scope.TryFindResource("CuiTextBrush", out var text) || text is not ISolidColorBrush ink ||
            !scope.TryFindResource("CuiTextSoftBrush", out var secondary) || secondary is not ISolidColorBrush softInk) return;
        var highContrast = scope.TryFindResource("CuiHighContrast", out var contrast) && contrast is true;
        var professional = scope.TryFindResource("CuiTheme", out var theme) && theme is CuiTheme.Professional;
        var selected = scope.TryFindResource(professional ? "CuiAccentPrimaryBrush" : "CuiSelectionBrush", out var fill) &&
            fill is ISolidColorBrush selectedBrush ? selectedBrush.Color : (Color?)null;
        var activeText = professional && scope.TryFindResource("CuiAccentPrimaryForegroundBrush", out var foreground) &&
            foreground is ISolidColorBrush activeInk ? activeInk.Color : (Color?)null;
        var shade = scope.TryFindResource("CuiChromeInsetBrush", out var inset) && inset is ISolidColorBrush shadeBrush
            ? shadeBrush.Color : Colors.Transparent;
        _workspace.SetHostTabColours(backing.Color, ink.Color, softInk.Color, highContrast, selected, shade, activeText);
    }

    private Action<Guid?>? CaptureTabTransitionFocus(Guid? closingTab)
    {
        if (_findKeyScope is not { } scope || TopLevel.GetTopLevel(scope) is not { } topLevel ||
            topLevel.FocusManager is not { } focusManager) return null;
        var originalFocus = focusManager.GetFocusedElement();
        if (originalFocus is Control focused && TopLevel.GetTopLevel(focused) != topLevel) return null;
        if (closingTab is { } closedId && closedId != _workspace.State.SelectedTabId)
        {
            // CUI retains a surviving focused control through its busy gate. Redirect focus
            // after a background close only when the removed row itself was focused.
            var row = (originalFocus as Control)?.GetVisualAncestors().OfType<CuiContainerControl>()
                .FirstOrDefault(control => control.Name == "BrowseTabRow");
            var title = row?.AuthoredChildren.OfType<Button>().FirstOrDefault(button => button.Name == "BrowseTabButton");
            if (title is null || !TryGetTabRow(title, out var current) || current?.Key != closedId.ToString("D")) return null;
        }
        var focusChanged = false;
        var window = topLevel as Window;
        if (window is not null) window.Deactivated += OnDeactivated;
        var observation = InputElement.GotFocusEvent.AddClassHandler<InputElement>((_, args) =>
        {
            if (!ReferenceEquals(args.Source, originalFocus)) focusChanged = true;
        }, handledEventsToo: true);
        return target =>
        {
            observation.Dispose();
            if (window is not null) window.Deactivated -= OnDeactivated;
            var focus = focusManager.GetFocusedElement();
            if (target is not { } tabId || focusChanged || !ReferenceEquals(_findKeyScope, scope) || !scope.IsAttachedToVisualTree() ||
                focus is not null && !ReferenceEquals(focus, originalFocus)) return;
            var key = tabId.ToString("D");
            var selected = scope.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.Name == "BrowseTabButton" && TryGetTabRow(button, out var row) && row?.Key == key);
            selected?.Focus(NavigationMethod.Tab);
        };

        void OnDeactivated(object? sender, EventArgs args) => focusChanged = true;
    }
    private Control? CurrentSceneFocus() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
    private static CuiContainerControl? TabRowContainer(Control? control) => control?.GetVisualAncestors()
        .OfType<CuiContainerControl>().FirstOrDefault(parent => parent.Name == "BrowseTabRow");
    private IEnumerable<Button> TabTitles()
    {
        _tabStrip ??= _findKeyScope?.GetVisualDescendants().OfType<CuiContainerControl>()
            .FirstOrDefault(control => control.Name == "BrowseTabStrip");
        return _tabStrip?.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "BrowseTabButton")
            ?? Enumerable.Empty<Button>();
    }

    private void OnTabStripGotFocus(object? sender, FocusChangedEventArgs args)
    {
        if (args.Source is TextBox { Name: "BrowseAddressBox" } box && ReferenceEquals(box, AddressControl()))
        {
            _workspace.ObserveAddressFocus(true);
            if (!_workspace.State.SelectedTab.Address.IsWeb &&
                _workspace.TryGetValue("HasAddressDraft", out var draft) && draft is false)
                box.SelectAll();
        }
        if (args.Source is Control input) _workspace.ObserveHostedInput(input);
        UpdateTabStops(args.Source as Control);
    }

    private void OnAddressLostFocus(object? sender, FocusChangedEventArgs args)
    {
        if (args.Source is not TextBox { Name: "BrowseAddressBox" }) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_findKeyScope is null || !_workspace.IsReady) return;
            var focus = CurrentSceneFocus();
            var inBar = focus?.GetSelfAndVisualAncestors().OfType<Control>().Any(c => c.Name == "BrowseOmnibox") == true;
            if (!inBar) _workspace.ObserveAddressFocus(false);
        }, DispatcherPriority.Input);
    }

    private void UpdateTabStops(Control? focus)
    {
        var focusedRow = TabRowContainer(focus);
        var selectedKey = _workspace.State.SelectedTabId.ToString("D");
        foreach (var title in TabTitles())
        {
            var row = TabRowContainer(title)!;
            var tabStop = focusedRow is not null ? ReferenceEquals(row, focusedRow) :
                TabStableKey(title) == selectedKey;
            // The compound row paints the whole tab. Keep the close button's
            // distinct focus indicator when it is the active keyboard target.
            if (row.CompoundFocusEnabled && title.FocusAdorner != null)
                CuiPropertyPresentation.Set(title, "FocusAdorner", null, CuiPropertyLevel.Overlay, "Tab row focus");
            title.IsTabStop = tabStop;
            foreach (var close in row.AuthoredChildren.OfType<Button>().Where(button => button.Name == "BrowseCloseTabRowButton"))
                close.IsTabStop = tabStop;
        }
    }

    private void OnTabStripKeyDown(object? sender, KeyEventArgs args)
    {
        if (!_workspace.IsReady || args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Left or Key.Right or Key.Home or Key.End) ||
            CurrentSceneFocus() is not Button { Name: "BrowseTabButton" } source) return;
        var titles = TabTitles().Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
        var current = Array.IndexOf(titles, source);
        if (current < 0) return;
        var destination = args.Key switch
        {
            Key.Left => (current + titles.Length - 1) % titles.Length,
            Key.Right => (current + 1) % titles.Length,
            Key.Home => 0,
            _ => titles.Length - 1
        };
        args.Handled = titles[destination].Focus(NavigationMethod.Directional);
        if (args.Handled) TabRowContainer(titles[destination])?.BringIntoView();
    }
    private void OnTransientMenuPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (!_workspace.HasOpenTransientMenu && !_workspace.HasAskPicker) return;
        var source = args.Source as Control;
        // Native submenu content may return through the logical owner rather than
        // the visual tree. Check both; never treat an inside submenu press as outside.
        var controls = source is null ? Enumerable.Empty<Control>() :
            source.GetVisualAncestors().OfType<Control>().Concat(source.GetLogicalAncestors().OfType<Control>()).Prepend(source);
        if (_workspace.HasAskPicker)
        {
            if (controls.Any(control => control.Name is "BrowseAskPanel" or "BrowseOmnibox")) return;
            _workspace.DismissAskPicker();
            if (!_workspace.HasOpenTransientMenu) return;
        }
        if (controls.Any(control => control.Name is "BrowseFindPageSection" or "BrowseBookmarkEditor" or "BrowseNavigationMenu" or "BrowseToolbarOverflow" or "BrowseToolbarOverflowButton" or "BrowseToolbarItem" or "BrowseSiteDetails" or "BrowseSiteControl" or "BrowseProfileOverlay" or "BrowseManageUsersOverlay" or "HavenProfileButton" or "BrowseOverflowButton"
            or "BrowseTabSearchOverlay" or "BrowseTabSearchButton" or "BrowseWindowMenu" or "BrowseCaptionDragRegion" or "BrowseTabNameOverlay" or "BrowseTabGroupMoveOverlay")) return;
        _workspace.DismissTransientMenus();
        // Preserve the original pointer target/default action and its focus/caret.
    }

    private void OnMenuWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Window.WindowStateProperty && _menuWindow?.WindowState == WindowState.Minimized)
            _workspace.DismissTransientMenus();
    }

    private Point? GroupAnchor(string key)
    {
        if (_findKeyScope is not { } scope) return null;
        var button = scope.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.Name == "BrowseToolbarItem" && control.IsEffectivelyVisible &&
            control.DataContext is CakeOS.Cui.ICuiBindingContext item &&
            item.TryGetValue("action.Key", out var actual) && Equals(actual, key));
        return LogicalAnchor(button, scope);
    }

    private Point? ToolbarAnchor(string name)
    {
        if (_findKeyScope is not { } scope) return null;
        var button = scope.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.Name == name && control.IsEffectivelyVisible);
        return LogicalAnchor(button, scope);
    }

    private Point? LogicalAnchor(Control? button, CuiSceneHost scope)
    {
        if (button == null || button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height), scope) is not { } point)
            return null;
        var scale = _workspace.IsEmbeddedHost ? CuiInterfaceScale.For(scope) : 1;
        return new Point(CuiInterfaceScale.LogicalWidth(point.X, scale), CuiInterfaceScale.LogicalWidth(point.Y, scale));
    }

    private async void OnHistoryRequested(object? sender, ContextRequestedEventArgs args)
    {
        var command = sender is Control { Name: "BrowseBackButton" } ? "9to1.Browse.BackHistory" : "9to1.Browse.ForwardHistory";
        if (_workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        try { await _workspace.DispatchAsync(command, null); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("History unavailable: {0}", error.GetType().Name); }
    }

    private string? _lastPressedTab;
    private async void OnTabPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        var previous = _lastPressedTab;
        _lastPressedTab = null;
        if (!_workspace.IsReady || args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            !TryFindTabRow(args.Source, out _, out var row)) return;
        ClearTabDrag();
        if (args.ClickCount == 1) _lastPressedTab = row.Key;
        if (args.ClickCount == 2 && previous == row.Key && _workspace.CanDoubleClickClose(row) &&
            _workspace.IsActionAvailable("9to1.Browse.CloseTabRow") == true)
        {
            args.Handled = true;
            try { await _workspace.DispatchAsync("9to1.Browse.CloseTabRow", row.Target); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Close tab failed: {0}", error.GetType().Name); }
            return;
        }
        _tabDragSource = row; _tabDragPointer = args.Pointer; _tabDragCapture = args.Pointer.Captured; _tabDragStart = args.GetPosition(this); _tabDragActive = false;
        // Capture loss is direct and does not reach the scene when capture moves
        // between sibling controls. Observe the exact captured input owner.
        if (_tabDragCapture is InputElement captured)
            captured.AddHandler(InputElement.PointerCaptureLostEvent, OnTabPointerCaptureLost, RoutingStrategies.Direct);
    }
    private void OnTabPointerMoved(object? sender, PointerEventArgs args)
    {
        if (_tabDragSource is null || !ReferenceEquals(_tabDragPointer, args.Pointer) ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!_tabDragActive)
        {
            var position = args.GetPosition(this);
            var deltaX = position.X - _tabDragStart.X; var deltaY = position.Y - _tabDragStart.Y;
            if (deltaX * deltaX + deltaY * deltaY < 64) return;
            _tabDragActive = true;
            // The title Button takes capture after the tunnelling press handler.
            // Observe that actual owner once dragging starts, so release/cancel
            // also clears its pressed state without dispatching a tab click.
            if (_tabDragCapture is null && args.Pointer.Captured is InputElement owner)
            {
                _tabDragCapture = owner;
                owner.AddHandler(InputElement.PointerCaptureLostEvent, OnTabPointerCaptureLost, RoutingStrategies.Direct);
            }
            ShowTabDragPreview(args.GetPosition(this));
        }
        else MoveTabDragAnchor(args.GetPosition(this));
        UpdateTabDropTarget(args.GetPosition(_findKeyScope));
        args.Handled = true;
    }
    private async void OnTabPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        var source = _tabDragSource;
        if (source is null || !ReferenceEquals(_tabDragPointer, args.Pointer)) return;
        var wasDrag = _tabDragActive;
        if (wasDrag && _findKeyScope is { } currentScope) UpdateTabDropTarget(args.GetPosition(currentScope));
        var target = _tabDropTarget;
        var zone = _tabDropZone;
        ClearTabDrag();
        if (!wasDrag) return;
        if (!_workspace.IsCurrentTabRow(source)) return;
        args.Handled = true;
        if (target is null || zone is BrowseNativeWorkspace.TabDropZone.None or BrowseNativeWorkspace.TabDropZone.Invalid ||
            !_workspace.IsCurrentTabRow(target)) return;
        try
        {
            await _workspace.ApplyTabDropAsync(source, target, zone);
        }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Browse retained its original tab-drop task: {0}", failure); }
    }
    private bool TryFindTabRow(object? source, out Button button, out BrowseNativeWorkspace.TabRow row)
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
            if (control is Button candidate && candidate.Name == "BrowseTabButton")
            {
                if (TryGetTabRow(candidate, out var current) && current is not null)
                { button = candidate; row = current; return true; }
                break;
            }
        button = null!; row = null!; return false;
    }
    private bool TryGetTabRow(Button button, out BrowseNativeWorkspace.TabRow? row)
    {
        row = null;
        return TabStableKey(button) is { } key && _workspace.TryGetCurrentTabRow(key, out row);
    }
    private static string? TabStableKey(Button button)
    {
        var stableId = CuiRuntimeIdentity.GetStableId(button);
        if (stableId is null) return null;
        var marker = stableId.LastIndexOf("|key:", StringComparison.Ordinal);
        if (marker < 0) return null;
        var valueStart = marker + 5;
        var lengthEnd = stableId.IndexOf(':', valueStart);
        if (lengthEnd < 0 || !int.TryParse(stableId.AsSpan(valueStart, lengthEnd - valueStart), out var length) || length < 1)
            return null;
        var keyStart = lengthEnd + 1;
        return length <= stableId.Length - keyStart ? stableId.Substring(keyStart, length) : null;
    }
    private void OnTabPointerCaptureLost(object? sender, PointerCaptureLostEventArgs args)
    {
        if (ReferenceEquals(_tabDragPointer, args.Pointer)) ClearTabDrag();
    }
    private void ShowTabDragPreview(Point position)
    {
        if (_tabDragSource is not { } source || _findKeyScope == null) return;
        MoveTabDragAnchor(position);
        if (_tabDragPreview is null)
        {
            var dragState = new CuiViewModel();
            dragState.Set("Title", source.Label);
            var preview = LoadPresentation(ref _dragLoader, dragState, """
                <Cui><Theme Name="user_preference"><Page>
                  <Container Type="Overlay" Width="190" Height="34" Padding="12 4" CornerRadius="8" BorderWidth="2"
                             BorderColor="{Resource CuiAccentBrush}" Background="{Resource CuiPanelBrush}" Opacity="0.92" IsHitTestVisible="False">
                    <Text Text="{Binding Title}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" FontSize="13" />
                  </Container>
                </Page></Theme></Cui>
                """, "BrowseTabPreview.cui");
            _tabDragPreview = new Popup { PlacementTarget = _tabDragAnchor, Placement = PlacementMode.Bottom, IsLightDismissEnabled = false,
                IsHitTestVisible = false, TakesFocusFromNativeControl = false, Child = preview };
            CuiPopupPresentation.RequestNonInteractive(_tabDragPreview);
            _root.Children.Add(_tabDragPreview);
        }
        _tabDragPreview.IsOpen = true;
    }
    private void MoveTabDragAnchor(Point position)
    {
        Canvas.SetLeft(_tabDragAnchor, position.X);
        Canvas.SetTop(_tabDragAnchor, position.Y);
    }
    private void UpdateTabDropTarget(Point point)
    {
        _paneSplitDropPreview.IsVisible = false;
        if (_findKeyScope is not { } scope || !_tabDragActive)
        { _workspace.SetTabDropIndicator(null, BrowseNativeWorkspace.TabDropZone.None); _tabDropTarget = null; _tabDropZone = BrowseNativeWorkspace.TabDropZone.None; return; }
        // Hit-test the actual clipped viewport, so overflow arrows and rows
        // outside its visible bounds cannot receive a drop. Avoid scanning the
        // entire app scene for every held pointer movement.
        var hit = scope.InputHitTest(point) as Visual;
        var rowControl = hit?.GetSelfAndVisualAncestors().OfType<CuiContainerControl>()
            .FirstOrDefault(control => control.Name == "BrowseTabRow");
        var button = rowControl?.AuthoredChildren.OfType<Button>().FirstOrDefault(control => control.Name == "BrowseTabButton");
        if (rowControl is not null && button is not null && rowControl.TranslatePoint(default, scope) is { } origin &&
            TryGetTabRow(button, out var row) && row is not null)
        {
            var relativeX = Math.Clamp((point.X - origin.X) / Math.Max(1, rowControl.Bounds.Width), 0, 1);
            var zone = relativeX < .15 ? BrowseNativeWorkspace.TabDropZone.SwapBefore :
                relativeX < .35 ? BrowseNativeWorkspace.TabDropZone.SplitBefore :
                relativeX < .65 ? BrowseNativeWorkspace.TabDropZone.Group :
                relativeX < .85 ? BrowseNativeWorkspace.TabDropZone.SplitAfter : BrowseNativeWorkspace.TabDropZone.SwapAfter;
            if (_tabDragSource is not null && !_workspace.CanDropTabRows(_tabDragSource, row, zone))
                zone = BrowseNativeWorkspace.TabDropZone.Invalid;
            _tabDropTarget = row; _tabDropZone = zone; _workspace.SetTabDropIndicator(row, zone); return;
        }
        if (TrySetPaneSplitDropTarget(scope, point, hit)) return;
        _tabDropTarget = null; _tabDropZone = BrowseNativeWorkspace.TabDropZone.None;
        _workspace.SetTabDropIndicator(null, BrowseNativeWorkspace.TabDropZone.None);
    }

    private bool TrySetPaneSplitDropTarget(CuiSceneHost scope, Point point, Visual? hit)
    {
        // Page-edge drops use the same current tab identities and split permission as
        // strip drops. Overlays, the centre, and an already split page do not admit one.
        if (_tabDragSource is not { } source || _workspace.HasOpenTransientMenu ||
            _workspace.State.PaneTabIds.Count != 0 || hit is null ||
            !(ReferenceEquals(hit, this) || this.IsVisualAncestorOf(hit) || hit.IsVisualAncestorOf(this)) ||
            scope.TranslatePoint(point, this) is not { } local ||
            !new Rect(default, Bounds.Size).Contains(local) ||
            !_workspace.TryGetCurrentTabRow(_workspace.State.SelectedTabId.ToString("D"), out var target) || target is null)
            return false;
        var edge = Math.Clamp(Bounds.Width * .12, 36, 96);
        var zone = local.X <= edge ? BrowseNativeWorkspace.TabDropZone.SplitBefore :
            local.X >= Bounds.Width - edge ? BrowseNativeWorkspace.TabDropZone.SplitAfter : BrowseNativeWorkspace.TabDropZone.None;
        if (zone == BrowseNativeWorkspace.TabDropZone.None || !_workspace.CanDropTabRows(source, target, zone)) return false;
        _tabDropTarget = target; _tabDropZone = zone;
        _workspace.SetTabDropIndicator(target, zone);
        _paneSplitDropPreview.Background = scope.TryFindResource("CuiAccentBrush", out var accent) && accent is IBrush brush
            ? brush : new SolidColorBrush(Color.Parse("#5585ef"));
        _paneSplitDropPreview.Width = Bounds.Width / 2;
        _paneSplitDropPreview.Height = Bounds.Height;
        Canvas.SetLeft(_paneSplitDropPreview, zone == BrowseNativeWorkspace.TabDropZone.SplitBefore ? 0 : Bounds.Width / 2);
        Canvas.SetTop(_paneSplitDropPreview, 0);
        _paneSplitDropPreview.IsVisible = true;
        return true;
    }

    private void ClearTabDrag()
    {
        _paneSplitDropPreview.IsVisible = false;
        var preview = _tabDragPreview;
        var target = _tabDropTarget;
        var pointer = _tabDragPointer; var capture = _tabDragCapture; var wasDrag = _tabDragActive;
        _tabDragPreview = null; _tabDropTarget = null; _tabDropZone = BrowseNativeWorkspace.TabDropZone.None;
        _tabDragSource = null; _tabDragPointer = null; _tabDragCapture = null; _tabDragActive = false;
        if (capture is InputElement captured)
            captured.RemoveHandler(InputElement.PointerCaptureLostEvent, OnTabPointerCaptureLost);
        if (preview is not null)
        {
            preview.IsOpen = false; preview.Child = null; _root.Children.Remove(preview);
            _dragLoader?.Dispose();
            _dragLoader = null;
        }
        // Capture loss resets the donor Button's pressed state even when the
        // drag consumed release or was cancelled before release. A normal click
        // keeps its capture so the Button can still perform its own release.
        if (wasDrag && pointer is not null && capture is not null && ReferenceEquals(pointer.Captured, capture))
            pointer.Capture(null);
        target?.SetDropZone(BrowseNativeWorkspace.TabDropZone.None);
        _workspace.SetTabDropIndicator(null, BrowseNativeWorkspace.TabDropZone.None);
    }
    // Let the app process its own document shortcuts before offering a
    // field-scoped fallback for unhandled 9UI text input gestures.
    private async void OnHostedFindKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.KeyModifiers != KeyModifiers.Control || args.Key is not (Key.F or Key.H) ||
            args.Source is not TextBox box || !ReferenceEquals(_workspace.SearchDraft(), box)) return;
        var command = args.Key == Key.F ? "9to1.Browse.OpenFind" : "9to1.Browse.OpenReplace";
        if (_workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        try { await _workspace.DispatchAsync(command, null); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Find failed: {0}", error.GetType().Name); }
    }

    private async void OnFindKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.F or Key.F3 or Key.Escape or Key.Enter)) return;
        if (_resizePointer != null && args.Key == Key.Escape)
        { CancelResize(); args.Handled = true; return; }
        if (!args.Handled && args.Key == Key.Escape && _workspace.HasAskPicker)
        { _workspace.DismissAskPicker(); args.Handled = true; return; }
        if (_tabDragActive && args.Key == Key.Escape)
        { ClearTabDrag(); args.Handled = true; return; }
        if (args.Handled || !_workspace.IsReady || _findKeyScope is not { } scope) return;
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && _workspace.HasOpenTransientMenu)
        {
            // Search Escape is handled after the focused child; an editor or menu's own
            // cancellation keeps its normal priority over the host search surface.
            if (_workspace.TabSearchOpen) return;
            var closingFind = _findVisible;
            var previous = closingFind ? _workspace.SearchDraft() : null;
            _workspace.DismissTransientMenus(returnFromSubmenu: true);
            if (previous != null) previous.Focus();
            else if (closingFind && _workspace.State.SelectedTab.Address.IsWeb && _workspace.OriginalChrome.ObserveOriginalEngine(_workspace.State.SelectedTabId) is IBrowseNativeEngineTab renderer)
                renderer.OriginalNativeView.Focus();
            args.Handled = true;
            return;
        }
        var findBox = scope.GetLogicalDescendants().OfType<TextBox>()
            .SingleOrDefault(control => control.Name == "BrowseFindBox");
        var inFindBox = findBox?.IsFocused == true;
        var inReplaceBox = _findVisible && args.Source is TextBox { Name: "BrowseReplaceBox", IsFocused: true };
        var closeFind = args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && inFindBox;
        // Native apps keep their own Ctrl+F/F3/editor shortcuts. Only a real selected
        // web renderer with the existing find capability admits browser page search.
        if (!closeFind && !inFindBox && !inReplaceBox && (!_workspace.State.SelectedTab.Address.IsWeb ||
            _workspace.IsActionAvailable("9to1.Browse.FindNext") != true)) return;
        var command = args.Key switch
        {
            Key.F when args.KeyModifiers == KeyModifiers.Control => "9to1.Browse.OpenFind",
            Key.F3 when args.KeyModifiers == KeyModifiers.None => "9to1.Browse.FindNext",
            Key.F3 when args.KeyModifiers == KeyModifiers.Shift => "9to1.Browse.FindPrevious",
            Key.Enter when inReplaceBox && args.KeyModifiers == KeyModifiers.None => "9to1.Browse.ReplaceMatch",
            Key.Enter when inFindBox && args.KeyModifiers == KeyModifiers.None => "9to1.Browse.FindNext",
            Key.Enter when inFindBox && args.KeyModifiers == KeyModifiers.Shift => "9to1.Browse.FindPrevious",
            Key.Escape when closeFind => "9to1.Browse.CloseProfileMenu",
            _ => null
        };
        if (command is null || _workspace.IsActionAvailable(command) != true) return;
        args.Handled = true;
        var tabId = _workspace.State.SelectedTabId;
        try
        {
            await _workspace.DispatchAsync(command, null);
            if (!_workspace.IsReady || _workspace.State.SelectedTabId != tabId) return;
            if (command == "9to1.Browse.OpenFind")
                await _workspace.FocusFindControlAsync(() =>
                {
                    if (!ReferenceEquals(_findKeyScope, scope) || _workspace.State.SelectedTabId != tabId ||
                        !_workspace.TryGetValue("FindPageOpen", out var open) || open is not true) return;
                    var current = scope.GetLogicalDescendants().OfType<TextBox>()
                        .SingleOrDefault(control => control.Name == "BrowseFindBox");
                    if (current?.IsEffectivelyVisible == true) { current.Focus(); current.SelectAll(); }
                });
            else if (closeFind && _workspace.OriginalChrome.ObserveOriginalEngine(tabId) is IBrowseNativeEngineTab native)
                native.OriginalNativeView.Focus();
        }
        catch (Exception failure)
        { System.Diagnostics.Trace.TraceError("Browse retained its original page-find task: {0}", failure); }
    }
    private bool _findVisible;
    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        var showFind = _workspace.FindVisible;
        if (showFind && !_findVisible && _findKeyScope is { } scope)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_findKeyScope, scope) || !_findVisible) return;
                var box = scope.GetLogicalDescendants().OfType<TextBox>()
                    .FirstOrDefault(control => control.Name == "BrowseFindBox" && control.IsEffectivelyVisible);
                if (box?.Focus() == true) box.SelectAll();
            }, DispatcherPriority.Loaded);
        }
        _findVisible = showFind;
        if (_tabDragSource is not null && !IsTabDragContextCurrent()) ClearTabDrag();
        RefreshOriginalViews();
        UpdateTabStops(CurrentSceneFocus());
        ObserveTabSearchFocus();
        ObserveTabNameFocus();
    }
    private bool IsTabDragContextCurrent()
    {
        if (!_workspace.IsReady || _tabDragSource is not { } source || !_workspace.IsCurrentTabRow(source)) return false;
        if (_tabDropTarget is not { } target) return true;
        if (!_workspace.IsCurrentTabRow(target)) return false;
        return _tabDropZone is BrowseNativeWorkspace.TabDropZone.None or BrowseNativeWorkspace.TabDropZone.Invalid ||
            _workspace.CanDropTabRows(source, target, _tabDropZone);
    }
    private (bool Split, Haven.Core.SplitOrientation Orientation, double Ratio)? _renderedPaneLayout;

    private async void OnDocumentAssistantRequested(object? sender, EventArgs args)
    {
        if (!_workspace.IsReady || _workspace.State.SelectedTab.Privacy != Haven.Core.BrowserTabPrivacy.Standard ||
            !_workspace.OriginalChrome.TryObserveOriginalAppContent(_workspace.State.SelectedTabId, out var appOwner) ||
            appOwner is not IBrowseNativeAppContentSession { IsPublicationCurrent: true } owner ||
            !ReferenceEquals(sender, owner.OriginalNativeView)) return;
        try { await _workspace.DispatchAsync("9to1.Browse.SearchAsk", null); }
        catch (Exception failure) { System.Diagnostics.Trace.TraceError("Could not show document assistant: {0}", failure); }
    }

    private void RefreshOriginalViews()
    {
        if (!_workspace.IsReady) { ShowSavedBoardLocationAction(null); return; }
        var state = _workspace.State; var current = new HashSet<IBrowseEngineTab>(ReferenceEqualityComparer.Instance);
        var currentApps = new HashSet<IBrowseAppContentSession>(ReferenceEqualityComparer.Instance);
        var split = state.PaneTabIds.Count == 2;
        if (_resizePointer != null && !SameSplit()) CancelResize();
        _splitDivider.IsVisible = split;
        var layout = (split, state.SplitOrientation, state.PrimaryPaneRatio);
        // Binding/status notifications do not change pane geometry. Replacing the
        // definitions on each one forced every retained editor to measure again.
        if (_renderedPaneLayout != layout)
        {
            _renderedPaneLayout = layout;
            if (split && state.SplitOrientation == Haven.Core.SplitOrientation.Horizontal)
            {
                _surfaces.ColumnDefinitions = new ColumnDefinitions("*");
                _surfaces.RowDefinitions = new RowDefinitions(SplitDefinitions(state.PrimaryPaneRatio));
                _splitDivider.Width = double.NaN; _splitDivider.Height = DividerWidth;
                _splitDivider.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
                Grid.SetColumn(_splitDivider, 0); Grid.SetRow(_splitDivider, 1);
                Grid.SetColumnSpan(_splitDivider, 1); Grid.SetRowSpan(_splitDivider, 1);
            }
            else if (split)
            {
                _surfaces.ColumnDefinitions = new ColumnDefinitions(SplitDefinitions(state.PrimaryPaneRatio));
                _surfaces.RowDefinitions = new RowDefinitions("*");
                _splitDivider.Width = DividerWidth; _splitDivider.Height = double.NaN;
                _splitDivider.Cursor = new Cursor(StandardCursorType.SizeWestEast);
                Grid.SetColumn(_splitDivider, 1); Grid.SetRow(_splitDivider, 0);
                Grid.SetColumnSpan(_splitDivider, 1); Grid.SetRowSpan(_splitDivider, 1);
            }
            else
            {
                _surfaces.ColumnDefinitions = new ColumnDefinitions("*,1,*");
                _surfaces.RowDefinitions = new RowDefinitions("*,1,*");
            }
        }
        var selectedHasView = false;
        foreach (var tab in state.Tabs)
        {
            if (_workspace.OriginalChrome.TryObserveOriginalAppContent(tab.Id, out var appSession) &&
                appSession is IBrowseNativeAppContentSession app)
            {
                currentApps.Add(app);
                if (app.OriginalInitialization is { IsCompletedSuccessfully: true } && app.IsPublicationCurrent)
                {
                    if (app is IBrowseNativePageCommandSource provider) provider.PageCommandSlot.SetHosted(this.IsAttachedToVisualTree(), tab.Id == state.SelectedTabId);
                    var view = app.OriginalNativeView;
                    if (!_originalAppViews.TryGetValue(app, out var mountedApp))
                    {
                        if (view.Parent is not null) throw new InvalidOperationException("The original app view belongs to another native owner.");
                        // The app owns its authored visibility and bindings. The
                        // host owns only this stable tab presentation boundary.
                        mountedApp = new CuiMaterialBorder { Child = view };
                        // Keep the tab edge-to-edge. Authored reading columns consume
                        // the inherited content width inside the app's own navigation.
                        if (view is IBrowseDocumentAssistantEntry entry)
                            entry.AssistantRequested += OnDocumentAssistantRequested;
                        _originalAppViews.Add(app, mountedApp); _surfaces.Children.Add(mountedApp);
                    }
                    else if (!ReferenceEquals(mountedApp.Child, view)) throw new InvalidOperationException("The app replaced its original native view.");
                    var visible = split ? state.PaneTabIds.Contains(tab.Id) : tab.Id == state.SelectedTabId;
                    mountedApp.IsVisible = visible;
                    PlaceInPane(mountedApp, state.PaneTabIds, tab.Id, state.SplitOrientation);
                    if (tab.Id == state.SelectedTabId && mountedApp.IsVisible) selectedHasView = true;
                }
                else if (_originalAppViews.TryGetValue(app, out var retained)) retained.IsVisible = false;
            }
            if (!_workspace.OriginalChrome.TryObserveOriginalEngine(tab.Id, out var original) ||
                original is not IBrowseNativeEngineTab native) continue;
            current.Add(original);
            var originalView = native.OriginalNativeView ?? throw new InvalidOperationException("The original engine did not supply its native view.");
            if (!_originalViews.TryGetValue(original, out var mounted))
            {
                if (originalView.Parent is not null) throw new InvalidOperationException("The original engine view already belongs to another native owner.");
                _originalViews.Add(original, originalView); _surfaces.Children.Add(originalView);
            }
            else if (!ReferenceEquals(mounted, originalView)) throw new InvalidOperationException("The same engine replaced its original native view.");
            originalView.IsVisible = (split ? state.PaneTabIds.Contains(tab.Id) : tab.Id == state.SelectedTabId) &&
                tab.Address.IsWeb && tab.EngineState == BrowseEngineState.Ready;
            if (native is IBrowseNativeSelectedEnginePresentation presentation)
            {
                var attached = originalView.IsVisible && this.IsAttachedToVisualTree();
                var isSelectedOriginal = attached && tab.Id == state.SelectedTabId &&
                    _workspace.State.SelectedTabId == tab.Id &&
                    _workspace.OriginalChrome.TryObserveOriginalEngine(tab.Id, out var currentEngine) &&
                    ReferenceEquals(currentEngine, original);
                presentation.SetBrowsePagePresentation(attached, isSelectedOriginal);
            }
            else native.SetBrowsePageVisible(originalView.IsVisible);
            PlaceInPane(originalView, state.PaneTabIds, tab.Id, state.SplitOrientation);
            if (tab.Id == state.SelectedTabId && originalView.IsVisible) selectedHasView = true;
        }
        foreach (var original in _originalViews.Keys.Where(original => !current.Contains(original)).ToArray())
        {
            if (original is IBrowseNativeEngineTab native && !native.CanRetireOriginalView)
                throw new InvalidOperationException("The original renderer still owns its native view.");
            _surfaces.Children.Remove(_originalViews[original]); _originalViews.Remove(original);
        }
        foreach (var original in _originalAppViews.Keys.Where(original => !currentApps.Contains(original)).ToArray())
        {
            if (original.OriginalClose is not { IsCompletedSuccessfully: true } || !original.CanRetireOriginalView)
                throw new InvalidOperationException("The original app still owns its native view.");
            if (original is IBrowseNativePageCommandSource provider) provider.PageCommandSlot.SetHosted(false);
            if (_originalAppViews[original].Child is IBrowseDocumentAssistantEntry entry)
                entry.AssistantRequested -= OnDocumentAssistantRequested;
            _surfaces.Children.Remove(_originalAppViews[original]); _originalAppViews.Remove(original);
        }
        // Inactive views remain mounted: selecting a tab does not destroy its
        // native adapter, authentication state or navigation history.
        var selected = state.SelectedTab;
        _unavailableCard.IsHitTestVisible = true;
        _unavailableCard.IsVisible = !selectedHasView && selected.NativePage == Haven.Browser.BrowserNativePage.None
            && !BrowseNativeWorkspace.NeedsEngineCard(selected) && !_workspace.ShowPreviewCard;
        var heading = selected.EngineState == BrowseEngineState.Crashed
            ? "This tab stopped responding"
            : !selected.Address.IsWeb
                ? (string.IsNullOrWhiteSpace(selected.Title) ? "Couldn’t open app" : $"Couldn’t open {selected.Title}")
                : "Couldn’t load this page";
        var message = selected.RestoreGuidance ?? (selected.EngineState == BrowseEngineState.Crashed
            ? "Open Browser tools and select Recover this tab. Your address and bookmarks are still available."
            : !selected.Address.IsWeb ? "Try reopening the app from Home."
            : "The page can’t load at the moment. Your address and bookmarks are still available.");
        var originalLocation = _unavailableCard.IsVisible
            ? _workspace.CaptureSavedBoardLocationAction(selected) : null;
        if (originalLocation is not null)
        {
            if (_workspace.SavedBoardLocationNeedsManualSelection(originalLocation))
            {
                message = "This saved version couldn’t be opened. Its location already has a Files tab. Select that Files tab to open or inspect the location.";
                originalLocation = null;
            }
            else
                message = "This saved version couldn’t be opened. The current item may be available in Files. Open its location to choose the current version.";
        }
        _cardState.Set("Heading", heading);
        _cardState.Set("Message", message);
        ShowSavedBoardLocationAction(originalLocation);
        PlaceInPane(_unavailableCard, state.PaneTabIds, selected.Id, state.SplitOrientation);
    }

    private void OnWindowAction(object? sender, RoutedEventArgs args)
    {
        if (args.Source is not Button button || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return;
        var action = button.Name switch
        {
            "BrowseWindowMinimizeButton" or "BrowseWindowMenuMinimize" => "minimize",
            "BrowseWindowMaximizeButton" or "BrowseWindowMenuMaximize" => "maximize",
            "BrowseWindowCloseButton" or "BrowseWindowMenuClose" => "close",
            _ => null
        };
        if (action == null ||
            !ReferenceEquals(button.GetVisualAncestors().OfType<CuiSceneHost>().FirstOrDefault(), _findKeyScope) ||
            !button.GetVisualAncestors().OfType<CuiContainerControl>()
            .Any(parent => parent.Name is "BrowseTabStrip" or "BrowseWindowMenu")) return;
        args.Handled = true;
        _workspace.RunNativeWindowControl(action);
    }

    private Control LoadPresentation(ref CuiControlLoader? owner, CuiViewModel model, string markup, string name)
    {
        owner?.Dispose();
        var loader = new CuiControlLoader(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = _workspace.IsEmbeddedHost });
        if (_theme != null) loader.SetThemePreferenceContext(_theme);
        loader.SetBindingContext(model);
        loader.SetActionDispatcher(model);
        var (root, diagnostics) = loader.LoadMarkup(markup, name);
        if (root == null || diagnostics.Any(entry => entry.Severity == CuiDiagnosticSeverity.Error))
        {
            loader.Dispose();
            throw new InvalidDataException($"Could not open {name}.");
        }
        owner = loader;
        loader.WireBindings(root);
        return root;
    }

    private void ShowSavedBoardLocationAction(BrowseNativeWorkspace.SavedBoardLocationAction? action)
    {
        _cardState.Set("ShowLocation", action != null);
        _cardState.Set("CanOpenLocation", action != null && _workspace.CanOpenSavedBoardLocationAction(action));
        if (_cardLoader != null && _savedBoardLocationAction == action) return;
        _savedBoardLocationAction = action;
        var card = LoadPresentation(ref _cardLoader, _cardState, """
            <Cui><Theme Name="user_preference"><Page>
              <Container Type="Vertical Stack" MaxWidth="560" Padding="24" Margin="24" CellGap="10" CornerRadius="14"
                         Background="{Resource CuiPanelBrush}" BorderColor="{Resource CuiLineBrush}" BorderWidth="1"
                         HorizontalAlignment="Center" VerticalAlignment="Center">
                <Text Text="{Binding Heading}" FontRole="SectionTitle" FontSize="18" TextWrapping="Wrap" />
                <Container Type="Vertical Stack" MaxHeight="240" VerticalScrolling="True" HorizontalScrolling="False">
                  <Text Text="{Binding Message}" FontSize="13" Foreground="{Resource CuiTextSoftBrush}" TextWrapping="Wrap" />
                </Container>
                <Button id="BrowseOpenSavedBoardLocation" IsVisible="{Binding ShowLocation}" IsEnabled="{Binding CanOpenLocation}"
                        Content="Open location in Files" HorizontalAlignment="Left" />
              </Container>
            </Page></Theme></Cui>
            """, "BrowseRecovery.cui");
        _unavailableCard.Child = card;
        // A delayed click remains bound to its original tab and Files destination.
        if (action != null) card.AddHandler(Button.ClickEvent, async (_, args) =>
        {
            if (args.Source is not Button { Name: "BrowseOpenSavedBoardLocation" } ||
                !this.IsAttachedToVisualTree() || !ReferenceEquals(card, _unavailableCard.Child) ||
                !ReferenceEquals(action, _savedBoardLocationAction)) return;
            args.Handled = true;
            try { await _workspace.OpenSavedBoardLocationAsync(action); }
            catch (Exception failure) { System.Diagnostics.Trace.TraceError("Location failed: {0}", failure.GetType().Name); }
        });
    }

    private static void PlaceInPane(Control view, IReadOnlyList<Guid> paneTabIds, Guid tabId,
        Haven.Core.SplitOrientation orientation)
    {
        if (paneTabIds.Count != 2)
        {
            Grid.SetColumn(view, 0); Grid.SetRow(view, 0);
            Grid.SetColumnSpan(view, 3); Grid.SetRowSpan(view, 3); return;
        }
        var pane = Array.IndexOf(paneTabIds.ToArray(), tabId);
        if (orientation == Haven.Core.SplitOrientation.Horizontal)
        {
            Grid.SetColumn(view, 0); Grid.SetRow(view, pane == 1 ? 2 : 0);
            Grid.SetColumnSpan(view, 1); Grid.SetRowSpan(view, 1);
        }
        else
        {
            Grid.SetColumn(view, pane == 1 ? 2 : 0); Grid.SetRow(view, 0);
            Grid.SetColumnSpan(view, 1); Grid.SetRowSpan(view, 1);
        }
    }

    private bool SameSplit()
    {
        var state = _workspace.State;
        return state.PaneTabIds.Count == 2 && _resizeStart ==
            (state.PaneTabIds[0], state.PaneTabIds[1], state.SplitOrientation, state.PrimaryPaneRatio);
    }

    private bool Stacked => _workspace.State.SplitOrientation == Haven.Core.SplitOrientation.Horizontal;

    private void BeginResize(object? sender, PointerPressedEventArgs args)
    {
        if (_resizePointer != null || !args.GetCurrentPoint(_splitDivider).Properties.IsLeftButtonPressed ||
            _workspace.IsActionAvailable("9to1.Browse.ResizeSplit") != true) return;
        var state = _workspace.State;
        if (state.PaneTabIds.Count != 2) return;
        args.Handled = true;
        if (args.ClickCount == 2) { CommitRatio(.5); return; }
        _resizeStart = (state.PaneTabIds[0], state.PaneTabIds[1], state.SplitOrientation, state.PrimaryPaneRatio);
        _dragRatio = state.PrimaryPaneRatio;
        _resizePointer = args.Pointer;
        args.Pointer.Capture(_splitDivider);
    }

    private double LimitRatio(double ratio)
    {
        var extent = (Stacked ? _surfaces.Bounds.Height : _surfaces.Bounds.Width) - DividerWidth;
        if (extent <= 0) return .5;
        var minimum = Math.Clamp((Stacked ? 120 : 200) / extent,
            Haven.Core.WorkspaceLayoutSnapshot.MinimumPaneRatio, .5);
        return Math.Clamp(ratio, minimum, 1 - minimum);
    }

    private void PreviewResize(object? sender, PointerEventArgs args)
    {
        if (args.Pointer != _resizePointer || !SameSplit()) return;
        var point = args.GetPosition(_surfaces);
        var span = (Stacked ? _surfaces.Bounds.Height : _surfaces.Bounds.Width) - DividerWidth;
        if (span <= 0) return;
        var coordinate = (Stacked ? point.Y : point.X) - DividerWidth / 2;
        _dragRatio = _workspace.SnapSplitDivider && Math.Abs(coordinate - span / 2) <= 8
            ? .5 : LimitRatio(coordinate / span);
        SetPreview(_dragRatio);
        args.Handled = true;
    }

    private void SetPreview(double ratio)
    {
        if (Stacked)
        {
            _surfaces.RowDefinitions[0].Height = new GridLength(ratio, GridUnitType.Star);
            _surfaces.RowDefinitions[2].Height = new GridLength(1 - ratio, GridUnitType.Star);
        }
        else
        {
            _surfaces.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
            _surfaces.ColumnDefinitions[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
        }
    }

    private void CancelResize()
    {
        if (_resizePointer is not { } pointer) return;
        _resizePointer = null;
        if (pointer.Captured == _splitDivider) pointer.Capture(null);
        if (SameSplit()) SetPreview(_resizeStart.Ratio);
    }

    private void EndResize(object? sender, PointerReleasedEventArgs args)
    {
        if (args.Pointer != _resizePointer) return;
        args.Handled = true;
        var commit = SameSplit() && _dragRatio != _resizeStart.Ratio;
        CancelResize();
        if (commit) CommitRatio(_dragRatio);
    }

    private void ResizeKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && _resizePointer != null)
        { CancelResize(); args.Handled = true; return; }
        if (_resizePointer != null || args.KeyModifiers != KeyModifiers.None) return;
        var ratio = _workspace.State.PrimaryPaneRatio;
        if (args.Key == Key.Home) ratio = .5;
        else if (args.Key == (Stacked ? Key.Up : Key.Left)) ratio -= .05;
        else if (args.Key == (Stacked ? Key.Down : Key.Right)) ratio += .05;
        else return;
        args.Handled = true;
        CommitRatio(LimitRatio(ratio));
    }

    private async void CommitRatio(double ratio)
    {
        try { await _workspace.DispatchAsync("9to1.Browse.ResizeSplit", ratio); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Split resize failed: {0}", error.GetType().Name); }
    }

    private static string SplitDefinitions(double ratio) => ratio.ToString("R", System.Globalization.CultureInfo.InvariantCulture) +
        "*," + DividerWidth.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + (1 - ratio).ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "*";
}
