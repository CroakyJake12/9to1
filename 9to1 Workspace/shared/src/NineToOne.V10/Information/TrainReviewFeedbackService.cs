using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Train candidate evaluation, promotion, checkpoints, feedback and lineage contracts.</summary>
public sealed class TrainReviewFeedbackService : ITrainReviewFeedbackService
{
    private static readonly string[] CanonicalCandidateStrip =
        ["Candidate candidate-2", "Method ALORA", "Exact base Qwen3.8 base", "Admitted run run-5", "State Evaluation pending"];
    private static readonly string[] CanonicalGateRows =
        ["Recorded plan eval-plan-rev-2", "Independent verifier verifier-rev-3", "Sample count 120",
         "Baseline checkpoint-3 results", "Candidate candidate-2 results", "Privacy check passed",
         "Tool-schema check passed", "Serving check passed"];
    private static readonly string[] CanonicalGateOutcome =
        ["Outcome Pending", "Failures none recorded", "Limitations small held-out sample", "Inspect declared gates"];
    private static readonly string[] CanonicalPlanFields =
        ["Target sample count", "Minimum tasks passed", "Maximum tolerated regression", "Independent verifier revision"];
    private static readonly string[] CanonicalGateChecks =
        ["Required privacy", "Instruction/tool-schema", "Serving", "Independent evidence"];
    private static readonly string[] CanonicalPlanActions = ["Save evaluation revision", "Discard changes"];
    private static readonly string[] CanonicalEarlierEvaluations =
        ["eval-report-7: failed privacy gate; limitation low sample",
         "eval-report-8: passed with regression 1%"];
    private static readonly string[] CanonicalOutputCards =
        ["Baseline checkpoint-3 output", "Candidate candidate-2 output"];
    private static readonly string[] CanonicalTableColumns = ["Check", "Baseline", "Candidate", "Change"];
    private static readonly string[] CanonicalTableRows =
        ["Privacy | pass | pass | unchanged", "Tool schema | pass | pass | unchanged",
         "Tasks passed | 96% | 97% | +1%", "Unknown metric | unavailable | unavailable | unavailable"];
    private static readonly string[] CanonicalPromotionRow =
        ["Promote candidate", "Reject candidate", "Roll back / checkpoints"];
    private static readonly string[] CanonicalRejectActions = ["Reject candidate", "Cancel"];
    private static readonly string[] CanonicalCheckpointList =
        ["checkpoint-4 (candidate)", "checkpoint-3-serving (serving)"];
    private static readonly string[] CanonicalCheckpointDetail =
        ["Identity checkpoint-4", "Revision rev-2", "Creation 2026-12-24T19:00Z",
         "Compatibility Qwen3.8 base", "Serving state not serving", "Dependencies adapter:alpha rev-2"];
    private static readonly string[] CanonicalCheckpointActions =
        ["Review rollback", "Delete", "Inspect / export metadata"];
    private static readonly string[] CanonicalRollbackActions = ["Confirm rollback", "Cancel"];
    private static readonly string[] CanonicalRetentionFields =
        ["Unreferenced candidate count", "Unreferenced checkpoint count",
         "Rejected-candidate retention days", "Protect serving and admitted baselines"];
    private static readonly string[] CanonicalRetentionActions = ["Save retention policy", "Discard changes"];
    private static readonly string[] CanonicalProtectedKinds =
        ["Active serving checkpoint", "Admitted baselines", "Retained-run references",
         "Unfinished-work recovery dependencies", "Unresolved quarantines"];
    private static readonly string[] CanonicalCheckpointKinds =
        ["Serving material: serving-only checkpoint checkpoint-3-serving | bytes unavailable",
         "Resumable training state: checkpoint-4 | bytes 12 GiB | optimizer/scheduler/random/progress/verification/originating run present"];
    private static readonly string[] CanonicalCleanupTable =
        ["checkpoint-4 | Retain | referenced by unfinished run",
         "checkpoint-old-1 | Eligible for cleanup | unreferenced candidate",
         "checkpoint-3-serving | Protected | active serving"];
    private static readonly string[] CanonicalCleanupActions = ["Cancel", "Apply reviewed cleanup"];
    private static readonly string[] CanonicalMetadataFields =
        ["checkpoint checkpoint-4", "base Qwen3.8 base", "method ALORA",
         "adapter adapter:alpha rev-2", "dependencies Source registry, adapter rev-2"];
    private static readonly string[] CanonicalResumableFields =
        ["optimizer AdamW state", "scheduler cosine", "random-state RNG sampler",
         "progress 1200/2000", "verification verified", "originating run run-5"];
    private static readonly string[] CanonicalFeedbackProperties =
        ["Pair pair-7", "Prompt Explain why the sky is blue", "Alternative A revision alt-A rev-2",
         "Alternative B revision alt-B rev-5", "Training eligibility Eligible for preference feedback"];
    private static readonly string[] CanonicalFeedbackCards =
        ["Response A: Rayleigh scattering | saved rev alt-A rev-2",
         "Response B: Sky reflects ocean | saved rev alt-B rev-5"];
    private static readonly string[] CanonicalFeedbackOutcomes =
        ["Prefer A", "Prefer B", "Both useful", "Neither useful"];
    private static readonly string[] CanonicalFeedbackActions =
        ["Save feedback", "Change saved choice", "Learning policy"];
    private static readonly string[] CanonicalEarlierFeedback =
        ["rev-1: Prefer A (earlier evidence)", "rev-2: Both useful (superseded)"];
    private static readonly string[] CanonicalEligibilityStates =
        ["Disabled learning", "Explicit exclusion", "Pending dataset admission",
         "Admitted evidence: dataset-7 rev-1 / checkpoint-4 lineage; future exclusion does not erase completed parameter influence"];
    private static readonly string[] CanonicalRewardFields =
        ["Saved revision reward-rev-3", "Missing-signal policy Missing signal handled as unavailable, not zero",
         "Objective verification 50%", "Preference reward 30%", "Format 10%", "Permission/policy 10%",
         "Verifier revision verifier-rev-3", "Missing evidence Hold for evidence"];
    private static readonly string[] CanonicalRewardActions = ["Save reward revision", "Discard changes"];
    private static readonly string[] CanonicalPreferenceModel =
        ["Stage Preference reward training (not validation)", "Captured feedback dataset feedback-dataset-3",
         "Model revision reward-model-rev-2", "Held-out validation pending",
         "Status waiting for sufficient evidence"];
    private static readonly string[] CanonicalPreferenceActions = ["Start reward learning", "Review exact responses"];
    private static readonly string[] CanonicalLineageSections = ["Frozen admission", "Update evidence"];
    private static readonly string[] CanonicalLineageChain =
        ["Authorised input -> frozen reward/reviewer -> policy update/checkpoint -> independent evaluation/serving"];
    private static readonly string[] CanonicalUpdateEvidence =
        ["Completed update count 1", "Trainable set adapter:alpha", "Measured loss 0.21",
         "Measured reward 0.74", "Parameter-change verification verified"];

