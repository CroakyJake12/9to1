using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Write;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

/// <summary>
/// Single-row Atlas toolbar (s8.B.b.iii.1): Insert/Pen at the left, shared
/// formatting controls, More + Views at the right in their own cell. The
/// former ribbon tabs and QuickBar are removed.
/// </summary>
public sealed class WriteRibbonLayoutTests
{
    [AvaloniaFact]
    public void Write_toolbar_is_single_row_with_insert_pen_formatting_and_views()
    {
        using var scene = new WordWriteHavenScene();
        scene.SetDocument(NotesDocument.Create("Structured document"), 0, 1);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 850, Content = host };
        try
        {
            window.Show();
            window.UpdateLayout();

            Assert.Equal(new HavenElement[] { scene.Header, scene.Ribbon }, scene.Chrome.Children);
            Assert.Equal(new HavenElement[] { scene.Chrome, scene.Scroller, scene.StatusBar }, scene.Root.Children);
            // Style and Link are Select/Input controls, not buttons: match by
            // element name across the ribbon subtree.
            var names = scene.RibbonContent.DescendantsAndSelf().Select(element => element.Name).ToList();
            Assert.Contains("Write.Toolbar.Insert", names);
            Assert.Contains("Write.Home.Style", names);
            Assert.Contains("Write.Home.Bold", names);
            Assert.Contains("Write.Home.Link", names);
            Assert.DoesNotContain(scene.Root.DescendantsAndSelf(), element => element.Name?.StartsWith("Write.Tab.", StringComparison.Ordinal) == true);
            Assert.True(scene.ViewsButton.Bounds.Right <= scene.Ribbon.Bounds.Right + .01);
            Assert.True(scene.MoreButton.Bounds.Right <= scene.Ribbon.Bounds.Right + .01);
            Assert.True(scene.Ribbon.Bounds.Bottom <= scene.Scroller.Bounds.Y + 0.1);
            Assert.True(scene.DocumentSurface.Bounds.Width > 700);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Write_status_bar_zoom_controls_do_not_overlap_and_ribbon_wrap_is_not_clipped()
    {
        using var scene = new WordWriteHavenScene();
        scene.SetDocument(NotesDocument.Create("Structured document"), 0, 1);
        var host = new HavenSceneControl { Root = scene.Root };
        // Narrow enough that the toolbar must wrap onto a second row.
        var window = new Window { Width = 1100, Height = 850, Content = host };
        try
        {
            window.Show();
            window.UpdateLayout();

            // Zoom percentage, zoom-in and the Zoom options menu occupy
            // separate status-bar cells and never overlap each other.
            Assert.True(scene.ZoomMenuButton.Bounds.Left >= scene.StatusZoomInButton.Bounds.Right - .01);
            Assert.True(scene.StatusZoomInButton.Bounds.Left >= scene.ZoomStatusText.Bounds.Right - .01);
            Assert.True(scene.ZoomMenuButton.Bounds.Right <= scene.StatusBar.Bounds.Right + .01);

            // Wrapped toolbar rows stay inside the ribbon content bounds
            // instead of being clipped by a scroll viewport.
            foreach (var button in scene.RibbonContent.DescendantsAndSelf().OfType<HavenButton>())
            {
                Assert.True(button.Bounds.Bottom <= scene.RibbonContent.Bounds.Bottom + .01,
                    $"{button.Name} bottom {button.Bounds.Bottom} exceeds ribbon content bottom {scene.RibbonContent.Bounds.Bottom}");
                Assert.True(button.Bounds.Right <= scene.RibbonContent.Bounds.Right + .01,
                    $"{button.Name} right {button.Bounds.Right} exceeds ribbon content right {scene.RibbonContent.Bounds.Right}");
            }
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }
}
