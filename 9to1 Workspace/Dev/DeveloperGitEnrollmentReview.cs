using Haven.Application;

namespace HavenOS.Apps.Dev;

/// <summary>Exact owner-generated review of one previously unbound native Files root.
/// This carries no authority to execute, register a physical folder or write source.</summary>
public sealed record DeveloperGitEnrollmentReview(DeveloperProjectReference Project, Guid OriginalFilesStoreId,
    Guid ObservedGitOperationId, string NativeRepositoryId, string FullReference, string CommitObjectId) : IDeveloperOriginalGitEnrollmentEvidence
{
    public Guid WorkspaceId => Project.WorkspaceId;
    public Guid ProjectId => Project.ProjectId;
    public Guid RootId => Project.RootId;
    public long WorkspaceRevision => Project.WorkspaceRevision;
    public long ProjectRevision => Project.ProjectRevision;
    public bool Matches(DeveloperResolvedProject project) =>
        Project == project.Reference && OriginalFilesStoreId != Guid.Empty && ObservedGitOperationId != Guid.Empty &&
        project.Root.EnvironmentId == "local" && project.Repository is null && Project.RepositoryBindingId is null &&
        project.Workspace.SourceControlBindings.All(value => value.RootId != Project.RootId && value.BindingId != BindingId) &&
        NativeRepositoryId.StartsWith("native-git:", StringComparison.Ordinal) && NativeRepositoryId.Length == 75 &&
        NativeRepositoryId["native-git:".Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        FullReference.StartsWith("refs/heads/", StringComparison.Ordinal) &&
        FullReference.Length > "refs/heads/".Length && DeveloperGitWorktreeIdentity.IsCommitObjectId(CommitObjectId);

    internal string BindingId => "native-git-root:" + Project.RootId.ToString("N");
}
