using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Apps.Dev;

public sealed partial class FileDeveloperWorkspaceStore
{
    private readonly Func<IDeveloperRootPublicationReader>? _rootPublications;

    private async Task<DeveloperWorkspace?> ReadPublishedOriginalRootAsync(Guid workspaceId, CancellationToken token) =>
        (await ReadExactPublishedOriginalRootAsync(workspaceId, token).ConfigureAwait(false))?.Workspace;

    private sealed record PublishedOriginalRoot(DeveloperWorkspace Workspace, DeveloperRootPublication Marker);

    private async Task<PublishedOriginalRoot?> ReadExactPublishedOriginalRootAsync(Guid workspaceId, CancellationToken token)
    {
        if (_rootPublications is null) return null;
        // The metadata filename is from the exact configured store, never from
        // a project path supplied by a marker or from the original source tree.
        var path = RootOnlyWorkspaceStagePath(workspaceId);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        var reader = _rootPublications();
        var marker = await reader.ReadWorkspacePublicationAsync(workspaceId, token).ConfigureAwait(false);
        if (marker is null || !marker.IsWellFormed() || marker.WorkspaceId != workspaceId) return null;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = input.Length;
        if (length is < 1 or > 1024 * 1024) return null;
        var exact = new byte[(int)length];
        await input.ReadExactlyAsync(exact.AsMemory(), token).ConfigureAwait(false);
        if (input.Length != length || !FixedDigest(exact, marker.WorkspaceStageSha256)) return null;
        var hidden = JsonSerializer.Deserialize<RootOnlyWorkspaceStageDocument>(exact, JsonOptions);
        if (hidden is null || hidden.Intent is null || hidden.Intent.Validate() is not null ||
            hidden.Intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            hidden.Workspace is not { } workspace || hidden.SchemaVersion != CurrentSchemaVersion ||
            hidden.SetupId != marker.SetupId || hidden.FinalStep != hidden.Intent.Steps[3].StepId ||
            hidden.Intent.Digest() != marker.IntentSha256 || hidden.StagedBinding is null ||
            hidden.StagedBinding.OriginalOutcomeDigest != marker.BindingStageSha256 ||
            hidden.Intent.WorkspaceId != marker.WorkspaceId || hidden.Intent.ProjectId != marker.ProjectId ||
            hidden.Intent.RootId != marker.RootId || hidden.Intent.OriginalExistingProjectRoot != marker.CanonicalRoot ||
            workspace.Validate() is not null || workspace.CreatedAt == default || workspace.CreatedAt != workspace.ModifiedAt)
            return null;
        var ordinary = CreateOriginalRootWorkspace(hidden.Intent, workspace.CreatedAt);
        if (!FixedDigest(JsonSerializer.SerializeToUtf8Bytes(new WorkspaceDocument(CurrentSchemaVersion, ordinary), JsonOptions),
            marker.OrdinaryWorkspaceSha256)) return null;
        var current = await reader.ReadWorkspacePublicationAsync(workspaceId, token).ConfigureAwait(false);
        return current == marker ? new(ordinary, marker) : null;
    }

    private static bool FixedDigest(ReadOnlySpan<byte> bytes, string digest) =>
        DeveloperRootPublication.IsSha256(digest) &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(digest));
}
