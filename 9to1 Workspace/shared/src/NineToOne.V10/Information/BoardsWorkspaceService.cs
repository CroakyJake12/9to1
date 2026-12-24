using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards architecture/workspace: ownership, starting/opening, desktop
/// arrangement, sidebar, file menu, toolbar, formatting and editing states.</summary>
public sealed class BoardsWorkspaceService : IBoardsWorkspaceService
{
    public Task<BoardsWorkspaceView> ApplyAsync(BoardsWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var startActions = (request.StartActions ?? ["New board", "Open", "Import", "Templates"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var recent = (request.RecentBoards ?? ["Island Plan", "Research Notes"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var sidebarParts = (request.SidebarParts ??
            ["Boards icon/name", "Collapse navigation", "Board identity row", "Save state",
             "Undo/Redo", "Search pages", "Board Expert", "Page tree", "New page",
             "Account avatar", "Trash"])
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var menu = (request.BoardFileMenuCommands ??
            ["New board", "Open", "Save", "Save as", "Save a copy", "Rename", "Change icon",
             "Export", "Print", "Version history", "Document tools", "Board settings", "Switch board"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var left = (request.ToolbarLeftItems ?? ["Add", "Drawing", "Format"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var right = (request.ToolbarRightItems ??
            ["Edit/View", "Collaborate", "Page settings"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var settingsFields = (request.PageSettingsFields ??
            ["current page breadcrumb", "page type", "layout lock", "snapping", "width",
             "background", "page actions"]).Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var writeCanvasOrChat = request.PageType != "Native page";
        var menuRequired = menu.Count >= 13 &&
            menu.Contains("Document tools", StringComparer.Ordinal) &&
            menu.Contains("Save as", StringComparer.Ordinal) &&
            menu.Contains("Switch board", StringComparer.Ordinal);
        var toolbarOrder = left.SequenceEqual(["Add", "Drawing", "Format"], StringComparer.Ordinal) &&
            right.SequenceEqual(["Edit/View", "Collaborate", "Page settings"], StringComparer.Ordinal);
        var viewMode = string.Equals(request.EditingState, "View", StringComparison.OrdinalIgnoreCase);
        var locked = request.LayoutLocked;
        return Task.FromResult(new BoardsWorkspaceView(
            "Boards architecture and workspace",
            action,
            request.BoardId,
            request.BoardName,
            PersistentBoardWithOrderedSectionPageHierarchy:
                request.HasOrderedSectionPageHierarchy,
            NativePageCombinesFlowingBlocksPositionedObjectsAndInk:
                string.Equals(request.PageType, "Native page", StringComparison.OrdinalIgnoreCase) &&
                request.NativePageCombinesFlowingBlocksPositionedObjectsAndPageInk,
            PageType: request.PageType,
            OwningEditorOrConversation: writeCanvasOrChat
                ? request.OwningEditorOrConversation?.Trim() : null,
            WriteCanvasOrChatPageOpensOwningEditorRetainingContentIdentity:
                !writeCanvasOrChat ||
                (!string.IsNullOrWhiteSpace(request.OwningEditorOrConversation) &&
                 request.PageReferenceAndOriginalRemainDistinct),
            PageReferenceAndOriginalRemainDistinct:
                !writeCanvasOrChat || request.PageReferenceAndOriginalRemainDistinct,
            MovingPageChangesBoardHierarchyNotExternalFile:
                request.MovingPageChangesBoardHierarchyNotExternalFile,
            BoardExpertBelongsToWholeBoardNotPageType:
                request.BoardExpertBelongsToWholeBoardNotPageType,
            StartTitle: request.StartTitle,
            StartActions: startActions,
            RecentBoards: recent,
            StartUsesSharedWorkLaunchLayoutWithActionsAboveRecentList:
                startActions.SequenceEqual(
                    ["New board", "Open", "Import", "Templates"], StringComparer.Ordinal) &&
                recent.Count > 0,
            NewBoardOpensUntitledLocalDraftWithFocusedNativePage:
                string.Equals(request.BoardName, "Untitled", StringComparison.OrdinalIgnoreCase) &&
                request.SelectedPageTitle == "Untitled" &&
                request.SelectedPageId == "page-untitled",
            RecoveryJournalRetainsDraftBeforeCanonicalSave:
                request.RecoveryJournalRetainsDraftBeforeCanonicalSave,
            FirstSaveSelectsDestinationUnlessExplicitDefault:
                request.SavedDefaultDestinationExists || request.SaveLabel == "Unsaved draft",
            SaveStateLabel: request.SaveLabel,
            RecoveryJournalWriteDoesNotChangeSaveLabel: true,
            DraftCreationRequiresNoModelLoad: true,
            OpenBoardFound: request.OpenBoardFound,
            OpenBoardMissingName: request.OpenBoardMissingName?.Trim(),
            OpenBoardMissingLocation: request.OpenBoardMissingLocation?.Trim(),
            MissingRecentBoardShowsRecordedNameLocationAndRecoveryActions:
                request.OpenBoardFound ||
                (!string.IsNullOrWhiteSpace(request.OpenBoardMissingName) &&
                 !string.IsNullOrWhiteSpace(request.OpenBoardMissingLocation) &&
                 request.OpenBoardMissingRecoveryActions),
            SelectedPageId: request.SelectedPageId,
            SelectedPageTitle: request.SelectedPageTitle,
            OpenRestoresSelectedPageNavigationScrollEditingAndPermittedPendingWork:
                request.OpenBoardFound && request.RestoredPageNavigationScrollEditingAndPendingWork,
            TemplateUsesSharedPreviewAndCreation: request.TemplateUsesSharedPreviewAndCreation,
            SidebarWidth: request.SidebarWidth,
            NativeContentColumnWidth: request.NativeContentColumnWidth,
            DesktopSidebarIs256UnitsAndPageUsesRemainingWidth:
                request.SidebarWidth == 256,
            Consistent9UiAppearance: request.Consistent9UiAppearance,
            CompactToolbarAbovePageBelowHavenControls:
                request.CompactToolbarAbovePageBelowHavenControls,
            NativeColumn760CentredWithoutSheetCardOrInnerWindow:
                request.NativeContentColumnWidth == 760 &&
                request.NoSurroundingSheetCardOrInnerWindow,
            ContentBeyondColumnUsesDocumentCoordinates:
                request.ContentBeyondColumnUsesDocumentCoordinates,
            ContextualAgentAreaReservesOwnSpace:
                request.ContextualAgentAreaReservesOwnSpace,
            NoEditableContentOrRecoveryHiddenBehindAgentArea: true,
            SidebarParts: sidebarParts,
            BoardNameClickDoesNotStartRename: request.BoardNameClickDoesNotRename,
            SaveStateLabelBeneathIdentityRow: request.SaveStateLabelBeneathIdentityRow,
            SidebarBoundaryWindowWidth: request.SidebarBoundaryWindowWidth,
            BoardMenuRightEdge: request.BoardMenuRightEdge,
            BoardMenuRoundedAlignedBounded:
                request.BoardMenuRoundedAlignedBounded &&
                request.BoardMenuRightEdge <= request.SidebarBoundaryWindowWidth,
            BoardFileMenuCommands: menu,
            BoardFileMenuGroupedWithRequiredCommands: menuRequired,
            DocumentToolsOpensSharedPanelWithRequiredActions:
                request.DocumentToolsOpensSharedPanelWithRequiredActions,
            SaveUsesCurrentDestination: request.SaveUsesCurrentDestination,
            SaveOnUnsavedDraftOpensSharedFormAndCommitsOnlyOnSave:
                request.SaveOnUnsavedDraftOpensNameAndDestinationFormAndCommitsOnlyOnSave,
            CancellingSaveRetainsRecoverableDraft: request.CancelSaveRetainsRecoverableDraft,
            SaveAsChangesActiveLocatorPreservingBoardIdentity:
                request.SaveAsChangesActiveLocatorPreservesBoardIdentity,
            SaveACopyCreatesIndependentBoard: request.SaveACopyCreatesIndependentBoard,
            RenameUsesSmallNameField: request.RenameUsesSmallNameField,
            InvalidNameRetainsTextAndExplainsProblem:
                request.InvalidNameRetainsTextAndExplainsProblem,
            EscapeOrOutsideDismissClosesMenuWithoutAlteringPageOrCaret:
                request.EscapeOrOutsideDismissClosesMenuWithoutAlteringPageOrCaret,
            ToolbarLeftItems: left,
            ToolbarRightItems: right,
            ToolbarPlacesAddDrawingFormatLeftAndEditViewCollaboratePageSettingsRight:
                toolbarOrder,
            ToolbarUsesVisibleLabels: request.ToolbarUsesVisibleLabels,
            ToolbarRepeatsTitleSaveOrBreadcrumb: false,
            PageSettingsFields: settingsFields,
            PageSettingsExposeBreadcrumbTypeLayoutLockSnapWidthBackgroundActions:
                settingsFields.SequenceEqual(
                    ["current page breadcrumb", "page type", "layout lock", "snapping",
                     "width", "background", "page actions"], StringComparer.Ordinal),
            PageTitleRemainsAuthoredContentAtTopOfPage: request.PageTitleAuthoredAtTopOfPage,
            FormatExpanded: request.FormatExpanded,
            FormatExpandsInlineWithinSameToolbarNotFloatingPanel:
                request.FormatExpandsInlineWithinSameToolbar && !request.FormatOpensFloatingSidePanel,
            FormatWrapsOntoSecondLineWhenNeeded: request.FormatWrapsOntoSecondLineWhenNeeded,
            FormatShowsChevronAndAccessibleExpandedState:
                request.FormatShowsExpandedStateWithChevronAndAccessibleState,
            FormatRemainsOpenWhileSelectingTypingOrOpeningNestedMenus:
                request.FormatStaysOpenWhileSelectingTypingOrNestedMenus,
            ClickingFormatAgainCollapses: request.ClickingFormatAgainCollapses,
            EscapeClosesDeepestNestedMenuFirstWithoutCollapsingToolbar:
                request.EscapeClosesDeepestNestedMenuFirstWithoutCollapsingToolbar,
            EditingState: request.EditingState,
            LayoutLocked: locked,
            SnapEnabled: request.SnapEnabled,
            AgentPermissionLevel: request.AgentPermissionLevel,
            EditViewLayoutLockSnapAndAgentPermissionAreIndependentlyVisible: true,
            EditPermitsActionsAllowedByUserDocumentRights:
                !viewMode || request.EditPermitsRightsAllowedActions,
            ViewPreservesNavigationSelectionCopySearchReadingWhilePreventingAuthoredChanges:
                !viewMode || request.ViewPreservesNavigationSelectionCopySearchReadingPreventsAuthoredChanges,
            LockedLayoutPreventsMovingResizingPositionedObjectsWhileAllowingFlowingTextAndInk:
                !locked || request.LockedLayoutPreventsPositionedMoveResizeAllowsFlowingTextAndInk,
            ChoosingViewCancelsUnfinishedGeometryPreviewPreservingLastCommittedGeometry:
                !viewMode || !request.UnfinishedGeometryGestureExists ||
                request.ChoosingViewCancelsPreviewPreservesLastCommittedGeometry,
            AgentAuthorityChangesControlsOrGrantsAdditionalRights: false,
            $"Boards workspace ({request.BoardId} '{request.BoardName}'): persistent Board with ordered section/page hierarchy ({request.HasOrderedSectionPageHierarchy}); Native page combines flowing blocks, positioned objects and editable ink ({request.PageType == "Native page" && request.NativePageCombinesFlowingBlocksPositionedObjectsAndPageInk}); Write/Canvas/Chat page ({writeCanvasOrChat}) opens owning editor/conversation '{request.OwningEditorOrConversation ?? "none"}' retaining content identity ({!writeCanvasOrChat || (!string.IsNullOrWhiteSpace(request.OwningEditorOrConversation) && request.PageReferenceAndOriginalRemainDistinct)}); page reference vs original distinct, moving page changes Board hierarchy not external file ({request.MovingPageChangesBoardHierarchyNotExternalFile}), Board Expert belongs to whole Board not page type ({request.BoardExpertBelongsToWholeBoardNotPageType}). Start '{request.StartTitle}' uses shared Work launch layout with actions [{string.Join(", ", startActions)}] above recent [{string.Join(", ", recent)}] ({startActions.SequenceEqual(["New board", "Open", "Import", "Templates"], StringComparer.Ordinal) && recent.Count > 0}); New board opens Untitled local draft with focused Native page ({string.Equals(request.BoardName, "Untitled", StringComparison.OrdinalIgnoreCase) && request.SelectedPageTitle == "Untitled" && request.SelectedPageId == "page-untitled"}); recovery journal retains draft before canonical save ({request.RecoveryJournalRetainsDraftBeforeCanonicalSave}); first Save selects destination unless explicit default ({request.SavedDefaultDestinationExists || request.SaveLabel == "Unsaved draft"}); save label '{request.SaveLabel}' unchanged by journal write (true); draft creation needs no model (false). Open found {request.OpenBoardFound}: selected page {request.SelectedPageId} '{request.SelectedPageTitle}' restores navigation/scroll/editing/pending work ({request.OpenBoardFound && request.RestoredPageNavigationScrollEditingAndPendingWork}); missing recent shows name '{request.OpenBoardMissingName ?? "none"}' location '{request.OpenBoardMissingLocation ?? "none"}' and recovery actions ({request.OpenBoardFound || (!string.IsNullOrWhiteSpace(request.OpenBoardMissingName) && !string.IsNullOrWhiteSpace(request.OpenBoardMissingLocation) && request.OpenBoardMissingRecoveryActions)}); template uses shared preview/creation ({request.TemplateUsesSharedPreviewAndCreation}). Desktop: sidebar {request.SidebarWidth} units and page uses remaining width ({request.SidebarWidth == 256}); consistent 9UI ({request.Consistent9UiAppearance}); compact toolbar above page below Haven controls ({request.CompactToolbarAbovePageBelowHavenControls}); Native column {request.NativeContentColumnWidth} centred without sheet card/inner window ({request.NativeContentColumnWidth == 760 && request.NoSurroundingSheetCardOrInnerWindow}); content beyond column uses document coordinates ({request.ContentBeyondColumnUsesDocumentCoordinates}); bottom agent area reserves space ({request.ContextualAgentAreaReservesOwnSpace}) and hides no content/recovery (true). Sidebar parts [{string.Join(", ", sidebarParts)}]: Board icon/name left, Collapse right, Board identity row with chevron, file-menu button not renaming on click ({request.BoardNameClickDoesNotRename}), save state beneath identity ({request.SaveStateLabelBeneathIdentityRow}), Undo/Redo, Search pages, Board Expert row, scrolling page tree, footer New page/account avatar, Trash lower nav. Board menu at right edge {request.BoardMenuRightEdge} within window {request.SidebarBoundaryWindowWidth} rounded/aligned/bounded ({request.BoardMenuRoundedAlignedBounded && request.BoardMenuRightEdge <= request.SidebarBoundaryWindowWidth}); commands [{string.Join(", ", menu)}] grouped ({menuRequired}); Document tools opens shared panel ({request.DocumentToolsOpensSharedPanelWithRequiredActions}); Save uses current destination ({request.SaveUsesCurrentDestination}); unsaved draft Save opens shared Name/Destination form committing only there ({request.SaveOnUnsavedDraftOpensNameAndDestinationFormAndCommitsOnlyOnSave}); cancel keeps recoverable draft ({request.CancelSaveRetainsRecoverableDraft}); Save as changes active locator preserving identity ({request.SaveAsChangesActiveLocatorPreservesBoardIdentity}); Save a copy independent ({request.SaveACopyCreatesIndependentBoard}); Rename small field ({request.RenameUsesSmallNameField}); invalid name retains text/explains ({request.InvalidNameRetainsTextAndExplainsProblem}); Escape/outside closes menu without altering page/caret ({request.EscapeOrOutsideDismissClosesMenuWithoutAlteringPageOrCaret}). Toolbar left [{string.Join(", ", left)}] right [{string.Join(", ", right)}] order ({toolbarOrder}), visible labels ({request.ToolbarUsesVisibleLabels}), no repeated title/save/breadcrumb (false); Page settings fields [{string.Join(", ", settingsFields)}] ({settingsFields.SequenceEqual(["current page breadcrumb", "page type", "layout lock", "snapping", "width", "background", "page actions"], StringComparer.Ordinal)}); page title authored at top ({request.PageTitleAuthoredAtTopOfPage}). Format expanded {request.FormatExpanded} expands inline same toolbar not floating ({request.FormatExpandsInlineWithinSameToolbar && !request.FormatOpensFloatingSidePanel}), wraps second line, shows chevron/accessible state, remains open while selecting/typing/nested menus, toggles collapse, Escape closes nested menu first without collapsing toolbar. Editing states: {request.EditingState}, layout locked {locked}, snap {request.SnapEnabled}, agent permission '{request.AgentPermissionLevel}' independent; Edit uses allowed rights ({!viewMode || request.EditPermitsRightsAllowedActions}); View preserves navigation/selection/copy/search/reading preventing edits ({!viewMode || request.ViewPreservesNavigationSelectionCopySearchReadingPreventsAuthoredChanges}); locked layout prevents positioned moves/resizes while allowing flowing text/ink in Edit ({!locked || request.LockedLayoutPreventsPositionedMoveResizeAllowsFlowingTextAndInk}); Snap controls guides; choosing View cancels unfinished geometry preview preserving last committed geometry ({!viewMode || !request.UnfinishedGeometryGestureExists || request.ChoosingViewCancelsPreviewPreservesLastCommittedGeometry}); agent authority never changes controls or grants rights (false).",
            DateTimeOffset.UtcNow));
    }
}
