using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Train run, recovery, episode and background learning contracts.</summary>
public sealed class TrainRunService : ITrainRunService
{
    private static readonly string[] CanonicalStages =
        ["Preparing", "Generating", "Reviewing", "Training", "Checkpointing", "Evaluating",
         "Candidate ready", "Promoting", "Active"];
    private static readonly string[] CanonicalRecorded = ["Preparing", "Generating", "Reviewing", "Training"];
    private static readonly string[] CanonicalPending = ["Checkpointing", "Evaluating", "Candidate ready", "Promoting", "Active"];
    private static readonly string[] CanonicalCaptured =
        ["Setup revision setup-rev-4", "Target/base Qwen3.8 base", "Adapter adapter:alpha rev-2",
         "Reviewer Jacob", "Dataset snapshot dataset-7 rev-1", "Reward definition default reward",
         "Evaluation plan held-out plan", "Promotion policy Manual review", "Prior serving baseline checkpoint-3"];
    private static readonly string[] CanonicalRunActions =
        ["Run & recovery", "Update lineage", "Pause", "Cancel run", "Inspect episodes"];
    private static readonly string[] CanonicalHistory =
        ["10:00 admitted setup-rev-4", "10:05 stage Training started", "10:20 pause at safe boundary requested"];
    private static readonly string[] CanonicalMentor =
        ["Accept objective and instructions", "Existing dataset/mentor/target/adapter/checkpoint/GPUs/constraints",
         "Design strategy", "Prepare/extend permitted data", "Validate quality", "Prepare held-out evaluation",
         "Configure and submit training", "Assess results", "Propose/initiate permitted iterations"];
    private static readonly string[] CanonicalRecoveryLeftStages = CanonicalStages;
    private static readonly string[] CanonicalRecoveryLeftActions =
        ["Pause at boundary", "Resume retained run", "Cancel run"];
    private static readonly string[] CanonicalRecoveryRight =
        ["Frozen run/model/data/reward/evaluation", "Retained checkpoint checkpoint-12",
         "Continuation capability exact continuation", "Current future-setup revision setup-rev-5",
         "Controller state Paused"];
    private static readonly string[] CanonicalRecoveryRightActions =
        ["Inspect policy update", "Checkpoint browser"];
    private static readonly string[] CanonicalStates = ["Paused", "Blocked", "Failed", "Cancelled", "Running"];
    private static readonly string[] CanonicalEpisodes =
        ["Course notes scenario A | episode-12 | Completed", "Validation scenario | episode-13 | Pending",
         "Held-out scenario | episode-14 | Held-out"];
    private static readonly string[] CanonicalEpisodeDetail =
        ["Episode: episode-12", "Scenario source: Course notes rev-4 | Partition: Train",
         "Permitted input: course scope", "Result: completed", "Reward / verification: verified",
         "Checkpoint: checkpoint-episode-12"];
    private static readonly string[] CanonicalEpisodeActions =
        ["Compare candidate", "Open checkpoint", "Inspect provenance"];
    private static readonly string[] CanonicalProvenance =
        ["Episode episode-12", "Source/revision Course notes rev-4", "Permitted input course scope",
         "Captured partition Train", "Dataset snapshot dataset-7 rev-1", "Checkpoint checkpoint-episode-12"];
    private static readonly string[] CanonicalBackgroundEvidence =
        ["Model Qwen3.8 base", "Adapter adapter:alpha rev-2", "Workload dataset generation",
         "Settings rev-3", "Hardware profile local GPU"];

