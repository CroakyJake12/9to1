using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Services;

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
        await ReopenSceneAsync(reopened, "level.tscn");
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

    private static readonly byte[] DragPicture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC");

    private static Rig DragRig()
    {
        var rig = new Rig();
        File.WriteAllBytes(Path.Combine(rig.Project, "picture.png"), DragPicture);
        File.AppendAllText(rig.Scene, "\n[node name=\"Picture\" type=\"Sprite2D\" parent=\".\"]\nposition = Vector2(32, 48)\n");
        return rig;
    }

    private static ListBoxItem TileItem(Mounted host, string name)
    {
        var tiles = host.Get<SelectingItemsControl>("asset-tiles");
        Assert.True(tiles.IsEffectivelyVisible, "The docked project browser must be visible while a scene is open.");
        var tile = tiles.Items.Cast<object>().Single(item => item.ToString() == name);
        var container = tiles.ContainerFromItem(tile);
        if (container is null)
        {
            tiles.ScrollIntoView(tile);
            host.Refresh();
            container = tiles.ContainerFromItem(tile);
        }
        return Assert.IsType<ListBoxItem>(container);
    }

    private static Point Centre(Mounted host, Visual visual)
    {
        Assert.True(visual.IsEffectivelyVisible, "The pointer target must be actually visible.");
        Assert.True(visual.Bounds.Width > 0 && visual.Bounds.Height > 0, "The pointer target must have a real extent.");
        return visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), host.Window)
            ?? throw new InvalidOperationException("The native surface is not in the window's visual tree.");
    }

    private static void Drag(Mounted host, Point start, Point end)
    {
        host.Window.MouseMove(start);
        host.Window.MouseDown(start, MouseButton.Left);
        host.Window.MouseMove(new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2));
        host.Window.MouseMove(end);
        host.Window.MouseUp(end, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task A_real_pointer_drag_from_the_project_browser_places_a_texture_on_the_selected_object()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("assets");
        await host.Act("2d");
        await host.Select("Picture");

        var start = Centre(host, TileItem(host, "picture.png"));
        var drop = Centre(host, host.Viewport);
        Drag(host, start, drop);
        await host.SettleAsync(token);
        await host.Act("development");
        var source = host.Get<TextBox>("source").Text;

        Assert.Contains("res://picture.png", source);
        Assert.True(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task The_level_document_drawer_places_a_texture_on_the_selected_root_at_desktop_geometry()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        var route = GamesLevelDocumentRoute.Parse(GamesLevelDocumentRoute.For(rig.Project, "level.tscn"));
        await using (var manager = new Mounted(rig, width: 1440, height: 920))
        {
            await manager.Page.InitializeAsync(token);
            await manager.Page.OpenProjectAsync(rig.Project, token);
        }
        await using var host = new Mounted(rig, width: 1440, height: 920, levelDocument: route);
        await host.Page.InitializeAsync(token);
        host.Refresh();
        await host.Act("assets");
        await host.Act("3d");
        await host.Select("Level");

        var start = Centre(host, TileItem(host, "picture.png"));
        var drop = Centre(host, host.Viewport);
        Drag(host, start, drop);
        await host.SettleAsync(token);
        await host.Act("source-pane");
        var source = host.Get<TextBox>("source").Text;

        Assert.Contains("type=\"Sprite2D\"", source);
        Assert.Contains("res://picture.png", source);
        Assert.True(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public async Task Releasing_outside_the_scene_viewport_places_nothing_and_leaves_no_capture()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("assets");
        await host.Act("2d");
        await host.Select("Picture");
        await host.Act("source-pane");
        var original = host.Get<TextBox>("source").Text;
        await host.Act("2d");
        await host.Select("Picture");

        var lost = 0;
        host.Get<SelectingItemsControl>("asset-tiles").PointerCaptureLost += (_, _) => lost++;
        var start = Centre(host, TileItem(host, "picture.png"));
        var outside = Centre(host, host.Get<Control>("authoring-nodes"));
        Drag(host, start, outside);
        await host.SettleAsync(token);
        var status = host.Get<TextBlock>("status").Text;
        await host.Act("source-pane");

        Assert.Contains("Drag picture.png onto the viewport", status);
        Assert.Equal(original, host.Get<TextBox>("source").Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Equal(1, lost);
    }
}
