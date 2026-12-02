using System.Text.Json;

namespace Haven.Infrastructure.Games;

/// <summary>Read the two scalar identity settings without executing project code.
/// Ignore apparent settings inside multiline Variant values and comments.</summary>
internal static class GodotProjectSettings
{
    public static (string Name, string? MainScene) ReadIdentity(string text, string fallbackName)
    {
        var name = fallbackName;
        string? main = null;
        var application = false;
        var quoted = false;
        var depth = 0;
        foreach (var raw in text.Split('\n'))
        {
            var continued = quoted || depth > 0;
            var end = raw.Length;
            var escaped = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (quoted)
                {
                    if (escaped) { escaped = false; continue; }
                    if (c == '\\') { escaped = true; continue; }
                    if (c == '"') quoted = false;
                    continue;
                }
                if (c == ';') { end = i; break; }
                if (c == '"') quoted = true;
                else if (c is '[' or '(' or '{') depth++;
                else if (c is ']' or ')' or '}') depth = Math.Max(0, depth - 1);
            }
            if (continued || quoted || depth > 0) continue;
            var line = raw.AsSpan(0, end).Trim();
            if (line.IsEmpty) continue;
            if (line[0] == '[')
            {
                application = line.SequenceEqual("[application]");
                continue;
            }
            if (!application) continue;
            var equals = line.IndexOf('=');
            if (equals < 0) continue;
            var key = line[..equals].Trim();
            if (key.SequenceEqual("config/name"))
                name = ReadString(line[(equals + 1)..]) ?? fallbackName;
            else if (key.SequenceEqual("run/main_scene"))
                main = ReadString(line[(equals + 1)..]);
        }
        return (name, main);
    }

    private static string? ReadString(ReadOnlySpan<char> value)
    {
        try { return JsonSerializer.Deserialize<string>(value.Trim().ToString()); }
        catch (JsonException) { return null; }
    }
}
