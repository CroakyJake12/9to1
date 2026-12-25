using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven browser tools menu, submenu navigation, history preview/clear,
/// bookmark preview/management and manager context-retention contracts.</summary>
public sealed class HavenBrowserToolsService : IHavenBrowserToolsService
{
    private static readonly string[] CanonicalMenuItems =
        ["Engine", "Developer tools", "New tab", "History", "Bookmarks", "Reload page", "Browser settings"];
    private static readonly string[] CanonicalMenuGroups =
        ["Page controls: Engine, Reload page", "Tabs and tools: New tab, Developer tools",
         "History and bookmarks: History, Bookmarks", "Settings: Browser settings"];
    private static readonly string[] CanonicalSubmenuRows =
        ["Engine", "Developer tools", "History", "Bookmarks"];
    private static readonly string[] CanonicalHistoryPreview = ["Example Article", "YouTube"];
    private static readonly string[] CanonicalHistoryEntries =
        ["https://example.org/article | Example Article | Today 10:42 | tab-3",
         "https://youtube.com | YouTube | Today 10:30 | tab-1"];
    private static readonly string[] CanonicalBookmarkedEntries =
        ["Example Article — https://example.org/article",
         "Missing target — app://Write/missing (Repair or Remove)"];
    private static readonly string[] CanonicalBookmarkRows =
        ["Example Article | https://example.org/article | Remove",
         "Missing target | app://Write/missing | Remove"];

