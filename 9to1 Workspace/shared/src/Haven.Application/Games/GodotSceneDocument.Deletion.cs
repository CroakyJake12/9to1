namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>Removes a plain local leaf from the exact draft only. No file is written.</summary>
    public string DeleteSceneLeaf(string current, GodotSceneNodeIdentity identity)
    {
        var node = DemandCurrent(current, identity);
        if (!CanChangePlainSceneLeaf(node.NodePath))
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

    /// <summary>Renames a plain local leaf without changing any other source bytes.</summary>
    public (string Text, string Path) RenameSceneLeaf(string current, GodotSceneNodeIdentity identity, string name)
    {
        var node = DemandCurrent(current, identity);
        if (!CanChangePlainSceneLeaf(node.NodePath))
            throw new InvalidDataException("This scene entity cannot safely be renamed.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name != name.Trim()
            || name.Any(c => char.IsControl(c) || c is '.' or '/' or '\\' or ':' or '@' or '"' or '%'))
            throw new InvalidDataException("Use a unique name without reserved characters.");
        if (name == node.Name) return (current, node.NodePath);
        if (Nodes.Any(other => other.NodePath != node.NodePath && other.Parent == node.Parent
            && string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("An entity with that name already exists under this parent.");
        var header = _nodeSections[node.NodePath].Header;
        var original = current[header.Start..header.ContentEnd];
        // Rename only the name span; preserve the original parent literal.
        if (!TryHeaderValueSpans(original, out var values) || !values.TryGetValue("name", out var value))
            throw new InvalidDataException("This entity's original name could not be read.");
        var next = Replace(current, [(new(header.Start + value.Start, value.Length), Quoted(name))]);
        var path = node.Parent == "." ? name : node.Parent + "/" + name;
        var expected = Nodes.Select(other => other.NodePath == node.NodePath
            ? other.Identity with { NodePath = path } : other.Identity);
        var parsed = Parse(ProjectRoot, SceneRelativePath, next);
        if (!parsed.IsEditable || !parsed.Nodes.Select(other => other.Identity).SequenceEqual(expected))
            throw new InvalidDataException("Renaming this entity would change the scene unexpectedly.");
        return (next, path);
    }

    public bool CanChangePlainSceneLeaf(string path)
    {
        var node = Nodes.FirstOrDefault(other => other.NodePath == path);
        if (!IsEditable || node is not { Parent: not null, IsEditable: true } || Warnings.Count != 0
            || Nodes.Any(other => other.Parent == path || other.NodePath.StartsWith(path + "/", StringComparison.Ordinal)))
            return false;
        if (!CertifyPlainTransformScene()) return false;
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

    /// <summary>Certifies only a plain, transform-only local scene. Refuses
    /// resources, instances, connections, scripts, path-looking strings and
    /// all unknown metadata, rather than guessing what runtime references may
    /// exist. Shared by leaf rename/delete and subtree reparenting.</summary>
    private bool CertifyPlainTransformScene()
    {
        if (Nodes.Any(other => other.Type is not ("Node" or "Node2D" or "Node3D"))) return false;
        var root = _nodeSections[Nodes.Single(other => other.Parent is null).NodePath];
        var levelMetadata = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in _sections)
        {
            if (part.Kind == "gd_scene")
            {
                if (part.Properties.Count != 0 || part.Attributes.Keys.Any(key => key is not ("format" or "uid" or "load_steps")))
                    return false;
                continue;
            }
            if (part.Kind != "node" || part.Attributes.Keys.Any(key => key is not ("name" or "type" or "parent")))
                return false;
            foreach (var property in part.Properties)
            {
                if (IsReferenceFreeLeafDeletionProperty(property)) continue;
                // These exact scalar declarations are written by the ordinary
                // in-world scene creator on its actual root. Do not broaden
                // this exception to other metadata, legacy names, child nodes,
                // alternate values, duplicate declarations or expressions.
                if (!ReferenceEquals(part, root) || !IsExactDefaultRootMetadata(property)
                    || !levelMetadata.Add(property.Name)) return false;
            }
        }
        return true;
    }

    private static bool IsExactDefaultRootMetadata(GodotSceneDocumentProperty property) =>
        property.IsEditable && (property.Name switch
        {
            GodotLevelStyle.LevelProperty => property.Kind == GodotSceneValueKind.Boolean
                && property.Boolean == true && property.RawValue == "true",
            GodotLevelStyle.LightingProperty => property.Kind == GodotSceneValueKind.String
                && property.Text == GodotLevelStyle.InWorldValue && property.RawValue == Quoted(GodotLevelStyle.InWorldValue),
            _ => false
        });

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
