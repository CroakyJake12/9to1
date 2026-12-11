using System.Globalization;
using System.Text;

namespace Haven.Application.Games;

public sealed record GodotScenePrefabPlacementResult(string Text, string NodePath);

public sealed partial class GodotSceneDocument
{
    /// <summary>Places a copy of a prefab template's entities under an existing
    /// object in this scene draft (Games V3.1 §9 placement). The prefab file
    /// itself is never modified and no PackedScene is loaded or instanced:
    /// the template's declared nodes are cloned into this document, external
    /// resources they reference are redeclared here under fresh IDs, and the
    /// prefab/level markers are stripped from the copy's root. A plain
    /// dimension-agnostic template root (type Node) is retyped to the target
    /// scene's dimension. Prefabs with internal sub-resources, signal
    /// connections, instanced nodes or dimension-mismatched entities are
    /// refused with the scene unchanged, because this editor resolves every
    /// placed entity itself. The caller sets the new root's position (the
    /// snapped drop point, converted to parent-local) and publishes through
    /// the ordinary scene save; nothing here writes to disk.</summary>
    public GodotScenePrefabPlacementResult ExpandPrefabNodes(string currentSourceText,
        GodotSceneNodeIdentity parentIdentity, GodotSceneDocument prefab, string requestedName)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        var parent = DemandCurrent(currentSourceText, parentIdentity);
        if (!IsEditable || _sections.FirstOrDefault() is not { Kind: "gd_scene" } scene
            || scene.Attributes.GetValueOrDefault("format") != "3")
            throw new InvalidDataException("Place a prefab into a supported saved text scene.");
        if (!GodotLevelStyle.IsPrefab(prefab))
            throw new InvalidDataException("That file is not a prefab. Create one with New prefab in Add to Contents, or open it as a scene.");
        if (!prefab.IsEditable || prefab.Nodes.Any(node => !node.IsEditable))
            throw new InvalidDataException(prefab.Nodes.FirstOrDefault(node => !node.IsEditable)?.ReadOnlyReason
                ?? "This prefab cannot be placed safely in the scene draft.");
        if (prefab._sections.Any(section => section.Kind == "sub_resource"))
            throw new InvalidDataException("This prefab contains internal resources, which placement cannot copy safely. "
                + "Simplify the prefab to plain entities and external files, or place its entities manually. The scene was not changed.");
        if (prefab._sections.Any(section => section.Kind == "connection"))
            throw new InvalidDataException("This prefab contains signal connections, which placement does not copy. "
                + "Remove them from the prefab or add the entities manually. The scene was not changed.");
        foreach (var node in prefab.Nodes)
        {
            if (node.Type is null || node.Declaration.InstancePath is not null
                || prefab._nodeSections[node.NodePath].Attributes.ContainsKey("instance"))
                throw new InvalidDataException("This prefab contains a linked scene instance, which cannot be placed as editable entities. "
                    + "Open its source scene and copy the entities instead. The scene was not changed.");
        }
        if (Nodes.Count + prefab.Nodes.Count > GodotSceneOutline.MaximumNodes)
            throw new InvalidDataException("The scene node limit would be exceeded; the scene draft was not changed.");
        if (string.IsNullOrWhiteSpace(requestedName) || requestedName.Length > 256 || requestedName is "." or ".."
            || requestedName.Any(c => char.IsControl(c) || c is '.' or '/' or '\\' or ':' or '@' or '"' or '%'))
            throw new InvalidDataException("Use a prefab entity name without path separators or reserved characters.");

