namespace NineToOne.V10.Contracts;

/// <summary>Experiment context: AI Studio and other experimental surfaces open
/// labelled trial records with their question, selected inputs, effective model
/// and settings, baseline and measurements. Another trial is a distinct record
/// retaining the previous one; comparison shows configuration and result
/// differences, labels estimated measurements and retains the evidence of failed
/// runs. Selecting a candidate shows its version and destination beside the
/// trial evidence and limitations; applying shows the destination's
/// acknowledgement or failure state. A model-training candidate uses Train's
/// evaluation, qualification, promotion and rollback workflow, and an experiment
/// result alone cannot silently replace the serving model.</summary>
public sealed record ExperimentMeasurement(
    string Name,
    string Value,
    bool Estimated,
    string? EvidenceRef = null);

public sealed record ExperimentTrialRequest(
    string TrialId,
    string Surface,
    string Question,
    IReadOnlyList<string> SelectedInputs,
    string EffectiveModel,
    IReadOnlyDictionary<string, string> Settings,
    string Baseline,
    IReadOnlyList<ExperimentMeasurement> Measurements);

public sealed record ExperimentTrialOutcomeRequest(
    string State,
    IReadOnlyList<ExperimentMeasurement>? Measurements = null,
    IReadOnlyList<string>? Evidence = null,
    IReadOnlyList<string>? Limitations = null,
    string? FailureReason = null);

public sealed record ExperimentMeasurementView(
    string Name,
    string Value,
    bool Estimated,
    string Label,
    string? EvidenceRef);

public sealed record ExperimentTrialView(
    string TrialId,
    string PrincipalId,
    string Surface,
    string Question,
    IReadOnlyList<string> SelectedInputs,
    string EffectiveModel,
    IReadOnlyDictionary<string, string> Settings,
    string Baseline,
    IReadOnlyList<ExperimentMeasurementView> Measurements,
    string State,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> Limitations,
    string? FailureReason,
    string Message,
    DateTimeOffset At);

public sealed record ExperimentDifference(
    string Category,
    string Field,
    string Left,
    string Right,
    bool Different,
    bool Estimated);

public sealed record ExperimentComparisonView(
    string LeftTrialId,
    string RightTrialId,
    IReadOnlyList<ExperimentDifference> ConfigurationDifferences,
    IReadOnlyList<ExperimentDifference> ResultDifferences,
    IReadOnlyList<string> EstimatedMeasurements,
    string Message,
    DateTimeOffset At);

public sealed record ExperimentSelectResultRequest(
    string SelectionId,
    string TrialId,
    string CandidateKind,
    string CandidateVersion,
    string DestinationKind,
    string Destination,
    string? TrainingRunId = null);

public sealed record ExperimentApplyRequest(
    bool Succeeded,
    string? Acknowledgement = null,
    string? FailureReason = null);

public sealed record ExperimentSelectionView(
    string SelectionId,
    string PrincipalId,
    string TrialId,
    string CandidateKind,
    string CandidateVersion,
    string DestinationKind,
    string Destination,
    string? TrainingRunId,
    string? TrainingState,
    bool TrainingPromoted,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> Limitations,
    string State,
    string? Acknowledgement,
    string? FailureReason,
    bool RolledBack,
    string Message,
    DateTimeOffset At);

public interface IExperimentService
{
    Task<ExperimentTrialView> OpenTrialAsync(ExperimentTrialRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ExperimentTrialView> OpenTrialForReviewAsync(string trialId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ExperimentTrialView> RecordOutcomeAsync(string trialId, ExperimentTrialOutcomeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<ExperimentComparisonView> CompareTrialsAsync(string leftTrialId, string rightTrialId,
        RequestContext ctx, CancellationToken ct = default);
    Task<ExperimentSelectionView> SelectResultAsync(ExperimentSelectResultRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<ExperimentSelectionView> OpenSelectionAsync(string selectionId, RequestContext ctx,
        CancellationToken ct = default);
    Task<ExperimentSelectionView> ApplySelectionAsync(string selectionId, ExperimentApplyRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<ExperimentTrialView>> ListRecentTrialsAsync(RequestContext ctx,
        CancellationToken ct = default);
}
