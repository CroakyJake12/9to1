using Haven.Application;
using Haven.Core;

namespace CakeOS.Apps.Boards.Contract;

/// <summary>A Board owns the placement of a drawing. Its contents remain a
/// canonical vector shape or a group of canonical strokes on one layer.</summary>
public sealed record BoardDrawing
{
    public DocumentVectorShape? Shape { get; init; }
    public List<CanvasInkStroke> Ink { get; init; } = [];

    internal void Validate()
    {
        if (Ink is null || (Shape is null ? Ink.Count is < 1 or > 256 : Ink.Count != 0))
            throw new InvalidDataException("Choose one shape or a group of strokes.");
        if (Shape is not null)
        {
            if (!DocumentVectorShapeValidator.Validate(Shape).IsValid)
                throw new InvalidDataException("The drawing contains invalid shape geometry.");
            return;
        }

        var ids = new HashSet<Guid>();
        var remaining = 100_000;
        foreach (var stroke in Ink)
        {
            if (stroke is null || stroke.StrokeId == Guid.Empty || !ids.Add(stroke.StrokeId) ||
                stroke.LayerId == Guid.Empty || stroke.LayerId != Ink[0].LayerId || stroke.RevisionId == Guid.Empty ||
                stroke.Transform != new CanvasTransform() || stroke.PathGeometry is not null ||
                stroke.ResolvedBrushProperties is not { EngineId: "rnote", EngineParameters: not null } ||
                stroke.Samples is not { Count: > 0 } || stroke.Samples.Count > remaining ||
                stroke.Samples.Any(p => p is null || !(p.X is >= -100000 and <= 100000) ||
                    !(p.Y is >= -100000 and <= 100000) || !(p.Pressure is >= 0 and <= 1) ||
                    !double.IsFinite(p.TiltX) || !double.IsFinite(p.TiltY)))
                throw new InvalidDataException("The drawing contains invalid strokes.");
            remaining -= stroke.Samples.Count;
        }
    }

    internal BoardDrawing Duplicate()
    {
        if (Shape is not null) return new() { Shape = DocumentVectorShapes.CloneForInsertion(Shape) };
        // The block has already been deep copied. Change only owned identities.
        var layer = Guid.NewGuid();
        return new() { Ink = Ink.Select(stroke => stroke with
        {
            StrokeId = Guid.NewGuid(), RevisionId = Guid.NewGuid(), LayerId = layer
        }).ToList() };
    }
}
