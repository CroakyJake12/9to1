using Avalonia;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesAuthoringControlGeometryTests
{
    private const string Target = "HUD/Target";
    private static readonly GodotAuthoringTheme Theme = new(new(0, 0, 0), new(0, 0, 0), new(1, 1, 1), new(1, 1, 1, .1));

    [Fact]
    public void Placement_uses_the_actual_intrinsic_size_instead_of_the_small_authored_rectangle()
    {
        var state = State() with { Nodes = State().Nodes.Select(node => node.Id == Target
            ? node with { Kind = GodotAuthoringNodeKind.Label, Text = "Intrinsic text", FontSize = 64 } : node).ToArray() };
        var authored = state.Nodes.Single(node => node.Id == Target);
        Assert.Equal(10, authored.Offsets.Right - authored.Offsets.Left);
        Assert.Equal(10, authored.Offsets.Bottom - authored.Offsets.Top);
        // A Label is a Control whose real text minimum can exceed its authored span.
        // The actual donor measurement, not the authored ten-pixel span, is authoritative.
        var applied = Applied(state, Layout(new(100, 50, 240, 80), new(240, 80)));

        Assert.True(GamesAuthoringControlGeometry.TryRead(state, applied, Target, out var geometry));
        Assert.NotNull(geometry);
        Assert.Equal(new Rect(100, 50, 240, 80), geometry.CanvasBounds);
        Assert.Equal(new GodotAuthoringVector(240, 80), geometry.LocalSize);
        Assert.Equal(new Point(200, 60), geometry.ToLocal(new(300, 110)));
        Assert.True(geometry.CanvasBounds.Contains(new Point(300, 110)));
    }

    [Theory]
    [InlineData("scene")]
    [InlineData("sequence")]
    [InlineData("revision")]
    [InlineData("view")]
    [InlineData("pending")]
    public void Identical_geometry_from_a_different_applied_state_cannot_admit_placement(string changed)
    {
        var state = State();
        GodotAuthoringAppliedLayout? applied = Applied(state, Layout(new(100, 50, 240, 80), new(240, 80)));
        Assert.True(GamesAuthoringControlGeometry.TryRead(state, applied, Target, out _));
        switch (changed)
        {
            case "scene": applied = applied with { SceneId = "another_scene" }; break;
            case "sequence": applied = applied with { Sequence = applied.Sequence + 1 }; break;
            case "revision": applied = applied with { Revision = applied.Revision + 1 }; break;
            case "view": state = state with { View = GodotAuthoringView.TwoD }; break;
            case "pending": applied = null; break;
        }
        Assert.False(GamesAuthoringControlGeometry.TryRead(state, applied, Target, out var geometry));
        Assert.Null(geometry);
    }

    [Theory]
    [InlineData(2, .5)]
    [InlineData(.25, 3)]
    public void Inherited_axis_scale_is_removed_before_converting_a_canvas_drop_to_source_offsets(double scaleX, double scaleY)
    {
        var state = State();
        var localSize = new GodotAuthoringVector(200, 100);
        var canvas = new Rect(80, 40, localSize.X * scaleX, localSize.Y * scaleY);
        var applied = Applied(state, Layout(canvas, localSize));

        Assert.True(GamesAuthoringControlGeometry.TryRead(state, applied, Target, out var geometry));
        Assert.Equal(localSize, geometry!.LocalSize);
        Assert.Equal(new Point(0, 0), geometry.ToLocal(canvas.TopLeft));
        Assert.Equal(new Point(50, 75), geometry.ToLocal(new(80 + 50 * scaleX, 40 + 75 * scaleY)));
        Assert.Equal(new Point(200, 100), geometry.ToLocal(canvas.BottomRight));
    }

    [Theory]
    [InlineData("rotated")]
    [InlineData("skewed")]
    [InlineData("reflected-x")]
    [InlineData("reflected-y")]
    [InlineData("read-only")]
    [InlineData("hidden")]
    [InlineData("non-control")]
    [InlineData("missing-size")]
    public void Geometry_that_cannot_support_upright_editable_placement_is_rejected(string reason)
    {
        var state = State();
        var entry = Layout(new(0, 0, 100, 50), new(100, 50));
        switch (reason)
        {
            case "rotated": entry = entry with { Corners = [new(10, 10), new(110, 20), new(105, 70), new(5, 60)] }; break;
            case "skewed": entry = entry with { Corners = [new(0, 0), new(100, 0), new(120, 50), new(20, 50)] }; break;
            case "reflected-x": entry = entry with { Corners = [new(100, 0), new(0, 0), new(0, 50), new(100, 50)] }; break;
            case "reflected-y": entry = entry with { Corners = [new(0, 50), new(100, 50), new(100, 0), new(0, 0)] }; break;
            case "read-only": state = state with { Nodes = state.Nodes.Select(node => node with { Editable = false }).ToArray() }; break;
            case "hidden": entry = entry with { Visible = false }; break;
            case "non-control": state = state with { Nodes = state.Nodes.Select(node => node with { Kind = GodotAuthoringNodeKind.Node2D }).ToArray() }; break;
            case "missing-size": entry = entry with { Size = null }; break;
        }
        Assert.False(GamesAuthoringControlGeometry.TryRead(state, Applied(state, entry), Target, out var geometry));
        Assert.Null(geometry);
    }

    [Fact]
    public void A_tall_narrow_skew_cannot_borrow_its_long_axis_tolerance_to_admit_the_wrong_drop_rectangle()
    {
        var state = State() with { Nodes =
            [new("HUD", null, GodotAuthoringNodeKind.Node2D) { Editable = true, Transform = new(1, 0, .0001, 1000, 0, 0) },
             new(Target, "HUD", GodotAuthoringNodeKind.Control) { Editable = true, Offsets = new(0, 0, 1, 1_000_000) }] };
        // Every individual source component and measured corner is within its bound.
        // A shared max-axis tolerance used to accept this hundred-pixel horizontal
        // shear as a one-pixel-wide upright rectangle because its height is one billion.
        var entry = new GodotAuthoringLayoutNode(Target,
            [new(0, 0), new(1, 0), new(101, 1_000_000_000), new(100, 1_000_000_000)],
            true, new(0, 0), new(1, 1_000_000));
        Assert.False(GamesAuthoringControlGeometry.TryRead(state, Applied(state, entry), Target, out var geometry));
        Assert.Null(geometry);
    }

    [Fact]
    public void A_matching_envelope_cannot_supply_another_nodes_placement_geometry()
    {
        var state = State();
        var applied = Applied(state, Layout(new(100, 50, 240, 80), new(240, 80)) with { Id = "HUD" });
        Assert.False(GamesAuthoringControlGeometry.TryRead(state, applied, Target, out var geometry));
        Assert.Null(geometry);
        Assert.False(GamesAuthoringControlGeometry.TryRead(state, Applied(state, Layout(new(0, 0, 100, 50), new(100, 50))), "missing", out geometry));
        Assert.Null(geometry);
    }

    private static GodotAuthoringState State() => new("scene_geometry", 17, 9, GodotAuthoringView.Ui,
        new(640, 360), Target, GodotAuthoringTool.Select,
        [new("HUD", null, GodotAuthoringNodeKind.Control) { Editable = true, Offsets = new(0, 0, 640, 360) },
         new(Target, "HUD", GodotAuthoringNodeKind.Control) { Editable = true, Offsets = new(0, 0, 10, 10) }], Theme);

    private static GodotAuthoringAppliedLayout Applied(GodotAuthoringState state, GodotAuthoringLayoutNode entry) =>
        new(state.SceneId, state.Sequence, state.Revision, [entry]);

    private static GodotAuthoringLayoutNode Layout(Rect bounds, GodotAuthoringVector size) => new(Target,
        [new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Top), new(bounds.Right, bounds.Bottom), new(bounds.Left, bounds.Bottom)],
        true, new(bounds.X, bounds.Y), size);
}
