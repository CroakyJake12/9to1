using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Haven.Desktop.Views.Pages.Games;
using Vector = Avalonia.Vector;

namespace Haven.Desktop.Tests;

public sealed class GamesSceneViewportTests
{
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
}
