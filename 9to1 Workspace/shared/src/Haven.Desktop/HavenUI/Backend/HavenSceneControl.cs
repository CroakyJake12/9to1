using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using CakeOS.Cui.Runtime;
using Haven.Desktop.HavenUI.Tokens;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.HavenUI.Backend;

/// <summary>Single Avalonia rendering/input surface for an entire Haven-owned scene.</summary>
public sealed class HavenSceneControl : Panel, IHavenMeasureContext
{
    private readonly HavenLayoutEngine _layout = new();
    private readonly Dictionary<AvaloniaParagraphLayout, TextLayout> _paragraphFrames = [];
    private readonly HavenSceneRenderer _renderer = new();
    private readonly HavenAnimationEngine _animations = new();
    private readonly HavenResourceSet _resources = HavenResourceSet.LoadEmbedded();
    private readonly Dictionary<HavenElement, (string? Transition, string? Animation)> _motionTokens = [];
    private readonly Dictionary<HavenElement, HavenAnimationSnapshot> _motionSnapshots = [];
    private readonly HashSet<HavenElement> _subscriptions = [];
    private readonly HashSet<Input> _boundedMultilineInputs = [];
    private readonly IHavenAvaloniaImageResolver _images;
    private readonly IHavenAvaloniaNativeControlResolver _nativeControlResolver;
    private readonly Dictionary<HavenElement, Control> _nativeControls = [];
    private readonly HavenDrawingSurface _drawingSurface;
    private readonly Func<bool> _reduceMotion;
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _animationTimer;
    private HavenElement? _root;
    private HavenInputRouter? _input;
    private HavenSceneAutomationPeer? _automationPeer;
    // Inclusion may change silently during retained measure (including a
    // host's bounded probe). Keep the first values until actual arrange,
    // not an intermediate measure's temporary semantic tree.
    private Dictionary<HavenElement, bool> _layoutInclusionBefore = new(ReferenceEqualityComparer.Instance);
    private long _automationMountEpoch, _automationLayoutRevision, _automationArrangedRevision;
    private (HavenElement Root, HavenSceneAutomationPeer Peer, long Epoch)? _layoutAutomationPublication;
    private bool _layoutAutomationPostQueued;
    private bool _processingMotion;
    private bool _reconcilingScene;
    private HavenInvalidationKinds _pendingReconcileKinds;
    private bool _deferredReconcileQueued;
    private const int MaxSynchronousReconcilePasses = 4;
    private int _updateDepth;
    private HavenInvalidationKinds _pendingChanges;
    private TopLevel? _topLevel;
    private FontFamily? _interfaceFontFamily;
    private CuiRoleFontFamilies? _fontRoles;

    public HavenSceneControl() : this(new HavenDesktopImageResolver(), new HavenAvaloniaNativeControlResolver()) { }

    public HavenSceneControl(IHavenAvaloniaImageResolver images) : this(images, new HavenAvaloniaNativeControlResolver()) { }

