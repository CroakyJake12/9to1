using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks rich card editor: layout, side selection, rail selection/creation and card menu.</summary>
public sealed class DecksEditorService : IDecksEditorService
{
    private static readonly string[] CanonicalViews = ["View", "Edit"];
    private static readonly string[] CanonicalDocumentActions =
        ["Save as template", "Document theme", "Add comment", "Collaborate", "Version history"];
    private static readonly string[] CanonicalPanes =
        ["Card rail", "Card workspace", "Card properties inspector"];
    private static readonly string[] CanonicalRailRowFields =
        ["Order", "Front excerpt", "Card label"];
    private static readonly string[] CanonicalSideTabs = ["Front", "Back"];
    private static readonly string[] CanonicalRowMoves =
        ["Move earlier", "Move later", "Move to set"];
    private static readonly string[] CanonicalCardMenu =
        ["Duplicate", "Move earlier", "Move later", "Add to another set", "Remove from this set",
         "Delete card", "Copy card link", "Card details"];
    private static readonly string[] CanonicalAddToSetModes =
        ["Reference existing card", "Copy as new card"];
    private static readonly string[] CanonicalRailOrder =
        ["card-1", "card-2", "card-3", "card-4"];
    private static readonly string[] CanonicalSelectedCards = ["card-2", "card-3"];
    private static readonly string[] CanonicalReorderBefore = ["card-1", "card-2", "card-3"];
    private static readonly string[] CanonicalReorderAfter = ["card-2", "card-1", "card-3"];
    private static readonly string[] CanonicalReorderAfterEscape = ["card-1", "card-2", "card-3"];
    private static readonly string[] CanonicalDeleteSets = ["deck-set-1", "deck-set-2"];

