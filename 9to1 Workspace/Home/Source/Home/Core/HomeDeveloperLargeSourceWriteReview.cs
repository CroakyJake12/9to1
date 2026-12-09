using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>The exact live Home WRITE claim for one native reviewed section. No
/// caller can mint or replay it and neither READ nor staging authorizes a swap.</summary>
public sealed class HomeOriginalLargeSourceWriteEntry
{
    private readonly HomeDeveloperLargeSourceWriteReview _owner;
    private readonly HomeClaimedResourceAttestation _claim;
    private readonly DeveloperExactFileReadBinding _exact;
    private readonly DeveloperLargeSourceSectionReview _review;
    private int _commitReserved;
    private int _commitEntered;
    internal HomeOriginalLargeSourceWriteEntry(HomeDeveloperLargeSourceWriteReview owner,
        HomeClaimedResourceAttestation claim, DeveloperExactFileReadBinding exact, DeveloperLargeSourceSectionReview review) =>
        (_owner, _claim, _exact, _review) = (owner, claim, exact, review);
    internal bool CommitEntered => Volatile.Read(ref _commitEntered) != 0;

    public Task DemandStageAsync(DeveloperExactFileReadBinding exact, DeveloperLargeSourceSectionReview review,
        CancellationToken token) => _owner.DemandClaimAsync(this, _claim, exact, review,
            ReferenceEquals(_exact, exact) && ReferenceEquals(_review, review), token);

    public Task<T> RunFinalOriginalSwapAsync<T>(DeveloperExactFileReadBinding exact, DeveloperLargeSourceSectionReview review,
        Func<T> finiteNativeSwap, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(finiteNativeSwap);
        if (!ReferenceEquals(exact, _exact) || !ReferenceEquals(review, _review) ||
            Interlocked.CompareExchange(ref _commitReserved, 1, 0) != 0)
            throw new UnauthorizedAccessException("Only the exact reviewed original large-source swap may start once.");
        return _owner.RunFinalAsync(this, _claim, exact, review, () =>
        {
            Volatile.Write(ref _commitEntered, 1);
            return finiteNativeSwap();
        }, token);
    }
}

