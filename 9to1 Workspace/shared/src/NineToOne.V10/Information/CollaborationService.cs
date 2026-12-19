using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Collaboration over a canonical resource. View, Edit and Suggest roles govern their
/// own operations independently of AI permissions; presence, selection and comments carry
/// participant and scope; applying a suggestion rechecks the revision and permission; leaving
/// keeps local drafts, unrelated access and shared work intact.</summary>
public sealed class CollaborationService : ICollaborationService
{
    private const string RoleView = "View";
    private const string RoleEdit = "Edit";
    private const string RoleSuggest = "Suggest";
    private static readonly string[] Roles = [RoleView, RoleEdit, RoleSuggest];
    private static readonly string[] PresenceStates = ["active", "idle", "left"];

    private readonly JsonState<CollaborationStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CollaborationService(string rootDirectory, IResourceRegistry registry, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<CollaborationStore>(rootDirectory, "info.collaboration");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<CollaborationRole> GrantRoleAsync(CollaborationRoleRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ParticipantId, nameof(request.ParticipantId));
        if (!Roles.Contains(request.Role, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("collab.role_invalid", "F-INFO", "A collaboration role must be View, Edit or Suggest.");
        }

        var resource = request.Resource.WithoutRevision();
        await RequireAsync("resource.write", resource, ["write"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var role = await _state.MutateAsync(state =>
            {
                var created = new CollaborationRole(resource, request.ParticipantId, request.Role, DateTimeOffset.UtcNow);
                state.Roles[RoleKey(resource, request.ParticipantId)] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("collab.role_granted", ctx, resource, role.Role, ct).ConfigureAwait(false);
            return role;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CollaborationPresence> UpdatePresenceAsync(CollaborationPresenceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        if (!PresenceStates.Contains(request.State, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("collab.presence_invalid", "F-INFO", "Presence state must be active, idle or left.");
        }

        var resource = request.Resource.WithoutRevision();
        var role = await RequireRoleAsync(resource, ctx, [RoleView, RoleEdit, RoleSuggest], ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var presence = await _state.MutateAsync(state =>
            {
                var created = new CollaborationPresence(resource, ctx.Principal.PrincipalId, ScopeKey(ctx), role,
                    request.State, request.Selection, DateTimeOffset.UtcNow);
                state.Presences[PresenceKey(resource, ctx.Principal.PrincipalId)] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("collab.presence_updated", ctx, resource, presence.State, ct).ConfigureAwait(false);
            return presence;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CollaborationSelection> SelectAsync(CollaborationSelectionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.SelectionId, nameof(request.SelectionId));
        var resource = request.Resource.WithoutRevision();
        await RequireRoleAsync(resource, ctx, [RoleView, RoleEdit, RoleSuggest], ct).ConfigureAwait(false);
        var selection = new CollaborationSelection(resource, ctx.Principal.PrincipalId, ScopeKey(ctx),
            request.SelectionId, request.Anchor, DateTimeOffset.UtcNow);
        await AuditAsync("collab.selection_updated", ctx, resource, selection.SelectionId, ct).ConfigureAwait(false);
        return selection;
    }

    public async Task<CollaborationComment> CommentAsync(CollaborationCommentRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Anchor, nameof(request.Anchor));
        V10Guard.Required(request.Body, nameof(request.Body));
        var resource = request.Resource.WithoutRevision();
        await RequireRoleAsync(resource, ctx, [RoleView, RoleEdit, RoleSuggest], ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var comment = await _state.MutateAsync(state =>
            {
                var created = new CollaborationComment(resource, $"collab-comment-{Guid.NewGuid():N}",
                    ctx.Principal.PrincipalId, ScopeKey(ctx), request.Anchor, request.Body,
                    string.IsNullOrWhiteSpace(request.ParentCommentId) ? null : request.ParentCommentId,
                    DateTimeOffset.UtcNow);
                state.Comments[created.CommentId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("collab.comment_added", ctx, resource, comment.CommentId, ct).ConfigureAwait(false);
            return comment;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CollaborationSuggestion> SuggestAsync(CollaborationSuggestionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.BaseRevision, nameof(request.BaseRevision));
        V10Guard.NotNull(request.Content, nameof(request.Content));
        var resource = request.Resource.WithoutRevision();
        var role = await RoleOfAsync(resource, ctx, ct).ConfigureAwait(false);
        if (role is null)
        {
            throw V10Guard.Denied("collab.role_required", "F-INFO", "A collaboration role is required for this operation.", ctx.TraceId);
        }

        if (role == RoleView)
        {
            throw V10Guard.Denied("collab.suggest_denied", "F-INFO", "The View role cannot create suggestions.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var suggestion = await _state.MutateAsync(state =>
            {
                var created = new CollaborationSuggestion(resource, $"collab-suggestion-{Guid.NewGuid():N}",
                    ctx.Principal.PrincipalId, ScopeKey(ctx), request.BaseRevision, request.Content,
                    request.Anchor, "pending", DateTimeOffset.UtcNow);
                state.Suggestions[created.SuggestionId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("collab.suggestion_created", ctx, resource, suggestion.SuggestionId, ct).ConfigureAwait(false);
            return suggestion;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SuggestionApplyResult> ApplySuggestionAsync(string suggestionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(suggestionId, nameof(suggestionId));
        var suggestion = await _state.ReadAsync(state => state.Suggestions.TryGetValue(suggestionId, out var found)
            ? found
            : throw V10Guard.NotFound("collab.suggestion_not_found", "F-INFO", "The collaboration suggestion does not exist."), ct).ConfigureAwait(false);
        var role = await RoleOfAsync(suggestion.Resource, ctx, ct).ConfigureAwait(false);
        if (role is null)
        {
            throw V10Guard.Denied("collab.role_required", "F-INFO", "A collaboration role is required to apply a suggestion.", ctx.TraceId);
        }

        if (role != RoleEdit)
        {
            throw V10Guard.Denied("collab.apply_denied", "F-INFO", "Only the Edit role may apply a suggestion.", ctx.TraceId);
        }

        try
        {
            var receipt = await _registry.CommitAsync(
                suggestion.Resource,
                suggestion.BaseRevision,
                new ChangeSet($"Applied collaboration suggestion {suggestion.SuggestionId}", suggestion.Content),
                ctx,
                ct).ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                suggestion = await _state.MutateAsync(state =>
                {
                    var updated = state.Suggestions[suggestionId] with { State = "applied" };
                    state.Suggestions[suggestionId] = updated;
                    return updated;
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            var applied = await _registry.ResolveAsync(receipt.Ref, ctx, ct).ConfigureAwait(false);
            await AuditAsync("collab.suggestion_applied", ctx, receipt.Ref, "applied", ct).ConfigureAwait(false);
            return new SuggestionApplyResult("applied", suggestion,
                Applied: applied.Availability == ResourceAvailability.Available ? applied.Resource : null);
        }
        catch (V10Exception error) when (error.Error.Code == "info.stale_revision")
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                suggestion = await _state.MutateAsync(state =>
                {
                    var updated = state.Suggestions[suggestionId] with { State = "conflict" };
                    state.Suggestions[suggestionId] = updated;
                    return updated;
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            await AuditAsync("collab.suggestion_conflict", ctx, suggestion.Resource, "conflict", ct).ConfigureAwait(false);
            return new SuggestionApplyResult("conflict", suggestion,
                Message: "The resource changed since the suggestion was created; the suggestion was not applied over the newer revision.");
        }
    }

    public async Task<CollaborationDraft> SaveDraftAsync(CollaborationDraftRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(request.Content, nameof(request.Content));
        var resource = request.Resource.WithoutRevision();
        await RequireRoleAsync(resource, ctx, [RoleView, RoleEdit, RoleSuggest], ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var draft = new CollaborationDraft($"collab-draft-{Guid.NewGuid():N}", resource,
                    ctx.Principal.PrincipalId, request.Content,
                    request.BaseRevision, DateTimeOffset.UtcNow);
                state.Drafts[draft.DraftId] = draft;
                return draft;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CollaborationDraft>> ListDraftsAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        var key = resource.WithoutRevision().IdentityKey;
        return await _state.ReadAsync(state => state.Drafts.Values
            .Where(draft => draft.Resource.IdentityKey == key && draft.ParticipantId == ctx.Principal.PrincipalId)
            .OrderBy(draft => draft.At)
            .ToArray(), ct).ConfigureAwait(false);
    }

    public async Task<LeaveCollaborationResult> LeaveAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        var canonical = resource.WithoutRevision();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                var participant = ctx.Principal.PrincipalId;
                state.Roles.Remove(RoleKey(canonical, participant));
                if (state.Presences.TryGetValue(PresenceKey(canonical, participant), out var presence))
                {
                    state.Presences[PresenceKey(canonical, participant)] = presence with
                    {
                        State = "left",
                        Selection = null,
                        At = DateTimeOffset.UtcNow
                    };
                }

                var drafts = state.Drafts.Values.Count(draft =>
                    draft.Resource.IdentityKey == canonical.IdentityKey && draft.ParticipantId == participant);
                return new LeaveCollaborationResult(canonical, participant,
                    LocalDraftsPreserved: true,
                    PreservedDraftCount: drafts,
                    UnrelatedAccessRevoked: false,
                    SharedWorkDeleted: false,
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("collab.left", ctx, canonical, "left", ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> RequireRoleAsync(ResourceRef resource, RequestContext ctx, string[] allowed, CancellationToken ct)
    {
        var role = await RoleOfAsync(resource, ctx, ct).ConfigureAwait(false);
        if (role is null)
        {
            throw V10Guard.Denied("collab.role_required", "F-INFO", "A collaboration role is required for this operation.", ctx.TraceId);
        }

        if (!allowed.Contains(role, StringComparer.Ordinal))
        {
            throw V10Guard.Denied("collab.role_denied", "F-INFO", "The collaboration role does not allow this operation.", ctx.TraceId);
        }

        return role;
    }

    private async Task<string?> RoleOfAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        if (string.Equals(ctx.Principal.PrincipalId, resource.Owner, StringComparison.Ordinal))
        {
            return RoleEdit;
        }

        var role = await _state.ReadAsync(state => state.Roles.TryGetValue(RoleKey(resource, ctx.Principal.PrincipalId), out var found)
            ? found : null, ct).ConfigureAwait(false);
        return role?.Role;
    }

    private static string RoleKey(ResourceRef resource, string participantId) => resource.IdentityKey + "|" + participantId;
    private static string PresenceKey(ResourceRef resource, string participantId) => resource.IdentityKey + "|" + participantId;
    private static string ScopeKey(RequestContext ctx) => ctx.Scope.WorkspaceId;

    private async Task RequireAsync(string capability, ResourceRef resource, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this collaboration operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class CollaborationStore
    {
        public Dictionary<string, CollaborationRole> Roles { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, CollaborationPresence> Presences { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, CollaborationComment> Comments { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, CollaborationSuggestion> Suggestions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, CollaborationDraft> Drafts { get; set; } = new(StringComparer.Ordinal);
    }
}
