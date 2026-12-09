using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

// One configured native issuer must own both retained original stages. A
// witness is in-process custody, never reconstructed from the Home receipt.
public interface IOriginalDeveloperRootPublicationStages
{
    Task<IOriginalDeveloperRootPublicationHold> HoldAsync(DeveloperProjectSetupCheckpoint staged, CancellationToken token);
    bool IsOriginalHold(DeveloperProjectSetupCheckpoint staged, IOriginalDeveloperRootPublicationHold hold);
}

public interface IOriginalDeveloperRootPublicationHold : IAsyncDisposable
{
    DeveloperRootPublication Publication { get; }
    Task DemandCurrentAsync(CancellationToken token);
    // Called with the Home store locked. Observe retained handles only;
    // no Home or provider requests, locks, or asynchronous publication here.
    bool HoldsCurrent();
}

internal sealed class HomeDeveloperRootPublicationReviewSource(
    HomeDeveloperRootOnlyStageCoordinator stages, HomeDeveloperProjectSetupJournal journal,
    HomeResourceOperationBroker broker, Func<IOriginalDeveloperRootPublicationStages> configured)
    : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    private const string Action = HomeDeveloperProjectSetupJournal.RootPublicationAction;
    private readonly ConditionalWeakTable<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, Context> _reviews = new();

    private sealed class Context(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        HomeDeveloperRootOnlyStageCoordinator.Staged staged, IOriginalDeveloperRootPublicationStages issuer,
        DeveloperRootPublication publication, ResourceScope scope, JsonElement arguments) : IOriginalCanonicalWriteContext
    {
        internal HomeDeveloperRootOnlyPreparatoryOwner.Attempt Attempt { get; } = attempt;
        internal HomeDeveloperRootOnlyStageCoordinator.Staged Staged { get; } = staged;
        internal IOriginalDeveloperRootPublicationStages Issuer { get; } = issuer;
        internal DeveloperRootPublication Publication { get; } = publication;
        public ResourceScope OriginalScope { get; } = scope;
        internal JsonElement Arguments { get; } = arguments;
    }

    internal const string Kind = "dev.project.existing-root.publication";
    public string ResourceKind => Kind;

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => appId == "dev" && actionId == Action
        ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true)
        : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope,
        CancellationToken token) => ValueTask.FromResult(Decision(actor, scope, false));

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor, string action,
        ResourceScope scope) => context is Context actual && action == Action && scope == actual.OriginalScope &&
        actor == actual.Attempt.Preparation.Intent.OriginalActor && ReferenceEquals(actual.Issuer, configured()) &&
        stages.IsIssuedStagedResult(actual.Staged, actual.Attempt) && _reviews.TryGetValue(actual.Attempt, out var known) &&
        ReferenceEquals(known, actual);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (context is not Context actual || !IsIssuedOriginalWrite(actual, actor, action, scope))
            return Decision(actor, scope, false);
        await using var hold = await HoldAsync(actual.Issuer, actual.Staged.Checkpoint, token).ConfigureAwait(false);
        return Decision(actor, scope, hold.Publication == actual.Publication && hold.HoldsCurrent());
    }

    internal async Task<DeveloperRootPublication?> ReviewAndPublishAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt original,
        HomeDeveloperRootOnlyStageCoordinator.Staged staged, Func<string, CancellationToken, Task> present, CancellationToken token)
    {
        if (!stages.IsIssuedStagedResult(staged, original))
            throw new UnauthorizedAccessException("Only the same completed original setup can be reviewed.");
        var issuer = configured();
        DeveloperRootPublication publication;
        await using (var initial = await HoldAsync(issuer, staged.Checkpoint, token).ConfigureAwait(false))
            publication = initial.Publication;
        var scope = HomeDeveloperProjectSetupJournal.OriginalRootPublicationScope(publication);
        var actual = new Context(original, staged, issuer, publication, scope, JsonSerializer.SerializeToElement(publication));
        if (!_reviews.TryAdd(original, actual))
            throw new InvalidOperationException("This registration already requested its final review.");

        var actor = original.Preparation.Intent.OriginalActor;
        var requested = await Track(original, () => broker.AuthorizeOriginalWriteForActorAsync(actor, actual, "dev", Action,
            [actual.OriginalScope], actual.Arguments,
            "Open this project in Build. Its existing source files will not change.", null,
            "dev:activate-original-root:" + original.SetupId.ToString("N"), token)).ConfigureAwait(false);
        if (requested.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("The final project registration requires its own Home review.");
        await original.Original.Track(original.Original.Invoke(() => present(requested.RequestId, token))).ConfigureAwait(false);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
        while (true)
        {
            var decision = await Track(original, () => broker.GetAuthorizationAsync(requested.RequestId, token)).ConfigureAwait(false);
            if (decision.RequestId != requested.RequestId) throw new UnauthorizedAccessException("Home returned a different project review.");
            if (decision.State == HomePermissionRequestState.Denied && decision.Code == "HOME_PERMISSION_DENIED") return null;
            if (decision.State == HomePermissionRequestState.Approved && decision.IsAllowed) break;
            if (decision.State != HomePermissionRequestState.PendingApproval || DateTimeOffset.UtcNow >= deadline)
                throw new UnauthorizedAccessException("The project registration review is no longer available.");
            await original.Original.Track(Task.Delay(TimeSpan.FromSeconds(1), token)).ConfigureAwait(false);
        }

        var capability = await Track(original, () => broker.BeginExecutionCapabilityAsync(requested.RequestId, actual.Arguments, token))
            .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("Home did not issue the exact final registration capability.");
        DeveloperRootPublication? published = null;
        Exception? failure = null;
        var publicationEntered = false;
        try
        {
            var claim = await Track(original, () => broker.ClaimExecutionObservedAsync(capability, "dev", Action,
                [actual.OriginalScope], actual.Arguments, token)).ConfigureAwait(false);
            var attested = broker.CaptureClaimedAttestation(capability);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor ||
                attested is null || attested.Policy != TryGet("dev", Action))
                throw new UnauthorizedAccessException("The separately approved final Home claim is unavailable.");
            var completion = await capability.AcquireCommitCompletionLeaseAsync(broker, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The original project registration completion entry is unavailable.");
            await using (completion.ConfigureAwait(false))
            {
                await using var hold = await HoldAsync(issuer, staged.Checkpoint, token).ConfigureAwait(false);
                if (!ReferenceEquals(issuer, configured()) || hold.Publication != publication || !hold.HoldsCurrent())
                    throw new UnauthorizedAccessException("The exact original staged registration changed before publication.");
                publicationEntered = true;
                published = await Track(original, () => journal.PublishStagedRootAsync(stages, staged, original, publication,
                    broker, attested, hold.DemandCurrentAsync, hold.HoldsCurrent, token)).ConfigureAwait(false);
            }
        }
        catch (Exception error) { failure = error; }

        try
        {
            var terminal = capability.IsUncompletedClaim(broker)
                ? await broker.CompleteExecutionAsync(capability, new(
                    published is not null ? HomePermissionRequestState.Succeeded :
                    publicationEntered ? HomePermissionRequestState.PartiallyCompleted : HomePermissionRequestState.Cancelled,
                    published is not null ? "DEV_ROOT_PROJECT_REGISTERED" :
                    publicationEntered ? "DEV_ROOT_REGISTRATION_INSPECTION_REQUIRED" : "DEV_ROOT_NOT_REGISTERED",
                    published is not null ? "The project was registered without changing its source." :
                    publicationEntered ? "Registration could not be confirmed. The original setup was retained for recovery." :
                    "The project was not registered. No source files were changed.", []),
                    CancellationToken.None).ConfigureAwait(false)
                : await broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
            if (!terminal.Succeeded) throw new InvalidOperationException("The final project Home review did not settle: " + terminal.Code);
        }
        catch (Exception settlement) when (failure is not null) { throw new AggregateException(failure, settlement); }
        // An explicit refusal before any possible publication is a normal no-effect
        // outcome. Unknown outcomes or custody/cleanup failure must remain visible.
        if (!publicationEntered && failure is UnauthorizedAccessException) return null;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return published;
    }

    private static async Task<IOriginalDeveloperRootPublicationHold> HoldAsync(IOriginalDeveloperRootPublicationStages issuer,
        DeveloperProjectSetupCheckpoint checkpoint, CancellationToken token)
    {
        var hold = await issuer.HoldAsync(checkpoint, token).ConfigureAwait(false);
        try
        {
            if (!issuer.IsOriginalHold(checkpoint, hold) || !hold.Publication.IsWellFormed())
                throw new UnauthorizedAccessException("The configured native owner did not issue the exact original stage hold.");
            await hold.DemandCurrentAsync(token).ConfigureAwait(false);
            return hold;
        }
        catch (Exception failure)
        {
            try { await hold.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_ROOT_PUBLICATION_SCOPE", actor.ActorId, scope.Revision, actor.OrganisationId);

    private static Task<T> Track<T>(HomeDeveloperRootOnlyPreparatoryOwner.Attempt original, Func<Task<T>> source) =>
        original.Original.Track(original.Original.Invoke(source));
}

public interface IOriginalDeveloperRootFilesPublicationStages
{
    Task<IOriginalDeveloperRootFilesPublicationHold> HoldFilesForPublicationAsync(DeveloperProjectSetupCheckpoint checkpoint,
        CancellationToken token);
}

public interface IOriginalDeveloperRootFilesPublicationHold : IAsyncDisposable
{
    bool HoldsCurrent();
}
