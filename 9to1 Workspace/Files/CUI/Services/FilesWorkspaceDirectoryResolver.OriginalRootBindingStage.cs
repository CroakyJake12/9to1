using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace HavenOS.Files;

/// <summary>Inert metadata in the actual mapping envelope. This is deliberately not
/// a FilesWorkspaceDirectoryBinding and cannot resolve a path or receive project READ.</summary>
public sealed record RootOnlyStagedDirectoryBinding(Guid SetupId, Guid BindingStepId, Guid ProjectId, Guid ProfileId,
    Guid StoreId, FilesLocationId Location, HostedItemId Folder, FilesRevisionId FolderRevision,
    FilesOperationId OriginalFolderOperation, string CanonicalRoot, string NativeRootAlgorithm, string NativeRootSha256)
{
    internal string AppId => "dev.project." + ProjectId.ToString("N");
}

public sealed partial class FilesWorkspaceDirectoryResolver
{
    internal sealed class OriginalRootBindingStageOutcome(RootOnlyStagedDirectoryBinding row)
    {
        internal RootOnlyStagedDirectoryBinding Row { get; } = row;
    }

    private readonly ConditionalWeakTable<OriginalRootBindingStageOutcome, Task<BindingState>> _originalRootBindingStages = new();

    private static bool ConflictsWithStagedRoot(BindingState state, HostedItemId folder, string app, string directory) =>
        (state.RootOnlyStagedBindings ?? []).Any(row => row.Folder == folder || row.AppId == app ||
            string.Equals(row.CanonicalRoot, directory, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    // Deliberately internal. This is the owner-side actual durable CAS, not a
    // grant factory or callable registration route. A future production owner must
    // separately supply its admitted native bind operation and held Home step.
    internal async Task<OriginalRootBindingStageOutcome> StageOriginalRootBindingAsync(RootOnlyStagedDirectoryBinding candidate,
        DurableDriveProvider originalProvider, DurableDriveProvider.OriginalFolderBindingPin originalFolder,
        FilesCommitAuthorityGuard separatelyHeldBindingAuthority, Func<bool> isOriginalRootCurrent,
        Action<Action> originalScope, Action<Task> retainOriginalTask, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(originalFolder);
        ArgumentNullException.ThrowIfNull(separatelyHeldBindingAuthority);
        ArgumentNullException.ThrowIfNull(isOriginalRootCurrent);
        if (candidate.SetupId == Guid.Empty || candidate.BindingStepId == Guid.Empty || candidate.ProjectId == Guid.Empty ||
            candidate.ProfileId == Guid.Empty || candidate.StoreId == Guid.Empty || candidate.Folder.Value == Guid.Empty ||
            candidate.FolderRevision.Value == Guid.Empty || candidate.OriginalFolderOperation.Value == Guid.Empty ||
            candidate.BindingStepId == candidate.OriginalFolderOperation.Value || candidate.Location != originalProvider.Location.Id ||
            candidate.NativeRootAlgorithm != "linux-statx-birth-v1" ||
            candidate.NativeRootSha256 is not { Length: 64 } || !candidate.NativeRootSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            string.IsNullOrWhiteSpace(candidate.CanonicalRoot) || !Path.IsPathFullyQualified(candidate.CanonicalRoot) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.CanonicalRoot)) != candidate.CanonicalRoot ||
            separatelyHeldBindingAuthority.ActorId != OwnerId(Guid.Empty, candidate.ProfileId))
            throw new UnauthorizedAccessException("The original root binding has no exact owner, planned step, folder or native identity.");

        await DemandCurrentAsync(token).ConfigureAwait(false);
        var before = await FilesOriginalDeveloperTaskSource.ObserveAsync(() => _store.ReadExistingAsync(token),
            originalScope, retainOriginalTask).ConfigureAwait(false);
        var beforeFingerprint = Fingerprint(before);
        Task<BindingState>? raw = null;
        var after = await FilesOriginalDeveloperTaskSource.ObserveAsync(() => raw = _store.UpdateExistingWithinOriginalSourceAsync(
            (state, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (!CryptographicOperations.FixedTimeEquals(beforeFingerprint, Fingerprint(state)))
                    throw new InvalidDataException("The exact Files mapping preimage changed; no staged binding was written.");
                var staged = state.RootOnlyStagedBindings ?? [];
                if (staged.Count >= 128 || staged.Any(row => row.SetupId == candidate.SetupId || row.BindingStepId == candidate.BindingStepId) ||
                    ConflictsWithStagedRoot(state, candidate.Folder, candidate.AppId, candidate.CanonicalRoot) ||
                    state.Bindings.Any(row => row.FolderId == candidate.Folder || row.OwningAppId == candidate.AppId ||
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(row.DirectoryPath)) == candidate.CanonicalRoot))
                    throw new InvalidDataException("A previous or conflicting Files binding owns these exact identifiers; inspect without replay.");
                return Task.FromResult(state with { RootOnlyStagedBindings = [.. staged, candidate] });
            }, DemandCurrentAsync, originalScope, retainOriginalTask, token), originalScope, retainOriginalTask).ConfigureAwait(false);
        var resulting = (after.RootOnlyStagedBindings ?? []).SingleOrDefault(row => row.SetupId == candidate.SetupId);
        if (resulting != candidate || !after.Bindings.SequenceEqual(before.Bindings))
            throw new InvalidDataException("The originating mapping commit did not retain just the exact staged binding.");
        var outcome = new OriginalRootBindingStageOutcome(candidate);
        _originalRootBindingStages.Add(outcome, raw!);
        return outcome;

        async ValueTask DemandCurrentAsync(CancellationToken ct)
        {
            CheckRootFolder();
            await separatelyHeldBindingAuthority.ValidateAsync(ct).ConfigureAwait(false);
            CheckRootFolder();
            ct.ThrowIfCancellationRequested();
        }

        void CheckRootFolder()
        {
            if (!ReferenceEquals(_profileProviders?.Invoke(candidate.ProfileId), originalProvider) ||
                !originalFolder.IsHeldForStore(originalProvider, candidate.StoreId, candidate.OriginalFolderOperation,
                    candidate.Folder, candidate.FolderRevision) || !isOriginalRootCurrent())
                throw new UnauthorizedAccessException("The original native root or exact held committed folder diverged.");
        }
    }

    internal async Task VerifyOriginalRootBindingStageAsync(OriginalRootBindingStageOutcome outcome,
        Action<Action> originalScope, Action<Task> retainOriginalTask, CancellationToken token)
    {
        if (!_originalRootBindingStages.TryGetValue(outcome, out var actual) || !actual.IsCompletedSuccessfully)
            throw new UnauthorizedAccessException("The actual Files owner did not issue this exact staged outcome.");
        var state = await FilesOriginalDeveloperTaskSource.ObserveAsync(() => _store.ReadExistingAsync(token),
            originalScope, retainOriginalTask).ConfigureAwait(false);
        FilesOriginalDeveloperTaskSource.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            var row = outcome.Row;
            if ((state.RootOnlyStagedBindings ?? []).SingleOrDefault(value => value.SetupId == row.SetupId) != row ||
                state.Bindings.Any(value => value.FolderId == row.Folder || value.OwningAppId == row.AppId))
                throw new InvalidDataException("The staged Files binding was lost, changed or published through another owner.");
        }, originalScope);
    }

    internal Task CloseAndDrainOriginalRootBindingUpdatesAsync() => _store.CloseOriginalUpdatesAndDrainAsync();

    private static byte[] Fingerprint(BindingState state) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state));
}
