using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private sealed record ToolbarGesture(IPointer Pointer, Button Handle, string Key, Point Start);
    private ToolbarGesture? _toolbarGesture;
    private Control? _layoutMarker;
    private bool _toolbarDragging;
    private CuiContainerControl? _layoutDragPlane;
    private readonly TranslateTransform _layoutDragTransform = new();

    private void ShowLayoutDrag(Control source, string icon, string name)
    {
        _bindings.Set("LayoutDragName", name);
        _bindings.Set("LayoutDragIcon", "icon:" + icon);
        _bindings.Set("LayoutDragging", true);
        CuiPropertyPresentation.Set(source, "Opacity", .48d, CuiPropertyLevel.Overlay, "Layout drag");
    }

    private void MoveLayoutDrag(PointerEventArgs args)
    {
        if (_layoutDragPlane is not { } surface) return;
        var pointer = args.GetPosition(surface);
        var scale = CuiInterfaceScale.For(this);
        _layoutDragTransform.X = Math.Clamp(pointer.X + 14 * scale, 0, Math.Max(0, surface.Bounds.Width - 228 * scale));
        _layoutDragTransform.Y = Math.Clamp(pointer.Y - 48 * scale, 0, Math.Max(0, surface.Bounds.Height - 45 * scale));
    }

    private void HideLayoutDrag(Control source)
    {
        _bindings.Set("LayoutDragging", false);
        CuiPropertyPresentation.Remove(source, "Opacity", CuiPropertyLevel.Overlay, "Layout drag");
    }

    private string? KeyForHandle(Button button)
    {
        if (button.Name is not ("settings-bar-button" or "settings-overflow-button" or "settings-available-button"))
            return null;
        return button.DataContext is ICuiBindingContext row &&
            row.TryGetValue("tool.Key", out var value) && value is string key &&
            ToolbarCatalogue.Any(item => item.Key == key) ? key : null;
    }

    private void PressToolbar(object? sender, PointerPressedEventArgs args)
    {
        if (!CanArrange || _toolbarGesture is not null || args.Source is not Visual hit ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var handle = hit.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();
        if (handle is null || KeyForHandle(handle) is not { } key) return;
        _toolbarGesture = new(args.Pointer, handle, key, args.GetPosition(this));
        handle.Focus(NavigationMethod.Pointer);
        handle.PointerCaptureLost += LoseToolbarPointer;
        args.Pointer.Capture(handle);
        args.PreventGestureRecognition();
        args.Handled = true;
        if (args.Pointer.Captured != handle) EndToolbarDrag();
    }

    private (ToolbarArea Area, int? Slot)? ToolbarDrop(ToolbarGesture gesture, Point pointer, bool paint)
    {
        bool Over(Control element) => element.IsEffectivelyVisible && element.TranslatePoint(default, this) is { } p &&
            new Rect(p, element.Bounds.Size).Contains(pointer);
        var zone = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(item =>
            item.Name is "settings-bar-strip" or "settings-overflow-strip" or "settings-available-strip" && Over(item));
        if (zone is null) { if (paint) ClearLayoutMarker(); return null; }
        var destination = zone.Name switch
        {
            "settings-bar-strip" => ToolbarArea.Bar,
            "settings-overflow-strip" => ToolbarArea.Overflow,
            _ => ToolbarArea.Available
        };
        if (destination == ToolbarArea.Overflow && (SelectedSection == null ||
            _toolbarDraft.Groups.Any(group => group.Key == gesture.Key))) return null;
        if (gesture.Key == BrowseToolbarLayout.Address && destination != ToolbarArea.Bar)
        { if (paint) ClearLayoutMarker(); return null; }
        int? slot = null;
        var target = zone;
        var edge = new Thickness(2);
        if (destination != ToolbarArea.Available &&
            zone.GetVisualDescendants().OfType<Button>().FirstOrDefault(Over) is { } button &&
            KeyForHandle(button) is { } key && button.TranslatePoint(default, this) is { } origin)
        {
            var list = ToolbarKeys(destination);
            var before = pointer.X <= origin.X + button.Bounds.Width / 2;
            if (key == gesture.Key) slot = list.IndexOf(key);
            else
            {
                var rest = list.Remove(gesture.Key);
                slot = rest.IndexOf(key) + (before ? 0 : 1);
            }
            target = button;
            edge = new Thickness(before ? 3 : 0, 0, before ? 0 : 3, 0);
        }
        if (paint) MarkLayoutTarget(target, edge);
        return (destination, slot);
    }

    private void MarkLayoutTarget(Control target, Thickness edge)
    {
        if (!target.TryFindResource("CuiAccentBrush", out var value) || value is not IBrush accent) return;
        if (!ReferenceEquals(_layoutMarker, target)) ClearLayoutMarker();
        _layoutMarker = target;
        CuiPropertyPresentation.Set(target, "BorderColor", accent, CuiPropertyLevel.Overlay, "Layout drop");
        CuiPropertyPresentation.Set(target, "BorderWidth", edge, CuiPropertyLevel.Overlay, "Layout drop");
    }

    private void DragToolbar(object? sender, PointerEventArgs args)
    {
        if (_toolbarGesture is not { } gesture || gesture.Pointer != args.Pointer) return;
        args.Handled = true;
        if (!CanArrange) { EndToolbarDrag(); return; }
        var point = args.GetPosition(this);
        Vector offset = point - gesture.Start;
        if (!_toolbarDragging && offset.Length < 5) return;
        if (!_toolbarDragging)
        {
            var item = ToolbarCatalogue.FirstOrDefault(candidate => candidate.Key == gesture.Key);
            if (item is null) { EndToolbarDrag(); return; }
            _toolbarDragging = true;
            ShowLayoutDrag(gesture.Handle, item.Icon, item.Label);
        }
        MoveLayoutDrag(args);
        var drop = ToolbarDrop(gesture, point, paint: true);
        _bindings.Set("ToolbarSaveStatus", drop?.Area switch
        {
            ToolbarArea.Bar => "Place on toolbar",
            ToolbarArea.Overflow => "Place in selected section",
            ToolbarArea.Available => "Remove from toolbar",
            _ => gesture.Key == BrowseToolbarLayout.Address ? "The address stays on the toolbar" : "Release outside a group to cancel"
        });
    }

    private void ReleaseToolbar(object? sender, PointerReleasedEventArgs args)
    {
        if (_toolbarGesture is not { } gesture || gesture.Pointer != args.Pointer) return;
        args.Handled = true;
        var moving = _toolbarDragging;
        var drop = ToolbarDrop(gesture, args.GetPosition(this), paint: false);
        EndToolbarDrag();
        if (!CanArrange) return;
        if (!moving)
        {
            SelectToolbarControl(gesture.Key);
            _toolbarMessage = "";
        }
        else if (drop is { } place) PlaceToolbar(gesture.Key, place.Area, place.Slot);
        RefreshToolbarEditor();
    }

    private void ToolbarKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !CanArrange) return;
        if (_toolbarGesture is not null && args.Key == Key.Escape)
        { EndToolbarDrag(); RefreshToolbarEditor(); args.Handled = true; return; }
        if (args.Source is not Control source) return;
        if (args.KeyModifiers == KeyModifiers.Control && args.Key is Key.Z or Key.Y &&
            source.GetSelfAndVisualAncestors().OfType<Control>().Any(c => c.Name == "settings-toolbar-editor"))
        {
            _ = DispatchToolbar(args.Key == Key.Z ? "Toolbar.Undo" : "Toolbar.Redo", null, CancellationToken.None);
            args.Handled = true;
            return;
        }
        if (source is not Button button || KeyForHandle(button) is not { } key) return;
        var command = (args.Key, args.KeyModifiers) switch
        {
            (Key.Left, KeyModifiers.Control) => "Toolbar.Left",
            (Key.Right, KeyModifiers.Control) => "Toolbar.Right",
            (Key.Delete, KeyModifiers.None) => "Toolbar.Remove",
            _ => null
        };
        if (command is null) return;
        _toolbarSelected = key;
        if (ToolbarAvailable(command)) _ = DispatchToolbar(command, null, CancellationToken.None);
        else RefreshToolbarEditor();
        args.Handled = true;
    }

    private void ClearLayoutMarker()
    {
        if (_layoutMarker is not { } marker) return;
        _layoutMarker = null;
        CuiPropertyPresentation.Remove(marker, "BorderColor", CuiPropertyLevel.Overlay, "Layout drop");
        CuiPropertyPresentation.Remove(marker, "BorderWidth", CuiPropertyLevel.Overlay, "Layout drop");
    }

    private void LoseToolbarPointer(object? sender, PointerCaptureLostEventArgs args)
    {
        EndToolbarDrag();
        if (CanArrange) RefreshToolbarEditor();
    }

    private void EndToolbarDrag()
    {
        ClearLayoutMarker();
        if (_toolbarGesture is not { } gesture) return;
        _toolbarGesture = null;
        if (_toolbarDragging) HideLayoutDrag(gesture.Handle);
        _toolbarDragging = false;
        gesture.Handle.PointerCaptureLost -= LoseToolbarPointer;
        if (gesture.Pointer.Captured == gesture.Handle) gesture.Pointer.Capture(null);
    }
}
