using System.Security.Cryptography;
using System.Text;
using Haven.Application;

namespace HavenOS.Apps.Dev;

/// <summary>Literal attached local ref and object read from the exact repository worktree row.
/// This is data, never a workspace registration, write admission, or branch switch.</summary>
public sealed record DeveloperGitWorktreeIdentity(string FullReference, string CommitObjectId)
{
    /// <summary>Data-minimal identity of the exact common Git directory in the
    /// independently verified local Files store. Portable project metadata never stores
    /// the absolute common path or every sibling worktree returned by Git.</summary>
    public string? NativeRepositoryId { get; init; }

    public static DeveloperGitWorktreeIdentity? FromCompletedNativeProbe(ProcessResult? process, string expectedRoot, Guid filesStoreId)
    {
        if (process is not { ExitCode: 0, TimedOut: false } || filesStoreId == Guid.Empty)
            return null;
        var newline = process.StandardOutput.IndexOf('\n');
        if (newline <= 0) return null;
        var common = process.StandardOutput[..newline];
        if (common.Any(char.IsControl) || !Path.IsPathFullyQualified(common)) return null;
        var identity = FromCompletedPorcelain(process with { StandardOutput = process.StandardOutput[(newline + 1)..] }, expectedRoot);
        if (identity is null) return null;
        var bytes = Encoding.UTF8.GetBytes(filesStoreId.ToString("N") + "\0" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(common)));
        return identity with { NativeRepositoryId = "native-git:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() };
    }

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
