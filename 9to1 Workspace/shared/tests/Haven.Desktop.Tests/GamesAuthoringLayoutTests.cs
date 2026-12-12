using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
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
        // Resize edits UI element bounds. It belongs to UI authoring, not a 3D scene.
        Assert.DoesNotContain(host.Page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "games-tool-resize" && button.IsEffectivelyVisible);
        Assert.True(host.Get<Button>("tool-pan").IsEffectivelyVisible);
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
            // Laptop-width scenes keep the viewport above the Scene Tree and
            // the properties inspector, which share one taller row rather than
            // adding a second full-width band under the viewport.
            Assert.True(baseline.Viewport.Bottom <= baseline.Hierarchy.Top,
                "The viewport does not lead the stacked panes: " + baseline);
            Assert.True(baseline.Hierarchy.Right <= baseline.Inspector.Left,
                "The Scene Tree and the inspector no longer share one row: " + baseline);
        }
        else
        {
            Assert.True(baseline.Hierarchy.Right <= baseline.Viewport.Left);
            Assert.True(baseline.Viewport.Right <= baseline.Inspector.Left);
        }

        foreach (var tool in new[] { GamesSceneTool.Move, GamesSceneTool.Pan, GamesSceneTool.Select })
        {
            await ClickUiButtonAsync(host, host.Get<Button>(tool switch
            {
                GamesSceneTool.Move => "tool-move",
                GamesSceneTool.Pan => "tool-pan",
                _ => "tool-select"
            }));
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
    public async Task Clicking_Pan_then_dragging_blank_scene_space_moves_the_camera_without_selecting()
    {
        using var rig = new Rig();
        var disk = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig); await host.Select("Player");
        var viewport = host.Viewport;
        Assert.Equal("Player", viewport.SelectedPath);

        await ClickUiButtonAsync(host, host.Get<Button>("tool-pan"));
        Assert.Equal(GamesSceneTool.Pan, viewport.Tool);

        // Press somewhere the scene does not cover, so the same gesture with
        // the Select tool would clear the selection instead of moving.
        var drawn = new List<Point>();
        foreach (var node in viewport.Nodes)
            if (viewport.TryGetNodeScreenPoint(node.NodePath, out var shown)) drawn.Add(shown);
        // Genuinely blank means not covered by an overlay either: the deepest
        // hit-tested visual at the probe must be the viewport itself, so no
        // toolbar, pill, strip or footer owns the press (Games V3.1 §5).
        var window = UiWindow(host);
        Point? blank = null;
        for (var y = 46d; y < viewport.Bounds.Height - 78 && blank is null; y += 24)
            for (var x = 14d; x < viewport.Bounds.Width - 14; x += 24)
            {
                var probe = new Point(x, y);
                if (drawn.Any(p => new Vector(p.X - probe.X, p.Y - probe.Y).Length < 30)) continue;
                if (viewport.HitTestNode(probe) is not null) continue;
                var windowPoint = viewport.TranslatePoint(probe, window)!.Value;
                if (window.InputHitTest(windowPoint) as Visual is GamesSceneViewport)
                { blank = probe; break; }
            }
        Assert.True(blank.HasValue, "The viewport offers no blank pointer area to pan from.");
        Assert.True(viewport.TryGetNodeScreenPoint("Player", out var before));

        var start = viewport.TranslatePoint(blank.Value, window)!.Value;
        var end = start + new Vector(36, 20);
        window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end); window.MouseUp(end, MouseButton.Left);
        host.Refresh();

        Assert.Equal("Player", viewport.SelectedPath);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(disk, File.ReadAllBytes(rig.Scene));
        Assert.True(viewport.TryGetNodeScreenPoint("Player", out var after));
        Assert.NotEqual(before, after);
    }

    [AvaloniaTheory]
    [InlineData(690, 720)]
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
        var viewportCell = Cell(viewport, "scene-viewport-frame");
        var hierarchyPane = Cell(hierarchyList, "scene-tree-panel");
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
        if (width >= 700)
        {
            // At laptop widths the viewport spans the row and the Scene Tree
            // and inspector share the taller row beneath it side by side.
            Assert.True(tree.Right <= details.Left + .5, $"The Scene Tree overlaps the inspector: {tree} / {details}.");
            Assert.True(Math.Abs(tree.Top - details.Top) <= .5, $"The panes no longer share one row: {tree} / {details}.");
        }
        else
        {
            Assert.True(tree.Bottom <= details.Top + .5, $"The hierarchy overlaps the inspector: {tree} / {details}.");
        }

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

    [AvaloniaFact]
    public async Task Hierarchy_rows_show_type_icons_and_a_quiet_type_label()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig); await host.Select("Player");
        host.Refresh();
        var hierarchy = host.Get<ListBox>("authoring-nodes");
        // Each visible authored row carries a real type icon and a separate
        // type label, rather than one undifferentiated string.
        var icons = hierarchy.GetVisualDescendants().OfType<Image>()
            .Where(image => image.Source is not null).ToArray();
        Assert.NotEmpty(icons);
        var labels = hierarchy.GetVisualDescendants().OfType<TextBlock>()
            .Select(text => text.Text).ToArray();
        Assert.Contains("Player", labels);
        Assert.Contains("Entity (3D)", labels);
    }

    [AvaloniaFact]
    public async Task Strip_slot_labels_trim_with_ellipsis_instead_of_clipping_mid_word()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig); await host.Select("Player");
        var pinned = (System.Collections.Generic.List<string>)host.Field("_contentsPinned")!;
        pinned.Clear();
        pinned.Add("level.tscn");
        typeof(GamesWorkspacePage)
            .GetMethod("PresentContentsStrip", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(host.Page, null);
        host.Refresh();
        var slot = host.Get<Button>("strip-slot-0");
        var label = Assert.IsType<TextBlock>(slot.Content);
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        Assert.Equal(TextWrapping.NoWrap, label.TextWrapping);
        Assert.Contains("level.tscn", label.Text);
        Assert.Contains("★", label.Text);
    }
}
