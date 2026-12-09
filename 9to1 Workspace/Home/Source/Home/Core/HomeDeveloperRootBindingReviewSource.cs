using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Observation only. The configured Files owner retains the actual first step result;
/// the observation does not issue a permit, a binding or an ACK.</summary>
public sealed record OriginalRootBindingReviewObservation(DeveloperProjectSetupIntent SameIntent, Guid FolderOperationId,
    Guid FolderRevision, DeveloperProjectOriginalStepOutcomeObservation FirstFolderOutcome,
    DeveloperProjectSetupRootIdentity CurrentRootIdentity, DeveloperProjectOriginalStepOutcomeObservation NativeRootObservation);

public interface IOriginalRootBindingReviewOwner : IDeveloperProjectOriginalRootRegistrationSelectionSource
{
    Task<OriginalRootBindingReviewObservation?> ObserveOriginalRootBindingReviewAsync(
        IDeveloperProjectOriginalRootRegistrationSelection original, DeveloperProjectOriginalRootRegistrationObservation observed,
        CancellationToken token);
}

/// <summary>Individual Home review for the exact future directory binding only; no driver can
/// execute Files through this review. Normal Build startup does not install this resolver.</summary>
internal sealed partial class HomeDeveloperRootBindingReviewSource : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    private readonly HomeDeveloperRootOnlyPreparatoryOwner preparator;
    private readonly HomeResourceOperationBroker broker;
    private readonly FileHomeCoreStateStore _store;
    private readonly HomeLocalProfileIdentity _profiles;

    internal HomeDeveloperRootBindingReviewSource(HomeDeveloperRootOnlyPreparatoryOwner preparator,
        FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles, HomeResourceOperationBroker broker,
        HomePermissionTrustService permissions)
    {
        if (!preparator.Journal.IsBoundToRootOnlyHome(store, profiles) ||
            !permissions.IsBoundToStore(store) || !broker.IsBoundToPermissions(permissions))
            throw new UnauthorizedAccessException("The exact root-only Home journal, profile, policy and broker must share the configured store.");
        (this.preparator, this.broker, _store, _profiles) = (preparator, broker, store, profiles);
    }
    internal const string Action = "dev.project.existing-root.bind-directory";
    internal const string Kind = "dev.project.existing-root.directory-binding";
    private readonly ConditionalWeakTable<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, Context> _originals = new();

    internal sealed class Context(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        OriginalRootBindingReviewObservation observation, ResourceScope scope, JsonElement arguments)
        : IOriginalCanonicalWriteContext
    {
        internal HomeDeveloperRootOnlyPreparatoryOwner.Attempt Attempt { get; } = attempt;
        internal OriginalRootBindingReviewObservation Observation { get; } = observation;
        public ResourceScope OriginalScope { get; } = scope;
        internal JsonElement Arguments { get; } = arguments;
        internal HomePermissionAuthorization? Submitted;
        internal int SubmissionStarted;
        internal int ClaimStarted;
    }

    public string ResourceKind => Kind;
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == "dev" && actionId == Action
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
        ResourceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decision(actor, scope, false));
    }

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string action, ResourceScope scope) => context is Context candidate && action == Action &&
        actor == candidate.Attempt.Preparation.Intent.OriginalActor && scope == candidate.OriginalScope &&
        _originals.TryGetValue(candidate.Attempt, out var actual) && ReferenceEquals(actual, candidate);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (context is not Context candidate || !IsIssuedOriginalWrite(candidate, actor, action, scope))
            return Decision(actor, scope, false);
        await DemandCurrentAsync(candidate, token).ConfigureAwait(false);
        return Decision(actor, scope, true);
    }

    internal async Task<Context> PrepareOriginalAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        CancellationToken token)
    {
        var observed = await ObserveOriginalAsync(attempt, token).ConfigureAwait(false);
        var intent = attempt.Preparation.Intent;
        var step = intent.Steps.Single(value => value.Kind == DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder);
        var arguments = JsonSerializer.SerializeToElement(new
        {
            intent.SetupId, step = step.StepId, intent.ProjectId, intent.RootId, intent.ProjectFolderId,
            intent.OriginalFilesStoreId, intent.OriginalFilesConfigurationDigest, intent.OriginalExistingProjectRoot,
            originalFolderOperation = observed.FolderOperationId, folderRevision = observed.FolderRevision,
            rootIdentity = observed.CurrentRootIdentity, firstFolderOutcome = observed.FirstFolderOutcome,
            nativeRootObservation = observed.NativeRootObservation,
            originalPlan = intent.Digest()
        });
        var resource = new ResourceScope(Kind, step.StepId.ToString("N"),
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(arguments.GetRawText()))).ToLowerInvariant(),
            ResourceAccess.Write);
        var actual = new Context(attempt, observed, resource, arguments);
        if (!_originals.TryAdd(attempt, actual))
            throw new InvalidOperationException("This exact setup already owns its separate root binding review.");
        return actual;
    }

    internal async Task<HomePermissionAuthorization> RequestOriginalReviewAsync(Context context, CancellationToken token)
    {
        var actor = context.Attempt.Preparation.Intent.OriginalActor;
        if (!IsIssuedOriginalWrite(context, actor, Action, context.OriginalScope))
            throw new UnauthorizedAccessException("The exact original Home binding context is required.");
        await DemandCurrentAsync(context, token).ConfigureAwait(false);
        if (Interlocked.Exchange(ref context.SubmissionStarted, 1) != 0)
            throw new InvalidOperationException("The original binding review was already attempted.");
        var intent = context.Attempt.Preparation.Intent;
        var submitted = await Track(context.Attempt, () => broker.AuthorizeOriginalWriteForActorAsync(actor,
            context, "dev", Action, [context.OriginalScope], context.Arguments,
            $"Bind only the existing directory {intent.OriginalExistingProjectRoot} to the already recorded Files folder for {intent.ProjectName}. "
                + "Do not copy source, open the project, or publish a Build workspace.",
            null, "dev:bind-original-root:" + intent.SetupId.ToString("N"), token)).ConfigureAwait(false);
        Volatile.Write(ref context.Submitted, submitted);
        if (submitted.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("Directory binding requires its own pending individual Home review.");
        return submitted;
    }

    internal async Task<ApprovedBinding?> ClaimApprovedReviewAsync(Context context, CancellationToken token)
    {
        var actor = context.Attempt.Preparation.Intent.OriginalActor;
        if (!IsIssuedOriginalWrite(context, actor, Action, context.OriginalScope) ||
            Volatile.Read(ref context.Submitted) is not { } original)
            throw new UnauthorizedAccessException("The exact submitted binding review is required.");
        var current = await Track(context.Attempt, () => broker.GetAuthorizationAsync(original.RequestId, token)).ConfigureAwait(false);
        if (current.RequestId != original.RequestId) throw new UnauthorizedAccessException("A different Home request was returned.");
        if (current.State == HomePermissionRequestState.Denied && current.Code == "HOME_PERMISSION_DENIED") return null;
        if (current.State != HomePermissionRequestState.Approved || !current.IsAllowed)
            throw new UnauthorizedAccessException("Binding requires a separate explicit Home Accept.");
        await DemandCurrentAsync(context, token).ConfigureAwait(false);
        if (Interlocked.Exchange(ref context.ClaimStarted, 1) != 0)
            throw new InvalidOperationException("This exact binding review was already consumed or attempted.");
        var capability = await Track(context.Attempt, () => broker.BeginExecutionCapabilityAsync(original.RequestId,
            context.Arguments, token)).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The separately approved binding capability was not issued.");
        try
        {
            var claim = await Track(context.Attempt, () => broker.ClaimExecutionObservedAsync(capability,
                "dev", Action, [context.OriginalScope], context.Arguments, token)).ConfigureAwait(false);
            var attested = broker.CaptureClaimedAttestation(capability);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor ||
                attested is null || attested.Actor != actor || attested.Policy != TryGet("dev", Action))
                throw new UnauthorizedAccessException("No exact, individually approved binding claim was retained.");
            return new ApprovedBinding(broker, attested, context);
        }
        catch (Exception cause)
        {
            try
            {
                var terminal = capability.IsUncompletedClaim(broker)
                    ? await CloseNoEffectAsync(broker, capability).ConfigureAwait(false)
                    : await broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
                if (!terminal.Succeeded) throw new InvalidOperationException("Exact binding claim cleanup refused: " + terminal.Code);
            }
            catch (Exception cleanup) { throw new AggregateException("The exact binding claim and cleanup failed.", cause, cleanup); }
            throw;
        }
    }

    private async Task DemandCurrentAsync(Context context, CancellationToken token)
    {
        var current = await ObserveOriginalAsync(context.Attempt, token).ConfigureAwait(false);
        if (!ReferenceEquals(current.SameIntent, context.Observation.SameIntent) || current != context.Observation)
            throw new UnauthorizedAccessException("The exact committed folder or native root changed during binding review.");
    }

    private async Task<OriginalRootBindingReviewObservation> ObserveOriginalAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        CancellationToken token)
    {
        if (!ReferenceEquals(attempt.Owner, preparator) ||
            attempt.Preparation.Binding.Source is not IOriginalRootBindingReviewOwner issuer)
            throw new UnauthorizedAccessException("The genuine bound Files owner is required for this setup.");
        var binding = attempt.Preparation.Binding;
        var intent = attempt.Preparation.Intent;
        await binding.Issuer.ValidateOriginalAsync(attempt.Original, binding, token).ConfigureAwait(false);
        var durable = await Track(attempt, () => preparator.Journal.ReadCheckpointAsync(intent.SetupId, intent.OriginalActor, token))
            .ConfigureAwait(false);
        if (durable is not { Revision: 3 } || durable.Intent.Digest() != intent.Digest() ||
            durable.Observations[0].State != DeveloperProjectSetupStepState.Acknowledged ||
            durable.Observations.Skip(1).Any(value => value.State != DeveloperProjectSetupStepState.NotStarted))
            throw new UnauthorizedAccessException("The actual original first folder ACK is required before binding review.");
        var observed = await Track(attempt, () => issuer.ObserveOriginalRootBindingReviewAsync(binding.Selection,
            binding.Observation, token)).ConfigureAwait(false);
        if (observed is null || !ReferenceEquals(observed.SameIntent, intent) || observed.FolderOperationId != intent.Steps[0].StepId ||
            observed.FolderRevision == Guid.Empty || observed.CurrentRootIdentity != intent.OriginalRootIdentity ||
            observed.FirstFolderOutcome.OriginalReceiptReference != durable.Observations[0].OriginalReceiptReference ||
            observed.FirstFolderOutcome.OriginalOutcomeDigest != durable.Observations[0].OriginalOutcomeDigest ||
            observed.NativeRootObservation.OriginalReceiptReference != binding.Observation.RootReadReference ||
            observed.NativeRootObservation.OriginalOutcomeDigest != binding.Observation.RootReadDigest)
            throw new UnauthorizedAccessException("The real Files committed folder does not match the Home first-step ACK.");
        await binding.Issuer.ValidateOriginalAsync(attempt.Original, binding, token).ConfigureAwait(false);
        return observed;
    }

    private static Task<T> Track<T>(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt, Func<Task<T>> source) =>
        attempt.Original.Track(attempt.Original.Invoke(source));
    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_ROOT_BINDING_SCOPE", actor.ActorId, scope.Revision, actor.OrganisationId);

    private static Task<HomePermissionOperationResult> CloseNoEffectAsync(HomeResourceOperationBroker broker,
        HomeResourceExecutionCapability capability) => broker.CompleteExecutionAsync(capability,
        new(HomePermissionRequestState.Cancelled, "DEV_ROOT_BINDING_NOT_STARTED",
            "The separately approved binding review ended without a Files binding operation.", []), CancellationToken.None);

    internal sealed class ApprovedBinding(HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attested, Context context) : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _close;
        private bool _started;
        internal Context OriginalContext { get; } = context;
        internal HomeClaimedResourceAttestation Attestation { get; } = attested;

        internal void BeginEffect()
        {
            lock (_gate)
            {
                if (_started || _close is not null)
                    throw new UnauthorizedAccessException("This approved binding was already started or closed.");
                _started = true;
            }
        }
        internal void FinishEffect() => _settled.TrySetResult();

        public ValueTask DisposeAsync()
        {
            lock (_gate) return _started ? new(_settled.Task) : new(_close ??= CloseAsync());
        }
        private async Task CloseAsync()
        {
            var outcome = await CloseNoEffectAsync(broker, Attestation.Capability).ConfigureAwait(false);
            if (!outcome.Succeeded) throw new InvalidOperationException("Exact binding's no-effect completion refused: " + outcome.Code);
        }
    }
}