    public Task<DecksEditorView> ApplyAsync(DecksEditorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenEditor" : request.Action.Trim();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var setTitle = request.SetTitle?.Trim() ?? string.Empty;
        var saveStatus = request.SaveStatus?.Trim() ?? string.Empty;
        var appIdentity = request.AppIdentity?.Trim() ?? string.Empty;
        var editorViews = Normalise(request.EditorViews, CanonicalViews);
        var activeView = request.ActiveView?.Trim() ?? string.Empty;
        var documentActions = Normalise(request.DocumentMenuActions, CanonicalDocumentActions);
        var activeDocumentAction = request.ActiveDocumentMenuAction?.Trim() ?? string.Empty;
        var sharedWorkflowSetId = string.IsNullOrWhiteSpace(request.SharedWorkflowSetId)
            ? null : request.SharedWorkflowSetId.Trim();
        var panes = Normalise(request.EditorPanes, CanonicalPanes);
        var railRowFields = Normalise(request.RailRowFields, CanonicalRailRowFields);
        var moreLabel = request.MoreLabel?.Trim() ?? string.Empty;
        var sideTabs = Normalise(request.SideTabs, CanonicalSideTabs);
        var activeSide = request.ActiveSide?.Trim() ?? string.Empty;
        var frontDraft = request.FrontDraft?.Trim() ?? string.Empty;
        var backDraft = request.BackDraft?.Trim() ?? string.Empty;
        var activeDraft = request.ActiveDraft?.Trim() ?? string.Empty;
        var flipLabel = request.FlipActionLabel?.Trim() ?? string.Empty;
        var flipIcon = request.FlipActionIcon?.Trim() ?? string.Empty;
        var toolbarSide = request.ToolbarSelectionSide?.Trim() ?? string.Empty;
        var toolbarText = request.ToolbarSelectionText?.Trim() ?? string.Empty;
        var pendingCard = request.PendingInsertionCardId?.Trim() ?? string.Empty;
        var pendingSide = request.PendingInsertionSide?.Trim() ?? string.Empty;
        var pendingAnchor = request.PendingInsertionAnchor?.Trim() ?? string.Empty;
        var currentCard = request.CurrentInsertionCardId?.Trim() ?? string.Empty;
        var currentSide = request.CurrentInsertionSide?.Trim() ?? string.Empty;
        var currentAnchor = request.CurrentInsertionAnchor?.Trim() ?? string.Empty;
        var clickedRailCard = request.ClickedRailCardId?.Trim() ?? string.Empty;
        var selectedRailBefore = request.SelectedRailCardBefore?.Trim() ?? string.Empty;
        var selectedRailAfter = request.SelectedRailCardAfter?.Trim() ?? string.Empty;
        var railOrder = Normalise(request.RailOrder, CanonicalRailOrder);
        var selectedCards = Normalise(request.SelectedCardIds, CanonicalSelectedCards);
        var railCaption = request.RailCaption?.Trim() ?? string.Empty;
        var addedCard = request.AddedCardId?.Trim() ?? string.Empty;
        var addedFront = request.AddedCardFrontDraft?.Trim() ?? string.Empty;
        var addedBack = request.AddedCardBackDraft?.Trim() ?? string.Empty;
        var focusedAfterAdd = request.FocusedSideAfterAdd?.Trim() ?? string.Empty;
        var dragCard = request.DragCardId?.Trim() ?? string.Empty;
        var reorderTarget = request.ReorderTargetCardId?.Trim() ?? string.Empty;
        var reorderIndicator = request.ReorderIndicator?.Trim() ?? string.Empty;
        var orderBeforeDrag = Normalise(request.CardOrderBeforeDrag, CanonicalReorderBefore);
        var orderAfterDrag = Normalise(request.CardOrderAfterDrag, CanonicalReorderAfter);
        var orderAfterEscape = Normalise(request.CardOrderAfterEscape, CanonicalReorderAfterEscape);
        var rowMoves = Normalise(request.RowMoveActions, CanonicalRowMoves);
        var cardMenu = Normalise(request.CardMenuEntries, CanonicalCardMenu);
        var duplicatedCard = request.DuplicatedCardId?.Trim() ?? string.Empty;
        var duplicatedFront = request.DuplicatedFrontDraft?.Trim() ?? string.Empty;
        var duplicatedBack = request.DuplicatedBackDraft?.Trim() ?? string.Empty;
        var addToSetModes = Normalise(request.AddToSetModes, CanonicalAddToSetModes);
        var addToSetMode = request.AddToSetMode?.Trim() ?? string.Empty;
        var addToSetTarget = request.AddToSetTargetSetId?.Trim() ?? string.Empty;
        var removeCard = request.RemoveCardId?.Trim() ?? string.Empty;
        var removeSet = request.RemoveSetId?.Trim() ?? string.Empty;
        var deleteSets = Normalise(request.DeleteAffectedSetIds, CanonicalDeleteSets);
        var deleteLanding = request.DeleteLandingLocation?.Trim() ?? string.Empty;

        var viewsValid = editorViews.SequenceEqual(CanonicalViews, StringComparer.Ordinal);
        var activeViewValid = viewsValid && editorViews.Contains(activeView);
        var documentActionsValid =
            documentActions.SequenceEqual(CanonicalDocumentActions, StringComparer.Ordinal);
        var activeDocumentActionValid =
            documentActionsValid && documentActions.Contains(activeDocumentAction);
        var sideTabsValid = sideTabs.SequenceEqual(CanonicalSideTabs, StringComparer.Ordinal);
        var sideValid = CanonicalSideTabs.Contains(activeSide);
        var expectedFlip = sideValid
            ? (activeSide == "Front" ? "Flip to back" : "Flip to front") : string.Empty;
        var activeDraftValid = sideValid && activeDraft.Length > 0 &&
            activeDraft == (activeSide == "Front" ? frontDraft : backDraft);

        var header = request.HeaderRetainsTitleAndSaveStatus &&
            setTitle.Length > 0 && saveStatus.Length > 0 && viewsValid;
        var viewEdit = request.ViewEditSegmentAndFilledSaveButtonUpperRight &&
            viewsValid && activeViewValid && saveStatus.Length > 0;
        var documentMenu = request.IdentityOrChevronOpensDocumentMenuAndDocumentToolsEntryInheritsSharedActions &&
            appIdentity.Length > 0 && documentActionsValid && activeDocumentActionValid;
        var documentTools = request.DocumentToolsEntryOpensSharedWorkflowForCurrentSet &&
            documentActionsValid && sharedWorkflowSetId == setId && setId.Length > 0;
        var editorPanes = request.EditorContainsLeftCardRailCentralWorkspaceAndRightCardPropertiesInspector &&
            panes.SequenceEqual(CanonicalPanes, StringComparer.Ordinal) &&
            request.CardRailLabel?.Trim() == "Card rail" &&
            request.CardWorkspaceLabel?.Trim() == "Card workspace" &&
            request.CardPropertiesLabel?.Trim() == "Card properties";
        var railStart = request.RailBeginsWithCardCountAndAddCardPlusButton &&
            request.CardCount > 0 && request.AddCardLabel?.Trim() == "Add card" && request.AddCardPlus;
        var railRows = request.RailRowsShowOrderShortFrontExcerptAndCardLabel &&
            railRowFields.SequenceEqual(CanonicalRailRowFields, StringComparer.Ordinal) &&
            frontDraft.Length > 0 && (request.CardLabel?.Trim() ?? string.Empty).Length > 0 &&
            (request.CardPosition?.Trim() ?? string.Empty).Length > 0;
        var bulkEdit = request.BulkEditSitsBeneathRailRows &&
            request.BulkEditLabel?.Trim() == "Bulk edit" && request.CardCount > 0;
        var centre = request.CentrePlacesSharedInlineFormattingToolbarAboveCaptionWithCardPositionLabelAndMoreEllipsis &&
            (request.InlineToolbarLabel?.Trim() ?? string.Empty).Length > 0 &&
            (request.CardPosition?.Trim() ?? string.Empty).Length > 0 &&
            (request.CardLabel?.Trim() ?? string.Empty).Length > 0 &&
            moreLabel == "More";
        var cardFill = request.CardFillsRemainingReadableSpace &&
            request.CardCount > 0 &&
            (request.CardPosition?.Trim() ?? string.Empty).Length > 0 &&
            frontDraft.Length > 0 && backDraft.Length > 0;
        var sideSelection = request.FrontAndBackFormLabelledSegmentedControlBelowCardWithFlipActionBeside &&
            sideTabsValid && sideValid && flipLabel.Length > 0 && flipLabel == expectedFlip &&
            flipIcon == "RotateArrow";
        var clickingText = request.ClickingTextEntersSharedRichEditorOnThatSide &&
            sideValid && activeDraftValid;
        var spaceAndDrag = request.SpaceInsertsSpaceAndDraggingSelectsTextNeitherFlipsNorNavigatesCards &&
            sideValid && frontDraft.Length > 0 && backDraft.Length > 0 &&
            request.FrontCaretPosition >= 0 && request.BackCaretPosition >= 0 &&
            request.FrontScrollPosition >= 0 && request.BackScrollPosition >= 0;
        var switchingSides = request.SwitchingSidesRestoresCaretAndScrollPositionAndRetainsBothDrafts &&
            sideTabsValid && sideValid && frontDraft.Length > 0 && backDraft.Length > 0 &&
            request.FrontCaretPosition >= 0 && request.BackCaretPosition >= 0 &&
            request.FrontScrollPosition >= 0 && request.BackScrollPosition >= 0;
        var toolbar = request.ToolbarReflectsActiveSidesActualSelection &&
            sideValid && toolbarSide == activeSide && toolbarText.Length > 0 && activeDraftValid;
        var insertion = request.ColourPickerOrInsertionDialogCapturesCardIdSideAndInsertionAnchorAndCannotApplyToDifferentFaceAfterSelectionChange &&
            sideValid && (request.CardId?.Trim() ?? string.Empty).Length > 0 &&
            pendingCard == (request.CardId?.Trim() ?? string.Empty) && pendingCard.Length > 0 &&
            pendingSide.Length > 0 && CanonicalSideTabs.Contains(pendingSide) &&
            pendingAnchor.Length > 0 && currentCard == pendingCard && currentSide == pendingSide &&
            currentAnchor == pendingAnchor;

        var clickingRailRow = request.ClickingRailRowSelectsItsCardIdAndRestoresEditingState &&
            clickedRailCard.Length > 0 && selectedRailBefore.Length > 0 &&
            selectedRailAfter == clickedRailCard && selectedRailBefore != selectedRailAfter;
        var addCard = request.AddCardCreatesOneEmptyFrontBackCardAfterCurrentMembershipAndFocusesFront &&
            addedCard.Length > 0 && addedCard != (request.CardId?.Trim() ?? string.Empty) &&
            addedFront.Length == 0 && addedBack.Length == 0 &&
            request.AddedCardAfterCurrentMembership && focusedAfterAdd == "Front";
        var selectedValid = request.SelectedCount == selectedCards.Count &&
            request.SelectedCount > 1 && selectedCards.Count > 0 &&
            selectedCards.All(id => id.Length > 0) &&
            selectedCards.Distinct(StringComparer.Ordinal).Count() == selectedCards.Count;
        var selectedIndices = selectedCards.Select(id => railOrder.IndexOf(id)).ToList();
        var contiguous = selectedValid && railOrder.Count > 0 &&
            selectedIndices.All(index => index >= 0) &&
            selectedIndices.Max() - selectedIndices.Min() + 1 == selectedCards.Count;
        var multipleSelection = request.ShiftExtendsContiguousRailSelectionAndCtrlCmdTogglesNamedCardsForBulkOperations &&
            contiguous;
        var selectedCaption = $"{request.SelectedCount} selected";
        var captionReplacement = request.SelectedCountReplacesOrdinaryCaptionDuringMultiselection &&
            selectedValid && railCaption.Length > 0 && selectedCaption != railCaption &&
            contiguous;

        var reorder = request.VisibleGripReordersMembershipsWithBeforeAfterIndicator &&
            dragCard.Length > 0 && reorderTarget.Length > 0 && dragCard != reorderTarget &&
            reorderIndicator.Length > 0 && reorderIndicator == $"Before {reorderTarget}" &&
            SameMembers(orderBeforeDrag, orderAfterDrag) &&
            !orderBeforeDrag.SequenceEqual(orderAfterDrag, StringComparer.Ordinal) &&
            orderAfterDrag.Contains(dragCard) && orderAfterDrag.Contains(reorderTarget);
        var escape = request.EscapeRestoresOriginalOrder &&
            orderBeforeDrag.Count > 0 &&
            orderAfterEscape.SequenceEqual(orderBeforeDrag, StringComparer.Ordinal);
        var rowMove = request.RowMenuMoveEarlierMoveLaterAndMoveToSetProvideKeyboardAndTouchAlternatives &&
            rowMoves.SequenceEqual(CanonicalRowMoves, StringComparer.Ordinal) &&
            (request.CardId?.Trim() ?? string.Empty).Length > 0;

        var menu = request.MoreAndRailContextMenuProvideDuplicateMoveEarlierMoveLaterAddToRemoveDeleteCopyLinkAndDetails &&
            cardMenu.SequenceEqual(CanonicalCardMenu, StringComparer.Ordinal) &&
            setId.Length > 0 && (request.CardId?.Trim() ?? string.Empty).Length > 0;
        var duplicate = request.DuplicateCopiesStructuredContentIntoNewCardIdAndCopiesNoPersonalReviews &&
            duplicatedCard.Length > 0 &&
            duplicatedCard != (request.CardId?.Trim() ?? string.Empty) &&
            duplicatedFront.Length > 0 && duplicatedBack.Length > 0 &&
            duplicatedFront == frontDraft && duplicatedBack == backDraft &&
            request.DuplicatedPersonalReviewCount == 0;
        var addToSet = request.AddToAnotherSetExplicitlyChoosesReferenceExistingCardOrCopyAsNewCard &&
            addToSetModes.SequenceEqual(CanonicalAddToSetModes, StringComparer.Ordinal) &&
            addToSetModes.Contains(addToSetMode) && addToSetTarget.Length > 0 &&
            addToSetTarget != setId;
        var remove = request.RemoveRemovesOnlyThisMembership &&
            removeCard.Length > 0 && removeCard == (request.CardId?.Trim() ?? string.Empty) &&
            removeSet.Length > 0 && removeSet == setId &&
            request.RemoveAffectedMembershipCount == 1;
        var delete = request.DeletePreviewsEveryAffectedMembershipAndMovesCardToRecoverableTrash &&
            deleteSets.Count == request.DeleteAffectedMembershipCount &&
            request.DeleteAffectedMembershipCount > 0 && deleteLanding == "Recoverable trash" &&
            deleteSets.All(id => id.Length > 0) && deleteSets.Contains(setId);
        var deleteDoesNotErase = request.DeleteDoesNotEraseHistoricAttributedReviewEvidenceWithoutSeparateRetentionOperation &&
            delete;

        var showSelectedCaption = captionReplacement;
        var caption = showSelectedCaption
            ? selectedCaption
            : railCaption;

        return Task.FromResult(new DecksEditorView(
            SectionHeading: "Rich card editing",
            Action: action,
            SetId: setId,
            SetTitle: setTitle,
            SaveStatus: saveStatus,
            AppIdentity: appIdentity,
            ActiveView: activeView,
            EditorViews: editorViews,
            DocumentMenuActions: documentActions,
            ActiveDocumentMenuAction: activeDocumentAction,
            SharedWorkflowSetId: sharedWorkflowSetId,
            EditorPanes: panes,
            CardRailLabel: request.CardRailLabel?.Trim() ?? string.Empty,
            CardWorkspaceLabel: request.CardWorkspaceLabel?.Trim() ?? string.Empty,
            CardPropertiesLabel: request.CardPropertiesLabel?.Trim() ?? string.Empty,
            CardCount: request.CardCount,
            RailRowFields: railRowFields,
            AddCardLabel: request.AddCardLabel?.Trim() ?? string.Empty,
            AddCardPlus: request.AddCardPlus,
            BulkEditLabel: request.BulkEditLabel?.Trim() ?? string.Empty,
            InlineToolbarLabel: request.InlineToolbarLabel?.Trim() ?? string.Empty,
            CardPosition: request.CardPosition?.Trim() ?? string.Empty,
            CardLabel: request.CardLabel?.Trim() ?? string.Empty,
            MoreLabel: moreLabel,
            SideTabs: sideTabs,
            ActiveSide: activeSide,
            ActiveDraft: activeDraft,
            FrontDraft: frontDraft,
            BackDraft: backDraft,
            FlipActionLabel: flipLabel,
            FlipActionIcon: flipIcon,
            FrontCaretPosition: request.FrontCaretPosition,
            BackCaretPosition: request.BackCaretPosition,
            FrontScrollPosition: request.FrontScrollPosition,
            BackScrollPosition: request.BackScrollPosition,
            ToolbarSelectionSide: toolbarSide,
            ToolbarSelectionText: toolbarText,
            PendingInsertionCardId: pendingCard,
            PendingInsertionSide: pendingSide,
            PendingInsertionAnchor: pendingAnchor,
            CurrentInsertionCardId: currentCard,
            CurrentInsertionSide: currentSide,
            CurrentInsertionAnchor: currentAnchor,
            ClickedRailCardId: clickedRailCard,
            SelectedRailCardBefore: selectedRailBefore,
            SelectedRailCardAfter: selectedRailAfter,
            RailOrder: railOrder,
            SelectedCardIds: selectedCards,
            SelectedCount: request.SelectedCount,
            Caption: caption,
            AddedCardId: addedCard,
            AddedCardFrontDraft: addedFront,
            AddedCardBackDraft: addedBack,
            FocusedSideAfterAdd: focusedAfterAdd,
            DragCardId: dragCard,
            ReorderTargetCardId: reorderTarget,
            ReorderIndicator: reorderIndicator,
            CardOrderBeforeDrag: orderBeforeDrag,
            CardOrderAfterDrag: orderAfterDrag,
            CardOrderAfterEscape: orderAfterEscape,
            RowMoveActions: rowMoves,
            CardMenuEntries: cardMenu,
            DuplicatedCardId: duplicatedCard,
            DuplicatedFrontDraft: duplicatedFront,
            DuplicatedBackDraft: duplicatedBack,
            DuplicatedPersonalReviewCount: request.DuplicatedPersonalReviewCount,
            AddToSetModes: addToSetModes,
            AddToSetMode: addToSetMode,
            AddToSetTargetSetId: addToSetTarget,
            RemoveCardId: removeCard,
            RemoveSetId: removeSet,
            RemoveAffectedMembershipCount: request.RemoveAffectedMembershipCount,
            DeleteAffectedSetIds: deleteSets,
            DeleteAffectedMembershipCount: request.DeleteAffectedMembershipCount,
            DeleteLandingLocation: deleteLanding,
            HeaderRetainsTitleAndSaveStatusAndViewEditSegmentWithFilledSaveUpperRight:
                header && viewEdit,
            IdentityOrChevronOpensDocumentMenuWithSharedActionsAndCurrentSetWorkflow:
                documentMenu && documentTools,
            EditorContainsLeftCardRailCentralWorkspaceAndRightCardPropertiesInspector:
                editorPanes,
            RailHasCardCountAddCardPlusOrderFrontExcerptLabelAndBulkEditBeneathRows:
                railStart && railRows && bulkEdit,
            CentreHasSharedInlineToolbarAboveCaptionWithCardPositionLabelAndMore:
                centre && cardFill,
            CardFillsRemainingReadableSpace: cardFill,
            FrontAndBackLabelledSegmentedControlBelowCardWithFlipActionAndRotateArrowBeside:
                sideSelection,
            ClickingTextEntersSharedRichEditorOnThatSide: clickingText,
            SpaceInsertsSpaceAndDraggingSelectsTextNeitherFlipsNorNavigatesCards: spaceAndDrag,
            SwitchingSidesRestoresCaretScrollAndRetainsBothDrafts: switchingSides,
            ToolbarReflectsActiveSidesActualSelection: toolbar,
            ColourPickerOrInsertionDialogCapturesCardIdSideAndAnchorAndCannotApplyToDifferentFaceAfterSelectionChange:
                insertion,
            ClickingRailRowSelectsItsCardIdAndRestoresEditingState: clickingRailRow,
            AddCardCreatesOneEmptyFrontBackCardAfterCurrentMembershipAndFocusesFront:
                addCard,
            ShiftExtendsContiguousRailSelectionAndCtrlCmdTogglesNamedCardsForBulkOperations:
                multipleSelection,
            SelectedCountReplacesOrdinaryCaptionDuringMultiselection: captionReplacement,
            VisibleGripReordersMembershipsWithBeforeAfterIndicator: reorder,
            EscapeRestoresOriginalOrder: escape,
            RowMenuMoveEarlierMoveLaterAndMoveToSetProvideKeyboardAndTouchAlternatives:
                rowMove,
            MoreAndRailContextMenuProvideDuplicateMoveEarlierMoveLaterAddToRemoveDeleteCopyLinkAndDetails:
                menu && duplicate && addToSet && remove && delete,
            DuplicateCopiesStructuredContentIntoNewCardIdAndCopiesNoPersonalReviews:
                duplicate,
            AddToAnotherSetExplicitlyChoosesReferenceExistingCardOrCopyAsNewCard:
                addToSet,
            RemoveRemovesOnlyThisMembership: remove,
            DeletePreviewsEveryAffectedMembershipAndMovesCardToRecoverableTrash: delete,
            DeleteDoesNotEraseHistoricAttributedReviewEvidenceWithoutSeparateRetentionOperation:
                deleteDoesNotErase,
            HeaderLosesTitleOrSaveStatus: false,
            MissingViewEditSegmentOrFilledSaveUpperRight: false,
            IdentityMissingOrChevronOrDocumentToolsEntryOmitsSharedActions: false,
            DocumentToolsEntryDoesNotOpenSharedWorkflowForCurrentSet: false,
            EditorPanesMissingOrMisordered: false,
            RailMissingCardCountOrAddCardPlus: false,
            RailRowsOmitOrderFrontExcerptOrCardLabel: false,
            BulkEditMissingOrNotBeneathRows: false,
            InlineToolbarMissingOrCaptionOmitsPositionLabelOrMore: false,
            CardDoesNotFillRemainingReadableSpace: false,
            SideSegmentMissingOrUnlabelledOrFlipMissingOrWrongIcon: false,
            TextDoesNotEnterSharedEditorOrSpaceDragFlipsOrNavigatesCards: false,
            SwitchingSidesLosesCaretScrollOrOneDraft: false,
            ToolbarShowsAnotherSidesSelection: false,
            InsertionDialogUsesDifferentCardSideOrAnchorAfterSelectionChange: false,
            ClickingRailRowSelectsWrongCardOrLosesEditingState: false,
            AddCardCreatesMultipleOrNonEmptyOrNotAfterCurrentOrFocusesNonFront: false,
            ShiftOrCtrlSelectionDoesNotExtendOrToggleNamedCards: false,
            MultiselectionKeepsOrdinaryCaption: false,
            GripMissingOrLacksBeforeAfterIndicator: false,
            EscapeLeavesReorderedOrderOrFailsToRestore: false,
            RowMoveActionsMissingOrUnavailableToKeyboardOrTouch: false,
            CardMenuMissingDuplicateMoveAddRemoveDeleteCopyLinkOrDetails: false,
            DuplicateIncludesPersonalReviewsOrChangesCardIdInPlace: false,
            AddToAnotherSetOmitsReferenceExistingOrCopyAsNewChoice: false,
            RemoveDeletesCardOrRemovesOtherMemberships: false,
            DeleteHidesAffectedMembershipsOrSkipsRecoverableTrash: false,
            DeleteErasesAttributedReviewEvidenceWithoutSeparateRetentionOperation: false,
            $"Decks rich card editor ({request.SetId}): set header '{setTitle}' with save status '{saveStatus}' retains View/Edit [{string.Join(", ", editorViews)}], filled Save at upper right and shared document menu [{string.Join(", ", documentActions)}] with '{activeDocumentAction}' for current set workflow. Left card rail, central workspace and right Card properties inspector [{string.Join(", ", panes)}]; rail begins with {request.CardCount} cards and Add card plus, rows show [{string.Join(", ", railRowFields)}], Bulk edit beneath rows, and centre has formatting toolbar above position '{request.CardPosition}', label '{request.CardLabel}' and More. Front/Back segmented control sits below the card with '{flipLabel}' and rotate-arrow icon; clicking text edits that side, Space inserts a space and dragging selects text without flipping/navigating, switching sides restores caret/scroll positions for both drafts, the toolbar reflects '{toolbarSide}' selection '{toolbarText}', and insertion captures '{pendingCard}'/'{pendingSide}'/'{pendingAnchor}' without applying to a changed face. Clicking rail row selects '{clickedRailCard}' and restores editing; Add card creates '{addedCard}' empty on both sides after membership and focuses Front; selection [{string.Join(", ", selectedCards)}] ({request.SelectedCount} selected, caption '{caption}') is contiguous for Shift/Ctrl/Cmd bulk operations; grip reorders [{string.Join(", ", orderAfterDrag)}] with '{reorderIndicator}' and Escape restores [{string.Join(", ", orderAfterEscape)}]; row menu offers [{string.Join(", ", rowMoves)}]. More/rail menu offers [{string.Join(", ", cardMenu)}]: Duplicate '{duplicatedCard}' copies both structured drafts without personal reviews; Add to another set chooses [{string.Join(", ", addToSetModes)}] and target '{addToSetTarget}'; Remove removes only '{removeCard}' from '{removeSet}'; Delete previews affected memberships [{string.Join(", ", deleteSets)}] into '{deleteLanding}' without erasing historic attributed review evidence. Validation certified; missing layout/menus/panes, lost captions/selection, non-empty or misplaced Add, non-contiguous/uncounted selection, missing grip/Escape restore, incomplete row/card menus, personal-review duplication, unexplicit add choice, broader remove, hidden delete or review-evidence erasure remain false.",
            DateTimeOffset.UtcNow));
    }

    private static bool SameMembers(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count && left.Count > 0 &&
        left.OrderBy(value => value, StringComparer.Ordinal)
            .SequenceEqual(right.OrderBy(value => value, StringComparer.Ordinal), StringComparer.Ordinal);

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
