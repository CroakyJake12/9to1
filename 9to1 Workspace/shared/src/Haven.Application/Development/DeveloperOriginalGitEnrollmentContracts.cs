namespace Haven.Application;

/// <summary>Data projection of one current native Build Git enrollment. A copied
/// projection grants nothing; the configured original evidence issuer must recognise it.</summary>
public interface IDeveloperOriginalGitEnrollmentEvidence
{
    Guid WorkspaceId { get; }
    Guid ProjectId { get; }
    Guid RootId { get; }
    long WorkspaceRevision { get; }
    long ProjectRevision { get; }
    Guid OriginalFilesStoreId { get; }
    Guid ObservedGitOperationId { get; }
    string NativeRepositoryId { get; }
    string FullReference { get; }
    string CommitObjectId { get; }
}
