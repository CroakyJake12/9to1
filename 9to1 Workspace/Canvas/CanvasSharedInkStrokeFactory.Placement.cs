using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Canvas;

public static partial class CanvasSharedInkStrokeFactory
{
    // Page layout cannot wait for a native paint. Measure each stroke in
    // logical units and leave the same nib allowance used during placement.
    public static (double Width, double Height) MeasureGroup(IReadOnlyList<CanvasInkStroke> strokes)
    {
        if (strokes.Count is < 1 or > MaximumObjects) throw new InvalidDataException("Choose a drawing.");
        var (minX, maxX, minY, maxY, padding) = GroupBounds(strokes);
        return (maxX - minX + padding, maxY - minY + padding);
    }

    private static (double, double, double, double, double) GroupBounds(IEnumerable<CanvasInkStroke> strokes)
    {
        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        var total = 0;
        var padding = 1d;
        foreach (var stroke in strokes)
        {
            padding = Math.Max(padding, stroke.ResolvedBrushProperties.BaseWidth);
            total = checked(total + stroke.Samples.Count);
            if (total > MaximumSamples || stroke.PathGeometry is not null || stroke.Transform != new CanvasTransform())
                throw new InvalidDataException("This drawing contains unsupported stroke geometry.");
            foreach (var point in stroke.Samples)
            {
                if (Math.Abs(point.X) > 100_000 || Math.Abs(point.Y) > 100_000)
                    throw new InvalidDataException("The drawing extends beyond the supported area.");
                minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X);
                minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y);
            }
        }
        if (total == 0) throw new InvalidDataException("This drawing is empty.");
        return (minX, maxX, minY, maxY, padding);
    }

    /// <summary>Rebind detached Home copies to one actual destination layer. Apply
    /// the same translation and scale to the whole group. Preserve pressure, tilt,
    /// timing, tool settings, extension fields and already reminted stroke IDs.</summary>
    public static IReadOnlyDictionary<Guid, JsonElement> Place(HomeProductivityEngine engine,
        HomeProductivityContext context, Guid layer, IReadOnlyList<HomeProductivityObject> detached,
        double width = LogicalWidth, double height = LogicalHeight) =>
        PlaceAt(engine, context, layer, detached, width, height, width / 2, height / 2);

    public static IReadOnlyDictionary<Guid, JsonElement> PlaceAt(HomeProductivityEngine engine,
        HomeProductivityContext context, Guid layer, IReadOnlyList<HomeProductivityObject> detached,
        double width, double height, double centreX, double centreY) =>
        PlaceWithin(engine, context, layer, detached, width, height, (_, _) => (centreX, centreY));

    /// <summary>Place a measured group as one operation. The destination can
    /// choose its centre without decoding the same paths or estimating scale.</summary>
    public static IReadOnlyDictionary<Guid, JsonElement> PlaceWithin(HomeProductivityEngine engine,
        HomeProductivityContext context, Guid layer, IReadOnlyList<HomeProductivityObject> detached,
        double width, double height, Func<double, double, (double X, double Y)> chooseCentre)
    {
        ArgumentNullException.ThrowIfNull(chooseCentre);
        DemandOwner(engine, context);
        DemandDimensions(width, height);
        if (layer == Guid.Empty || detached.Count is < 1 or > MaximumObjects)
            throw new InvalidDataException("Choose a drawing and a destination layer.");
        var (minX, maxX, minY, maxY, padding) = GroupBounds(detached.Select(item => Handler.ReadStroke(item)));
        var scale = Math.Min(1, .9 * Math.Min(width / Math.Max(1, maxX - minX), height / Math.Max(1, maxY - minY)));
        var lineWidth = Math.Max(.5, padding * scale);
        var (centreX, centreY) = chooseCentre((maxX - minX) * scale + lineWidth, (maxY - minY) * scale + lineWidth);
        var x = centreX - (maxX - minX) * scale / 2;
        var y = centreY - (maxY - minY) * scale / 2;
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new InvalidDataException("Choose a position on the drawing.");
        var output = new Dictionary<Guid, JsonElement>();
        foreach (var item in detached)
        {
            var payload = JsonNode.Parse(item.Content.GetRawText())!.AsObject();
            payload["LayerId"] = layer;
            // Use the same uniform scale for paths and their brush. Leave the
            // original pressure samples, texture seed and opacity untouched.
            if (scale < 1)
            {
                if (payload["ResolvedBrushProperties"] is not JsonObject brush ||
                    brush["BaseWidth"] is not JsonValue widthValue || !widthValue.TryGetValue<double>(out var original))
                    throw new InvalidDataException("This drawing is missing its stroke width.");
                brush["BaseWidth"] = Math.Max(.5, original * scale);
            }
            foreach (var entry in payload["Samples"]!.AsArray())
            {
                if (entry is not JsonObject point || point["X"] is not JsonValue px || point["Y"] is not JsonValue py ||
                    !px.TryGetValue<double>(out var sx) || !py.TryGetValue<double>(out var sy))
                    throw new InvalidDataException("This drawing has missing coordinates.");
                point["X"] = x + (sx - minX) * scale;
                point["Y"] = y + (sy - minY) * scale;
            }
            var value = item with { Content = JsonSerializer.SerializeToElement(payload) };
            var bundle = engine.SerializeSelection(context with { SelectedObjectIds = [item.ObjectId] }, [value]);
            using var copy = JsonDocument.Parse(engine.SerializeBundle(bundle));
            output.Add(item.ObjectId, CaptureBundle(engine, context, copy.RootElement));
        }
        return output;
    }
}
