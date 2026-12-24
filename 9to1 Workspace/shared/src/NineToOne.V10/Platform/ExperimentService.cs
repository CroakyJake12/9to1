using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Canonical experiment trial records, comparison, candidate
/// selection and destination application. Model-training candidates use the
/// canonical Train evaluation, qualification, promotion and rollback workflow;
/// an experiment result alone cannot replace the serving model.</summary>
public sealed class ExperimentService : IExperimentService
{
    private static readonly string[] OutcomeStates = ["completed", "failed"];
    private static readonly string[] CandidateKinds = ["experiment-result", "model-training"];
    private static readonly string[] DestinationKinds = ["artifact", "serving-model"];

    private readonly JsonState<ExperimentStore> _state;
    private readonly ITrainingService _training;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExperimentService(string rootDirectory, ITrainingService training, IAuditService audit)
    {
        _state = new JsonState<ExperimentStore>(rootDirectory, "platform.experiments");
        _training = training;
        _audit = audit;
    }

    public async Task<ExperimentTrialView> OpenTrialAsync(ExperimentTrialRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TrialId) ||
            string.IsNullOrWhiteSpace(request.Surface) || string.IsNullOrWhiteSpace(request.Question) ||
            string.IsNullOrWhiteSpace(request.EffectiveModel) || string.IsNullOrWhiteSpace(request.Baseline) ||
            request.SelectedInputs is null || request.SelectedInputs.Count == 0 ||
            request.Settings is null || request.Settings.Count == 0 ||
            request.Measurements is null || request.Measurements.Count == 0)
        {
            throw V10Guard.Validation("experiment.trial_invalid", "F-PLAT",
                "Opening a trial requires identity, surface, question, selected inputs, effective model, settings, baseline and measurements.");
        }

        var selectedInputs = NormalizeTextList(request.SelectedInputs, "experiment.trial_invalid",
            "Every selected input must be identified.");
        var settings = NormalizeSettings(request.Settings);
        var measurements = NormalizeMeasurements(request.Measurements, requireAny: true,
            "experiment.measurement_invalid");
        var trialId = request.TrialId.Trim();
        StoredTrial? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Trials.ContainsKey(trialId))
                {
                    throw V10Guard.Conflict("experiment.trial_exists", "F-PLAT",
                        "A trial record with this identity already exists; starting another trial creates a distinct record while retaining the previous one.", ctx.TraceId);
                }

                var trial = new StoredTrial
                {
                    TrialId = trialId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    Surface = request.Surface.Trim(),
                    Question = request.Question.Trim(),
                    SelectedInputs = selectedInputs,
                    EffectiveModel = request.EffectiveModel.Trim(),
                    Settings = settings,
                    Baseline = request.Baseline.Trim(),
                    Measurements = measurements,
                    State = "running",
                    Evidence = CollectEvidence(measurements, []),
                    Limitations = [],
                    Message =
                        $"Opened trial {trialId} on {request.Surface.Trim()} with question '{request.Question.Trim()}', " +
                        $"effective model {request.EffectiveModel.Trim()}, {selectedInputs.Count} selected input(s), " +
                        $"{settings.Count} setting(s), baseline '{request.Baseline.Trim()}' and " +
                        $"{measurements.Count} labelled measurement(s).",
                    At = DateTimeOffset.UtcNow
                };
                persisted.Trials[trialId] = trial;
                return trial;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditTrialAsync("experiment.trial_opened", ctx, created!, created!.TrialId, ct).ConfigureAwait(false);
        return ToTrialView(created!);
    }

    public async Task<ExperimentTrialView> OpenTrialForReviewAsync(string trialId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trialId, nameof(trialId));
        return ToTrialView(await ReadOwnedTrialAsync(trialId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<ExperimentTrialView> RecordOutcomeAsync(string trialId,
        ExperimentTrialOutcomeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(trialId, nameof(trialId));
        if (request is null || string.IsNullOrWhiteSpace(request.State))
        {
            throw V10Guard.Validation("experiment.outcome_invalid", "F-PLAT",
                "A trial outcome requires its state, measurements when completed and a failure reason when failed.");
        }

        var state = NormalizeChoice(request.State, OutcomeStates, "experiment.outcome_state_invalid",
            "A trial outcome state must be completed or failed.");
        var failureReason = string.IsNullOrWhiteSpace(request.FailureReason) ? null : request.FailureReason.Trim();
        if (state == "failed" && failureReason is null)
        {
            throw V10Guard.Validation("experiment.failure_reason_required", "F-PLAT",
                "A failed trial must state its failure reason while retaining its available evidence.");
        }

        var measurements = request.Measurements is { Count: > 0 }
            ? NormalizeMeasurements(request.Measurements, requireAny: true, "experiment.measurement_invalid")
            : null;
        if (state == "completed" && measurements is null)
        {
            throw V10Guard.Validation("experiment.completed_measurements_required", "F-PLAT",
                "A completed trial must record its result measurements.");
        }

        var evidence = NormalizeOptionalList(request.Evidence, "experiment.evidence_invalid",
            "Evidence references must be non-empty.");
        var limitations = NormalizeOptionalList(request.Limitations, "experiment.limitation_invalid",
            "Limitations must be non-empty.");
        StoredTrial? updated = null;
        updated = await MutateOwnedTrialAsync(trialId.Trim(), ctx, current =>
        {
            if (!string.Equals(current.State, "running", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("experiment.outcome_already_recorded", "F-PLAT",
                    $"Trial {current.TrialId} already has recorded outcome state {current.State}.", ctx.TraceId);
            }

            if (measurements is not null)
            {
                current.Measurements = measurements;
            }

            current.State = state;
            current.FailureReason = state == "failed" ? failureReason : null;
            current.Limitations = Distinct([.. current.Limitations, .. limitations]);
            current.Evidence = CollectEvidence(current.Measurements, [.. current.Evidence, .. evidence]);
            current.Message = state == "completed"
                ? $"Trial {current.TrialId} completed with {current.Measurements.Count} result measurement(s), " +
                  $"{current.Evidence.Count} evidence item(s) and {DeriveLimitations(current).Count} labelled limitation(s)."
                : current.Evidence.Count == 0
                    ? $"Trial {current.TrialId} failed: {failureReason}; no evidence was available yet and " +
                      $"{DeriveLimitations(current).Count} limitation(s) remain recorded."
                    : $"Trial {current.TrialId} failed: {failureReason}; retained {current.Evidence.Count} available " +
                      $"evidence item(s) and {DeriveLimitations(current).Count} limitation(s).";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditTrialAsync("experiment.trial_outcome_recorded", ctx, updated, updated.TrialId, ct).ConfigureAwait(false);
        return ToTrialView(updated);
    }

    public async Task<ExperimentComparisonView> CompareTrialsAsync(string leftTrialId, string rightTrialId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(leftTrialId, nameof(leftTrialId));
        V10Guard.Required(rightTrialId, nameof(rightTrialId));
        var left = await ReadOwnedTrialAsync(leftTrialId.Trim(), ctx, ct).ConfigureAwait(false);
        var right = await ReadOwnedTrialAsync(rightTrialId.Trim(), ctx, ct).ConfigureAwait(false);
        var configuration = ConfigurationDifferences(left, right);
        var results = ResultDifferences(left, right);
        var estimated = EstimatedMeasurements(left, right);
        var configCount = configuration.Count(diff => diff.Different);
        var resultCount = results.Count(diff => diff.Different);
        var message =
            $"Comparison of {left.TrialId} and {right.TrialId} shows {configCount} configuration difference(s) and " +
            $"{resultCount} result difference(s); {estimated.Count} estimated measurement(s) are labelled.";
        return new(
            left.TrialId,
            right.TrialId,
            configuration,
            results,
            estimated,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<ExperimentSelectionView> SelectResultAsync(ExperimentSelectResultRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SelectionId) ||
            string.IsNullOrWhiteSpace(request.TrialId) || string.IsNullOrWhiteSpace(request.CandidateKind) ||
            string.IsNullOrWhiteSpace(request.CandidateVersion) ||
            string.IsNullOrWhiteSpace(request.DestinationKind) ||
            string.IsNullOrWhiteSpace(request.Destination))
        {
            throw V10Guard.Validation("experiment.selection_invalid", "F-PLAT",
                "Selecting a candidate requires identity, trial identity, candidate kind/version, destination kind and destination.");
        }

        var candidateKind = NormalizeChoice(request.CandidateKind, CandidateKinds, "experiment.candidate_kind_invalid",
            "A candidate kind must be experiment-result or model-training.");
        var destinationKind = NormalizeChoice(request.DestinationKind, DestinationKinds,
            "experiment.destination_kind_invalid", "A destination kind must be artifact or serving-model.");
        var trainingRunId = string.IsNullOrWhiteSpace(request.TrainingRunId) ? null : request.TrainingRunId.Trim();
        if (destinationKind == "serving-model" && candidateKind != "model-training")
        {
            throw V10Guard.Conflict("experiment.serving_model_requires_training", "F-PLAT",
                "An experiment result alone cannot silently replace the serving model; select a model-training candidate that uses Train's evaluation, qualification, promotion and rollback workflow.", ctx.TraceId);
        }

        if (candidateKind == "model-training" && trainingRunId is null)
        {
            throw V10Guard.Validation("experiment.training_run_required", "F-PLAT",
                "A model-training candidate requires its canonical Train run identity.");
        }

        var trial = await ReadOwnedTrialAsync(request.TrialId.Trim(), ctx, ct).ConfigureAwait(false);
        TrainingRun? trainingRun = null;
        if (candidateKind == "model-training")
        {
            trainingRun = await _training.GetAsync(trainingRunId!, ctx, ct).ConfigureAwait(false);
        }

        var selectionId = request.SelectionId.Trim();
        StoredSelection? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Selections.ContainsKey(selectionId))
                {
                    throw V10Guard.Conflict("experiment.selection_exists", "F-PLAT",
                        "A candidate selection with this identity already exists.", ctx.TraceId);
                }

                var evidence = trial.Evidence.ToList();
                var limitations = DeriveLimitations(trial);
                var selection = new StoredSelection
                {
                    SelectionId = selectionId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    TrialId = trial.TrialId,
                    CandidateKind = candidateKind,
                    CandidateVersion = request.CandidateVersion.Trim(),
                    DestinationKind = destinationKind,
                    Destination = request.Destination.Trim(),
                    TrainingRunId = candidateKind == "model-training" ? trainingRunId : null,
                    TrainingState = trainingRun?.State,
                    TrainingPromoted = trainingRun?.Promoted ?? false,
                    Evidence = evidence,
                    Limitations = limitations,
                    State = "selected",
                    Message =
                        $"Selected candidate version {request.CandidateVersion.Trim()} from trial {trial.TrialId} " +
                        $"for destination {request.Destination.Trim()} ({destinationKind}); the version and destination " +
                        $"are shown alongside {evidence.Count} retained evidence item(s) and {limitations.Count} retained limitation(s)." +
                        (trainingRun is null
                            ? string.Empty
                            : $" Canonical Train run {trainingRun.TrainingRunId} is {trainingRun.State} and " +
                              $"{(trainingRun.Promoted ? "promoted" : "not yet promoted")}."),
                    At = DateTimeOffset.UtcNow
                };
                persisted.Selections[selectionId] = selection;
                return selection;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditSelectionAsync("experiment.candidate_selected", ctx, created!, created!.SelectionId, ct).ConfigureAwait(false);
        return ToSelectionView(created!);
    }

    public async Task<ExperimentSelectionView> OpenSelectionAsync(string selectionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(selectionId, nameof(selectionId));
        return ToSelectionView(await ReadOwnedSelectionAsync(selectionId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<ExperimentSelectionView> ApplySelectionAsync(string selectionId, ExperimentApplyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(selectionId, nameof(selectionId));
        if (request is null)
        {
            throw V10Guard.Validation("experiment.apply_invalid", "F-PLAT",
                "Applying a selected candidate requires the destination result state.");
        }

        if (request.Succeeded && string.IsNullOrWhiteSpace(request.Acknowledgement))
        {
            throw V10Guard.Validation("experiment.acknowledgement_required", "F-PLAT",
                "A successful destination application must show the destination's acknowledgement.");
        }

        if (!request.Succeeded && string.IsNullOrWhiteSpace(request.FailureReason))
        {
            throw V10Guard.Validation("experiment.apply_failure_reason_required", "F-PLAT",
                "A failed destination application must show the destination's failure state and reason.");
        }

        var current = await ReadOwnedSelectionAsync(selectionId.Trim(), ctx, ct).ConfigureAwait(false);
        if (!string.Equals(current.State, "selected", StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("experiment.selection_already_finalized", "F-PLAT",
                $"Candidate selection {current.SelectionId} already has destination state {current.State}.", ctx.TraceId);
        }

        var rolledBack = false;
        string? rolledBackTrainingState = null;
        if (current.CandidateKind == "model-training")
        {
            var trainingRun = await _training.GetAsync(current.TrainingRunId!, ctx, ct).ConfigureAwait(false);
            if (!trainingRun.Promoted || !trainingRun.ServingQualified || trainingRun.Evaluation is not { Passed: true })
            {
                throw V10Guard.Conflict("experiment.training_workflow_required", "F-PLAT",
                    "A model-training candidate requires Train's passed evaluation, serving qualification and promotion before applying; an experiment result alone cannot replace the serving model.", ctx.TraceId);
            }

            if (!request.Succeeded)
            {
                var rolled = await _training.RollbackAsync(trainingRun.TrainingRunId, ctx, ct).ConfigureAwait(false);
                rolledBack = true;
                rolledBackTrainingState = rolled.State;
            }
        }

        var updated = await MutateOwnedSelectionAsync(current.SelectionId, ctx, selection =>
        {
            if (!string.Equals(selection.State, "selected", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("experiment.selection_already_finalized", "F-PLAT",
                    $"Candidate selection {selection.SelectionId} already has destination state {selection.State}.", ctx.TraceId);
            }

            if (request.Succeeded)
            {
                selection.State = "applied";
                selection.Acknowledgement = request.Acknowledgement!.Trim();
                selection.FailureReason = null;
                selection.RolledBack = false;
                selection.Message =
                    $"Destination {selection.Destination} acknowledged candidate version {selection.CandidateVersion} " +
                    $"from trial {selection.TrialId}; retained evidence ({selection.Evidence.Count}) and limitations " +
                    $"({selection.Limitations.Count}) remain shown.";
            }
            else
            {
                selection.State = "apply-failed";
                selection.Acknowledgement = null;
                selection.FailureReason = request.FailureReason!.Trim();
                selection.RolledBack = rolledBack;
                if (rolledBack)
                {
                    selection.TrainingState = rolledBackTrainingState;
                    selection.TrainingPromoted = false;
                }

                selection.Message =
                    $"Destination {selection.Destination} failed to apply candidate version {selection.CandidateVersion} " +
                    $"from trial {selection.TrialId}: {request.FailureReason.Trim()}; the destination failure state is shown" +
                    (rolledBack
                        ? $" and Train run {selection.TrainingRunId} was rolled back through Train's rollback workflow so the serving model was not silently replaced."
                        : " and retained evidence/limitations remain available.");
            }

            selection.At = DateTimeOffset.UtcNow;
            return selection;
        }, ct).ConfigureAwait(false);
        await AuditSelectionAsync("experiment.candidate_applied", ctx, updated, updated.SelectionId, ct).ConfigureAwait(false);
        return ToSelectionView(updated);
    }

    private static List<string> NormalizeTextList(IReadOnlyList<string> values, string code, string message)
    {
        if (values is null || values.Count == 0)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return Distinct(values.Select(value =>
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw V10Guard.Validation(code, "F-PLAT", message);
            }

            return value.Trim();
        }).ToArray());
    }

    private static List<string> NormalizeOptionalList(IReadOnlyList<string>? values, string code, string message)
    {
        if (values is null)
        {
            return [];
        }

        return Distinct(values.Select(value =>
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw V10Guard.Validation(code, "F-PLAT", message);
            }

            return value.Trim();
        }).ToArray());
    }

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(seen.Add).ToList();
    }

    private static Dictionary<string, string> NormalizeSettings(IReadOnlyDictionary<string, string> settings)
    {
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in settings)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
            {
                throw V10Guard.Validation("experiment.trial_invalid", "F-PLAT",
                    "Every trial setting requires a key and value.");
            }

            var key = pair.Key.Trim();
            if (!normalized.TryAdd(key, pair.Value.Trim()))
            {
                throw V10Guard.Validation("experiment.trial_invalid", "F-PLAT",
                    "Trial settings must have distinct keys.");
            }
        }

        return normalized;
    }

    private static List<StoredMeasurement> NormalizeMeasurements(IReadOnlyList<ExperimentMeasurement> measurements,
        bool requireAny, string code)
    {
        if (measurements is null || (requireAny && measurements.Count == 0))
        {
            throw V10Guard.Validation(code, "F-PLAT",
                "Measurements require a name, value and distinct names; estimated measurements must be labelled.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<StoredMeasurement>();
        foreach (var measurement in measurements)
        {
            if (measurement is null || string.IsNullOrWhiteSpace(measurement.Name) ||
                string.IsNullOrWhiteSpace(measurement.Value))
            {
                throw V10Guard.Validation(code, "F-PLAT",
                    "Each measurement requires a name and value.");
            }

            var name = measurement.Name.Trim();
            if (!names.Add(name))
            {
                throw V10Guard.Validation(code, "F-PLAT",
                    "Trial measurements must have distinct names.");
            }

            var evidenceRef = string.IsNullOrWhiteSpace(measurement.EvidenceRef)
                ? null
                : measurement.EvidenceRef.Trim();
            normalized.Add(new StoredMeasurement
            {
                Name = name,
                Value = measurement.Value.Trim(),
                Estimated = measurement.Estimated,
                EvidenceRef = evidenceRef
            });
        }

        return normalized;
    }

    private static List<string> CollectEvidence(IEnumerable<StoredMeasurement> measurements,
        IEnumerable<string> evidence)
    {
        var values = new List<string>(evidence);
        values.AddRange(measurements
            .Where(measurement => !string.IsNullOrWhiteSpace(measurement.EvidenceRef))
            .Select(measurement => measurement.EvidenceRef!));
        return Distinct(values);
    }

    private static List<string> DeriveLimitations(StoredTrial trial)
    {
        var limitations = new List<string>(trial.Limitations);
        if (string.Equals(trial.State, "failed", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(trial.FailureReason))
        {
            limitations.Add($"Trial failed: {trial.FailureReason}");
        }

        foreach (var measurement in trial.Measurements.Where(item => item.Estimated))
        {
            limitations.Add($"Estimated measurement: {measurement.Name}={measurement.Value}");
        }

        return Distinct(limitations);
    }

    private static string FormatSettings(IReadOnlyDictionary<string, string> settings) =>
        string.Join("; ", settings.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={pair.Value}"));

    private static string FormatMeasurement(StoredMeasurement? measurement) =>
        measurement is null
            ? "(not measured)"
            : $"{measurement.Value} ({(measurement.Estimated ? "estimated" : "measured")})";

    private static List<ExperimentDifference> ConfigurationDifferences(StoredTrial left, StoredTrial right)
    {
        var differences = new List<ExperimentDifference>();
        AddDifference(differences, "configuration", "surface", left.Surface, right.Surface);
        AddDifference(differences, "configuration", "question", left.Question, right.Question);
        AddDifference(differences, "configuration", "selected-inputs",
            string.Join(", ", left.SelectedInputs), string.Join(", ", right.SelectedInputs));
        AddDifference(differences, "configuration", "effective-model", left.EffectiveModel, right.EffectiveModel);
        AddDifference(differences, "configuration", "settings",
            FormatSettings(left.Settings), FormatSettings(right.Settings));
        AddDifference(differences, "configuration", "baseline", left.Baseline, right.Baseline);
        return differences;
    }

    private static List<ExperimentDifference> ResultDifferences(StoredTrial left, StoredTrial right)
    {
        var differences = new List<ExperimentDifference>();
        AddDifference(differences, "result", "state", left.State, right.State);
        AddDifference(differences, "result", "failure-reason", left.FailureReason ?? string.Empty,
            right.FailureReason ?? string.Empty);
        AddDifference(differences, "result", "evidence", string.Join(", ", left.Evidence),
            string.Join(", ", right.Evidence));
        AddDifference(differences, "result", "limitations", string.Join(", ", DeriveLimitations(left)),
            string.Join(", ", DeriveLimitations(right)));
        var names = left.Measurements.Select(item => item.Name)
            .Concat(right.Measurements.Select(item => item.Name))
            .Distinct(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var leftMeasurement = left.Measurements.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal));
            var rightMeasurement = right.Measurements.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal));
            var leftText = FormatMeasurement(leftMeasurement);
            var rightText = FormatMeasurement(rightMeasurement);
            differences.Add(new ExperimentDifference(
                "result",
                $"measurement:{name}",
                leftText,
                rightText,
                !string.Equals(leftText, rightText, StringComparison.Ordinal),
                leftMeasurement?.Estimated == true || rightMeasurement?.Estimated == true));
        }

        return differences;
    }

    private static void AddDifference(List<ExperimentDifference> differences, string category, string field,
        string left, string right) =>
        differences.Add(new ExperimentDifference(category, field, left, right,
            !string.Equals(left, right, StringComparison.Ordinal), Estimated: false));

    private static List<string> EstimatedMeasurements(StoredTrial left, StoredTrial right)
    {
        var values = new List<string>();
        foreach (var trial in new[] { left, right })
        {
            values.AddRange(trial.Measurements
                .Where(measurement => measurement.Estimated)
                .Select(measurement => $"{trial.TrialId}:{measurement.Name}={measurement.Value} (estimated)"));
        }

        return Distinct(values);
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return match;
    }

    public async Task<IReadOnlyList<ExperimentTrialView>> ListRecentTrialsAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var trials = await _state.ReadAsync(persisted => persisted.Trials.Values
            .Where(trial => string.Equals(trial.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderByDescending(trial => trial.At)
            .Take(32)
            .Select(ToTrialView)
            .ToArray(), ct).ConfigureAwait(false);
        return trials;
    }

    private async Task<StoredTrial> ReadOwnedTrialAsync(string trialId, RequestContext ctx, CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Trials.TryGetValue(trialId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("experiment.trial_not_found", "F-PLAT",
                "The experiment trial record does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredTrial> MutateOwnedTrialAsync(string trialId, RequestContext ctx,
        Func<StoredTrial, StoredTrial> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Trials.TryGetValue(trialId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("experiment.trial_not_found", "F-PLAT",
                        "The experiment trial record does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Trials[trialId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredSelection> ReadOwnedSelectionAsync(string selectionId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Selections.TryGetValue(selectionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("experiment.selection_not_found", "F-PLAT",
                "The experiment candidate selection does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredSelection> MutateOwnedSelectionAsync(string selectionId, RequestContext ctx,
        Func<StoredSelection, StoredSelection> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Selections.TryGetValue(selectionId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("experiment.selection_not_found", "F-PLAT",
                        "The experiment candidate selection does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Selections[selectionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ExperimentMeasurementView ToMeasurementView(StoredMeasurement measurement) =>
        new(measurement.Name, measurement.Value, measurement.Estimated,
            measurement.Estimated ? "estimated" : "measured", measurement.EvidenceRef);

    private static ExperimentTrialView ToTrialView(StoredTrial current) =>
        new(
            current.TrialId,
            current.PrincipalId,
            current.Surface,
            current.Question,
            current.SelectedInputs.ToArray(),
            current.EffectiveModel,
            new Dictionary<string, string>(current.Settings, StringComparer.Ordinal),
            current.Baseline,
            current.Measurements.Select(ToMeasurementView).ToArray(),
            current.State,
            CollectEvidence(current.Measurements, current.Evidence),
            DeriveLimitations(current),
            current.FailureReason,
            current.Message,
            current.At);

    private static ExperimentSelectionView ToSelectionView(StoredSelection current) =>
        new(
            current.SelectionId,
            current.PrincipalId,
            current.TrialId,
            current.CandidateKind,
            current.CandidateVersion,
            current.DestinationKind,
            current.Destination,
            current.TrainingRunId,
            current.TrainingState,
            current.TrainingPromoted,
            current.Evidence.ToArray(),
            current.Limitations.ToArray(),
            current.State,
            current.Acknowledgement,
            current.FailureReason,
            current.RolledBack,
            current.Message,
            current.At);

    private async Task AuditTrialAsync(string action, RequestContext ctx, StoredTrial trial, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(trial.TrialId, trial.PrincipalId, "experiment.trial"),
                trial.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private async Task AuditSelectionAsync(string action, RequestContext ctx, StoredSelection selection,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(selection.SelectionId, selection.PrincipalId, "experiment.selection"),
                selection.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class ExperimentStore
    {
        public Dictionary<string, StoredTrial> Trials { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredSelection> Selections { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredTrial
    {
        public string TrialId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string Surface { get; set; } = string.Empty;
        public string Question { get; set; } = string.Empty;
        public List<string> SelectedInputs { get; set; } = [];
        public string EffectiveModel { get; set; } = string.Empty;
        public Dictionary<string, string> Settings { get; set; } = new(StringComparer.Ordinal);
        public string Baseline { get; set; } = string.Empty;
        public List<StoredMeasurement> Measurements { get; set; } = [];
        public string State { get; set; } = "running";
        public List<string> Evidence { get; set; } = [];
        public List<string> Limitations { get; set; } = [];
        public string? FailureReason { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredMeasurement
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public bool Estimated { get; set; }
        public string? EvidenceRef { get; set; }
    }

    private sealed class StoredSelection
    {
        public string SelectionId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TrialId { get; set; } = string.Empty;
        public string CandidateKind { get; set; } = string.Empty;
        public string CandidateVersion { get; set; } = string.Empty;
        public string DestinationKind { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string? TrainingRunId { get; set; }
        public string? TrainingState { get; set; }
        public bool TrainingPromoted { get; set; }
        public List<string> Evidence { get; set; } = [];
        public List<string> Limitations { get; set; } = [];
        public string State { get; set; } = "selected";
        public string? Acknowledgement { get; set; }
        public string? FailureReason { get; set; }
        public bool RolledBack { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
