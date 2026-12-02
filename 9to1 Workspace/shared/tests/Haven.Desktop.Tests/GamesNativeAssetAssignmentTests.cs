using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Haven.Application.Games;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Native_asset_and_script_assignment_save_real_links_and_reopen_the_selected_object()
    {
        using var rig = new Rig();
        File.AppendAllText(rig.Scene, "\n[node name=\"Picture\" type=\"Sprite2D\" parent=\".\"]\nposition = Vector2(32, 48)\n");
        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC");
        File.WriteAllBytes(Path.Combine(rig.Project, "picture.png"), image);
        File.WriteAllText(Path.Combine(rig.Project, "picture.gd"), "extends Sprite2D\n");
        await using (var host = new Mounted(rig))
        {
            await host.Open(rig); await host.Act("development");
            var source = host.Get<TextBox>("source");
            await host.Act("2d"); await host.Select("Picture");
            await host.Act("assets");
            var choices = host.Get<SelectingItemsControl>("scene-assets");
            foreach (var relative in new[] { "picture.png", "picture.gd" })
            {
                choices.SelectedItem = choices.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(relative, StringComparison.Ordinal));
                host.Refresh();
                Assert.True(host.Get<Button>("assign-asset").IsEffectivelyEnabled);
                await host.Act("assign-asset");
                Assert.True(host.Page.HasDirtySource);
                Assert.Contains("res://" + relative, source.Text);
                await host.Act("save-scene"); Assert.False(host.Page.HasDirtySource);
            }
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(rig.Project, "picture.png")));
            Assert.Equal("extends Sprite2D\n", File.ReadAllText(Path.Combine(rig.Project, "picture.gd")));
            var saved = GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene));
            Assert.Equal("picture.gd", saved.GetNode("Picture").ScriptPath);
            Assert.StartsWith("ExtResource(", saved.GetNode("Picture").Property("texture")!.RawValue);
        }
        await using var reopened = new Mounted(rig);
        await reopened.Page.InitializeAsync(rig.TestCancellation); reopened.Refresh();
        Assert.Equal("Picture", reopened.Viewport.SelectedPath);
        await reopened.Act("development");
        Assert.Contains("res://picture.png", reopened.Get<TextBox>("source").Text);
        Assert.Contains("res://picture.gd", reopened.Get<TextBox>("source").Text);
    }

    [AvaloniaFact]
    public async Task Texture_assignment_to_a_label_is_disabled_and_forced_action_preserves_source()
    {
        using var rig = new Rig();
        File.WriteAllBytes(Path.Combine(rig.Project, "picture.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC"));
        await using var host = new Mounted(rig);
        await host.Open(rig); await host.Act("development");
        var source = host.Get<TextBox>("source");
        var original = source.Text;
        await host.Act("ui"); await host.Select("HUD/Score");
        await host.Act("assets");
        var choices = host.Get<SelectingItemsControl>("scene-assets");
        choices.SelectedItem = choices.Items.Cast<object>().Single(x => x.ToString()!.EndsWith("picture.png", StringComparison.Ordinal));
        host.Refresh(); Assert.False(host.Get<Button>("assign-asset").IsEffectivelyEnabled);
        await host.Act("assign-asset");
        Assert.Equal(original, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Contains("Sprite2D", host.Get<TextBlock>("status").Text);
    }
}
