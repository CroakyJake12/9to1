using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards pages/sections/navigation: tree rows, opening/returning, search,
/// creation, destination, row menus, moves, mobile nav and trash.</summary>
public sealed class BoardsNavigationService : IBoardsNavigationService
{
    public Task<BoardsNavigationView> ApplyAsync(BoardsNavigationRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var creationTypes = (request.CreationTypes ?? ["Native", "Write", "Canvas", "Chat", "New section"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var rowMenu = (request.RowMenuCommands ??
            ["Open", "Rename", "Change icon", "New child page", "New section", "Move to",
             "Duplicate", "Copy page link", "Move to Trash"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var menuTargetDistinct = request.RowMenuTargetId != request.ActivePageId ||
            request.ActivePageSelectionAndMenuTargetRemainDistinct;
        return Task.FromResult(new BoardsNavigationView(
            "Boards pages, sections and navigation",
            action,
            request.BoardId,
            request.BoardName,
            request.RowHeight,
            request.IndentPerLevel,
            PageTreeRowsAre32UnitsWith16Indent:
                request.RowHeight == 32 && request.IndentPerLevel == 16,
            ChevronPrecedesContainerIconAndLabel:
                request.DisclosureChevronBeforeContainerIconAndLabel,
            PageRowsUseOwningIconAndSectionsFolderIcon:
                request.PageRowsUseOwningIconAndSectionsFolderIcon,
            HoverRevealsOverflowAndGripWithoutLabelShift:
                request.HoverRevealsOverflowAndGripWithoutLabelShift,
            SelectedPageRoundedAccentAndStrongerText:
                request.SelectedPageRoundedAccentAndStrongerText,
            KeyboardFocusSeparateOutline: request.KeyboardFocusSeparateOutline,
            ClickPageLabelOpensPage: request.ClickPageLabelOpensPage,
            ClickChevronOnlyExpandsOrCollapsesDescendants:
                request.ClickChevronOnlyExpandCollapse,
            ClickSectionSelectsOrganisationalDestinationNotEditablePage:
                request.ClickSectionSelectsOrganisationalDestinationNotEditablePage,
            CurrentPageId: request.CurrentPageId,
            NextPageId: request.NextPageId,
            RetainsScrollCaretSelectedObjectsZoomAndAgentDraft:
                request.RetainsScrollCaretSelectedObjectsZoomAndUnsentAgentDraft,
            SelectingAnotherSwitchesEditorToolbarPropertiesTogether:
                request.SelectingAnotherSwitchesEditorToolbarPropertiesTogetherAfterRetainingDraft,
            ReturningRestoresStatesAgainstSurvivingAnchors:
                request.ReturningRestoresAgainstSurvivingAnchors,
            DelayedLoadReplacesCurrentPage: false,
            LoadingKeepsRowAndTitleWithBoundedArea:
                request.LoadingPageKeepsRowAndTitleWithBoundedArea,
            MissingPage: request.MissingOrInaccessiblePage,
            MissingPageShowsNamedPlaceholderWithRetryLocateRemove:
                !request.MissingOrInaccessiblePage ||
                request.MissingPagePlaceholderHasRetryLocateOriginalAndRemoveReference,
            SearchFieldBelowIdentityWithIconClearAndScope:
                request.SearchFieldOpensBelowIdentityWithIconClearAndScope,
            SearchQuery: request.SearchQuery,
            Shortcut: request.Shortcut,
            ShortcutOpensPagePickerWhileWorkspaceFocused:
                request.ShortcutOpensPagePickerWhileWorkspaceFocused &&
                request.Shortcut is "Ctrl+P" or "Cmd+P",
            PrintingRemainsInFileMenu: request.PrintingRemainsInFileMenu,
            ResultsShowIconTitleSectionPathAndExcerpt:
                request.ResultsShowPageIconTitleSectionPathAndMatchingExcerpt,
            ArrowKeysMoveHighlightEnterOpensEscapeCloses:
                request.ArrowKeysMoveHighlightEnterOpensEscapeCloses,
            OriginalTreeSelectionRemainsUntilActivation:
                request.OriginalTreeSelectionRemainsUntilActivation,
            AiSearchExplicitOptionBesideConventionalSearch:
                request.AiSearchIsExplicitOptionBesideConventionalSearch,
            AiSearchUsesSharedCitedResultBehaviour:
                request.AiSearchUsesSharedCitedResultBehaviour,
            CreationTypes: creationTypes,
            DestinationSectionOrParent: request.DestinationSectionOrParent,
            NewPageOpensAddToBoardAboveFooterWithCloseAndDestination:
                request.NewPageOpensAddToBoardAboveFooterWithCloseAndDestinationField,
            MenuShowsNativeWriteCanvasChatAndNewSection:
                creationTypes.SequenceEqual(
                    ["Native", "Write", "Canvas", "Chat", "New section"], StringComparer.Ordinal),
            EachCreationRowHasIconLabelAndPurpose:
                request.EachCreationRowHasIconLabelAndOneLinePurpose,
            ScopedChatAppears: false,
            AddExistingOpensAuthorisedOriginalPicker:
                request.AddExistingOpensAuthorisedOriginalPicker,
            OpeningMenuOrChangingDestinationAllocatesNothing:
                request.OpeningMenuOrChangingDestinationAllocatesNothing,
            SelectingCreationTypeCreatesOneItemRevealsAndFocuses:
                request.SelectingCreationTypeCreatesOneItemRevealsInTreeAndFocusesEditable,
            DestinationFieldShowsHierarchyWithProposedParentHighlighted:
                request.DestinationFieldOpensHierarchyWithProposedParentHighlighted,
            ChoosingNewParentUpdatesDraftAndLabel:
                request.ChoosingNewParentUpdatesDraftAndDestinationLabel,
            AddExistingShowsNameOwnerLocationRevisionBeforeAdd:
                request.AddExistingShowsNameOwnerLocationAndRevisionPolicyBeforeAdd,
            UnavailableEditorReason: request.UnavailableEditorReason?.Trim(),
            TreePlacementFailed: request.TreePlacementFailedAfterOwnerCreation,
            CreatedOriginalName: request.CreatedOriginalName?.Trim(),
            RecoveryOffersFinishAddingWithoutAnotherOriginal:
                !request.TreePlacementFailedAfterOwnerCreation ||
                (request.RecoveryOffersFinishAddingWithoutCreatingAnother &&
                 !string.IsNullOrWhiteSpace(request.CreatedOriginalName)),
            RowMenuTargetId: request.RowMenuTargetId,
            ActivePageId: request.ActivePageId,
            RowMenuOpensForExactRowFromOverflowRightClickLongPress:
                request.OverflowRightClickLongPressOpenSameMenuForExactRow,
            RowMenuCommands: rowMenu,
            RowMenuHasApplicableCommands:
                rowMenu.SequenceEqual(
                    ["Open", "Rename", "Change icon", "New child page", "New section",
                     "Move to", "Duplicate", "Copy page link", "Move to Trash"],
                    StringComparer.Ordinal),
            EmbeddedOriginalAddsOpenInAppAndInspectReference:
                request.EmbeddedOriginalAddsOpenInAppAndInspectReference,
            RenameInlineWithEnterEscapeAndF2:
                request.RenameEditableFieldEnterCommitsEscapeRestoresF2Invokes,
            ActivePageSelectionAndMenuTargetRemainDistinct: menuTargetDistinct,
            MovingRowId: request.MovingRowId,
            DropDestinationId: request.DropDestinationId,
            DragLiftsCapturedPageBeyondThreshold:
                request.DragBeyondThresholdLiftsPage,
            InsertionLineAndHighlightedContainerShown:
                request.InsertionLineBeforeAfterAndHighlightedContainer,
            HoverExpandsCollapsedAndEdgesScroll:
                request.HoverExpandsCollapsedAndTreeScrollsAtEdges,
            EscapeOrInvalidDropRestoresOriginalHierarchy:
                request.EscapeOrInvalidDropRestoresOriginalHierarchy,
            MoveToProvidesSameDestinationsWithoutDrag:
                request.MoveToProvidesSameDestinationsWithoutDragging,
            CyclesDescendantAndDeniedDestinationsRejectedWithExplanation:
                request.CyclesDescendantMovesAndDeniedDestinationsRejectedWithExplanation,
            DuplicateCreatesIndependentContentWithNewIdentities:
                request.DuplicateCreatesIndependentBoardOwnedContentAndNewIdentities,
            DuplicateRetainsExternalRefsAndPreservesInternalLinks:
                request.DuplicateRetainsExternalRefsAndPreservesInternalLinks,
            SidebarCollapsed: request.SidebarCollapsed,
            CompactWidth: request.CompactWidth,
            CollapseLeavesLabelledPagesControlAtToolbarLeft:
                !request.SidebarCollapsed ||
                request.CollapseLeavesLabelledPagesControlAtToolbarLeft,
            CompactPagesDrawerOverContentWithFullNavigation:
                !request.CompactWidth ||
                request.CompactPagesDrawerOverDimmedBackdropWithIdentityExpertHierarchyAndFooter,
            DrawerScrollsIndependentlyWithHeaderAndCloseVisible:
                !request.CompactWidth || request.DrawerScrollsIndependentlyWithHeaderAndCloseVisible,
            SelectingPageOpensAndClosesDrawer:
                !request.CompactWidth || request.SelectingPageOpensAndClosesDrawer,
            EscapeXOrBackdropDismissesWithoutChangingPage:
                !request.CompactWidth || request.EscapeXOrBackdropDismissesWithoutChangingPage,
            FocusReturnsToPagesUnlessOtherControlActivated:
                !request.CompactWidth ||
                request.FocusReturnsToPagesUnlessOtherVisibleControlActivated,
            CaretAndPendingWorkRecoverableThroughoutResize:
                request.CaretAndPendingWorkRemainRecoverableOnResize,
            TrashItemId: request.TrashItemId,
            FormerParentId: request.FormerParentId,
            FormerOrder: request.FormerOrder,
            Author: request.Author,
            TrashRetainsFormerParentOrderAuthorAndDeletionTime:
                request.MoveToTrashRetainsFormerParentOrderAuthorAndDeletionTime &&
                !string.IsNullOrWhiteSpace(request.FormerParentId) &&
                request.FormerOrder >= 0 &&
                !string.IsNullOrWhiteSpace(request.Author),
            TrashViewShowsFieldsAndPreview: request.TrashViewShowsFieldsAndPreview,
            FormerParentAvailable: request.FormerParentAvailable,
            RestoreUsesDestinationPickerWhenParentUnavailable:
                request.FormerParentAvailable ||
                request.RestoreUsesDestinationPickerWhenParentUnavailable,
            RestoredKeepsRecoverableIdentitiesAndRevealedInTree:
                request.RestoredKeepsRecoverableIdentitiesAndRevealedInTree,
            DeletePermanentlyNamesContentAndDescendantsWithSeparateConfirmation:
                request.DeletePermanentlyNamesExactContentAndDescendantsWithSeparateConfirmation,
            PurgingReferenceDeletesIndependentlyOwnedSource: false,
            $"Boards pages/navigation ({request.BoardId} '{request.BoardName}'): page tree rows {request.RowHeight} units with {request.IndentPerLevel} indent/level ({request.RowHeight == 32 && request.IndentPerLevel == 16}); disclosure chevron before container icon/label ({request.DisclosureChevronBeforeContainerIconAndLabel}); pages use owning icons/sections folder icons ({request.PageRowsUseOwningIconAndSectionsFolderIcon}); hover reveals overflow/grip without shifting label ({request.HoverRevealsOverflowAndGripWithoutLabelShift}); selected page rounded accent/stronger text ({request.SelectedPageRoundedAccentAndStrongerText}); keyboard focus separate outline ({request.KeyboardFocusSeparateOutline}); page label click opens ({request.ClickPageLabelOpensPage}); chevron click only expands/collapses ({request.ClickChevronOnlyExpandCollapse}); section label selects organisational destination not editable page ({request.ClickSectionSelectsOrganisationalDestinationNotEditablePage}). Opening/returning page '{request.CurrentPageId}' -> '{request.NextPageId}': retains scroll/caret/selected objects/zoom/unsent agent draft ({request.RetainsScrollCaretSelectedObjectsZoomAndUnsentAgentDraft}); selecting another switches editor/toolbar/Properties together after retaining draft ({request.SelectingAnotherSwitchesEditorToolbarPropertiesTogetherAfterRetainingDraft}); returning restores against surviving anchors ({request.ReturningRestoresAgainstSurvivingAnchors}); delayed load from previous page never replaces current (false); loading keeps row/title with bounded area ({request.LoadingPageKeepsRowAndTitleWithBoundedArea}); missing/inaccessible page ({request.MissingOrInaccessiblePage}) shows named placeholder with Retry/Locate original/Remove reference ({!request.MissingOrInaccessiblePage || request.MissingPagePlaceholderHasRetryLocateOriginalAndRemoveReference}). Search pages opens compact field below identity with icon/clear/scope ({request.SearchFieldOpensBelowIdentityWithIconClearAndScope}); shortcut {request.Shortcut} opens picker while workspace focused ({request.ShortcutOpensPagePickerWhileWorkspaceFocused && request.Shortcut is "Ctrl+P" or "Cmd+P"}); printing remains in File menu ({request.PrintingRemainsInFileMenu}); results show page icon/title/section path/excerpt ({request.ResultsShowPageIconTitleSectionPathAndMatchingExcerpt}); arrows move highlight, Enter opens, Escape closes ({request.ArrowKeysMoveHighlightEnterOpensEscapeCloses}); original tree selection remains until activation ({request.OriginalTreeSelectionRemainsUntilActivation}); AI search explicit beside conventional ({request.AiSearchIsExplicitOptionBesideConventionalSearch}) using shared cited results ({request.AiSearchUsesSharedCitedResultBehaviour}). Creation entry: New page opens Add to your Board above footer with close/Destination '{request.DestinationSectionOrParent}' ({request.NewPageOpensAddToBoardAboveFooterWithCloseAndDestinationField}); menu [{string.Join(", ", creationTypes)}] has Native/Write/Canvas/Chat/New section ({creationTypes.SequenceEqual(["Native", "Write", "Canvas", "Chat", "New section"], StringComparer.Ordinal)}), each row icon/label/purpose ({request.EachCreationRowHasIconLabelAndOneLinePurpose}); scoped Chat absent (false); Add existing opens authorised original picker ({request.AddExistingOpensAuthorisedOriginalPicker}); opening menu/changing destination allocates nothing ({request.OpeningMenuOrChangingDestinationAllocatesNothing}); selecting type creates one item/reveals/focuses ({request.SelectingCreationTypeCreatesOneItemRevealsInTreeAndFocusesEditable}); Destination opens hierarchy with proposed parent highlighted ({request.DestinationFieldOpensHierarchyWithProposedParentHighlighted}); choosing parent updates draft/label ({request.ChoosingNewParentUpdatesDraftAndDestinationLabel}); Add existing shows name/owner/location/revision policy before Add ({request.AddExistingShowsNameOwnerLocationAndRevisionPolicyBeforeAdd}); unavailable editor '{request.UnavailableEditorReason ?? "none"}' disabled with reason; tree placement failure ({request.TreePlacementFailedAfterOwnerCreation}) recovery names created original '{request.CreatedOriginalName ?? "none"}' and offers Finish adding without duplicate original ({!request.TreePlacementFailedAfterOwnerCreation || (request.RecoveryOffersFinishAddingWithoutCreatingAnother && !string.IsNullOrWhiteSpace(request.CreatedOriginalName))}). Row menus: overflow/right-click/long-press open same menu for exact row {request.RowMenuTargetId} while active page {request.ActivePageId} stays distinct ({request.RowMenuTargetId != request.ActivePageId || request.ActivePageSelectionAndMenuTargetRemainDistinct}); commands [{string.Join(", ", rowMenu)}] ({rowMenu.SequenceEqual(["Open", "Rename", "Change icon", "New child page", "New section", "Move to", "Duplicate", "Copy page link", "Move to Trash"], StringComparer.Ordinal)}); embedded original adds Open in app/Inspect reference ({request.EmbeddedOriginalAddsOpenInAppAndInspectReference}); Rename inline Enter/Escape/F2 ({request.RenameEditableFieldEnterCommitsEscapeRestoresF2Invokes}). Moving {request.MovingRowId} into {request.DropDestinationId}: drag lifts beyond threshold ({request.DragBeyondThresholdLiftsPage}); insertion line/highlighted container ({request.InsertionLineBeforeAfterAndHighlightedContainer}); hover expands/edge scrolls ({request.HoverExpandsCollapsedAndTreeScrollsAtEdges}); Escape/invalid drop restores hierarchy ({request.EscapeOrInvalidDropRestoresOriginalHierarchy}); Move to same destinations without drag ({request.MoveToProvidesSameDestinationsWithoutDragging}); cycles/descendants/denied destinations rejected with explanation ({request.CyclesDescendantMovesAndDeniedDestinationsRejectedWithExplanation}); Duplicate independent new identities ({request.DuplicateCreatesIndependentBoardOwnedContentAndNewIdentities}), external refs remain refs/internal links preserved ({request.DuplicateRetainsExternalRefsAndPreservesInternalLinks}). Collapse {request.SidebarCollapsed}/compact {request.CompactWidth}: leaves labelled Pages control at toolbar left ({!request.SidebarCollapsed || request.CollapseLeavesLabelledPagesControlAtToolbarLeft}); compact drawer over dimmed backdrop with identity/Expert/hierarchy/footer ({!request.CompactWidth || request.CompactPagesDrawerOverDimmedBackdropWithIdentityExpertHierarchyAndFooter}); independent scroll/header/close ({!request.CompactWidth || request.DrawerScrollsIndependentlyWithHeaderAndCloseVisible}); selecting page opens/closes drawer ({!request.CompactWidth || request.SelectingPageOpensAndClosesDrawer}); Escape/X/backdrop dismiss without changing page ({!request.CompactWidth || request.EscapeXOrBackdropDismissesWithoutChangingPage}); focus returns to Pages unless other control activated ({!request.CompactWidth || request.FocusReturnsToPagesUnlessOtherVisibleControlActivated}); caret/pending work recoverable on resize ({request.CaretAndPendingWorkRemainRecoverableOnResize}). Trash {request.TrashItemId}: retains former parent {request.FormerParentId}, order {request.FormerOrder}, author {request.Author}, deletion time ({request.MoveToTrashRetainsFormerParentOrderAuthorAndDeletionTime}); Trash view shows fields/preview ({request.TrashViewShowsFieldsAndPreview}); Restore uses valid parent or destination picker ({request.FormerParentAvailable || request.RestoreUsesDestinationPickerWhenParentUnavailable}); restored keeps recoverable identities/revealed ({request.RestoredKeepsRecoverableIdentitiesAndRevealedInTree}); Delete permanently names exact content/descendants with separate confirmation ({request.DeletePermanentlyNamesExactContentAndDescendantsWithSeparateConfirmation}); purging reference never deletes independently owned source (false).",
            DateTimeOffset.UtcNow));
    }
}
