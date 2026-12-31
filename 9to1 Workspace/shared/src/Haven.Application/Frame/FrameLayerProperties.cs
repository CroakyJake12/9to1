using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Core;

namespace Haven.Application;

public enum FrameBlend { Normal, Multiply, Screen, Overlay, Darken, Lighten }
public enum FrameMask { None, Oval, InverseOval }

/// <summary>Local, nondestructive compositing parameters on the original object.</summary>
public sealed record FrameLayerProperties(int Opacity = 100, FrameBlend Blend = FrameBlend.Normal,
    FrameMask Mask = FrameMask.None, int TextSize = 26)
{
    private const string Key = "frameLayerV1";

    public static FrameLayerProperties Read(ImagineEditableObject layer)
    {
        if (string.IsNullOrWhiteSpace(layer.MetadataJson) || !layer.MetadataJson.Contains(Key, StringComparison.Ordinal)) return new();
        using var document = JsonDocument.Parse(layer.MetadataJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty(Key, out var node)) return new();
        var properties = node.Deserialize<FrameLayerProperties>() ??
            throw new InvalidDataException("This layer’s appearance could not be read.");
        properties.Validate();
        return properties;
    }

    internal string Write(string metadata)
    {
        Validate();
        var root = string.IsNullOrWhiteSpace(metadata) ? new JsonObject() :
            JsonNode.Parse(metadata) as JsonObject ?? throw new InvalidDataException("Unsupported layer metadata.");
        root[Key] = JsonSerializer.SerializeToNode(this);
        return root.ToJsonString();
    }

    private void Validate()
    {
        if (Opacity is < 0 or > 100) throw new InvalidDataException("Opacity must be between 0% and 100%.");
        if (TextSize is < 6 or > 512) throw new InvalidDataException("Text size must be between 6 and 512 pixels.");
        if (!Enum.IsDefined(Blend)) throw new InvalidDataException("Choose a blend mode.");
        if (!Enum.IsDefined(Mask)) throw new InvalidDataException("Choose a layer mask.");
    }
}

public sealed partial class ImagineProjectSession
{
    // Publish a new session only after rendering and saving both succeed.
    public ImagineProjectSession DraftFrameEdit()
    {
        var draft = new ImagineProjectSession(Project);
        foreach (var previous in _undo.Reverse()) draft._undo.Push(previous);
        foreach (var next in _redo.Reverse()) draft._redo.Push(next);
        return draft;
    }

    public void EditFrameLayer(Guid id, string name, ImagineTransform bounds, FrameLayerProperties properties,
        string fill, string text)
    {
        if (SelectedObject() is not { IsLocked: false } layer || layer.Id != id)
            throw new InvalidOperationException("Select an unlocked layer.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160)
            throw new ArgumentException("Use a layer name of 1 to 160 characters.");
        if (!double.IsFinite(bounds.X) || Math.Abs(bounds.X) > 16384 ||
            !double.IsFinite(bounds.Y) || Math.Abs(bounds.Y) > 16384 ||
            !double.IsFinite(bounds.Width) || bounds.Width is < 1 or > 16384 ||
            !double.IsFinite(bounds.Height) || bounds.Height is < 1 or > 16384 ||
            !double.IsFinite(bounds.RotationDegrees) || Math.Abs(bounds.RotationDegrees) > 360)
            throw new ArgumentException("Use positive dimensions up to 16384 and rotation from −360° to 360°.");
        if (layer.Kind != ImagineObjectKind.Image &&
            (fill.Length != 7 || fill[0] != '#' || !fill.Skip(1).All(Uri.IsHexDigit)))
            throw new ArgumentException("Enter a colour such as #285DA4.");
        if (layer.Kind == ImagineObjectKind.Text && (string.IsNullOrWhiteSpace(text) || text.Length > 256))
            throw new ArgumentException("Enter a line of 1 to 256 characters.");
        var updated = layer with
        {
            Name = name.Trim(), Transform = bounds,
            Fill = layer.Kind == ImagineObjectKind.Image ? layer.Fill : fill,
            Text = layer.Kind == ImagineObjectKind.Text ? text : layer.Text,
            MetadataJson = properties.Write(layer.MetadataJson)
        };
        if (layer == updated) return;
        Apply("edit-layer", Project.Selection, "user", null, project => project with
        {
            Objects = project.Objects.Select(item => item.Id == id ? updated : item).ToArray()
        });
    }
}