public sealed class HomeDeveloperLargeSourceWriteReview(FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
    HomeResourceOperationBroker broker, HomeDeveloperProjectReadAdmissionSource reads,
    Func<IDeveloperProjectOriginalReadSelectionSource> configuredSelections,
    Func<IOriginalLargeSourceSectionPublisher> configuredNative)
    : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    public const string Action = "dev.project.source.edit-section";
    public string ResourceKind => "dev.project.file-section";
    private readonly ConditionalWeakTable<DeveloperLargeSourceSectionReview, Context> _reviews = new();
    private readonly ConditionalWeakTable<HomeOriginalLargeSourceWriteEntry, Context> _held = new();

    private sealed record Context(AuthenticatedResourceActor Actor, DeveloperExactFileReadBinding Exact,
        IDeveloperProjectOriginalReadAdmission Content, DeveloperLargeSourceSectionReview Review, ResourceScope OriginalScope,
        JsonElement Arguments) : IOriginalCanonicalWriteContext;

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => appId == "dev" && actionId == Action
        ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false, RequiresPerActionApproval: true) : null;

    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken token) => ValueTask.FromResult(Decision(actor, scope, false));

    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope) => context is Context actual && actual.Actor == actor && actionId == Action && actual.OriginalScope == scope &&
        _reviews.TryGetValue(actual.Review, out var issued) && ReferenceEquals(issued, actual) &&
        configuredNative().IsIssuedOriginalLargeSourceReview(actual.Exact, actual.Content, actual.Review);

    public async ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string actionId, ResourceScope scope, CancellationToken token)
    {
        if (context is not Context actual || !IsIssuedOriginalWrite(actual, actor, actionId, scope))
            return Decision(actor, scope, false);
        try { await DemandCurrentFileVersionAsync(actual.Exact, token).ConfigureAwait(false); }
        catch (DeveloperOriginalLargeSourceChangedException) { return Decision(actor, scope, false); }
        await DemandCurrentAsync(actual, token).ConfigureAwait(false);
        return Decision(actor, scope, true);
    }

    public async Task DemandCurrentFileVersionAsync(DeveloperExactFileReadBinding exact, CancellationToken token)
    {
        if (configuredSelections() is not IDeveloperExactFileContentSelectionSource selection ||
            !selection.IsIssuedOriginalExactFileBinding(exact))
            throw new UnauthorizedAccessException("The same retained original file selection is required.");
        if (!await selection.RevalidateOriginalExactFileBindingAsync(exact, token).ConfigureAwait(false))
            throw new DeveloperOriginalLargeSourceChangedException();
    }

    public async Task<string?> ReviewAndApplyAsync(DeveloperExactFileReadBinding exact, IDeveloperProjectOriginalReadAdmission content,
        DeveloperLargeSourceSectionReview review, Func<string, CancellationToken, Task> present, CancellationToken token)
    {
        if (!profiles.IsBoundToStore(store))
            throw new UnauthorizedAccessException("The configured Home profile and WRITE owner differ.");
        var actor = await profiles.GetCurrentAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("A current Home profile is required.");
        await configuredSelections().RevalidateOriginalAsync(exact.Selection, actor, token).ConfigureAwait(false);
        await reads.ValidateExactFileContentAdmissionAsync(exact, content, token).ConfigureAwait(false);
        if (!configuredNative().IsIssuedOriginalLargeSourceReview(exact, content, review))
            throw new UnauthorizedAccessException("The configured native owner did not issue this selected range review.");
        var arguments = JsonSerializer.SerializeToElement(new
        {
            file = exact.Target.RelativePath, revision = review.OriginalSha256, after = review.ReplacementSha256,
            review.OriginalBytes, review.ReplacementBytes, rangeStart = review.Edit.Offset,
            beforeSection = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(review.Edit.OriginalSection))),
            afterSection = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(review.Edit.ReplacementSection)))
        });
        var digest = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(arguments.GetRawText()))).ToLowerInvariant();
        var scopes = configuredSelections().GetOriginalReadScopes(exact.Selection);
        var root = scopes.Single(scope => scope.Access == ResourceAccess.Read);
        var scope = new ResourceScope(ResourceKind, root.Id + ":" + exact.Target.RelativePath, digest, ResourceAccess.Write);
        var actual = new Context(actor, exact, content, review, scope, arguments);
        if (!_reviews.TryAdd(review, actual)) throw new UnauthorizedAccessException("The exact large-file review already began.");
        var firstByte = checked(review.Edit.Offset + 1);
        var lastByte = checked(review.Edit.Offset + System.Text.Encoding.UTF8.GetByteCount(review.Edit.OriginalSection));
        var summary = $"Save the reviewed changes to bytes {firstByte:N0}–{lastByte:N0} in {exact.Target.RelativePath}. " +
            "All bytes outside this section stay unchanged.";
        var request = await broker.AuthorizeOriginalWriteForActorAsync(actor, actual, "dev", Action, [scope], arguments,
            summary, null,
            "dev:original-section-edit:" + digest, token).ConfigureAwait(false);
        if (request.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("The selected large-file write requires its own individual review.");
        await present(request.RequestId, token).ConfigureAwait(false);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var decision = await broker.GetAuthorizationAsync(request.RequestId, token).ConfigureAwait(false);
            if (decision.RequestId != request.RequestId) throw new UnauthorizedAccessException("Different large-file review returned.");
            if (decision.State == HomePermissionRequestState.Denied && decision.Code == "HOME_PERMISSION_DENIED") return null;
            if (decision.State == HomePermissionRequestState.Approved && decision.IsAllowed) break;
            if (decision.State != HomePermissionRequestState.PendingApproval || DateTimeOffset.UtcNow >= deadline)
                throw new UnauthorizedAccessException("The exact large-file review is no longer available.");
            await Task.Delay(750, token).ConfigureAwait(false);
        }

        await DemandCurrentBeforeBeginAsync().ConfigureAwait(false);
        var capability = await broker.BeginExecutionCapabilityAsync(request.RequestId, arguments, token).ConfigureAwait(false);
        if (capability is null)
        {
            await DemandCurrentBeforeBeginAsync().ConfigureAwait(false);
            throw new UnauthorizedAccessException("The exact section-write Home capability was not issued.");
        }
        HomeOriginalLargeSourceWriteEntry? entry = null;
        string? actualDigest = null;
        Exception? failure = null;
        try
        {
            // Reobserve freshness as a result before entering the native WRITE.
            // On exact stale, retire this still-unclaimed handle below before reporting
            // a clean no-write outcome; unknown admission/commit errors still fault.
            await DemandCurrentFileVersionAsync(exact, token).ConfigureAwait(false);
            var claim = await broker.ClaimExecutionObservedAsync(capability, "dev", Action, [scope], arguments, token).ConfigureAwait(false);
            var attested = broker.CaptureClaimedAttestation(capability);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != actor ||
                attested is null || attested.Policy != TryGet("dev", Action))
                throw new UnauthorizedAccessException("The independently reviewed original large source WRITE was not claimed.");
            var completion = await capability.AcquireCommitCompletionLeaseAsync(broker, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The original large source WRITE completion entry is unavailable.");
            await using (completion.ConfigureAwait(false))
            {
                entry = new(this, attested, exact, review);
                _held.Add(entry, actual);
                try
                {
                    var observed = await configuredNative().ApplyOriginalLargeSourceSectionAsync(exact, content, review, entry, token).ConfigureAwait(false);
                    if (!entry.CommitEntered || observed != review.ReplacementSha256)
                        throw new IOException("The exact original native section write was not verified.");
                    actualDigest = observed;
                }
                finally { _held.Remove(entry); }
            }
        }
        catch (Exception error) { failure = error; }
        try
        {
            var terminal = capability.IsUncompletedClaim(broker)
                ? await broker.CompleteExecutionAsync(capability,
                    new(actualDigest is not null ? HomePermissionRequestState.Succeeded :
                        entry?.CommitEntered == true ? HomePermissionRequestState.PartiallyCompleted : HomePermissionRequestState.Cancelled,
                        actualDigest is not null ? "DEV_LARGE_SECTION_SAVED" :
                            entry?.CommitEntered == true ? "DEV_LARGE_SECTION_INSPECTION_REQUIRED" : "DEV_LARGE_SECTION_NOT_SAVED",
                        actualDigest is not null ? "The reviewed section was saved." :
                            entry?.CommitEntered == true ? "The write could not be confirmed; the exact original was retained for recovery." :
                            "Nothing was saved.", []), CancellationToken.None).ConfigureAwait(false)
                : await broker.AbortUnclaimedExecutionAsync(capability, CancellationToken.None).ConfigureAwait(false);
            if (!terminal.Succeeded) throw new InvalidOperationException("The large-source WRITE claim did not settle: " + terminal.Code);
        }
        catch (Exception close) when (failure is not null) { throw new AggregateException(failure, close); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return actualDigest;

        async Task DemandCurrentBeforeBeginAsync()
        {
            try { await DemandCurrentFileVersionAsync(exact, token).ConfigureAwait(false); }
            catch (DeveloperOriginalLargeSourceChangedException)
            {
                // Terminally retire only this exact still-approved and unclaimed intent
                // before translating it to an ordinary no-write result.
                await broker.WithdrawStaleLargeSourceReviewAsync(request.RequestId, actual, arguments,
                    CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
    }

    internal async Task DemandClaimAsync(HomeOriginalLargeSourceWriteEntry entry, HomeClaimedResourceAttestation claim,
        DeveloperExactFileReadBinding exact, DeveloperLargeSourceSectionReview review, bool exactRequest, CancellationToken token)
    {
        if (!exactRequest || !_held.TryGetValue(entry, out var actual) || !ReferenceEquals(actual.Exact, exact) ||
            !ReferenceEquals(actual.Review, review))
            throw new UnauthorizedAccessException("The exact retained large source section WRITE is not current.");
        await DemandCurrentAsync(actual, token).ConfigureAwait(false);
        await using var lease = await broker.AcquireClaimedResourceLeaseAsync(store, profiles, [claim], token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The same original large source WRITE is unavailable.");
        if (!await lease.IsCurrentAsync(token).ConfigureAwait(false) || !_held.TryGetValue(entry, out var current) ||
            !ReferenceEquals(actual, current))
            throw new UnauthorizedAccessException("The exact original large source WRITE retired.");
    }

    internal async Task<T> RunFinalAsync<T>(HomeOriginalLargeSourceWriteEntry entry, HomeClaimedResourceAttestation claim,
        DeveloperExactFileReadBinding exact, DeveloperLargeSourceSectionReview review, Func<T> nativeSwap, CancellationToken token)
    {
        await DemandClaimAsync(entry, claim, exact, review, true, token).ConfigureAwait(false);
        await using var lease = await broker.AcquireClaimedResourceLeaseAsync(store, profiles, [claim], token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Home did not hold the final original large source swap.");
        if (!await lease.IsCurrentAsync(token).ConfigureAwait(false) || !_held.TryGetValue(entry, out var current) ||
            !ReferenceEquals(current.Exact, exact) || !ReferenceEquals(current.Review, review))
            throw new UnauthorizedAccessException("The exact final Home WRITE authorization retired.");
        token.ThrowIfCancellationRequested();
        return nativeSwap();
    }

    private async Task DemandCurrentAsync(Context actual, CancellationToken token)
    {
        if (await profiles.GetCurrentAsync(token).ConfigureAwait(false) != actual.Actor ||
            !configuredNative().IsIssuedOriginalLargeSourceReview(actual.Exact, actual.Content, actual.Review))
            throw new UnauthorizedAccessException("The exact selected author and native large source review changed.");
        await configuredSelections().RevalidateOriginalAsync(actual.Exact.Selection, actual.Actor, token).ConfigureAwait(false);
        await reads.ValidateExactFileContentAdmissionAsync(actual.Exact, actual.Content, token).ConfigureAwait(false);
    }
    private static ResourceAccessDecision Decision(AuthenticatedResourceActor actor, ResourceScope scope, bool allowed) =>
        new(allowed, "HOME_ORIGINAL_LARGE_SOURCE_WRITE", actor.ActorId, scope.Revision, actor.OrganisationId);
}


public interface IOriginalLargeSourceSectionPublisher : IDeveloperLargeSourceSectionReviewSource
{
    Task<string> ApplyOriginalLargeSourceSectionAsync(DeveloperExactFileReadBinding exact,
        IDeveloperProjectOriginalReadAdmission content, DeveloperLargeSourceSectionReview review,
        HomeOriginalLargeSourceWriteEntry settledWrite, CancellationToken token);
}
/// <summary>Connects only the single captured original section-write owner to Home's native routes.</summary>
public sealed class HomeDeveloperLargeSourceWriteChannel(Func<HomeDeveloperLargeSourceWriteReview?> configured)
    : IOriginalCanonicalWriteResolver, IHomeActionPolicySource
{
    public string ResourceKind => "dev.project.file-section";
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) => configured()?.TryGet(appId, actionId);
    public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
        string action, ResourceScope scope) => configured()?.IsIssuedOriginalWrite(context, actor, action, scope) == true;
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
        ResourceScope scope, CancellationToken token) => ValueTask.FromResult(new ResourceAccessDecision(false,
            "ORIGINAL_LARGE_SOURCE_ONLY", actor.ActorId, scope.Revision, actor.OrganisationId));
    public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
        AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token) =>
        configured()?.EvaluateOriginalWriteAsync(context, actor, action, scope, token) ?? EvaluateAsync(actor, action, scope, token);
}
