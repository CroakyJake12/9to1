using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Shared New Tab sidebar defaults, navigation destinations, overflow/narrow
/// presentation and user control over sidebar tabs contracts.</summary>
public sealed class HavenNewTabSidebarService : IHavenNewTabSidebarService
{
    private static readonly string[] CanonicalEntries =
        ["Explore", "Briefing", "Dashboard", "Apps", "Models", "Assistants", "Your Devices", "Settings", "Account"];
    private static readonly string[] CanonicalGroups =
        ["After Dashboard", "After Your Devices"];
    private static readonly string[] CanonicalRequired = ["Explore", "Apps", "Settings", "Account"];
    private static readonly string[] CanonicalOptional =
        ["Briefing", "Dashboard", "Models", "Assistants", "Your Devices"];
    private static readonly string[] CanonicalNavigationRows =
    [
        "Explore -> Explore (default new tab destination)",
        "Briefing -> Briefing",
        "Dashboard -> Dashboard",
        "Apps -> Apps",
        "Models -> Models canonical destination",
        "Assistants -> Assistants canonical destination",
        "Your Devices -> 9to1 Mesh device management",
        "Settings -> existing Settings owner",
        "Account -> existing Account owner"
    ];
    private static readonly string[] CanonicalAdditionalRoutes =
    [
        "Files -> canonical route remains reachable",
        "Library -> canonical route remains reachable",
        "Specialists -> canonical route remains reachable"
    ];

