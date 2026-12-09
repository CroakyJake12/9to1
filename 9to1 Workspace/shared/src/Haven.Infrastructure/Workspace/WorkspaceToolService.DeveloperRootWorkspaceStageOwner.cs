using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Home.Core;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    // Explicit local composition only. This owner cannot construct a Home
    // commit entry or choose a destination/document supplied by the UI.
    public IOriginalRootWorkspaceStageOwner CreateOriginalRootWorkspaceStageOwner(
        Func<IDeveloperProjectOriginalWorkspaceMetadataStore> sameConfiguredDevStore) =>
        new RootWorkspaceStageOwner(sameConfiguredDevStore);

    private sealed class RootWorkspaceStageOwner(Func<IDeveloperProjectOriginalWorkspaceMetadataStore> configured)
        : IOriginalRootWorkspaceStageOwner
    {
        private readonly ConditionalWeakTable<Task<object>, OwnerInvocation> _issued = new();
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
            return new("dev-original-root-workspace:" + invocation.Admitted.Intent.Steps[3].StepId.ToString("N"),
                native.DocumentSha256);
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
