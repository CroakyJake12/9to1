using System.Globalization;
using System.Text.Json;

namespace Haven.Application.Games;

public enum GodotLiteralKind { Number, Boolean, Text, Vector2, Vector3, Transform3D, Transform2D }

public sealed record GodotSceneNodeProperties(GodotSceneNode Node, IReadOnlyList<GodotSceneProperty> Properties);

public sealed record GodotSceneProperty(string Name, string Literal, GodotLiteralKind Kind,
    IReadOnlyList<double> Components, string? Text, int SourceLine);

/// <summary>
/// Native inspector adapter for existing, explicitly serialized scalar and transform properties.
/// Never instantiates a scene, infers absent properties, rewrites another node or normalizes the
/// file. Callers must publish through IGodotProjectWorkspace.SaveAsync with the original snapshot
/// and retain an ordinary recovery draft before publication.
/// </summary>
public static class GodotSceneProperties
{
    private sealed record Located(GodotSceneProperty Property, int Start, int Length);
    private readonly record struct Line(int Start, int Length, int Number);

    public static IReadOnlyList<GodotSceneProperty> ReadNode(string source, string scenePath, string nodePath)
        => Locate(source, scenePath, nodePath).Select(x => x.Property).ToArray();

    public static IReadOnlyList<GodotSceneNodeProperties> ReadScene(string source, string scenePath)
        => LocateScene(source, scenePath).Select(x => new GodotSceneNodeProperties(x.Node,
            x.Properties.Select(p => p.Property).ToArray())).ToArray();

