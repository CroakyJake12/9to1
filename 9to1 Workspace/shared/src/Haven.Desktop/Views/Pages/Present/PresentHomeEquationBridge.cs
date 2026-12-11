using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Present;

/// <summary>Present adapter over the canonical Home equation owner
/// (s8.B.c.iii.7). Validation/cloning delegate to HomeEquationObjectHandler;
/// no Present-private equation schema is introduced.</summary>
public sealed class PresentHomeEquationBridge : IPresentSharedObjectBridge
{
    public PresentSharedObjectCapture Capture(JsonElement canonicalBundle)
    {
        HomeProductivityObject? obj;
        try
        {
            obj = JsonSerializer.Deserialize<HomeProductivityObject>(canonicalBundle.GetRawText());
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new PresentSharedObjectCapabilityException("InvalidSharedObjectBundle", error.Message);
        }
        if (obj is null || obj.ObjectType != "math.equation")
            throw new PresentSharedObjectCapabilityException("UnsupportedSharedObject",
                "This bridge only captures canonical math.equation objects.");
        try
        {
            HomeEquationObjectHandler.ReadCanonical(obj.Content, obj.ObjectId);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException)
        {
            throw new PresentSharedObjectCapabilityException("InvalidEquation", error.Message);
        }
        return new PresentSharedObjectCapture(obj.ObjectId, obj.ObjectType, obj.SchemaVersion, canonicalBundle.Clone());
    }

    public PresentSharedObjectCapture CloneForPaste(JsonElement canonicalBundle)
    {
        var captured = Capture(canonicalBundle);
        var obj = JsonSerializer.Deserialize<HomeProductivityObject>(captured.Bundle.GetRawText())!;
        var newId = Guid.NewGuid();
        var content = JsonNode.Parse(obj.Content.GetRawText())!.AsObject();
        content["Id"] = newId.ToString();
        var cloned = obj with
        {
            ObjectId = newId,
            Content = JsonSerializer.SerializeToElement(content)
        };
        HomeEquationObjectHandler.ReadCanonical(cloned.Content, newId);
        return new PresentSharedObjectCapture(newId, cloned.ObjectType, cloned.SchemaVersion,
            JsonSerializer.SerializeToElement(cloned));
    }

    public PresentSharedObjectSupport GetSupport(JsonElement canonicalBundle)
    {
        try
        {
            Capture(canonicalBundle);
            return new PresentSharedObjectSupport(true, true, "Supported",
                "Equation can be inserted; the slide shows its LaTeX source until mathematical layout rendering is available.");
        }
        catch (PresentSharedObjectCapabilityException error)
        {
            return new PresentSharedObjectSupport(false, false, error.Code, error.Message);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException or NotSupportedException)
        {
            return new PresentSharedObjectSupport(false, false, "InvalidEquation", error.Message);
        }
    }
}