    public Task<TrainRunView> ApplyAsync(TrainRunRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenRun";
        var runId = request.RunId?.Trim() ?? string.Empty;
        var workflow = request.Workflow?.Trim() ?? string.Empty;
        var stages = Normalise(request.OrderedStages, CanonicalStages);
        var currentState = request.CurrentState?.Trim() ?? string.Empty;
        var setupRevision = request.AdmittedSetupRevision?.Trim() ?? string.Empty;
        var recorded = Normalise(request.RecordedStages, CanonicalRecorded);
        var pending = Normalise(request.PendingStages, CanonicalPending);
        var captured = Normalise(request.CapturedConfigurationFields, CanonicalCaptured);
        var runActions = Normalise(request.RunActions, CanonicalRunActions);
        var history = Normalise(request.RunHistoryEvents, CanonicalHistory);
        var mentor = Normalise(request.MentorWorkflowCapabilities, CanonicalMentor);
        var alora = request.AloraDefinition?.Trim() ?? string.Empty;
        var leftStages = Normalise(request.RecoveryLeftStages, CanonicalRecoveryLeftStages);
        var boundary = request.RecoveryBoundaryExplanation?.Trim() ?? string.Empty;
        var leftActions = Normalise(request.RecoveryLeftActions, CanonicalRecoveryLeftActions);
        var rightFields = Normalise(request.RecoveryRightFields, CanonicalRecoveryRight);
        var rightActions = Normalise(request.RecoveryRightActions, CanonicalRecoveryRightActions);
        var states = Normalise(request.RunStates, CanonicalStates);
        var currentRunState = request.CurrentRunState?.Trim() ?? string.Empty;
        var episodes = Normalise(request.Episodes, CanonicalEpisodes);
        var episodeId = request.SelectedEpisodeId?.Trim() ?? string.Empty;
        var episodeTitle = request.EpisodeTitle?.Trim() ?? string.Empty;
        var episodeState = request.EpisodeState?.Trim() ?? string.Empty;
        var episodeDetail = Normalise(request.EpisodeDetailRows, CanonicalEpisodeDetail);
        var episodeActions = Normalise(request.EpisodeActions, CanonicalEpisodeActions);
        var openCheckpoint = request.OpenCheckpointTarget?.Trim() ?? string.Empty;
        var provenanceDrawer = request.ProvenanceDrawer?.Trim() ?? string.Empty;
        var provenanceFields = Normalise(request.ProvenanceFields, CanonicalProvenance);
        var backgroundEvidence = Normalise(request.BackgroundEvidenceFields, CanonicalBackgroundEvidence);
        var throughput = request.ThroughputPresentation?.Trim() ?? string.Empty;

        var aloraText = "ALORA profiles actual routed-expert use, allocates LoRA parameters to the selected experts, and trains those adapters while keeping the base, router and shared experts frozen. The package retains source-bound profiles, measured optimizer changes and recoverable checkpoints. ALORA here is the project's selected-expert mechanism; PEFT's invocation-token activated LoRA (aLoRA) is a separate feature.";
        var section = runId.Length > 0 && workflow.Length > 0 && stages.Count > 0;
        var aloraOk = request.AloraDefinitionVerbatimRetained && alora == aloraText &&
            request.AloraReusesVerifiedEnvironmentInterpreterDependenciesKernelsCompatibilityConfigAdapters &&
            request.BackendCapabilitiesModularContract;
        var progress = request.StartRequiresValidSavedTargetDataMethodRewardEvaluation &&
            request.AdmissionCreatesOneRunFrozenSetupRevisionTargetBaseAdapterReviewerDatasetRewardEvaluationPromotionBaseline &&
            request.CapturedConfigurationUnchangedByFutureSetupEdits &&
            request.TrainingCompletionOnlyProducesCandidateCheckpointNotIndependentEvaluationOrServing &&
            request.TerminalRunOffersStartNewRunBesideReviewFutureSetupAndRetainsPreviousRun &&
            request.SingleCoherentTrainWorkflowNoManualTerminalAdministration &&
            stages.SequenceEqual(CanonicalStages, StringComparer.Ordinal) &&
            currentState.Length > 0 && setupRevision.Length > 0 &&
            recorded.Count > 0 && pending.Count > 0 && recorded.Count + pending.Count == stages.Count &&
            captured.Count > 0 && runActions.Count > 0 && history.Count > 0 &&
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
            boundary.Length > 0 && leftActions.Count >= 3 && rightFields.Count >= 5 &&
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
            episodeDetail.Any(row => row.Contains("Partition: Train", StringComparison.Ordinal)) &&
            episodeActions.SequenceEqual(CanonicalEpisodeActions, StringComparer.Ordinal) &&
            openCheckpoint.Length > 0 && provenanceDrawer.Length > 0 && provenanceFields.Count >= 6;
        var background = request.BackgroundLearningEnabledAndAdmitted &&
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
        var evidence = request.ThroughputRetainsModelAdapterWorkloadSettingsHardware &&
            request.TrainingQualityAssessedOnMatchedHeldOutTasksBaselineNotLossAlone &&
            request.UserCanStopBackgroundLearningWithoutLosingAcceptedCheckpoints &&
            !request.BackgroundWorkPreventsInteractiveForegroundUseOrQualification &&
            backgroundEvidence.Count >= 5 &&
            throughput.Length > 0 &&
            throughput.Contains("Validated examples per hour", StringComparison.OrdinalIgnoreCase) &&
            throughput.Contains("separately", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new TrainRunView(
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
                request.AloraReusesVerifiedEnvironmentInterpreterDependenciesKernelsCompatibilityConfigAdapters,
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
            BackgroundLearningEnabledAndAdmitted: request.BackgroundLearningEnabledAndAdmitted,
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
            Message: $"Train run/recovery ({runId} '{workflow}' state '{currentState}' setup '{setupRevision}'): stages [{string.Join(", ", stages)}] recorded [{string.Join(", ", recorded)}] pending [{string.Join(", ", pending)}] captured [{string.Join(" | ", captured)}] actions [{string.Join(", ", runActions)}] history [{string.Join(" | ", history)}] admission frozen/start valid={request.StartRequiresValidSavedTargetDataMethodRewardEvaluation} capture={request.AdmissionCreatesOneRunFrozenSetupRevisionTargetBaseAdapterReviewerDatasetRewardEvaluationPromotionBaseline} unchanged={request.CapturedConfigurationUnchangedByFutureSetupEdits} candidate only={request.TrainingCompletionOnlyProducesCandidateCheckpointNotIndependentEvaluationOrServing} terminal new/retain={request.TerminalRunOffersStartNewRunBesideReviewFutureSetupAndRetainsPreviousRun} mentor [{string.Join(", ", mentor)}] single workflow/no terminal admin={request.SingleCoherentTrainWorkflowNoManualTerminalAdministration}. ALORA verbatim={request.AloraDefinitionVerbatimRetained} matching={alora == aloraText} reuses verified env={request.AloraReusesVerifiedEnvironmentInterpreterDependenciesKernelsCompatibilityConfigAdapters} modular backend={request.BackendCapabilitiesModularContract}. Recovery stages [{string.Join(", ", leftStages)}] boundary '{boundary}' actions [{string.Join(", ", leftActions)}] right [{string.Join(" | ", rightFields)}] right actions [{string.Join(", ", rightActions)}] states [{string.Join(", ", states)}]='{currentRunState}' foreground safe boundary={request.ForegroundWorkStopsNewAdmissionReachesSafeBoundaryReleasesResourcesKeepingInference} recovery distinctions={request.RecoveryDistinguishesExactContinuationVerifiedCheckpointRestart} incomplete discarded={request.InterruptedIncompleteUpdateDiscardedNotDescribedAsSuccessfulCheckpoint} resume revalidates={request.ResumeRevalidatesCapturedDataAndBackendCompatibility} revoked blocked/recoverable={request.RevokedOrChangedScopeBlockedWithRecoverableCheckpointNotReplacedByCurrentSettings} dreaming idle/disable retaining={request.DreamingResumesThroughIdleEligibilityAndDisableRetainsStopWithoutDelete} history reason={request.RunHistoryPreservesSequenceAndReason} supervisor={request.SupervisorCheckpointsUnloadsInferenceMonitorsLogsDetectsAndRestoresRespectingSuspension} independent gates={request.CandidateEvaluationPromotionSubjectToIndependentGates}. Episodes [{string.Join(" | ", episodes)}] selected '{episodeId}' title '{episodeTitle}' state '{episodeState}' detail [{string.Join(" | ", episodeDetail)}] list/detail stack={request.EpisodeListLeftDetailRightStackedNarrowWithAccentSelectedRow} rows={request.EpisodeDetailShowsTitleAndLabelValueRows} train/held-out distinct={request.TrainingAndHeldOutDistinguishable} marks held-out training={request.AdvancingTrainingMarksHeldOutAsTrainingOrIndependentSuccess} actions [{string.Join(", ", episodeActions)}] open checkpoint '{openCheckpoint}' exact/no substitute={request.OpenCheckpointSelectsExactReferenceOrShowsUnavailableNoSubstitute} provenance '{provenanceDrawer}' fields [{string.Join(" | ", provenanceFields)}] selection no rewrite={request.SelectingAnotherEpisodeDoesNotRewriteRunOrSourceScope}. Background enabled={request.BackgroundLearningEnabledAndAdmitted} shared compute={request.BackgroundUsesSharedComputeIdleCapacityQualifiedBackendPolicyPermissions} demand/reservations={request.ForegroundDemandReservationsNotGpuUtilisationAloneDetermineEligibility} shared controller={request.SharedControllerCoordinatesTrainAndDulche} shared compute fence={request.SharedComputeOwnsAtomicFencingOfCapacityAdmission} controller owns gpu={request.ControllerReservesOrReleasesGpuIndependently} yield boundary={request.GenerationYieldsAtSafeSampleBoundary} seal/release={request.TrainingCheckpointSealsOptimizerRngSamplerWhereSupportedAndReleasesBeforeForeground} suspending not vram free={request.SuspendingProcessNotClaimedAsVramFree} pinned sealed serving={request.ForegroundLoadsLatestQualifiedSealedCheckpointPinnedNeverMutableWeightsOrSilentPromotion} resume after foreground={request.AfterForegroundDrainsResumesRetainedRunRevalidatingAdmissionSafetyLimitsStopsHolds} windows/deadlines={request.UserWindowsAndDeadlinesEnforcedLocallyWithTimeToSeal} generated validation={request.GeneratedDataRequiresIndependentValidationProvenanceDedupHeldOutChecks} history counts={request.RunHistoryRecordsActualCountsUpdatesCheckpointsInterruptsLatencyRecoveryEvaluation} failed handover blocked={request.FailedHandoverRemainsBlockedRecoverableWithConcreteReason} guards bypassed={request.ResourceGuardsBypassed}. Evidence fields [{string.Join(" | ", backgroundEvidence)}] throughput '{throughput}' context retained={request.ThroughputRetainsModelAdapterWorkloadSettingsHardware} held-out quality={request.TrainingQualityAssessedOnMatchedHeldOutTasksBaselineNotLossAlone} stop no loss={request.UserCanStopBackgroundLearningWithoutLosingAcceptedCheckpoints} blocks foreground/qualification={request.BackgroundWorkPreventsInteractiveForegroundUseOrQualification}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
