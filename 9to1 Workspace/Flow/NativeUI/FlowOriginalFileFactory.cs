using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

/// <summary>Borrowed original Home/Files composition. This factory owns no second engine,
/// provider, profile, permission broker or storage directory.</summary>
public sealed class FlowOriginalFileFactory
{
    internal HomeNativeWindowsComposition Home { get; }
    internal NativeFilesWorkspaceService Files { get; }
    internal NativeFilesWorkspaceAuthority Authority { get; }
    internal FilesArtifactResourceResolver Resolver { get; }
    internal FlowHomeRunActionProvider Actions { get; }
    internal CancellationToken ProcessLifetime { get; }

    public FlowOriginalFileFactory(HomeNativeWindowsComposition home, NativeFilesWorkspaceService files,
        NativeFilesWorkspaceAuthority authority, FilesArtifactResourceResolver resolver,
        FlowHomeRunActionProvider actions, CancellationToken processLifetime)
    {
        ArgumentNullException.ThrowIfNull(home); ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(authority); ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(actions);
        if (!processLifetime.CanBeCanceled)
            throw new ArgumentException("The original host process lifetime is required.", nameof(processLifetime));
        if (!ReferenceEquals(home.Services.GetService(typeof(NativeFilesWorkspaceService)), files) ||
            !ReferenceEquals(home.Services.GetService(typeof(NativeFilesWorkspaceAuthority)), authority) ||
            !ReferenceEquals(home.Services.GetService(typeof(FilesArtifactResourceResolver)), resolver) ||
            !ReferenceEquals(home.Services.GetService(typeof(FlowHomeRunActionProvider)), actions) ||
            !ReferenceEquals(home.Services.GetService(typeof(IHomeProductivityEngine)), home.Productivity.Engine) ||
            !authority.IsBoundToOriginalComposition(files, home.Profiles, home.Ownership) || !actions.IsBoundToOriginal(home))
            throw new UnauthorizedAccessException("Flow requires the same original Home engine, Files owners and registered action provider.");
        Home = home; Files = files; Authority = authority; Resolver = resolver; Actions = actions; ProcessLifetime = processLifetime;
    }

    public Task<FlowOriginalFileSession> CreateDraftAsync(FlowArtifact draft, FlowArtifactByteBudget budget,
        CancellationToken presentationLifetime, Action<Action> originalSource, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return CreateCoreAsync(draft, null, null, null, budget, presentationLifetime, originalSource, token);
    }

    /// <summary>Creates an unsaved owner only in the caller's confirmed original Files
    /// workspace. The selection is captured before asynchronous admission or lazy Flow-folder
    /// setup; it supplies no permission and cannot redirect setup to a later current workspace.
    /// Actual setup may retain acknowledged partial effects if its original source changes.</summary>
    public Task<FlowOriginalFileSession> CreateDraftAsync(FlowArtifact draft, FlowArtifactByteBudget budget,
        NativeFilesWorkspace expectedWorkspace, CancellationToken presentationLifetime,
        Action<Action> originalSource, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var expected = CaptureExpectedWorkspace(expectedWorkspace);
        return CreateCoreAsync(draft, null, null, expected.Configuration.StoreId, budget,
            presentationLifetime, originalSource, token, expected);
    }

    private static NativeFilesWorkspace CaptureExpectedWorkspace(NativeFilesWorkspace expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(expected.Actor);
        ArgumentNullException.ThrowIfNull(expected.Configuration);
        ArgumentNullException.ThrowIfNull(expected.Provider);
        ArgumentNullException.ThrowIfNull(expected.Directories);
        ArgumentNullException.ThrowIfNull(expected.Materializations);
        ArgumentNullException.ThrowIfNull(expected.Configuration.AppFolders);
        // The public IReadOnlyDictionary may be backed by a caller-owned mutable map.
        // Preserve its enumeration order as well as values: the existing Files owner
        // compares the complete serialized configuration, so freezing by reordering is wrong.
        var folders = new Dictionary<string, HostedItemId>(StringComparer.Ordinal);
        foreach (var pair in expected.Configuration.AppFolders) folders.Add(pair.Key, pair.Value);
        return expected with
        {
            Configuration = expected.Configuration with
            {
                AppFolders = new ReadOnlyDictionary<string, HostedItemId>(folders)
            }
        };
    }

