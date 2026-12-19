using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Typed mutation boundary over the canonical operation runtime and durable job
/// service. It validates caller, acting account, target references, expected revisions and
/// permission requirements before dispatch; records confirmed effects and resulting resources
/// or revisions; and returns an observable durable job for long work instead of premature
/// completion.</summary>
public sealed class TypedOperationService : ITypedOperationService
{
    private readonly JsonState<TypedOperationStore> _state;
    private readonly IOperationRuntime _operations;
    private readonly IDurableJobService _jobs;
    private readonly IResourceRegistry _registry;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TypedOperationService(
        string rootDirectory,
        IOperationRuntime operations,
        IDurableJobService jobs,
        IResourceRegistry registry,
        IPermissionAuthority permissions,
        IAuditService audit)
    {
        _state = new JsonState<TypedOperationStore>(rootDirectory, "info.typed-operations");
        _operations = operations;
        _jobs = jobs;
        _registry = registry;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<TypedOperationResult> ExecuteAsync(TypedOperationRequest request, IOperationHandler handler,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(handler, nameof(handler));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.ActionId, nameof(request.ActionId));
        V10Guard.Required(request.ActionVersion, nameof(request.ActionVersion));
        V10Guard.NotNull(request.Caller, nameof(request.Caller));
        V10Guard.Required(request.ActingAccount, nameof(request.ActingAccount));
        V10Guard.NotNull(request.Arguments, nameof(request.Arguments));
        V10Guard.Required(request.PermissionCapability, nameof(request.PermissionCapability));
        if (request.Targets.Count == 0)
        {
            throw V10Guard.Validation("typed.targets_required", "F-INFO", "A typed mutation must identify at least one target reference.");
        }

        if (request.RequiredScopes.Count == 0)
        {
            throw V10Guard.Validation("typed.permission_scopes_required", "F-INFO", "A typed mutation must identify its required permission scopes.");
        }

        var targets = request.Targets.Select(target => target.WithoutRevision()).ToArray();
        if (targets.Select(target => target.IdentityKey).Distinct(StringComparer.Ordinal).Count() != targets.Length)
        {
            throw V10Guard.Validation("typed.targets_duplicate", "F-INFO", "A typed mutation must identify distinct target references.");
        }

        foreach (var target in targets)
        {
            if (!request.ExpectedRevisions.TryGetValue(target.IdentityKey, out var expected) || string.IsNullOrWhiteSpace(expected))
            {
                throw V10Guard.Validation("typed.expected_revision_required", "F-INFO", "Every typed mutation target must identify its expected revision.");
            }
        }

        var expectedRevisions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            expectedRevisions[target.IdentityKey] = request.ExpectedRevisions[target.IdentityKey];
        }

        var argumentsDigest = V10Hashing.Sha256(request.Arguments);
        var fingerprint = string.Join("|",
            request.ActionId, request.ActionVersion, request.Caller.PrincipalId, request.ActingAccount,
            string.Join(",", targets.Select(target => target.IdentityKey + "@" + expectedRevisions[target.IdentityKey])),
            argumentsDigest, request.PermissionCapability, string.Join(",", request.RequiredScopes),
            request.LongRunning ? "long" : "short");
        var existing = await _state.ReadAsync(state => state.Records.TryGetValue(request.OperationId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("typed.operation_identity_conflict", "F-INFO",
                    "The operation identity was already used with different action, caller, targets, revisions or arguments.", ctx.TraceId);
            }

            return existing.Result with { Replayed = true, TransportAck = "acknowledged" };
        }

        if (!string.Equals(request.Caller.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) ||
            !string.Equals(request.Caller.Kind, ctx.Principal.Kind))
        {
            return await StoreAsync(request, targets, expectedRevisions, argumentsDigest, Rejected(request, "denied",
                "The selected caller does not match the authenticated principal.", ErrorFor("typed.caller_mismatch", "The selected caller does not match the authenticated principal.", ctx)),
                "denied", ct).ConfigureAwait(false);
        }

        foreach (var target in targets)
        {
            var expected = expectedRevisions[target.IdentityKey];
            var resolved = await _registry.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Denied)
            {
                return await StoreAsync(request, targets, expectedRevisions, argumentsDigest,
                    Rejected(request, "denied", "The operation is not permitted."), "denied", ct).ConfigureAwait(false);
            }

            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
            {
                return await StoreAsync(request, targets, expectedRevisions, argumentsDigest,
                    Rejected(request, "conflict", "A typed mutation target is not available."), "conflict", ct).ConfigureAwait(false);
            }

