using Haven.Application;
using HavenOS.Files;

namespace HavenOS.Files.NativeHost;

/// <summary>
/// Port for the canonical V10 Files record. The real provider commit remains the Files authority;
/// this recorder mirrors the committed operation into the shared V10 Information/Trust services
/// and returns only after the canonical operation receipt is committed.
/// </summary>
public interface IFilesCanonicalOperationRecorder
{
    Task RecordCommittedAsync(FilesOperation operation, FilesNativeBrowserPage page,
        AuthenticatedResourceActor actor, string effectiveName, CancellationToken token = default);
}

/// <summary>A V10 permission-filtered canonical search match with its stable result identity,
/// exact anchor and Files owner item identity. The provider page remains the navigation authority.</summary>
public sealed record FilesCanonicalSearchResult(
    string ResultId,
    string Title,
    string? Snippet,
    string? AnchorId,
    string AnchorLabel,
    Guid? ParentId,
    Guid ItemId,
    Guid StoreId,
    bool Available,
    bool UpdatedSinceSearch = false,
    string? CurrentRevision = null);

public sealed record FilesCanonicalAnchorResolution(
    bool Available,
    string State,
    string? AnchorLabel,
    string? Message);

public interface IFilesCanonicalSearch
{
    Task<IReadOnlyList<FilesCanonicalSearchResult>> SearchAsync(string query, CancellationToken token = default);
    Task<FilesCanonicalAnchorResolution> ResolveAnchorAsync(string resultId, string anchorId, CancellationToken token = default);
}

/// <summary>Pre-commit retention/legal-hold gate for permanent Files deletion. It returns a
/// user-presentable block message or null when purge may proceed.</summary>
public interface IFilesCanonicalRetentionGate
{
    Task<string?> CheckPurgeAsync(Guid itemId, CancellationToken token = default);
}


/// <summary>Canonical V10 direct permission grants for a Files item. The recipient principal,
/// role, typed scopes and revocable grant identity are owned by Guardian.</summary>
public sealed record FilesCanonicalGrant(
    string GrantId,
    string PrincipalId,
    string Role,
    IReadOnlyList<string> Scopes,
    DateTimeOffset IssuedAt,
    string State);

public interface IFilesCanonicalSharing
{
    /// <summary>Ensures the selected owned Files item has its canonical V10 resource
    /// and search entry before a direct V10 grant or canonical lookup uses it.</summary>
    Task EnsureItemAsync(Guid itemId, string name, Guid? parentId, Guid storeId, string kind,
        CancellationToken token = default);
    Task<IReadOnlyList<FilesCanonicalGrant>> ListGrantsAsync(Guid itemId, CancellationToken token = default);
    Task<FilesCanonicalGrant> GrantAsync(Guid itemId, string recipient, string role, CancellationToken token = default);
    Task<bool> RevokeAsync(Guid itemId, string grantId, CancellationToken token = default);
}
