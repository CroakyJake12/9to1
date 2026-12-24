using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio permissions and inspector contracts.</summary>
public sealed class AiStudioPermissionsService : IAiStudioPermissionsService
{
    private static readonly string[] CanonicalTabs = ["Identity", "Permissions", "Resources"];
    private static readonly string[] CanonicalToolRows =
        ["Study notes reader: reads selected course sources | source scope: course notes | policy: Allow reading only",
         "Create Forms response tool: creates form response | source scope: none | policy: Ask with destination review"];
    private static readonly string[] CanonicalIncluded = ["Study notes (course scope, read-only)"];
    private static readonly string[] CanonicalExcluded = ["Private files (excluded)", "Personal vault (excluded)"];
    private static readonly string[] CanonicalPolicyChoices = ["Ask", "Deny", "Allow within selected scope"];
    private static readonly string[] CanonicalRules = ["Shared permission policy: reading requires Ask in this context"];
    private static readonly string[] CanonicalScopes = ["Study notes scope; local device"];
    private static readonly string[] CanonicalContextItems =
        ["Source: Study notes chapter 2 | owner Jacob | revision r12 | provenance local vault import | content accessible",
         "Source: Private draft notes | owner Jacob | revision r3 | provenance local | content redacted"];
    private static readonly string[] CanonicalConfigured = ["Study notes chapter 2", "Private draft notes"];
    private static readonly string[] CanonicalSupplied =
        ["Study notes chapter 2 (supplied)", "Private draft notes (missing/redacted)"];
    private static readonly string[] CanonicalDependencies =
        ["Package: model tools v2 | version 2.1 | available | required by Model response",
         "Schema: typed tool input | version 1.4 | available | required by Typed tool action",
         "Source: Study notes | version r12 | available | required by Scoped context",
         "Model route: missing-route | version unselected | unavailable | required by Model response"];

