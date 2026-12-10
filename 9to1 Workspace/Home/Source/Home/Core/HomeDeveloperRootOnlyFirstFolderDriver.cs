using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Drives only the first exact Files step. It cannot publish a complete registration,
/// expose a registered project reference, or even request a later step from the Home broker.</summary>
internal sealed class HomeDeveloperRootOnlyFirstFolderDriver : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    private readonly HomeDeveloperRootOnlyPreparatoryOwner _preparator;
    private readonly FileHomeCoreStateStore _store;
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly HomeResourceOperationBroker _broker;
    internal HomeDeveloperRootFolderReviewSource OriginalReviews { get; }
    private readonly ConditionalWeakTable<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, Pending> _reviews = new();

    internal HomeDeveloperRootOnlyFirstFolderDriver(HomeDeveloperRootOnlyPreparatoryOwner preparator,
        FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles, HomeResourceOperationBroker broker,
        HomePermissionTrustService permissions)
    {
        if (!profiles.IsBoundToStore(store) || !permissions.IsBoundToStore(store) || !broker.IsBoundToPermissions(permissions))
            throw new UnauthorizedAccessException("The exact same configured personal Home store, profile, broker and policy are required.");
        (_preparator, _store, _profiles, _broker) = (preparator, store, profiles, broker);
        OriginalReviews = new(preparator.Journal, broker);
    }

    internal sealed class Pending(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        HomeDeveloperRootFolderReviewSource.Context context)
    {
        internal HomeDeveloperRootOnlyPreparatoryOwner.Attempt OriginalAttempt { get; } = attempt;
        internal HomeDeveloperRootFolderReviewSource.Context Context { get; } = context;
        internal string? ActualRequestId;
        internal int CompletionStarted;
    }

    internal abstract record FirstFolderResult
    {
        internal sealed record Waiting : FirstFolderResult;
        internal sealed record Declined : FirstFolderResult;
        internal sealed record FolderAcknowledged(DeveloperProjectSetupCheckpoint Checkpoint) : FirstFolderResult;
    }

    // Present through the existing genuine Home review surface. Its completion
    // may merely mean "shown"; never infer a decision from the callback return.
    internal async Task<Pending> BeginOriginalAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        Func<string, CancellationToken, Task> presentOriginal, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(presentOriginal);
        if (!ReferenceEquals(attempt.Owner, _preparator) ||
            attempt.Preparation.Binding.Source is not IHomeOriginalRootFolderEffectOwner)
            throw new UnauthorizedAccessException("The exact prepared Home context and actual Files folder effect owner are required.");
        var context = await OriginalReviews.PrepareOriginalAsync(attempt.Preparation, attempt.Original, token).ConfigureAwait(false);
        var pending = new Pending(attempt, context);
        if (!_reviews.TryAdd(attempt, pending))
            throw new InvalidOperationException("The original attempt already owns its first exact folder review.");
        var approval = await OriginalReviews.RequestOriginalHumanReviewAsync(context, token).ConfigureAwait(false);
        Volatile.Write(ref pending.ActualRequestId, approval.RequestId);
        if (approval.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("The exact folder operation requires a separately pending individual Home review.");
        await attempt.Original.Track(attempt.Original.Invoke(() => presentOriginal(approval.RequestId, token))).ConfigureAwait(false);
        return pending;
    }

    internal async Task<FirstFolderResult> FinishOriginalAsync(Pending pending, CancellationToken token)
    {
        var attempt = pending.OriginalAttempt;
        if (!_reviews.TryGetValue(attempt, out var issued) || !ReferenceEquals(issued, pending) ||
            Volatile.Read(ref pending.ActualRequestId) is not { } requestId)
            throw new UnauthorizedAccessException("The same Home-issued pending folder review is required.");
        var decision = await attempt.Original.Track(attempt.Original.Invoke(() =>
            _broker.GetAuthorizationAsync(requestId, token))).ConfigureAwait(false);
        if (decision.RequestId != requestId) throw new UnauthorizedAccessException("Home returned a different review.");
        if (decision.State == HomePermissionRequestState.PendingApproval) return new FirstFolderResult.Waiting();
        if (Interlocked.Exchange(ref pending.CompletionStarted, 1) != 0)
            throw new InvalidOperationException("This exact root-folder decision was already consumed or attempted.");
        var claim = await OriginalReviews.ClaimOriginalHumanApprovalAsync(pending.Context, token).ConfigureAwait(false);
        if (claim is null) return new FirstFolderResult.Declined();
        await using (claim.ConfigureAwait(false))
        {
            var acknowledged = await OriginalReviews.RunApprovedOriginalFolderAsync(claim, _store, _profiles, token).ConfigureAwait(false);
            if (acknowledged.Revision != 3 || acknowledged.Observations[0].State != DeveloperProjectSetupStepState.Acknowledged ||
                acknowledged.Observations.Skip(1).Any(step => step.State != DeveloperProjectSetupStepState.NotStarted))
                throw new InvalidDataException("This driver can acknowledge only the original first folder operation.");
            return new FirstFolderResult.FolderAcknowledged(acknowledged);
        }
    }

    public string ResourceKind => OriginalReviews.ResourceKind;
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => OriginalReviews.TryGet(appId, actionId);
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken token) => OriginalReviews.EvaluateAsync(actor, actionId, scope, token);
    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string actionId, ResourceScope scope) => OriginalReviews.IsIssuedOriginalWrite(context, actor, actionId, scope);
    public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken token)
        => OriginalReviews.EvaluateOriginalWriteAsync(context, actor, actionId, scope, token);
}
