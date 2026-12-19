using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Visible agent request context, document/selection pills, page
/// changes and separate linked-source permissions.</summary>
public sealed class AgentContextScopeService : IAgentContextScopeService
{
    private static readonly string[] SelectionKinds =
        ["text-range", "page", "slide", "objects", "cards", "fields"];

    private readonly JsonState<AgentContextStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AgentContextScopeService(string rootDirectory, IResourceRegistry resources,
        IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<AgentContextStore>(rootDirectory, "intel.agent-context-scope");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<AgentContextView> StartAsync(AgentContextStartRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ScopeId, nameof(request.ScopeId));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        V10Guard.Required(request.DraftId, nameof(request.DraftId));
        V10Guard.NotNull(request.DraftContent, nameof(request.DraftContent));
        V10Guard.Required(request.Document.ResourceId, nameof(request.Document.ResourceId));
        V10Guard.Required(request.CapturedRevision, nameof(request.CapturedRevision));
        var hasSelection = !string.IsNullOrWhiteSpace(request.SelectionKind) ||
                           !string.IsNullOrWhiteSpace(request.SelectionIdentifier);
        if (hasSelection)
        {
            if (string.IsNullOrWhiteSpace(request.SelectionKind) ||
                !SelectionKinds.Contains(request.SelectionKind, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("context.selection_kind_invalid", "F-INTEL",
                    "A selection pill must identify a text range, page, slide, objects, cards or fields.");
            }

            if (string.IsNullOrWhiteSpace(request.SelectionIdentifier))
            {
                throw V10Guard.Validation("context.selection_identifier_required", "F-INTEL",
                    "A selection pill requires its text-range, page, slide, objects, cards or fields identifier.");
            }
        }

        var document = request.Document.WithoutRevision();
        var linkedSources = (request.LinkedSources ?? []).Select(item => item.WithoutRevision()).ToArray();
        var documentAccess = await AccessStateAsync(document, ctx, ct).ConfigureAwait(false);
        var sourceList = new List<AgentSourceStatus>
        {
            new(document.IdentityKey, "document", documentAccess, "resource.read")
        };
        foreach (var source in linkedSources)
        {
            sourceList.Add(new AgentSourceStatus(source.IdentityKey, "linked-source",
                await AccessStateAsync(source, ctx, ct).ConfigureAwait(false), "resource.read"));
        }

        var selectionKind = hasSelection ? request.SelectionKind : null;
        var selectionIdentifier = hasSelection ? request.SelectionIdentifier : null;
        var state = new StoredAgentContext
        {
            ScopeId = request.ScopeId,
            PrincipalId = ctx.Principal.PrincipalId,
            ConversationId = request.ConversationId,
            DraftId = request.DraftId,
            DraftContent = request.DraftContent,
            Document = document,
            CapturedRevision = request.CapturedRevision,
            AccessState = documentAccess,
            SelectionPresent = hasSelection,
            SelectionKind = selectionKind,
            SelectionIdentifier = selectionIdentifier,
            PermittedRequestContext = hasSelection ? "selection" : "document",
            SourceList = sourceList,
            Message = hasSelection
                ? "Request context is scoped to the selection pill; linked sources keep separate permissions."
                : "Request context is scoped to the permitted document; linked sources keep separate permissions.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Scopes.ContainsKey(state.ScopeId))
                {
                    throw V10Guard.Conflict("context.exists", "F-INTEL",
                        "An agent context scope with this identity already exists.", ctx.TraceId);
                }

                persisted.Scopes[state.ScopeId] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("context.started", ctx, state, state.PermittedRequestContext, ct).ConfigureAwait(false);
        return ToView(state);
    }

    public async Task<AgentContextView> InspectAsync(string scopeId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeId, nameof(scopeId));
        var state = await ReadOwnedAsync(scopeId, ctx, ct).ConfigureAwait(false);
        return ToView(state);
    }

    public async Task<AgentContextView> RemoveSelectionAsync(string scopeId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeId, nameof(scopeId));
        var snapshot = await ReadOwnedAsync(scopeId, ctx, ct).ConfigureAwait(false);
        var documentAccess = await AccessStateAsync(snapshot.Document, ctx, ct).ConfigureAwait(false);
        var state = await MutateOwnedAsync(scopeId, ctx, current =>
        {
            var sourceList = current.SourceList.Select(item => item.Kind == "document"
                ? item with { AccessState = documentAccess }
                : item).ToArray();
            current.SelectionPresent = false;
            current.SelectionKind = null;
            current.SelectionIdentifier = null;
            current.PermittedRequestContext = "document";
            current.AccessState = documentAccess;
            current.SourceList = sourceList.ToList();
            current.Message = "Selection pill removed; visible request context broadened only to the permitted document; linked source permissions were not granted.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("context.selection_removed", ctx, state, "document", ct).ConfigureAwait(false);
        return ToView(state);
    }

    public async Task<AgentContextView> ChangePageAsync(string scopeId, string newPage, bool refreshTarget,
        string? refreshedSelectionIdentifier, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeId, nameof(scopeId));
        V10Guard.Required(newPage, nameof(newPage));
        if (refreshTarget && string.IsNullOrWhiteSpace(refreshedSelectionIdentifier))
        {
            throw V10Guard.Validation("context.refreshed_selection_required", "F-INTEL",
                "Explicitly refreshing the target on a page change requires the refreshed selection identifier.");
        }

        var state = await MutateOwnedAsync(scopeId, ctx, current =>
        {
            current.LastPageChange = newPage.Trim();
            if (refreshTarget)
            {
                current.SelectionPresent = true;
                current.SelectionKind ??= "page";
                current.SelectionIdentifier = refreshedSelectionIdentifier!.Trim();
                current.PermittedRequestContext = "selection";
                current.PageChangeTargetStatus = "selection-refreshed:" + current.SelectionIdentifier;
                current.Message = "Page changed; current conversation and draft retained; selection target explicitly refreshed.";
            }
            else
            {
                current.PageChangeTargetStatus = current.SelectionPresent
                    ? "remains-earlier-selection:" + current.SelectionIdentifier
                    : "document-context";
                current.Message = current.SelectionPresent
                    ? "Page changed; current conversation and draft retained; target remains the earlier selection."
                    : "Page changed; current conversation and draft retained; request context remains the permitted document.";
            }

            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("context.page_changed", ctx, state, state.PageChangeTargetStatus ?? "changed", ct).ConfigureAwait(false);
        return ToView(state);
    }

    private async Task<string> AccessStateAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        var target = resource.WithoutRevision();
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                target, ctx.Scope, ["read"], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            return "denied";
        }

        var resolved = await _resources.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        return resolved.Availability == ResourceAvailability.Available ? "available" : "missing";
    }

    private static AgentContextView ToView(StoredAgentContext state)
    {
        var selection = state.SelectionPresent
            ? $"{state.SelectionKind}:{state.SelectionIdentifier}"
            : "no-selection";
        var documentPill = $"{state.Document.ResourceId}@{state.CapturedRevision} (selection={selection}; access={state.AccessState})";
        var selectionPill = state.SelectionPresent
            ? $"selection:{state.SelectionKind}:{state.SelectionIdentifier}"
            : null;
        return new AgentContextView(
            state.ScopeId,
            state.PrincipalId,
            state.ConversationId,
            state.DraftId,
            state.DraftContent,
            state.Document,
            state.CapturedRevision,
            documentPill,
            state.AccessState,
            state.SelectionPresent,
            state.SelectionKind,
            state.SelectionIdentifier,
            selectionPill,
            state.PermittedRequestContext,
            state.SourceList.ToArray(),
            state.LastPageChange,
            state.PageChangeTargetStatus,
            state.Message,
            state.At);
    }

    private async Task<StoredAgentContext> ReadOwnedAsync(string scopeId, RequestContext ctx, CancellationToken ct)
    {
        var state = await _state.ReadAsync(persisted =>
            persisted.Scopes.TryGetValue(scopeId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("context.not_found", "F-INTEL", "The agent context scope does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("context.permission_denied", "F-INTEL",
                "The agent context scope belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<StoredAgentContext> MutateOwnedAsync(string scopeId, RequestContext ctx,
        Func<StoredAgentContext, StoredAgentContext> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Scopes.TryGetValue(scopeId, out var current))
                {
                    throw V10Guard.NotFound("context.not_found", "F-INTEL", "The agent context scope does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("context.permission_denied", "F-INTEL",
                        "The agent context scope belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Scopes[scopeId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredAgentContext state, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(state.ScopeId, state.PrincipalId, "context.scope"), state.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class AgentContextStore
    {
        public Dictionary<string, StoredAgentContext> Scopes { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredAgentContext
    {
        public string ScopeId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string DraftId { get; set; } = string.Empty;
        public string DraftContent { get; set; } = string.Empty;
        public ResourceRef Document { get; set; } = new("", "", "");
        public string CapturedRevision { get; set; } = string.Empty;
        public string AccessState { get; set; } = "denied";
        public bool SelectionPresent { get; set; }
        public string? SelectionKind { get; set; }
        public string? SelectionIdentifier { get; set; }
        public string PermittedRequestContext { get; set; } = "document";
        public List<AgentSourceStatus> SourceList { get; set; } = [];
        public string? LastPageChange { get; set; }
        public string? PageChangeTargetStatus { get; set; }
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
