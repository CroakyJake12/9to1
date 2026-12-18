using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Typed shared transfer/clipboard payload. Targets validate permission, format and
/// revision before committing through the owning registry; cancel changes nothing; move asks
/// the source owner to remove the original only after target acceptance.</summary>
public sealed class TransferPayloadService : ITransferPayloadService
{
    private readonly JsonState<PayloadState> _state;
    private readonly IResourceRegistry _registry;
    private readonly IProvenanceService _provenance;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TransferPayloadService(string rootDirectory, IResourceRegistry registry, IProvenanceService provenance, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<PayloadState>(rootDirectory, "info.transferpayloads");
        _registry = registry;
        _provenance = provenance;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<TransferPayload> CreateAsync(ResourceRef origin, string? originRevision, string mediaSchema,
        IReadOnlyList<TransferMode> requestedModes, IReadOnlyList<string> fallbackRepresentations,
        Classification classification, string provenance, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(origin, nameof(origin));
        V10Guard.Required(mediaSchema, nameof(mediaSchema));
        V10Guard.Required(provenance, nameof(provenance));
        V10Guard.NotNull(requestedModes, nameof(requestedModes));
        if (requestedModes.Count == 0) throw V10Guard.Validation("info.transfer_modes_required", "F-INFO", "A transfer payload requires at least one requested mode.");
        if (requestedModes.Any(mode => mode == TransferMode.Move) && origin.Revision is null && originRevision is null)
            throw V10Guard.Validation("info.transfer_move_origin_revision", "F-INFO", "A move transfer requires the exact origin revision.");
        await RequireAsync("resource.read", origin, ["read", "export", "use"], EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        var payload = await _state.MutateAsync(state =>
        {
            var created = new TransferPayload($"payload-{Guid.NewGuid():N}", origin, originRevision ?? origin.Revision,
                mediaSchema, requestedModes.Distinct().ToArray(), fallbackRepresentations.ToArray(), classification,
                provenance, content, V10Hashing.Sha256(content), DateTimeOffset.UtcNow);
            state.Payloads[created.PayloadId] = new PayloadRecord { Payload = created };
            return created;
        }, ct).ConfigureAwait(false);
        return payload;
    }

    public async Task<TransferPayloadCommitReceipt> CommitAsync(string payloadId, TransferMode mode, ResourceRef target,
        string? targetExpectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(payloadId, nameof(payloadId));
        V10Guard.NotNull(target, nameof(target));
        await RequireAsync("resource.write", target, ["write", "create", "use"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        var record = await _state.ReadAsync(state => state.Payloads.TryGetValue(payloadId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null) throw V10Guard.NotFound("info.transfer_payload_not_found", "F-INFO", "The transfer payload does not exist.");
        if (record.State != "open")
        {
            return new TransferPayloadCommitReceipt($"transfer-{Guid.NewGuid():N}", payloadId, mode, record.State, null, null, false, false, [], DateTimeOffset.UtcNow,
                new ErrorEnvelope("info.transfer_already_final", ErrorCategory.Conflict, "The transfer payload is already committed or cancelled; no target change was made.", false, "F-INFO", [], ctx.TraceId ?? "local"));
        }
        if (!record.Payload.RequestedModes.Contains(mode))
        {
            return new TransferPayloadCommitReceipt($"transfer-{Guid.NewGuid():N}", payloadId, mode, "rejected", null, null, false, false, [], DateTimeOffset.UtcNow,
                new ErrorEnvelope("info.transfer_mode_not_requested", ErrorCategory.Permission, "The requested transfer mode is not admitted by the payload.", false, "F-INFO", [], ctx.TraceId ?? "local"));
        }
        var targetResolved = await _registry.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        if (targetResolved.Availability != ResourceAvailability.Available || targetResolved.Resource is null)
        {
            return new TransferPayloadCommitReceipt($"transfer-{Guid.NewGuid():N}", payloadId, mode, "unavailable", null, null, false, false, [], DateTimeOffset.UtcNow,
                new ErrorEnvelope("info.transfer_target_unavailable", ErrorCategory.Unavailable, "The target owner resource is not available; nothing was changed.", false, "F-INFO", [], ctx.TraceId ?? "local"));
        }
        if (targetExpectedRevision is not null && targetResolved.Resource.Ref.Revision != targetExpectedRevision)
        {
            return new TransferPayloadCommitReceipt($"transfer-{Guid.NewGuid():N}", payloadId, mode, "conflict", null, null, false, false, [], DateTimeOffset.UtcNow,
                new ErrorEnvelope("info.stale_revision", ErrorCategory.Conflict, "The target revision changed; the transfer was not committed.", false, "F-INFO", [], ctx.TraceId ?? "local"));
        }

        var payload = record.Payload;
        var unsupported = payload.MediaSchema.StartsWith("unknown/", StringComparison.OrdinalIgnoreCase) ||
            payload.MediaSchema.Contains("+unsupported", StringComparison.OrdinalIgnoreCase);
        var resultRef = new ResourceRef($"transfer-{payload.PayloadId[8..]}-{mode.ToString().ToLowerInvariant()}",
            target.Owner, "document");
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["transfer.mode"] = mode.ToString(),
            ["transfer.origin"] = payload.Origin.IdentityKey,
            ["transfer.originRevision"] = payload.OriginRevision ?? string.Empty,
            ["transfer.mediaSchema"] = payload.MediaSchema,
            ["transfer.payloadId"] = payload.PayloadId,
            ["transfer.classification"] = payload.Classification.ToString(),
            ["transfer.provenance"] = payload.Provenance,
            ["transfer.unsupportedPreserved"] = unsupported ? "true" : "false",
            ["transfer.fallbackRepresentations"] = string.Join(",", payload.FallbackRepresentations)
        };
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(resultRef, mode.ToString().ToLowerInvariant(), payload.Origin.ToString(), ctx.Principal, "F-INFO.transferpayload"),
            ctx, ct).ConfigureAwait(false);
        await _registry.RegisterAsync(new RegisterResourceRequest(resultRef, $"Transferred {payload.MediaSchema}",
            "document", "1.0.0", "document", payload.Classification, payload.Content, provenance.Record.RecordId, metadata), ctx, ct).ConfigureAwait(false);

        var removed = false;
        if (mode == TransferMode.Move)
        {
            var origin = await _registry.ResolveAsync(payload.Origin, ctx, ct).ConfigureAwait(false);
            if (origin.Availability == ResourceAvailability.Available && origin.Resource is not null)
            {
                await _registry.SetLifecycleAsync(payload.Origin, "trashed", origin.Resource.Ref.Revision, ctx, ct).ConfigureAwait(false);
                removed = true;
            }
        }

        await _state.MutateAsync(state =>
        {
            if (state.Payloads.TryGetValue(payloadId, out var current))
            {
                current.State = "committed";
                current.Result = resultRef.IdentityKey;
                current.SourceRemoved = removed;
                current.Mode = mode;
            }

            return true;
        }, ct).ConfigureAwait(false);
        await AuditAsync("transfer.committed", ctx, resultRef, "allowed", ct).ConfigureAwait(false);
        return new TransferPayloadCommitReceipt($"transfer-{Guid.NewGuid():N}", payloadId, mode, "committed", resultRef,
            provenance.Record.RecordId, removed, unsupported, unsupported ? [payload.MediaSchema, .. payload.FallbackRepresentations] : [], DateTimeOffset.UtcNow);
    }

    public async Task<TransferPayloadCommitReceipt> CancelAsync(string payloadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(payloadId, nameof(payloadId));
        var cancelled = await _state.MutateAsync(state =>
        {
            if (!state.Payloads.TryGetValue(payloadId, out var record))
                throw V10Guard.NotFound("info.transfer_payload_not_found", "F-INFO", "The transfer payload does not exist.");
            if (record.State == "open")
            {
                record.State = "cancelled";
                return true;
            }

            return false;
        }, ct).ConfigureAwait(false);
        return new TransferPayloadCommitReceipt($"transfer-cancel-{Guid.NewGuid():N}", payloadId, TransferMode.Copy,
            cancelled ? "cancelled" : "unchanged", null, null, false, false, [], DateTimeOffset.UtcNow);
    }

    public async Task<TransferPayload> InspectAsync(string payloadId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(payloadId, nameof(payloadId));
        return await _state.ReadAsync(state => state.Payloads.TryGetValue(payloadId, out var record)
            ? record.Payload
            : throw V10Guard.NotFound("info.transfer_payload_not_found", "F-INFO", "The transfer payload does not exist."), ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, EffectClass effectClass, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, scopes, effectClass), ctx, ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this transfer operation.", ctx.TraceId);
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()), ctx, ct).ConfigureAwait(false);
    }

    private sealed class PayloadState
    {
        public Dictionary<string, PayloadRecord> Payloads { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PayloadRecord
    {
        public TransferPayload Payload { get; set; } = new("", new ResourceRef("", "", ""), null, "", [], [], Classification.Private, "", "", "", DateTimeOffset.MinValue);
        public string State { get; set; } = "open";
        public string? Result { get; set; }
        public bool SourceRemoved { get; set; }
        public TransferMode Mode { get; set; }
    }
}
