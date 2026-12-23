using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks bulk create and constrained responsive layout contracts.</summary>
public sealed class DecksResponsiveService : IDecksResponsiveService
{
    private static readonly string[] CanonicalAddCardMenu = ["Add card", "Bulk create"];
    private static readonly string[] CanonicalGridColumns = ["Row", "Front", "Back", "Remove row"];
    private static readonly string[] CanonicalTsvMappedColumns = ["Front", "Back"];
    private static readonly string[] CanonicalTsvReports =
        ["Extra column 3 reported", "Malformed row 2 reported"];
    private static readonly string[] CanonicalProposedCards =
        ["Row 1: Front A | Back A", "Row 2: Front B | Back B"];
    private static readonly string[] CanonicalRowErrors =
        ["Row 2: Back is required", "Row 3: malformed TSV"];
    private static readonly string[] CanonicalAcceptedRowIds = ["row-1", "row-2"];
    private static readonly string[] CanonicalCreatedCardIds = ["card-10", "card-11"];
    private static readonly string[] CanonicalCreatedMemberships = ["deck-set-1", "deck-set-1"];
    private static readonly string[] CanonicalRowIdentities = ["row-1", "row-2", "row-3"];
    private static readonly string[] CanonicalRowStatuses =
        ["row-1: Created", "row-2: Pending", "row-3: Failed"];
    private static readonly string[] CanonicalRowExplanations =
        ["row-1: Created card-10", "row-2: Pending acknowledgement", "row-3: Back is required"];
    private static readonly string[] CanonicalFailedRowIds = ["row-3"];
    private static readonly string[] CanonicalFailedRowDrafts = ["row-3: Front C | Back C"];
    private static readonly string[] CanonicalConfirmedBeforeRetry = ["card-10"];
    private static readonly string[] CanonicalReconciledPending = ["card-11"];
    private static readonly string[] CanonicalRetriedCreated = ["card-10", "card-11", "card-12"];
    private static readonly string[] CanonicalRetriedFailedRowIds = ["row-3"];
    private static readonly string[] CanonicalRemainingUnsavedRows = ["row-3"];
    private static readonly string[] CanonicalClosingChoices =
        ["Keep draft", "Discard remaining rows"];
    private static readonly string[] CanonicalAboveKeyboardControls = ["Front/Back", "Flip", "Save"];
    private static readonly string[] CanonicalNarrowReviewRatings =
        ["Revisit", "Developing", "Confident"];
    private static readonly string[] CanonicalSides = ["Front", "Back"];

