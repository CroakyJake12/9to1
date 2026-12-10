using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Home.Core;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    // Explicit local composition only. This owner cannot construct a Home
    // commit entry or choose a destination/document supplied by the UI.
    public IOriginalRootWorkspaceStageOwner CreateOriginalRootWorkspaceStageOwner(
        Func<IDeveloperProjectOriginalWorkspaceMetadataStore> sameConfiguredDevStore,
        Func<IOriginalDeveloperRootFilesPublicationStages>? sameConfiguredFiles = null) =>
        new RootWorkspaceStageOwner(sameConfiguredDevStore, sameConfiguredFiles);

    private sealed class RootWorkspaceStageOwner(Func<IDeveloperProjectOriginalWorkspaceMetadataStore> configured,
        Func<IOriginalDeveloperRootFilesPublicationStages>? configuredFiles)
        : IOriginalRootWorkspaceStageOwner, IOriginalDeveloperRootPublicationStages
    {
        private readonly ConditionalWeakTable<Task<object>, OwnerInvocation> _issued = new();
        private readonly ConcurrentDictionary<Guid, (OwnerInvocation Invocation, OriginalRootWorkspaceNativeStage Native)> _publishable = new();
        private readonly ConditionalWeakTable<CombinedHold, DeveloperProjectSetupCheckpoint> _holds = new();

        private readonly ConditionalWeakTable<HomeOriginalRootWorkspaceCommitEntry, object> _attempted = new();
        private sealed record OwnerInvocation(HomeOriginalRootWorkspaceCommitEntry Home,
            DeveloperProjectSetupCheckpoint Admitted, Func<CancellationToken, Task> DemandFiles);

        public bool IsConfiguredOriginalWorkspaceStore(IDeveloperProjectOriginalWorkspaceMetadataStore store) =>
            OperatingSystem.IsLinux() && store is IDeveloperProjectOriginalRootWorkspaceDocumentStore &&
            ReferenceEquals(configured(), store);

        public Task<object> StageOriginalWorkspaceAsync(HomeOriginalRootWorkspaceCommitEntry home,
            DeveloperProjectSetupCheckpoint admitted, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
        {
            if (!_attempted.TryAdd(home, new object()))
                throw new UnauthorizedAccessException("The exact Home workspace writer entry already attempted its sole effect.");
            var invocation = new OwnerInvocation(home, admitted, demandCurrent);
            var actual = WriteAsync(invocation, token);
            _issued.Add(actual, invocation);
            return actual;
        }

        private async Task<object> WriteAsync(OwnerInvocation invocation, CancellationToken token)
        {
            await DemandAsync(invocation, token).ConfigureAwait(false);
            var store = (IDeveloperProjectOriginalRootWorkspaceDocumentStore)invocation.Home.Store;
            var bytes = store.EncodeAdmittedOriginalRootWorkspace(invocation.Admitted);
            return await StageOriginalRootWorkspaceLinuxAsync(store.OriginalWorkspaceMetadataAncestor,
                store.OriginalWorkspaceMetadataDirectory, invocation.Admitted.Intent.WorkspaceId, bytes,
                ct => DemandAsync(invocation, ct), token).ConfigureAwait(false);
        }

        public async Task<DeveloperProjectOriginalStepOutcomeObservation> VerifyOriginalWorkspaceAsync(
            HomeOriginalRootWorkspaceCommitEntry home, Task<object> actualTask, object actualResult, CancellationToken token)
        {
            if (!_issued.TryGetValue(actualTask, out var invocation) || !ReferenceEquals(invocation.Home, home) ||
                !actualTask.IsCompletedSuccessfully || !ReferenceEquals(actualTask.Result, actualResult) ||
                actualResult is not OriginalRootWorkspaceNativeStage native ||
                native.WorkspaceId != invocation.Admitted.Intent.WorkspaceId)
                throw new UnauthorizedAccessException("The same original native writer Task and immutable result are required.");
            await DemandAsync(invocation, token).ConfigureAwait(false);
            await native.VerifyFreshAsync(token).ConfigureAwait(false);
            await DemandAsync(invocation, token).ConfigureAwait(false);
            if (configuredFiles is not null && !_publishable.TryAdd(invocation.Admitted.Intent.SetupId, (invocation, native)))
                throw new UnauthorizedAccessException("The actual native workspace publication receipt was already retained.");
            return new("dev-original-root-workspace:" + invocation.Admitted.Intent.Steps[3].StepId.ToString("N"),
                native.DocumentSha256);
        }

        async Task<IOriginalDeveloperRootPublicationHold> IOriginalDeveloperRootPublicationStages.HoldAsync(
            DeveloperProjectSetupCheckpoint staged, CancellationToken token)
        {
            var intent = staged.Intent;
            if (configuredFiles?.Invoke() is not { } files || configured() is not IDeveloperProjectOriginalRootWorkspaceDocumentStore store ||
                !_publishable.TryGetValue(intent.SetupId, out var owned) || !ReferenceEquals(owned.Invocation.Home.Store, store) ||
                staged.Revision != 7 || staged.Observations.Length != 4 ||
                owned.Invocation.Admitted.Intent.Digest() != intent.Digest() || owned.Native.WorkspaceId != intent.WorkspaceId ||
                staged.Observations[3].OriginalOutcomeDigest != owned.Native.DocumentSha256 ||
                !Guid.TryParse(intent.OriginalActor.ProfileId, out var profile))
                throw new UnauthorizedAccessException("The actual previously verified Files and Dev stages are unavailable.");
            IOriginalDeveloperRootFilesPublicationHold? heldFiles = null;
            OriginalRootWorkspaceActivationHold? heldDev = null;
            try
            {
                heldFiles = await files.HoldFilesForPublicationAsync(staged, token).ConfigureAwait(false);
                heldDev = await owned.Native.HoldFreshAsync(token).ConfigureAwait(false);
                var document = store.EncodeOriginalRootWorkspaceForActivation(staged, heldDev.ExactDocument.Span);
                var marker = new DeveloperRootPublication(intent.SetupId, intent.WorkspaceId, intent.ProjectId, intent.RootId,
                    profile, intent.OriginalFilesStoreId, intent.ProjectFolderId, intent.OriginalExistingProjectRoot!,
                    intent.OriginalRootIdentity!.Sha256, intent.Digest(), staged.Observations[2].OriginalOutcomeDigest!,
                    owned.Native.DocumentSha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(document)).ToLowerInvariant());
                var combined = new CombinedHold(marker, heldFiles, heldDev);
                if (!combined.HoldsCurrent() || !_holds.TryAdd(combined, staged))
                    throw new UnauthorizedAccessException("The exact simultaneous original stage hold is unavailable.");
                heldFiles = null; heldDev = null;
                return combined;
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                if (heldDev is not null)
                    try { await heldDev.DisposeAsync().ConfigureAwait(false); } catch (Exception cleanup) { errors.Add(cleanup); }
                if (heldFiles is not null)
                    try { await heldFiles.DisposeAsync().ConfigureAwait(false); } catch (Exception cleanup) { errors.Add(cleanup); }
                if (errors.Count != 1) throw new AggregateException(errors);
                throw;
            }
        }

        bool IOriginalDeveloperRootPublicationStages.IsOriginalHold(DeveloperProjectSetupCheckpoint staged,
            IOriginalDeveloperRootPublicationHold hold) => hold is CombinedHold exact &&
            _holds.TryGetValue(exact, out var owner) && ReferenceEquals(owner, staged) && exact.HoldsCurrent();

        private sealed class CombinedHold(DeveloperRootPublication marker, IOriginalDeveloperRootFilesPublicationHold files,
            OriginalRootWorkspaceActivationHold dev) : IOriginalDeveloperRootPublicationHold
        {
            private int _closed;
            public DeveloperRootPublication Publication { get; } = marker;
            public bool HoldsCurrent() => Volatile.Read(ref _closed) == 0 && files.HoldsCurrent() && dev.HoldsCurrent();
            public Task DemandCurrentAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!HoldsCurrent()) throw new UnauthorizedAccessException("The original simultaneous stage hold is not current.");
                return Task.CompletedTask;
            }
            public async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _closed, 1) != 0) return;
                var errors = new List<Exception>();
                try { await dev.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
                try { await files.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
                if (errors.Count != 0) throw new AggregateException(errors);
            }
        }

        private async Task DemandAsync(OwnerInvocation invocation, CancellationToken token)
        {
            var home = invocation.Home;
            if (!IsConfiguredOriginalWorkspaceStore(home.Store))
                throw new UnauthorizedAccessException("The same specifically configured original Dev store is unavailable.");
            await home.DemandCurrentAsync(home.Store, invocation.Admitted, token).ConfigureAwait(false);
            await invocation.DemandFiles(token).ConfigureAwait(false);
            await home.DemandCurrentAsync(home.Store, invocation.Admitted, token).ConfigureAwait(false);
            if (!IsConfiguredOriginalWorkspaceStore(home.Store))
                throw new UnauthorizedAccessException("The specifically configured original Dev store changed.");
        }
    }
}
