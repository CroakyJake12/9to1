namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>Removes a plain local leaf from the exact draft only. No file is written.</summary>
    public string DeleteSceneLeaf(string current, GodotSceneNodeIdentity identity)
    {
        var node = DemandCurrent(current, identity);
        if (!CanDeleteSceneLeaf(node.NodePath))
            throw new InvalidDataException("This scene entity cannot safely be removed.");
        var section = _nodeSections[node.NodePath];
        var propertyLines = section.Properties.Select(property => property.SourceLine).ToHashSet();
        List<(GodotSceneTextSpan Span, string Text)> edits =
            [(new(section.Header.Start, section.Header.End - section.Header.Start), "")];
        foreach (var line in Lines(SourceText).Where(line => propertyLines.Contains(line.Number)))
            edits.Add((new(line.Start, line.End - line.Start), ""));
        var result = Replace(current, edits);
        var parsed = Parse(ProjectRoot, SceneRelativePath, result);
        if (!parsed.IsEditable || !parsed.Nodes.Select(other => other.Identity).SequenceEqual(
            Nodes.Where(other => other.NodePath != node.NodePath).Select(other => other.Identity)))
            throw new InvalidDataException("Removing this entity would change the scene unexpectedly.");
        return result;
    }

    public bool CanDeleteSceneLeaf(string path)
    {
        var node = Nodes.FirstOrDefault(other => other.NodePath == path);
        if (!IsEditable || node is not { Parent: not null, IsEditable: true } || Warnings.Count != 0
            || Nodes.Any(other => other.Parent == path || other.NodePath.StartsWith(path + "/", StringComparison.Ordinal)))
            return false;
        // Certify only a plain, transform-only local scene. Refuse resources,
        // instances, connections, scripts, path-looking strings and all unknown
        // metadata, rather than guessing what runtime references may exist.
        if (Nodes.Any(other => other.Type is not ("Node" or "Node2D" or "Node3D"))) return false;
        foreach (var part in _sections)
        {
            if (part.Kind == "gd_scene")
            {
                if (part.Properties.Count != 0 || part.Attributes.Keys.Any(key => key is not ("format" or "uid" or "load_steps")))
                    return false;
                continue;
            }
            if (part.Kind != "node" || part.Attributes.Keys.Any(key => key is not ("name" or "type" or "parent"))
                || part.Properties.Any(property => !IsReferenceFreeLeafDeletionProperty(property)))
                return false;
        }
        var section = _nodeSections[path];
        // Preserve standalone trivia and refuse selected inline comments.
        var header = SourceText[section.Header.Start..section.Header.ContentEnd];
        if (header.Contains(';') || !header.TrimEnd().EndsWith(']')) return false;
        foreach (var property in section.Properties)
        {
            var end = property.ValueSpan.End;
            while (end < SourceText.Length && SourceText[end] is not ('\r' or '\n'))
                if (!char.IsWhiteSpace(SourceText[end++])) return false;
        }
        return true;
    }

    private static bool IsReferenceFreeLeafDeletionProperty(GodotSceneDocumentProperty property) =>
        property.IsEditable && (property.Name switch
        {
            "position" or "scale" => property.Kind is GodotSceneValueKind.Vector2 or GodotSceneValueKind.Vector3,
            "rotation" or "rotation_degrees" => property.Kind is GodotSceneValueKind.Number or GodotSceneValueKind.Vector3,
            "transform" => property.Kind is GodotSceneValueKind.Transform2D or GodotSceneValueKind.Transform3D,
            "visible" or "top_level" => property.Kind == GodotSceneValueKind.Boolean,
            "skew" or "z_index" => property.Kind == GodotSceneValueKind.Number,
            _ => false
        });
}