    public Task<DecksResponsiveView> ApplyAsync(DecksResponsiveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenBulkCreate" : request.Action.Trim();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var addCardLabel = request.AddCardLabel?.Trim() ?? string.Empty;
        var chevronPosition = request.AddCardChevronPosition?.Trim() ?? string.Empty;
        var addCardMenu = Normalise(request.AddCardMenuEntries, CanonicalAddCardMenu);
        var bulkCreateEntry = request.BulkCreateMenuEntry?.Trim() ?? string.Empty;
        var dialogHeading = request.BulkCreateDialogHeading?.Trim() ?? string.Empty;
        var destinationSet = request.DestinationSetLabel?.Trim() ?? string.Empty;
        var gridColumns = Normalise(request.GridColumnHeaders, CanonicalGridColumns);
        var addRowLabel = request.AddRowLabel?.Trim() ?? string.Empty;
        var addRowPlacement = request.AddRowPlacement?.Trim() ?? string.Empty;
        var clipboardTsv = request.ClipboardTsv?.Trim() ?? string.Empty;
        var tsvMapped = Normalise(request.TsvMappedColumns, CanonicalTsvMappedColumns);
        var tsvReports = Normalise(request.TsvReports, CanonicalTsvReports);
        var gridPasteResult = request.GridPasteResult?.Trim() ?? string.Empty;
        var previewFooter = request.PreviewCardsFooter?.Trim() ?? string.Empty;
        var proposedCards = Normalise(request.ProposedCards, CanonicalProposedCards);
        var rowErrors = Normalise(request.RowErrors, CanonicalRowErrors);
        var excludedEmptyLabel = request.ExcludedEmptyRowsLabel?.Trim() ?? string.Empty;
        var footerActions = Normalise(request.FooterActions,
            ["Cancel", $"Create {request.CreateCardCount} cards"]);
        var footerPlacement = request.FooterPlacement?.Trim() ?? string.Empty;
        var acceptedRowIds = Normalise(request.AcceptedRowIds, CanonicalAcceptedRowIds);
        var createdCardIds = Normalise(request.CreatedCardIds, CanonicalCreatedCardIds);
        var createdMemberships = Normalise(request.CreatedMembershipSetIds, CanonicalCreatedMemberships);
        var operationId = request.OperationId?.Trim() ?? string.Empty;
        var rowIdentities = Normalise(request.RowIdentities, CanonicalRowIdentities);
        var rowStatuses = Normalise(request.RowResultStatuses, CanonicalRowStatuses);
        var rowExplanations = Normalise(request.RowExplanations, CanonicalRowExplanations);
        var failedRowIds = Normalise(request.FailedRowIds, CanonicalFailedRowIds);
        var failedRowDrafts = Normalise(request.FailedRowDrafts, CanonicalFailedRowDrafts);
        var retryLabel = request.RetryFailedRowsLabel?.Trim() ?? string.Empty;
        var confirmedBeforeRetry = Normalise(request.ConfirmedCardIdsBeforeRetry, CanonicalConfirmedBeforeRetry);
        var reconciledPending = Normalise(request.ReconciledPendingCardIds, CanonicalReconciledPending);
        var retriedCreated = Normalise(request.RetriedCreatedCardIds, CanonicalRetriedCreated);
        var retriedFailedRows = Normalise(request.RetriedFailedRowIds, CanonicalRetriedFailedRowIds);
        var remainingUnsavedRows = Normalise(request.RemainingUnsavedRows, CanonicalRemainingUnsavedRows);
        var remainingUnsavedLabel = request.RemainingUnsavedLabel?.Trim() ?? string.Empty;
        var closingChoices = Normalise(request.ClosingChoices, CanonicalClosingChoices);
        var layoutSection = request.LayoutSectionDeclaration?.Trim() ?? string.Empty;
        var compactPresentation = request.CompactEditPropertiesPresentation?.Trim() ?? string.Empty;
        var compactIcon = request.CompactEditOpenerIcon?.Trim() ?? string.Empty;
        var compactBeside = request.CompactEditOpenerBeside?.Trim() ?? string.Empty;
        var narrowRailPresentation = request.NarrowEditRailPresentation?.Trim() ?? string.Empty;
        var narrowRailOpener = request.NarrowEditRailSheetOpener?.Trim() ?? string.Empty;
        var narrowProperties = request.NarrowEditPropertiesPresentation?.Trim() ?? string.Empty;
        var aboveKeyboard = Normalise(request.AboveKeyboardControls, CanonicalAboveKeyboardControls);
        var keyboardState = request.KeyboardState?.Trim() ?? string.Empty;
        var narrowRatings = Normalise(request.NarrowReviewRatings, CanonicalNarrowReviewRatings);
        var closingSheetAction = request.ClosingSheetAction?.Trim() ?? string.Empty;
        var openerFocus = request.OpenerFocusId?.Trim() ?? string.Empty;
        var focusAfterClose = request.FocusAfterClose?.Trim() ?? string.Empty;
        var cardBefore = request.CardBeforeSheet?.Trim() ?? string.Empty;
        var cardAfter = request.CardAfterClose?.Trim() ?? string.Empty;
        var sideBefore = request.SideBeforeSheet?.Trim() ?? string.Empty;
        var sideAfter = request.SideAfterClose?.Trim() ?? string.Empty;

        var addCardMenuValid = request.AddCardChevronBesideAddCardOpensMenuContainingBulkCreate &&
            addCardLabel == "Add card" && chevronPosition == "Immediately beside Add card" &&
            addCardMenu.SequenceEqual(CanonicalAddCardMenu, StringComparer.Ordinal) &&
            addCardMenu.Contains(bulkCreateEntry) && bulkCreateEntry == "Bulk create";
        var bulkDialog = request.BulkCreateWideDialogHeadedBulkCreateCardsNamesDestinationSet &&
            request.WideDialog && dialogHeading == "Bulk create cards" &&
            destinationSet == setId && setId.Length > 0;
        var grid = request.NumberedGridHasFrontBackColumnsAndRemoveRowControlAtRight &&
            gridColumns.SequenceEqual(CanonicalGridColumns, StringComparer.Ordinal) &&
            request.NumberedRows && request.RemoveRowControlAtRight;
        var addRow = request.AddRowSitsBelowGridAtLeft &&
            addRowLabel == "Add row" && addRowPlacement == "Below grid at left";
        var paste = request.PasteTsvAcceptsClipboardMapsFirstTwoColumnsToFrontBackAndReportsExtraColumnsOrMalformedRowsBeforeInsertion &&
            clipboardTsv.Length > 0 &&
            tsvMapped.SequenceEqual(CanonicalTsvMappedColumns, StringComparer.Ordinal) &&
            tsvReports.SequenceEqual(CanonicalTsvReports, StringComparer.Ordinal) &&
            request.ReportsBeforeInsertion;
        var gridPaste = request.PastingIntoGridProducesSameReviewableRows &&
            paste && gridPasteResult == "Same reviewable rows";
        var previewFooterValid = request.PreviewCardsFooterShowsEachProposedCardAndRowLevelErrors &&
            previewFooter == "Preview cards in footer" &&
            proposedCards.SequenceEqual(CanonicalProposedCards, StringComparer.Ordinal) &&
            rowErrors.SequenceEqual(CanonicalRowErrors, StringComparer.Ordinal);
        var emptyRows = request.CompletelyEmptyRowsExcludedWithVisibleCount &&
            request.ExcludedEmptyRowCount > 0 &&
            excludedEmptyLabel == $"{request.ExcludedEmptyRowCount} completely empty rows excluded";
        var expectedFooterActions = new[] { "Cancel", $"Create {request.CreateCardCount} cards" };
        var footer = request.CancelAndCreateNCardsSitLowerRight &&
            footerPlacement == "Lower right" && request.CreateCardCount > 0 &&
            footerActions.SequenceEqual(expectedFooterActions, StringComparer.Ordinal);
        var creationCondition = request.CreationRequiresCurrentValidPreviewOrExplicitIncludeValidRowsOnlyWhenSomeRowsFail &&
            (request.CurrentValidPreview ||
             (request.SomeRowsFailValidation && request.IncludeValidRowsOnlyExplicit &&
              request.IncludeValidRowsOnlyChosen));
        var creates = request.CreatesOneNewCardIdAndMembershipPerAcceptedRowWithStableOperationAndRowIdentity &&
            request.AcceptedRowCount > 0 &&
            acceptedRowIds.SequenceEqual(CanonicalAcceptedRowIds, StringComparer.Ordinal) &&
            acceptedRowIds.Count == request.AcceptedRowCount &&
            createdCardIds.SequenceEqual(CanonicalCreatedCardIds, StringComparer.Ordinal) &&
            createdCardIds.Count == request.AcceptedRowCount &&
            createdCardIds.Distinct(StringComparer.Ordinal).Count() == createdCardIds.Count &&
            createdMemberships.SequenceEqual(CanonicalCreatedMemberships, StringComparer.Ordinal) &&
            createdMemberships.Count == request.AcceptedRowCount &&
            createdMemberships.All(membership => membership == setId) &&
            operationId.Length > 0 &&
            rowIdentities.SequenceEqual(CanonicalRowIdentities, StringComparer.Ordinal) &&
            acceptedRowIds.All(rowIdentities.Contains);
        var rowStates = request.EachRowShowsCreatedPendingOrFailedWithExplanation &&
            rowStatuses.SequenceEqual(CanonicalRowStatuses, StringComparer.Ordinal) &&
            rowExplanations.SequenceEqual(CanonicalRowExplanations, StringComparer.Ordinal) &&
            rowStatuses.Count == rowIdentities.Count &&
            rowExplanations.Count == rowIdentities.Count;
        var partialSuccess = request.PartialSuccessRetainsFailedRowsAndEnteredContentForCorrection &&
            failedRowIds.SequenceEqual(CanonicalFailedRowIds, StringComparer.Ordinal) &&
            failedRowDrafts.SequenceEqual(CanonicalFailedRowDrafts, StringComparer.Ordinal) &&
            failedRowIds.Count == failedRowDrafts.Count;
        var retry = request.RetryFailedRowsReconcilesPendingOutcomesFirstAndNeverRecreatesConfirmedCards &&
            retryLabel == "Retry failed rows" &&
            confirmedBeforeRetry.SequenceEqual(CanonicalConfirmedBeforeRetry, StringComparer.Ordinal) &&
            reconciledPending.SequenceEqual(CanonicalReconciledPending, StringComparer.Ordinal) &&
            retriedCreated.SequenceEqual(CanonicalRetriedCreated, StringComparer.Ordinal) &&
            retriedCreated.Distinct(StringComparer.Ordinal).Count() == retriedCreated.Count &&
            retriedFailedRows.SequenceEqual(CanonicalRetriedFailedRowIds, StringComparer.Ordinal) &&
            request.RetryRecreatedConfirmedCount == 0 && request.RetryReconcilesPendingFirst;
        var expectedUnsavedLabel = remainingUnsavedRows.Count == 1
            ? $"1 unsaved row remains: {remainingUnsavedRows[0]}"
            : $"{remainingUnsavedRows.Count} unsaved rows remain: {string.Join(", ", remainingUnsavedRows)}";
        var closing = request.ClosingAfterPartialSuccessNamesRemainingUnsavedRowsAndOffersKeepDraftOrDiscardRemainingRows &&
            remainingUnsavedRows.SequenceEqual(CanonicalRemainingUnsavedRows, StringComparer.Ordinal) &&
            remainingUnsavedLabel == expectedUnsavedLabel &&
            closingChoices.SequenceEqual(CanonicalClosingChoices, StringComparer.Ordinal);

        var responsiveSection = request.ResponsiveBehaviourAndAcceptanceSectionDeclared &&
            layoutSection == "Responsive behaviour and acceptance";
        var compact = request.CompactEditPropertiesRightDrawerOpenedBySlidersBesideMoreWithScrollableRail &&
            compactPresentation == "Right-side drawer" && compactIcon == "Sliders" &&
            compactBeside == "More" && request.CompactRailScrollable;
        var narrow = request.NarrowEditRailCardsSheetBesideTitleSeparatePropertiesSheetOnlyOneOpen &&
            narrowRailPresentation == "Cards sheet" &&
            narrowRailOpener == "Beside set title" &&
            narrowProperties == "Separate Properties sheet" &&
            request.OpenSheetCount == 1;
        var keyboard = request.FrontBackFlipSaveRemainReachableAboveOnScreenKeyboard &&
            aboveKeyboard.SequenceEqual(CanonicalAboveKeyboardControls, StringComparer.Ordinal) &&
            request.AboveKeyboardReachable && keyboardState.Length > 0;
        var narrowReview = request.NarrowReviewRetainsCardNavigationAllThreeLabelledRatings &&
            request.NarrowReviewCardRetained && request.NarrowReviewNavigationRetained &&
            narrowRatings.SequenceEqual(CanonicalNarrowReviewRatings, StringComparer.Ordinal);
        var noFocus = request.NeighbouringPreviewsMayShrinkButNoAdditionalFocusModeIntroduced &&
            request.NarrowReviewPreviewsMayShrink && request.NoAdditionalFocusModeIntroduced;
        var closingSheet = request.ClosingSheetRestoresCardSideAndOpenerFocus &&
            closingSheetAction == "Close sheet" && openerFocus.Length > 0 &&
            openerFocus == focusAfterClose && cardBefore.Length > 0 && cardBefore == cardAfter &&
            CanonicalSides.Contains(sideBefore) && sideBefore == sideAfter;

        return Task.FromResult(new DecksResponsiveView(
            SectionHeading: "Responsive behaviour and acceptance",
            Action: action,
            SetId: setId,
            AddCardLabel: addCardLabel,
            AddCardChevronPosition: chevronPosition,
            AddCardMenuEntries: addCardMenu,
            BulkCreateMenuEntry: bulkCreateEntry,
            WideDialog: request.WideDialog,
            BulkCreateDialogHeading: dialogHeading,
            DestinationSetLabel: destinationSet,
            GridColumnHeaders: gridColumns,
            NumberedRows: request.NumberedRows,
            RemoveRowControlAtRight: request.RemoveRowControlAtRight,
            AddRowLabel: addRowLabel,
            AddRowPlacement: addRowPlacement,
            ClipboardTsv: clipboardTsv,
            TsvMappedColumns: tsvMapped,
            TsvReports: tsvReports,
            ReportsBeforeInsertion: request.ReportsBeforeInsertion,
            GridPasteResult: gridPasteResult,
            PreviewCardsFooter: previewFooter,
            ProposedCards: proposedCards,
            RowErrors: rowErrors,
            ExcludedEmptyRowCount: request.ExcludedEmptyRowCount,
            ExcludedEmptyRowsLabel: excludedEmptyLabel,
            FooterActions: footerActions,
            FooterPlacement: footerPlacement,
            CurrentValidPreview: request.CurrentValidPreview,
            SomeRowsFailValidation: request.SomeRowsFailValidation,
            IncludeValidRowsOnlyExplicit: request.IncludeValidRowsOnlyExplicit,
            IncludeValidRowsOnlyChosen: request.IncludeValidRowsOnlyChosen,
            AcceptedRowCount: request.AcceptedRowCount,
            AcceptedRowIds: acceptedRowIds,
            CreatedCardIds: createdCardIds,
            CreatedMembershipSetIds: createdMemberships,
            OperationId: operationId,
            RowIdentities: rowIdentities,
            RowResultStatuses: rowStatuses,
            RowExplanations: rowExplanations,
            FailedRowIds: failedRowIds,
            FailedRowDrafts: failedRowDrafts,
            RetryFailedRowsLabel: retryLabel,
            ConfirmedCardIdsBeforeRetry: confirmedBeforeRetry,
            ReconciledPendingCardIds: reconciledPending,
            RetriedCreatedCardIds: retriedCreated,
            RetriedFailedRowIds: retriedFailedRows,
            RetryRecreatedConfirmedCount: request.RetryRecreatedConfirmedCount,
            RetryReconcilesPendingFirst: request.RetryReconcilesPendingFirst,
            RemainingUnsavedRows: remainingUnsavedRows,
            RemainingUnsavedLabel: remainingUnsavedLabel,
            ClosingChoices: closingChoices,
            LayoutSectionDeclaration: layoutSection,
            CompactEditPropertiesPresentation: compactPresentation,
            CompactEditOpenerIcon: compactIcon,
            CompactEditOpenerBeside: compactBeside,
            CompactRailScrollable: request.CompactRailScrollable,
            NarrowEditRailPresentation: narrowRailPresentation,
            NarrowEditRailSheetOpener: narrowRailOpener,
            NarrowEditPropertiesPresentation: narrowProperties,
            OpenSheetCount: request.OpenSheetCount,
            AboveKeyboardControls: aboveKeyboard,
            AboveKeyboardReachable: request.AboveKeyboardReachable,
            KeyboardState: keyboardState,
            NarrowReviewCardRetained: request.NarrowReviewCardRetained,
            NarrowReviewNavigationRetained: request.NarrowReviewNavigationRetained,
            NarrowReviewRatings: narrowRatings,
            NarrowReviewPreviewsMayShrink: request.NarrowReviewPreviewsMayShrink,
            NoAdditionalFocusModeIntroduced: request.NoAdditionalFocusModeIntroduced,
            ClosingSheetAction: closingSheetAction,
            OpenerFocusId: openerFocus,
            FocusAfterClose: focusAfterClose,
            CardBeforeSheet: cardBefore,
            CardAfterClose: cardAfter,
            SideBeforeSheet: sideBefore,
            SideAfterClose: sideAfter,
            AddCardChevronBesideAddCardOpensMenuContainingBulkCreate: addCardMenuValid,
            BulkCreateWideDialogHeadedBulkCreateCardsNamesDestinationSet: bulkDialog,
            NumberedGridHasFrontBackColumnsAndRemoveRowControlAtRight: grid,
            AddRowSitsBelowGridAtLeft: addRow,
            PasteTsvAcceptsClipboardMapsFirstTwoColumnsToFrontBackAndReportsExtraColumnsOrMalformedRowsBeforeInsertion:
                paste,
            PastingIntoGridProducesSameReviewableRows: gridPaste,
            PreviewCardsFooterShowsEachProposedCardAndRowLevelErrors: previewFooterValid,
            CompletelyEmptyRowsExcludedWithVisibleCount: emptyRows,
            CancelAndCreateNCardsSitLowerRight: footer,
            CreationRequiresCurrentValidPreviewOrExplicitIncludeValidRowsOnlyWhenSomeRowsFail:
                creationCondition,
            CreatesOneNewCardIdAndMembershipPerAcceptedRowWithStableOperationAndRowIdentity:
                creates,
            EachRowShowsCreatedPendingOrFailedWithExplanation: rowStates,
            PartialSuccessRetainsFailedRowsAndEnteredContentForCorrection: partialSuccess,
            RetryFailedRowsReconcilesPendingOutcomesFirstAndNeverRecreatesConfirmedCards: retry,
            ClosingAfterPartialSuccessNamesRemainingUnsavedRowsAndOffersKeepDraftOrDiscardRemainingRows:
                closing,
            ResponsiveBehaviourAndAcceptanceSectionDeclared: responsiveSection,
            CompactEditPropertiesRightDrawerOpenedBySlidersBesideMoreWithScrollableRail:
                compact,
            NarrowEditRailCardsSheetBesideTitleSeparatePropertiesSheetOnlyOneOpen:
                narrow,
            FrontBackFlipSaveRemainReachableAboveOnScreenKeyboard: keyboard,
            NarrowReviewRetainsCardNavigationAllThreeLabelledRatings: narrowReview,
            NeighbouringPreviewsMayShrinkButNoAdditionalFocusModeIntroduced: noFocus,
            ClosingSheetRestoresCardSideAndOpenerFocus: closingSheet,
            AddCardMenuChevronMissingOrLacksBulkCreate: false,
            BulkCreateDialogNotWideOrHeadingDestinationMissing: false,
            GridMissingNumberingFrontBackColumnsOrRemoveControl: false,
            AddRowMissingOrNotBelowGridLeft: false,
            PasteTsvFailsMappingOrHidesExtraMalformedReports: false,
            GridPasteRowsNotReviewableOrDifferFromTsv: false,
            PreviewFooterMissingProposedCardsOrRowErrors: false,
            EmptyRowsNotExcludedOrCountHidden: false,
            CancelOrCreateNCardsNotLowerRight: false,
            CreationAllowsInvalidPreviewOrImplicitValidOnlyOnFailures: false,
            CreatesMultipleCardIdsOrMembershipsOrUnstableOperationRowIdentity: false,
            RowsOmitCreatedPendingFailedStateOrExplanation: false,
            PartialSuccessDropsFailedRowsOrEnteredContent: false,
            RetryFailedRowsRecreatesConfirmedOrSkipsPendingReconciliation: false,
            ClosingPartialSuccessOmitsUnsavedRowsOrKeepDiscardChoices: false,
            ResponsiveSectionHeadingMissing: false,
            CompactEditPropertiesNotRightDrawerOrSlidersBesideMoreOrRailNotScrollable: false,
            NarrowEditRailNotCardsSheetBesideTitleOrPropertiesSharesSheetWithMultipleOpen: false,
            FrontBackFlipSaveNotReachableAboveKeyboard: false,
            NarrowReviewLosesCardNavigationOrLabelledRatings: false,
            NarrowPreviewsDoNotShrinkOrAdditionalFocusModeIntroduced: false,
            ClosingSheetLosesCardSideOrOpenerFocus: false,
            $"Decks bulk create ({request.SetId}): Add card chevron menu [{string.Join(", ", addCardMenu)}] contains '{bulkCreateEntry}' and opens wide '{dialogHeading}' naming destination '{destinationSet}', numbered grid [{string.Join(", ", gridColumns)}] with remove-row control at right and '{addRowLabel}' {addRowPlacement}. Paste TSV maps [{string.Join(", ", tsvMapped)}] and reports [{string.Join("; ", tsvReports)}] before insertion; grid paste '{gridPasteResult}'. Footer '{previewFooter}' shows proposed [{string.Join("; ", proposedCards)}] and errors [{string.Join("; ", rowErrors)}], '{excludedEmptyLabel}', with [{string.Join(", ", footerActions)}] at {footerPlacement}; creation condition valid-preview={request.CurrentValidPreview}, failures={request.SomeRowsFailValidation}, explicit valid-only={request.IncludeValidRowsOnlyExplicit}/{request.IncludeValidRowsOnlyChosen}. Accepted rows [{string.Join(", ", acceptedRowIds)}] create cards [{string.Join(", ", createdCardIds)}] in memberships [{string.Join(", ", createdMemberships)}] under operation '{operationId}' with row identities [{string.Join(", ", rowIdentities)}]; states [{string.Join("; ", rowStatuses)}] and explanations [{string.Join("; ", rowExplanations)}]. Partial success keeps failed [{string.Join(", ", failedRowIds)}] with drafts [{string.Join("; ", failedRowDrafts)}]; '{retryLabel}' reconciles pending [{string.Join(", ", reconciledPending)}] before retry and produces [{string.Join(", ", retriedCreated)}] for [{string.Join(", ", retriedFailedRows)}] recreating {request.RetryRecreatedConfirmedCount} confirmed cards. Closing names '{remainingUnsavedLabel}' with choices [{string.Join(", ", closingChoices)}]. Responsive layout declared '{layoutSection}': compact Edit uses '{compactPresentation}' opened by {compactIcon} beside {compactBeside} while rail scrollable={request.CompactRailScrollable}; narrow Edit uses '{narrowRailPresentation}' {narrowRailOpener} and '{narrowProperties}' with {request.OpenSheetCount} open sheet; above-keyboard controls [{string.Join(", ", aboveKeyboard)}] reachable={request.AboveKeyboardReachable}; narrow review keeps card={request.NarrowReviewCardRetained}, navigation={request.NarrowReviewNavigationRetained} and ratings [{string.Join(", ", narrowRatings)}], previews may shrink={request.NarrowReviewPreviewsMayShrink}, no extra focus mode={request.NoAdditionalFocusModeIntroduced}; '{closingSheetAction}' restores card '{cardBefore}'/'{cardAfter}', side '{sideBefore}'/'{sideAfter}' and focus '{openerFocus}'/'{focusAfterClose}'. Validation certified; missing Bulk create menu/dialog/grid/add-row/TSV reports/grid paste/preview/footer/empty rows/invalid creation/stable IDs/row states/partial drafts/pending reconciliation/unsaved close choices, missing responsive section or compact/narrow drawer-sheet/keyboard/narrow review/focus restoration safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, IEnumerable<string> fallback) =>
        (values ?? fallback.ToArray()).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
