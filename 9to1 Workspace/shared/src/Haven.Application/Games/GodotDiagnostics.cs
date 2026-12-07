using System.Globalization;
using System.Text.RegularExpressions;

namespace Haven.Application.Games;

public enum GodotDiagnosticSeverity { Error, Warning }

/// <summary>A reported engine/compiler message. A location is a navigation hint, not filesystem admission.</summary>
public sealed record GodotDiagnostic(GodotDiagnosticSeverity Severity, string Message,
    string? RelativePath = null, int? Line = null)
{
    public int? Column { get; init; }
    public string? DisplayLocation => RelativePath is { } path
        ? path + (Line is { } line ? $":{line}" + (Column is { } column ? $":{column}" : "") : "")
        : null;
    public override string ToString() => $"{Severity} · {Message}" +
        (DisplayLocation is { } location ? " · " + location : "");
}

public sealed record GodotDiagnosticReport(IReadOnlyList<GodotDiagnostic> Diagnostics, bool Truncated)
{
    // Counts describe recognised diagnostics in the examined output, not only retained UI rows.
    // Repeated copies of a compiler diagnostic (e.g. MSBuild's final summary) count once.
    // Truncated still warns that an earlier portion of the raw output may be missing.
    public int ErrorCount { get; init; } = Diagnostics.Count(x => x.Severity == GodotDiagnosticSeverity.Error);
    public int WarningCount { get; init; } = Diagnostics.Count(x => x.Severity == GodotDiagnosticSeverity.Warning);
}

/// <summary>Interprets bounded output without treating a zero exit code, or an empty report, as correctness.</summary>
public static class GodotDiagnostics
{
    public const int MaximumDiagnostics = 200;
    public const int MaximumOutputCharacters = 512 * 1024;
    private const int MaximumMessageCharacters = 2048;
    private static readonly Regex Ansi = new("\\x1b\\[[0-?]*[ -/]*[@-~]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Compiler = new(
        @"^(?<path>.+?)\((?<line>\d+)(?:,(?<column>\d+))?\):\s*(?<severity>error|warning)\s+(?<message>.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    { ".godot", ".git", ".svn", ".import", "node_modules", "bin", "obj", ".9to1" };

    /// <summary>Interpret bounded engine output. A reported location is navigable
    /// only when it is already a safe project-relative path.</summary>
    public static GodotDiagnosticReport Parse(string output) => Parse(output, null);

    /// <summary>Interpret bounded engine or compiler output. A C# compiler reports
    /// the absolute path of a source file; a path inside the admitted project maps
    /// to its project-relative form so the message can open that source. Any other
    /// path stays unlocated rather than being presented as project content.</summary>
    public static GodotDiagnosticReport Parse(string output, string? projectRoot)
    {
        ArgumentNullException.ThrowIfNull(output);
        var truncated = output.Length > MaximumOutputCharacters;
        if (truncated) output = output[^MaximumOutputCharacters..];
        // The runner labels individual stderr reads, which can divide a line.
        output = Ansi.Replace(output.Replace("[stderr] ", "", StringComparison.Ordinal), "");
        List<GodotDiagnostic> diagnostics = [];
        HashSet<(GodotDiagnosticSeverity Severity, string Path, string Line, string Column, string Message)> compilerDiagnostics = [];
        var pending = -1;
        var errorCount = 0;
        var warningCount = 0;
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            GodotDiagnostic? diagnostic = null;
            var compiler = Compiler.Match(line);
            if (compiler.Success)
            {
                var reportedPath = compiler.Groups["path"].Value;
                var path = SafeProjectRelativePath(reportedPath);
                if (path is null && projectRoot is not null)
                    path = ProjectRelative(projectRoot, reportedPath);
                var lineText = compiler.Groups["line"].Value;
                var columnText = compiler.Groups["column"].Value;
                var severity = compiler.Groups["severity"].Value.Equals("error", StringComparison.OrdinalIgnoreCase)
                    ? GodotDiagnosticSeverity.Error : GodotDiagnosticSeverity.Warning;
                var message = compiler.Groups["message"].Value;
                // MSBuild prints identical compiler diagnostics again in its summary.
                // Distinct columns, messages (including project context) and external paths
                // still identify separate occurrences. This doesn't change the raw log.
                if (!compilerDiagnostics.Add((severity, path ?? reportedPath, lineText, columnText, message)))
                {
                    pending = -1;
                    continue;
                }
                var number = path is null ? null : PositiveLine(lineText);
                diagnostic = new(severity, message, path, number)
                {
                    Column = number is null ? null : PositiveLine(columnText)
                };
            }
            else
            {
                foreach (var (prefix, severity) in new[]
                {
                    ("SCRIPT ERROR:", GodotDiagnosticSeverity.Error),
                    ("ERROR:", GodotDiagnosticSeverity.Error),
                    ("WARNING:", GodotDiagnosticSeverity.Warning)
                })
                {
                    if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var (path, number) = Location(line);
                    diagnostic = new(severity, line[prefix.Length..].Trim(), path, number);
                    break;
                }
            }
            if (diagnostic is not null)
            {
                if (diagnostic.Message.Length > MaximumMessageCharacters)
                {
                    diagnostic = diagnostic with { Message = diagnostic.Message[..MaximumMessageCharacters] + "…" };
                    truncated = true;
                }
                if (diagnostic.Severity == GodotDiagnosticSeverity.Error) errorCount++;
                else warningCount++;
                if (diagnostics.Count == MaximumDiagnostics)
                {
                    truncated = true;
                    // A warning flood must not crowd out a later actionable error.
                    // Keep the first errors, then as many earlier warnings as fit, in source order.
                    var replace = diagnostic.Severity == GodotDiagnosticSeverity.Error
                        ? diagnostics.FindLastIndex(item => item.Severity == GodotDiagnosticSeverity.Warning)
                        : -1;
                    if (replace < 0)
                    {
                        pending = -1;
                        continue;
                    }
                    diagnostics.RemoveAt(replace);
                }
                diagnostics.Add(diagnostic);
                pending = diagnostics.Count - 1;
                continue;
            }
            // Only Godot's adjacent source/stack location lines may supply a missing location.
            // A later game print containing res:// must not become an unrelated error's target.
            var locationLine = line.StartsWith("at:", StringComparison.Ordinal)
                || line.StartsWith("GDScript backtrace", StringComparison.Ordinal)
                || (line.StartsWith('[') && line.Length > 1 && char.IsAsciiDigit(line[1]));
            if (pending >= 0 && locationLine)
            {
                var (path, number) = Location(line);
                if (path is not null && diagnostics[pending].RelativePath is null)
                    diagnostics[pending] = diagnostics[pending] with { RelativePath = path, Line = number };
            }
            else pending = -1;
        }
        return new(diagnostics.ToArray(), truncated) { ErrorCount = errorCount, WarningCount = warningCount };
    }

