using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Desktop.HavenUI.Backend;
using PopupPositioning = Avalonia.Controls.Primitives.PopupPositioning;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Three authored, bounded conversation affordances. Only their small native host
/// participates in input routing; the same authored card is portaled without resizing the transcript.</summary>
internal sealed class ChatConversationToolsCuiView : ContentControl, IDisposable
{
    private readonly ChatConversationHeaderBindings _bindings;
    private readonly ChatComposerCuiView _composer;
    private readonly CuiSceneHost _host;
    private readonly Panel _panelSlot = new();
    private readonly Dictionary<string, Button> _bubbles = [];
    private readonly List<IDisposable> _graphResourceSubscriptions = [];
    private readonly object _gate = new();
    private Task<CuiSceneAvailability>? _rawShow;
    private Task? _initialization, _close;
    private Popup? _popup;
    private Control? _panel;
    private Button? _closeButton;
    private Image? _graphImage;
    private bool _closing, _reclaiming;
    private double _workspaceWidth, _workspaceHeight, _lastScale;
    private Rect? _lastWorkspace;
    private Exception? _popupFailure;
    internal event EventHandler? LayoutObserved;
    internal Popup? ActivePopup => _popup;
    internal double InterfaceScale => CuiInterfaceScale.For(_host);
    internal bool HorizontalBubbles => CuiInterfaceScale.LogicalWidth(_workspaceWidth, InterfaceScale) < 620 ||
        CuiInterfaceScale.LogicalWidth(_workspaceHeight, InterfaceScale) < 150;

