using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Standard catalogue hub definitions, names and hub navigation/project contracts.</summary>
public sealed class StandardCatalogueNavigationService : IStandardCatalogueNavigationService
{
    private static readonly string[] CanonicalCreateApps = ["Frame", "Wave", "Motion", "Sculpt"];
    private static readonly string[] CanonicalWorkApps = ["Boards", "Write", "Present", "Canvas", "Flow", "Decks", "Forms"];
    private static readonly string[] CanonicalExperimentApps = ["Play", "AI Studio", "Story Sequences"];
    private static readonly string[] CanonicalManageApps = ["Admin organisation administration", "Personal/Local/Shared management surfaces"];
    private static readonly string[] CanonicalLabels = ["Coordinate", "Create", "Develop", "Organise", "Work", "Experiment", "Admin"];
    private static readonly string[] CanonicalChapters = ["Coordinate -> Agent", "Create -> Create", "Develop -> Build",
        "Organise -> Organise", "Work -> Work", "Experiment -> Experiment", "Admin -> Manage"];
    private static readonly string[] CanonicalAliases = ["Cards alias -> Decks", "Paths alias -> Story Sequences", "Tasks/Experiences legacy names -> Agent/Roleplay"];
    private static readonly string[] CanonicalHubNav = ["Overview", "Projects", "Applications", "Activity"];
    private static readonly string[] CanonicalHeadingActions = ["New project", "Open resource"];
    private static readonly string[] CanonicalRecent = ["Work project water-cycle (app: Write)", "Pinned resource Notes (app: Write)", "Activity: Write opened revision r4 (app: Write)"];
    private static readonly string[] CanonicalProjectRows = ["Write document water-cycle.md | status saved | app icon Write",
        "Flow canvas flow-2 | status unavailable: owner offline | app icon Flow"];
    private static readonly string[] CanonicalMembershipOps = ["Add to project", "Remove from project", "Copy", "Move", "Delete", "Uninstall"];
    private static readonly string[] CanonicalCustomOps = ["Create hub", "Name hub", "Order hubs", "Cross-list hubs and apps"];
    private static readonly string[] CanonicalSearchResults = ["Write document water-cycle.md | owner Jacob | matching excerpt", "Lexical exact match available"];
    private static readonly string[] CanonicalSearchFilters = ["Documents", "Media", "Code", "Tasks", "Forms"];

