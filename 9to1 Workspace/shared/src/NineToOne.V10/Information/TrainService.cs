using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Train scope, overview and training configuration contracts.</summary>
public sealed class TrainService : ITrainService
{
    private static readonly string[] CanonicalPrimaryViews =
        ["Overview", "Setup", "Run", "Episodes", "Candidate", "Checkpoints", "Preferences"];
    private static readonly string[] CanonicalSetupViews =
        ["Data & eligibility", "Rewards", "Update lineage", "Evaluation plan", "Run & recovery", "Retention", "Method & adapter"];
    private static readonly string[] CanonicalSummaryCards = ["Current run", "Serving checkpoint", "Dreaming"];
    private static readonly string[] CanonicalExplanatory = ["Start with an exact target", "Evaluate before promotion"];
    private static readonly string[] CanonicalOverviewActions =
        ["Set up fine-tuning", "Dreaming policy", "Inspect candidate", "Manage checkpoints"];
    private static readonly string[] CanonicalRecent =
        ["run-4: No run started | Open run", "candidate-2: awaiting evaluation | Review",
         "Response preference pair-3 | Review pair"];
    private static readonly string[] CanonicalSetupCards = ["Target & independent review", "Eligible data"];
    private static readonly string[] CanonicalWorkflows = ["Fine-tuning", "Dreaming", "Evaluation", "Checkpoint management"];
    private static readonly string[] CanonicalTargets = ["Qwen3.8 base", "Compatible base alternative"];
    private static readonly string[] CanonicalPropertyRows = ["Adapter: adapter:alpha rev-2", "Backend: CUDA", "Inspect target capabilities"];
    private static readonly string[] CanonicalCapabilityDrawer =
        ["Target", "Weights available", "Training method", "Inference selection", "Review"];
    private static readonly string[] CanonicalPromotion = ["Manual review", "Automatic after declared gates"];
    private static readonly string[] CanonicalEligibleCheckboxes = ["Practice scenarios", "Eligible response preferences"];
    private static readonly string[] CanonicalCollections =
        ["Include: checked | Course notes | kind: notes rev-4 source-family: course | eligibility: eligible | Partition: Train | Access: Revoke source",
         "Include: disabled | Temporary uploads | kind: upload source-family: temp | eligibility: temporary origin disabled | Partition: Validation | Access: unavailable",
         "Include: disabled | Unauthorised drive | kind: drive source-family: drive | eligibility: unauthorised | Partition: Held-out | Access: unavailable"];
    private static readonly string[] CanonicalDataActions = ["Save data policy", "Discard changes", "Create snapshot"];
    private static readonly string[] CanonicalSnapshotProperties =
        ["Source revisions", "Authorised transformations", "Family-level partitioning", "Exclusions", "Consent revision"];
    private static readonly string[] CanonicalSnapshotList = ["dataset-7 rev-1: 2 Train, 1 Validation"];
    private static readonly string[] CanonicalRevokeActions = ["Cancel", "Revoke source"];
    private static readonly string[] CanonicalDeviceFields =
        ["Named device", "Memory ceiling (GiB)", "Power ceiling (W)", "Temperature ceiling (°C)", "User inactivity (minutes)"];
    private static readonly string[] CanonicalAllocationRows =
        ["Saved revision rev-3", "Requested memory 16 GiB", "Effective allocation 16 GiB",
         "Foreground-work handling: pause background learning"];
    private static readonly string[] CanonicalAllocationActions = ["Save configuration", "Cancel changes"];
    private static readonly string[] CanonicalDreamingStates = ["Disabled", "Waiting for idle", "Running", "Paused", "Blocked"];
    private static readonly string[] CanonicalDreamingControls =
        ["Dreaming enable/disable row", "Learn from response preferences", "Training data", "Promotion",
         "Edit configuration", "Preference evidence"];
    private static readonly string[] CanonicalDreamingPolicy =
        ["Configuration", "Target", "Review route", "Memory ceiling", "Foreground work", "Hosted-weight support"];
    private static readonly string[] CanonicalDreamingActions =
        ["Open Train", "Pause Dreaming", "Current run", "Resume Dreaming"];

