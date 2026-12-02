using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    private sealed class ValueScan
    {
        private readonly Stack<char> _delimiters = new();
        private bool _quoted, _escaped;
        internal bool Invalid { get; private set; }
        internal bool Complete => !_quoted && _delimiters.Count == 0 && !Invalid;
        internal void Scan(string text, int start, int end, ref int valueEnd)
        {
            for (var index = start; index < end; index++)
            {
                var c = text[index];
                if (!_quoted && c == ';') break;
                if (_quoted)
                {
                    if (_escaped) _escaped = false;
                    else if (c == '\\') _escaped = true;
                    else if (c == '"') _quoted = false;
                    valueEnd = index + 1;
                }
                else
                {
                    if (c == '"') _quoted = true;
                    else if (c is '(' or '[' or '{') _delimiters.Push(c);
                    else if (c is ')' or ']' or '}')
                    {
                        if (_delimiters.Count == 0 || !Matches(_delimiters.Pop(), c)) { Invalid = true; return; }
                    }
                    if (!char.IsWhiteSpace(c)) valueEnd = index + 1;
                }
            }
        }
    }

    private static bool Matches(char open, char close) => (open, close) is ('(', ')') or ('[', ']') or ('{', '}');
    private static bool ValidPropertyName(string name) => name.Length is > 0 and <= 512
        && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '/' or '.' or ':')
        && !name.Any(char.IsControl);
    private static bool Finite(double value) => double.IsFinite(value) && Math.Abs(value) <= MaximumAbsoluteValue;
    private static string NumberLiteral(double value)
    {
        if (!Finite(value)) throw new InvalidDataException($"Use a finite value between {-MaximumAbsoluteValue} and {MaximumAbsoluteValue}.");
        return value == 0 ? "0" : value.ToString("G17", CultureInfo.InvariantCulture);
    }
    private static string Quoted(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\0') || value.Length > 65536 || Utf8.GetByteCount(value) > 65536)
            throw new InvalidDataException("The text property exceeds the bounded UTF-8 limit or contains a null character.");
        return JsonSerializer.Serialize(value);
    }

    private static GodotSceneDocumentProperty ParseProperty(string name, string raw, GodotSceneTextSpan span, int line, bool multiline)
    {
        GodotSceneDocumentProperty Unsupported(string reason) => new(name, raw, span, line, GodotSceneValueKind.Unsupported,
            false, reason, null, null, null, Array.Empty<double>());
        if (multiline || raw.Contains('\r') || raw.Contains('\n'))
            return Unsupported("Multiline values are preserved verbatim and are read-only in the property inspector.");
        if (raw.Length is 0 or > 65536 || raw.Contains('\0')) return Unsupported("The value is empty, non-text or exceeds the inspector limit.");
        var value = raw.Trim();
        if (value is "true" or "false") return new(name, raw, span, line, GodotSceneValueKind.Boolean, true, null,
            null, value == "true", null, Array.Empty<double>());
        if (TryQuoted(value, out var text)) return new(name, raw, span, line, GodotSceneValueKind.String, true, null,
            null, null, text, Array.Empty<double>());
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && Finite(number))
            return new(name, raw, span, line, GodotSceneValueKind.Number, true, null, number, null, null, Array.Empty<double>());
        foreach (var (constructor, kind, count) in new[]
        {
            ("Vector2", GodotSceneValueKind.Vector2, 2), ("Vector3", GodotSceneValueKind.Vector3, 3),
            ("Transform2D", GodotSceneValueKind.Transform2D, 6), ("Transform3D", GodotSceneValueKind.Transform3D, 12)
        })
        {
            if (TryComponents(value, constructor, count, out var components, out _))
                return new(name, raw, span, line, kind, true, null, null, null, null, Array.AsReadOnly(components));
        }
        // The TSCN resource parser requires four channels, even though GDScript's Color constructor can default alpha.
        if (TryComponents(value, "Color", 4, out var colour, out _))
        {
            return new(name, raw, span, line, GodotSceneValueKind.Color, true, null, null, null, null, Array.AsReadOnly(colour));
        }
        return Unsupported("Only finite scalar, string, Color, Vector2/3 and Transform2D/3D literals can be edited here. Resource links, expressions and other values remain unchanged.");
    }

    private static bool TryComponents(string raw, string constructor, int count, out double[] values, out GodotSceneTextSpan[] spans)
    {
        values = []; spans = [];
        var opening = raw.IndexOf('(');
        if (opening < 0 || raw[..opening].Trim() != constructor || !raw.EndsWith(')')) return false;
        List<double> parsed = []; List<GodotSceneTextSpan> locations = [];
        var start = opening + 1;
        for (var index = start; index < raw.Length; index++)
        {
            if (raw[index] != ',' && index != raw.Length - 1) continue;
            var left = start; var end = index;
            while (left < end && char.IsWhiteSpace(raw[left])) left++;
            while (end > left && char.IsWhiteSpace(raw[end - 1])) end--;
            if (left == end || !double.TryParse(raw.AsSpan(left, end - left), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !Finite(value)) return false;
            parsed.Add(value); locations.Add(new(left, end - left)); start = index + 1;
        }
        if (parsed.Count != count) return false;
        values = parsed.ToArray(); spans = locations.ToArray(); return true;
    }

    private static string? ScalarId(string raw) => TryQuoted(raw, out var id)
        ? id.Length is > 0 and <= 256 && !id.Any(char.IsControl) ? id : null
        : raw.Length is > 0 and <= 256 && raw.All(char.IsAsciiDigit) ? raw : null;
    private static string? ReferenceId(string raw, string constructor)
    {
        raw = raw.Trim();
        var open = raw.IndexOf('(');
        return open > 0 && raw[..open].Trim() == constructor && raw.EndsWith(')')
            ? ScalarId(raw[(open + 1)..^1].Trim()) : null;
    }

    private static bool TryHeader(string line, out string kind, out Dictionary<string, string> attributes)
    {
        kind = ""; attributes = new(StringComparer.Ordinal);
        if (!line.StartsWith('[')) return false;
        var index = 1; var start = index;
        while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] == '_')) index++;
        if (index == start) return false;
        kind = line[start..index];
        while (index < line.Length)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index])) index++;
            if (index == line.Length) return false;
            if (line[index] == ']')
            { var tail = line[(index + 1)..].Trim(); return tail.Length == 0 || tail.StartsWith(';'); }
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
            if (index == start || quoted || delimiters.Count != 0 || !attributes.TryAdd(key, line[start..index])) return false;
        }
        return false;
    }

    private static bool TryQuoted(string raw, out string value)
    {
        value = "";
        if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"') return false;
        var builder = new StringBuilder();
        for (var index = 1; index < raw.Length - 1; index++)
        {
            var c = raw[index];
            if (c is '"' or '\r' or '\n' or '\0') return false;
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
                    if (index + 4 >= raw.Length - 1 || !ushort.TryParse(raw.AsSpan(index + 1, 4), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var code)) return false;
                    builder.Append((char)code); index += 4; break;
                case 'U':
                    if (index + 8 >= raw.Length - 1 || !int.TryParse(raw.AsSpan(index + 1, 8), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var scalar) || !Rune.IsValid(scalar)) return false;
                    builder.Append(char.ConvertFromUtf32(scalar)); index += 8; break;
                default: return false;
            }
        }
        value = builder.ToString();
        try { return !value.Contains('\0') && Utf8.GetByteCount(value) <= 65536; }
        catch (EncoderFallbackException) { return false; }
    }
}