    /// <summary>Returns only a portable project-relative path. The workspace must still check links and existence.</summary>
    public static string? SafeProjectRelativePath(string reference)
    {
        if (reference.StartsWith("res://", StringComparison.Ordinal)) reference = reference[6..];
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 4096 || reference[0] == '/'
            || reference.Any(c => char.IsControl(c) || c is '\\' or ':' or '<' or '>' or '|' or '"' or '?' or '*'))
            return null;
        var parts = reference.Split('/');
        if (parts.Any(x => x is "" or "." or ".." || ExcludedDirectories.Contains(x))) return null;
        return reference;
    }

    /// <summary>A compiler may name the absolute source path. Only a file inside the
    /// admitted project becomes project-relative; a sibling or a parent escape stays
    /// unlocated. This map reads no file, and opening a mapped source still passes
    /// the project's own linked-path and exclusion checks.</summary>
    private static string? ProjectRelative(string root, string reported)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(reported)) return null;
            var relative = Path.GetRelativePath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.GetFullPath(reported));
            if (Path.IsPathRooted(relative) || relative is "." or ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
            relative = relative.Replace(Path.DirectorySeparatorChar, '/');
            return SafeProjectRelativePath(relative) == relative ? relative : null;
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private static (string? Path, int? Line) Location(string text)
    {
        var start = text.IndexOf("res://", StringComparison.Ordinal);
        if (start < 0) return (null, null);
        var pathStart = start + 6;
        var quote = start > 0 && text[start - 1] is '\'' or '"' ? text[start - 1] : '\0';
        for (var i = pathStart; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n' || (quote != '\0' && text[i] == quote)) break;
            if (text[i] != ':') continue;
            var end = i + 1;
            while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
            if (end == i + 1 || (end < text.Length && text[end] is not (')' or ':' or ' ' or '\t' or '"' or '\'' or ','))) continue;
            var path = SafeProjectRelativePath(text[pathStart..i]);
            var number = PositiveLine(text[(i + 1)..end]);
            return (path, path is null ? null : number);
        }
        // Quoted resources in e.g. "Failed to load script" remain useful without a line.
        if (quote != '\0')
        {
            var end = text.IndexOf(quote, pathStart);
            if (end >= 0) return (SafeProjectRelativePath(text[pathStart..end]), null);
        }
        return (null, null);
    }

    private static int? PositiveLine(string value) => int.TryParse(value, NumberStyles.None,
        CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
}
