using System.Globalization;

namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    private sealed record AssignmentResource(string Id, string Type, string RelativePath, Section Section);

    /// <summary>Assigns an already admitted project file to a supported built-in property
    /// in this exact format-3 scene snapshot. Sprite2D/TextureRect accept PNG/JPEG/WebP
    /// textures; explicitly typed, registered nodes accept a C# gameplay script. An
    /// existing GDScript file is still admitted here so imported projects keep working,
    /// but it is not a Games gameplay script and the user-facing route refuses it.
    /// This method performs no I/O, executes no code and does not verify script-base
    /// compatibility. The caller must admit file existence/type, project containment
    /// and symlink policy through the workspace before invoking it, then use the
    /// workspace's conflict-safe save.</summary>
    public string AssignExternalResource(string currentSourceText, GodotSceneNodeIdentity identity,
        string expectedSourceSha256, string projectRelativePath)
    {
        if (!string.Equals(expectedSourceSha256, SourceSha256, StringComparison.Ordinal))
            throw new IOException("The scene source changed after asset selection. Refresh the selection before assigning it.");
        var node = DemandCurrent(currentSourceText, identity);
        if (_sections.FirstOrDefault() is not { Kind: "gd_scene" } scene ||
            scene.Attributes.GetValueOrDefault("format") != "3")
            throw new InvalidDataException("Native asset assignment supports format-3 scenes without converting their format.");
        if (scene.Properties.Count != 0)
            throw new InvalidDataException("Properties outside a resource or node section are unsupported for assignment.");
        if (scene.Attributes.TryGetValue("load_steps", out var legacySteps) &&
            (!int.TryParse(legacySteps, NumberStyles.None, CultureInfo.InvariantCulture, out var oldSteps) || oldSteps < 1))
            throw new InvalidDataException("The scene's legacy load_steps value is unsupported. Its source was preserved.");
        if (node.Type is null || !RegisteredNodeTypes.Contains(node.Type, StringComparer.Ordinal) ||
            _nodeSections[node.NodePath].Attributes.ContainsKey("instance"))
            throw new InvalidDataException("Select an explicitly typed built-in node. Scene instances and inherited overrides remain read-only for asset assignment.");
        ArgumentNullException.ThrowIfNull(projectRelativePath);
        var relative = projectRelativePath.StartsWith("res://", StringComparison.Ordinal) ? projectRelativePath[6..] : projectRelativePath;
        if (GodotDiagnostics.SafeProjectRelativePath(relative) != relative || string.IsNullOrWhiteSpace(relative))
            throw new InvalidDataException("Choose a canonical project-relative resource path without traversal or generated directories.");
        var extension = Path.GetExtension(relative).ToLowerInvariant();
        var script = extension is ".cs" or ".gd";
        if (!script && extension is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            throw new InvalidDataException("Choose a C# .cs script file or a PNG, JPEG or WebP texture.");
        if (!script && node.Type is not ("Sprite2D" or "TextureRect"))
            throw new InvalidDataException("Texture assignment is supported on Sprite2D.texture and TextureRect.texture.");
        var propertyName = script ? "script" : "texture";
        var resourceType = script ? "Script" : "Texture2D";

        var resources = ReadAssignmentResources();
        var externalById = resources.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var internalIds = ReadAssignmentSubresourceIds();
        var property = node.Property(propertyName);
        string? oldExternalId = null;
        if (property is not null && property.RawValue.Trim() != "null")
        {
            if (property.RawValue.Contains('\r') || property.RawValue.Contains('\n'))
                throw new InvalidDataException("The current resource property uses unsupported multiline syntax. Its source was preserved.");
            oldExternalId = ReferenceId(property.RawValue, "ExtResource");
            var internalId = ReferenceId(property.RawValue, "SubResource");
            if (oldExternalId is not null)
            {
                if (!externalById.TryGetValue(oldExternalId, out var old) || old.Type != resourceType)
                    throw new InvalidDataException("The current external resource link is unresolved or has an incompatible type. Its source was preserved.");
            }
            else if (internalId is null || !internalIds.Contains(internalId))
                throw new InvalidDataException("The current resource property is not a uniquely resolved resource reference or null. Its source was preserved.");
        }
        var matchingPath = resources.Where(x => x.RelativePath == relative).ToArray();
        if (matchingPath.Length > 1)
            throw new InvalidDataException("More than one external resource declares this project path. Resolve that ambiguity before assigning it.");
        if (matchingPath.Length == 1 && matchingPath[0].Type != resourceType)
            throw new InvalidDataException("The existing declaration for this project file has a different resource type. Its source was preserved.");

        var added = matchingPath.Length == 0;
        string resourceId;
        if (!added) resourceId = matchingPath[0].Id;
        else
        {
            if (resources.Count >= GodotSceneOutline.MaximumResources)
                throw new InvalidDataException("The scene's external resource limit was reached.");
            var used = externalById.Keys.Concat(internalIds).ToHashSet(StringComparer.Ordinal);
            var prefix = script ? "9to1_script_" : "9to1_texture_";
            var number = 1;
            while (used.Contains(prefix + number.ToString(CultureInfo.InvariantCulture))) number++;
            resourceId = prefix + number.ToString(CultureInfo.InvariantCulture);
        }
        if (!added && oldExternalId == resourceId) return SourceText;

        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        var reference = "ExtResource(" + Quoted(resourceId) + ")";
        if (property is not null) edits.Add((property.ValueSpan, reference));
        else
        {
            var header = _nodeSections[node.NodePath].Header;
            var ending = SourceText[header.ContentEnd..header.End];
            var newline = ending.Length > 0 ? ending : PreferredNewline();
            edits.Add((new(header.End, 0), (ending.Length == 0 ? newline : "") + propertyName + " = " + reference + newline));
        }
        if (added)
        {
            var ending = SourceText[scene.Header.ContentEnd..scene.Header.End];
            var newline = ending.Length > 0 ? ending : PreferredNewline();
            var declaration = "[ext_resource type=" + Quoted(resourceType) + " path=" + Quoted("res://" + relative) +
                " id=" + Quoted(resourceId) + "]" + newline;
            // Insert before any existing resource or node section. No forward reference
            // and no existing declaration, UID, comment or value is rewritten.
            edits.Add((new(scene.Header.End, 0), (ending.Length == 0 ? newline : "") + declaration));
            if (scene.Attributes.ContainsKey("load_steps"))
            {
                // Legacy pre-4.6 compatibility bookkeeping, not an engine-success gate.
                var count = resources.Count + internalIds.Count + 2; // ext + sub + scene + the new declaration
                var span = AssignmentHeaderValueSpan(scene, "load_steps")
                    ?? throw new InvalidDataException("The scene's resource-count attribute could not be located safely.");
                edits.Add((span, count.ToString(CultureInfo.InvariantCulture)));
            }
            // load_steps is optional. Its valid absence is retained rather than adding
            // another unrelated header attribute to a manually authored scene.
        }
        var source = Replace(SourceText, edits);
        var result = Parse(ProjectRoot, SceneRelativePath, source);
        if (!result.IsEditable || !result.GetNode(node.NodePath).IsEditable ||
            ReferenceId(result.GetNode(node.NodePath).Property(propertyName)?.RawValue ?? "", "ExtResource") != resourceId)
            throw new InvalidDataException("The assignment could not be represented safely. The original source was preserved.");
        var assigned = result.ReadAssignmentResources().SingleOrDefault(x => x.Id == resourceId);
        if (assigned is null || assigned.Type != resourceType || assigned.RelativePath != relative)
            throw new InvalidDataException("The assigned resource did not resolve to the selected project path. The original source was preserved.");
        return source;
    }

    private List<AssignmentResource> ReadAssignmentResources()
    {
        var pastExternal = false; var pastInternal = false;
        foreach (var section in _sections.Skip(1))
        {
            if (section.Kind == "ext_resource" && pastExternal || section.Kind == "sub_resource" && pastInternal)
                throw new InvalidDataException("Resource declarations must precede their node uses in supported TSCN section order.");
            if (section.Kind != "ext_resource") pastExternal = true;
            if (section.Kind is not ("ext_resource" or "sub_resource")) pastInternal = true;
        }
        var outline = GodotSceneOutline.Parse(SourceText, SceneRelativePath);
        var resolved = outline.Resources.ToDictionary(x => x.SourceLine);
        var result = new List<AssignmentResource>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in _sections.Where(x => x.Kind == "ext_resource"))
        {
            if (section.Properties.Count != 0 || section.Attributes.Keys.Any(k => k is not ("type" or "path" or "id" or "uid")) ||
                !section.Attributes.TryGetValue("id", out var rawId) || !TryQuoted(rawId, out var id) ||
                ScalarId(rawId) is null || !ids.Add(id) ||
                !section.Attributes.TryGetValue("type", out var rawType) || !TryQuoted(rawType, out var type) || string.IsNullOrWhiteSpace(type) ||
                !section.Attributes.TryGetValue("path", out var rawPath) || !TryQuoted(rawPath, out _) ||
                !resolved.TryGetValue(section.Header.Number, out var entry) || entry.RelativePath is not { } relative)
                throw new InvalidDataException("An external resource declaration is ambiguous, unsupported or outside the project. Its source was preserved.");
            if (section.Attributes.TryGetValue("uid", out var rawUid) &&
                (!TryQuoted(rawUid, out var uid) || !uid.StartsWith("uid://", StringComparison.Ordinal) || uid.Length <= 6 ||
                 !uid[6..].All(char.IsAsciiLetterOrDigit)))
                throw new InvalidDataException("An external resource UID uses unsupported syntax. Its source was preserved.");
            result.Add(new(id, type, relative, section));
        }
        if (result.Count > GodotSceneOutline.MaximumResources)
            throw new InvalidDataException("The scene's external resource limit was exceeded.");
        return result;
    }

    private HashSet<string> ReadAssignmentSubresourceIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in _sections.Where(x => x.Kind == "sub_resource"))
        {
            if (!section.Attributes.TryGetValue("id", out var rawId) || !TryQuoted(rawId, out var id) ||
                ScalarId(rawId) is null || !ids.Add(id) ||
                !section.Attributes.TryGetValue("type", out var rawType) || !TryQuoted(rawType, out var type) || string.IsNullOrWhiteSpace(type))
                throw new InvalidDataException("An internal resource ID or type is ambiguous or unsupported. Its source was preserved.");
            if (ids.Count > GodotSceneOutline.MaximumResources)
                throw new InvalidDataException("The scene's internal resource limit was exceeded.");
        }
        return ids;
    }

    private GodotSceneTextSpan? AssignmentHeaderValueSpan(Section section, string attribute)
    {
        // The common parser has already admitted this header. Rescan its exact original
        // spelling to locate one attribute value without touching quoted UID/name text.
        var text = SourceText[section.Header.Start..section.Header.ContentEnd];
        var index = 0;
        while (index < text.Length && (char.IsWhiteSpace(text[index]) || text[index] == '\ufeff')) index++;
        if (index >= text.Length || text[index++] != '[') return null;
        while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] == '_')) index++;
        while (index < text.Length)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length || text[index] == ']') return null;
            var keyStart = index;
            while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] == '_')) index++;
            if (index == keyStart) return null;
            var key = text[keyStart..index];
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length || text[index++] != '=') return null;
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            var start = index; var quoted = false; var escaped = false; var depth = 0;
            while (index < text.Length)
            {
                var c = text[index];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') { if (depth == 0) break; depth--; }
                else if (depth == 0 && char.IsWhiteSpace(c)) break;
                index++;
            }
            if (index == start || quoted || depth != 0) return null;
            if (key == attribute) return new(section.Header.Start + start, index - start);
        }
        return null;
    }
}
