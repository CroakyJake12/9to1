using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private sealed record SideDrag(IPointer Pointer, Button Handle, SideRow Item, bool Insert, Point Start);
    private readonly TranslateTransform _sideLineOffset = new();
    private SideDrag? _sideGesture;
    private bool _sideDragging;

    private void EndLayoutDrag()
    {
        EndToolbarDrag();
        EndSidebarDrag();
    }

    private static string? SidebarHandle(Button button) =>
        button.Name is "side-preview-button" or "side-choice" && button.DataContext is ICuiBindingContext row &&
        row.TryGetValue("item.Key", out var key) ? key as string : null;

    private void PressSidebar(object? sender, PointerPressedEventArgs args)
    {
        if (_sideExit || !CanEditSide || _sideGesture is not null || args.Source is not Visual hit ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var handle = hit.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();
        if (handle is null || !handle.IsEffectivelyEnabled) return;
        var insert = handle.Name is "side-choice" or "side-add-divider";
        var key = SidebarHandle(handle);
        var item = handle.Name switch
        {
            "side-add-divider" when SidebarAvailable("Sidebar.AddDivider") => SideRow.Rule("new"),
            "side-choice" when key is not null && _sideChoices.TryGetValue(key, out var choice) => SideRow.Link(choice),
            "side-preview-button" when key is not null => PreviewRows().FirstOrDefault(entry => entry.Key == key),
            _ => null
        };
        if (item is null) return;
        _sideGesture = new(args.Pointer, handle, item, insert, args.GetPosition(this));
        handle.Focus(NavigationMethod.Pointer);
        handle.PointerCaptureLost += LostSidebarPointer;
        args.Pointer.Capture(handle);
        args.PreventGestureRecognition();
        args.Handled = true;
        if (args.Pointer.Captured != handle) EndSidebarDrag();
    }

    private int? SidebarDrop(SideDrag gesture, Point point, bool paint)
    {
        bool Contains(Control element) => element.IsEffectivelyVisible && element.TranslatePoint(default, this) is { } p &&
            new Rect(p, element.Bounds.Size).Contains(point);
        var zone = this.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Name == "side-rows" && Contains(control));
        int? Clear()
        {
            if (paint) _bindings.Set("SideLine", false);
            return null;
        }
        if (zone is null || _layoutDragPlane is not { } overlay) return Clear();

        var rows = PreviewRows();
        var from = gesture.Insert ? -1 : rows.IndexOf(gesture.Item);
        if (!gesture.Insert && from < 0) return Clear();
        var slot = rows.Count;
        Button? target = null;
        var bottom = true;
        foreach (var button in zone.GetVisualDescendants().OfType<Button>())
        {
            if (button.Name != "side-preview-button" || !button.IsEffectivelyVisible ||
                button.TranslatePoint(default, this) is not { } origin || SidebarHandle(button) is not { } key) continue;
            var i = rows.FindIndex(entry => entry.Key == key);
            if (i < 0) continue;
            target = button;
            bottom = point.Y >= origin.Y + button.Bounds.Height / 2;
            slot = i + (bottom ? 1 : 0);
            if (point.Y <= origin.Y + button.Bounds.Height) break;
        }
        if (from >= 0)
        {
            rows.RemoveAt(from);
            if (slot > from) slot--;
        }
        if (target is null || gesture.Item.Divider && !DividerFits(rows, slot)) return Clear();

        // Position one straight line in the drag layer. Changing the border
        // of the button under the pointer used to move the hit boundary.
        if (paint)
        {
            if (target.TranslatePoint(default, overlay) is not { } anchor) return Clear();
            var scale = CuiInterfaceScale.For(this);
            _sideLineOffset.X = anchor.X;
            _sideLineOffset.Y = anchor.Y + (bottom ? target.Bounds.Height : 0) - 1.5 * scale;
            _bindings.Set("SideLineWidth", CuiInterfaceScale.LogicalWidth(target.Bounds.Width, scale));
            _bindings.Set("SideLine", true);
        }
        return slot;
    }

    private void DragSidebar(object? sender, PointerEventArgs args)
    {
        if (_sideGesture is not { } gesture || gesture.Pointer != args.Pointer) return;
        args.Handled = true;
        if (!CanEditSide) { EndSidebarDrag(); return; }
        var point = args.GetPosition(this);
        if (!_sideDragging)
        {
            Vector offset = point - gesture.Start;
            if (offset.Length < 5) return;
            _sideDragging = true;
            ShowLayoutDrag(gesture.Handle, gesture.Item.Icon, gesture.Item.Label);
        }
        MoveLayoutDrag(args);
        var slot = SidebarDrop(gesture, point, paint: true);
        _bindings.Set("SideStatus", slot is null ?
            gesture.Item.Divider ? "Drop between two shortcuts." : "Drop on the sidebar preview." :
            $"Place {gesture.Item.Label} at position {slot.Value + 1}");
    }

    private void ReleaseSidebar(object? sender, PointerReleasedEventArgs args)
    {
        if (_sideGesture is not { } gesture || gesture.Pointer != args.Pointer) return;
        args.Handled = true;
        var moving = _sideDragging;
        var slot = moving ? SidebarDrop(gesture, args.GetPosition(this), paint: false) : null;
        EndSidebarDrag();
        if (!CanEditSide) return;
        _sideMessage = "";
        if (gesture.Insert && gesture.Item.Divider)
        {
            if (!moving || slot is not null) PlaceRow(gesture.Item, slot ?? DividerPosition(), insert: true);
            else _sideMessage = "Drop between two shortcuts.";
        }
        else if (gesture.Insert && gesture.Item.Shortcut is { } shortcut)
        {
            if (!moving || slot is not null) InsertSide(shortcut, slot ?? PreviewRows().Count);
        }
        else if (slot is { } index) PlaceRow(gesture.Item, index);
        else if (!moving) ToggleSideSelection(gesture.Item.Key);
        PublishSidebar();
    }

    private void SidebarKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !_editingSidebar || _category != "layout") return;
        if (_sideExit)
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                _ = DispatchSidebar("Sidebar.Stay", null, CancellationToken.None);
            }
            return;
        }
        if (!CanEditSide) return;
        if (args.KeyModifiers == KeyModifiers.Control && args.Key == Key.S && _sideGesture is null)
        {
            args.Handled = true;
            if (SidebarAvailable("Sidebar.Save")) _ = DispatchSidebar("Sidebar.Save", null, CancellationToken.None);
            return;
        }
        if (_sideGesture is not null && args.Key == Key.Escape)
        { EndSidebarDrag(); PublishSidebar(); args.Handled = true; return; }
        if (args.Source is not Button source ||
            !source.GetVisualAncestors().OfType<Control>().Any(c => c.Name == "side-editor")) return;
        var command = (args.KeyModifiers, args.Key) switch
        {
            (KeyModifiers.Control, Key.Z) => "Sidebar.Undo",
            (KeyModifiers.Control, Key.Y) => "Sidebar.Redo",
            (KeyModifiers.Control, Key.Up) => "Sidebar.Up",
            (KeyModifiers.Control, Key.Down) => "Sidebar.Down",
            (KeyModifiers.None, Key.Delete) => "Sidebar.Remove",
            _ => null
        };
        if (command is null) return;
        if (command is not ("Sidebar.Undo" or "Sidebar.Redo"))
        {
            if (source.Name != "side-preview-button" || SidebarHandle(source) is not { } key) return;
            SelectSide(key);
        }
        if (SidebarAvailable(command)) _ = DispatchSidebar(command, null, CancellationToken.None);
        else PublishSidebar();
        args.Handled = true;
    }

    private void LostSidebarPointer(object? sender, PointerCaptureLostEventArgs args)
    {
        EndSidebarDrag();
        if (CanEditSide) PublishSidebar();
    }

    private void EndSidebarDrag()
    {
        if (_sideGesture is not { } gesture) return;
        _bindings.Set("SideLine", false);
        _sideGesture = null;
        if (_sideDragging) HideLayoutDrag(gesture.Handle);
        _sideDragging = false;
        gesture.Handle.PointerCaptureLost -= LostSidebarPointer;
        if (gesture.Pointer.Captured == gesture.Handle) gesture.Pointer.Capture(null);
    }

    private void FocusSideControl(Control control) => FocusSidebar(() => control);

    private void FollowSidebarItem(string key) => FocusSidebar(() => this.GetVisualDescendants().OfType<Button>()
        .FirstOrDefault(row => row.Name == "side-preview-button" && SidebarHandle(row) == key));

    private void FocusSidebar(Func<Control?> find)
    {
        var expected = _sideDraft;
        Dispatcher.UIThread.Post(() =>
        {
            if (!CanEditSide || !ReferenceEquals(expected, _sideDraft) || !this.IsAttachedToVisualTree() ||
                _pageCommands is { IsHosted: true, IsSelected: false } || find() is not { IsEffectivelyVisible: true } target) return;
            if (target.Focus(NavigationMethod.Tab)) target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
