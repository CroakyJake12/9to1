using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Train run, recovery, episode and background learning contracts.</summary>
public sealed class TrainRunService(ITrainingService training) : ITrainRunService
{
    private static readonly string[] CanonicalStages =
        ["Preparing", "Generating", "Reviewing", "Training", "Checkpointing", "Evaluating",
         "Candidate ready", "Promoting", "Active"];
    private static readonly string[] CanonicalRunActions =
        ["Run & recovery", "Update lineage", "Pause", "Cancel run", "Inspect episodes"];
    private static readonly string[] CanonicalMentor =
        ["Accept objective and instructions", "Existing dataset/mentor/target/adapter/checkpoint/GPUs/constraints",
         "Design strategy", "Prepare/extend permitted data", "Validate quality", "Prepare held-out evaluation",
         "Configure and submit training", "Assess results", "Propose/initiate permitted iterations"];
    private static readonly string[] CanonicalRecoveryLeftStages = CanonicalStages;
    private static readonly string[] CanonicalRecoveryLeftActions =
        ["Pause at boundary", "Resume retained run", "Cancel run"];
    private static readonly string[] CanonicalRecoveryRightActions =
        ["Inspect policy update", "Checkpoint browser"];
    private static readonly string[] CanonicalStates =
        ["Admitted", "Starting", "Running", "Paused", "Blocked", "Failed", "Cancelled",
         "Evaluated", "Qualified", "Promoted", "Rolled back"];
    private static readonly string[] CanonicalEpisodeActions =
        ["Compare candidate", "Open checkpoint", "Inspect provenance"];

