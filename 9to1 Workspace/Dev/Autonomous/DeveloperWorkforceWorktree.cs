using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Haven.Application;
using static HavenOS.Apps.Dev.Autonomous.DeveloperAutonomousWorkspaceTools;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>Read and compare the exact linked checkout the person selected. Model outputs
/// identify excerpts by number. They cannot select paths, revisions, processes or commands.</summary>
public sealed partial record DeveloperWorkforceWorktree(string Root, string Branch, string Commit, string GitDirectory,
    DeveloperWorkforceWorktree.Part[] Parts)
{
    public sealed record Part(string Path, int First, int Last, string Text, string Hash);
    public const int FileLimit = 5;
    public const int LineLimit = 200;
    public sealed record Selection(string File, int? First = null, int? Last = null)
    {
        public override string ToString() => First == null ? File : $"{File}:{First}-{Last}";

        public static Selection? Parse(string row)
        {
            var spec = Regex.Match(row, @"^([^:]+)(?::([1-9][0-9]{0,6})-([1-9][0-9]{0,6}))?$", RegexOptions.CultureInvariant);
            if (!spec.Success) return null;
            return spec.Groups[2].Success
                ? new(spec.Groups[1].Value, int.Parse(spec.Groups[2].Value), int.Parse(spec.Groups[3].Value))
                : new(spec.Groups[1].Value);
        }
    }

    public static string[] SourceRows(string selected) =>
        selected.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public sealed record Edit(int File, string Before, string After);
    public sealed record Change(Edit Edit, string ExpectedHash);
    public const string Desktop = "9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj";
    public const string Guard = "eng/development/guarded_lowmem_build.py";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    private static async Task<string> GitAsync(string root, CancellationToken token, params string[] command)
    {
        var result = await RunGitDetailedAsync(root, ["--no-optional-locks", "--literal-pathspecs",
            "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false", "-c", "color.ui=false", .. command], 40, token);
        Require(result.ExitCode == 0, "Git could not verify this checkout. Check the folder and branch.");
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private static void Physical(string path)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            Require((File.GetAttributes(part) & FileAttributes.ReparsePoint) == 0,
                "Choose the original worktree and files without symbolic links.");
    }

    private static async Task<(string Branch, string Commit, string Directory)> IdentityAsync(string root, CancellationToken token)
    {
        Require(OperatingSystem.IsLinux() && Path.IsPathFullyQualified(root) && root != "/" &&
            root.All(c => !char.IsControl(c)) && root == Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
            "Choose the absolute path to a linked Git worktree on this device.");
        Physical(root);
        var marker = Path.Combine(root, ".git");
        Require(File.Exists(marker), "Choose a linked worktree. The primary checkout stays untouched.");
        Physical(marker);
        var directory = await GitAsync(root, token, "rev-parse", "--absolute-git-dir");
        var common = await GitAsync(root, token, "rev-parse", "--path-format=absolute", "--git-common-dir");
        Require(await GitAsync(root, token, "rev-parse", "--show-toplevel") == root &&
            Path.GetDirectoryName(directory) == Path.Combine(common, "worktrees") && directory != common,
            "This folder is not a linked worktree root.");
        Physical(directory);
        var back = Path.Combine(directory, "gitdir");
        Physical(back);
        Require((await File.ReadAllTextAsync(back, token)).TrimEnd('\r','\n') == marker,
            "The Git registration points to a different location.");
        var list = await GitAsync(root, token, "worktree", "list", "--porcelain", "-z");
        var identity = DeveloperGitWorktreeIdentity.FromCompletedPorcelain(new ProcessResult(0, list, "", TimeSpan.Zero, false), root)
            ?? throw new InvalidDataException("A registered worktree with its own branch is required.");
        var name = identity.FullReference["refs/heads/".Length..];
        Require(name.ToLowerInvariant() is not ("main" or "master" or "stable" or "release") &&
            !name.StartsWith("release/", StringComparison.OrdinalIgnoreCase) &&
            await GitAsync(root, token, "rev-parse", "--verify", "HEAD") == identity.CommitObjectId &&
            await GitAsync(root, token, "symbolic-ref", "HEAD") == identity.FullReference,
            "Choose a dedicated feature branch. Protected branches cannot be edited.");
        return (name, identity.CommitObjectId, directory);
    }

    private static async Task CheckStatusAsync(string root, string[] expected, CancellationToken token)
    {
        var status = await GitAsync(root, token, "status", "--porcelain=v1", "-z", "--untracked-files=normal", "--ignore-submodules=none");
        var changes = status.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Require(changes.Order(StringComparer.Ordinal).SequenceEqual(expected.Select(path => " M " + path).Order(StringComparer.Ordinal)),
            expected.Length == 0 ? "Start from a clean worktree. Keep any existing changes on their own branch."
                : "The worktree changed outside this proposal. Check Git status before continuing.");
    }

    private static string SourcePath(string root, string path)
    {
        Require(path.Length is > 0 and <= 340 && !Path.IsPathRooted(path) && !path.Contains('\\') && (path.EndsWith(".cs", StringComparison.Ordinal) ||
            path.EndsWith(".cui", StringComparison.Ordinal)) && !path.Any(char.IsControl) &&
            !path.Split('/').Any(p => p.StartsWith('.') || p.Equals("tests", StringComparison.OrdinalIgnoreCase)) &&
            path == NormalizeAndValidateRelativePath(root, path),
            "Choose a tracked C# or CUI source file, outside tests, generated code and dependencies.");
        var full = Path.Combine(root, path);
        Physical(full);
        Require(new FileInfo(full).Length is > 0 and <= 2_000_000, "Select a text source file below 2 MB.");
        return full;
    }

    private static (string Text, string Digest, bool Bom) Read(string root, string file)
    {
        var bytes = File.ReadAllBytes(SourcePath(root, file));
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var text = Utf8.GetString(bytes.AsSpan(bom ? 3 : 0));
        Require(!text.Contains('\0'), "Only UTF-8 source text can be edited.");
        return (text, Convert.ToHexString(SHA256.HashData(bytes)), bom);
    }

    private static byte[] Encode(string text, bool bom) => bom ? [.. Encoding.UTF8.Preamble, .. Utf8.GetBytes(text)] : Utf8.GetBytes(text);

    public static async Task<DeveloperWorkforceWorktree> InspectAsync(string path, string selected, CancellationToken token)
    {
        var root = Path.TrimEndingDirectorySeparator(path.Trim());
        var identity = await IdentityAsync(root, token);
        await CheckStatusAsync(root, [], token);
        var parts = new List<Part>();
        var rows = SourceRows(selected);
        Require(rows.Length is >= 1 and <= FileLimit, "Choose one to five source files. Use a separate line per path.");
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var spec = Selection.Parse(row) ?? throw new InvalidDataException("Use a relative path or a line range such as View.cs:10-25.");
            var file = spec.File;
            _ = SourcePath(root, file);
            Require(parts.All(part => part.Path != file), "Give each source file one range.");
            Require(await GitAsync(root, token, "ls-files", "-v", "--", file) == "H " + file, "Choose an ordinary tracked file in the worktree.");
            var content = Read(root, file);
            var lines = content.Text.ReplaceLineEndings("\n").Split('\n');
            var first = spec.First ?? 1;
            var last = spec.Last ?? lines.Length;
            Require(first <= last && last <= lines.Length && last - first < LineLimit,
                $"Choose Lines for {Path.GetFileName(file)}. Select up to {LineLimit} of its {lines.Length} lines.");
            var excerpt = string.Join('\n', lines[(first - 1)..last]);
            Require(!string.IsNullOrWhiteSpace(excerpt) && !DeveloperWorkforceRedaction.ContainsSecret(file + "\n" + excerpt),
                "Select non-empty source without private keys or credentials.");
            parts.Add(new(file, first, last, excerpt, content.Digest));
        }
        Require(parts.Sum(part => part.Text.Length) <= 12000, "Narrow the excerpts to a combined 12,000 characters.");
        var tree = new DeveloperWorkforceWorktree(root, identity.Branch, identity.Commit, identity.Directory, parts.ToArray());
        await tree.RevalidateAsync([], token);
        return tree;
    }

    public async Task RevalidateAsync(Change[] applied, CancellationToken token)
    {
        Require(await IdentityAsync(Root, token) == (Branch, Commit, GitDirectory),
            "The branch, checkout or commit changed. Review a fresh task.");
        await CheckStatusAsync(Root, applied.Select(c => Parts[c.Edit.File - 1].Path).ToArray(), token);
        for (var i = 0; i < Parts.Length; i++)
        {
            var part = Parts[i];
            var touched = applied.SingleOrDefault(c => c.Edit.File == i + 1);
            var tracked = await GitAsync(Root, token, "ls-files", "-v", "--", part.Path);
            Require(tracked == "H " + part.Path, "Only ordinary tracked files can be changed.");
            var current = Read(Root, part.Path);
            Require(current.Digest == (touched?.ExpectedHash ?? part.Hash),
                "Source changed since review. No further edits were made.");
        }
    }

    public Change[] Prepare(Edit[] proposals)
    {
        Require(proposals.Length is >= 1 and <= 12, "No usable edits were returned. Refine the brief or try the developer again.");
        var changes = new List<Change>();
        foreach (var group in proposals.GroupBy(item => item.File))
        {
            Require(group.Key >= 1 && group.Key <= Parts.Length, "The developer selected a file outside the task.");
            var part = Parts[group.Key - 1];
            var original = Read(Root, part.Path);
            Require(original.Digest == part.Hash, "This source changed while the team was working.");
            var normalized = original.Text.ReplaceLineEndings("\n");
            var lines = normalized.Split('\n');
            var start = lines.Take(part.First - 1).Sum(line => line.Length + 1);
            Require(normalized.AsSpan(start).StartsWith(part.Text.AsSpan(), StringComparison.Ordinal),
                "The reviewed excerpt no longer matches the file.");
            var replacement = part.Text;
            var spans = new List<(int Start, int Length, string Text)>();
            foreach (var proposal in group)
            {
                Require(!string.IsNullOrWhiteSpace(proposal.Before) && proposal.After is not null &&
                    !IsProhibitedWorkforceReplacement(proposal.After) &&
                    proposal.After.Length <= 12000 && !proposal.After.Contains('\0') &&
                    !DeveloperWorkforceRedaction.ContainsSecret(proposal.After), "Unsafe or missing replacement text.");
                var before = proposal.Before.ReplaceLineEndings("\n");
                var at = part.Text.IndexOf(before, StringComparison.Ordinal);
                Require(at >= 0 && at == part.Text.LastIndexOf(before, StringComparison.Ordinal) &&
                    spans.All(span => span.Start + span.Length <= at || at + before.Length <= span.Start),
                    "A replacement was ambiguous or outside the selected lines. Ask the developer for a unique match.");
                spans.Add((at, before.Length, proposal.After!.ReplaceLineEndings("\n")));
            }
            foreach (var change in spans.OrderByDescending(span => span.Start))
                replacement = replacement.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
            Require(replacement != part.Text && replacement.Length <= part.Text.Length + 6000 &&
                replacement.Length <= 12000 && !string.IsNullOrWhiteSpace(replacement),
                "The developer returned no change or too much new text.");
            var eol = original.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            Require(normalized.ReplaceLineEndings(eol) == original.Text, "Normalise mixed line endings before editing.");
            var updated = normalized.Remove(start, part.Text.Length).Insert(start, replacement).ReplaceLineEndings(eol);
            var hash = Convert.ToHexString(SHA256.HashData(Encode(updated, original.Bom)));
            changes.Add(new(new(group.Key, part.Text, replacement), hash));
        }
        return changes.ToArray();
    }

    public async Task<string> DiffAsync(Change[] changes, CancellationToken token)
    {
        await RevalidateAsync(changes, token);
        var paths = changes.Select(item => Parts[item.Edit.File - 1].Path).ToArray();
        Require(paths.Length > 0, "There are no changes to inspect.");
        await GitAsync(Root, token, ["diff", "--check", "--", .. paths]);
        var diff = await GitAsync(Root, token, ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--unified=0", "--", .. paths]);
        Require(diff.Length is > 0 and <= 30000 && !DeveloperWorkforceRedaction.ContainsSecret(diff),
            "Review the diff in Git. It is empty, too large, or may contain confidential text.");
        return diff + "\n";
    }
}
