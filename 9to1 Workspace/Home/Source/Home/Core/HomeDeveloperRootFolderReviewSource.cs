using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Original owner admission for the first, and only the first, root-only Files
/// folder operation. Register this resolver and policy only together with the owning
/// step driver; ordinary Build composition does not install or advertise them.</summary>
internal sealed partial class HomeDeveloperRootFolderReviewSource(HomeDeveloperProjectSetupJournal journal,
    HomeResourceOperationBroker broker) : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    private HomeDeveloperProjectSetupJournal Journal => journal;
    private HomeResourceOperationBroker Broker => broker;
    internal const string Action = "dev.project.existing-root.record-folder";
    internal const string Kind = "dev.project.existing-root.folder-record";
    private readonly ConditionalWeakTable<HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation, Context> _issued = new();

    public string ResourceKind => Kind;

    internal sealed class Context(HomeDeveloperRootFolderReviewSource owner,
        HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger original, DeveloperProjectSetupStep step) : IOriginalCanonicalWriteContext
    {
        internal HomeDeveloperRootFolderReviewSource Owner { get; } = owner;
        internal HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation Preparation { get; } = preparation;
        internal CloudflareOriginalTaskLedger Original { get; } = original;
        internal DeveloperProjectSetupStep Step { get; } = step;
        internal AuthenticatedResourceActor Actor => Preparation.Intent.OriginalActor;
        public ResourceScope OriginalScope { get; } = new(Kind, step.StepId.ToString("N"),
            preparation.Intent.Digest(), ResourceAccess.Write);
        internal int ReviewAttempted;
        internal int ClaimAttempted;
        internal HomePermissionAuthorization? Submitted;
        internal JsonElement Arguments;
    }

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == "dev" && actionId == Action
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Decision(actor, scope, false));
    }

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string actionId, ResourceScope scope) =>
        context is Context actual && ReferenceEquals(actual.Owner, this) && actor == actual.Actor &&
        actionId == Action && scope == actual.OriginalScope &&
        _issued.TryGetValue(actual.Preparation, out var issued) && ReferenceEquals(actual, issued);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsIssuedOriginalWrite(context, actor, actionId, scope) || context is not Context actual)
            return Decision(actor, scope, false);
        await journal.ValidateRecordedRootFolderReviewAsync(actual.Preparation, actual.Original, actual.Step,
            cancellationToken).ConfigureAwait(false);
        return Decision(actor, scope, true);
    }

    internal async Task<Context> PrepareOriginalAsync(HomeDeveloperProjectSetupJournal.RootOnlyReviewPreparation preparation,
        CloudflareOriginalTaskLedger enclosingOriginal, CancellationToken token)
    {
        var step = preparation.Intent.Steps.FirstOrDefault();
        if (step is null) throw new UnauthorizedAccessException("There is no original root-folder step.");
        await journal.ValidateRecordedRootFolderReviewAsync(preparation, enclosingOriginal, step, token).ConfigureAwait(false);
        var actual = new Context(this, preparation, enclosingOriginal, step);
        if (!_issued.TryAdd(preparation, actual))
            throw new InvalidOperationException("The recorded root-folder attempt already owns its original Home write context.");
        return actual;
    }

    internal async Task<HomePermissionAuthorization> RequestOriginalHumanReviewAsync(Context actual, CancellationToken token)
    {
        if (!IsIssuedOriginalWrite(actual, actual.Actor, Action, actual.OriginalScope))
            throw new UnauthorizedAccessException("Only the same owner-issued root-folder context can request this review.");
        await journal.ValidateRecordedRootFolderReviewAsync(actual.Preparation, actual.Original, actual.Step, token)
            .ConfigureAwait(false);
        if (Interlocked.Exchange(ref actual.ReviewAttempted, 1) != 0)
            throw new InvalidOperationException("This exact root-folder review was already attempted; do not request it again.");
        var intent = actual.Preparation.Intent;
        var arguments = JsonSerializer.SerializeToElement(new
        {
            intent.SetupId, intent.ProjectFolderId, intent.OriginalFilesStoreId, intent.OriginalDestinationFolderId,
            intent.OriginalDestinationFolderRevision, intent.OriginalRootIdentity, step = actual.Step.StepId,
            approvedPlan = actual.OriginalScope.Revision
        });
        // The private canonical-context path refuses a generic submission even if its
        // serialized scope/digest is copied. This publishes review only, never a Files effect.
        var originalReview = actual.Original.Invoke(() => broker.AuthorizeOriginalWriteForActorAsync(actual.Actor,
            actual, "dev", Action, [actual.OriginalScope], arguments,
            $"Record only the Files project folder for {intent.ProjectName}, selected at {intent.OriginalExistingProjectRoot}. "
                + "Do not read or change project files, bind the directory, or save a Build workspace.",
            null, "dev:record-root-folder:" + intent.SetupId.ToString("N"), token));
        var submitted = await actual.Original.Track(originalReview).ConfigureAwait(false);
        actual.Arguments = arguments;
        Volatile.Write(ref actual.Submitted, submitted);
        return submitted;
    }

    // The trusted first-step owner will hold this exact claim through its entry
    // and raw Files outcome. No general capability or operation delegate escapes.
    internal sealed class ApprovedFolderStep(HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attestation, Context context) : IAsyncDisposable
    {
        private readonly object _gate = new();
        private Task? _close;
        private bool _effectStarted;
        private readonly TaskCompletionSource _effectSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Context OriginalContext { get; } = context;
        internal HomeClaimedResourceAttestation Attestation { get; } = attestation;
        internal void BeginEffect()
        {
            lock (_gate)
            {
                if (_close is not null || _effectStarted)
                    throw new UnauthorizedAccessException("The approved folder effect was already attempted or closed.");
                _effectStarted = true;
            }
        }

        internal void FinishEffect() => _effectSettled.TrySetResult();

        // The original effect driver alone records a terminal result after start.
        // Dispose joins its settlement and may never record a no-effect outcome then.
        public ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                if (_effectStarted) return new(_effectSettled.Task);
                return new(_close ??= CloseWithoutEffectsAsync());
            }
        }

        private async Task CloseWithoutEffectsAsync()
        {
            var outcome = await broker.CompleteExecutionAsync(Attestation.Capability,
                new(HomePermissionRequestState.Cancelled, "DEV_ROOT_FOLDER_NOT_STARTED",
                    "The approved root-folder step closed without any Files operation.", []),
                CancellationToken.None).ConfigureAwait(false);
            if (!outcome.Succeeded) throw new InvalidOperationException("The exact root-folder no-effect completion was refused: " + outcome.Code);
        }
    }

    internal async Task<ApprovedFolderStep?> ClaimOriginalHumanApprovalAsync(Context actual, CancellationToken token)
    {
        if (!IsIssuedOriginalWrite(actual, actual.Actor, Action, actual.OriginalScope))
            throw new UnauthorizedAccessException("The same original root-folder context is required.");
        var submitted = Volatile.Read(ref actual.Submitted)
            ?? throw new UnauthorizedAccessException("This exact root-folder review was not submitted.");
        var current = await Observe(() => broker.GetAuthorizationAsync(submitted.RequestId, token)).ConfigureAwait(false);
        if (current.RequestId != submitted.RequestId)
            throw new UnauthorizedAccessException("The Home approval is not this exact root-folder request.");
        if (current.State == HomePermissionRequestState.Denied && current.Code == "HOME_PERMISSION_DENIED") return null;
        if (current.State != HomePermissionRequestState.Approved || !current.IsAllowed)
            throw new UnauthorizedAccessException("An explicit current Home Accept is required for the folder record.");
        await journal.ValidateRecordedRootFolderReviewAsync(actual.Preparation, actual.Original, actual.Step, token)
            .ConfigureAwait(false);
        if (Interlocked.Exchange(ref actual.ClaimAttempted, 1) != 0)
            throw new InvalidOperationException("The original root-folder approval was already consumed or attempted.");

        HomeResourceExecutionCapability? capability = null;
        try
        {
            capability = await Observe(() => broker.BeginExecutionCapabilityAsync(submitted.RequestId,
                actual.Arguments, token)).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("No exact original Home folder capability was issued.");
            var claimed = await Observe(() => broker.ClaimExecutionObservedAsync(capability, "dev", Action,
                [actual.OriginalScope], actual.Arguments, token)).ConfigureAwait(false);
            var attested = broker.CaptureClaimedAttestation(capability);
            if (claimed.Disposition != HomeResourceClaimDisposition.Claimed || claimed.Actor != actual.Actor ||
                attested is null || attested.Actor != actual.Actor || attested.Policy != TryGet("dev", Action))
                throw new UnauthorizedAccessException("The original Home approval was not individually and exactly claimed.");
            return new ApprovedFolderStep(broker, attested, actual);
        }
        catch (Exception cause)
        {
            if (capability is null) throw;
            try
            {
                var outcome = capability.IsUncompletedClaim(broker)
                    ? await Observe(() => broker.CompleteExecutionAsync(capability,
                        new(HomePermissionRequestState.Failed, "DEV_ROOT_FOLDER_CLAIM_REFUSED",
                            "The exact Home folder claim could not be validated; no Files operation started.", []),
                        CancellationToken.None)).ConfigureAwait(false)
                    : await Observe(() => broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None)).ConfigureAwait(false);
                if (!outcome.Succeeded) throw new InvalidOperationException("The root-folder claim cleanup was refused: " + outcome.Code);
            }
            catch (Exception cleanup) { throw new AggregateException("The exact folder claim and independent cleanup failed.", cause, cleanup); }
            throw;
        }

        Task<T> Observe<T>(Func<Task<T>> source) => actual.Original.Track(actual.Original.Invoke(source));
    }

    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_ROOT_FOLDER_SCOPE", actor.ActorId, scope.Revision, actor.OrganisationId);
}
