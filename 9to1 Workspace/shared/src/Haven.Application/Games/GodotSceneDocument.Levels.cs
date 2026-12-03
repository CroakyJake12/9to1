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
        var updated = SetKnownProperties(currentSourceText, root.Identity,
        [
            (GodotLevelStyle.LightingProperty, Quoted(GodotLevelStyle.Value(style))),
            (GodotLevelStyle.LevelProperty, "true")
        ]);
        // Earlier Games builds wrote `metadata/9to1_*`. Godot rejects those
        // identifiers, so they produced engine errors on load and the saved
        // style never took effect. Remove only those exact legacy lines now
        // that the equivalent valid keys have been written.
        return RemoveLegacyLevelProperties(updated, root.Identity);
    }

    private string RemoveLegacyLevelProperties(string current, GodotSceneNodeIdentity identity)
    {
        var repaired = Parse(ProjectRoot, SceneRelativePath, current);
        var node = repaired.GetNode(identity.NodePath);
        var legacy = node.Properties.Where(property => GodotLevelStyle.IsLegacyProperty(property.Name)).ToArray();
        if (legacy.Length == 0) return current;
        var lines = Lines(current);
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        foreach (var property in legacy)
        {
            if (property.SourceLine < 1 || property.SourceLine > lines.Count) continue;
            var line = lines[property.SourceLine - 1];
            var content = current[line.Start..line.ContentEnd].TrimStart();
            if (!content.StartsWith(property.Name, StringComparison.Ordinal)) continue;
            if (content.Length > property.Name.Length
                && !char.IsWhiteSpace(content[property.Name.Length]) && content[property.Name.Length] != '=')
                continue;
            edits.Add((new(line.Start, line.End - line.Start), ""));
        }
        return edits.Count == 0 ? current : Replace(current, edits);
    }
}
