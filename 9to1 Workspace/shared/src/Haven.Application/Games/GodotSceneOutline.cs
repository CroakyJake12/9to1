using System.Globalization;
using System.Text;

namespace Haven.Application.Games;

public sealed record GodotSceneNode(string Name, string? Type, string? Parent, string NodePath,
    int SourceLine, string? ScriptPath, string? InstancePath)
{
    public override string ToString() => $"{NodePath} · {Type ?? (InstancePath is null ? "Inherited node" : "Scene instance")}";
}

public sealed record GodotSceneResource(string Id, string Type, string Reference, string? RelativePath, int SourceLine);
public sealed record GodotSceneOutlineResult(IReadOnlyList<GodotSceneNode> Nodes,
    IReadOnlyList<GodotSceneResource> Resources, IReadOnlyList<string> Warnings, bool Truncated);

/// <summary>
/// Reads node declarations and external resource links from TSCN format 2/3.
/// Does not instantiate scenes, evaluate properties, expand inherited scenes or validate a game.
/// Format reference: https://docs.godotengine.org/en/stable/engine_details/file_formats/tscn.html
/// </summary>
public static class GodotSceneOutline
{
    public const int MaximumNodes = 2048;
    public const int MaximumResources = 2048;
    public const int MaximumTextCharacters = 2 * 1024 * 1024;
    private const int MaximumWarnings = 32;
    private sealed record NodeDeclaration(string Name, string? Type, string? Parent, string NodePath,
        int SourceLine, string? ScriptId, string? InstanceId);