            if (!string.Equals(resolved.Resource.Ref.Revision, expected, StringComparison.Ordinal))
            {
                return await StoreAsync(request, targets, expectedRevisions, argumentsDigest,
                    Rejected(request, "conflict",
                        $"The typed mutation expected revision '{expected}' for the target, but the current revision is '{resolved.Resource.Ref.Revision}'."),
                    "conflict", ct).ConfigureAwait(false);
            }

            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, request.PermissionCapability, V10Contract.Version,
                    resolved.Resource.Ref, ctx.Scope, request.RequiredScopes, EffectClass.LocalWrite, ExpectedRevision: expected),
                ctx,
                ct).ConfigureAwait(false);
            if (decision.Kind != PolicyDecisionKind.Allow)
            {
                return await StoreAsync(request, targets, expectedRevisions, argumentsDigest,
                    Rejected(request, "denied", "The operation is not permitted."), "denied", ct).ConfigureAwait(false);
            }
        }

        var permissionRequirement = $"{request.PermissionCapability}({string.Join(",", request.RequiredScopes)})";
        if (request.LongRunning)
        {
            var job = await _jobs.SubmitAsync(
                new DurableJobRequest($"{request.ActionId} {request.OperationId}", ctx.Principal.PrincipalId,
                    ctx.Scope, 5, request.RequiredScopes, []),
                ctx,
                ct).ConfigureAwait(false);
            var accepted = new TypedOperationResult(
                request.OperationId,
                request.ActionId,
                request.ActionVersion,
                "accepted",
                "acknowledged",
                "accepted",
                ctx.Principal,
                request.ActingAccount,
                targets,
                expectedRevisions,
                argumentsDigest,
                permissionRequirement,
                job.JobId,
                Replayed: false,
                ConfirmedEffects: [],
                ResultingResources: [],
                Message: "The typed mutation was accepted as an observable durable job; its effect is not yet confirmed.");
            var storedAccepted = await StoreAsync(request, targets, expectedRevisions, argumentsDigest, accepted, "accepted", ct).ConfigureAwait(false);
            await AuditAsync("typed.operation_accepted", ctx, targets[0], storedAccepted.Outcome, ct).ConfigureAwait(false);
            return storedAccepted;
        }

        var primary = targets[0];
        var envelope = new OperationEnvelope(
            request.OperationId,
            ctx.Principal,
            request.ActionId,
            request.ActionVersion,
            primary,
            expectedRevisions[primary.IdentityKey],
            ctx.Scope,
            EffectClass.LocalWrite,
            request.OperationId,
            null,
            argumentsDigest,
            request.ActingAccount,
            RiskClass.Medium,
            ctx.SessionId,
            request.ActingAccount);
        var capturing = new CapturingHandler(handler);
        var dispatch = await _operations.ExecuteAsync(envelope, request.Arguments, capturing, ctx, ct).ConfigureAwait(false);
        if (dispatch.Receipt.State == OperationState.Committed)
        {
            var handlerReceipt = capturing.Captured?.Receipt;
            var revision = handlerReceipt?.ResourceRevision;
            var resulting = revision is null ? Array.Empty<ResourceRef>() : new[] { primary.WithRevision(revision) };
            var effects = revision is null
                ? new[] { $"{request.ActionId}:{primary.IdentityKey}:completed" }
                : new[] { $"{request.ActionId}:{primary.IdentityKey}@{revision}" };
            var completed = new TypedOperationResult(
                request.OperationId,
                request.ActionId,
                request.ActionVersion,
                "completed",
                "acknowledged",
                "accepted",
                ctx.Principal,
                request.ActingAccount,
                targets,
                expectedRevisions,
                argumentsDigest,
                permissionRequirement,
                JobId: null,
                Replayed: dispatch.Replayed,
                ConfirmedEffects: effects,
                ResultingResources: resulting,
                ResultingRevision: revision,
                Message: "The typed mutation completed and its confirmed effect is recorded.");
            var storedCompleted = await StoreAsync(request, targets, expectedRevisions, argumentsDigest, completed, "completed", ct).ConfigureAwait(false);
            await AuditAsync("typed.operation_completed", ctx, revision is null ? primary : primary.WithRevision(revision), storedCompleted.Outcome, ct).ConfigureAwait(false);
            return storedCompleted;
        }

        var outcome = dispatch.Receipt.State switch
        {
            OperationState.Denied => "denied",
            OperationState.Cancelled => "cancelled",
            OperationState.Unknown => "unknown",
            OperationState.Failed => "failed",
            _ => "failed"
        };
        var rejected = new TypedOperationResult(
            request.OperationId,
            request.ActionId,
            request.ActionVersion,
            outcome,
            "acknowledged",
            "rejected",
            ctx.Principal,
            request.ActingAccount,
            targets,
            expectedRevisions,
            argumentsDigest,
            permissionRequirement,
            JobId: null,
            Replayed: dispatch.Replayed,
            ConfirmedEffects: [],
            ResultingResources: [],
            ResultingRevision: null,
            Message: dispatch.Receipt.Error?.Message ?? "The typed mutation was not accepted.",
            Error: dispatch.Receipt.Error);
        var stored = await StoreAsync(request, targets, expectedRevisions, argumentsDigest, rejected, outcome, ct).ConfigureAwait(false);
        await AuditAsync("typed.operation_rejected", ctx, primary, stored.Outcome, ct).ConfigureAwait(false);
        return stored;
    }

    public async Task<TypedOperationJob> InspectJobAsync(string jobId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(jobId, nameof(jobId));
        var record = await _state.ReadAsync(state => state.Records.Values
            .FirstOrDefault(item => string.Equals(item.Result.JobId, jobId, StringComparison.Ordinal)), ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("typed.job_not_found", "F-INFO", "The typed operation job does not exist.");
        }

        if (!string.Equals(record.Result.Caller.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("typed.job_permission_denied", "F-INFO", "The typed operation job belongs to another caller.", ctx.TraceId);
        }

        var status = await _jobs.StatusAsync(jobId, ctx, ct).ConfigureAwait(false);
        return new TypedOperationJob(
            record.Result.OperationId,
            jobId,
            status.Job.State,
            record.Result.Acceptance,
            status.ConfirmedEffects,
            record.Result.ResultingResources,
            record.Result.ResultingRevision,
            record.Result.Message);
    }

    private async Task<TypedOperationResult> StoreAsync(TypedOperationRequest request, ResourceRef[] targets,
        Dictionary<string, string> expectedRevisions, string argumentsDigest, TypedOperationResult result,
        string outcome, CancellationToken ct)
    {
        var fingerprint = string.Join("|",
            request.ActionId, request.ActionVersion, request.Caller.PrincipalId, request.ActingAccount,
            string.Join(",", targets.Select(target => target.IdentityKey + "@" + expectedRevisions[target.IdentityKey])),
            argumentsDigest, request.PermissionCapability, string.Join(",", request.RequiredScopes),
            request.LongRunning ? "long" : "short");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await _state.MutateAsync(state =>
            {
                if (state.Records.TryGetValue(request.OperationId, out var existing))
                {
                    if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        throw V10Guard.Conflict("typed.operation_identity_conflict", "F-INFO",
                            "The operation identity was already used with different action, caller, targets, revisions or arguments.");
                    }

                    return existing.Result with { Replayed = true, TransportAck = "acknowledged" };
                }

                state.Records[request.OperationId] = new TypedOperationRecord { Fingerprint = fingerprint, Result = result };
                return result;
            }, ct).ConfigureAwait(false);
            return stored;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TypedOperationResult Rejected(TypedOperationRequest request, string outcome, string message, ErrorEnvelope? error = null)
    {
        var targets = request.Targets.Select(target => target.WithoutRevision()).ToArray();
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            expected[target.IdentityKey] = request.ExpectedRevisions.TryGetValue(target.IdentityKey, out var revision) ? revision : string.Empty;
        }

        return new TypedOperationResult(
            request.OperationId,
            request.ActionId,
            request.ActionVersion,
            outcome,
            "acknowledged",
            "rejected",
            request.Caller,
            request.ActingAccount,
            targets,
            expected,
            V10Hashing.Sha256(request.Arguments),
            $"{request.PermissionCapability}({string.Join(",", request.RequiredScopes)})",
            JobId: null,
            Replayed: false,
            ConfirmedEffects: [],
            ResultingResources: [],
            ResultingRevision: null,
            Message: message,
            Error: error);
    }

    private static ErrorEnvelope ErrorFor(string code, string message, RequestContext ctx) =>
        new(code, ErrorCategory.Validation, message, false, "F-INFO", [], ctx.TraceId ?? "local");

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class TypedOperationStore
    {
        public Dictionary<string, TypedOperationRecord> Records { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class TypedOperationRecord
    {
        public string Fingerprint { get; set; } = string.Empty;
        public TypedOperationResult Result { get; set; } = null!;
    }

    private sealed class CapturingHandler : IOperationHandler
    {
        private readonly IOperationHandler _inner;
        public CapturingHandler(IOperationHandler inner) => _inner = inner;
        public OperationDispatchResult? Captured { get; private set; }

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input,
            RequestContext ctx, CancellationToken ct = default)
        {
            Captured = await _inner.ExecuteAsync(operation, input, ctx, ct).ConfigureAwait(false);
            return Captured;
        }
    }
}
