using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotScenePropertiesTests
{
    private const string Scene = "[gd_scene format=3]\r\n\r\n[node name=\"Root\" type=\"Node3D\"]\r\n" +
        "transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 3.00, 4) ; keep\r\n" +
        "metadata/items = [\r\nposition = Vector2(99, 99)\r\n]\r\n" +
        "[node name=\"Hud\" type=\"Label\" parent=\".\"]\r\ntext = \"A ; label\" ; preserve\r\n" +
        "offset_left = 24.0\r\noffset_top = 3\r\nanchor_left = 0.0\r\nvisible = true\r\n" +
        "[node name=\"Other\" type=\"Node2D\" parent=\".\"]\r\nposition = Vector2(5, 6)\r\n";

    [Fact]
    public void Transform_edit_preserves_all_other_bytes_and_basis()
    {
        var property = Assert.Single(GodotSceneProperties.ReadNode(Scene, "main.tscn", "."));
        Assert.Equal(GodotLiteralKind.Transform3D, property.Kind);
        Assert.Equal(2d, property.Components[9]);
        var changed = GodotSceneProperties.ReplaceComponent(Scene, "main.tscn", ".", property, 9, -6.25);
        Assert.Equal(Scene.Replace("1, 2, 3.00, 4)", "1, -6.25, 3.00, 4)"), changed);
        Assert.Equal(-6.25, Assert.Single(GodotSceneProperties.ReadNode(changed, "main.tscn", ".")).Components[9]);
    }

    [Fact]
    public void Hud_label_and_layout_use_actual_selected_node_and_preserve_comment()
    {
        var props = GodotSceneProperties.ReadNode(Scene, "main.tscn", "Hud");
        Assert.Equal(5, props.Count);
        var label = props.Single(p => p.Name == "text");
        Assert.Equal("A ; label", label.Text);
        var changed = GodotSceneProperties.ReplaceText(Scene, "main.tscn", "Hud", label, "New label");
        Assert.Equal(Scene.Replace("\"A ; label\"", "\"New label\""), changed);
        var left = GodotSceneProperties.ReadNode(changed, "main.tscn", "Hud").Single(p => p.Name == "offset_left");
        Assert.Equal(changed.Replace("offset_left = 24.0", "offset_left = 45"),
            GodotSceneProperties.ReplaceValue(changed, "main.tscn", "Hud", left, "45"));
        Assert.Equal("Vector2(5, 6)", Assert.Single(GodotSceneProperties.ReadNode(changed, "main.tscn", "Other")).Literal);
    }

    [Fact]
    public void Rejects_stale_ambiguous_unsupported_and_nonfinite_edits()
    {
        var property = GodotSceneProperties.ReadNode(Scene, "main.tscn", "Hud").Single(p => p.Name == "offset_left");
        Assert.Throws<InvalidOperationException>(() => GodotSceneProperties.ReplaceValue(
            Scene.Replace("24.0", "25.0"), "main.tscn", "Hud", property, "9"));
        Assert.Throws<InvalidDataException>(() => GodotSceneProperties.ReplaceValue(Scene, "main.tscn", "Hud", property, "NaN"));
        Assert.Throws<InvalidDataException>(() => GodotSceneProperties.ReplaceValue(Scene, "main.tscn", "Hud", property, "Vector2(1, 2)"));
        var duplicate = Scene.Replace("offset_left = 24.0", "offset_left = 24.0\r\noffset_left = Vector2(1, 2)");
        Assert.DoesNotContain(GodotSceneProperties.ReadNode(duplicate, "main.tscn", "Hud"), p => p.Name == "offset_left");
        Assert.Throws<InvalidDataException>(() => GodotSceneProperties.ReadNode(Scene, "main.tscn", "missing"));
    }

    [Fact]
    public void Multiline_embedded_script_and_unsupported_property_do_not_become_inspector_fields()
    {
        var input = "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\n" +
            "metadata/source = \"line one\nfake = 9\n[node name=\\\"fake\\\"]\n\"\nactual = 3.0\n" +
            "custom = ExtResource(\"a\")\n";
        var value = Assert.Single(GodotSceneProperties.ReadNode(input, "main.tscn", "."));
        Assert.Equal("actual", value.Name);
        Assert.Equal(3d, value.Components[0]);
    }
}