    public static string ReplaceValue(string source, string scenePath, string nodePath,
        GodotSceneProperty expected, string newLiteral)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(newLiteral);
        var current = Locate(source, scenePath, nodePath).SingleOrDefault(x => x.Property.Name == expected.Name);
        if (current is null || current.Property.Literal != expected.Literal ||
            current.Property.Kind != expected.Kind || current.Property.SourceLine != expected.SourceLine)
            throw new InvalidOperationException("The selected property changed or is ambiguous. Reload the scene before editing.");
        if (newLiteral.Length > 8192 || newLiteral.Any(c => c is '\r' or '\n' or '\0') || !TryLiteral(newLiteral, out var kind, out _, out _) || kind != expected.Kind)
            throw new InvalidDataException("Enter a finite literal of the same serialized Godot property type.");
        return source[..current.Start] + newLiteral + source[(current.Start + current.Length)..];
    }

    public static string ReplaceComponent(string source, string scenePath, string nodePath,
        GodotSceneProperty expected, int component, double value)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!double.IsFinite(value) || !TryLiteral(expected.Literal, out var kind, out var parts, out _) ||
            kind != expected.Kind || kind is not (GodotLiteralKind.Vector2 or GodotLiteralKind.Vector3
                or GodotLiteralKind.Transform2D or GodotLiteralKind.Transform3D) ||
            component < 0 || component >= parts.Length)
            throw new InvalidDataException("A valid finite transform component is required.");
        // Retain every untouched component's exact representation and spacing.
        var literal = expected.Literal;
        var open = literal.IndexOf('(');
        var close = literal.LastIndexOf(')');
        if (open < 0 || close <= open) throw new InvalidDataException("The selected literal is not a supported vector.");
        var start = open + 1;
        for (var i = 0; i < component; i++) start = literal.IndexOf(',', start) + 1;
        var end = literal.IndexOf(',', start);
        if (end < 0) end = close;
        while (start < end && char.IsWhiteSpace(literal[start])) start++;
        while (end > start && char.IsWhiteSpace(literal[end - 1])) end--;
        var replacement = literal[..start] + value.ToString("R", CultureInfo.InvariantCulture) + literal[end..];
        return ReplaceValue(source, scenePath, nodePath, expected, replacement);
    }

    public static string ReplaceText(string source, string scenePath, string nodePath,
        GodotSceneProperty expected, string value)
    {
        if (expected.Kind != GodotLiteralKind.Text || value.Length > 4096)
            throw new InvalidDataException("A supported text field of at most 4096 characters is required.");
        return ReplaceValue(source, scenePath, nodePath, expected, JsonSerializer.Serialize(value));
    }

    private sealed class NodeSection(GodotSceneNode node)
    {
        public GodotSceneNode Node { get; } = node;
        public List<Located> Found { get; } = [];
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Duplicate { get; } = new(StringComparer.Ordinal);
        public IReadOnlyList<Located> Properties => Found.Where(p => !Duplicate.Contains(p.Property.Name)).ToArray();
    }

    private static IReadOnlyList<Located> Locate(string source, string scenePath, string nodePath)
    {
        var matches = LocateScene(source, scenePath).Where(n => n.Node.NodePath == nodePath).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("The scene node cannot be identified uniquely in the supported source.");
        return matches[0].Properties;
    }

    private static IReadOnlyList<NodeSection> LocateScene(string source, string scenePath)
    {
        ArgumentNullException.ThrowIfNull(source);
        var outline = GodotSceneOutline.Parse(source, scenePath);
        if (outline.Truncated)
            throw new InvalidDataException("The scene outline is incomplete; inspector editing is unavailable.");
        var sections = outline.Nodes.GroupBy(n => n.NodePath, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).Select(g => new NodeSection(g.Single()))
            .OrderBy(n => n.Node.SourceLine).ToArray();
        var byLine = sections.ToDictionary(n => n.Node.SourceLine);
        NodeSection? current = null;
        var quoted = false; var escaped = false; var depth = 0;
        foreach (var line in Lines(source))
        {
            // The authoritative declaration positions come from the outline lexer,
            // including its multiline-boundary checks. Never match by a name substring.
            if (byLine.TryGetValue(line.Number, out var section))
            {
                current = section; quoted = escaped = false; depth = 0;
                continue;
            }
            if (current is null) continue;
            var raw = source.AsSpan(line.Start, line.Length);
            if (quoted || depth > 0)
            {
                Scan(raw, ref quoted, ref escaped, ref depth);
                continue;
            }
            var trimmed = raw.Trim();
            if (trimmed.IsEmpty || trimmed[0] == ';') continue;
            if (trimmed[0] == '[') { current = null; continue; }
            var equals = raw.IndexOf('=');
            if (equals < 0) continue;
            var name = raw[..equals].Trim().ToString();
            var valueStart = equals + 1;
            while (valueStart < raw.Length && char.IsWhiteSpace(raw[valueStart])) valueStart++;
            var comment = Scan(raw[valueStart..], ref quoted, ref escaped, ref depth);
            var valueEnd = valueStart + comment;
            while (valueEnd > valueStart && char.IsWhiteSpace(raw[valueEnd - 1])) valueEnd--;
            if (name.Length is 0 or > 256 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or '.' or ':'))
                continue;
            if (!current.Names.Add(name)) current.Duplicate.Add(name);
            if (quoted || depth != 0 || valueEnd - valueStart > 8192) continue;
            var literal = raw[valueStart..valueEnd].ToString();
            if (!TryLiteral(literal, out var kind, out var components, out var text)) continue;
            current.Found.Add(new(new(name, literal, kind, components, text, line.Number),
                line.Start + valueStart, valueEnd - valueStart));
        }
        return sections;
    }

    private static IEnumerable<Line> Lines(string source)
    {
        var start = 0; var number = 1;
        while (start < source.Length)
        {
            var end = start;
            while (end < source.Length && source[end] is not ('\r' or '\n')) end++;
            yield return new(start, end - start, number++);
            if (end < source.Length && source[end] == '\r') end++;
            if (end < source.Length && source[end] == '\n') end++;
            start = end;
        }
    }

    // The same string/balanced-value boundary rules as the scene outline: never treat
    // a line inside an array, dictionary or embedded script as an inspector property.
    private static int Scan(ReadOnlySpan<char> value, ref bool quoted, ref bool escaped, ref int depth)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') quoted = false;
            }
            else if (c == ';') return i;
            else if (c == '"') quoted = true;
            else if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth = Math.Max(0, depth - 1);
        }
        return value.Length;
    }

    private static bool TryLiteral(string literal, out GodotLiteralKind kind, out double[] components, out string? text)
    {
        kind = default; components = []; text = null;
        if (literal is "true" or "false") { kind = GodotLiteralKind.Boolean; return true; }
        if (Finite(literal, out var number))
        { kind = GodotLiteralKind.Number; components = [number]; return true; }
        if (literal.StartsWith('"') && literal.EndsWith('"'))
        {
            try { text = JsonSerializer.Deserialize<string>(literal); }
            catch (JsonException) { return false; }
            if (text is null || text.Length > 4096) return false;
            kind = GodotLiteralKind.Text; return true;
        }
        var open = literal.IndexOf('(');
        if (open < 1 || !literal.EndsWith(')')) return false;
        var (type, count) = literal[..open] switch
        {
            "Vector2" => (GodotLiteralKind.Vector2, 2),
            "Vector3" => (GodotLiteralKind.Vector3, 3),
            "Transform3D" => (GodotLiteralKind.Transform3D, 12),
            "Transform2D" => (GodotLiteralKind.Transform2D, 6),
            _ => (default(GodotLiteralKind), 0)
        };
        if (count == 0) return false;
        var parts = literal[(open + 1)..^1].Split(',');
        if (parts.Length != count) return false;
        var numbers = new double[count];
        for (var i = 0; i < count; i++) if (!Finite(parts[i], out numbers[i])) return false;
        kind = type; components = numbers; return true;
    }

    private static bool Finite(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}
