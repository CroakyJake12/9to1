using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;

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
        File.WriteAllText(Path.Combine(rig.Project, "picture.cs"), "using Godot;\n\npublic partial class picture : Sprite2D\n{\n}\n");
        await using (var host = new Mounted(rig))
        {
            await host.Open(rig); await host.Act("development");
            var source = host.Get<TextBox>("source");
            await host.Act("2d"); await host.Select("Picture");
            await host.Act("assets");
            var contentsFiles = host.Get<SelectingItemsControl>("files");
            contentsFiles.SelectedItem = contentsFiles.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(" · picture.gd", StringComparison.Ordinal));
            host.Refresh();
            var choices = host.Get<SelectingItemsControl>("scene-assets");
            // An existing GDScript file stays readable, but it is not a Games
            // gameplay script: selection leaves Assign disabled with an explicit
            // unsupported-language reason rather than attaching it.
            choices.SelectedItem = choices.Items.Cast<object>().Single(x => x.ToString()!.EndsWith("picture.gd", StringComparison.Ordinal));
            host.Refresh();
            Assert.False(host.Get<Button>("assign-asset").IsEffectivelyEnabled);
            foreach (var relative in new[] { "picture.png", "picture.cs" })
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
            Assert.Equal("picture.cs", saved.GetNode("Picture").ScriptPath);
            Assert.StartsWith("ExtResource(", saved.GetNode("Picture").Property("texture")!.RawValue);
        }
        await using var reopened = new Mounted(rig);
        await ReopenSceneAsync(reopened, "level.tscn");
        Assert.Equal("Picture", reopened.Viewport.SelectedPath);
        await reopened.Act("development");
        Assert.Contains("res://picture.png", reopened.Get<TextBox>("source").Text);
        Assert.Contains("res://picture.cs", reopened.Get<TextBox>("source").Text);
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
        var contentsFiles = host.Get<SelectingItemsControl>("files");
        contentsFiles.SelectedItem = contentsFiles.Items.Cast<object>().Single(x => x.ToString()!.EndsWith(" · picture.png", StringComparison.Ordinal));
        host.Refresh();
        var choices = host.Get<SelectingItemsControl>("scene-assets");
        choices.SelectedItem = choices.Items.Cast<object>().Single(x => x.ToString()!.EndsWith("picture.png", StringComparison.Ordinal));
        host.Refresh(); Assert.False(host.Get<Button>("assign-asset").IsEffectivelyEnabled);
        await host.Act("assign-asset");
        Assert.Equal(original, source.Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Contains("image entity", host.Get<TextBlock>("status").Text);
    }

    private static readonly byte[] DragPicture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR4nGP4z8DwHwyBNBgAAEnICff5q7YNAAAAAElFTkSuQmCC");

    [AvaloniaFact]
    public async Task Dragging_a_texture_places_the_new_entity_at_the_snapped_drop_point_with_one_undo()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        File.WriteAllBytes(Path.Combine(rig.Project, "picture.png"), DragPicture);
        File.WriteAllText(rig.Scene, "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node2D\"]\n\n[node name=\"Player\" type=\"CharacterBody2D\" parent=\".\"]\nposition = Vector2(10, 20)\n");
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("2d");
        await host.Select("Main");
        await host.Act("source-pane");
        var original = host.Get<TextBox>("source").Text;
        await host.Act("2d");
        await host.Select("Main");
        host.Viewport.SnapSettings.SetMoveEnabled(true);
        Assert.True(host.Viewport.SnapSettings.TrySetMoveIncrement(10));

        var origin = host.Viewport.TranslatePoint(new Point(), host.Window)!.Value;
        var centre = Centre(host, host.Viewport);
        var dropWindow = new Point(centre.X + 60, centre.Y + 30);
        var local = new Point(dropWindow.X - origin.X, dropWindow.Y - origin.Y);
        Assert.True(host.Viewport.TryScreenToWorld(local, true, out var rawWorld));
        var expectedX = (float)GamesSnapSettings.Quantize(rawWorld.X, 10);
        var expectedY = (float)GamesSnapSettings.Quantize(rawWorld.Y, 10);

        Drag(host, Centre(host, TileItem(host, "picture.png")), dropWindow);
        await host.SettleAsync(token);
        await host.Act("source-pane");
        var source = host.Get<TextBox>("source").Text;
        var document = GodotSceneDocument.Parse(rig.Project, "level.tscn", source ?? "");
        var placed = document.GetNode("picture");
        Assert.Equal("Sprite2D", placed.Type);
        Assert.Equal(expectedX, placed.Position.X, 0.01f);
        Assert.Equal(expectedY, placed.Position.Y, 0.01f);
        var undo = (System.Collections.IList)host.Field("_undo")!;
        Assert.Single(undo);
        // The placement preview clears when the drag ends.
        Assert.Null(host.Viewport.AssetPlacementPoint);
    }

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
    public async Task Selecting_a_picture_tile_shows_its_real_preview_in_the_details_surface()
    {
        // The details preview guarded its Image with a SelectingItemsControl cast,
        // so a newly loaded picture threw an unobserved cast failure and never
        // reached the visible preview surface.
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("contents");
        var files = host.Get<SelectingItemsControl>("files");
        files.SelectedItem = files.Items.Cast<object>().Single(item => item.ToString()!.EndsWith("picture.png", StringComparison.Ordinal));
        host.Refresh();
        var preview = host.Get<Image>("contents-detail-preview");
        for (var pass = 0; pass < 200 && preview.Source is null; pass++)
        { host.Refresh(); await Task.Delay(20, token); }
        Assert.NotNull(preview.Source);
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
        Assert.False(host.Page.IsEmbeddedSurfaceInputTransparent,
            "Placing the asset left the page owning the engine surface's pointer input.");
    }

    [AvaloniaFact]
    public async Task A_real_pointer_drag_attaches_csharp_to_the_selected_entity_as_a_draft()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        const string script = "using Godot;\npublic partial class Gameplay : Sprite2D { }\n";
        File.WriteAllText(Path.Combine(rig.Project, "Gameplay.cs"), script);
        var original = File.ReadAllText(rig.Scene);
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("assets");
        await host.Act("2d");
        await host.Select("Picture");

        Drag(host, Centre(host, TileItem(host, "Gameplay.cs")), Centre(host, host.Viewport));
        await host.SettleAsync(token);
        Assert.True(host.Page.HasDirtySource);
        Assert.Equal(original, File.ReadAllText(rig.Scene));
        await host.Act("save-scene");
        var saved = GodotSceneDocument.Parse(rig.Project, "level.tscn", File.ReadAllText(rig.Scene));
        Assert.Equal("Gameplay.cs", saved.GetNode("Picture").ScriptPath);
        Assert.Equal(script, File.ReadAllText(Path.Combine(rig.Project, "Gameplay.cs")));
        Assert.False(host.Page.IsEmbeddedSurfaceInputTransparent);
    }

    [AvaloniaFact]
    public async Task A_real_pointer_drag_of_an_existing_gd_script_is_refused_and_preserves_the_scene()
    {
        // Dropping a script is the same gameplay assignment as Assign to object.
        // GDScript is not a Games gameplay language, so the drag must refuse it
        // with the explicit reason instead of silently attaching legacy source.
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        File.WriteAllText(Path.Combine(rig.Project, "picture.gd"), "extends Sprite2D\n");
        await using var host = new Mounted(rig);
        await host.Open(rig);
        await host.Act("assets");
        await host.Act("2d");
        await host.Select("Picture");
        await host.Act("source-pane");
        var original = host.Get<TextBox>("source").Text;
        await host.Act("2d");
        await host.Select("Picture");

        var start = Centre(host, TileItem(host, "picture.gd"));
        var drop = Centre(host, host.Viewport);
        Drag(host, start, drop);
        await host.SettleAsync(token);
        await host.Act("source-pane");
        Assert.Equal(original, host.Get<TextBox>("source").Text);
        Assert.False(host.Page.HasDirtySource);
        Assert.Contains("not a C# gameplay script", host.Get<TextBlock>("status").Text);
    }

    [AvaloniaFact]
    public async Task An_armed_asset_drag_takes_the_engine_surface_pointer_input_and_restores_it()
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

        var start = Centre(host, TileItem(host, "picture.png"));
        host.Window.MouseMove(start);
        host.Window.MouseDown(start, MouseButton.Left);
        Assert.True(host.Page.IsEmbeddedSurfaceInputTransparent,
            "The drag did not take the pointer input from the raised engine surface.");

        var outside = Centre(host, host.Get<Control>("authoring-nodes"));
        host.Window.MouseMove(outside);
        host.Window.MouseUp(outside, MouseButton.Left);
        await host.SettleAsync(token);

        Assert.False(host.Page.IsEmbeddedSurfaceInputTransparent,
            "Releasing outside the viewport left the engine surface without pointer input.");
        await host.Act("source-pane");
        Assert.Equal(original, host.Get<TextBox>("source").Text);
        Assert.False(host.Page.HasDirtySource);
    }

    [AvaloniaFact]
    public void An_asset_drop_targets_the_visible_authoring_surface_not_the_hidden_managed_viewport()
    {
        // The managed viewport stays in the tree while native authoring hides it
        // and shows the raised engine surface instead. A drop measured against
        // the hidden fallback reported every real drop outside the scene, so the
        // choice has to follow the projection the pointer actually sees. This is
        // a structural check of that choice; real pointer acceptance is separate.
        var managed = new Border();
        var authoring = new Border();
        var window = new Window { Width = 800, Height = 600, Content = new Panel { Children = { managed, authoring } } };
        window.Show();
        try
        {
            managed.IsVisible = true; authoring.IsVisible = false;
            Assert.Same(managed, GamesWorkspacePage.AssetDropSurface(authoringVisible: false, authoring, managed));

            managed.IsVisible = false; authoring.IsVisible = true;
            Assert.Same(authoring, GamesWorkspacePage.AssetDropSurface(authoringVisible: true, authoring, managed));

            // A projection chosen before it is actually presented must leave an
            // ordinary renderer-free drop on the managed fallback.
            managed.IsVisible = true; authoring.IsVisible = false;
            Assert.Same(managed, GamesWorkspacePage.AssetDropSurface(authoringVisible: true, authoring, managed));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void An_armed_drag_keeps_the_paint_clip_and_removes_only_the_pointer_input_region()
    {
        var clip = new PixelRect(12, 34, 620, 460);
        var ordinary = GodotEmbeddedGameHost.SurfaceShapes(clip, inputTransparent: false);
        Assert.Single(ordinary.Bounding);
        Assert.Single(ordinary.Input);

        var dragging = GodotEmbeddedGameHost.SurfaceShapes(clip, inputTransparent: true);
        var paint = Assert.Single(dragging.Bounding);
        Assert.Equal(12, (int)paint.X);
        Assert.Equal(34, (int)paint.Y);
        Assert.Equal(620, (int)paint.Width);
        Assert.Equal(460, (int)paint.Height);
        Assert.Empty(dragging.Input);
    }

    [Fact]
    public void A_fully_clipped_viewport_has_no_paint_or_input_region()
    {
        var shapes = GodotEmbeddedGameHost.SurfaceShapes(default, inputTransparent: false);
        Assert.Empty(shapes.Bounding);
        Assert.Empty(shapes.Input);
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

    [AvaloniaFact]
    public async Task The_drawer_asset_menu_removes_the_native_surface_until_it_closes()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = DragRig();
        await using var host = new Mounted(rig, 1366, height: 768);
        await host.Open(rig);
        await host.Act("2d");

        var tiles = host.Get<SelectingItemsControl>("asset-tiles");
        var menu = Assert.IsAssignableFrom<ContextMenu>(tiles.ContextMenu);
        var target = Centre(host, TileItem(host, "picture.png"));
        host.Window.MouseMove(target);
        host.Window.MouseDown(target, MouseButton.Right);
        host.Window.MouseUp(target, MouseButton.Right);
        host.Refresh();

        Assert.True(menu.IsOpen, "Right-clicking the drawer tile did not open its commands.");
        Assert.True(host.Page.IsEmbeddedSurfaceOccluded,
            "The raised engine surface stayed over the drawer asset menu.");

        // Dismiss the menu through its own close route. The surface returns only
        // after the queued close, not while the menu is still open.
        menu.Close();
        host.Refresh();
        Assert.False(menu.IsOpen);
        Assert.False(host.Page.IsEmbeddedSurfaceOccluded,
            "Closing the drawer asset menu did not restore the native surface.");
    }

    [AvaloniaFact]
    public async Task A_creation_command_holds_the_surface_removed_across_the_menu_and_its_dialog()
    {
        using var rig = DragRig();
        await using var host = new Mounted(rig, 1366, height: 768);
        await host.Open(rig);
        await host.Act("2d");

        var tiles = host.Get<SelectingItemsControl>("asset-tiles");
        var menu = Assert.IsAssignableFrom<ContextMenu>(tiles.ContextMenu);
        menu.Open();
        host.Refresh();
        Assert.True(host.Page.IsEmbeddedSurfaceOccluded);

        var create = Assert.Single(menu.Items.Cast<object>().OfType<MenuItem>(),
            item => (item.Header as string) == "New");
        var level = Assert.Single(create.ItemsSource!.Cast<object>().OfType<MenuItem>(),
            item => (item.Header as string) == "Scene…");

        // The menu closes before its command runs. The surface must stay removed
        // across that boundary so the Create scene dialog is never covered.
        menu.Close();
        Assert.True(host.Page.IsEmbeddedSurfaceOccluded,
            "Closing the asset menu restored the native surface before its dialog opened.");
        level.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        host.Refresh();

        Assert.True(host.Page.IsSceneCreationOpen);
        Assert.True(host.Page.IsEmbeddedSurfaceOccluded,
            "The Create scene dialog was left behind the native engine surface.");

        await host.Act("scene-create-close");
        Assert.False(host.Page.IsSceneCreationOpen);
        Assert.False(host.Page.IsEmbeddedSurfaceOccluded,
            "Closing the Create scene dialog did not restore the native surface.");
    }
}