        var targetKind = Nodes.Select(node => node.TransformKind)
            .FirstOrDefault(kind => kind is GodotSceneTransformKind.Canvas2D or GodotSceneTransformKind.Spatial3D);
        if (targetKind == GodotSceneTransformKind.None)
            throw new InvalidDataException("Prefabs place into two- or three-dimensional scenes, not interface scenes.");
        var prefabRoot = prefab.Nodes.First(node => node.Parent is null);
        foreach (var node in prefab.Nodes)
        {
            var kind = NodeTransformKind(node.Type);
            if (kind == GodotSceneTransformKind.Control)
                throw new InvalidDataException("This prefab contains interface controls, which cannot be placed in a world scene. "
                    + "Remove them from the prefab or add the entities manually. The scene was not changed.");
            if (kind == GodotSceneTransformKind.Canvas2D && targetKind == GodotSceneTransformKind.Spatial3D
                || kind == GodotSceneTransformKind.Spatial3D && targetKind == GodotSceneTransformKind.Canvas2D)
                throw new InvalidDataException("This prefab's entities are " + (kind == GodotSceneTransformKind.Canvas2D ? "two" : "three")
                    + "-dimensional and do not belong in a " + (targetKind == GodotSceneTransformKind.Canvas2D ? "two" : "three")
                    + "-dimensional scene. The scene was not changed.");
        }
        string? rootTypeOverride = null;
        if (prefabRoot.Type == "Node")
            rootTypeOverride = targetKind == GodotSceneTransformKind.Canvas2D ? "Node2D" : "Node3D";
        else if (NodeTransformKind(prefabRoot.Type) != targetKind && NodeTransformKind(prefabRoot.Type) != GodotSceneTransformKind.None)
            throw new InvalidDataException("This prefab's root entity does not belong in this scene. The scene was not changed.");

        var siblings = Nodes.Where(node => node.Parent == parent.NodePath)
            .Select(node => node.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = requestedName;
        if (siblings.Contains(name))
        {
            var suffix = 2;
            while (siblings.Contains(requestedName + suffix.ToString(CultureInfo.InvariantCulture))) suffix++;
            name = requestedName + suffix.ToString(CultureInfo.InvariantCulture);
            if (name.Length > 256)
                throw new InvalidDataException("A unique name for the placed prefab could not be chosen in this scene.");
        }
        var newRootPath = parent.NodePath == "." ? name : parent.NodePath + "/" + name;
        var newPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in prefab.Nodes)
        {
            // The prefab root's own path is "."; a child's path is already
            // relative to it. For a named root both forms need the prefix cut.
            var suffix = node.NodePath == prefabRoot.NodePath ? ""
                : prefabRoot.NodePath == "." ? "/" + node.NodePath
                : "/" + node.NodePath[(prefabRoot.NodePath.Length + 1)..];
            newPaths[node.NodePath] = newRootPath + suffix;
        }

        // External resources referenced by the copied entities are redeclared
        // in this document (reusing an identical existing declaration) and
        // every copied ExtResource reference is rewritten to the local ID.
        var targetResources = ReadAssignmentResources();
        var prefabResources = prefab.ReadAssignmentResources();
        var usedIds = targetResources.Select(resource => resource.Id)
            .Concat(ReadAssignmentSubresourceIds()).ToHashSet(StringComparer.Ordinal);
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var declarations = new StringBuilder();
        var newline = PreferredNewline();
        foreach (var resource in prefabResources)
        {
            var existing = targetResources.FirstOrDefault(candidate =>
                candidate.Type == resource.Type && candidate.RelativePath == resource.RelativePath);
            if (existing is not null) { idMap[resource.Id] = existing.Id; continue; }
            if (usedIds.Contains(resource.Id))
            {
                var number = 1;
                while (usedIds.Contains("9to1_prefab_" + number.ToString(CultureInfo.InvariantCulture))) number++;
                idMap[resource.Id] = "9to1_prefab_" + number.ToString(CultureInfo.InvariantCulture);
            }
            else idMap[resource.Id] = resource.Id;
            usedIds.Add(idMap[resource.Id]);
            var uid = resource.Section.Attributes.TryGetValue("uid", out var rawUid) && TryQuoted(rawUid, out var uidValue)
                && uidValue.StartsWith("uid://", StringComparison.Ordinal)
                ? " uid=" + rawUid : "";
            declarations.Append("[ext_resource type=").Append(Quoted(resource.Type))
                .Append(" path=").Append(Quoted("res://" + resource.RelativePath)).Append(uid)
                .Append(" id=").Append(Quoted(idMap[resource.Id])).Append("]").Append(newline);
        }

