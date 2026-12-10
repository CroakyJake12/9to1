using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Native Git enrollment changes only Build metadata. It does not reuse
/// Git process permission to authorise that update or grant any source write.</summary>
public sealed class HomeDeveloperGitEnrollmentReview(FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
    HomeResourceOperationBroker broker, Func<IDeveloperProjectOriginalReadSelectionSource> configuredSelections,
    Func<IDeveloperOriginalGitEnrollmentEvidence, IDeveloperProjectOriginalReadSelection, AuthenticatedResourceActor,
        CancellationToken, Task<bool>> demandOriginalEvidence) : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    public const string ActionId = "dev.project.git.enroll";
    public const string ScopeKind = "dev.project.git-binding";
    public string ResourceKind => ScopeKind;
    private readonly ConcurrentDictionary<IDeveloperOriginalGitEnrollmentEvidence, Context> _reviews = new(ReferenceEqualityComparer.Instance);
    private readonly ConditionalWeakTable<IDeveloperOriginalGitEnrollmentEvidence, object> _started = new();

    private sealed record Context(AuthenticatedResourceActor Actor, IDeveloperOriginalGitEnrollmentEvidence Evidence,
        IDeveloperProjectOriginalReadSelection Selection, ResourceScope OriginalScope, JsonElement Arguments)
        : IOriginalCanonicalWriteContext;

    /// <summary>Privately issued and non-replayable. The canonical metadata owner
    /// calls this with its finite original atomic rename, never with general work.</summary>
    public sealed class OriginalCommit
    {
        private readonly IDeveloperOriginalGitEnrollmentEvidence _evidence;
        private readonly Func<Action, CancellationToken, Task> _final;
        private readonly Func<CancellationToken, Task> _demand;
        private int _state;
        internal OriginalCommit(IDeveloperOriginalGitEnrollmentEvidence evidence, Func<CancellationToken, Task> demand, Func<Action, CancellationToken, Task> final)
            => (_evidence, _demand, _final) = (evidence, demand, final);
        internal bool Entered => Volatile.Read(ref _state) >= 2;
        internal bool Finished => Volatile.Read(ref _state) == 3;
        public Task DemandCurrentAsync(IDeveloperOriginalGitEnrollmentEvidence evidence, CancellationToken token) =>
            ReferenceEquals(evidence, _evidence) ? _demand(token) :
                throw new UnauthorizedAccessException("This approval belongs to another Git enrollment.");
        public Task PublishFinalAsync(IDeveloperOriginalGitEnrollmentEvidence evidence, Action originalAtomicRename, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(originalAtomicRename);
            if (!ReferenceEquals(evidence, _evidence) || Interlocked.CompareExchange(ref _state, 1, 0) != 0)
                throw new UnauthorizedAccessException("This reviewed repository link can only be applied once.");
            return _final(() =>
            {
                Volatile.Write(ref _state, 2);
                originalAtomicRename();
                Volatile.Write(ref _state, 3);
            }, token);
        }
    }

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => appId == "dev" && actionId == ActionId
        ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope,
        CancellationToken token) => ValueTask.FromResult(Decision(actor, scope, false));

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string actionId, ResourceScope scope) => context is Context actual && actor == actual.Actor &&
        actionId == ActionId && scope == actual.OriginalScope &&
        _reviews.TryGetValue(actual.Evidence, out var retained) && ReferenceEquals(retained, actual) &&
        configuredSelections().IsIssuedOriginal(actual.Selection);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken token)
    {
        if (context is not Context actual || !IsIssuedOriginalWrite(actual, actor, actionId, scope))
            return Decision(actor, scope, false);
        return Decision(actor, scope, await IsCurrentAsync(actual, token).ConfigureAwait(false));
    }

    public async Task<bool> ReviewAndPublishAsync(IDeveloperOriginalGitEnrollmentEvidence evidence,
        IDeveloperProjectOriginalReadSelection selection, Func<string, CancellationToken, Task<bool>> presentReview,
        Func<OriginalCommit, CancellationToken, Task> publishOriginal, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(presentReview);
        ArgumentNullException.ThrowIfNull(publishOriginal);
        if (!profiles.IsBoundToStore(store))
            throw new UnauthorizedAccessException("The actual Home developer review is unavailable.");
        var actor = await profiles.GetCurrentAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Retain the original local profile before linking Git.");
        var source = configuredSelections();
        if (!source.IsIssuedOriginal(selection) || !await demandOriginalEvidence(evidence, selection, actor, token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Reopen the exact originally inspected Build project.");
        var root = source.GetOriginalReadScopes(selection).Single(value => value.Access == ResourceAccess.Read);
        var args = JsonSerializer.SerializeToElement(new
        {
            evidence.WorkspaceId, evidence.ProjectId, evidence.RootId, evidence.WorkspaceRevision,
            evidence.ProjectRevision, evidence.OriginalFilesStoreId, evidence.ObservedGitOperationId,
            evidence.NativeRepositoryId, evidence.FullReference, evidence.CommitObjectId,
            rootId = root.Id, rootRevision = root.Revision
        });
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(args))).ToLowerInvariant();
        var scope = new ResourceScope(ScopeKind, root.Id, digest, ResourceAccess.Write);
        var context = new Context(actor, evidence, selection, scope, args);
        if (!_started.TryAdd(evidence, new object()) || !_reviews.TryAdd(evidence, context))
            throw new UnauthorizedAccessException("The exact local Git enrollment review already started.");

        string? requestId = null;
        try
        {
            var submitted = await broker.AuthorizeOriginalWriteForActorAsync(actor, context, "dev", ActionId, [scope], args,
                "Link this saved Build project to the inspected Git worktree. Project source and the checked-out branch stay unchanged.",
                null, "dev:git-enroll:" + digest, token).ConfigureAwait(false);
            requestId = submitted.RequestId;
            if (submitted.State != HomePermissionRequestState.PendingApproval)
                throw new UnauthorizedAccessException("Linking Git needs its own one-time approval.");
            if (!await presentReview(requestId, token).ConfigureAwait(false)) return false;
            var choice = await broker.GetAuthorizationAsync(requestId, token).ConfigureAwait(false);
            // Recorded refusal is normal no-effect settlement. Unexpected or non-one-time
            // approval still fails closed; a caller cannot substitute trust for explicit Accept.
            if (choice.State is HomePermissionRequestState.Denied or HomePermissionRequestState.Blocked or HomePermissionRequestState.Cancelled)
                return false;
            if (choice.State != HomePermissionRequestState.Approved || !choice.IsAllowed ||
                choice.RequestId != requestId || choice.Code != "HOME_PERMISSION_ACCEPTED")
                throw new UnauthorizedAccessException("The exact Git enrollment was not approved.");

            var capability = await broker.BeginExecutionCapabilityAsync(requestId, args, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The approved Git enrollment was not retained.");
            OriginalCommit? entry = null;
            Exception? failure = null;
            var published = false;
            try
            {
                var claim = await broker.ClaimExecutionObservedAsync(capability, "dev", ActionId, [scope], args, token).ConfigureAwait(false);
                var attestation = broker.CaptureClaimedAttestation(capability);
                if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor || attestation is null ||
                    attestation.Policy != TryGet("dev", ActionId))
                    throw new UnauthorizedAccessException("No original Git enrollment claim was issued.");
                var complete = await capability.AcquireCommitCompletionLeaseAsync(broker, token).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("The original Git enrollment completion is unavailable.");
                await using (complete.ConfigureAwait(false))
                {
                    async Task DemandAsync(CancellationToken ct)
                    {
                        if (!await IsCurrentAsync(context, ct).ConfigureAwait(false))
                            throw new UnauthorizedAccessException("The exact original Worktree review changed.");
                        await using var lease = await broker.AcquireClaimedResourceLeaseAsync(store, profiles, [attestation], ct).ConfigureAwait(false)
                            ?? throw new UnauthorizedAccessException("The exact Git enrollment approval retired.");
                        if (!await lease.IsCurrentAsync(ct).ConfigureAwait(false))
                            throw new UnauthorizedAccessException("The exact Git enrollment approval changed.");
                    }
                    entry = new(evidence, DemandAsync, async (rename, ct) =>
                    {
                        if (!await IsCurrentAsync(context, ct).ConfigureAwait(false))
                            throw new UnauthorizedAccessException("The exact original Worktree review changed.");
                        await using var lease = await broker.AcquireClaimedResourceLeaseAsync(store, profiles, [attestation], ct).ConfigureAwait(false)
                            ?? throw new UnauthorizedAccessException("Home did not retain the final Git enrollment.");
                        if (!await lease.IsCurrentAsync(ct).ConfigureAwait(false))
                            throw new UnauthorizedAccessException("The final Git enrollment approval retired.");
                        ct.ThrowIfCancellationRequested();
                        rename();
                    });
                    await publishOriginal(entry, token).ConfigureAwait(false);
                    if (!entry.Finished) throw new IOException("The canonical Build metadata did not publish its exact Git link.");
                    published = true;
                }
            }
            catch (Exception error) { failure = error; }
            try
            {
                var result = capability.IsUncompletedClaim(broker)
                    ? await broker.CompleteExecutionAsync(capability, new(
                        published ? HomePermissionRequestState.Succeeded :
                        entry?.Entered == true ? HomePermissionRequestState.PartiallyCompleted : HomePermissionRequestState.Cancelled,
                        published ? "DEV_GIT_ENROLLMENT_SAVED" : entry?.Entered == true ? "DEV_GIT_ENROLLMENT_REOPEN" : "DEV_GIT_ENROLLMENT_NOT_SAVED",
                        published ? "Saved the exact Build Git worktree link." : "The original Git enrollment did not finish. Reopen before retrying.",
                        published ? [new(scope.Kind, scope.Id)] : []), CancellationToken.None).ConfigureAwait(false)
                    : await broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
                if (!result.Succeeded) throw new InvalidOperationException("The original Git enrollment audit did not settle.");
            }
            catch (Exception audit) when (failure is not null) { throw new AggregateException(failure, audit); }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return published;
        }
        finally
        {
            try
            {
                if (requestId is not null)
                    await broker.WithdrawOriginalDeveloperGitEnrollmentAsync(requestId, actor, scope, args).ConfigureAwait(false);
            }
            finally { _reviews.TryRemove(evidence, out _); }
        }
    }

    private async Task<bool> IsCurrentAsync(Context context, CancellationToken token)
    {
        if (!_reviews.TryGetValue(context.Evidence, out var retained) || !ReferenceEquals(retained, context) ||
            await profiles.GetCurrentAsync(token).ConfigureAwait(false) != context.Actor ||
            !configuredSelections().IsIssuedOriginal(context.Selection))
            return false;
        await configuredSelections().RevalidateOriginalAsync(context.Selection, context.Actor, token).ConfigureAwait(false);
        return await demandOriginalEvidence(context.Evidence, context.Selection, context.Actor, token).ConfigureAwait(false);
    }

    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_GIT_ENROLLMENT", actor.ActorId, scope.Revision, actor.OrganisationId);
}

/// <summary>Expose only the single retained Linux enrollment authority to Home policy resolution.</summary>
public sealed class HomeDeveloperGitEnrollmentChannel(Func<HomeDeveloperGitEnrollmentReview?> configured)
    : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    public string ResourceKind => HomeDeveloperGitEnrollmentReview.ScopeKind;
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => configured()?.TryGet(appId, actionId);
    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string action, ResourceScope scope) => configured()?.IsIssuedOriginalWrite(context, actor, action, scope) == true;
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
        ResourceScope scope, CancellationToken token) => ValueTask.FromResult(new ResourceAccessDecision(false,
            "ORIGINAL_GIT_ENROLLMENT_ONLY", actor.ActorId, scope.Revision, actor.OrganisationId));
    public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token) =>
        configured()?.EvaluateOriginalWriteAsync(context, actor, action, scope, token) ?? EvaluateAsync(actor, action, scope, token);
}
