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
            var names = scene.RibbonContent.DescendantsAndSelf().OfType<HavenButton>().Select(button => button.Name).ToList();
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
}
