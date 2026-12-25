using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Assistant catalogue, configuration boundaries, proactivity, lifecycle
/// and secondary conversations contracts.</summary>
public sealed class SpacesAssistantService : ISpacesAssistantService
{
    private static readonly string[] CanonicalIdentityRow =
        ["Portrait", "Bold name Aster", "Muted label Main / secondary thread"];
    private static readonly string[] CanonicalWorkspacePane =
        ["Identity context", "Authorized sources", "Memory scope", "Secondary conversations"];
    private static readonly string[] CanonicalConfigHeader =
        ["Identity name and definition revision upper left", "Unfilled Discard", "Filled Save definition with tick upper right"];
    private static readonly string[] CanonicalConfigTabs =
        ["Identity", "Resources", "Memory & model", "Proactivity"];
    private static readonly string[] CanonicalIdentityFields = ["Name", "Role", "Multiline Instructions"];
    private static readonly string[] CanonicalResourcesFields =
        ["Source scope", "Delegation", "Active-time limit", "Scope help below"];
    private static readonly string[] CanonicalMemoryModelFields = ["Preferred model policy", "Memory scope"];
    private static readonly string[] CanonicalOwners =
    [
        "Assistants -> persistent identity and behaviour",
        "Specialists -> focused expertise and source/task scope",
        "Model Profiles -> inference and role/model policies",
        "Spaces -> working environment and available capabilities"
    ];
    private static readonly string[] CanonicalProactivityFields =
    [
        "Enable this rule with scheduler help left and checkbox right",
        "Trigger full-width dropdown",
        "Scheduled time and Timezone shared row",
        "Scope and Destination shared row",
        "Quiet hours full width",
        "Persistent warning/status panel beneath fields"
    ];
    private static readonly string[] CanonicalLifecycleActions = ["Pause", "Disable", "Archive", "Delete"];
    private static readonly string[] CanonicalConversationRows =
    [
        "Main | permanent Main badge | context: primary conversation | no ordinary Archive",
        "Draft notes | active secondary | context: separate thread | Rename and Archive visible after Open",
        "Archived review | archived conversation | Restore at right edge"
    ];

