using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private sealed record SideDrag(IPointer Pointer, Button Handle, HomeSidebarItem Item, bool Insert, Point Start);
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
        if (!CanEditSide || _sideGesture is not null || args.Source is not Visual hit ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var handle = hit.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();
        if (handle is null || !handle.IsEffectivelyEnabled || SidebarHandle(handle) is not { } key) return;
        var insert = handle.Name == "side-choice";
        var item = insert ? _sideChoices.GetValueOrDefault(key) : _sideDraft.Items.FirstOrDefault(entry => entry.Key == key);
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
        if (zone is null) { if (paint) ClearLayoutMarker(); return null; }
        var remaining = gesture.Insert ? _sideDraft.Items : _sideDraft.Items.Remove(gesture.Item);
        var index = remaining.Length;
        var edge = new Thickness(0, 0, 0, 3);
        var target = zone;
        foreach (var row in zone.GetVisualDescendants().OfType<Button>())
        {
            if (row.Name != "side-preview-button" || row.TranslatePoint(default, this) is not { } origin ||
                SidebarHandle(row) is not { } key) continue;
            var after = point.Y > origin.Y + row.Bounds.Height / 2;
            var sibling = remaining.FirstOrDefault(item => item.Key == key);
            if (sibling is not null) index = remaining.IndexOf(sibling) + (after ? 1 : 0);
            else if (!gesture.Insert && key == gesture.Item.Key) index = _sideDraft.Items.IndexOf(gesture.Item);
            edge = new Thickness(0, after ? 0 : 3, 0, after ? 3 : 0);
            target = row;
            if (point.Y <= origin.Y + row.Bounds.Height) break;
        }
        if (paint) MarkLayoutTarget(target, edge);
        return index;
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
        _bindings.Set("SideStatus", slot is null ? "Drop on the sidebar preview to place this shortcut." :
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
        if (gesture.Insert)
        {
            if (!moving || slot is not null) InsertSide(gesture.Item, slot ?? _sideDraft.Items.Length);
        }
        else if (slot is { } index) MoveSidebarItem(gesture.Item, index);
        else if (!moving) SelectSide(gesture.Item.Key);
        PublishSidebar();
    }

    private void SidebarKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !CanEditSide) return;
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
        ClearLayoutMarker();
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
