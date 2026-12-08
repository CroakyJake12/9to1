using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private const double CanvasResizeHandleSize = 12;
    private const double CanvasResizeGeometryTolerance = .1;
    private sealed record CanvasResizeFrame(DeveloperCuiPropertyInspection Inspection, Control Item, Control Cell,
        CuiRelativeCanvasPanel Panel, Point Center, Size AuthoredSize, Rect ItemFrame, Rect PanelFrame, Rect Handle,
        Size OverlaySize, Size ViewportSize);
    private CanvasGestureOverlay? _cuiGestureOverlay;

    private void RefreshCuiResizeHandle()
    {
        // The same UI-owned overlay that handles selecting and moving owns resize. Background
        // notifications must not touch native controls; layout/attach will refresh its adorners.
        if (!Dispatcher.UIThread.CheckAccess()) return;
        RefreshCuiStaticSelectionAdornment();
        if (_cuiGestureOverlay is not { } overlay) return;
        if (_canvasPress is { Resize: { } } active && !IsOriginalCanvasResizeFrame(active))
            EndCuiCanvasGesture(active);
        var frame = _canvasPress is null && _cuiPreviewHost?.Content is Control scene
            ? GetCanvasResizeFrame(scene, overlay) : null;
        overlay.ShowResizeHandle(frame?.Handle);
    }

    private CanvasResizeFrame? GetCanvasResizeFrame(Control scene, CanvasGestureOverlay overlay)
    {
        if (!_active || _work.IsRetiring || _pending || !ShowsCuiVisualEditor || !IsCurrentCuiPreviewMounted() ||
            ShowsCuiChildForm || CurrentLayoutRemoval() is not null || CurrentCanvasPositionForm() is not null ||
            !ReferenceEquals(overlay, _cuiGestureOverlay) || TopLevel.GetTopLevel(overlay) is not { } topLevel ||
            CurrentCuiPropertyInspection() is not { CanvasResizeSize: { } size } inspection ||
            _cuiPreviewLastValid?.Document is not { } document || ProposedCanvasSize() is not null ||
            !DeveloperCuiPropertyEditor.IsValidCanvasDimension(_canvasSizeWidth) ||
            !DeveloperCuiPropertyEditor.IsValidCanvasDimension(_canvasSizeHeight))
            return null;
        var named = document.Components.SelectMany(node => node.DescendantsAndSelf())
            .Where(node => node.AuthoredId == inspection.AuthoredId).Take(2).ToArray();
        var controls = scene.GetVisualDescendants().OfType<Control>().Prepend(scene)
            .Where(control => control.IsEffectivelyVisible && control.Name == inspection.AuthoredId).Take(2).ToArray();
        if (named is not [var node] || controls is not [var item] ||
            item.GetVisualParent() is not Border cell || cell.GetVisualParent() is not CuiRelativeCanvasPanel panel ||
            panel.Children.Count != 1 || !ReferenceEquals(panel.Children[0], cell) ||
            !ReferenceEquals(cell.Child, item) || item.Margin != default || cell.Margin != default ||
            item.GetVisualAncestors().OfType<CuiRelativeCanvasPanel>().Any(ancestor => ancestor.Children.Count != 1) ||
            item.GetVisualAncestors().Prepend(item).Any(control => control.RenderTransform is not null) ||
            node.Properties.Keys.Any(HasManagedCanvasGeometry))
            return null;

        var positions = node.Properties.Where(pair => pair.Key.Equals("Position", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value).Take(2).ToArray();
        var anchor = CuiCanvasCoordinates.DefaultAnchor;
        if (positions.Length != 0 && (positions is not [CuiLiteralValue literal] || !CuiCanvasCoordinates.TryParse(literal.Value, out anchor)))
            return null;
        var center = new Point(panel.Bounds.Width * anchor.X / 100, panel.Bounds.Height * anchor.Y / 100);
        var ideal = new Rect(new Point(center.X - size.Width / 2, center.Y - size.Height / 2), size);
        if (!FrameContained(new Rect(panel.Bounds.Size), ideal) ||
            AxisAlignedCanvasFrame(item, panel) is not { } itemLocal || !NearCanvasFrame(itemLocal, ideal) ||
            AxisAlignedCanvasFrame(cell, panel) is not { } cellLocal || !NearCanvasFrame(cellLocal, ideal) ||
            AxisAlignedCanvasFrame(item, overlay) is not { } itemFrame ||
            AxisAlignedCanvasFrame(panel, overlay) is not { } panelFrame ||
            itemFrame.Width < 2 * CanvasResizeHandleSize || itemFrame.Height < 2 * CanvasResizeHandleSize ||
            !ProposedCanvasAreaIsVisible(item, overlay, itemFrame))
            return null;

        const double inset = 2;
        var handle = new Rect(itemFrame.Right - CanvasResizeHandleSize - inset, itemFrame.Bottom - CanvasResizeHandleSize - inset,
            CanvasResizeHandleSize, CanvasResizeHandleSize);
        // The inset is part of the actual selected frame, never an overlay button over a
        // neighbor. A nested Text may be the topmost visible control in that same subtree.
        var top = PickCuiPreviewComponent(scene, overlay, handle.Center, _ => true);
        if (top is null || !ReferenceEquals(top, item) && !top.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, item)))
            return null;
        return new(inspection, item, cell, panel, center, size, itemFrame, panelFrame, handle,
            overlay.Bounds.Size, topLevel.ClientSize);
    }

    private static bool HasManagedCanvasGeometry(string name) =>
        CuiControlRegistry.Default.TryGetProperty(name, out var property) && property.Name is
            ("MinWidth" or "MinHeight" or "MaxWidth" or "MaxHeight" or "MinMargin" or "MaxMargin" or
             "MinPadding" or "MaxPadding" or "OverlapEvent" or "OverlapEffect" or
             "Rotate" or "Scale" or "ScaleX" or "ScaleY" or "Skew" or "SkewX" or "SkewY" or "Translate" or "TranslateX" or "TranslateY");

    private bool IsOriginalCanvasResizeFrame(CanvasPress press) =>
        IsCurrentCuiCanvasGesture(press) && GetCanvasResizeFrame(press.Scene, press.Overlay) == press.Resize;

    private static Rect? AxisAlignedCanvasFrame(Visual item, Visual target)
    {
        var size = item.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0 ||
            item.TranslatePoint(default, target) is not { } topLeft ||
            item.TranslatePoint(new Point(size.Width, 0), target) is not { } topRight ||
            item.TranslatePoint(new Point(0, size.Height), target) is not { } bottomLeft ||
            !NearCanvasValue(topRight.Y, topLeft.Y) || !NearCanvasValue(bottomLeft.X, topLeft.X) ||
            topRight.X <= topLeft.X || bottomLeft.Y <= topLeft.Y)
            return null;
        return new Rect(topLeft, new Point(topRight.X, bottomLeft.Y));
    }

    private static bool NearCanvasValue(double a, double b) => Math.Abs(a - b) <= CanvasResizeGeometryTolerance;
    private static bool NearCanvasFrame(Rect a, Rect b) => NearCanvasValue(a.X, b.X) && NearCanvasValue(a.Y, b.Y) &&
        NearCanvasValue(a.Width, b.Width) && NearCanvasValue(a.Height, b.Height);
    private static bool FrameContained(Rect outer, Rect inner) =>
        outer.Left <= inner.Left && outer.Top <= inner.Top && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;

    private static bool ProposedCanvasAreaIsVisible(Control item, CanvasGestureOverlay overlay, Rect area)
    {
        if (!FrameContained(new Rect(overlay.Bounds.Size), area)) return false;
        foreach (var ancestor in item.GetVisualAncestors().Concat(overlay.GetVisualAncestors()))
        {
            // Custom clip geometry has no guaranteed rectangular hit target.
            if (ancestor.Clip is not null) return false;
            if (ancestor.ClipToBounds && (AxisAlignedCanvasFrame(ancestor, overlay) is not { } clip || !FrameContained(clip, area)))
                return false;
        }
        return true;
    }

    private static (Size Size, Rect Region)? ProposedCanvasGestureSize(CanvasPress press, Point end)
    {
        if (press.Resize is not { } frame || press.Overlay.TranslatePoint(press.Position, frame.Panel) is not { } start ||
            press.Overlay.TranslatePoint(end, frame.Panel) is not { } stop)
            return null;
        var maxWidth = Math.Min(DeveloperCuiPropertyEditor.MaximumCanvasDimension,
            2 * Math.Min(frame.Center.X, frame.Panel.Bounds.Width - frame.Center.X));
        var maxHeight = Math.Min(DeveloperCuiPropertyEditor.MaximumCanvasDimension,
            2 * Math.Min(frame.Center.Y, frame.Panel.Bounds.Height - frame.Center.Y));
        if (maxWidth < frame.AuthoredSize.Width || maxHeight < frame.AuthoredSize.Height) return null;
        const double min = DeveloperCuiPropertyEditor.MinimumCanvasDimension;
        double SizeAxis(double original, double delta, double limit) => delta == 0 ? original
            : Math.Clamp(Math.Round(original + 2 * delta, 3), min, Math.Floor(limit * 1000) / 1000);
        var size = new Size(SizeAxis(frame.AuthoredSize.Width, stop.X - start.X, maxWidth),
            SizeAxis(frame.AuthoredSize.Height, stop.Y - start.Y, maxHeight));
        if (frame.Panel.TranslatePoint(new Point(frame.Center.X - size.Width / 2, frame.Center.Y - size.Height / 2), press.Overlay) is not { } topLeft ||
            frame.Panel.TranslatePoint(new Point(frame.Center.X + size.Width / 2, frame.Center.Y + size.Height / 2), press.Overlay) is not { } bottomRight)
            return null;
        var region = new Rect(topLeft, bottomRight);
        return ProposedCanvasAreaIsVisible(frame.Item, press.Overlay, region) ? (size, region) : null;
    }
}
