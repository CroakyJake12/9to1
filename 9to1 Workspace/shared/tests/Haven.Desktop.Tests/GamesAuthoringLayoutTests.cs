using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Narrow_manage_game_keeps_contents_actions_inside_the_visible_header()
    {
        using var rig = EmptySceneCreationRig();
        await using var host = new Mounted(rig, 530);
        await OpenEmptySceneProjectAsync(host, rig);
        await host.Act("contents");
        host.Refresh();

        var header = host.Get<Control>("auto-370");
        var title = host.Get<Control>("contents-heading");
        var titleEdge = title.TranslatePoint(new Point(0, title.Bounds.Height), header)!.Value;
        foreach (var id in new[] { "contents-view-grid", "contents-view-list", "contents-create-level",
                     "contents-add", "contents-import", "assets-refresh-destination" })
        {
            var action = host.Get<Button>(id);
            Assert.True(action.IsEffectivelyVisible);
            var origin = action.TranslatePoint(default(Point), header)!.Value;
            Assert.True(origin.Y >= titleEdge.Y - .5, id);
            Assert.InRange(origin.X, -.5, header.Bounds.Width - action.Bounds.Width + .5);
            Assert.InRange(origin.Y, -.5, header.Bounds.Height - action.Bounds.Height + .5);
        }
    }

    [AvaloniaFact]
    public async Task Narrow_manage_game_add_dialog_keeps_real_creation_actions_reachable()
    {
        using var rig = EmptySceneCreationRig();
        await using var host = new Mounted(rig, 395);
        await OpenEmptySceneProjectAsync(host, rig);
        await host.Act("contents");
        await host.Act("contents-add");
        host.Refresh();

        var layer = host.Get<Control>("contents-create-layer");
        var dialog = host.Get<Control>("contents-create-dialog");
        Assert.True(dialog.IsEffectivelyVisible);
        Assert.InRange(dialog.Bounds.Width, 200, layer.Bounds.Width - 20);
        foreach (var id in new[] { "contents-create-close", "new-folder", "new-scene-from-contents",
                     "new-interface-from-contents", "new-script", "new-material", "contents-import-files" })
        {
            var action = host.Get<Button>(id);
            Assert.True(action.IsEffectivelyVisible);
            var start = action.TranslatePoint(default(Point), layer)!.Value;
            Assert.InRange(start.X, 0, layer.Bounds.Width - action.Bounds.Width + .5);
        }
        await ClickUiButtonAsync(host, host.Get<Button>("contents-create-close"));
        Assert.False(host.Page.IsContentsCreateOpen);
    }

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

    [AvaloniaTheory]
    [InlineData(720, 720)]
    [InlineData(849, 720)]
    public async Task A_short_narrow_window_keeps_the_viewport_larger_than_the_panels(int width, int height)
    {
        using var rig = new Rig();
        var disk = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, width, height: height);
        await host.Open(rig); await host.Select("Player");
        Assert.Equal(width, host.Page.Bounds.Width);
        Assert.Equal(height, host.Page.Bounds.Height);

        var hierarchyList = host.Get<ListBox>("authoring-nodes");
        var viewport = host.Viewport;
        var inspector = host.Get<TextBlock>("entity-name");
        Assert.True(hierarchyList.IsEffectivelyVisible);
        Assert.True(viewport.IsEffectivelyVisible);
        Assert.True(inspector.IsEffectivelyVisible);

        // The three panes still share one stacked editor surface.
        var pane = viewport.GetVisualAncestors().OfType<Control>().First(ancestor =>
            hierarchyList.GetVisualAncestors().Contains(ancestor) && inspector.GetVisualAncestors().Contains(ancestor));
        Control Cell(Control child, string name) => child.GetVisualAncestors().OfType<Control>()
            .First(ancestor => ancestor.Name == "games-" + name);
        var viewportCell = Cell(viewport, "auto-185");
        var hierarchyPane = Cell(hierarchyList, "auto-166");
        var inspectorPane = Cell(inspector, "auto-216");
        Rect BoundsInPane(Control control)
        {
            var origin = control.TranslatePoint(default(Point), pane)
                ?? throw new InvalidOperationException("All authoring panes must remain in the same native CUI layout.");
            return new Rect(origin, control.Bounds.Size);
        }

        var view = BoundsInPane(viewportCell);
        var tree = BoundsInPane(hierarchyPane);
        var details = BoundsInPane(inspectorPane);
        Assert.True(view.Bottom <= tree.Top + .5, $"The viewport overlaps the hierarchy: {view} / {tree}.");
        Assert.True(tree.Bottom <= details.Top + .5, $"The hierarchy overlaps the inspector: {tree} / {details}.");

        // The stacked rows must never consume the whole editor: the inspector ends
        // at the editor edge and the viewport keeps the largest, truly usable area.
        Assert.True(details.Bottom <= pane.Bounds.Height + .5,
            $"The stacked panes overflow the {pane.Bounds.Height:0} px editor: {details}.");
        Assert.True(BoundsInPane(hierarchyList).Bottom <= tree.Bottom + .5,
            "The hierarchy list is clipped by its own pane instead of scrolling inside it.");
        Assert.True(view.Height > 100, $"The viewport collapsed to {view.Height:0} px.");
        Assert.True(view.Height > tree.Height, $"The viewport {view.Height:0} px does not lead the hierarchy {tree.Height:0} px.");
        Assert.True(view.Height > details.Height, $"The viewport {view.Height:0} px does not lead the inspector {details.Height:0} px.");
        Assert.True(view.Height >= pane.Bounds.Height * .35,
            $"The viewport {view.Height:0} px is not a working share of the {pane.Bounds.Height:0} px editor.");

        // Hiding a pane must hand its row back to the viewport rather than leaving an
        // empty band under it, and the remaining inspector still ends at the edge.
        await host.Act("toggle-outliner");
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Control>(),
            control => control.Name == "games-authoring-nodes");
        var collapsed = BoundsInPane(viewportCell);
        Assert.True(collapsed.Height > view.Height + 40,
            $"The viewport only grew from {view.Height:0} px to {collapsed.Height:0} px when the hierarchy closed.");
        Assert.True(BoundsInPane(inspectorPane).Bottom <= pane.Bounds.Height + .5,
            "The inspector overflowed the editor once the hierarchy closed.");
        Assert.Equal(disk, File.ReadAllBytes(rig.Scene));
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
