using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Haven.Desktop.Views.Pages.Games;
using Vector = Avalonia.Vector;

namespace Haven.Desktop.Tests;

public sealed class GamesSceneViewportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Constrained_move_reaches_ground_or_world_axis_in_both_projections(bool orthographic)
    {
        var bounds = new Rect(15, 25, 640, 480);
        var pan = new Vector(12, -6);
        var origin = new Vector3(0, 1, 0);
        var projection = Matrix4x4.CreateLookAt(new Vector3(6, 5, 7), origin, Vector3.UnitY) *
            (orthographic ? Matrix4x4.CreateOrthographic(8, 6, .1f, 100)
            : Matrix4x4.CreatePerspectiveFieldOfView(1, 4f / 3, .1f, 100));

        Point ToScreen(Vector3 world)
        {
            var clip = Vector4.Transform(new Vector4(world, 1), projection);
            return bounds.Center + pan + new Vector(clip.X / clip.W * bounds.Width / 2, -clip.Y / clip.W * bounds.Height / 2);
        }

        foreach (var (space, expected) in new[]
        {
            (GamesSceneViewport.MoveSpace.Ground, new Vector3(2, 0, -1)),
            (GamesSceneViewport.MoveSpace.X, new Vector3(2, 0, 0)),
            (GamesSceneViewport.MoveSpace.Y, new Vector3(0, 2, 0)),
            (GamesSceneViewport.MoveSpace.Z, new Vector3(0, 0, 2))
        })
        {
            Assert.True(GamesSceneViewport.TryConstrainedMove(space, projection, bounds, pan, origin,
                ToScreen(origin + expected) - ToScreen(origin), out var rendered));
            Assert.InRange((rendered - expected).Length(), 0f, .001f);
        }
    }

    [Fact]
    public void Constrained_move_rejects_axis_along_view_and_edge_on_ground()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        var projection = view * Matrix4x4.CreateOrthographic(8, 6, .1f, 100);
        foreach (var space in new[] { GamesSceneViewport.MoveSpace.Z, GamesSceneViewport.MoveSpace.Ground })
        {
            Assert.False(GamesSceneViewport.TryConstrainedMove(space, projection, new Rect(0, 0, 640, 480),
                default, Vector3.Zero, new Vector(30, 0), out var delta));
            Assert.Equal(Vector3.Zero, delta);
        }
    }

    [Fact]
    public void Coincident_node_labels_stagger_instead_of_overprinting()
    {
        // A prefab root and its child entity both sit at the world origin, so
        // both labels anchor at the same screen point. The second must move
        // one line down, the third another, while a distant label stays put.
        var first = GamesSceneViewport.ResolveNodeLabelAnchor(new Point(100, 80), []);
        Assert.Equal(new Point(100, 80), first);
        var second = GamesSceneViewport.ResolveNodeLabelAnchor(new Point(100, 80), [first]);
        Assert.Equal(new Point(100, 95), second);
        var third = GamesSceneViewport.ResolveNodeLabelAnchor(new Point(100, 80), [first, second]);
        Assert.Equal(new Point(100, 110), third);
        Assert.Equal(new Point(400, 80),
            GamesSceneViewport.ResolveNodeLabelAnchor(new Point(400, 80), [first, second, third]));
    }

    private static GamesViewportNode Node(string path, Vector3 position, Matrix4x4? parent = null)
    {
        var parentWorld = parent ?? Matrix4x4.Identity;
        return new(path, path, "MeshInstance3D", position, Vector3.Zero, Vector3.One,
            Matrix4x4.CreateTranslation(position) * parentWorld, parentWorld,
            GamesPrimitiveKind.Box, new Vector3(1));
    }
    private static void Near(Vector3 expected, Vector3 actual) => Assert.InRange((expected - actual).Length(), 0, 0.0001f);

    private sealed class Mounted : IDisposable
    {
        internal GamesSceneViewport Viewport { get; }
        internal Window Window { get; }
        internal Mounted(params GamesViewportNode[] nodes)
        {
            Viewport = new() { Nodes = nodes, ViewKind = GamesSceneViewKind.Top2D };
            Window = new() { Width = 900, Height = 600, Content = Viewport };
            Window.Show(); Pump(); Viewport.FitToScene();
        }
        internal void Pump() { Dispatcher.UIThread.RunJobs(); Window.UpdateLayout(); }
        internal Point WindowPoint(string path)
        {
            Assert.True(Viewport.TryGetNodeScreenPoint(path, out var point));
            return Viewport.TranslatePoint(point, Window)!.Value;
        }
        internal void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Pump();
        }
        public void Dispose() => Window.Close();
    }

    [Fact]
    public void World_move_is_converted_through_the_actual_rotated_and_scaled_parent()
    {
        var parent = Matrix4x4.CreateScale(2, 3, 4) * Matrix4x4.CreateRotationY(MathF.PI / 2) *
            Matrix4x4.CreateTranslation(5, 6, 7);
        var node = Node("Room/Box", new(1, 2, 3), parent);
        Assert.True(GamesSceneViewport.TryMoveByWorldDelta(node, new(8, 6, -2), out var edit));
        Near(new(2, 4, 5), edit!.Position);
        Near(node.WorldPosition + new Vector3(8, 6, -2), Vector3.Transform(edit.Position, parent));
        Assert.Equal(node.RotationDegrees, edit.RotationDegrees);
        Assert.Equal(node.Scale, edit.Scale);
        Assert.Equal("Room/Box", edit.NodePath);
    }

    [Fact]
    public void Singular_parent_and_read_only_nodes_reject_moves_without_a_proposal()
    {
        var singular = Node("Child", Vector3.Zero, Matrix4x4.CreateScale(1, 0, 1));
        Assert.False(GamesSceneViewport.TryMoveByWorldDelta(singular, Vector3.One, out var edit));
        Assert.Null(edit);
        Assert.False(GamesSceneViewport.TryMoveByWorldDelta(Node("Locked", Vector3.Zero) with { CanTransform = false },
            Vector3.One, out edit));
        Assert.Null(edit);
    }

    [Fact]
    public void Rotation_uses_the_documented_local_axis_and_unsafe_bases_keep_translation_only()
    {
        var spatial = Node("Spatial", Vector3.Zero) with { RotationDegrees = new(10, 20, 30) };
        Assert.True(GamesSceneViewport.TryRotate(spatial, 45, out var rotated));
        Near(new(10, 65, 30), rotated!.RotationDegrees);
        var canvas = spatial with { Is2D = true, RotationDegrees = new(0, 0, 30) };
        Assert.True(GamesSceneViewport.TryRotate(canvas, 45, out rotated));
        Near(new(0, 0, 75), rotated!.RotationDegrees);
        var translatedOnly = spatial with { CanRotateScale = false };
        Assert.False(GamesSceneViewport.TryRotate(translatedOnly, 45, out rotated));
        Assert.False(GamesSceneViewport.TryScale(translatedOnly, 2, out _));
        Assert.True(GamesSceneViewport.TryMoveByWorldDelta(translatedOnly, Vector3.UnitX, out _));
    }

    [Fact]
    public void Uniform_scale_preserves_reflection_and_bounds_all_axes_without_collapsing_them()
    {
        var node = Node("Mirrored", Vector3.Zero) with { Scale = new(-2, 3, 4) };
        Assert.True(GamesSceneViewport.TryScale(node, 100000, out var enlarged));
        Near(new(-5000, 7500, 10000), enlarged!.Scale);
        Assert.True(GamesSceneViewport.TryScale(node, 0.00000001, out var reduced));
        Near(new(-0.001f, 0.0015f, 0.002f), reduced!.Scale);
        Assert.False(GamesSceneViewport.TryScale(node with { Scale = new(1, 0, 1) }, 2, out _));
        Assert.False(GamesSceneViewport.TryScale(node, double.NaN, out _));
    }

    [AvaloniaFact]
    public void Project_positions_drive_pointer_selection_and_empty_scenes_have_no_hit_targets()
    {
        using var host = new Mounted(Node("Left", new(-2, 0, 0)), Node("Right", new(2, 0, 0)));
        var right = host.WindowPoint("Right");
        host.Window.MouseMove(right); host.Window.MouseDown(right, MouseButton.Left); host.Window.MouseUp(right, MouseButton.Left);
        Assert.Equal("Right", host.Viewport.SelectedPath);
        Assert.True(host.Viewport.TryGetNodeScreenPoint("Left", out var left));
        Assert.True(host.Viewport.TryGetNodeScreenPoint("Right", out var rightLocal));
        Assert.True(left.X < rightLocal.X);
        host.Viewport.Nodes = [];
        Assert.Null(host.Viewport.HitTestNode(rightLocal));
        Assert.Null(host.Viewport.SelectedPath);
    }

    [AvaloniaFact]
    public void Screen_to_world_round_trips_in_top_and_perspective_views()
    {
        using (var host = new Mounted(Node("World/Box", new(2, 3, 0)) with { Is2D = true }))
        {
            Assert.True(host.Viewport.TryGetNodeScreenPoint("World/Box", out var screen));
            Assert.True(host.Viewport.TryScreenToWorld(screen, true, out var world));
            Near(new(2, 3, 0), world);
        }
        using (var host = new Mounted(Node("Box", new(1, 0, 2))))
        {
            host.Viewport.ViewKind = GamesSceneViewKind.Perspective3D;
            host.Viewport.FitToScene();
            Assert.True(host.Viewport.TryGetNodeScreenPoint("Box", out var screen));
            Assert.True(host.Viewport.TryScreenToWorld(screen, false, out var world));
            // Inverse-projection float error is sub-millimetre at this scale.
            Assert.InRange((new Vector3(1, 0, 2) - world).Length(), 0, 0.001f);
        }
    }

    [AvaloniaFact]
    public void Pointer_transform_proposes_once_on_release_and_escape_discards_the_preview()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with
        { Type = "Node3D", Primitive = GamesPrimitiveKind.Marker, MeshSize = null });
        host.Viewport.Tool = GamesSceneTool.Move;
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        var start = host.WindowPoint("Box"); var end = start + new Vector(40, 0);
        host.Window.MouseMove(start); host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end);
        Assert.Empty(proposed);
        host.Key(Key.Escape);
        host.Window.MouseUp(end, MouseButton.Left);
        Assert.Empty(proposed);
        host.Window.MouseMove(start); host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end);
        Assert.Empty(proposed);
        host.Window.MouseUp(end, MouseButton.Left);
        var edit = Assert.Single(proposed);
        Near(new(1, 0, 0), edit.Position);
        Assert.Equal(Vector3.Zero, Assert.Single(host.Viewport.Nodes).Position); // Viewport never changes source data.
    }

    [AvaloniaFact]
    public void Right_press_during_transform_cancels_it_without_a_proposal()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with
        { Type = "Node3D", Primitive = GamesPrimitiveKind.Marker, MeshSize = null });
        host.Viewport.Tool = GamesSceneTool.Move;
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        var start = host.WindowPoint("Box"); var end = start + new Vector(40, 0);
        host.Window.MouseMove(start); host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end);
        // Right press interrupts the uncommitted transform: it must be
        // cancelled (no proposal on release) and pan from here instead.
        host.Window.MouseDown(end, MouseButton.Right);
        host.Window.MouseUp(end, MouseButton.Right);
        host.Window.MouseUp(end, MouseButton.Left);
        Assert.Empty(proposed);
    }

    [AvaloniaFact]
    public void Move_gizmo_axis_handles_move_only_along_their_axis()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with { Is2D = true });
        host.Viewport.Tool = GamesSceneTool.Move;
        host.Viewport.SelectNode("Box");
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        var origin = host.WindowPoint("Box");
        var xHandle = origin + new Vector(44, 0);
        host.Window.MouseMove(xHandle); host.Window.MouseDown(xHandle, MouseButton.Left);
        host.Window.MouseMove(xHandle + new Vector(40, 0));
        host.Window.MouseUp(xHandle + new Vector(40, 0), MouseButton.Left);
        var moveX = Assert.Single(proposed);
        Assert.True(moveX.Position.X > 0.05f, $"X handle should move +X, got {moveX.Position}");
        Assert.Equal(0f, moveX.Position.Y, 3);

        proposed.Clear();
        var yHandle = origin + new Vector(0, 44);
        host.Window.MouseMove(yHandle); host.Window.MouseDown(yHandle, MouseButton.Left);
        host.Window.MouseMove(yHandle + new Vector(0, 40));
        host.Window.MouseUp(yHandle + new Vector(0, 40), MouseButton.Left);
        var moveY = Assert.Single(proposed);
        Assert.Equal(0f, moveY.Position.X, 3);
        Assert.True(moveY.Position.Y > 0.05f, $"Y handle should move +Y, got {moveY.Position}");
    }

    [AvaloniaFact]
    public void Move_gizmo_handle_keeps_selection_for_a_point_node()
    {
        // A marker node has no mesh bounds, so its gizmo handles sit outside
        // the hit-test bounds: pressing a handle must not clear the
        // selection before the gizmo drag starts.
        using var host = new Mounted(Node("Mark", Vector3.Zero) with
        { Is2D = true, Primitive = GamesPrimitiveKind.Marker, MeshSize = null });
        host.Viewport.Tool = GamesSceneTool.Move;
        host.Viewport.SelectNode("Mark");
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        var origin = host.WindowPoint("Mark");
        var handle = origin + new Vector(44, 0);
        host.Window.MouseMove(handle); host.Window.MouseDown(handle, MouseButton.Left);
        Assert.Equal("Mark", host.Viewport.SelectedPath);
        host.Window.MouseMove(handle + new Vector(40, 0));
        host.Window.MouseUp(handle + new Vector(40, 0), MouseButton.Left);
        var edit = Assert.Single(proposed);
        Assert.True(edit.Position.X > 0.05f, $"X handle should move +X, got {edit.Position}");
        Assert.Equal(0f, edit.Position.Y, 3);
    }

    [AvaloniaFact]
    public void Rotate_ring_quarter_turn_rotates_the_2d_entity()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with { Is2D = true });
        host.Viewport.Tool = GamesSceneTool.Rotate;
        host.Viewport.SelectNode("Box");
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        var origin = host.WindowPoint("Box");
        var start = origin + new Vector(52, 0);
        var end = origin + new Vector(0, 52);
        host.Window.MouseMove(start); host.Window.MouseDown(start, MouseButton.Left);
        host.Window.MouseMove(end);
        host.Window.MouseUp(end, MouseButton.Left);
        var edit = Assert.Single(proposed);
        Assert.InRange(edit.RotationDegrees.Z, 80f, 100f);
    }

    [AvaloniaFact]
    public void Scale_handles_resize_along_their_axes_only()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with { Is2D = true });
        host.Viewport.Tool = GamesSceneTool.Scale;
        host.Viewport.SelectNode("Box");
        Assert.True(host.Viewport.TryGetSelectedBounds(out var bounds));
        var proposed = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => proposed.Add(e);
        Point ToWindow(Point viewportPoint) =>
            host.Viewport.TranslatePoint(viewportPoint, host.Window)!.Value;

        var corner = ToWindow(bounds.BottomRight);
        host.Window.MouseMove(corner); host.Window.MouseDown(corner, MouseButton.Left);
        host.Window.MouseMove(corner + new Vector(40, 20));
        host.Window.MouseUp(corner + new Vector(40, 20), MouseButton.Left);
        var cornerScaled = Assert.Single(proposed);
        Assert.True(cornerScaled.Scale.X > 1.05f && cornerScaled.Scale.Y > 1.05f,
            $"Corner handle should scale both axes, got {cornerScaled.Scale}");
        proposed.Clear();

        var edge = ToWindow(new Point(bounds.Right, bounds.Center.Y));
        host.Window.MouseMove(edge); host.Window.MouseDown(edge, MouseButton.Left);
        host.Window.MouseMove(edge + new Vector(40, 0));
        host.Window.MouseUp(edge + new Vector(40, 0), MouseButton.Left);
        var edgeScaled = Assert.Single(proposed);
        Assert.True(edgeScaled.Scale.X > 1.05f, $"Edge handle should scale X, got {edgeScaled.Scale}");
        Assert.Equal(1f, edgeScaled.Scale.Y, 3);
    }

    [AvaloniaFact]
    public void Idle_viewport_escape_bubbles_and_active_drag_consumes_it()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero));
        host.Viewport.Tool = GamesSceneTool.Move;
        Assert.True(host.Viewport.Focus());
        var bubbled = 0;
        var edits = new List<GamesViewportTransformEventArgs>();
        host.Window.KeyDown += (_, e) => { if (e.Key == Key.Escape) bubbled++; };
        host.Viewport.TransformProposed += (_, e) => edits.Add(e);
        host.Key(Key.Escape);
        Assert.Equal(1, bubbled);
        var start = host.WindowPoint("Box");
        var end = start + new Vector(40, 0);
        host.Window.MouseMove(start);
        host.Window.MouseDown(start, MouseButton.Left);
        host.Window.MouseMove(end);
        host.Key(Key.Escape);
        host.Window.MouseUp(end, MouseButton.Left);
        Assert.Equal(1, bubbled);
        Assert.Empty(edits);
    }

    [AvaloniaFact]
    public void Keyboard_selection_and_nudge_use_stable_scene_identity()
    {
        using var host = new Mounted(Node("Root/A", new(-2, 0, 0)), Node("Root/B", new(2, 0, 0)));
        var selections = new List<string?>(); var edits = new List<GamesViewportTransformEventArgs>();
        host.Viewport.SelectionChanged += (_, e) => selections.Add(e.NodePath);
        host.Viewport.TransformProposed += (_, e) => edits.Add(e);
        Assert.True(host.Viewport.Focus());
        host.Key(Key.Home); host.Key(Key.Right); host.Key(Key.Right, RawInputModifiers.Shift);
        Assert.Equal(new[] { "Root/A", "Root/B" }, selections);
        var edit = Assert.Single(edits);
        Assert.Equal("Root/B", edit.NodePath); Near(new(2.1f, 0, 0), edit.Position);
    }

    [AvaloniaFact]
    public void Keyboard_nudge_respects_enabled_move_snap_increment()
    {
        // Snapping is per-mode and saved (V3.1 §4): a keyboard nudge is a
        // transformation, so an enabled Move increment quantises it instead
        // of always stepping exactly one canvas/world unit.
        var hud = Node("HUD/Label", Vector3.Zero) with { HudBounds = new Rect(20, 20, 60, 30) };
        using (var host = new Mounted(hud))
        {
            host.Viewport.ViewKind = GamesSceneViewKind.Hud;
            host.Viewport.SnapSettings.SetMoveEnabled(true);
            Assert.True(host.Viewport.SnapSettings.TrySetMoveIncrement(2));
            host.Viewport.SelectNode(hud.NodePath); host.Viewport.Focus();
            GamesViewportTransformEventArgs? edit = null;
            host.Viewport.TransformProposed += (_, e) => edit = e;
            host.Key(Key.Right, RawInputModifiers.Shift);
            Assert.Equal(new Rect(22, 20, 60, 30), edit!.HudBounds);
        }

        var world = Node("Root/B", new Vector3(2, 0, 0)) with { Is2D = true };
        using var worldHost = new Mounted(world);
        worldHost.Viewport.SnapSettings.SetMoveEnabled(true);
        Assert.True(worldHost.Viewport.SnapSettings.TrySetMoveIncrement(2));
        worldHost.Viewport.SelectNode(world.NodePath); worldHost.Viewport.Focus();
        GamesViewportTransformEventArgs? worldEdit = null;
        worldHost.Viewport.TransformProposed += (_, e) => worldEdit = e;
        worldHost.Key(Key.Right, RawInputModifiers.Shift);
        Assert.Equal("Root/B", worldEdit!.NodePath); Near(new Vector3(4, 0, 0), worldEdit.Position);
    }

    [AvaloniaFact]
    public void Hud_corner_drag_resizes_once_and_escape_cancels_without_changing_authored_bounds()
    {
        var original = new Rect(20, 20, 40, 30);
        var node = Node("HUD/Label", Vector3.Zero) with
        { HudBounds = original, HudText = "Actual label", HudMinimumSize = new Size(20, 10) };
        using var host = new Mounted(node);
        host.Viewport.ViewKind = GamesSceneViewKind.Hud;
        host.Viewport.HudCanvasSize = new(100, 100);
        host.Viewport.FitToScene(); host.Viewport.SelectNode(node.NodePath);
        Assert.True(host.Viewport.TryGetHudScreenBounds(node.NodePath, out var shown));
        var start = host.Viewport.TranslatePoint(shown.BottomRight, host.Window)!.Value;
        var delta = new Vector(shown.Width / 2, shown.Height / 3);
        var edits = new List<GamesViewportTransformEventArgs>();
        host.Viewport.TransformProposed += (_, e) => edits.Add(e);
        host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(start + delta);
        Assert.Empty(edits);
        host.Key(Key.Escape); host.Window.MouseUp(start + delta, MouseButton.Left);
        Assert.Empty(edits);
        host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(start + delta);
        Assert.Empty(edits);
        host.Window.MouseUp(start + delta, MouseButton.Left);
        var resized = Assert.Single(edits).HudBounds!.Value;
        Assert.Equal(original.Position, resized.Position);
        Assert.InRange(resized.Width, 59.999, 60.001);
        Assert.InRange(resized.Height, 39.999, 40.001);
        Assert.Equal(original, Assert.Single(host.Viewport.Nodes).HudBounds);
    }

    [AvaloniaFact]
    public void Hud_overlay_respects_parent_clipping_and_moves_in_canvas_pixels()
    {
        var node = Node("HUD/Label", Vector3.Zero) with
        {
            HudBounds = new Rect(20, 20, 60, 30), HudClipBounds = new Rect(20, 20, 20, 30), HudText = "Project text"
        };
        using var host = new Mounted(node);
        host.Viewport.ViewKind = GamesSceneViewKind.Hud; host.Viewport.HudCanvasSize = new(100, 100);
        host.Viewport.FitToScene();
        Assert.True(host.Viewport.TryGetNodeScreenPoint(node.NodePath, out var centre));
        Assert.Null(host.Viewport.HitTestNode(centre)); // Centre lies outside the supplied ancestor clip.
        host.Viewport.Nodes = [node with { HudClipBounds = null }];
        Assert.Equal(node.NodePath, host.Viewport.HitTestNode(centre));
        host.Viewport.ViewKind = GamesSceneViewKind.Perspective3D;
        Assert.Null(host.Viewport.HitTestNode(centre));
        host.Viewport.ShowHudOverlay = true;
        Assert.Equal(node.NodePath, host.Viewport.HitTestNode(centre));
        host.Viewport.SelectNode(node.NodePath); host.Viewport.Focus();
        GamesViewportTransformEventArgs? edit = null;
        host.Viewport.TransformProposed += (_, e) => edit = e;
        host.Key(Key.Right, RawInputModifiers.Shift);
        Assert.Equal(new Rect(21, 20, 60, 30), edit!.HudBounds);
    }

    [AvaloniaFact]
    public void Scene_surface_is_neutral_and_the_grid_covers_the_whole_drawing_area()
    {
        using var host = new Mounted(Node("Root/Box", new(0.15f, 0.0f, -0.2f)));
        // A strongly tinted themed workspace behind the scene must not tint
        // the actual scene surface.
        var workspace = Color.FromRgb(0x0B, 0x33, 0x6B);
        host.Window.Resources["CuiWorkspaceBrush"] = new SolidColorBrush(workspace);
        static double Luma(Color c) => (.2126 * c.R + .7152 * c.G + .0722 * c.B) / 255d;
        var dark = Assert.IsAssignableFrom<ISolidColorBrush>(host.Viewport.ResolveSurfaceBrush(ThemeVariant.Dark));
        var light = Assert.IsAssignableFrom<ISolidColorBrush>(host.Viewport.ResolveSurfaceBrush(ThemeVariant.Light));
        foreach (var surface in new[] { dark.Color, light.Color })
        {
            var spread = Math.Max(surface.R, Math.Max(surface.G, surface.B))
                - Math.Min(surface.R, Math.Min(surface.G, surface.B));
            Assert.InRange(spread, 0, 8);
            Assert.True(Math.Abs(surface.R - workspace.R) + Math.Abs(surface.G - workspace.G)
                + Math.Abs(surface.B - workspace.B) > 40, "The scene surface adopted the themed workspace tint " + surface + ".");
        }
        Assert.True(Luma(dark.Color) < 0.2, "The dark scene surface is not neutral-dark.");
        Assert.True(Luma(light.Color) > 0.85, "The light scene surface is not neutral-light.");
        // The same surface and grid are checked in actual rendered pixels when
        // the Skia capture platform is enabled, which normal suites do not use.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR")))
            Assert.Skip("Rendered-pixel verification needs the Skia capture platform (HAVEN_VISUAL_CAPTURE_DIR).");
        host.Pump(); host.Viewport.FitToScene(); host.Pump();

        (byte R, byte G, byte B)[] Capture(out int width, out int height, out int stride)
        {
            using var frame = host.Window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The viewport did not render a frame.");
            using var locked = frame.Lock();
            width = locked.Size.Width; height = locked.Size.Height; stride = locked.RowBytes;
            var bytes = new byte[stride * height];
            System.Runtime.InteropServices.Marshal.Copy(locked.Address, bytes, 0, bytes.Length);
            var colours = new (byte, byte, byte)[width * height];
            var bgra = locked.Format == PixelFormat.Bgra8888;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var offset = y * stride + x * 4;
                colours[y * width + x] = bgra
                    ? (bytes[offset + 2], bytes[offset + 1], bytes[offset])
                    : (bytes[offset], bytes[offset + 1], bytes[offset + 2]);
            }
            return colours;
        }

        var first = Capture(out var width, out var height, out _);
        Assert.True(width >= 900 && height >= 600, "The headless frame is smaller than the mounted window.");
        var origin = host.Viewport.TranslatePoint(default(Point), host.Window)!.Value;
        var left = (int)origin.X + 12; var top = (int)origin.Y + 42;
        var right = (int)origin.X + (int)host.Viewport.Bounds.Width - 12;
        var bottom = (int)origin.Y + (int)host.Viewport.Bounds.Height - 34;
        (byte, byte, byte) At((byte R, byte G, byte B)[] frame, int x, int y) => frame[y * width + x];
        // The modal colour is the surface: grid lines and one small node are sparse.
        var counts = new Dictionary<(byte, byte, byte), int>();
        for (var y = top + 8; y < bottom - 8; y += 3)
        for (var x = left + 8; x < right - 8; x += 3)
        { var colour = At(first, x, y); counts[colour] = counts.GetValueOrDefault(colour) + 1; }
        var shown = counts.MaxBy(pair => pair.Value).Key;
        var shownSpread = Math.Max(shown.Item1, Math.Max(shown.Item2, shown.Item3))
            - Math.Min(shown.Item1, Math.Min(shown.Item2, shown.Item3));
        var shownLuma = (.2126 * shown.Item1 + .7152 * shown.Item2 + .0722 * shown.Item3) / 255d;
        Assert.InRange(shownSpread, 0, 8);
        Assert.True(shownLuma < 0.2 || shownLuma > 0.85, "The rendered scene surface is not neutral: " + shown);

        // The grid must reach the far edge of the drawing area rather than
        // occupying a small square in the middle of the viewport. Give the grid
        // a known high-contrast pen so this checks geometry, not theme colour.
        host.Viewport.Background = new SolidColorBrush(Color.FromRgb(0x15, 0x17, 0x1B));
        host.Viewport.GridBrush = Brushes.White;
        host.Viewport.FitToScene(); host.Pump();
        var second = Capture(out _, out _, out _);
        var offSurface = 0;
        var strip = right - 6;
        for (var y = top + 2; y < bottom - 2; y++)
        for (var x = strip - 60; x < strip; x++)
            if ((.2126 * At(second, x, y).Item1 + .7152 * At(second, x, y).Item2 + .0722 * At(second, x, y).Item3) / 255d > 0.25)
                offSurface++;
        Assert.True(offSurface >= 100, "The grid reached only " + offSurface
            + " pixels at the drawing area's far edge; it does not fill the viewport.");

        // Keyboard focus is a compact rule under the view title, not a box
        // around the drawing area. The box looked like an unexplained camera
        // frame; use a known accent and a plain surface so the check is about
        // geometry rather than the current theme.
        host.Viewport.Accent = Brushes.Red;
        host.Viewport.GridBrush = Brushes.Transparent;
        host.Viewport.Background = new SolidColorBrush(Color.FromRgb(0x15, 0x17, 0x1B));
        Assert.True(host.Viewport.Focus());
        host.Pump();
        var third = Capture(out _, out _, out _);
        static bool Red((byte R, byte G, byte B) colour) => colour.R > 160 && colour.G < 90 && colour.B < 90;
        var edgeRed = 0;
        for (var y = top + 4; y < bottom - 4; y++)
        for (var x = right - 5; x < right; x++)
            if (Red(At(third, x, y))) edgeRed++;
        Assert.Equal(0, edgeRed);
        var indicator = 0;
        var indicatorTop = (int)origin.Y + 33;
        for (var y = indicatorTop; y < indicatorTop + 2; y++)
        for (var x = (int)origin.X + 14; x < (int)origin.X + 44; x++)
            if (Red(At(third, x, y))) indicator++;
        Assert.True(indicator >= 40, "The focused viewport shows only " + indicator
            + " accent pixels in its compact title rule; focus is not visible.");
    }

    [AvaloniaFact]
    public void Selected_bounds_project_inside_the_drawing_area_and_follow_selection()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero) with
        { Type = "Node3D", Primitive = GamesPrimitiveKind.Marker, MeshSize = null });
        Assert.False(host.Viewport.TryGetSelectedBounds(out _));
        host.Viewport.SelectedPath = "Box";
        Assert.True(host.Viewport.TryGetSelectedBounds(out var bounds));
        Assert.True(host.Viewport.TryGetNodeScreenPoint("Box", out var center));
        Assert.InRange(center.X, bounds.Left, bounds.Right);
        Assert.InRange(center.Y, bounds.Top, bounds.Bottom);
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
        Assert.InRange(bounds.Left, 0, host.Viewport.Bounds.Width);
        host.Viewport.SelectedPath = null;
        Assert.False(host.Viewport.TryGetSelectedBounds(out _));
    }

    [AvaloniaFact]
    public void Camera_speed_and_field_of_view_clamp_and_reset()
    {
        using var host = new Mounted(Node("Box", Vector3.Zero));
        host.Viewport.CameraSpeed = 99;
        Assert.Equal(5, host.Viewport.CameraSpeed);
        host.Viewport.CameraSpeed = double.NaN;
        Assert.Equal(1, host.Viewport.CameraSpeed);
        host.Viewport.FieldOfViewDegrees = 500;
        Assert.Equal(120, host.Viewport.FieldOfViewDegrees);
        host.Viewport.FieldOfViewDegrees = 1;
        Assert.Equal(10, host.Viewport.FieldOfViewDegrees);
        host.Viewport.CameraSpeed = 2.5;
        host.Viewport.FieldOfViewDegrees = 60;
        host.Viewport.FollowNodePath = "Box";
        host.Viewport.ResetCamera();
        Assert.Equal(1, host.Viewport.CameraSpeed);
        Assert.Equal(45, host.Viewport.FieldOfViewDegrees);
        Assert.Null(host.Viewport.FollowNodePath);
    }
}
