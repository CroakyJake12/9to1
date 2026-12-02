using System.Security.Cryptography;
using System.Text;

namespace HavenOS.Files.CUI.Tests;

// Actual persisted provider controls. The fixture guard supplies component admission only;
// this does not issue a Home claim, materialize an app document or enable a Flow route.
internal static class OriginalArtifactSnapshotTests
{
    public static async Task RunAllAsync()
    {
        await CreateAndRestartReopenTheSameIndependentIdentities();
        await RenameAndMoveAdvanceOnlyTheMetadataCas();
        await ChangedContentRejectsTheOldCasAndReturnsTheNewContentProof();
        await MissingAndAmbiguousArtifactIdentitiesRequireRecovery();
        await InconsistentCurrentContentProofIsRefused();
        await MissingTrashedAndOrdinaryItemsCannotBecomeArtifacts();
        await ReplacedStoreAndForeignItemOwnersRefuseTheOriginalRead();
        await MissingStoreAndOriginalSidecarNeverInitialize();
        await ScopedReadRetainsActualSourcesAndUsesTheExistingOwnerDrain();
        await FailedSourcePublicationJoinsTheActualHeldRead(false);
        await FailedSourcePublicationJoinsTheActualHeldRead(true);
        await OmittedAndRepeatedCallbacksCannotPublishASnapshot();
        await CancellationAtProjectionPreservesTheActualSourceReceipt(false);
        await CancellationAtProjectionPreservesTheActualSourceReceipt(true);
    }