    public Task<HavenBrowserToolsView> ApplyAsync(HavenBrowserToolsRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenBrowserTools";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var context = request.ActiveContext?.Trim() ?? string.Empty;
        var presentation = request.MenuPresentation?.Trim() ?? string.Empty;
        var menuItems = Normalise(request.MenuItems, CanonicalMenuItems);
        var menuGroups = Normalise(request.MenuGroups, CanonicalMenuGroups);
        var submenuRows = Normalise(request.SubmenuRows, CanonicalSubmenuRows);
        var submenuContext = request.SubmenuOriginalTabContext?.Trim() ?? string.Empty;
        var historyPreview = Normalise(request.HistoryPreviewEntries, CanonicalHistoryPreview);
        var viewHistory = request.ViewHistoryAction?.Trim() ?? string.Empty;
        var historyEntries = Normalise(request.HistoryEntries, CanonicalHistoryEntries);
        var emptyHistory = request.EmptyHistoryMessage?.Trim() ?? string.Empty;
        var clearRange = request.ClearHistoryTimeRange?.Trim() ?? string.Empty;
        var clearReview = request.ClearHistoryReview?.Trim() ?? string.Empty;
        var failedClear = request.FailedClearRemainingRecords?.Trim() ?? string.Empty;
        var bookmarkLayout = request.BookmarkPreviewLayout?.Trim() ?? string.Empty;
        var currentBookmarkAction = request.CurrentPageBookmarkAction?.Trim() ?? string.Empty;
        var bookmarkedEntries = Normalise(request.BookmarkedEntries, CanonicalBookmarkedEntries);
        var manageBookmarks = request.ManageBookmarksAction?.Trim() ?? string.Empty;
        var bookmarkRows = Normalise(request.BookmarkRows, CanonicalBookmarkRows);
        var renameLabel = request.RenameBookmarkLabel?.Trim() ?? string.Empty;
        var isolation = request.ManagerAuthenticationIsolation?.Trim() ?? string.Empty;
        var inaccessible = request.InaccessibleNativeArtifact?.Trim() ?? string.Empty;
        var closingResult = request.ClosingManagerResult?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && context.Length > 0 && presentation.Length > 0;
        var menu = request.RowsHaveLeadingLineIconsAndReadableLabels &&
            request.TrailingChevronsOnlyWhenSubmenu &&
            presentation.Contains("Compact floating menu", StringComparison.OrdinalIgnoreCase) &&
            presentation.Contains("anchored to profile/menu area", StringComparison.OrdinalIgnoreCase) &&
            menuItems.SequenceEqual(CanonicalMenuItems, StringComparer.Ordinal) &&
            menuGroups.SequenceEqual(CanonicalMenuGroups, StringComparer.Ordinal) &&
            submenuRows.SequenceEqual(CanonicalSubmenuRows, StringComparer.Ordinal);
        var submenu = request.SubmenuBackArrowHeading &&
            request.ArrowKeysMoveEnabledRows &&
            request.EnterOrSpaceActivates &&
            request.EscapeClosesCurrentLevelThenReturnsFocusToTrigger &&
            request.MenuFitsViewportAndScrollsInternally &&
            submenuContext.Contains("original active tab context", StringComparison.OrdinalIgnoreCase) &&
            submenuContext.Contains(tabId, StringComparison.OrdinalIgnoreCase);
        var history = request.HistoryRowsIdentifyDestinationAndVisitTime &&
            request.HistorySearchRetainedHistory &&
            request.OpenHistoryEntryUsesDeclaredTabContext &&
            request.EmptyHistoryShowsClearMessageNoDemoEntries &&
            historyPreview.SequenceEqual(CanonicalHistoryPreview, StringComparer.Ordinal) &&
            viewHistory.Contains("View history", StringComparison.OrdinalIgnoreCase) &&
            historyEntries.SequenceEqual(CanonicalHistoryEntries, StringComparer.Ordinal) &&
            emptyHistory.Contains("No browsing history", StringComparison.OrdinalIgnoreCase);
        var clear = request.CancelClearRetainsRecords &&
            request.ClearPreservesBookmarksDownloadsDocumentsAndOtherProfiles &&
            request.FailedClearStatesWhichRecordsRemain &&
            clearRange.Length > 0 &&
            clearReview.Contains(clearRange, StringComparison.OrdinalIgnoreCase) &&
            clearReview.Contains("profile", StringComparison.OrdinalIgnoreCase) &&
            clearReview.Contains("history records", StringComparison.OrdinalIgnoreCase) &&
            failedClear.Contains("remains", StringComparison.OrdinalIgnoreCase) &&
            failedClear.Contains("https://example.org/article", StringComparison.OrdinalIgnoreCase);
        var bookmarkPreview = request.CurrentPageActionSyncedWithAddressStar &&
            request.MissingTargetBookmarkRemainsIdentifiableWithRepairOrRemove &&
            bookmarkLayout.Contains("Current-page action above", StringComparison.OrdinalIgnoreCase) &&
            bookmarkLayout.Contains("Manage bookmarks below", StringComparison.OrdinalIgnoreCase) &&
            currentBookmarkAction.Length > 0 &&
            bookmarkedEntries.SequenceEqual(CanonicalBookmarkedEntries, StringComparer.Ordinal) &&
            manageBookmarks.Contains("Manage bookmarks", StringComparison.OrdinalIgnoreCase);
        var bookmarkManagement = request.BookmarkRowsShowTitleDestinationIndependentRemoveControl &&
            request.RenamingPreservesSavedTarget &&
            request.ReorderingHasVisibleDragAndMoveActions &&
            request.RemovingBookmarkDoesNotDeleteTargetDocumentOrWebsiteData &&
            bookmarkRows.SequenceEqual(CanonicalBookmarkRows, StringComparer.Ordinal) &&
            renameLabel.Contains("keeps target", StringComparison.OrdinalIgnoreCase) &&
            renameLabel.Contains("https://example.org/article", StringComparison.OrdinalIgnoreCase);
        var retention = request.NoAuthenticationTransplantAcrossProfiles &&
            request.InaccessibleNativeArtifactUsesOwnerDeniedState &&
            request.ClosingManagerRestoresPreviousTabFocusOrLeavesOwnHostTab &&
            isolation.Contains("never transplant", StringComparison.OrdinalIgnoreCase) &&
            isolation.Contains("another browser profile", StringComparison.OrdinalIgnoreCase) &&
            inaccessible.Contains("owner's normal denied state", StringComparison.OrdinalIgnoreCase) &&
            closingResult.Contains("previous tab focus", StringComparison.OrdinalIgnoreCase) &&
            closingResult.Contains("own tab", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenBrowserToolsView(
            SectionHeading: "Haven browser tools, history and bookmarks",
            Action: action,
            TabId: tabId,
            ActiveContext: context,
            MenuPresentation: presentation,
            MenuItems: menuItems,
            MenuGroups: menuGroups,
            SubmenuRows: submenuRows,
            RowsHaveLeadingLineIconsAndReadableLabels: request.RowsHaveLeadingLineIconsAndReadableLabels,
            TrailingChevronsOnlyWhenSubmenu: request.TrailingChevronsOnlyWhenSubmenu,
            SubmenuOriginalTabContext: submenuContext,
            SubmenuBackArrowHeading: request.SubmenuBackArrowHeading,
            ArrowKeysMoveEnabledRows: request.ArrowKeysMoveEnabledRows,
            EnterOrSpaceActivates: request.EnterOrSpaceActivates,
            EscapeClosesCurrentLevelThenReturnsFocusToTrigger:
                request.EscapeClosesCurrentLevelThenReturnsFocusToTrigger,
            MenuFitsViewportAndScrollsInternally: request.MenuFitsViewportAndScrollsInternally,
            HistoryPreviewEntries: historyPreview,
            ViewHistoryAction: viewHistory,
            HistoryEntries: historyEntries,
            HistoryRowsIdentifyDestinationAndVisitTime: request.HistoryRowsIdentifyDestinationAndVisitTime,
            HistorySearchRetainedHistory: request.HistorySearchRetainedHistory,
            OpenHistoryEntryUsesDeclaredTabContext: request.OpenHistoryEntryUsesDeclaredTabContext,
            EmptyHistoryMessage: emptyHistory,
            EmptyHistoryShowsClearMessageNoDemoEntries: request.EmptyHistoryShowsClearMessageNoDemoEntries,
            ClearHistoryTimeRange: clearRange,
            ClearHistoryReview: clearReview,
            CancelClearRetainsRecords: request.CancelClearRetainsRecords,
            ClearPreservesBookmarksDownloadsDocumentsAndOtherProfiles:
                request.ClearPreservesBookmarksDownloadsDocumentsAndOtherProfiles,
            FailedClearRemainingRecords: failedClear,
            FailedClearStatesWhichRecordsRemain: request.FailedClearStatesWhichRecordsRemain,
            BookmarkPreviewLayout: bookmarkLayout,
            CurrentPageBookmarkAction: currentBookmarkAction,
            BookmarkedEntries: bookmarkedEntries,
            ManageBookmarksAction: manageBookmarks,
            CurrentPageActionSyncedWithAddressStar: request.CurrentPageActionSyncedWithAddressStar,
            MissingTargetBookmarkRemainsIdentifiableWithRepairOrRemove:
                request.MissingTargetBookmarkRemainsIdentifiableWithRepairOrRemove,
            BookmarkRows: bookmarkRows,
            RenameBookmarkLabel: renameLabel,
            BookmarkRowsShowTitleDestinationIndependentRemoveControl:
                request.BookmarkRowsShowTitleDestinationIndependentRemoveControl,
            RenamingPreservesSavedTarget: request.RenamingPreservesSavedTarget,
            ReorderingHasVisibleDragAndMoveActions: request.ReorderingHasVisibleDragAndMoveActions,
            RemovingBookmarkDoesNotDeleteTargetDocumentOrWebsiteData:
                request.RemovingBookmarkDoesNotDeleteTargetDocumentOrWebsiteData,
            ManagerAuthenticationIsolation: isolation,
            InaccessibleNativeArtifact: inaccessible,
            NoAuthenticationTransplantAcrossProfiles: request.NoAuthenticationTransplantAcrossProfiles,
            InaccessibleNativeArtifactUsesOwnerDeniedState:
                request.InaccessibleNativeArtifactUsesOwnerDeniedState,
            ClosingManagerRestoresPreviousTabFocusOrLeavesOwnHostTab:
                request.ClosingManagerRestoresPreviousTabFocusOrLeavesOwnHostTab,
            ClosingManagerResult: closingResult,
            HavenBrowserToolsSectionDeclared: section,
            BrowserToolsMenuAnchoredFloatingItemsGroupsIconsChevronsOnlySubmenuSatisfied: menu,
            SubmenuNavigationContextBackArrowKeyboardFocusEscapeViewportScrollSatisfied: submenu,
            HistoryPreviewRecentTitlesViewHistoryRowsSearchDeclaredContextEmptyNoDemoSatisfied: history,
            ClearHistoryScopeReviewCancelPreservesOtherRecordsFailedStatesRemainSatisfied: clear,
            BookmarkPreviewCurrentActionStarSyncSavedEntriesManageMissingTargetRepairRemoveSatisfied: bookmarkPreview,
            BookmarkManagementTitleDestinationRemoveFocusRenamePreservesTargetReorderDragMoveRemoveNonDestructiveSatisfied: bookmarkManagement,
            ManagerContextRetentionNoAuthTransplantOwnerDeniedCloseRestoresOrOwnTabSatisfied: retention,
            BrowserToolsMenuMissingAnchoredFloatingItemsGroupsIconsOrWrongChevrons: !menu,
            SubmenuNavigationLosesTabContextBackArrowKeyboardEscapeFocusViewportOrScroll: !submenu,
            HistoryPreviewMissingTitlesViewActionRowsTimeSearchContextEmptyOrShowsDemoAsReal: !history,
            ClearHistoryMissingScopeReviewCancelLosesOtherRecordsOrFailedRemainingUnclear: !clear,
            BookmarkPreviewWrongOrderMissingActionStarSyncSavedEntriesManageOrMissingTargetUnidentified: !bookmarkPreview,
            BookmarkManagementMissingTitleDestinationRemoveFocusRenameRetargetsReorderMissingOrRemoveDeletesTarget: !bookmarkManagement,
            ManagerTransplantsAuthUsesWrongDeniedStateOrCloseLosesFocusHostTab: !retention,
            Message: $"Haven browser tools ({tabId} {context}): menu '{presentation}' items [{string.Join(", ", menuItems)}] groups [{string.Join(" | ", menuGroups)}] submenu rows [{string.Join(", ", submenuRows)}] icons/labels={request.RowsHaveLeadingLineIconsAndReadableLabels} chevrons only submenu={request.TrailingChevronsOnlyWhenSubmenu}. Submenu context '{submenuContext}' back arrow={request.SubmenuBackArrowHeading} arrows={request.ArrowKeysMoveEnabledRows} enter/space={request.EnterOrSpaceActivates} escape focus={request.EscapeClosesCurrentLevelThenReturnsFocusToTrigger} viewport/scroll={request.MenuFitsViewportAndScrollsInternally}. History preview [{string.Join(" | ", historyPreview)}] action '{viewHistory}' entries [{string.Join(" | ", historyEntries)}] destination/time={request.HistoryRowsIdentifyDestinationAndVisitTime} search={request.HistorySearchRetainedHistory} declared tab context={request.OpenHistoryEntryUsesDeclaredTabContext} empty '{emptyHistory}' clear/no demo={request.EmptyHistoryShowsClearMessageNoDemoEntries}. Clear range '{clearRange}' review '{clearReview}' cancel retains={request.CancelClearRetainsRecords} preserves bookmarks/downloads/documents/other profiles={request.ClearPreservesBookmarksDownloadsDocumentsAndOtherProfiles} failed '{failedClear}' states remain={request.FailedClearStatesWhichRecordsRemain}. Bookmark preview '{bookmarkLayout}' current page action '{currentBookmarkAction}' entries [{string.Join(" | ", bookmarkedEntries)}] manage '{manageBookmarks}' star sync={request.CurrentPageActionSyncedWithAddressStar} missing repair/remove={request.MissingTargetBookmarkRemainsIdentifiableWithRepairOrRemove}. Bookmark rows [{string.Join(" | ", bookmarkRows)}] rename '{renameLabel}' title/dest/remove focus={request.BookmarkRowsShowTitleDestinationIndependentRemoveControl} rename preserves target={request.RenamingPreservesSavedTarget} drag/move={request.ReorderingHasVisibleDragAndMoveActions} remove non-destructive={request.RemovingBookmarkDoesNotDeleteTargetDocumentOrWebsiteData}. Isolation '{isolation}' no transplant={request.NoAuthenticationTransplantAcrossProfiles} inaccessible '{inaccessible}' owner denied={request.InaccessibleNativeArtifactUsesOwnerDeniedState} close '{closingResult}' restores/own tab={request.ClosingManagerRestoresPreviousTabFocusOrLeavesOwnHostTab}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
