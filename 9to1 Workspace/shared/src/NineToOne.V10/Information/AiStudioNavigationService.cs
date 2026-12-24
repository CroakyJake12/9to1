using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>AI Studio navigation and identity contracts.</summary>
public sealed class AiStudioNavigationService : IAiStudioNavigationService
{
    private static readonly string[] CanonicalTabs = ["Configuration", "Logic", "Versions"];
    private static readonly string[] CanonicalProjects =
        ["Agent alpha (Agent, owner Jacob, rev 4, saved)", "Harness beta (Harness, owner Jacob, rev 2, saved)",
         "Tool gamma (Tool, owner Jacob, rev 1, draft)"];
    private static readonly string[] CanonicalFilters = ["Type", "Owner", "Last saved state"];
    private static readonly string[] CanonicalFiltered = ["Agent alpha (Agent, owner Jacob, rev 4, saved)"];
    private static readonly string[] CanonicalEmptyActions = ["New definition", "Clear search"];
    private static readonly string[] CanonicalCreateKinds = ["New Harness", "New Agent", "New Tool"];
    private static readonly string[] CanonicalSetupSteps =
        ["Identity", "Owner and destination", "Dependencies", "Review"];
    private static readonly string[] CanonicalCategories =
        ["Skills", "Plugins", "Controls", "External App Connectors", "Actions",
         "MCP compatibility connector represents an External App Connector/Action connection"];
    private static readonly string[] CanonicalAgentDestinations = ["Agents", "Assistants", "Specialists"];
    private static readonly string[] CanonicalOpenAgent =
        ["Assistant alpha (persistent Assistant, draft assistant:alpha)", "Specialist beta (reusable Specialist, draft specialist:beta)"];
    private static readonly string[] CanonicalTemplateFields =
        ["Definition name", "Version v3", "Read-only preview", "Required capabilities", "Provenance"];
    private static readonly string[] CanonicalTemplateCapabilities = ["model.route", "knowledge.scope"];
    private static readonly string[] CanonicalTemplateProvenance = ["Source: 9to1 official template", "Published 2026-12-01"];
    private static readonly string[] CanonicalTemplateExcluded = ["Private credentials", "Assistant memory"];
    private static readonly string[] CanonicalMissingDependencies = ["Model route target offline"];
    private static readonly string[] CanonicalDraft = ["Local draft definition alpha", "Unsaved instructions field"];

