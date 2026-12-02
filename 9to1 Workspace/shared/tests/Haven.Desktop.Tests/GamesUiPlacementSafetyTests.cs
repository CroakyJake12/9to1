using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Haven.Application.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task A_palette_drag_cannot_retarget_another_byte_identical_scene_with_the_same_parent_path()
    {
        using var rig = new Rig();
        var originalBytes = File.ReadAllBytes(rig.Scene);
        var otherPath = Path.Combine(rig.Project, "identical-ui.tscn");
        File.WriteAllBytes(otherPath, originalBytes);
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var originalText = source.Text!;
        var window = UiWindow(host);
        await host.Act("hierarchy-add");
        var palette = host.Get<Button>("palette-label");
        BeginUiPointerDrag(host, palette);

        // Activate the real scene-picker/Open controls while the palette pointer
        // remains down, as keyboard navigation can do. Neither source bytes nor
        // the repeated parent NodePath distinguish these two scene identities.
        var scenes = host.Get<SelectingItemsControl>("scene-picker");
        Assert.True(scenes.IsEffectivelyVisible);
        Assert.True(scenes.IsEffectivelyEnabled);
        scenes.SelectedItem = Assert.Single(scenes.Items.Cast<object>(), item => item.ToString() == "identical-ui.tscn");
        await ClickAuthoringControlAsync(host, "open-scene");
        Assert.Equal("identical-ui.tscn", host.Get<TextBlock>("scene-heading").Text);
        Assert.Equal("HUD", host.Viewport.SelectedPath);
        Assert.Equal(originalText, source.Text);

        var target = UiCanvasTarget(host, new(320, 180));
        window.MouseMove(target);
        window.MouseUp(target, MouseButton.Left);
        await SettleUiDesignerAsync(host);

        Assert.Equal(originalText, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(originalBytes, File.ReadAllBytes(rig.Scene));
        Assert.Equal(originalBytes, File.ReadAllBytes(otherPath));
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "identical-ui.tscn", source.Text!).Nodes,
            node => node.NodePath == "HUD/Label");
    }

    [AvaloniaFact]
    public async Task CPU_palette_placement_is_disabled_when_a_plain_parent_depends_on_intrinsic_ancestor_layout()
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, """

            [node name="IntrinsicLabel" type="Label" parent="HUD"]
            offset_left = 40.0
            offset_top = 20.0
            offset_right = 50.0
            offset_bottom = 30.0
            text = "Text determines this parent's actual engine size"
            theme_override_font_sizes/font_size = 64

            [node name="PlacementParent" type="Control" parent="HUD/IntrinsicLabel"]
            anchor_right = 1.0
            anchor_bottom = 1.0
            """ + "\n");
        var originalBytes = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var originalText = source.Text!;
        await host.Act("hierarchy-add");
        Assert.True(host.Get<Button>("palette-label").IsEffectivelyEnabled);
        await host.Select("HUD/IntrinsicLabel/PlacementParent");
        var parent = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).GetNode("HUD/IntrinsicLabel/PlacementParent");
        Assert.True(parent.IsEditable);
        Assert.True(parent.Control!.IsSupported); // The guard is about its ancestor, not malformed child data.

        foreach (var key in new[] { "control", "label", "button", "image", "rectangle", "panel", "text" })
        {
            var button = host.Get<Button>("palette-" + key);
            Assert.True(button.IsEffectivelyVisible);
            Assert.False(button.IsEffectivelyEnabled);
        }
        Assert.False(host.Get<NumericUpDown>("hud-width").IsEffectivelyEnabled);
        Assert.Contains("requires engine", host.Get<TextBlock>("hud-layout-notice").Text, StringComparison.OrdinalIgnoreCase);

        // A real pointer attempt on the disabled palette cannot manufacture a
        // placement using the small source-only rectangle in this headless view.
        var palette = host.Get<Button>("palette-label");
        var window = UiWindow(host);
        var start = UiControlPoint(host, palette);
        window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
        var target = UiCanvasTarget(host, new(45, 25));
        window.MouseMove(target); window.MouseUp(target, MouseButton.Left);
        await SettleUiDesignerAsync(host);
        Assert.Equal(originalText, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(originalBytes, File.ReadAllBytes(rig.Scene));
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == "HUD/IntrinsicLabel/PlacementParent/Label");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CPU_palette_and_width_are_disabled_beneath_a_CanvasLayer_even_across_transform_boundaries(bool neutralParent)
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, """

            [node name="Overlay" type="CanvasLayer" parent="."]
            offset = Vector2(200, 100)
            rotation = 0.25
            scale = Vector2(2, 2)
            """ + "\n");
        var parentPath = "Overlay";
        if (neutralParent)
        {
            File.AppendAllText(rig.Scene, "\n[node name=\"Neutral\" type=\"Node\" parent=\"Overlay\"]\n");
            parentPath += "/Neutral";
        }
        File.AppendAllText(rig.Scene,
            "\n[node name=\"PlacementParent\" type=\"Control\" parent=\"" + parentPath + "\"]\n"
            + (neutralParent ? "top_level = true\n" : "")
            + "offset_left = 20.0\noffset_top = 30.0\noffset_right = 180.0\noffset_bottom = 110.0\n");
        var targetPath = parentPath + "/PlacementParent";
        var originalBytes = File.ReadAllBytes(rig.Scene);
        await using var host = new Mounted(rig, 1480);
        var source = await OpenUiDesignerAsync(host, rig);
        var originalText = source.Text!;
        await host.Act("hierarchy-add");
        Assert.True(host.Get<Button>("palette-label").IsEffectivelyEnabled);

        await host.Select(targetPath);
        var parent = GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).GetNode(targetPath);
        Assert.True(parent.IsEditable);
        Assert.True(parent.Control!.IsSupported);
        Assert.Equal(neutralParent, parent.TopLevel);
        // Neither an ordinary Node nor top_level detaches a CanvasItem from its
        // CanvasLayer. The CPU rectangle must not imply that its offset is zero.
        foreach (var key in new[] { "control", "label", "button", "image", "rectangle", "panel", "text" })
        {
            var button = host.Get<Button>("palette-" + key);
            Assert.True(button.IsEffectivelyVisible);
            Assert.False(button.IsEffectivelyEnabled);
        }
        var width = host.Get<NumericUpDown>("hud-width");
        Assert.True(width.IsEffectivelyVisible);
        Assert.False(width.IsEffectivelyEnabled);
        Assert.Contains("requires engine", host.Get<TextBlock>("hud-layout-notice").Text, StringComparison.OrdinalIgnoreCase);

        var palette = host.Get<Button>("palette-label");
        var window = UiWindow(host);
        var start = UiControlPoint(host, palette);
        window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
        var target = UiCanvasTarget(host, new(45, 45));
        window.MouseMove(target); window.MouseUp(target, MouseButton.Left);
        await SettleUiDesignerAsync(host);

        Assert.Equal(originalText, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(originalBytes, File.ReadAllBytes(rig.Scene));
        Assert.DoesNotContain(GodotSceneDocument.Parse(rig.Project, "level.tscn", source.Text!).Nodes,
            node => node.NodePath == targetPath + "/Label");
    }
}