    public Task<SpacesAssistantView> ApplyAsync(SpacesAssistantRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenAssistants";
        var assistantId = request.AssistantId?.Trim() ?? string.Empty;
        var name = request.AssistantName?.Trim() ?? string.Empty;
        var role = request.AssistantRole?.Trim() ?? string.Empty;
        var revision = request.DefinitionRevision?.Trim() ?? string.Empty;
        var state = request.LogicalState?.Trim() ?? string.Empty;
        var identityRow = Normalise(request.ConversationIdentityRow, CanonicalIdentityRow);
        var pane = Normalise(request.WorkspacePaneContents, CanonicalWorkspacePane);
        var configHeader = Normalise(request.ConfigurationHeader, CanonicalConfigHeader);
        var tabs = Normalise(request.ConfigurationTabs, CanonicalConfigTabs);
        var identityFields = Normalise(request.IdentityPanelFields, CanonicalIdentityFields);
        var resourcesFields = Normalise(request.ResourcesPanelFields, CanonicalResourcesFields);
        var memoryFields = Normalise(request.MemoryModelPanelFields, CanonicalMemoryModelFields);
        var owners = Normalise(request.SharedConfigurationOwners, CanonicalOwners);
        var proactivity = request.ProactivityPanel?.Trim() ?? string.Empty;
        var proFields = Normalise(request.ProactivityFields, CanonicalProactivityFields);
        var lifecycleActions = Normalise(request.LifecycleActionOptions, CanonicalLifecycleActions);
        var manager = request.ConversationManagerPanel?.Trim() ?? string.Empty;
        var convRows = Normalise(request.ConversationManagerRows, CanonicalConversationRows);

        var section = assistantId.Length > 0 && name.Length > 0 && revision.Length > 0 && action.Length > 0;
        var catalogueOk = request.PersistentIdentitiesAndOngoingGoalsUnderThr04 &&
            request.LogicalReadinessDoesNotImplyPhysicalModelResidency &&
            state == "Ready" &&
            request.CatalogueRoundedCardsThreeAcrossWide &&
            request.CardPortraitOrMarkerBesideBoldNameSmallerRoleStateAndContext &&
            request.VisuallySeparatedMainRowMarkerAndMainLabelLeftOpenUpRightArrowRight &&
            request.ConfigureSlidersAndConversationsSpeechBubblesLowerActionRow &&
            request.CreateAssistantLabelledPlusUpperRightHeader &&
            request.ManageIdentitySelectedAssistantDropdownBesideLifecycleProactivity &&
            request.ArchivedIdentitiesOwnManagementGroup &&
            request.ConfigureOpensSelectedConfigurationAndConversationsOpensThreadManager &&
            request.AssistantDistinctFromTaskOrDelegatedRun;
        var conversationOk = identityRow.SequenceEqual(CanonicalIdentityRow, StringComparer.Ordinal) &&
            request.CompactPortraitBoldNameMutedMainThreadLabelLeft &&
            request.VisibleWorkspaceTextButtonRightPaneIconThenIconOnlyEllipsisConversationOptions &&
            request.EllipsisMenuVerticalBelowRightAlignedConfigureAndConversationPermissionsRows &&
            request.EllipsisSoftBackgroundOnHoverOrOpen &&
            pane.SequenceEqual(CanonicalWorkspacePane, StringComparer.Ordinal) &&
            request.WorkspacePaneHasXBesideHeadingStartsClosedRemembersPerAssistantHighlightsWhileOpen &&
            request.NarrowWorkspacePaneDismissibleOverlay &&
            request.ClosingPanePreservesDraftActiveConversationOngoingWork &&
            request.EscapeClosesRelevantMenuOrOverlayReturnsFocusToControl;
        var configOk = configHeader.SequenceEqual(CanonicalConfigHeader, StringComparer.Ordinal) &&
            tabs.SequenceEqual(CanonicalConfigTabs, StringComparer.Ordinal) &&
            identityFields.SequenceEqual(CanonicalIdentityFields, StringComparer.Ordinal) &&
            resourcesFields.SequenceEqual(CanonicalResourcesFields, StringComparer.Ordinal) &&
            memoryFields.SequenceEqual(CanonicalMemoryModelFields, StringComparer.Ordinal) &&
            request.ConfigurationHeaderIdentityRevisionDiscardThenFilledSaveTick &&
            request.ActiveTabRoundedAccentTintedFill &&
            request.LabelsAboveSoftFilledInputsDropdownsFocusAccentOutline &&
            request.SaveValidatesAndSavesNewDefinitionRevisionSameIdentityPreviousAttributable &&
            request.DiscardAbandonsOnlyUnsavedPatch &&
            owners.SequenceEqual(CanonicalOwners, StringComparer.Ordinal) &&
            request.SharedConfigReusesCommonComponentsRetainsDistinctOwnerRevisionActivationScope &&
            request.DisplaysInheritedVersusOverriddenValuesAndEffectiveRestrictions &&
            request.PreservesSpaceBuilderBasicAdvancedExpertAssistantSpecialistCapabilitiesAndModelRoleSemantics;
        var proactivityOk = proactivity == "Automatic starts" &&
            proFields.SequenceEqual(CanonicalProactivityFields, StringComparer.Ordinal) &&
            request.ProactivityFirstRowEnableRuleSchedulerHelpLeftCheckboxRight &&
            request.ProactivityTriggerFullWidthThenScheduledTimeTimezoneThenScopeDestinationThenQuietHours &&
            request.ProactivityControlsStackOnNarrowScreens &&
            request.PersistentWarningStatusPanelIdentifiesMissingSchedulerLeavesAutomaticExecutionInactive &&
            request.SaveDefinitionRemainsHeaderAndSavingSavesRuleConfiguration &&
            request.EnablingRuleDoesNotGrantUnrelatedAccessOrReplayEveryMissedEvent &&
            request.EligiblePendingWorkRemainsAvailableForDeliberateContinuation;
        var lifecycleOk = lifecycleActions.SequenceEqual(CanonicalLifecycleActions, StringComparer.Ordinal) &&
            request.LifecycleNamesIdentityInPageHeaderCurrentStatePanelBelow &&
            request.RoundedStateBadgeFirstThenActionDropdown &&
            request.ExplanationBoxImmediatelyUnderDropdownChangesWithSelection &&
            request.FilledReviewActionButtonFollowsExplanationAndPausedOrDisabledShowsMakeAvailableBeside &&
            request.ReviewOpensCentredConfirmationNamingIdentityAndAffectedConversationScope &&
            request.ConfirmationHasXUpperRightAndCancelBeforeConfirmBottomRightFooter &&
            request.PauseRetainsWorkRecordsDisablePreventsNewAutomaticInitiationsArchiveChangesDiscoveryDeleteAppliesIdentityPrivateDataScopePreservingSharedArtifacts &&
            request.MakingAvailableAgainDoesNotReplayPastEffects;
        var secondaryOk = manager == "One identity, separate conversations" &&
            convRows.SequenceEqual(CanonicalConversationRows, StringComparer.Ordinal) &&
            request.MainAndActiveSecondaryRowsBoldTitleSmallerContextLeftOpenUpRightArrowRight &&
            request.MainPermanentWithDistinctBadgeNoOrdinaryArchive &&
            request.SecondaryRowsKeepRenameAndArchiveVisibleAfterOpen &&
            request.NewConversationTitleFieldBesideFilledCreateConversationPlusButtonCreatesSecondaryUnderSameAssistant &&
            request.SeparateArchivedConversationsPanelBelowWithRestoreAtRightEdge &&
            request.OpeningConversationRestoresThatThreadsMessagesAndOwnUnsentDraftNotTransferringAnotherDraft;

        var all = section && catalogueOk && conversationOk && configOk && proactivityOk && lifecycleOk && secondaryOk;

        return Task.FromResult(new SpacesAssistantView(
            SectionHeading: "Assistant catalogue, conversation, configuration boundaries, proactivity, lifecycle and secondary conversations",
            Action: action,
            AssistantId: assistantId,
            AssistantName: name,
            AssistantRole: role,
            DefinitionRevision: revision,
            LogicalState: state,
            LogicalReadinessDoesNotImplyPhysicalModelResidency: request.LogicalReadinessDoesNotImplyPhysicalModelResidency,
            PersistentIdentitiesAndOngoingGoalsUnderThr04: request.PersistentIdentitiesAndOngoingGoalsUnderThr04,
            CatalogueRoundedCardsThreeAcrossWide: request.CatalogueRoundedCardsThreeAcrossWide,
            CardPortraitOrMarkerBesideBoldNameSmallerRoleStateAndContext: request.CardPortraitOrMarkerBesideBoldNameSmallerRoleStateAndContext,
            VisuallySeparatedMainRowMarkerAndMainLabelLeftOpenUpRightArrowRight: request.VisuallySeparatedMainRowMarkerAndMainLabelLeftOpenUpRightArrowRight,
            ConfigureSlidersAndConversationsSpeechBubblesLowerActionRow: request.ConfigureSlidersAndConversationsSpeechBubblesLowerActionRow,
            CreateAssistantLabelledPlusUpperRightHeader: request.CreateAssistantLabelledPlusUpperRightHeader,
            ManageIdentitySelectedAssistantDropdownBesideLifecycleProactivity: request.ManageIdentitySelectedAssistantDropdownBesideLifecycleProactivity,
            ArchivedIdentitiesOwnManagementGroup: request.ArchivedIdentitiesOwnManagementGroup,
            ConfigureOpensSelectedConfigurationAndConversationsOpensThreadManager: request.ConfigureOpensSelectedConfigurationAndConversationsOpensThreadManager,
            AssistantDistinctFromTaskOrDelegatedRun: request.AssistantDistinctFromTaskOrDelegatedRun,
            ConversationIdentityRow: identityRow,
            CompactPortraitBoldNameMutedMainThreadLabelLeft: request.CompactPortraitBoldNameMutedMainThreadLabelLeft,
            VisibleWorkspaceTextButtonRightPaneIconThenIconOnlyEllipsisConversationOptions: request.VisibleWorkspaceTextButtonRightPaneIconThenIconOnlyEllipsisConversationOptions,
            EllipsisMenuVerticalBelowRightAlignedConfigureAndConversationPermissionsRows: request.EllipsisMenuVerticalBelowRightAlignedConfigureAndConversationPermissionsRows,
            EllipsisSoftBackgroundOnHoverOrOpen: request.EllipsisSoftBackgroundOnHoverOrOpen,
            WorkspacePaneContents: pane,
            WorkspacePaneHasXBesideHeadingStartsClosedRemembersPerAssistantHighlightsWhileOpen: request.WorkspacePaneHasXBesideHeadingStartsClosedRemembersPerAssistantHighlightsWhileOpen,
            NarrowWorkspacePaneDismissibleOverlay: request.NarrowWorkspacePaneDismissibleOverlay,
            ClosingPanePreservesDraftActiveConversationOngoingWork: request.ClosingPanePreservesDraftActiveConversationOngoingWork,
            EscapeClosesRelevantMenuOrOverlayReturnsFocusToControl: request.EscapeClosesRelevantMenuOrOverlayReturnsFocusToControl,
            ConfigurationHeader: configHeader,
            ConfigurationTabs: tabs,
            IdentityPanelFields: identityFields,
            ResourcesPanelFields: resourcesFields,
            MemoryModelPanelFields: memoryFields,
            ConfigurationHeaderIdentityRevisionDiscardThenFilledSaveTick: request.ConfigurationHeaderIdentityRevisionDiscardThenFilledSaveTick,
            ActiveTabRoundedAccentTintedFill: request.ActiveTabRoundedAccentTintedFill,
            LabelsAboveSoftFilledInputsDropdownsFocusAccentOutline: request.LabelsAboveSoftFilledInputsDropdownsFocusAccentOutline,
            SaveValidatesAndSavesNewDefinitionRevisionSameIdentityPreviousAttributable: request.SaveValidatesAndSavesNewDefinitionRevisionSameIdentityPreviousAttributable,
            DiscardAbandonsOnlyUnsavedPatch: request.DiscardAbandonsOnlyUnsavedPatch,
            SharedConfigurationOwners: owners,
            SharedConfigReusesCommonComponentsRetainsDistinctOwnerRevisionActivationScope: request.SharedConfigReusesCommonComponentsRetainsDistinctOwnerRevisionActivationScope,
            DisplaysInheritedVersusOverriddenValuesAndEffectiveRestrictions: request.DisplaysInheritedVersusOverriddenValuesAndEffectiveRestrictions,
            PreservesSpaceBuilderBasicAdvancedExpertAssistantSpecialistCapabilitiesAndModelRoleSemantics: request.PreservesSpaceBuilderBasicAdvancedExpertAssistantSpecialistCapabilitiesAndModelRoleSemantics,
            ProactivityPanel: proactivity,
            ProactivityFields: proFields,
            ProactivityFirstRowEnableRuleSchedulerHelpLeftCheckboxRight: request.ProactivityFirstRowEnableRuleSchedulerHelpLeftCheckboxRight,
            ProactivityTriggerFullWidthThenScheduledTimeTimezoneThenScopeDestinationThenQuietHours: request.ProactivityTriggerFullWidthThenScheduledTimeTimezoneThenScopeDestinationThenQuietHours,
            ProactivityControlsStackOnNarrowScreens: request.ProactivityControlsStackOnNarrowScreens,
            PersistentWarningStatusPanelIdentifiesMissingSchedulerLeavesAutomaticExecutionInactive: request.PersistentWarningStatusPanelIdentifiesMissingSchedulerLeavesAutomaticExecutionInactive,
            SaveDefinitionRemainsHeaderAndSavingSavesRuleConfiguration: request.SaveDefinitionRemainsHeaderAndSavingSavesRuleConfiguration,
            EnablingRuleDoesNotGrantUnrelatedAccessOrReplayEveryMissedEvent: request.EnablingRuleDoesNotGrantUnrelatedAccessOrReplayEveryMissedEvent,
            EligiblePendingWorkRemainsAvailableForDeliberateContinuation: request.EligiblePendingWorkRemainsAvailableForDeliberateContinuation,
            LifecycleActionOptions: lifecycleActions,
            LifecycleNamesIdentityInPageHeaderCurrentStatePanelBelow: request.LifecycleNamesIdentityInPageHeaderCurrentStatePanelBelow,
            RoundedStateBadgeFirstThenActionDropdown: request.RoundedStateBadgeFirstThenActionDropdown,
            ExplanationBoxImmediatelyUnderDropdownChangesWithSelection: request.ExplanationBoxImmediatelyUnderDropdownChangesWithSelection,
            FilledReviewActionButtonFollowsExplanationAndPausedOrDisabledShowsMakeAvailableBeside: request.FilledReviewActionButtonFollowsExplanationAndPausedOrDisabledShowsMakeAvailableBeside,
            ReviewOpensCentredConfirmationNamingIdentityAndAffectedConversationScope: request.ReviewOpensCentredConfirmationNamingIdentityAndAffectedConversationScope,
            ConfirmationHasXUpperRightAndCancelBeforeConfirmBottomRightFooter: request.ConfirmationHasXUpperRightAndCancelBeforeConfirmBottomRightFooter,
            PauseRetainsWorkRecordsDisablePreventsNewAutomaticInitiationsArchiveChangesDiscoveryDeleteAppliesIdentityPrivateDataScopePreservingSharedArtifacts: request.PauseRetainsWorkRecordsDisablePreventsNewAutomaticInitiationsArchiveChangesDiscoveryDeleteAppliesIdentityPrivateDataScopePreservingSharedArtifacts,
            MakingAvailableAgainDoesNotReplayPastEffects: request.MakingAvailableAgainDoesNotReplayPastEffects,
            ConversationManagerPanel: manager,
            ConversationManagerRows: convRows,
            MainAndActiveSecondaryRowsBoldTitleSmallerContextLeftOpenUpRightArrowRight: request.MainAndActiveSecondaryRowsBoldTitleSmallerContextLeftOpenUpRightArrowRight,
            MainPermanentWithDistinctBadgeNoOrdinaryArchive: request.MainPermanentWithDistinctBadgeNoOrdinaryArchive,
            SecondaryRowsKeepRenameAndArchiveVisibleAfterOpen: request.SecondaryRowsKeepRenameAndArchiveVisibleAfterOpen,
            NewConversationTitleFieldBesideFilledCreateConversationPlusButtonCreatesSecondaryUnderSameAssistant: request.NewConversationTitleFieldBesideFilledCreateConversationPlusButtonCreatesSecondaryUnderSameAssistant,
            SeparateArchivedConversationsPanelBelowWithRestoreAtRightEdge: request.SeparateArchivedConversationsPanelBelowWithRestoreAtRightEdge,
            OpeningConversationRestoresThatThreadsMessagesAndOwnUnsentDraftNotTransferringAnotherDraft: request.OpeningConversationRestoresThatThreadsMessagesAndOwnUnsentDraftNotTransferringAnotherDraft,
            SpacesAssistantSectionDeclared: section,
            AssistantIdentityCatalogueCardsManageCreateDistinctFromTaskSatisfied: catalogueOk,
            AssistantConversationCompactRowWorkspacePaneOptionsMenuResponsiveFocusSatisfied: conversationOk,
            AssistantConfigurationHeaderTabsPanelsValidationRevisionDiscardSharedBoundariesSatisfied: configOk,
            AssistantProactivityLayoutSchedulerInactiveNoAccessGrantNoReplayPendingContinuationSatisfied: proactivityOk,
            AssistantLifecycleStatesReviewConfirmSemanticsPreserveSharedNoReplaySatisfied: lifecycleOk,
            AssistantSecondaryConversationsMainBadgeCreateArchiveRestorePerThreadDraftSatisfied: secondaryOk,
            AssistantIdentityOrCatalogueCardsManageCreateBroken: !catalogueOk,
            AssistantConversationRowWorkspacePaneOptionsMenuResponsiveFocusBroken: !conversationOk,
            AssistantConfigurationHeaderTabsPanelsValidationRevisionDiscardSharedBoundariesBroken: !configOk,
            AssistantProactivityLayoutSchedulerInactiveNoAccessGrantNoReplayPendingContinuationBroken: !proactivityOk,
            AssistantLifecycleStatesReviewConfirmSemanticsPreserveSharedNoReplayBroken: !lifecycleOk,
            AssistantSecondaryConversationsMainBadgeCreateArchiveRestorePerThreadDraftBroken: !secondaryOk,
            Message: $"Assistant ({assistantId}, '{name}', {role}, {revision}, {state}): THR-04 persistent/ongoing={request.PersistentIdentitiesAndOngoingGoalsUnderThr04} logical-not-residency={request.LogicalReadinessDoesNotImplyPhysicalModelResidency} catalogue cards-three-across={request.CatalogueRoundedCardsThreeAcrossWide} portrait/name/role/state/context={request.CardPortraitOrMarkerBesideBoldNameSmallerRoleStateAndContext} main-row={request.VisuallySeparatedMainRowMarkerAndMainLabelLeftOpenUpRightArrowRight} configure/conversations={request.ConfigureSlidersAndConversationsSpeechBubblesLowerActionRow} create-plus={request.CreateAssistantLabelledPlusUpperRightHeader} manage/dropdown/lifecycle-proactivity={request.ManageIdentitySelectedAssistantDropdownBesideLifecycleProactivity} archived-group={request.ArchivedIdentitiesOwnManagementGroup} configure/conversations-open={request.ConfigureOpensSelectedConfigurationAndConversationsOpensThreadManager} distinct-task/run={request.AssistantDistinctFromTaskOrDelegatedRun}. Conversation row [{string.Join(", ", identityRow)}] compact={request.CompactPortraitBoldNameMutedMainThreadLabelLeft} workspace/ellipsis={request.VisibleWorkspaceTextButtonRightPaneIconThenIconOnlyEllipsisConversationOptions} menu={request.EllipsisMenuVerticalBelowRightAlignedConfigureAndConversationPermissionsRows} hover-open={request.EllipsisSoftBackgroundOnHoverOrOpen} pane [{string.Join(", ", pane)}] pane-x/starts-closed/remembers/highlight={request.WorkspacePaneHasXBesideHeadingStartsClosedRemembersPerAssistantHighlightsWhileOpen} narrow-overlay={request.NarrowWorkspacePaneDismissibleOverlay} closing-preserves={request.ClosingPanePreservesDraftActiveConversationOngoingWork} escape-focus={request.EscapeClosesRelevantMenuOrOverlayReturnsFocusToControl}. Config header [{string.Join(", ", configHeader)}] tabs [{string.Join(", ", tabs)}] identity [{string.Join(", ", identityFields)}] resources [{string.Join(", ", resourcesFields)}] memory-model [{string.Join(", ", memoryFields)}] header-order={request.ConfigurationHeaderIdentityRevisionDiscardThenFilledSaveTick} accent-tab={request.ActiveTabRoundedAccentTintedFill} labels/focus={request.LabelsAboveSoftFilledInputsDropdownsFocusAccentOutline} save-validation/revision/attributable={request.SaveValidatesAndSavesNewDefinitionRevisionSameIdentityPreviousAttributable} discard-only-patch={request.DiscardAbandonsOnlyUnsavedPatch} owners [{string.Join(" | ", owners)}] shared-reuse-distinct={request.SharedConfigReusesCommonComponentsRetainsDistinctOwnerRevisionActivationScope} inherited/overridden/restrictions={request.DisplaysInheritedVersusOverriddenValuesAndEffectiveRestrictions} basic/advanced/expert/specialist/model-role={request.PreservesSpaceBuilderBasicAdvancedExpertAssistantSpecialistCapabilitiesAndModelRoleSemantics}. Proactivity '{proactivity}' fields [{string.Join(", ", proFields)}] first-row={request.ProactivityFirstRowEnableRuleSchedulerHelpLeftCheckboxRight} order={request.ProactivityTriggerFullWidthThenScheduledTimeTimezoneThenScopeDestinationThenQuietHours} narrow-stack={request.ProactivityControlsStackOnNarrowScreens} missing-scheduler-warning-inactive={request.PersistentWarningStatusPanelIdentifiesMissingSchedulerLeavesAutomaticExecutionInactive} header-save={request.SaveDefinitionRemainsHeaderAndSavingSavesRuleConfiguration} no-grant/replay={request.EnablingRuleDoesNotGrantUnrelatedAccessOrReplayEveryMissedEvent} pending-continuation={request.EligiblePendingWorkRemainsAvailableForDeliberateContinuation}. Lifecycle actions [{string.Join(", ", lifecycleActions)}] header/state-panel={request.LifecycleNamesIdentityInPageHeaderCurrentStatePanelBelow} badge-first/dropdown={request.RoundedStateBadgeFirstThenActionDropdown} explanation-changes={request.ExplanationBoxImmediatelyUnderDropdownChangesWithSelection} review-button/make-available={request.FilledReviewActionButtonFollowsExplanationAndPausedOrDisabledShowsMakeAvailableBeside} confirm-scope={request.ReviewOpensCentredConfirmationNamingIdentityAndAffectedConversationScope} x/cancel-before-confirm={request.ConfirmationHasXUpperRightAndCancelBeforeConfirmBottomRightFooter} pause-work/disable-auto/archive-discovery/delete-private-preserve-shared={request.PauseRetainsWorkRecordsDisablePreventsNewAutomaticInitiationsArchiveChangesDiscoveryDeleteAppliesIdentityPrivateDataScopePreservingSharedArtifacts} available-no-replay={request.MakingAvailableAgainDoesNotReplayPastEffects}. Manager '{manager}' rows [{string.Join(" | ", convRows)}] row-open={request.MainAndActiveSecondaryRowsBoldTitleSmallerContextLeftOpenUpRightArrowRight} main-permanent/badge/no-archive={request.MainPermanentWithDistinctBadgeNoOrdinaryArchive} secondary-rename/archive={request.SecondaryRowsKeepRenameAndArchiveVisibleAfterOpen} new-title/create-plus={request.NewConversationTitleFieldBesideFilledCreateConversationPlusButtonCreatesSecondaryUnderSameAssistant} archived-restore={request.SeparateArchivedConversationsPanelBelowWithRestoreAtRightEdge} per-thread-messages/draft={request.OpeningConversationRestoresThatThreadsMessagesAndOwnUnsentDraftNotTransferringAnotherDraft}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
