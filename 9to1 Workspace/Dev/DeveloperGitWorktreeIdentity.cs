using Haven.Application;

namespace HavenOS.Apps.Dev;

/// <summary>Literal attached local ref and object read from the exact repository worktree row.
/// This is data, never a workspace registration, write admission, or branch switch.</summary>
public sealed record DeveloperGitWorktreeIdentity(string FullReference, string CommitObjectId)
{
    public static DeveloperGitWorktreeIdentity? FromCompletedPorcelain(ProcessResult? process, string expectedRoot)
    {
        if (process is not { ExitCode: 0, TimedOut: false } || !string.IsNullOrEmpty(process.StandardError) ||
            !Path.IsPathFullyQualified(expectedRoot) || !process.StandardOutput.EndsWith("\0\0", StringComparison.Ordinal))
            return null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var exactRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedRoot));
        var records = process.StandardOutput.Split("\0\0", StringSplitOptions.None);
        DeveloperGitWorktreeIdentity? found = null;
        foreach (var row in records.Take(records.Length - 1))
        {
            var fields = row.Split('\0');
            if (fields.Length == 0 || !fields[0].StartsWith("worktree ", StringComparison.Ordinal))
                return null;
            var root = fields[0]["worktree ".Length..];
            if (!Path.IsPathFullyQualified(root)) return null;
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), exactRoot, comparison))
                continue;
            if (found is not null || fields.Length < 3 ||
                !fields[1].StartsWith("HEAD ", StringComparison.Ordinal) ||
                !fields[2].StartsWith("branch refs/heads/", StringComparison.Ordinal) ||
                fields.Skip(3).Any(field => field != "locked" && !field.StartsWith("locked ", StringComparison.Ordinal)) ||
                fields.Length > 4)
                return null;
            var oid = fields[1]["HEAD ".Length..];
            var branch = fields[2]["branch refs/heads/".Length..];
            if (!IsCommitObjectId(oid)) return null;
            try { _ = DeveloperGitCommand.ValidateBranch(branch); }
            catch (ArgumentException) { return null; }
            if (branch.EndsWith('.') || branch.Split('/').Any(part => string.IsNullOrEmpty(part) ||
                part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal)) ||
                branch.Contains("@{", StringComparison.Ordinal))
                return null;
            found = new("refs/heads/" + branch, oid);
        }
        return found;
    }

    public static bool IsCommitObjectId(string? oid) => oid is { Length: 40 or 64 } &&
        oid.All(value => value is >= '0' and <= '9' or >= 'a' and <= 'f') && oid.Any(value => value != '0');
}
