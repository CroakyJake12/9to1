using System.Text;
using System.Text.Json;
using Haven.Application.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesAuthoringProjectionTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "9to1-projection-pure-fixture"));
    private static readonly GodotAuthoringTheme Theme = new(new(.05, .05, .05), new(.2, .2, .2), new(.8, .8, .8), new(.2, .5, 1));
    private static GodotSceneDocument Parse(string source, string relative = "level.tscn") => GodotSceneDocument.Parse(Root, relative, source);
    private static GamesAuthoringProjectionResult Project(GodotSceneDocument document,
        IReadOnlyDictionary<string, string>? textures = null, string? selected = null, GodotAuthoringView view = GodotAuthoringView.TwoD,
        GamesAuthoringScriptLiterals? scriptLiterals = null)
        => GamesAuthoringProjection.Build(document, view, "scene_one", 7, 11, new(1280, 720), selected,
            GodotAuthoringTool.Move, Theme, textures ?? new Dictionary<string, string>(), scriptLiterals);
    private static GodotAuthoringState Supported(GodotSceneDocument document, IReadOnlyDictionary<string, string>? textures = null)
    {
        var result = Project(document, textures);
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        return Assert.IsType<GodotAuthoringState>(result.State);
    }
    private static GodotAuthoringNode Node(GodotAuthoringState state, string id) => state.Nodes.Single(n => n.Id == id);

    [Fact]
    public void Exact_typed_saved_script_override_admits_inert_canvas_without_weakening_geometry_checks()
    {
        const string source = """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://TypedExportFixture.cs" id="script"]
            [node name="World" type="Node2D"]
            position = Vector2(100, 50)
            script = ExtResource("script")
            Points = 73
            """;
        const string scriptCode = """
            public partial class TypedExportFixture : global::Godot.Node2D
            {
                [global::Godot.Export] public int Points { get; set; } = 42;
            }
            """;
        GodotSourceSnapshot Script(string code) => new("TypedExportFixture.cs", code,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(code))).ToLowerInvariant(), false);
        var original = Parse(source);
        Assert.False(Project(original).IsSupported);
        using var evidence = new GamesAuthoringScriptLiterals(original);
        evidence.Admit(original.GetNode("."), Script(scriptCode));
        Assert.True(evidence.HasValues);
        var result = Project(original, scriptLiterals: evidence);
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        Assert.Equal(100, Node(result.State!, ".").Transform.Tx);
        var wire = JsonSerializer.Serialize(result.State);
        Assert.DoesNotContain("Points", wire);
        Assert.DoesNotContain("TypedExportFixture", wire);
        Assert.False(Project(Parse(source.Replace("Points = 73", "Points = 74")), scriptLiterals: evidence).IsSupported);
        var unsafeGeometry = Parse(source + "\nz_sort_unknown = 1\n");
        using var geometryEvidence = new GamesAuthoringScriptLiterals(unsafeGeometry);
        geometryEvidence.Admit(unsafeGeometry.GetNode("."), Script(scriptCode));
        var refusal = Project(unsafeGeometry, scriptLiterals: geometryEvidence);
        Assert.False(refusal.IsSupported);
        Assert.Contains(refusal.Warnings, warning => warning.Contains("z_sort_unknown", StringComparison.Ordinal));
        using var unqualified = new GamesAuthoringScriptLiterals(original);
        unqualified.Admit(original.GetNode("."), Script(scriptCode.Replace("global::Godot.Export", "Export")));
        Assert.False(Project(original, scriptLiterals: unqualified).IsSupported);
    }

    [Fact]
    public void Mixed_canvas_hierarchy_and_generic_Node_breaks_preserve_exact_declared_parents()
    {
        const string source = """
            [gd_scene format=3]
            [node name="World" type="Node2D"]
            position = Vector2(100, 50)
            [node name="Panel" type="Control" parent="."]
            offset_left = 10
            offset_top = 20
            offset_right = 210
            offset_bottom = 120
            [node name="Sprite" type="Sprite2D" parent="Panel"]
            position = Vector2(5, 6)
            [node name="Group" type="Node" parent="Panel"]
            [node name="Independent" type="Node2D" parent="Panel/Group"]
            position = Vector2(7, 8)
            """;
        var document = Parse(source); var state = Supported(document);
        Assert.Equal(GodotAuthoringNodeKind.Node, Node(state, "Panel/Group").Kind);
        Assert.Equal("Panel", Node(state, "Panel/Sprite").ParentId);
        Assert.Equal("Panel/Group", Node(state, "Panel/Group/Independent").ParentId);
        Assert.Equal(new GodotAuthoringEdges(10, 20, 210, 120), Node(state, "Panel").Offsets);
        Assert.Equal(5, Node(state, "Panel/Sprite").Transform.Tx);
        Assert.Equal(7, Node(state, "Panel/Group/Independent").Transform.Tx);
        Assert.True(Node(state, "Panel/Sprite").Editable);
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void Registered_3D_root_and_2D_body_keep_HUD_parentage_without_applying_spatial_coordinates()
    {
        var result = Project(Parse("""
            [gd_scene format=3]
            [node name="Level" type="Node3D"]
            position = Vector3(100, 200, 300)
            [node name="WorldMesh" type="MeshInstance3D" parent="."]
            [node name="Player" type="CharacterBody2D" parent="."]
            position = Vector2(32, 48)
            motion_mode = 1
            collision_layer = 2
            [node name="Picture" type="Sprite2D" parent="Player"]
            [node name="HUD" type="Control" parent="."]
            anchor_right = 1
            anchor_bottom = 1
            [node name="Score" type="Label" parent="HUD"]
            offset_left = 24
            offset_top = 18
            offset_right = 224
            offset_bottom = 62
            text = "Real score"
            """), selected: "HUD/Score", view: GodotAuthoringView.Ui);
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        var state = result.State!;
        Assert.Equal(GodotAuthoringNodeKind.Node, Node(state, ".").Kind);
        Assert.Equal(GodotAuthoringTransform.Identity, Node(state, ".").Transform);
        Assert.DoesNotContain(state.Nodes, node => node.Id == "WorldMesh");
        Assert.Equal(GodotAuthoringNodeKind.Node2D, Node(state, "Player").Kind);
        Assert.Equal(32, Node(state, "Player").Transform.Tx);
        Assert.Equal("Player", Node(state, "Player/Picture").ParentId);
        Assert.Equal("HUD", Node(state, "HUD/Score").ParentId);
        Assert.True(Node(state, "Player").Editable); Assert.True(Node(state, "HUD/Score").Editable);
        Assert.Contains(result.Warnings, warning => warning.Contains("CharacterBody2D", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_CanvasLayer_HUD_keeps_parent_anchors_and_exact_source_without_loading_its_script()
    {
        var source = """
            [gd_scene load_steps=2 format=3]
            [ext_resource type="Script" path="res://owner_runtime.gd" id="runtime"]
            [node name="World" type="Node2D"]
            position = Vector2(100, 50)
            [node name="HUD" type="CanvasLayer" parent="."] ; retain layer header
            script = ExtResource("runtime")
            process_mode = 1
            editor_description = "Owner description"
            metadata/opaque = owner_expression()
            [node name="Panel" type="Control" parent="HUD"]
            anchor_right = 1.000
            anchor_bottom = 1.000
            [node name="Score" type="Label" parent="HUD/Panel"]
            anchor_left = 1
            anchor_right = 1
            offset_left = -2.40e2 ; retain offset comment
            offset_top = 18
            offset_right = -30
            offset_bottom = 62
            text = "Actual HUD"
            """.ReplaceLineEndings("\r\n");
        var before = Encoding.UTF8.GetBytes(source); var document = Parse(source);
        var sourceHash = document.SourceSha256;
        var result = Project(document, selected: "HUD/Panel/Score", view: GodotAuthoringView.Ui);
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        var state = result.State!; var layer = Node(state, "HUD"); var score = Node(state, "HUD/Panel/Score");
        Assert.Equal(GodotAuthoringNodeKind.CanvasLayer, layer.Kind);
        Assert.Equal(1, layer.Layer); Assert.True(layer.Visible); Assert.False(layer.Editable);
        Assert.Equal(GodotAuthoringTransform.Identity, layer.Transform);
        Assert.Equal(".", layer.ParentId); Assert.Equal("HUD", Node(state, "HUD/Panel").ParentId);
        Assert.Equal("HUD/Panel", score.ParentId); Assert.Equal("HUD/Panel/Score", state.SelectedNodeId);
        Assert.Equal(new GodotAuthoringEdges(0, 0, 1, 1), Node(state, "HUD/Panel").Anchors);
        Assert.Equal(new GodotAuthoringEdges(1, 0, 1, 0), score.Anchors);
        Assert.Equal(new GodotAuthoringEdges(-240, 18, -30, 62), score.Offsets);
        Assert.True(score.Editable);
        Assert.Contains(result.Warnings, warning => warning.Contains("scripts", StringComparison.OrdinalIgnoreCase));
        var projected = JsonSerializer.Serialize(state);
        Assert.DoesNotContain("owner_runtime", projected, StringComparison.Ordinal);
        Assert.DoesNotContain("owner_expression", projected, StringComparison.Ordinal);
        Assert.Equal(before, Encoding.UTF8.GetBytes(document.SourceText));
        Assert.Equal(sourceHash, document.SourceSha256);
    }

    [Fact]
    public void Explicit_identity_CanvasLayer_fields_and_visibility_project_without_simulating_a_transform()
    {
        var document = Parse("""
            [gd_scene format=3]
            [node name="HUD" type="CanvasLayer"]
            layer = -1024
            visible = false
            offset = Vector2(0, 0)
            rotation = 0.0
            scale = Vector2(1, 1)
            transform = Transform2D(1, 0, 0, 1, 0, 0)
            follow_viewport_enabled = false
            follow_viewport_scale = 1.0
            [node name="Panel" type="Control" parent="."]
            offset_right = 150
            offset_bottom = 50
            """);
        var state = Supported(document); var layer = Node(state, ".");
        Assert.Equal(-1024, layer.Layer); Assert.False(layer.Visible); Assert.False(layer.Editable);
        Assert.Equal(GodotAuthoringTransform.Identity, layer.Transform);
        Assert.Equal(new GodotAuthoringEdges(), layer.Offsets);
        Assert.Equal(".", Node(state, "Panel").ParentId); Assert.True(Node(state, "Panel").Editable);
    }

    [Fact]
    public void CanvasLayer_breaks_read_only_world_transform_ancestry_without_disabling_its_children()
    {
        var state = Supported(Parse("""
            [gd_scene format=3]
            [node name="World" type="Node2D"]
            scale = Vector2(0, 1)
            [node name="WorldSprite" type="Sprite2D" parent="."]
            [node name="HUD" type="CanvasLayer" parent="."]
            [node name="Panel" type="Control" parent="HUD"]
            offset_right = 120
            offset_bottom = 50
            [node name="Score" type="Label" parent="HUD/Panel"]
            text = "Score"
            [node name="Icon" type="Sprite2D" parent="HUD"]
            """));
        Assert.False(Node(state, ".").Editable); Assert.False(Node(state, "WorldSprite").Editable);
        Assert.False(Node(state, "HUD").Editable);
        Assert.True(Node(state, "HUD/Panel").Editable); Assert.True(Node(state, "HUD/Panel/Score").Editable);
        Assert.True(Node(state, "HUD/Icon").Editable);
        Assert.Equal(".", Node(state, "HUD").ParentId);
    }

    [Theory]
    [InlineData("layer = 0")]
    [InlineData("layer = 1025")]
    [InlineData("layer = -1025")]
    [InlineData("layer = 1.5")]
    [InlineData("layer = owner_expression()")]
    [InlineData("visible = owner_expression()")]
    [InlineData("offset = Vector2(1, 0)")]
    [InlineData("rotation = 0.1")]
    [InlineData("scale = Vector2(2, 1)")]
    [InlineData("transform = Transform2D(1, 0, 0, 1, 1, 0)")]
    [InlineData("follow_viewport_enabled = true")]
    [InlineData("follow_viewport_scale = 2")]
    [InlineData("custom_viewport = NodePath(\"OtherViewport\")")]
    [InlineData("z_index = 1")]
    public void Unsupported_CanvasLayer_properties_refuse_the_snapshot_and_preserve_source(string property)
    {
        var source = "[gd_scene format=3]\n[node name=\"HUD\" type=\"CanvasLayer\"]\n" + property
            + "\n[node name=\"Title\" type=\"Label\" parent=\".\"]\ntext = \"Actual\"\n";
        var document = Parse(source); var result = Project(document);
        Assert.False(result.IsSupported); Assert.Null(result.State);
        Assert.Contains(result.Warnings, warning => warning.Contains("HUD", StringComparison.Ordinal));
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void Duplicate_default_layers_are_refused_even_when_one_layer_has_no_canvas_children()
    {
        const string source = """
            [gd_scene format=3]
            [node name="World" type="Node2D"]
            [node name="HUD" type="CanvasLayer" parent="."]
            [node name="Title" type="Label" parent="HUD"]
            text = "Actual"
            [node name="EmptyLayer" type="CanvasLayer" parent="."]
            """;
        var document = Parse(source); var result = Project(document);
        Assert.False(result.IsSupported); Assert.Null(result.State);
        Assert.Contains(result.Warnings, warning => warning.Contains("distinct non-zero layer", StringComparison.Ordinal));
        Assert.Equal(source, document.SourceText);
    }

    [Fact]
    public void World_framing_excludes_fixed_HUD_through_neutral_nodes_top_level_and_nested_layers()
    {
        var state = Supported(Parse("""
            [gd_scene format=3]
            [node name="World" type="Node2D"]
            [node name="WorldSprite" type="Sprite2D" parent="."]
            [node name="Group" type="Node" parent="."]
            [node name="WorldTop" type="Node2D" parent="Group"]
            top_level = true
            [node name="HUD" type="CanvasLayer" parent="Group"]
            [node name="Neutral" type="Node" parent="Group/HUD"]
            [node name="FixedTop" type="Node2D" parent="Group/HUD/Neutral"]
            top_level = true
            [node name="Panel" type="Control" parent="Group/HUD/Neutral"]
            offset_right = 120
            offset_bottom = 50
            [node name="Nested" type="CanvasLayer" parent="Group/HUD"]
            layer = 2
            [node name="Label" type="Label" parent="Group/HUD/Nested"]
            text = "Nested"
            """));
        Assert.True(GamesAuthoringProjection.IsWorldCanvasItem(state, "."));
        Assert.True(GamesAuthoringProjection.IsWorldCanvasItem(state, "WorldSprite"));
        Assert.True(GamesAuthoringProjection.IsWorldCanvasItem(state, "Group/WorldTop"));
        foreach (var id in new[] { "Group", "Group/HUD", "Group/HUD/Neutral", "Group/HUD/Neutral/FixedTop",
                     "Group/HUD/Neutral/Panel", "Group/HUD/Nested", "Group/HUD/Nested/Label", "missing" })
            Assert.False(GamesAuthoringProjection.IsWorldCanvasItem(state, id), id);
        Assert.Equal(new[] { ".", "WorldSprite", "Group/WorldTop" },
            state.Nodes.Where(node => GamesAuthoringProjection.IsWorldCanvasItem(state, node.Id)).Select(node => node.Id).ToArray());
    }

    [Fact]
    public void World_canvas_membership_fails_closed_for_missing_cyclic_or_duplicate_structural_parents()
    {
        var state = Supported(Parse("[gd_scene format=3]\n[node name=\"World\" type=\"Node2D\"]\n"));
        var child = new GodotAuthoringNode("child", "missing", GodotAuthoringNodeKind.Sprite2D) { TopLevel = true };
        Assert.False(GamesAuthoringProjection.IsWorldCanvasItem(state with { Nodes = [child] }, "child"));
        Assert.False(GamesAuthoringProjection.IsWorldCanvasItem(state with { Nodes = [child with { ParentId = "child" }] }, "child"));
        Assert.False(GamesAuthoringProjection.IsWorldCanvasItem(state with { Nodes = [child, child] }, "child"));
    }

    [Fact]
    public void Raw_transform_keeps_its_exact_basis_and_top_level_without_decomposition()
    {
        var state = Supported(Parse("""
            [gd_scene format=3]
            [node name="Root" type="Node2D"]
            scale = Vector2(2, 2)
            [node name="Actual" type="Node2D" parent="."]
            top_level = true
            transform = Transform2D(0, -1, 2, 0.25, 3.123456789, 4)
            """));
        var node = Node(state, "Actual");
        Assert.Equal(new GodotAuthoringTransform(0, -1, 2, .25, 3.123456789, 4), node.Transform);
        Assert.True(node.TopLevel); Assert.True(node.Editable); Assert.Equal(".", node.ParentId);
    }

    [Fact]
    public void Control_projection_retains_anchors_minimum_growth_clip_text_and_literal_styling()
    {
        var state = Supported(Parse("""
            [gd_scene format=3]
            [node name="HUD" type="Control"]
            anchor_right = 1
            anchor_bottom = 1
            clip_contents = true
            [node name="Title" type="Label" parent="."]
            anchor_left = 1
            anchor_right = 1
            offset_left = -240
            offset_top = 18
            offset_right = -30
            offset_bottom = 62
            custom_minimum_size = Vector2(120, 40)
            grow_horizontal = 0
            grow_vertical = 2
            text = "Real project\nHUD"
            modulate = Color(0.5, 0.75, 1, 0.9)
            theme_override_font_sizes/font_size = 6
            theme_override_colors/font_color = Color(1, 0.25, 0, 1)
            [node name="Tint" type="ColorRect" parent="."]
            offset_right = 200
            offset_bottom = 80
            color = Color(0.1, 0.2, 0.3, 1)
            """));
        Assert.True(Node(state, ".").ClipContents);
        var title = Node(state, "Title");
        Assert.Equal(new GodotAuthoringEdges(1, 0, 1, 0), title.Anchors);
        Assert.Equal(new GodotAuthoringEdges(-240, 18, -30, 62), title.Offsets);
        Assert.Equal(new GodotAuthoringVector(120, 40), title.Minimum);
        Assert.Equal(0, title.GrowHorizontal); Assert.Equal(2, title.GrowVertical);
        Assert.Equal("Real project\nHUD", title.Text);
        Assert.Equal(6, title.FontSize);
        Assert.Equal(new GodotAuthoringColor(1, .25, 0, 1), title.FontColor);
        Assert.Equal(new GodotAuthoringColor(.5, .75, 1, .9), title.Modulate);
        Assert.Equal(new GodotAuthoringColor(.1, .2, .3, 1), Node(state, "Tint").Color);
    }

    [Fact]
    public void Only_referenced_safe_PNG_paths_are_requested_and_protocol_receives_opaque_admitted_ids()
    {
        const string source = """
            [gd_scene load_steps=4 format=3]
            [ext_resource type="Texture2D" path="../assets/picture space.png" id="picture"]
            [ext_resource type="Script" path="res://scripts/owner.gd" id="script"]
            [ext_resource type="Texture2D" path="res://unused.png" id="unused"]
            [node name="Scene" type="Node2D"]
            script = ExtResource("script")
            [node name="Picture" type="Sprite2D" parent="."]
            texture = ExtResource("picture")
            centered = false
            offset = Vector2(4, 8)
            flip_h = true
            [node name="Image" type="TextureRect" parent="."]
            texture = ExtResource("picture")
            expand_mode = 1
            stretch_mode = 5
            flip_v = true
            """;
        var document = Parse(source, "scenes/level.tscn");
        Assert.Equal(new[] { "assets/picture space.png" }, GamesAuthoringProjection.GetTextureRequests(document));
        var result = Project(document, new Dictionary<string, string> { ["assets/picture space.png"] = "admitted_png_1" }, "Picture");
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        var state = result.State!;
        Assert.Equal("Picture", state.SelectedNodeId);
        Assert.Equal("admitted_png_1", Node(state, "Picture").TextureId);
        Assert.Equal("admitted_png_1", Node(state, "Image").TextureId);
        Assert.False(Node(state, "Picture").Centered); Assert.True(Node(state, "Picture").FlipH);
        Assert.Equal(new GodotAuthoringVector(4, 8), Node(state, "Picture").Offset);
        Assert.Equal(1, Node(state, "Image").ExpandMode); Assert.Equal(5, Node(state, "Image").StretchMode);
        Assert.DoesNotContain("res://", JsonSerializer.Serialize(state));
        Assert.Contains(result.Warnings, warning => warning.Contains("scripts", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(source, document.SourceText);
    }

    [Theory]
    [InlineData("res://../outside.png", "Texture2D")]
    [InlineData("/outside.png", "Texture2D")]
    [InlineData("res://inside.jpg", "Texture2D")]
    [InlineData("res://inside.png", "PackedScene")]
    public void Unsafe_nonPNG_or_wrong_resource_type_is_not_admitted(string path, string type)
    {
        var document = Parse($"[gd_scene format=3]\n[ext_resource type=\"{type}\" path=\"{path}\" id=\"1\"]\n[node name=\"Image\" type=\"Sprite2D\"]\ntexture = ExtResource(\"1\")\n");
        Assert.Throws<InvalidDataException>(() => GamesAuthoringProjection.GetTextureRequests(document));
        var result = Project(document);
        Assert.False(result.IsSupported); Assert.Null(result.State); Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Duplicate_texture_links_missing_admission_and_procedural_resources_refuse_without_loading()
    {
        const string prefix = "[gd_scene format=3]\n[ext_resource type=\"Texture2D\" path=\"res://image.png\" id=\"1\"]\n";
        const string node = "[node name=\"Image\" type=\"Sprite2D\"]\ntexture = ExtResource(\"1\")\n";
        var missing = Project(Parse(prefix + node));
        Assert.False(missing.IsSupported); Assert.Contains(missing.Warnings, x => x.Contains("not been admitted", StringComparison.Ordinal));
        var duplicate = Parse(prefix + "[ext_resource type=\"Texture2D\" path=\"res://other.png\" id=\"1\"]\n" + node);
        Assert.Throws<InvalidDataException>(() => GamesAuthoringProjection.GetTextureRequests(duplicate));
        var procedural = Parse("[gd_scene format=3]\n[node name=\"Image\" type=\"Sprite2D\"]\ntexture = SubResource(\"owner_resource\")\n");
        Assert.False(Project(procedural).IsSupported);
    }

    [Theory]
    [InlineData("[node name=\"Root\" type=\"Node2D\" instance=ExtResource(\"missing\")]", "instance")]
    [InlineData("[node name=\"Root\" instance=ExtResource(\"missing\") ]", "instance")]
    [InlineData("[node name=\"Root\" type=\"VBoxContainer\"]\n[node name=\"Title\" type=\"Label\" parent=\".\"]", "VBoxContainer")]
    [InlineData("[node name=\"Root\" type=\"CanvasLayer\"]\noffset = Vector2(1, 0)\n[node name=\"Title\" type=\"Label\" parent=\".\"]", "CanvasLayer")]
    [InlineData("[node name=\"Root\" type=\"Node\"]\n[node name=\"Title\" type=\"Label\" parent=\"Missing\"]", "parent")]
    public void Instances_unresolved_parents_and_container_layers_are_explicitly_unavailable(string nodes, string reason)
    {
        var result = Project(Parse("[gd_scene format=3]\n" + nodes + "\n"));
        Assert.False(result.IsSupported); Assert.Null(result.State);
        Assert.Contains(result.Warnings, x => x.Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Read_only_canvas_ancestry_disables_gestures_but_top_level_and_generic_breaks_are_preserved()
    {
        var document = Parse("""
            [gd_scene format=3]
            [node name="Root" type="Node2D"]
            scale = Vector2(0, 1)
            [node name="Affected" type="Sprite2D" parent="."]
            [node name="Top" type="Node2D" parent="."]
            top_level = true
            [node name="Break" type="Node" parent="."]
            [node name="Independent" type="Node2D" parent="Break"]
            """);
        var result = Project(document); Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        Assert.False(Node(result.State!, ".").Editable); Assert.False(Node(result.State!, "Affected").Editable);
        Assert.True(Node(result.State!, "Top").Editable); Assert.True(Node(result.State!, "Break/Independent").Editable);
        Assert.Contains(result.Warnings, warning => warning.Contains("read-only", StringComparison.Ordinal));
        var rotated = Supported(Parse("[gd_scene format=3]\n[node name=\"Root\" type=\"Control\"]\nrotation = 0.5\n[node name=\"Title\" type=\"Label\" parent=\".\"]\ntext = \"Actual\"\n"));
        Assert.Equal(.5, Node(rotated, ".").RotationRadians);
        Assert.False(Node(rotated, ".").Editable); Assert.False(Node(rotated, "Title").Editable);
    }

    [Theory]
    [InlineData("Node2D", "position = owner_expression()")]
    [InlineData("Sprite2D", "hframes = 4")]
    [InlineData("Label", "autowrap_mode = 3")]
    [InlineData("Label", "theme = ExtResource(\"owner_theme\")")]
    [InlineData("Control", "layout_mode = 2")]
    [InlineData("ColorRect", "color = Color(1, 0, 0)")]
    [InlineData("ColorRect", "color = Color(2, 0, 0, 1)")]
    public void Unsupported_visual_properties_and_expressions_never_become_editable_default_geometry(string type, string property)
    {
        var result = Project(Parse($"[gd_scene format=3]\n[node name=\"Actual\" type=\"{type}\"]\n{property}\n"));
        Assert.False(result.IsSupported); Assert.Null(result.State); Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Bounded_text_node_and_texture_collections_refuse_complete_snapshot_instead_of_truncating_objects()
    {
        var nodes = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\n" + string.Concat(Enumerable.Range(0, 512)
            .Select(i => $"[node name=\"N{i}\" type=\"Node2D\" parent=\".\"]\n"));
        Assert.False(Project(Parse(nodes)).IsSupported);
        var text = "[gd_scene format=3]\n[node name=\"Label\" type=\"Label\"]\ntext = \"" + new string('x', 4097) + "\"\n";
        Assert.False(Project(Parse(text)).IsSupported);
        var textures = "[gd_scene format=3]\n" + string.Concat(Enumerable.Range(0, 65)
            .Select(i => $"[ext_resource type=\"Texture2D\" path=\"res://image{i}.png\" id=\"{i}\"]\n"))
            + "[node name=\"Root\" type=\"Node2D\"]\n" + string.Concat(Enumerable.Range(0, 65)
                .Select(i => $"[node name=\"Image{i}\" type=\"Sprite2D\" parent=\".\"]\ntexture = ExtResource(\"{i}\")\n"));
        Assert.Throws<InvalidDataException>(() => GamesAuthoringProjection.GetTextureRequests(Parse(textures)));
    }

    [Fact]
    public void Generation_identity_and_view_are_passed_unchanged_without_source_or_asset_paths()
    {
        var document = Parse("[gd_scene format=3]\n[node name=\"Root\" type=\"Node2D\"]\nmetadata/ignored = owner_expression()\n");
        var result = Project(document, selected: ".", view: GodotAuthoringView.Ui);
        Assert.True(result.IsSupported, string.Join(" ", result.Warnings));
        var state = result.State!;
        Assert.Equal("scene_one", state.SceneId); Assert.Equal(7, state.Sequence); Assert.Equal(11, state.Revision);
        Assert.Equal(GodotAuthoringView.Ui, state.View); Assert.Equal(".", state.SelectedNodeId);
        Assert.Equal(new GodotAuthoringVector(1280, 720), state.Canvas); Assert.Equal(GodotAuthoringTool.Move, state.Tool);
        Assert.DoesNotContain("owner_expression", JsonSerializer.Serialize(state));
        Assert.Throws<InvalidDataException>(() => GamesAuthoringProjection.Build(document, GodotAuthoringView.Ui,
            "res://not-opaque", 1, 0, new(1280, 720), null, GodotAuthoringTool.Select, Theme, new Dictionary<string, string>()));
        Assert.Throws<InvalidDataException>(() => GamesAuthoringProjection.Build(document, GodotAuthoringView.Ui,
            "safe", 1, 0, new(8192, 8192), null, GodotAuthoringTool.Select, Theme, new Dictionary<string, string>()));
    }
}
