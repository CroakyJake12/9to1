namespace HavenOS.Apps.Stacks;

/// <summary>Exact canonical owner identities for a physical linked branch. No path, display
/// name, registration recipe, writable token, user secret or borrowed source lease is stored.</summary>
public sealed record StackPhysicalBuildWorktreeLink(Guid StackProjectId, Guid StackBranchId,
    Guid OriginalFilesStoreId, Guid OriginalStacksFolderId, Guid BuildWorkspaceId,
    Guid BuildProjectId, Guid BuildRootId, string BuildRepositoryBindingId, string CanonicalRepositoryId,
    string FullGitReference, string GitCommitObjectId, Guid StackRevisionId, long StackRevisionSequence)
{
    internal bool IsValidForProject(Guid projectId) => StackProjectId == projectId && projectId != Guid.Empty &&
        StackBranchId != Guid.Empty && OriginalFilesStoreId != Guid.Empty && OriginalStacksFolderId != Guid.Empty &&
        BuildWorkspaceId != Guid.Empty && BuildProjectId != Guid.Empty && BuildRootId != Guid.Empty &&
        StackRevisionId != Guid.Empty && StackRevisionSequence >= 1 && IsGitObjectId(GitCommitObjectId) &&
        LiteralSymbol(BuildRepositoryBindingId) && LiteralSymbol(CanonicalRepositoryId) &&
        LiteralSymbol(FullGitReference) && FullGitReference.StartsWith("refs/heads/", StringComparison.Ordinal) &&
        FullGitReference.Length > "refs/heads/".Length &&
        FullGitReference is not ("refs/heads/main" or "refs/heads/master");

    internal static bool IsGitObjectId(string? value) => value is { Length: 40 or 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') && value.Any(c => c != '0');

    private static bool LiteralSymbol(string value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim() &&
        !value.Any(char.IsControl);
}

/// <summary>Deterministic proposal for an exact Stacks metadata edit. Not a permission or a
/// claim; the receiving Files/Home owner retains and validates its separate scoped claim.</summary>
public sealed record StackPhysicalBuildWorktreeLinkReview(StackPhysicalBuildWorktreeLink Link,
    string OriginalManifestSha256, string ProjectedManifestSha256, string PreservedRootsSha256);
