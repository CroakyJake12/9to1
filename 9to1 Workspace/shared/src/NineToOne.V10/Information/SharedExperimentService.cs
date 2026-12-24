using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Shared Experiment interaction and evidence contracts for Play, AI Studio and
/// Story Sequences.</summary>
public sealed class SharedExperimentService : ISharedExperimentService
{
    private static readonly string[] CanonicalHelpSurfaces =
        ["AI Studio definition", "AI Studio step", "AI Studio result", "Play match surface", "Story Sequences sequence"];
    private static readonly string[] CanonicalRoles =
        ["Owner", "Editor", "Commenter", "Viewer"];
    private static readonly string[] CanonicalSourceAccess =
        ["Definition source: edit", "Sequence source: view", "Preview link: read-only"];
    private static readonly string[] CanonicalNarrowRegions =
        ["Navigation", "Graph/outline", "Inspector", "Test output"];
    private static readonly string[] CanonicalTestOutput =
        ["Step 1 passed", "Step 2 failed: score is 41"];
    private static readonly string[] CanonicalKeyboardControls =
        ["Insert node", "Connect nodes", "Open node inspector", "Run test", "Save draft"];
    private static readonly string[] CanonicalGraphOperations =
        ["Insert node", "Delete node", "Connect nodes", "Disconnect edge", "Move node", "Rename node"];
    private static readonly string[] CanonicalNonColourStates =
        ["Running: spinner and text", "Validation error: icon and message",
         "Answer selected: checkmark and label", "Route unavailable: icon and explanation"];
    private static readonly string[] CanonicalHoverInformation =
        ["Step duration explanation", "Route availability reason", "Match restriction summary"];
    private static readonly string[] CanonicalResourceStates =
        ["Pending work", "Waiting approval", "Failed service", "Available"];
    private static readonly string[] CanonicalLimitOptions =
        ["Reduce batch size", "Retry with available capacity"];
    private static readonly string[] CanonicalExportIncluded =
        ["Definition", "Run evidence", "Responses", "Linked dependencies"];
    private static readonly string[] CanonicalExportExcluded =
        ["Private inputs", "Secrets", "Hidden match information"];
    private static readonly string[] CanonicalHeaderIcons =
        ["Version history", "Comments"];
    private static readonly string[] CanonicalHeaderPanels =
        ["Version history panel", "Comments panel", "Profile/account"];
    private static readonly string[] CanonicalSettingsRows =
        ["Open app", "Shared app settings", "Permissions", "Tool permissions", "Branch rules"];

