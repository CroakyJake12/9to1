namespace Haven.Application;

/// <summary>The single durable visibility decision for inert Files and Dev stages.
/// This is not a source lease, edit permission, or instruction to replay staging.</summary>
public sealed record DeveloperRootPublication(Guid SetupId, Guid WorkspaceId, Guid ProjectId, Guid RootId,
    Guid ProfileId, Guid FilesStoreId, Guid FilesFolderId, string CanonicalRoot, string NativeRootSha256,
    string IntentSha256, string BindingStageSha256, string WorkspaceStageSha256, string OrdinaryWorkspaceSha256)
{
    public bool IsWellFormed() => SetupId != Guid.Empty && WorkspaceId != Guid.Empty && ProjectId != Guid.Empty &&
        RootId != Guid.Empty && ProfileId != Guid.Empty && FilesStoreId != Guid.Empty && FilesFolderId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(CanonicalRoot) && Path.IsPathFullyQualified(CanonicalRoot) &&
        IsSha256(NativeRootSha256) && IsSha256(IntentSha256) && IsSha256(BindingStageSha256) &&
        IsSha256(WorkspaceStageSha256) && IsSha256(OrdinaryWorkspaceSha256);

    public static bool IsSha256(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

public interface IDeveloperRootPublicationReader
{
    // Returns only the exact active local owner's marker; null is not active.
    Task<DeveloperRootPublication?> ReadWorkspacePublicationAsync(Guid workspaceId, CancellationToken token);
    Task<DeveloperRootPublication?> ReadProjectPublicationAsync(Guid projectId, CancellationToken token);
}
