using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesSceneTreePopupTests
{
    [Theory]
    [InlineData(800, 286, false)]
    [InlineData(800, 286, true)]
    [InlineData(270, 125, true)]
    public void Includes_the_shadow_in_the_popup_bounds(double width, double height, bool right)
    {
        var shadow = new Thickness(24);
        var box = GamesSceneTreePopup.ResolvePlacement(width, height, 248, shadow, right);
        Assert.InRange(box.X, 10, width);
        Assert.InRange(box.Right + shadow.Left + shadow.Right, box.X, width - 10);
        Assert.InRange(box.Bottom + shadow.Top + shadow.Bottom, box.Y, height - 10);
    }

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
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        // The headless window applies its template on the first rendered frame. Without
        // that frame no VisualLayerManager exists and a real popup surface cannot open.
        window.CaptureRenderedFrame()?.Dispose();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (window, dock, host, header, anchor);
    }

    private static void Press(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(6, 6), window)
            ?? throw new InvalidOperationException("The test control is not in the test window. target="
                + target.GetType().Name + ", parent=" + target.Parent?.GetType().Name
                + ", root=" + target.GetVisualAncestors().LastOrDefault()?.GetType().Name
                + ", windowRoot=" + window.GetVisualAncestors().LastOrDefault()?.GetType().Name);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void A_failed_native_open_latches_and_leaves_the_host_docked()
    {
        // Regression: over the embedded engine child the native popup surface
        // can refuse to open. The host must stay in its dock cell (usable
        // docked tree) instead of being stranded inside the popup frame.
        var (window, dock, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        typeof(GamesSceneTreePopup)
            .GetField("_openFailed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(popup, true);

        popup.Show("left", 240);

        Assert.True(popup.OpenFailed);
        Assert.False(popup.IsOpen);
        Assert.Same(dock, host.Parent);
        Assert.Contains(host, dock.Children);
        window.Close();
    }

    [AvaloniaFact]
    public void Showing_hosts_the_same_authored_tree_and_dismissing_restores_its_cell()
    {
        var (window, dock, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("left", 240);

        // The SAME authored host is hosted, never a copy, so its list, search and add
        // handlers stay attached to the one control.
        Assert.True(popup.IsOpen);
        Assert.Same(host, popup.Host);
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
    public void Switching_away_hides_a_pinned_tree_without_rewriting_its_preference()
    {
        var (window, dock, host, header, anchor) = Build();
        var dismissals = 0;
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => true, _ => { },
            dismissed: () => dismissals++);
        popup.Show("right", 240);
        Assert.True(popup.IsOpen);
        anchor.IsVisible = false;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsOpen);
        Assert.Contains(host, dock.Children);
        Assert.Equal(0, dismissals);
        anchor.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsOpen);
        Assert.Same(host, popup.Host);
        var surface = (Grid)window.Content!;
        surface.Children.Remove(anchor);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsOpen);
        surface.Children.Add(anchor);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsOpen);
        Assert.Equal(0, dismissals);
        popup.Dismiss();
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_dismisses_and_reports_an_unpinned_tree_but_keeps_a_pinned_one()
    {
        var (window, _, host, header, anchor) = Build();
        var dismissed = 0;
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { },
            dismissed: () => dismissed++);
        popup.Show("right", 240);
        var frame = (Border)host.Parent!;
        frame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(popup.IsOpen);
        Assert.Equal(1, dismissed);

        var pinnedDismissals = 0;
        using var pinned = new GamesSceneTreePopup(host, header, anchor, () => true, _ => { },
            dismissed: () => pinnedDismissals++);
        pinned.Show("right", 240);
        var pinnedFrame = (Border)host.Parent!;
        pinnedFrame.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.True(pinned.IsOpen);
        Assert.Equal(0, pinnedDismissals);
        pinned.Dismiss();
        // The page's own close must not tell it that the owner dismissed the tree.
        Assert.Equal(0, pinnedDismissals);
        window.Close();
    }

    [AvaloniaFact]
    public void The_scene_tree_launcher_toggle_is_never_treated_as_an_outside_dismissal()
    {
        var (window, _, host, header, anchor) = Build();
        var toggle = new Button { Content = "Scene Tree" };
        ((Grid)window.Content!).Children.Add(toggle);
        var dismissed = 0;
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { },
            toggle: toggle, dismissed: () => dismissed++);
        popup.Show("left", 240);

        Press(window, toggle);
        Assert.True(popup.IsOpen);
        Assert.Equal(0, dismissed);
        popup.Dismiss();
        window.Close();
    }

    [AvaloniaFact]
    public void A_cui_cell_that_is_a_border_restores_the_same_host_and_reopens_cleanly()
    {
        // The real page mounts the authored tree in a CUI cell, which is a Border, not a Panel.
        // Detaching only panels left the host in the cell's visual collection, and assigning
        // it to the popup surface then threw "The Control already has a parent".
        var header = new Border { Height = 28 };
        var host = new Border
        {
            Name = "games-scene-tree-panel",
            Child = new Grid { Children = { header } }
        };
        var cell = new Border { Child = host };
        var anchor = new Border
        {
            Width = 900, Height = 600,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var window = new Window
        {
            Width = 1200, Height = 900,
            Content = new Grid { Children = { cell, anchor } }
        };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("left", 240);
        Assert.Same(host, popup.Host);
        Assert.Null(cell.Child);

        popup.Dismiss();
        Assert.Same(cell, host.Parent);
        Assert.Same(host, cell.Child);

        // Reopening after the cell restored the host must not leave a stale visual parent
        // from the previous popup, and the same authored host is carried again.
        popup.Show("left", 240);
        Assert.Same(host, popup.Host);
        Assert.Null(cell.Child);
        popup.Dismiss();
        Assert.Same(host, cell.Child);
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_in_the_owning_window_is_outside_and_every_popup_control_is_inside()
    {
        var (window, _, host, header, anchor) = Build();
        using var popup = new GamesSceneTreePopup(host, header, anchor, () => false, _ => { });
        popup.Show("left", 240);
        // The owning window's own controls are never covered by the real popup surface.
        Assert.True(popup.IsOutside(anchor));
        Assert.False(popup.IsOutside(host));
        Assert.False(popup.IsOutside(null));
        popup.Dismiss();
        window.Close();
    }
}