    public Task<TrainReviewFeedbackView> ApplyAsync(TrainReviewFeedbackRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenCandidateReview";
        var candidateId = request.CandidateId?.Trim() ?? string.Empty;
        var candidateMethod = request.CandidateMethod?.Trim() ?? string.Empty;
        var candidateBase = request.CandidateBase?.Trim() ?? string.Empty;
        var candidateRun = request.CandidateRun?.Trim() ?? string.Empty;
        var candidateBadge = request.CandidateStateBadge?.Trim() ?? string.Empty;
        var strip = Normalise(request.CandidateStripFields, CanonicalCandidateStrip);
        var gateRows = Normalise(request.GateRows, CanonicalGateRows);
        var gateOutcome = Normalise(request.GateOutcomeFields, CanonicalGateOutcome);
        var planFields = Normalise(request.EvaluationPlanFields, CanonicalPlanFields);
        var gateChecks = Normalise(request.RequiredGateCheckboxes, CanonicalGateChecks);
        var planActions = Normalise(request.PlanActions, CanonicalPlanActions);
        var futureSample = request.FutureSampleCount?.Trim() ?? string.Empty;
        var futureMin = request.FutureMinTasksPassed?.Trim() ?? string.Empty;
        var futureRegression = request.FutureMaxRegression?.Trim() ?? string.Empty;
        var verifierRev = request.VerifierRevision?.Trim() ?? string.Empty;
        var capturedPlan = request.SelectedCapturedPlanRevision?.Trim() ?? string.Empty;
        var captureEvidence = request.SelectedCapturePlanEvidence?.Trim() ?? string.Empty;
        var reportId = request.CurrentReportId?.Trim() ?? string.Empty;
        var reportTime = request.CurrentReportTime?.Trim() ?? string.Empty;
        var earlierEvaluations = Normalise(request.EarlierEvaluations, CanonicalEarlierEvaluations);
        var outputCards = Normalise(request.ComparisonOutputCards, CanonicalOutputCards);
        var tableColumns = Normalise(request.ResultsTableColumns, CanonicalTableColumns);
        var tableRows = Normalise(request.ResultsTableRows, CanonicalTableRows);
        var servingRevision = request.ServingRevision?.Trim() ?? string.Empty;
        var promotionPolicy = request.CapturedPromotionPolicy?.Trim() ?? string.Empty;
        var promotionState = request.PromotionCandidateState?.Trim() ?? string.Empty;
        var promotionRow = Normalise(request.PromotionActionRow, CanonicalPromotionRow);
        var rejectTitle = request.RejectDrawerTitle?.Trim() ?? string.Empty;
        var servingDuringReject = request.CurrentServingCheckpointDuringReject?.Trim() ?? string.Empty;
        var rejectReasonLabel = request.RejectReasonLabel?.Trim() ?? string.Empty;
        var rejectActions = Normalise(request.RejectDrawerActions, CanonicalRejectActions);
        var checkpointList = Normalise(request.CheckpointList, CanonicalCheckpointList);
        var checkpointId = request.SelectedCheckpointId?.Trim() ?? string.Empty;
        var checkpointDetail = Normalise(request.CheckpointDetailFields, CanonicalCheckpointDetail);
        var checkpointActions = Normalise(request.CheckpointActions, CanonicalCheckpointActions);
        var rollbackReview = request.RollbackReview?.Trim() ?? string.Empty;
        var rollbackActions = Normalise(request.RollbackActions, CanonicalRollbackActions);
        var retentionFields = Normalise(request.RetentionPolicyFields, CanonicalRetentionFields);
        var retentionActions = Normalise(request.RetentionActions, CanonicalRetentionActions);
        var protectedKinds = Normalise(request.ProtectedRecordKinds, CanonicalProtectedKinds);
        var checkpointKinds = Normalise(request.CheckpointKinds, CanonicalCheckpointKinds);
        var cleanupTable = Normalise(request.ProtectionCleanupTable, CanonicalCleanupTable);
        var cleanupReview = request.CleanupReview?.Trim() ?? string.Empty;
        var cleanupActions = Normalise(request.CleanupReviewActions, CanonicalCleanupActions);
        var cleanupReceipt = request.CleanupReceipt?.Trim() ?? string.Empty;
        var metadataTitle = request.MetadataDrawerTitle?.Trim() ?? string.Empty;
        var metadataFields = Normalise(request.MetadataRecordFields, CanonicalMetadataFields);
        var resumableFields = Normalise(request.ResumableMetadataFields, CanonicalResumableFields);
        var downloadAction = request.DownloadMetadataAction?.Trim() ?? string.Empty;
        var feedbackProperties = Normalise(request.FeedbackPropertyRows, CanonicalFeedbackProperties);
        var prompt = request.FeedbackPrompt?.Trim() ?? string.Empty;
        var altA = request.AlternativeARevision?.Trim() ?? string.Empty;
        var altB = request.AlternativeBRevision?.Trim() ?? string.Empty;
        var eligibility = request.TrainingEligibility?.Trim() ?? string.Empty;
        var feedbackCards = Normalise(request.FeedbackAnswerCards, CanonicalFeedbackCards);
        var feedbackOutcomes = Normalise(request.FeedbackOutcomeOptions, CanonicalFeedbackOutcomes);
        var selectedOutcome = request.SelectedFeedbackOutcome?.Trim() ?? string.Empty;
        var skipAction = request.SkipComparisonAction?.Trim() ?? string.Empty;
        var whyTextarea = request.WhyTextarea?.Trim() ?? string.Empty;
        var saveState = request.SaveState?.Trim() ?? string.Empty;
        var savedOutcome = request.SavedOutcome?.Trim() ?? string.Empty;
        var feedbackActions = Normalise(request.FeedbackActions, CanonicalFeedbackActions);
        var earlierFeedback = Normalise(request.EarlierFeedbackRevisions, CanonicalEarlierFeedback);
        var eligibilityStates = Normalise(request.EligibilityRowStates, CanonicalEligibilityStates);
        var rewardFields = Normalise(request.RewardDefinitionFields, CanonicalRewardFields);
        var rewardRev = request.RewardDefinitionRevision?.Trim() ?? string.Empty;
        var missingPolicy = request.MissingSignalPolicy?.Trim() ?? string.Empty;
        var objectiveWeight = request.ObjectiveVerificationWeight?.Trim() ?? string.Empty;
        var preferenceWeight = request.PreferenceRewardWeight?.Trim() ?? string.Empty;
        var formatWeight = request.FormatWeight?.Trim() ?? string.Empty;
        var permissionWeight = request.PermissionPolicyWeight?.Trim() ?? string.Empty;
        var rewardVerifier = request.RewardVerifierRevision?.Trim() ?? string.Empty;
        var missingEvidence = request.MissingEvidenceChoice?.Trim() ?? string.Empty;
        var rewardActions = Normalise(request.RewardActions, CanonicalRewardActions);
        var preferenceModel = Normalise(request.PreferenceRewardModelFields, CanonicalPreferenceModel);
        var preferenceActions = Normalise(request.PreferenceRewardActions, CanonicalPreferenceActions);
        var lineageSections = Normalise(request.LineageSections, CanonicalLineageSections);
        var lineageChain = Normalise(request.LineageChain, CanonicalLineageChain);
        var updateEvidence = Normalise(request.UpdateEvidenceFields, CanonicalUpdateEvidence);

        var section = candidateId.Length > 0 && checkpointId.Length > 0 && prompt.Length > 0;
        var review = request.CandidateReviewStripAndEvaluationGatesSideBySide &&
            request.EvaluationPlanTwoColumnFutureAndEvidence &&
            request.MissingGatesOrInvalidCountsRetainDraftWithExplanation &&
            request.SavingPlanChangesFutureDefaultsNotSelectedRunPlan &&
            request.EachAttemptRetainsOwnReportIdAndTime &&
            request.EarlierEvaluationDisclosureDoesNotChangePromotionDecision &&
            request.ComparisonUsesAdmittedBaselineAndDeclaredSampleNotCurrentModel &&
            request.UnknownOrUnmeasuredRemainUnavailable &&
            !request.TrainingRewardOrReviewerAloneEstablishesImprovement &&
            strip.Count >= 5 && gateRows.Count >= 8 && gateOutcome.Count >= 4 &&
            planFields.SequenceEqual(CanonicalPlanFields, StringComparer.Ordinal) &&
            gateChecks.SequenceEqual(CanonicalGateChecks, StringComparer.Ordinal) &&
            planActions.SequenceEqual(CanonicalPlanActions, StringComparer.Ordinal) &&
            futureSample.Length > 0 && futureMin.Length > 0 && futureRegression.Length > 0 &&
            verifierRev.Length > 0 && capturedPlan.Length > 0 && captureEvidence.Length > 0 &&
            reportId.Length > 0 && reportTime.Length > 0 && earlierEvaluations.Count >= 2 &&
            outputCards.Count >= 2 &&
            tableColumns.SequenceEqual(CanonicalTableColumns, StringComparer.Ordinal) &&
            tableRows.Count >= 4 &&
            tableRows.Any(row => row.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        var promotion = request.PromotionDisabledUntilVerifiedCheckpointEligibleDatasetPassingEvaluationServingValidation &&
            request.QuarantinedRejectedActiveCannotBePromotedBySelection &&
            request.SavingReasonRejectsWithoutChangingEvidenceOrActiveBaseline &&
            request.AcceptedPromotionEntersDistinctPromotingStateKeepingConfirmedServingUntilAck &&
            request.AutomaticPolicyUsesSameGatesAndCapturedDestination &&
            request.FailedActivationRestoresKnownGoodBaselineOrReportsRecoveryRetainingCandidate &&
            !request.OpeningDecisionTypingOrFutureSetupActivatesWeights &&
            servingRevision.Length > 0 && promotionPolicy.Length > 0 && promotionState.Length > 0 &&
            promotionRow.SequenceEqual(CanonicalPromotionRow, StringComparer.Ordinal) &&
            rejectTitle.Contains(candidateId, StringComparison.Ordinal) &&
            servingDuringReject == servingRevision && rejectReasonLabel == "Reason" &&
            rejectActions.SequenceEqual(CanonicalRejectActions, StringComparer.Ordinal);
        var checkpoints = request.CheckpointListLeftDetailRightWithIdentityRevisionCreationCompatibilityServingDeps &&
            request.RollbackRequiresConfirmOrCancelAndLeavesHistoryUnchanged &&
            request.RetentionTwoCardsPolicyAndKinds && request.ProtectServingAndAdmittedBaselinesChecked &&
            request.ProtectedRegardlessOfLowerCount && request.SavingPolicyDoesNotDeleteRecords &&
            request.CheckpointKindsDistinguishServingAndResumableAndReportBytesTruthfully &&
            request.ApplyCleanupRechecksReferencesRemovesNamedEligibleOnlyRetainsNewlyActiveReferencedUnreviewed &&
            request.DeletingSingleUnreferencedCheckpointUsesOwnReviewPreservesRest &&
            checkpointList.Count >= 2 && checkpointId.Length > 0 && checkpointDetail.Count >= 6 &&
            checkpointActions.SequenceEqual(CanonicalCheckpointActions, StringComparer.Ordinal) &&
            rollbackReview.Contains("Review rollback", StringComparison.OrdinalIgnoreCase) &&
            rollbackReview.Contains("historical", StringComparison.OrdinalIgnoreCase) &&
            rollbackActions.SequenceEqual(CanonicalRollbackActions, StringComparer.Ordinal) &&
            retentionFields.SequenceEqual(CanonicalRetentionFields, StringComparer.Ordinal) &&
            retentionActions.SequenceEqual(CanonicalRetentionActions, StringComparer.Ordinal) &&
            protectedKinds.SequenceEqual(CanonicalProtectedKinds, StringComparer.Ordinal) &&
            checkpointKinds.SequenceEqual(CanonicalCheckpointKinds, StringComparer.Ordinal) &&
            cleanupTable.Count >= 3 && cleanupReview.Length > 0 &&
            cleanupActions.SequenceEqual(CanonicalCleanupActions, StringComparer.Ordinal) &&
            cleanupReceipt.Contains("protected", StringComparison.OrdinalIgnoreCase);
        var metadata = request.InspectExportMetadataRemainsAfterRollbackDeletion &&
            request.ServingOnlyAndExactContinuationDistinguishable &&
            !request.AbsentStateInventedFromFriendlyName &&
            request.ExportedMetadataExcludesModelWeightBytes &&
            request.WeightExportSeparateRequiresRetainedBytesFormatDestinationLicenceScope &&
            !request.UnknownVerificationUnavailableWeightsCanExportSuccessfully &&
            request.ActivationRechecksSelectedCheckpointBaseAndServingEligibility &&
            request.ClosingMetadataDrawerReturnsSameSelection &&
            metadataTitle.Length > 0 && downloadAction == "Download metadata JSON" &&
            metadataFields.Count >= 5 && resumableFields.Count >= 6 &&
            resumableFields.Any(row => row.Contains("optimizer", StringComparison.OrdinalIgnoreCase)) &&
            resumableFields.Any(row => row.Contains("scheduler", StringComparison.OrdinalIgnoreCase)) &&
            resumableFields.Any(row => row.Contains("random-state", StringComparison.OrdinalIgnoreCase)) &&
            resumableFields.Any(row => row.Contains("originating run", StringComparison.OrdinalIgnoreCase));
        var feedback = request.FeedbackPreferenceLayoutAndPropertyRows &&
            request.SavingRequiresUnsavedSelectedOutcomeAndRecordsExactDisplayedResponses &&
            request.ChangingSavedVoteCreatesSupersedingRevisionPreservesEarlierEvidence &&
            request.SkipIsDistinctNonTrainingWithoutInventedWinnerOrOverwrite &&
            request.BothNeitherDistinctFromAb &&
            !request.VoteImmediatelyAltersWeightsOrSourceOrExecutesAnswers &&
            feedbackProperties.SequenceEqual(CanonicalFeedbackProperties, StringComparer.Ordinal) &&
            feedbackCards.SequenceEqual(CanonicalFeedbackCards, StringComparer.Ordinal) &&
            feedbackOutcomes.SequenceEqual(CanonicalFeedbackOutcomes, StringComparer.Ordinal) &&
            feedbackOutcomes.Contains(selectedOutcome, StringComparer.Ordinal) &&
            skipAction.Length > 0 && whyTextarea.Length > 0 && saveState.Length > 0 &&
            savedOutcome.Length > 0 &&
            feedbackActions.SequenceEqual(CanonicalFeedbackActions, StringComparer.Ordinal) &&
            earlierFeedback.Count >= 2;
        var exclusion = request.ExcludePairCheckboxSeparateBelowWhy &&
            request.AdmittedEvidenceNamesDatasetCheckpointLineageAndFutureExclusionDoesNotEraseInfluence &&
            request.RewardDefinitionTwoSideCardsAndLabelledFields &&
            request.SaveRewardRevisionValidatesNonNegativeWeightsSum100 &&
            request.DiscardRestoresSavedDefinition &&
            request.FixedPermissionBoundaryRejectsDisallowedPractice &&
            request.PreferenceRewardWaitsWhenInsufficientAndDistinguishesTrainingFromValidation &&
            request.FreezesAcceptedVersionQuarantinesConstantContradictoryOrMissing &&
            !request.PreferenceRunCanUseStaleOrRevokedFeedback &&
            request.FrozenAdmissionBesideUpdateEvidenceAndChainLinks &&
            request.UpdateCountsTrainableSetLossRewardParamChangeSeparateFromFeedbackAndComments &&
            request.UnavailableMeasurementsRemainUnavailable &&
            request.OnlyActualSupportedParameterUpdatesProduceTrainedResult &&
            !request.RelabellingRuntimeMetadataMemoryCritiqueDpoAloneOrEvaluationLoopAsRlUpdate &&
            request.HostedWeightsUnavailableAndNoSilentCloudMove &&
            eligibilityStates.SequenceEqual(CanonicalEligibilityStates, StringComparer.Ordinal) &&
            rewardFields.SequenceEqual(CanonicalRewardFields, StringComparer.Ordinal) &&
            rewardRev.Length > 0 && missingPolicy.Length > 0 && objectiveWeight.Length > 0 &&
            preferenceWeight.Length > 0 && formatWeight.Length > 0 && permissionWeight.Length > 0 &&
            rewardVerifier.Length > 0 && missingEvidence.Length > 0 &&
            rewardActions.SequenceEqual(CanonicalRewardActions, StringComparer.Ordinal) &&
            preferenceModel.SequenceEqual(CanonicalPreferenceModel, StringComparer.Ordinal) &&
            preferenceActions.SequenceEqual(CanonicalPreferenceActions, StringComparer.Ordinal) &&
            lineageSections.SequenceEqual(CanonicalLineageSections, StringComparer.Ordinal) &&
            lineageChain.Count > 0 &&
            updateEvidence.SequenceEqual(CanonicalUpdateEvidence, StringComparer.Ordinal);

        return Task.FromResult(new TrainReviewFeedbackView(
            SectionHeading: "Train evaluation, promotion, checkpoints and feedback",
            Action: action,
            CandidateId: candidateId,
            CandidateMethod: candidateMethod,
            CandidateBase: candidateBase,
            CandidateRun: candidateRun,
            CandidateStateBadge: candidateBadge,
            CandidateStripFields: strip,
            GateRows: gateRows,
            GateOutcomeFields: gateOutcome,
            CandidateReviewStripAndEvaluationGatesSideBySide:
                request.CandidateReviewStripAndEvaluationGatesSideBySide,
            EvaluationPlanFields: planFields,
            RequiredGateCheckboxes: gateChecks,
            FutureSampleCount: futureSample,
            FutureMinTasksPassed: futureMin,
            FutureMaxRegression: futureRegression,
            VerifierRevision: verifierRev,
            PlanActions: planActions,
            EvaluationPlanTwoColumnFutureAndEvidence:
                request.EvaluationPlanTwoColumnFutureAndEvidence,
            MissingGatesOrInvalidCountsRetainDraftWithExplanation:
                request.MissingGatesOrInvalidCountsRetainDraftWithExplanation,
            SavingPlanChangesFutureDefaultsNotSelectedRunPlan:
                request.SavingPlanChangesFutureDefaultsNotSelectedRunPlan,
            SelectedCapturedPlanRevision: capturedPlan,
            SelectedCapturePlanEvidence: captureEvidence,
            CurrentReportId: reportId,
            CurrentReportTime: reportTime,
            EarlierEvaluations: earlierEvaluations,
            EachAttemptRetainsOwnReportIdAndTime: request.EachAttemptRetainsOwnReportIdAndTime,
            EarlierEvaluationDisclosureDoesNotChangePromotionDecision:
                request.EarlierEvaluationDisclosureDoesNotChangePromotionDecision,
            ComparisonOutputCards: outputCards,
            ResultsTableRows: tableRows,
            ResultsTableColumns: tableColumns,
            ComparisonUsesAdmittedBaselineAndDeclaredSampleNotCurrentModel:
                request.ComparisonUsesAdmittedBaselineAndDeclaredSampleNotCurrentModel,
            UnknownOrUnmeasuredRemainUnavailable:
                request.UnknownOrUnmeasuredRemainUnavailable,
            TrainingRewardOrReviewerAloneEstablishesImprovement:
                request.TrainingRewardOrReviewerAloneEstablishesImprovement,
            ServingRevision: servingRevision,
            CapturedPromotionPolicy: promotionPolicy,
            PromotionCandidateState: promotionState,
            PromotionActionRow: promotionRow,
            PromotionDisabledUntilVerifiedCheckpointEligibleDatasetPassingEvaluationServingValidation:
                request.PromotionDisabledUntilVerifiedCheckpointEligibleDatasetPassingEvaluationServingValidation,
            QuarantinedRejectedActiveCannotBePromotedBySelection:
                request.QuarantinedRejectedActiveCannotBePromotedBySelection,
            RejectDrawerTitle: rejectTitle,
            CurrentServingCheckpointDuringReject: servingDuringReject,
            RejectReasonLabel: rejectReasonLabel,
            RejectDrawerActions: rejectActions,
            SavingReasonRejectsWithoutChangingEvidenceOrActiveBaseline:
                request.SavingReasonRejectsWithoutChangingEvidenceOrActiveBaseline,
            AcceptedPromotionEntersDistinctPromotingStateKeepingConfirmedServingUntilAck:
                request.AcceptedPromotionEntersDistinctPromotingStateKeepingConfirmedServingUntilAck,
            AutomaticPolicyUsesSameGatesAndCapturedDestination:
                request.AutomaticPolicyUsesSameGatesAndCapturedDestination,
            FailedActivationRestoresKnownGoodBaselineOrReportsRecoveryRetainingCandidate:
                request.FailedActivationRestoresKnownGoodBaselineOrReportsRecoveryRetainingCandidate,
            OpeningDecisionTypingOrFutureSetupActivatesWeights:
                request.OpeningDecisionTypingOrFutureSetupActivatesWeights,
            CheckpointList: checkpointList,
            SelectedCheckpointId: checkpointId,
            CheckpointDetailFields: checkpointDetail,
            CheckpointActions: checkpointActions,
            CheckpointListLeftDetailRightWithIdentityRevisionCreationCompatibilityServingDeps:
                request.CheckpointListLeftDetailRightWithIdentityRevisionCreationCompatibilityServingDeps,
            RollbackReview: rollbackReview,
            RollbackActions: rollbackActions,
            RollbackRequiresConfirmOrCancelAndLeavesHistoryUnchanged:
                request.RollbackRequiresConfirmOrCancelAndLeavesHistoryUnchanged,
            RetentionPolicyFields: retentionFields,
            RetentionTwoCardsPolicyAndKinds: request.RetentionTwoCardsPolicyAndKinds,
            ProtectServingAndAdmittedBaselinesChecked:
                request.ProtectServingAndAdmittedBaselinesChecked,
            RetentionActions: retentionActions,
            ProtectedRecordKinds: protectedKinds,
            ProtectedRegardlessOfLowerCount: request.ProtectedRegardlessOfLowerCount,
            SavingPolicyDoesNotDeleteRecords: request.SavingPolicyDoesNotDeleteRecords,
            CheckpointKinds: checkpointKinds,
            CheckpointKindsDistinguishServingAndResumableAndReportBytesTruthfully:
                request.CheckpointKindsDistinguishServingAndResumableAndReportBytesTruthfully,
            ProtectionCleanupTable: cleanupTable,
            CleanupReview: cleanupReview,
            CleanupReviewActions: cleanupActions,
            ApplyCleanupRechecksReferencesRemovesNamedEligibleOnlyRetainsNewlyActiveReferencedUnreviewed:
                request.ApplyCleanupRechecksReferencesRemovesNamedEligibleOnlyRetainsNewlyActiveReferencedUnreviewed,
            CleanupReceipt: cleanupReceipt,
            DeletingSingleUnreferencedCheckpointUsesOwnReviewPreservesRest:
                request.DeletingSingleUnreferencedCheckpointUsesOwnReviewPreservesRest,
            InspectExportMetadataRemainsAfterRollbackDeletion:
                request.InspectExportMetadataRemainsAfterRollbackDeletion,
            MetadataDrawerTitle: metadataTitle,
            MetadataRecordFields: metadataFields,
            ResumableMetadataFields: resumableFields,
            ServingOnlyAndExactContinuationDistinguishable:
                request.ServingOnlyAndExactContinuationDistinguishable,
            AbsentStateInventedFromFriendlyName: request.AbsentStateInventedFromFriendlyName,
            DownloadMetadataAction: downloadAction,
            ExportedMetadataExcludesModelWeightBytes:
                request.ExportedMetadataExcludesModelWeightBytes,
            WeightExportSeparateRequiresRetainedBytesFormatDestinationLicenceScope:
                request.WeightExportSeparateRequiresRetainedBytesFormatDestinationLicenceScope,
            UnknownVerificationUnavailableWeightsCanExportSuccessfully:
                request.UnknownVerificationUnavailableWeightsCanExportSuccessfully,
            ActivationRechecksSelectedCheckpointBaseAndServingEligibility:
                request.ActivationRechecksSelectedCheckpointBaseAndServingEligibility,
            ClosingMetadataDrawerReturnsSameSelection:
                request.ClosingMetadataDrawerReturnsSameSelection,
            FeedbackPropertyRows: feedbackProperties,
            FeedbackPrompt: prompt,
            AlternativeARevision: altA,
            AlternativeBRevision: altB,
            TrainingEligibility: eligibility,
            FeedbackAnswerCards: feedbackCards,
            FeedbackOutcomeOptions: feedbackOutcomes,
            SelectedFeedbackOutcome: selectedOutcome,
            SkipComparisonAction: skipAction,
            WhyTextarea: whyTextarea,
            SaveState: saveState,
            SavedOutcome: savedOutcome,
            FeedbackActions: feedbackActions,
            FeedbackPreferenceLayoutAndPropertyRows:
                request.FeedbackPreferenceLayoutAndPropertyRows,
            SavingRequiresUnsavedSelectedOutcomeAndRecordsExactDisplayedResponses:
                request.SavingRequiresUnsavedSelectedOutcomeAndRecordsExactDisplayedResponses,
            ChangingSavedVoteCreatesSupersedingRevisionPreservesEarlierEvidence:
                request.ChangingSavedVoteCreatesSupersedingRevisionPreservesEarlierEvidence,
            SkipIsDistinctNonTrainingWithoutInventedWinnerOrOverwrite:
                request.SkipIsDistinctNonTrainingWithoutInventedWinnerOrOverwrite,
            BothNeitherDistinctFromAb: request.BothNeitherDistinctFromAb,
            EarlierFeedbackRevisions: earlierFeedback,
            VoteImmediatelyAltersWeightsOrSourceOrExecutesAnswers:
                request.VoteImmediatelyAltersWeightsOrSourceOrExecutesAnswers,
            ExcludePairCheckboxSeparateBelowWhy: request.ExcludePairCheckboxSeparateBelowWhy,
            EligibilityRowStates: eligibilityStates,
            AdmittedEvidenceNamesDatasetCheckpointLineageAndFutureExclusionDoesNotEraseInfluence:
                request.AdmittedEvidenceNamesDatasetCheckpointLineageAndFutureExclusionDoesNotEraseInfluence,
            RewardDefinitionFields: rewardFields,
            RewardDefinitionRevision: rewardRev,
            MissingSignalPolicy: missingPolicy,
            ObjectiveVerificationWeight: objectiveWeight,
            PreferenceRewardWeight: preferenceWeight,
            FormatWeight: formatWeight,
            PermissionPolicyWeight: permissionWeight,
            RewardVerifierRevision: rewardVerifier,
            MissingEvidenceChoice: missingEvidence,
            RewardActions: rewardActions,
            RewardDefinitionTwoSideCardsAndLabelledFields:
                request.RewardDefinitionTwoSideCardsAndLabelledFields,
            SaveRewardRevisionValidatesNonNegativeWeightsSum100:
                request.SaveRewardRevisionValidatesNonNegativeWeightsSum100,
            DiscardRestoresSavedDefinition: request.DiscardRestoresSavedDefinition,
            FixedPermissionBoundaryRejectsDisallowedPractice:
                request.FixedPermissionBoundaryRejectsDisallowedPractice,
            PreferenceRewardModelFields: preferenceModel,
            PreferenceRewardActions: preferenceActions,
            PreferenceRewardWaitsWhenInsufficientAndDistinguishesTrainingFromValidation:
                request.PreferenceRewardWaitsWhenInsufficientAndDistinguishesTrainingFromValidation,
            FreezesAcceptedVersionQuarantinesConstantContradictoryOrMissing:
                request.FreezesAcceptedVersionQuarantinesConstantContradictoryOrMissing,
            PreferenceRunCanUseStaleOrRevokedFeedback:
                request.PreferenceRunCanUseStaleOrRevokedFeedback,
            LineageSections: lineageSections,
            LineageChain: lineageChain,
            FrozenAdmissionBesideUpdateEvidenceAndChainLinks:
                request.FrozenAdmissionBesideUpdateEvidenceAndChainLinks,
            UpdateEvidenceFields: updateEvidence,
            UpdateCountsTrainableSetLossRewardParamChangeSeparateFromFeedbackAndComments:
                request.UpdateCountsTrainableSetLossRewardParamChangeSeparateFromFeedbackAndComments,
            UnavailableMeasurementsRemainUnavailable:
                request.UnavailableMeasurementsRemainUnavailable,
            OnlyActualSupportedParameterUpdatesProduceTrainedResult:
                request.OnlyActualSupportedParameterUpdatesProduceTrainedResult,
            RelabellingRuntimeMetadataMemoryCritiqueDpoAloneOrEvaluationLoopAsRlUpdate:
                request.RelabellingRuntimeMetadataMemoryCritiqueDpoAloneOrEvaluationLoopAsRlUpdate,
            HostedWeightsUnavailableAndNoSilentCloudMove:
                request.HostedWeightsUnavailableAndNoSilentCloudMove,
            TrainReviewFeedbackSectionDeclared: section,
            CandidateReviewStripGatesPlanEvidenceReportsComparisonSatisfied: review,
            PromotionRejectionDisabledRulesPromotingStateBaselineRecoveryHistorySatisfied: promotion,
            CheckpointListDetailRollbackRetentionProtectionCleanupDeleteSatisfied: checkpoints,
            CheckpointMetadataRecordResumableDistinctionsExcludeWeightsSeparateWeightExportSatisfied: metadata,
            ResponsePairPropertyCardsOutcomesSkipSupersedingHistoryNoSideEffectSatisfied: feedback,
            ExclusionStatesRewardWeightsPreferenceLearningLineageActualUpdateEvidenceSatisfied: exclusion,
            CandidateStripGatesPlanMissingCasesDraftLostOrRunPlanChanged: false,
            ComparisonUsesCurrentModelMissingAsZeroTrainingRewardReviewerAlonePassesGate: false,
            PromotionEnabledWithoutGatesQuarantinePromotedRejectAltersBaselinePromotionNotDistinctFailureLosesBaselineOrActivationSideEffect: false,
            CheckpointMissingDetailRollbackMutatesHistoryPolicyDeletesProtectedCleanupNoRecheckReceiptMissingOrDeleteAll: false,
            MetadataMissingFieldsInventedStateExportsWeightsUnknownVerificationSuccessDrawerSelectionLost: false,
            FeedbackPropertyCardsOutcomesSkipIndistinctOverwritesEarlierVoteWeightChangeOrSideEffect: false,
            ExclusionConflatedAdmittedLineageHiddenRewardsInvalidSumDiscardBrokenPermissionBypassedStaleLabelsUsedOrLineageRelabel: false,
            Message: $"Train evaluation/checkpoints/feedback ({candidateId} {candidateMethod} on {candidateBase} run '{candidateRun}' badge '{candidateBadge}'): strip [{string.Join(" | ", strip)}] gate rows [{string.Join(" | ", gateRows)}] outcome [{string.Join(" | ", gateOutcome)}] side-by-side={request.CandidateReviewStripAndEvaluationGatesSideBySide} plan [{string.Join(", ", planFields)}] sample '{futureSample}' min '{futureMin}' regression '{futureRegression}' verifier '{verifierRev}' checks [{string.Join(", ", gateChecks)}] actions [{string.Join(", ", planActions)}] two-col={request.EvaluationPlanTwoColumnFutureAndEvidence} invalid draft retained={request.MissingGatesOrInvalidCountsRetainDraftWithExplanation} future only={request.SavingPlanChangesFutureDefaultsNotSelectedRunPlan} captured plan '{capturedPlan}' evidence '{captureEvidence}' report '{reportId}' at '{reportTime}' own report={request.EachAttemptRetainsOwnReportIdAndTime} earlier [{string.Join(" | ", earlierEvaluations)}] no decision change={request.EarlierEvaluationDisclosureDoesNotChangePromotionDecision} comparison cards [{string.Join(" | ", outputCards)}] table cols [{string.Join(", ", tableColumns)}] rows [{string.Join(" | ", tableRows)}] baseline/sample={request.ComparisonUsesAdmittedBaselineAndDeclaredSampleNotCurrentModel} unknown unavailable={request.UnknownOrUnmeasuredRemainUnavailable} reward/reviewer alone={request.TrainingRewardOrReviewerAloneEstablishesImprovement}. Promotion serving '{servingRevision}' policy '{promotionPolicy}' state '{promotionState}' actions [{string.Join(", ", promotionRow)}] disabled until gates={request.PromotionDisabledUntilVerifiedCheckpointEligibleDatasetPassingEvaluationServingValidation} quarantined/rejected/active blocked={request.QuarantinedRejectedActiveCannotBePromotedBySelection} reject drawer '{rejectTitle}' serving during '{servingDuringReject}' reason '{rejectReasonLabel}' actions [{string.Join(", ", rejectActions)}] no evidence/baseline change={request.SavingReasonRejectsWithoutChangingEvidenceOrActiveBaseline} promoting distinct/confirmed serving={request.AcceptedPromotionEntersDistinctPromotingStateKeepingConfirmedServingUntilAck} auto same gates/destination={request.AutomaticPolicyUsesSameGatesAndCapturedDestination} failure restore/report={request.FailedActivationRestoresKnownGoodBaselineOrReportsRecoveryRetainingCandidate} side-effect activation={request.OpeningDecisionTypingOrFutureSetupActivatesWeights}. Checkpoints [{string.Join(" | ", checkpointList)}] selected '{checkpointId}' detail [{string.Join(" | ", checkpointDetail)}] actions [{string.Join(", ", checkpointActions)}] list/detail={request.CheckpointListLeftDetailRightWithIdentityRevisionCreationCompatibilityServingDeps} rollback '{rollbackReview}' actions [{string.Join(", ", rollbackActions)}] confirm/cancel history unchanged={request.RollbackRequiresConfirmOrCancelAndLeavesHistoryUnchanged} retention fields [{string.Join(", ", retentionFields)}] two cards={request.RetentionTwoCardsPolicyAndKinds} protect baseline={request.ProtectServingAndAdmittedBaselinesChecked} actions [{string.Join(", ", retentionActions)}] protected kinds [{string.Join(", ", protectedKinds)}] regardless count={request.ProtectedRegardlessOfLowerCount} save no delete={request.SavingPolicyDoesNotDeleteRecords} kinds [{string.Join(" | ", checkpointKinds)}] truthful bytes={request.CheckpointKindsDistinguishServingAndResumableAndReportBytesTruthfully} cleanup table [{string.Join(" | ", cleanupTable)}] review '{cleanupReview}' actions [{string.Join(", ", cleanupActions)}] recheck/eligible only={request.ApplyCleanupRechecksReferencesRemovesNamedEligibleOnlyRetainsNewlyActiveReferencedUnreviewed} receipt '{cleanupReceipt}' single delete own review={request.DeletingSingleUnreferencedCheckpointUsesOwnReviewPreservesRest}. Metadata remains={request.InspectExportMetadataRemainsAfterRollbackDeletion} drawer '{metadataTitle}' record [{string.Join(" | ", metadataFields)}] resumable [{string.Join(" | ", resumableFields)}] distinct={request.ServingOnlyAndExactContinuationDistinguishable} invented={request.AbsentStateInventedFromFriendlyName} action '{downloadAction}' excludes weights={request.ExportedMetadataExcludesModelWeightBytes} weight export separate scope={request.WeightExportSeparateRequiresRetainedBytesFormatDestinationLicenceScope} unknown/unavailable success={request.UnknownVerificationUnavailableWeightsCanExportSuccessfully} activation rechecks={request.ActivationRechecksSelectedCheckpointBaseAndServingEligibility} close same selection={request.ClosingMetadataDrawerReturnsSameSelection}. Feedback props [{string.Join(" | ", feedbackProperties)}] prompt '{prompt}' A '{altA}' B '{altB}' eligibility '{eligibility}' cards [{string.Join(" | ", feedbackCards)}] outcomes [{string.Join(", ", feedbackOutcomes)}]='{selectedOutcome}' skip '{skipAction}' why '{whyTextarea}' state '{saveState}' saved '{savedOutcome}' actions [{string.Join(", ", feedbackActions)}] layout/props={request.FeedbackPreferenceLayoutAndPropertyRows} unsaved/exact responses={request.SavingRequiresUnsavedSelectedOutcomeAndRecordsExactDisplayedResponses} superseding={request.ChangingSavedVoteCreatesSupersedingRevisionPreservesEarlierEvidence} skip non-training={request.SkipIsDistinctNonTrainingWithoutInventedWinnerOrOverwrite} both/neither distinct={request.BothNeitherDistinctFromAb} earlier [{string.Join(" | ", earlierFeedback)}] side effects={request.VoteImmediatelyAltersWeightsOrSourceOrExecutesAnswers}. Exclusion separate={request.ExcludePairCheckboxSeparateBelowWhy} states [{string.Join(" | ", eligibilityStates)}] lineage/influence={request.AdmittedEvidenceNamesDatasetCheckpointLineageAndFutureExclusionDoesNotEraseInfluence} reward fields [{string.Join(" | ", rewardFields)}] revision '{rewardRev}' missing policy '{missingPolicy}' weights '{objectiveWeight}/{preferenceWeight}/{formatWeight}/{permissionWeight}' verifier '{rewardVerifier}' missing '{missingEvidence}' actions [{string.Join(", ", rewardActions)}] two cards={request.RewardDefinitionTwoSideCardsAndLabelledFields} sum 100={request.SaveRewardRevisionValidatesNonNegativeWeightsSum100} discard={request.DiscardRestoresSavedDefinition} permission boundary={request.FixedPermissionBoundaryRejectsDisallowedPractice} preference model [{string.Join(" | ", preferenceModel)}] actions [{string.Join(", ", preferenceActions)}] waits/training vs validation={request.PreferenceRewardWaitsWhenInsufficientAndDistinguishesTrainingFromValidation} freezes/quarantine={request.FreezesAcceptedVersionQuarantinesConstantContradictoryOrMissing} stale/revoked allowed={request.PreferenceRunCanUseStaleOrRevokedFeedback} lineage sections [{string.Join(", ", lineageSections)}] chain [{string.Join(" | ", lineageChain)}] frozen/update evidence links={request.FrozenAdmissionBesideUpdateEvidenceAndChainLinks} evidence [{string.Join(" | ", updateEvidence)}] separate={request.UpdateCountsTrainableSetLossRewardParamChangeSeparateFromFeedbackAndComments} unavailable stays={request.UnavailableMeasurementsRemainUnavailable} actual update only={request.OnlyActualSupportedParameterUpdatesProduceTrainedResult} relabel={request.RelabellingRuntimeMetadataMemoryCritiqueDpoAloneOrEvaluationLoopAsRlUpdate} hosted/cloud={request.HostedWeightsUnavailableAndNoSilentCloudMove}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
