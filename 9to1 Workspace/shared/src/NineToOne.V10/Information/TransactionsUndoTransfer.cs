using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>
/// Transaction coordinator with registered owner participants. Confirmed participant commits are never
/// silently rolled back; a partially committed transaction is explicitly reported per owner.
/// </summary>
public sealed class TransactionCoordinator : ITransactionCoordinator
{
    private readonly JsonState<TxState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, ITransactionParticipant> _participants = new(StringComparer.Ordinal);

    public TransactionCoordinator(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<TxState>(rootDirectory, "info.transactions");
        _permissions = permissions;
        _audit = audit;
    }

    public Task RegisterParticipantAsync(ITransactionParticipant participant, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(participant, nameof(participant));
        V10Guard.Required(participant.ParticipantId, nameof(participant.ParticipantId));
        _participants[participant.ParticipantId] = participant;
        return Task.CompletedTask;
    }

    public async Task<TransactionRecord> BeginAsync(IReadOnlyList<ResourceRef> resources, string isolation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resources, nameof(resources));
        if (resources.Count == 0)
        {
            throw V10Guard.Validation("info.transaction_empty", "F-INFO", "A transaction requires at least one participant resource.");
        }

        foreach (var resource in resources)
        {
            await RequireAsync(resource, ctx, ct).ConfigureAwait(false);
            if (!_participants.ContainsKey(resource.Owner))
            {
                throw V10Guard.Unavailable("info.transaction_participant_missing", "F-INFO", $"No registered transaction participant owns '{resource.Owner}'.", ctx.TraceId, false);
            }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                var created = new TransactionRecord(
                    $"tx-{Guid.NewGuid():N}",
                    ctx.Scope,
                    resources.Select(resource => resource.WithoutRevision()).ToArray(),
                    "open",
                    string.IsNullOrWhiteSpace(isolation) ? "read-committed" : isolation,
                    DateTimeOffset.UtcNow);
                state.Transactions[created.TxId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("transaction.began", ctx, record.TxId, "allowed", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommitOutcome> CommitAsync(string transactionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(transactionId, nameof(transactionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.ReadAsync(
                state => state.Transactions.TryGetValue(transactionId, out var found) ? found : throw V10Guard.NotFound("info.transaction_not_found", "F-INFO", "The transaction does not exist."), ct).ConfigureAwait(false);
            if (record.State != "open" && record.State != "prepared")
            {
                throw V10Guard.Conflict("info.transaction_state", "F-INFO", $"The transaction is already {record.State}.", ctx.TraceId);
            }

            var participants = new List<ITransactionParticipant>();
            foreach (var resource in record.Resources)
            {
                if (!_participants.TryGetValue(resource.Owner, out var participant))
                {
                    throw V10Guard.Unavailable("info.transaction_participant_missing", "F-INFO", $"The transaction participant '{resource.Owner}' is no longer registered.", ctx.TraceId, false);
                }

                participants.Add(participant);
            }

            await SetStateAsync(transactionId, "validating", ctx, ct).ConfigureAwait(false);
            var prepareFailures = new List<string>();
            var prepared = new List<ITransactionParticipant>();
            foreach (var participant in participants.Distinct())
            {
                try
                {
                    var result = await participant.PrepareAsync(record with { State = "prepared" }, ctx, ct).ConfigureAwait(false);
                    if (!result.Prepared)
                    {
                        prepareFailures.Add($"{participant.ParticipantId}: {result.Reason ?? "prepare refused"}");
                    }
                    else
                    {
                        prepared.Add(participant);
                    }
                }
                catch (V10Exception exception)
                {
                    prepareFailures.Add($"{participant.ParticipantId}: {exception.Error.Message}");
                }
            }

            if (prepareFailures.Count > 0)
            {
                foreach (var participant in prepared)
                {
                    try
                    {
                        await participant.AbortAsync(record, ctx, ct).ConfigureAwait(false);
                    }
                    catch (V10Exception)
                    {
                        // The per-owner failure remains in the transaction receipt; no global rollback is claimed.
                    }
                }

                await SetStateAsync(transactionId, "aborted", ctx, ct).ConfigureAwait(false);
                var abortedOutcome = new CommitOutcome(
                    transactionId,
                    TransactionState.Aborted,
                    DateTimeOffset.UtcNow,
                    participants.Distinct().Select(participant => new ParticipantCommitReceipt(participant.ParticipantId, participant.ParticipantId, "aborted", "prepare failed")).ToArray(),
                    prepareFailures);
                await AuditAsync("transaction.aborted", ctx, transactionId, "aborted", ct).ConfigureAwait(false);
                return abortedOutcome;
            }

            await SetStateAsync(transactionId, "committing", ctx, ct).ConfigureAwait(false);
            var receipts = new List<ParticipantCommitReceipt>();
            foreach (var participant in participants.Distinct())
            {
                try
                {
                    var outcome = await participant.CommitAsync(record, ctx, ct).ConfigureAwait(false);
                    receipts.Add(outcome);
                }
                catch (V10Exception exception)
                {
                    receipts.Add(new ParticipantCommitReceipt(participant.ParticipantId, participant.ParticipantId, "failed", exception.Error.Message));
                }
                catch (Exception)
                {
                    receipts.Add(new ParticipantCommitReceipt(participant.ParticipantId, participant.ParticipantId, "unknown", "The owner did not confirm the commit."));
                }
            }

            var confirmed = receipts.Count(item => string.Equals(item.Outcome, "committed", StringComparison.Ordinal));
            var unknown = receipts.Count(item => string.Equals(item.Outcome, "unknown", StringComparison.Ordinal));
            var finalState = confirmed == receipts.Count
                ? TransactionState.Committed
                : confirmed > 0 || unknown > 0
                    ? TransactionState.Partial
                    : TransactionState.Failed;
            await SetStateAsync(transactionId, finalState.ToString().ToLowerInvariant(), ctx, ct).ConfigureAwait(false);
            await AuditAsync("transaction.committed", ctx, transactionId, finalState.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return new CommitOutcome(transactionId, finalState, DateTimeOffset.UtcNow, receipts, unknown > 0 ? ["unknown participant outcomes were not reported as committed"] : null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AbortReceipt> AbortAsync(string transactionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(transactionId, nameof(transactionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.ReadAsync(
                state => state.Transactions.TryGetValue(transactionId, out var found) ? found : throw V10Guard.NotFound("info.transaction_not_found", "F-INFO", "The transaction does not exist."), ct).ConfigureAwait(false);
            if (record.State is "committed" or "partial" or "failed" or "aborted")
            {
                throw V10Guard.Conflict("info.transaction_state", "F-INFO", "A finalised transaction cannot be aborted.", ctx.TraceId);
            }

            var messages = new List<string>();
            foreach (var owner in record.Resources.Select(resource => resource.Owner).Distinct(StringComparer.Ordinal))
            {
                if (_participants.TryGetValue(owner, out var participant))
                {
                    try
                    {
                        await participant.AbortAsync(record, ctx, ct).ConfigureAwait(false);
                    }
                    catch (V10Exception exception)
                    {
                        messages.Add($"{owner}: {exception.Error.Message}");
                    }
                }
                else
                {
                    messages.Add($"{owner}: participant not registered");
                }
            }

            await SetStateAsync(transactionId, "aborted", ctx, ct).ConfigureAwait(false);
            await AuditAsync("transaction.aborted", ctx, transactionId, "aborted", ct).ConfigureAwait(false);
            return new AbortReceipt(transactionId, TransactionState.Aborted, DateTimeOffset.UtcNow, messages);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TransactionRecord?> InspectAsync(string transactionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(transactionId, nameof(transactionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Transactions.TryGetValue(transactionId, out var found) ? found : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SetStateAsync(string transactionId, string state, RequestContext ctx, CancellationToken ct)
    {
        await _state.MutateAsync(persisted =>
        {
            if (persisted.Transactions.TryGetValue(transactionId, out var current))
            {
                persisted.Transactions[transactionId] = current with { State = state };
            }

            return true;
        }, ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version, resource, ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to include this resource in a transaction.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string transactionId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(transactionId, "F-INFO", "transaction"), "F-INFO", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class TxState
    {
        public Dictionary<string, TransactionRecord> Transactions { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Undo/redo over owner-supplied inverse operations. External effects are preserved and never claimed undone.</summary>
public sealed class UndoService : IUndoService
{
    private readonly JsonState<UndoState> _state;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IUndoOwner> _owners = new(StringComparer.Ordinal);

    public UndoService(string rootDirectory, IResourceRegistry registry, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<UndoState>(rootDirectory, "info.undo");
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public Task RegisterOwnerAsync(IUndoOwner owner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(owner, nameof(owner));
        V10Guard.Required(owner.OwnerId, nameof(owner.OwnerId));
        _owners[owner.OwnerId] = owner;
        return Task.CompletedTask;
    }

    public async Task<UndoRecordReceipt> RecordAsync(UndoGroup group, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(group, nameof(group));
        V10Guard.NotNull(group.Resource, nameof(group.Resource));
        if (!_owners.ContainsKey(group.Resource.Owner))
        {
            throw V10Guard.Unsupported("info.undo_owner_missing", "F-INFO", "The resource owner does not provide an inverse operation for undo.", ctx.TraceId);
        }

        await RequireAsync(group.Resource, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                var history = History(state, HistoryKey(ctx.Scope));
                history.Undo.Add(group);
                history.Redo.Clear();
                history.LastRevision = group.AfterRevision;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("undo.recorded", ctx, group.Resource, "allowed", ct).ConfigureAwait(false);
            return new UndoRecordReceipt($"undo-record-{Guid.NewGuid():N}", group, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UndoReceipt> UndoAsync(Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = HistoryKey(scope);
            var group = await _state.ReadAsync(state => state.Histories.TryGetValue(key, out var history) && history.Undo.Count > 0 ? history.Undo[^1] : null, ct).ConfigureAwait(false);
            if (group is null)
            {
                throw V10Guard.Conflict("info.undo_empty", "F-INFO", "There is no recorded undo group for this scope.", ctx.TraceId);
            }

            await RequireAsync(group.Resource, ctx, ct).ConfigureAwait(false);
            var resolved = await _registry.ResolveAsync(group.Resource, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
            {
                throw V10Guard.Conflict("info.undo_conflict", "F-INFO", "The resource is no longer available for undo.", ctx.TraceId);
            }

            if (resolved.Resource.Ref.Revision != group.AfterRevision)
            {
                throw V10Guard.Conflict("info.undo_conflict", "F-INFO", "A newer commit exists after the undo group; resolve the conflict before undo.", ctx.TraceId);
            }

            if (!_owners.TryGetValue(group.Resource.Owner, out var owner))
            {
                throw V10Guard.Unsupported("info.undo_owner_missing", "F-INFO", "The resource owner no longer provides inverse operations.", ctx.TraceId);
            }

            var newRevision = await owner.ApplyInverseAsync(group, "undo", ctx, ct).ConfigureAwait(false);
            await _state.MutateAsync(state =>
            {
                var history = History(state, HistoryKey(ctx.Scope));
                if (history.Undo.Count > 0 && history.Undo[^1].GroupId == group.GroupId)
                {
                    history.Undo.RemoveAt(history.Undo.Count - 1);
                }

                history.Redo.Add(group);
                history.LastRevision = newRevision ?? group.BeforeRevision;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("undo.applied", ctx, group.Resource, "allowed", ct).ConfigureAwait(false);
            return new UndoReceipt($"undo-{Guid.NewGuid():N}", "undo", newRevision, group.ExternalEffects, DateTimeOffset.UtcNow, group.ExternalEffects.Count > 0 ? "Confirmed external effects are not reversed; a separate reviewed compensation is required." : null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UndoReceipt> RedoAsync(Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = HistoryKey(scope);
            var snapshot = await _state.ReadAsync(state => state.Histories.TryGetValue(key, out var history) ? history : null, ct).ConfigureAwait(false);
            if (snapshot is null || snapshot.Redo.Count == 0)
            {
                throw V10Guard.Conflict("info.redo_empty", "F-INFO", "There is no recorded redo group for this scope.", ctx.TraceId);
            }

            var group = snapshot.Redo[^1];
            await RequireAsync(group.Resource, ctx, ct).ConfigureAwait(false);
            var resolved = await _registry.ResolveAsync(group.Resource, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
            {
                throw V10Guard.Conflict("info.redo_conflict", "F-INFO", "The resource is no longer available for redo.", ctx.TraceId);
            }

            if (snapshot.LastRevision is not null && resolved.Resource.Ref.Revision != snapshot.LastRevision)
            {
                throw V10Guard.Conflict("info.redo_conflict", "F-INFO", "Redo is bounded by a newer commit; resolve the conflict before redo.", ctx.TraceId);
            }

            if (!_owners.TryGetValue(group.Resource.Owner, out var owner))
            {
                throw V10Guard.Unsupported("info.undo_owner_missing", "F-INFO", "The resource owner no longer provides inverse operations.", ctx.TraceId);
            }

            var newRevision = await owner.ApplyInverseAsync(group, "redo", ctx, ct).ConfigureAwait(false);
            await _state.MutateAsync(state =>
            {
                var history = History(state, HistoryKey(ctx.Scope));
                if (history.Redo.Count > 0 && history.Redo[^1].GroupId == group.GroupId)
                {
                    history.Redo.RemoveAt(history.Redo.Count - 1);
                }

                history.Undo.Add(group);
                history.LastRevision = newRevision ?? group.AfterRevision;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("redo.applied", ctx, group.Resource, "allowed", ct).ConfigureAwait(false);
            return new UndoReceipt($"redo-{Guid.NewGuid():N}", "redo", newRevision, group.ExternalEffects, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UndoHistory> InspectAsync(Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Histories.TryGetValue(HistoryKey(scope), out var history))
                {
                    return new UndoHistory([], [], null);
                }

                return new UndoHistory(history.Undo.ToArray(), history.Redo.ToArray(), history.LastRevision);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string HistoryKey(Scope scope) => $"{scope.WorkspaceId}|{scope.PrincipalId}";

    private static ScopeHistory History(UndoState state, string key)
    {
        if (!state.Histories.TryGetValue(key, out var history))
        {
            history = new ScopeHistory();
            state.Histories[key] = history;
        }

        return history;
    }

    private async Task RequireAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version, resource, ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to undo or redo this resource.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef resource, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, resource, resource.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class UndoState
    {
        public Dictionary<string, ScopeHistory> Histories { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class ScopeHistory
    {
        public List<UndoGroup> Undo { get; set; } = [];
        public List<UndoGroup> Redo { get; set; } = [];
        public string? LastRevision { get; set; }
    }
}

/// <summary>Durable import/export jobs. Imports create new resources and preserve originals; exports never mutate sources.</summary>
public sealed class TransferService : ITransferService
{
    private readonly JsonState<TransferState> _state;
    private readonly IResourceRegistry _registry;
    private readonly IProvenanceService _provenance;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly string _exportDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TransferService(string rootDirectory, IResourceRegistry registry, IProvenanceService provenance, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<TransferState>(rootDirectory, "info.transfers");
        _registry = registry;
        _provenance = provenance;
        _permissions = permissions;
        _audit = audit;
        _exportDirectory = Path.Combine(rootDirectory, "exports");
        Directory.CreateDirectory(_exportDirectory);
    }

    public async Task<TransferJob> BeginImportAsync(ImportRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TargetOwner, nameof(request.TargetOwner));
        V10Guard.Required(request.Title, nameof(request.Title));
        V10Guard.Required(request.FormatHint, nameof(request.FormatHint));
        await RequireAsync("transfer.import", "import", request.TargetOwner, ["import"], ctx, ct).ConfigureAwait(false);
        var jobId = $"transfer-{Guid.NewGuid():N}";
        var started = DateTimeOffset.UtcNow;
        var newRef = new ResourceRef($"import-{Guid.NewGuid():N}", request.TargetOwner, request.FormatHint);
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(newRef, "imported", request.SourceRef, ctx.Principal, "F-INFO.transfer"),
            ctx,
            ct).ConfigureAwait(false);
        var resource = await _registry.RegisterAsync(
            new RegisterResourceRequest(
                newRef,
                request.Title,
                request.FormatHint,
                "1.0.0",
                request.FormatHint,
                Classification.Private,
                request.Content,
                provenance.Record.RecordId,
                request.Metadata),
            ctx,
            ct).ConfigureAwait(false);
        return await SaveJobAsync(
            new TransferJob(jobId, "import", "completed", started, DateTimeOffset.UtcNow, 1, 1, [new OwnerOutcome(request.TargetOwner, "imported")], [resource.Ref]),
            ctx,
            ct).ConfigureAwait(false);
    }

    public async Task<TransferJob> BeginExportAsync(ExportRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DestinationOwner, nameof(request.DestinationOwner));
        V10Guard.Required(request.Format, nameof(request.Format));
        if (request.Resources.Count == 0)
        {
            throw V10Guard.Validation("info.export_empty", "F-INFO", "An export requires at least one resource.");
        }

        await RequireAsync("transfer.export", "export", request.DestinationOwner, ["export"], ctx, ct).ConfigureAwait(false);
        var jobId = $"transfer-{Guid.NewGuid():N}";
        var started = DateTimeOffset.UtcNow;
        var outcomes = new List<OwnerOutcome>();
        var bundles = new List<object>();
        foreach (var resource in request.Resources)
        {
            var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
            {
                var history = request.IncludeHistory
                    ? await _registry.HistoryAsync(resource, ctx, ct).ConfigureAwait(false)
                    : [];
                bundles.Add(new
                {
                    resource = resolved.Resource.Ref.IdentityKey,
                    revision = resolved.Resource.Ref.Revision,
                    title = resolved.Resource.Title,
                    format = resolved.Resource.FormatType,
                    codec = resolved.Resource.CodecId,
                    content = resolved.Resource.Content,
                    history
                });
                outcomes.Add(new OwnerOutcome(resolved.Resource.Ref.Owner, "exported"));
            }
            else
            {
                outcomes.Add(new OwnerOutcome(resource.Owner, "failed", "resource unavailable or not permitted"));
            }
        }

        var path = Path.Combine(_exportDirectory, $"{jobId}.{Sanitize(request.Format)}");
        var payload = V10Json.Serialize(new { jobId = jobId, format = request.Format, destination = request.DestinationOwner, exportedAt = DateTimeOffset.UtcNow, resources = bundles });
        await File.WriteAllTextAsync(path, payload, ct).ConfigureAwait(false);
        outcomes.Add(new OwnerOutcome(request.DestinationOwner, "written", path));
        var failed = outcomes.Any(outcome => outcome.Outcome == "failed");
        var job = new TransferJob(jobId, "export", failed ? "partial" : "completed", started, DateTimeOffset.UtcNow, request.Resources.Count, bundles.Count, outcomes, [], failed ? new ErrorEnvelope("info.transfer_failed", ErrorCategory.Unavailable, "One or more resources could not be exported.", false, "F-INFO", [], ctx.TraceId ?? "local") : null);
        return await SaveJobAsync(job, ctx, ct).ConfigureAwait(false);
    }

    public async Task<TransferJob> StatusAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Jobs.TryGetValue(jobId, out var job) ? job : throw V10Guard.NotFound("info.transfer_not_found", "F-INFO", "The transfer job does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TransferJob> CancelAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Jobs.TryGetValue(jobId, out var job))
                {
                    throw V10Guard.NotFound("info.transfer_not_found", "F-INFO", "The transfer job does not exist.");
                }

                if (job.State is "completed" or "failed" or "cancelled")
                {
                    return job;
                }

                var cancelled = job with { State = "cancelled", CompletedAt = DateTimeOffset.UtcNow };
                state.Jobs[jobId] = cancelled;
                return cancelled;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TransferJob> SaveJobAsync(TransferJob job, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Jobs[job.JobId] = job;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, $"transfer.{job.Kind}", new ResourceRef(job.JobId, "F-INFO", "transfer"), "F-INFO", ctx.Scope, job.State, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
        return job;
    }

    private async Task RequireAsync(string capability, string targetId, string targetOwner, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, new ResourceRef(targetId, targetOwner, "transfer"), ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this transfer.", ctx.TraceId);
        }
    }

    private static string Sanitize(string value) => string.Concat(value.Select(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '_'));

    private sealed class TransferState
    {
        public Dictionary<string, TransferJob> Jobs { get; set; } = new(StringComparer.Ordinal);
    }
}
