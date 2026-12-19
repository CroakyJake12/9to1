using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Edit/Suggest/View interaction, spatial vs text locks, independent
/// agent and source permission controls, and proposal preparation/apply
/// gating under current authoring and access conditions.</summary>
public sealed class DocumentModeService : IDocumentModeService
{
    private static readonly string[] Modes = ["Edit", "Suggest", "View"];
    private static readonly string[] AgentPermissions = ["read-only", "suggest", "edit", "take-actions"];
    private static readonly string[] Scopes = ["spatial", "text"];
    private static readonly string[] SpatialOperations = ["spatial-move", "spatial-resize"];
    private static readonly string[] TextOperations = ["text-edit", "style-apply", "insert-content"];
    private static readonly string[] AllOperations = ["spatial-move", "spatial-resize", "text-edit", "style-apply", "insert-content"];

    private readonly JsonState<DocumentModeStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DocumentModeService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<DocumentModeStore>(rootDirectory, "trust.document-modes");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<DocumentModeState> ConfigureAsync(DocumentModeRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DocumentId, nameof(request.DocumentId));
        V10Guard.Required(request.Resource.ResourceId, nameof(request.Resource.ResourceId));
        V10Guard.Required(request.SurfaceKind, nameof(request.SurfaceKind));
        var mode = string.IsNullOrWhiteSpace(request.InitialMode) ? "View" : request.InitialMode;
        var agentPermission = string.IsNullOrWhiteSpace(request.InitialAgentPermission)
            ? "read-only"
            : request.InitialAgentPermission;
        ValidateMode(mode);
        ValidateAgentPermission(agentPermission);
        if (mode == "Suggest" && !request.SupportsSuggest)
        {
            throw V10Guard.Validation("modes.suggest_unsupported", "F-TRUST",
                "Suggest mode is not supported for this document or surface.");
        }

        var resource = request.Resource.WithoutRevision();
        var sourceAccess = await AccessAsync("resource.read", resource, "read", ctx, ct).ConfigureAwait(false);
        var authoring = await AccessAsync("resource.write", resource, "write", ctx, ct).ConfigureAwait(false);
        var state = new StoredMode
        {
            DocumentId = request.DocumentId,
            PrincipalId = ctx.Principal.PrincipalId,
            Resource = resource,
            SurfaceKind = request.SurfaceKind.Trim(),
            SupportsSuggest = request.SupportsSuggest,
            Mode = mode,
            AgentPermissionLevel = agentPermission,
            SourceAccessState = sourceAccess,
            AuthoringAccessState = authoring,
            SpatialLocked = request.SpatialLocked,
            Proposals = new Dictionary<string, StoredProposal>(StringComparer.Ordinal),
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Documents.ContainsKey(state.DocumentId))
                {
                    throw V10Guard.Conflict("modes.document_exists", "F-TRUST",
                        "An interaction document with this identity already exists.", ctx.TraceId);
                }