    private static async Task CreateAndRestartReopenTheSameIndependentIdentities() => await Fixture(async rig =>
    {
        var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
        var original = rig.Success(await rig.Read());
        Check.Equal(rig.FileId, original.Metadata.Id);
        Check.Equal(rig.Cas, original.Metadata.CurrentRevisionId);
        Check.Equal(rig.InitialContent.Id, original.Content.Revision.Id);
        Check.Equal(rig.OwnerRevision.ToString("N"), original.Content.Revision.OwningAppRevisionId);
        Check.Equal(rig.ArtifactId.ToString("N"), original.Artifact.ArtifactId);
        Check.Equal(rig.Relative, original.Content.ProviderContentReference);
        Check.Equal(Convert.ToHexString(SHA256.HashData(rig.Bytes)), original.Content.Revision.ContentHash);
        var retainedContent = await rig.Keep(File.ReadAllBytesAsync(rig.ContentPath));
        Check.True(rig.Bytes.SequenceEqual(retainedContent));
        var reopened = rig.Reopen();
        var afterRestart = rig.Success(await rig.Keep(reopened.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas)));
        Check.Equal(original, afterRestart);
        var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
        Check.True(before.SequenceEqual(after));
    });

    private static async Task RenameAndMoveAdvanceOnlyTheMetadataCas() => await Fixture(async rig =>
    {
        var content = rig.Success(await rig.Read()).Content;
        var beforeRename = rig.Cas;
        await rig.Mutate("Rename", "Renamed artifact.fixture");
        var renamed = rig.Success(await rig.Read());
        Check.False(beforeRename == rig.Cas);
        Check.Equal(rig.Cas, renamed.Metadata.CurrentRevisionId);
        Check.Equal("Renamed artifact.fixture", renamed.Metadata.Name);
        Check.Equal(renamed.Metadata.Name, renamed.Artifact.DisplayName);
        Check.Equal(content, renamed.Content);
        var stale = await rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, beforeRename));
        rig.Refused(stale, FilesErrorCode.RevisionConflict);
        // The existing strict API retains its own contract; this additive snapshot does not relax it.
        var strict = await rig.Keep(rig.Provider.GetCurrentArtifactContentForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas));
        Check.Equal(FilesErrorCode.InvalidState, strict.Error?.Code);

        var destination = await rig.CreateFolder("Moved artifacts");
        var beforeMove = rig.Cas;
        await rig.Mutate("Move", null, destination);
        var moved = rig.Success(await rig.Read());
        Check.False(beforeMove == rig.Cas);
        Check.Equal(rig.Cas, moved.Metadata.CurrentRevisionId);
        Check.Equal(destination, moved.Metadata.ParentId);
        Check.Equal(destination, moved.Artifact.ParentFolderId);
        Check.Equal(content, moved.Content);
        Check.True(File.Exists(rig.ContentPath));
        var reopened = rig.Reopen();
        Check.Equal(moved, rig.Success(await rig.Keep(reopened.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas))));
    });

    private static async Task ChangedContentRejectsTheOldCasAndReturnsTheNewContentProof() => await Fixture(async rig =>
    {
        await rig.Mutate("Rename", "Metadata revision.fixture");
        var oldCas = rig.Cas;
        var oldContent = rig.Success(await rig.Read()).Content;
        var ownerRevision = Guid.NewGuid();
        var bytes = Encoding.UTF8.GetBytes("A new immutable body — שלום 👋");
        var relative = Path.Combine(".9to1-artifacts", rig.FileId.ToString(), ownerRevision.ToString("N") + ".fixture");
        await rig.Keep(File.WriteAllBytesAsync(Path.Combine(rig.DirectoryPath, relative), bytes));
        var commit = new FilesOwningAppRevisionCommit(rig.FileId, Rig.App, ownerRevision.ToString("N"),
            rig.Actor, DateTimeOffset.UtcNow, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)),
            relative, oldCas);
        var saved = await rig.Keep(rig.Provider.CommitDurableRevisionAsync(commit, [], rig.StoreId, rig.Guard, CancellationToken.None));
        Check.True(saved.IsSuccess); rig.Cas = saved.Value!.Id;
        rig.Refused(await rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(rig.StoreId, rig.FileId, oldCas)),
            FilesErrorCode.RevisionConflict);
        var current = rig.Success(await rig.Read());
        Check.Equal(rig.Cas, current.Metadata.CurrentRevisionId);
        Check.Equal(saved.Value, current.Content.Revision);
        Check.Equal(oldCas, current.Content.Revision.ParentRevisionId);
        Check.Equal(ownerRevision.ToString("N"), current.Content.Revision.OwningAppRevisionId);
        Check.Equal(relative, current.Content.ProviderContentReference);
        Check.Equal(rig.ArtifactId.ToString("N"), current.Artifact.ArtifactId);
        Check.False(oldContent.Revision.Id == current.Content.Revision.Id);

        // Persist a stale content pointer beside the newer row to exercise recovery, not a fake provider.
        await rig.Rewrite(state => state with
        {
            Revisions = state.Revisions.Select(revision => revision with
                { IsCurrent = revision.Id == oldContent.Revision.Id }).ToArray()
        });
        var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
        rig.Refused(await rig.Read(), FilesErrorCode.IntegrityFailed);
        var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
        Check.True(before.SequenceEqual(after));
    });

    private static async Task MissingAndAmbiguousArtifactIdentitiesRequireRecovery()
    {
        Func<DurableDriveProvider.State, DurableDriveProvider.State>[] damage =
        [
            state => state with { Artifacts = [] },
            state => state with { Artifacts = [.. state.Artifacts, state.Artifacts.Single()] },
            state => state with { Artifacts = [.. state.Artifacts, state.Artifacts.Single() with { FileId = HostedItemId.New() }] },
            state => state with { Items = [.. state.Items, state.Items.Single(item => item.Metadata.Kind == HostedItemKind.Artifact)] },
            state => state with { Revisions = [] },
            state => state with { Revisions = [.. state.Revisions, state.Revisions.Single() with { Id = new(Guid.NewGuid()) }] }
        ];
        foreach (var change in damage) await Fixture(async rig =>
        {
            await rig.Rewrite(change);
            var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            rig.Refused(await rig.Read(), FilesErrorCode.InvalidState);
            var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            Check.True(before.SequenceEqual(after));
        });
    }

    private static async Task InconsistentCurrentContentProofIsRefused()
    {
        Func<DurableDriveProvider.State, DurableDriveProvider.State>[] damage =
        [
            state => state with { RevisionContentReferences = new Dictionary<string, string?>() },
            state => state with { RevisionContentReferences = new Dictionary<string, string?>
                { [state.Revisions.Single().Id.ToString()] = "../foreign.fixture" } },
            state => state with { Revisions = [state.Revisions.Single() with { OwningAppId = "another-owner" }] },
            state => state with { Revisions = [state.Revisions.Single() with { ActorId = "another-principal" }] },
            state => state with { Revisions = [state.Revisions.Single() with { OwningAppRevisionId = null }] },
            state => state with { Revisions = [state.Revisions.Single() with { SizeBytes = 1000 }] },
            state => state with { Revisions = [state.Revisions.Single() with { ContentHash = new string('0', 64) }] }
        ];
        foreach (var change in damage) await Fixture(async rig =>
        {
            await rig.Rewrite(change);
            var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            rig.Refused(await rig.Read(), FilesErrorCode.IntegrityFailed);
            var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            Check.True(before.SequenceEqual(after));
        });
    }

    private static async Task MissingTrashedAndOrdinaryItemsCannotBecomeArtifacts() => await Fixture(async rig =>
    {
        rig.Refused(await rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(rig.StoreId, HostedItemId.New(), rig.Cas)),
            FilesErrorCode.ItemNotFound);
        var folder = (await rig.Keep(rig.Provider.GetForOriginalStoreAsync(rig.StoreId, rig.Parent))).Value!;
        rig.Refused(await rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.Parent, folder.CurrentRevisionId!.Value)), FilesErrorCode.InvalidState);
        await rig.Mutate("Delete", null);
        rig.Refused(await rig.Read(), FilesErrorCode.ItemNotFound);
    });

    private static async Task ReplacedStoreAndForeignItemOwnersRefuseTheOriginalRead()
    {
        Func<DurableDriveProvider.State, DurableDriveProvider.State>[] changes =
        [
            state => state with { StoreId = Guid.NewGuid() },
            state => state with { StoreOwnerPrincipalId = "another-principal" },
            state => state with { StoreLocationId = new FilesLocationId(Guid.NewGuid()) },
            state => state with { Items = state.Items.Select(item => item.Metadata.Kind == HostedItemKind.Artifact
                ? item with { Metadata = item.Metadata with { OwnerPrincipalId = "another-principal" } } : item).ToArray() },
            state => state with { Items = state.Items.Select(item => item.Metadata.Kind == HostedItemKind.Artifact
                ? item with { Metadata = item.Metadata with { LocationId = new(Guid.NewGuid()) } } : item).ToArray() },
            state => state with { Items = state.Items.Select(item => item.Metadata.Kind == HostedItemKind.Artifact
                ? item with { Metadata = item.Metadata with { Scope = "organisation" } } : item).ToArray() }
        ];
        foreach (var change in changes) await Fixture(async rig =>
        {
            await rig.Rewrite(change);
            var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            var failure = await rig.Failure(rig.Read());
            Check.True(Leaves(failure).All(cause => cause is FilesOriginalStoreReadChangedException));
            rig.Expect(failure);
            var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            Check.True(before.SequenceEqual(after));
        });
    }

    private static async Task MissingStoreAndOriginalSidecarNeverInitialize()
    {
        foreach (var scoped in new[] { false, true }) await Fixture(async rig =>
        {
            var actual = rig.Keep(scoped
                ? rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(rig.StoreId, rig.FileId, rig.Cas,
                    CancellationToken.None, body => body(), rig.Retain)
                : rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(rig.StoreId, rig.FileId, rig.Cas));
            var failure = await rig.Failure(actual);
            Check.True(Leaves(failure).All(cause => cause is FileNotFoundException or DirectoryNotFoundException));
            rig.Expect(failure); Check.False(Directory.Exists(rig.DirectoryPath));
        }, initialize: false);
        await Fixture(async rig =>
        {
            File.Delete(rig.StatePath + ".lock");
            var before = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            var failure = await rig.Failure(rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                rig.StoreId, rig.FileId, rig.Cas, CancellationToken.None, body => body(), rig.Retain)));
            Check.True(Leaves(failure).All(cause => cause is FileNotFoundException));
            rig.Expect(failure);
            Check.False(File.Exists(rig.StatePath + ".lock"));
            var after = await rig.Keep(File.ReadAllBytesAsync(rig.StatePath));
            Check.True(before.SequenceEqual(after));
        });
    }

    private static async Task ScopedReadRetainsActualSourcesAndUsesTheExistingOwnerDrain() => await Fixture(async rig =>
    {
        var sources = new List<Task>();
        void Retain(Task actual) { rig.Retain(actual); lock (sources) sources.Add(actual); }
        var snapshot = rig.Success(await rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas, CancellationToken.None, body => body(), Retain)));
        Check.Equal(rig.Cas, snapshot.Metadata.CurrentRevisionId);
        Task[] retained; lock (sources) retained = sources.Distinct<Task>(ReferenceEqualityComparer.Instance).ToArray();
        Check.True(retained.Length > 1);
        foreach (var actual in retained) { await actual; Check.True(actual.IsCompletedSuccessfully); }
        var close = rig.Keep(rig.Provider.CloseOriginalArtifactReadsAndDrainAsync()); await close;
        Check.True(ReferenceEquals(close, rig.Provider.OriginalArtifactReadsClose));
        Check.True(ReferenceEquals(close, rig.Provider.CloseOriginalArtifactReadsAndDrainAsync()));
        Check.True(ReferenceEquals(close, rig.Provider.CloseOriginalAttachmentReadsAndDrainAsync()));
        // Retiring this cohort is not global store shutdown or loss of the persisted artifact.
        Check.Equal(snapshot, rig.Success(await rig.Read()));
    });

    private static async Task FailedSourcePublicationJoinsTheActualHeldRead(bool failEnrollment) => await Fixture(async rig =>
    {
        var entered = new TaskCompletionSource<DurableDriveProvider.State>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<DurableDriveProvider.State>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Release = () =>
        {
            if (entered.Task.IsCompletedSuccessfully) release.TrySetResult(entered.Task.Result);
            else release.TrySetCanceled();
        };
        var writer = rig.Keep(rig.Store.UpdateExistingWithinOriginalSourceAsync((state, _) =>
        {
            entered.TrySetResult(state); return release.Task;
        }, null, body => body(), rig.Retain, CancellationToken.None));
        if (!ReferenceEquals(await Task.WhenAny(entered.Task, writer), entered.Task)) await writer;
        await entered.Task;
        var expected = new IOException(failEnrollment ? "Actual returned source enrollment failed." : "Actual source scope failed after publication.");
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0; Task? firstSource = null; var duplicateSource = 0;
        void Scope(Action body)
        {
            var call = Interlocked.Increment(ref calls); body();
            if (call == 1 && !failEnrollment) { published.TrySetResult(); throw expected; }
        }
        void Retain(Task actual)
        {
            rig.Retain(actual);
            var first = Interlocked.CompareExchange(ref firstSource, actual, null) ?? actual;
            if (ReferenceEquals(first, actual) && Interlocked.Increment(ref duplicateSource) == 2 && failEnrollment)
            { published.TrySetResult(); throw expected; }
        }
        var read = rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas, CancellationToken.None, Scope, Retain));
        if (!ReferenceEquals(await Task.WhenAny(published.Task, read), published.Task)) await read;
        await published.Task;
        Check.True(firstSource is not null);
        Check.False(firstSource!.IsCompleted);
        Check.False(read.IsCompleted);
        var close = rig.Keep(rig.Provider.CloseOriginalArtifactReadsAndDrainAsync());
        Check.False(close.IsCompleted);
        rig.Release();
        var failure = await rig.Failure(read);
        Check.True(Leaves(failure).Any(cause => ReferenceEquals(cause, expected)));
        Check.True(Leaves(failure).All(cause => ReferenceEquals(cause, expected)));
        rig.Expect(failure);
        await firstSource; await close; await writer;
        Check.True(firstSource.IsCompletedSuccessfully);
        Check.Equal(rig.InitialContent.Id, rig.Success(await rig.Read()).Content.Revision.Id);
    });

    private static async Task OmittedAndRepeatedCallbacksCannotPublishASnapshot()
    {
        foreach (var repeat in new[] { false, true }) await Fixture(async rig =>
        {
            var sources = new List<Task>(); var refused = new List<Exception>();
            void Retain(Task actual) { rig.Retain(actual); lock (sources) sources.Add(actual); }
            void Scope(Action body)
            {
                if (!repeat) return;
                body();
                try { body(); }
                catch (Exception failure) { lock (refused) refused.AddRange(Leaves(failure)); }
            }
            var failure = await rig.Failure(rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                rig.StoreId, rig.FileId, rig.Cas, CancellationToken.None, Scope, Retain)));
            Check.True(Leaves(failure).All(cause => cause is InvalidOperationException));
            if (repeat)
            {
                Exception[] causes; lock (refused) causes = refused.ToArray();
                Check.True(causes.Length > 0);
                Check.True(Leaves(failure).All(cause => causes.Any(known => ReferenceEquals(cause, known))));
            }
            else lock (sources) Check.Equal(0, sources.Count);
            rig.Expect(failure);
        });
    }

    private static async Task CancellationAtProjectionPreservesTheActualSourceReceipt(bool afterCallback) => await Fixture(async rig =>
    {
        using var lifetime = new CancellationTokenSource();
        Task? original = null;
        void Retain(Task actual) { rig.Retain(actual); Interlocked.CompareExchange(ref original, actual, null); }
        void Scope(Action body)
        {
            var projection = original?.IsCompletedSuccessfully == true;
            if (projection && !afterCallback) lifetime.Cancel();
            body();
            if (projection && afterCallback) lifetime.Cancel();
        }
        var read = rig.Keep(rig.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            rig.StoreId, rig.FileId, rig.Cas, lifetime.Token, Scope, Retain));
        var failure = await rig.Failure(read);
        Check.True(original is { IsCompletedSuccessfully: true });
        Check.True(Leaves(failure).All(cause => cause is OperationCanceledException canceled && canceled.CancellationToken == lifetime.Token));
        Check.Equal(afterCallback, read.IsCanceled);
        Check.Equal(!afterCallback, read.IsFaulted);
        rig.Expect(failure);
        await original!;
        Check.Equal(rig.InitialContent.Id, rig.Success(await rig.Read()).Content.Revision.Id);
    });

    private sealed class Rig
    {
        internal const string App = "artifact-snapshot-fixture";
        internal readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "files-artifact-snapshot-" + Guid.NewGuid().ToString("N"));
        internal string StatePath => Path.Combine(DirectoryPath, "files.json");
        internal readonly string Actor = "local-profile:" + Guid.NewGuid().ToString("D");
        internal readonly FilesLocationId Location = new(Guid.NewGuid());
        internal Guid StoreId = Guid.NewGuid();
        internal readonly HostedItemId FileId = HostedItemId.New();
        internal readonly Guid ArtifactId = Guid.NewGuid();
        internal readonly Guid OwnerRevision = Guid.NewGuid();
        internal readonly byte[] Bytes = Encoding.UTF8.GetBytes("Original artifact bytes — こんにちは 👋");
        internal string Relative => Path.Combine(".9to1-artifacts", FileId.ToString(), OwnerRevision.ToString("N") + ".fixture");
        internal string ContentPath => Path.Combine(DirectoryPath, Relative);
        internal readonly DurableDriveProvider Provider;
        internal readonly VersionedJsonStateStore<DurableDriveProvider.State> Store;
        internal readonly List<DurableDriveProvider> Providers = [];
        private readonly List<Task> _sources = [];
        private readonly HashSet<Exception> _expected = new(ReferenceEqualityComparer.Instance);
        internal HostedItemId Parent;
        internal FilesRevisionId Cas = new(Guid.NewGuid());
        internal FilesRevision InitialContent = null!;
        internal Action? Release;
        internal FilesCommitAuthorityGuard Guard => new(Actor, _ => ValueTask.FromResult(true));
        internal Rig()
        {
            Provider = new(StatePath, Location, Actor); Providers.Add(Provider);
            Store = new(StatePath, 1, () => throw new InvalidOperationException("An existing snapshot cannot initialize this fixture."));
        }
        internal async Task Initialize()
        {
            Directory.CreateDirectory(DirectoryPath);
            Parent = await CreateFolder("Original artifacts");
            StoreId = (await Keep(Provider.GetStoreEvidenceAsync())).StoreId;
            var parent = (await Keep(Provider.GetForOriginalStoreAsync(StoreId, Parent))).Value!;
            Directory.CreateDirectory(Path.GetDirectoryName(ContentPath)!);
            await Keep(File.WriteAllBytesAsync(ContentPath, Bytes));
            var reference = new FilesArtifactReference(App, ArtifactId.ToString("N"), FileId, Parent, "FixtureArtifact", "Original.fixture");
            var commit = new FilesOwningAppRevisionCommit(FileId, App, OwnerRevision.ToString("N"), Actor, DateTimeOffset.UtcNow,
                Bytes.LongLength, Convert.ToHexString(SHA256.HashData(Bytes)), Relative, null);
            var created = await Keep(Provider.CommitCreatedArtifactAsync(reference, commit,
                [new(Parent, parent.CurrentRevisionId)], StoreId, Guard, CancellationToken.None));
            Check.True(created.IsSuccess); InitialContent = created.Value!; Cas = InitialContent.Id;
        }
        internal DurableDriveProvider Reopen()
        {
            var provider = new DurableDriveProvider(StatePath, Location, Actor); Providers.Add(provider); return provider;
        }
        internal async Task<HostedItemId> CreateFolder(string name)
        {
            var id = HostedItemId.New(); var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), Actor, id, null, null, "CreateFolder", null, null,
                FilesOperationState.Pending, now, now, null, null);
            Check.True((await Keep(Provider.MutateAsync(operation, name, CancellationToken.None))).IsSuccess); return id;
        }
        internal async Task Mutate(string kind, string? name, HostedItemId? destination = null)
        {
            var row = (await Keep(Provider.GetForOriginalStoreAsync(StoreId, FileId))).Value!;
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), Actor, FileId, row.ParentId, destination, kind, Cas, null,
                FilesOperationState.Pending, now, now, null, null);
            var result = await Keep(Provider.MutateAsync(operation, name, CancellationToken.None));
            Check.True(result.IsSuccess); Cas = result.Value!.ResultRevisionId!.Value;
        }
        internal Task<FilesResult<FilesArtifactSnapshot>> Read() =>
            Keep(Provider.GetArtifactSnapshotForOriginalStoreAsync(StoreId, FileId, Cas));
        internal async Task Rewrite(Func<DurableDriveProvider.State, DurableDriveProvider.State> change)
        { await Keep(Store.UpdateAsync(change)); }
        internal FilesArtifactSnapshot Success(FilesResult<FilesArtifactSnapshot> result)
        { Check.True(result.IsSuccess); return result.Value!; }
        internal void Refused(FilesResult<FilesArtifactSnapshot> result, FilesErrorCode code)
        { Check.False(result.IsSuccess); Check.Equal(code, result.Error?.Code); Check.True(result.Value is null); }
        internal void Retain(Task actual) { lock (_sources) _sources.Add(actual); }
        internal Task Keep(Task actual) { Retain(actual); return actual; }
        internal Task<T> Keep<T>(Task<T> actual) { Retain(actual); return actual; }
        internal async Task<Exception> Failure(Task actual)
        {
            try { await actual; } catch (Exception failure) { return actual.Exception ?? failure; }
            throw new InvalidOperationException("Expected the actual source task to remain failed.");
        }
        internal void Expect(Exception failure)
        { foreach (var cause in Leaves(failure)) _expected.Add(cause); }
        internal async Task Drain(List<Exception> failures)
        {
            try { Release?.Invoke(); } catch (Exception failure) { failures.Add(failure); }
            // Acquire every real owner drain before awaiting any one, even after a body failure.
            foreach (var provider in Providers)
                try { _ = Keep(provider.CloseOriginalArtifactReadsAndDrainAsync()); } catch (Exception failure) { failures.Add(failure); }
            try { _ = Keep(Store.CloseOriginalUpdatesAndDrainAsync()); } catch (Exception failure) { failures.Add(failure); }
            var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
            while (true)
            {
                Task[] batch; lock (_sources) batch = _sources.Where(actual => !joined.Contains(actual)).ToArray();
                if (batch.Length == 0) break;
                foreach (var actual in batch)
                {
                    if (!joined.Add(actual)) continue;
                    try { await actual; }
                    catch (Exception failure)
                    {
                        var original = actual.Exception ?? failure;
                        if (Leaves(original).Any(cause => !_expected.Contains(cause))) failures.Add(original);
                    }
                }
            }
            // Preserve failed-source fixtures as evidence, including expected source faults.
            if (failures.Count == 0 && _expected.Count == 0 && Directory.Exists(DirectoryPath))
                try { Directory.Delete(DirectoryPath, recursive: true); } catch (Exception failure) { failures.Add(failure); }
        }
    }
    private static async Task Fixture(Func<Rig, Task> body, bool initialize = true)
    {
        var rig = new Rig(); var failures = new List<Exception>();
        try { if (initialize) await rig.Initialize(); await body(rig); }
        catch (Exception failure) { failures.Add(failure); }
        finally { await rig.Drain(failures); }
        if (failures.Count != 0)
            throw new AggregateException("Artifact snapshot fixture body and all original source drains must settle; evidence retained at " + rig.DirectoryPath, failures);
    }
    // These fixtures introduce only known task/helper aggregate envelopes; empty foreign aggregates
    // remain opaque. Expected failures are recognized by exact original cause identity during drain.
    private static IEnumerable<Exception> Leaves(Exception failure) => failure is AggregateException { InnerExceptions.Count: > 0 } group
        ? group.InnerExceptions.SelectMany(Leaves) : [failure];
}
