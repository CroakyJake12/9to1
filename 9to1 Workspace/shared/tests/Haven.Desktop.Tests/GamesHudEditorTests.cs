using System.Numerics;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesHudEditorTests
{
    private const string Stretch = "[gd_scene format=3]\r\n" +
        "[node name=\"Root\" type=\"Node\"]\r\n" +
        "[node name=\"Label\" type=\"Label\" parent=\".\"] ; keep header\r\n" +
        "anchor_left = 0.000\r\nanchor_right = 1.000\r\n" +
        "offset_left = 10.00 ; keep comment\r\noffset_top = 8.00\r\n" +
        "offset_right = -20.00\r\noffset_bottom = 58.00\r\n" +
        "text = \"Before\"\r\nmetadata/unchanged = {\"opaque\": [1, 2, 3]}\r\n";

    private static GodotSceneDocument Parse(string source, string scene = "scenes/hud.tscn", string? project = null) =>
        GodotSceneDocument.Parse(project ?? Path.Combine(Path.GetTempPath(), "9to1-hud-pure-test"), scene, source);
    private static GamesHudEditBaseline Read(GodotSceneDocument doc, bool ancestors = true, Vector2? parent = null,
        Vector2? resolvedSize = null) =>
        GamesHudEditor.Read(doc, doc.GetNode("Label"), parent ?? new Vector2(200, 120), ancestors, resolvedSize);
    private static string Apply(GodotSceneDocument doc, GamesHudEditBaseline b, string? text = null, int? anchor = null,
        double? x = null, double? y = null, double? width = null, double? height = null) => GamesHudEditor.Apply(doc, doc.GetNode("Label"), b,
            text ?? b.Text, anchor ?? b.AnchorIndex, x ?? b.X, y ?? b.Y, width ?? b.Width, height ?? b.Height);

    [Fact]
    public void Text_only_edit_preserves_stretched_oversized_layout_and_every_unrelated_byte()
    {
        var source = Stretch.Replace("offset_right = -20.00", "offset_right = 1.0123e4", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Equal(4, baseline.AnchorIndex);
        Assert.True(baseline.Width > baseline.ParentSize.X);
        var changed = Apply(doc, baseline, text: "After");
        Assert.Equal(source.Replace("text = \"Before\"", "text = \"After\"", StringComparison.Ordinal), changed);
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void Decimal_numeric_control_round_trip_does_not_turn_a_text_edit_into_a_width_edit()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n" +
            "[node name=\"Label\" type=\"Label\" parent=\".\"]\nanchor_right = 0.100\ntext = \"Before\"\n";
        var doc = Parse(source); var parent = new Vector2(333, 120); var baseline = Read(doc, parent: parent);
        var rawWidth = doc.GetNode("Label").Control!.ResolveRect(parent).Width;
        Assert.NotEqual(rawWidth, (double)(decimal)rawWidth);
        var displayedWidth = (double)(decimal)baseline.Width;
        var edited = Apply(doc, baseline, text: "After", width: displayedWidth);
        Assert.Equal(source.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), edited);
    }

    [Fact]
    public void No_changes_and_keep_authored_anchor_choice_return_the_original_source()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        Assert.Equal(Stretch, Apply(doc, baseline));
        var corner = Parse(Stretch.Replace("anchor_left = 0.000", "anchor_left = 1.000", StringComparison.Ordinal)
            .Replace("offset_left = 10.00", "offset_left = -120.00", StringComparison.Ordinal));
        var right = Read(corner);
        Assert.Equal(1, right.AnchorIndex);
        Assert.Equal(corner.SourceText, Apply(corner, right, anchor: 4));
    }

    [Fact]
    public void Unknown_ancestor_blocks_layout_but_keeps_text_editing_available()
    {
        var doc = Parse(Stretch); var baseline = Read(doc, ancestors: false);
        Assert.True(baseline.CanEditText); Assert.False(baseline.CanEditLayout);
        Assert.Contains("ancestor", baseline.LayoutNotice!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Stretch.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), Apply(doc, baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, x: baseline.X + 1));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, height: baseline.Height + 1));
        Assert.Equal(Stretch, doc.SourceText);
    }

    [Fact]
    public void Unsupported_control_geometry_remains_text_editable_without_rewriting_it()
    {
        var source = Stretch.Replace("text = \"Before\"", "rotation = 0.25\r\ntext = \"Before\"", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.False(baseline.CanEditLayout); Assert.True(baseline.CanEditText);
        Assert.Equal(source.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), Apply(doc, baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, width: baseline.Width + 1));
    }

    [Fact]
    public void Moving_a_stretched_control_changes_only_its_two_horizontal_offsets()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        var result = Apply(doc, baseline, x: baseline.X + 5);
        Assert.Equal(Stretch.Replace("offset_left = 10.00", "offset_left = 15", StringComparison.Ordinal)
            .Replace("offset_right = -20.00", "offset_right = -15", StringComparison.Ordinal), result);
        var after = Parse(result).GetNode("Label").Control!;
        Assert.Equal(baseline.Width, after.ResolveRect(baseline.ParentSize).Width);
        Assert.Equal(0, after.AnchorLeft); Assert.Equal(1, after.AnchorRight);
    }

    [Fact]
    public void Explicit_width_preserves_stretch_and_changes_only_the_unpinned_edge()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        var result = Apply(doc, baseline, width: 100);
        Assert.Equal(Stretch.Replace("offset_right = -20.00", "offset_right = -90", StringComparison.Ordinal), result);
        Assert.Equal(100, Parse(result).GetNode("Label").Control!.ResolveRect(baseline.ParentSize).Width);
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, width: 191)); // left=10, parent width=200
    }

    [Fact]
    public void A_right_corner_resize_preserves_its_right_margin_and_vertical_literals()
    {
        var source = Stretch.Replace("anchor_left = 0.000", "anchor_left = 1.000", StringComparison.Ordinal)
            .Replace("offset_left = 10.00", "offset_left = -120.00", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Equal(1, baseline.AnchorIndex); Assert.Equal(20, baseline.X); Assert.Equal(100, baseline.Width);
        Assert.Equal(source.Replace("offset_left = -120.00", "offset_left = -80", StringComparison.Ordinal),
            Apply(doc, baseline, width: 60));
        var moved = Apply(doc, baseline, anchor: 4, x: 25);
        Assert.Equal(source.Replace("offset_left = -120.00", "offset_left = -125", StringComparison.Ordinal)
            .Replace("offset_right = -20.00", "offset_right = -25", StringComparison.Ordinal), moved);
    }

    [Fact]
    public void Choosing_a_new_corner_is_an_explicit_reanchor_with_the_same_resolved_size()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        var result = Apply(doc, baseline, anchor: 1);
        Assert.Equal(Stretch.Replace("anchor_left = 0.000", "anchor_left = 1", StringComparison.Ordinal)
            .Replace("offset_left = 10.00", "offset_left = -180", StringComparison.Ordinal)
            .Replace("offset_right = -20.00", "offset_right = -10", StringComparison.Ordinal), result);
        var after = Parse(result).GetNode("Label").Control!;
        Assert.Equal(baseline.Width, after.ResolveRect(baseline.ParentSize).Width);
        Assert.Equal(1, after.AnchorLeft); Assert.Equal(1, after.AnchorRight);
    }

    [Fact]
    public void Missing_builtin_offsets_are_inserted_without_materialising_unmodified_defaults()
    {
        const string source = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n" +
            "[node name=\"Label\" type=\"Label\" parent=\".\"] ; retained\ntext = \"Before\"\n";
        var doc = Parse(source); var baseline = Read(doc);
        var result = Apply(doc, baseline, x: 12);
        Assert.Equal(source.Replace("] ; retained\n", "] ; retained\noffset_left = 12\noffset_right = 12\n", StringComparison.Ordinal), result);
        Assert.DoesNotContain("anchor_", result);
        Assert.DoesNotContain("offset_top", result);
        Assert.DoesNotContain("offset_bottom", result);
    }

    [Fact]
    public void A_minimum_size_larger_than_the_canvas_is_preserved_for_text_only_edits()
    {
        var source = Stretch.Replace("text = \"Before\"", "custom_minimum_size = Vector2(300, 0)\r\ntext = \"Before\"", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Equal(300, baseline.Width);
        Assert.Equal(source.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), Apply(doc, baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, width: 250));
        Assert.Equal(source, doc.SourceText);
    }

    private static string IntrinsicLabelSource() => Stretch
        .Replace("anchor_right = 1.000", "anchor_right = 0.000", StringComparison.Ordinal)
        .Replace("offset_right = -20.00", "offset_right = 20.00", StringComparison.Ordinal)
        .Replace("offset_bottom = 58.00", "offset_bottom = 18.00", StringComparison.Ordinal);

    [Fact]
    public void Engine_measured_intrinsic_width_is_shown_without_rewriting_layout_on_text_edits()
    {
        var source = IntrinsicLabelSource(); var doc = Parse(source);
        var resolved = new Vector2(146, 28); var baseline = Read(doc, resolvedSize: resolved);
        var authored = doc.GetNode("Label").Control!.ResolveRect(baseline.ParentSize);
        Assert.Equal(10, authored.Width); Assert.Equal(10, authored.Height);
        Assert.True(baseline.CanEditLayout); Assert.Equal(resolved, baseline.ResolvedSize);
        Assert.Equal(146, baseline.Width);
        Assert.Equal(28, baseline.Height);
        Assert.Equal(source, Apply(doc, baseline));
        Assert.Equal(source.Replace("text = \"Before\"", "text = \"After\"", StringComparison.Ordinal),
            Apply(doc, baseline, text: "After"));
        Assert.Equal(source, doc.SourceText);
    }

    [Theory]
    [InlineData(1, -156, -10, 8, 36)]
    [InlineData(2, 10, 156, -36, -8)]
    [InlineData(3, -156, -10, -36, -8)]
    public void Reanchoring_keeps_engine_measured_intrinsic_width_and_height(
        int anchor, double left, double right, double top, double bottom)
    {
        const string other = "\r\n[node name=\"Other\" type=\"Control\" parent=\".\"]\r\noffset_right = 77.000\r\n";
        var source = IntrinsicLabelSource() + other; var doc = Parse(source);
        var baseline = Read(doc, resolvedSize: new Vector2(146, 28));
        var result = Apply(doc, baseline, anchor: anchor);
        var after = Parse(result).GetNode("Label").Control!;
        var rect = after.ResolveRect(baseline.ParentSize);
        Assert.Equal(146, rect.Width); Assert.Equal(28, rect.Height);
        Assert.Equal(left, after.OffsetLeft); Assert.Equal(right, after.OffsetRight);
        Assert.Equal(top, after.OffsetTop); Assert.Equal(bottom, after.OffsetBottom);
        Assert.Equal(anchor is 1 or 3 ? 1 : 0, after.AnchorLeft);
        Assert.Equal(anchor is 2 or 3 ? 1 : 0, after.AnchorTop);
        Assert.Contains("; keep header\r\n", result, StringComparison.Ordinal);
        Assert.Contains("; keep comment\r\n", result, StringComparison.Ordinal);
        Assert.Contains("metadata/unchanged = {\"opaque\": [1, 2, 3]}\r\n", result, StringComparison.Ordinal);
        Assert.EndsWith(other, result, StringComparison.Ordinal);
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void Explicit_width_on_reanchor_keeps_engine_measured_height()
    {
        var doc = Parse(IntrinsicLabelSource()); var baseline = Read(doc, resolvedSize: new Vector2(146, 28));
        var result = Apply(doc, baseline, anchor: 3, width: 60);
        var after = Parse(result).GetNode("Label").Control!;
        var rect = after.ResolveRect(baseline.ParentSize);
        Assert.Equal(60, rect.Width); Assert.Equal(28, rect.Height);
        Assert.Equal(-10, after.OffsetRight); Assert.Equal(-8, after.OffsetBottom);
    }

    [Fact]
    public void Engine_measurements_do_not_make_unsupported_layout_editable()
    {
        var source = IntrinsicLabelSource(); var doc = Parse(source);
        var baseline = Read(doc, ancestors: false, resolvedSize: new Vector2(146, 28));
        Assert.False(baseline.CanEditLayout); Assert.Equal(10, baseline.Width);
        Assert.Equal(source.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal),
            Apply(doc, baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, anchor: 3));
        Assert.Equal(source, doc.SourceText);
    }

    [Theory]
    [InlineData(float.NaN, 28)]
    [InlineData(146, float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity, 28)]
    [InlineData(-1, 28)]
    [InlineData(146, -1)]
    [InlineData(float.MaxValue, 28)]
    public void Invalid_engine_measurements_are_rejected_without_source_changes(float width, float height)
    {
        var source = IntrinsicLabelSource(); var doc = Parse(source);
        Assert.Throws<InvalidDataException>(() => Read(doc, resolvedSize: new Vector2(width, height)));
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void Snapshot_identity_rejects_other_scenes_projects_stale_sources_and_modified_baselines()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        var otherScene = Parse(Stretch, "scenes/other.tscn");
        Assert.Throws<InvalidDataException>(() => Apply(otherScene, baseline, text: "After"));
        var otherProject = Parse(Stretch, project: Path.Combine(Path.GetTempPath(), "9to1-other-hud-project"));
        Assert.Throws<InvalidDataException>(() => Apply(otherProject, baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(Parse(Stretch + "; changed\n"), baseline, text: "After"));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline with { X = baseline.X + 1 }, text: "After"));
        Assert.Equal(Stretch, doc.SourceText);
    }

    [Fact]
    public void Non_finite_or_out_of_bounds_edits_fail_without_publishing_a_partial_text_change()
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", x: double.NaN));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", y: double.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", width: -1));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", width: 1_000_000_001));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, anchor: 5));
        Assert.Equal(Stretch, doc.SourceText);
    }

    [Fact]
    public void Explicit_height_preserves_vertical_stretch_and_changes_only_the_unpinned_edge()
    {
        var source = Stretch.Replace("offset_top = 8.00", "anchor_bottom = 1.000\r\noffset_top = 8.00", StringComparison.Ordinal)
            .Replace("offset_bottom = 58.00", "offset_bottom = -12.00", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Equal(100, baseline.Height);
        var result = Apply(doc, baseline, height: 60);
        Assert.Equal(source.Replace("offset_bottom = -12.00", "offset_bottom = -52", StringComparison.Ordinal), result);
        var after = Parse(result).GetNode("Label").Control!;
        Assert.Equal(0, after.AnchorTop); Assert.Equal(1, after.AnchorBottom);
        Assert.Equal(60, after.ResolveRect(baseline.ParentSize).Height);
        Assert.Equal(baseline.Width, after.ResolveRect(baseline.ParentSize).Width);
    }

    [Fact]
    public void Bottom_corner_height_edits_preserve_the_bottom_margin_and_all_horizontal_source()
    {
        var source = Stretch.Replace("anchor_left = 0.000", "anchor_left = 1.000", StringComparison.Ordinal)
            .Replace("offset_left = 10.00", "offset_left = -120.00", StringComparison.Ordinal)
            .Replace("offset_top = 8.00", "anchor_top = 1.000\r\nanchor_bottom = 1.000\r\noffset_top = -58.00", StringComparison.Ordinal)
            .Replace("offset_bottom = 58.00", "offset_bottom = -8.00", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Equal(3, baseline.AnchorIndex); Assert.Equal(8, baseline.Y); Assert.Equal(50, baseline.Height);
        Assert.Equal(source.Replace("offset_top = -58.00", "offset_top = -78", StringComparison.Ordinal),
            Apply(doc, baseline, height: 70));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, height: 113));
        Assert.Equal(source, doc.SourceText);
    }

    [Fact]
    public void Intrinsic_height_is_retained_for_text_only_edits_and_can_be_explicitly_resized_or_reanchored()
    {
        var source = IntrinsicLabelSource(); var doc = Parse(source);
        var baseline = Read(doc, resolvedSize: new Vector2(146, 28));
        Assert.Equal(28, baseline.Height);
        Assert.Equal(source.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), Apply(doc, baseline, text: "After"));
        Assert.Equal(source.Replace("offset_bottom = 18.00", "offset_bottom = 68", StringComparison.Ordinal),
            Apply(doc, baseline, height: 60));
        var anchored = Parse(Apply(doc, baseline, anchor: 3, height: 60)).GetNode("Label").Control!;
        Assert.Equal(-68, anchored.OffsetTop); Assert.Equal(-8, anchored.OffsetBottom);
        Assert.Equal(146, anchored.ResolveRect(baseline.ParentSize).Width);
        Assert.Equal(60, anchored.ResolveRect(baseline.ParentSize).Height);
        var legacyWidthOnly = GamesHudEditor.Apply(doc, doc.GetNode("Label"), baseline,
            baseline.Text, 3, baseline.X, baseline.Y, 60);
        Assert.Equal(28, Parse(legacyWidthOnly).GetNode("Label").Control!.ResolveRect(baseline.ParentSize).Height);
    }

    [Fact]
    public void Acknowledged_local_height_under_inherited_scale_never_becomes_a_canvas_pixel_offset()
    {
        var source = IntrinsicLabelSource().Replace("type=\"Node\"]", "type=\"Node2D\"]\r\nposition = Vector2(80, 40)\r\nscale = Vector2(2, 1.5)", StringComparison.Ordinal);
        var doc = Parse(source);
        var state = new GodotAuthoringState("hud_dimensions", 7, 3, GodotAuthoringView.Ui, new(400, 180), "Label",
            GodotAuthoringTool.Select,
            [new(".", null, GodotAuthoringNodeKind.Node2D) { Editable = true, Transform = new(2, 0, 0, 1.5, 80, 40) },
             new("Label", ".", GodotAuthoringNodeKind.Label) { Editable = true, Offsets = new(10, 8, 20, 18), Text = "Before" }],
            new(new(0, 0, 0), new(0, 0, 0), new(1, 1, 1), new(1, 1, 1)));
        var applied = new GodotAuthoringAppliedLayout("hud_dimensions", 7, 3,
            [new("Label", [new(100, 52), new(392, 52), new(392, 94), new(100, 94)], true, new(10, 8), new(146, 28))]);
        Assert.True(GamesAuthoringControlGeometry.TryRead(state, applied, "Label", out var geometry));
        Assert.Equal(42, geometry!.CanvasBounds.Height); Assert.Equal(28, geometry.LocalSize.Y);
        var baseline = Read(doc, parent: new Vector2(400, 180),
            resolvedSize: new Vector2((float)geometry.LocalSize.X, (float)geometry.LocalSize.Y));
        Assert.Equal(28, baseline.Height);
        var result = Apply(doc, baseline, height: 60);
        Assert.Equal(source.Replace("offset_bottom = 18.00", "offset_bottom = 68", StringComparison.Ordinal), result);
        Assert.Equal(doc.GetNode(".").LocalTransform, Parse(result).GetNode(".").LocalTransform);
        Assert.Equal("Label", Parse(result).GetNode("Label").Identity.NodePath);
    }

    [Fact]
    public void Height_minimum_and_available_parent_span_refuse_partial_text_or_layout_changes()
    {
        var source = Stretch.Replace("text = \"Before\"", "custom_minimum_size = Vector2(0, 40)\r\ntext = \"Before\"", StringComparison.Ordinal);
        var doc = Parse(source); var baseline = Read(doc);
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", height: 39));
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", height: 113));
        Assert.Equal(source, doc.SourceText);
        var oversized = Parse(source.Replace("Vector2(0, 40)", "Vector2(0, 300)", StringComparison.Ordinal));
        var large = Read(oversized); Assert.Equal(300, large.Height);
        Assert.Equal(oversized.SourceText.Replace("\"Before\"", "\"After\"", StringComparison.Ordinal), Apply(oversized, large, text: "After"));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(1_000_000_001)]
    public void Non_finite_negative_or_oversized_height_cannot_partially_change_text(double height)
    {
        var doc = Parse(Stretch); var baseline = Read(doc);
        Assert.Throws<InvalidDataException>(() => Apply(doc, baseline, text: "After", height: height));
        Assert.Equal(Stretch, doc.SourceText);
    }
}