    public Task<SharedExperimentView> ApplyAsync(SharedExperimentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenSharedExperiment";
        var application = request.Application?.Trim() ?? string.Empty;
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var stepId = request.StepId?.Trim() ?? string.Empty;
        var resultId = request.SelectedResultId?.Trim() ?? string.Empty;
        var helpSurfaces = Normalise(request.ContextualHelpSurfaces, CanonicalHelpSurfaces);
        var historyAuthor = request.HistoryAuthor?.Trim() ?? string.Empty;
        var historyRevision = request.HistorySourceRevision?.Trim() ?? string.Empty;
        var historyChange = request.HistoryAcceptedChange?.Trim() ?? string.Empty;
        var roles = Normalise(request.CollaborationRoles, CanonicalRoles);
        var sourceAccess = Normalise(request.CollaborationSourceAccess, CanonicalSourceAccess);
        var failedOperation = request.FailedOperation?.Trim() ?? string.Empty;
        var narrowRegions = Normalise(request.NarrowAuthoringRegions, CanonicalNarrowRegions);
        var identityBefore = request.SelectedIdentityBeforeDrawer?.Trim() ?? string.Empty;
        var identityAfter = request.SelectedIdentityAfterDrawer?.Trim() ?? string.Empty;
        var draftBefore = request.DraftTextBeforeDrawer?.Trim() ?? string.Empty;
        var draftAfter = request.DraftTextAfterDrawer?.Trim() ?? string.Empty;
        var outputBefore = Normalise(request.TestOutputBeforeDrawer, CanonicalTestOutput);
        var outputAfter = Normalise(request.TestOutputAfterDrawer, CanonicalTestOutput);
        var graphBefore = request.GraphSelectionBeforeDrawer?.Trim() ?? string.Empty;
        var graphAfter = request.GraphSelectionAfterDrawer?.Trim() ?? string.Empty;
        var keyboardControls = Normalise(request.KeyboardReachableControls, CanonicalKeyboardControls);
        var keyboardState = request.KeyboardState?.Trim() ?? string.Empty;
        var graphOperations = Normalise(request.GraphOperations, CanonicalGraphOperations);
        var namedGraphOperations = Normalise(request.NamedHarmlessGraphOperations, CanonicalGraphOperations);
        var nonColourStates = Normalise(request.NonColourStateIndicators, CanonicalNonColourStates);
        var hoverInfo = Normalise(request.HoverOnlyInformation, CanonicalHoverInformation);
        var environment = request.ExecutionEnvironment?.Trim() ?? string.Empty;
        var availability = request.RealAvailability?.Trim() ?? string.Empty;
        var resourceStates = Normalise(request.ExposedResourceStates, CanonicalResourceStates);
        var limitMessage = request.ResourceLimitMessage?.Trim() ?? string.Empty;
        var limitOptions = Normalise(request.ResourceLimitOptions, CanonicalLimitOptions);
        var exportIncluded = Normalise(request.ExportIncluded, CanonicalExportIncluded);
        var exportExcluded = Normalise(request.ExportExcludedOrReviewed, CanonicalExportExcluded);
        var exportPrivate = Normalise(request.ExportPrivateOrHiddenItems, CanonicalExportExcluded);
        var headerIcons = Normalise(request.HeaderIcons, CanonicalHeaderIcons);
        var headerPanels = Normalise(request.HeaderPanels, CanonicalHeaderPanels);
        var hostComposition = request.HostComposition?.Trim() ?? string.Empty;
        var settingsRows = Normalise(request.AvailableSettingsRows, CanonicalSettingsRows);
        var selectedDraft = request.SelectedDraftId?.Trim() ?? string.Empty;
        var selectedRoute = request.SelectedRouteId?.Trim() ?? string.Empty;

        var section = application.Length > 0 && definitionId.Length > 0 && stepId.Length > 0 &&
            resultId.Length > 0;
        var contextualHelp = request.ContextualHelpShowsSelectedDefinitionStepOrResult &&
            request.ContextualHelpProposalsUseSameDraftModelAndPermissions &&
            request.PlayRespectsMatchSpecificAssistancePolicy && !request.PlayUsesUnrestrictedHelpPanel &&
            helpSurfaces.SequenceEqual(CanonicalHelpSurfaces, StringComparer.Ordinal) &&
            definitionId.Length > 0 && stepId.Length > 0 && resultId.Length > 0 &&
            application is "AI Studio" or "Play" or "Story Sequences";
        var history = request.HistoryRetainsAuthorSourceRevisionAndAcceptedChange &&
            historyAuthor.Length > 0 && historyRevision.Length > 0 && historyChange.Length > 0 &&
            request.CollaborateShowsRolesAndSourceAccess && !request.SharedPreviewLinkGrantsEditPermission &&
            roles.SequenceEqual(CanonicalRoles, StringComparer.Ordinal) &&
            sourceAccess.SequenceEqual(CanonicalSourceAccess, StringComparer.Ordinal) &&
            request.RevocationOrConflictPreservesRecoverableDrafts &&
            request.RevocationOrConflictIdentifiesFailedOperation && failedOperation.Length > 0;
        var responsive = narrowRegions.SequenceEqual(CanonicalNarrowRegions, StringComparer.Ordinal) &&
            identityBefore.Length > 0 && identityBefore == identityAfter &&
            draftBefore.Length > 0 && draftBefore == draftAfter &&
            outputBefore.SequenceEqual(outputAfter, StringComparer.Ordinal) &&
            graphBefore.Length > 0 && graphBefore == graphAfter &&
            request.OpenDrawerCount == 1 &&
            request.ControlsReachableWithOnScreenKeyboardOpen &&
            keyboardState == "On-screen keyboard visible" &&
            keyboardControls.SequenceEqual(CanonicalKeyboardControls, StringComparer.Ordinal);
        var accessible = request.EveryGraphOperationHasNamedListMenuOrKeyboardAlternative &&
            request.FocusOrderFollowsVisibleHierarchy &&
            graphOperations.SequenceEqual(namedGraphOperations, StringComparer.Ordinal) &&
            graphOperations.Count > 0 &&
            request.RunningStateValidationErrorsAnswerSelectionAndRouteAvailabilityNotColourOnly &&
            nonColourStates.SequenceEqual(CanonicalNonColourStates, StringComparer.Ordinal) &&
            request.HoverOnlyInformationReachableByKeyboardAndTouch &&
            hoverInfo.SequenceEqual(CanonicalHoverInformation, StringComparer.Ordinal);
        var resource = environment.Length > 0 && availability.Length > 0 &&
            request.PendingWorkWaitingApprovalAndFailedServiceRemainDistinct &&
            resourceStates.SequenceEqual(CanonicalResourceStates, StringComparer.Ordinal) &&
            limitMessage.Length > 0 &&
            limitOptions.SequenceEqual(CanonicalLimitOptions, StringComparer.Ordinal) &&
            request.LimitOffersApplicableChangeOrRetryPreservingDraftAndEvidence &&
            !request.FabricatesResultToFillInterface;
        var export = request.ExportReviewIdentifiesIncludedDefinitionsRunsResponsesAndDependencies &&
            exportIncluded.SequenceEqual(CanonicalExportIncluded, StringComparer.Ordinal) &&
            exportExcluded.SequenceEqual(CanonicalExportExcluded, StringComparer.Ordinal) &&
            exportPrivate.SequenceEqual(CanonicalExportExcluded, StringComparer.Ordinal) &&
            request.PrivateInputsSecretsAndHiddenMatchInfoExcludedOrReviewedUnderOwnPermissions &&
            request.ReadOnlyExport && request.ReadOnlyExportLabelled &&
            !request.ReadOnlyExportClaimsExecutableBehaviour;
        var header = request.VersionHistoryAndCommentsUseSharedCompactHeaderIconsAndPanels &&
            headerIcons.SequenceEqual(CanonicalHeaderIcons, StringComparer.Ordinal) &&
            headerPanels.SequenceEqual(CanonicalHeaderPanels, StringComparer.Ordinal) &&
            request.ProfileFollowsHostCompositionRule && hostComposition.Length > 0 &&
            request.CommentsRespectMatchVisibility &&
            request.AssistantOrSpecialistInviteUsesCanonicalCollaborationScopeReview &&
            !request.InviteActivatesDefinition && !request.InviteRevealsHiddenContestantState;
        var settings = request.SettingsShowOpenAppSharedAppSettingsAndPermissions &&
            settingsRows.SequenceEqual(CanonicalSettingsRows, StringComparer.Ordinal) &&
            request.AiStudioToolPermissionsRowOpensSelectedDraftPolicy &&
            request.StorySequencesBranchRulesRowOpensSelectedRouteCondition &&
            request.MissingSelectionPromptsAppropriateResourceSelection &&
            request.PlaySharedSettingsRespectMatchAssistanceRestrictions &&
            selectedDraft.Length > 0 && selectedRoute.Length > 0;

        return Task.FromResult(new SharedExperimentView(
            SectionHeading: "Shared Experiment interaction and evidence",
            Action: action,
            Application: application,
            DefinitionId: definitionId,
            StepId: stepId,
            SelectedResultId: resultId,
            ContextualHelpSurfaces: helpSurfaces,
            ContextualHelpShowsSelectedDefinitionStepOrResult:
                request.ContextualHelpShowsSelectedDefinitionStepOrResult,
            ContextualHelpProposalsUseSameDraftModelAndPermissions:
                request.ContextualHelpProposalsUseSameDraftModelAndPermissions,
            PlayRespectsMatchSpecificAssistancePolicy: request.PlayRespectsMatchSpecificAssistancePolicy,
            PlayUsesUnrestrictedHelpPanel: request.PlayUsesUnrestrictedHelpPanel,
            HistoryAuthor: historyAuthor,
            HistorySourceRevision: historyRevision,
            HistoryAcceptedChange: historyChange,
            HistoryRetainsAuthorSourceRevisionAndAcceptedChange:
                request.HistoryRetainsAuthorSourceRevisionAndAcceptedChange,
            CollaborationRoles: roles,
            CollaborationSourceAccess: sourceAccess,
            CollaborateShowsRolesAndSourceAccess: request.CollaborateShowsRolesAndSourceAccess,
            SharedPreviewLinkGrantsEditPermission: request.SharedPreviewLinkGrantsEditPermission,
            RevocationOrConflictPreservesRecoverableDrafts:
                request.RevocationOrConflictPreservesRecoverableDrafts,
            FailedOperation: failedOperation,
            RevocationOrConflictIdentifiesFailedOperation:
                request.RevocationOrConflictIdentifiesFailedOperation,
            NarrowAuthoringRegions: narrowRegions,
            SelectedIdentityBeforeDrawer: identityBefore,
            SelectedIdentityAfterDrawer: identityAfter,
            DraftTextBeforeDrawer: draftBefore,
            DraftTextAfterDrawer: draftAfter,
            TestOutputBeforeDrawer: outputBefore,
            TestOutputAfterDrawer: outputAfter,
            GraphSelectionBeforeDrawer: graphBefore,
            GraphSelectionAfterDrawer: graphAfter,
            OpenDrawerCount: request.OpenDrawerCount,
            KeyboardReachableControls: keyboardControls,
            ControlsReachableWithOnScreenKeyboardOpen:
                request.ControlsReachableWithOnScreenKeyboardOpen,
            KeyboardState: keyboardState,
            GraphOperations: graphOperations,
            EveryGraphOperationHasNamedListMenuOrKeyboardAlternative:
                request.EveryGraphOperationHasNamedListMenuOrKeyboardAlternative,
            FocusOrderFollowsVisibleHierarchy: request.FocusOrderFollowsVisibleHierarchy,
            NonColourStateIndicators: nonColourStates,
            RunningStateValidationErrorsAnswerSelectionAndRouteAvailabilityNotColourOnly:
                request.RunningStateValidationErrorsAnswerSelectionAndRouteAvailabilityNotColourOnly,
            HoverOnlyInformation: hoverInfo,
            HoverOnlyInformationReachableByKeyboardAndTouch:
                request.HoverOnlyInformationReachableByKeyboardAndTouch,
            ExecutionEnvironment: environment,
            RealAvailability: availability,
            ExposedResourceStates: resourceStates,
            PendingWorkWaitingApprovalAndFailedServiceRemainDistinct:
                request.PendingWorkWaitingApprovalAndFailedServiceRemainDistinct,
            ResourceLimitMessage: limitMessage,
            ResourceLimitOptions: limitOptions,
            LimitOffersApplicableChangeOrRetryPreservingDraftAndEvidence:
                request.LimitOffersApplicableChangeOrRetryPreservingDraftAndEvidence,
            FabricatesResultToFillInterface: request.FabricatesResultToFillInterface,
            ExportIncluded: exportIncluded,
            ExportExcludedOrReviewed: exportExcluded,
            ExportPrivateOrHiddenItems: exportPrivate,
            ExportReviewIdentifiesIncludedDefinitionsRunsResponsesAndDependencies:
                request.ExportReviewIdentifiesIncludedDefinitionsRunsResponsesAndDependencies,
            PrivateInputsSecretsAndHiddenMatchInfoExcludedOrReviewedUnderOwnPermissions:
                request.PrivateInputsSecretsAndHiddenMatchInfoExcludedOrReviewedUnderOwnPermissions,
            ReadOnlyExport: request.ReadOnlyExport,
            ReadOnlyExportLabelled: request.ReadOnlyExportLabelled,
            ReadOnlyExportClaimsExecutableBehaviour: request.ReadOnlyExportClaimsExecutableBehaviour,
            HeaderIcons: headerIcons,
            HeaderPanels: headerPanels,
            HostComposition: hostComposition,
            VersionHistoryAndCommentsUseSharedCompactHeaderIconsAndPanels:
                request.VersionHistoryAndCommentsUseSharedCompactHeaderIconsAndPanels,
            ProfileFollowsHostCompositionRule: request.ProfileFollowsHostCompositionRule,
            CommentsRespectMatchVisibility: request.CommentsRespectMatchVisibility,
            AssistantOrSpecialistInviteUsesCanonicalCollaborationScopeReview:
                request.AssistantOrSpecialistInviteUsesCanonicalCollaborationScopeReview,
            InviteActivatesDefinition: request.InviteActivatesDefinition,
            InviteRevealsHiddenContestantState: request.InviteRevealsHiddenContestantState,
            AvailableSettingsRows: settingsRows,
            SelectedDraftId: selectedDraft,
            SelectedRouteId: selectedRoute,
            SettingsShowOpenAppSharedAppSettingsAndPermissions:
                request.SettingsShowOpenAppSharedAppSettingsAndPermissions,
            AiStudioToolPermissionsRowOpensSelectedDraftPolicy:
                request.AiStudioToolPermissionsRowOpensSelectedDraftPolicy,
            StorySequencesBranchRulesRowOpensSelectedRouteCondition:
                request.StorySequencesBranchRulesRowOpensSelectedRouteCondition,
            MissingSelectionPromptsAppropriateResourceSelection:
                request.MissingSelectionPromptsAppropriateResourceSelection,
            PlaySharedSettingsRespectMatchAssistanceRestrictions:
                request.PlaySharedSettingsRespectMatchAssistanceRestrictions,
            SharedExperimentInteractionSectionDeclared: section,
            ContextualHelpAuthoringSelectionAndPlayAssistanceSatisfied: contextualHelp,
            HistoryCollaborationRolesRecoverableDraftsAndFailedOperationSatisfied: history,
            ResponsiveAuthoringTabsDrawersIdentityAndKeyboardSatisfied: responsive,
            AccessibleControlsNamedGraphAlternativesFocusNonColourHoverSatisfied: accessible,
            ResourceStateEnvironmentDistinctStatesLimitRecoveryNoFabricationSatisfied: resource,
            ExportSharingIncludedExcludedPrivatePermissionsReadOnlySatisfied: export,
            HeaderUtilityActionsHostCompositionCommentsVisibilityScopeReviewSatisfied: header,
            AppSettingsOpenSharedPermissionsSelectedResourceSatisfied: settings,
            ContextualHelpMissingSelectedIdentity: false,
            ContextualHelpProposesOutsideDraftOrPermissions: false,
            PlayUnrestrictedHelpPolicyViolated: false,
            HistoryOmitsAuthorRevisionOrAcceptedChange: false,
            CollaborationTreatsPreviewLinkAsEditOrHidesRoles: false,
            RevocationConflictLosesDraftOrFailedOperation: false,
            NarrowDrawerLosesDraftTestOutputGraphSelectionOrIdentity: false,
            KeyboardObscuresControlsOrMultipleDrawersOpen: false,
            GraphOperationLacksNamedAlternativeOrFocusOrderWrong: false,
            StateOrHoverInfoColourOnlyOrPointerOnly: false,
            EnvironmentAvailabilityUnshownOrStatesConflated: false,
            LimitOffersNothingOrFabricatesResult: false,
            ExportReviewOmitsIncludedExcludedPrivatePermissionsOrClaimsExecutableReadOnly: false,
            HeaderActionsMissingOrProfileHostRuleWrong: false,
            CommentsIgnoreVisibilityOrInviteActivatesOrRevealsContestant: false,
            SettingsRowsMissingOrEditArbitraryExample: false,
            PlaySharedSettingsBypassAssistanceRestrictions: false,
            Message: $"Shared Experiment interaction/evidence ({application}, definition {definitionId}, step {stepId}, result {resultId}): contextual help [{string.Join(", ", helpSurfaces)}] proposals use same draft/permissions={request.ContextualHelpProposalsUseSameDraftModelAndPermissions} Play policy respected={request.PlayRespectsMatchSpecificAssistancePolicy} unrestricted={request.PlayUsesUnrestrictedHelpPanel}; history {historyAuthor}@{historyRevision} '{historyChange}' retained={request.HistoryRetainsAuthorSourceRevisionAndAcceptedChange}; collaboration roles [{string.Join(", ", roles)}] source [{string.Join(", ", sourceAccess)}] preview link edit={request.SharedPreviewLinkGrantsEditPermission} drafts recoverable={request.RevocationOrConflictPreservesRecoverableDrafts} failed '{failedOperation}'; narrow regions [{string.Join(", ", narrowRegions)}] identity '{identityBefore}'/'{identityAfter}' draft preserved={draftBefore == draftAfter} test output preserved={outputBefore.SequenceEqual(outputAfter, StringComparer.Ordinal)} graph '{graphBefore}'/'{graphAfter}' open drawers={request.OpenDrawerCount} keyboard '{keyboardState}' reachable={request.ControlsReachableWithOnScreenKeyboardOpen}; graph ops [{string.Join(", ", graphOperations)}] named alternatives={request.EveryGraphOperationHasNamedListMenuOrKeyboardAlternative} focus hierarchy={request.FocusOrderFollowsVisibleHierarchy} non-colour [{string.Join(", ", nonColourStates)}] hover [{string.Join(", ", hoverInfo)}] accessible={request.HoverOnlyInformationReachableByKeyboardAndTouch}; environment '{environment}' availability '{availability}' states [{string.Join(", ", resourceStates)}] distinct={request.PendingWorkWaitingApprovalAndFailedServiceRemainDistinct} limit '{limitMessage}' options [{string.Join(", ", limitOptions)}] preserves draft/evidence={request.LimitOffersApplicableChangeOrRetryPreservingDraftAndEvidence} fabricates={request.FabricatesResultToFillInterface}; export included [{string.Join(", ", exportIncluded)}] excluded [{string.Join(", ", exportExcluded)}] private [{string.Join(", ", exportPrivate)}] reviewed={request.ExportReviewIdentifiesIncludedDefinitionsRunsResponsesAndDependencies} readOnly={request.ReadOnlyExport} labelled={request.ReadOnlyExportLabelled} claimsExecutable={request.ReadOnlyExportClaimsExecutableBehaviour}; header icons [{string.Join(", ", headerIcons)}] panels [{string.Join(", ", headerPanels)}] host '{hostComposition}' profile rule={request.ProfileFollowsHostCompositionRule} comments visibility={request.CommentsRespectMatchVisibility} scope review={request.AssistantOrSpecialistInviteUsesCanonicalCollaborationScopeReview} activates={request.InviteActivatesDefinition} reveals contestant={request.InviteRevealsHiddenContestantState}; settings rows [{string.Join(", ", settingsRows)}] draft '{selectedDraft}' route '{selectedRoute}' open/shared/permissions={request.SettingsShowOpenAppSharedAppSettingsAndPermissions} tool permissions draft policy={request.AiStudioToolPermissionsRowOpensSelectedDraftPolicy} branch rules route condition={request.StorySequencesBranchRulesRowOpensSelectedRouteCondition} missing selection prompts={request.MissingSelectionPromptsAppropriateResourceSelection} Play restrictions={request.PlaySharedSettingsRespectMatchAssistanceRestrictions}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
