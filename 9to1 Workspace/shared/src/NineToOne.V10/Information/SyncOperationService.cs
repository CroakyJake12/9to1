using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Synchronisation operations with durable operation identities, pinned source and base
/// revisions, explicit queued/transferred/confirmed states and conflict evidence. Reconnect
/// reconciles confirmed work before retry; duplicate operations never duplicate content and a
/// stale update never displaces a newer local revision.</summary>
public sealed class SyncOperationService : ISyncOperationService
{
    private readonly JsonState<SyncOperationStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SyncOperationService(string rootDirectory, IResourceRegistry registry, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<SyncOperationStore>(rootDirectory, "info.sync-operations");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<SyncOperation> QueueAsync(SyncOperationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.ParticipantId, nameof(request.ParticipantId));
        V10Guard.NotNull(request.Content, nameof(request.Content));
        var resource = request.Resource.WithoutRevision();
        await RequireAsync("resource.write", resource, ["write", "use"], ctx, ct).ConfigureAwait(false);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        var current = resolved.Resource.Ref;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var operation = await _state.MutateAsync(state =>
            {
                if (state.Operations.TryGetValue(request.OperationId, out var existing))
                {
                    if (!string.Equals(existing.ParticipantId, request.ParticipantId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Conflict("sync.operation_owner_mismatch", "F-INFO", "The operation identity belongs to another participant.", ctx.TraceId);
                    }

                    return existing with { Duplicate = true };
                }

                var queued = new SyncOperation(
                    request.OperationId,
                    request.ParticipantId,
                    resource,
                    request.SourceRevision ?? current.Revision,
                    request.BaseRevision ?? current.Revision,
                    request.Content,
                    V10Hashing.Sha256(request.Content),
                    "queued",
                    null,
                    null,
                    DateTimeOffset.UtcNow,
                    null,
                    false);
                state.Operations[queued.OperationId] = queued;
                return queued;
            }, ct).ConfigureAwait(false);
            await AuditAsync("sync.operation_queued", ctx, operation.Resource, operation.State, ct).ConfigureAwait(false);
            return operation;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncOperation> TransferAsync(string operationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await InspectAsync(operationId, ctx, ct).ConfigureAwait(false);
        if (operation.State is "transferred" or "confirmed" or "conflict")
        {
            return operation with { Duplicate = true };
        }

        await RequireAsync("resource.write", operation.Resource, ["write", "use"], ctx, ct).ConfigureAwait(false);
        var updated = await MutateAsync(operationId, item => item with
        {
            State = "transferred",
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("sync.operation_transferred", ctx, updated.Resource, updated.State, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<SyncOperation> ConfirmAsync(string operationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await InspectAsync(operationId, ctx, ct).ConfigureAwait(false);
        if (operation.State == "confirmed")
        {
            return operation with { Duplicate = true };
        }

        if (operation.State == "conflict")
        {
            return operation with { Duplicate = true };
        }

        if (operation.State != "transferred")
        {
            throw V10Guard.Conflict("sync.not_transferred", "F-INFO", "Only a transferred operation can be confirmed.", ctx.TraceId);
        }

        try
        {
            var receipt = await _registry.CommitAsync(
                operation.Resource,
                operation.BaseRevision,
                new ChangeSet("Sync confirmed update", operation.Content),
                ctx,
                ct).ConfigureAwait(false);
            var confirmed = await MutateAsync(operationId, item => item with
            {
                State = "confirmed",
                ConfirmedRevision = receipt.Revision,
                Message = "Confirmed synchronised update.",
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("sync.operation_confirmed", ctx, confirmed.Resource.WithRevision(receipt.Revision), "confirmed", ct).ConfigureAwait(false);
            return confirmed;
        }
        catch (V10Exception error) when (error.Error.Code is "info.stale_revision" or "info.lifecycle_locked")
        {
            var current = await _registry.ResolveAsync(operation.Resource, ctx, ct).ConfigureAwait(false);
            var local = current.Availability == ResourceAvailability.Available ? current.Resource : null;
            var evidence = new SyncConflictEvidence(
                operation.Resource,
                operation.BaseRevision,
                local?.Ref.Revision,
                local?.Content,
                operation.SourceRevision,
                operation.Content,
                "The update is based on an older revision and did not displace the newer local revision.");
            var conflict = await MutateAsync(operationId, item => item with
            {
                State = "conflict",
                Message = evidence.Message,
                Conflicts = AppendConflict(item.Conflicts, evidence),
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("sync.operation_conflict", ctx, conflict.Resource, "conflict", ct).ConfigureAwait(false);
            return conflict;
        }
    }

    public async Task<SyncOperation> InspectAsync(string operationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        return await _state.ReadAsync(state => state.Operations.TryGetValue(operationId, out var operation)
            ? operation
            : throw V10Guard.NotFound("sync.operation_not_found", "F-INFO", "The sync operation does not exist."), ct).ConfigureAwait(false);
    }

    public async Task<SyncReconnectResult> ReconnectAsync(string participantId, IReadOnlyList<string> confirmedOperationIds,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(participantId, nameof(participantId));
        V10Guard.NotNull(confirmedOperationIds, nameof(confirmedOperationIds));
        var operations = await _state.ReadAsync(state => state.Operations.Values
            .Where(item => item.ParticipantId == participantId)
            .OrderBy(item => item.UpdatedAt)
            .ToArray(), ct).ConfigureAwait(false);
        var confirmed = new List<string>();
        var conflicts = new List<SyncConflictEvidence>();
        foreach (var operationId in confirmedOperationIds.Distinct(StringComparer.Ordinal))
        {
            var operation = operations.FirstOrDefault(item => item.OperationId == operationId);
            if (operation is not null && operation.State is "transferred" or "confirmed" or "conflict")
            {
                var result = await ConfirmAsync(operationId, ctx, ct).ConfigureAwait(false);
                if (result.State == "confirmed")
                {
                    confirmed.Add(result.OperationId);
                }
                else if (result.Conflicts is not null)
                {
                    conflicts.AddRange(result.Conflicts);
                }
            }
        }

        var current = await _state.ReadAsync(state => state.Operations.Values
            .Where(item => item.ParticipantId == participantId)
            .ToArray(), ct).ConfigureAwait(false);
        var retry = current
            .Where(item => item.State is "queued" or "transferred" && !confirmed.Contains(item.OperationId, StringComparer.Ordinal))
            .Select(item => item.OperationId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var outcome = conflicts.Count > 0 ? "conflict" : confirmed.Count > 0 ? "reconciled" : "unchanged";
        await AuditAsync("sync.reconnected", ctx, new ResourceRef(participantId, "F-INFO", "sync.participant"), outcome, ct).ConfigureAwait(false);
        return new SyncReconnectResult(outcome, participantId, confirmed, retry, conflicts, DateTimeOffset.UtcNow);
    }

    private async Task<SyncOperation> MutateAsync(string operationId, Func<SyncOperation, SyncOperation> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Operations.TryGetValue(operationId, out var found))
                {
                    throw V10Guard.NotFound("sync.operation_not_found", "F-INFO", "The sync operation does not exist.");
                }

                var updated = update(found);
                state.Operations[operationId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static SyncConflictEvidence[] AppendConflict(IReadOnlyList<SyncConflictEvidence>? existing, SyncConflictEvidence evidence) =>
        [.. existing ?? [], evidence];

    private async Task RequireAsync(string capability, ResourceRef resource, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this sync operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SyncOperationStore
    {
        public Dictionary<string, SyncOperation> Operations { get; set; } = new(StringComparer.Ordinal);
    }
}
