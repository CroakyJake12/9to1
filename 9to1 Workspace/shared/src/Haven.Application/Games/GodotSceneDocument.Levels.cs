namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>
    /// Persists a level's lighting model on its declared root node. Both the style and
    /// the level marker are ordinary scene metadata, so the real .tscn remains the
    /// single source of truth and exported builds read the same value. Only the root
    /// metadata keys are touched; node transforms, resources and every other byte of
    /// the original scene are preserved.
    /// </summary>
    public string SetLevelLightingStyle(string currentSourceText, GodotLevelLightingStyle style)
    {
        var root = Nodes.FirstOrDefault(node => node.Parent is null)
            ?? throw new InvalidDataException("A level needs one declared root node before it can store a lighting style.");
        return SetKnownProperties(currentSourceText, root.Identity,
        [
            (GodotLevelStyle.LightingProperty, Quoted(GodotLevelStyle.Value(style))),
            (GodotLevelStyle.LevelProperty, "true")
        ]);
    }
}