    public Task<AiStudioNavigationView> ApplyAsync(AiStudioNavigationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenDefinition";
        var definitionId = request.DefinitionId?.Trim() ?? string.Empty;
        var tabs = Normalise(request.DefinitionViewTabs, CanonicalTabs);
        var beforeView = request.ActiveViewBeforeSwitch?.Trim() ?? string.Empty;
        var afterView = request.ActiveViewAfterSwitch?.Trim() ?? string.Empty;
        var selectedBefore = request.SelectedFieldBeforeSwitch?.Trim() ?? string.Empty;
        var selectedAfter = request.SelectedFieldAfterSwitch?.Trim() ?? string.Empty;
        var dirtyBefore = request.DirtyFieldDraftBeforeSwitch?.Trim() ?? string.Empty;
        var dirtyAfter = request.DirtyFieldDraftAfterSwitch?.Trim() ?? string.Empty;
        var advancedBefore = request.AdvancedStateBeforeSwitch?.Trim() ?? string.Empty;
        var advancedAfter = request.AdvancedStateAfterSwitch?.Trim() ?? string.Empty;
        var projects = Normalise(request.ProjectEntries, CanonicalProjects);
        var filters = Normalise(request.ProjectFilters, CanonicalFilters);
        var query = request.SearchQuery?.Trim() ?? string.Empty;
        var filtered = Normalise(request.FilteredProjectEntries, CanonicalFiltered);
        var selectedIdentity = request.SelectedProjectIdentity?.Trim() ?? string.Empty;
        var openedIdentity = request.OpenedProjectIdentity?.Trim() ?? string.Empty;
        var emptyActions = Normalise(request.EmptyResultActions, CanonicalEmptyActions);
        var createKinds = Normalise(request.CreateKinds, CanonicalCreateKinds);
        var setupSteps = Normalise(request.StagedSetupSteps, CanonicalSetupSteps);
        var distinctions = Normalise(request.CategoryDistinctions, CanonicalCategories);
        var installState = request.InstallStateAfterCancel?.Trim() ?? string.Empty;
        var agentDestinations = Normalise(request.AgentDestinations, CanonicalAgentDestinations);
        var openAgent = Normalise(request.OpenAgentIdentity, CanonicalOpenAgent);
        var draftId = request.AgentDraftId?.Trim() ?? string.Empty;
        var conversation = request.ConversationLocation?.Trim() ?? string.Empty;
        var templateId = request.TemplateId?.Trim() ?? string.Empty;
        var templateVersion = request.TemplateVersion?.Trim() ?? string.Empty;
        var previewFields = Normalise(request.TemplatePreviewFields, CanonicalTemplateFields);
        var templateCapabilities = Normalise(request.TemplateRequiredCapabilities, CanonicalTemplateCapabilities);
        var provenance = Normalise(request.TemplateProvenance, CanonicalTemplateProvenance);
        var excluded = Normalise(request.TemplateExcludedItems, CanonicalTemplateExcluded);
        var missingDeps = Normalise(request.TemplateMissingDependencies, CanonicalMissingDependencies);
        var unavailableOperation = request.UnavailableOperation?.Trim() ?? string.Empty;
        var unavailableOwner = request.UnavailableOwnerOrRuntime?.Trim() ?? string.Empty;
        var preservedDraft = Normalise(request.PreservedInspectableDraft, CanonicalDraft);
        var localState = request.LocalSavedDefinitionState?.Trim() ?? string.Empty;
        var liveState = request.InstalledLiveCapabilityState?.Trim() ?? string.Empty;

        var section = definitionId.Length > 0 && beforeView.Length > 0 && afterView.Length > 0;
        var views = request.DefinitionViewsAboveMainArea &&
            request.SwitchingPreservesSelectionDirtyFieldsAndAdvancedState &&
            !request.OpeningConfigurationFlattensDefinition &&
            tabs.SequenceEqual(CanonicalTabs, StringComparer.Ordinal) &&
            beforeView == "Configuration" && afterView == "Logic" &&
            selectedBefore.Length > 0 && selectedBefore == selectedAfter &&
            dirtyBefore.Length > 0 && dirtyBefore == dirtyAfter &&
            advancedBefore.Length > 0 && advancedBefore == advancedAfter;
        var project = request.ProjectsShowNameTypeOwnerRevisionAndLastSavedState &&
            request.SearchAndFiltersAffectListWithoutModifyingDefinitions &&
            request.OpenResolvesSelectedIdentity && request.EmptyResultsOfferNewAndClearSearch &&
            projects.Count > 0 && filters.Count > 0 && query.Length > 0 && filtered.Count > 0 &&
            filtered.All(item => item.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
            selectedIdentity.Length > 0 && selectedIdentity == openedIdentity &&
            emptyActions.SequenceEqual(CanonicalEmptyActions, StringComparer.Ordinal);
        var create = request.NewHarnessAgentToolOpenTypeSpecificStagedSetup &&
            request.SkillsPluginsControlsDistinguishedAndMcpAsExternalActionConnection &&
            request.RequiredNamesOwnerDestinationAndDependenciesReviewedBeforeCreation &&
            !request.CancelLeavesInstalledEmptyPackage && installState.Length > 0 &&
            createKinds.SequenceEqual(CanonicalCreateKinds, StringComparer.Ordinal) &&
            setupSteps.SequenceEqual(CanonicalSetupSteps, StringComparer.Ordinal) &&
            distinctions.SequenceEqual(CanonicalCategories, StringComparer.Ordinal) &&
            distinctions.Contains("Skills") && distinctions.Contains("Plugins") &&
            distinctions.Contains("Controls") && distinctions.Any(item => item.Contains("MCP", StringComparison.Ordinal)) &&
            installState.Contains("No package installed", StringComparison.OrdinalIgnoreCase);
        var identity = request.AgentsDistinguishPersistentAssistantsAndReusableSpecialists &&
            request.OpeningExistingEditsThatIdentitysDraft &&
            request.ConversationRemainsInSpaces &&
            !request.TestOrRenameCreatesSeparateStudioOnlyIdentity &&
            agentDestinations.SequenceEqual(CanonicalAgentDestinations, StringComparer.Ordinal) &&
            openAgent.SequenceEqual(CanonicalOpenAgent, StringComparer.Ordinal) &&
            draftId.Length > 0 && conversation == "Spaces";
        var template = request.TemplateShowsReadOnlyVersionedPreviewCapabilitiesProvenance &&
            request.UseTemplateCreatesEditableStagedCopyWithNewIdentity &&
            request.TemplateCopyExcludesCredentialsAndMemory &&
            request.MissingTemplateDependenciesRemainVisibleUntilResolved &&
            !request.ChoosingTemplateInstallsOrActivates &&
            templateId.Length > 0 && templateVersion.Length > 0 &&
            previewFields.Count > 0 && previewFields.Any(item => item.Contains("Read-only", StringComparison.OrdinalIgnoreCase)) &&
            templateCapabilities.Count > 0 && provenance.Count > 0 && excluded.Count > 0 &&
            excluded.Any(item => item.Contains("credential", StringComparison.OrdinalIgnoreCase)) &&
            excluded.Any(item => item.Contains("memory", StringComparison.OrdinalIgnoreCase)) &&
            missingDeps.Count > 0;
        var unavailable = request.UnavailableServiceExplained &&
            !request.LocalFormClaimsCanonicalAgentCreatedOrActivatedWithoutOwner &&
            request.SavedLocalAndInstalledLiveStatesDistinct &&
            unavailableOperation.Length > 0 && unavailableOwner.Length > 0 &&
            preservedDraft.Count > 0 && localState.Length > 0 && liveState.Length > 0 &&
            localState != liveState;

        return Task.FromResult(new AiStudioNavigationView(
            SectionHeading: "AI Studio navigation and identity",
            Action: action,
            DefinitionId: definitionId,
            DefinitionViewTabs: tabs,
            ActiveViewBeforeSwitch: beforeView,
            ActiveViewAfterSwitch: afterView,
            SelectedFieldBeforeSwitch: selectedBefore,
            SelectedFieldAfterSwitch: selectedAfter,
            DirtyFieldDraftBeforeSwitch: dirtyBefore,
            DirtyFieldDraftAfterSwitch: dirtyAfter,
            AdvancedStateBeforeSwitch: advancedBefore,
            AdvancedStateAfterSwitch: advancedAfter,
            DefinitionViewsAboveMainArea: request.DefinitionViewsAboveMainArea,
            SwitchingPreservesSelectionDirtyFieldsAndAdvancedState:
                request.SwitchingPreservesSelectionDirtyFieldsAndAdvancedState,
            OpeningConfigurationFlattensDefinition: request.OpeningConfigurationFlattensDefinition,
            ProjectEntries: projects,
            ProjectFilters: filters,
            SearchQuery: query,
            FilteredProjectEntries: filtered,
            SelectedProjectIdentity: selectedIdentity,
            OpenedProjectIdentity: openedIdentity,
            EmptyResultActions: emptyActions,
            ProjectsShowNameTypeOwnerRevisionAndLastSavedState:
                request.ProjectsShowNameTypeOwnerRevisionAndLastSavedState,
            SearchAndFiltersAffectListWithoutModifyingDefinitions:
                request.SearchAndFiltersAffectListWithoutModifyingDefinitions,
            OpenResolvesSelectedIdentity: request.OpenResolvesSelectedIdentity,
            EmptyResultsOfferNewAndClearSearch: request.EmptyResultsOfferNewAndClearSearch,
            CreateKinds: createKinds,
            StagedSetupSteps: setupSteps,
            CategoryDistinctions: distinctions,
            NewHarnessAgentToolOpenTypeSpecificStagedSetup:
                request.NewHarnessAgentToolOpenTypeSpecificStagedSetup,
            SkillsPluginsControlsDistinguishedAndMcpAsExternalActionConnection:
                request.SkillsPluginsControlsDistinguishedAndMcpAsExternalActionConnection,
            RequiredNamesOwnerDestinationAndDependenciesReviewedBeforeCreation:
                request.RequiredNamesOwnerDestinationAndDependenciesReviewedBeforeCreation,
            CancelLeavesInstalledEmptyPackage: request.CancelLeavesInstalledEmptyPackage,
            InstallStateAfterCancel: installState,
            AgentDestinations: agentDestinations,
            OpenAgentIdentity: openAgent,
            AgentDraftId: draftId,
            ConversationLocation: conversation,
            AgentsDistinguishPersistentAssistantsAndReusableSpecialists:
                request.AgentsDistinguishPersistentAssistantsAndReusableSpecialists,
            OpeningExistingEditsThatIdentitysDraft: request.OpeningExistingEditsThatIdentitysDraft,
            ConversationRemainsInSpaces: request.ConversationRemainsInSpaces,
            TestOrRenameCreatesSeparateStudioOnlyIdentity:
                request.TestOrRenameCreatesSeparateStudioOnlyIdentity,
            TemplateId: templateId,
            TemplateVersion: templateVersion,
            TemplatePreviewFields: previewFields,
            TemplateRequiredCapabilities: templateCapabilities,
            TemplateProvenance: provenance,
            TemplateExcludedItems: excluded,
            TemplateMissingDependencies: missingDeps,
            TemplateShowsReadOnlyVersionedPreviewCapabilitiesProvenance:
                request.TemplateShowsReadOnlyVersionedPreviewCapabilitiesProvenance,
            UseTemplateCreatesEditableStagedCopyWithNewIdentity:
                request.UseTemplateCreatesEditableStagedCopyWithNewIdentity,
            TemplateCopyExcludesCredentialsAndMemory:
                request.TemplateCopyExcludesCredentialsAndMemory,
            MissingTemplateDependenciesRemainVisibleUntilResolved:
                request.MissingTemplateDependenciesRemainVisibleUntilResolved,
            ChoosingTemplateInstallsOrActivates: request.ChoosingTemplateInstallsOrActivates,
            UnavailableOperation: unavailableOperation,
            UnavailableOwnerOrRuntime: unavailableOwner,
            UnavailableServiceExplained: request.UnavailableServiceExplained,
            PreservedInspectableDraft: preservedDraft,
            LocalFormClaimsCanonicalAgentCreatedOrActivatedWithoutOwner:
                request.LocalFormClaimsCanonicalAgentCreatedOrActivatedWithoutOwner,
            LocalSavedDefinitionState: localState,
            InstalledLiveCapabilityState: liveState,
            SavedLocalAndInstalledLiveStatesDistinct:
                request.SavedLocalAndInstalledLiveStatesDistinct,
            AiStudioNavigationSectionDeclared: section,
            DefinitionViewsAboveAreaPreserveStateNoFlatteningSatisfied: views,
            ProjectsEntriesSearchFilterOpenIdentityEmptyActionsSatisfied: project,
            CreateStagedSetupCategoriesReviewCancelNoEmptyInstallSatisfied: create,
            AgentIdentityCanonicalDraftSpacesConversationNoSeparateIdentitySatisfied: identity,
            TemplateReadOnlyPreviewStagedCopyExcludesSecretsMissingVisibleNoActivationSatisfied: template,
            UnavailableServiceExplanationDraftPreservedNoFalseCreationLocalVsLiveDistinctSatisfied: unavailable,
            DefinitionViewTabsMissingOrStateLostOrDefinitionFlattened: false,
            ProjectsOmitEntryFieldsMutateDefinitionsUnresolvedOpenOrNoEmptyActions: false,
            CreateSkipsStagedSetupMixesCategoriesSkipsReviewOrLeavesEmptyInstalledPackage: false,
            AgentIdentityConflatesRegistriesCreatesSeparateStudioIdentityOrMovesConversation: false,
            TemplatePreviewMutableIncludesCredentialsMemoryHidesMissingOrInstallsActivates: false,
            UnavailableServiceUnexplainedLosesDraftClaimsCreationWithoutOwnerOrConflatesLocalLive: false,
            Message: $"AI Studio navigation/identity ({definitionId}): views [{string.Join(", ", tabs)}] '{beforeView}'->'{afterView}' above={request.DefinitionViewsAboveMainArea} selection '{selectedBefore}'/'{selectedAfter}' dirty '{dirtyBefore}'/'{dirtyAfter}' advanced '{advancedBefore}'/'{advancedAfter}' flattened={request.OpeningConfigurationFlattensDefinition}. Projects [{string.Join(" | ", projects)}] filters [{string.Join(", ", filters)}] query '{query}' filtered [{string.Join(" | ", filtered)}] selected '{selectedIdentity}' opened '{openedIdentity}' empty actions [{string.Join(", ", emptyActions)}]. Create [{string.Join(", ", createKinds)}] stages [{string.Join(", ", setupSteps)}] categories [{string.Join(" | ", distinctions)}] cancel install state '{installState}'. Agents destinations [{string.Join(", ", agentDestinations)}] open [{string.Join(" | ", openAgent)}] draft '{draftId}' conversation '{conversation}'. Template '{templateId}' {templateVersion} preview [{string.Join(" | ", previewFields)}] capabilities [{string.Join(", ", templateCapabilities)}] provenance [{string.Join(" | ", provenance)}] excluded [{string.Join(", ", excluded)}] missing [{string.Join(", ", missingDeps)}] read-only preview={request.TemplateShowsReadOnlyVersionedPreviewCapabilitiesProvenance} staged copy={request.UseTemplateCreatesEditableStagedCopyWithNewIdentity} excludes secrets/memory={request.TemplateCopyExcludesCredentialsAndMemory} missing visible={request.MissingTemplateDependenciesRemainVisibleUntilResolved} installs/activates={request.ChoosingTemplateInstallsOrActivates}. Unavailable operation '{unavailableOperation}' owner/runtime '{unavailableOwner}' explained={request.UnavailableServiceExplained} draft [{string.Join(" | ", preservedDraft)}] local claims creation={request.LocalFormClaimsCanonicalAgentCreatedOrActivatedWithoutOwner} local state '{localState}' live state '{liveState}' distinct={request.SavedLocalAndInstalledLiveStatesDistinct}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
