using System.Globalization;
using System.Text.Json;
using Haven.Core;

namespace HavenOS.Home.Core;

/// <summary>The authored frame travels with a vector path. Transfer a size in
/// document pixels, never a camera zoom, screen position or device identity.</summary>
public readonly record struct WorkShapeFrame(double Width, double Height)
{
    private const string WidthKey = "9to1.shape.width";
    private const string HeightKey = "9to1.shape.height";
    private bool Valid => Width is >= 1 and <= 16384 && Height is >= 1 and <= 16384;

    public static WorkShapeFrame Default(DocumentVectorShape shape)
    {
        var ratio = Math.Clamp(shape.ViewBox.Width / shape.ViewBox.Height, .05, 20);
        var width = Math.Min(230, 230 * ratio);
        return new(width, width / ratio);
    }

    public WorkShapeFrame Fit(double width, double height)
    {
        if (!Valid || !(width > 0) || !(height > 0))
            throw new InvalidDataException("Choose a shape with a supported size.");
        var scale = Math.Min(1, Math.Min(width / Width, height / Height));
        return new(Math.Max(1, Width * scale), Math.Max(1, Height * scale));
    }

    public HomeProductivityObject Project(DocumentVectorShape shape)
    {
        if (!Valid) throw new InvalidDataException("Choose a shape with a supported size.");
        var item = new HomeVectorShapeObjectHandler().Project(shape);
        return HomeProductivityGeometryOperations.Project(item,
            new(1, "document-pixel", Width, Height, HomeProductivityAffine.Identity));
    }

    public static WorkShapeFrame Read(HomeProductivityObject source, DocumentVectorShape shape)
    {
        if (source.Layout.ValueKind != JsonValueKind.Object ||
            !source.Layout.TryGetProperty(HomeProductivityGeometryOperations.LayoutProperty, out _)) return Default(shape);
        var bounds = HomeProductivityGeometryOperations.Read(source);
        if (bounds.LocalToDocument != HomeProductivityAffine.Identity)
            throw new InvalidDataException("This shape has an unsupported placement.");
        var unit = bounds.Unit == "typographic-point" ? 96d / 72 : 1;
        var frame = new WorkShapeFrame(bounds.Width * unit, bounds.Height * unit);
        return frame.Valid ? frame : throw new InvalidDataException("This shape is too large or too small.");
    }

    public static WorkShapeFrame Read(NotesBlock block)
    {
        if (block.VectorShape is not { } shape) throw new InvalidDataException("Choose a custom shape.");
        if (block.Metadata.TryGetValue(WidthKey, out var w) && block.Metadata.TryGetValue(HeightKey, out var h) &&
            double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) &&
            double.TryParse(h, NumberStyles.Float, CultureInfo.InvariantCulture, out var height) &&
            new WorkShapeFrame(width, height) is { Valid: true } frame) return frame;
        return Default(shape);
    }

    // Write owns size and position in the flow layout. Keep rotation,
    // reflection and the pivot on the paths without applying scale twice.
    public static WorkShapeFrame WriteSize(NotesBlock block)
    {
        var frame = Read(block);
        var transform = block.VectorShape!.Transform;
        return new(Math.Clamp(frame.Width * Math.Abs(transform.ScaleX), 1, 16384),
            Math.Clamp(frame.Height * Math.Abs(transform.ScaleY), 1, 16384));
    }

    public static DocumentVectorShape WritePaths(NotesBlock block)
    {
        var shape = block.VectorShape ?? throw new InvalidDataException("Choose a custom shape.");
        var transform = shape.Transform;
        return new DocumentVectorShape
        {
            Id = shape.Id, Name = shape.Name, SourceKind = shape.SourceKind, GallerySourceId = shape.GallerySourceId,
            ViewBox = shape.ViewBox, Paths = shape.Paths, ClippingPathId = shape.ClippingPathId,
            ConnectorPoints = shape.ConnectorPoints, AccessibilityDescription = shape.AccessibilityDescription,
            Metadata = shape.Metadata,
            Transform = new DocumentVectorTransform
            {
                OriginX = transform.OriginX, OriginY = transform.OriginY, RotationDegrees = transform.RotationDegrees,
                ScaleX = Math.Sign(transform.ScaleX), ScaleY = Math.Sign(transform.ScaleY)
            }
        };
    }

    public NotesBlock AsBlock(DocumentVectorShape shape)
    {
        if (!Valid) throw new InvalidDataException("This shape has an unsupported size.");
        var block = new NotesBlock { Kind = NotesBlockKind.Shape, VectorShape = shape };
        block.Metadata[WidthKey] = Width.ToString("R", CultureInfo.InvariantCulture);
        block.Metadata[HeightKey] = Height.ToString("R", CultureInfo.InvariantCulture);
        return block;
    }
}
