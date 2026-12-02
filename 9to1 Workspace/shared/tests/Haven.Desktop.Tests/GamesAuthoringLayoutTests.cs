using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaTheory]
    [InlineData(849, true)]
    [InlineData(850, false)]
    [InlineData(900, false)]
    public async Task Resizing_then_using_authoring_tools_keeps_the_same_actual_pane_arrangement(int width, bool narrow)
    {
        using var rig = new Rig();
        var disk = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig); await host.Select("Player");
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(host.Page));

        // Reach the target size through the real SizeChanged/Layout path. Toolbar
        // actions below subsequently exercise Present on the very same CUI page.
        window.Width = width; host.Refresh();
        Assert.Equal(width, host.Page.Bounds.Width);
        var hierarchy = host.Get<ListBox>("authoring-nodes");
        var viewport = host.Viewport;
        var inspector = host.Get<TextBlock>("entity-name");
        Assert.True(hierarchy.IsEffectivelyVisible);
        Assert.True(viewport.IsEffectivelyVisible);
        Assert.True(inspector.IsEffectivelyVisible);
        var pane = viewport.GetVisualAncestors().OfType<Control>().First(ancestor =>
            hierarchy.GetVisualAncestors().Contains(ancestor) && inspector.GetVisualAncestors().Contains(ancestor));

        Rect BoundsInPane(Control control)
        {
            var origin = control.TranslatePoint(default(Point), pane)
                ?? throw new InvalidOperationException("All authoring panes must remain in the same native CUI layout.");
            return new Rect(origin, control.Bounds.Size);
        }
        (Rect Hierarchy, Rect Viewport, Rect Inspector) Arrangement() =>
            (BoundsInPane(hierarchy), BoundsInPane(viewport), BoundsInPane(inspector));

        var baseline = Arrangement();
        Assert.True(baseline.Hierarchy.Width > 0 && baseline.Hierarchy.Height > 0);
        Assert.True(baseline.Viewport.Width > 0 && baseline.Viewport.Height > 0);
        Assert.True(baseline.Inspector.Width > 0 && baseline.Inspector.Height > 0);
        if (narrow)
        {
            Assert.True(baseline.Viewport.Bottom <= baseline.Hierarchy.Top);
            Assert.True(baseline.Hierarchy.Bottom <= baseline.Inspector.Top);
        }
        else
        {
            Assert.True(baseline.Hierarchy.Right <= baseline.Viewport.Left);
            Assert.True(baseline.Viewport.Right <= baseline.Inspector.Left);
        }

        foreach (var tool in new[] { GamesSceneTool.Move, GamesSceneTool.Select })
        {
            await ClickUiButtonAsync(host, host.Get<Button>(tool == GamesSceneTool.Move ? "tool-move" : "tool-select"));
            Assert.Equal(tool, viewport.Tool);
            // BringIntoView may scroll the outer page while clicking. Measure in
            // the common pane so genuine reflow, rather than scrolling, is tested.
            Assert.Equal(baseline, Arrangement());
            Assert.Equal("Player", viewport.SelectedPath);
            Assert.False(host.Page.HasDirtySource);
            Assert.Equal(disk, File.ReadAllBytes(rig.Scene));
        }
    }

    [AvaloniaFact]
    public async Task Maximising_the_viewport_hides_the_panels_then_restores_them()
    {
        using var rig = new Rig();
        var disk = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig); await host.Select("Player");
        var hierarchy = host.Get<ListBox>("authoring-nodes");
        var inspector = host.Get<TextBlock>("entity-name");
        var viewport = host.Viewport;
        var width = viewport.Bounds.Width;

        await host.Act("viewport-maximise");
        var maximised = (bool)typeof(GamesWorkspacePage)
            .GetField("_maximisedViewport", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(host.Page)!;
        Assert.True(maximised, "The maximise action did not switch the editor state.");
        // A collapsed CUI container removes its children from the materialized tree;
        // the viewport is the only authoring pane left and it takes the full width.
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Control>(),
            control => control.Name is "games-authoring-nodes" or "games-entity-name");
        viewport = host.Viewport;
        Assert.True(viewport.IsVisible);
        Assert.True(viewport.Bounds.Width > width);
        Assert.Contains("maximised", host.Page.GetVisualDescendants().OfType<TextBlock>()
            .Single(control => control.Name == "games-status").Text);

        // The same toolbar action restores the exact panels.
        await host.Act("viewport-maximise");
        hierarchy = host.Get<ListBox>("authoring-nodes");
        inspector = host.Get<TextBlock>("entity-name");
        viewport = host.Viewport;
        Assert.True(hierarchy.IsVisible);
        Assert.True(inspector.IsVisible);
        Assert.Equal(width, viewport.Bounds.Width);
        Assert.Equal(disk, File.ReadAllBytes(rig.Scene));
    }
}