        var positions = new Dictionary<Section, int>();
        for (var index = 0; index < prefab._sections.Count; index++) positions[prefab._sections[index]] = index;
        var builder = new StringBuilder();
        foreach (var node in prefab.Nodes.OrderBy(node => positions[prefab._nodeSections[node.NodePath]]))
        {
            var section = prefab._nodeSections[node.NodePath];
            var position = positions[section];
            var end = position + 1 < prefab._sections.Count ? prefab._sections[position + 1].Header.Start : prefab.SourceText.Length;
            var header = prefab.SourceText[section.Header.Start..section.Header.ContentEnd];
            var isRoot = node.NodePath == prefabRoot.NodePath;
            var newParent = isRoot ? parent.NodePath : newPaths[node.Parent!];
            builder.Append(RewritePrefabHeader(header, isRoot ? name : null, newParent,
                isRoot ? rootTypeOverride : null));
            builder.Append(newline);
            var body = prefab.SourceText[section.Header.ContentEnd..end].TrimStart('\r', '\n');
            if (isRoot) body = StripPrefabRootLines(body);
            foreach (var (oldId, newId) in idMap)
            {
                if (oldId != newId)
                    body = body.Replace("ExtResource(" + Quoted(oldId) + ")", "ExtResource(" + Quoted(newId) + ")", StringComparison.Ordinal);
            }
            builder.Append(body.TrimEnd('\r', '\n')).Append(newline).Append(newline);
        }

        var insertion = _sections.FirstOrDefault(s => s.Kind is "connection" or "editable")?.Header.Start ?? SourceText.Length;
        var leading = insertion > 0 && SourceText[insertion - 1] is not ('\r' or '\n') ? newline : "";
        List<(GodotSceneTextSpan Span, string Text)> edits =
            [(new(insertion, 0), leading + builder)];
        if (declarations.Length > 0)
        {
            var lastExternal = _sections.LastOrDefault(section => section.Kind == "ext_resource");
            var at = lastExternal?.Header.End ?? scene.Header.End;
            edits.Add((new(at, 0), declarations.ToString()));
        }
        var text = Replace(currentSourceText, edits);
        var result = Parse(ProjectRoot, SceneRelativePath, text);
        if (!result.IsEditable || result.Nodes.Count != Nodes.Count + prefab.Nodes.Count
            || !newPaths.Values.All(path => result.Nodes.Any(node => node.NodePath == path)))
            throw new InvalidDataException("The placed prefab could not be validated in the scene; no source was changed.");
        return new(text, newRootPath);
    }

    private static string RewritePrefabHeader(string header, string? name, string parent, string? typeOverride)
    {
        if (!TryHeaderValueSpans(header, out var spans))
            throw new InvalidDataException("The prefab entity declaration could not be read; the scene draft was not changed.");
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        if (name is not null)
        {
            if (!spans.TryGetValue("name", out var nameSpan))
                throw new InvalidDataException("The prefab root has no declared name; the scene draft was not changed.");
            edits.Add((nameSpan, Quoted(name)));
        }
        if (typeOverride is not null)
        {
            if (!spans.TryGetValue("type", out var typeSpan))
                throw new InvalidDataException("The prefab root has no declared type to adapt; the scene draft was not changed.");
            edits.Add((typeSpan, Quoted(typeOverride)));
        }
        var hasParent = spans.TryGetValue("parent", out var parentSpan);
        if (hasParent) edits.Add((parentSpan, Quoted(parent)));
        var builder = new StringBuilder(header);
        foreach (var edit in edits.OrderByDescending(edit => edit.Span.Start))
            builder.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        if (!hasParent)
        {
            var close = builder.ToString().LastIndexOf(']');
            if (close < 0) throw new InvalidDataException("The prefab entity declaration could not be read; the scene draft was not changed.");
            builder.Insert(close, " parent=" + Quoted(parent));
        }
        return builder.ToString();
    }

    /// <summary>Drops 9to1's own root markers (prefab, level, lighting style)
    /// from a placed copy's root body. They describe the template file, not
    /// the entity placed in the scene, and must not turn the copy into a
    /// level or a nested template.</summary>
    private static string StripPrefabRootLines(string body)
    {
        var markers = new[]
        {
            GodotLevelStyle.PrefabProperty, GodotLevelStyle.LevelProperty,
            GodotLevelStyle.LegacyLevelProperty, GodotLevelStyle.LightingProperty,
            GodotLevelStyle.LegacyLightingProperty
        };
        var builder = new StringBuilder();
        foreach (var line in Lines(body))
        {
            var content = body[line.Start..line.ContentEnd].TrimStart();
            var marker = markers.FirstOrDefault(candidate =>
                content.StartsWith(candidate, StringComparison.Ordinal)
                && content[candidate.Length..].TrimStart().StartsWith('='));
            if (marker is null) builder.Append(body[line.Start..line.End]);
        }
        return builder.ToString();
    }
}
