namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    /// <summary>Whether the plain certified subtree at <paramref name="path"/>
    /// may be reparented under an existing node in this scene. The moved node
    /// must not be the root, the new parent must exist, must not be the node
    /// itself or one of its descendants, and no sibling under the new parent
    /// may already carry the moved node's name.</summary>
    public bool CanReparentSceneNode(string path, string newParentPath)
    {
        var node = Nodes.FirstOrDefault(other => other.NodePath == path);
        if (!IsEditable || node is not { Parent: not null, IsEditable: true } || Warnings.Count != 0)
            return false;
        if (!CertifyPlainTransformScene()) return false;
        if (newParentPath == path
            || (path != "." && newParentPath.StartsWith(path + "/", StringComparison.Ordinal)))
            return false;
        var parent = Nodes.FirstOrDefault(other => other.NodePath == newParentPath);
        if (parent is null) return false;
        if (Nodes.Any(other => other.NodePath != path && other.Parent == newParentPath
            && string.Equals(other.Name, node.Name, StringComparison.OrdinalIgnoreCase)))
            return false;
        return SubtreeSectionsAreContiguous(path);
    }

    /// <summary>Whether any reparent target exists for the subtree at
    /// <paramref name="path"/> (used to gate the Move command before a parent
    /// is chosen).</summary>
    public bool CanReparentSceneNodeToAnyParent(string path)
    {
        var node = Nodes.FirstOrDefault(other => other.NodePath == path);
        if (node?.Parent is null) return false;
        return Nodes.Any(other => other.NodePath != path
            && !(path != "." && other.NodePath.StartsWith(path + "/", StringComparison.Ordinal))
            && CanReparentSceneNode(path, other.NodePath));
    }

    /// <summary>Moves a plain certified subtree under a new parent in this
    /// draft only. Parent attributes of the moved node and its descendants
    /// are rewritten to the remapped paths, and the subtree's section block
    /// is relocated immediately after the new parent's section block (Godot
    /// requires a parent section to precede its children). Every other byte
    /// is preserved; the result is re-parsed and identity-checked.</summary>
    public string ReparentSceneNode(string current, GodotSceneNodeIdentity identity, string newParentPath)
    {
        var node = DemandCurrent(current, identity);
        if (!CanReparentSceneNode(node.NodePath, newParentPath))
            throw new InvalidDataException("This entity cannot safely be moved there.");
        if (node.Parent == newParentPath) return current;

        var oldPath = node.NodePath;
        var newPath = newParentPath == "." ? node.Name : newParentPath + "/" + node.Name;
        string Remap(string p) => p == oldPath ? newPath
            : p.StartsWith(oldPath + "/", StringComparison.Ordinal) ? newPath + p[oldPath.Length..] : p;

        var subtree = Nodes.Where(n => n.NodePath == oldPath
            || n.NodePath.StartsWith(oldPath + "/", StringComparison.Ordinal)).ToList();

        // Rewrite parent attributes first (spans are absolute in `current`).
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        foreach (var entry in subtree)
        {
            var section = _nodeSections[entry.NodePath];
            var header = SourceText[section.Header.Start..section.Header.ContentEnd];
            if (!TryHeaderValueSpans(header, out var spans) || !spans.TryGetValue("parent", out var span))
                throw new InvalidDataException("This entity's original parent could not be read; the scene draft was not changed.");
            var newParentValue = entry.NodePath == oldPath ? newParentPath : Remap(entry.Parent!);
            edits.Add((new GodotSceneTextSpan(section.Header.Start + span.Start, span.Length), Quoted(newParentValue)));
        }
        var rewritten = Replace(current, edits);
        var intermediate = Parse(ProjectRoot, SceneRelativePath, rewritten);
        if (!intermediate.IsEditable)
            throw new InvalidDataException("Moving this entity would change the scene unexpectedly; the scene draft was not changed.");

        // Relocate the (now remapped) subtree block after the new parent's block.
        var moved = intermediate.Nodes.Where(n => n.NodePath == newPath
            || n.NodePath.StartsWith(newPath + "/", StringComparison.Ordinal)).ToList();
        var movedSections = moved.Select(n => intermediate._nodeSections[n.NodePath]).ToList();
        var blockStart = movedSections.Min(s => s.Header.Start);
        var lines = Lines(rewritten);
        var lineByNumber = lines.ToDictionary(l => l.Number);
        int BlockEnd(Section section)
        {
            var end = section.Header.End;
            foreach (var property in section.Properties)
                if (lineByNumber.TryGetValue(property.SourceLine, out var line)) end = Math.Max(end, line.End);
            return end;
        }
        var blockEnd = movedSections.Max(BlockEnd);
        var blockText = rewritten[blockStart..blockEnd];
        var parentSection = intermediate._nodeSections[newParentPath];
        var insertion = BlockEnd(parentSection);
        var withoutBlock = rewritten[..blockStart] + rewritten[blockEnd..];
        if (insertion > blockStart) insertion -= blockText.Length;
        var movedText = withoutBlock[..insertion] + blockText + withoutBlock[insertion..];

        var parsed = Parse(ProjectRoot, SceneRelativePath, movedText);
        var expected = Nodes.Select(n => n.Identity with { NodePath = Remap(n.NodePath) }).ToHashSet();
        if (!parsed.IsEditable
            || !parsed.Nodes.Select(n => n.Identity).ToHashSet().SetEquals(expected)
            || parsed.Nodes.Select(n => n.NodePath).ToHashSet().Count != Nodes.Count)
            throw new InvalidDataException("Moving this entity would change the scene unexpectedly; the scene draft was not changed.");
        return movedText;
    }

    /// <summary>Whether the subtree at <paramref name="path"/> may swap
    /// places with its adjacent sibling in <paramref name="delta"/> direction
    /// (−1 earlier, +1 later) under the same parent. Both subtree section
    /// blocks must be contiguous and separated by whitespace only. Unlike
    /// reparenting this needs no plain-scene certification: it only trades
    /// the two blocks' bytes, so scripted scenes reorder safely too.</summary>
    public bool CanReorderSceneNode(string path, int delta)
    {
        if (delta is not (-1 or 1)) return false;
        var node = Nodes.FirstOrDefault(other => other.NodePath == path);
        if (!IsEditable || node is not { Parent: not null, IsEditable: true } || Warnings.Count != 0)
            return false;
        if (AdjacentSiblingBlock(node, delta).Sibling is null) return false;
        return SubtreeSectionsAreContiguous(path);
    }

    private (GodotSceneDocumentNode Sibling, (int Start, int End) First, (int Start, int End) Second) AdjacentSiblingBlock(
        GodotSceneDocumentNode node, int delta)
    {
        var siblings = Nodes.Where(other => other.Parent == node.Parent).ToList();
        var index = siblings.FindIndex(other => other.NodePath == node.NodePath);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= siblings.Count) return default;
        var sibling = siblings[target];
        if (!SubtreeSectionsAreContiguous(sibling.NodePath)) return default;
        var mine = SubtreeBlock(node.NodePath);
        var theirs = SubtreeBlock(sibling.NodePath);
        var (first, second) = mine.Start < theirs.Start ? (mine, theirs) : (theirs, mine);
        if (first.End > second.Start
            || !string.IsNullOrWhiteSpace(SourceText[first.End..second.Start]))
            return default;
        return (sibling, first, second);
    }

    private (int Start, int End) SubtreeBlock(string path)
    {
        var sections = Nodes.Where(n => n.NodePath == path
            || n.NodePath.StartsWith(path + "/", StringComparison.Ordinal))
            .Select(n => _nodeSections[n.NodePath]).ToList();
        var lines = Lines(SourceText);
        var lineByNumber = lines.ToDictionary(l => l.Number);
        int BlockEnd(Section section)
        {
            var end = section.Header.End;
            foreach (var property in section.Properties)
                if (lineByNumber.TryGetValue(property.SourceLine, out var line)) end = Math.Max(end, line.End);
            return end;
        }
        return (sections.Min(s => s.Header.Start), sections.Max(BlockEnd));
    }

    /// <summary>Swaps a plain certified subtree's section block with its
    /// adjacent sibling's under the same parent, in this draft only. Node
    /// paths and parent attributes are unchanged; the result is re-parsed
    /// and identity/order-checked.</summary>
    public string ReorderSceneNode(string current, GodotSceneNodeIdentity identity, int delta)
    {
        var node = DemandCurrent(current, identity);
        if (!CanReorderSceneNode(node.NodePath, delta))
            throw new InvalidDataException("This entity cannot safely be reordered there.");
        var (sibling, first, second) = AdjacentSiblingBlock(node, delta);
        var parent = node.Parent!;
        var before = Nodes.Where(other => other.Parent == parent).Select(other => other.NodePath).ToList();
        var moved = current[..first.Start] + current[second.Start..second.End]
            + current[first.End..second.Start] + current[first.Start..first.End]
            + current[second.End..];
        var parsed = Parse(ProjectRoot, SceneRelativePath, moved);
        var expectedOrder = before.ToList();
        var at = expectedOrder.IndexOf(node.NodePath);
        (expectedOrder[at], expectedOrder[at + delta]) = (expectedOrder[at + delta], expectedOrder[at]);
        if (!parsed.IsEditable
            || !parsed.Nodes.Select(n => n.Identity).ToHashSet().SetEquals(Nodes.Select(n => n.Identity).ToHashSet())
            || !parsed.Nodes.Where(other => other.Parent == parent).Select(other => other.NodePath).SequenceEqual(expectedOrder)
            || sibling.Parent != parent)
            throw new InvalidDataException("Reordering this entity would change the scene unexpectedly; the scene draft was not changed.");
        return moved;
    }

    private bool SubtreeSectionsAreContiguous(string path)
    {
        var subtreePaths = Nodes.Where(n => n.NodePath == path
            || n.NodePath.StartsWith(path + "/", StringComparison.Ordinal))
            .Select(n => n.NodePath).ToHashSet(StringComparer.Ordinal);
        var indices = new List<int>();
        for (var i = 0; i < _sections.Count; i++)
        {
            var section = _sections[i];
            if (section.Kind != "node") continue;
            var owner = _nodeSections.FirstOrDefault(kv => ReferenceEquals(kv.Value, section)).Key;
            if (owner is not null && subtreePaths.Contains(owner)) indices.Add(i);
        }
        if (indices.Count != subtreePaths.Count || indices.Count == 0) return false;
        for (var i = indices[0]; i <= indices[^1]; i++)
        {
            var section = _sections[i];
            if (section.Kind != "node") return false;
            var owner = _nodeSections.FirstOrDefault(kv => ReferenceEquals(kv.Value, section)).Key;
            if (owner is null || !subtreePaths.Contains(owner)) return false;
        }
        return true;
    }
}
