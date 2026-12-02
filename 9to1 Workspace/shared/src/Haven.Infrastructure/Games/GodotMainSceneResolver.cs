using System.Text;
using System.Text.RegularExpressions;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>Read-only resolution of a Godot 4 text-scene UID without executing the project,
/// opening an editor, or depending on its generated .godot cache.</summary>
internal static class GodotMainSceneResolver
{
    private const int HeaderLimit = 8192;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Attribute = new(
        """\s+(?<key>[a-zA-Z_][a-zA-Z_0-9]*)\s*=\s*(?<value>"(?:[^"\\]|\\.)*"|[0-9]+)""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static async Task<string?> ResolveAsync(string root, string? reference,
        IReadOnlyList<GodotProjectFile> files, bool truncated, CancellationToken token)
    {
        // Keep the exact configured reference when it cannot be resolved confidently.
        // Consumers can expose that as unresolved rather than treating it as a file path.
        if (reference is null || !reference.StartsWith("uid://", StringComparison.Ordinal)
            || reference.Length <= 6 || truncated) return reference;
        string? match = null;
        var buffer = new byte[HeaderLimit];
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Kind != GodotFileKind.Scene
                || !Path.GetExtension(file.RelativePath).Equals(".tscn", StringComparison.OrdinalIgnoreCase)
                || GodotDiagnostics.SafeProjectRelativePath(file.RelativePath) is null) continue;
            try
            {
                var path = LocalGodotProjectWorkspace.Resolve(root, file.RelativePath);
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                    HeaderLimit, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
                var header = ReadUid(buffer.AsSpan(0, read), read < buffer.Length);
                // An unexamined header could contain the same UID, even when
                // another scene already matched. Do not claim uniqueness.
                if (!header.Complete) return reference;
                if (!string.Equals(header.Uid, reference, StringComparison.Ordinal)) continue;
                if (match is not null) return reference; // Duplicate UID: never select arbitrarily.
                match = file.RelativePath;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                // A missing or unreadable scene makes this scan incomplete.
                return reference;
            }
        }
        return match is null ? reference : "res://" + match;
    }

    private static (string? Uid, bool Complete) ReadUid(ReadOnlySpan<byte> bytes, bool complete)
    {
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
        while (!bytes.IsEmpty)
        {
            var end = bytes.IndexOf((byte)'\n');
            if (end < 0 && !complete) return (null, false);
            var line = Utf8.GetString(end < 0 ? bytes : bytes[..end]).Trim();
            bytes = end < 0 ? [] : bytes[(end + 1)..];
            if (line.Length == 0 || line.StartsWith(';')) continue;
            return (ParseHeader(line), true);
        }
        // A full buffer of blank/comment lines does not establish EOF.
        return (null, complete);
    }

    private static string? ParseHeader(string line)
    {
        const string prefix = "[gd_scene";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var index = prefix.Length;
        Dictionary<string, string> attributes = new(StringComparer.Ordinal);
        while (index < line.Length)
        {
            // Parse the attributes as whole tokens. A UID in a comment, string
            // value of another attribute, node or resource is not the scene UID.
            var remainder = line.AsSpan(index).TrimStart();
            if (!remainder.IsEmpty && remainder[0] == ']')
            {
                var tail = remainder[1..].Trim();
                if (!tail.IsEmpty && tail[0] != ';') return null;
                if (!attributes.TryGetValue("format", out var format) || format != "3"
                    || !attributes.TryGetValue("uid", out var uid)
                    || uid.Length < 9 || uid[0] != '"' || uid[^1] != '"') return null;
                var value = uid[1..^1];
                return value.StartsWith("uid://", StringComparison.Ordinal)
                    && value[6..].All(c => char.IsAsciiLetterOrDigit(c)) ? value : null;
            }
            var attribute = Attribute.Match(line, index);
            if (!attribute.Success || attribute.Index != index
                || !attributes.TryAdd(attribute.Groups["key"].Value, attribute.Groups["value"].Value)) return null;
            index += attribute.Length;
        }
        return null;
    }
}
