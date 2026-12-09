using System.Security.Cryptography;
using System.Text.Json;

namespace HavenOS.Files;

public sealed partial class FilesWorkspaceDirectoryResolver
{
    /// <summary>Read only an existing, unique app registration from its original store.
    /// Absence is not permission to adopt a same-name physical directory.</summary>
    public async Task<FilesResult<FilesWorkspaceDirectoryBinding>> ObserveOriginalAppFolderSetupAsync(
        Guid profile, string appId, DurableDriveProvider provider, Guid storeId, CancellationToken token)
    {
        if (profile == Guid.Empty || storeId == Guid.Empty || !ReferenceEquals(_profileProviders?.Invoke(profile), provider))
            throw new UnauthorizedAccessException("Retain the original profile and configured directory provider.");
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        var state = await _store.ReadExistingAsync(token).ConfigureAwait(false);
        var rows = state.Bindings.Where(value => value.AccountId == Guid.Empty && value.ProfileId == profile && value.OwningAppId == appId).Take(2).ToArray();
        if (rows.Length == 0) return Failure<FilesWorkspaceDirectoryBinding>(FilesErrorCode.ItemNotFound,
            "The original app has no registered physical mapping.", profile);
        if (rows.Length != 1) return Failure<FilesWorkspaceDirectoryBinding>(FilesErrorCode.InvalidState,
            "The original app mapping is ambiguous; preserve it for recovery.", profile);
        var current = await ResolveProfileForOriginalStoreAsync(profile, appId, rows[0].FolderId, provider, storeId, token).ConfigureAwait(false);
        return current.IsSuccess && current.Value != rows[0]
            ? Failure<FilesWorkspaceDirectoryBinding>(FilesErrorCode.RevisionConflict, "The original mapping changed during observation.", profile)
            : current;
    }

    /// <summary>Insert one original app mapping, or acknowledge the exact existing mapping.
    /// Unlike compatibility registration this never replaces another mapping. The existing
    /// metadata transaction and final setup guard own publication; no separate registry exists.</summary>
    public async Task<FilesResult<FilesWorkspaceDirectoryBinding>> RegisterOriginalAppFolderSetupAsync(
        FilesWorkspaceDirectoryBinding candidate, DurableDriveProvider originalProvider, Guid expectedStoreId,
        FilesCommitAuthorityGuard originalAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(candidate); ArgumentNullException.ThrowIfNull(originalProvider);
        ArgumentNullException.ThrowIfNull(originalAuthority);
        var profile = candidate.ProfileId;
        FilesResult<FilesWorkspaceDirectoryBinding> Error(FilesErrorCode code, string message) =>
            Failure<FilesWorkspaceDirectoryBinding>(code, message, profile ?? Guid.Empty);
        if (candidate.AccountId != Guid.Empty || profile is null || profile == Guid.Empty ||
            candidate.FolderId.Value == Guid.Empty || expectedStoreId == Guid.Empty || string.IsNullOrWhiteSpace(candidate.OwningAppId) ||
            !ReferenceEquals(_profileProviders?.Invoke(profile.Value), originalProvider) || candidate.LocationId != originalProvider.Location.Id ||
            originalAuthority.ActorId != OwnerId(Guid.Empty, profile) || !Path.IsPathFullyQualified(candidate.DirectoryPath) ||
            !FilesPhysicalDirectory.IsDirectDirectory(candidate.DirectoryPath))
            return Error(FilesErrorCode.PermissionDenied, "Retain the original profile, provider, physical directory and setup guard.");
        var folder = await originalProvider.GetForOriginalStoreAsync(expectedStoreId, candidate.FolderId, token).ConfigureAwait(false);
        if (!folder.IsSuccess || folder.Value is not { Kind: HostedItemKind.Folder, ParentId: null } current ||
            current.LocationId != candidate.LocationId || current.OwnerPrincipalId != originalAuthority.ActorId)
            return Error(FilesErrorCode.PermissionDenied, "The original root app folder is unavailable or changed.");
        var observed = await _store.ReadExistingAsync(token).ConfigureAwait(false);
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(observed));
        try
        {
            await _store.UpdateAsync(state =>
            {
                if (!File.Exists(_originalExecutionStatePath) ||
                    !fingerprint.AsSpan().SequenceEqual(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state))))
                    throw new OriginalAppBindingConflictException("The original mapping store changed before setup publication.");
                var existing = state.Bindings.Where(value => value.AccountId == Guid.Empty && value.ProfileId == profile &&
                    value.OwningAppId == candidate.OwningAppId).Take(2).ToArray();
                if (existing.Length == 1 && existing[0] == candidate) return state;
                if (existing.Length != 0 || ConflictsWithStagedRoot(state, candidate.FolderId, candidate.OwningAppId, candidate.DirectoryPath) ||
                    state.Bindings.Any(value => value.FolderId == candidate.FolderId ||
                    string.Equals(value.DirectoryPath, candidate.DirectoryPath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                    throw new OriginalAppBindingConflictException("A different app, folder or physical mapping already occupies this setup destination.");
                return state with { Bindings = [.. state.Bindings, candidate] };
            }, async ct =>
            {
                if (!File.Exists(_originalExecutionStatePath) || !ReferenceEquals(_profileProviders?.Invoke(profile.Value), originalProvider) ||
                    !FilesPhysicalDirectory.IsDirectDirectory(candidate.DirectoryPath))
                    throw new OriginalAppBindingConflictException("The original mapping source or directory changed.");
                await originalAuthority.ValidateAsync(ct).ConfigureAwait(false);
                if (!File.Exists(_originalExecutionStatePath) || !ReferenceEquals(_profileProviders?.Invoke(profile.Value), originalProvider) ||
                    !FilesPhysicalDirectory.IsDirectDirectory(candidate.DirectoryPath))
                    throw new OriginalAppBindingConflictException("The original mapping source or directory changed during final authority observation.");
            }, token).ConfigureAwait(false);
        }
        catch (OriginalAppBindingConflictException error) { return Error(FilesErrorCode.RevisionConflict, error.Message); }
        catch (FilesCommitAuthorityChangedException error) { return Error(FilesErrorCode.PermissionDenied, error.Message); }
        return FilesResult<FilesWorkspaceDirectoryBinding>.Success(candidate);
    }

    private sealed class OriginalAppBindingConflictException(string message) : InvalidOperationException(message);
}