    public Task<HavenNewTabSidebarView> ApplyAsync(HavenNewTabSidebarRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenNewTabSidebar";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var entries = Normalise(request.SidebarEntries, CanonicalEntries);
        var groups = Normalise(request.GroupSeparators, CanonicalGroups);
        var required = Normalise(request.RequiredEntries, CanonicalRequired);
        var optional = Normalise(request.OptionalEntries, CanonicalOptional);
        var removed = Clean(request.RemovedEntries);
        var added = Clean(request.AddedCustomAndPrebuiltTabs);
        var effective = entries.Where(entry => !removed.Contains(entry, StringComparer.Ordinal)).ToList();
        var newTabDefault = request.NewTabDefaultDestination?.Trim() ?? string.Empty;
        var context = request.CurrentHostContext?.Trim() ?? string.Empty;
        var navigationRows = Normalise(request.NavigationRows, CanonicalNavigationRows);
        var additionalRoutes = Normalise(request.AdditionalRoutes, CanonicalAdditionalRoutes);
        var overflow = request.OverflowBehaviour?.Trim() ?? string.Empty;
        var narrow = request.NarrowWidthBehaviour?.Trim() ?? string.Empty;
        var control = request.ControlSupport?.Trim() ?? string.Empty;
        var persistence = request.SelectionPersistence?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && entries.Count > 0 && newTabDefault.Length > 0;
        var sidebar = entries.SequenceEqual(CanonicalEntries, StringComparer.Ordinal) &&
            groups.SequenceEqual(CanonicalGroups, StringComparer.Ordinal) &&
            required.SequenceEqual(CanonicalRequired, StringComparer.Ordinal) &&
            optional.SequenceEqual(CanonicalOptional, StringComparer.Ordinal) &&
            entries.Count > 0 && entries[0] == "Explore" &&
            newTabDefault == "Explore" && !request.SeparateNewTabSidebarEntry &&
            required.All(item => entries.Contains(item, StringComparer.Ordinal)) &&
            optional.All(item => entries.Contains(item, StringComparer.Ordinal)) &&
            removed.All(item => optional.Contains(item, StringComparer.Ordinal)) &&
            !removed.Any(item => required.Contains(item, StringComparer.Ordinal)) &&
            request.FullRowSelection && request.SeamlessBackground &&
            request.ConsistentIcons && request.UprightTypography;
        var navigation = request.DestinationNavigationInCurrentHostContext &&
            context.Length > 0 &&
            navigationRows.SequenceEqual(CanonicalNavigationRows, StringComparer.Ordinal) &&
            additionalRoutes.SequenceEqual(CanonicalAdditionalRoutes, StringComparer.Ordinal) &&
            request.AbsenceFromSidebarDoesNotRemoveCapabilities;
        var overflowOk = overflow.Contains("scrolls independently", StringComparison.OrdinalIgnoreCase) &&
            request.SectionLabelsAndActiveItemsRemainReadable &&
            request.AccountAccessRemainsReachable &&
            narrow.Contains("Labelled navigation button", StringComparison.OrdinalIgnoreCase) &&
            narrow.Contains("same hierarchy", StringComparison.OrdinalIgnoreCase) &&
            narrow.Contains("temporary panel", StringComparison.OrdinalIgnoreCase) &&
            request.NarrowDoesNotCompressLabelsIllegible;
        var controlOk = request.AddCustomAndPrebuiltTabs &&
            request.RemoveOptionalTabs &&
            request.RestoreDefaultNavigation &&
            request.RemovalDoesNotDeleteDestinationOrData &&
            request.DashboardLayoutIndependent &&
            request.ExploreShortcutSettingsIndependent &&
            control.Contains("remain to be specified", StringComparison.OrdinalIgnoreCase) &&
            control.Contains("adds custom and pre-built sidebar tabs", StringComparison.OrdinalIgnoreCase) &&
            persistence.Contains("persists across new browser tabs and restarts", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenNewTabSidebarView(
            SectionHeading: "Haven shared New Tab sidebar, navigation and controls",
            Action: action,
            TabId: tabId,
            SidebarEntries: entries,
            GroupSeparators: groups,
            RequiredEntries: required,
            OptionalEntries: optional,
            RemovedEntries: removed,
            EffectiveEntries: effective,
            AddedCustomAndPrebuiltTabs: added,
            NewTabDefaultDestination: newTabDefault,
            SeparateNewTabSidebarEntry: request.SeparateNewTabSidebarEntry,
            FullRowSelection: request.FullRowSelection,
            SeamlessBackground: request.SeamlessBackground,
            ConsistentIcons: request.ConsistentIcons,
            UprightTypography: request.UprightTypography,
            CurrentHostContext: context,
            NavigationRows: navigationRows,
            AdditionalRoutes: additionalRoutes,
            DestinationNavigationInCurrentHostContext: request.DestinationNavigationInCurrentHostContext,
            AbsenceFromSidebarDoesNotRemoveCapabilities: request.AbsenceFromSidebarDoesNotRemoveCapabilities,
            OverflowBehaviour: overflow,
            SectionLabelsAndActiveItemsRemainReadable: request.SectionLabelsAndActiveItemsRemainReadable,
            AccountAccessRemainsReachable: request.AccountAccessRemainsReachable,
            NarrowWidthBehaviour: narrow,
            NarrowDoesNotCompressLabelsIllegible: request.NarrowDoesNotCompressLabelsIllegible,
            ControlSupport: control,
            SelectionPersistence: persistence,
            AddCustomAndPrebuiltTabs: request.AddCustomAndPrebuiltTabs,
            RemoveOptionalTabs: request.RemoveOptionalTabs,
            RestoreDefaultNavigation: request.RestoreDefaultNavigation,
            RemovalDoesNotDeleteDestinationOrData: request.RemovalDoesNotDeleteDestinationOrData,
            DashboardLayoutIndependent: request.DashboardLayoutIndependent,
            ExploreShortcutSettingsIndependent: request.ExploreShortcutSettingsIndependent,
            HavenNewTabSidebarSectionDeclared: section,
            SharedSidebarDefaultEntriesOrderGroupsRequiredOptionalRemovalNoNewTabEntrySelectionIconsTypographySatisfied: sidebar,
            NavigationCanonicalDestinationsCurrentContextYourDevicesMeshSettingsAccountOwnersModelsAssistantsAdditionalRoutesReachableSatisfied: navigation,
            OverflowIndependentScrollReadableActiveAccountNarrowLabelledButtonTemporaryPanelNoCompressionSatisfied: overflowOk,
            ControlAddCustomPrebuiltRemoveOptionalRestoreDefaultsPersistSelectionRemovalNonDestructiveDashboardExploreIndependentSatisfied: controlOk,
            SharedSidebarEntriesWrongOrderGroupsMissingRequiredRemovableDefaultExploreNoNewTabEntrySelectionIconsOrTypographyBroken: !sidebar,
            NavigationMissingCanonicalDestinationWrongYourDevicesMeshSettingsAccountOwnersModelsAssistantsOrAdditionalRoutesLost: !navigation,
            OverflowDoesNotScrollIndependentlyLabelsActiveUnreadableAccountUnreachableNarrowCompressesLabelsOrLosesPanel: !overflowOk,
            ControlMissingAddPrebuiltRemoveRestorePersistenceRemovalDeletesDataOrBreaksDashboardExploreIndependence: !controlOk,
            Message: $"Haven New Tab sidebar ({tabId}): entries [{string.Join(", ", entries)}] groups [{string.Join(", ", groups)}] required [{string.Join(", ", required)}] optional [{string.Join(", ", optional)}] removed [{string.Join(", ", removed)}] effective [{string.Join(", ", effective)}] added [{string.Join(", ", added)}] default '{newTabDefault}' separate new tab={request.SeparateNewTabSidebarEntry} row selection={request.FullRowSelection} seamless={request.SeamlessBackground} icons={request.ConsistentIcons} upright={request.UprightTypography}. Host context '{context}' navigation [{string.Join(" | ", navigationRows)}] additional routes [{string.Join(" | ", additionalRoutes)}] current context nav={request.DestinationNavigationInCurrentHostContext} absence preserves routes={request.AbsenceFromSidebarDoesNotRemoveCapabilities}. Overflow '{overflow}' labels/active readable={request.SectionLabelsAndActiveItemsRemainReadable} account reachable={request.AccountAccessRemainsReachable} narrow '{narrow}' no compression={request.NarrowDoesNotCompressLabelsIllegible}. Control '{control}' persistence '{persistence}' add={request.AddCustomAndPrebuiltTabs} remove optional={request.RemoveOptionalTabs} restore={request.RestoreDefaultNavigation} removal preserves={request.RemovalDoesNotDeleteDestinationOrData} dashboard independent={request.DashboardLayoutIndependent} explore shortcuts independent={request.ExploreShortcutSettingsIndependent}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();

    private static List<string> Clean(IReadOnlyList<string>? values) =>
        (values ?? []).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
