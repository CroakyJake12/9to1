using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Grant narrowing and revocation cleanup. Narrowing revokes the original grant and
/// issues a narrowed replacement so subsequent protected operations are prevented. In-flight and
/// offline peer cleanup is tracked separately and remains pending until the peer confirms. Remote
/// copies are never reported erased on the basis of a local revocation alone.</summary>
public sealed class RevocationScopeService : IRevocationScopeService
{
    private static readonly string[] PeerKinds = ["in-flight", "offline"];

    private readonly JsonState<RevocationStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RevocationScopeService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<RevocationStore>(rootDirectory, "info.revocation-narrowing");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<GrantNarrowingRecord> NarrowGrantAsync(NarrowGrantRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.GrantId, nameof(request.GrantId));
        if (request.RemainingScopes.Count == 0)
        {
            throw V10Guard.Validation("revocation.remaining_scopes_required", "F-INFO", "A narrowed grant must keep at least one scope; revoke the grant instead of narrowing to nothing.");
        }

        var peers = request.Peers ?? [];
        if (peers.Any(peer => string.IsNullOrWhiteSpace(peer.PeerId) || !PeerKinds.Contains(peer.Kind, StringComparer.Ordinal)) ||
            peers.Select(peer => peer.PeerId).Distinct(StringComparer.Ordinal).Count() != peers.Count)
        {
            throw V10Guard.Validation("revocation.peer_invalid", "F-INFO", "Cleanup peers need unique identities and a kind of in-flight or offline.");
        }

        await RequireAsync("guardian.grant", new ResourceRef(request.GrantId, "guardian", "grant"), ["use"], ctx, ct).ConfigureAwait(false);
        var grants = await _permissions.ListGrantsAsync(null, null, ctx, ct).ConfigureAwait(false);
        var original = grants.FirstOrDefault(grant => string.Equals(grant.GrantId, request.GrantId, StringComparison.Ordinal));
        if (original is null)
        {
            throw V10Guard.NotFound("revocation.grant_not_found", "F-TRUST", "The grant to narrow does not exist.");
        }

        if (original.State == GrantState.Revoked)
        {
            throw V10Guard.Conflict("revocation.grant_not_active", "F-TRUST", "The grant is already revoked and cannot be narrowed.", ctx.TraceId);
        }

        var remaining = request.RemainingScopes.Distinct(StringComparer.Ordinal).OrderBy(scope => scope, StringComparer.Ordinal).ToArray();
        if (remaining.Any(scope => !original.Scopes.Contains(scope, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("revocation.scope_widening", "F-TRUST", "Narrowing a grant cannot add a scope the original grant did not contain.");
        }

        await _permissions.RevokeGrantAsync(original.GrantId, "narrowed by revocation", ctx, ct).ConfigureAwait(false);
        await RequireAsync("guardian.grant", new ResourceRef(original.GrantId, "guardian", "grant"), ["use"], ctx, ct).ConfigureAwait(false);
        var narrowed = await _permissions.IssueGrantAsync(
            new GrantInput(original.PrincipalId, original.CapabilityPattern, original.ResourcePattern, remaining, original.Constraints),
            ctx,
            ct).ConfigureAwait(false);
        var cleanup = peers.Select(peer => new RevocationCleanupItem(peer.PeerId, peer.Kind, "pending", false)).ToArray();
        var status = cleanup.Length == 0 ? "unconfirmed-local-only" : "pending-peer-confirmation";
        var record = new GrantNarrowingRecord(
            $"grant-narrowing-{Guid.NewGuid():N}",
            original.GrantId,
            narrowed.GrantId,
            original.PrincipalId,
            original.Scopes,
            remaining,
            "revoked-local",
            cleanup,
            status,
            RemoteCopiesErased: false,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Narrowings[record.NarrowingId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("grant.narrowed", ctx, new ResourceRef(original.GrantId, "guardian", "grant"), "revoked-local", ct).ConfigureAwait(false);
        return record;
    }

    public async Task<GrantNarrowingRecord> ConfirmPeerAsync(string narrowingId, string peerId, bool confirmedErased,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(narrowingId, nameof(narrowingId));
        V10Guard.Required(peerId, nameof(peerId));
        var record = await InspectAsync(narrowingId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("guardian.grant", new ResourceRef(record.OriginalGrantId, "guardian", "grant"), ["use"], ctx, ct).ConfigureAwait(false);
        if (!record.Cleanup.Any(item => item.PeerId == peerId))
        {
            throw V10Guard.NotFound("revocation.peer_not_found", "F-INFO", "The cleanup peer is not part of this narrowing.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            record = await _state.MutateAsync(state =>
            {
                if (!state.Narrowings.TryGetValue(narrowingId, out var current))
                {
                    throw V10Guard.NotFound("revocation.narrowing_not_found", "F-INFO", "The grant narrowing record does not exist.");
                }

                var cleanup = current.Cleanup.Select(item => item.PeerId == peerId
                    ? item with
                    {
                        State = confirmedErased ? "confirmed" : "confirmed-not-erased",
                        ConfirmedErased = confirmedErased,
                        ConfirmedAt = DateTimeOffset.UtcNow
                    }
                    : item).ToArray();
                var status = cleanup.Length == 0
                    ? "unconfirmed-local-only"
                    : cleanup.Any(item => item.State == "pending")
                        ? "pending-peer-confirmation"
                        : cleanup.All(item => item.State == "confirmed" && item.ConfirmedErased)
                            ? "confirmed-erased"
                            : "confirmed-not-erased";
                var updated = current with
                {
                    Cleanup = cleanup,
                    RemoteCopiesStatus = status,
                    RemoteCopiesErased = cleanup.Length > 0 && cleanup.All(item => item.State == "confirmed" && item.ConfirmedErased)
                };
                state.Narrowings[narrowingId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("grant.narrowing_peer_confirmed", ctx, new ResourceRef(record.OriginalGrantId, "guardian", "grant"), record.RemoteCopiesStatus, ct).ConfigureAwait(false);
        return record;
    }

    public async Task<GrantNarrowingRecord> InspectAsync(string narrowingId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(narrowingId, nameof(narrowingId));
        return await _state.ReadAsync(state => state.Narrowings.TryGetValue(narrowingId, out var record)
            ? record
            : throw V10Guard.NotFound("revocation.narrowing_not_found", "F-INFO", "The grant narrowing record does not exist."), ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to narrow or confirm this grant.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class RevocationStore
    {
        public Dictionary<string, GrantNarrowingRecord> Narrowings { get; set; } = new(StringComparer.Ordinal);
    }
}
