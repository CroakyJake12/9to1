using System.Globalization;
using System.Text;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>One literal setting saved in project.godot. The value span is the
/// actual bytes the engine wrote, so an edit can replace exactly that setting
/// and keep every other line, comment, order and engine format intact.</summary>
internal sealed record GamesProjectSetting(string Section, string Key, string Value,
    int ValueStart, int ValueLength)
{
    internal string SectionName => Section.Length > 1 ? Section.Trim('[', ']') : "";

    internal bool IsInputAction => Section.Equals("[input]", StringComparison.Ordinal);

    internal string FirstLine
    {
        get
        {
            var end = Value.IndexOf('\n');
            var line = end < 0 ? Value : Value[..end];
            return line.Length <= 64 ? line.TrimEnd('\r') : line[..63].TrimEnd('\r') + "…";
        }
    }

    /// <summary>Compact list description. Input actions are raw event arrays, so
    /// count their saved events instead of showing only the opening brace.</summary>
    internal string Preview
    {
        get
        {
            if (!IsInputAction) return FirstLine;
            var events = Value.Split("Object(", StringSplitOptions.None).Length - 1;
            return events + (events == 1 ? " event" : " events");
        }
    }
}

/// <summary>Bounded reading and single-setting replacement for the engine's
/// project.godot. This is not a general config editor: it never adds, removes
/// or reorders a line, and it refuses a value that would change the file
/// structure.</summary>
internal static class GamesProjectSettingsDocument
{
    internal const int MaximumValueLength = 4096;

    internal static IReadOnlyList<GamesProjectSetting> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var settings = new List<GamesProjectSetting>();
        var section = "";
        var position = 0;
        while (position < text.Length)
        {
            var lineEnd = text.IndexOf('\n', position);
            if (lineEnd < 0) lineEnd = text.Length;
            var line = text[position..lineEnd];
            // project.godot is commonly CRLF on Windows. Trim only the line-ending
            // carriage return for parsing; the saved value span keeps the file's
            // original bytes and line endings.
            var body = line.TrimEnd('\r');
            var trimmed = body.TrimStart(' ', '\t');
            if (trimmed.Length > 0 && trimmed[0] is not ';' and not '#')
            {
                if (trimmed[0] == '[' && trimmed[^1] == ']')
                {
                    section = trimmed.ToString();
                }
                else
                {
                    var equals = trimmed.IndexOf('=');
                    if (equals > 0)
                    {
                        var key = trimmed[..equals].TrimEnd(' ', '\t').ToString();
                        var valueStart = position + (body.Length - trimmed.Length) + equals + 1;
                        while (valueStart < text.Length && text[valueStart] is ' ' or '\t') valueStart++;
                        var valueEnd = ScanValueEnd(text, valueStart);
                        var value = text[valueStart..valueEnd].TrimEnd(' ', '\t');
                        // The global config_version line is not a project setting and is
                        // never presented as editable metadata.
                        if (key.Length > 0 && section.Length > 1 && key[0] != '_')
                            settings.Add(new GamesProjectSetting(section, key, value, valueStart, value.Length));
                    }
                }
            }
            position = lineEnd + 1;
        }
        return settings;
    }

    private static int ScanValueEnd(string text, int start)
    {
        var braces = 0; var brackets = 0; var parentheses = 0;
        var inString = false; var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var character = text[index];
            if (inString)
            {
                if (escaped) { escaped = false; continue; }
                if (character == '\\') { escaped = true; continue; }
                if (character == '"') inString = false;
                continue;
            }
            switch (character)
            {
                case '"': inString = true; break;
                case '{': braces++; break;
                case '}': if (braces > 0) braces--; break;
                case '[': brackets++; break;
                case ']': if (brackets > 0) brackets--; break;
                case '(': parentheses++; break;
                case ')': if (parentheses > 0) parentheses--; break;
                case '\n' when braces == 0 && brackets == 0 && parentheses == 0:
                    return index > start && text[index - 1] == '\r' ? index - 1 : index;
            }
        }
        return text.Length;
    }

    /// <summary>Replaces exactly one setting's value. Everything before and after
    /// the saved value span, including line endings, stays byte-equivalent.</summary>
    internal static string Replace(string text, GamesProjectSetting setting, string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(setting);
        DemandValue(value);
        if (setting.ValueStart < 0 || setting.ValueLength < 0
            || setting.ValueStart + setting.ValueLength > text.Length)
            throw new InvalidDataException("The saved project setting no longer matches project.godot. Refresh the settings and try again.");
        return string.Concat(text.AsSpan(0, setting.ValueStart), value,
            text.AsSpan(setting.ValueStart + setting.ValueLength));
    }

    /// <summary>A value must be one complete engine literal that parse reads back
    /// as the same single setting. That rejects newlines that would split the
    /// file, unbalanced braces/brackets/strings and binary content before any
    /// disk write.</summary>
    internal static void DemandValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumValueLength
            || value.Contains('\0') || value.Contains('\r')
            || value.Trim().Length != value.Length)
            throw new InvalidDataException("Enter a complete single value (at most " +
                MaximumValueLength.ToString(CultureInfo.InvariantCulture) + " characters).");
        IReadOnlyList<GamesProjectSetting> parsed;
        try { parsed = Parse("[value]\nvalue=" + value + "\n"); }
        catch (ArgumentException) { throw new InvalidDataException("That value is not a complete engine literal."); }
        if (parsed.Count != 1 || !string.Equals(parsed[0].Value, value, StringComparison.Ordinal))
            throw new InvalidDataException("That value is not a complete engine literal. Use a complete value, such as a quoted string, a number or a balanced array.");
    }

    internal static string Quote(string value, int maximumCharacters = 200)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.Length > maximumCharacters || value.Any(char.IsControl))
            throw new InvalidDataException("Enter at most " + maximumCharacters.ToString(CultureInfo.InvariantCulture)
                + " characters without control characters.");
        var escaped = new StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            if (character is '"' or '\\') escaped.Append('\\');
            escaped.Append(character);
        }
        return escaped.Append('"').ToString();
    }

    /// <summary>Reads a plain quoted engine string for display. An escaped or
    /// unusual string keeps its literal form rather than guessing.</summary>
    internal static string Unquote(string literal)
    {
        ArgumentNullException.ThrowIfNull(literal);
        if (literal.Length < 2 || literal[0] != '"' || literal[^1] != '"') return literal;
        var inner = literal[1..^1];
        if (inner.Contains('\n') || inner.Contains('\r')) return literal;
        var value = new StringBuilder(inner.Length);
        for (var index = 0; index < inner.Length; index++)
        {
            var character = inner[index];
            if (character != '\\') { value.Append(character); continue; }
            if (++index >= inner.Length) return literal;
            var decoded = inner[index] switch
            {
                'n' => '\n', 't' => '\t', 'r' => '\r',
                '"' => '"', '\\' => '\\',
                _ => '\0'
            };
            if (decoded == '\0') return literal;
            value.Append(decoded);
        }
        return value.ToString();
    }

    internal static bool IsQuoted(string literal) =>
        literal.Length >= 2 && literal[0] == '"' && literal[^1] == '"';
}
