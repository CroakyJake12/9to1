using System.Text.Json;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Blitz computer-use sessions through MIP with incremental observation, typed actions, takeover and audit.</summary>
public sealed class BlitzSessionService : IBlitzSessionService
{
    private readonly JsonState<BlitzStore> _state;
    private readonly IThreadService _threads;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BlitzSessionService(string rootDirectory, IThreadService threads, IPermissionAuthority permissions, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<BlitzStore>(rootDirectory, "intel.blitz");
        _threads = threads;
        _permissions = permissions;
        _operations = operations;
        _audit = audit;
    }

    public async Task<BlitzSessionHandle> OpenAsync(
        string threadId,
        string participantId,
        ComputerTarget target,
        SessionPolicy policy,
        string effectiveModelId,
        IReadOnlyList<string> requestedRepresentations,
        IReadOnlyList<string> admittedRepresentations,
        string? fallbackStatus,
        string? fallbackReason,
        RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(threadId, nameof(threadId));
        V10Guard.Required(participantId, nameof(participantId));
        V10Guard.NotNull(target, nameof(target));
        V10Guard.NotNull(policy, nameof(policy));
        V10Guard.Required(target.TargetId, nameof(target.TargetId));
        V10Guard.Required(target.DeviceId, nameof(target.DeviceId));
        V10Guard.Required(target.Revision, nameof(target.Revision));
        V10Guard.Required(effectiveModelId, nameof(effectiveModelId));
        if (requestedRepresentations.Count == 0 || admittedRepresentations.Count == 0)
        {
            throw V10Guard.Validation("intel.blitz_no_representation", "F-INTEL", "A Blitz session requires at least one admitted observation representation.");
        }

        if (admittedRepresentations.Any(representation => !requestedRepresentations.Contains(representation, StringComparer.Ordinal)))
        {
            throw V10Guard.Denied("intel.capability_unsupported", "F-INTEL", "Blitz cannot admit a representation that was not requested or qualified.", ctx.TraceId);
        }

        if (fallbackStatus is not null && fallbackStatus is not ("native" or "none") && string.IsNullOrWhiteSpace(fallbackReason))
        {
            throw V10Guard.Validation("intel.blitz_fallback_undisclosed", "F-INTEL", "A Blitz fallback must disclose its status and reason.");
        }

        _ = await _threads.GetThreadAsync(threadId, ctx, ct).ConfigureAwait(false);
        var leaseRef = new ResourceRef(target.TargetId, "F-INTEL", "blitz.target");
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "blitz.open", V10Contract.Version, leaseRef, ctx.Scope, ["observe", "act"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("intel.permission_required", "F-INTEL", "The principal is not authorised to open a Blitz session for this target.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var handle = await _state.MutateAsync(state =>
            {
                var created = new BlitzSessionHandle(
                    $"blitz-{Guid.NewGuid():N}",
                    threadId,
                    participantId,
                    target,
                    effectiveModelId,
                    $"blitz-lease-{Guid.NewGuid():N}",
                    admittedRepresentations.ToArray(),
                    fallbackStatus ?? "native",
                    fallbackReason,
                    0,
                    false,
                    null,
                    target.Revision,
                    "active",
                    DateTimeOffset.UtcNow);
                state.Sessions[created.SessionId] = new BlitzSessionState { Handle = created, Policy = policy };
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("blitz.session_opened", ctx, handle.SessionId, "allowed", ct).ConfigureAwait(false);
            return handle;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ObservationFrame> ObserveAsync(string sessionId, ObservationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Representations, nameof(request.Representations));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var stored) || stored.Handle.State != "active")
                {
                    throw V10Guard.Denied("intel.blitz_session_closed", "F-INTEL", "The Blitz session is not active.", ctx.TraceId);
                }

                if (!stored.Handle.NegotiatedRepresentations.Contains(request.Representations, StringComparer.Ordinal))
                {
                    throw V10Guard.Unsupported("intel.capability_unsupported", "F-INTEL", "The requested observation representation was not negotiated for this session.", ctx.TraceId);
                }

                if (request.SinceSequence is { } since && since > stored.Handle.ObservationSequence)
                {
                    throw V10Guard.Validation("intel.blitz_observation_cursor", "F-INTEL", "The observation cursor is ahead of the session sequence.");
                }

                var sequence = stored.Handle.ObservationSequence + 1;
                var handle = stored.Handle with { ObservationSequence = sequence };
                stored.Handle = handle;
                var id = $"frame-{Guid.NewGuid():N}";
                var frame = new ObservationFrame(id, sequence, request.Representations, V10Hashing.Sha256($"{sessionId}|{sequence}|{request.Representations}"), DateTimeOffset.UtcNow, true, handle.FallbackStatus == "fallback" ? "fallback" : null);
                state.Frames.Add(frame);
                return frame;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionAck> ActAsync(string sessionId, TypedAction action, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.NotNull(action, nameof(action));
        V10Guard.Required(action.ActionId, nameof(action.ActionId));
        V10Guard.Required(action.Kind, nameof(action.Kind));
        V10Guard.Required(action.PayloadDigest, nameof(action.PayloadDigest));
        var handle = await InspectAsync(sessionId, ctx, ct).ConfigureAwait(false);
        if (handle.State != "active")
        {
            return new ActionAck(action.ActionId, "denied", handle.ObservationSequence, null, "The Blitz session is not active.", DateTimeOffset.UtcNow);
        }

        if (!string.Equals(action.TargetRevision, handle.Revision, StringComparison.Ordinal))
        {
            return new ActionAck(action.ActionId, "denied", handle.ObservationSequence, null, "The target revision is stale; observe again before acting.", DateTimeOffset.UtcNow);
        }

        var permission = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "blitz.action", V10Contract.Version,
                new ResourceRef(handle.Target.TargetId, "F-INTEL", "blitz.target").WithRevision(handle.Target.Revision),
                ctx.Scope, ["act"],
                action.RequiresReview ? EffectClass.ExternalReversible : EffectClass.LocalWrite,
                ParametersHash: action.PayloadDigest, ApprovalRef: action.ApprovalRef, Purpose: action.Kind,
                Risk: action.RequiresReview ? RiskClass.High : RiskClass.Medium,
                ExpectedRevision: action.TargetRevision),
            ctx, ct).ConfigureAwait(false);
        if (permission.Kind == PolicyDecisionKind.Deny)
        {
            throw V10Guard.Denied("intel.permission_required", "F-INTEL",
                $"The principal is not authorised to dispatch this Blitz action ({permission.ReasonCode}).", ctx.TraceId);
        }

        if (action.RequiresReview && string.IsNullOrWhiteSpace(action.ApprovalRef))
        {
            return new ActionAck(action.ActionId, "review_required", handle.ObservationSequence, null, "The action requires an exact approval for the target, revision and parameters.", DateTimeOffset.UtcNow);
        }

        var operation = new OperationEnvelope(
            $"op-{Guid.NewGuid():N}",
            ctx.Principal,
            "blitz.action",
            V10Contract.Version,
            new ResourceRef(handle.Target.TargetId, "F-INTEL", "blitz.target").WithRevision(handle.Target.Revision),
            handle.Target.Revision,
            ctx.Scope,
            action.RequiresReview ? EffectClass.ExternalReversible : EffectClass.LocalWrite,
            $"blitz|{sessionId}|{action.ActionId}|{Guid.NewGuid():N}",
            action.ApprovalRef,
            action.PayloadDigest,
            action.Kind,
            action.RequiresReview ? RiskClass.High : RiskClass.Low,
            ctx.SessionId);
        var dispatch = await _operations.ExecuteAsync(operation, action.PayloadDigest, new BlitzActionHandler(), ctx, ct).ConfigureAwait(false);
        if (!dispatch.Receipt.IsSuccess)
        {
            await AuditAsync("blitz.action", ctx, sessionId, dispatch.Receipt.State.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return new ActionAck(action.ActionId, dispatch.Receipt.State.ToString().ToLowerInvariant(), handle.ObservationSequence, dispatch.Receipt.ReceiptId, dispatch.Receipt.Error?.Message ?? "The action was not confirmed.", DateTimeOffset.UtcNow);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sequence = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var stored))
                {
                    return handle.ObservationSequence;
                }

                var next = stored.Handle.ObservationSequence + 1;
                stored.Handle = stored.Handle with { ObservationSequence = next };
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync("blitz.action", ctx, sessionId, "acknowledged", ct).ConfigureAwait(false);
            return new ActionAck(action.ActionId, "acknowledged", sequence, dispatch.Receipt.ReceiptId, null, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ActionAck> InterruptAsync(string sessionId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(reason, nameof(reason));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sequence = await _state.ReadAsync(state => state.Sessions.TryGetValue(sessionId, out var stored) ? stored.Handle.ObservationSequence : throw V10Guard.NotFound("intel.blitz_session_not_found", "F-INTEL", "The Blitz session does not exist."), ct).ConfigureAwait(false);
            await AuditAsync("blitz.interrupted", ctx, sessionId, "interrupted", ct).ConfigureAwait(false);
            return new ActionAck($"interrupt-{Guid.NewGuid():N}", "interrupted", sequence, null, reason, DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BlitzSessionHandle> TakeoverAsync(string sessionId, string participantId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(participantId, nameof(participantId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var handle = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var stored) || stored.Handle.State != "active")
                {
                    throw V10Guard.Denied("intel.blitz_session_closed", "F-INTEL", "The Blitz session is not active.", ctx.TraceId);
                }

                var updated = stored.Handle with { ParticipantId = participantId };
                stored.Handle = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("blitz.takeover", ctx, sessionId, "allowed", ct).ConfigureAwait(false);
            return handle;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BlitzSessionHandle> CloseAsync(string sessionId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(mode, nameof(mode));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var handle = await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var stored))
                {
                    throw V10Guard.NotFound("intel.blitz_session_not_found", "F-INTEL", "The Blitz session does not exist.");
                }

                var updated = stored.Handle with { State = "closed" };
                stored.Handle = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("blitz.session_closed", ctx, sessionId, "closed", ct).ConfigureAwait(false);
            return handle;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BlitzSessionHandle> SetRecordingAsync(string sessionId, bool enabled, string classification, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        V10Guard.Required(classification, nameof(classification));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Sessions.TryGetValue(sessionId, out var stored) || stored.Handle.State != "active")
                {
                    throw V10Guard.Denied("intel.blitz_session_closed", "F-INTEL", "The Blitz session is not active.", ctx.TraceId);
                }

                if (enabled && !stored.Policy.AllowRecording)
                {
                    throw V10Guard.Denied("intel.permission_required", "F-INTEL", "The session policy does not admit opt-in recording.", ctx.TraceId);
                }

                var updated = stored.Handle with { RecordingEnabled = enabled, RecordingClassification = enabled ? classification : null };
                stored.Handle = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BlitzSessionHandle> InspectAsync(string sessionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Sessions.TryGetValue(sessionId, out var stored) ? stored.Handle : throw V10Guard.NotFound("intel.blitz_session_not_found", "F-INTEL", "The Blitz session does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string sessionId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(sessionId, "F-INTEL", "blitz.session"), "F-INTEL", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class BlitzActionHandler : IOperationHandler
    {
        public Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct) =>
            Task.FromResult(new OperationDispatchResult(new OperationReceipt("pending", operation.OperationId, OperationState.Committed, operation.Target.Owner, operation.EffectClass, operation.IdempotencyKey, DateTimeOffset.UtcNow), false, null, "acknowledged"));
    }

    private sealed class BlitzStore
    {
        public Dictionary<string, BlitzSessionState> Sessions { get; set; } = new(StringComparer.Ordinal);
        public List<ObservationFrame> Frames { get; set; } = [];
    }

    private sealed class BlitzSessionState
    {
        public BlitzSessionHandle Handle { get; set; } = new("", "", "", new ComputerTarget("", "", "", null, null, ""), "", "", [], "native", null, 0, false, null, "", "closed", DateTimeOffset.MinValue);
        public SessionPolicy Policy { get; set; } = new("", [], false, false);
    }
}

/// <summary>Training admission, ALORA slice enforcement, checkpoints, held-out evaluation and separate serving qualification.</summary>
public sealed class TrainingService : ITrainingService
{
    private readonly JsonState<TrainingStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TrainingService(string rootDirectory)
    {
        _state = new JsonState<TrainingStore>(rootDirectory, "intel.training");
    }

    public async Task<TrainingRun> AdmitAsync(TrainingAdmissionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.BaseModel, nameof(request.BaseModel));
        V10Guard.Required(request.BaseHash, nameof(request.BaseHash));
        V10Guard.Required(request.Method, nameof(request.Method));
        V10Guard.Required(request.DatasetProvenance, nameof(request.DatasetProvenance));
        V10Guard.Required(request.Runtime, nameof(request.Runtime));
        V10Guard.Required(request.LicenceEvidence, nameof(request.LicenceEvidence));
        if (!request.LicenceEligible)
        {
            throw V10Guard.Denied("intel.permission_required", "F-INTEL", "Training admission requires recorded licence and dataset eligibility.", ctx.TraceId);
        }

        if (request.TrainableModules.Count == 0)
        {
            throw V10Guard.Validation("intel.training_modules_required", "F-INTEL", "Training admission must declare trainable modules.");
        }

        var forbidden = new[] { "base", "router", "shared-expert", "shared_experts", "gatekeeper" };
        if (request.TrainableModules.Any(module => forbidden.Contains(module, StringComparer.OrdinalIgnoreCase)))
        {
            throw V10Guard.Validation("intel.training_frozen_violation", "F-INTEL", "Base, router and shared experts remain frozen; only selected expert adapters may train.");
        }

        if (request.Method.Contains("ALORA", StringComparison.OrdinalIgnoreCase))
        {
            if (!request.TrainableModules.Contains("gate", StringComparer.OrdinalIgnoreCase) ||
                !request.TrainableModules.Contains("up", StringComparer.OrdinalIgnoreCase) ||
                !request.TrainableModules.Contains("down", StringComparer.OrdinalIgnoreCase))
            {
                throw V10Guard.Validation("intel.training_alora_modules", "F-INTEL", "ALORA training selects only gate, up and down adapters for selected experts.");
            }

            if (!new[] { "router", "shared-experts" }.All(frozen => request.FrozenModules.Contains(frozen, StringComparer.OrdinalIgnoreCase)))
            {
                throw V10Guard.Validation("intel.training_alora_frozen", "F-INTEL", "ALORA requires the base, router and shared experts to remain frozen.");
            }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = new TrainingRun(
                    $"training-{Guid.NewGuid():N}",
                    "admitted",
                    request.BaseModel,
                    request.BaseHash,
                    request.Method,
                    request.LicenceEvidence,
                    request.DatasetProvenance,
                    request.TrainableModules.ToArray(),
                    request.FrozenModules.ToArray(),
                    request.HyperparametersJson,
                    request.Runtime,
                    [],
                    null,
                    false,
                    false,
                    DateTimeOffset.UtcNow);
                state.Runs[run.TrainingRunId] = run;
                return run;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> RunAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, trainingRunId);
                if (run.State != "admitted")
                {
                    throw V10Guard.Conflict("intel.training_state", "F-INTEL", "Only an admitted training run can start.", ctx.TraceId);
                }

                var running = run with { State = "running" };
                state.Runs[trainingRunId] = running;
                return running;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> CheckpointAsync(string trainingRunId, string artifactHash, string optimizerState, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        V10Guard.Required(artifactHash, nameof(artifactHash));
        V10Guard.Required(optimizerState, nameof(optimizerState));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, trainingRunId);
                if (run.State is not ("running" or "admitted"))
                {
                    throw V10Guard.Conflict("intel.training_state", "F-INTEL", "Checkpoints require an admitted or running training run.", ctx.TraceId);
                }

                var checkpoint = new TrainingCheckpoint($"training-checkpoint-{Guid.NewGuid():N}", trainingRunId, run.Checkpoints.Count + 1, artifactHash, optimizerState, DateTimeOffset.UtcNow);
                var updated = run with { State = "running", Checkpoints = [.. run.Checkpoints, checkpoint] };
                state.Runs[trainingRunId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EvaluationResult> EvaluateAsync(EvaluationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TrainingRunId, nameof(request.TrainingRunId));
        V10Guard.Required(request.BaselineArtifact, nameof(request.BaselineArtifact));
        V10Guard.Required(request.EvidenceRef, nameof(request.EvidenceRef));
        if (request.HeldOutTasks.Count == 0)
        {
            throw V10Guard.Validation("intel.evaluation_heldout_required", "F-INTEL", "Evaluation requires independent held-out tasks.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, request.TrainingRunId);
                var passed = !request.LossOnly && request.CandidateScore >= request.BaselineScore && request.HeldOutTasks.Count > 0;
                var result = new EvaluationResult(
                    $"evaluation-{Guid.NewGuid():N}",
                    request.TrainingRunId,
                    passed,
                    request.CandidateScore,
                    request.BaselineScore,
                    request.HeldOutTasks.ToArray(),
                    request.EvidenceRef,
                    request.LossOnly ? "loss-only (not sufficient)" : "held-out task comparison",
                    DateTimeOffset.UtcNow);
                state.Runs[request.TrainingRunId] = run with { State = "evaluated", Evaluation = result };
                return result;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> QualifyServingAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, trainingRunId);
                if (run.Evaluation is null || !run.Evaluation.Passed)
                {
                    throw V10Guard.Conflict("intel.evaluation_required", "F-INTEL", "Serving qualification requires a passed independent evaluation.", ctx.TraceId);
                }

                var qualified = run with { State = "qualified", ServingQualified = true };
                state.Runs[trainingRunId] = qualified;
                return qualified;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> PromoteAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, trainingRunId);
                if (run.Evaluation is null || !run.Evaluation.Passed)
                {
                    throw V10Guard.Conflict("intel.evaluation_required", "F-INTEL", "Promotion requires a passed independent evaluation.", ctx.TraceId);
                }

                if (!run.ServingQualified)
                {
                    throw V10Guard.Conflict("intel.serving_qualification_required", "F-INTEL", "Promotion requires separate serving qualification.", ctx.TraceId);
                }

                var promoted = run with { State = "promoted", Promoted = true };
                state.Runs[trainingRunId] = promoted;
                return promoted;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> RollbackAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var run = Read(state, trainingRunId);
                if (!run.Promoted)
                {
                    throw V10Guard.Conflict("intel.rollback_requires_promotion", "F-INTEL",
                        "Rollback requires a promoted training run.", ctx.TraceId);
                }

                var rolledBack = run with { State = "rolled-back", Promoted = false };
                state.Runs[trainingRunId] = rolledBack;
                return rolledBack;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrainingRun> GetAsync(string trainingRunId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trainingRunId, nameof(trainingRunId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => Read(state, trainingRunId), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TrainingRun>> ListRecentRunsAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.Values
                .OrderByDescending(run => run.CreatedAt)
                .Take(32)
                .ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TrainingRun Read(TrainingStore state, string trainingRunId) =>
        state.Runs.TryGetValue(trainingRunId, out var run)
            ? run
            : throw V10Guard.NotFound("intel.training_not_found", "F-INTEL", "The training run does not exist.");

    private sealed class TrainingStore
    {
        public Dictionary<string, TrainingRun> Runs { get; set; } = new(StringComparer.Ordinal);
    }
}
