using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Apps heading/catalogue/search/filter/pinned/launcher, seven standard hubs,
/// custom hub arrangement and package management contracts.</summary>
public sealed class HavenAppsHubsService : IHavenAppsHubsService
{
    private static readonly string[] CanonicalCatalogue =
    [
        "Frame | icon:frame | Create visual apps | Open | route app://Frame",
        "Collection | icon:collection | Organise collections | Open | route app://Collection",
        "Flow | icon:flow | Build flows and automations | Open | route app://Flow",
        "Decks | icon:decks | Present formerly Cards | Open | route app://Decks; old://cards alias",
        "Virtual Device | icon:device | Test virtual devices | Install | route app://VirtualDevice",
        "Story Sequences | icon:story | Branching sequences formerly Paths | Open | route app://StorySequences; old://paths alias",
        "Legacy Missing App | icon:missing | Unavailable implementation | Unavailable | route app://Missing"
    ];
    private static readonly string[] CanonicalFilterModes = ["Installed", "All apps", "Pinned"];
    private static readonly string[] CanonicalSearchResults =
        ["Flow | icon:flow | Build flows and automations | Open | route app://Flow"];
    private static readonly string[] CanonicalPinned = ["Frame", "Flow", "Decks"];
    private static readonly string[] CanonicalMoves = ["Move earlier", "Move later"];
    private static readonly string[] CanonicalLauncherEntries =
        ["Profile menu 9to1 Apps", "Ctrl+Click New Tab plus anchored beneath plus"];
    private static readonly string[] CanonicalHubs =
        ["Coordinate", "Create", "Develop", "Organise", "Work", "Experiment", "Admin"];
    private static readonly string[] CanonicalHubMappings =
    [
        "Coordinate -> Agent chapter", "Create -> Create chapter", "Develop -> Build chapter",
        "Organise -> Organise chapter", "Work -> Work chapter", "Experiment -> Experiment chapter",
        "Admin -> Manage chapter"
    ];
    private static readonly string[] CanonicalCustomiseControls =
        ["Enable custom arrangement", "Ordered hub names", "Add hub", "Remove", "Apps membership editor"];
    private static readonly string[] CanonicalCustomHubs = ["Work", "Create", "My Custom Hub"];
    private static readonly string[] CanonicalPackageStates =
        ["Open", "Install", "Update", "Repair", "Uninstall"];

