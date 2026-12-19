using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>AI-proposed mutations over canonical resources. Each proposal pins target, expected
/// revision, affected changes and originating run; Review shows before/proposed content before
/// Apply; Reject preserves the source; Data mutations always require review per mutation and a
/// Take actions preference cannot bypass that requirement.</summary>
public sealed class AiProposalService : IAiProposalService
{
    private readonly JsonState<AiProposalStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AiProposalService(string rootDirectory, IResourceRegistry registry, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<AiProposalStore>(rootDirectory, "info.ai-proposals");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<AiMutationProposal> ProposeAsync(AiProposalRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ExpectedRevision, nameof(request.ExpectedRevision));
        V10Guard.Required(request.OriginatingRunId, nameof(request.OriginatingRunId));
        if (request.Changes.Count == 0)
        {
            throw V10Guard.Validation("proposal.changes_required", "F-INFO", "An AI proposal must identify at least one proposed change.");
        }

        var target = request.Target.WithoutRevision();
        await RequireAsync("resource.read", target, ["read"], EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        var resolved = await _registry.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The proposal target is not available.");
        }

        var current = resolved.Resource;
        if (!string.Equals(current.Ref.Revision, request.ExpectedRevision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("proposal.stale_target", "F-INFO",
                $"The proposal expected revision '{request.ExpectedRevision}' but the current revision is '{current.Ref.Revision}'.", ctx.TraceId);
        }

        var working = current.Content ?? string.Empty;
        var before = working;
        var changes = new List<AiAffectedChange>();
        foreach (var change in request.Changes)
        {
            V10Guard.Required(change.Kind, nameof(change.Kind));
            if (change.Kind is not ("replace" or "append"))
            {
                throw V10Guard.Validation("proposal.change_kind_invalid", "F-INFO", "An AI proposal change must be replace or append.");
            }

            var next = change.Kind == "replace" ? change.After : working + change.After;
            changes.Add(new AiAffectedChange($"proposal-change-{Guid.NewGuid():N}", change.Kind, working, next));
            working = next;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var proposal = await _state.MutateAsync(state =>
            {
                var created = new AiMutationProposal(
                    $"ai-proposal-{Guid.NewGuid():N}",
                    target,
                    request.ExpectedRevision,
                    request.OriginatingRunId,
                    "proposed",
                    request.ProposedTitle,
                    current.Title,
                    before,
                    working,
                    changes,
                    ReviewRequired: true,
                    DataReviewRequired: request.DataMutation,
                    TakeActionsBypassAllowed: false,
                    DateTimeOffset.UtcNow);
                state.Proposals[created.ProposalId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("ai.proposal_created", ctx, proposal.Target, proposal.State, ct).ConfigureAwait(false);
            return proposal;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiProposalReview> ReviewAsync(string proposalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(proposalId, nameof(proposalId));
        var proposal = await InspectAsync(proposalId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("resource.read", proposal.Target, ["read"], EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            proposal = await _state.MutateAsync(state =>
            {
                if (!state.Proposals.TryGetValue(proposalId, out var found))
                {
                    throw V10Guard.NotFound("proposal.not_found", "F-INFO", "The AI proposal does not exist.");
                }

                var next = found.State == "proposed"
                    ? found with { State = "reviewed", ReviewedAt = now, ReviewShownContent = found.ProposedContent }
                    : found with { ReviewedAt = found.ReviewedAt ?? now, ReviewShownContent = found.ReviewShownContent ?? found.ProposedContent };
                state.Proposals[proposalId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("ai.proposal_reviewed", ctx, proposal.Target, proposal.State, ct).ConfigureAwait(false);
            return new AiProposalReview(
                proposal.ProposalId,
                proposal.Target,
                proposal.ExpectedRevision,
                proposal.OriginatingRunId,
                proposal.BeforeTitle,
                proposal.BeforeContent,
                proposal.ProposedTitle ?? proposal.BeforeTitle,
                proposal.ProposedContent,
                proposal.Changes,
                proposal.ReviewRequired,
                ShowsAffectedContentBeforeApply: true,
                now);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiProposalApplyResult> ApplyAsync(string proposalId, bool takeActionsPreference,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(proposalId, nameof(proposalId));
        var proposal = await InspectAsync(proposalId, ctx, ct).ConfigureAwait(false);
        if (proposal.State == "applied")
        {
            throw V10Guard.Conflict("proposal.already_applied", "F-INFO", "The AI proposal was already applied.", ctx.TraceId);
        }

        if (proposal.State == "rejected")
        {
            throw V10Guard.Conflict("proposal.rejected", "F-INFO", "A rejected AI proposal cannot be applied.", ctx.TraceId);
        }

        if (proposal.State != "reviewed")
        {
            throw V10Guard.Conflict("proposal.review_required", "F-INFO",
                "Review the affected content before applying an AI mutation; the Take actions preference does not bypass Data review.", ctx.TraceId);
        }

        if (takeActionsPreference && proposal.DataReviewRequired && proposal.ReviewedAt is null)
        {
            throw V10Guard.Conflict("proposal.review_required", "F-INFO",
                "Data mutations require review for every AI proposal regardless of the Take actions preference.", ctx.TraceId);
        }

        try
        {
            var receipt = await _registry.CommitAsync(
                proposal.Target,
                proposal.ExpectedRevision,
                new ChangeSet($"Applied AI proposal from run {proposal.OriginatingRunId}", proposal.ProposedContent, Title: proposal.ProposedTitle),
                ctx,
                ct).ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var applied = await _state.MutateAsync(state =>
                {
                    var next = state.Proposals[proposalId] with
                    {
                        State = "applied",
                        AppliedAt = DateTimeOffset.UtcNow,
                        AppliedRevision = receipt.Revision
                    };
                    state.Proposals[proposalId] = next;
                    return next;
                }, ct).ConfigureAwait(false);
                await AuditAsync("ai.proposal_applied", ctx, applied.Target.WithRevision(receipt.Revision), "applied", ct).ConfigureAwait(false);
                return new AiProposalApplyResult("applied", applied, receipt.Revision, "The reviewed AI proposal was applied to the target.");
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (V10Exception error) when (error.Error.Code == "info.stale_revision")
        {
            throw V10Guard.Conflict("proposal.stale_target", "F-INFO",
                "The target changed since the AI proposal was reviewed; create a new proposal against the current revision.", ctx.TraceId);
        }
    }

    public async Task<AiMutationProposal> RejectAsync(string proposalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(proposalId, nameof(proposalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var rejected = await _state.MutateAsync(state =>
            {
                if (!state.Proposals.TryGetValue(proposalId, out var proposal))
                {
                    throw V10Guard.NotFound("proposal.not_found", "F-INFO", "The AI proposal does not exist.");
                }

                if (proposal.State == "applied")
                {
                    throw V10Guard.Conflict("proposal.already_applied", "F-INFO", "An applied AI proposal cannot be rejected.", ctx.TraceId);
                }

                if (proposal.State == "rejected")
                {
                    return proposal;
                }

                var next = proposal with { State = "rejected", RejectedAt = DateTimeOffset.UtcNow };
                state.Proposals[proposalId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("ai.proposal_rejected", ctx, rejected.Target, rejected.State, ct).ConfigureAwait(false);
            return rejected;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiMutationProposal> InspectAsync(string proposalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(proposalId, nameof(proposalId));
        return await _state.ReadAsync(state => state.Proposals.TryGetValue(proposalId, out var proposal)
            ? proposal
            : throw V10Guard.NotFound("proposal.not_found", "F-INFO", "The AI proposal does not exist."), ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, EffectClass effect,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, effect),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this AI proposal operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class AiProposalStore
    {
        public Dictionary<string, AiMutationProposal> Proposals { get; set; } = new(StringComparer.Ordinal);
    }
}