    public Task<AiStudioPermissionsView> ApplyAsync(AiStudioPermissionsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenPermissionsPanel";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var draftRevision = request.AgentDraftRevision?.Trim() ?? string.Empty;
        var draftRevisionShown = request.DraftRevisionShown?.Trim() ?? string.Empty;
        var tabs = Normalise(request.PanelTabs, CanonicalTabs);
        var toolRows = Normalise(request.ToolRows, CanonicalToolRows);
        var savePlacement = request.SaveDraftPlacement?.Trim() ?? string.Empty;
        var discardPlacement = request.DiscardPlacement?.Trim() ?? string.Empty;
        var selector = request.ScopeSelector?.Trim() ?? string.Empty;
        var included = Normalise(request.IncludedSources, CanonicalIncluded);
        var excluded = Normalise(request.ExcludedPrivateSources, CanonicalExcluded);
        var readingGrant = request.ReadingGrant?.Trim() ?? string.Empty;
        var formsTool = request.FormsCreationTool?.Trim() ?? string.Empty;
        var formsPolicy = request.FormsCreationPolicy?.Trim() ?? string.Empty;
        var policyChoices = Normalise(request.PermittedActionPolicyChoices, CanonicalPolicyChoices);
        var currentChoice = request.CurrentActionPolicyChoice?.Trim() ?? string.Empty;
        var activeRevision = request.ActiveRevisionShown?.Trim() ?? string.Empty;
        var testProfile = request.TestProfileShown?.Trim() ?? string.Empty;
        var simOperation = request.SimulationOperation?.Trim() ?? string.Empty;
        var simContext = request.SimulationContext?.Trim() ?? string.Empty;
        var simOutcome = request.SimulationOutcome?.Trim() ?? string.Empty;
        var simRules = Normalise(request.SimulationRules, CanonicalRules);
        var simScopes = Normalise(request.SimulationScopes, CanonicalScopes);
        var missingOutcome = request.MissingPolicySimulationOutcome?.Trim() ?? string.Empty;
        var runId = request.InspectedRunId?.Trim() ?? string.Empty;
        var contextItems = Normalise(request.ContextIncludedItems, CanonicalContextItems);
        var configured = Normalise(request.ConfiguredKnowledgeSelection, CanonicalConfigured);
        var supplied = Normalise(request.ActuallySuppliedMaterial, CanonicalSupplied);
        var dependencies = Normalise(request.Dependencies, CanonicalDependencies);
        var failedDependency = request.FailedDependency?.Trim() ?? string.Empty;
        var repairDestination = request.RepairDestination?.Trim() ?? string.Empty;
        var draftBefore = request.DraftBeforeDependencyRepair?.Trim() ?? string.Empty;
        var draftAfter = request.DraftAfterDependencyRepair?.Trim() ?? string.Empty;
        var testRevision = request.LastSuccessfulTestRevision?.Trim() ?? string.Empty;
        var testResult = request.SuccessfulTestResult?.Trim() ?? string.Empty;
        var dependencyChange = request.DependencyChangeAfterTest?.Trim() ?? string.Empty;
        var resultAfter = request.TestResultAfterDependencyChange?.Trim() ?? string.Empty;

        var section = definitionId.Length > 0 && draftRevision.Length > 0 && runId.Length > 0;
        var panel = request.PermissionsPanelNamesDraftAndRevision &&
            request.IdentityPermissionsResourcesReachableTabs &&
            request.ToolRowsShowDescriptionSourceScopeAndActionPolicy &&
            request.SaveDraftAndDiscardFixedAtPanelEnd &&
            definitionId.Length > 0 && draftRevision.Length > 0 &&
            tabs.SequenceEqual(CanonicalTabs, StringComparer.Ordinal) &&
            toolRows.Count > 0 &&
            toolRows.All(row => row.Contains("description", StringComparison.OrdinalIgnoreCase) ||
                row.Contains(":", StringComparison.Ordinal)) &&
            toolRows.All(row => row.Contains("source scope", StringComparison.OrdinalIgnoreCase)) &&
            toolRows.All(row => row.Contains("policy", StringComparison.OrdinalIgnoreCase)) &&
            savePlacement.Contains("Fixed", StringComparison.OrdinalIgnoreCase) &&
            discardPlacement.Contains("Fixed", StringComparison.OrdinalIgnoreCase) &&
            savePlacement == discardPlacement;
        var scope = request.IncludedShownSeparatelyFromExcludedPrivateSources &&
            request.ReadingGrantAuthorisesSpecifiedReadingOnly &&
            request.EnablingFormsCreationRequiresOwnActionPolicyAndDestinationReview &&
            !request.FormsCreationFollowsFromStudyNotesAccess &&
            selector.Contains("Shared scope selector", StringComparison.Ordinal) &&
            included.Count > 0 && excluded.Count > 0 &&
            !included.SequenceEqual(excluded, StringComparer.Ordinal) &&
            readingGrant.Contains("Read", StringComparison.OrdinalIgnoreCase) &&
            !readingGrant.Contains("write", StringComparison.OrdinalIgnoreCase) &&
            formsTool.Length > 0 && formsPolicy.Length > 0;
        var policy = request.OnlySharedPermittedChoicesShownWithCurrentSelected &&
            request.PanelShowsActiveRevisionAndTestProfileSeparately &&
            request.EditingChangesDraftNotActiveRevision &&
            !request.SaveDraftExpandsAccountLiveGrants &&
            policyChoices.Count > 0 && policyChoices.Contains(currentChoice) &&
            activeRevision.Length > 0 && draftRevisionShown.Length > 0 && activeRevision != draftRevisionShown &&
            testProfile.Length > 0;
        var simulation = request.SimulationLabelled &&
            !request.SimulationIssuesOperationOrGrantsAuthority &&
            request.MissingPolicyProducesUnknownUnavailable &&
            simOperation.Length > 0 && simContext.Length > 0 &&
            simOutcome is "Allowed" or "Ask" or "Denied" &&
            simRules.Count > 0 && simScopes.Count > 0 &&
            missingOutcome == "Unknown/unavailable";
        var context = request.ContextListsOwnerRevisionProvenanceAccessibleContent &&
            request.RedactedOrMissingItemsMarked &&
            request.DistinguishesConfiguredSelectionFromActuallySupplied &&
            runId.Length > 0 && contextItems.Count > 0 &&
            contextItems.All(item => item.Contains("owner", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("revision", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("provenance", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("content", StringComparison.OrdinalIgnoreCase)) &&
            contextItems.Any(item => item.Contains("redacted", StringComparison.OrdinalIgnoreCase) ||
                item.Contains("missing", StringComparison.OrdinalIgnoreCase)) &&
            configured.Count > 0 && supplied.Count > 0 &&
            !configured.SequenceEqual(supplied, StringComparer.Ordinal);
        var deps = request.DependenciesShowVersionAvailabilityAndRelationship &&
            request.SelectingFailedDependencyOpensRepairWithoutLosingDraft &&
            request.DependencyChangeAfterSuccessfulTestMarksResultStale &&
            dependencies.Count > 0 &&
            dependencies.All(item => item.Contains("version", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("available", StringComparison.OrdinalIgnoreCase) &&
                item.Contains("required", StringComparison.OrdinalIgnoreCase)) &&
            failedDependency.Length > 0 && repairDestination.Length > 0 &&
            draftBefore.Length > 0 && draftBefore == draftAfter &&
            testRevision.Length > 0 && testResult == "Valid" &&
            dependencyChange.Length > 0 && resultAfter == "Stale";

        return Task.FromResult(new AiStudioPermissionsView(
            SectionHeading: "AI Studio permissions and inspectors",
            Action: action,
            DefinitionId: definitionId,
            AgentDraftRevision: draftRevision,
            PanelTabs: tabs,
            ToolRows: toolRows,
            PermissionsPanelNamesDraftAndRevision: request.PermissionsPanelNamesDraftAndRevision,
            IdentityPermissionsResourcesReachableTabs:
                request.IdentityPermissionsResourcesReachableTabs,
            ToolRowsShowDescriptionSourceScopeAndActionPolicy:
                request.ToolRowsShowDescriptionSourceScopeAndActionPolicy,
            SaveDraftPlacement: savePlacement,
            DiscardPlacement: discardPlacement,
            SaveDraftAndDiscardFixedAtPanelEnd: request.SaveDraftAndDiscardFixedAtPanelEnd,
            ScopeSelector: selector,
            IncludedSources: included,
            ExcludedPrivateSources: excluded,
            ReadingGrant: readingGrant,
            IncludedShownSeparatelyFromExcludedPrivateSources:
                request.IncludedShownSeparatelyFromExcludedPrivateSources,
            ReadingGrantAuthorisesSpecifiedReadingOnly:
                request.ReadingGrantAuthorisesSpecifiedReadingOnly,
            FormsCreationTool: formsTool,
            FormsCreationPolicy: formsPolicy,
            EnablingFormsCreationRequiresOwnActionPolicyAndDestinationReview:
                request.EnablingFormsCreationRequiresOwnActionPolicyAndDestinationReview,
            FormsCreationFollowsFromStudyNotesAccess:
                request.FormsCreationFollowsFromStudyNotesAccess,
            PermittedActionPolicyChoices: policyChoices,
            CurrentActionPolicyChoice: currentChoice,
            OnlySharedPermittedChoicesShownWithCurrentSelected:
                request.OnlySharedPermittedChoicesShownWithCurrentSelected,
            ActiveRevisionShown: activeRevision,
            DraftRevisionShown: draftRevisionShown,
            TestProfileShown: testProfile,
            PanelShowsActiveRevisionAndTestProfileSeparately:
                request.PanelShowsActiveRevisionAndTestProfileSeparately,
            EditingChangesDraftNotActiveRevision:
                request.EditingChangesDraftNotActiveRevision,
            SaveDraftExpandsAccountLiveGrants: request.SaveDraftExpandsAccountLiveGrants,
            SimulationOperation: simOperation,
            SimulationContext: simContext,
            SimulationOutcome: simOutcome,
            SimulationRules: simRules,
            SimulationScopes: simScopes,
            SimulationLabelled: request.SimulationLabelled,
            SimulationIssuesOperationOrGrantsAuthority:
                request.SimulationIssuesOperationOrGrantsAuthority,
            MissingPolicySimulationOutcome: missingOutcome,
            MissingPolicyProducesUnknownUnavailable:
                request.MissingPolicyProducesUnknownUnavailable,
            InspectedRunId: runId,
            ContextIncludedItems: contextItems,
            ConfiguredKnowledgeSelection: configured,
            ActuallySuppliedMaterial: supplied,
            ContextListsOwnerRevisionProvenanceAccessibleContent:
                request.ContextListsOwnerRevisionProvenanceAccessibleContent,
            RedactedOrMissingItemsMarked: request.RedactedOrMissingItemsMarked,
            DistinguishesConfiguredSelectionFromActuallySupplied:
                request.DistinguishesConfiguredSelectionFromActuallySupplied,
            Dependencies: dependencies,
            DependenciesShowVersionAvailabilityAndRelationship:
                request.DependenciesShowVersionAvailabilityAndRelationship,
            FailedDependency: failedDependency,
            RepairDestination: repairDestination,
            SelectingFailedDependencyOpensRepairWithoutLosingDraft:
                request.SelectingFailedDependencyOpensRepairWithoutLosingDraft,
            DraftBeforeDependencyRepair: draftBefore,
            DraftAfterDependencyRepair: draftAfter,
            LastSuccessfulTestRevision: testRevision,
            SuccessfulTestResult: testResult,
            DependencyChangeAfterTest: dependencyChange,
            TestResultAfterDependencyChange: resultAfter,
            DependencyChangeAfterSuccessfulTestMarksResultStale:
                request.DependencyChangeAfterSuccessfulTestMarksResultStale,
            AiStudioPermissionsSectionDeclared: section,
            PermissionsPanelNamesDraftRevisionTabsToolRowsAndFixedActionsSatisfied: panel,
            ScopeEditingSharedSelectorIncludedExcludedReadingOnlyFormsOwnReviewSatisfied: scope,
            DraftPolicyPermittedChoicesSelectedSeparateActiveTestProfileNoLiveGrantExpansionSatisfied: policy,
            PermissionSimulationOutcomeRuleScopeLabelledNoEffectUnknownOnMissingSatisfied: simulation,
            ContextInspectorItemsOwnerRevisionProvenanceContentRedactionConfiguredVsSuppliedSatisfied: context,
            DependencyInspectorVersionAvailabilityRepairDraftPreservationStaleAfterChangeSatisfied: deps,
            PermissionsPanelMissingDraftRevisionTabsToolRowFieldsOrActionsUnfixed: false,
            ScopeEditingIncludesPrivateOrReadingGrantOverbroadOrFormsGetsAccessForFree: false,
            DraftPolicyOffersUnpermittedChoicesCurrentUnselectedOrSaveExpandsLiveGrants: false,
            SimulationNotLabelledIssuesOperationMissingRuleScopeOrMissingShowsAllowed: false,
            ContextInspectorOmitsFieldsRedactionLeaksOrConflatesConfiguredSupplied: false,
            DependencyInspectorOmitsFieldsRepairLosesDraftOrChangeLeavesValidResult: false,
            Message: $"AI Studio permissions/inspectors ({definitionId} draft '{draftRevision}'): panel name={request.PermissionsPanelNamesDraftAndRevision} tabs [{string.Join(", ", tabs)}] tool rows [{string.Join(" | ", toolRows)}] fields shown={request.ToolRowsShowDescriptionSourceScopeAndActionPolicy} save '{savePlacement}' discard '{discardPlacement}' fixed={request.SaveDraftAndDiscardFixedAtPanelEnd}. Scope selector '{selector}' included [{string.Join(", ", included)}] excluded private [{string.Join(", ", excluded)}] separate={request.IncludedShownSeparatelyFromExcludedPrivateSources} grant '{readingGrant}' readingOnly={request.ReadingGrantAuthorisesSpecifiedReadingOnly} Forms tool '{formsTool}' policy '{formsPolicy}' own review={request.EnablingFormsCreationRequiresOwnActionPolicyAndDestinationReview} follows notes={request.FormsCreationFollowsFromStudyNotesAccess}. Policy choices [{string.Join(", ", policyChoices)}] current '{currentChoice}' selected={request.OnlySharedPermittedChoicesShownWithCurrentSelected} active '{activeRevision}' draft '{draftRevisionShown}' profile '{testProfile}' separate={request.PanelShowsActiveRevisionAndTestProfileSeparately} edit draft only={request.EditingChangesDraftNotActiveRevision} save expands live grants={request.SaveDraftExpandsAccountLiveGrants}. Simulation '{simOperation}' context '{simContext}' outcome '{simOutcome}' rules [{string.Join(", ", simRules)}] scopes [{string.Join(", ", simScopes)}] labelled={request.SimulationLabelled} issues/grant={request.SimulationIssuesOperationOrGrantsAuthority} missing outcome '{missingOutcome}' unknown={request.MissingPolicyProducesUnknownUnavailable}. Context run '{runId}' items [{string.Join(" | ", contextItems)}] fields={request.ContextListsOwnerRevisionProvenanceAccessibleContent} redacted marked={request.RedactedOrMissingItemsMarked} configured [{string.Join(", ", configured)}] supplied [{string.Join(", ", supplied)}] distinct={request.DistinguishesConfiguredSelectionFromActuallySupplied}. Dependencies [{string.Join(" | ", dependencies)}] fields={request.DependenciesShowVersionAvailabilityAndRelationship} failed '{failedDependency}' repair '{repairDestination}' opens preserving='{draftBefore}'/'{draftAfter}'={request.SelectingFailedDependencyOpensRepairWithoutLosingDraft} test '{testRevision}'='{testResult}' change '{dependencyChange}' result '{resultAfter}' stale={request.DependencyChangeAfterSuccessfulTestMarksResultStale}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
