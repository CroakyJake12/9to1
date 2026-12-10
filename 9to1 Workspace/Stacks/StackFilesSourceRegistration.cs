namespace HavenOS.Apps.Stacks;

/// <summary>
/// Durable identity link between one Files-backed Stack project and the existing
/// Build (Dev) source folder it was registered from. Identity only: no absolute
/// path, credential, grant or writable lease is stored. The source folder's
/// physical directory is re-resolved through its Files directory binding on
/// every use and must still match <see cref="SourceRootRelativePath"/> relative
/// to the current Files workspace root.
/// </summary>
public sealed record StackFilesSourceRegistration(
    Guid FilesStoreId,
    Guid BackingFolderId,
    Guid SourceFolderId,
    Guid SourceProjectId,
    string SourceFolderName,
    string SourceRootRelativePath)
{
    internal bool IsValidForProject(Guid projectId) => projectId != Guid.Empty &&
        FilesStoreId != Guid.Empty && BackingFolderId != Guid.Empty && SourceFolderId != Guid.Empty &&
        IsSingleName(SourceFolderName) && IsRelativeSourcePath(SourceRootRelativePath);

    public static bool IsSingleName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.Contains('/') && !name.Contains('\\') && !name.Contains('\0');

    internal static bool IsRelativeSourcePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || Path.IsPathRooted(path) ||
            path.Contains('\\') || path.Contains('\0') || path.Contains(':'))
            return false;
        return path.Split('/').All(segment => segment is not ("" or "." or ".."));
    }

    /// <summary>Workspace-root-relative path with '/' separators, or an empty string when the
    /// source cannot be expressed under the workspace root (such a registration is refused).</summary>
    public static string? RelativeToRoot(string workspaceRoot, string sourceDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        string relative = Path.GetRelativePath(root, source);
        if (relative == "." || relative == ".." || Path.IsPathRooted(relative) ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        string normalized = relative.Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
        return IsRelativeSourcePath(normalized) ? normalized : null;
    }
}
