using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesSceneTreePopupTests
{
    private static (Window Window, Grid Dock, Border Host, Border Header, Border Anchor) Build()
    {
        var header = new Border { Height = 28 };
        var rows = new RowDefinitions();
        rows.Add(new RowDefinition(GridLength.Auto));
        rows.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        var host = new Border
        {
            Name = "games-scene-tree-panel",
            Child = new Grid { RowDefinitions = rows, Children = { header } }
        };
        var dock = new Grid { Width = 248, Height = 600 };
        dock.Children.Add(host);
        var anchor = new Border
        {
            Width = 900, Height = 600,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var surface = new Grid();
        surface.Children.Add(dock);
        surface.Children.Add(anchor);
        var window = new Window { Width = 1200, Height = 900, Content = surface };
        window.Show();
        window.UpdateLayout();
        return (window, dock, host, header, anchor);
    }

    [AvaloniaFact]
    public void Showing_hosts_the_same_authored_tree_and_dismissing_restores_its_cell()
    {
        var (window, dock, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("left", 240, pinned: false);

        // The SAME authored host is hosted, never a copy, so its list, search and add
        // handlers stay attached to the one control.
        Assert.True(popup.IsOpen);
        Assert.DoesNotContain(host, dock.Children);
        Assert.NotSame(dock, host.Parent);
        Assert.Same(host, ((Border)host.Parent!).Child);

        popup.Dismiss();
        Assert.False(popup.IsOpen);
        Assert.Same(dock, host.Parent);
        Assert.Contains(host, dock.Children);
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_dismisses_an_unpinned_tree_but_keeps_a_pinned_one()
    {
        var (window, _, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("right", 240, pinned: false);
        var frame = (Border)host.Parent!;
        frame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(popup.IsOpen);

        using var pinned = new GamesSceneTreePopup(host, header, anchor, () => true, _ => { });
        pinned.Show("right", 240, pinned: true);
        var pinnedFrame = (Border)host.Parent!;
        pinnedFrame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.True(pinned.IsOpen);
        pinned.Dismiss();
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_in_the_owning_window_is_outside_and_every_popup_control_is_inside()
    {
        var (window, _, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("left", 240, pinned: false);
        // The owning window's own controls are never covered by the real popup surface.
        Assert.True(popup.IsOutside(anchor));
        Assert.False(popup.IsOutside(host));
        Assert.False(popup.IsOutside(null));
        popup.Dismiss();
        window.Close();
    }
}