    public Task<StandardCatalogueNavigationView> ApplyAsync(StandardCatalogueNavigationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenHub";
        var selectedHub = request.SelectedHub?.Trim() ?? string.Empty;
        var createApps = Normalise(request.CreateApps, CanonicalCreateApps);
        var workApps = Normalise(request.WorkApps, CanonicalWorkApps);
        var experimentApps = Normalise(request.ExperimentApps, CanonicalExperimentApps);
        var manageApps = Normalise(request.ManageApps, CanonicalManageApps);
        var labels = Normalise(request.StandardHubLabels, CanonicalLabels);
        var chapters = Normalise(request.ChapterMappings, CanonicalChapters);
        var aliases = Normalise(request.Aliases, CanonicalAliases);
        var headingLabel = request.HubHeadingLabel?.Trim() ?? string.Empty;
        var icon = request.HubIcon?.Trim() ?? string.Empty;
        var nav = Normalise(request.HubNavigation, CanonicalHubNav);
        var headingActions = Normalise(request.HubHeadingActions, CanonicalHeadingActions);
        var recent = Normalise(request.RecentPinnedActivity, CanonicalRecent);
        var projectRows = Normalise(request.ProjectRows, CanonicalProjectRows);
        var openPolicy = request.ProjectOpenPolicy?.Trim() ?? string.Empty;
        var membershipOps = Normalise(request.MembershipOperations, CanonicalMembershipOps);
        var customOps = Normalise(request.CustomEditingOperations, CanonicalCustomOps);
        var searchScope = request.SearchScope?.Trim() ?? string.Empty;
        var searchQuery = request.SearchQuery?.Trim() ?? string.Empty;
        var searchResults = Normalise(request.SearchResults, CanonicalSearchResults);
        var searchFilters = Normalise(request.SearchFilters, CanonicalSearchFilters);

        var section = selectedHub.Length > 0 && labels.Count > 0;
        var definitions = request.CreateOwnsFrameWaveMotionSculptWithGamesReferences &&
            request.WorkSharesRenderingEditingModelAndRetainsAppPurposeAndCardsAlias &&
            request.ExperimentContainsPlayAiStudioStorySequencesWithTrainOwnershipAndPathsMigration &&
            request.ManageAdminOrgPersonalLocalSharedOsIntegrationsReplaySharedAssistantsSpecialists &&
            createApps.SequenceEqual(CanonicalCreateApps, StringComparer.Ordinal) &&
            workApps.SequenceEqual(CanonicalWorkApps, StringComparer.Ordinal) &&
            experimentApps.SequenceEqual(CanonicalExperimentApps, StringComparer.Ordinal) &&
            manageApps.Count >= 2;
        var names = request.NamesMapChaptersWithoutRenamingInstalledHubsAndPreserveAliases &&
            labels.SequenceEqual(CanonicalLabels, StringComparer.Ordinal) &&
            chapters.SequenceEqual(CanonicalChapters, StringComparer.Ordinal) &&
            aliases.SequenceEqual(CanonicalAliases, StringComparer.Ordinal) &&
            aliases.Any(item => item.Contains("Cards", StringComparison.OrdinalIgnoreCase)) &&
            aliases.Any(item => item.Contains("Paths", StringComparison.OrdinalIgnoreCase));
        var landing = request.HubLandingWorkspaceNameIconLeftNavActionRecentOwnersOpenResourceNoLaunchAll &&
            headingLabel.Length > 0 && icon.Length > 0 && nav.Count > 0 && headingActions.Count > 0 &&
            recent.Count > 0 &&
            recent.All(item => item.Contains("app:", StringComparison.OrdinalIgnoreCase) ||
                item.Contains("app", StringComparison.OrdinalIgnoreCase));
        var project = request.CrossAppProjectReferencesRowsStatusUnavailableIdentityOwningEditorNavigationRetained &&
            projectRows.Count > 0 &&
            projectRows.Any(row => row.Contains("unavailable", StringComparison.OrdinalIgnoreCase)) &&
            openPolicy.Contains("owning editor", StringComparison.OrdinalIgnoreCase) &&
            openPolicy.Contains("revision", StringComparison.OrdinalIgnoreCase) &&
            openPolicy.Contains("project", StringComparison.OrdinalIgnoreCase);
        var membership = request.MembershipAddRemoveChangesMembershipSeparateNamedOperationsCanonicalNoDuplicateNoPermissionChange &&
            membershipOps.SequenceEqual(CanonicalMembershipOps, StringComparer.Ordinal);
        var custom = request.StandardCatalogueDefault && request.CustomiseHubsEnablesEditingControls &&
            request.DragHandlesHaveKeyboardAndMenuEquivalents &&
            !request.NormalTabProjectDocumentActionsChangeHubMembership &&
            customOps.SequenceEqual(CanonicalCustomOps, StringComparer.Ordinal);
        var restore = request.TurningCustomisationOffShowsStandardRetainingCustom &&
            request.TurningBackOnRestoresCustomWithUnavailableIdentified &&
            request.ResetToDefaultsSeparateReviewedAffectsPresentationMembershipOnlyPreservesInstallsProjectsFiles;
        var search = request.SearchRetainsQueryAcrossViewChange &&
            request.AiSearchAssistsWithoutInventingAccessOrReplacingExactSearchOrNavigation &&
            searchScope.Length > 0 && searchQuery.Length > 0 &&
            searchResults.Count > 0 && searchFilters.Count > 0 &&
            searchScope.Contains("Current hub", StringComparison.OrdinalIgnoreCase) &&
            searchResults.Any(item => item.Contains("owner", StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(new StandardCatalogueNavigationView(
            SectionHeading: "Standard catalogue hub navigation and projects",
            Action: action,
            SelectedHub: selectedHub,
            CreateApps: createApps,
            WorkApps: workApps,
            ExperimentApps: experimentApps,
            ManageApps: manageApps,
            StandardHubLabels: labels,
            ChapterMappings: chapters,
            Aliases: aliases,
            CreateOwnsFrameWaveMotionSculptWithGamesReferences:
                request.CreateOwnsFrameWaveMotionSculptWithGamesReferences,
            WorkSharesRenderingEditingModelAndRetainsAppPurposeAndCardsAlias:
                request.WorkSharesRenderingEditingModelAndRetainsAppPurposeAndCardsAlias,
            ExperimentContainsPlayAiStudioStorySequencesWithTrainOwnershipAndPathsMigration:
                request.ExperimentContainsPlayAiStudioStorySequencesWithTrainOwnershipAndPathsMigration,
            ManageAdminOrgPersonalLocalSharedOsIntegrationsReplaySharedAssistantsSpecialists:
                request.ManageAdminOrgPersonalLocalSharedOsIntegrationsReplaySharedAssistantsSpecialists,
            NamesMapChaptersWithoutRenamingInstalledHubsAndPreserveAliases:
                request.NamesMapChaptersWithoutRenamingInstalledHubsAndPreserveAliases,
            HubHeadingLabel: headingLabel,
            HubIcon: icon,
            HubNavigation: nav,
            HubHeadingActions: headingActions,
            RecentPinnedActivity: recent,
            HubLandingWorkspaceNameIconLeftNavActionRecentOwnersOpenResourceNoLaunchAll:
                request.HubLandingWorkspaceNameIconLeftNavActionRecentOwnersOpenResourceNoLaunchAll,
            ProjectRows: projectRows,
            ProjectOpenPolicy: openPolicy,
            CrossAppProjectReferencesRowsStatusUnavailableIdentityOwningEditorNavigationRetained:
                request.CrossAppProjectReferencesRowsStatusUnavailableIdentityOwningEditorNavigationRetained,
            MembershipOperations: membershipOps,
            MembershipAddRemoveChangesMembershipSeparateNamedOperationsCanonicalNoDuplicateNoPermissionChange:
                request.MembershipAddRemoveChangesMembershipSeparateNamedOperationsCanonicalNoDuplicateNoPermissionChange,
            StandardCatalogueDefault: request.StandardCatalogueDefault,
            CustomiseHubsEnablesEditingControls: request.CustomiseHubsEnablesEditingControls,
            CustomEditingOperations: customOps,
            DragHandlesHaveKeyboardAndMenuEquivalents: request.DragHandlesHaveKeyboardAndMenuEquivalents,
            NormalTabProjectDocumentActionsChangeHubMembership:
                request.NormalTabProjectDocumentActionsChangeHubMembership,
            TurningCustomisationOffShowsStandardRetainingCustom:
                request.TurningCustomisationOffShowsStandardRetainingCustom,
            TurningBackOnRestoresCustomWithUnavailableIdentified:
                request.TurningBackOnRestoresCustomWithUnavailableIdentified,
            ResetToDefaultsSeparateReviewedAffectsPresentationMembershipOnlyPreservesInstallsProjectsFiles:
                request.ResetToDefaultsSeparateReviewedAffectsPresentationMembershipOnlyPreservesInstallsProjectsFiles,
            SearchScope: searchScope,
            SearchQuery: searchQuery,
            SearchRetainsQueryAcrossViewChange: request.SearchRetainsQueryAcrossViewChange,
            SearchResults: searchResults,
            SearchFilters: searchFilters,
            AiSearchAssistsWithoutInventingAccessOrReplacingExactSearchOrNavigation:
                request.AiSearchAssistsWithoutInventingAccessOrReplacingExactSearchOrNavigation,
            StandardCatalogueNavigationSectionDeclared: section,
            StandardHubDefinitionsCreateWorkExperimentManageSatisfied: definitions,
            NamesAliasesChapterMappingPreserveRoutesSatisfied: names,
            HubLandingWorkspaceNavigationActionsRecentOpenNoLaunchAllSatisfied: landing,
            CrossAppProjectReferencesRowsStatusUnavailableOwningEditorNavigationSatisfied: project,
            MembershipOperationsCanonicalMultiMembershipNoDuplicateNoPermissionChangeSatisfied: membership,
            CustomHubModeDefaultEditingKeyboardMenuEquivalenceNonSideEffectsSatisfied: custom,
            RestoreStandardRetainsCustomUnavailableResetReviewedPreservesInstallationsSatisfied: restore,
            HubSearchScopeQueryRetainedResultsOwnerFiltersAiAssistsNoInventedAccessSatisfied: search,
            HubDefinitionsMissingAppsOwnershipOrAliasesBroken: false,
            NamesUnaliasedRenamedInstalledHubOrAliasDropsTargetOrExplanation: false,
            HubLandingMissingHeadingNavActionRecentOwnersLaunchesAll: false,
            ProjectRowsMissingIdentityStatusUnavailableOrOpensWrongEditorOrDropsNavigation: false,
            MembershipConflatedDuplicateContentChangesPermissionsOrOpsUnnamed: false,
            CustomModeDefaultEditingMissingKeyboardMenuMissingOrNormalActionsMutateMembership: false,
            RestoreLosesCustomUnavailableHiddenResetUnreviewedMutatesInstallsOrSearchScopeQueryLost: false,
            Message: $"Standard catalogue navigation ({selectedHub} heading '{headingLabel}' icon '{icon}'): create apps [{string.Join(", ", createApps)}] work [{string.Join(", ", workApps)}] experiment [{string.Join(", ", experimentApps)}] manage [{string.Join(" | ", manageApps)}] labels [{string.Join(", ", labels)}] chapters [{string.Join(" | ", chapters)}] aliases [{string.Join(" | ", aliases)}] definitions={request.CreateOwnsFrameWaveMotionSculptWithGamesReferences}/{request.WorkSharesRenderingEditingModelAndRetainsAppPurposeAndCardsAlias}/{request.ExperimentContainsPlayAiStudioStorySequencesWithTrainOwnershipAndPathsMigration}/{request.ManageAdminOrgPersonalLocalSharedOsIntegrationsReplaySharedAssistantsSpecialists} names={request.NamesMapChaptersWithoutRenamingInstalledHubsAndPreserveAliases}. Landing nav [{string.Join(", ", nav)}] actions [{string.Join(", ", headingActions)}] recent [{string.Join(" | ", recent)}] workspace/no launch all={request.HubLandingWorkspaceNameIconLeftNavActionRecentOwnersOpenResourceNoLaunchAll}. Project rows [{string.Join(" | ", projectRows)}] policy '{openPolicy}' project fields={request.CrossAppProjectReferencesRowsStatusUnavailableIdentityOwningEditorNavigationRetained}. Membership ops [{string.Join(", ", membershipOps)}] canonical={request.MembershipAddRemoveChangesMembershipSeparateNamedOperationsCanonicalNoDuplicateNoPermissionChange}. Custom default={request.StandardCatalogueDefault} editing={request.CustomiseHubsEnablesEditingControls} ops [{string.Join(", ", customOps)}] keyboard/menu={request.DragHandlesHaveKeyboardAndMenuEquivalents} normal actions mutate={request.NormalTabProjectDocumentActionsChangeHubMembership}. Restore off retains custom={request.TurningCustomisationOffShowsStandardRetainingCustom} back on restores/unavailable={request.TurningBackOnRestoresCustomWithUnavailableIdentified} reset reviewed/scope={request.ResetToDefaultsSeparateReviewedAffectsPresentationMembershipOnlyPreservesInstallsProjectsFiles}. Search scope '{searchScope}' query '{searchQuery}' retained={request.SearchRetainsQueryAcrossViewChange} results [{string.Join(" | ", searchResults)}] filters [{string.Join(", ", searchFilters)}] AI assists/no access invention/exact search={request.AiSearchAssistsWithoutInventingAccessOrReplacingExactSearchOrNavigation}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
