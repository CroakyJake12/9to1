using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;

namespace Haven.Desktop.Tests;

/// <summary>
/// Owner report 30 November 2026: the running shell rail renders without the Apps,
/// Actions, model or notification controls (HUD geometry/behaviour wrong, model picker
/// absent). These tests pin the arranged geometry of the final taskbar scene so a
/// child that collapses to zero size or is pushed outside the viewport fails here
/// before it can reach the desktop again.
/// </summary>
public sealed class RailFinalSceneGeometryTests
{
    [AvaloniaFact]
    public void Standard_rail_arranges_every_visible_control_inside_the_viewport()
    {
        var scene = new TopRailFinalScene();
        TaskbarShelfLayout.Apply(scene, TaskbarShelfState.Standard);
        scene.SetTabs(
        [
            new TopRailTab("tab-home", "Home", IconKey: "home", IsSelected: true, IsCloseable: false),
            new TopRailTab("tab-chat", "Chat", IconKey: "message", IsSelected: false, IsCloseable: true)
        ]);
        scene.SetModelSummary("qwen-local", 60);
        scene.SetNotificationCount(2);

        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1440, Height = 68, Content = host };
        try
        {
            window.Show();
            window.UpdateLayout();

            var failures = new List<string>();
            void Check(string label, HavenElement element, double minWidth, double minHeight)
            {
                var b = element.Bounds;
                var d = element.DesiredSize;
                if (!element.IsIncluded) failures.Add($"{label}: excluded from render");
                if (d.Width < minWidth || d.Height < minHeight)
                    failures.Add($"{label}: desired {d.Width:F1}x{d.Height:F1} below {minWidth}x{minHeight}");
                if (b.Right > 1440.5)
                    failures.Add($"{label}: right edge {b.Right:F1} outside 1440 viewport");
            }

            Check("Root", scene.Root, 1200, 40);
            Check("Go", scene.LogoButton, 60, 40);
            Check("Apps", scene.AppsButton, 60, 40);
            Check("Actions", scene.ActionsButton, 60, 40);
            Check("Model", scene.ModelButton, 60, 40);
            Check("Notifications", scene.NotificationsButton, 20, 40);
            Check("Search", scene.SearchButton, 20, 40);

            Assert.True(failures.Count == 0, "Rail geometry failures:\n" + string.Join("\n", failures));
        }
        finally
        {
            window.Content = null;
        }
    }
}
