using System.Collections.Frozen;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.Core;

namespace HavenOS.Files.NativeHost;

/// <summary>Descriptive recovery evidence only. These values do not authorize another
/// setup step or substitute for the actual canonical folder/binding/configuration.</summary>
public sealed record FilesFlowFolderSetupEvidence(Guid StoreId, string OriginalRoot,
    HostedItemId? FolderId, FilesOperationId? CreateOperationId, string? PhysicalDirectory,
    bool DirectoryAcquired, bool FolderAcknowledged, bool BindingAcknowledged, bool ConfigurationAcknowledged);

public sealed partial class NativeFilesWorkspaceService
{
    /// <summary>Add Flow to an already configured original Files workspace. Physical creation,
    /// canonical folder publication, binding registration and Home configuration are separate
    /// effects, each retained and checked. A failed step is never treated as an atomic rollback.
    /// Only an actual existing canonical binding permits partial completion on a later call.
    /// An original caller may also bind publication to its own lifetime. Already acquired
    /// tasks and directory custody are still joined when that lifetime is withdrawn.</summary>
    public async Task<NativeFilesWorkspace> EnsureFlowFolderAsync(NativeFilesWorkspace expected,
        HomeResourceStoreOwnershipAuthority ownership, CancellationToken cancellationToken,
        Action<Action>? originalSource = null, Action<Task>? retainOriginalTask = null,
        Func<bool>? originalLifetime = null)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(ownership);
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        var originals = new CloudflareOriginalTaskLedger(); originals.BindOriginalOwner(this);
        originals.BindOriginalCallerCallback(originalSource ?? (body => body()));
        void Retain(Task actual) { originals.Track(actual); retainOriginalTask?.Invoke(actual); }
        void Source(Action body) => originals.Invoke(() => { body(); return true; });
        bool IsOriginalAlive() => !cancellationToken.IsCancellationRequested &&
            (originalLifetime?.Invoke() ?? true) && !cancellationToken.IsCancellationRequested;
        FilesOriginalArtifactDirectory? physical = null;
        FilesWorkspaceDirectoryResolver.FilesOriginalBindingCommitLease? bindingLease = null;
        NativeFilesWorkspace? ready = null; Exception? failure = null; bool gateHeld = false;
        var evidence = new FilesFlowFolderSetupEvidence(expected.Configuration.StoreId, expected.Configuration.RootDirectory,
            null, null, null, false, false, false, false);
        try
        {
            await originals.CaptureOriginalAcquisitionAsync(() => WaitGateAsync(), _ => { }).ConfigureAwait(false);
            if (!IsOriginalReadComposition(profiles, ownership) || home is not FileHomeCoreStateStore actualHome ||
                !Guid.TryParse(expected.Actor.ProfileId, out var profile))
                throw new UnauthorizedAccessException("The actual original Home/Files setup composition is unavailable.");
            var configured = await originals.CaptureOriginalAcquisitionAsync(() => GetConfiguredAsync(expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
            if (configured is null || configured.Actor != expected.Actor || !ReferenceEquals(configured.Provider, expected.Provider) ||
                !ReferenceEquals(configured.Directories, expected.Directories) ||
                JsonSerializer.Serialize(configured.Configuration) != JsonSerializer.Serialize(expected.Configuration))
                throw new UnauthorizedAccessException("The original Files setup source changed.");
            var record = await originals.CaptureOriginalAcquisitionAsync(() => ReadConfigurationRecordAsync(expected.Actor.ProfileId, cancellationToken), _ => { }).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The existing Files configuration is unavailable.");
            var configurationCurrent = await originals.CaptureOriginalAcquisitionAsync(() => CaptureOriginalReadConfigurationCheckAsync(expected, cancellationToken), _ => { }).ConfigureAwait(false);
            var receipt = await originals.CaptureOriginalAcquisitionAsync(() => ownership.GetVerifiedAsync("files",
                expected.Configuration.StoreId.ToString("D"), cancellationToken), _ => { }).ConfigureAwait(false);
            if (receipt?.Receipt is null || receipt.ProfileId != expected.Actor.ProfileId)
                throw new UnauthorizedAccessException("The original Files ownership receipt is unavailable.");
            async ValueTask<bool> Current(CancellationToken token)
            {
                if (!IsOriginalAlive() || await profiles.GetCurrentAsync(token).ConfigureAwait(false) != expected.Actor ||
                    !await configurationCurrent(token).ConfigureAwait(false) ||
                    !await ownership.IsCurrentAsync(receipt, expected.Actor, token).ConfigureAwait(false)) return false;
                if (!await configurationCurrent(token).ConfigureAwait(false) || !IsOriginalAlive()) return false;
                // The final Home read above awaits. The retained physical observation must
                // follow it, so that wait cannot lend a stale directory to metadata publication.
                physical?.DemandUnchanged();
                return true;
            }
            async Task RequireCurrent()
            {
                if (!await originals.CaptureOriginalAcquisitionAsync(() => Current(cancellationToken), _ => { }).ConfigureAwait(false))
                    throw new UnauthorizedAccessException("The original Files setup actor, ownership or configuration changed.");
            }
            await RequireCurrent().ConfigureAwait(false);
            if (expected.Configuration.AppFolders.TryGetValue("flow", out var already))
            {
                var existing = await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.ResolveProfileForOriginalStoreAsync(
                    profile, "flow", already, expected.Provider, expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                if (!existing.IsSuccess) throw new UnauthorizedAccessException(existing.Error!.Message);
                await RequireCurrent().ConfigureAwait(false);
                ready = expected;
            }
            else
            {
                var parentPaths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                foreach (var pair in expected.Configuration.AppFolders)
                {
                    var existing = await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.ResolveProfileForOriginalStoreAsync(
                        profile, pair.Key, pair.Value, expected.Provider, expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                    if (!existing.IsSuccess) throw new UnauthorizedAccessException(existing.Error!.Message);
                    var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(existing.Value!.DirectoryPath));
                    if (parent is null) throw new InvalidDataException("The configured app directory has no original parent.");
                    parentPaths.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)));
                    await RequireCurrent().ConfigureAwait(false);
                }
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected.Configuration.RootDirectory));
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (parentPaths.Count != 1 || !parentPaths.Any(parent => parent.Equals(root, comparison) || parent.Equals(Path.Combine(root, "Apps"), comparison)))
                    throw new InvalidOperationException("The original app directories need an explicit Files recovery choice before adding Flow.");
                var originalParent = parentPaths.Single();
                var bound = await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.ObserveOriginalAppFolderSetupAsync(
                    profile, "flow", expected.Provider, expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                FilesWorkspaceDirectoryBinding mapping;
                HostedItemMetadata canonical;
                if (bound.IsSuccess)
                {
                    // A proven registered partial may finish only its missing configuration.
                    // The present directory custody is newly observed, not a cross-process inode receipt.
                    mapping = bound.Value!;
                    if (!string.Equals(mapping.DirectoryPath, Path.Combine(originalParent, "Flow"), comparison))
                        throw new InvalidOperationException("The retained Flow registration has a different physical destination; recover it explicitly.");
                    var observed = await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.GetForOriginalStoreAsync(
                        expected.Configuration.StoreId, mapping.FolderId, cancellationToken), _ => { }).ConfigureAwait(false);
                    canonical = RequireFolder(observed, mapping.FolderId);
                    if (canonical.Name != "Flow") throw new InvalidOperationException("The retained Flow setup folder changed; preserve its registration for recovery.");
                    evidence = evidence with { FolderId = mapping.FolderId, PhysicalDirectory = mapping.DirectoryPath,
                        FolderAcknowledged = true, BindingAcknowledged = true };
                    await originals.CaptureOriginalAcquisitionAsync(() => FilesOriginalArtifactFile.OpenDirectoryAsync(originalParent, "Flow", cancellationToken),
                        value => { physical = value; evidence = evidence with { DirectoryAcquired = true }; }).ConfigureAwait(false);
                }
                else
                {
                    if (bound.Error?.Code != FilesErrorCode.ItemNotFound)
                        throw new InvalidOperationException(bound.Error!.Message);
                    var occupied = await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.GetOriginalRootAppFolderSlotAsync(
                        expected.Configuration.StoreId, "Flow", cancellationToken), _ => { }).ConfigureAwait(false);
                    if (occupied.IsSuccess || occupied.Error?.Code != FilesErrorCode.ItemNotFound)
                        throw new InvalidOperationException("A canonical Flow folder exists without its original physical binding. Preserve it for Files recovery.");
                    var store = await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.GetStoreEvidenceAsync(
                        expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                    var id = HostedItemId.New(); var operationId = new FilesOperationId(Guid.NewGuid()); var now = DateTimeOffset.UtcNow;
                    evidence = evidence with { FolderId = id, CreateOperationId = operationId, PhysicalDirectory = Path.Combine(originalParent, "Flow") };
                    await originals.CaptureOriginalAcquisitionAsync(() => FilesOriginalArtifactFile.CreateDirectoryAsync(originalParent, "Flow", cancellationToken),
                        value => { physical = value; evidence = evidence with { DirectoryAcquired = true }; }).ConfigureAwait(false);
                    await RequireCurrent().ConfigureAwait(false);
                    var operation = new FilesOperation(operationId, expected.Actor.ActorId, id, null, null, "CreateFolder", null, null,
                        FilesOperationState.Pending, now, now, null, null);
                    var guard = new FilesCommitAuthorityGuard(expected.Actor.ActorId, Current);
                    var created = await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.CreateOriginalAppFolderAsync(
                        operation, "Flow", expected.Configuration.StoreId, store.Revision, guard, cancellationToken),
                        value => { if (value.IsSuccess) evidence = evidence with { FolderAcknowledged = true }; }).ConfigureAwait(false);
                    if (!created.IsSuccess) throw new InvalidOperationException(created.Error!.Message);
                    await RequireCurrent().ConfigureAwait(false);
                    canonical = RequireFolder(await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.GetForOriginalStoreAsync(
                        expected.Configuration.StoreId, id, cancellationToken), _ => { }).ConfigureAwait(false), id);
                    mapping = new(Guid.Empty, id, expected.Configuration.LocationId, physical!.DirectoryPath, "flow", now, profile);
                    var registered = await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.RegisterOriginalAppFolderSetupAsync(
                        mapping, expected.Provider, expected.Configuration.StoreId, guard, cancellationToken),
                        value => { if (value.IsSuccess) evidence = evidence with { BindingAcknowledged = true }; }).ConfigureAwait(false);
                    if (!registered.IsSuccess || registered.Value != mapping)
                        throw new InvalidOperationException(registered.Error?.Message ?? "The original Flow binding acknowledgement differs from its captured identity.");
                }
                await RequireCurrent().ConfigureAwait(false);
                var checkedMapping = await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.ResolveProfileForOriginalStoreAsync(
                    profile, "flow", mapping.FolderId, expected.Provider, expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                if (!checkedMapping.IsSuccess || checkedMapping.Value != mapping ||
                    RequireFolder(await originals.CaptureOriginalAcquisitionAsync(() => expected.Provider.GetForOriginalStoreAsync(
                        expected.Configuration.StoreId, mapping.FolderId, cancellationToken), _ => { }).ConfigureAwait(false), mapping.FolderId) != canonical)
                    throw new UnauthorizedAccessException("The actual Flow folder or mapping changed before configuration publication.");
                await originals.CaptureOriginalAcquisitionAsync(() => expected.Directories.AcquireOriginalBindingCommitLeaseAsync(mapping,
                    expected.Provider, cancellationToken), value => bindingLease = value).ConfigureAwait(false);
                if (bindingLease is null) throw new UnauthorizedAccessException("The actual Flow binding could not be retained.");
                bool PhysicalCurrent()
                {
                    if (!IsOriginalAlive() || !bindingLease.IsHeld) return false;
                    physical!.DemandUnchanged(); return true;
                }
                var finalGuard = await originals.CaptureOriginalAcquisitionAsync(() => HomeOriginalStoreConfigurationCommitGuard.CaptureAsync(
                    actualHome, profiles, ownership, "files", expected.Configuration.StoreId.ToString("D"), expected.Actor,
                    record.Record, PhysicalCurrent, Source, Retain, cancellationToken), _ => { }).ConfigureAwait(false);
                var folders = expected.Configuration.AppFolders.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                folders.Add("flow", mapping.FolderId);
                var next = expected.Configuration with { AppFolders = folders.ToFrozenDictionary(StringComparer.Ordinal) };
                var written = await originals.CaptureOriginalAcquisitionAsync(() => home.WriteGuardedAsync(
                    record.Record with { Revision = record.Record.Revision + 1, Payload = JsonSerializer.SerializeToElement(next) },
                    record.Record.Revision, expected.Actor, finalGuard, cancellationToken),
                    value => { if (value.IsSuccess) evidence = evidence with { ConfigurationAcknowledged = true }; }).ConfigureAwait(false);
                if (!written.IsSuccess) throw new InvalidOperationException(written.Failure?.Message ?? "The original Flow configuration was not acknowledged.");
                // The old fingerprint must now differ. Reacquire the actual new configured owner;
                // never return the transient setup tuple or accept a replacement store/profile.
                ready = await originals.CaptureOriginalAcquisitionAsync(() => GetConfiguredAsync(expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                if (ready is null || ready.Actor != expected.Actor || JsonSerializer.Serialize(ready.Configuration) != JsonSerializer.Serialize(next) ||
                    !await originals.CaptureOriginalAcquisitionAsync(() => ownership.IsCurrentAsync(receipt, expected.Actor, cancellationToken), _ => { }).ConfigureAwait(false))
                    throw new UnauthorizedAccessException("The acknowledged Flow setup requires recovery before it can be published.");
                physical!.DemandUnchanged();
                var finalFolder = RequireFolder(await originals.CaptureOriginalAcquisitionAsync(() => ready.Provider.GetForOriginalStoreAsync(
                    expected.Configuration.StoreId, mapping.FolderId, cancellationToken), _ => { }).ConfigureAwait(false), mapping.FolderId);
                if (finalFolder != canonical)
                    throw new UnauthorizedAccessException("The acknowledged Flow folder changed before readiness.");
                var finalWorkspace = await originals.CaptureOriginalAcquisitionAsync(() => GetConfiguredAsync(
                    expected.Configuration.StoreId, cancellationToken), _ => { }).ConfigureAwait(false);
                if (finalWorkspace is null || finalWorkspace.Actor != expected.Actor ||
                    !ReferenceEquals(finalWorkspace.Provider, ready.Provider) || !ReferenceEquals(finalWorkspace.Directories, ready.Directories) ||
                    JsonSerializer.Serialize(finalWorkspace.Configuration) != JsonSerializer.Serialize(next) ||
                    await originals.CaptureOriginalAcquisitionAsync(() => profiles.GetCurrentAsync(cancellationToken), _ => { }).ConfigureAwait(false) != expected.Actor)
                    throw new UnauthorizedAccessException("The acknowledged Flow folder or actor changed before readiness.");
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOriginalAlive()) throw new UnauthorizedAccessException("The original Flow setup caller retired before readiness.");
                physical.DemandUnchanged();
                if (!bindingLease.IsHeld) throw new UnauthorizedAccessException("The actual Flow registration retired before readiness.");
                ready = finalWorkspace;
            }
        }
        catch (Exception error) { failure = error; originals.Retain(error); }
        if (bindingLease is not null) await Close(bindingLease.DisposeAsync).ConfigureAwait(false);
        if (physical is not null) await Close(physical.DisposeAsync).ConfigureAwait(false);
        if (gateHeld) _setupGate.Release();
        await originals.ObserveAllOriginalTasksAsync().ConfigureAwait(false);
        // Actual close receipts may suspend after the readiness observation. Do not
        // publish that earlier observation into a caller that retired during cleanup.
        // Physical custody is now closed; only the original pure lifetime is checked here.
        try
        {
            if (ready is not null && !IsOriginalAlive())
                throw new UnauthorizedAccessException("The original Flow setup caller retired while its actual sources were closing.");
        }
        catch (Exception error) { originals.Retain(error); failure ??= error; }
        if (failure is not null || originals.OriginalErrors.Count != 0)
        {
            var causes = originals.OriginalErrors.ToList();
            if (failure is not null && !causes.Any(cause => ReferenceEquals(cause, failure))) causes.Add(failure);
            failure = causes.Count == 1 ? causes[0] : new AggregateException(
                "Original Flow setup sources failed; all acquired tasks and physical custody were joined.", causes);
            failure.Data[nameof(FilesFlowFolderSetupEvidence)] = evidence;
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return ready ?? throw new InvalidOperationException("Flow setup produced no verified original workspace.");

        HostedItemMetadata RequireFolder(FilesResult<HostedItemMetadata> observed, HostedItemId id) =>
            observed.IsSuccess && observed.Value is { Kind: HostedItemKind.Folder, ParentId: null, CurrentRevisionId: { } } folder &&
            folder.Id == id && folder.LocationId == expected.Configuration.LocationId && folder.OwnerPrincipalId == expected.Actor.ActorId
                ? folder : throw new UnauthorizedAccessException("The original canonical Flow setup folder changed.");
        async Task<bool> WaitGateAsync()
        { await _setupGate.WaitAsync(cancellationToken).ConfigureAwait(false); gateHeld = true; return true; }
        async Task Close(Func<ValueTask> close)
        {
            Task? actual = null;
            try { actual = close().AsTask(); _ = originals.Track(actual); await originals.AwaitAsync(actual).ConfigureAwait(false); }
            catch (Exception error) { originals.Capture(actual, error); failure = failure is null ? error : new AggregateException(failure, error); }
        }
    }
}
