using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

public sealed record OriginalRootWorkspaceReviewObservation(DeveloperProjectSetupIntent SameIntent, Guid FolderRevision,
    DeveloperProjectSetupRootIdentity NativeRootIdentity, DeveloperProjectOriginalStepOutcomeObservation StagedBindOutcome);

public interface IOriginalRootWorkspaceReviewOwner : IDeveloperProjectOriginalRootRegistrationSelectionSource
{
    Task<OriginalRootWorkspaceReviewObservation> ObserveOriginalRootWorkspaceReviewAsync(
        IDeveloperProjectOriginalRootRegistrationSelection selection, DeveloperProjectOriginalRootRegistrationObservation original,
        CancellationToken token);
}

/// <summary>Prepares only the separately reviewed, stage-only workspace intent. No active
/// workspace writer is registered for this mode; the generic and legacy WRITE routes refuse.</summary>
internal sealed partial class HomeDeveloperRootWorkspaceReviewSource : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    internal const string Action = "dev.project.existing-root.stage-workspace";
    internal const string Kind = "dev.project.existing-root.workspace-stage";
    private readonly HomeDeveloperRootOnlyPreparatoryOwner _preparator;
    private readonly HomeResourceOperationBroker _broker;
    private readonly FileHomeCoreStateStore _store;
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly Func<IDeveloperProjectOriginalWorkspaceMetadataStore> _configuredStore;
    private readonly ConditionalWeakTable<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, Context> _issued = new();

    internal HomeDeveloperRootWorkspaceReviewSource(HomeDeveloperRootOnlyPreparatoryOwner preparator,
        FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles, HomePermissionTrustService permissions,
        HomeResourceOperationBroker broker, Func<IDeveloperProjectOriginalWorkspaceMetadataStore> configuredStore)
    {
        if (!preparator.Journal.IsBoundToRootOnlyHome(store, profiles) ||
            !permissions.IsBoundToStore(store) || !broker.IsBoundToPermissions(permissions))
            throw new UnauthorizedAccessException("The original Home workspace-stage review requires the configured same actor/store/policy.");
        (_preparator, _broker, _configuredStore) = (preparator, broker, configuredStore);
        (_store, _profiles) = (store, profiles);
    }

    internal sealed class Context(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        IDeveloperProjectOriginalWorkspaceMetadataStore store, OriginalRootWorkspaceReviewObservation staged,
        ResourceScope scope, JsonElement arguments) : IOriginalCanonicalWriteContext
    {
        internal HomeDeveloperRootOnlyPreparatoryOwner.Attempt Attempt { get; } = attempt;
        internal IDeveloperProjectOriginalWorkspaceMetadataStore SameStore { get; } = store;
        internal OriginalRootWorkspaceReviewObservation Staged { get; } = staged;
        public ResourceScope OriginalScope { get; } = scope;
        internal JsonElement Arguments { get; } = arguments;
        internal HomePermissionAuthorization? OriginalRequest;
        internal int RequestStarted;
        internal int ClaimStarted;
    }

    public string ResourceKind => Kind;
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => appId == "dev" && actionId == Action
        ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
        ResourceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decision(actor, scope, false));
    }

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string action, ResourceScope scope) => context is Context actual && scope == actual.OriginalScope && action == Action &&
        actor == actual.Attempt.Preparation.Intent.OriginalActor && _issued.TryGetValue(actual.Attempt, out var known) &&
        ReferenceEquals(known, actual) && ReferenceEquals(_configuredStore(), actual.SameStore);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (context is not Context actual || !IsIssuedOriginalWrite(actual, actor, action, scope))
            return Decision(actor, scope, false);
        var fresh = await ObserveAsync(actual.Attempt, actual.SameStore, token).ConfigureAwait(false);
        return Decision(actor, scope, fresh == actual.Staged && ReferenceEquals(fresh.SameIntent, actual.Staged.SameIntent));
    }

    internal async Task<Context> PrepareOriginalAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        IDeveloperProjectOriginalWorkspaceMetadataStore sameStore, CancellationToken token)
    {
        var observed = await ObserveAsync(attempt, sameStore, token).ConfigureAwait(false);
        var intent = attempt.Preparation.Intent;
        var arguments = JsonSerializer.SerializeToElement(new
        {
            intent.SetupId, workspaceStep = intent.Steps[3].StepId, intent.WorkspaceId, intent.ProjectId,
            intent.ProjectFolderId, intent.RootId, intent.OriginalFilesStoreId, intent.OriginalActor.ProfileId,
            intent.ExpectedWorkspaceRevision, intent.OriginalExistingProjectRoot, DEVStore = sameStore.OriginalWorkspaceMetadataDirectory,
            observed.FolderRevision, observed.NativeRootIdentity, observed.StagedBindOutcome, intentDigest = intent.Digest()
        });
        var resource = new ResourceScope(Kind, intent.Steps[3].StepId.ToString("N"),
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(arguments.GetRawText()))).ToLowerInvariant(),
            ResourceAccess.Write);
        var actual = new Context(attempt, sameStore, observed, resource, arguments);
        if (!_issued.TryAdd(attempt, actual)) throw new InvalidOperationException("This original workspace stage is already under review.");
        return actual;
    }

    internal async Task<HomePermissionAuthorization> RequestOriginalReviewAsync(Context actual, CancellationToken token)
    {
        var actor = actual.Attempt.Preparation.Intent.OriginalActor;
        if (!(await EvaluateOriginalWriteAsync(actual, actor, Action, actual.OriginalScope, token).ConfigureAwait(false)).Allowed ||
            Interlocked.Exchange(ref actual.RequestStarted, 1) != 0)
            throw new UnauthorizedAccessException("This exact original workspace stage cannot be reviewed or retried.");
        var request = await Track(actual.Attempt, () => _broker.AuthorizeOriginalWriteForActorAsync(actor, actual, "dev", Action,
            [actual.OriginalScope], actual.Arguments, "Stage only the exact Build workspace metadata for the previously staged Files binding. "
                + "Do not publish or open the project, change source, or start a test.", null,
            "dev:stage-original-workspace:" + actual.Attempt.SetupId.ToString("N"), token)).ConfigureAwait(false);
        Volatile.Write(ref actual.OriginalRequest, request);
        if (request.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("Workspace staging requires its own pending personal Home review.");
        return request;
    }

    // This checkpoint can prove a real individual Accept/Decline, but intentionally
    // has no native Dev writer to hand any general capability to.
    internal async Task<bool> SettleOriginalReviewWithoutWorkspaceEffectAsync(Context actual, CancellationToken token)
    {
        var actor = actual.Attempt.Preparation.Intent.OriginalActor;
        if (!IsIssuedOriginalWrite(actual, actor, Action, actual.OriginalScope) ||
            Volatile.Read(ref actual.OriginalRequest) is not { } requested)
            throw new UnauthorizedAccessException("The exact requested workspace review is required.");
        var decision = await Track(actual.Attempt, () => _broker.GetAuthorizationAsync(requested.RequestId, token)).ConfigureAwait(false);
        if (decision.RequestId != requested.RequestId) throw new UnauthorizedAccessException("Home returned a different workspace request.");
        if (decision.State == HomePermissionRequestState.Denied && decision.Code == "HOME_PERMISSION_DENIED") return false;
        if (decision.State != HomePermissionRequestState.Approved || !decision.IsAllowed ||
            !(await EvaluateOriginalWriteAsync(actual, actor, Action, actual.OriginalScope, token).ConfigureAwait(false)).Allowed ||
            Interlocked.Exchange(ref actual.ClaimStarted, 1) != 0)
            throw new UnauthorizedAccessException("The exact individual workspace-stage review did not approve a current intent.");
        var capability = await Track(actual.Attempt, () => _broker.BeginExecutionCapabilityAsync(requested.RequestId, actual.Arguments, token))
            .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The exact approved workspace-stage capability was not issued.");
        Exception? unfinished = null;
        try
        {
            var claim = await Track(actual.Attempt, () => _broker.ClaimExecutionObservedAsync(capability, "dev", Action,
                [actual.OriginalScope], actual.Arguments, token)).ConfigureAwait(false);
            var attested = _broker.CaptureClaimedAttestation(capability);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor ||
                attested is null || attested.Policy != TryGet("dev", Action))
                throw new UnauthorizedAccessException("An individually approved current workspace-stage claim was not issued.");
        }
        catch (Exception cause) { unfinished = cause; }
        try
        {
            var closed = capability.IsUncompletedClaim(_broker)
                ? await _broker.CompleteExecutionAsync(capability, new(HomePermissionRequestState.Cancelled,
                    "DEV_ROOT_WORKSPACE_WRITER_NOT_AVAILABLE", "No actual native hidden workspace writer is configured; no workspace effect was attempted.", []),
                    CancellationToken.None).ConfigureAwait(false)
                : await _broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
            if (!closed.Succeeded) throw new InvalidOperationException("The exact workspace approval did not settle: " + closed.Code);
        }
        catch (Exception close) when (unfinished is not null)
        {
            throw new AggregateException("Exact workspace review and independent no-effect settlement failed.", unfinished, close);
        }
        if (unfinished is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unfinished).Throw();
        return true; // approved review, explicitly not a workspace outcome
    }

    private async Task<OriginalRootWorkspaceReviewObservation> ObserveAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        IDeveloperProjectOriginalWorkspaceMetadataStore sameStore, CancellationToken token)
    {
        var binding = attempt.Preparation.Binding;
        var intent = attempt.Preparation.Intent;
        if (!ReferenceEquals(attempt.Owner, _preparator) || !ReferenceEquals(_configuredStore(), sameStore) ||
            binding.Source is not IOriginalRootWorkspaceReviewOwner source ||
            intent.Steps[3].Kind != DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace)
            throw new UnauthorizedAccessException("The actual original setup, configured native source and exact Dev store are required.");
        var before = await ReadAsync().ConfigureAwait(false);
        var actual = await Track(attempt, () => source.ObserveOriginalRootWorkspaceReviewAsync(binding.Selection,
            binding.Observation, token)).ConfigureAwait(false);
        var after = await ReadAsync().ConfigureAwait(false);
        if (!ReferenceEquals(_configuredStore(), sameStore) || !ReferenceEquals(intent, actual.SameIntent) ||
            actual.NativeRootIdentity != intent.OriginalRootIdentity || actual.FolderRevision == Guid.Empty ||
            actual.StagedBindOutcome.OriginalReceiptReference != before.Observations[2].OriginalReceiptReference ||
            actual.StagedBindOutcome.OriginalOutcomeDigest != before.Observations[2].OriginalOutcomeDigest ||
            before.Observations[2] != after.Observations[2])
            throw new UnauthorizedAccessException("The real staged bind, native root or current Dev store changed.");
        return actual;

        async Task<DeveloperProjectSetupCheckpoint> ReadAsync()
        {
            var saved = await Track(attempt, () => _preparator.Journal.ReadCheckpointAsync(intent.SetupId, intent.OriginalActor, token))
                .ConfigureAwait(false);
            if (saved is not { Revision: 5 } || saved.Intent.Digest() != intent.Digest() ||
                saved.Observations.Take(3).Any(step => step.State != DeveloperProjectSetupStepState.Acknowledged) ||
                saved.Observations[3].State != DeveloperProjectSetupStepState.NotStarted)
                throw new UnauthorizedAccessException("The original staged binding must be durably acknowledged before any workspace review.");
            return saved;
        }
    }

    private static Task<T> Track<T>(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt, Func<Task<T>> source) =>
        attempt.Original.Track(attempt.Original.Invoke(source));
    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_ROOT_WORKSPACE_STAGE_SCOPE", actor.ActorId, scope.Revision, actor.OrganisationId);
}