                persisted.Documents[state.DocumentId] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("modes.configured", ctx, state, state.Mode, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<DocumentModeState> InspectAsync(string documentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        var state = await ReadOwnedAsync(documentId, ctx, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<DocumentModeState> SetModeAsync(string documentId, string mode, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(mode, nameof(mode));
        ValidateMode(mode);
        var state = await MutateOwnedAsync(documentId, ctx, current =>
        {
            if (mode == "Suggest" && !current.SupportsSuggest)
            {
                throw V10Guard.Validation("modes.suggest_unsupported", "F-TRUST",
                    "Suggest mode is not supported for this document or surface.");
            }

            current.Mode = mode;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("modes.mode_changed", ctx, state, state.Mode, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<DocumentModeState> SetAgentPermissionAsync(string documentId, string level,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(level, nameof(level));
        ValidateAgentPermission(level);
        var state = await MutateOwnedAsync(documentId, ctx, current =>
        {
            current.AgentPermissionLevel = level;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("modes.agent_permission_changed", ctx, state, level, ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<DocumentModeState> SetSpatialLockAsync(string documentId, bool locked,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        var state = await MutateOwnedAsync(documentId, ctx, current =>
        {
            current.SpatialLocked = locked;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("modes.spatial_lock_changed", ctx, state, locked ? "locked" : "unlocked", ct).ConfigureAwait(false);
        return ToState(state);
    }

    public async Task<InteractionOperationResult> TryOperationAsync(string documentId, string operationKind,
        string scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(operationKind, nameof(operationKind));
        V10Guard.Required(scope, nameof(scope));
        if (!AllOperations.Contains(operationKind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("modes.operation_invalid", "F-TRUST",
                "Authoring operations must be spatial-move, spatial-resize, text-edit, style-apply or insert-content.");
        }

        if (!Scopes.Contains(scope, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("modes.scope_invalid", "F-TRUST",
                "An operation scope must be spatial or text.");
        }

        var expectedScope = SpatialOperations.Contains(operationKind, StringComparer.Ordinal) ? "spatial" : "text";
        if (!string.Equals(scope, expectedScope, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("modes.operation_scope_mismatch", "F-TRUST",
                "The operation kind does not belong to the declared spatial or text editing scope.");
        }

        var state = await ReadOwnedAsync(documentId, ctx, ct).ConfigureAwait(false);
        InteractionOperationResult result;
        if (state.Mode == "View")
        {
            result = Blocked(state, operationKind, scope,
                "View mode disables authoring commands; switch to Edit or supported Suggest to author.");
        }
        else if (scope == "spatial" && state.SpatialLocked)
        {
            result = Blocked(state, operationKind, scope,
                "A spatial lock prevents movement and resizing in this scene; text editing remains governed separately.");
        }
        else if (state.AuthoringAccessState != "write")
        {
            result = Blocked(state, operationKind, scope,
                "The account lacks authoring access; selecting Edit or an agent permission level does not grant it.");
        }
        else
        {
            result = new InteractionOperationResult(
                state.DocumentId,
                operationKind,
                scope,
                Applied: true,
                "applied",
                $"Operation applied in {state.Mode} mode.",
                state.Mode,
                state.AgentPermissionLevel,
                state.SourceAccessState,
                state.AuthoringAccessState,
                state.SpatialLocked,
                DateTimeOffset.UtcNow);
        }

        await AuditAsync("modes.operation", ctx, state, operationKind + ":" + result.Outcome, ct).ConfigureAwait(false);
        return result;
    }

    public async Task<AgentProposalRecord> PrepareAgentProposalAsync(string documentId, string proposalId,
        string content, string scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(proposalId, nameof(proposalId));
        V10Guard.NotNull(content, nameof(content));
        V10Guard.Required(scope, nameof(scope));
        if (!Scopes.Contains(scope, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("modes.scope_invalid", "F-TRUST",
                "A proposal scope must be spatial or text.");
        }

        var updated = await MutateOwnedAsync(documentId, ctx, current =>
        {
            if (current.Proposals.ContainsKey(proposalId))
            {
                throw V10Guard.Conflict("modes.proposal_exists", "F-TRUST",
                    "An agent proposal with this identity already exists.", ctx.TraceId);
            }

            current.Proposals[proposalId] = new StoredProposal
            {
                ProposalId = proposalId,
                PrincipalId = ctx.Principal.PrincipalId,
                Content = content,
                Scope = scope,
                State = "prepared",
                Prepared = true,
                Applied = false,
                Message = "Agent proposal prepared; applying requires current authoring and access conditions.",
                At = DateTimeOffset.UtcNow
            };
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var proposal = updated.Proposals[proposalId];
        await AuditAsync("modes.proposal_prepared", ctx, updated, proposalId, ct).ConfigureAwait(false);
        return ToProposal(updated.DocumentId, proposal);
    }

    public async Task<AgentProposalRecord> ApplyAgentProposalAsync(string documentId, string proposalId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(documentId, nameof(documentId));
        V10Guard.Required(proposalId, nameof(proposalId));
        var snapshot = await ReadOwnedAsync(documentId, ctx, ct).ConfigureAwait(false);
        if (!snapshot.Proposals.TryGetValue(proposalId, out var existing))
        {
            throw V10Guard.NotFound("modes.proposal_not_found", "F-TRUST", "The agent proposal does not exist.");
        }

        var updated = await MutateOwnedAsync(documentId, ctx, current =>
        {
            if (!current.Proposals.TryGetValue(proposalId, out var proposal))
            {
                throw V10Guard.NotFound("modes.proposal_not_found", "F-TRUST", "The agent proposal does not exist.");
            }

            var blocked = current.Mode == "View"
                ? "View mode disables authoring; the agent proposal cannot be applied until Edit or supported Suggest conditions are satisfied."
                : proposal.Scope == "spatial" && current.SpatialLocked
                    ? "A spatial lock prevents movement and resizing; the agent proposal cannot be applied while the scene is locked."
                    : current.AgentPermissionLevel == "read-only"
                        ? "The agent permission level is read-only; applying requires an independent agent permission that allows the proposal."
                        : current.AuthoringAccessState != "write"
                            ? "The account lacks authoring access; selecting Edit or an agent permission cannot grant it."
                            : null;
            if (blocked is not null)
            {
                proposal.State = "blocked";
                proposal.Applied = false;
                proposal.Message = blocked;
                proposal.At = DateTimeOffset.UtcNow;
            }
            else
            {
                proposal.State = "applied";
                proposal.Applied = true;
                proposal.Message = "Agent proposal applied under current authoring and access conditions.";
                proposal.At = DateTimeOffset.UtcNow;
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        var result = ToProposal(updated.DocumentId, updated.Proposals[proposalId]);
        await AuditAsync("modes.proposal_applied", ctx, updated, proposalId + ":" + result.State, ct).ConfigureAwait(false);
        return result;
    }

    private static InteractionOperationResult Blocked(StoredMode state, string operationKind, string scope,
        string explanation) =>
        new(state.DocumentId, operationKind, scope, Applied: false, "blocked", explanation, state.Mode,
            state.AgentPermissionLevel, state.SourceAccessState, state.AuthoringAccessState,
            state.SpatialLocked, DateTimeOffset.UtcNow);

    private static DocumentModeState ToState(StoredMode state)
    {
        var effectiveAuthoring = state.Mode == "View"
            ? "view-only"
            : state.AuthoringAccessState == "write" ? "allowed" : "denied";
        return new DocumentModeState(
            state.DocumentId,
            state.PrincipalId,
            state.Resource,
            state.SurfaceKind,
            state.SupportsSuggest,
            state.Mode,
            state.Mode,
            state.AgentPermissionLevel,
            state.SourceAccessState,
            state.AuthoringAccessState,
            effectiveAuthoring,
            state.SpatialLocked,
            state.Resource.ResourceId,
            ViewDisablesAuthoring: state.Mode == "View",
            [
                "DocumentMode:" + state.Mode,
                "AgentPermission:" + state.AgentPermissionLevel,
                "SourceAccess:" + state.SourceAccessState,
                "AuthoringAccess:" + state.AuthoringAccessState,
                "SpatialLock:" + (state.SpatialLocked ? "locked" : "unlocked")
            ],
            state.At);
    }

    private static AgentProposalRecord ToProposal(string documentId, StoredProposal proposal) =>
        new(documentId, proposal.ProposalId, proposal.PrincipalId, proposal.Content, proposal.Scope,
            proposal.State, proposal.Prepared, proposal.Applied, proposal.Message, proposal.At);

    private static void ValidateMode(string mode)
    {
        if (!Modes.Contains(mode, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("modes.mode_invalid", "F-TRUST",
                "Document interaction mode must be Edit, Suggest or View.");
        }
    }

    private static void ValidateAgentPermission(string level)
    {
        if (!AgentPermissions.Contains(level, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("modes.agent_permission_invalid", "F-TRUST",
                "Agent permission level must be read-only, suggest, edit or take-actions.");
        }
    }

    private async Task<string> AccessAsync(string capability, ResourceRef resource, string output,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version,
                resource, ctx.Scope, [output], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        return decision.Kind == PolicyDecisionKind.Allow ? output : "denied";
    }

    private async Task<StoredMode> ReadOwnedAsync(string documentId, RequestContext ctx, CancellationToken ct)
    {
        var state = await _state.ReadAsync(persisted =>
            persisted.Documents.TryGetValue(documentId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("modes.not_found", "F-TRUST", "The interaction document does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("modes.permission_denied", "F-TRUST",
                "The interaction document belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<StoredMode> MutateOwnedAsync(string documentId, RequestContext ctx,
        Func<StoredMode, StoredMode> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Documents.TryGetValue(documentId, out var current))
                {
                    throw V10Guard.NotFound("modes.not_found", "F-TRUST", "The interaction document does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("modes.permission_denied", "F-TRUST",
                        "The interaction document belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Documents[documentId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredMode state, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(state.DocumentId, state.PrincipalId, "document.interaction"), state.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class DocumentModeStore
    {
        public Dictionary<string, StoredMode> Documents { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredMode
    {
        public string DocumentId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public ResourceRef Resource { get; set; } = new("", "", "");
        public string SurfaceKind { get; set; } = string.Empty;
        public bool SupportsSuggest { get; set; }
        public string Mode { get; set; } = "View";
        public string AgentPermissionLevel { get; set; } = "read-only";
        public string SourceAccessState { get; set; } = "denied";
        public string AuthoringAccessState { get; set; } = "denied";
        public bool SpatialLocked { get; set; }
        public Dictionary<string, StoredProposal> Proposals { get; set; } = new(StringComparer.Ordinal);
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredProposal
    {
        public string ProposalId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string Scope { get; set; } = "text";
        public string State { get; set; } = "prepared";
        public bool Prepared { get; set; }
        public bool Applied { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