    public Task<FlowOriginalFileSession> OpenAsync(HostedItemId fileId, FilesRevisionId currentMetadataRevision, Guid storeId,
        FlowArtifactByteBudget budget, CancellationToken presentationLifetime, Action<Action> originalSource,
        CancellationToken token = default)
    {
        if (fileId.Value == Guid.Empty || currentMetadataRevision.Value == Guid.Empty || storeId == Guid.Empty)
            throw new ArgumentException("Open the exact original Files identity, store and current metadata revision.");
        return CreateCoreAsync(null, fileId, currentMetadataRevision, storeId, budget, presentationLifetime, originalSource, token);
    }

    private async Task<FlowOriginalFileSession> CreateCoreAsync(FlowArtifact? draft, HostedItemId? fileId,
        FilesRevisionId? currentRevision, Guid? storeId, FlowArtifactByteBudget budget,
        CancellationToken presentationLifetime, Action<Action> originalSource, CancellationToken token,
        NativeFilesWorkspace? expectedWorkspace = null)
    {
        ArgumentNullException.ThrowIfNull(budget); ArgumentNullException.ThrowIfNull(originalSource);
        if (!presentationLifetime.CanBeCanceled)
            throw new ArgumentException("Retain the original presentation lifetime.", nameof(presentationLifetime));
        var session = new FlowOriginalFileSession(this, budget, presentationLifetime, originalSource);
        try
        {
            await session.InitializeAsync(draft, fileId, currentRevision, storeId, token, expectedWorkspace).ConfigureAwait(false);
            return session;
        }
        catch (Exception primary)
        {
            try { await session.CloseAndDrainAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException("Flow initialization and actual cleanup failed.", primary, cleanup); }
            throw;
        }
    }

    internal async Task<NativeFilesWorkspace> CurrentAsync(Guid? storeId, CloudflareOriginalTaskLedger originals,
        Action<Action> source, CancellationToken token)
    {
        if (ProcessLifetime.IsCancellationRequested || Home.OriginalCloseTask is not null || Home.OriginalStartTask is not { } start)
            throw new UnauthorizedAccessException("The original Home process is not available.");
        await originals.AwaitAsync(start).ConfigureAwait(false);
        return await originals.CaptureOriginalAcquisitionAsync(() => Authority.GetOriginalArtifactWorkspaceAsync(
            storeId, source, task => originals.Track(task), token), _ => { }).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The actual original Files workspace is unavailable.");
    }

    internal async Task RequireCurrentAsync(NativeFilesWorkspace original, CloudflareOriginalTaskLedger originals,
        Action<Action> source, Func<bool> alive, CancellationToken token)
    {
        if (!alive()) throw new OperationCanceledException("The original Flow presentation retired.", token);
        var current = await CurrentAsync(original.Configuration.StoreId, originals, source, token).ConfigureAwait(false);
        if (current.Actor != original.Actor || !ReferenceEquals(current.Provider, original.Provider) ||
            !ReferenceEquals(current.Directories, original.Directories) || !ReferenceEquals(current.Materializations, original.Materializations) ||
            JsonSerializer.Serialize(current.Configuration) != JsonSerializer.Serialize(original.Configuration) || !alive())
            throw new UnauthorizedAccessException("The original Flow actor, workspace or configuration changed.");
    }

    internal async Task RequireReadAsync(NativeFilesWorkspace workspace, IOriginalCanonicalReadContext read,
        CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        if (!Home.Resources.IsIssuedOriginalReadOwnerBinding(workspace.Actor, read, "flow.file.open", read.OriginalScope,
                workspace.Provider, workspace.Directories, workspace.Configuration.StoreId) ||
            await originals.CaptureOriginalAcquisitionAsync(() => Home.Resources.AuthorizeOriginalReadForActorAsync(
                workspace.Actor, read, "flow.file.open", [read.OriginalScope], token), _ => { }).ConfigureAwait(false) != workspace.Actor)
            throw new UnauthorizedAccessException("The original Flow read is no longer authorised.");
    }

    internal static async Task<FilesWorkspaceDirectoryBinding> ResolveBindingAsync(NativeFilesWorkspace workspace,
        CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        if (!workspace.Configuration.AppFolders.TryGetValue("flow", out var folder) || !Guid.TryParse(workspace.Actor.ProfileId, out var profile))
            throw new UnauthorizedAccessException("Complete the original Files Flow-folder setup.");
        var observed = await originals.CaptureOriginalAcquisitionAsync(() => workspace.Directories.ResolveProfileForOriginalStoreAsync(
            profile, "flow", folder, workspace.Provider, workspace.Configuration.StoreId, token), _ => { }).ConfigureAwait(false);
        return observed.IsSuccess ? observed.Value! : throw new UnauthorizedAccessException(observed.Error!.Message);
    }

