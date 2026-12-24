using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical experiment trials, comparisons,
/// candidate selection and destination application. Model-training candidates
/// delegate to canonical Train evaluation, qualification, promotion and rollback.</summary>
internal sealed class V10ExperimentService
{
    private readonly V10FoundationService _foundation;

    public V10ExperimentService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<ExperimentTrialView> OpenTrialAsync(ExperimentTrialRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.OpenTrialAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ExperimentTrialView> OpenTrialForReviewAsync(string trialId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.OpenTrialForReviewAsync(trialId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<ExperimentTrialView> RecordOutcomeAsync(string trialId,
        ExperimentTrialOutcomeRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.RecordOutcomeAsync(trialId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<ExperimentComparisonView> CompareTrialsAsync(string leftTrialId, string rightTrialId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.CompareTrialsAsync(leftTrialId, rightTrialId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<ExperimentSelectionView> SelectResultAsync(ExperimentSelectResultRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.SelectResultAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ExperimentSelectionView> OpenSelectionAsync(string selectionId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.OpenSelectionAsync(selectionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<ExperimentSelectionView> ApplySelectionAsync(string selectionId,
        ExperimentApplyRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.ApplySelectionAsync(selectionId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TrainingRun> AdmitTrainingAsync(TrainingAdmissionRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.AdmitAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TrainingRun> CheckpointTrainingAsync(string trainingRunId, string artifactHash,
        string optimizerState, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.CheckpointAsync(trainingRunId, artifactHash, optimizerState,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TrainingRun> RunTrainingAsync(string trainingRunId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.RunAsync(trainingRunId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<EvaluationResult> EvaluateTrainingAsync(EvaluationRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.EvaluateAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TrainingRun> QualifyServingAsync(string trainingRunId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.QualifyServingAsync(trainingRunId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TrainingRun> PromoteTrainingAsync(string trainingRunId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.PromoteAsync(trainingRunId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TrainingRun> RollbackTrainingAsync(string trainingRunId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.RollbackAsync(trainingRunId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TrainingRun> GetTrainingAsync(string trainingRunId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.GetAsync(trainingRunId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ExperimentTrialView>> ListRecentTrialsAsync(
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Experiments.ListRecentTrialsAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TrainingRun>> ListRecentTrainingRunsAsync(
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Training.ListRecentRunsAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