    internal ChatConversationToolsCuiView(ChatConversationHeaderBindings bindings, ChatComposerCuiView composer)
    {
        _bindings = bindings; _composer = composer;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        registry.RegisterImageSourceResolver(HavenPackagedSvgResolver.Resolve);
        registry.BindAuthoredControl("conversation-tool-panel-slot", _ => _panelSlot);
        foreach (var key in new[] { "pinned", "options", "advanced" })
        {
            var ownKey = key;
            registry.BindAuthoredControl("chat-tools-" + key, _ =>
            {
                var button = new Button();
                _bubbles.Add(ownKey, button);
                return button;
            });
        }
        registry.BindAuthoredControl("chat-tools-close", _ => _closeButton = new Button());
        registry.BindAuthoredControl("chat-action-graph-image", _ =>
        {
            _graphImage = new Image();
            _graphImage.SizeChanged += OnGraphSizeChanged;
            return _graphImage;
        });
        _host = new CuiSceneHost(registry);
        Content = _host;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "ChatConversationTools");
        AutomationProperties.SetName(this, "Conversation tools");
        _bindings.PropertyChanged += OnBindingsChanged;
        _bindings.RestoreFocusRequested += OnRestoreFocus;
        _bindings.OpenConversationOptions = OpenOptionsAsync;
        _composer.ConfigureFloatingOptionsAnchor(() => _bubbles.GetValueOrDefault("options"), WorkspaceBounds, PrepareOptionsOpen);
        _bindings.ConversationOptionsDismissed += OnOptionsDismissed;
        _composer.Bindings.OptionsVisibilityChanged += OnOptionsVisibilityChanged;
        LayoutUpdated += OnLayoutObserved;
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
    }

    internal Task InitializeAsync()
    {
        lock (_gate)
        {
            if (_initialization is not null) return _initialization;
            var document = HavenOS.Apps.Spaces.UI.SpacesCompiledCuiDocument.Load(
                "UI/Chat/ChatConversationTools.cui");
            var scene = new CuiNativeScene("spaces.chat.conversation-tools", "Conversation tools", "Chat",
                document, _bindings, _bindings, ChatComposerReadiness.Instance) { IsPublicationCurrent = () => !_closing };
            _rawShow = _host.ShowAsync(scene);
            return _initialization = FinishInitializationAsync(_rawShow);
        }
    }

    private async Task FinishInitializationAsync(Task<CuiSceneAvailability> show)
    {
        await show.ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_closing) return;
            _panel = _panelSlot.Children.SingleOrDefault()
                ?? throw new InvalidDataException("The authored conversation card was not created.");
            foreach (var key in new[] { "CuiPanelBrush", "CuiLineBrush", "CuiTextBrush", "CuiTextSoftBrush",
                         "CuiAccentBrush", CuiInterfaceScale.ResourceKey })
                _graphResourceSubscriptions.Add(_host.GetResourceObservable(key)
                    .Subscribe(new GraphResourceObserver(this)));
            RefreshGraphRenderingContext();
            SynchronizePanel();
        }).GetTask().ConfigureAwait(false);
    }

    private sealed class GraphResourceObserver(ChatConversationToolsCuiView owner) : IObserver<object?>
    {
        public void OnNext(object? value) => owner.RefreshGraphRenderingContext();
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }

    private void OnGraphSizeChanged(object? sender, SizeChangedEventArgs args) => RefreshGraphRenderingContext();

    private void RefreshGraphRenderingContext()
    {
        if (_closing) return;
        var scale = InterfaceScale;
        // Draw at the retained image's arranged width. A compact card reflows the
        // drawing rather than shrinking its labels; full text also remains below it.
        var width = _graphImage is { Bounds.Width: > 0 } image ? image.Bounds.Width / scale : 300;
        var palette = Brush("CuiPanelBrush") is { } surface && Brush("CuiLineBrush") is { } border &&
            Brush("CuiTextBrush") is { } text && Brush("CuiTextSoftBrush") is { } subtle &&
            Brush("CuiAccentBrush") is { } link ? new ChatActionGraphPalette(surface, border, text, subtle, link) : null;
        _bindings.SetGraphRenderingContext(palette, width, scale);

        IBrush? Brush(string key) => _host.TryFindResource(key, out var value) ? value as IBrush : null;
    }

    internal void SetWorkspaceSize(double width, double height)
    {
        var scale = InterfaceScale;
        if (_workspaceWidth == width && _workspaceHeight == height && _lastScale == scale) return;
        _lastScale = scale;
        _workspaceWidth = Math.Max(0, width); _workspaceHeight = Math.Max(0, height);
        _bindings.SetToolsGeometry(CuiInterfaceScale.LogicalWidth(_workspaceWidth, InterfaceScale),
            CuiInterfaceScale.LogicalWidth(_workspaceHeight, InterfaceScale));
        if (_popup is not null) FitPanel();
        _composer.RefitExternalOptions();
    }

    internal Rect? WorkspaceBounds()
    {
        if (TopLevel.GetTopLevel(this) is not { } owner || this.TranslatePoint(default, owner) is not { } origin ||
            _workspaceWidth <= 0 || _workspaceHeight <= 0) return null;
        return new Rect(origin.X + Bounds.Width - _workspaceWidth, origin.Y, _workspaceWidth, _workspaceHeight);
    }

    private void OnLayoutObserved(object? sender, EventArgs args)
    {
        if (_closing) return;
        // Observe only this leaf's geometry. No window/tree scan, timer or transcript rebuild.
        LayoutObserved?.Invoke(this, EventArgs.Empty);
        var current = WorkspaceBounds();
        if (_lastWorkspace == current) return;
        _lastWorkspace = current;
        if (_popup is not null) FitPanel();
        else if (_initialization?.IsCompletedSuccessfully == true) SynchronizePanel();
        _composer.RefitExternalOptions();
    }

    private void OnBindingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_closing && _initialization?.IsCompletedSuccessfully == true) SynchronizePanel();
    }

    private async ValueTask OpenOptionsAsync()
    {
        if (_closing || !_bubbles.TryGetValue("options", out var anchor)) return;
        ClosePopup();
        await _composer.OpenOptionsFromAsync(anchor, WorkspaceBounds);
    }

    private void PrepareOptionsOpen()
    {
        // Direct composer permission commands use this same portal too. Retire an
        // existing card before the real composer opens its replacement.
        _bindings.ObserveConversationOptions(true);
        ClosePopup();
    }

    private void OnOptionsDismissed(object? sender, EventArgs args) => _composer.Bindings.DismissOptions();
    private void OnOptionsVisibilityChanged(bool open) => _bindings.ObserveConversationOptions(open);
    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (_closing) return;
        _bindings.ResumePinnedSummary();
        if (_initialization?.IsCompletedSuccessfully == true) SynchronizePanel();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (!_closing) _bindings.DismissToolPanel(false);
        ClosePopup();
    }

    private void SynchronizePanel()
    {
        if (_bindings.PanelKey is null or "options") { ClosePopup(); return; }
        if (_panel is null || !_bubbles.TryGetValue(_bindings.ToolBubble, out var anchor) ||
            TopLevel.GetTopLevel(anchor) is null || WorkspaceBounds() is null) return;
        if (_popup is not null) { FitPanel(); FocusPanelWhenRequested(); return; }
        var popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupPositioning.PopupAnchor.TopLeft,
            PlacementGravity = PopupPositioning.PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositioning.PopupPositionerConstraintAdjustment.None,
            IsLightDismissEnabled = true,
            OverlayDismissEventPassThrough = true,
            WindowManagerAddShadowHint = false
        };
        CuiPopupPresentation.RequestTransparency(popup);
        KeyboardNavigation.SetTabNavigation(_panel, KeyboardNavigationMode.Cycle);
        _panelSlot.Children.Remove(_panel);
        _popup = popup;
        try
        {
            ((ISetLogicalParent)popup).SetParent(anchor);
            popup.Child = _panel;
            popup.Closed += OnPopupClosed;
            _panel.AddHandler(KeyDownEvent, OnPanelKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            FitPanel();
            popup.Open();
            FocusPanelWhenRequested();
        }
        catch
        {
            ClosePopup();
            throw;
        }
    }

    private void FocusPanelWhenRequested()
    {
        // Returning to a pinned summary restores its view only. Explicit actions own
        // keyboard focus; automatic remount, task progress and resize do not.
        if (_bindings.ConsumeToolPanelFocusRequest() && _closeButton is { IsEffectivelyVisible: true } close &&
            TopLevel.GetTopLevel(this) is not Window { IsActive: false })
            close.Focus(NavigationMethod.Unspecified);
    }

    private void FitPanel()
    {
        if (_popup is not { } popup || _panel is not { } panel || WorkspaceBounds() is not { } workspace ||
            TopLevel.GetTopLevel(this) is not { } owner || this.TranslatePoint(default, owner) is not { } origin) return;
        var scale = InterfaceScale;
        var gap = 8 * scale;
        var width = Math.Max(1, Math.Min(340 * scale, workspace.Width - (HorizontalBubbles ? 0 : Bounds.Width + gap)));
        var verticalOffset = HorizontalBubbles ? Bounds.Height + gap : 0;
        var horizontalOffset = HorizontalBubbles ? Bounds.Width - width : -width - gap;
        var left = Math.Max(workspace.Left, Math.Min(origin.X + horizontalOffset, workspace.Right - width));
        var top = Math.Max(workspace.Top, origin.Y + verticalOffset);
        CuiPropertyPresentation.Set(panel, "Width", width, CuiPropertyLevel.Overlay, "Conversation tools viewport");
        CuiPropertyPresentation.Set(panel, "MaxWidth", width, CuiPropertyLevel.Overlay, "Conversation tools viewport");
        CuiPropertyPresentation.Set(panel, "MaxHeight", Math.Max(1, workspace.Bottom - top), CuiPropertyLevel.Overlay, "Conversation tools viewport");
        popup.PlacementTarget = this;
        popup.HorizontalOffset = left - origin.X;
        popup.VerticalOffset = top - origin.Y;
    }

    private void OnPanelKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.Handled) return;
        args.Handled = true;
        _bindings.DismissToolPanel(true);
    }

    private void OnPopupClosed(object? sender, EventArgs args)
    {
        if (_reclaiming || !ReferenceEquals(sender, _popup)) return;
        var focusBubble = _bindings.ToolBubble;
        var preserveFocus = HasActionableOutsideFocus(TopLevel.GetTopLevel(this), _panel);
        try { ReclaimPopup(); } catch (Exception failure) { _popupFailure ??= failure; throw; }
        if (!_closing && _bindings.PanelKey is not null and not "options")
            _bindings.DismissToolPanel(false);
        if (!_closing && !preserveFocus) FocusBubble(focusBubble);
        // The backend passes PointerPressed through before Closed. Preserve focus already
        // acquired by that actionable target; an empty area returns to the opener.
    }

    internal static bool HasActionableOutsideFocus(TopLevel? owner, Control? panel)
    {
        if (owner?.FocusManager?.GetFocusedElement() is not Control focused ||
            !focused.Focusable || !focused.IsEffectivelyEnabled || !focused.IsEffectivelyVisible) return false;
        return panel is null || !ReferenceEquals(focused, panel) &&
            !focused.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, panel));
    }

    private void ClosePopup()
    {
        if (_popup is not { } popup) return;
        _reclaiming = true;
        try
        {
            popup.Close();
            if (popup.IsOpen) throw new InvalidOperationException("The original conversation card did not acknowledge close.");
            ReclaimPopup();
        }
        catch (Exception failure) { _popupFailure ??= failure; throw; }
        finally { _reclaiming = false; }
    }

    private void ReclaimPopup()
    {
        if (_popup is not { } popup) return;
        popup.Closed -= OnPopupClosed;
        if (_panel is not null) _panel.RemoveHandler(KeyDownEvent, OnPanelKeyDown);
        popup.Child = null;
        ((ISetLogicalParent)popup).SetParent(null);
        if (_panel is not null && !_panelSlot.Children.Contains(_panel)) _panelSlot.Children.Add(_panel);
        _popup = null;
    }

    private void OnRestoreFocus(object? sender, string panel) => FocusBubble(panel is "work" or "summary" ? "advanced" : panel);
    private void FocusBubble(string key)
    {
        if (_bubbles.TryGetValue(key, out var button) && button.IsEffectivelyVisible &&
            TopLevel.GetTopLevel(button) is not Window { IsActive: false })
            button.Focus(NavigationMethod.Unspecified);
    }

    internal Task CaptureOriginalActionSettlement()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_rawShow is null || _initialization?.IsCompletedSuccessfully != true || _closing)
            throw new InvalidOperationException("The conversation tools have no initialized action owner.");
        return _host.CaptureOriginalActionSettlement(_rawShow);
    }

    internal Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseCoreAsync(start.Task);
            start.SetResult();
            return _close;
        }
    }

    private async Task CloseCoreAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var failures = new List<Exception>();
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _bindings.PropertyChanged -= OnBindingsChanged;
                _bindings.RestoreFocusRequested -= OnRestoreFocus;
                _bindings.OpenConversationOptions = null;
                _composer.ConfigureFloatingOptionsAnchor(null, null);
                _bindings.ConversationOptionsDismissed -= OnOptionsDismissed;
                _composer.Bindings.OptionsVisibilityChanged -= OnOptionsVisibilityChanged;
                LayoutUpdated -= OnLayoutObserved;
                AttachedToVisualTree -= OnAttached;
                DetachedFromVisualTree -= OnDetached;
                if (_graphImage is { } image) image.SizeChanged -= OnGraphSizeChanged;
                foreach (var subscription in _graphResourceSubscriptions)
                    try { subscription.Dispose(); } catch (Exception failure) { failures.Add(failure); }
                _graphResourceSubscriptions.Clear();
                try { _composer.Bindings.DismissOptions(); } catch (Exception failure) { failures.Add(failure); }
                try { ClosePopup(); } catch (Exception failure) { failures.Add(failure); }
            }).GetTask().ConfigureAwait(false);
        }
        catch (Exception failure) { failures.Add(failure); }
        try { await _host.CloseOriginalAsync().ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(failure); }
        if (_initialization is { } initialization)
            try { await initialization.ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); }
        if (_popupFailure is { } popupFailure && !failures.Contains(popupFailure)) failures.Add(popupFailure);
        if (failures.Count == 1) throw failures[0];
        if (failures.Count > 1) throw new AggregateException(failures);
    }

    public void Dispose() => _ = CloseAsync();
}
