using Avalonia;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Actual donor layout for an upright editable Control. Local size is kept
/// separate from its canvas bounds so inherited scale never becomes a source offset.</summary>
internal sealed record GamesAuthoringControlGeometry(Rect CanvasBounds, GodotAuthoringVector LocalSize)
{
    public Point ToLocal(Point canvasPoint) => new(
        (canvasPoint.X - CanvasBounds.X) * LocalSize.X / CanvasBounds.Width,
        (canvasPoint.Y - CanvasBounds.Y) * LocalSize.Y / CanvasBounds.Height);

    public static bool TryRead(GodotAuthoringState state, GodotAuthoringAppliedLayout? applied,
        string nodeId, out GamesAuthoringControlGeometry? geometry)
    {
        geometry = null;
        if (state.View != GodotAuthoringView.Ui || applied is null || applied.SceneId != state.SceneId
            || applied.Sequence != state.Sequence || applied.Revision != state.Revision) return false;
        var node = state.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node?.Editable != true || node.Kind is GodotAuthoringNodeKind.Node or GodotAuthoringNodeKind.Node2D
            or GodotAuthoringNodeKind.Sprite2D) return false;
        var layout = applied.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (layout is not { Visible: true, Corners.Count: 4, Size: { } size }
            || !Positive(size.X) || !Positive(size.Y)) return false;
        var corners = layout.Corners;
        if (corners.Any(p => !Finite(p.X) || !Finite(p.Y))) return false;
        var width = corners[1].X - corners[0].X;
        var height = corners[3].Y - corners[0].Y;
        if (!Positive(width) || !Positive(height)) return false;
        // Godot returns top-left, top-right, bottom-right, bottom-left. Rotation,
        // skew and reflected axes require another placement tool, not guessed offsets.
        var toleranceX = Math.Max(1, width) * 1e-6;
        var toleranceY = Math.Max(1, height) * 1e-6;
        if (Math.Abs(corners[0].Y - corners[1].Y) > toleranceY || Math.Abs(corners[1].X - corners[2].X) > toleranceX
            || Math.Abs(corners[2].Y - corners[3].Y) > toleranceY || Math.Abs(corners[3].X - corners[0].X) > toleranceX) return false;
        geometry = new(new(corners[0].X, corners[0].Y, width, height), size);
        return true;
    }

    private static bool Finite(double value) => double.IsFinite(value) && Math.Abs(value) <= 1_000_000_000;
    private static bool Positive(double value) => Finite(value) && value > 0;
}
