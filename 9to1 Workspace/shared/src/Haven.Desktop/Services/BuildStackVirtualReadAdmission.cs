#if !ANDROID
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using HavenOS.Apps.Stacks.NativeUI;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using PermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;
using SelectedSource = Haven.Desktop.Services.NativeHomeFilesStackReadSource.SelectedVirtualSource;

namespace Haven.Desktop.Services;

/// <summary>Configured owner for exact Stacks-backed Build READ offers. This registry
/// admits only a live, privately issued Stacks selection; it does not itself approve a read.</summary>
internal sealed class BuildStackVirtualReadOwner : ICanonicalResourceAccessResolver, IHomeActionPolicySource
{
    internal const string AppId = "dev";
    internal const string Action = "dev.project.stacks-virtual.read";
    private const int MaximumOffers = 64;
    private readonly object _gate = new();
    private readonly Dictionary<string, Offer> _originals = new(StringComparer.Ordinal);
    public string ResourceKind => "dev.project.stacks-virtual.source";

    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == AppId && actionId == Action
            ? new(PermissionRisk.Routine, IsReversible: true, HasExternalSideEffects: false, RequiresPerActionApproval: true)
            : null;

    internal sealed class Offer(SelectedSource original, ResourceScope scope, JsonElement arguments)
    {
        internal SelectedSource Original { get; } = original;
        internal ResourceScope Scope { get; } = scope;
        internal JsonElement Arguments { get; } = arguments;
    }

    internal Offer RegisterOriginal(SelectedSource original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var identity = original.StackSelection.Identity;
        if (!original.IsOriginalCurrent || original.FilesStoreId == Guid.Empty ||
            original.BackingFolderId.Value == Guid.Empty || identity.SelectionId == Guid.Empty ||
            identity.ProjectId == Guid.Empty || identity.DomainId == Guid.Empty || identity.RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(identity.Path) || identity.Path.Length > 2048)
            throw new UnauthorizedAccessException("The selected Stacks source is not current.");

        // Only detached scalar intent is submitted to Home. The real offer, source, and
        // reader stay in this process. No byte buffers, physical roots, or UI bearer IDs.
        var arguments = JsonSerializer.SerializeToElement(new
        {
            Kind = ResourceKind, Operation = Action, original.FilesStoreId,
            BackingFolderId = original.BackingFolderId.Value,
            identity.SelectionId, identity.ProjectId, identity.DomainId, identity.RevisionId,
            identity.RevisionSequence, identity.Path
        });
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(arguments.GetRawText())));
        var scope = new ResourceScope(ResourceKind, $"stacks:{identity.ProjectId:D}:{identity.DomainId:D}:{revision}",
            revision, ResourceAccess.Read);
        var offer = new Offer(original, scope, arguments);
        lock (_gate)
        {
            if (_originals.Count >= MaximumOffers || !_originals.TryAdd(scope.Id, offer))
                throw new InvalidOperationException("Finish an existing Stacks source review first.");
        }
        return offer;
    }

    internal bool IsCurrent(Offer offer)
    {
        lock (_gate)
            return _originals.TryGetValue(offer.Scope.Id, out var held) && ReferenceEquals(held, offer) &&
                held.Original.IsOriginalCurrent;
    }

    internal void Retire(Offer offer)
    {
        lock (_gate)
            if (_originals.TryGetValue(offer.Scope.Id, out var held) && ReferenceEquals(held, offer))
                _originals.Remove(offer.Scope.Id);
    }

    public async ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string actionId,
        ResourceScope scope, CancellationToken cancellationToken)
    {
        Offer? original;
        lock (_gate) _originals.TryGetValue(scope.Id, out original);
        var current = false;
        if (original is not null && actionId == Action && original.Scope == scope && original.Original.Actor == actor &&
            IsCurrent(original))
        {
            try
            {
                await original.Original.StackSelection.ValidateOriginalAsync(cancellationToken).ConfigureAwait(false);
                current = IsCurrent(original);
            }
            catch (UnauthorizedAccessException) { } // The actual Stacks source retired. No fallback.
        }
        return new(current, current ? "BUILD_STACK_VIRTUAL_SOURCE_CURRENT" : "BUILD_STACK_VIRTUAL_SOURCE_REFUSED",
            actor.ActorId, scope.Revision, actor.OrganisationId);
    }
}

