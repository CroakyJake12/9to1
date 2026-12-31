using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private const int MaximumPreviewScenes = 128;
    private sealed record CanvasDragVisual(Control Item, CuiRelativeCanvasPanel Panel, Point Anchor,
        Rect PanelFrame, Rect ItemFrame, Size OverlaySize);
    private sealed record CanvasPress(IPointer Pointer, Point Position, Guid TabId, long Revision, Control Scene,
        CanvasGestureOverlay Overlay, TopLevel? KeyRoot, CanvasDragVisual? DragVisual, CanvasResizeFrame? Resize,
        CanvasStackFrame? Stack);

    // The guide has no layout footprint, never receives input and cannot change the authored tree.
    private sealed class CanvasGestureOverlay : CuiMaterialBorder
    {
        private readonly CanvasDragGuide _guide = new() { IsHitTestVisible = false, Focusable = false };
        public CanvasGestureOverlay() => Child = _guide;
        public void ShowGuide(Rect? bounds) => _guide.ShowGuide(bounds);
        public void ShowSelection(Rect? bounds) => _guide.ShowSelection(bounds);
        public void ShowStackGuide(Rect? bounds) => _guide.ShowStackGuide(bounds);
        public Rect? ResizeHandle => _guide.ResizeHandle;
        public void ShowResizeHandle(Rect? bounds) => _guide.ShowResizeHandle(bounds);
    }

    private sealed class CanvasDragGuide : Control
    {
        private Rect? _guide;
        private Rect? _selection;
        private Rect? _stackGuide;
        public void ShowStackGuide(Rect? guide)
        {
            if (_stackGuide == guide) return;
            _stackGuide = guide;
            InvalidateVisual();
        }
        public void ShowSelection(Rect? selection)
        {
            if (_selection == selection) return;
            _selection = selection;
            InvalidateVisual();
        }

        public Rect? ResizeHandle { get; private set; }
        public void ShowResizeHandle(Rect? bounds)
        {
            if (ResizeHandle == bounds) return;
            ResizeHandle = bounds;
            InvalidateVisual();
        }

        public void ShowGuide(Rect? guide)
        {
            if (_guide == guide) return;
            _guide = guide;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_selection is null && _guide is null && _stackGuide is null && ResizeHandle is null) return;
            var contrast = this.TryFindResource("CuiTextBrush", out var text) && text is IBrush textBrush ? textBrush : Brushes.White;
            var accent = this.TryFindResource("CuiAccentBrush", out var paint) && paint is IBrush accentBrush ? accentBrush : Brushes.DodgerBlue;
            if (_selection is { } selection)
            {
                // Keep the authoring emphasis above the real scene and inside its
                // clip. This does not set the preview control's runtime Selected state.
                context.DrawRectangle(null, new Pen(contrast, 3), selection);
                context.DrawRectangle(null, new Pen(accent, 1.5), selection);
            }
            if (_guide is { } guide)
            {
                context.DrawRectangle(null, new Pen(contrast, 3), guide);
                context.DrawRectangle(null, new Pen(accent, 1), guide);
            }
            if (_stackGuide is { } stackGuide)
            {
                context.DrawLine(new Pen(contrast, 4), stackGuide.TopLeft, stackGuide.TopRight);
                context.DrawLine(new Pen(accent, 2), stackGuide.TopLeft, stackGuide.TopRight);
            }
            if (ResizeHandle is { } handle)
                context.DrawRectangle(accent, new Pen(contrast, 1.5), handle);
        }
    }
    private CanvasPress? _canvasPress;
    private CuiMaterialBorder? _cuiPreviewSlot;
    private CuiSceneHost? _cuiPreviewHost;
    private readonly List<CuiSceneHost> _cuiPreviewScenes = [];
    private DeveloperCuiDraftPreview? _cuiPreviewLastValid;
    private DeveloperCuiDraftPreview? _cuiPreviewAttempt;
    private Guid _cuiPreviewAttemptTab;
    private long _cuiPreviewAttemptRevision;
    private string? _cuiPreviewAttemptText;
    private Guid _cuiPreviewTab;
    private long _cuiPreviewDraftRevision;
    private string? _cuiPreviewText;
    private string _cuiPreviewRuntimeStatus = "Preview this draft to see it here.";

    // A trusted native boundary, registered only by this workbench. The authored draft
    // can never request Object renderers; only the compiled workbench owns this slot.
    private Control CreateCuiPreviewSlot()
    {
        lock (_gate)
        {
            var slot = new CuiMaterialBorder { IsHitTestVisible = false, Focusable = false };
            _cuiPreviewSlot = slot;
            // Keep the admitted draft scene inert. Only our overlay receives pointer
            // input and can select or reorder supported authored components, never invoke actions.
            var overlay = new CanvasGestureOverlay { Background = Brushes.Transparent, Focusable = false };
            _cuiGestureOverlay = overlay;
            ToolTip.SetTip(overlay, "Click to select. Drag a Canvas item to move it. Drag the resize handle when shown.");
            overlay.LayoutUpdated += (_, _) => { if (ReferenceEquals(_cuiGestureOverlay, overlay)) RefreshCuiResizeHandle(); };
            overlay.AttachedToVisualTree += (_, _) => { _cuiGestureOverlay = overlay; RefreshCuiResizeHandle(); };
            overlay.PointerPressed += BeginCuiCanvasGesture;
            overlay.PointerMoved += UpdateCuiCanvasGesture;
            overlay.PointerReleased += CompleteCuiCanvasGesture;
            overlay.PointerCaptureLost += (_, args) =>
            {
                if (_canvasPress is { } press && ReferenceEquals(press.Overlay, overlay) && ReferenceEquals(press.Pointer, args.Pointer))
                    EndCuiCanvasGesture(press, releaseCapture: false);
            };
            overlay.DetachedFromVisualTree += (_, _) =>
            {
                if (_canvasPress is { } press && ReferenceEquals(press.Overlay, overlay))
                    EndCuiCanvasGesture(press);
                overlay.ShowResizeHandle(null);
                overlay.ShowSelection(null);
                if (ReferenceEquals(_cuiGestureOverlay, overlay)) _cuiGestureOverlay = null;
            };
            var canvas = new CuiContainerControl("Overlay") { ClipToBounds = true };
            canvas.AddChild(slot);
            canvas.AddChild(overlay);
            return canvas;
        }
    }

    private void BeginCuiCanvasGesture(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not CanvasGestureOverlay overlay || _canvasPress is not null ||
            !args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed ||
            !ShowsCuiVisualEditor || _pending || !IsCurrentCuiPreviewMounted() ||
            _cuiPreviewHost is not { Content: Control scene } || CurrentSourceTab() is not { } tab)
            return;
        var origin = args.GetPosition(overlay);
        CanvasDragVisual? visual = null;
        CanvasStackFrame? stack = null;
        var cornerHit = args.Pointer.Type == PointerType.Mouse && overlay.ResizeHandle is { } lastHandle && lastHandle.Contains(origin);
        var resize = cornerHit && GetCanvasResizeFrame(scene, overlay) is { } frame && overlay.ResizeHandle == frame.Handle ? frame : null;
        if (cornerHit && resize is null)
        {
            // A stale painted corner may lose eligibility between layout and press.
            // Refuse that press instead of unexpectedly dragging the underlying item.
            overlay.ShowResizeHandle(null);
            args.Handled = true;
            return;
        }
        if (resize is null && args.Pointer.Type == PointerType.Mouse && _cuiPreviewLastValid?.Document is { } document)
        {
            // The mounted preview is already pinned to these exact source bytes and
            // admits literal static components only. The final edit still revalidates source.
            var named = document.Components.SelectMany(node => node.DescendantsAndSelf())
                .Where(node => !string.IsNullOrEmpty(node.AuthoredId))
                .GroupBy(node => node.AuthoredId!, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            var hit = PickCuiPreviewComponent(scene, overlay, origin, named.ContainsKey);
            stack = CaptureCanvasStackFrame(hit, overlay, named);
            if (stack is null && FindCuiCanvasItem(hit) is { } direct &&
                direct.Item.Name is { } id && named.TryGetValue(id, out var node) &&
                PreviewFrame(direct.Panel, overlay) is { } panelFrame && PreviewFrame(direct.Item, overlay) is { } itemFrame)
            {
                var anchor = CuiCanvasCoordinates.DefaultAnchor;
                var positions = node.Properties.Where(pair => pair.Key.Equals("Position", StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Value).Take(2).ToArray();
                if (positions.Length == 0 || positions is [CuiLiteralValue literal] && CuiCanvasCoordinates.TryParse(literal.Value, out anchor))
                    visual = new(direct.Item, direct.Panel, anchor, panelFrame, itemFrame, overlay.Bounds.Size);
            }
        }
        var root = TopLevel.GetTopLevel(overlay);
        var press = new CanvasPress(args.Pointer, origin, tab.Id, CurrentDraftRevision(), scene, overlay, root, visual, resize, stack);
        _canvasPress = press;
        overlay.ShowResizeHandle(null);
        if (root is not null) root.AddHandler(KeyDownEvent, CancelCuiCanvasGestureOnEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (visual is not null || stack is not null) overlay.LayoutUpdated += CancelStaleCuiCanvasGestureOnLayout;
        args.Pointer.Capture(overlay);
        if (!ReferenceEquals(args.Pointer.Captured, overlay)) EndCuiCanvasGesture(press, releaseCapture: false);
        args.Handled = true;
    }

    private void UpdateCuiCanvasGesture(object? sender, PointerEventArgs args)
    {
        if (_canvasPress is not { } press || !ReferenceEquals(sender, press.Overlay) ||
            !ReferenceEquals(args.Pointer, press.Pointer)) return;
        if (!IsCurrentCuiCanvasGesture(press) || !HasOriginalCuiCanvasGeometry(press)) { EndCuiCanvasGesture(press); return; }
        var overlay = press.Overlay;
        var end = args.GetPosition(overlay);
        if (press.Resize is not null)
        {
            if (!IsOriginalCanvasResizeFrame(press)) { EndCuiCanvasGesture(press); return; }
            overlay.ShowGuide(IsCuiCanvasDrag(press, end) ? ProposedCanvasGestureSize(press, end)?.Region : null);
            args.Handled = true;
            return;
        }
        if (press.Stack is not null)
        {
            overlay.ShowStackGuide(ProposedCanvasStackDrop(press, end)?.Line);
            args.Handled = true;
            return;
        }
        if (press.DragVisual is not { } visual || !IsCuiCanvasDrag(press, end) ||
            GetCuiCanvasDelta(overlay, visual.Panel, press.Position, end) is not { } delta)
        {
            overlay.ShowGuide(null);
            return;
        }

        var anchor = visual.Anchor;
        var nextX = Math.Clamp(anchor.X + delta.X, 0, 100);
        var nextY = Math.Clamp(anchor.Y + delta.Y, 0, 100);
        var size = visual.Panel.Bounds.Size;
        var position = new Point(nextX * size.Width / 100, nextY * size.Height / 100);
        var origin = new Point(anchor.X * size.Width / 100, anchor.Y * size.Height / 100);
        if (visual.Panel.TranslatePoint(position, overlay) is { } moved && visual.Panel.TranslatePoint(origin, overlay) is { } start)
            overlay.ShowGuide(new Rect(visual.ItemFrame.Position + (moved - start), visual.ItemFrame.Size));
        else overlay.ShowGuide(null);
        args.Handled = true;
    }

    private void CancelCuiCanvasGestureOnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key != Avalonia.Input.Key.Escape || _canvasPress is not { } press || !ReferenceEquals(sender, press.KeyRoot)) return;
        EndCuiCanvasGesture(press);
        args.Handled = true;
    }

    private void CancelStaleCuiCanvasGestureOnLayout(object? sender, EventArgs args)
    {
        if (_canvasPress is { } press && (!IsCurrentCuiCanvasGesture(press) || !HasOriginalCuiCanvasGeometry(press)))
            EndCuiCanvasGesture(press);
    }

    private void CancelPendingCuiCanvasGesture()
    {
        if (_canvasPress is { } press) EndCuiCanvasGesture(press);
    }

    private static Rect? PreviewFrame(Control control, Control overlay)
    {
        var size = control.Bounds.Size;
        return control.TranslatePoint(default, overlay) is { } start &&
            control.TranslatePoint(new Point(size.Width, size.Height), overlay) is { } end
            ? new Rect(start, end) : null;
    }

    private static bool HasOriginalCuiCanvasGeometry(CanvasPress press) => HasOriginalCanvasStackFrame(press) &&
        (press.DragVisual is not { } visual || press.Overlay.Bounds.Size == visual.OverlaySize &&
            PreviewFrame(visual.Panel, press.Overlay) == visual.PanelFrame &&
            PreviewFrame(visual.Item, press.Overlay) == visual.ItemFrame);

    private void EndCuiCanvasGesture(CanvasPress press, bool releaseCapture = true)
    {
        if (!ReferenceEquals(_canvasPress, press)) return;
        _canvasPress = null;
        press.KeyRoot?.RemoveHandler(KeyDownEvent, CancelCuiCanvasGestureOnEscape);
        press.Overlay.LayoutUpdated -= CancelStaleCuiCanvasGestureOnLayout;
        press.Overlay.ShowGuide(null);
        press.Overlay.ShowStackGuide(null);
        if (releaseCapture && ReferenceEquals(press.Pointer.Captured, press.Overlay)) press.Pointer.Capture(null);
        RefreshCuiResizeHandle();
    }

    private async void CompleteCuiCanvasGesture(object? sender, PointerReleasedEventArgs args)
    {
        if (sender is not CanvasGestureOverlay overlay || args.InitialPressMouseButton != MouseButton.Left ||
            _canvasPress is not { } press || !ReferenceEquals(press.Overlay, overlay) || !ReferenceEquals(press.Pointer, args.Pointer))
            return;
        var geometryCurrent = HasOriginalCuiCanvasGeometry(press);
        var end = args.GetPosition(overlay);
        var resize = press.Resize is not null && IsCuiCanvasDrag(press, end) && IsOriginalCanvasResizeFrame(press)
            ? ProposedCanvasGestureSize(press, end) : null;
        var stackDrop = geometryCurrent ? ProposedCanvasStackDrop(press, end) : null;
        EndCuiCanvasGesture(press);
        args.Handled = true;
        if (!geometryCurrent || !IsCurrentCuiCanvasGesture(press)) return;
        var drag = IsCuiCanvasDrag(press, end);
        var token = _businessToken;
        try
        {
            if (press.Resize is { } frame)
            {
                if (resize is { } proposed && proposed.Size != frame.AuthoredSize && IsOriginalCanvasResizeFrame(press))
                    await DispatchVisualDraftMutationAsync("dev.resize-cui-canvas-child", token, canvasGestureSize: proposed.Size);
                return; // A corner press is never reinterpreted as a move or selection.
            }
            await PopulateVisibleCuiOutlineAsync(token);
            if (!IsCurrentCuiCanvasGesture(press) || !HasOriginalCuiCanvasGeometry(press) || CurrentCuiAnalysis() is not { } outline) return;
            var ids = outline.Outline.Select((item, index) => (item.AuthoredId, Index: index))
                .Where(item => !string.IsNullOrEmpty(item.AuthoredId))
                .GroupBy(item => item.AuthoredId!, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.Ordinal);
            if (press.Stack is { } stack && drag)
            {
                // Once a vertical gesture owns the press, an invalid drop must not
                // fall through to Canvas movement or legacy adjacent Text actions.
                if (stackDrop is null || !ids.TryGetValue(stack.ChildId, out var index) ||
                    IsActionAvailable("dev.go-to-cui-element") != true) return;
                await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", Key(outline, "e", index), token);
                await ApplyCanvasStackDropAsync(press, stackDrop, token);
                return;
            }
            // Resolve both points before revealing the rail, which can reflow the canvas.
            var picked = PickCuiPreviewComponent(press.Scene, overlay, press.Position, ids.ContainsKey);
            var direct = drag ? FindCuiCanvasItem(picked) : null;
            var id = (direct?.Item ?? picked)?.Name;
            var onto = drag && direct is null ? PickCuiPreviewComponent(press.Scene, overlay, end, ids.ContainsKey)?.Name : null;
            if (id is null || !ids.ContainsKey(id) || (drag && direct is null && (onto is null || onto == id))) return;
            var positionDelta = direct is { } canvas
                ? GetCuiCanvasDelta(overlay, canvas.Panel, press.Position, end) : null;
            if (direct is not null && positionDelta is null) return;
            // Selection and move remain real in compact split. Only the explicitly
            // labelled Components action may change the user's editor layout.
            if (!_workspaceActive && !ShowsCuiComponentsRail && !NeedsFullVisualForComponents)
                await DispatchWorkbenchLayout("dev.preview.components", token);
            if (CurrentSourceTab()?.Id != press.TabId || CurrentDraftRevision() != press.Revision ||
                !ReferenceEquals(CurrentCuiAnalysis(), outline) || IsActionAvailable("dev.go-to-cui-element") != true)
                return;
            await DispatchCuiSourceNavigationAsync("dev.go-to-cui-element", Key(outline, "e", ids[id]), token);
            if (!drag || CurrentSourceTab()?.Id != press.TabId || CurrentDraftRevision() != press.Revision ||
                CurrentCuiPropertyInspection() is not { } selected || selected.AuthoredId != id) return;
            if (positionDelta is { } delta)
            {
                if (selected.CanDragCanvasChild)
                    await DispatchVisualDraftMutationAsync("dev.change-cui-property", token, delta);
                return;
            }
            // Only a drop on the exact adjacent movable Text qualifies. The existing
            // move command still validates the entire draft and keeps undo/source sync.
            var move = onto == selected.PreviousMovableTextId ? "dev.move-cui-text-up" :
                onto == selected.NextMovableTextId ? "dev.move-cui-text-down" : null;
            if (move is not null && IsActionAvailable(move) == true)
                await DispatchAsync(move, null, token);

        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("CUI canvas gesture failed: {0}", error); }
    }

    private bool IsCurrentCuiCanvasGesture(CanvasPress press) => _active && !_work.IsRetiring && ShowsCuiVisualEditor && !_pending &&
        CurrentSourceTab()?.Id == press.TabId && CurrentDraftRevision() == press.Revision &&
        IsCurrentCuiPreviewMounted() && ReferenceEquals(_cuiPreviewHost?.Content, press.Scene);

    private static bool IsCuiCanvasDrag(CanvasPress press, Point end) => press.Pointer.Type == PointerType.Mouse &&
        (Math.Abs(end.X - press.Position.X) >= 6 || Math.Abs(end.Y - press.Position.Y) >= 6);

    private static Point? GetCuiCanvasDelta(Control overlay, CuiRelativeCanvasPanel panel, Point origin, Point end)
    {
        var size = panel.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0 || overlay.TranslatePoint(origin, panel) is not { } start ||
            overlay.TranslatePoint(end, panel) is not { } stop || !new Rect(size).Contains(stop)) return null;
        return new Point((stop.X - start.X) * 100 / size.Width, (stop.Y - start.Y) * 100 / size.Height);
    }

    private static (Control Item, CuiRelativeCanvasPanel Panel)? FindCuiCanvasItem(Control? hit)
    {
        for (var item = hit; item is not null; item = item.GetVisualAncestors().OfType<Control>().FirstOrDefault())
            if (item.GetVisualParent() is Border cell && cell.GetVisualParent() is CuiRelativeCanvasPanel panel)
                return (item, panel);
        return null;
    }

    private string? CurrentCuiAuthoringSelectionId()
    {
        if (CurrentCuiAnalysis() is not { } outline || _cuiSelectedOutlineKey is not { } key) return null;
        var colon = key.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(key.AsSpan(colon + 1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= outline.Outline.Count || key != Key(outline, "e", index) ||
            outline.Outline[index].AuthoredId is not { Length: > 0 } id)
            return null;
        return outline.Outline.Where(element => StringComparer.Ordinal.Equals(element.AuthoredId, id)).Take(2).Count() == 1
            ? id : null;
    }

    private void RefreshCuiStaticSelectionAdornment()
    {
        if (_cuiGestureOverlay is not { } overlay) return;
        var frame = _active && !_work.IsRetiring && ShowsCuiVisualEditor && overlay.IsEffectivelyVisible &&
            !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted() &&
            _cuiPreviewHost?.Content is Control scene && CurrentCuiAuthoringSelectionId() is { } id
            ? FindCuiAuthoringSelectionFrame(scene, overlay, id) : null;
        overlay.ShowSelection(frame);
    }

    private static Rect? FindCuiAuthoringSelectionFrame(Control scene, CanvasGestureOverlay overlay, string authoredId)
    {
        // A coincident generated or duplicated control must not impersonate one
        // exact authored element. Follow the real mounted native bounds, not text rows.
        var candidates = scene.GetVisualDescendants().OfType<Control>().Prepend(scene)
            .Where(candidate => candidate.IsEffectivelyVisible && StringComparer.Ordinal.Equals(candidate.Name, authoredId))
            .Take(2).ToArray();
        if (candidates is not [var selected] || VisualBoundsInOverlay(selected) is not { } bounds) return null;
        bounds = bounds.Intersect(new Rect(overlay.Bounds.Size));
        foreach (var ancestor in selected.GetVisualAncestors().TakeWhile(ancestor => ancestor != overlay.GetVisualParent()))
        {
            if (!ancestor.ClipToBounds) continue;
            if (VisualBoundsInOverlay(ancestor) is not { } clip) return null;
            bounds = bounds.Intersect(clip);
        }
        return bounds.Width > 3 && bounds.Height > 3 ? bounds.Deflate(1.5) : null;

        Rect? VisualBoundsInOverlay(Visual visual) => visual.TransformToVisual(overlay) is { } transform &&
            visual.Bounds.Width > 0 && visual.Bounds.Height > 0
            ? new Rect(visual.Bounds.Size).TransformToAABB(transform) : null;
    }

    private static Control? PickCuiPreviewComponent(Control scene, Control overlay, Point point, Func<string, bool> containsId) =>
        scene.GetVisualDescendants().OfType<Control>().Prepend(scene).Reverse()
            .FirstOrDefault(candidate => candidate.IsEffectivelyVisible && candidate.Name is { } name && containsId(name) &&
                ContainsCanvasPoint(overlay, candidate, point) &&
                candidate.GetVisualAncestors().TakeWhile(ancestor => ancestor != overlay.GetVisualParent())
                    .Where(ancestor => ancestor.ClipToBounds).All(ancestor => ContainsCanvasPoint(overlay, ancestor, point)));

    private static bool ContainsCanvasPoint(Visual from, Visual target, Point point) =>
        from.TranslatePoint(point, target) is { } local && new Rect(target.Bounds.Size).Contains(local);

    private bool TryGetCuiPreviewValue(string path, out object? value)
    {
        var hasSource = HasCuiDesignerSource();
        var designerWidth = CuiDesignerViewportWidth;
        var wide = designerWidth >= CuiDesignerWideWidth;
        var showRail = !_workspaceActive && hasSource && ShowsCuiComponentsRail;
        var retainedForSource = HasMountedCuiPreviewForCurrentSource();
        var attemptForSource = HasCuiPreviewAttemptForCurrentSource();
        var showAdd = ShowsCuiChildForm;
        var hasInspection = CurrentCuiPropertyInspection() is not null;
        var compactProperties = !wide && hasInspection && _draftPreviewInspectorProperties;
        var railWidth = Math.Clamp(designerWidth * .30, 320, 480);
        value = path switch
        {
            "CuiDraftPreviewHasSource" => hasSource,
            "CuiDraftPreviewShowInlineComponents" => hasSource && !NeedsFullVisualForComponents,
            "CuiDraftPreviewShowFullComponents" => hasSource && NeedsFullVisualForComponents,
            "CuiDraftPreviewPickHint" => NeedsFullVisualForComponents
                ? "Select on the canvas. Open components in Visual to inspect and add."
                : "Select on the canvas or in Components.",
            "CuiDraftPreviewNeedsOutline" => hasSource && CurrentCuiAnalysis() is null,
            "CuiDraftPreviewHasDiagnostics" => attemptForSource && _cuiPreviewAttempt is { Diagnostics.Count: > 0 },
            "CuiDraftPreviewShowScene" => !ShowsSavedLandingInVisual() && retainedForSource,
            "CuiDraftPreviewShowHint" => !IsCurrentCuiPreviewMounted(),
            "CuiDraftPreviewShowReorderHint" => CurrentCuiPreviewReorderHint().Length != 0,
            "CuiDraftPreviewReorderHint" => CurrentCuiPreviewReorderHint(),
            "CuiDraftPreviewCanDragCanvasItem" => !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted() &&
                CurrentCuiPropertyInspection()?.CanDragCanvasChild == true,
            "CuiDraftPreviewCanPick" => !ShowsSavedLandingInVisual() && IsCurrentCuiPreviewMounted(),
            "CuiDraftPreviewHint" => !hasSource ? "Open a supported 9UI file from Code."
                : _cuiLiveReloadMode == DeveloperLiveReloadMode.Paused ? "Preview refresh is paused. Change the mode under Details."
                : retainedForSource ? "Showing the last valid preview. Refresh to show the current draft."
                : attemptForSource && _cuiPreviewAttempt is { Diagnostics.Count: > 0 } ? "This draft could not be rendered. See Problems."
                : "Refresh preview to render the current draft.",
            "CuiDraftPreviewColumns" => wide && showRail ? $"1fr {railWidth:0}" : "1fr",
            "CuiDraftPreviewRows" => wide || !showRail ? "1fr" : GivesSplitPropertiesMoreRoom ? "1fr 1fr" : "3fr 2fr",
            "CuiDraftPreviewRailColumn" => wide && showRail ? 1 : 0,
            "CuiDraftPreviewRailRow" => wide || !showRail ? 0 : 1,
            // P0 (owner 12:27 inspector): at laptop/narrow widths the tree and the
            // properties of the selection must both be visible without hunting for
            // the toggle. They stack in equal scrollable halves; the toggle only
            // expands Properties to the full row. Wide keeps the 4fr/5fr split.
            "CuiDraftPreviewInspectorRows" => showAdd || !hasInspection || compactProperties ? "Auto 1fr Auto" : wide ? "Auto 4fr 5fr" : "Auto 1fr 1fr",
            "CuiDraftPreviewInspectorPropertiesRow" => compactProperties ? 1 : 2,
            "CuiDraftPreviewShowAdd" => showAdd,
            "CuiDraftPreviewShowOutline" => !showAdd && !compactProperties,
            "CuiDraftPreviewShowProperties" => !showAdd && hasInspection,
            "CuiDraftPreviewShowInspectorSwitch" => !wide && hasInspection && !showAdd,
            "CuiDraftPreviewInspectorSwitchLabel" => compactProperties ? "Tree" : "Properties",
            "CuiDraftPreviewInspectorHeading" => compactProperties && !showAdd ? "Properties" : "Component tree",
            "CuiDraftPreviewAddLabel" => showAdd && AddingText ? "Cancel" : "+ Add Text",
            "CanPreviewCuiDraft" => IsActionAvailable("dev.preview-cui-draft"),
            "CuiDraftPreviewSubset" => DeveloperCuiDraftPreviewCompiler.SupportedSubset,
            "CuiDraftPreviewStatus" => CuiPreviewStatus(),
            "CuiDraftPreviewBadge" => !retainedForSource ? "Not previewed" : IsCurrentCuiPreviewMounted() ? "Current" : "Last valid",
            "CuiDraftPreviewDiagnostics" => CuiPreviewDiagnostics(),
            _ => null
        };
        return value is not null;
    }

    private string CurrentCuiPreviewReorderHint()
    {
        if (ShowsSavedLandingInVisual() || !IsCurrentCuiPreviewMounted() || CurrentCuiPropertyInspection() is not { } selection)
            return "";
        if (CanShowExactStackDragHint(selection))
            return "Drag this item up or down within its Vertical Stack. The line shows where it will go.";
        return selection.PreviousMovableTextId is not null || selection.NextMovableTextId is not null
            ? "Drag this Text onto its neighbour to swap their order." : "";
    }

    // Last-valid rendering belongs to the source document that produced it. Keep
    // the one retained host for settlement/reuse, but never show another tab its scene.
    private bool HasMountedCuiPreviewForCurrentSource() => _cuiPreviewLastValid is { } valid &&
        CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewTab && StringComparer.Ordinal.Equals(tab.Path, valid.RelativePath) &&
        _cuiPreviewSlot is { } slot && ReferenceEquals(slot.Child, _cuiPreviewHost);

    private bool HasCuiPreviewAttemptForCurrentSource() => _cuiPreviewAttempt is { } attempt &&
        CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab && StringComparer.Ordinal.Equals(tab.Path, attempt.RelativePath);

    private bool IsCurrentCuiPreviewMounted() => HasMountedCuiPreviewForCurrentSource() &&
        ReferenceEquals(_cuiPreviewLastValid, _cuiPreviewAttempt) && CurrentDraftRevision() == _cuiPreviewDraftRevision &&
        StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewText);

    private string CuiPreviewDiagnostics()
    {
        if (!HasCuiPreviewAttemptForCurrentSource() || _cuiPreviewAttempt is not { Diagnostics.Count: > 0 } attempt) return "";
        var current = CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab && tab.Path == attempt.RelativePath &&
            CurrentDraftRevision() == _cuiPreviewAttemptRevision && StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewAttemptText);
        return (current ? "Current draft" : "Earlier preview attempt") + $" · {attempt.RelativePath} · draft revision {_cuiPreviewAttemptRevision}" +
            Environment.NewLine + string.Join(Environment.NewLine, attempt.Diagnostics.Take(100));
    }

    private void RevealCuiPreviewProblems()
    {
        _workbenchOutputVisible = true;
        _workbenchOutput = "problems";
    }

    private string CuiPreviewStatus()
    {
        var mounted = HasMountedCuiPreviewForCurrentSource();
        var attemptForSource = HasCuiPreviewAttemptForCurrentSource();
        return DeveloperPreviewEvidence.Describe(
            attemptForSource ? _cuiPreviewRuntimeStatus : "Preview this draft to see it here.",
            mounted ? _cuiPreviewLastValid?.RelativePath : null,
            mounted ? _cuiPreviewDraftRevision : 0, mounted, IsCurrentCuiPreviewMounted());
    }

    private bool IsCuiPreviewCaptureCurrent(Guid tab, long revision, string path, string text, CuiMaterialBorder slot) =>
        CurrentSourceTab() is { } current && current.Id == tab && CurrentDraftRevision() == revision &&
        _cuiLiveReloadMode != DeveloperLiveReloadMode.Paused && StringComparer.Ordinal.Equals(current.Path, path) && StringComparer.Ordinal.Equals(CurrentEditorText(), text) &&
        ReferenceEquals(_cuiPreviewSlot, slot);

    private ValueTask DispatchCuiPreviewAsync(CancellationToken token)
    {
        long generation, revision; Guid tabId; string path, text; CuiMaterialBorder slot;
        DeveloperLiveReloadIntent intent;
        lock (_gate)
        {
            if (IsActionAvailable("dev.preview-cui-draft") != true || CurrentSourceTab() is not { } tab || _cuiPreviewSlot is null)
                throw new InvalidOperationException("Open a 9UI file before previewing it.");
            CaptureCuiLiveReloadDraftLocked();
            intent = _cuiLiveReload!.BuildNow();
            if (intent.Decision != DeveloperLiveReloadDecision.BuildNow) return ValueTask.CompletedTask;
            CancelPendingCuiCanvasGesture();
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; path = tab.Path; text = CurrentEditorText();
            slot = _cuiPreviewSlot; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                CuiSceneHost? candidate = null, replaced = null; var mounted = false;
                try
                {
                    // The same already-authorised in-memory draft is compiled on a retained
                    // finite CPU task. Only installed compiler identity is read; no project IO.
                    var compilation = await original.AwaitAsync(Task.Run(() =>
                        DeveloperCuiDraftPreviewCompiler.CompileForRendering(path, text, token), token)).ConfigureAwait(false);
                    Task<CuiSceneAvailability>? show = null;
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                        { _status = "The draft changed. Preview it again."; return; }
                        _cuiPreviewAttempt = compilation;
                        _cuiPreviewAttemptTab = tabId; _cuiPreviewAttemptRevision = revision; _cuiPreviewAttemptText = text;
                        if (!compilation.Succeeded || compilation.Document is null)
                        { _status = _cuiPreviewRuntimeStatus = "This draft could not be previewed. Check Problems for the reported error."; RevealCuiPreviewProblems(); return; }
                        if (_cuiPreviewScenes.Count >= MaximumPreviewScenes)
                            throw new InvalidOperationException("Some previews are still closing. Wait before previewing again.");
                        var acquired = new CuiSceneHost { IsHitTestVisible = false, Focusable = false };
                        candidate = acquired;
                        _cuiPreviewScenes.Add(acquired); // Retain before readiness/native callbacks.
                        show = InvokeOriginalSource(() => acquired.ShowAsync(new("dev.project-workbench", "Static draft preview", "Dev draft preview",
                            compilation.Document, EmptyPreviewPorts.Instance, EmptyPreviewPorts.Instance, _readiness)
                        { IsPublicationCurrent = () => IsCurrent(generation) }, token));
                    }).ConfigureAwait(false);
                    if (show is not null && candidate is not null)
                    {
                        var admitted = candidate;
                        var availability = await original.AwaitAsync(show).ConfigureAwait(false);
                        await PublishAsync(original, () =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            { _status = "The draft changed. The previous preview is unchanged."; return; }
                            if (availability.State != CuiSceneAvailabilityState.Ready || admitted.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
                            {
                                _status = _cuiPreviewRuntimeStatus = "Preview is unavailable. The previous preview is unchanged.";
                                var diagnostics = compilation.Diagnostics.Concat(admitted.Diagnostics).ToList();
                                if (availability.State != CuiSceneAvailabilityState.Ready)
                                    diagnostics.Add(new("DEVCP006", CuiDiagnosticSeverity.Error, availability.Code + ": " + availability.Message, CuiSourceSpan.At(path, 1, 1)));
                                _cuiPreviewAttempt = compilation with { Document = null, Diagnostics = diagnostics.ToArray() };
                                RevealCuiPreviewProblems();
                                return;
                            }
                            // The candidate is genuinely compiled/admitted and has finished its
                            // actual readiness/native load before replacing the retained scene.
                            var previousContent = slot.Child;
                            try { slot.Child = admitted; }
                            catch (Exception publication)
                            {
                                try { slot.Child = previousContent; }
                                catch (Exception restoration) { throw new AggregateException("Preview publication and prior-scene restoration failed.", publication, restoration); }
                                throw;
                            }
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            {
                                slot.Child = previousContent;
                                _status = "The draft changed. The previous preview is unchanged."; return;
                            }
                            replaced = _cuiPreviewHost;
                            _cuiPreviewHost = admitted; _cuiPreviewLastValid = compilation;
                            _cuiPreviewTab = tabId; _cuiPreviewDraftRevision = revision; _cuiPreviewText = text;
                            _cuiPreviewRuntimeStatus = "Preview updated.";
                            mounted = true; _status = "Preview updated.";
                        }).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    try { await PublishAsync(original, () => _status = _cuiPreviewRuntimeStatus = "Preview failed: " + error.Message).ConfigureAwait(false); }
                    catch (Exception publication) { original.Retain(publication); }
                }
                finally
                {
                    foreach (var host in new[] { mounted ? null : candidate, replaced }.OfType<CuiSceneHost>())
                    {
                        try
                        {
                            var close = InvokeOriginalSource(host.CloseOriginalAsync);
                            await original.AwaitAsync(close).ConfigureAwait(false);
                            lock (_gate) _cuiPreviewScenes.Remove(host);
                        }
                        catch (Exception error) { original.Retain(error); }
                    }
                    lock (_gate)
                    {
                        _cuiLiveReload!.ApplyBuildResult(intent.AttemptId!.Value, new(intent.BuildRevision!.Value, mounted, []));
                        _pending = false;
                    }
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch
        {
            lock (_gate) { _cuiLiveReload!.CancelBuild(intent.AttemptId!.Value); _pending = false; }
            throw;
        }
    }

    private async Task CloseCuiPreviewScenesAsync()
    {
        CuiSceneHost[] scenes; lock (_gate) scenes = _cuiPreviewScenes.ToArray();
        var errors = new List<Exception>();
        foreach (var host in scenes)
        {
            Task? close = null;
            try { close = InvokeOriginalSource(host.CloseOriginalAsync); }
            catch (Exception error) { errors.Add(error); }
            if (close is null) continue;
            try { await close.ConfigureAwait(false); lock (_gate) _cuiPreviewScenes.Remove(host); }
            catch (Exception error) { errors.Add(close.Exception ?? error); }
        }
        if (errors.Count != 0) throw new AggregateException("Compiled preview scenes did not drain cleanly.", errors);
    }

    private sealed class EmptyPreviewPorts : ICuiBindingContext, ICuiActionDispatcher
    {
        public static EmptyPreviewPorts Instance { get; } = new();
        public bool TryGetValue(string path, out object? value) { value = null; return false; }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new NotSupportedException("Static draft preview never dispatches application actions."));
    }
}