    internal async Task<FlowArtifact> ReadAsync(NativeFilesWorkspace workspace, FilesWorkspaceDirectoryBinding binding,
        IOriginalCanonicalReadContext read, FilesArtifactSnapshot snapshot, FlowArtifactByteBudget budget,
        CloudflareOriginalTaskLedger originals, Action<Action> source, Func<bool> alive, CancellationToken token)
    {
        FilesOriginalArtifactFile? physical = null; FlowArtifact? artifact = null; Exception? primary = null;
        try
        {
            await RequireReadAsync(workspace, read, originals, token).ConfigureAwait(false);
            if (snapshot.Content.Revision.SizeBytes is not { } size || size < 0 || size > budget.MaximumBytes)
                throw new InvalidDataException("The Flow source exceeds its mounting owner's processing budget: " + budget.Reason);
            var reference = snapshot.Content.ProviderContentReference
                ?? throw new InvalidDataException("The original Flow content reference is missing.");
            await originals.CaptureOriginalAcquisitionAsync(() => Task.FromResult(FilesOriginalArtifactFile.OpenRead(
                binding.DirectoryPath, reference)), value => physical = value).ConfigureAwait(false);
            var bytes = await originals.CaptureOriginalAcquisitionAsync(() => physical!.ReadAsync(size, token), _ => { }).ConfigureAwait(false);
            originals.Invoke(() => { physical!.DemandUnchanged(size); return true; });
            var expectedHash = snapshot.Content.Revision.ContentHash;
            if (expectedHash?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true) expectedHash = expectedHash[7..];
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The original Flow bytes do not match their Files content proof.");
            artifact = FlowArtifactCodec.Deserialize(bytes, budget);
            if (snapshot.Artifact.OwnerAppId != "flow" || snapshot.Artifact.ArtifactType != nameof(FilesArtifactType.Flow) ||
                !Guid.TryParse(snapshot.Artifact.ArtifactId, out var artifactId) || artifactId != artifact.ArtifactId ||
                !Guid.TryParse(snapshot.Content.Revision.OwningAppRevisionId, out var revision) || revision != artifact.RevisionId)
                throw new InvalidDataException("The native Flow identity differs from the canonical Files artifact.");
            await RequireCurrentAsync(workspace, originals, source, alive, token).ConfigureAwait(false);
            await RequireReadAsync(workspace, read, originals, token).ConfigureAwait(false);
            if (await ResolveBindingAsync(workspace, originals, token).ConfigureAwait(false) != binding)
                throw new UnauthorizedAccessException("The original Flow byte binding changed.");
            var final = await originals.CaptureOriginalAcquisitionAsync(() => workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                workspace.Configuration.StoreId, snapshot.Metadata.Id, snapshot.Metadata.CurrentRevisionId!.Value,
                token, source, task => originals.Track(task)), _ => { }).ConfigureAwait(false);
            if (!final.IsSuccess || final.Value != snapshot || !alive())
                throw new UnauthorizedAccessException("The original Flow source changed before publication.");
            await RequireCurrentAsync(workspace, originals, source, alive, token).ConfigureAwait(false);
            await RequireReadAsync(workspace, read, originals, token).ConfigureAwait(false);
            if (!alive()) throw new UnauthorizedAccessException("The original Flow presentation retired before publication.");
        }
        catch (Exception error) { primary = error; originals.Retain(error); }
        if (physical is not null)
            try { await FlowFilesArtifactBridge.CloseActualAsync(originals, physical.DisposeAsync).ConfigureAwait(false); }
            catch (Exception error) { primary = primary is null ? error : new AggregateException(primary, error); }
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
        // Cleanup can itself await. A successful physical read never lends its prior actor or
        // metadata revision to a presentation that changed while the actual handle was closing.
        await RequireCurrentAsync(workspace, originals, source, alive, token).ConfigureAwait(false);
        await RequireReadAsync(workspace, read, originals, token).ConfigureAwait(false);
        if (!alive()) throw new UnauthorizedAccessException("The original Flow presentation retired while closing its source.");
        return artifact ?? throw new InvalidDataException("The original Flow reader produced no artifact.");
    }
}
