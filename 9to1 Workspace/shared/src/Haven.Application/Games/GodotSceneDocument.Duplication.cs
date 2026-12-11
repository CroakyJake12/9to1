using System.Globalization;
using System.Text;

namespace Haven.Application.Games;

public sealed record GodotSceneDuplicateResult(string Text, string NodePath);

public sealed partial class GodotSceneDocument
{
    /// <summary>Duplicates one declared object and its supported child hierarchy
    /// as a sibling in the same scene draft. The original declaration, its
    /// properties and every untouched byte are retained; the copy's parent
    /// links point at the copied objects. Nothing is written to disk here;
    /// IGodotProjectWorkspace.SaveAsync publishes the ordinary scene save.</summary>
    public GodotSceneDuplicateResult DuplicateNode(string currentSourceText, GodotSceneNodeIdentity identity)
    {
        var selected = DemandCurrent(currentSourceText, identity);
        if (DuplicateBlocker(selected) is { } blocker) throw new InvalidDataException(blocker);
        var positions = new Dictionary<Section, int>();
        for (var index = 0; index < _sections.Count; index++) positions[_sections[index]] = index;
        var prefix = selected.NodePath + "/";
        var subtree = Nodes.Where(node => node.NodePath == selected.NodePath
            || node.NodePath.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (Nodes.Count + subtree.Length > GodotSceneOutline.MaximumNodes)
            throw new InvalidDataException("The scene node limit would be exceeded; the scene draft was not changed.");
        // Duplicate in place as a sibling. A new name is chosen against the real
        // siblings rather than trusting that the source used a free name.
        var siblings = Nodes.Where(node => node.Parent == selected.Parent)
            .Select(node => node.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = "";
        for (var suffix = 2; suffix <= 10_000; suffix++)
        {
            var candidate = selected.Name + suffix.ToString(CultureInfo.InvariantCulture);
            if (candidate.Length > 256) break;
            if (siblings.Contains(candidate)) continue;
            name = candidate; break;
        }
        if (name.Length == 0)
            throw new InvalidDataException("A unique name for the duplicated object could not be chosen in this scene.");
        var newRootPath = selected.Parent == "." ? name : selected.Parent + "/" + name;
        var newPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in subtree)
        {
            var suffix = node.NodePath == selected.NodePath ? "" : node.NodePath[(prefix.Length)..];
            newPaths[node.NodePath] = suffix.Length == 0 ? newRootPath : newRootPath + "/" + suffix;
        }
        var builder = new StringBuilder();
        var insertion = 0;
        foreach (var node in subtree.OrderBy(node => positions[_nodeSections[node.NodePath]]))
        {
            var section = _nodeSections[node.NodePath];
            var position = positions[section];
            var end = position + 1 < _sections.Count ? _sections[position + 1].Header.Start : SourceText.Length;
            var header = SourceText[section.Header.Start..section.Header.ContentEnd];
            var parent = node.NodePath == selected.NodePath
                ? selected.Parent!
                : newPaths[node.Parent!];
            var renamed = node.NodePath == selected.NodePath ? name : null;
            builder.Append(RewriteHeader(header, renamed, parent));
            builder.Append(SourceText[section.Header.ContentEnd..end]);
            insertion = end;
        }
        var newline = PreferredNewline();
        var leading = insertion > 0 && SourceText[insertion - 1] is not ('\r' or '\n') ? newline : "";
        var text = Replace(currentSourceText, [(new(insertion, 0), leading + builder)]);
        return new(text, newRootPath);
    }

    /// <summary>Returns the declared source text of one object and its child
    /// hierarchy, in scene order, for the clipboard entity-copy command.
    /// The scene text is never changed; unlike duplication this creates no
    /// new object and records no history.</summary>
    public string CopyNodeText(string nodePath)
    {
        var selected = Nodes.FirstOrDefault(node => node.NodePath == nodePath)
            ?? throw new InvalidDataException("The selected object is not declared in this scene.");
        var positions = new Dictionary<Section, int>();
        for (var index = 0; index < _sections.Count; index++) positions[_sections[index]] = index;
        var prefix = selected.NodePath + "/";
        var subtree = Nodes.Where(node => node.NodePath == selected.NodePath
            || node.NodePath.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        var builder = new StringBuilder();
        foreach (var node in subtree.OrderBy(node => positions[_nodeSections[node.NodePath]]))
        {
            var section = _nodeSections[node.NodePath];
            var position = positions[section];
            var end = position + 1 < _sections.Count ? _sections[position + 1].Header.Start : SourceText.Length;
            builder.Append(SourceText[section.Header.Start..end]);
        }
        return builder.ToString().TrimEnd() + "\n";
    }

    /// <summary>Returns the honest reason the selected object cannot be
    /// duplicated in this scene draft, or null when it can. The UI uses this
    /// rather than offering a command that would immediately refuse.</summary>
    public string? DuplicateBlocker(string nodePath)
    {
        var selected = Nodes.FirstOrDefault(node => node.NodePath == nodePath);
        return selected is null ? "The selected object is not declared in this scene." : DuplicateBlocker(selected);
    }

    private string? DuplicateBlocker(GodotSceneDocumentNode selected)
    {
        if (selected.Parent is null)
            return "The scene root cannot be duplicated. Select a child object to duplicate.";
        if (!IsEditable || !selected.IsEditable)
            return selected.ReadOnlyReason ?? "This scene cannot be safely duplicated.";
        var prefix = selected.NodePath + "/";
        var subtree = Nodes.Where(node => node.NodePath == selected.NodePath
            || node.NodePath.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        var declared = subtree.Select(node => node.NodePath).ToHashSet(StringComparer.Ordinal);
        foreach (var node in subtree)
        {
            if (!_nodeSections.TryGetValue(node.NodePath, out var section))
                return "The selected object's declaration is not available in this scene draft.";
            if (!node.IsEditable)
                return node.ReadOnlyReason ?? "This object cannot be duplicated safely in the scene draft.";
            if (node.Type is null || node.Declaration.InstancePath is not null || section.Attributes.ContainsKey("instance"))
                return "This object is a linked or inherited scene instance, which cannot be duplicated safely in the scene draft. "
                    + "Duplicate its source scene instead.";
            if (section.Attributes.ContainsKey("owner") || section.Attributes.ContainsKey("index"))
                return "This object declares an engine owner or sibling index, which cannot be duplicated safely in the scene draft.";
            if (node.NodePath != selected.NodePath && (node.Parent is null || !declared.Contains(node.Parent)))
                return "The selected object's child hierarchy has an undeclared parent; the scene draft was not changed.";
        }
        foreach (var section in _sections.Where(section => section.Kind == "connection"))
        {
            if (!section.Attributes.TryGetValue("from", out var rawFrom) || !TryQuoted(rawFrom, out var from)
                || !section.Attributes.TryGetValue("to", out var rawTo) || !TryQuoted(rawTo, out var to))
                return "A signal connection in this scene is ambiguous; the scene draft was not changed.";
            if (TouchesNode(from, selected.NodePath) || TouchesNode(to, selected.NodePath))
                return "This object has a signal connection, which is not duplicated. "
                    + "Review that connection in the engine editor before duplicating it.";
        }
        return null;
    }

    /// <summary>Only the enclosing scene gets a new identity. Imported or
    /// external resources keep their original IDs and all other bytes.</summary>
    public string TextForSceneCopy()
    {
        if (!IsEditable || _sections.FirstOrDefault() is not { Kind: "gd_scene" } scene
            || scene.Attributes.GetValueOrDefault("format") != "3")
            throw new InvalidDataException("Only a supported saved text scene can be duplicated.");
        if (!scene.Attributes.ContainsKey("uid")) return SourceText;
        var raw = SourceText[scene.Header.Start..scene.Header.ContentEnd];
        var header = raw.TrimStart();
        var leading = raw.Length - header.Length;
        if (!TryHeaderValueSpans(header, out var values) || !values.TryGetValue("uid", out var uid)
            || !TryQuoted(scene.Attributes["uid"], out var id) || !id.StartsWith("uid://", StringComparison.Ordinal))
            throw new InvalidDataException("The original scene identity could not be removed from its copy.");
        var cut = uid.Start;
        while (cut > 0 && char.IsWhiteSpace(header[cut - 1])) cut--;
        if (cut == 0 || header[--cut] != '=') throw new InvalidDataException("Invalid scene identity.");
        while (cut > 0 && char.IsWhiteSpace(header[cut - 1])) cut--;
        if (cut < 4 || header[(cut - 3)..cut] != "uid" || !char.IsWhiteSpace(header[cut - 4]))
            throw new InvalidDataException("Invalid scene identity.");
        cut -= 4;
        while (cut > 0 && char.IsWhiteSpace(header[cut - 1])) cut--;
        var result = Replace(SourceText, [(new(scene.Header.Start + leading + cut, uid.End - cut), "")]);
        var parsed = Parse(ProjectRoot, SceneRelativePath, result);
        if (!parsed.IsEditable || parsed._sections[0].Attributes.ContainsKey("uid")
            || !parsed.Nodes.Select(node => node.Identity).SequenceEqual(Nodes.Select(node => node.Identity)))
            throw new InvalidDataException("The new scene could not be validated.");
        return result;
    }

    private static bool TouchesNode(string value, string nodePath)
    {
        var separator = value.IndexOf("::", StringComparison.Ordinal);
        var path = separator < 0 ? value : value[..separator];
        return path == nodePath || path.StartsWith(nodePath + "/", StringComparison.Ordinal);
    }

    private static string RewriteHeader(string header, string? name, string parent)
    {
        if (!TryHeaderValueSpans(header, out var spans))
            throw new InvalidDataException("The selected object's declaration header could not be read; the scene draft was not changed.");
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        if (name is not null)
        {
            if (!spans.TryGetValue("name", out var nameSpan))
                throw new InvalidDataException("The selected object has no declared name; the scene draft was not changed.");
            edits.Add((nameSpan, Quoted(name)));
        }
        if (!spans.TryGetValue("parent", out var parentSpan))
            throw new InvalidDataException("The selected object has no declared parent; the scene draft was not changed.");
        edits.Add((parentSpan, Quoted(parent)));
        var builder = new StringBuilder(header);
        foreach (var edit in edits.OrderByDescending(edit => edit.Span.Start))
            builder.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        return builder.ToString();
    }

    /// <summary>Reads the raw value span of each attribute in an already
    /// validated section header. The copy keeps every other byte of the header
    /// unchanged; only name and parent are rewritten.</summary>
    private static bool TryHeaderValueSpans(string line, out Dictionary<string, GodotSceneTextSpan> spans)
    {
        spans = new(StringComparer.Ordinal);
        if (!line.StartsWith('[')) return false;
        var index = 1; var start = index;
        while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] == '_')) index++;
        if (index == start) return false;
        while (index < line.Length)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            if (index == line.Length) return false;
            if (line[index] == ']') return true;
            start = index;
            while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] == '_')) index++;
            if (start == index) return false;
            var key = line[start..index];
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            if (index == line.Length || line[index++] != '=') return false;
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            start = index;
            var delimiters = new Stack<char>(); var quoted = false; var escaped = false;
            while (index < line.Length)
            {
                var c = line[index];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c is '(' or '[' or '{') delimiters.Push(c);
                else if (c is ')' or ']' or '}')
                {
                    if (delimiters.Count == 0) break;
                    if (!Matches(delimiters.Pop(), c)) return false;
                }
                else if (delimiters.Count == 0 && char.IsWhiteSpace(c)) break;
                index++;
            }
            if (index == start || quoted || delimiters.Count != 0
                || !spans.TryAdd(key, new(start, index - start))) return false;
        }
        return false;
    }
}
