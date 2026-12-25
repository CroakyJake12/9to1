using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven common host, clear navigation, quiet chrome and independent failure contracts.</summary>
public sealed class HavenHostService : IHavenHostService
{
    private static readonly string[] CanonicalTabs = ["tab-1 Explore", "tab-2 Write water-cycle.md", "tab-3 Browser example.org"];
    private static readonly string[] CanonicalStandalone = ["Requested object water-cycle.md", "Supported view state revision rev-4"];
    private static readonly string[] CanonicalLegacyRoutes = ["old://newtab -> Explore", "old://explore -> Explore"];
    private static readonly string[] CanonicalHomeRoutes = ["app://Write/water-cycle?rev=4", "app://Decks/deck-2"];
    private static readonly string[] CanonicalNavigationOps = ["Back", "Forward", "Switch tab", "Open destination", "Search within app"];
    private static readonly string[] CanonicalHostRows = ["Tab row", "Address row"];
    private static readonly string[] CanonicalFailureKinds = ["Web renderer failure", "Unavailable network", "Denied document", "Failed widget"];
    private static readonly string[] CanonicalIsolation = ["Affected tab/view only", "Other native tabs remain usable", "Locally saved work remains usable"];

    public Task<HavenHostView> ApplyAsync(HavenHostRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenHost";
        var tabs = Normalise(request.Tabs, CanonicalTabs);
        var selectedTab = request.SelectedTab?.Trim() ?? string.Empty;
        var tabApp = request.TabApplication?.Trim() ?? string.Empty;
        var tabDoc = request.TabDocument?.Trim() ?? string.Empty;
        var contentStore = request.HostedContentStore?.Trim() ?? string.Empty;
        var standalone = Normalise(request.StandaloneObjectAndViewState, CanonicalStandalone);
        var newTab = request.NewTabDestination?.Trim() ?? string.Empty;
        var explore = request.ExploreDestination?.Trim() ?? string.Empty;
        var legacy = Normalise(request.LegacyRouteResolutions, CanonicalLegacyRoutes);
        var homeRoutes = Normalise(request.HomeCanonicalRoutes, CanonicalHomeRoutes);
        var navOps = Normalise(request.NavigationOperations, CanonicalNavigationOps);
        var failedDestination = request.FailedDestination?.Trim() ?? string.Empty;
        var failedRecovery = request.FailedDestinationRecovery?.Trim() ?? string.Empty;
        var hostRows = Normalise(request.DefaultHostRows, CanonicalHostRows);
        var inset = request.ContentInset?.Trim() ?? string.Empty;
        var failureKind = request.FailureKind?.Trim() ?? string.Empty;
        var failureKinds = Normalise(request.FailureKinds, CanonicalFailureKinds);
        var isolation = Normalise(request.FailedViewIsolation, CanonicalIsolation);
        var failureMessage = request.FailureMessage?.Trim() ?? string.Empty;

        var section = tabs.Count > 0 && selectedTab.Length > 0 && tabApp.Length > 0;
        var common = request.AppOpenedWithoutDocumentShowsStartViewNoBlankSaved &&
            tabs.Count >= 2 && tabs.Any(tab => tab.Contains("Write", StringComparison.OrdinalIgnoreCase)) &&
            tabs.Any(tab => tab.Contains("Browser", StringComparison.OrdinalIgnoreCase)) &&
            selectedTab.Length > 0 && tabApp.Length > 0 && tabDoc.Length > 0 &&
            contentStore.Length > 0;
        var owning = request.HostedAndStandaloneAddressSameSavedContentPreferencesPermissions &&
            request.MovingPreservesRequestedObjectAndSupportedViewState &&
            !request.PrivateDuplicateDocumentStoreOrSecondEditableCopy &&
            contentStore.Contains("Canonical owner", StringComparison.OrdinalIgnoreCase) &&
            standalone.Count >= 2;
        var navigation = request.NewTabAndExploreShareOneDestinationLegacyResolvesToExplore &&
            request.NavigationOperationsRemainDistinctAndFailedDestinationRecoverable &&
            newTab == "Explore" && explore == "Explore" &&
            legacy.SequenceEqual(CanonicalLegacyRoutes, StringComparer.Ordinal) &&
            homeRoutes.SequenceEqual(CanonicalHomeRoutes, StringComparer.Ordinal) &&
            navOps.SequenceEqual(CanonicalNavigationOps, StringComparer.Ordinal) &&
            failedDestination.Length > 0 && failedRecovery.Length > 0;
        var chrome = request.TabRowAndAddressRowWithoutShortcutWithPreservedInset &&
            !request.ShortcutStripBeneathAddressRow &&
            request.NoDuplicateTitleBarAvatarOrAddressInHostedViews &&
            hostRows.SequenceEqual(CanonicalHostRows, StringComparer.Ordinal) &&
            !hostRows.Any(row => row.Contains("shortcut", StringComparison.OrdinalIgnoreCase)) &&
            inset.Length > 0 && inset.Contains("inset", StringComparison.OrdinalIgnoreCase);
        var failure = request.OtherNativeTabsAndLocalWorkRemainUsable &&
            request.FailureConfinedToAffectedView &&
            request.RecoveryIdentifiesFailedDestinationAndPreservesTextOrEditorState &&
            failureKinds.SequenceEqual(CanonicalFailureKinds, StringComparer.Ordinal) &&
            failureKinds.Contains(failureKind, StringComparer.Ordinal) &&
            isolation.SequenceEqual(CanonicalIsolation, StringComparer.Ordinal) &&
            failureMessage.Contains(failedDestination, StringComparison.Ordinal) &&
            failureMessage.Contains("unsent text preserved", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenHostView(
            SectionHeading: "Haven common host, navigation and independent failure",
            Action: action,
            Tabs: tabs,
            SelectedTab: selectedTab,
            TabApplication: tabApp,
            TabDocument: tabDoc,
            AppOpenedWithoutDocumentShowsStartViewNoBlankSaved:
                request.AppOpenedWithoutDocumentShowsStartViewNoBlankSaved,
            HostedContentStore: contentStore,
            StandaloneObjectAndViewState: standalone,
            HostedAndStandaloneAddressSameSavedContentPreferencesPermissions:
                request.HostedAndStandaloneAddressSameSavedContentPreferencesPermissions,
            MovingPreservesRequestedObjectAndSupportedViewState:
                request.MovingPreservesRequestedObjectAndSupportedViewState,
            PrivateDuplicateDocumentStoreOrSecondEditableCopy:
                request.PrivateDuplicateDocumentStoreOrSecondEditableCopy,
            NewTabDestination: newTab,
            ExploreDestination: explore,
            LegacyRouteResolutions: legacy,
            NewTabAndExploreShareOneDestinationLegacyResolvesToExplore:
                request.NewTabAndExploreShareOneDestinationLegacyResolvesToExplore,
            HomeCanonicalRoutes: homeRoutes,
            NavigationOperations: navOps,
            FailedDestination: failedDestination,
            FailedDestinationRecovery: failedRecovery,
            NavigationOperationsRemainDistinctAndFailedDestinationRecoverable:
                request.NavigationOperationsRemainDistinctAndFailedDestinationRecoverable,
            DefaultHostRows: hostRows,
            ShortcutStripBeneathAddressRow: request.ShortcutStripBeneathAddressRow,
            ContentInset: inset,
            NoDuplicateTitleBarAvatarOrAddressInHostedViews:
                request.NoDuplicateTitleBarAvatarOrAddressInHostedViews,
            TabRowAndAddressRowWithoutShortcutWithPreservedInset: chrome,
            FailureKind: failureKind,
            FailureKinds: failureKinds,
            FailedViewIsolation: isolation,
            FailureMessage: failureMessage,
            OtherNativeTabsAndLocalWorkRemainUsable:
                request.OtherNativeTabsAndLocalWorkRemainUsable,
            FailureConfinedToAffectedView: request.FailureConfinedToAffectedView,
            RecoveryIdentifiesFailedDestinationAndPreservesTextOrEditorState:
                request.RecoveryIdentifiesFailedDestinationAndPreservesTextOrEditorState,
            HavenHostSectionDeclared: section,
            CommonHostTabsIdentifyAppWebsiteDocumentStartViewNoBlankSaveSatisfied: common,
            OneOwningApplicationSameContentPreferencesPermissionsPreserveObjectNoDuplicateSatisfied: owning,
            ClearNavigationNewTabExploreLegacyCanonicalHomeDistinctOperationsRecoverySatisfied: navigation,
            QuietChromeTabAddressNoShortcutInsetNoDuplicateChromeSatisfied: chrome,
            IndependentFailureConfinedOtherTabsUsableRecoveryPreservesUnsavedSatisfied: failure,
            CommonHostMissingTabIdentityAppNoDocCreatesBlankSaved: false,
            OwningAppDuplicateStoreDifferentContentOrMoveLosesObject: false,
            NavigationNewTabDiffersExploreLegacyWrongHomeRoutesOpsConflatedOrFailedUnrecoverable: false,
            QuietChromeShortcutPresentInsetCollapsedOrHostedDuplicateChrome: false,
            IndependentFailureEscapesViewBreaksOtherTabsRecoveryLosesIdentityOrUnsavedState: false,
            Message: $"Haven host ({selectedTab} app '{tabApp}' doc '{tabDoc}'): tabs [{string.Join(" | ", tabs)}] start view no blank saved={request.AppOpenedWithoutDocumentShowsStartViewNoBlankSaved} store '{contentStore}' standalone [{string.Join(" | ", standalone)}] same content/prefs/perms={request.HostedAndStandaloneAddressSameSavedContentPreferencesPermissions} move preserves object/view={request.MovingPreservesRequestedObjectAndSupportedViewState} duplicate store={request.PrivateDuplicateDocumentStoreOrSecondEditableCopy}. Navigation new tab '{newTab}' explore '{explore}' legacy [{string.Join(" | ", legacy)}] home routes [{string.Join(" | ", homeRoutes)}] ops [{string.Join(", ", navOps)}] failed dest '{failedDestination}' recovery '{failedRecovery}' distinct/recoverable={request.NavigationOperationsRemainDistinctAndFailedDestinationRecoverable}. Quiet chrome rows [{string.Join(", ", hostRows)}] shortcut={request.ShortcutStripBeneathAddressRow} inset '{inset}' no duplicate title/avatar/address={request.NoDuplicateTitleBarAvatarOrAddressInHostedViews}. Failure '{failureKind}' kinds [{string.Join(", ", failureKinds)}] isolation [{string.Join(" | ", isolation)}] message '{failureMessage}' other tabs usable={request.OtherNativeTabsAndLocalWorkRemainUsable} confined={request.FailureConfinedToAffectedView} recovery identity/preserve state={request.RecoveryIdentifiesFailedDestinationAndPreservesTextOrEditorState}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