    public static GodotSceneOutlineResult Parse(string text, string? sceneRelativePath = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<NodeDeclaration> nodes = [];
        List<GodotSceneResource> resources = [];
        List<string> warnings = [];
        var truncated = false;
        void Warn(string message)
        {
            if (warnings.Count < MaximumWarnings) warnings.Add(message);
            else truncated = true;
        }
        if (text.Length > MaximumTextCharacters)
            return new([], [], ["The scene exceeds the 2 MiB native outline limit."], true);
        if (text.Contains('\0'))
            return new([], [], ["This is not a text scene. Native binary scene authoring is unavailable."], false);
        var initialized = false;
        var current = -1;
        var lineNumber = 0;
        var valueQuoted = false;
        var valueEscaped = false;
        var valueDepth = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            lineNumber++;
            if (valueQuoted || valueDepth > 0)
            {
                TrackValue(raw, ref valueQuoted, ref valueEscaped, ref valueDepth);
                continue;
            }
            var line = raw.Trim().TrimStart('\ufeff');
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (!initialized)
            {
                if (!TryHeader(line, out var firstKind, out var firstAttributes) || firstKind != "gd_scene"
                    || !firstAttributes.TryGetValue("format", out var format) || format is not ("2" or "3"))
                    return new([], [], ["A supported TSCN format 2 or 3 header is required."], false);
                initialized = true;
                continue;
            }
            if (line.StartsWith('['))
            {
                current = -1;
                if (!TryHeader(line, out var kind, out var attributes))
                {
                    Warn($"Line {lineNumber}: a section header could not be read; its entries may be absent from the outline.");
                    continue;
                }
                switch (kind)
                {
                    case "node":
                        if (!TryStringAttribute(attributes, "name", out var name)
                            || name.Length is 0 or > 1024 || name.Any(char.IsControl) || name.Contains('/'))
                        {
                            Warn($"Line {lineNumber}: this node has a missing or unsupported name.");
                            break;
                        }
                        var type = TryStringAttribute(attributes, "type", out var nodeType) && nodeType.Length <= 256 ? nodeType : null;
                        var parent = TryStringAttribute(attributes, "parent", out var parentPath) ? parentPath : null;
                        if (attributes.ContainsKey("parent") && parent is null
                            || parent is not null && !ValidNodeParent(parent))
                        {
                            Warn($"Line {lineNumber}: this node has an unsupported parent path.");
                            break;
                        }
                        if (nodes.Count == MaximumNodes) { truncated = true; break; }
                        var nodePath = parent is null ? "." : parent == "." ? name : parent + "/" + name;
                        var instance = attributes.TryGetValue("instance", out var instanceValue) ? ResourceId(instanceValue) : null;
                        if (attributes.ContainsKey("instance") && instance is null)
                            Warn($"Line {lineNumber}: the instance reference is not an external resource link.");
                        nodes.Add(new(name, type, parent, nodePath, lineNumber, null, instance));
                        current = nodes.Count - 1;
                        break;
                    case "ext_resource":
                        var id = attributes.TryGetValue("id", out var idValue) ? ScalarId(idValue) : null;
                        if (id is null || !TryStringAttribute(attributes, "type", out var resourceType) || resourceType.Length > 256)
                        {
                            Warn($"Line {lineNumber}: an external resource declaration is incomplete.");
                            break;
                        }
                        if (resources.Count == MaximumResources) { truncated = true; break; }
                        var reference = TryStringAttribute(attributes, "path", out var resourcePath) ? resourcePath
                            : TryStringAttribute(attributes, "uid", out var uid) ? uid : "";
                        if (reference.Length > 4096)
                        {
                            Warn($"Line {lineNumber}: an oversized resource reference was excluded from the outline.");
                            truncated = true;
                            break;
                        }
                        var resolved = ResolveResource(reference, sceneRelativePath);
                        if (resolved is null)
                            Warn($"Line {lineNumber}: external resource {id} has no safely resolved project path; its link is read-only.");
                        resources.Add(new(id, resourceType, reference, resolved, lineNumber));
                        break;
                    case "sub_resource": case "connection": case "editable":
                        break;
                    default:
                        Warn($"Line {lineNumber}: section '{kind}' is not part of the supported scene outline.");
                        break;
                }
                continue;
            }
            var equals = line.IndexOf('=');
            if (equals < 0) continue;
            var propertyValue = line[(equals + 1)..].Trim();
            TrackValue(propertyValue, ref valueQuoted, ref valueEscaped, ref valueDepth);
            if (current < 0 || line[..equals].Trim() != "script") continue;
            var scriptId = ResourceId(propertyValue);
            if (scriptId is not null) nodes[current] = nodes[current] with { ScriptId = scriptId };
            else if (StripComment(propertyValue).Trim() != "null")
                Warn($"Line {lineNumber}: this script is built in or has an unsupported link.");
        }
        if (!initialized) Warn("The file contains no TSCN scene header.");
        if (valueQuoted || valueDepth > 0)
            Warn("An unfinished multiline property was found; later node declarations may be unavailable.");
        // Duplicate IDs cannot safely choose one source for navigation.
        var byId = resources.GroupBy(x => x.Id, StringComparer.Ordinal)
            .Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => x.Single(), StringComparer.Ordinal);
        if (byId.Count != resources.Count) Warn("Duplicate external resource IDs were excluded from source navigation.");
        if (nodes.Any(x => x.InstanceId is not null))
            Warn("Instanced and inherited child scenes are not expanded in the native outline.");
        if (nodes.GroupBy(x => x.NodePath, StringComparer.Ordinal).Any(x => x.Count() > 1))
            Warn("Duplicate node paths were found. This outline is not engine validation.");
        string? ResourcePath(string? id)
        {
            if (id is null) return null;
            if (byId.TryGetValue(id, out var resource)) return resource.RelativePath;
            Warn($"External resource {id} is unresolved; its source link is unavailable.");
            return null;
        }
        var result = nodes.Select(x => new GodotSceneNode(x.Name, x.Type, x.Parent, x.NodePath,
            x.SourceLine, ResourcePath(x.ScriptId), ResourcePath(x.InstanceId))).ToArray();
        return new(result, resources.ToArray(), warnings.ToArray(), truncated);
    }

    private static bool ValidNodeParent(string value) => value == "." ||
        value.Length is > 0 and <= 4096 && !value.Any(c => char.IsControl(c) || c is ':' or '\\')
        && value.Split('/').All(x => x is not ("" or "." or ".."));

    private static string? ResolveResource(string reference, string? sceneRelativePath)
    {
        if (reference.StartsWith("res://", StringComparison.Ordinal))
            return GodotDiagnostics.SafeProjectRelativePath(reference);
        if (sceneRelativePath is null || GodotDiagnostics.SafeProjectRelativePath(sceneRelativePath) is not { } scenePath
            || reference.Length == 0 || reference[0] == '/' || reference.Contains(':') || reference.Contains('\\')) return null;
        var slash = scenePath.LastIndexOf('/');
        var parts = slash < 0 ? new List<string>() : scenePath[..slash].Split('/').ToList();
        foreach (var part in reference.Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return GodotDiagnostics.SafeProjectRelativePath(string.Join('/', parts));
    }

    private static bool TryStringAttribute(Dictionary<string, string> attributes, string key, out string value)
    {
        value = "";
        return attributes.TryGetValue(key, out var raw) && TryQuoted(raw, out value);
    }
    private static string? ScalarId(string raw) => TryQuoted(raw, out var value)
        ? value.Length is > 0 and <= 256 && !value.Any(char.IsControl) ? value : null
        : raw.Length is > 0 and <= 256 && raw.All(char.IsAsciiDigit) ? raw : null;
    private static string? ResourceId(string raw)
    {
        raw = StripComment(raw).Trim();
        const string prefix = "ExtResource(";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal) || !raw.EndsWith(')')) return null;
        return ScalarId(raw[prefix.Length..^1].Trim());
    }

    private static string StripComment(string value)
    {
        var quoted = false; var escaped = false;
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ';') return value[..index];
        }
        return value;
    }

    private static void TrackValue(string value, ref bool quoted, ref bool escaped, ref int depth)
    {
        foreach (var c in value)
        {
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
            }
            else if (c == ';') break;
            else if (c == '"') quoted = true;
            else if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth = Math.Max(0, depth - 1);
        }
    }

    // A small balanced header lexer keeps quoted spaces, brackets, escapes and resource constructors
    // together. It reads declarations only; arbitrary Godot expressions remain uninterpreted.
    private static bool TryHeader(string line, out string kind, out Dictionary<string, string> attributes)
    {
        kind = ""; attributes = new(StringComparer.Ordinal);
        if (!line.StartsWith('[')) return false;
        var index = 1;
        var start = index;
        while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] == '_')) index++;
        if (index == start) return false;
        kind = line[start..index];
        while (index < line.Length)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            if (index == line.Length) return false;
            if (line[index] == ']')
            {
                var tail = line[(index + 1)..].Trim();
                return tail.Length == 0 || tail.StartsWith(';');
            }
            start = index;
            while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] == '_')) index++;
            if (start == index) return false;
            var key = line[start..index];
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            if (index == line.Length || line[index++] != '=') return false;
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            start = index;
            var depth = 0; var quoted = false; var escaped = false;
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
                else if (c is '(' or '[') depth++;
                else if (c is ')' or ']')
                {
                    if (depth == 0) break;
                    depth--;
                }
                else if (depth == 0 && char.IsWhiteSpace(c)) break;
                index++;
            }
            if (index == start || quoted || depth != 0 || !attributes.TryAdd(key, line[start..index])) return false;
        }
        return false;
    }

    private static bool TryQuoted(string raw, out string value)
    {
        value = "";
        if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"') return false;
        var builder = new StringBuilder(raw.Length - 2);
        for (var index = 1; index < raw.Length - 1; index++)
        {
            var c = raw[index];
            if (c == '"' || c is '\r' or '\n') return false;
            if (c != '\\') { builder.Append(c); continue; }
            if (++index >= raw.Length - 1) return false;
            switch (raw[index])
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'v': builder.Append('\v'); break;
                case 'a': builder.Append('\a'); break;
                case 'u':
                    if (index + 4 >= raw.Length - 1 || !ushort.TryParse(raw.AsSpan(index + 1, 4),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) return false;
                    builder.Append((char)code); index += 4; break;
                case 'U':
                    if (index + 8 >= raw.Length - 1 || !int.TryParse(raw.AsSpan(index + 1, 8),
                        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scalar)
                        || !Rune.IsValid(scalar)) return false;
                    builder.Append(char.ConvertFromUtf32(scalar)); index += 8; break;
                default: return false;
            }
        }
        value = builder.ToString();
        return true;
    }
}