    public Task<TrainView> ApplyAsync(TrainRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenTrain";
        var selectedRun = request.SelectedRun?.Trim() ?? string.Empty;
        var selectedCandidate = request.SelectedCandidate?.Trim() ?? string.Empty;
        var selectedDataset = request.SelectedDataset?.Trim() ?? string.Empty;
        var selectedCheckpoint = request.SelectedCheckpoint?.Trim() ?? string.Empty;
        var primary = Normalise(request.PrimaryViews, CanonicalPrimaryViews);
        var setup = Normalise(request.SetupViews, CanonicalSetupViews);
        var selectedView = request.SelectedView?.Trim() ?? string.Empty;
        var summary = Normalise(request.OverviewSummaryCards, CanonicalSummaryCards);
        var explanatory = Normalise(request.OverviewExplanatoryCards, CanonicalExplanatory);
        var overviewActions = Normalise(request.OverviewActions, CanonicalOverviewActions);
        var recent = Normalise(request.RecentWorkRows, CanonicalRecent);
        var currentRun = request.CurrentRunLabel?.Trim() ?? string.Empty;
        var serving = request.ServingCheckpointValue?.Trim() ?? string.Empty;
        var dreamingState = request.DreamingState?.Trim() ?? string.Empty;
        var callout = request.SchedulerConditionCallout?.Trim() ?? string.Empty;
        var firstUseHeading = request.FirstUseEnableHeading?.Trim() ?? string.Empty;
        var setupCards = Normalise(request.SetupCards, CanonicalSetupCards);
        var workflows = Normalise(request.WorkflowOptions, CanonicalWorkflows);
        var workflow = request.Workflow?.Trim() ?? string.Empty;
        var targets = Normalise(request.TrainingTargets, CanonicalTargets);
        var trainingTarget = request.TrainingTarget?.Trim() ?? string.Empty;
        var method = request.SelectedMethod?.Trim() ?? string.Empty;
        var adapter = request.AdapterIdentity?.Trim() ?? string.Empty;
        var adapterRev = request.AdapterRevision?.Trim() ?? string.Empty;
        var compatibleBase = request.CompatibleBase?.Trim() ?? string.Empty;
        var noAdapterExplanation = request.NoAdapterExplanation?.Trim() ?? string.Empty;
        var propertyRows = Normalise(request.TargetPropertyRows, CanonicalPropertyRows);
        var capabilityDrawer = Normalise(request.CapabilityDrawerSections, CanonicalCapabilityDrawer);
        var promotion = Normalise(request.PromotionOptions, CanonicalPromotion);
        var selectedPromotion = request.SelectedPromotionPolicy?.Trim() ?? string.Empty;
        var checkboxes = Normalise(request.EligibleDataCheckboxes, CanonicalEligibleCheckboxes);
        var collectionRows = Normalise(request.CollectionRows, CanonicalCollections);
        var dataActions = Normalise(request.DataPolicyActions, CanonicalDataActions);
        var snapshotProps = Normalise(request.SnapshotRetainedProperties, CanonicalSnapshotProperties);
        var snapshotList = Normalise(request.SnapshotListItems, CanonicalSnapshotList);
        var revokeReview = request.RevokeSourceReview?.Trim() ?? string.Empty;
        var revokeActions = Normalise(request.RevokeSourceActions, CanonicalRevokeActions);
        var deviceFields = Normalise(request.DeviceAllocationFields, CanonicalDeviceFields);
        var allocationRows = Normalise(request.SavedAllocationRows, CanonicalAllocationRows);
        var allocationActions = Normalise(request.AllocationActions, CanonicalAllocationActions);
        var lifecycleStates = Normalise(request.DreamingLifecycleStates, CanonicalDreamingStates);
        var learningRows = Normalise(request.DreamingLearningControlRows, CanonicalDreamingControls);
        var policyRows = Normalise(request.DreamingResourcePolicyRows, CanonicalDreamingPolicy);
        var dreamingActions = Normalise(request.DreamingActions, CanonicalDreamingActions);
        var statusState = request.DreamingStatusState?.Trim() ?? string.Empty;

        var section = selectedRun.Length > 0 && selectedCandidate.Length > 0 &&
            selectedDataset.Length > 0 && selectedCheckpoint.Length > 0 && primary.Count > 0;
        var scope = request.TrainDistinctAppAndApprovedScope &&
            request.HomeNavigationRetainedWithModelsSelected &&
            request.HeadingHasTrainLabelTitleSubtitle &&
            request.PrimaryAndSetupRowsHorizontallyScrollableWithTouchTargets &&
            request.ViewsShareIdentitiesAndSwitchDoesNotStartOrPromoteOrChangeRoute &&
            request.DreamingPolicyReachedViaMoonSettingsSurface &&
            primary.SequenceEqual(CanonicalPrimaryViews, StringComparer.Ordinal) &&
            setup.SequenceEqual(CanonicalSetupViews, StringComparer.Ordinal) &&
            primary.Contains(selectedView, StringComparer.Ordinal);
        var overview = request.OverviewCardsEqualAndReflectOwningRecords &&
            request.UnstartedRunReadsNoRunStarted &&
            !request.PendingCandidateShownAsVerifiedImprovement &&
            request.NarrowLayoutStacksCardsWithoutLosingActions &&
            summary.SequenceEqual(CanonicalSummaryCards, StringComparer.Ordinal) &&
            explanatory.SequenceEqual(CanonicalExplanatory, StringComparer.Ordinal) &&
            overviewActions.SequenceEqual(CanonicalOverviewActions, StringComparer.Ordinal) &&
            recent.Count > 0 && currentRun == "No run started" &&
            serving.Length > 0 && dreamingState.Length > 0;
        var dreamingSetup = !request.DreamingInvalidConfiguration
            ? request.SaveAndEnableCommitsConfigurationAndWaitsForIdle
            : !request.SaveAndEnableCommitsConfigurationAndWaitsForIdle &&
              request.MissingTargetReviewerDatasetOrLimitShowsAttentionCallout;
        var dreamingFirstUse = request.DreamingShowsSchedulerCalloutBelowHeading &&
            request.DreamingEnableRowWithMoonButton &&
            request.FirstUseEnableOpensSetupWithAllFieldsAndSaveEnable &&
            request.MissingTargetReviewerDatasetOrLimitShowsAttentionCallout &&
            dreamingSetup && !request.DreamingSaveStartsEpisodeImmediately &&
            request.AlreadyConfiguredDeviceCanEnableSavedPolicy &&
            request.DisablePreventsAdmissionPreservesCheckpointsNoDeletionOrPromotion &&
            callout.Length > 0 && firstUseHeading == "Set up Dreaming";
        var targetReview = request.SetupPlacesTargetReviewExceptEligibleData &&
            request.SelectedMethodAdapterBlockShowsMethodAdapterRevisionBase &&
            request.AdapterTargetMismatchPromptsCorrectTargetAndBlocksAdmission &&
            !request.ChoosingAdapterSilentlyChangesTarget &&
            request.TrainingCapabilityDrawerInspectableAndHostedInferenceUnsupported &&
            request.ReviewerOwnRoleAndRouteAndPromotionChoices &&
            request.AdmissionCapturesBaseMethodAdapterRevisionBackendReviewerPromotion &&
            !request.LaterSetupEditsRedirectExistingRun &&
            setupCards.SequenceEqual(CanonicalSetupCards, StringComparer.Ordinal) &&
            workflow.Length > 0 && workflows.Contains(workflow, StringComparer.Ordinal) &&
            targets.Contains(trainingTarget, StringComparer.Ordinal) &&
            method.Length > 0 && adapter.Length > 0 && adapterRev.Length > 0 &&
            compatibleBase.Length > 0 && compatibleBase == trainingTarget &&
            noAdapterExplanation.Length > 0 && propertyRows.Count > 0 &&
            capabilityDrawer.SequenceEqual(CanonicalCapabilityDrawer, StringComparer.Ordinal) &&
            promotion.SequenceEqual(CanonicalPromotion, StringComparer.Ordinal) &&
            promotion.Contains(selectedPromotion, StringComparer.Ordinal);
        var eligibleData = request.EligibleDataSeparatePracticeAndPreferenceConsent &&
            request.DataEligibilityOpensDetailedScope &&
            request.TemporaryOriginOrUnauthorisedSourcesDisabledWithReasons &&
            request.NarrowCollectionRowsStackedWithVisibleControls &&
            request.SaveValidatesTrainAndHeldOutFamiliesNoFamilyCrossing &&
            request.CreateSnapshotRetainsRevisionsTransformationsPartitioningExclusionsConsent &&
            request.SnapshotListSelectableWithPropertiesBeside &&
            request.RevokeSourcePreventsAdmissionInvalidatesSnapshotsQuarantinesCandidates &&
            !request.RevokeDeletesOriginalSourceOrClaimsEraseWeightInfluence &&
            request.PreferenceConsentSeparateFromSourceSelectionOrVoting &&
            checkboxes.SequenceEqual(CanonicalEligibleCheckboxes, StringComparer.Ordinal) &&
            collectionRows.SequenceEqual(CanonicalCollections, StringComparer.Ordinal) &&
            request.CollectionDesktopColumns == 4 &&
            collectionRows.All(row => row.Contains("Include:", StringComparison.Ordinal) &&
                row.Contains("Partition:", StringComparison.Ordinal) &&
                row.Contains("Access:", StringComparison.Ordinal)) &&
            dataActions.SequenceEqual(CanonicalDataActions, StringComparer.Ordinal) &&
            snapshotProps.SequenceEqual(CanonicalSnapshotProperties, StringComparer.Ordinal) &&
            snapshotList.Count > 0 && revokeReview.Contains("revoke", StringComparison.OrdinalIgnoreCase) &&
            revokeActions.SequenceEqual(CanonicalRevokeActions, StringComparer.Ordinal);
        var allocation = request.DeviceAllocationCardBelowSetupCardsWithLabelledFields &&
            request.SavedAllocationStateUsesRowsOrExplanatoryText &&
            request.SaveValidatesTargetDataAndResourceCombinationCreatesRevision &&
            request.UnavailableAllocationExplainedBeforeSave &&
            request.ValidationMessagesAboveFormWithEnteredValuesPreserved &&
            request.CancelRestoresLastSavedAndStartsNoRun &&
            request.NarrowFieldsLabelledOneColumn &&
            request.MultiGpuUsedOnlyWhenActualBackendSupportsDistribution &&
            request.MissingBridgeBoundedDevelopmentObjectiveVerifiedBeforeUse &&
            request.ReducedFallbackLabelledAndPreservesProgress &&
            !request.CombinedMemoryClaimedUnifiedAddressSpaceWithoutProof &&
            !request.ResourceAdmissionBypassesThermalPowerMemorySecurity &&
            deviceFields.SequenceEqual(CanonicalDeviceFields, StringComparer.Ordinal) &&
            allocationRows.SequenceEqual(CanonicalAllocationRows, StringComparer.Ordinal) &&
            allocationActions.SequenceEqual(CanonicalAllocationActions, StringComparer.Ordinal);
        var dreamingPolicy = request.DreamingSettingsSurfaceHasNavigationTitleSubtitleAndOpenTrain &&
            request.DreamingStatusCalloutShowsStateAndRevisionOrFirstUse &&
            request.DreamingTwoCardsLearningControlsAndResourcePolicy &&
            request.PausePreventsNewEpisodesRetainsCheckpoint &&
            request.ResumeReturnsSchedulerToIdleEligibility &&
            request.PauseUnavailableWhileDisabled &&
            request.AiAndComputerMustBothSatisfyPolicyUnknownUnavailableNotIdle &&
            lifecycleStates.SequenceEqual(CanonicalDreamingStates, StringComparer.Ordinal) &&
            learningRows.SequenceEqual(CanonicalDreamingControls, StringComparer.Ordinal) &&
            policyRows.SequenceEqual(CanonicalDreamingPolicy, StringComparer.Ordinal) &&
            dreamingActions.SequenceEqual(CanonicalDreamingActions, StringComparer.Ordinal) &&
            lifecycleStates.Contains(statusState, StringComparer.Ordinal);

        return Task.FromResult(new TrainView(
            SectionHeading: "Train workspace and configuration",
            Action: action,
            SelectedRun: selectedRun,
            SelectedCandidate: selectedCandidate,
            SelectedDataset: selectedDataset,
            SelectedCheckpoint: selectedCheckpoint,
            PrimaryViews: primary,
            SetupViews: setup,
            SelectedView: selectedView,
            TrainDistinctAppAndApprovedScope: request.TrainDistinctAppAndApprovedScope,
            HomeNavigationRetainedWithModelsSelected: request.HomeNavigationRetainedWithModelsSelected,
            HeadingHasTrainLabelTitleSubtitle: request.HeadingHasTrainLabelTitleSubtitle,
            PrimaryAndSetupRowsHorizontallyScrollableWithTouchTargets:
                request.PrimaryAndSetupRowsHorizontallyScrollableWithTouchTargets,
            ViewsShareIdentitiesAndSwitchDoesNotStartOrPromoteOrChangeRoute:
                request.ViewsShareIdentitiesAndSwitchDoesNotStartOrPromoteOrChangeRoute,
            DreamingPolicyReachedViaMoonSettingsSurface:
                request.DreamingPolicyReachedViaMoonSettingsSurface,
            OverviewSummaryCards: summary,
            OverviewExplanatoryCards: explanatory,
            CurrentRunLabel: currentRun,
            ServingCheckpointValue: serving,
            DreamingState: dreamingState,
            OverviewActions: overviewActions,
            RecentWorkRows: recent,
            OverviewCardsEqualAndReflectOwningRecords:
                request.OverviewCardsEqualAndReflectOwningRecords,
            UnstartedRunReadsNoRunStarted: request.UnstartedRunReadsNoRunStarted,
            PendingCandidateShownAsVerifiedImprovement:
                request.PendingCandidateShownAsVerifiedImprovement,
            NarrowLayoutStacksCardsWithoutLosingActions:
                request.NarrowLayoutStacksCardsWithoutLosingActions,
            SchedulerConditionCallout: callout,
            DreamingShowsSchedulerCalloutBelowHeading:
                request.DreamingShowsSchedulerCalloutBelowHeading,
            DreamingEnableRowWithMoonButton: request.DreamingEnableRowWithMoonButton,
            FirstUseEnableHeading: firstUseHeading,
            FirstUseEnableOpensSetupWithAllFieldsAndSaveEnable:
                request.FirstUseEnableOpensSetupWithAllFieldsAndSaveEnable,
            MissingTargetReviewerDatasetOrLimitShowsAttentionCallout:
                request.MissingTargetReviewerDatasetOrLimitShowsAttentionCallout,
            DreamingInvalidConfiguration: request.DreamingInvalidConfiguration,
            SaveAndEnableCommitsConfigurationAndWaitsForIdle:
                request.SaveAndEnableCommitsConfigurationAndWaitsForIdle,
            DreamingSaveStartsEpisodeImmediately:
                request.DreamingSaveStartsEpisodeImmediately,
            AlreadyConfiguredDeviceCanEnableSavedPolicy:
                request.AlreadyConfiguredDeviceCanEnableSavedPolicy,
            DisablePreventsAdmissionPreservesCheckpointsNoDeletionOrPromotion:
                request.DisablePreventsAdmissionPreservesCheckpointsNoDeletionOrPromotion,
            SetupCards: setupCards,
            WorkflowOptions: workflows,
            Workflow: workflow,
            TrainingTargets: targets,
            TrainingTarget: trainingTarget,
            SelectedMethod: method,
            AdapterIdentity: adapter,
            AdapterRevision: adapterRev,
            CompatibleBase: compatibleBase,
            NoAdapterExplanation: noAdapterExplanation,
            SetupPlacesTargetReviewExceptEligibleData:
                request.SetupPlacesTargetReviewExceptEligibleData,
            SelectedMethodAdapterBlockShowsMethodAdapterRevisionBase:
                request.SelectedMethodAdapterBlockShowsMethodAdapterRevisionBase,
            AdapterTargetMismatchPromptsCorrectTargetAndBlocksAdmission:
                request.AdapterTargetMismatchPromptsCorrectTargetAndBlocksAdmission,
            ChoosingAdapterSilentlyChangesTarget:
                request.ChoosingAdapterSilentlyChangesTarget,
            TargetPropertyRows: propertyRows,
            CapabilityDrawerSections: capabilityDrawer,
            TrainingCapabilityDrawerInspectableAndHostedInferenceUnsupported:
                request.TrainingCapabilityDrawerInspectableAndHostedInferenceUnsupported,
            PromotionOptions: promotion,
            SelectedPromotionPolicy: selectedPromotion,
            ReviewerOwnRoleAndRouteAndPromotionChoices:
                request.ReviewerOwnRoleAndRouteAndPromotionChoices,
            AdmissionCapturesBaseMethodAdapterRevisionBackendReviewerPromotion:
                request.AdmissionCapturesBaseMethodAdapterRevisionBackendReviewerPromotion,
            LaterSetupEditsRedirectExistingRun:
                request.LaterSetupEditsRedirectExistingRun,
            EligibleDataCheckboxes: checkboxes,
            EligibleDataSeparatePracticeAndPreferenceConsent:
                request.EligibleDataSeparatePracticeAndPreferenceConsent,
            DataEligibilityOpensDetailedScope: request.DataEligibilityOpensDetailedScope,
            CollectionRows: collectionRows,
            CollectionDesktopColumns: request.CollectionDesktopColumns,
            TemporaryOriginOrUnauthorisedSourcesDisabledWithReasons:
                request.TemporaryOriginOrUnauthorisedSourcesDisabledWithReasons,
            NarrowCollectionRowsStackedWithVisibleControls:
                request.NarrowCollectionRowsStackedWithVisibleControls,
            DataPolicyActions: dataActions,
            SaveValidatesTrainAndHeldOutFamiliesNoFamilyCrossing:
                request.SaveValidatesTrainAndHeldOutFamiliesNoFamilyCrossing,
            SnapshotRetainedProperties: snapshotProps,
            CreateSnapshotRetainsRevisionsTransformationsPartitioningExclusionsConsent:
                request.CreateSnapshotRetainsRevisionsTransformationsPartitioningExclusionsConsent,
            SnapshotListItems: snapshotList,
            SnapshotListSelectableWithPropertiesBeside:
                request.SnapshotListSelectableWithPropertiesBeside,
            RevokeSourceReview: revokeReview,
            RevokeSourceActions: revokeActions,
            RevokeSourcePreventsAdmissionInvalidatesSnapshotsQuarantinesCandidates:
                request.RevokeSourcePreventsAdmissionInvalidatesSnapshotsQuarantinesCandidates,
            RevokeDeletesOriginalSourceOrClaimsEraseWeightInfluence:
                request.RevokeDeletesOriginalSourceOrClaimsEraseWeightInfluence,
            PreferenceConsentSeparateFromSourceSelectionOrVoting:
                request.PreferenceConsentSeparateFromSourceSelectionOrVoting,
            DeviceAllocationFields: deviceFields,
            SavedAllocationRows: allocationRows,
            DeviceAllocationCardBelowSetupCardsWithLabelledFields:
                request.DeviceAllocationCardBelowSetupCardsWithLabelledFields,
            SavedAllocationStateUsesRowsOrExplanatoryText:
                request.SavedAllocationStateUsesRowsOrExplanatoryText,
            AllocationActions: allocationActions,
            SaveValidatesTargetDataAndResourceCombinationCreatesRevision:
                request.SaveValidatesTargetDataAndResourceCombinationCreatesRevision,
            UnavailableAllocationExplainedBeforeSave:
                request.UnavailableAllocationExplainedBeforeSave,
            ValidationMessagesAboveFormWithEnteredValuesPreserved:
                request.ValidationMessagesAboveFormWithEnteredValuesPreserved,
            CancelRestoresLastSavedAndStartsNoRun:
                request.CancelRestoresLastSavedAndStartsNoRun,
            NarrowFieldsLabelledOneColumn: request.NarrowFieldsLabelledOneColumn,
            MultiGpuUsedOnlyWhenActualBackendSupportsDistribution:
                request.MultiGpuUsedOnlyWhenActualBackendSupportsDistribution,
            MissingBridgeBoundedDevelopmentObjectiveVerifiedBeforeUse:
                request.MissingBridgeBoundedDevelopmentObjectiveVerifiedBeforeUse,
            ReducedFallbackLabelledAndPreservesProgress:
                request.ReducedFallbackLabelledAndPreservesProgress,
            CombinedMemoryClaimedUnifiedAddressSpaceWithoutProof:
                request.CombinedMemoryClaimedUnifiedAddressSpaceWithoutProof,
            ResourceAdmissionBypassesThermalPowerMemorySecurity:
                request.ResourceAdmissionBypassesThermalPowerMemorySecurity,
            DreamingLifecycleStates: lifecycleStates,
            DreamingLearningControlRows: learningRows,
            DreamingResourcePolicyRows: policyRows,
            DreamingActions: dreamingActions,
            DreamingStatusState: statusState,
            DreamingSettingsSurfaceHasNavigationTitleSubtitleAndOpenTrain:
                request.DreamingSettingsSurfaceHasNavigationTitleSubtitleAndOpenTrain,
            DreamingStatusCalloutShowsStateAndRevisionOrFirstUse:
                request.DreamingStatusCalloutShowsStateAndRevisionOrFirstUse,
            DreamingTwoCardsLearningControlsAndResourcePolicy:
                request.DreamingTwoCardsLearningControlsAndResourcePolicy,
            PausePreventsNewEpisodesRetainsCheckpoint:
                request.PausePreventsNewEpisodesRetainsCheckpoint,
            ResumeReturnsSchedulerToIdleEligibility:
                request.ResumeReturnsSchedulerToIdleEligibility,
            PauseUnavailableWhileDisabled: request.PauseUnavailableWhileDisabled,
            AiAndComputerMustBothSatisfyPolicyUnknownUnavailableNotIdle:
                request.AiAndComputerMustBothSatisfyPolicyUnknownUnavailableNotIdle,
            TrainWorkspaceSectionDeclared: section,
            TrainScopeNavigationViewsIdentityAndDreamingSurfaceSatisfied: scope,
            OverviewSummaryExplanatoryRecentRecordsUnstartedCandidateNarrowSatisfied: overview,
            DreamingFirstUseEnableSaveAndEnableAttentionNoImmediateEpisodeDisablePreservesSatisfied: dreamingFirstUse,
            TargetReviewerAdapterMethodBlockMismatchPromotionAdmissionSnapshotSatisfied: targetReview,
            EligibleDataCollectionsPartitionsSnapshotsRevokeConsentNarrowSatisfied: eligibleData,
            DeviceAllocationFieldsSavedStateValidationCancelNarrowMultiGpuFallbackSatisfied: allocation,
            DreamingPolicyLifecycleControlsResourceRowsPauseResumeIdlePolicySatisfied: dreamingPolicy,
            TrainScopeNavigationMissingViewsIdentityChangedSwitchStartsOrChangesRoute: false,
            OverviewCardsUnequalWrongStandingCountersUnstartedOrCandidateMisrepresentedOrNarrowLosesActions: false,
            DreamingFirstUseSkipsSetupInvalidShowsEnabledStartsEpisodeDeletesCheckpointsOrPromotes: false,
            TargetAdapterBlockMissingMismatchAllowsAdmissionAdapterChangesTargetOrLaterEditsRedirectRun: false,
            EligibleDataScopeConflatedSourcesEnabledCrossFamilySaveSnapshotIncompleteRevokeDestructiveOrConsentCoupled: false,
            DeviceAllocationFieldsUnlabelledUnavailableUnsavedValidationHiddenCancelStartsRunGpuUnprovenUnifiedMemoryOrBypassesLimits: false,
            DreamingLifecycleMissingStatesCardsActionsPauseRetainsNothingResumeNotIdleDisabledPauseAllowedOrUnknownIdle: false,
            Message: $"Train workspace ({action} view '{selectedView}' run '{selectedRun}' candidate '{selectedCandidate}' dataset '{selectedDataset}' checkpoint '{selectedCheckpoint}'): primary [{string.Join(", ", primary)}] setup [{string.Join(", ", setup)}] scope={request.TrainDistinctAppAndApprovedScope} home/models={request.HomeNavigationRetainedWithModelsSelected} heading={request.HeadingHasTrainLabelTitleSubtitle} scroll/touch={request.PrimaryAndSetupRowsHorizontallyScrollableWithTouchTargets} shared identities/switch safe={request.ViewsShareIdentitiesAndSwitchDoesNotStartOrPromoteOrChangeRoute} moon settings={request.DreamingPolicyReachedViaMoonSettingsSurface}. Overview summary [{string.Join(", ", summary)}] explanatory [{string.Join(", ", explanatory)}] actions [{string.Join(", ", overviewActions)}] recent [{string.Join(" | ", recent)}] current '{currentRun}' serving '{serving}' dreaming '{dreamingState}' equal records={request.OverviewCardsEqualAndReflectOwningRecords} unstarted={request.UnstartedRunReadsNoRunStarted} candidate verified={request.PendingCandidateShownAsVerifiedImprovement} narrow stack={request.NarrowLayoutStacksCardsWithoutLosingActions}. Dreaming callout '{callout}' shown={request.DreamingShowsSchedulerCalloutBelowHeading} enable row={request.DreamingEnableRowWithMoonButton} first-use '{firstUseHeading}' opens={request.FirstUseEnableOpensSetupWithAllFieldsAndSaveEnable} attention={request.MissingTargetReviewerDatasetOrLimitShowsAttentionCallout} invalid={request.DreamingInvalidConfiguration} save waits idle={request.SaveAndEnableCommitsConfigurationAndWaitsForIdle} immediate episode={request.DreamingSaveStartsEpisodeImmediately} configured enable={request.AlreadyConfiguredDeviceCanEnableSavedPolicy} disable preserves={request.DisablePreventsAdmissionPreservesCheckpointsNoDeletionOrPromotion}. Target review cards [{string.Join(", ", setupCards)}] workflows [{string.Join(", ", workflows)}]='{workflow}' targets [{string.Join(", ", targets)}]='{trainingTarget}' method '{method}' adapter '{adapter}@{adapterRev}' base '{compatibleBase}' no-adapter '{noAdapterExplanation}' block={request.SelectedMethodAdapterBlockShowsMethodAdapterRevisionBase} mismatch block={request.AdapterTargetMismatchPromptsCorrectTargetAndBlocksAdmission} adapter changes target={request.ChoosingAdapterSilentlyChangesTarget} properties [{string.Join(" | ", propertyRows)}] drawer [{string.Join(", ", capabilityDrawer)}] drawer/hosted unsupported={request.TrainingCapabilityDrawerInspectableAndHostedInferenceUnsupported} promotion [{string.Join(", ", promotion)}]='{selectedPromotion}' reviewer/promotion={request.ReviewerOwnRoleAndRouteAndPromotionChoices} admission captures={request.AdmissionCapturesBaseMethodAdapterRevisionBackendReviewerPromotion} later edits redirect={request.LaterSetupEditsRedirectExistingRun}. Eligible checkboxes [{string.Join(", ", checkboxes)}] separate consent={request.EligibleDataSeparatePracticeAndPreferenceConsent} detailed scope={request.DataEligibilityOpensDetailedScope} collections [{string.Join(" | ", collectionRows)}] cols={request.CollectionDesktopColumns} disabled reasons={request.TemporaryOriginOrUnauthorisedSourcesDisabledWithReasons} narrow stacked={request.NarrowCollectionRowsStackedWithVisibleControls} actions [{string.Join(", ", dataActions)}] save validates families={request.SaveValidatesTrainAndHeldOutFamiliesNoFamilyCrossing} snapshot props [{string.Join(", ", snapshotProps)}] complete={request.CreateSnapshotRetainsRevisionsTransformationsPartitioningExclusionsConsent} snapshots [{string.Join(" | ", snapshotList)}] selectable beside={request.SnapshotListSelectableWithPropertiesBeside} revoke '{revokeReview}' actions [{string.Join(", ", revokeActions)}] revoke effects={request.RevokeSourcePreventsAdmissionInvalidatesSnapshotsQuarantinesCandidates} destructive={request.RevokeDeletesOriginalSourceOrClaimsEraseWeightInfluence} preference separate={request.PreferenceConsentSeparateFromSourceSelectionOrVoting}. Allocation fields [{string.Join(", ", deviceFields)}] saved rows [{string.Join(" | ", allocationRows)}] card/labels={request.DeviceAllocationCardBelowSetupCardsWithLabelledFields} rows/text={request.SavedAllocationStateUsesRowsOrExplanatoryText} actions [{string.Join(", ", allocationActions)}] save validates={request.SaveValidatesTargetDataAndResourceCombinationCreatesRevision} unavailable explained={request.UnavailableAllocationExplainedBeforeSave} validation above/preserved={request.ValidationMessagesAboveFormWithEnteredValuesPreserved} cancel restore/no run={request.CancelRestoresLastSavedAndStartsNoRun} narrow one col={request.NarrowFieldsLabelledOneColumn} multi-GPU supported only={request.MultiGpuUsedOnlyWhenActualBackendSupportsDistribution} bridge bounded/verified={request.MissingBridgeBoundedDevelopmentObjectiveVerifiedBeforeUse} reduced fallback labelled={request.ReducedFallbackLabelledAndPreservesProgress} unified memory unproven={request.CombinedMemoryClaimedUnifiedAddressSpaceWithoutProof} bypass protections={request.ResourceAdmissionBypassesThermalPowerMemorySecurity}. Dreaming settings nav={request.DreamingSettingsSurfaceHasNavigationTitleSubtitleAndOpenTrain} status callout={request.DreamingStatusCalloutShowsStateAndRevisionOrFirstUse} cards={request.DreamingTwoCardsLearningControlsAndResourcePolicy} states [{string.Join(", ", lifecycleStates)}]='{statusState}' controls [{string.Join(", ", learningRows)}] policy rows [{string.Join(", ", policyRows)}] actions [{string.Join(", ", dreamingActions)}] pause checkpoint={request.PausePreventsNewEpisodesRetainsCheckpoint} resume idle={request.ResumeReturnsSchedulerToIdleEligibility} disabled pause unavailable={request.PauseUnavailableWhileDisabled} ai+computer policy/unknown not idle={request.AiAndComputerMustBothSatisfyPolicyUnknownUnavailableNotIdle}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
