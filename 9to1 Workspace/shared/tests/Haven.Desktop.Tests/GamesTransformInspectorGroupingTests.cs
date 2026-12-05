using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Level_metadata_is_not_offered_as_a_generic_component_property()
    {
        using var rig = new Rig();
        // A real level root carries 9to1's saved metadata. The Level section owns
        // those controls; they must not also appear as developer-shaped generic
        // properties beside it.
        var scene = File.ReadAllText(rig.Scene).Replace("[node name=\"Level\" type=\"Node3D\"]\n",
            "[node name=\"Level\" type=\"Node3D\"]\nmetadata/_9to1_level = true\n"
            + "metadata/_9to1_lighting_style = \"in_world\"\nmetadata/team = \"blue\"\n");
        File.WriteAllText(rig.Scene, scene);
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Select(".");
        // The panel can be collapsed when no ordinary property remains, so read
        // the authored property chooser rather than requiring it to materialize.
        var controls = (Dictionary<string, Control>)typeof(GamesWorkspacePage)
            .GetField("_controls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Page)!;
        var properties = (SelectingItemsControl)controls["component-property"];
        var offered = properties.Items.Cast<object>().Select(item => item.ToString() ?? "").ToArray();
        Assert.Contains("metadata/team", offered);
        Assert.DoesNotContain("metadata/_9to1_level", offered);
        Assert.DoesNotContain("metadata/_9to1_lighting_style", offered);
        Assert.True(host.Get<Control>("level-lighting").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Transform_rows_name_position_rotation_and_scale_beside_their_axis_fields()
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, """

            [node name="Marker" type="Node2D" parent="."]
            position = Vector2(8, 6)
            rotation = 0.785398
            scale = Vector2(2, 3)
            """ + "\n");
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);

        var position = host.Get<TextBlock>("transform-position-label");
        var rotation = host.Get<TextBlock>("transform-rotation-label");
        var scale = host.Get<TextBlock>("transform-scale-label");
        Assert.Equal("Position", position.Text);
        Assert.Equal("Rotation", rotation.Text);
        Assert.Equal("Scale", scale.Text);
        Assert.True(position.IsEffectivelyVisible && rotation.IsEffectivelyVisible && scale.IsEffectivelyVisible);
        Assert.Equal(44, position.Bounds.Width);

        // A spatial object shows the named rows and their three real axes. The
        // channel name sits on the same line, immediately left of the first field.
        await host.Select("Player");
        Control Field(string key) => host.Get<Control>(key);
        foreach (var (label, first) in new[]
                 {
                     (position, Field("position-x")),
                     (rotation, Field("rotation-x")),
                     (scale, Field("scale-x"))
                 })
        {
            var labelOrigin = label.TranslatePoint(default(Point), host.Page)!.Value;
            var fieldOrigin = first.TranslatePoint(default(Point), host.Page)!.Value;
            Assert.True(labelOrigin.X < fieldOrigin.X,
                $"{label.Text} starts at {labelOrigin.X} but its axis field starts at {fieldOrigin.X}.");
            var labelMiddle = labelOrigin.Y + label.Bounds.Height / 2;
            var fieldMiddle = fieldOrigin.Y + first.Bounds.Height / 2;
            Assert.True(Math.Abs(labelMiddle - fieldMiddle) <= 2,
                $"{label.Text} is not on the {first.Name} line: {labelOrigin} / {fieldOrigin}.");
        }
        Assert.True(host.Get<Control>("position-z").IsEffectivelyVisible);
        Assert.True(host.Get<Control>("rotation-z").IsEffectivelyVisible);
        Assert.True(host.Get<Control>("scale-z").IsEffectivelyVisible);

        // Selecting a Node2D keeps the same named rows but exposes X/Y and one
        // Angle field; the spatial-only axes are not offered beside a 2D actor.
        await host.Select("Marker");
        Assert.True(position.IsEffectivelyVisible && rotation.IsEffectivelyVisible && scale.IsEffectivelyVisible);
        var angle = host.Get<TextBlock>("auto-241");
        Assert.True(angle.IsEffectivelyVisible);
        Assert.Equal("Angle", angle.Text);
        Assert.Equal(0, host.Page.GetVisualDescendants().OfType<Control>()
            .Count(control => control.Name == "games-position-z"));
        Assert.Equal(0, host.Page.GetVisualDescendants().OfType<Control>()
            .Count(control => control.Name == "games-scale-z"));
    }
}