    public HavenSceneControl(
        IHavenAvaloniaImageResolver images,
        IHavenAvaloniaNativeControlResolver nativeControlResolver,
        Func<bool>? reduceMotion = null,
        TimeProvider? timeProvider = null)
    {
        _images = images ?? throw new ArgumentNullException(nameof(images));
        _nativeControlResolver = nativeControlResolver ?? throw new ArgumentNullException(nameof(nativeControlResolver));
        _reduceMotion = reduceMotion ?? (() => Haven.Desktop.Services.MotionPreferencesService.Current.ReduceAnimations);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _drawingSurface = new HavenDrawingSurface(this);
        Children.Add(_drawingSurface);
        ResourcesChanged += (_, _) =>
        {
            var family = HavenUiFont.Resolve(HavenUiFont.DefaultFamily, this);
            var roles = HavenUiFont.Roles(this);
            if (!Equals(_interfaceFontFamily, family) || !Equals(_fontRoles, roles))
            {
                _interfaceFontFamily = family;
                _fontRoles = roles;
                _lastLayoutViewport = new Size(double.NaN, double.NaN);
                InvalidateMeasure();
            }
            RefreshVerticalScrollBarStyle();
            InvalidateScene();
        };
        Focusable = true;
        ClipToBounds = true;
        // The router retains semantic focus while another native control owns
        // the keyboard, including an admitted child of this host. Only focus on
        // the host itself paints the retained ring; returning restores its target.
        ToolTip.SetServiceEnabled(this, false);
        ToolTip.SetConfigurePopup(this, CuiPopupPresentation.RequestNonInteractive);
        ToolTip.SetCustomPopupPlacementCallback(this, popup =>
        {
            var anchor = popup.AnchorRectangle;
            if (_tipTarget is { } target)
            {
                var bounds = target.Bounds;
                anchor = new Rect(anchor.X + bounds.X, anchor.Y + bounds.Y, bounds.Width, bounds.Height);
            }
            CuiToolTips.PlaceAt(popup, anchor);
        });
        ToolTip.SetPlacement(this, PlacementMode.Custom);
        _tipTimer.Tick += ShowCommandTip;
        GotFocus += (_, _) => InvalidateScene();
        LostFocus += (_, _) => { TrackCommandTip(null); InvalidateScene(); };
        _animationTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => AdvanceAnimationFrame());
        _animationTimer.Stop();
        AttachedToVisualTree += (_, _) =>
        {
            RefreshVerticalScrollBarStyle();
            AttachTopLevelPointerObserver();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _input?.CancelPointer();
            _input?.PointerExited();
            DetachTopLevelPointerObserver();
            TrackCommandTip(null);
            _animationTimer.Stop();
            ResetLayoutAutomationPublication();
        };
    }

    public HavenPlatform Platform { get; set; } = OperatingSystem.IsAndroid() ? HavenPlatform.Android : HavenPlatform.Windows;
    public HavenRenderSurfaceMetrics SurfaceMetrics { get; private set; } = new(HavenSize.Zero, 1d, HavenPlatform.Unknown);
    public bool HasActiveAnimations => _animations.HasActiveAnimations;
    public event Action<Input>? InputSubmitted;
    public event Action? PointerPressedOutside;

    // Optional host demand notification. In fixed-size scenes the native
    // child's intrinsic measure invalidation need not change this surface's
    // own DesiredSize. A host which measures intrinsic content (Work Chat)
    // can observe that independent invalidation without polling arranged
    // bounds. No subscriber means the ordinary layout contract is unchanged.
    internal event Action? NativeMeasureDemandInvalidated;
    private int _nativeLayoutPassDepth;

    protected override void OnMeasureInvalidated()
    {
        base.OnMeasureInvalidated();
        // Do not republish the surface's own probe/arrangement invalidations.
        // Actual native-visibility transitions below have their own receipt.
        if (_nativeLayoutPassDepth == 0)
            NativeMeasureDemandInvalidated?.Invoke();
    }

    // Per-instance reconciliation counters (DEBUG-style evidence; internal for tests).
    internal long DiagApplyClassesRuns { get; private set; }
    internal long DiagSubscriptionReconciles { get; private set; }
    internal long DiagNativeReconciles { get; private set; }
    internal long DiagMotionCaptures { get; private set; }
    internal long DiagMeasurePasses { get; private set; }
    internal long DiagRenderInvalidations { get; private set; }
    internal long DiagArrangeLayoutSkips { get; private set; }

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        _automationPeer = new HavenSceneAutomationPeer(this);

    internal void InvalidateAutomationTree() => _automationPeer?.InvalidateCachedChildren();

    public bool FocusElement(HavenElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_root is null || !_root.DescendantsAndSelf().Contains(element) || !element.Accessibility.Focusable) return false;
        _input?.Focus(element);
        var focused = Focus();
        if (focused) RevealFocusedMultilineCaret();
        return focused;
    }

    internal bool ActivateElementForAutomation(HavenElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (_root is null || _input is null || !_root.DescendantsAndSelf().Contains(element)) return false;
        _input.Focus(element);
        var handled = _input.KeyDown(HavenKey.Enter);
        handled |= _input.KeyUp(HavenKey.Enter);
        if (!handled) return false;
        InvalidateMeasure();
        InvalidateScene();
        return true;
    }

    public HavenElement? Root
    {
        get => _root;
        set
        {
            if (ReferenceEquals(_root, value)) return;
            TrackCommandTip(null);
            _input?.CancelPointer();
            _input?.PointerExited();
            ClearSubscriptions();
            _pendingReconcileKinds = HavenInvalidationKinds.None;
            _root = value;
            ResetLayoutAutomationPublication();
            _lastLayoutViewport = new Size(double.NaN, double.NaN);
            _input = value is null ? null : new HavenInputRouter(value);
            if (_input is not null)
            {
                _input.InputSubmitted += input => InputSubmitted?.Invoke(input);
                // Installed on the exact router at creation, including when
                // wheel is the first input event on a newly mounted surface.
                _input.InputVerticalScroll = ScrollBoundedMultilineInput;
                RefreshVerticalScrollBarStyle();
            }
            _motionTokens.Clear();
            _motionSnapshots.Clear();
            _animations.StopAll();
            RefreshNativeControls();
            InvalidateAutomationTree();
            if (_root is not null)
            {
                _resources.ApplyClasses(_root);
                RefreshSubscriptions();
                CaptureMotionState(_root, true);
            }
            InvalidateMeasure();
            InvalidateScene();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (NativeMeasureDemandInvalidated is null) return MeasureScene(availableSize);
        _nativeLayoutPassDepth++;
        try { return MeasureScene(availableSize); }
        finally { _nativeLayoutPassDepth--; }
    }

    private Size MeasureScene(Size availableSize)
    {
        DiagMeasurePasses++;
        if (_root is null) return default;
        _interfaceFontFamily = HavenUiFont.Resolve(HavenUiFont.DefaultFamily, this);
        _fontRoles = HavenUiFont.Roles(this);

        // Avalonia uses +Infinity on an Auto/unconstrained axis. Preserve that
        // for Haven's intrinsic measure pass instead of substituting the
        // not-yet-arranged Bounds (which is 0 on first measure and collapses
        // retained scenes such as Overlay chrome). Responsive surface metrics
        // stay finite so breakpoints remain deterministic during measurement.
        var metricWidth = FiniteMeasureMetric(availableSize.Width, Bounds.Width, SurfaceMetrics.Viewport.Width, 1280d);
        var metricHeight = FiniteMeasureMetric(availableSize.Height, Bounds.Height, SurfaceMetrics.Viewport.Height, 720d);
        UpdateSurfaceMetrics(metricWidth, metricHeight);

        LayoutRetainedScene(_root, new HavenSize(availableSize.Width, availableSize.Height));

        _lastLayoutViewport = availableSize;
        // A parent can probe this already-arranged surface at a different
        // constraint and then grant the same final rectangle. Measure has
        // replaced the retained geometry, so replay the final arrangement.
        if (IsArrangeValid) InvalidateArrange();

        return new Size(
            FiniteDesired(_root.DesiredSize.Width, metricWidth),
            FiniteDesired(_root.DesiredSize.Height, metricHeight));
    }

    private static double FiniteMeasureMetric(double available, double current, double previous, double fallback)
    {
        if (double.IsFinite(available)) return Math.Max(0, available);
        if (double.IsFinite(current) && current > 0) return current;
        if (double.IsFinite(previous) && previous > 0) return previous;
        return fallback;
    }

    private static double FiniteDesired(double desired, double fallback)
        => double.IsFinite(desired) ? Math.Max(0, desired) : Math.Max(0, fallback);

    private Size _lastLayoutViewport = new(double.NaN, double.NaN);

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (NativeMeasureDemandInvalidated is null) return ArrangeScene(finalSize);
        _nativeLayoutPassDepth++;
        try { return ArrangeScene(finalSize); }
        finally { _nativeLayoutPassDepth--; }
    }

    private Size ArrangeScene(Size finalSize)
    {
        var arrangedRoot = _root;
        var arrangedEpoch = _automationMountEpoch;
        // Skip only if the CURRENT retained arrangement used this viewport.
        // An intermediate arrange can replace the measured geometry; comparing
        // only the last measure constraint then reuses the wrong slide bounds
        // when a panel or reopened window returns to that constraint.
        var skipLayout = double.IsFinite(_lastLayoutViewport.Width)
            && Math.Abs(_lastLayoutViewport.Width - finalSize.Width) < .01d
            && Math.Abs(_lastLayoutViewport.Height - finalSize.Height) < .01d;
        if (skipLayout)
        {
            DiagArrangeLayoutSkips++;
        }
        else
        {
            UpdateSurfaceMetrics(finalSize.Width, finalSize.Height);
            if (_root is not null)
            {
                LayoutRetainedScene(_root, SurfaceMetrics.Viewport);
                _lastLayoutViewport = finalSize;
            }
        }
        _drawingSurface.Arrange(new Rect(finalSize));
        ArrangeNativeControls();
        // The scene has its final bounds; reconcile only explicit multiline
        // viewports. No state changes or layout invalidation from Render.
        var viewportChanged = false;
        foreach (var input in _boundedMultilineInputs)
            viewportChanged |= UpdateBoundedMultilineViewport(input, revealCaret: true);
        if (viewportChanged) InvalidateScene();
        // A native child (for example the expanding Chat editor) can move
        // siblings without changing the surface size. Repaint the retained
        // layer with this arrangement, even when it kept the same bounds.
        else if (_automationArrangedRevision != _automationLayoutRevision) _drawingSurface.InvalidateVisual();
        CompleteArrangedInclusion(arrangedRoot, arrangedEpoch);
        return finalSize;
    }

    private void LayoutRetainedScene(HavenElement root, HavenSize viewport)
    {
        _automationLayoutRevision++;
        _layout.Layout(root, viewport, Platform, this,
            _automationPeer is null ? null : _layoutInclusionBefore);
    }

    private void ResetLayoutAutomationPublication()
    {
        _automationMountEpoch++;
        // An in-flight obsolete layout can only retain its old accumulator.
        _layoutInclusionBefore = new(ReferenceEqualityComparer.Instance);
        _layoutAutomationPublication = null;
        _automationArrangedRevision = _automationLayoutRevision;
    }

    private static bool IsInExactScene(HavenElement element, HavenElement root)
    {
        for (HavenElement? node = element; node is not null; node = node.Parent)
            if (ReferenceEquals(node, root)) return true;
        return false;
    }

    private void CompleteArrangedInclusion(HavenElement? root, long epoch)
    {
        if (root is null || !ReferenceEquals(root, _root) || epoch != _automationMountEpoch) return;
        _automationArrangedRevision = _automationLayoutRevision;
        // A temporary hide/show in measure probes that restored the original
        // inclusion before actual arrangement is not an exposure change.
        var changed = _layoutInclusionBefore.Any(change => change.Key.IsIncluded != change.Value
            && IsInExactScene(change.Key, root));
        _layoutInclusionBefore.Clear();

        if (changed && _automationPeer is { } peer && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null)
            _layoutAutomationPublication = (root, peer, epoch);
        if (_layoutAutomationPublication is null || _layoutAutomationPostQueued) return;
        _layoutAutomationPostQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _layoutAutomationPostQueued = false;
            if (_layoutAutomationPublication is not { } pending) return;
            if (pending.Epoch != _automationMountEpoch
                || !ReferenceEquals(pending.Root, _root)
                || !ReferenceEquals(pending.Peer, _automationPeer)
                || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
            {
                _layoutAutomationPublication = null;
                return;
            }
            // A new measure/probe may have run after the arranged scene.
            // Keep the ticket until its real arrange; do not republish an
            // unarranged tree or schedule a polling/reentrant layout loop.
            if (_automationLayoutRevision != _automationArrangedRevision) return;
            _layoutAutomationPublication = null;
            pending.Peer.InvalidateCachedChildren();
        }, DispatcherPriority.Loaded);
    }

    public HavenSize MeasureLeaf(HavenElement element, HavenSize available)
    {
        if (_nativeControls.TryGetValue(element, out var nativeControl))
        {
            nativeControl.Measure(new Size(available.Width, available.Height));
            return new HavenSize(
                Math.Min(available.Width, nativeControl.DesiredSize.Width),
                Math.Min(available.Height, nativeControl.DesiredSize.Height));
        }
        var text = element switch
        {
            Text value => value.Content,
            Haven.UI.Components.Button value => value.Content,
            Input value => string.IsNullOrEmpty(value.Text) ? value.Placeholder : value.DisplayText,
            Select value => value.SelectedItem ?? "Select",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(text)) return new HavenSize(Math.Min(available.Width, 48), Math.Min(available.Height, 48));
        if (element is Input { UsesBoundedMultilineViewport: true } multiline)
        {
            using var shaped = CreateEditableTextLayout(
                HavenTextLayout.FromElement(text, multiline, available.Width), this);
            return new HavenSize(
                Math.Min(available.Width, shaped.WidthIncludingTrailingWhitespace + 2),
                Math.Min(available.Height, shaped.Height + 2));
        }
        var formatted = CreateText(text, element, available.Width);
        var leadingIconAdvance = element is Haven.UI.Components.Button button ? button.IconAdvance : 0d;
        return new HavenSize(
            Math.Min(available.Width, formatted.Width + leadingIconAdvance + 2),
            Math.Min(available.Height, formatted.Height + 2));
    }

    private bool _inRenderPass;
    private HavenInvalidationKinds _deferredRenderInvalidations;
    private bool _deferredRenderPostQueued;
    private int _consecutiveRenderFaults;
    private string? _renderFaultMessage;
    private const int MaxConsecutiveRenderFaults = 3;

    private void RenderScene(DrawingContext context)
    {
        if (_root is null) return;
        if (_renderFaultMessage is { } faultMessage)
        {
            var notice = new FormattedText(
                faultMessage,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(HavenUiFont.DefaultFamily),
                13,
                Brushes.Gray)
            { MaxTextWidth = Math.Max(120, Bounds.Width - 48) };
            context.DrawText(notice, new Point(24, 24));
            return;
        }
        var drawingScopes = new Stack<IDisposable>();
        _inRenderPass = true;
        try
        {
            foreach (var command in _renderer.Render(_root, null, _input?.VerticalScrollBarStyle))
            {
                if (command is HavenPushTransformCommand push)
                {
                    var transform = Matrix.CreateTranslation(-push.Origin.X, -push.Origin.Y)
                                    * Matrix.CreateScale(push.Transform.ScaleX, push.Transform.ScaleY)
                                    * Matrix.CreateRotation(push.Transform.RotationDegrees * Math.PI / 180d)
                                    * Matrix.CreateTranslation(push.Origin.X + push.Transform.TranslateX, push.Origin.Y + push.Transform.TranslateY);
                    drawingScopes.Push(context.PushTransform(transform));
                    continue;
                }
                if (command is HavenPushClipCommand clip)
                {
                    drawingScopes.Push(context.PushClip(Rect(clip.Rect)));
                    continue;
                }
                if (command is HavenPopTransformCommand or HavenPopClipCommand)
                {
                    if (drawingScopes.Count > 0) drawingScopes.Pop().Dispose();
                    continue;
                }
                Draw(context, command);
            }
            _consecutiveRenderFaults = 0;
        }
        catch (Exception ex)
        {
            _consecutiveRenderFaults++;
            System.Diagnostics.Trace.TraceError(
                "[HavenSceneControl] Isolated render fault ({0}/{1}) on root '{2}': {3}",
                _consecutiveRenderFaults, MaxConsecutiveRenderFaults, _root.Name ?? _root.GetType().Name, ex);
            if (_consecutiveRenderFaults >= MaxConsecutiveRenderFaults)
            {
                _renderFaultMessage = "This surface paused after repeated rendering errors. Close or reload this tab to recover; your saved data is preserved.";
            }
            else
            {
                _deferredRenderInvalidations |= HavenInvalidationKinds.Paint;
                ScheduleDeferredRenderFlush();
            }
        }
        finally
        {
            _inRenderPass = false;
            while (drawingScopes.Count > 0) drawingScopes.Pop().Dispose();
            foreach (var paragraph in _paragraphFrames.Values) paragraph.Dispose();
            _paragraphFrames.Clear();
        }
    }

    private void ScheduleDeferredRenderFlush()
    {
        if (_deferredRenderPostQueued) return;
        _deferredRenderPostQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _deferredRenderPostQueued = false;
            var pending = _deferredRenderInvalidations;
            _deferredRenderInvalidations = HavenInvalidationKinds.None;
            if (pending == HavenInvalidationKinds.None || _root is null) return;
            ApplyInvalidation(_root, pending);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void AttachTopLevelPointerObserver()
    {
        DetachTopLevelPointerObserver();
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void DetachTopLevelPointerObserver()
    {
        if (_topLevel is null) return;
        _topLevel.RemoveHandler(PointerPressedEvent, OnTopLevelPointerPressed);
        _topLevel = null;
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && (ReferenceEquals(visual, this) || visual.GetVisualAncestors().Contains(this))) return;
        NotifyPointerPressedOutside();
    }

    internal void NotifyPointerPressedOutside()
    {
        if (_input?.DismissPopups() == true) InvalidateScene();
        PointerPressedOutside?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsNativeControlSource(e.Source)) return;
        ConfigureInputRouter();
        var p = e.GetPosition(this);
        var previousInput = _boundedMultilineInputs.Count == 0 ? null : _input?.Focused as Input;
        var previousCaret = previousInput is { UsesBoundedMultilineViewport: true } ? previousInput.CaretIndex : (int?)null;
        _input?.PointerMoved(
            new HavenPoint(p.X, p.Y),
            e.Pointer.Type == PointerType.Touch ? HavenPointerKind.Touch : e.Pointer.Type == PointerType.Pen ? HavenPointerKind.Pen : HavenPointerKind.Mouse,
            ToHavenModifiers(e.KeyModifiers));
        // Preserve manual scroll during idle hover; a genuine changed drag
        // selection endpoint is a caret gesture.
        if (previousCaret is { } index && ReferenceEquals(_input?.Focused, previousInput)
            && previousInput!.CaretIndex != index)
            RevealFocusedMultilineCaret();
        UpdatePointerCursor(p);
        TrackCommandTip(e.Pointer.Type == PointerType.Mouse && e.Pointer.Captured is null ? _input?.Hovered : null);
        // Hover/state changes invalidate through the retained element subscription. An idle
        // pointer sample with the same visual state needs no whole-scene repaint. Keep the
        // legacy fallback while this host owns a captured gesture, including custom canvases.
        if (ReferenceEquals(e.Pointer.Captured, this)) InvalidateScene();
    }

    private Haven.UI.Components.Button? _tipTarget;
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromMilliseconds(CuiToolTips.DelayMilliseconds) };

    // The whole scene is one native control. Track the semantic command so a
    // move to the next tool closes the previous tip and restarts the delay.
    private bool _keyboardTip;

    private void TrackCommandTip(HavenElement? hit, bool keyboard = false)
    {
        var target = hit as Haven.UI.Components.Button;
        if (target is not null && (string.IsNullOrWhiteSpace(target.IconKey) ||
            !string.IsNullOrWhiteSpace(target.Content) || string.IsNullOrWhiteSpace(target.Accessibility.AccessibleName)))
            target = null;
        if (ReferenceEquals(target, _tipTarget) && _keyboardTip == keyboard) return;
        _keyboardTip = keyboard;
        _tipTimer.Stop();
        ToolTip.SetIsOpen(this, false);
        ToolTip.SetTip(this, null);
        _tipTarget = target;
        if (target is not null) _tipTimer.Start();
    }

    private void ShowCommandTip(object? sender, EventArgs args)
    {
        _tipTimer.Stop();
        if (_tipTarget is not { } target || !IsEffectivelyVisible || !_subscriptions.Contains(target)) return;
        if (_keyboardTip)
        {
            if (!IsFocused || !ReferenceEquals(_input?.Focused, target)) return;
        }
        else if (!ReferenceEquals(_input?.Hovered, target) || !target.State.HasFlag(HavenElementState.Hover) || !IsPointerOver) return;
        ToolTip.SetTip(this, target.Accessibility.Description ?? target.Accessibility.AccessibleName);
        ToolTip.SetIsOpen(this, true);
    }

    private HavenCursor? _pointerCursor;
    private HavenCursor? _cursorOverride;
    public void SetCursorOverride(HavenCursor? cursor)
    {
        _cursorOverride = cursor;
        UpdatePointerCursor(default);
    }
    private void UpdatePointerCursor(Point point)
    {
        var cursor = _cursorOverride ?? _input?.CursorAt(new HavenPoint(point.X, point.Y)) ?? HavenCursor.Default;
        if (_pointerCursor == cursor) return;
        _pointerCursor = cursor;
        Cursor = new Cursor(cursor switch
        {
            HavenCursor.NotAllowed => StandardCursorType.No,
            HavenCursor.Pointer => StandardCursorType.Hand,
            HavenCursor.Text => StandardCursorType.Ibeam,
            HavenCursor.Grab or HavenCursor.Grabbing or HavenCursor.Move => StandardCursorType.SizeAll,
            HavenCursor.Crosshair or HavenCursor.Rotate => StandardCursorType.Cross,
            HavenCursor.ResizeHorizontal => StandardCursorType.SizeWestEast,
            HavenCursor.ResizeVertical => StandardCursorType.SizeNorthSouth,
            HavenCursor.ResizeNorthWestSouthEast => StandardCursorType.TopLeftCorner,
            HavenCursor.ResizeNorthEastSouthWest => StandardCursorType.TopRightCorner,
            _ => StandardCursorType.Arrow
        });
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        TrackCommandTip(null);
        _input?.PointerExited();
        if (ReferenceEquals(e.Pointer.Captured, this)) InvalidateScene();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        TrackCommandTip(null);
        if (IsNativeControlSource(e.Source)) return;
        ConfigureInputRouter();
        var p = e.GetPosition(this);
        var updateKind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        var pointerButton = updateKind switch
        {
            PointerUpdateKind.RightButtonPressed => HavenPointerButton.Secondary,
            PointerUpdateKind.MiddleButtonPressed => HavenPointerButton.Middle,
            _ => HavenPointerButton.Primary
        };
        if (pointerButton != HavenPointerButton.Primary) return;
        var viewportHit = _boundedMultilineInputs.Count == 0 ? null
            : _input?.HitTest(new HavenPoint(p.X, p.Y)) as Input;
        _input?.PointerPressed(
            new HavenPoint(p.X, p.Y),
            e.Pointer.Type == PointerType.Touch ? HavenPointerKind.Touch : e.Pointer.Type == PointerType.Pen ? HavenPointerKind.Pen : HavenPointerKind.Mouse,
            pointerButton,
            ToHavenModifiers(e.KeyModifiers), e.ClickCount);
        UpdatePointerCursor(p);
        Focus();
        // Focus may place the semantic caret at the end before the router
        // resolves the mouse hit. Reveal only AFTER the exact hit and final
        // selection have used the viewport the user was actually looking at.
        if (viewportHit is { UsesBoundedMultilineViewport: true } && ReferenceEquals(_input?.Focused, viewportHit))
            RevealFocusedMultilineCaret();
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateScene();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (IsNativeControlSource(e.Source)) return;
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            RaiseEvent(new ContextRequestedEventArgs(e));
            e.Handled = true;
            return;
        }
        ConfigureInputRouter();
        var p = e.GetPosition(this);
        _input?.PointerReleased(new HavenPoint(p.X, p.Y), ToHavenModifiers(e.KeyModifiers));
        UpdatePointerCursor(p);
        e.Pointer.Capture(null);
        e.Handled = true;
        InvalidateScene();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_input?.CancelPointer() != true) return;
        _pointerCursor = null;
        Cursor = Cursor.Default;
        InvalidateScene();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        TrackCommandTip(null);
        if (IsNativeControlSource(e.Source)) return;
        ScrollAtPointer(e);
    }

    /// <summary>Opt in only for hosted artwork with no scroll model of its own.
    /// Native fields, popups, captures and other hosts keep their wheel input.</summary>
    internal void ForwardArtworkWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.Pointer.Captured is not null || sender is not Control host ||
            !host.IsEffectivelyVisible || !IsNativeControlSource(host) ||
            !ReferenceEquals(host, e.Source) && !(e.Source is Visual child && host.IsVisualAncestorOf(child))) return;
        TrackCommandTip(null);
        ScrollAtPointer(e);
    }

    private void ScrollAtPointer(PointerWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_input?.Scroll(new HavenPoint(p.X, p.Y), -e.Delta.X * 48d, -e.Delta.Y * 48d) == true)
        {
            e.Handled = true;
            InvalidateMeasure();
            InvalidateScene();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        TrackCommandTip(null);
        // Native-origin keys (from a mounted native control such as the TextBox) must not feed the
        // separate HUI router; leave ordinary Avalonia propagation/default commands intact.
        if (IsNativeControlSource(e.Source)) return;
        ConfigureInputRouter();
        if (_input?.KeyDown(MapInputKey(e.Key), ToHavenModifiers(e.KeyModifiers)) != true) return;
        if (e.Key is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End
            or Key.Back or Key.Delete or Key.Enter
            || (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.A or Key.X or Key.Y or Key.Z))
            RevealFocusedMultilineCaret();
        if (e.Key is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down)
            TrackCommandTip(_input.Focused, keyboard: true);
        e.Handled = true;
        InvalidateMeasure();
        InvalidateScene();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (IsNativeControlSource(e.Source)) return;
        if (_input?.KeyUp(MapInputKey(e.Key)) != true) return;
        e.Handled = true;
        InvalidateScene();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (IsNativeControlSource(e.Source)) return;
        if (_input?.TextInput(e.Text) != true) return;
        RevealFocusedMultilineCaret();
        e.Handled = true;
        InvalidateMeasure();
        InvalidateScene();
    }

    private void ConfigureInputRouter()
    {
        if (_input is null) return;
        _input.InputCaretHitTest = HitTestInputCaret;
        _input.InputCaretNavigation = NavigateInputCaret;
        _input.ClipboardCopyRequested -= OnClipboardCopyRequested;
        _input.ClipboardCopyRequested += OnClipboardCopyRequested;
        _input.ClipboardPasteRequested -= OnClipboardPasteRequested;
        _input.ClipboardPasteRequested += OnClipboardPasteRequested;
    }

    private void RefreshVerticalScrollBarStyle()
    {
        if (_input is null || _root is null
            || !_root.DescendantsAndSelf().OfType<Container>().Any(container => container.VerticalScrollBarEnabled))
            return;
        object? Resource(string key) => this.TryFindResource(key, out var scoped)
            ? scoped
            : Avalonia.Application.Current?.TryFindResource(key, out var shared) == true ? shared : null;
        double Positive(string key, double fallback) => Resource(key) is double value
            && double.IsFinite(value) && value > 0 ? value : fallback;
        string BrushToken(string key, string fallback) => Resource(key) is IBrush ? key : fallback;

        var defaults = HavenVerticalScrollBarStyle.Default;
        var radius = Resource("CuiScrollThumbRadius") is CornerRadius corners
            && double.IsFinite(corners.TopLeft) && corners.TopLeft >= 0 ? corners.TopLeft : defaults.Radius;
        var style = new HavenVerticalScrollBarStyle(
            Positive("CuiScrollThumbThickness", defaults.ThumbThickness),
            Positive("CuiScrollBarSize", defaults.HitThickness),
            radius,
            BrushToken("CuiScrollThumbBrush", defaults.NormalBrush),
            BrushToken("CuiScrollThumbHoverBrush", defaults.HoverBrush),
            BrushToken("CuiScrollThumbPressedBrush", defaults.PressedBrush));
        if (_input.VerticalScrollBarStyle == style) return;
        _input.VerticalScrollBarStyle = style;
        InvalidateScene();
    }

    private bool IsMountedBoundedMultilineInput(Input input) =>
        _boundedMultilineInputs.Contains(input) && input.UsesBoundedMultilineViewport
        && IsNativeHostEffectivelyVisible(input);

    private bool UpdateBoundedMultilineViewport(Input input, bool revealCaret)
    {
        if (!IsMountedBoundedMultilineInput(input)) return false;
        var padding = input.GetValue(HavenProperties.Padding);
        var width = Math.Max(0, input.Bounds.Width - ResolveInputPixels(padding.Left) - ResolveInputPixels(padding.Right));
        var height = Math.Max(0, input.Bounds.Height - ResolveInputPixels(padding.Top) - ResolveInputPixels(padding.Bottom));
        if (width <= 0 || height <= 0 || string.IsNullOrEmpty(input.Text))
            return input.UpdateMultilineViewport(height, 0);

        var info = InputTextLayout(input, width);
        using var layout = CreateEditableTextLayout(info, this);
        if (!revealCaret || !IsFocused || !ReferenceEquals(_input?.Focused, input)
            || !input.State.HasFlag(HavenElementState.Focused))
            return input.UpdateMultilineViewport(height, layout.Height);

        var caretIndex = Math.Clamp(input.CaretIndex, 0, info.Text.Length);
        var caret = layout.HitTestTextPosition(caretIndex);
        var bottom = caret.Y + MultilineCaretHeight(info, layout, caret, caretIndex);
        return input.UpdateMultilineViewport(height, layout.Height, caret.Y, bottom);
    }

    private void RevealFocusedMultilineCaret()
    {
        if (_input?.Focused is not Input input || !IsMountedBoundedMultilineInput(input)) return;
        input.FollowMultilineCaret();
        if (UpdateBoundedMultilineViewport(input, revealCaret: true)) InvalidateScene();
    }

    private double ScrollBoundedMultilineInput(Input input, double delta)
    {
        if (!IsMountedBoundedMultilineInput(input)) return 0;
        // Clamp to the current actual shape, without snapping a caret back
        // into view before the user's manual wheel gesture is applied.
        if (UpdateBoundedMultilineViewport(input, revealCaret: false)) InvalidateScene();
        return input.ScrollMultilineViewport(delta);
    }

    internal int HitTestInputCaret(Input input, HavenPoint localPoint)
    {
        if (string.IsNullOrEmpty(input.Text)) return 0;

        var padding = input.GetValue(HavenProperties.Padding);
        var left = ResolveInputPixels(padding.Left);
        var top = ResolveInputPixels(padding.Top);
        var right = ResolveInputPixels(padding.Right);
        var bottom = ResolveInputPixels(padding.Bottom);
        var contentWidth = Math.Max(1d, input.Bounds.Width - left - right);
        var contentHeight = Math.Max(1d, input.Bounds.Height - top - bottom);
        var layoutInfo = InputTextLayout(input, contentWidth);
        using var layout = CreateEditableTextLayout(layoutInfo, this);

        var verticalOffset = input.Multiline ? 0d : Math.Max(0d, (contentHeight - layout.Height) / 2d);
        var point = layoutInfo.BoundedMultilineViewport
            ? new Point(Math.Max(0d, localPoint.X - left),
                Math.Clamp(localPoint.Y - top, 0d, contentHeight) + MultilineViewportOffset(layoutInfo, layout, contentHeight))
            : new Point(
                Math.Max(0d, localPoint.X - left + InputScroll(layoutInfo, layout, contentWidth)),
                Math.Max(0d, localPoint.Y - top - verticalOffset));
        var hit = layout.HitTestPoint(point).CharacterHit;
        return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, input.Text.Length);
    }

    internal int NavigateInputCaret(Input input, HavenKey key)
    {
        if (!input.Multiline || string.IsNullOrEmpty(input.Text)) return input.CaretIndex;

        var padding = input.GetValue(HavenProperties.Padding);
        var left = ResolveInputPixels(padding.Left);
        var right = ResolveInputPixels(padding.Right);
        var contentWidth = Math.Max(1d, input.Bounds.Width - left - right);
        var layoutInfo = InputTextLayout(input, contentWidth);
        using var layout = CreateEditableTextLayout(layoutInfo, this);
        if (layout.TextLines.Count == 0) return input.CaretIndex;

        var caret = Math.Clamp(input.CaretIndex, 0, input.Text.Length);
        var lineIndex = Math.Clamp(layout.GetLineIndexFromCharacterIndex(caret, trailingEdge: false), 0, layout.TextLines.Count - 1);
        var line = layout.TextLines[lineIndex];

        if (key == HavenKey.Home)
            return Math.Clamp(line.FirstTextSourceIndex, 0, input.Text.Length);
        if (key == HavenKey.End)
            return Math.Clamp(line.FirstTextSourceIndex + Math.Max(0, line.Length - line.NewLineLength), 0, input.Text.Length);

        var targetLineIndex = key switch
        {
            HavenKey.Up => lineIndex - 1,
            HavenKey.Down => lineIndex + 1,
            _ => lineIndex
        };
        if (targetLineIndex < 0 || targetLineIndex >= layout.TextLines.Count) return caret;

        var targetLine = layout.TextLines[targetLineIndex];
        var targetStart = Math.Clamp(targetLine.FirstTextSourceIndex, 0, input.Text.Length);
        var targetEnd = Math.Clamp(
            targetLine.FirstTextSourceIndex + Math.Max(0, targetLine.Length - targetLine.NewLineLength),
            targetStart,
            input.Text.Length);
        var currentPosition = layout.HitTestTextPosition(caret);
        var targetPosition = layout.HitTestTextPosition(targetStart);
        var hit = layout.HitTestPoint(new Point(
            Math.Max(0d, currentPosition.X),
            targetPosition.Y + Math.Max(1d, targetLine.Height) / 2d)).CharacterHit;
        return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, targetStart, targetEnd);
    }

    private static HavenTextLayout InputTextLayout(Input input, double contentWidth) =>
        HavenTextLayout.FromElement(input.DisplayText, input, contentWidth, centerVertically: !input.Multiline);

    internal static HavenInputModifiers ToHavenModifiers(KeyModifiers modifiers) => new(
        Shift: modifiers.HasFlag(KeyModifiers.Shift),
        Control: modifiers.HasFlag(KeyModifiers.Control),
        Alt: modifiers.HasFlag(KeyModifiers.Alt),
        Meta: modifiers.HasFlag(KeyModifiers.Meta));

    internal static HavenKey MapInputKey(Key key) => key switch
    {
        Key.Enter => HavenKey.Enter,
        Key.Space => HavenKey.Space,
        Key.Escape => HavenKey.Escape,
        Key.Tab => HavenKey.Tab,
        Key.Left => HavenKey.Left,
        Key.Right => HavenKey.Right,
        Key.Up => HavenKey.Up,
        Key.Down => HavenKey.Down,
        Key.PageUp => HavenKey.PageUp,
        Key.PageDown => HavenKey.PageDown,
        Key.Home => HavenKey.Home,
        Key.End => HavenKey.End,
        Key.Back => HavenKey.Backspace,
        Key.Delete => HavenKey.Delete,
        Key.A => HavenKey.A,
        Key.B => HavenKey.B,
        Key.C => HavenKey.C,
        Key.D => HavenKey.D,
        Key.E => HavenKey.E,
        Key.F => HavenKey.F,
        Key.G => HavenKey.G,
        Key.H => HavenKey.H,
        Key.I => HavenKey.I,
        Key.J => HavenKey.J,
        Key.K => HavenKey.K,
        Key.L => HavenKey.L,
        Key.M => HavenKey.M,
        Key.N => HavenKey.N,
        Key.O => HavenKey.O,
        Key.P => HavenKey.P,
        Key.Q => HavenKey.Q,
        Key.R => HavenKey.R,
        Key.S => HavenKey.S,
        Key.T => HavenKey.T,
        Key.U => HavenKey.U,
        Key.V => HavenKey.V,
        Key.W => HavenKey.W,
        Key.X => HavenKey.X,
        Key.Y => HavenKey.Y,
        Key.Z => HavenKey.Z,
        _ => HavenKey.Unknown
    };

    private static double ResolveInputPixels(HavenLength length) =>
        length.Unit == HavenLengthUnit.Pixel ? Math.Max(0d, length.Value) : 0d;

    internal static IReadOnlyList<Avalonia.Rect> ResolveSelectionRects(HavenTextSelectionCommand selection, Control? scope = null)
    {
        if (selection.SelectionLength <= 0 || string.IsNullOrEmpty(selection.Layout.Text) || selection.Rect.Width <= 0 || selection.Rect.Height <= 0)
            return [];

        if (selection.Layout.Paragraph is { } paragraph)
            return paragraph.SelectionRects(selection.SelectionStart, selection.SelectionLength)
                .Select(range => new Avalonia.Rect(selection.Layout.ParagraphOrigin.X + range.X,
                    selection.Layout.ParagraphOrigin.Y + range.Y, range.Width, range.Height)).ToArray();

        using var layout = CreateEditableTextLayout(selection.Layout, scope);
        var start = Math.Clamp(selection.SelectionStart, 0, selection.Layout.Text.Length);
        var length = Math.Clamp(selection.SelectionLength, 0, selection.Layout.Text.Length - start);
        if (length == 0) return [];
        var origin = EditableTextOrigin(selection.Rect, selection.Layout, layout);
        var result = new List<Avalonia.Rect>();
        foreach (var range in layout.HitTestTextRange(start, length))
        {
            var leftEdge = Math.Max(selection.Rect.X, origin.X + range.X);
            var topEdge = Math.Max(selection.Rect.Y, origin.Y + range.Y);
            var rightEdge = Math.Min(selection.Rect.Right, origin.X + range.Right);
            var bottomEdge = Math.Min(selection.Rect.Bottom, origin.Y + range.Bottom);
            if (rightEdge > leftEdge && bottomEdge > topEdge)
                result.Add(new Avalonia.Rect(leftEdge, topEdge, rightEdge - leftEdge, bottomEdge - topEdge));
        }
        return result;
    }

    internal static Avalonia.Rect ResolveCaretRect(HavenCaretCommand caret, Control? scope = null)
    {
        if (caret.Rect.Width <= 0 || caret.Rect.Height <= 0) return default;
        var layoutInfo = caret.FullLayout ?? caret.PrefixLayout;
        if (layoutInfo.Paragraph is { } paragraph)
        {
            var paragraphPosition = paragraph.CaretRect(caret.CaretIndex >= 0 ? caret.CaretIndex : layoutInfo.Text.Length);
            return new Avalonia.Rect(layoutInfo.ParagraphOrigin.X + paragraphPosition.X,
                layoutInfo.ParagraphOrigin.Y + paragraphPosition.Y, 1.5d, paragraphPosition.Height);
        }
        using var layout = CreateEditableTextLayout(layoutInfo, scope);
        var caretIndex = caret.CaretIndex >= 0
            ? Math.Clamp(caret.CaretIndex, 0, layoutInfo.Text.Length)
            : layoutInfo.Text.Length;
        var origin = EditableTextOrigin(caret.Rect, layoutInfo, layout);
        var position = string.IsNullOrEmpty(layoutInfo.Text)
            ? new Avalonia.Rect(0, 0, 0, Math.Max(layoutInfo.FontSize, layout.Height))
            : layout.HitTestTextPosition(caretIndex);
        var maxX = Math.Max(caret.Rect.X, caret.Rect.Right - 1.5d);
        var x = Math.Clamp(origin.X + position.X, caret.Rect.X, maxX);
        var lineHeight = position.Height > 0 ? position.Height : Math.Max(layoutInfo.FontSize, layout.Height);
        if (layoutInfo.BoundedMultilineViewport)
        {
            // The caret must intersect its actual viewport, not be clamped
            // into a false visible position after manual scrolling.
            var actualTop = origin.Y + position.Y;
            var visibleTop = Math.Max(caret.Rect.Y, actualTop);
            var visibleBottom = Math.Min(caret.Rect.Bottom, actualTop + MultilineCaretHeight(layoutInfo, layout, position, caretIndex));
            return new Avalonia.Rect(x, visibleTop, 1.5d, Math.Max(0d, visibleBottom - visibleTop));
        }
        var y = Math.Clamp(origin.Y + position.Y, caret.Rect.Y, caret.Rect.Bottom);
        var height = Math.Max(0d, Math.Min(lineHeight, caret.Rect.Bottom - y));
        return new Avalonia.Rect(x, y, 1.5d, height);
    }

    private static TextLayout CreateEditableTextLayout(HavenTextLayout layout, Control? scope, IBrush? foreground = null)
    {
        var family = layout.FontFamily;
        var fontFamily = HavenUiFont.Resolve(family, scope, layout.UseInterfaceFont, layout.UseHeadingFont);
        var typeface = new Typeface(fontFamily, layout.Italic ? FontStyle.Italic : FontStyle.Normal, Weight(layout.FontWeight), FontStretch.Normal);
        return new Avalonia.Media.TextFormatting.TextLayout(
            layout.Text,
            typeface,
            layout.FontSize,
            foreground: foreground,
            textAlignment: TextAlignment.Left,
            textWrapping: layout.CenterVertically && !layout.BoundedMultilineViewport ? TextWrapping.NoWrap : TextWrapping.Wrap,
            maxWidth: layout.EditingCaret.HasValue && !layout.BoundedMultilineViewport ? double.PositiveInfinity : Math.Max(1d, layout.MaxWidth),
            maxHeight: double.PositiveInfinity);
    }

    private static double InputScroll(HavenTextLayout info, TextLayout layout, double width)
    {
        if (info.EditingCaret is not { } caret || info.Text.Length == 0) return 0;
        var position = layout.HitTestTextPosition(Math.Clamp(caret, 0, info.Text.Length));
        return Math.Max(0, position.X + 2 - width);
    }

    private static double MultilineCaretHeight(HavenTextLayout info, TextLayout layout, Avalonia.Rect position, int caretIndex)
    {
        if (position.Height > 0) return position.Height;
        if (layout.TextLines.Count == 0) return info.FontSize;
        var lineIndex = string.IsNullOrEmpty(info.Text) ? 0
            : Math.Clamp(layout.GetLineIndexFromCharacterIndex(caretIndex, trailingEdge: false), 0, layout.TextLines.Count - 1);
        return layout.TextLines[lineIndex].Height;
    }

    private static double MultilineViewportOffset(HavenTextLayout info, TextLayout layout, double height) =>
        double.IsFinite(info.MultilineViewportOffsetY) && double.IsFinite(layout.Height) && double.IsFinite(height)
            ? Math.Clamp(info.MultilineViewportOffsetY, 0d, Math.Max(0d, layout.Height - height)) : 0d;

    private static Point EditableTextOrigin(HavenRect rect, HavenTextLayout info, TextLayout layout) =>
        info.BoundedMultilineViewport
            ? new Point(rect.X, rect.Y - MultilineViewportOffset(info, layout, rect.Height))
            : new Point(rect.X - InputScroll(info, layout, rect.Width),
                rect.Y + (info.CenterVertically ? Math.Max(0d, (rect.Height - layout.Height) / 2d) : 0d));

    private async void OnClipboardCopyRequested(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("9to1 clipboard copy failed: " + ex.Message);
        }
    }

    private async void OnClipboardPasteRequested()
    {
        var router = _input;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (router is null || clipboard is null) return;
        try
        {
            var text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard);
            if (!ReferenceEquals(router, _input) || string.IsNullOrEmpty(text) || !router.PasteText(text)) return;
            RevealFocusedMultilineCaret();
            InvalidateMeasure();
            InvalidateScene();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("9to1 clipboard paste failed: " + ex.Message);
        }
    }

    private void Draw(DrawingContext context, HavenDrawCommand command)
    {
        if (command.Opacity < .9999d)
        {
            using var opacity = context.PushOpacity(Math.Clamp(command.Opacity, 0d, 1d));
            DrawCore(context, command);
            return;
        }
        DrawCore(context, command);
    }

    private void DrawCore(DrawingContext context, HavenDrawCommand command)
    {
        switch (command)
        {
            case HavenFillRoundedRectCommand fill: context.DrawRectangle(Resolve(fill.Brush), null, Rect(fill.Rect), fill.Radius, fill.Radius, default); break;
            case HavenStrokeRoundedRectCommand stroke: context.DrawRectangle(null, new Pen(Resolve(stroke.Pen.Brush), stroke.Pen.Thickness), Rect(stroke.Rect), stroke.Radius, stroke.Radius, default); break;
            case HavenTextCommand text:
            {
                if (text.Layout.Paragraph is AvaloniaParagraphLayout paragraph)
                {
                    paragraph.Draw(ParagraphFrame(paragraph), context, text.Layout.ParagraphOrigin,
                        text.Layout.ParagraphStart, text.Layout.ParagraphLength);
                    break;
                }
                if (text.Layout.EditingCaret.HasValue || text.Layout.BoundedMultilineViewport)
                {
                    using var layout = CreateEditableTextLayout(text.Layout, this, Resolve(text.Brush));
                    using (context.PushClip(Rect(text.Rect)))
                        layout.Draw(context, EditableTextOrigin(text.Rect, text.Layout, layout));
                    break;
                }
                var formatted = CreateText(text.Layout, Resolve(text.Brush));
                if (text.Layout.Alignment == HavenParagraphAlignment.Center) formatted.TextAlignment = TextAlignment.Center;
                if (text.Layout.Alignment == HavenParagraphAlignment.Right) formatted.TextAlignment = TextAlignment.Right;
                if (text.Layout.Underline && text.Layout.Text.Length > 0) formatted.SetTextDecorations(TextDecorations.Underline);
                if (text.Layout.SingleLineEllipsis)
                {
                    formatted.MaxLineCount = 1;
                    formatted.Trimming = TextTrimming.CharacterEllipsis;
                }
                var y = text.Layout.CenterVertically
                    ? text.Rect.Y + Math.Max(0, (text.Rect.Height - formatted.Height) / 2d)
                    : text.Rect.Y;
                context.DrawText(formatted, new Point(text.Rect.X, y));
                break;
            }
            case HavenTextSelectionCommand selection:
            {
                var brush = Resolve(selection.Brush);
                var ranges = selection.Layout.Paragraph is AvaloniaParagraphLayout paragraph
                    ? paragraph.SelectionRects(ParagraphFrame(paragraph), selection.SelectionStart, selection.SelectionLength)
                        .Select(range => new Avalonia.Rect(selection.Layout.ParagraphOrigin.X + range.X,
                            selection.Layout.ParagraphOrigin.Y + range.Y, range.Width, range.Height))
                    : ResolveSelectionRects(selection, this);
                foreach (var range in ranges)
                    context.DrawRectangle(brush, null, range, 0, 0, default);
                break;
            }
            case HavenCaretCommand caret:
            {
                var descriptor = caret.FullLayout ?? caret.PrefixLayout;
                Avalonia.Rect rect;
                if (descriptor.Paragraph is AvaloniaParagraphLayout paragraph)
                {
                    var position = paragraph.CaretRect(ParagraphFrame(paragraph),
                        caret.CaretIndex >= 0 ? caret.CaretIndex : descriptor.Text.Length);
                    rect = new Avalonia.Rect(descriptor.ParagraphOrigin.X + position.X,
                        descriptor.ParagraphOrigin.Y + position.Y, 1.5d, position.Height);
                }
                else rect = ResolveCaretRect(caret, this);
                if (rect.Width <= 0 || rect.Height <= 0) break;
                var brush = Resolve(caret.Brush);
                context.DrawLine(new Pen(brush, rect.Width), new Point(rect.X, rect.Y), new Point(rect.X, rect.Bottom));
                break;
            }
            case HavenLineCommand line: context.DrawLine(new Pen(Resolve(line.Pen.Brush), line.Pen.Thickness), new Point(line.Start.X, line.Start.Y), new Point(line.End.X, line.End.Y)); break;
            case HavenEllipseCommand ellipse: context.DrawEllipse(Resolve(ellipse.Brush), ellipse.Pen is null ? null : new Pen(Resolve(ellipse.Pen.Brush), ellipse.Pen.Thickness), new Point(ellipse.Rect.X + ellipse.Rect.Width / 2, ellipse.Rect.Y + ellipse.Rect.Height / 2), ellipse.Rect.Width / 2, ellipse.Rect.Height / 2); break;
            case Haven.Desktop.Views.Pages.Work.WorkVectorCommand vector: vector.Draw(context); break;
            case HavenGeometryCommand geometry: context.DrawGeometry(geometry.Fill is null ? null : Resolve(geometry.Fill), geometry.Stroke is null ? null : new Pen(Resolve(geometry.Stroke.Brush), geometry.Stroke.Thickness), CreateGeometry(geometry.Geometry, geometry.Rect)); break;
            case HavenIconCommand icon:
            {
                // Use the same cap, join and optical weight as the shared outline icons.
                var side = Math.Min(icon.Rect.Width, icon.Rect.Height);
                var stroke = icon.Key == "bold" ? 2.5d : HavenIconCatalog.StrokeWidth;
                var pen = new Pen(Resolve(icon.Brush), Math.Max(1.35d, side * stroke / 24d),
                    lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                context.DrawGeometry(null, pen, CreateGeometry(HavenIconCatalog.Resolve(icon.Key), icon.Rect, true));
                break;
            }
            case HavenImageCommand image: DrawImage(context, image); break;
            case HavenShadowCommand shadow: DrawEffect(context, shadow.Rect, shadow.Radius, shadow.Shadow.Brush, shadow.Shadow.OffsetX, shadow.Shadow.OffsetY, shadow.Shadow.Blur, shadow.Shadow.Spread); break;
            case HavenGlowCommand glow:
                DrawEffect(context, glow.Rect, glow.Radius, glow.Glow.Brush, 0, 0, glow.Glow.Blur, 0);
                break;
            case HavenFocusRingCommand focus:
            {
                if (!IsFocused || !IsEffectivelyEnabled) break;
                var ring = ResolveFocusRingWithSupport(focus, this);
                if (ring.Rect.Width > 0 && ring.Rect.Height > 0 && ring.Thickness > 0)
                {
                    if (ring.SupportBrush is not null)
                        context.DrawRectangle(null, new Pen(ring.SupportBrush, ring.SupportThickness),
                            ring.Rect, ring.Radius, ring.Radius, default);
                    context.DrawRectangle(null, new Pen(ring.Brush, ring.Thickness), ring.Rect, ring.Radius, ring.Radius, default);
                }
                break;
            }
        }
    }

    internal static (Avalonia.Rect Rect, IBrush Brush, double Thickness, double Radius) ResolveFocusRing(
        HavenFocusRingCommand command, Control? scope = null)
    {
        var ring = ResolveFocusRingWithSupport(command, scope);
        return (ring.Rect, ring.Brush, ring.Thickness, ring.Radius);
    }

    internal static (Avalonia.Rect Rect, IBrush Brush, double Thickness, double Radius, IBrush? SupportBrush, double SupportThickness)
        ResolveFocusRingWithSupport(HavenFocusRingCommand command, Control? scope = null)
    {
        object? value = null;
        if (scope?.TryFindResource("CuiFocusIndicatorThickness", out value) != true)
            Avalonia.Application.Current?.TryFindResource("CuiFocusIndicatorThickness", out value);
        var requested = value is double thickness && double.IsFinite(thickness) && thickness > 0 ? thickness : 2d;
        var ink = ResolveFocusInk(command, scope);
        // Stroke widths are centred on their paths. Clear the authored border's
        // inner half plus one logical pixel, then keep the complete focus stroke
        // inside the button so a scroll viewport cannot cut its outer half off.
        var clearance = Math.Max(0, command.BorderWidth) / 2d + 1d;
        var available = Math.Max(0, Math.Min(command.Rect.Width, command.Rect.Height) - clearance * 2d);
        // A multitone fill may need a contrasting supporting stroke. Leave one
        // pixel on each side of the normal-width ink, moving both paths inward
        // so even that wider stroke preserves the same border clearance.
        var supportExtra = ink.Support is null ? 0d : Math.Min(2d, available);
        var width = Math.Min(requested, Math.Max(0, available - supportExtra));
        var supportWidth = ink.Support is null ? 0d : width + supportExtra;
        var inset = clearance + Math.Max(width, supportWidth) / 2d;
        var rect = new Avalonia.Rect(command.Rect.X + inset, command.Rect.Y + inset,
            Math.Max(0, command.Rect.Width - inset * 2d), Math.Max(0, command.Rect.Height - inset * 2d));
        return (rect, ink.Brush, width, Math.Max(0, command.Radius - inset), ink.Support, supportWidth);
    }

    private static (IBrush Brush, IBrush? Support) ResolveFocusInk(HavenFocusRingCommand command, Control? scope)
    {
        const double minimumContrast = 3d;
        var focus = HavenAvaloniaThemeResolver.Resolve("CuiFocusBrush", scope);
        if (command.Background is null) return (focus, null);
        var foregrounds = FocusBrushSamples(focus);
        var fills = FocusBrushSamples(ResolveBrush(command.Background, scope));
        // CUI's canonical panel/backdrop roles are solid, including glass themes;
        // their separate material resources continue to own the visual effects.
        // Unknown image/drawing fills retain their authored focus resource here.
        if (foregrounds.Length == 0 || fills.Length == 0
            || HavenAvaloniaThemeResolver.Resolve("CuiPanelBrush", scope) is not ISolidColorBrush panel
            || HavenAvaloniaThemeResolver.Resolve("CuiBackgroundBrush", scope) is not ISolidColorBrush backdrop)
            return (focus, null);
        var surface = CompositeFocusColour(panel.Color,
            Color.FromRgb(backdrop.Color.R, backdrop.Color.G, backdrop.Color.B), panel.Opacity);
        var backgrounds = fills.Select(fill => CompositeFocusColour(fill, surface, command.Opacity)).Distinct().ToArray();
        if (command.HoverOpacity > 0d)
        {
            // Use the same contrast tint and actual overlay opacity as the fill
            // renderer; checking only the base misses its darker/lighter hover.
            var hover = (ISolidColorBrush)ResolveContrastHover(command.Background, scope);
            backgrounds = backgrounds.Select(background =>
                CompositeFocusColour(hover.Color, background, command.HoverOpacity * hover.Opacity)).Distinct().ToArray();
        }
        double Contrast(Color ink, Color background) =>
            CuiContrast.Ratio(CompositeFocusColour(ink, background, command.Opacity), background);
        if (foregrounds.All(ink => backgrounds.All(background => Contrast(ink, background) >= minimumContrast)))
            return (focus, null); // Preserve the scoped brush instance and its hue when already readable.

        var source = foregrounds[0];
        // Correct against every sampled fill, then verify every candidate against
        // the complete set. A midpoint colour alone misses gradient/pattern ends.
        // Small headroom avoids losing the minimum through 8-bit raster rounding.
        var candidates = backgrounds.Select(background => CuiContrast.EnsureForegroundContrast(source, background, 3.1d))
            .Append(Color.FromRgb(source.R, source.G, source.B)).Append(Colors.Black).Append(Colors.White)
            .Distinct().Where(ink => backgrounds.All(background => Contrast(ink, background) >= 3.1d))
            .OrderBy(ink => ColourDistance(ink, source)).ToArray();
        if (candidates.Length > 0) return (new SolidColorBrush(candidates[0]), null);

        // A fill spanning dark and light can have no single readable ink (for
        // example a continuous black-to-white gradient). Complementary strokes
        // provide an independently visible edge without altering that fill.
        var light = backgrounds.Min(background => Contrast(Colors.White, background));
        var dark = backgrounds.Min(background => Contrast(Colors.Black, background));
        return light >= dark ? (Brushes.White, Brushes.Black) : (Brushes.Black, Brushes.White);
    }

    private static Color[] FocusBrushSamples(IBrush brush)
    {
        static Color WithOpacity(Color colour, double opacity) => Color.FromArgb(
            (byte)Math.Round(colour.A * Math.Clamp(opacity, 0d, 1d)), colour.R, colour.G, colour.B);
        Color[] anchors;
        switch (brush)
        {
            case ISolidColorBrush solid:
                return [WithOpacity(solid.Color, brush.Opacity)];
            case IGradientBrush gradient:
                anchors = gradient.GradientStops.OrderBy(stop => stop.Offset)
                    .Select(stop => WithOpacity(stop.Color, brush.Opacity)).ToArray();
                break;
            case DrawingBrush { Drawing: DrawingGroup group }:
                // CUI vector patterns partition a tile into solid-colour geometry.
                // Sample each colour rather than the effect/glow representative.
                var geometry = group.Children.OfType<GeometryDrawing>().ToArray();
                if (geometry.Length != group.Children.Count || geometry.Any(item => item.Brush is not ISolidColorBrush)) return [];
                anchors = geometry.Select(item =>
                {
                    var fill = (ISolidColorBrush)item.Brush!;
                    return WithOpacity(fill.Color, fill.Opacity * brush.Opacity);
                }).Distinct().ToArray();
                break;
            default:
                return [];
        }
        // Include every authored stop/geometry colour and bounded intermediate
        // samples, also covering mixed pixels at vector edges. This is not image
        // analysis or a universal guarantee for arbitrary interpolated shaders.
        var samples = new List<Color>(anchors);
        for (var index = 1; index < anchors.Length; index++)
            for (var step = 1; step < 8; step++)
            {
                var from = anchors[index - 1];
                var to = anchors[index];
                var amount = step / 8d;
                samples.Add(Color.FromArgb(
                    (byte)Math.Round(from.A + (to.A - from.A) * amount),
                    (byte)Math.Round(from.R + (to.R - from.R) * amount),
                    (byte)Math.Round(from.G + (to.G - from.G) * amount),
                    (byte)Math.Round(from.B + (to.B - from.B) * amount)));
            }
        return samples.Distinct().ToArray();
    }

    private static Color CompositeFocusColour(Color foreground, Color background, double opacity = 1d)
    {
        var alpha = foreground.A / 255d * Math.Clamp(opacity, 0d, 1d);
        return Color.FromRgb(
            (byte)Math.Round(foreground.R * alpha + background.R * (1d - alpha)),
            (byte)Math.Round(foreground.G * alpha + background.G * (1d - alpha)),
            (byte)Math.Round(foreground.B * alpha + background.B * (1d - alpha)));
    }

    private static double ColourDistance(Color first, Color second) =>
        Math.Pow(first.R - second.R, 2) + Math.Pow(first.G - second.G, 2) + Math.Pow(first.B - second.B, 2);

    private void DrawImage(DrawingContext context, HavenImageCommand command)
    {
        var target = Rect(command.Rect);
        if (!_images.TryResolve(command.Image.Source, out var image) || image is null)
        {
            var border = new Pen(HavenAvaloniaThemeResolver.Resolve("Border", this), 1.5d);
            context.DrawRectangle(HavenAvaloniaThemeResolver.Resolve("SurfaceRaised", this), border, target, 8, 8, default);
            context.DrawLine(border, target.TopLeft + new Vector(8, 8), target.BottomRight - new Vector(8, 8));
            context.DrawLine(border, target.TopRight + new Vector(-8, 8), target.BottomLeft + new Vector(8, -8));
            return;
        }

        var destination = ImageDestination(target, image.Size, command.Layout);
        if (command.Layout is HavenImageLayout.Cover or HavenImageLayout.None)
        {
            using var clip = context.PushClip(target);
            context.DrawImage(image, destination);
            return;
        }
        context.DrawImage(image, destination);
    }

    private static Avalonia.Rect ImageDestination(Avalonia.Rect target, Size source, HavenImageLayout layout)
    {
        if (layout == HavenImageLayout.Fill || source.Width <= 0 || source.Height <= 0) return target;
        if (layout == HavenImageLayout.None)
            return new Avalonia.Rect(target.X + (target.Width - source.Width) / 2d, target.Y + (target.Height - source.Height) / 2d, source.Width, source.Height);
        var scale = layout == HavenImageLayout.Cover ? Math.Max(target.Width / source.Width, target.Height / source.Height) : Math.Min(target.Width / source.Width, target.Height / source.Height);
        var width = source.Width * scale;
        var height = source.Height * scale;
        return new Avalonia.Rect(target.X + (target.Width - width) / 2d, target.Y + (target.Height - height) / 2d, width, height);
    }

    private void DrawEffect(DrawingContext context, HavenRect bounds, double radius, HavenBrush brush, double offsetX, double offsetY, double blur, double spread)
    {
        var resolved = Resolve(brush);
        var color = HavenAvaloniaThemeResolver.EffectColor(resolved, "9to1 shadow/glow brush");
        var shadows = new BoxShadows(new BoxShadow { OffsetX = offsetX, OffsetY = offsetY, Blur = Math.Max(0, blur), Spread = spread, Color = color });
        context.DrawRectangle(Brushes.Transparent, null, Rect(bounds), radius, radius, shadows);
    }

    private static StreamGeometry CreateGeometry(HavenGeometry source, HavenRect target, bool preserveAspect = false)
    {
        var geometry = new StreamGeometry();
        using var writer = geometry.Open();
        writer.SetFillRule(source.Path.FillRule == HavenFillRule.NonZero ? FillRule.NonZero : FillRule.EvenOdd);
        foreach (var figure in source.Path.Figures)
        {
            writer.BeginFigure(MapPoint(figure.Start, source.ViewBox, target, preserveAspect), true);
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case HavenLineSegment line: writer.LineTo(MapPoint(line.End, source.ViewBox, target, preserveAspect), true); break;
                    case HavenQuadraticBezierSegment quadratic: writer.QuadraticBezierTo(MapPoint(quadratic.Control, source.ViewBox, target, preserveAspect), MapPoint(quadratic.End, source.ViewBox, target, preserveAspect), true); break;
                    case HavenCubicBezierSegment cubic: writer.CubicBezierTo(MapPoint(cubic.Control1, source.ViewBox, target, preserveAspect), MapPoint(cubic.Control2, source.ViewBox, target, preserveAspect), MapPoint(cubic.End, source.ViewBox, target, preserveAspect), true); break;
                    case HavenArcSegment arc: writer.ArcTo(MapPoint(arc.End, source.ViewBox, target, preserveAspect), MapSize(arc.Radius, source.ViewBox, target, preserveAspect), arc.RotationDegrees, arc.IsLargeArc, arc.SweepDirection == HavenSweepDirection.Clockwise ? SweepDirection.Clockwise : SweepDirection.CounterClockwise, true); break;
                }
            }
            writer.EndFigure(figure.Closed);
        }
        return geometry;
    }

    private static Point MapPoint(HavenPoint point, HavenRect? viewBox, HavenRect target, bool preserveAspect)
    {
        if (viewBox is not { Width: > 0, Height: > 0 } source) return new Point(point.X, point.Y);
        var scaleX = target.Width / source.Width;
        var scaleY = target.Height / source.Height;
        if (preserveAspect) scaleX = scaleY = Math.Min(scaleX, scaleY);
        var contentWidth = source.Width * scaleX;
        var contentHeight = source.Height * scaleY;
        return new Point(target.X + (target.Width - contentWidth) / 2d + (point.X - source.X) * scaleX, target.Y + (target.Height - contentHeight) / 2d + (point.Y - source.Y) * scaleY);
    }

    private static Size MapSize(HavenSize size, HavenRect? viewBox, HavenRect target, bool preserveAspect)
    {
        if (viewBox is not { Width: > 0, Height: > 0 } source) return new Size(size.Width, size.Height);
        var scaleX = target.Width / source.Width;
        var scaleY = target.Height / source.Height;
        if (preserveAspect) scaleX = scaleY = Math.Min(scaleX, scaleY);
        return new Size(size.Width * scaleX, size.Height * scaleY);
    }

    private IBrush Resolve(HavenBrush brush) => ResolveBrush(brush, this);
    private static IBrush ResolveBrush(HavenBrush brush, Control? scope = null) => brush switch
    {
        HavenTokenBrush token => HavenAvaloniaThemeResolver.Resolve(token.Token, scope),
        HavenSolidBrush solid => new SolidColorBrush(Color.FromArgb(solid.A, solid.R, solid.G, solid.B)),
        HavenLinearGradientBrush gradient => ResolveGradient(gradient),
        HavenContrastHoverBrush hover => ResolveContrastHover(hover.Background, scope),
        _ => throw new InvalidOperationException($"Unsupported 9to1 brush '{brush.GetType().Name}'.")
    };

    private static IBrush ResolveGradient(HavenLinearGradientBrush gradient)
    {
        var result = new LinearGradientBrush
        {
            EndPoint = gradient.Vertical ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative)
        };
        for (int i = 0; i < gradient.Stops.Count; i++)
        {
            var s = gradient.Stops[i];
            result.GradientStops.Add(new GradientStop(Color.FromArgb(s.A, s.R, s.G, s.B), i / (double)Math.Max(1, gradient.Stops.Count - 1)));
        }
        return result;
    }

    private static IBrush ResolveContrastHover(HavenBrush background, Control? scope)
    {
        var resolved = ResolveBrush(background, scope);
        var color = HavenAvaloniaThemeResolver.EffectColor(resolved, "9to1 button hover background");
        var luminance = (.2126d * color.R + .7152d * color.G + .0722d * color.B) / 255d;
        return luminance >= .5d ? Brushes.Black : Brushes.White;
    }

    private static Avalonia.Rect Rect(HavenRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
    private void UpdateSurfaceMetrics(double width, double height) => SurfaceMetrics = new(new HavenSize(Math.Max(0, width), Math.Max(0, height)), Math.Max(.01d, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d), Platform);
    private TextLayout ParagraphFrame(AvaloniaParagraphLayout paragraph)
    {
        if (!_paragraphFrames.TryGetValue(paragraph, out var shaped))
            _paragraphFrames.Add(paragraph, shaped = paragraph.Create());
        return shaped;
    }

    public static HavenParagraphLayout ShapeParagraph(IReadOnlyList<HavenParagraphRun> runs, double width,
        double lineSpacing = 1, HavenParagraphAlignment alignment = HavenParagraphAlignment.Left, bool wrap = true) =>
        new AvaloniaParagraphLayout(runs, width, lineSpacing, alignment, wrap);

    /// <summary>Freezes the same resolved faces and properties for measurement, queries and painting.</summary>
    private sealed class AvaloniaParagraphLayout : HavenParagraphLayout
    {
        private readonly HavenParagraphRun[] _runs;
        private readonly ValueSpan<TextRunProperties>[] _styles;
        private readonly GenericTextRunProperties _defaultStyle;
        private readonly double _width;
        private readonly double _lineHeight;
        private readonly TextAlignment _alignment;
        private readonly TextWrapping _wrapping;
        private readonly HavenParagraphLine[] _lines;
        private readonly HavenParagraphSegment[] _segments;
        public override string Text { get; }
        public override IReadOnlyList<HavenParagraphRun> Runs => Array.AsReadOnly(_runs);
        public override HavenSize Size { get; }
        public override IReadOnlyList<HavenParagraphLine> Lines => Array.AsReadOnly(_lines);
        public override IReadOnlyList<HavenParagraphSegment> Segments => Array.AsReadOnly(_segments);

        internal AvaloniaParagraphLayout(IReadOnlyList<HavenParagraphRun> runs, double width, double spacing,
            HavenParagraphAlignment alignment, bool wrap)
        {
            if (runs is null || runs.Count == 0 || !double.IsFinite(width) || width <= 0 ||
                !double.IsFinite(spacing) || spacing <= 0 || runs.Any(run => run is null || run.Text is null ||
                    string.IsNullOrWhiteSpace(run.FontFamily) || !double.IsFinite(run.FontSize) || run.FontSize <= 0))
                throw new ArgumentException("A finite styled paragraph is required.");
            _runs = runs.ToArray();
            Text = string.Concat(_runs.Select(run => run.Text));
            _width = width;
            _alignment = alignment switch
            {
                HavenParagraphAlignment.Center => TextAlignment.Center,
                HavenParagraphAlignment.Right => TextAlignment.Right,
                HavenParagraphAlignment.Justify => TextAlignment.Justify,
                _ => TextAlignment.Left
            };
            _wrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            var styles = new List<ValueSpan<TextRunProperties>>();
            GenericTextRunProperties? defaultStyle = null;
            var offset = 0;
            foreach (var run in _runs)
            {
                var decorations = new TextDecorationCollection();
                if (run.Underline) foreach (var decoration in TextDecorations.Underline) decorations.Add(decoration);
                if (run.StrikeThrough) foreach (var decoration in TextDecorations.Strikethrough) decorations.Add(decoration);
                var properties = new GenericTextRunProperties(
                    new Typeface(HavenDocumentFont.Resolve(run.FontFamily), run.Italic ? FontStyle.Italic : FontStyle.Normal,
                        Weight(run.FontWeight), FontStretch.Normal), run.FontSize,
                    textDecorations: decorations, foregroundBrush: ResolveBrush(run.Foreground),
                    backgroundBrush: run.Background is null ? null : ResolveBrush(run.Background), cultureInfo: CultureInfo.CurrentCulture);
                defaultStyle ??= properties;
                if (run.Text.Length != 0) styles.Add(new(offset, run.Text.Length, properties));
                offset += run.Text.Length;
            }
            _styles = styles.ToArray();
            _defaultStyle = defaultStyle!;
            // Authored spacing scales the actual shaped font heights, never estimated character sizes.
            using (var natural = Create(double.NaN))
                _lineHeight = natural.TextLines.Max(line => line.Height) * spacing;
            using var shaped = Create();
            Size = new(shaped.WidthIncludingTrailingWhitespace, shaped.Height);
            var lines = new List<HavenParagraphLine>();
            var segments = new List<HavenParagraphSegment>();
            var y = 0d;
            foreach (var line in shaped.TextLines)
            {
                lines.Add(new(line.FirstTextSourceIndex, line.Length, line.NewLineLength,
                    new HavenRect(line.Start, y, line.WidthIncludingTrailingWhitespace, line.Height), line.Baseline));
                var runStart = 0;
                for (var runIndex = 0; runIndex < _runs.Length; runIndex++)
                {
                    var start = Math.Max(runStart, line.FirstTextSourceIndex);
                    var end = Math.Min(runStart + _runs[runIndex].Text.Length,
                        line.FirstTextSourceIndex + line.Length - line.NewLineLength);
                    if (end > start)
                        foreach (var bounds in line.GetTextBounds(start, end - start))
                        {
                            // A bidi range may have several visual rectangles. Keep their actual source
                            // ranges separate so a fragment never paints the same shaped run twice.
                            var segmentStart = Math.Max(start, bounds.TextRunBounds.Min(run => run.TextSourceCharacterIndex));
                            var segmentEnd = Math.Min(end, bounds.TextRunBounds.Max(run => run.TextSourceCharacterIndex + run.Length));
                            if (segmentEnd > segmentStart)
                                segments.Add(new(segmentStart, segmentEnd - segmentStart, runIndex,
                                    new HavenRect(bounds.Rectangle.X, y, Math.Max(1, Math.Ceiling(bounds.Rectangle.Width)), line.Height)));
                        }
                    runStart += _runs[runIndex].Text.Length;
                }
                y += line.Height;
            }
            _lines = lines.ToArray();
            _segments = segments.ToArray();
        }

        internal TextLayout Create() => Create(_lineHeight);
        private TextLayout Create(double lineHeight) => new(Text, _defaultStyle.Typeface,
            _defaultStyle.FontRenderingEmSize, _defaultStyle.ForegroundBrush, textAlignment: _alignment,
            textWrapping: _wrapping, maxWidth: _width, maxHeight: double.PositiveInfinity,
            lineHeight: lineHeight, textStyleOverrides: _styles);

        public override HavenRect CaretRect(int offset)
        {
            using var shaped = Create();
            return CaretRect(shaped, offset);
        }
        internal HavenRect CaretRect(TextLayout shaped, int offset)
        {
            var rect = shaped.HitTestTextPosition(Math.Clamp(offset, 0, Text.Length));
            return new(rect.X, rect.Y, 1.5d, rect.Height > 0 ? rect.Height : shaped.Height);
        }
        public override IReadOnlyList<HavenRect> SelectionRects(int start, int length)
        {
            using var shaped = Create();
            return SelectionRects(shaped, start, length);
        }
        internal IReadOnlyList<HavenRect> SelectionRects(TextLayout shaped, int start, int length)
        {
            start = Math.Clamp(start, 0, Text.Length);
            length = Math.Clamp(length, 0, Text.Length - start);
            return shaped.HitTestTextRange(start, length).Select(rect => new HavenRect(rect.X, rect.Y, rect.Width, rect.Height)).ToArray();
        }
        public override int HitTest(HavenPoint point)
        {
            using var shaped = Create();
            var hit = shaped.HitTestPoint(new Point(point.X, point.Y)).CharacterHit;
            return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, Text.Length);
        }
        public override int LineIndex(int offset)
        {
            using var shaped = Create();
            return Math.Clamp(shaped.GetLineIndexFromCharacterIndex(Math.Clamp(offset, 0, Text.Length), false), 0, _lines.Length - 1);
        }
        public override int NavigateVertical(int offset, int lineDelta)
        {
            using var shaped = Create();
            var current = Math.Clamp(shaped.GetLineIndexFromCharacterIndex(Math.Clamp(offset, 0, Text.Length), false), 0, _lines.Length - 1);
            var target = Math.Clamp(current + lineDelta, 0, _lines.Length - 1);
            var caret = shaped.HitTestTextPosition(Math.Clamp(offset, 0, Text.Length));
            var hit = shaped.HitTestPoint(new Point(caret.X, _lines[target].Bounds.Y + _lines[target].Bounds.Height / 2)).CharacterHit;
            return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, Text.Length);
        }

        internal void Draw(TextLayout shaped, DrawingContext context, HavenPoint origin, int start, int length)
        {
            if (length <= 0) return;
            var end = Math.Min(Text.Length, start + length);
            var y = 0d;
            foreach (var line in shaped.TextLines)
            {
                if (line.Length == 0) { y += line.Height; continue; }
                var indices = line.GetTextBounds(line.FirstTextSourceIndex, line.Length)
                    .SelectMany(bounds => bounds.TextRunBounds).ToArray();
                var x = line.Start;
                foreach (var textRun in line.TextRuns)
                {
                    if (textRun is not DrawableTextRun drawable) continue;
                    if (indices.Any(bounds => ReferenceEquals(bounds.TextRun, textRun) &&
                        bounds.TextSourceCharacterIndex >= start && bounds.TextSourceCharacterIndex < end))
                        drawable.Draw(context, new Point(origin.X + x, origin.Y + y + line.Baseline - drawable.Baseline));
                    x += drawable.Size.Width;
                }
                y += line.Height;
            }
        }
    }

    private FormattedText CreateText(string text, HavenElement element, double maxWidth) =>
        CreateText(HavenTextLayout.FromElement(text, element, maxWidth), HavenAvaloniaThemeResolver.Resolve(element.GetValue(HavenProperties.Foreground), this));
    private FormattedText CreateText(HavenTextLayout layout, IBrush foreground)
    {
        var fontFamily = HavenUiFont.Resolve(layout.FontFamily, this, layout.UseInterfaceFont, layout.UseHeadingFont);
        return new FormattedText(layout.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(fontFamily, layout.Italic ? FontStyle.Italic : FontStyle.Normal, Weight(layout.FontWeight), FontStretch.Normal),
            layout.FontSize, foreground) { MaxTextWidth = Math.Max(1, layout.MaxWidth) };
    }
    // Avalonia and its font manager accept numeric weights, including the Atlas 550/750.
    // Preserve the authored value instead of rounding it to a different named face.
    private static FontWeight Weight(int weight) => (FontWeight)weight;
    private static HavenKey MapKey(Key key) => key switch { Key.Enter => HavenKey.Enter, Key.Space => HavenKey.Space, Key.Escape => HavenKey.Escape, Key.Tab => HavenKey.Tab, Key.Left => HavenKey.Left, Key.Right => HavenKey.Right, Key.Up => HavenKey.Up, Key.Down => HavenKey.Down, Key.Home => HavenKey.Home, Key.End => HavenKey.End, Key.Back => HavenKey.Backspace, Key.Delete => HavenKey.Delete, _ => HavenKey.Unknown };
    private void RefreshSubscriptions()
    {
        if (_root is null) { ClearSubscriptions(); return; }
        var current = _root.DescendantsAndSelf().ToHashSet();
        foreach (var removed in _subscriptions.Where(element => !current.Contains(element)).ToArray())
        {
            removed.Invalidated -= OnSceneInvalidated;
            _subscriptions.Remove(removed);
            if (removed is Input removedInput) _boundedMultilineInputs.Remove(removedInput);
        }
        foreach (var added in current.Where(element => !_subscriptions.Contains(element)))
        {
            added.Invalidated += OnSceneInvalidated;
            _subscriptions.Add(added);
            if (added is Input { UsesBoundedMultilineViewport: true } boundedInput) _boundedMultilineInputs.Add(boundedInput);
        }
    }

    private void ClearSubscriptions()
    {
        foreach (var element in _subscriptions) element.Invalidated -= OnSceneInvalidated;
        _subscriptions.Clear();
        _boundedMultilineInputs.Clear();
    }

    /// <summary>Project a synchronous change to several controls as one scene
    /// update. Child events and editor commands still run immediately. Reconcile
    /// the final tree once, even for nested updates or a partially applied edit.</summary>
    internal void UpdateScene(Action update)
    {
        ArgumentNullException.ThrowIfNull(update);
        Dispatcher.UIThread.VerifyAccess();
        _updateDepth++;
        try { update(); }
        finally
        {
            if (--_updateDepth == 0 && _pendingChanges != HavenInvalidationKinds.None)
            {
                var changes = _pendingChanges;
                _pendingChanges = HavenInvalidationKinds.None;
                ApplyInvalidation(_root, changes);
            }
        }
    }

    private void OnSceneInvalidated(object? sender, EventArgs e)
    {
        // The kinds must be read before any reconciliation work because nested
        // invalidations raised during that work overwrite the element's kinds.
        var element = sender as HavenElement;
        var kinds = element?.LastInvalidationKinds ?? HavenInvalidationKinds.All;
        if (element is Input input)
        {
            if (input.UsesBoundedMultilineViewport && _subscriptions.Contains(input))
                _boundedMultilineInputs.Add(input);
            else _boundedMultilineInputs.Remove(input);
        }
        if (_updateDepth > 0)
        {
            _pendingChanges |= kinds;
            InvalidateAutomationTree();
            return;
        }
        ApplyInvalidation(element, kinds);
    }

    private void ApplyInvalidation(HavenElement? element, HavenInvalidationKinds kinds)
    {
        if (_inRenderPass)
        {
            // Never invalidate Avalonia visuals synchronously inside Render().
            _deferredRenderInvalidations |= kinds;
            System.Diagnostics.Trace.TraceWarning(
                "[HavenSceneControl] Deferred invalidation ({0}) raised during render pass by '{1}'.",
                kinds, element?.Name ?? element?.GetType().Name ?? "unknown");
            ScheduleDeferredRenderFlush();
            return;
        }
        if (_processingMotion)
        {
            if ((kinds & HavenInvalidationKinds.Layout) != 0 || _animations.HasActiveAnimations) InvalidateMeasure();
            InvalidateScene();
            return;
        }
        if (_reconcilingScene)
        {
            // A control callback or motion capture raised another invalidation while the
            // scene tree was already being reconciled. Its handler may be rebuilding
            // children (for example Write rebuilds a pane from an Input change). Defer
            // the follow-up reconciliation until the current pass finishes instead of
            // re-entering the descendant walk over a mutating tree.
            _pendingReconcileKinds |= kinds;
            return;
        }
        _reconcilingScene = true;
        var passes = 0;
        _pendingReconcileKinds |= kinds;
        try
        {
            while (_pendingReconcileKinds != HavenInvalidationKinds.None)
            {
                var passKinds = _pendingReconcileKinds;
                _pendingReconcileKinds = HavenInvalidationKinds.None;
                ReconcileScene(passKinds);
                // Budget synchronous follow-up passes so a feedback loop between a
                // handler and reconciliation cannot stall the UI thread indefinitely.
                if (++passes >= MaxSynchronousReconcilePasses && _pendingReconcileKinds != HavenInvalidationKinds.None)
                {
                    ScheduleDeferredReconcile();
                    break;
                }
            }
        }
        finally
        {
            _reconcilingScene = false;
        }
    }

    private void ReconcileScene(HavenInvalidationKinds kinds)
    {
        // Invalidate the automation tree on ANY HUI change, including pure exposure mutations
        // such as visibility/IsIncluded (which classify as Layout|Paint, not Style/Structure/Motion).
        // The public cached GetChildren walk must recompose (NATIVE-006/007) so stale native peers
        // prune immediately; recompute is lazy and cheap so unconditional clearing is safe.
        InvalidateAutomationTree();
        var reconciliationKinds = HavenInvalidationKinds.Style | HavenInvalidationKinds.Structure | HavenInvalidationKinds.Motion;
        if (_root is not null && (kinds & reconciliationKinds) != 0)
        {
            if ((kinds & HavenInvalidationKinds.Style) != 0)
            {
                _resources.ApplyClasses(_root);
                DiagApplyClassesRuns++;
            }
            if ((kinds & HavenInvalidationKinds.Structure) != 0)
            {
                RefreshSubscriptions();
                DiagSubscriptionReconciles++;
                RefreshNativeControls();
                DiagNativeReconciles++;
            }
            if (!_processingMotion)
            {
                CaptureMotionState(_root, false);
                DiagMotionCaptures++;
            }
        }
        if ((kinds & HavenInvalidationKinds.Layout) != 0) InvalidateMeasure();
        InvalidateScene();
    }

    private void ScheduleDeferredReconcile()
    {
        if (_deferredReconcileQueued) return;
        _deferredReconcileQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _deferredReconcileQueued = false;
            if (_root is null || _reconcilingScene || _pendingReconcileKinds == HavenInvalidationKinds.None) return;
            var pending = _pendingReconcileKinds;
            _pendingReconcileKinds = HavenInvalidationKinds.None;
            ApplyInvalidation(_root, pending);
        }, DispatcherPriority.Background);
    }

    /// <summary>Read-only lookup of the real native control currently admitted/mounted for a Haven
    /// element (e.g. NativeHost → the shared composer). Used only by automation peers to compose the
    /// actual native subtree; never calls the resolver again or fabricates a control.</summary>
    internal bool TryGetNativeControl(HavenElement element, out Control? control) => _nativeControls.TryGetValue(element, out control);

    private void RefreshNativeControls()
    {
        var current = _root?.DescendantsAndSelf().Where(IsNativeElement).ToHashSet() ?? [];
        bool changed = false;
        foreach (var removed in _nativeControls.Keys.Where(element => !current.Contains(element)).ToArray())
        {
            Children.Remove(_nativeControls[removed]);
            _nativeControls.Remove(removed);
            changed = true;
        }
        foreach (var element in current.Where(element => !_nativeControls.ContainsKey(element)))
        {
            if (!_nativeControlResolver.TryCreate(element, out var control) || control is null) continue;
            control.IsVisible = false;
            _nativeControls.Add(element, control);
            Children.Add(control);
            changed = true;
        }
        // Native admission changed: the composed peer subtree must be refreshed so the public
        // cached GetChildren walk never exposes a stale native peer/parent.
        if (changed) InvalidateAutomationTree();
    }

    private static bool IsNativeHostEffectivelyVisible(HavenElement element)
    {
        for (HavenElement? node = element; node is not null; node = node.Parent)
        {
            if (!node.IsIncluded || node.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible)
                return false;
        }
        return element.Bounds.Width > 0 && element.Bounds.Height > 0;
    }

    private void ArrangeNativeControls()
    {
        var demandChanged = false;
        foreach (var (element, control) in _nativeControls)
        {
            var visible = IsNativeHostEffectivelyVisible(element);
            demandChanged |= control.IsVisible != visible;
            control.IsVisible = visible;
            if (visible) control.Arrange(Rect(element.Bounds));
        }
        // Native controls are initially hidden until the first genuine
        // arrangement. Their measured demand can change from zero even if
        // the retained scene still reports its imposed viewport size.
        if (demandChanged) NativeMeasureDemandInvalidated?.Invoke();
    }

    internal bool IsNativeControlSource(object? source)
    {
        if (source is not Visual visual) return false;
        return _nativeControls.Values.Any(control => ReferenceEquals(visual, control) || visual.GetVisualAncestors().Contains(control));
    }

    private static bool IsNativeElement(HavenElement element) => element is Video or Web or global::Haven.UI.Components.NativeHost;

    private void InvalidateScene()
    {
        DiagRenderInvalidations++;
        _drawingSurface.InvalidateVisual();
        InvalidateVisual();
    }

    private void CaptureMotionState(HavenElement root, bool initial)
    {
        var now = _timeProvider.GetUtcNow();
        _animations.MotionPolicy = new HavenMotionPolicy(_reduceMotion());
        // Snapshot the tree once. Starting or capturing a transition can raise element
        // invalidations whose subscribers rebuild panes synchronously; enumerating the
        // live child lists here threw "Collection was modified" and crashed Write.
        var elements = root.DescendantsAndSelf().ToArray();
        var currentElements = elements.ToHashSet();
        foreach (var removed in _motionTokens.Keys.Where(element => !currentElements.Contains(element)).ToArray())
        {
            ProcessMotion(() => _animations.Stop(removed));
            _motionTokens.Remove(removed);
            _motionSnapshots.Remove(removed);
        }

        foreach (var element in elements)
        {
            if (!ReferenceEquals(root, _root)) break;
            if (!ReferenceEquals(element, root) && element.Parent is null) continue;
            var next = (Transition: element.GetValue(HavenProperties.Transition), Animation: element.GetValue(HavenProperties.Animation));
            var known = _motionTokens.TryGetValue(element, out var previous);
            _motionTokens[element] = next;
            var startedKeyframes = false;

            if (!string.IsNullOrWhiteSpace(next.Animation) && (!known || !string.Equals(next.Animation, previous.Animation, StringComparison.Ordinal)))
            {
                if (!_resources.TryResolveAnimation(next.Animation, out var animation) || animation is null)
                    throw new KeyNotFoundException($"Animation '{next.Animation}' was not found in UserAnimations.hui or SystemAnimations.hui.");
                ProcessMotion(() => _animations.Start(element, animation, now));
                startedKeyframes = true;
            }

            if (string.IsNullOrWhiteSpace(next.Transition))
            {
                _motionSnapshots.Remove(element);
                continue;
            }
            if (!_resources.TryResolveTransition(next.Transition, out var transition) || transition is null)
                throw new KeyNotFoundException($"Transition '{next.Transition}' was not found in UserAnimations.hui or SystemAnimations.hui.");

            var target = _animations.Capture(element, transition.Properties, includeAnimationValues: false);
            if (!initial && !startedKeyframes && _motionSnapshots.TryGetValue(element, out var previousTarget))
            {
                var fromValues = new Dictionary<HavenProperty, object?>();
                foreach (var property in target.Values.Keys)
                {
                    fromValues[property] = _animations.HasActiveAnimation(element)
                        ? element.GetValue(property)
                        : previousTarget.Values.GetValueOrDefault(property, element.GetValue(property));
                }
                ProcessMotion(() => _animations.StartTransition(element, transition, new HavenAnimationSnapshot(fromValues), target, now));
            }
            _motionSnapshots[element] = target;
        }

        if (_animations.HasActiveAnimations && !_animationTimer.IsEnabled) _animationTimer.Start();
    }

    public bool AdvanceAnimationFrame()
    {
        _animations.MotionPolicy = new HavenMotionPolicy(_reduceMotion());
        var active = false;
        ProcessMotion(() => active = _animations.Tick(_timeProvider.GetUtcNow()));
        InvalidateScene();
        if (!active) _animationTimer.Stop();
        return active;
    }

    private void ProcessMotion(Action action)
    {
        _processingMotion = true;
        try { action(); }
        finally { _processingMotion = false; }
    }

    private sealed class HavenDrawingSurface(HavenSceneControl owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            owner.RenderScene(context);
        }
    }
}
