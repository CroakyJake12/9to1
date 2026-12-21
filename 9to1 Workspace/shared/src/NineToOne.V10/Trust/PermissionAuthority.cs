using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>
/// Guardian policy authority. Effective permission is deny-by-default and requires the intersection of a
/// matching grant, every policy layer, and the absence of a matching revocation.
/// </summary>
public sealed class PermissionAuthority : IPermissionAuthority, IPermissionsTrustService
{
    private readonly JsonState<AuthorityState> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PermissionAuthority(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<AuthorityState>(rootDirectory, "guardian.authority");
        _audit = audit;
    }

    public async Task<CapabilityDescriptor> RegisterCapabilityAsync(CapabilityDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            V10Guard.Required(descriptor.CapabilityId, nameof(descriptor.CapabilityId));
            V10Guard.Required(descriptor.Owner, nameof(descriptor.Owner));
            V10Guard.Required(descriptor.Version, nameof(descriptor.Version));
            _ = SemVer.Parse(descriptor.Version);
            await _state.MutateAsync(state =>
            {
                if (state.Capabilities.TryGetValue(descriptor.CapabilityId, out var existing) &&
                    !string.Equals(existing.Owner, descriptor.Owner, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("trust.capability_conflicting_owner", "F-TRUST", $"Capability '{descriptor.CapabilityId}' already has a different owning capability owner.", ctx.TraceId);
                }

                state.Capabilities[descriptor.CapabilityId] = descriptor;
                state.PolicyRevision++;
            }, ct).ConfigureAwait(false);
            await AuditAsync("guardian.capability_registered", ctx, new ResourceRef(descriptor.CapabilityId, descriptor.Owner, "capability"), "allowed", ct).ConfigureAwait(false);
            return descriptor;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetPolicyLayersAsync(IReadOnlyList<PolicyLayer> layers, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(layers, nameof(layers));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                RequireAuthorityCore(state, ctx, "guardian.policy", "policy");
                state.PolicyLayers = layers.Select(layer => layer with { AllowedScopes = layer.AllowedScopes.ToArray() }).ToList();
                state.PolicyRevision++;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("guardian.policy_changed", ctx, new ResourceRef("policy", "guardian", "policy"), "allowed", ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Grant> IssueGrantAsync(GrantInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.PrincipalId, nameof(input.PrincipalId));
        V10Guard.Required(input.CapabilityPattern, nameof(input.CapabilityPattern));
        V10Guard.Required(input.ResourcePattern, nameof(input.ResourcePattern));
        if (input.Scopes.Count == 0)
        {
            throw V10Guard.Validation("trust.grant.scopes_required", "F-TRUST", "A grant must contain at least one typed scope.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var grant = await _state.MutateAsync(state =>
            {
                RequireAuthorityCore(state, ctx, "guardian.grant", "grant");
                var issued = new Grant(
                    $"grant-{Guid.NewGuid():N}",
                    input.PrincipalId,
                    input.CapabilityPattern,
                    input.ResourcePattern,
                    input.Scopes.Distinct(StringComparer.Ordinal).ToArray(),
                    input.Constraints ?? new GrantConstraints(),
                    ctx.Principal,
                    DateTimeOffset.UtcNow,
                    State: input.Constraints?.DeviceId is null && input.Constraints?.Purpose is null ? GrantState.Effective : GrantState.Constrained);
                state.Grants.Add(issued);
                state.PolicyRevision++;
                return issued;
            }, ct).ConfigureAwait(false);
            await AuditAsync("grant.issued", ctx, new ResourceRef(grant.GrantId, "guardian", "grant"), "allowed", ct).ConfigureAwait(false);
            return grant;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeGrantAsync(string grantId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(grantId, nameof(grantId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                RequireAuthorityCore(state, ctx, "guardian.revoke", "grant");
                var index = state.Grants.FindIndex(grant => string.Equals(grant.GrantId, grantId, StringComparison.Ordinal));
                if (index < 0)
                {
                    throw V10Guard.NotFound("trust.grant_not_found", "F-TRUST", "The requested grant is not registered.");
                }

                var grant = state.Grants[index];
                if (grant.State == GrantState.Revoked)
                {
                    return new RevocationReceipt($"revoke-{Guid.NewGuid():N}", grantId, "guardian", true, DateTimeOffset.UtcNow, reason);
                }

                state.Grants[index] = grant with { State = GrantState.Revoked, RevokedAt = DateTimeOffset.UtcNow, Reason = reason };
                state.PolicyRevision++;
                return new RevocationReceipt($"revoke-{Guid.NewGuid():N}", grantId, "guardian", true, DateTimeOffset.UtcNow, reason);
            }, ct).ConfigureAwait(false);
            await AuditAsync("grant.revoked", ctx, new ResourceRef(grantId, "guardian", "grant"), "revoked", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RevocationReceipt> RevokeAccessAsync(string subjectPrincipalId, ResourceRef target, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(subjectPrincipalId, nameof(subjectPrincipalId));
        V10Guard.NotNull(target, nameof(target));
        var pattern = $"{target.Owner}/{target.Type}/{target.ResourceId}";
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                RequireAuthorityCore(state, ctx, "guardian.revoke", "access");
                state.Revocations.Add(new RevokedAccess($"rev-{Guid.NewGuid():N}", subjectPrincipalId, pattern, "*", reason, DateTimeOffset.UtcNow));
                state.PolicyRevision++;
                return new RevocationReceipt($"revoke-{Guid.NewGuid():N}", pattern, subjectPrincipalId, true, DateTimeOffset.UtcNow, reason);
            }, ct).ConfigureAwait(false);
            await AuditAsync("access.revoked", ctx, new ResourceRef(target.ResourceId, target.Owner, target.Type), "revoked", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PolicyDecision> EvaluateAsync(AuthorizationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state => EvaluateCore(state, request, ctx, consume: true), ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest> RequestApprovalAsync(ApprovalInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.CapabilityId, nameof(input.CapabilityId));
        V10Guard.Required(input.ExactParametersHash, nameof(input.ExactParametersHash));
        if (input.Targets.Count == 0)
        {
            throw V10Guard.Validation("trust.approval_targets_required", "F-TRUST", "An approval request must identify exact targets.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var approval = await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var expires = input.ExpiresAt ?? now.AddMinutes(10);
                var request = new ApprovalRequest(
                    $"approval-{Guid.NewGuid():N}",
                    input.Caller,
                    new CapabilityRef(input.CapabilityId, input.CapabilityVersion),
                    input.Targets.ToArray(),
                    input.ExpectedRevisions.ToArray(),
                    input.Scope,
                    input.Consequence,
                    input.Risk,
                    input.ExactParametersHash,
                    expires,
                    ApprovalState.Pending,
                    SingleUse: input.SingleUse);
                state.Approvals[request.ApprovalId] = request;
                state.PolicyRevision++;
                return request;
            }, ct).ConfigureAwait(false);
            await AuditAsync("approval.requested", ctx, new ResourceRef(approval.ApprovalId, "guardian", "approval"), "pending", ct).ConfigureAwait(false);
            return approval;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest> DecideApprovalAsync(string approvalId, bool approve, IReadOnlyList<string>? conditions, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var decided = await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(approvalId, out var request))
                {
                    throw V10Guard.NotFound("trust.approval_not_found", "F-TRUST", "The approval request does not exist.");
                }

                var now = DateTimeOffset.UtcNow;
                if (request.State is ApprovalState.Approved or ApprovalState.Denied or ApprovalState.Expired or ApprovalState.Withdrawn or ApprovalState.Cancelled)
                {
                    throw V10Guard.Conflict("trust.approval_already_decided", "F-TRUST", "The approval request already has a final state.");
                }

                if (request.ExpiresAt <= now)
                {
                    state.Approvals[approvalId] = request with { State = ApprovalState.Expired };
                    state.PolicyRevision++;
                    throw V10Guard.Denied("trust.approval_expired", "F-TRUST", "The approval request expired before the decision.", ctx.TraceId);
                }

                if (request.Risk is ApprovalRisk.High or ApprovalRisk.Critical &&
                    string.Equals(request.Caller.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("trust.approval_separation_required", "F-TRUST", "A high-risk approval must be decided by an authenticated reviewer other than the caller.", ctx.TraceId);
                }

                var updated = request with
                {
                    State = approve ? ApprovalState.Approved : ApprovalState.Denied,
                    DecidedBy = ctx.Principal,
                    DecidedAt = now,
                    Conditions = conditions?.ToArray()
                };
                state.Approvals[approvalId] = updated;
                state.PolicyRevision++;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("approval.decided", ctx, new ResourceRef(approvalId, "guardian", "approval"), decided.State.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return decided;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest> WithdrawApprovalAsync(string approvalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(approvalId, out var request))
                {
                    throw V10Guard.NotFound("trust.approval_not_found", "F-TRUST", "The approval request does not exist.");
                }

                if (request.State is not (ApprovalState.Requested or ApprovalState.Pending))
                {
                    throw V10Guard.Conflict("trust.approval_not_withdrawable", "F-TRUST", "Only a pending approval can be withdrawn.");
                }

                if (!string.Equals(request.Caller.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("trust.permission_denied", "F-TRUST", "Only the caller can withdraw an approval request.", ctx.TraceId);
                }

                var result = request with { State = ApprovalState.Withdrawn };
                state.Approvals[approvalId] = result;
                state.PolicyRevision++;
                return result;
            }, ct).ConfigureAwait(false);
            await AuditAsync("approval.withdrawn", ctx, new ResourceRef(approvalId, "guardian", "approval"), "withdrawn", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest> InvalidateApprovalAsync(string approvalId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(approvalId, out var request))
                {
                    throw V10Guard.NotFound("trust.approval_not_found", "F-TRUST", "The approval request does not exist.");
                }

                var result = request with { State = ApprovalState.Expired, Conditions = [reason] };
                state.Approvals[approvalId] = result;
                state.PolicyRevision++;
                return result;
            }, ct).ConfigureAwait(false);
            await AuditAsync("approval.invalidated", ctx, new ResourceRef(approvalId, "guardian", "approval"), "expired", ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalValidation> ValidateApprovalAsync(string approvalId, OperationEnvelope operation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        V10Guard.NotNull(operation, nameof(operation));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.ReadAsync(state => ValidateApprovalCore(state, approvalId, operation, ctx), ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApprovalRequest> ConsumeApprovalAsync(string approvalId, string operationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(approvalId, nameof(approvalId));
        V10Guard.Required(operationId, nameof(operationId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Approvals.TryGetValue(approvalId, out var request))
                {
                    throw V10Guard.NotFound("trust.approval_not_found", "F-TRUST", "The approval request does not exist.");
                }

                if (request.State != ApprovalState.Approved)
                {
                    throw V10Guard.Denied("trust.approval_invalid_or_stale", "F-TRUST", "The approval is not in the approved state.", ctx.TraceId);
                }

                if (request.ExpiresAt <= DateTimeOffset.UtcNow)
                {
                    throw V10Guard.Denied("trust.approval_invalid_or_stale", "F-TRUST", "The approval expired before execution.", ctx.TraceId);
                }

                if (request.ConsumedByOperationId is not null)
                {
                    throw V10Guard.Denied("trust.approval_invalid_or_stale", "F-TRUST", "The single-use approval was already consumed.", ctx.TraceId);
                }

                var updated = request with { ConsumedByOperationId = operationId };
                state.Approvals[approvalId] = updated;
                state.PolicyRevision++;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PermissionSnapshot> DescribeEffectiveAsync(PrincipalRef principal, string capabilityId, ResourceRef target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(principal, nameof(principal));
        V10Guard.Required(capabilityId, nameof(capabilityId));
        V10Guard.NotNull(target, nameof(target));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var request = new AuthorizationRequest(
                    principal,
                    ctx.SessionId,
                    capabilityId,
                    "10.1.0",
                    target,
                    ctx.Scope,
                    ["use"],
                    EffectClass.Pure);
                var decision = EvaluateCore(state, request, ctx, consume: false);
                var matched = MatchingGrants(state, principal.PrincipalId, capabilityId, target, ctx, out _);
                var scopes = EffectiveScopes(state, matched, request.RequiredScopes, out var reasons);
                var allowed = decision.Kind == PolicyDecisionKind.Allow;
                return new PermissionSnapshot(
                    principal.PrincipalId,
                    capabilityId,
                    target,
                    allowed,
                    scopes,
                    [decision.ReasonCode, .. reasons],
                    matched.Select(grant => grant.GrantId).ToArray());
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<Grant>> ListGrantsAsync(string? principalId, ResourceRef? target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Grants
                .Where(grant => principalId is null || string.Equals(grant.PrincipalId, principalId, StringComparison.Ordinal))
                .Where(grant => target is null || WildcardMatch(grant.ResourcePattern, target.IdentityKey))
                .OrderByDescending(grant => grant.IssuedAt)
                .ToArray(), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<PermissionsTrustPageView> OpenPermissionsPageAsync(PermissionsPageRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("trust.permissions_page_invalid", "F-TRUST",
                "Permissions & trust requires a page request.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => BuildPermissionsPage(state, request), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PermissionsNarrowPreviewView> PreviewNarrowAccessAsync(PermissionsNarrowRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var grant = ValidateNarrowRequest(state, request);
                return BuildNarrowPreview(grant, request);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PermissionsTrustPageView> SaveNarrowAccessAsync(PermissionsNarrowRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var updated = await MutatePermissionsStoreAsync(state =>
        {
            RequireAuthorityCore(state, ctx, "guardian.revoke", "grant");
            var grant = ValidateNarrowRequest(state, request);
            var index = state.Grants.FindIndex(item => string.Equals(item.GrantId, grant.GrantId, StringComparison.Ordinal));
            var removed = grant.Scopes.Where(scope => !request.RemainingScopes.Contains(scope, StringComparer.OrdinalIgnoreCase)).ToArray();
            state.Grants[index] = grant with
            {
                ResourcePattern = request.ResourcePattern.Trim(),
                Scopes = request.RemainingScopes.Select(scope => scope.Trim()).Distinct(StringComparer.Ordinal).ToArray(),
                State = GrantState.Constrained,
                Reason = $"Narrowed access; removed {string.Join(", ", removed)}."
            };
            state.PolicyRevision++;
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("grant.narrowed", ctx, new ResourceRef(request.GrantId.Trim(), "guardian", "grant"), "narrowed", ct)
            .ConfigureAwait(false);
        return BuildPermissionsPage(updated, new PermissionsPageRequest(request.GrantId.Trim(), "Granted access"),
            $"Narrow access saved for grant {request.GrantId.Trim()}; the current grant now permits only {string.Join(", ", request.RemainingScopes)} on {request.ResourcePattern.Trim()}.");
    }

    public async Task<PermissionsRevokeResultView> RevokeFromPermissionsAsync(PermissionsRevokeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.GrantId) || string.IsNullOrWhiteSpace(request.Reason))
        {
            throw V10Guard.Validation("trust.revoke_invalid", "F-TRUST",
                "Revoke requires the grant identity and a reason naming the revocation.");
        }

        PermissionsRevokeResultView? result = null;
        var updated = await MutatePermissionsStoreAsync(state =>
        {
            RequireAuthorityCore(state, ctx, "guardian.revoke", "grant");
            var grant = FindGrant(state, request.GrantId.Trim());
            var index = state.Grants.FindIndex(item => string.Equals(item.GrantId, grant.GrantId, StringComparison.Ordinal));
            var now = DateTimeOffset.UtcNow;
            state.Grants[index] = grant with { State = GrantState.Revoked, RevokedAt = now, Reason = request.Reason.Trim() };
            var pending = new List<PermissionsPendingTargetView>();
            foreach (var target in request.OfflineTargets ?? [])
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }

                state.PendingOffline.Add(new StoredPendingOffline
                {
                    TargetId = target.Trim(),
                    GrantId = grant.GrantId,
                    State = "Pending",
                    Acknowledged = false,
                    At = now
                });
                pending.Add(new PermissionsPendingTargetView(target.Trim(), "Pending", Acknowledged: false,
                    VisiblyPending: true));
            }

            state.PolicyRevision++;
            var (icon, kind) = CallerInfo(grant);
            result = new PermissionsRevokeResultView(
                grant.GrantId,
                grant.PrincipalId,
                icon,
                kind,
                NamesGrantAndCaller: true,
                request.Reason.Trim(),
                RevocationAppliedByOwningAuthority: true,
                BlocksNewApplicableActions: true,
                RevalidatesPendingOperations: true,
                pending,
                HistoricalCompletedEffectsRetained: true,
                DoesNotPretendToUndoCompletedEffects: true,
                $"Revoked grant {grant.GrantId} for caller {grant.PrincipalId}: new applicable actions are blocked once the owning authority applies the revocation and revalidates pending operations.{(pending.Count > 0 ? $" {pending.Count} unacknowledged offline target(s) remain visibly pending." : string.Empty)} Historical completed effects retain their owning records; revocation does not pretend to undo them.",
                now);
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("grant.revoked", ctx, new ResourceRef(request.GrantId.Trim(), "guardian", "grant"), "revoked", ct)
            .ConfigureAwait(false);
        return result!;
    }

    public async Task<PermissionsBlockCallerResultView> BlockCallerAsync(PermissionsBlockCallerRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.GrantId) ||
            string.IsNullOrWhiteSpace(request.Scope) || string.IsNullOrWhiteSpace(request.Reason))
        {
            throw V10Guard.Validation("trust.block_caller_invalid", "F-TRUST",
                "Block caller requires the grant identity, selected scope and reason.");
        }

        PermissionsBlockCallerResultView? result = null;
        var updated = await MutatePermissionsStoreAsync(state =>
        {
            RequireAuthorityCore(state, ctx, "guardian.revoke", "grant");
            var grant = FindGrant(state, request.GrantId.Trim());
            var now = DateTimeOffset.UtcNow;
            var block = new StoredBlockedCaller
            {
                BlockId = $"block-{Guid.NewGuid():N}",
                PrincipalPattern = grant.PrincipalId,
                Scope = request.Scope.Trim(),
                Reason = request.Reason.Trim(),
                At = now
            };
            state.BlockedCallers.Add(block);
            state.PolicyRevision++;
            var (icon, kind) = CallerInfo(grant);
            result = new PermissionsBlockCallerResultView(
                block.BlockId,
                grant.GrantId,
                grant.PrincipalId,
                icon,
                kind,
                block.Scope,
                block.Reason,
                PreventsFreshRequestsAccordingToScope: true,
                RevokesExistingGrant: false,
                now,
                $"Blocked caller {grant.PrincipalId} for scope '{block.Scope}'; fresh requests in that scope are prevented according to the selected scope, separate from grant revocation and historical completed effects.");
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("caller.blocked", ctx, new ResourceRef(request.GrantId.Trim(), "guardian", "caller"), "blocked", ct)
            .ConfigureAwait(false);
        return result!;
    }

    public async Task<PermissionsTrustPageView> RenewGrantAsync(PermissionsRenewalRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.GrantId))
        {
            throw V10Guard.Validation("trust.renewal_invalid", "F-TRUST",
                "Renewing trust requires the grant identity and a current review.");
        }

        if (!request.CallerReviewed || !request.ResourcesReviewed || !request.ActionsReviewed ||
            !request.DurationReviewed)
        {
            throw V10Guard.Validation("trust.renewal_review_required", "F-TRUST",
                "Renewal requires a current review of the caller, resources, actions and duration.");
        }

        var now = DateTimeOffset.UtcNow;
        if (request.ExpiresAt is { } requestedExpiry && requestedExpiry <= now)
        {
            throw V10Guard.Validation("trust.renewal_duration_invalid", "F-TRUST",
                "Renewal requires a supported future expiry or continuing trust.");
        }

        var updated = await MutatePermissionsStoreAsync(state =>
        {
            RequireAuthorityCore(state, ctx, "guardian.grant", "grant");
            var grant = FindGrant(state, request.GrantId.Trim());
            if (grant.State == GrantState.Revoked)
            {
                throw V10Guard.Conflict("trust.grant_revoked", "F-TRUST",
                    "A revoked grant cannot be renewed; issue a new reviewed grant instead.", ctx.TraceId);
            }

            var index = state.Grants.FindIndex(item => string.Equals(item.GrantId, grant.GrantId, StringComparison.Ordinal));
            state.Grants[index] = grant with
            {
                Constraints = grant.Constraints with { ExpiresAt = request.ExpiresAt },
                State = request.ExpiresAt is null ? GrantState.Effective : GrantState.Constrained,
                Reason = "Renewed after current review of caller, resources, actions and duration."
            };
            state.PolicyRevision++;
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("grant.renewed", ctx, new ResourceRef(request.GrantId.Trim(), "guardian", "grant"), "renewed", ct)
            .ConfigureAwait(false);
        return BuildPermissionsPage(updated, new PermissionsPageRequest(request.GrantId.Trim(), "Granted access"),
            request.ExpiresAt is null
                ? $"Renewed grant {request.GrantId.Trim()} as continuing trust after current review of caller, resources, actions and duration."
                : $"Renewed grant {request.GrantId.Trim()} until {request.ExpiresAt.Value:O} after current review of caller, resources, actions and duration.");
    }

    public async Task<PermissionsTrustPageView> SelectApprovalDefaultAsync(
        PermissionsApprovalDefaultSelectRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var level = NormalizeApprovalLevel(request?.Level);
        var updated = await MutatePermissionsStoreAsync(state =>
        {
            RequireAuthorityCore(state, ctx, "guardian.policy", "policy");
            state.ApprovalDefaultLevel = level;
            state.PolicyRevision++;
            return state;
        }, ct).ConfigureAwait(false);
        await AuditAsync("approval.default_selected", ctx, new ResourceRef("approval-default", "guardian", "policy"),
            level, ct).ConfigureAwait(false);
        return BuildPermissionsPage(updated, new PermissionsPageRequest(null, "Approval defaults"),
            $"Approval default '{level}' is selected with a check mark, concise explanation and scope; it cannot widen file, app, internet, device or sandbox authority, and conversation narrowing plus protected-action review remain governed by the existing permission rules.");
    }

    public async Task<PermissionsApprovalHistoryView> OpenApprovalHistoryAsync(
        PermissionsApprovalHistoryRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var timeFilter = NormalizeHistoryTimeFilter(request?.TimeFilter);
        var scopeFilter = string.IsNullOrWhiteSpace(request?.ScopeFilter) ? null : request!.ScopeFilter!.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var cutoff = timeFilter switch
                {
                    "Today" => now.Date,
                    "Last 7 days" => now.AddDays(-7),
                    _ => DateTimeOffset.MinValue
                };
                var entries = state.Approvals.Values
                    .Where(approval => (approval.DecidedAt ?? approval.ExpiresAt) >= cutoff)
                    .Where(approval => scopeFilter is null || ScopeText(approval.Scope)
                        .Contains(scopeFilter, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(approval => approval.DecidedAt ?? approval.ExpiresAt)
                    .ThenByDescending(approval => approval.ApprovalId, StringComparer.Ordinal)
                    .Select(ToApprovalHistoryEntry)
                    .ToArray();
                return new PermissionsApprovalHistoryView(
                    "Review history",
                    entries,
                    ["All time", "Today", "Last 7 days"],
                    timeFilter,
                    scopeFilter,
                    $"Review history lists {entries.Length} approval entry/entries with request, caller, target, decision, decision-maker and outcome and time/scope filters. Opening an entry shows the concrete request and receipt as recorded at the time; reopening a consumed or changed-target approval never turns it into a reusable grant, and dismissing a notification does not approve or reject its underlying request.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NormalizeApprovalLevel(string? value)
    {
        var allowed = new[] { "Ask for approval", "Approve for me", "Run automatically" };
        var match = allowed.FirstOrDefault(level => string.Equals(level, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("trust.approval_default_invalid", "F-TRUST",
            "Approval default level must be Ask for approval, Approve for me or Run automatically.");
    }

    private static string NormalizeHistoryTimeFilter(string? value)
    {
        var allowed = new[] { "All time", "Today", "Last 7 days" };
        var normalized = string.IsNullOrWhiteSpace(value) ? "All time" : value.Trim();
        var match = allowed.FirstOrDefault(filter => string.Equals(filter, normalized, StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("trust.history_filter_invalid", "F-TRUST",
            "Approval history time filter must be All time, Today or Last 7 days.");
    }

    private static string ScopeText(Scope scope) =>
        $"{scope.TenantId}/{scope.WorkspaceId}/{scope.PrincipalId}" +
        (string.IsNullOrWhiteSpace(scope.Purpose) ? string.Empty : $"/{scope.Purpose}");

    private static PermissionsApprovalHistoryEntryView ToApprovalHistoryEntry(ApprovalRequest approval)
    {
        var decision = approval.State switch
        {
            ApprovalState.Approved => "Approved",
            ApprovalState.Denied => "Denied",
            ApprovalState.Expired => "Expired",
            ApprovalState.Withdrawn => "Withdrawn",
            ApprovalState.Cancelled => "Cancelled",
            _ => "Pending"
        };
        var decisionMaker = approval.DecidedBy?.PrincipalId ?? "Not yet decided";
        var target = string.Join(", ", approval.Targets.Select(item => item.IdentityKey));
        var request = $"{approval.Action.CapabilityId} on {target}";
        var at = approval.DecidedAt ?? approval.ExpiresAt;
        return new(
            approval.ApprovalId,
            request,
            approval.Caller.PrincipalId,
            target,
            decision,
            decisionMaker,
            approval.State.ToString(),
            at,
            ScopeText(approval.Scope),
            $"Request {approval.ApprovalId}: caller {approval.Caller.PrincipalId}, action {approval.Action.CapabilityId}@{approval.Action.Version}, target {target}, consequence '{approval.Consequence}', exact parameters {approval.ExactParametersHash}.",
            $"Receipt as recorded: state {approval.State}, decision {decision}, decision-maker {decisionMaker}, decided at {approval.DecidedAt?.ToString("O") ?? "not decided"}, conditions {(approval.Conditions is null || approval.Conditions.Count == 0 ? "none" : string.Join("; ", approval.Conditions))}.",
            DisplaysConcreteRequestAndReceiptAsRecorded: true,
            ReusableGrantOnReopen: false,
            DismissingNotificationApprovesOrRejects: false);
    }

    private async Task<AuthorityState> MutatePermissionsStoreAsync(Func<AuthorityState, AuthorityState> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state => mutation(state), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Grant FindGrant(AuthorityState state, string grantId) =>
        state.Grants.FirstOrDefault(grant => string.Equals(grant.GrantId, grantId, StringComparison.Ordinal))
        ?? throw V10Guard.NotFound("trust.grant_not_found", "F-TRUST", "The requested grant is not registered.");

    private static Grant ValidateNarrowRequest(AuthorityState state, PermissionsNarrowRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.GrantId) ||
            string.IsNullOrWhiteSpace(request.ResourcePattern) || request.RemainingScopes is null ||
            request.RemainingScopes.Count == 0)
        {
            throw V10Guard.Validation("trust.narrow_invalid", "F-TRUST",
                "Narrow access requires a grant identity, resource selection and at least one remaining action.");
        }

        var grant = FindGrant(state, request.GrantId.Trim());
        if (grant.State == GrantState.Revoked)
        {
            throw V10Guard.Conflict("trust.grant_revoked", "F-TRUST",
                "A revoked grant cannot be narrowed.", null);
        }

        if (request.ResourcePattern.Trim() == "*" &&
            !string.Equals(grant.ResourcePattern, "*", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("trust.narrow_expands_access", "F-TRUST",
                "Narrow access cannot widen the resource selection beyond the current grant.");
        }

        if (request.RemainingScopes.Any(scope => !grant.Scopes.Contains(scope.Trim(), StringComparer.OrdinalIgnoreCase)))
        {
            throw V10Guard.Validation("trust.narrow_expands_access", "F-TRUST",
                "Narrow access can only retain actions already present in the current grant.");
        }

        return grant;
    }

    private static PermissionsNarrowPreviewView BuildNarrowPreview(Grant grant, PermissionsNarrowRequest request)
    {
        var remaining = request.RemainingScopes.Select(scope => scope.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var removed = grant.Scopes.Where(scope => !remaining.Contains(scope, StringComparer.OrdinalIgnoreCase)).ToArray();
        var (icon, kind) = CallerInfo(grant);
        _ = icon;
        _ = kind;
        var restriction = removed.Length == 0
            ? $"No action is removed; grant {grant.GrantId} remains limited to {string.Join(", ", remaining)} on {request.ResourcePattern.Trim()}."
            : $"Removes {string.Join(", ", removed)} from grant {grant.GrantId} for caller {grant.PrincipalId}; resulting access permits {string.Join(", ", remaining)} on {request.ResourcePattern.Trim()}.";
        return new(
            grant.GrantId,
            grant.PrincipalId,
            grant.ResourcePattern,
            grant.Scopes,
            grant.ResourcePattern,
            grant.Scopes,
            OpenedCurrentGrantForEditing: true,
            PreviewsResultingRestrictionBeforeSave: true,
            restriction,
            removed,
            SaveLabel: "Save narrowed access",
            $"Narrow access opened grant {grant.GrantId} as an editable resource-and-action selection for caller {grant.PrincipalId}; preview before Save: {restriction}",
            DateTimeOffset.UtcNow);
    }

    private static (string Icon, string Kind) CallerInfo(Grant grant)
    {
        var identity = grant.PrincipalId;
        var isOrganisation = identity.StartsWith("org:", StringComparison.OrdinalIgnoreCase) ||
                             identity.StartsWith("org-", StringComparison.OrdinalIgnoreCase) ||
                             identity.Contains("organisation", StringComparison.OrdinalIgnoreCase);
        return isOrganisation ? ("building", "Organisation") : ("user", "User");
    }

    private static PermissionsApprovalDefaultView ApprovalDefault(string id, string label, string condition,
        bool requiresExplicitApproval, string explanation, string scope, string selectedLevel) =>
        new(id, label, condition, requiresExplicitApproval,
            Selected: string.Equals(label, selectedLevel, StringComparison.Ordinal),
            HasCheckMark: string.Equals(label, selectedLevel, StringComparison.Ordinal),
            explanation, scope,
            CannotWidenFileAppInternetDeviceOrSandboxAuthority: true,
            ConversationNarrowingAndProtectedActionReviewRemainGovernedByS4: true);

    private static PermissionsTrustPageView BuildPermissionsPage(AuthorityState state, PermissionsPageRequest request,
        string? messageOverride = null)
    {
        var tabs = new[] { "Granted access", "Blocked callers", "Approval defaults" };
        var tab = tabs.FirstOrDefault(item =>
            string.Equals(item, request.ActiveTab?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("trust.permissions_tab_invalid", "F-TRUST",
                "Active tab must be Granted access, Blocked callers or Approval defaults.");
        var selectedId = string.IsNullOrWhiteSpace(request.SelectedGrantId) ? null : request.SelectedGrantId.Trim();
        Grant? selectedGrant = null;
        if (selectedId is not null)
        {
            selectedGrant = FindGrant(state, selectedId);
        }

        var rows = state.Grants.Where(grant => grant.State != GrantState.Revoked)
            .OrderByDescending(grant => grant.IssuedAt)
            .Select(grant => ToGrantRow(grant, selectedId == grant.GrantId)).ToArray();
        var detail = selectedGrant is null ? null : BuildGrantDetail(selectedGrant, state);
        var blocked = state.BlockedCallers.OrderByDescending(item => item.At)
            .Select(item => new PermissionsBlockedCallerView(
                item.BlockId,
                item.PrincipalPattern,
                CallerInfoForIdentity(item.PrincipalPattern).Icon,
                CallerInfoForIdentity(item.PrincipalPattern).Kind,
                item.Scope,
                "Blocked",
                PreventsFreshRequests: true,
                item.At)).ToArray();
        var pending = state.PendingOffline.OrderByDescending(item => item.At)
            .Select(item => new PermissionsPendingTargetView(item.TargetId, item.State, item.Acknowledged,
                VisiblyPending: !item.Acknowledged)).ToArray();
        var defaults = new[]
        {
            ApprovalDefault("Ask for approval", "Ask for approval",
                "Protected actions ask before proceeding.", true,
                "Protected actions pause for an explicit approval decision.", "All protected actions",
                state.ApprovalDefaultLevel),
            ApprovalDefault("approve-for-me", "Approve for me",
                "Low-risk actions may proceed while significant actions still ask.", false,
                "Approve low-risk protected actions within the authorised boundary while significant actions still ask.",
                "Authorised actions within the current task and permission boundary", state.ApprovalDefaultLevel),
            ApprovalDefault("run-automatically", "Run automatically",
                "Routine authorised actions run without repeated prompts; significant actions still follow protected-action review.", false,
                "Run routine authorised actions without repeated prompts only within existing file, app, internet, device and sandbox authority.",
                "Routine authorised actions within the existing permission boundary", state.ApprovalDefaultLevel)
        };
        var message = messageOverride
            ?? $"Permissions & trust shows Access permissions, Review history and the {tab} tab; selecting a grant row opens its detail panel without renewing or expanding access. {rows.Length} granted grant(s), {blocked.Length} blocked caller(s) and {pending.Length} pending offline target(s).";
        return new(
            "Permissions & trust",
            "Access permissions",
            "Review history",
            new AssumptionActionView("review-history", "Review history", "history", true, false),
            tabs,
            tab,
            "Granted access",
            "Blocked callers",
            "Approval defaults",
            tab == "Granted access",
            tab == "Blocked callers",
            tab == "Approval defaults",
            ["Caller", "Permitted targets and actions", "Trust duration or approval condition"],
            rows,
            selectedGrant?.GrantId,
            detail,
            blocked,
            defaults,
            pending,
            TrustDurationSectionLabel: "Trust duration",
            TrustDurationDisplayedSeparatelyFromTargetAccess: true,
            ExpiredGrantShowsExpiredWithDate: true,
            ExpiredGrantCannotAppearActiveFromCache: true,
            PerRunTrustReducesRepeatedPromptsOnlyWithinAuthorisedBoundary: true,
            RenewalRequiresCurrentReview: true,
            RowSelectionDoesNotRenewOrExpandAccess: true,
            message,
            DateTimeOffset.UtcNow);
    }

    private static PermissionsGrantRowView ToGrantRow(Grant grant, bool selected)
    {
        var (icon, kind) = CallerInfo(grant);
        var condition = grant.Constraints.ExpiresAt is { } expires
            ? $"Trust duration ends {expires:O}"
            : !string.IsNullOrWhiteSpace(grant.Constraints.Purpose)
                ? $"Approval condition: {grant.Constraints.Purpose}"
                : "Trust duration: until revoked";
        return new(
            grant.GrantId,
            icon,
            grant.PrincipalId,
            kind,
            CallerIconNameKindFirst: true,
            grant.ResourcePattern,
            string.Join(", ", grant.Scopes),
            PermittedTargetsAndActionsNext: true,
            condition,
            TrustDurationOrApprovalConditionLast: true,
            selected,
            OpensDetail: true,
            RenewsOrExpandsAccess: false,
            TrustState: TrustState(grant),
            ExpiredDate: ExpiredDate(grant),
            TrustDurationSeparateFromTargetAccess: true,
            CachedRowCannotAppearActiveWhenExpired: true);
    }

    private static string TrustState(Grant grant) =>
        grant.Constraints.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow
            ? "Expired"
            : grant.Constraints.ExpiresAt is null ? "Continuing trust" : "Active";

    private static string? ExpiredDate(Grant grant) =>
        grant.Constraints.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow
            ? expires.ToString("O")
            : null;

    private static PermissionsGrantDetailView BuildGrantDetail(Grant grant, AuthorityState state)
    {
        var (icon, kind) = CallerInfo(grant);
        var exclusions = new List<string>
        {
            $"No access outside resource pattern {grant.ResourcePattern} or capability {grant.CapabilityPattern}."
        };
        if (!grant.Scopes.Contains("delete", StringComparer.OrdinalIgnoreCase))
        {
            exclusions.Add("Delete access is excluded unless separately granted.");
        }

        if (!grant.Scopes.Contains("admin", StringComparer.OrdinalIgnoreCase))
        {
            exclusions.Add("Admin access is excluded.");
        }

        var scopes = new[]
        {
            new PermissionsGrantScopeView(grant.ResourcePattern, grant.Scopes, exclusions)
        };
        return new(
            grant.GrantId,
            grant.PrincipalId,
            icon,
            kind,
            $"{grant.PrincipalId} — resource {grant.ResourcePattern}; capability {grant.CapabilityPattern}",
            CallerIdentityAndScopeFirst: true,
            "Created",
            grant.IssuedAt,
            "Expires",
            grant.Constraints.ExpiresAt,
            "Last used",
            null,
            TimestampsWhenKnown: true,
            "Granted scope",
            scopes,
            ImportantExclusionsIdentified: exclusions.Count > 0,
            "Narrow access",
            "Revoke",
            "Block caller",
            ActionsAtBottom: true,
            ActionsHaveSeparateMeanings: true,
            "Narrow access edits the current resource-and-action selection and previews the resulting restriction before Save.",
            "Revoke names this grant and caller, blocks new applicable actions after the owning authority applies revocation and revalidates pending operations; unacknowledged offline targets remain pending and completed effects keep their records.",
            "Block caller prevents fresh requests according to the selected scope, separate from revoking this grant.",
            NarrowAccessSecondaryEmphasis: true,
            RevokeDestructiveEmphasis: true,
            BlockCallerDestructiveEmphasis: true,
            DestructiveEmphasisOnlyOnRemoveAccess: true,
            RowSelectionRenewsOrExpandsAccess: false,
            TrustState: TrustState(grant),
            ExpiredDate: ExpiredDate(grant),
            TrustDurationSeparateFromTargetAccess: true,
            ExpiredShownWithRelevantDate: true,
            CachedRowCannotAppearActive: true,
            PerRunTrustReducesRepeatedPromptsOnlyWithinAuthorisedBoundary: true,
            RenewalRequiresCurrentReview: true,
            $"Grant details for {grant.GrantId} begin with caller identity/scope and timestamps when known, show granted scopes and important exclusions, and place Narrow access, Revoke and Block caller together at the bottom with separate meanings; trust duration is shown separately from target access, expired grants show Expired with the relevant date and cannot appear active from a cached row, and renewal requires a current review of caller, resources, actions and duration.",
            DateTimeOffset.UtcNow);
    }

    private static (string Icon, string Kind) CallerInfoForIdentity(string identity) =>
        CallerInfo(new Grant(string.Empty, identity, string.Empty, string.Empty, [], new GrantConstraints(),
            new PrincipalRef("guardian", PrincipalKind.Organisation), DateTimeOffset.UtcNow));

    private static PolicyDecision EvaluateCore(AuthorityState state, AuthorizationRequest request, RequestContext ctx, bool consume)
    {
        var now = DateTimeOffset.UtcNow;
        var obligations = new List<string>();
        if (!string.Equals(request.Actor.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", ["caller_mismatch"], state.PolicyRevision, now);
        }

        if (request.EffectClass == EffectClass.Prohibited)
        {
            return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", ["prohibited_effect"], state.PolicyRevision, now);
        }

        if (!state.Capabilities.ContainsKey(request.CapabilityId))
        {
            return Decision(PolicyDecisionKind.Deny, "capability_unregistered", [], state.PolicyRevision, now);
        }

        var blockScopes = request.RequiredScopes.Count > 0 ? request.RequiredScopes : ["use"];
        if (state.BlockedCallers.Any(blocked =>
                WildcardMatch(blocked.PrincipalPattern, request.Actor.PrincipalId) &&
                (string.Equals(blocked.Scope, "All scopes", StringComparison.OrdinalIgnoreCase) ||
                 blocked.Scope == "*" || blockScopes.Contains(blocked.Scope, StringComparer.Ordinal))))
        {
            return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", ["caller_blocked"], state.PolicyRevision, now);
        }

        if (state.Revocations.Any(revocation =>
                WildcardMatch(revocation.PrincipalPattern, request.Actor.PrincipalId) &&
                WildcardMatch(revocation.ResourcePattern, request.Target.IdentityKey) &&
                WildcardMatch(revocation.CapabilityPattern, request.CapabilityId)))
        {
            return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", ["access_revoked"], state.PolicyRevision, now);
        }

        foreach (var layer in state.PolicyLayers)
        {
            if (layer.Deny)
            {
                return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", [$"layer_denied:{layer.Layer}"], state.PolicyRevision, now);
            }

            if (layer.DeniedCapabilities is not null && layer.DeniedCapabilities.Any(pattern => WildcardMatch(pattern, request.CapabilityId)))
            {
                return Decision(PolicyDecisionKind.Deny, "trust.permission_denied", [$"layer_denied:{layer.Layer}"], state.PolicyRevision, now);
            }

            var required = request.RequiredScopes.Count > 0 ? request.RequiredScopes : ["use"];
            if (required.Any(scope => !layer.AllowedScopes.Contains(scope, StringComparer.Ordinal)))
            {
                return Decision(PolicyDecisionKind.Deny, "trust.scope_insufficient", [$"layer_scope:{layer.Layer}"], state.PolicyRevision, now);
            }
        }

        var grants = MatchingGrants(state, request.Actor.PrincipalId, request.CapabilityId, request.Target, ctx, out var scopeReasons);
        if (grants.Count == 0)
        {
            return Decision(PolicyDecisionKind.Deny, "no_matching_grant", [.. scopeReasons], state.PolicyRevision, now);
        }

        var effective = EffectiveScopes(state, grants, request.RequiredScopes, out var reasons);
        var requiredScopes = request.RequiredScopes.Count > 0 ? request.RequiredScopes : ["use"];
        if (requiredScopes.Any(scope => !effective.Contains(scope, StringComparer.Ordinal)))
        {
            return Decision(PolicyDecisionKind.Deny, "trust.scope_insufficient", [.. reasons], state.PolicyRevision, now);
        }

        if (request.Risk is RiskClass.High or RiskClass.Critical || request.EffectClass is EffectClass.ExternalReversible or EffectClass.ExternalIrreversible)
        {
            if (request.ApprovalRef is null)
            {
                return Decision(PolicyDecisionKind.ReviewRequired, "trust.approval_required", ["exact_approval_required"], state.PolicyRevision, now);
            }

            var operation = new OperationEnvelope(
                "evaluate-approval",
                request.Actor,
                request.CapabilityId,
                request.CapabilityVersion,
                request.Target,
                request.ExpectedRevision ?? request.Target.Revision,
                request.Scope,
                request.EffectClass,
                $"eval-{Guid.NewGuid():N}",
                request.ApprovalRef,
                request.ParametersHash,
                request.Purpose,
                request.Risk,
                ctx.SessionId);
            var validation = ValidateApprovalCore(state, request.ApprovalRef, operation, ctx);
            if (!validation.Valid)
            {
                return Decision(PolicyDecisionKind.ReviewRequired, "trust.approval_invalid_or_stale", [validation.Reason], state.PolicyRevision, now);
            }

            obligations.Add("consume_exact_approval");
        }

        if (consume)
        {
            foreach (var grant in grants)
            {
                var index = state.Grants.FindIndex(item => string.Equals(item.GrantId, grant.GrantId, StringComparison.Ordinal));
                if (index >= 0)
                {
                    var used = state.Grants[index] with { Uses = grant.Uses + 1 };
                    state.Grants[index] = used;
                    if (used.Constraints.RateLimitPerMinute is { } limit)
                    {
                        if (!state.RateUses.TryGetValue(grant.GrantId, out var uses))
                        {
                            uses = [];
                            state.RateUses[grant.GrantId] = uses;
                        }

                        uses.Add(now);
                    }
                }
            }
        }

        return Decision(PolicyDecisionKind.Allow, "trust.allowed", obligations, state.PolicyRevision, now);
    }

    private static List<Grant> MatchingGrants(
        AuthorityState state,
        string principalId,
        string capabilityId,
        ResourceRef target,
        RequestContext ctx,
        out List<string> reasons)
    {
        reasons = [];
        var now = DateTimeOffset.UtcNow;
        var result = new List<Grant>();
        foreach (var grant in state.Grants)
        {
            if (grant.State is GrantState.Revoked or GrantState.Expired)
            {
                continue;
            }

            if (!WildcardMatch(grant.PrincipalId, principalId))
            {
                continue;
            }

            if (!WildcardMatch(grant.CapabilityPattern, capabilityId))
            {
                continue;
            }

            if (!WildcardMatch(grant.ResourcePattern, target.IdentityKey))
            {
                continue;
            }

            if (grant.Constraints.ExpiresAt is { } expiry && expiry <= now)
            {
                reasons.Add("grant_expired");
                continue;
            }

            if (grant.Constraints.MaxUses is { } maxUses && grant.Uses >= maxUses)
            {
                reasons.Add("grant_max_uses");
                continue;
            }

            if (grant.Constraints.DeviceId is not null && !string.Equals(grant.Constraints.DeviceId, ctx.Scope.DeviceId, StringComparison.Ordinal))
            {
                reasons.Add("grant_device_mismatch");
                continue;
            }

            if (grant.Constraints.Purpose is not null && !string.Equals(grant.Constraints.Purpose, ctx.Scope.Purpose, StringComparison.Ordinal))
            {
                reasons.Add("grant_purpose_mismatch");
                continue;
            }

            if (grant.Constraints.RateLimitPerMinute is { } limit)
            {
                if (!state.RateUses.TryGetValue(grant.GrantId, out var uses))
                {
                    uses = [];
                }

                var recent = uses.Count(time => now - time < TimeSpan.FromMinutes(1));
                if (recent >= limit)
                {
                    reasons.Add("grant_rate_limited");
                    continue;
                }
            }

            result.Add(grant);
        }

        return result;
    }

    private static List<string> EffectiveScopes(AuthorityState state, List<Grant> grants, IReadOnlyList<string> requiredScopes, out List<string> reasons)
    {
        reasons = [];
        var granted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            foreach (var scope in grant.Scopes)
            {
                granted.Add(scope);
            }
        }

        if (state.PolicyLayers.Count > 0)
        {
            foreach (var layer in state.PolicyLayers)
            {
                granted.IntersectWith(layer.AllowedScopes);
            }
        }

        var required = requiredScopes.Count > 0 ? requiredScopes : ["use"];
        foreach (var scope in required)
        {
            if (!granted.Contains(scope))
            {
                reasons.Add($"scope_missing:{scope}");
            }
        }

        return granted.Order(StringComparer.Ordinal).ToList();
    }

    private static ApprovalValidation ValidateApprovalCore(AuthorityState state, string approvalId, OperationEnvelope operation, RequestContext ctx)
    {
        if (!state.Approvals.TryGetValue(approvalId, out var approval))
        {
            return new ApprovalValidation(false, "approval_not_found", null);
        }

        if (approval.State != ApprovalState.Approved)
        {
            return new ApprovalValidation(false, $"approval_state:{approval.State}", approval);
        }

        if (approval.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            return new ApprovalValidation(false, "approval_expired", approval);
        }

        if (approval.ConsumedByOperationId is not null)
        {
            return new ApprovalValidation(false, "approval_consumed", approval);
        }

        if (!string.Equals(approval.Caller.PrincipalId, operation.Actor.PrincipalId, StringComparison.Ordinal))
        {
            return new ApprovalValidation(false, "caller_mismatch", approval);
        }

        if (!string.Equals(approval.Action.CapabilityId, operation.CapabilityId, StringComparison.Ordinal) ||
            !string.Equals(approval.Action.Version, operation.CapabilityVersion, StringComparison.Ordinal))
        {
            return new ApprovalValidation(false, "action_mismatch", approval);
        }

        if (!string.Equals(approval.ExactParametersHash, operation.ParametersHash ?? string.Empty, StringComparison.Ordinal))
        {
            return new ApprovalValidation(false, "parameters_mismatch", approval);
        }

        if (approval.Scope.TenantId != operation.Scope.TenantId ||
            approval.Scope.WorkspaceId != operation.Scope.WorkspaceId ||
            approval.Scope.DeviceId != operation.Scope.DeviceId ||
            approval.Scope.Purpose != operation.Scope.Purpose)
        {
            return new ApprovalValidation(false, "scope_mismatch", approval);
        }

        if (approval.Targets.Count != 1 ||
            approval.Targets[0].IdentityKey != operation.Target.IdentityKey ||
            approval.ExpectedRevisions.Count != 1 ||
            approval.ExpectedRevisions[0] != operation.ExpectedRevision)
        {
            return new ApprovalValidation(false, "target_or_revision_mismatch", approval);
        }

        if (!string.Equals(approval.Scope.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return new ApprovalValidation(false, "principal_mismatch", approval);
        }

        return new ApprovalValidation(true, "valid", approval);
    }

    private static void RequireAuthorityCore(AuthorityState state, RequestContext ctx, string capability, string action)
    {
        var bootstrap = (action is "grant" or "policy") && state.Grants.Count == 0 && ctx.Principal.Kind == PrincipalKind.User;
        if (bootstrap)
        {
            return;
        }

        if (ctx.Principal.Kind == PrincipalKind.Organisation)
        {
            return;
        }

        var target = new ResourceRef(action, "guardian", action);
        var request = new AuthorizationRequest(
            ctx.Principal,
            ctx.SessionId,
            capability,
            "10.1.0",
            target,
            ctx.Scope,
            ["use"],
            EffectClass.LocalWrite);
        var decision = EvaluateCore(state, request, ctx, consume: false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("trust.permission_denied", "F-TRUST", $"The principal is not authorised for Guardian {action}.", ctx.TraceId);
        }
    }

    private static PolicyDecision Decision(PolicyDecisionKind kind, string reason, IEnumerable<string> obligations, long revision, DateTimeOffset now) =>
        new($"decision-{Guid.NewGuid():N}", kind, reason, obligations.ToArray(), now, revision);

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent(
                $"aud-{Guid.NewGuid():N}",
                DateTimeOffset.UtcNow,
                ctx.Principal,
                ctx.SessionId,
                action,
                target,
                target.Owner,
                ctx.Scope,
                outcome,
                null,
                null,
                new Dictionary<string, string> { ["source"] = "F-TRUST" }),
            ctx,
            ct).ConfigureAwait(false);
    }

    public static bool WildcardMatch(string pattern, string value)
    {
        if (pattern == "*")
        {
            return true;
        }

        var p = 0;
        var v = 0;
        var star = -1;
        var match = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == value[v] || pattern[p] == '?'))
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                match = v;
            }
            else if (star != -1)
            {
                p = star + 1;
                v = ++match;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private sealed class AuthorityState
    {
        public long PolicyRevision { get; set; } = 1;
        public Dictionary<string, CapabilityDescriptor> Capabilities { get; set; } = new(StringComparer.Ordinal);
        public List<Grant> Grants { get; set; } = [];
        public Dictionary<string, ApprovalRequest> Approvals { get; set; } = new(StringComparer.Ordinal);
        public List<PolicyLayer> PolicyLayers { get; set; } = [];
        public List<RevokedAccess> Revocations { get; set; } = [];
        public List<StoredBlockedCaller> BlockedCallers { get; set; } = [];
        public List<StoredPendingOffline> PendingOffline { get; set; } = [];
        public string ApprovalDefaultLevel { get; set; } = "Ask for approval";
        public Dictionary<string, List<DateTimeOffset>> RateUses { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredBlockedCaller
    {
        public string BlockId { get; set; } = string.Empty;
        public string PrincipalPattern { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPendingOffline
    {
        public string TargetId { get; set; } = string.Empty;
        public string GrantId { get; set; } = string.Empty;
        public string State { get; set; } = "Pending";
        public bool Acknowledged { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed record RevokedAccess(string Id, string PrincipalPattern, string ResourcePattern, string CapabilityPattern, string Reason, DateTimeOffset At);
}