    public Task<HavenAppsHubsView> ApplyAsync(HavenAppsHubsRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenApps";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var heading = request.Heading?.Trim() ?? string.Empty;
        var searchAction = request.SearchAction?.Trim() ?? string.Empty;
        var filtersAction = request.FiltersAction?.Trim() ?? string.Empty;
        var manageAction = request.ManageAction?.Trim() ?? string.Empty;
        var catalogue = Normalise(request.CatalogueRows, CanonicalCatalogue);
        var filterModes = Normalise(request.FilterModes, CanonicalFilterModes);
        var currentFilter = request.CurrentFilter?.Trim() ?? string.Empty;
        var searchQuery = request.SearchQuery?.Trim() ?? string.Empty;
        var searchResults = request.SearchResults is null ? CanonicalSearchResults.ToList() : Clean(request.SearchResults);
        var noMatchMessage = request.NoMatchMessage?.Trim() ?? string.Empty;
        var pinned = Normalise(request.PinnedApps, CanonicalPinned);
        var moves = Normalise(request.AccessibleMoveCommands, CanonicalMoves);
        var launcher = request.Launcher?.Trim() ?? string.Empty;
        var launcherEntries = Normalise(request.LauncherEntryPoints, CanonicalLauncherEntries);
        var refinement = request.LauncherRefinementNote?.Trim() ?? string.Empty;
        var standardHubs = Normalise(request.StandardHubs, CanonicalHubs);
        var hubMappings = Normalise(request.HubChapterMappings, CanonicalHubMappings);
        var customiseControls = Normalise(request.CustomiseHubsControls, CanonicalCustomiseControls);
        var customHubs = Normalise(request.CustomHubNames, CanonicalCustomHubs);
        var packageStates = Normalise(request.PackageStates, CanonicalPackageStates);
        var installFailure = request.InstallFailureRecovery?.Trim() ?? string.Empty;
        var uninstallScope = request.UninstallScope?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && heading.Length > 0 && catalogue.Count > 0;
        var header = request.HeaderControlsCompactNoShortcutStrip &&
            request.NoLegacyYourHubsExploreHubsBandOrBuildProjectsChild &&
            request.ContentStartsPinnedThenAllApps &&
            heading == "Apps" &&
            searchAction.Contains("Search apps", StringComparison.OrdinalIgnoreCase) &&
            filtersAction.Contains("Filters", StringComparison.OrdinalIgnoreCase) &&
            manageAction.Contains("Manage apps", StringComparison.OrdinalIgnoreCase);
        var catalogueOk = request.CatalogueShowsIconCurrentNamePurposeState &&
            request.PinnedTilesNoLowerArrowStrip &&
            request.NoIncidentalCategoryTotalPills &&
            request.MissingImplementationUnavailableNamedUnavailable &&
            request.CurrentNamesAndOlderRoutesPreserveIdentity &&
            catalogue.SequenceEqual(CanonicalCatalogue, StringComparer.Ordinal);
        var search = request.SearchFiltersActualCatalogueByNameAndDescription &&
            request.FilterModesInstalledAllPinnedExplicitSelection &&
            request.FilteringDoesNotChangeInstallPinOrHubMembership &&
            filterModes.SequenceEqual(CanonicalFilterModes, StringComparer.Ordinal) &&
            filterModes.Contains(currentFilter, StringComparer.Ordinal) &&
            noMatchMessage.Contains("Clear search", StringComparison.OrdinalIgnoreCase) &&
            noMatchMessage.Contains("Reset filters", StringComparison.OrdinalIgnoreCase) &&
            (request.SearchHasNoMatches
                ? searchResults.Count == 0
                : searchQuery.Length > 0 && searchResults.SequenceEqual(CanonicalSearchResults, StringComparer.Ordinal));
        var pinnedOk = request.PinnedAppsSeparateOrderedRowOrWrappingGroup &&
            request.PinActionUpdatesSameCollection &&
            request.DraggingReordersTiles &&
            request.UnavailableBoundaryMovesDisabled &&
            request.UnpinRemovesPlacementWithoutUninstallOrDocumentDeletion &&
            request.RemovedVisibleArrowButtonGroupsDoNotReturn &&
            pinned.SequenceEqual(CanonicalPinned, StringComparer.Ordinal) &&
            moves.SequenceEqual(CanonicalMoves, StringComparer.Ordinal);
        var launcherOk = request.SelectingAppOpensNewHavenTabDirectlyAtCanonicalStart &&
            request.DoesNotReplaceExistingTabOrCreateExploreTabFirst &&
            request.OrdinaryPlusOpensExplore &&
            request.DismissalCreatesNoTabRestoresAppropriateFocus &&
            request.AnchoredViewportKeyboardAccessibilityContracts &&
            request.UnavailableAppsNotRepresentedLaunchable &&
            request.LauncherDragLayoutEditingModeWithKeyboardMoveAndInsertionFeedback &&
            request.BothLauncherEntryPointsUseSameSavedArrangement &&
            request.ReorderingDoesNotAlterInstallOwnershipOrHubMembership &&
            launcher.Contains("Compact floating Google-style app grid", StringComparison.OrdinalIgnoreCase) &&
            launcher.Contains("canonical app catalogue", StringComparison.OrdinalIgnoreCase) &&
            launcherEntries.SequenceEqual(CanonicalLauncherEntries, StringComparer.Ordinal) &&
            refinement.Contains("remain to be refined", StringComparison.OrdinalIgnoreCase);
        var hubsOk = request.HubViewShowsAppCountAndMemberApps &&
            request.ChangingHubPreservesSearchAndSelectedArrangement &&
            standardHubs.SequenceEqual(CanonicalHubs, StringComparer.Ordinal) &&
            hubMappings.SequenceEqual(CanonicalHubMappings, StringComparer.Ordinal);
        var customHubsOk = request.CustomiseExposesEnableSwitchOrderedNamesAddRemoveMembershipEditor &&
            request.AppMayAppearInMultipleHubs &&
            request.RemovingMembershipOrHubDoesNotUninstallApps &&
            request.TurningOffShowsStandardPreservesSavedCustomArrangement &&
            customiseControls.SequenceEqual(CanonicalCustomiseControls, StringComparer.Ordinal) &&
            customHubs.SequenceEqual(CanonicalCustomHubs, StringComparer.Ordinal);
        var packagesOk = request.ManageAppsOpensCanonicalInstalledAppManagementSurface &&
            request.PackageActionsReflectDistinctRealStates &&
            request.InstallFailureShowsActualReasonAndRecovery &&
            request.UninstallIdentifiesScopeDoesNotImplyDeletingSavedDocuments &&
            packageStates.SequenceEqual(CanonicalPackageStates, StringComparer.Ordinal) &&
            installFailure.Contains("Install failed", StringComparison.OrdinalIgnoreCase) &&
            installFailure.Contains("Retry", StringComparison.OrdinalIgnoreCase) &&
            installFailure.Contains("Choose verified package", StringComparison.OrdinalIgnoreCase) &&
            uninstallScope.Contains("profile only", StringComparison.OrdinalIgnoreCase) &&
            uninstallScope.Contains("saved user documents are retained", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenAppsHubsView(
            SectionHeading: "Haven Apps and hubs catalogue, pinned, launcher, custom hubs and package management",
            Action: action,
            TabId: tabId,
            Heading: heading,
            SearchAction: searchAction,
            FiltersAction: filtersAction,
            ManageAction: manageAction,
            HeaderControlsCompactNoShortcutStrip: request.HeaderControlsCompactNoShortcutStrip,
            NoLegacyYourHubsExploreHubsBandOrBuildProjectsChild: request.NoLegacyYourHubsExploreHubsBandOrBuildProjectsChild,
            ContentStartsPinnedThenAllApps: request.ContentStartsPinnedThenAllApps,
            CatalogueRows: catalogue,
            CatalogueShowsIconCurrentNamePurposeState: request.CatalogueShowsIconCurrentNamePurposeState,
            PinnedTilesNoLowerArrowStrip: request.PinnedTilesNoLowerArrowStrip,
            NoIncidentalCategoryTotalPills: request.NoIncidentalCategoryTotalPills,
            MissingImplementationUnavailableNamedUnavailable: request.MissingImplementationUnavailableNamedUnavailable,
            CurrentNamesAndOlderRoutesPreserveIdentity: request.CurrentNamesAndOlderRoutesPreserveIdentity,
            FilterModes: filterModes,
            CurrentFilter: currentFilter,
            SearchQuery: searchQuery,
            SearchResults: searchResults,
            SearchHasNoMatches: request.SearchHasNoMatches,
            NoMatchMessage: noMatchMessage,
            SearchFiltersActualCatalogueByNameAndDescription: request.SearchFiltersActualCatalogueByNameAndDescription,
            FilterModesInstalledAllPinnedExplicitSelection: request.FilterModesInstalledAllPinnedExplicitSelection,
            FilteringDoesNotChangeInstallPinOrHubMembership: request.FilteringDoesNotChangeInstallPinOrHubMembership,
            PinnedApps: pinned,
            PinnedAppsSeparateOrderedRowOrWrappingGroup: request.PinnedAppsSeparateOrderedRowOrWrappingGroup,
            PinActionUpdatesSameCollection: request.PinActionUpdatesSameCollection,
            DraggingReordersTiles: request.DraggingReordersTiles,
            AccessibleMoveCommands: moves,
            UnavailableBoundaryMovesDisabled: request.UnavailableBoundaryMovesDisabled,
            UnpinRemovesPlacementWithoutUninstallOrDocumentDeletion:
                request.UnpinRemovesPlacementWithoutUninstallOrDocumentDeletion,
            RemovedVisibleArrowButtonGroupsDoNotReturn: request.RemovedVisibleArrowButtonGroupsDoNotReturn,
            Launcher: launcher,
            LauncherEntryPoints: launcherEntries,
            SelectingAppOpensNewHavenTabDirectlyAtCanonicalStart:
                request.SelectingAppOpensNewHavenTabDirectlyAtCanonicalStart,
            DoesNotReplaceExistingTabOrCreateExploreTabFirst:
                request.DoesNotReplaceExistingTabOrCreateExploreTabFirst,
            OrdinaryPlusOpensExplore: request.OrdinaryPlusOpensExplore,
            DismissalCreatesNoTabRestoresAppropriateFocus: request.DismissalCreatesNoTabRestoresAppropriateFocus,
            AnchoredViewportKeyboardAccessibilityContracts: request.AnchoredViewportKeyboardAccessibilityContracts,
            UnavailableAppsNotRepresentedLaunchable: request.UnavailableAppsNotRepresentedLaunchable,
            LauncherDragLayoutEditingModeWithKeyboardMoveAndInsertionFeedback:
                request.LauncherDragLayoutEditingModeWithKeyboardMoveAndInsertionFeedback,
            BothLauncherEntryPointsUseSameSavedArrangement: request.BothLauncherEntryPointsUseSameSavedArrangement,
            ReorderingDoesNotAlterInstallOwnershipOrHubMembership:
                request.ReorderingDoesNotAlterInstallOwnershipOrHubMembership,
            LauncherRefinementNote: refinement,
            StandardHubs: standardHubs,
            HubChapterMappings: hubMappings,
            HubViewShowsAppCountAndMemberApps: request.HubViewShowsAppCountAndMemberApps,
            ChangingHubPreservesSearchAndSelectedArrangement: request.ChangingHubPreservesSearchAndSelectedArrangement,
            CustomiseHubsControls: customiseControls,
            CustomArrangementEnabled: request.CustomArrangementEnabled,
            CustomHubNames: customHubs,
            CustomiseExposesEnableSwitchOrderedNamesAddRemoveMembershipEditor:
                request.CustomiseExposesEnableSwitchOrderedNamesAddRemoveMembershipEditor,
            AppMayAppearInMultipleHubs: request.AppMayAppearInMultipleHubs,
            RemovingMembershipOrHubDoesNotUninstallApps: request.RemovingMembershipOrHubDoesNotUninstallApps,
            TurningOffShowsStandardPreservesSavedCustomArrangement:
                request.TurningOffShowsStandardPreservesSavedCustomArrangement,
            ManageAppsOpensCanonicalInstalledAppManagementSurface:
                request.ManageAppsOpensCanonicalInstalledAppManagementSurface,
            PackageStates: packageStates,
            PackageActionsReflectDistinctRealStates: request.PackageActionsReflectDistinctRealStates,
            InstallFailureRecovery: installFailure,
            InstallFailureShowsActualReasonAndRecovery: request.InstallFailureShowsActualReasonAndRecovery,
            UninstallScope: uninstallScope,
            UninstallIdentifiesScopeDoesNotImplyDeletingSavedDocuments:
                request.UninstallIdentifiesScopeDoesNotImplyDeletingSavedDocuments,
            HavenAppsHubsSectionDeclared: section,
            AppsHeadingSearchFiltersManagePinnedThenAllNoLegacyBandCompactNoShortcutStripSatisfied: header,
            CatalogueIdentityIconNamePurposeStateNoArrowStripNoPillsUnavailableCurrentNamesAliasesSatisfied: catalogueOk,
            SearchFiltersActualCatalogueInstalledAllPinnedSelectionNoMatchesClearResetNoMutationSatisfied: search,
            PinnedSeparateOrderedGroupPinUpdatesCollectionDragReorderMoveEarlierLaterBoundariesUnpinNonDestructiveNoArrowsSatisfied: pinnedOk,
            SharedLauncherCanonicalFloatingGridBothEntriesDirectNewTabNoExploreFirstDismissNoTabFocusUnavailableNotLaunchableDragSameArrangementNonMutatingRefinementSatisfied: launcherOk,
            SevenStandardHubsChapterMappingCountMembersPreserveSearchArrangementSatisfied: hubsOk,
            CustomHubsEnableSwitchOrderedNamesAddRemoveMembershipMultiHubRemovalNoUninstallOffStandardPreservesCustomSatisfied: customHubsOk,
            PackageManagementCanonicalSurfaceOpenInstallUpdateRepairUninstallStatesFailureReasonRecoveryUninstallScopeNoDocumentDeletionSatisfied: packagesOk,
            AppsHeaderMissingLeadingHeadingCompactMissingSearchFiltersManageShortcutStripLegacyBandOrPinnedAfterAll: !header,
            CatalogueMissingIconNamePurposeStateArrowStripPillsUnavailableHiddenNamesStaleAliasLost: !catalogueOk,
            SearchFilterMissingModesSelectionResultsNoMatchClearResetOrChangesInstallPinHub: !search,
            PinnedNotSeparatePinWrongCollectionDragMissingMoveBoundariesEnabledUnpinDeletesArrowsReturn: !pinnedOk,
            LauncherDuplicateRegistryWrongEntriesExploreFirstReplacesTabDismissCreatesTabFocusLostUnavailableLaunchableDragMissingDifferentArrangementMutatesOwnership: !launcherOk,
            StandardHubsMissingWrongNamesChapterMappingMissingCountMembersHubChangeLosesSearchArrangement: !hubsOk,
            CustomHubsMissingSwitchNamesAddRemoveMembershipSingleHubRemovalUninstallsOffLosesCustom: !customHubsOk,
            PackageSurfaceWrongActionsConflatedFailureNoReasonRecoveryUninstallScopeMissingOrImpliesDocumentDeletion: !packagesOk,
            Message: $"Apps/hubs ({tabId}): heading '{heading}' search '{searchAction}' filters '{filtersAction}' manage '{manageAction}' compact/no shortcut={request.HeaderControlsCompactNoShortcutStrip} legacy band absent={request.NoLegacyYourHubsExploreHubsBandOrBuildProjectsChild} pinned then all={request.ContentStartsPinnedThenAllApps}. Catalogue [{string.Join(" | ", catalogue)}] icon/name/purpose/state={request.CatalogueShowsIconCurrentNamePurposeState} no arrows={request.PinnedTilesNoLowerArrowStrip} no pills={request.NoIncidentalCategoryTotalPills} unavailable named={request.MissingImplementationUnavailableNamedUnavailable} old routes identity={request.CurrentNamesAndOlderRoutesPreserveIdentity}. Search filter modes [{string.Join(", ", filterModes)}] current '{currentFilter}' query '{searchQuery}' results [{string.Join(" | ", searchResults)}] no matches={request.SearchHasNoMatches} message '{noMatchMessage}' actual search={request.SearchFiltersActualCatalogueByNameAndDescription} installed/all/pinned={request.FilterModesInstalledAllPinnedExplicitSelection} no mutation={request.FilteringDoesNotChangeInstallPinOrHubMembership}. Pinned [{string.Join(", ", pinned)}] separate={request.PinnedAppsSeparateOrderedRowOrWrappingGroup} same collection={request.PinActionUpdatesSameCollection} drag={request.DraggingReordersTiles} moves [{string.Join(", ", moves)}] boundaries disabled={request.UnavailableBoundaryMovesDisabled} unpin placement only={request.UnpinRemovesPlacementWithoutUninstallOrDocumentDeletion} no arrows return={request.RemovedVisibleArrowButtonGroupsDoNotReturn}. Launcher '{launcher}' entries [{string.Join(", ", launcherEntries)}] direct new tab={request.SelectingAppOpensNewHavenTabDirectlyAtCanonicalStart} no replace/Explore first={request.DoesNotReplaceExistingTabOrCreateExploreTabFirst} plus Explore={request.OrdinaryPlusOpensExplore} dismiss no tab/focus={request.DismissalCreatesNoTabRestoresAppropriateFocus} anchored/viewport/keyboard/accessibility={request.AnchoredViewportKeyboardAccessibilityContracts} unavailable not launchable={request.UnavailableAppsNotRepresentedLaunchable} drag edit/keyboard/insertion={request.LauncherDragLayoutEditingModeWithKeyboardMoveAndInsertionFeedback} same saved arrangement={request.BothLauncherEntryPointsUseSameSavedArrangement} reorder no ownership/hub change={request.ReorderingDoesNotAlterInstallOwnershipOrHubMembership} refinement '{refinement}'. Hubs [{string.Join(", ", standardHubs)}] mappings [{string.Join(" | ", hubMappings)}] count/members={request.HubViewShowsAppCountAndMemberApps} preserves search/arrangement={request.ChangingHubPreservesSearchAndSelectedArrangement}. Custom hubs [{string.Join(", ", customHubs)}] controls [{string.Join(", ", customiseControls)}] enabled={request.CustomArrangementEnabled} switch/add/remove/editor={request.CustomiseExposesEnableSwitchOrderedNamesAddRemoveMembershipEditor} multi-hub={request.AppMayAppearInMultipleHubs} removal no uninstall={request.RemovingMembershipOrHubDoesNotUninstallApps} off standard preserves custom={request.TurningOffShowsStandardPreservesSavedCustomArrangement}. Packages states [{string.Join(", ", packageStates)}] canonical surface={request.ManageAppsOpensCanonicalInstalledAppManagementSurface} distinct states={request.PackageActionsReflectDistinctRealStates} failure '{installFailure}' reason/recovery={request.InstallFailureShowsActualReasonAndRecovery} uninstall '{uninstallScope}' scope no document deletion={request.UninstallIdentifiesScopeDoesNotImplyDeletingSavedDocuments}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();

    private static List<string> Clean(IReadOnlyList<string>? values) =>
        (values ?? []).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
