using System.Text.Json;
using static HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>A proposal for the currently reviewed text only. No path lookup,
/// disk write or command is exposed to the requesting model.</summary>
public static class DeveloperEditorEdit
{
    public const string Assignment =
        "Propose exact, unique replacements in the file supplied. Return only one JSON object like " +
        "{\"edits\":[{\"before\":\"exact unchanged substring\",\"after\":\"replacement\"}]}. " +
        "No new files, paths, commands, commentary or fences. Keep existing behaviour outside the task.";

    public static bool Eligible(string path, string text) =>
        (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cui", StringComparison.OrdinalIgnoreCase))
        && text.Length is > 0 and <= 12000 && !text.Contains('\0') && !Path.IsPathRooted(path)
        && !path.Split('/', '\\').Any(part => part is "." or ".." || part.Equals("Tests", StringComparison.OrdinalIgnoreCase))
        && !DeveloperWorkforceRedaction.ContainsSecret(path + "\n" + text);

    public static JsonDocument Parse(string reply)
    {
        var data = reply.Trim();
        if (data.StartsWith("\x60\x60\x60", StringComparison.Ordinal) && data.EndsWith("\x60\x60\x60", StringComparison.Ordinal)
            && data.IndexOf('\n') is > 0 and < 12 and var line && line < data.Length - 3)
            data = data[(line + 1)..^3].Trim();
        return JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 9 });
    }

    public static Proposal? Prepare(string path, string original, string answer, CancellationToken token)
    {
        if (!Eligible(path, original) || DeveloperWorkforceRedaction.ContainsSecret(answer)) return null;
        try
        {
            using var data = Parse(answer);
            if (data.RootElement.ValueKind != JsonValueKind.Object || data.RootElement.EnumerateObject().Count() != 1 ||
                !data.RootElement.TryGetProperty("edits", out var items) || items.ValueKind != JsonValueKind.Array ||
                items.GetArrayLength() is < 1 or > 12) return null;
            var source = original.ReplaceLineEndings("\n");
            var edits = new List<(int At, string Before, string After)>();
            foreach (var edit in items.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (edit.ValueKind != JsonValueKind.Object || edit.EnumerateObject().Count() != 2 ||
                    !edit.TryGetProperty("before", out var left) || left.ValueKind != JsonValueKind.String ||
                    !edit.TryGetProperty("after", out var right) || right.ValueKind != JsonValueKind.String) return null;
                var before = left.GetString()!.ReplaceLineEndings("\n");
                var after = right.GetString()!.ReplaceLineEndings("\n");
                if (string.IsNullOrWhiteSpace(before) || after.Contains('\0') || after == before ||
                    DeveloperAutonomousWorkspaceTools.IsProhibitedWorkforceReplacement(after)) return null;
                var at = source.IndexOf(before, StringComparison.Ordinal);
                if (at < 0 || at != source.LastIndexOf(before, StringComparison.Ordinal)
                    || edits.Any(e => at < e.At + e.Before.Length && e.At < at + before.Length)) return null;
                edits.Add((at, before, after));
            }
            var result = source;
            foreach (var e in edits.OrderByDescending(e => e.At))
                result = result.Remove(e.At, e.Before.Length).Insert(e.At, e.After);
            var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            if (source.ReplaceLineEndings(newline) != original || result.Length > 20000 || string.IsNullOrWhiteSpace(result)
                || result == source || DeveloperWorkforceRedaction.ContainsSecret(result)) return null;
            if (path.EndsWith(".cui", StringComparison.OrdinalIgnoreCase) &&
                !DeveloperCuiDraftPreviewCompiler.Compile(path, result, token).Succeeded) return null;
            var summary = string.Join("\n\n", edits.OrderBy(e => e.At).Select(e =>
                $"Line {1 + source[..e.At].Count(c => c == '\n')}\n− {e.Before.Replace("\n", "\n− ")}\n+ {e.After.Replace("\n", "\n+ ")}"));
            return new(result.ReplaceLineEndings(newline), path + "\n" + summary);
        }
        catch (JsonException) { return null; }
    }
}
