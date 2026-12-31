using System.Text.Json;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Canvas;

/// <summary>Self-contained Home blocks on the canonical Canvas page. The
/// geometry is in drawing coordinates. Units maps one layout pixel to the
/// drawing at insertion time, so zooming later moves and scales all edits.</summary>
public static class CanvasWorkContent
{
    private const string UnitsKey = "9to1.work.units";
    private const string BlockKey = "9to1.work.v1";

    public static HomeProductivityContext Context(Guid document, Guid version) =>
        WorkTransfer.Context("canvas", document, 0, "drawing.ink", "drawing.vector") with
        {
            ArtifactRevision = new(VersionId: version)
        };

    public static bool IsBlock(CanvasObject item) => item.SharedObjectRef is null &&
        item.Style?.Properties?.ContainsKey(BlockKey) == true;

    public static double Units(CanvasObject item) =>
        item.Style?.Properties?.TryGetValue(UnitsKey, out var value) == true &&
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var units) && units is >= .01 and <= 1000
            ? units : 1;

    public static HomeProductivityObject Read(CanvasObject item)
    {
        if (!IsBlock(item) || item.SharedPayload is not { ValueKind: JsonValueKind.Object } payload ||
            item.Transform != new CanvasTransform() || item.Geometry is not { Width: > 0, Height: > 0 } rect ||
            Math.Abs(rect.X) > 1_000_000 || Math.Abs(rect.Y) > 1_000_000 ||
            rect.Width / Units(item) > 16384 || rect.Height / Units(item) > 16384)
            throw new InvalidDataException("This Canvas object needs a different renderer.");
        var value = payload.Deserialize<HomeProductivityObject>(JsonSerializerOptions.Web);
        if (value is null || value.ObjectId != item.ObjectId || value.ObjectType != item.ObjectTypeId ||
            value.ObjectType == "drawing.vector" && value.SchemaVersion != 1 || value.Extensions is { Count: > 0 } || value.AssetReferences is not { Count: 0 } ||
            value.Formatting.ValueKind != JsonValueKind.Object || value.Layout.ValueKind != JsonValueKind.Object ||
            value.Accessibility.ValueKind != JsonValueKind.Object || value.Content.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The drawing contains an invalid object.");
        if (value.ObjectType == "drawing.vector")
            _ = HomeVectorShapeObjectHandler.ReadCanonical(value.Content, value.ObjectId);
        else if (WorkTransfer.TextTypes.Contains(value.ObjectType))
        {
            var block = WorkTransfer.ReadNotes(value);
            // Early Canvas drafts used a larger, bold heading on screen while
            // the stored input still carried the paragraph defaults. Resolve
            // the appearance at the boundary without rewriting the source.
            if (block.Kind == NotesBlockKind.Heading && !value.Formatting.TryGetProperty("resolvedText", out _))
            {
                var heading = WorkTransfer.DefaultCharacter(block);
                foreach (var run in block.Runs)
                {
                    if (run.FontSize == 14) run.FontSize = heading.FontSize;
                    run.Bold = heading.Bold;
                }
                return WorkTransfer.Project(block);
            }
        }
        else throw new InvalidDataException("This object cannot be edited as a Canvas block.");
        return value;
    }

    public static CanvasObject Create(HomeProductivityObject value, Guid layer, CanvasRect geometry, double units)
    {
        if (layer == Guid.Empty || value.ObjectId == Guid.Empty || !(units is >= .01 and <= 1000))
            throw new InvalidDataException("Choose a valid layer and zoom level.");
        var item = new CanvasObject
        {
            ObjectId = value.ObjectId, LayerId = layer, ObjectTypeId = value.ObjectType, Geometry = geometry,
            SharedPayload = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web),
            Style = new CanvasObjectStyle
            {
                Properties = new(StringComparer.Ordinal)
                {
                    [BlockKey] = JsonSerializer.SerializeToElement(1),
                    [UnitsKey] = JsonSerializer.SerializeToElement(units)
                }
            },
            Accessibility = new CanvasAccessibilityMetadata
            {
                Name = value.ObjectType switch
                {
                    "table" => "Table", "drawing.vector" => "Shape", "text.heading" => "Heading",
                    "text.checklist" => "Checklist", "text.list" => "List", "code.block" => "Code", _ => "Text"
                }
            }
        };
        _ = Read(item);
        return item;
    }

    public static CanvasObject Edit(CanvasObject item, NotesBlock revised)
    {
        var value = WorkTransfer.Project(revised);
        if (value.ObjectId != item.ObjectId || value.ObjectType != item.ObjectTypeId)
            throw new InvalidDataException("The edited block no longer matches the selection.");
        return item with { SharedPayload = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web) };
    }

    public static string PlainText(HomeProductivityObject item) => item.ObjectType switch
    {
        "drawing.ink" => "Drawing",
        "drawing.vector" => HomeVectorShapeObjectHandler.ReadCanonical(item.Content, item.ObjectId).Name,
        _ => WorkTransfer.PlainText(WorkTransfer.ReadNotes(item))
    };

    public static CanvasInkStroke ReadInk(HomeProductivityObject item)
    {
        var stroke = new CanvasInkObjectHandler().ReadStroke(item);
        if (stroke.PathGeometry is not null || stroke.Transform != new CanvasTransform())
            throw new InvalidDataException("This path needs the native Canvas format.");
        return stroke;
    }

    public static (RnotePointerSample[] Samples, CanvasRnoteInkStyle Style) Ink(HomeProductivityObject item)
    {
        var stroke = ReadInk(item);
        return (stroke.Samples.Select(p => new RnotePointerSample(p.X, p.Y, p.Pressure, p.TiltX, p.TiltY)).ToArray(),
            CanvasInkObjectHandler.ResolveStyle(stroke));
    }

    public static HomeProductivityObject PendingStroke(HomeProductivityEngine engine, CanvasStrokeWriteIntent intent,
        Guid layerId) => Stroke(engine, new CanvasInkStroke
        {
            StrokeId = intent.OperationId, RevisionId = intent.OperationId, LayerId = layerId,
            ToolDefinitionId = intent.Style.ToolId, ResolvedBrushProperties = intent.Style.BrushSnapshot(),
            Samples = intent.Samples.Select(p => new CanvasStrokeSample(p.X, p.Y, p.Pressure, p.TiltX, p.TiltY)).ToList()
        });

    public static HomeProductivityObject Stroke(HomeProductivityEngine engine, CanvasInkStroke stroke)
    {
        if (stroke.PathGeometry is not null || stroke.Transform != new CanvasTransform())
            throw new InvalidDataException("This edited path needs the native Canvas format.");
        return engine.CreateObject("drawing.ink", stroke.StrokeId, JsonSerializer.SerializeToElement(stroke));
    }
}