/// <summary>Read-only Build consumer over the same Home actor, per-action approval and
/// original virtual reader. No writable document, physical Build route, or implicit grant.</summary>
internal sealed class BuildStackVirtualReadAdmission
{
    private readonly BuildStackVirtualReadOwner _owner;
    private readonly FileHomeCoreStateStore _store;
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly HomeResourceOperationBroker _broker;

    internal BuildStackVirtualReadAdmission(BuildStackVirtualReadOwner owner, FileHomeCoreStateStore store,
        HomeLocalProfileIdentity profiles, ResourceAuthorizationService resources,
        HomePermissionTrustService permissions, HomeResourceOperationBroker broker)
    {
        if (!resources.IsBoundToActorSource(profiles) || !broker.IsBoundToOriginalComposition(resources, permissions))
            throw new UnauthorizedAccessException("Retain the original Home approval composition.");
        _owner = owner; _store = store; _profiles = profiles; _broker = broker;
    }

    internal sealed class Prepared(BuildStackVirtualReadAdmission issuer, BuildStackVirtualReadOwner.Offer offer,
        HomePermissionAuthorization review)
    {
        private int _begun;
        internal BuildStackVirtualReadAdmission Issuer { get; } = issuer;
        internal BuildStackVirtualReadOwner.Offer Offer { get; } = offer;
        internal HomePermissionAuthorization Review { get; } = review;
        internal bool TryBegin() => Interlocked.CompareExchange(ref _begun, 1, 0) == 0;
    }

    internal sealed record ReadOnlyDocument(StackBorrowedSourceBytes Source, CancellationToken OriginalRevocation);

