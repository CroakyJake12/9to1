#if !ANDROID
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.CUI.DevTools;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    // The page, annotation tools and guide always share the centre cell.
    // Neither the page nor its engine is ever reparented when the dock moves.
    private DevToolsDockState _layout = new(DevToolsDockPosition.Bottom, .43);
    private DevToolsDockPosition _lastEdge = DevToolsDockPosition.Bottom;
    private Window? _floating;
    internal bool Visible => _layout.IsOpen;
    internal bool Docked => Visible && _layout.Position != DevToolsDockPosition.Undocked;
    internal int DockColumn => _layout.Position switch
    {
        DevToolsDockPosition.Left => 0,
        DevToolsDockPosition.Right => 2,
        _ => 1
    };
    internal int DockRow => _layout.Position == DevToolsDockPosition.Bottom ? 1 : 0;
    internal string FrameColumns => !Docked || DockRow == 1 ? "0 1fr 0" :
        DockColumn == 0 ? $"{PanelExtent(true)} 1fr 0" : $"0 1fr {PanelExtent(true)}";
    internal string FrameRows => Docked && DockRow == 1 ? $"1fr {PanelExtent(false)}" : "1fr 0";

    private int PanelExtent(bool side)
    {
        var scale = CuiInterfaceScale.For(_dock);
        var extent = (side ? _window.Bounds.Width : _window.Bounds.Height) / scale;
        // A stacked tree needs both a usable filter and reachable rule controls.
        var minimum = Math.Min(side ? 368 : _window.Bounds.Width / scale < 740 ? 450 : 260, .8 * extent);
        var maximum = Math.Max(minimum, extent - (side ? 340 : 214));
        return (int)Math.Round(Math.Clamp(extent * _layout.SizeRatio, minimum, maximum));
    }

    private void PanelResized(object? sender, SizeChangedEventArgs args)
    {
        if (!_closing && Visible && args.NewSize.Width > 0) PublishPlacement();
    }

    private void PublishPlacement()
    {
        var width = _root is { Bounds.Width: > 0 } root
            ? CuiInterfaceScale.LogicalWidth(root.Bounds.Width, CuiInterfaceScale.For(root))
            : CuiInterfaceScale.LogicalWidth(_window.Bounds.Width, CuiInterfaceScale.For(_dock));
        var stacked = width < 740;
        var wrapTabs = width < 900;
        _view.Set("Wide", width >= 1040);
        _view.Set("ShowDockLabel", width >= 348);
        _view.Set("TabColumn", wrapTabs ? 0 : 1);
        _view.Set("TabRow", wrapTabs ? 1 : 0);
        _view.Set("TabSpan", wrapTabs ? 3 : 1);
        _view.Set("TreeColumns", stacked ? "1fr" : width < 930 ? "2fr 3fr" : "1fr 1fr");
        _view.Set("TreeRows", stacked ? "1fr 1fr" : "1fr");
        _view.Set("DetailsColumn", stacked ? 0 : 1);
        _view.Set("DetailsRow", stacked ? 1 : 0);
        _view.Set("QueryColumns", stacked ? "1fr Auto" : "1fr Auto 1fr");
        _view.Set("StatusColumn", stacked ? 0 : 2);
        _view.Set("StatusRow", stacked ? 1 : 0);
        _view.Set("StatusSpan", stacked ? 2 : 1);
        _view.Set("Docked", Docked);
        _view.Set("GrowLabel", _layout.SizeRatio > .5 ? "Shrink panel" : "Expand panel");
        _view.Set("LeftIcon", _layout.Position == DevToolsDockPosition.Left ? "icon:check" : "icon:arrow-left");
        _view.Set("BottomIcon", _layout.Position == DevToolsDockPosition.Bottom ? "icon:check" : "icon:arrow-down");
        _view.Set("RightIcon", _layout.Position == DevToolsDockPosition.Right ? "icon:check" : "icon:arrow-right");
    }

    private Button? PositionButton => _root?.GetVisualDescendants().OfType<Button>()
        .FirstOrDefault(button => button.Name == "inspect-position");

    private void OpenPositionMenu()
    {
        if (PositionButton is not { ContextMenu: { } menu } button) return;
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        button.Focus(NavigationMethod.Tab);
        menu.Open(button);
    }

    private async Task MovePanelAsync(string command, long generation, CancellationToken token)
    {
        // Let the owning CUI menu finish dismissal before removing its button from a window.
        await Dispatcher.UIThread.InvokeAsync(() => PositionButton?.ContextMenu?.Close(), DispatcherPriority.Loaded);
        if (!Visible || !Current(generation) || token.IsCancellationRequested) return;
        var position = command switch
        {
            "inspect.left" => DevToolsDockPosition.Left,
            "inspect.right" => DevToolsDockPosition.Right,
            "inspect.bottom" => DevToolsDockPosition.Bottom,
            "inspect.popOut" => DevToolsDockPosition.Undocked,
            _ => _layout.Position
        };
        if (command == "inspect.grow")
            _layout = _layout.Resize(_layout.SizeRatio > .5 ? .43 : .67);
        else if (position == _layout.Position) return;
        else if (position == DevToolsDockPosition.Undocked)
            PopOut();
        else
        {
            RestoreDock();
            _layout = _layout.Dock(position);
        }
        _guide.Clear();
        _frameChanged();
        await Dispatcher.UIThread.InvokeAsync(() => _window.UpdateLayout(), DispatcherPriority.Loaded);
        if (!Visible || !Current(generation)) return;
        // The page has reflowed. Keep the user's unapplied rule edit across
        // the fresh geometry capture when the same element is still selected.
        if (!Annotating)
        {
            var selector = Picked?.Selector;
            var property = _property.Text;
            var value = _value.Text;
            await CaptureAsync(token);
            if (!Visible || !Current(generation)) return;
            if (selector != null && Picked?.Selector == selector)
            {
                _property.Text = property;
                _value.Text = value;
            }
        }
        if (!_picking)
        {
            PositionButton?.Focus(NavigationMethod.Tab);
            if (_tab == "Inspector") RevealSelected(false);
        }
    }

    private void PopOut()
    {
        if (_root == null || _floating != null) return;
        var tool = new Window
        {
            Title = "Developer tools · Haven", Icon = _window.Icon,
            Width = Math.Clamp(_window.Bounds.Width * .72, 420, 1060),
            Height = Math.Clamp(_window.Bounds.Height * .72, 440, 740),
            MinWidth = 376, MinHeight = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (!_dock.RemoveChild(_root))
        {
            tool.Close();
            throw new InvalidOperationException("The inspector is no longer mounted in this window.");
        }
        _lastEdge = _layout.Position;
        _layout = _layout.Dock(DevToolsDockPosition.Undocked);
        _floating = tool;
        try
        {
            tool.Content = _root;
            tool.AddHandler(InputElement.KeyDownEvent, FloatingKey, RoutingStrategies.Tunnel);
            tool.Closed += FloatingClosed;
            tool.Show(_window);
        }
        catch
        {
            RestoreDock();
            throw;
        }
    }

    private void RestoreDock(bool alreadyClosed = false)
    {
        if (_floating is not { } tool) return;
        _floating = null;
        _layout = _layout.Dock(_lastEdge);
        tool.Closed -= FloatingClosed;
        tool.RemoveHandler(InputElement.KeyDownEvent, FloatingKey);
        tool.Content = null;
        if (_root != null) _dock.AddChild(_root);
        if (!alreadyClosed) tool.Close();
    }

    private void FloatingClosed(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _floating)) return;
        RestoreDock(alreadyClosed: true);
        if (!_closing) Hide();
    }

    private void FloatingKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _closing || !Visible) return;
        if (args.Key == Key.F12 && args.KeyModifiers == KeyModifiers.None)
        {
            args.Handled = true;
            Hide();
        }
        else if (args.Key == Key.Escape && CancelPicking()) args.Handled = true;
        else if (args.Key == Key.C && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            args.Handled = true;
            Observe(DispatchAsync("inspect.pick", null).AsTask());
        }
    }

    private void ReturnFromPick()
    {
        if (!Visible || _closing || _floating is not { IsVisible: false } tool || !_window.IsVisible) return;
        tool.ShowActivated = _window.IsActive;
        tool.Show(_window);
    }
}
#endif
