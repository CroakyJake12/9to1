using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Offline work labels cached/local/pending state, preserves local edits without
/// claiming remote success, reconciles before pushing on reconnect, fences access after an
/// offline revocation, and reports partial multi-step outcomes per owner without repeating
/// confirmed effects.</summary>
public sealed class OfflinePartialService : IOfflinePartialService
{
    private readonly JsonState<OfflineState> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OfflinePartialService(string rootDirectory, IResourceRegistry registry, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<OfflineState>(rootDirectory, "info.offline");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<OfflineSession> GoOfflineAsync(string scopeKey, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(scopeKey, nameof(scopeKey));
        return await _state.MutateAsync(state =>
        {
            var session = new OfflineSession($"offline-{Guid.NewGuid():N}", ctx.Principal.PrincipalId, scopeKey, "offline", DateTimeOffset.UtcNow, []);
            state.Sessions[session.SessionId] = new SessionRecord { Session = session };
            return session;
        }, ct).ConfigureAwait(false);
    }

    public async Task<LocalDraft> SaveLocalDraftAsync(string sessionId, ResourceRef resource, string? baseRevision, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.NotNull(resource, nameof(resource));
        var record = await _state.ReadAsync(state => state.Sessions.TryGetValue(sessionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null) throw V10Guard.NotFound("info.offline_session_not_found", "F-INFO", "The offline session does not exist.");
        if (record.Session.PrincipalId != ctx.Principal.PrincipalId) throw V10Guard.Denied("info.permission_denied", "F-INFO", "The offline session belongs to another principal.", ctx.TraceId);
        if (record.Session.State != "offline") throw V10Guard.Conflict("info.sync_offline", "F-INFO", "Local drafts are only created while the session is offline.", ctx.TraceId);
        await RequireAsync("resource.write", resource, ["write", "use"], ctx, ct).ConfigureAwait(false);
        var draft = await _state.MutateAsync(state =>
        {
            var sessionRecord = state.Sessions[sessionId];
            var created = new LocalDraft($"draft-{Guid.NewGuid():N}", resource, baseRevision ?? resource.Revision, content, "local_only", DateTimeOffset.UtcNow);
            sessionRecord.Drafts[created.DraftId] = created;
            sessionRecord.Session = sessionRecord.Session with { UpdatedAt = DateTimeOffset.UtcNow, PendingLocalDraftIds = sessionRecord.Drafts.Values.Where(item => item.State == "local_only").Select(item => item.DraftId).ToArray() };
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("offline.local_draft_saved", ctx, draft.Resource, "local_only", ct).ConfigureAwait(false);
        return draft;
    }

    public async Task<OfflineConnectReceipt> ReconnectAsync(string sessionId, IReadOnlyList<OfflineRemoteChange> remoteChanges, bool revocationPending, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.NotNull(remoteChanges, nameof(remoteChanges));
        var record = await _state.ReadAsync(state => state.Sessions.TryGetValue(sessionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null) throw V10Guard.NotFound("info.offline_session_not_found", "F-INFO", "The offline session does not exist.");
        if (record.Session.PrincipalId != ctx.Principal.PrincipalId) throw V10Guard.Denied("info.permission_denied", "F-INFO", "The offline session belongs to another principal.", ctx.TraceId);
        var outcomes = new List<OfflineRecoveryOutcome>();
        if (revocationPending)
        {
            await _state.MutateAsync(state =>
            {
                var sessionRecord = state.Sessions[sessionId];
                foreach (var draft in sessionRecord.Drafts.Values.ToArray())
                {
                    var closed = draft with { State = "revoked_closed", Content = string.Empty };
                    sessionRecord.Drafts[draft.DraftId] = closed;
                    outcomes.Add(new OfflineRecoveryOutcome(draft.Resource, "revoked", draft.DraftId, "Offline revocation closed cached access before further use."));
                }

                sessionRecord.Session = sessionRecord.Session with { State = "online", UpdatedAt = DateTimeOffset.UtcNow, PendingLocalDraftIds = [] };
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("offline.reconnect_revoked", ctx, new ResourceRef(sessionId, "F-INFO", "offline.session"), "revoked_closed", ct).ConfigureAwait(false);
            return new OfflineConnectReceipt($"reconnect-{Guid.NewGuid():N}", sessionId, "revoked_closed", outcomes, true, DateTimeOffset.UtcNow);
        }

        var drafts = record.Drafts.Values.Where(draft => draft.State == "local_only").OrderBy(draft => draft.At).ToArray();
        var conflict = false;
        await _state.MutateAsync(state =>
        {
            var sessionRecord = state.Sessions[sessionId];
            foreach (var draft in drafts)
            {
                var remote = remoteChanges.FirstOrDefault(change => change.Resource.IdentityKey == draft.Resource.IdentityKey);
                if (remote is not null && !string.Equals(remote.Revision, draft.BaseRevision, StringComparison.Ordinal))
                {
                    sessionRecord.Drafts[draft.DraftId] = draft with { State = "conflict_pending" };
                    outcomes.Add(new OfflineRecoveryOutcome(draft.Resource, "conflict", draft.DraftId, "The remote revision changed; reconcile before pushing the local draft."));
                    conflict = true;
                }
            }

            return true;
        }, ct).ConfigureAwait(false);

        foreach (var draft in drafts)
        {
            if (outcomes.Any(outcome => outcome.LocalDraftId == draft.DraftId)) continue;
            try
            {
                var receipt = await _registry.CommitAsync(draft.Resource, draft.BaseRevision, new ChangeSet("Offline draft reconciliation", draft.Content), ctx, ct).ConfigureAwait(false);
                await _state.MutateAsync(state =>
                {
                    var sessionRecord = state.Sessions[sessionId];
                    if (sessionRecord.Drafts.TryGetValue(draft.DraftId, out var current))
                    {
                        var confirmed = current with { State = "confirmed", BaseRevision = receipt.Revision };
                        sessionRecord.Drafts[draft.DraftId] = confirmed;
                        outcomes.Add(new OfflineRecoveryOutcome(current.Resource, "confirmed", current.DraftId, $"Reconciled and committed as revision {receipt.Revision}."));
                    }

                    return true;
                }, ct).ConfigureAwait(false);
            }
            catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
            {
                conflict = true;
                await _state.MutateAsync(state =>
                {
                    var sessionRecord = state.Sessions[sessionId];
                    if (sessionRecord.Drafts.TryGetValue(draft.DraftId, out var current))
                    {
                        sessionRecord.Drafts[draft.DraftId] = current with { State = "conflict_pending" };
                        outcomes.Add(new OfflineRecoveryOutcome(current.Resource, "conflict", current.DraftId, exception.Error.Message));
                    }

                    return true;
                }, ct).ConfigureAwait(false);
            }
        }

        await _state.MutateAsync(state =>
        {
            var sessionRecord = state.Sessions[sessionId];
            sessionRecord.Session = sessionRecord.Session with
            {
                State = "online",
                UpdatedAt = DateTimeOffset.UtcNow,
                PendingLocalDraftIds = sessionRecord.Drafts.Values.Where(item => item.State == "conflict_pending").Select(item => item.DraftId).ToArray()
            };
            return true;
        }, ct).ConfigureAwait(false);
        await AuditAsync("offline.reconnected", ctx, new ResourceRef(sessionId, "F-INFO", "offline.session"), conflict ? "conflict" : "reconciled", ct).ConfigureAwait(false);
        return new OfflineConnectReceipt($"reconnect-{Guid.NewGuid():N}", sessionId, conflict ? "conflict" : "reconciled", outcomes, false, DateTimeOffset.UtcNow);
    }

    public async Task<PartialOperationResult> RecordPartialAsync(string operationId, IReadOnlyList<PartialStep> steps, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.NotNull(steps, nameof(steps));
        if (steps.Count == 0) throw V10Guard.Validation("info.partial_steps_required", "F-INFO", "A partial operation must report at least one step outcome.");
        if (steps.Any(step => step.Outcome is not ("confirmed" or "failed" or "unknown")))
            throw V10Guard.Validation("info.partial_outcome_invalid", "F-INFO", "A partial step outcome must be confirmed, failed or unknown.");
        var result = await _state.MutateAsync(state =>
        {
            var seenConfirmed = state.ConfirmedSteps;
            var repeated = false;
            var outcomes = new List<PartialStep>();
            var recovery = new List<string>();
            foreach (var step in steps)
            {
                if (step.Outcome == "confirmed")
                {
                    if (seenConfirmed.Add(step.OperationId))
                    {
                        outcomes.Add(step);
                    }
                    else
                    {
                        repeated = true;
                        outcomes.Add(step with { Detail = "already confirmed; effect was not repeated" });
                    }
                }
                else
                {
                    outcomes.Add(step);
                    recovery.Add(step.Outcome == "failed" ? $"retry_failed:{step.OperationId}" : $"reconcile_unknown:{step.OperationId}");
                }
            }

            if (outcomes.Any(step => step.Outcome == "confirmed")) recovery.Add("confirmed_effects_not_repeated");
            state.PartialOperations[operationId] = outcomeRecord(outcomes);
            return new PartialOperationResult(operationId, outcomes, recovery, repeated, DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
        await AuditAsync("partial.operation_recorded", ctx, new ResourceRef(operationId, "F-INFO", "partial.operation"), "recorded", ct).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<LocalDraft>> InspectDraftsAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        return await _state.ReadAsync(state => state.Sessions.TryGetValue(sessionId, out var record)
            ? record.Drafts.Values.OrderBy(draft => draft.At).ToArray()
            : throw V10Guard.NotFound("info.offline_session_not_found", "F-INFO", "The offline session does not exist."), ct).ConfigureAwait(false);
    }

    private static PartialStep[] outcomeRecord(List<PartialStep> outcomes) => outcomes.ToArray();

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, EffectClass.LocalWrite), ctx, ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow) throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this offline operation.", ctx.TraceId);
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()), ctx, ct).ConfigureAwait(false);
    }

    private sealed class OfflineState
    {
        public Dictionary<string, SessionRecord> Sessions { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> ConfirmedSteps { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, PartialStep[]> PartialOperations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class SessionRecord
    {
        public OfflineSession Session { get; set; } = new("", "", "", "offline", DateTimeOffset.MinValue, []);
        public Dictionary<string, LocalDraft> Drafts { get; set; } = new(StringComparer.Ordinal);
    }
}
