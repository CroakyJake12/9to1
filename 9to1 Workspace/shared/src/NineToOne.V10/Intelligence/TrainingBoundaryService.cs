using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Keeps memory edits, preference feedback, reflection and trained
/// parameters as separate outcomes. Changed weights are only recorded from a
/// promoted Agent/Train run with an evaluated, serving-qualified checkpoint;
/// settings, saved feedback and UI actions never claim a weight change.</summary>
public sealed class TrainingBoundaryService : ITrainingBoundaryService
{
    private static readonly string[] OutcomeKinds =
        ["memory-edit", "preference-feedback", "reflection", "trained-parameters"];

    private readonly JsonState<TrainingBoundaryStore> _state;
    private readonly ITrainingService _training;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TrainingBoundaryService(string rootDirectory, ITrainingService training, IAuditService audit)
    {
        _state = new JsonState<TrainingBoundaryStore>(rootDirectory, "intel.training-boundary");
        _training = training;
        _audit = audit;
    }

    public async Task<TrainingBoundaryOutcome> RecordOutcomeAsync(TrainingBoundaryOutcomeInput input,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.OutcomeId, nameof(input.OutcomeId));
        V10Guard.Required(input.Kind, nameof(input.Kind));
        V10Guard.Required(input.SubjectId, nameof(input.SubjectId));
        V10Guard.Required(input.Description, nameof(input.Description));
        V10Guard.Required(input.Source, nameof(input.Source));
        if (!OutcomeKinds.Contains(input.Kind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("training.outcome_kind_invalid", "F-INTEL",
                "A training-boundary outcome must be memory-edit, preference-feedback, reflection or trained-parameters.");
        }

        var existing = await _state.ReadAsync(state =>
            state.Outcomes.TryGetValue(input.OutcomeId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.Denied("training.boundary_permission_denied", "F-INTEL",
                    "The training-boundary outcome belongs to another principal.", ctx.TraceId);
            }

            throw V10Guard.Conflict("training.outcome_exists", "F-INTEL",
                "A training-boundary outcome with this identity already exists.", ctx.TraceId);
        }

        var weightsChanged = false;
        var authority = "none";
        string? trainingRunId = null;
        string? artifactHash = null;
        if (input.Kind == "trained-parameters")
        {
            V10Guard.Required(input.TrainingRunId, nameof(input.TrainingRunId));
            V10Guard.Required(input.ArtifactHash, nameof(input.ArtifactHash));
            var run = await _training.GetAsync(input.TrainingRunId!, ctx, ct).ConfigureAwait(false);
            if (!run.Promoted ||
                run.Evaluation is null || !run.Evaluation.Passed || !run.ServingQualified)
            {
                throw V10Guard.Conflict("training.run_not_promoted", "F-INTEL",
                    "Changed model weights require a promoted Agent/Train run with passed independent evaluation and serving qualification.", ctx.TraceId);
            }

            if (!run.Checkpoints.Any(checkpoint =>
                    string.Equals(checkpoint.ArtifactHash, input.ArtifactHash, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("training.artifact_unverified", "F-INTEL",
                    "Changed model weights require a recorded checkpoint artifact from the promoted training run.", ctx.TraceId);
            }

            weightsChanged = true;
            authority = "agent-train-promotion";
            trainingRunId = run.TrainingRunId;
            artifactHash = input.ArtifactHash;
        }
        else
        {
            if (input.ClaimsModelWeightChange)
            {
                throw V10Guard.Validation("training.weights_claim_refused", "F-INTEL",
                    $"A {input.Source} ({input.Kind}) outcome cannot claim that training changed model weights.");
            }

            if (!string.IsNullOrWhiteSpace(input.TrainingRunId) || !string.IsNullOrWhiteSpace(input.ArtifactHash))
            {
                throw V10Guard.Validation("training.non_training_run_binding", "F-INTEL",
                    "Memory edits, preference feedback and reflection are not trained-parameter outcomes and cannot bind a training run or artifact.");
            }
        }

        var outcome = new TrainingBoundaryOutcome(
            input.OutcomeId,
            ctx.Principal.PrincipalId,
            input.Kind,
            input.SubjectId,
            input.Description,
            input.Source,
            weightsChanged,
            authority,
            trainingRunId,
            artifactHash,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Outcomes.ContainsKey(outcome.OutcomeId))
                {
                    throw V10Guard.Conflict("training.outcome_exists", "F-INTEL",
                        "A training-boundary outcome with this identity already exists.", ctx.TraceId);
                }

                state.Outcomes[outcome.OutcomeId] = outcome;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("training.boundary_outcome_recorded", ctx, outcome.OutcomeId,
            outcome.Kind + ":" + (outcome.ModelWeightsChanged ? "weights-changed" : "weights-unchanged"), ct).ConfigureAwait(false);
        return outcome;
    }

    public async Task<TrainingBoundaryOutcome> InspectOutcomeAsync(string outcomeId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(outcomeId, nameof(outcomeId));
        var outcome = await _state.ReadAsync(state =>
            state.Outcomes.TryGetValue(outcomeId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (outcome is null)
        {
            throw V10Guard.NotFound("training.outcome_not_found", "F-INTEL",
                "The training-boundary outcome does not exist.");
        }

        if (!string.Equals(outcome.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("training.boundary_permission_denied", "F-INTEL",
                "The training-boundary outcome belongs to another principal.", ctx.TraceId);
        }

        return outcome;
    }

    public async Task<IReadOnlyList<TrainingBoundaryOutcome>> ListOutcomesAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(state => state.Outcomes.Values
            .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderBy(item => item.OutcomeId, StringComparer.Ordinal)
            .ToArray(), ct).ConfigureAwait(false);
    }

    private async Task AuditAsync(string action, RequestContext ctx, string outcomeId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(outcomeId, ctx.Principal.PrincipalId, "training.boundary"), ctx.Principal.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class TrainingBoundaryStore
    {
        public Dictionary<string, TrainingBoundaryOutcome> Outcomes { get; set; } = new(StringComparer.Ordinal);
    }
}
