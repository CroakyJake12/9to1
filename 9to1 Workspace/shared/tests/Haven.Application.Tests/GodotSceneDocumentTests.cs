using System.Numerics;
using System.Text;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotSceneDocumentTests
{
    private static string ProjectRoot => Path.Combine(Path.GetTempPath(), "9to1-scene-document-test");
    private static GodotSceneDocument Parse(string text) => GodotSceneDocument.Parse(ProjectRoot, "scenes/actual.tscn", text);
    private const string Scene = "[gd_scene load_steps=3 format=3]\r\n" +
        "[ext_resource type=\"Script\" path=\"res://scripts/player.gd\" id=\"script_1\"]\r\n" +
        "[sub_resource type=\"BoxMesh\" id=\"mesh_1\"]\r\nsize = Vector3(2, 4, 6)\r\n" +
        "[node name=\"ActualRoot\" type=\"Node3D\"] ; retained header\r\n" +
        "transform = Transform3D(0, 0, -2, 0, 3, 0, 4, 0, 0, 10, 20, 30)\r\n" +
        "[node name=\"ImportedCrate\" type=\"MeshInstance3D\" parent=\".\"]\r\n" +
        "transform = Transform3D(1.000, -0e0, 0, 0, 1, 0, 0, 0, 1, 1, 2.0, 3) ; keep exact basis\r\n" +
        "mesh = SubResource(\"mesh_1\")\r\nscript = ExtResource(\"script_1\")\r\n" +
        "speed = 7.500 ; exported property\r\nenabled = true\r\nlabel = \"hello; world\"\r\n" +
        "metadata/unknown = {\n\"keep\": PackedStringArray(\"a\", \"b\")\n}\n";

    private const string LeafDeclaration = "[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\r\nposition = Vector2(48, -24)\r\n";
    private const string PlainScene = "[gd_scene format=3]\r\n"
        + "[node name=\"World\" type=\"Node2D\"]\r\n" + LeafDeclaration
        + "; retained comment\r\n[node name=\"Other\" type=\"Node2D\" parent=\".\"]\n";

    [Fact]
    public void Plain_leaf_removal_changes_only_its_declaration_and_requires_exact_draft()
    {
        var scene = Parse(PlainScene);
        var leaf = scene.GetNode("Crate").Identity;
        Assert.True(scene.CanChangePlainSceneLeaf("Crate"));
        Assert.False(scene.CanChangePlainSceneLeaf("."));
        var changed = scene.DeleteSceneLeaf(PlainScene, leaf);
        Assert.Equal(PlainScene.Replace(LeafDeclaration, ""), changed);
        Assert.Equal(new[] { ".", "Other" }, Parse(changed).Nodes.Select(node => node.NodePath));
        Assert.Throws<IOException>(() => scene.DeleteSceneLeaf(PlainScene + "\n", leaf));
    }

    [Theory]
    [InlineData("[node name=\"Nested\" type=\"Node2D\" parent=\"Crate\"]\n")]
    [InlineData("[connection signal=\"ready\" from=\"Other\" to=\"Crate\" method=\"a\"]\n")]
    [InlineData("metadata/target = [NodePath(\"../Crate\")]\n")]
    [InlineData("metadata/target = \"../Crate\"\n")]
    public void Leaf_removal_refuses_children_and_ambiguous_scene_references(string suffix)
    {
        var text = PlainScene + suffix;
        var scene = Parse(text);
        Assert.False(scene.CanChangePlainSceneLeaf("Crate"));
        Assert.Throws<InvalidDataException>(() => scene.DeleteSceneLeaf(text, scene.GetNode("Crate").Identity));
    }

    [Fact]
    public void Plain_leaf_rename_patches_only_its_name_and_preserves_other_entities()
    {
        var scene = Parse(PlainScene);
        var identity = scene.GetNode("Crate").Identity;
        var result = scene.RenameSceneLeaf(PlainScene, identity, "Display Crate");
        Assert.Equal("Display Crate", result.Path);
        Assert.Equal(PlainScene.Replace("name=\"Crate\"", "name=\"Display Crate\""), result.Text);
        Assert.Throws<InvalidDataException>(() => scene.RenameSceneLeaf(PlainScene, identity, "other"));
        Assert.Throws<InvalidDataException>(() => scene.RenameSceneLeaf(PlainScene, identity, "../other"));
        Assert.Throws<IOException>(() => scene.RenameSceneLeaf(PlainScene + "\n", identity, "Changed"));
        Assert.Equal(PlainScene, scene.RenameSceneLeaf(PlainScene, identity, "Crate").Text);
    }

    private const string CreatedWorldScene = "[gd_scene format=3]\n\n"
        + "[node name=\"World\" type=\"Node2D\"]\n"
        + "metadata/_9to1_level = true\n"
        + "metadata/_9to1_lighting_style = \"in_world\"\n\n"
        + "[node name=\"CrateFixture\" type=\"Node2D\" parent=\".\"]\n";

    [Fact]
    public void Default_created_scene_can_rename_and_delete_its_plain_leaf_without_touching_metadata()
    {
        var scene = Parse(CreatedWorldScene);
        var entity = scene.GetNode("CrateFixture").Identity;
        Assert.True(scene.CanChangePlainSceneLeaf("CrateFixture"));
        Assert.False(scene.CanChangePlainSceneLeaf("."));
        var renamed = scene.RenameSceneLeaf(CreatedWorldScene, entity, "CrateNew");
        Assert.Equal(CreatedWorldScene.Replace("CrateFixture", "CrateNew"), renamed.Text);
        Assert.Equal(CreatedWorldScene[..CreatedWorldScene.IndexOf("[node name=\"CrateFixture\"", StringComparison.Ordinal)],
            scene.DeleteSceneLeaf(CreatedWorldScene, entity));
    }

    private const string ReparentScene = "[gd_scene format=3]\n\n"
        + "[node name=\"World\" type=\"Node2D\"]\n"
        + "metadata/_9to1_level = true\n"
        + "metadata/_9to1_lighting_style = \"in_world\"\n\n"
        + "[node name=\"ParentBox\" type=\"Node2D\" parent=\".\"]\n\n"
        + "[node name=\"Leaf\" type=\"Node2D\" parent=\"ParentBox\"]\n"
        + "position = Vector2(4, 5)\n\n"
        + "[node name=\"GrandLeaf\" type=\"Node\" parent=\"ParentBox/Leaf\"]\n\n"
        + "[node name=\"Other\" type=\"Node2D\" parent=\".\"]\n";

    [Fact]
    public void Plain_subtree_reparent_rewrites_parents_and_moves_its_sections_after_the_new_parent()
    {
        var scene = Parse(ReparentScene);
        var leaf = scene.GetNode("ParentBox/Leaf").Identity;
        Assert.True(scene.CanReparentSceneNode("ParentBox/Leaf", "."));
        Assert.True(scene.CanReparentSceneNodeToAnyParent("ParentBox/Leaf"));
        Assert.False(scene.CanReparentSceneNode(".", "ParentBox"));
        Assert.False(scene.CanReparentSceneNode("ParentBox/Leaf", "ParentBox/Leaf"));
        Assert.False(scene.CanReparentSceneNode("ParentBox/Leaf", "ParentBox/Leaf/GrandLeaf"));
        Assert.False(scene.CanReparentSceneNode("ParentBox/Leaf", "Missing"));

        var changed = scene.ReparentSceneNode(ReparentScene, leaf, ".");
        var parsed = Parse(changed);
        Assert.Equal([".", "Leaf", "Leaf/GrandLeaf", "Other", "ParentBox"],
            parsed.Nodes.Select(n => n.NodePath).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(".", parsed.GetNode("Leaf").Parent);
        Assert.Equal("Leaf", parsed.GetNode("Leaf/GrandLeaf").Parent);
        // Godot requires a parent section before its children: Leaf's block
        // now sits immediately after the World root block, before ParentBox.
        Assert.True(changed.IndexOf("name=\"Leaf\"", StringComparison.Ordinal)
            < changed.IndexOf("name=\"ParentBox\"", StringComparison.Ordinal));
        Assert.Throws<IOException>(() => scene.ReparentSceneNode(ReparentScene + "\n", leaf, "."));
    }

    [Fact]
    public void Plain_subtree_reorder_swaps_adjacent_sibling_blocks_and_round_trips()
    {
        var scene = Parse(ReparentScene);
        var parentBox = scene.GetNode("ParentBox").Identity;
        var other = scene.GetNode("Other").Identity;
        Assert.True(scene.CanReorderSceneNode("ParentBox", 1));
        Assert.False(scene.CanReorderSceneNode("ParentBox", -1));
        Assert.True(scene.CanReorderSceneNode("Other", -1));
        Assert.False(scene.CanReorderSceneNode("Other", 1));
        Assert.False(scene.CanReorderSceneNode("ParentBox/Leaf", 1));
        Assert.False(scene.CanReorderSceneNode(".", 1));
        Assert.False(scene.CanReorderSceneNode("ParentBox", 0));
        Assert.False(scene.CanReorderSceneNode("ParentBox", 2));

        var swapped = scene.ReorderSceneNode(ReparentScene, parentBox, 1);
        var parsed = Parse(swapped);
        Assert.Equal(["Other", "ParentBox"],
            parsed.Nodes.Where(n => n.Parent == ".").Select(n => n.Name).ToList());
        Assert.Equal("ParentBox", parsed.GetNode("ParentBox/Leaf").Parent);
        Assert.Equal(new[] { ".", "ParentBox", "ParentBox/Leaf", "ParentBox/Leaf/GrandLeaf", "Other" }
            .OrderBy(x => x, StringComparer.Ordinal),
            parsed.Nodes.Select(n => n.NodePath).OrderBy(x => x, StringComparer.Ordinal));
        Assert.True(swapped.IndexOf("name=\"Other\"", StringComparison.Ordinal)
            < swapped.IndexOf("name=\"ParentBox\"", StringComparison.Ordinal));
        Assert.Equal(ReparentScene, parsed.ReorderSceneNode(swapped, parsed.GetNode("ParentBox").Identity, -1));
        Assert.Throws<IOException>(() => scene.ReorderSceneNode(ReparentScene + "\n", other, -1));
        Assert.Throws<InvalidDataException>(() => scene.ReorderSceneNode(ReparentScene, parentBox, -1));
    }

    [Fact]
    public void Reorder_refuses_a_scripted_scene()
    {
        var scene = Parse(ExportScene + "[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\n");
        Assert.False(scene.CanReorderSceneNode("Crate", 1));
        Assert.False(scene.CanReorderSceneNode("Crate", -1));
    }

    [Fact]
    public void Reorder_swaps_siblings_in_a_scripted_scene_without_touching_scripts()
    {
        // Block swapping only trades the two subtrees' bytes, so a scripted
        // root (where transform edits already work) reorders safely too.
        var source = ExportScene
            + "[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\n\n"
            + "[node name=\"Ball\" type=\"Node2D\" parent=\".\"]\n";
        var scene = Parse(source);
        if (!scene.IsEditable) return;
        var crate = scene.GetNode("Crate").Identity;
        Assert.True(scene.CanReorderSceneNode("Crate", 1));
        var swapped = scene.ReorderSceneNode(source, crate, 1);
        Assert.Equal(["Ball", "Crate"],
            Parse(swapped).Nodes.Where(n => n.Parent == ".").Select(n => n.Name).ToList());
        Assert.Contains("script = ExtResource(\"1\")", swapped);
    }

    [Fact]
    public void Reparent_refuses_a_scripted_scene()
    {
        var scene = Parse(ExportScene + "[node name=\"Crate\" type=\"Node2D\" parent=\".\"]\n");
        Assert.False(scene.CanReparentSceneNode("Crate", "."));
        Assert.False(scene.CanReparentSceneNodeToAnyParent("Crate"));
    }

    [Theory]
    [InlineData("metadata/_9to1_level = true", "metadata/_9to1_level = false")]
    [InlineData("metadata/_9to1_lighting_style = \"in_world\"", "metadata/_9to1_lighting_style = \"lit\"")]
    [InlineData("metadata/_9to1_lighting_style = \"in_world\"", "metadata/_9to1_lighting_style = NodePath(\"CrateFixture\")")]
    [InlineData("metadata/_9to1_level = true", "metadata/_9to1_level = true\nmetadata/_9to1_level = true")]
    [InlineData("metadata/_9to1_level = true", "metadata/target = \"CrateFixture\"")]
    [InlineData("parent=\".\"]\n", "parent=\".\"]\nmetadata/_9to1_level = true\n")]
    public void Known_root_metadata_exception_does_not_bypass_reference_safety(string original, string changed)
    {
        var scene = Parse(CreatedWorldScene.Replace(original, changed));
        Assert.False(scene.CanChangePlainSceneLeaf("CrateFixture"));
    }

    private const string ExportScene = "[gd_scene format=3]\r\n"
        + "[ext_resource type=\"Script\" path=\"res://Player.cs\" id=\"1\"]\r\n"
        + "[node name=\"World\" type=\"Node2D\"]\r\nscript = ExtResource(\"1\")\r\n";
    private const string ExportScript = """
        using Godot;
        public partial class Player : global::Godot.Node2D
        {
            [global::Godot.Export] public bool Enabled { get; set; } = true;
            [global::Godot.Export] public int Points { get; set; } = 10;
            [global::Godot.Export] public string Label { get; set; } = "Start";
            public static bool StaticValue { get; set; } = true;
            [global::Godot.Export] public int Computed { get; set; } = Calculation();
            [Export] public int Ambiguous { get; set; } = 10;
            private static int Calculation() => 7;
        }
        """;

    private static GodotSourceSnapshot ExportSnapshot(string source, string path = "Player.cs") => new(
        path, source, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant(), false);

    [Fact]
    public void CSharp_export_candidate_reads_only_plain_literals_and_updates_exact_scene_draft()
    {
        var scene = Parse(ExportScene);
        var node = scene.GetNode(".").Identity;
        var script = ExportSnapshot(ExportScript);
        var exports = scene.InspectLocalCsharpExportLiterals(ExportScene, node, script);
        Assert.Equal(new[] { "Enabled", "Points", "Label" }, exports.Select(item => item.Name));
        var withPoints = scene.ApplyLocalCsharpExportLiteral(ExportScene, node, script, "Points", -15);
        Assert.Equal(ExportScene + "Points = -15\r\n", withPoints);
        var withChanged = Parse(withPoints).ApplyLocalCsharpExportLiteral(withPoints, node, script, "Points", 21);
        Assert.Equal(ExportScene + "Points = 21\r\n", withChanged);
        Assert.Throws<InvalidDataException>(() => scene.ApplyLocalCsharpExportLiteral(ExportScene, node, script, "Points", 21.5));
        Assert.Throws<InvalidDataException>(() => scene.InspectLocalCsharpExportLiterals(ExportScene, node,
            ExportSnapshot(ExportScript, "Other.cs")));
        Assert.Throws<IOException>(() => scene.InspectLocalCsharpExportLiterals(ExportScene, node, script with { Sha256 = "bad" }));
        var bound = ExportScene + "Points = NodePath(\"Other\")\r\n";
        Assert.DoesNotContain(Parse(bound).InspectLocalCsharpExportLiterals(bound, node, script), item => item.Name == "Points");
    }

    [Fact]
    public void Actual_nodes_basis_resources_and_parent_transform_are_read_without_normalising_source()
    {
        var document = Parse(Scene);
        Assert.True(document.IsEditable);
        Assert.Equal(Scene, document.SourceText);
        Assert.Equal(2, document.Nodes.Count);
        var parent = document.GetNode(".");
        var child = document.GetNode("ImportedCrate");
        Assert.Equal("ActualRoot", parent.Name);
        Assert.Equal("scripts/player.gd", child.ScriptPath);
        Assert.Equal(new Vector3(10, 20, 30), parent.Position);
        Near(new(0, 90, 0), parent.RotationDegrees!.Value);
        Near(new(2, 3, 4), parent.Scale!.Value);
        Near(new(22, 26, 28), Vector3.Transform(Vector3.Zero, child.LocalTransform * parent.LocalTransform));
        Assert.Equal(GodotPrimitiveMeshKind.Box, child.Mesh!.Kind);
        Assert.Equal(new Vector3(2, 4, 6), child.Mesh.Size);
        Assert.Equal("hello; world", child.Property("label")!.Text);
        var raw = child.Property("speed")!;
        Assert.Equal("7.500", Scene.Substring(raw.ValueSpan.Start, raw.ValueSpan.Length));
        Assert.False(child.Property("metadata/unknown")!.IsEditable);
        Assert.Equal(child.Identity, Parse(Scene + "; later harmless comment\n").GetNode(child.NodePath).Identity);
    }

    [Fact]
    public void Position_edit_changes_only_selected_origin_token_and_retains_mixed_line_endings()
    {
        var document = Parse(Scene); var child = document.GetNode("ImportedCrate");
        Assert.Equal(Scene, document.SetPosition(Scene, child.Identity, child.Position));
        var edited = document.SetPosition(Scene, child.Identity, new Vector3(8, 2, 3));
        Assert.Equal(Scene.Replace(", 1, 2.0, 3) ; keep exact basis", ", 8, 2.0, 3) ; keep exact basis", StringComparison.Ordinal), edited);
        Assert.Equal(new Vector3(8, 2, 3), Parse(edited).GetNode(child.NodePath).Position);
        Assert.Equal(child.Identity, Parse(edited).GetNode(child.NodePath).Identity);
    }

    [Fact]
    public void Rotation_and_scale_use_Godot_YXZ_and_preserve_existing_origin_lexemes()
    {
        var document = Parse(Scene); var root = document.GetNode(".");
        var rotated = document.SetRotationDegrees(Scene, root.Identity, new Vector3(15, 25, 35));
        Assert.Contains(", 10, 20, 30)\r\n", rotated);
        var changed = Parse(rotated).GetNode(".");
        Near(new(15, 25, 35), changed.RotationDegrees!.Value);
        Near(new(2, 3, 4), changed.Scale!.Value);
        var scaled = Parse(rotated).SetScale(rotated, changed.Identity, new Vector3(5, 6, 7));
        var final = Parse(scaled).GetNode(".");
        Near(new(15, 25, 35), final.RotationDegrees!.Value);
        Near(new(5, 6, 7), final.Scale!.Value);
        Assert.Equal(new Vector3(10, 20, 30), final.Position);
        Assert.EndsWith(Scene[Scene.IndexOf("[node name=\"ImportedCrate\"", StringComparison.Ordinal)..], scaled);
    }

    [Fact]
    public void Transform2D_keeps_its_real_basis_when_translated_and_direct_components_remain_separate()
    {
        const string text = "[gd_scene format=3]\n[node name=\"Canvas\" type=\"Node2D\"]\n" +
            "transform = Transform2D(0, 2, -3, 0, 40.0, 50) ; actual rotation and scale\n";
        var document = Parse(text); var node = document.GetNode(".");
        Near(new(0, 0, 90), node.RotationDegrees!.Value); Near(new(2, 3, 1), node.Scale!.Value);
        var edited = document.SetPosition(text, node.Identity, new Vector2(40, 75));
        Assert.Equal(text.Replace("40.0, 50)", "40.0, 75)", StringComparison.Ordinal), edited);
        Assert.Throws<InvalidDataException>(() => document.SetPosition(text, node.Identity, new Vector3(1, 2, 3)));
        const string direct = "[gd_scene format=3]\n[node name=\"Sprite\" type=\"Sprite2D\"]\nposition = Vector2(12, 34)\nrotation = 0.25\nscale = Vector2(2, 4)\n";
        var simple = Parse(direct); var selected = simple.GetNode(".");
        var moved = simple.SetPosition(direct, selected.Identity, new Vector2(18, 34));
        Assert.Contains("rotation = 0.25\nscale = Vector2(2, 4)\n", moved);
        var rotated = simple.SetRotationDegrees(direct, selected.Identity, new Vector3(0, 0, 180));
        Near(new(0, 0, 180), Parse(rotated).GetNode(".").RotationDegrees!.Value);
    }

    [Fact]
    public void Sheared_basis_is_not_replaced_by_an_invented_rotation_or_scale()
    {
        const string text = "[gd_scene format=3]\n[node name=\"Sheared\" type=\"Node3D\"]\ntransform = Transform3D(1, 0, 0, 0.5, 1, 0, 0, 0, 1, 4, 5, 6)\n";
        var document = Parse(text); var node = document.GetNode(".");
        Assert.True(node.HasSupportedTransform); Assert.Null(node.RotationDegrees); Assert.Null(node.Scale);
        Assert.Contains("shear", node.TransformNotice);
        Assert.Throws<InvalidDataException>(() => document.SetRotationDegrees(text, node.Identity, Vector3.Zero));
        Assert.Equal(text.Replace(", 4, 5, 6)", ", 9, 5, 6)", StringComparison.Ordinal),
            document.SetPosition(text, node.Identity, new Vector3(9, 5, 6)));
    }

    [Fact]
    public void Exported_scalar_edits_preserve_all_unselected_text_and_reject_stale_or_wrong_identity()
    {
        var document = Parse(Scene); var node = document.GetNode("ImportedCrate");
        Assert.Equal(Scene.Replace("speed = 7.500", "speed = 9.25", StringComparison.Ordinal),
            document.EditProperty(Scene, node.Identity, "speed", "9.25"));
        Assert.Equal(Scene.Replace("enabled = true", "enabled = false", StringComparison.Ordinal),
            document.EditProperty(Scene, node.Identity, "enabled", "false"));
        Assert.Throws<IOException>(() => document.EditProperty(Scene + "; changed", node.Identity, "speed", "1"));
        Assert.Throws<InvalidDataException>(() => document.EditProperty(Scene, node.Identity with { SceneRelativePath = "other.tscn" }, "speed", "1"));
        Assert.Throws<InvalidDataException>(() => document.EditProperty(Scene, node.Identity with { ProjectRoot = ProjectRoot + "-other" }, "speed", "1"));
        Assert.Throws<InvalidDataException>(() => document.EditProperty(Scene, node.Identity, "not_exported", "1"));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e100")]
    [InlineData("7\n[node name=\"Injected\"]")]
    [InlineData("load(\"res://code.gd\")")]
    [InlineData("true")]
    public void Unsafe_or_wrong_type_scalar_edits_do_not_produce_source(string value)
    {
        var document = Parse(Scene);
        Assert.Throws<InvalidDataException>(() => document.EditProperty(Scene, document.GetNode("ImportedCrate").Identity, "speed", value));
        Assert.Equal(Scene, document.SourceText);
    }

    [Theory]
    [InlineData("[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\nspeed = 1\nspeed = 2\n")]
    [InlineData("[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\n[node name=\"Duplicate\" type=\"Node3D\"]\n")]
    [InlineData("[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\nmetadata/broken = [1, 2)\n")]
    [InlineData("[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\nmetadata/broken = \"unfinished\n")]
    public void Ambiguous_or_structurally_malformed_nodes_are_read_only(string text)
    {
        var document = Parse(text);
        var node = Assert.Single(document.Nodes, n => n.NodePath == ".");
        Assert.False(node.IsEditable);
        Assert.Throws<InvalidDataException>(() => document.SetPosition(text, node.Identity, new Vector3(1, 2, 3)));
    }

    [Fact]
    public void Multiline_builtin_script_and_fake_headers_are_preserved_without_execution()
    {
        var absentProject = Path.Combine(Path.GetTempPath(), "9to1-never-execute-" + Guid.NewGuid().ToString("N"));
        const string text = "[gd_scene format=3]\n[sub_resource type=\"GDScript\" id=\"embedded\"]\n" +
            "script/source = \"extends Node\n# [node name=\\\"Fake\\\" type=\\\"Node3D\\\"]\nfunc _ready():\n    OS.execute(\\\"never-run\\\", [])\n\"\n" +
            "[node name=\"Real\" type=\"Node3D\"]\nscript = SubResource(\"embedded\")\nspeed = 2\n";
        var document = GodotSceneDocument.Parse(absentProject, "scene.tscn", text);
        Assert.Equal("Real", Assert.Single(document.Nodes).Name);
        var edited = document.EditProperty(text, document.Nodes[0].Identity, "speed", "3");
        Assert.Equal(text.Replace("speed = 2", "speed = 3", StringComparison.Ordinal), edited);
        Assert.False(Directory.Exists(absentProject));
    }

    [Fact]
    public void Hud_text_anchor_offsets_and_fixed_width_address_the_same_real_Control()
    {
        const string text = "[gd_scene format=3]\r\n[node name=\"HUD\" type=\"Control\"]\r\n" +
            "[node name=\"Score\" type=\"Label\" parent=\".\"]\r\ntext = \"Score: 0\" ; preserve\r\n" +
            "anchor_left = 1.0\r\nanchor_right = 1.0\r\noffset_left = -150\r\noffset_top = 20\r\noffset_right = -20\r\noffset_bottom = 50\r\n";
        var document = Parse(text); var node = document.GetNode("Score");
        Assert.Equal(new GodotControlRect(1130, 20, 130, 30), node.Control!.ResolveRect(new(1280, 720)));
        var label = document.SetControlText(text, node.Identity, "Score: 1\nReady");
        Assert.Contains("text = \"Score: 1\\nReady\" ; preserve\r\n", label);
        var width = document.SetControlWidth(text, node.Identity, 150);
        Assert.Equal(text.Replace("offset_right = -20", "offset_right = 0", StringComparison.Ordinal), width);
        var anchored = document.SetControlAnchors(text, node.Identity, 0, 0, 0, 0);
        Assert.Equal(node.Identity, Parse(anchored).GetNode("Score").Identity);
        Assert.Equal(new GodotControlRect(-150, 20, 130, 30), Parse(anchored).GetNode("Score").Control!.ResolveRect(new(1280, 720)));
        var moved = document.SetControlOffsets(text, node.Identity, -160, 25, -30, 55);
        Assert.Equal(new GodotControlRect(1120, 25, 130, 30), Parse(moved).GetNode("Score").Control!.ResolveRect(new(1280, 720)));
    }

    [Fact]
    public void Container_layout_and_stretched_width_are_not_silently_reinterpreted()
    {
        const string text = "[gd_scene format=3]\n[node name=\"HUD\" type=\"Label\"]\nlayout_mode = 2\ntext = \"Container label\"\n";
        var document = Parse(text); var node = document.GetNode(".");
        Assert.False(node.Control!.IsSupported);
        Assert.Throws<InvalidDataException>(() => document.SetControlWidth(text, node.Identity, 100));
        Assert.Contains("text = \"New text\"", document.SetControlText(text, node.Identity, "New text"));
        const string stretched = "[gd_scene format=3]\n[node name=\"HUD\" type=\"Control\"]\nanchor_right = 1\n";
        var stretch = Parse(stretched);
        Assert.Null(stretch.GetNode(".").Control!.Width);
        Assert.Throws<InvalidDataException>(() => stretch.SetControlWidth(stretched, stretch.GetNode(".").Identity, 100));
    }

    [Fact]
    public void Missing_default_properties_are_inserted_without_rewriting_a_header_or_final_newline()
    {
        const string text = "[gd_scene format=3]\r\n[node name=\"Root\" type=\"Node3D\"] ; final comment";
        var document = Parse(text); var root = document.GetNode(".");
        var changed = document.SetPosition(text, root.Identity, new Vector3(1, 2, 3));
        Assert.Equal(text + "\r\nposition = Vector3(1, 2, 3)", changed);
        Assert.Equal(new Vector3(1, 2, 3), Parse(changed).GetNode(".").Position);
        Assert.Throws<InvalidDataException>(() => document.SetPosition(text, root.Identity, new Vector3(float.NaN, 0, 0)));
        Assert.Throws<InvalidDataException>(() => GodotSceneDocument.Parse(ProjectRoot, "../outside.tscn", text));
        Assert.Throws<InvalidDataException>(() => Parse(new string('x', GodotSceneDocument.MaximumSourceBytes + 1)));
    }

    [Fact]
    public void Primitive_defaults_and_Control_minimum_size_follow_declared_resource_and_layout_data()
    {
        const string text = "[gd_scene format=3]\n[sub_resource type=\"QuadMesh\" id=\"quad\"]\n" +
            "[sub_resource type=\"CylinderMesh\" id=\"cone\"]\ntop_radius = 0\nbottom_radius = 2\nheight = 5\n" +
            "[node name=\"Quad\" type=\"MeshInstance3D\"]\nmesh = SubResource(\"quad\")\n" +
            "[node name=\"Cone\" type=\"MeshInstance3D\" parent=\".\"]\nmesh = SubResource(\"cone\")\n" +
            "[node name=\"Label\" type=\"Label\" parent=\".\"]\noffset_right = 20\noffset_bottom = 10\n" +
            "custom_minimum_size = Vector2(100, 30)\ngrow_horizontal = 2\ngrow_vertical = 0\n";
        var document = Parse(text);
        Assert.Equal(GodotPrimitiveMeshKind.Quad, document.GetNode(".").Mesh!.Kind);
        Assert.Equal(new Vector3(1, 1, 0), document.GetNode(".").Mesh!.Size);
        Assert.Equal(2, document.GetNode(".").Mesh!.PlaneOrientation);
        var cone = document.GetNode("Cone").Mesh!;
        Assert.Equal(0, cone.TopRadius); Assert.Equal(2, cone.BottomRadius); Assert.Equal(new Vector3(4, 5, 4), cone.Size);
        Assert.Equal(new GodotControlRect(-40, -20, 100, 30), document.GetNode("Label").Control!.ResolveRect(new(1280, 720)));
    }

    [Fact]
    public void Node_addition_is_unique_registered_and_preserves_connection_text()
    {
        const string text = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node3D\"]\n" +
            "[node name=\"Button\" type=\"Button\" parent=\".\"]\n" +
            "[connection signal=\"pressed\" from=\"Button\" to=\".\" method=\"_on_pressed\"]\n";
        var document = Parse(text); var root = document.GetNode(".");
        var added = document.AddNode(text, root.Identity, "NewMarker", "Marker3D");
        Assert.Equal("Marker3D", Parse(added).GetNode("NewMarker").Type);
        Assert.EndsWith(text[text.IndexOf("[connection", StringComparison.Ordinal)..], added);
        Assert.Throws<InvalidDataException>(() => document.AddNode(text, root.Identity, "Button", "Button"));
        Assert.Throws<InvalidDataException>(() => document.AddNode(text, root.Identity, "New", "UnregisteredScript"));
        Assert.Throws<InvalidDataException>(() => document.AddNode(text, root.Identity, "../Elsewhere", "Node3D"));
        Assert.Throws<InvalidDataException>(() => document.AddNode(text, root.Identity, "Would.Be.Renamed", "Node3D"));
    }

    [Fact]
    public void Duplicate_entity_copies_supported_children_and_rewrites_only_parent_links()
    {
        const string text = "[gd_scene format=3]\r\n" +
            "[node name=\"Level\" type=\"Node3D\"]\r\n" +
            "[node name=\"Player\" type=\"CharacterBody3D\" parent=\".\"]\r\n" +
            "speed = 7.5 ; authored\r\n" +
            "[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"Player\"]\r\n" +
            "visible = false\r\n" +
            "[node name=\"Camera\" type=\"Camera3D\" parent=\".\"]\r\n";
        var document = Parse(text);
        var player = document.GetNode("Player");
        var result = document.DuplicateNode(text, player.Identity);
        Assert.Equal("Player2", result.NodePath);
        Assert.Equal(text, document.SourceText);
        var camera = text.IndexOf("[node name=\"Camera\"", StringComparison.Ordinal);
        Assert.Equal(text[..camera], result.Text[..camera]);
        Assert.EndsWith(text[camera..], result.Text);
        Assert.Contains("[node name=\"Player2\" type=\"CharacterBody3D\" parent=\".\"]\r\nspeed = 7.5 ; authored\r\n", result.Text);
        Assert.Contains("[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"Player2\"]\r\nvisible = false\r\n", result.Text);
        Assert.Contains("[node name=\"Player\" type=\"CharacterBody3D\" parent=\".\"]\r\nspeed = 7.5 ; authored\r\n", result.Text);

        var next = Parse(result.Text);
        var copy = next.GetNode("Player2");
        Assert.Equal("CharacterBody3D", copy.Type);
        Assert.Equal(7.5, copy.Property("speed")!.Number);
        Assert.Equal("Player", next.GetNode("Player/Mesh").Parent);
        Assert.Equal("Player2", next.GetNode("Player2/Mesh").Parent);
        Assert.True(next.IsEditable);
        var again = next.DuplicateNode(result.Text, next.GetNode("Player").Identity);
        Assert.Equal("Player3", again.NodePath);
        Assert.Equal(new[] { ".", "Camera", "Player", "Player/Mesh", "Player2", "Player2/Mesh", "Player3", "Player3/Mesh" },
            Parse(again.Text).Nodes.Select(node => node.NodePath).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void CopyNodeText_returns_the_subtree_declaration_without_changing_the_scene()
    {
        const string text = "[gd_scene format=3]\n" +
            "[node name=\"Level\" type=\"Node3D\"]\n" +
            "[node name=\"Player\" type=\"CharacterBody3D\" parent=\".\"]\n" +
            "speed = 7.5 ; authored\n" +
            "[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"Player\"]\n" +
            "visible = false\n" +
            "[node name=\"Camera\" type=\"Camera3D\" parent=\".\"]\n";
        var document = Parse(text);
        var copied = document.CopyNodeText("Player");
        Assert.Contains("[node name=\"Player\" type=\"CharacterBody3D\" parent=\".\"]\nspeed = 7.5 ; authored\n", copied);
        Assert.Contains("[node name=\"Mesh\" type=\"MeshInstance3D\" parent=\"Player\"]\nvisible = false", copied);
        Assert.DoesNotContain("Camera", copied);
        Assert.Equal(text, document.SourceText);
        Assert.Equal(4, document.Nodes.Count);
        Assert.Throws<InvalidDataException>(() => document.CopyNodeText("Missing"));
    }

    [Fact]
    public void Duplicate_entity_refuses_the_root_linked_scenes_connections_and_ambiguous_declarations()
    {
        const string root = "[gd_scene format=3]\n[node name=\"Level\" type=\"Node3D\"]\n";
        var rootDocument = Parse(root);
        Assert.Contains("root cannot be duplicated",
            Assert.Throws<InvalidDataException>(() => rootDocument.DuplicateNode(root, rootDocument.GetNode(".").Identity)).Message);
        Assert.Contains("root cannot be duplicated", rootDocument.DuplicateBlocker("."));

        const string linked = "[gd_scene format=3]\n" +
            "[ext_resource type=\"PackedScene\" path=\"res://crate.tscn\" id=\"1_crate\"]\n" +
            "[node name=\"Level\" type=\"Node3D\"]\n" +
            "[node name=\"Crate\" instance=ExtResource(\"1_crate\") parent=\".\"]\n";
        var linkedDocument = Parse(linked);
        Assert.Contains("linked or inherited scene instance",
            Assert.Throws<InvalidDataException>(() => linkedDocument.DuplicateNode(linked, linkedDocument.GetNode("Crate").Identity)).Message);
        Assert.Contains("linked or inherited scene instance", linkedDocument.DuplicateBlocker("Crate"));

        const string connected = "[gd_scene format=3]\n[node name=\"Level\" type=\"Node3D\"]\n" +
            "[node name=\"Button\" type=\"Button\" parent=\".\"]\n" +
            "[connection signal=\"pressed\" from=\"Button\" to=\".\" method=\"_on_pressed\"]\n";
        var connectedDocument = Parse(connected);
        Assert.Contains("signal connection",
            Assert.Throws<InvalidDataException>(() => connectedDocument.DuplicateNode(connected, connectedDocument.GetNode("Button").Identity)).Message);
        Assert.Contains("signal connection", connectedDocument.DuplicateBlocker("Button"));

        const string owned = "[gd_scene format=3]\n[node name=\"Level\" type=\"Node3D\"]\n" +
            "[node name=\"Player\" type=\"Node3D\" parent=\".\" owner=\"..\"]\n";
        var ownedDocument = Parse(owned);
        Assert.Contains("engine owner or sibling index", ownedDocument.DuplicateBlocker("Player"));

        const string ambiguous = "[gd_scene format=3]\n[node name=\"Level\" type=\"Node3D\"]\n" +
            "[node name=\"Player\" type=\"Node3D\" parent=\".\"]\nspeed = 1\nspeed = 2\n";
        var ambiguousDocument = Parse(ambiguous);
        Assert.Contains("ambiguous", ambiguousDocument.DuplicateBlocker("Player"));
    }

    [Fact]
    public async Task Native_property_draft_uses_existing_atomic_save_and_conflict_detection_without_running_scripts()
    {
        var root = Path.Combine(Path.GetTempPath(), "9to1-scene-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "scene.tscn");
            await File.WriteAllBytesAsync(path, [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(Scene)], TestContext.Current.CancellationToken);
            var workspace = new LocalGodotProjectWorkspace();
            var baseline = await workspace.ReadAsync(root, "scene.tscn", TestContext.Current.CancellationToken);
            var document = GodotSceneDocument.Parse(root, "scene.tscn", baseline.Text);
            var draft = document.EditProperty(baseline.Text, document.GetNode("ImportedCrate").Identity, "speed", "12");
            Assert.Equal(baseline.Text, (await workspace.ReadAsync(root, "scene.tscn", TestContext.Current.CancellationToken)).Text);
            var saved = await workspace.SaveAsync(root, baseline, draft, TestContext.Current.CancellationToken);
            Assert.Equal(draft, saved.Text); Assert.True(saved.Utf8Bom);
            Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, (await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken))[..3]);
            var external = draft + "; external change\r\n";
            await File.WriteAllTextAsync(path, external, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => workspace.SaveAsync(root, saved, draft + "; my later draft", TestContext.Current.CancellationToken));
            Assert.Equal(external, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < .002f,
        $"Expected {expected}; actual {actual}.");
}