    internal async Task<Prepared?> PrepareAsync(SelectedSource original, string reviewSession, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(reviewSession))
            throw new ArgumentException("The existing native Build review session is required.", nameof(reviewSession));
        var offer = _owner.RegisterOriginal(original);
        var retained = false;
        HomePermissionAuthorization? review = null;
        try
        {
            review = await _broker.AuthorizeForActorAsync(original.Actor, BuildStackVirtualReadOwner.AppId,
                BuildStackVirtualReadOwner.Action, [offer.Scope], offer.Arguments,
                $"Open {ReviewLabel(original.StackSelection.Identity.Path)} from {ReviewLabel(original.StackSelection.ProjectName)} / {ReviewLabel(original.StackSelection.DomainName)} in Build for reading only.",
                backupId: null, sessionId: reviewSession,
                cancellationToken: token).ConfigureAwait(false);
            if (!_owner.IsCurrent(offer) ||
                review.State is not (HomePermissionRequestState.PendingApproval or HomePermissionRequestState.Approved))
                return null;
            retained = true;
            return new(this, offer, review);
        }
        finally
        {
            if (!retained)
            {
                _owner.Retire(offer);
                if (review is { State: HomePermissionRequestState.PendingApproval or HomePermissionRequestState.Approved })
                    await _broker.WithdrawOriginalStacksBuildReadAsync(review.RequestId, original.Actor, offer.Scope, offer.Arguments)
                        .ConfigureAwait(false);
            }
        }
    }

    private static string ReviewLabel(string value)
    {
        var text = new string(value.Where(c => !char.IsControl(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(96).ToArray());
        return text.Length == 0 ? "(unnamed)" : text;
    }

    // Source loss or user cancel makes the original offer ineligible, including a late Home approve.
    internal void Abandon(Prepared prepared)
    {
        if (ReferenceEquals(prepared.Issuer, this)) _owner.Retire(prepared.Offer);
    }

    internal Task WithdrawUnclaimedAsync(Prepared prepared)
    {
        if (!ReferenceEquals(prepared.Issuer, this))
            throw new UnauthorizedAccessException("The review belongs to another Build owner.");
        Abandon(prepared);
        return _broker.WithdrawOriginalStacksBuildReadAsync(prepared.Review.RequestId, prepared.Offer.Original.Actor,
            prepared.Offer.Scope, prepared.Offer.Arguments);
    }

    internal async Task<ReadOnlyDocument?> ReadAfterReviewAsync(Prepared original, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!ReferenceEquals(original.Issuer, this))
            throw new UnauthorizedAccessException("The review belongs to another Build owner.");
        var offer = original.Offer;
        var source = offer.Original;
        if (!_owner.IsCurrent(offer)) { _owner.Retire(offer); return null; }
        using var effective = CancellationTokenSource.CreateLinkedTokenSource(token, source.StackSelection.OriginalRevocation);
        var current = effective.Token;
        var approval = await _broker.GetAuthorizationAsync(original.Review.RequestId, current).ConfigureAwait(false);
        if (approval.State == HomePermissionRequestState.PendingApproval) return null;
        if (approval.State != HomePermissionRequestState.Approved || !approval.IsAllowed)
        { _owner.Retire(offer); return null; }
        if (!original.TryBegin()) return null;

        try
        {
            if (!_owner.IsCurrent(offer)) return null;
            var capability = await _broker.BeginExecutionCapabilityAsync(original.Review.RequestId, offer.Arguments, current)
                .ConfigureAwait(false);
            if (capability is null) return null;
            var claim = await _broker.ClaimExecutionObservedAsync(capability, BuildStackVirtualReadOwner.AppId,
                BuildStackVirtualReadOwner.Action, [offer.Scope], offer.Arguments, current).ConfigureAwait(false);
            if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != source.Actor)
                return null;

            StackBorrowedSourceBytes actual;
            try
            {
                var attestation = _broker.CaptureClaimedAttestation(capability)
                    ?? throw new UnauthorizedAccessException("The exact individual Home approval is unavailable.");
                // Verify current Home claim, release its lock, then invoke the independent Stacks owner.
                await RequireClaimAsync(attestation, current).ConfigureAwait(false);
                if (!_owner.IsCurrent(offer)) throw new UnauthorizedAccessException("The Stacks source retired.");
                actual = await source.StackSelection.ReadOriginalAsync(current).ConfigureAwait(false);
                if (actual.Identity != source.StackSelection.Identity || !_owner.IsCurrent(offer))
                    throw new UnauthorizedAccessException("The selected Stacks source changed.");
                // Never call Files/Stacks while the final Home lease is held.
                await RequireClaimAsync(attestation, current).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                try
                {
                    var refused = await _broker.CompleteExecutionAsync(capability, new(HomePermissionRequestState.Failed,
                        "BUILD_STACK_VIRTUAL_READ_REFUSED", "No Stacks source was handed to Build.", []), CancellationToken.None)
                        .ConfigureAwait(false);
                    if (!refused.Succeeded) throw new InvalidOperationException("Home could not record the refused Stacks read.");
                }
                catch (Exception audit) { throw new AggregateException("Stacks read and its Home audit could not complete.", failure, audit); }
                throw;
            }

            var recorded = await _broker.CompleteExecutionAsync(capability, new(HomePermissionRequestState.Succeeded,
                "BUILD_STACK_VIRTUAL_READ_OBSERVED", "Build read the individually approved Stacks source snapshot.",
                [new(offer.Scope.Kind, offer.Scope.Id)]), CancellationToken.None).ConfigureAwait(false);
            if (!recorded.Succeeded) return null;
            await source.StackSelection.ValidateOriginalAsync(current).ConfigureAwait(false);
            if (await _profiles.GetCurrentAsync(current).ConfigureAwait(false) != source.Actor || !_owner.IsCurrent(offer))
                return null;
            current.ThrowIfCancellationRequested();
            return new(actual, source.StackSelection.OriginalRevocation);
        }
        finally { _owner.Retire(offer); }
    }

    private async Task RequireClaimAsync(HomeClaimedResourceAttestation attestation, CancellationToken token)
    {
        await using var home = await _broker.AcquireClaimedResourceLeaseAsync(_store, _profiles, [attestation], token)
            .ConfigureAwait(false);
        if (home is null || !await home.IsCurrentAsync(token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The exact Home approval for this source is no longer current.");
    }
}
#endif
