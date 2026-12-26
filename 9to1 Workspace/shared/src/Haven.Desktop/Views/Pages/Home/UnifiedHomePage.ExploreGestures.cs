using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class UnifiedHomePage
{
    private sealed record PreviewGesture(IPointer Pointer, Point Start, Control Handle,
        NewTabLayoutPreference Initial, string? Section);
    private PreviewGesture? _exploreGesture;
    private Control? _sectionTarget;

    private void BeginExploreGesture(object? sender, PointerPressedEventArgs args)
    {
        if (_exploreDraft is not { } initial || !CanChangeNewTabLayout || ShortcutSurfaceOpen || _exploreConflict ||
            _exploreGesture is not null || args.Source is not Visual hit ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var handle = hit.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(item => item.Name is "explore-clock-handle" or "explore-order-handle");
        if (handle is null) return;
        string? section = null;
        if (handle.Name == "explore-order-handle")
        {
            var marker = CuiRuntimeIdentity.GetStableId(handle);
            section = initial.Sections.FirstOrDefault(key => marker?.Contains($"|key:{key.Length}:{key}/", StringComparison.Ordinal) == true);
            if (section is null) return;
        }
        _exploreGesture = new(args.Pointer, args.GetPosition(this), handle, initial, section);
        handle.PointerCaptureLost += ExploreCaptureLost;
        args.Pointer.Capture(handle);
        if (args.Pointer.Captured != handle) EndSectionDrag();
        args.Handled = true;
    }

    private void UpdateExploreGesture(object? sender, PointerEventArgs args)
    {
        if (_exploreGesture is not { } drag || drag.Pointer != args.Pointer || _exploreDraft is not { } preview) return;
        args.Handled = true;
        var pointer = args.GetPosition(this);
        if (drag.Section is null)
        {
            var distance = pointer - drag.Start;
            var delta = (int)Math.Round((distance.X + distance.Y) / (42 * _interfaceScale));
            var size = (ExploreClockSize)Math.Clamp((int)drag.Initial.ClockSize + delta, 0, 2);
            if (preview.ClockSize != size)
            {
                _exploreDraft = preview with { ClockSize = size };
                PaintExploreClock(DateTimeOffset.Now);
            }
            return;
        }
        var rows = _newTabEditorRoot?.GetVisualDescendants().OfType<Control>()
            .Where(item => item.Name == "explore-order-item" && item.IsEffectivelyVisible).ToArray() ?? [];
        var destination = rows.FirstOrDefault(row => row.TranslatePoint(default, this) is { } origin &&
            new Rect(origin, row.Bounds.Size).Contains(pointer));
        if (ReferenceEquals(_sectionTarget, destination)) return;
        ClearSectionMarker();
        _sectionTarget = destination;
        if (destination is not null && destination.TryFindResource("CuiSelectionIndicatorBrush", out var value) && value is IBrush ink)
        {
            CuiPropertyPresentation.Set(destination, "BorderColor", ink, CuiPropertyLevel.Overlay, "Explore reorder");
            var index = Array.IndexOf(rows, destination);
            var before = index < drag.Initial.Sections.IndexOf(drag.Section);
            CuiPropertyPresentation.Set(destination, "BorderWidth", new Thickness(0, before ? 2 : 0, 0, before ? 0 : 2),
                CuiPropertyLevel.Overlay, "Explore reorder");
        }
    }

    private void ReleaseExploreGesture(object? sender, PointerReleasedEventArgs args)
    {
        if (_exploreGesture is not { } drag || drag.Pointer != args.Pointer) return;
        args.Handled = true;
        if (drag.Section is null)
        {
            var next = _exploreDraft;
            EndClockResize();
            if (next is not null && IsNewTabCustomising) PreviewExplore(next);
            return;
        }
        var marker = _sectionTarget is null ? null : CuiRuntimeIdentity.GetStableId(_sectionTarget);
        var items = drag.Initial.Sections;
        var end = items.FirstOrDefault(key => marker?.Contains($"|key:{key.Length}:{key}/", StringComparison.Ordinal) == true);
        EndSectionDrag();
        if (end is not null && _exploreDraft == drag.Initial)
            MoveExploreSection(drag.Section, items.IndexOf(end) - items.IndexOf(drag.Section));
    }

    private void ClearSectionMarker()
    {
        if (_sectionTarget is not { } row) return;
        _sectionTarget = null;
        CuiPropertyPresentation.Remove(row, "BorderWidth", CuiPropertyLevel.Overlay, "Explore reorder");
        CuiPropertyPresentation.Remove(row, "BorderColor", CuiPropertyLevel.Overlay, "Explore reorder");
    }

    private void ExploreDetached(object? sender, VisualTreeAttachmentEventArgs args) => EndSectionDrag();
    private void ExploreCaptureLost(object? sender, PointerCaptureLostEventArgs args) => EndSectionDrag();
    private void EndClockResize()
    {
        if (_exploreGesture is { Section: null }) EndSectionDrag();
    }

    private void EndSectionDrag()
    {
        ClearSectionMarker();
        if (_exploreGesture is not { } drag) return;
        _exploreGesture = null;
        drag.Handle.PointerCaptureLost -= ExploreCaptureLost;
        if (drag.Pointer.Captured == drag.Handle) drag.Pointer.Capture(null);
        if (drag.Section is null && _exploreDraft is not null)
        {
            _exploreDraft = drag.Initial;
            PaintExploreClock(DateTimeOffset.Now);
        }
    }
}
