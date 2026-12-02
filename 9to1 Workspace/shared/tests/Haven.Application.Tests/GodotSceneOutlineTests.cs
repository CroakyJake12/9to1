using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotSceneOutlineTests
{
    [Fact]
    public void Reads_real_scene_declarations_and_resolves_scripts_and_scene_instances()
    {
        const string scene = """
            [gd_scene load_steps=4 format=3 uid="uid://sample"]

            [ext_resource type="Script" path="res://scripts/player.gd" id="1_player"]
            [ext_resource type="PackedScene" path="res://scenes/props/box.tscn" id="2_box"]
            [ext_resource type="Texture2D" path="res://art/box.png" id="3_art"]

            [node name="Main" type="Node2D"]
            [node name="Player" type="CharacterBody2D" parent="." groups=["characters", "friendly characters"]]
            script = ExtResource("1_player")
            [node name="Sprite" type="Sprite2D" parent="Player"]
            texture = ExtResource("3_art")
            [node name="Box" parent="." instance=ExtResource("2_box")]
            """;
        var outline = GodotSceneOutline.Parse(scene, "scenes/main.tscn");
        Assert.Equal(4, outline.Nodes.Count);
        Assert.Equal(3, outline.Resources.Count);
        Assert.False(outline.Truncated);
        Assert.Equal(".", outline.Nodes[0].NodePath);
        Assert.Equal("Player", outline.Nodes[1].NodePath);
        Assert.Equal("CharacterBody2D", outline.Nodes[1].Type);
        Assert.Equal("scripts/player.gd", outline.Nodes[1].ScriptPath);
        Assert.Equal("Player/Sprite", outline.Nodes[2].NodePath);
        Assert.Null(outline.Nodes[2].ScriptPath);
        Assert.Equal("scenes/props/box.tscn", outline.Nodes[3].InstancePath);
        Assert.Null(outline.Nodes[3].Type);
        Assert.Contains(outline.Warnings, x => x.Contains("not expanded", StringComparison.Ordinal));
    }

    [Fact]
    public void Quotes_brackets_and_escapes_do_not_split_node_names_or_parent_attributes()
    {
        const string scene = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n" +
            "[node name=\"Room [A] \\\"North\\\"\" type=\"Node\" parent=\".\"]\n" +
            "[node name=\"Child\" type=\"Node\" parent=\"Room [A] \\\"North\\\"\"]\n";
        var outline = GodotSceneOutline.Parse(scene);
        Assert.Equal("Room [A] \"North\"", outline.Nodes[1].Name);
        Assert.Equal("Room [A] \"North\"/Child", outline.Nodes[2].NodePath);
        Assert.Equal(4, outline.Nodes[2].SourceLine);
        Assert.Empty(outline.Warnings);
    }

    [Fact]
    public void Format_two_integer_ids_and_relative_resources_are_resolved_from_the_scene_folder()
    {
        const string scene = "[gd_scene load_steps=2 format=2]\n" +
            "[ext_resource path=\"../scripts/Main.gd\" type=\"Script\" id=1]\n" +
            "[node name=\"Root\" type=\"Node\"]\nscript = ExtResource( 1 )\n";
        var outline = GodotSceneOutline.Parse(scene, "scenes/Main.tscn");
        Assert.Equal("scripts/Main.gd", Assert.Single(outline.Nodes).ScriptPath);
        Assert.Equal("scripts/Main.gd", Assert.Single(outline.Resources).RelativePath);
        Assert.Null(Assert.Single(GodotSceneOutline.Parse(scene).Nodes).ScriptPath);
    }

    [Fact]
    public void Comments_and_unicode_escapes_preserve_resource_identity()
    {
        const string scene = "; Before header\n[gd_scene format=3] ; scene\n" +
            "[ext_resource type=\"Script\" path=\"res://scripts/caf\\u00e9.gd\" id=\"s;1\"] ; external\n" +
            "[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"s;1\") ; comment with )\n";
        var outline = GodotSceneOutline.Parse(scene);
        Assert.Equal("scripts/café.gd", Assert.Single(outline.Nodes).ScriptPath);
        Assert.Empty(outline.Warnings);
    }

    [Theory]
    [InlineData("res://../outside.gd")]
    [InlineData("../../outside.gd")]
    [InlineData("/tmp/outside.gd")]
    [InlineData("res://.godot/cache.gd")]
    [InlineData("uid://unresolved")]
    public void Resource_links_cannot_escape_the_selected_project(string reference)
    {
        var scene = "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"" + reference + "\" id=\"s\"]\n" +
            "[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"s\")\n";
        var outline = GodotSceneOutline.Parse(scene, "scenes/Main.tscn");
        Assert.Null(Assert.Single(outline.Nodes).ScriptPath);
        Assert.Null(Assert.Single(outline.Resources).RelativePath);
        Assert.NotEmpty(outline.Warnings);
    }

    [Fact]
    public void Malformed_sections_do_not_attach_script_properties_to_the_previous_node()
    {
        const string scene = "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://right.gd\" id=\"s\"]\n" +
            "[node name=\"Main\" type=\"Node\"]\n[node name=\"unfinished]\nscript = ExtResource(\"s\")\n" +
            "[node name=\"Valid\" type=\"Node\" parent=\".\"]\nscript = ExtResource(\"s\")\n";
        var outline = GodotSceneOutline.Parse(scene);
        Assert.Equal(2, outline.Nodes.Count);
        Assert.Null(outline.Nodes[0].ScriptPath);
        Assert.Equal("right.gd", outline.Nodes[1].ScriptPath);
        Assert.NotEmpty(outline.Warnings);
    }

    [Fact]
    public void Multiline_property_data_is_not_interpreted_as_scene_headers_or_script_bindings()
    {
        const string scene = """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://actual.gd" id="s"]
            [sub_resource type="GDScript" id="BuiltIn"]
            script/source = "extends Node
            # This is text in the embedded script:
            [node name=\"Not a scene node\" type=\"Node\"]
            "
            [node name="Main" type="Node"]
            metadata/example = [
                "script = ExtResource(\"s\")",
                "[node name=\"Still text\"]"
            ]
            [node name="Child" type="Node" parent="."]
            script = ExtResource("s")
            """;
        var outline = GodotSceneOutline.Parse(scene);
        Assert.Equal(2, outline.Nodes.Count);
        Assert.Equal("Main", outline.Nodes[0].Name);
        Assert.Null(outline.Nodes[0].ScriptPath);
        Assert.Equal("actual.gd", outline.Nodes[1].ScriptPath);
        Assert.Empty(outline.Warnings);
    }

    [Fact]
    public void Duplicate_or_builtin_resources_are_not_silently_used_for_navigation()
    {
        const string scene = "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://first.gd\" id=\"s\"]\n" +
            "[ext_resource type=\"Script\" path=\"res://other.gd\" id=\"s\"]\n" +
            "[node name=\"Main\" type=\"Node\"]\nscript = ExtResource(\"s\")\n" +
            "[node name=\"BuiltIn\" type=\"Node\" parent=\".\"]\nscript = SubResource(\"GDScript_1\")\n";
        var outline = GodotSceneOutline.Parse(scene);
        Assert.All(outline.Nodes, node => Assert.Null(node.ScriptPath));
        Assert.Contains(outline.Warnings, x => x.Contains("Duplicate", StringComparison.Ordinal));
        Assert.Contains(outline.Warnings, x => x.Contains("built in", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[gd_resource type=\"Resource\" format=3]\n")]
    [InlineData("[gd_scene format=99]\n[node name=\"Root\" type=\"Node\"]\n")]
    [InlineData("extends Node\n")]
    [InlineData("GDOT\0\0")]
    public void Unsupported_or_non_scene_inputs_report_the_limit_without_inventing_nodes(string text)
    {
        var outline = GodotSceneOutline.Parse(text);
        Assert.Empty(outline.Nodes);
        Assert.NotEmpty(outline.Warnings);
    }

    [Fact]
    public void Large_scene_outlines_and_oversized_input_have_explicit_limits()
    {
        var scene = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n" +
            string.Concat(Enumerable.Range(0, GodotSceneOutline.MaximumNodes).Select(i => $"[node name=\"Node{i}\" type=\"Node\" parent=\".\"]\n"));
        var outline = GodotSceneOutline.Parse(scene);
        Assert.Equal(GodotSceneOutline.MaximumNodes, outline.Nodes.Count);
        Assert.True(outline.Truncated);
        var large = GodotSceneOutline.Parse(new string('x', GodotSceneOutline.MaximumTextCharacters + 1));
        Assert.Empty(large.Nodes);
        Assert.True(large.Truncated);
    }
}