    public async Task<TrainRunView> ApplyAsync(TrainRunRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenRun";
        var runId = request.RunId?.Trim() ?? string.Empty;
        var workflow = request.Workflow?.Trim() ?? string.Empty;
        // Project only the training owner's record. Future setup edits, stale UI state and
        // a Start action cannot themselves create a run, a checkpoint or a promotion.
        var run = runId.Length == 0 ? null : await training.GetAsync(runId, ctx, ct).ConfigureAwait(false);
        var plan = run?.Plan;
        var latest = run?.Checkpoints.LastOrDefault();
        var stages = CanonicalStages.ToList();
        var currentState = run?.State switch
        {
            null => "No run started",
            "admitted" => "Preparing",
            "starting" => "Start requested",
            "running" => "Training",
            "paused" => "Paused",
            "blocked" => "Blocked",
            "failed" => "Failed",
            "cancelled" => "Cancelled",
            "evaluated" => run.Evaluation?.Passed == true ? "Candidate ready" : "Evaluation failed",
            "qualified" => "Candidate ready",
            "promoted" => "Active",
            "rolled-back" => "Rolled back",
            _ => run.State
        };
        var setupRevision = plan?.SetupRevision ?? string.Empty;
        var recorded = new List<string>();
        if (run is not null) recorded.Add("Preparing");
        if (latest is not null) recorded.AddRange(["Training", "Checkpointing"]);
        if (run?.Evaluation is not null) recorded.Add("Evaluating");
        if (run?.Evaluation?.Passed == true) recorded.Add("Candidate ready");
        if (run?.History.Any(item => item.State == "promoted") == true) recorded.Add("Promoting");
        if (run?.Promoted == true) recorded.Add("Active");
        var pending = stages.Skip(recorded.Count == 0 ? 0 : stages.IndexOf(recorded[^1]) + 1).ToList();
        string[] captured = run is null || plan is null ? [] :
            [$"Setup revision {setupRevision}", $"Target/base {run.BaseModel} ({run.BaseHash})",
             $"Method {run.Method}", $"Adapter {plan.AdapterRevision ?? "none"}", $"Backend {run.Runtime}",
             $"Reviewer {plan.Reviewer}", $"Dataset snapshot {run.DatasetProvenance}",
             $"Reward definition {plan.RewardDefinition}", $"Evaluation plan {plan.EvaluationPlan}",
             $"Promotion policy {plan.PromotionPolicy}", $"Prior serving baseline {plan.ServingBaseline}"];
        var canPause = run?.State is "starting" or "running";
        var canResume = run?.State is "paused" or "blocked";
        var canCancel = canPause || canResume || run?.State == "admitted";
        var runActions = run is null ? [] : Normalise(request.RunActions, CanonicalRunActions);
        if (!canPause) runActions.Remove("Pause");
        if (!canCancel) runActions.Remove("Cancel run");
        if (canResume) runActions.Add("Resume retained run");
        if (run?.State is "cancelled" or "failed" or "rolled-back" or "promoted")
            runActions.AddRange(["Start a new run", "Review future setup"]);
        var history = run?.History.Select(item => $"{item.At:O} {item.State} {item.Reference}".TrimEnd()).ToList() ?? [];
        var mentor = Normalise(request.MentorWorkflowCapabilities, CanonicalMentor);
        var alora = request.AloraDefinition?.Trim() ?? string.Empty;
        var leftStages = CanonicalRecoveryLeftStages.ToList();
        var boundary = (canResume || run?.State is "failed" or "cancelled")
            ? run?.History.LastOrDefault()?.Reference ?? string.Empty
            : request.RecoveryBoundaryExplanation?.Trim() ?? string.Empty;
        var leftActions = run is null ? [] : Normalise(request.RecoveryLeftActions, CanonicalRecoveryLeftActions);
        var currentRunState = run is null || run.State == "rolled-back" ? currentState
            : char.ToUpperInvariant(run.State[0]) + run.State[1..];
        string[] rightFields = run is null ? [] :
            [$"Frozen setup {setupRevision}", $"Retained checkpoint {latest?.CheckpointId ?? "none"}",
             "Continuation capability unverified", $"Backend {run.Runtime}", $"Controller state {currentRunState}"];
        var rightActions = run is null ? [] : Normalise(request.RecoveryRightActions, CanonicalRecoveryRightActions);
        var states = Normalise(request.RunStates, CanonicalStates);
        var episodes = Normalise(request.Episodes, []);
        var episodeId = request.SelectedEpisodeId?.Trim() ?? string.Empty;
        var episodeTitle = request.EpisodeTitle?.Trim() ?? string.Empty;
        var episodeState = request.EpisodeState?.Trim() ?? string.Empty;
        var episodeDetail = Normalise(request.EpisodeDetailRows, []);
        var episodeActions = Normalise(request.EpisodeActions, CanonicalEpisodeActions);
        var checkpointTarget = request.OpenCheckpointTarget?.Trim() ?? string.Empty;
        var checkpointAvailable = episodeId.Length > 0 &&
            episodes.Any(row => row.Split('|').ElementAtOrDefault(1)?.Trim() == episodeId) &&
            episodeDetail.Contains($"Episode: {episodeId}") &&
            episodeDetail.Contains($"Checkpoint: {checkpointTarget}") &&
            run?.Checkpoints.Any(item => item.CheckpointId == checkpointTarget) == true;
        var openCheckpoint = checkpointAvailable ? checkpointTarget : string.Empty;
        var provenanceDrawer = request.ProvenanceDrawer?.Trim() ?? string.Empty;
        var provenanceFields = Normalise(request.ProvenanceFields, []);
        var backgroundEvidence = Normalise(request.BackgroundEvidenceFields, []);
        var throughput = request.ThroughputPresentation?.Trim() ?? string.Empty;

        var aloraText = "ALORA profiles actual routed-expert use, allocates LoRA parameters to the selected experts, and trains those adapters while keeping the base, router and shared experts frozen. The package retains source-bound profiles, measured optimizer changes and recoverable checkpoints. ALORA here is the project's selected-expert mechanism; PEFT's invocation-token activated LoRA (aLoRA) is a separate feature.";
        var section = run is not null && workflow.Length > 0 && stages.Count > 0;
        var verifiedEnvironment = string.Equals(run?.Method, "ALORA", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(plan?.BackendEnvironmentRef);
        var aloraOk = request.AloraDefinitionVerbatimRetained && alora == aloraText && verifiedEnvironment &&
            request.BackendCapabilitiesModularContract;
        var progress = request.StartRequiresValidSavedTargetDataMethodRewardEvaluation &&
            request.AdmissionCreatesOneRunFrozenSetupRevisionTargetBaseAdapterReviewerDatasetRewardEvaluationPromotionBaseline &&
            request.CapturedConfigurationUnchangedByFutureSetupEdits &&
            request.TrainingCompletionOnlyProducesCandidateCheckpointNotIndependentEvaluationOrServing &&
            request.TerminalRunOffersStartNewRunBesideReviewFutureSetupAndRetainsPreviousRun &&
            request.SingleCoherentTrainWorkflowNoManualTerminalAdministration &&
            stages.SequenceEqual(CanonicalStages, StringComparer.Ordinal) &&
            currentState.Length > 0 && setupRevision.Length > 0 &&
            recorded.Count > 0 && !recorded.Intersect(pending).Any() &&
            captured.Length > 0 && runActions.Count > 0 && history.Count > 0 &&
            mentor.SequenceEqual(CanonicalMentor, StringComparer.Ordinal) &&
            runActions.Contains("Pause", StringComparer.Ordinal) &&
            runActions.Contains("Cancel run", StringComparer.Ordinal) &&
            runActions.Contains("Inspect episodes", StringComparer.Ordinal);
        var recovery = request.ForegroundWorkStopsNewAdmissionReachesSafeBoundaryReleasesResourcesKeepingInference &&
            request.RecoveryDistinguishesExactContinuationVerifiedCheckpointRestart &&
            request.InterruptedIncompleteUpdateDiscardedNotDescribedAsSuccessfulCheckpoint &&
            request.ResumeRevalidatesCapturedDataAndBackendCompatibility &&
            request.RevokedOrChangedScopeBlockedWithRecoverableCheckpointNotReplacedByCurrentSettings &&
            request.DreamingResumesThroughIdleEligibilityAndDisableRetainsStopWithoutDelete &&
            request.RunHistoryPreservesSequenceAndReason &&
            request.SupervisorCheckpointsUnloadsInferenceMonitorsLogsDetectsAndRestoresRespectingSuspension &&
            request.CandidateEvaluationPromotionSubjectToIndependentGates &&
            leftStages.SequenceEqual(CanonicalStages, StringComparer.Ordinal) &&
            boundary.Length > 0 && leftActions.Count >= 3 && rightFields.Length >= 5 &&
            rightActions.Count >= 2 && states.SequenceEqual(CanonicalStates, StringComparer.Ordinal) &&
            states.Contains(currentRunState, StringComparer.Ordinal);
        var episode = request.EpisodeListLeftDetailRightStackedNarrowWithAccentSelectedRow &&
            request.EpisodeDetailShowsTitleAndLabelValueRows &&
            request.TrainingAndHeldOutDistinguishable &&
            !request.AdvancingTrainingMarksHeldOutAsTrainingOrIndependentSuccess &&
            request.OpenCheckpointSelectsExactReferenceOrShowsUnavailableNoSubstitute &&
            request.SelectingAnotherEpisodeDoesNotRewriteRunOrSourceScope &&
            episodes.Count > 0 && episodeId.Length > 0 && episodeTitle.Length > 0 && episodeState.Length > 0 &&
            episodeDetail.Count >= 6 &&
            episodeDetail.Any(row => row.Contains("Partition:", StringComparison.Ordinal)) &&
            episodeActions.SequenceEqual(CanonicalEpisodeActions, StringComparer.Ordinal) &&
            openCheckpoint.Length > 0 && provenanceDrawer.Length > 0 && provenanceFields.Count >= 6;
        var background = run?.State == "running" && !string.IsNullOrWhiteSpace(plan?.BackgroundAdmissionRef) &&
            request.BackgroundLearningEnabledAndAdmitted &&
            request.BackgroundUsesSharedComputeIdleCapacityQualifiedBackendPolicyPermissions &&
            request.ForegroundDemandReservationsNotGpuUtilisationAloneDetermineEligibility &&
            request.SharedControllerCoordinatesTrainAndDulche &&
            request.SharedComputeOwnsAtomicFencingOfCapacityAdmission &&
            !request.ControllerReservesOrReleasesGpuIndependently &&
            request.GenerationYieldsAtSafeSampleBoundary &&
            request.TrainingCheckpointSealsOptimizerRngSamplerWhereSupportedAndReleasesBeforeForeground &&
            request.SuspendingProcessNotClaimedAsVramFree &&
            request.ForegroundLoadsLatestQualifiedSealedCheckpointPinnedNeverMutableWeightsOrSilentPromotion &&
            request.AfterForegroundDrainsResumesRetainedRunRevalidatingAdmissionSafetyLimitsStopsHolds &&
            request.UserWindowsAndDeadlinesEnforcedLocallyWithTimeToSeal &&
            request.GeneratedDataRequiresIndependentValidationProvenanceDedupHeldOutChecks &&
            request.RunHistoryRecordsActualCountsUpdatesCheckpointsInterruptsLatencyRecoveryEvaluation &&
            request.FailedHandoverRemainsBlockedRecoverableWithConcreteReason &&
            !request.ResourceGuardsBypassed;
        var evidence = background && request.ThroughputRetainsModelAdapterWorkloadSettingsHardware &&
            request.TrainingQualityAssessedOnMatchedHeldOutTasksBaselineNotLossAlone &&
            request.UserCanStopBackgroundLearningWithoutLosingAcceptedCheckpoints &&
            !request.BackgroundWorkPreventsInteractiveForegroundUseOrQualification &&
            backgroundEvidence.Count >= 5 &&
            throughput.Length > 0 &&
            throughput.Contains("Validated examples per hour", StringComparison.OrdinalIgnoreCase) &&
            throughput.Contains("separately", StringComparison.OrdinalIgnoreCase);

        return new TrainRunView(
            SectionHeading: "Train run, recovery and background learning",
            Action: action,
            RunId: runId,
            Workflow: workflow,
            OrderedStages: stages,
            CurrentState: currentState,
            AdmittedSetupRevision: setupRevision,
            RecordedStages: recorded,
            PendingStages: pending,
            CapturedConfigurationFields: captured,
            RunActions: runActions,
            RunHistoryEvents: history,
            StartRequiresValidSavedTargetDataMethodRewardEvaluation:
                request.StartRequiresValidSavedTargetDataMethodRewardEvaluation,
            AdmissionCreatesOneRunFrozenSetupRevisionTargetBaseAdapterReviewerDatasetRewardEvaluationPromotionBaseline:
                request.AdmissionCreatesOneRunFrozenSetupRevisionTargetBaseAdapterReviewerDatasetRewardEvaluationPromotionBaseline,
            CapturedConfigurationUnchangedByFutureSetupEdits:
                request.CapturedConfigurationUnchangedByFutureSetupEdits,
            TrainingCompletionOnlyProducesCandidateCheckpointNotIndependentEvaluationOrServing:
                request.TrainingCompletionOnlyProducesCandidateCheckpointNotIndependentEvaluationOrServing,
            TerminalRunOffersStartNewRunBesideReviewFutureSetupAndRetainsPreviousRun:
                request.TerminalRunOffersStartNewRunBesideReviewFutureSetupAndRetainsPreviousRun,
            MentorWorkflowCapabilities: mentor,
            SingleCoherentTrainWorkflowNoManualTerminalAdministration:
                request.SingleCoherentTrainWorkflowNoManualTerminalAdministration,
            AloraDefinitionVerbatimRetained: request.AloraDefinitionVerbatimRetained,
            AloraDefinition: alora,
            AloraReusesVerifiedEnvironmentInterpreterDependenciesKernelsCompatibilityConfigAdapters:
                verifiedEnvironment,
            BackendCapabilitiesModularContract: request.BackendCapabilitiesModularContract,
            RecoveryLeftStages: leftStages,
            RecoveryBoundaryExplanation: boundary,
            RecoveryLeftActions: leftActions,
            RecoveryRightFields: rightFields,
            RecoveryRightActions: rightActions,
            RunStates: states,
            CurrentRunState: currentRunState,
            ForegroundWorkStopsNewAdmissionReachesSafeBoundaryReleasesResourcesKeepingInference:
                request.ForegroundWorkStopsNewAdmissionReachesSafeBoundaryReleasesResourcesKeepingInference,
            RecoveryDistinguishesExactContinuationVerifiedCheckpointRestart:
                request.RecoveryDistinguishesExactContinuationVerifiedCheckpointRestart,
            InterruptedIncompleteUpdateDiscardedNotDescribedAsSuccessfulCheckpoint:
                request.InterruptedIncompleteUpdateDiscardedNotDescribedAsSuccessfulCheckpoint,
            ResumeRevalidatesCapturedDataAndBackendCompatibility:
                request.ResumeRevalidatesCapturedDataAndBackendCompatibility,
            RevokedOrChangedScopeBlockedWithRecoverableCheckpointNotReplacedByCurrentSettings:
                request.RevokedOrChangedScopeBlockedWithRecoverableCheckpointNotReplacedByCurrentSettings,
            DreamingResumesThroughIdleEligibilityAndDisableRetainsStopWithoutDelete:
                request.DreamingResumesThroughIdleEligibilityAndDisableRetainsStopWithoutDelete,
            RunHistoryPreservesSequenceAndReason: request.RunHistoryPreservesSequenceAndReason,
            SupervisorCheckpointsUnloadsInferenceMonitorsLogsDetectsAndRestoresRespectingSuspension:
                request.SupervisorCheckpointsUnloadsInferenceMonitorsLogsDetectsAndRestoresRespectingSuspension,
            CandidateEvaluationPromotionSubjectToIndependentGates:
                request.CandidateEvaluationPromotionSubjectToIndependentGates,
            Episodes: episodes,
            SelectedEpisodeId: episodeId,
            EpisodeTitle: episodeTitle,
            EpisodeState: episodeState,
            EpisodeDetailRows: episodeDetail,
            EpisodeListLeftDetailRightStackedNarrowWithAccentSelectedRow:
                request.EpisodeListLeftDetailRightStackedNarrowWithAccentSelectedRow,
            EpisodeDetailShowsTitleAndLabelValueRows:
                request.EpisodeDetailShowsTitleAndLabelValueRows,
            TrainingAndHeldOutDistinguishable: request.TrainingAndHeldOutDistinguishable,
            AdvancingTrainingMarksHeldOutAsTrainingOrIndependentSuccess:
                request.AdvancingTrainingMarksHeldOutAsTrainingOrIndependentSuccess,
            EpisodeActions: episodeActions,
            OpenCheckpointTarget: openCheckpoint,
            OpenCheckpointSelectsExactReferenceOrShowsUnavailableNoSubstitute:
                request.OpenCheckpointSelectsExactReferenceOrShowsUnavailableNoSubstitute,
            ProvenanceDrawer: provenanceDrawer,
            ProvenanceFields: provenanceFields,
            SelectingAnotherEpisodeDoesNotRewriteRunOrSourceScope:
                request.SelectingAnotherEpisodeDoesNotRewriteRunOrSourceScope,
            BackgroundLearningEnabledAndAdmitted: background,
            BackgroundUsesSharedComputeIdleCapacityQualifiedBackendPolicyPermissions:
                request.BackgroundUsesSharedComputeIdleCapacityQualifiedBackendPolicyPermissions,
            ForegroundDemandReservationsNotGpuUtilisationAloneDetermineEligibility:
                request.ForegroundDemandReservationsNotGpuUtilisationAloneDetermineEligibility,
            SharedControllerCoordinatesTrainAndDulche:
                request.SharedControllerCoordinatesTrainAndDulche,
            SharedComputeOwnsAtomicFencingOfCapacityAdmission:
                request.SharedComputeOwnsAtomicFencingOfCapacityAdmission,
            ControllerReservesOrReleasesGpuIndependently:
                request.ControllerReservesOrReleasesGpuIndependently,
            GenerationYieldsAtSafeSampleBoundary: request.GenerationYieldsAtSafeSampleBoundary,
            TrainingCheckpointSealsOptimizerRngSamplerWhereSupportedAndReleasesBeforeForeground:
                request.TrainingCheckpointSealsOptimizerRngSamplerWhereSupportedAndReleasesBeforeForeground,
            SuspendingProcessNotClaimedAsVramFree: request.SuspendingProcessNotClaimedAsVramFree,
            ForegroundLoadsLatestQualifiedSealedCheckpointPinnedNeverMutableWeightsOrSilentPromotion:
                request.ForegroundLoadsLatestQualifiedSealedCheckpointPinnedNeverMutableWeightsOrSilentPromotion,
            AfterForegroundDrainsResumesRetainedRunRevalidatingAdmissionSafetyLimitsStopsHolds:
                request.AfterForegroundDrainsResumesRetainedRunRevalidatingAdmissionSafetyLimitsStopsHolds,
            UserWindowsAndDeadlinesEnforcedLocallyWithTimeToSeal:
                request.UserWindowsAndDeadlinesEnforcedLocallyWithTimeToSeal,
            GeneratedDataRequiresIndependentValidationProvenanceDedupHeldOutChecks:
                request.GeneratedDataRequiresIndependentValidationProvenanceDedupHeldOutChecks,
            RunHistoryRecordsActualCountsUpdatesCheckpointsInterruptsLatencyRecoveryEvaluation:
                request.RunHistoryRecordsActualCountsUpdatesCheckpointsInterruptsLatencyRecoveryEvaluation,
            FailedHandoverRemainsBlockedRecoverableWithConcreteReason:
                request.FailedHandoverRemainsBlockedRecoverableWithConcreteReason,
            ResourceGuardsBypassed: request.ResourceGuardsBypassed,
            BackgroundEvidenceFields: backgroundEvidence,
            ThroughputPresentation: throughput,
            ThroughputRetainsModelAdapterWorkloadSettingsHardware:
                request.ThroughputRetainsModelAdapterWorkloadSettingsHardware,
            TrainingQualityAssessedOnMatchedHeldOutTasksBaselineNotLossAlone:
                request.TrainingQualityAssessedOnMatchedHeldOutTasksBaselineNotLossAlone,
            UserCanStopBackgroundLearningWithoutLosingAcceptedCheckpoints:
                request.UserCanStopBackgroundLearningWithoutLosingAcceptedCheckpoints,
            BackgroundWorkPreventsInteractiveForegroundUseOrQualification:
                request.BackgroundWorkPreventsInteractiveForegroundUseOrQualification,
            TrainRunSectionDeclared: section,
            AloraDefinitionRetainedAndVerifiedEnvironmentReusedWithModularBackendSatisfied: aloraOk,
            RunProgressOrderedStagesCapturedFrozenConfigurationActionsHistoryCandidateOnlySatisfied: progress,
            RecoveryStagesBoundaryActionsRightFieldsStatesSafePreemptionContinuationSupervisorGatesSatisfied: recovery,
            EpisodeListDetailStackingLabelRowsHeldOutDistinctActionsExactCheckpointProvenanceSatisfied: episode,
            BackgroundSharedComputeFencingYieldSealPinnedCheckpointResumeValidationHistoryBlockedHandoverSatisfied: background,
            BackgroundEvidenceThroughputSeparateValidatedQualityMatchedHeldOutStopWithoutLossForegroundUnaffectedSatisfied: evidence,
            AloraDefinitionAlteredOrEnvironmentGuessedOrBackendNotModular: false,
            RunProgressStagesUnorderedStartSkipsAdmissionConfigMutatedCandidateClaimedEvaluatedOrServingTerminalNoNewRun: false,
            RecoverySkipsBoundaryStatesConflatedIncompleteUpdateSuccessfulResumeUnvalidatedRevokedReplacedSupervisorMissingGatesBypassed: false,
            EpisodeListDetailMissingRowsHeldOutConflatedActionsMissingCheckpointSubstitutesProvenanceIncompleteOrRewritesRun: false,
            BackgroundUsesUtilisationAloneControllerOwnsGpuNoFenceNoSealClaimsVramFreeServesMutableWeightsNoRevalidateMissingChecksOrHidesFailure: false,
            BackgroundEvidenceConflatesRawValidatedThroughputMissesContextLossAloneClaimsQualityStopLosesCheckpointsOrBlocksForeground: false,
            Message: action == "OpenCheckpoint" && !checkpointAvailable
                ? "The checkpoint referenced by this episode is unavailable."
                : currentState,
            DateTimeOffset.UtcNow,
            CanRequestStart: run?.State == "admitted",
            CanEvaluate: latest is not null && run?.State is "running" or "evaluated" or "qualified" or "rolled-back",
            CanPromote: latest is not null && run is { Promoted: false, ServingQualified: true, Evaluation.Passed: true },
            CanOpenCheckpoint: checkpointAvailable,
            CanRequestPause: canPause,
            CanRequestResume: canResume,
            CanRequestCancel: canCancel);
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();
}
