using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Write layout: Sections pane, section operations, views, Continuous,
/// pagination/zoom, page setup, breaks, headers/footers and reading order.</summary>
public sealed class WriteLayoutService : IWriteLayoutService
{
    public Task<WriteLayoutView> ApplyAsync(WriteLayoutRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var rows = (request.SectionsPaneRows ?? ["Introduction", "  Heading 1: Context", "Findings"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var footer = (request.PaneFooter ??
            ["Continuous", "Pages", "Book", "Section count: 2", "Word count: 845"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var sectionMenu = (request.SectionMenu ??
            ["Rename", "Add before", "Add after", "Add subsection", "Move to", "Duplicate",
             "Copy section link", "Delete section"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var viewMenu = (request.ViewMenu ?? ["Continuous", "Pages", "Book", "Read aloud"])
            .Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        var breaks = (request.InsertBreaks ??
            ["Page break", "Section break: Next page", "Section break: Continuous", "Column break"])
            .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
        var reading = (request.ReadingStructure ?? ["Heading 1: Introduction", "Heading 2: Context", "Table: Results", "Figure: Map"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var view = request.CurrentView is "Pages" or "Book" ? request.CurrentView : "Continuous";
        var layout = string.Equals(request.DocumentLayoutScope, "Selected section", StringComparison.OrdinalIgnoreCase)
            ? "Selected section" : "Whole document";
        var constructor = view == "Continuous";
        var breakTypeExplicit = request.BreakTypeExplicitAndColumnBreakOnlyWhenApplicable &&
            string.Equals(request.BreakInsertionPoint, "Caret", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new WriteLayoutView(
            "Write sections, views and page layout",
            action,
            request.DocumentId,
            SectionsPaneLayoutCorrect:
                request.SectionsPaneTitleLeftAndNewSectionPlusRight &&
                request.FooterHasViewSelectorContinuousPagesBookQuickButtonsAndActualCounts &&
                footer.Any(f => f.StartsWith("Word count", StringComparison.OrdinalIgnoreCase)),
            SectionsPaneRows: rows,
            DerivedHeadingsIndentedWithLevelIcons:
                request.DerivedHeadingsIndentedBelowSectionWithLevelIcons,
            ClickingSectionRevealsContentAndHeadingRevealsParagraph:
                request.ClickingSectionRevealsContentAndHeadingRevealsParagraph,
            ExpandingRowDoesNotChangeSelection:
                request.ExpandingRowDoesNotChangeSelection,
            PaneFooter: footer,
            FooterHasViewSelectorQuickButtonsAndActualCounts:
                request.FooterHasViewSelectorContinuousPagesBookQuickButtonsAndActualCounts &&
                footer.Count >= 5,
            NewSectionName: request.NewSectionName?.Trim(),
            SectionDestination: request.SectionDestination,
            NewSectionFormAnchoredWithNameAndDestination:
                request.NewSectionFormAnchoredToPlusWithNameAndDestination &&
                !string.IsNullOrWhiteSpace(request.NewSectionName),
            CreateSectionInsertsOneAndFocusesName:
                request.CreateSectionInsertsOneAndFocusesNameInOutline,
            EnterCommitsEscapeCancelRetainsDocument:
                request.EnterCommitsValidNameEscapeCancelRetainsDocumentUnchanged,
            SectionMenu: sectionMenu,
            SectionMenuComplete:
                sectionMenu.SequenceEqual(
                    ["Rename", "Add before", "Add after", "Add subsection", "Move to", "Duplicate",
                     "Copy section link", "Delete section"], StringComparer.Ordinal),
            RenamingAuthoredSectionChangesLabelDerivedHeadingEditsHeadingText:
                request.RenamingAuthoredSectionChangesLabelDerivedHeadingEditsHeadingText,
            DerivedHeadingRenameSubjectToEditingMode:
                request.DerivedHeadingRenameSubjectToEditingMode,
            SectionGripsDragReorderWithTargetsHoverEdgeScroll:
                request.SectionGripsDragReorderWithBeforeAfterInsideTargetsHoverExpansionEdgeScroll,
            MoveToProvidesEquivalentDestinationPicker:
                request.MoveToProvidesEquivalentDestinationPicker,
            InvalidCyclesAndStaleDestinationsLeaveHierarchyIntact:
                request.InvalidCyclesAndStaleDestinationsLeaveHierarchyIntact,
            MovingSectionPreservesContentAndRecomputesNumbering:
                request.MovingSectionPreservesTextObjectsCommentsCitationsPendingSuggestionsAndNumbering,
            DeletingPopulatedSectionNamesContentMovesToRecovery:
                request.DeletingPopulatedSectionNamesSectionAndContentThenMovesToDocumentRecovery,
            DuplicatingCopiesOwnedContentWithNewAnchorsPreservingExternalRefs:
                request.DuplicatingCopiesOwnedContentWithNewAnchorsPreservingExternalRefs,
            OutlineExpansionAndPaneWidthPersonalViewSettings:
                request.OutlineExpansionAndPaneWidthPersonalViewSettings,
            ViewMenu: viewMenu,
            CurrentView: view,
            ToolbarViewsAndFooterSelectorOpenSameMenu:
                request.ToolbarViewsAndFooterSelectorOpenSameMenu,
            MenuCheckmarkShowsCurrentView: request.MenuCheckmarkShowsCurrentView,
            ReadAloudOpensSpeechTransportWithoutChangingView:
                request.ReadAloudOpensSpeechTransportWithoutChangingView &&
                viewMenu.Contains("Read aloud", StringComparer.Ordinal),
            SelectingViewPreservesDocumentSectionCaretCommentsReviewThenRevealsAnchor:
                request.SelectingViewPreservesDocumentSectionCaretCommentsReviewThenRevealsNearestAnchor,
            SelectingViewCreatesExportOrAnotherDocument: false,
            ContinuousUnpaginatedWithoutPaperCardsShadowsOrGaps:
                !constructor || request.ContinuousUnpaginatedWithoutPaperCardsShadowsOrArtificialGaps,
            PagesShowsAuthoredPaperDimensionsAndMargins:
                view != "Pages" || request.PagesShowsAuthoredPaperDimensionsAndMargins,
            BookPlacesFacingPagesRetainingLogicalOrderAndFirstPageConvention:
                view != "Book" ||
                request.BookPlacesFacingPagesInSpreadsRetainingLogicalOrderAndFirstPageConvention,
            ContinuousPreservesBreaksMarginsHeadersFootersFootnotesAndPagination:
                request.ContinuousPreservesPageSectionBreaksMarginsHeadersFootersFootnotesAndPagination,
            ExplicitBreaksAppearAsQuietLabelledMarkersWhenFormattingMarksShown:
                request.ExplicitBreaksAppearAsQuietLabelledMarkersWhenFormattingMarksShown,
            SelectingBreakMarkerExposesTypeAndProperties:
                request.SelectingBreakMarkerExposesTypeAndProperties,
            DeleteRemovesOnlyAuthoredBreakInAllowedEditMode:
                request.DeleteRemovesOnlyAuthoredBreakInAllowedEditMode,
            HeaderFooterContentAccessibleThroughInsertAndDocumentLayout:
                request.HeaderFooterContentAccessibleThroughInsertAndDocumentLayoutEvenIfNotShown,
            ContinuousWritingLaterPrintsUsingSameRetainedPageSetup:
                request.ContinuousWritingLaterPrintsUsingSameRetainedPageSetup,
            StatusPageIndicator: request.StatusPageIndicator,
            StatusShowsPageOfMOrCurrentSectionInContinuous:
                request.StatusShowsPageOfMOrCurrentSectionInContinuous,
            ClickingPageIndicatorOpensGoToPageNumericFieldWithValidBounds:
                request.ClickingPageIndicatorOpensGoToPageNumericFieldWithValidBounds,
            ZoomPercent: request.ZoomPercent,
            ZoomMinusPercentageSliderPlusAtStatusRight:
                request.ZoomMinusPercentageSliderPlusAtStatusRight &&
                request.ZoomPercent > 0,
            PercentageOpensExactValueAndFitWidthFitPageActualSize:
                request.PercentageOpensExactValueAndFitWidthFitPageActualSize,
            ZoomAndPinchChangeViewportOnly: request.ZoomAndPinchChangeViewportOnly,
            PaginationInProgressRetainsLastUsableLayoutWithUpdatingLabel:
                request.PaginationInProgressRetainsLastUsableLayoutWithUpdatingLabel,
            OpeningPaneAltersAuthoredPageDimensions: false,
            DocumentLayoutScope: layout,
            DocumentLayoutOpensRightLayoutPaneWithScopeSelector:
                request.DocumentLayoutOpensRightLayoutPaneWithScopeSelector &&
                (request.DocumentLayoutScope is "Whole document" or "Selected section"),
            PageSize: request.PageSize,
            Orientation: request.Orientation,
            Margins: request.Margins,
            Columns: request.Columns,
            PreviewAboveApplyShowsResultingGeometry: request.PreviewAboveApplyShowsResultingGeometry,
            ApplyCommitsNamedScopeAsOneUndoableChange:
                request.ApplyCommitsNamedScopeAsOneUndoableChange,
            InvalidDimensionsRemainEditableWithExplanation:
                request.InvalidDimensionsRemainEditableWithExplanation,
            CancelPreservesLastLayout: request.CancelPreservesLastLayout,
            InsertBreaks: breaks,
            BreakInsertionPoint: request.BreakInsertionPoint,
            BreakTypeExplicitAndColumnBreakOnlyWhenApplicable: breakTypeExplicit,
            ParagraphPropertiesKeepNextKeepLinesTogetherWidowOrphanIndependent:
                request.ParagraphPropertiesKeepNextKeepLinesTogetherWidowOrphanIndependent,
            ApplyingConstraintDoesNotMoveParagraphsBetweenSections:
                request.ApplyingConstraintDoesNotMoveParagraphsBetweenSections,
            ConstraintsPersistInContinuousEvenIfVisibleOnlyInPagesBookPrint:
                request.ConstraintsPersistInContinuousEvenIfVisibleOnlyInPagesBookPrint,
            UnsatisfiableConstraintShowsLayoutIssueNotSilentlyDiscarded:
                request.UnsatisfiableConstraintShowsLayoutIssueNotSilentlyDiscarded,
            InsertHeaderFooterShowsLabelledBoundaryWithDone:
                request.InsertHeaderFooterShowsLabelledBoundaryWithDone,
            ContextualControlsExposeFirstPageOddEvenDifferentAndLinkPreviousSection:
                request.ContextualControlsExposeFirstPageOddEvenDifferentAndLinkPreviousSection,
            PageNumberOpensFormatAndStartingNumberFormWithSectionScope:
                request.PageNumberOpensFormatAndStartingNumberFormWithSectionScope,
            SelectingBodyParagraphOrDoneExitsRegionEditingAndRestoresBodyFocus:
                request.SelectingBodyParagraphOrDoneExitsRegionEditingAndRestoresBodyFocus,
            HeaderFooterUsesRichTextEngineAndRetainsFieldsAsFields:
                request.HeaderFooterUsesRichTextEngineAndRetainsFieldsAsFields,
            HidingRepeatedDecorationDeletesOrFlattensPageNumberFields: false,
            ReadingStructure: reading,
            OutlineUpdatesWhenSemanticsChange: request.OutlineUpdatesWhenSemanticsChange,
            PositionedObjectsRetainReadingOrderAnchorExposedInProperties:
                request.PositionedObjectsRetainReadingOrderAnchorExposedInProperties,
            TabAndScreenReaderNavigationFollowLogicalOrderWithEntryExit:
                request.TabAndScreenReaderNavigationFollowLogicalOrderWithEntryExit,
            ChangingVisualLayoutOrFacingPagesReordersAssistiveContent: false,
            DocumentCheckIdentifiesMissingAltAmbiguousLinkTextHeadingIssuesWithLinks:
                request.DocumentCheckIdentifiesMissingAltAmbiguousLinkTextHeadingIssuesWithLinks,
            $"Write layout ({request.DocumentId}, view {view}, layout scope {layout}): Sections pane title left/New section plus right with rows [{string.Join(", ", rows)}], derived headings indented/level icons, section reveals content/heading reveals paragraph, expanding row keeps selection, footer [{string.Join(", ", footer)}] has view selector/quick Continuous/Pages/Book/actual counts ({request.FooterHasViewSelectorContinuousPagesBookQuickButtonsAndActualCounts && footer.Count >= 5}); New section '{request.NewSectionName}' anchored form with Name/Destination '{request.SectionDestination}' ({request.NewSectionFormAnchoredToPlusWithNameAndDestination && !string.IsNullOrWhiteSpace(request.NewSectionName)}), inserts one/focuses name ({request.CreateSectionInsertsOneAndFocusesNameInOutline}), Enter commits/Escape/Cancel keeps document ({request.EnterCommitsValidNameEscapeCancelRetainsDocumentUnchanged}); section menu [{string.Join(", ", sectionMenu)}] complete ({sectionMenu.SequenceEqual(["Rename", "Add before", "Add after", "Add subsection", "Move to", "Duplicate", "Copy section link", "Delete section"], StringComparer.Ordinal)}); renaming authored section changes label/derived heading edits heading text ({request.RenamingAuthoredSectionChangesLabelDerivedHeadingEditsHeadingText}) subject to editing mode ({request.DerivedHeadingRenameSubjectToEditingMode}). Section grips drag reorder before/after/inside with hover/edge scroll ({request.SectionGripsDragReorderWithBeforeAfterInsideTargetsHoverExpansionEdgeScroll}); Move to picker ({request.MoveToProvidesEquivalentDestinationPicker}); invalid cycles/stale destinations keep hierarchy ({request.InvalidCyclesAndStaleDestinationsLeaveHierarchyIntact}); moving preserves text/objects/comments/citations/pending suggestions/numbering ({request.MovingSectionPreservesTextObjectsCommentsCitationsPendingSuggestionsAndNumbering}); deleting populated names section/content/recovery ({request.DeletingPopulatedSectionNamesSectionAndContentThenMovesToDocumentRecovery}); duplicating new owned anchors/external refs ({request.DuplicatingCopiesOwnedContentWithNewAnchorsPreservingExternalRefs}); outline expansion/pane width personal ({request.OutlineExpansionAndPaneWidthPersonalViewSettings}). View menu [{string.Join(", ", viewMenu)}] current '{view}' checkmark ({request.ToolbarViewsAndFooterSelectorOpenSameMenu} / {request.MenuCheckmarkShowsCurrentView}); Read aloud opens speech transport without changing view ({request.ReadAloudOpensSpeechTransportWithoutChangingView && viewMenu.Contains("Read aloud", StringComparer.Ordinal)}); selecting view preserves doc/section/caret/comments/review then reveals anchor ({request.SelectingViewPreservesDocumentSectionCaretCommentsReviewThenRevealsNearestAnchor}) never creates export/doc (false). Continuous unpaginated without paper cards/shadows/gaps ({!constructor || request.ContinuousUnpaginatedWithoutPaperCardsShadowsOrArtificialGaps}); Pages shows authored paper dims/margins ({view != "Pages" || request.PagesShowsAuthoredPaperDimensionsAndMargins}); Book spreads logical order/first-page convention ({view != "Book" || request.BookPlacesFacingPagesInSpreadsRetainingLogicalOrderAndFirstPageConvention}); Continuous preserves breaks/margins/headers/footers/footnotes/pagination ({request.ContinuousPreservesPageSectionBreaksMarginsHeadersFootersFootnotesAndPagination}); breaks show quiet labelled markers when formatting marks on ({request.ExplicitBreaksAppearAsQuietLabelledMarkersWhenFormattingMarksShown}); selecting marker shows type/properties ({request.SelectingBreakMarkerExposesTypeAndProperties}); Delete removes only authored break in allowed editing mode ({request.DeleteRemovesOnlyAuthoredBreakInAllowedEditMode}); header/footer content accessible through Insert/Document layout even when not shown ({request.HeaderFooterContentAccessibleThroughInsertAndDocumentLayoutEvenIfNotShown}); Continuous writing later prints using same retained page setup ({request.ContinuousWritingLaterPrintsUsingSameRetainedPageSetup}). Status '{request.StatusPageIndicator}' shows Page n of m or section in Continuous ({request.StatusShowsPageOfMOrCurrentSectionInContinuous}); clicking opens Go to page numeric field/valid bounds ({request.ClickingPageIndicatorOpensGoToPageNumericFieldWithValidBounds}); zoom {request.ZoomPercent}% with minus/percentage/slider/plus ({request.ZoomMinusPercentageSliderPlusAtStatusRight && request.ZoomPercent > 0}) and exact value/Fit width/Fit page/Actual size ({request.PercentageOpensExactValueAndFitWidthFitPageActualSize}); zoom/pinch change viewport only ({request.ZoomAndPinchChangeViewportOnly}); pagination in progress retains last usable layout/Updating layout ({request.PaginationInProgressRetainsLastUsableLayoutWithUpdatingLabel}); opening pane never alters authored dimensions (false). Document layout opens right Layout pane with scope 'Whole document/Selected section' ({request.DocumentLayoutOpensRightLayoutPaneWithScopeSelector && layout is "Whole document" or "Selected section"}); page size {request.PageSize}, orientation {request.Orientation}, margins '{request.Margins}', columns {request.Columns}; preview above Apply ({request.PreviewAboveApplyShowsResultingGeometry}); Apply commits named scope one undoable change ({request.ApplyCommitsNamedScopeAsOneUndoableChange}); invalid dims remain editable with explanation ({request.InvalidDimensionsRemainEditableWithExplanation}); Cancel preserves last layout ({request.CancelPreservesLastLayout}). Insert breaks [{string.Join(", ", breaks)}] at '{request.BreakInsertionPoint}', explicit type/column break only when applicable ({breakTypeExplicit}); Keep with next/Keep lines together/Widow-orphan independent ({request.ParagraphPropertiesKeepNextKeepLinesTogetherWidowOrphanIndependent}); constraint never moves paragraphs between sections ({request.ApplyingConstraintDoesNotMoveParagraphsBetweenSections}); constraints persist in Continuous even if visible only in Pages/Book/print ({request.ConstraintsPersistInContinuousEvenIfVisibleOnlyInPagesBookPrint}); unsatisfiable constraint shows layout issue not discarded ({request.UnsatisfiableConstraintShowsLayoutIssueNotSilentlyDiscarded}). Insert Header/Footer enters region with labelled boundary/Done ({request.InsertHeaderFooterShowsLabelledBoundaryWithDone}); controls expose First page different/Odd-even different/Link to previous section ({request.ContextualControlsExposeFirstPageOddEvenDifferentAndLinkPreviousSection}); Page number opens format/starting number form with section scope ({request.PageNumberOpensFormatAndStartingNumberFormWithSectionScope}); body/Done exits region editing/restores body focus ({request.SelectingBodyParagraphOrDoneExitsRegionEditingAndRestoresBodyFocus}); rich-text engine preserves fields ({request.HeaderFooterUsesRichTextEngineAndRetainsFieldsAsFields}); hiding decoration never deletes/flattens page-number fields (false). Reading structure [{string.Join(", ", reading)}]: outline updates on semantics ({request.OutlineUpdatesWhenSemanticsChange}); positioned objects retain reading-order anchor in Properties ({request.PositionedObjectsRetainReadingOrderAnchorExposedInProperties}); Tab/screen-reader navigation follows logical order with entry/exit ({request.TabAndScreenReaderNavigationFollowLogicalOrderWithEntryExit}); visual layout/facing pages never reorders assistive content (false); shared document check identifies missing alt/ambiguous link text/heading-order issues with links ({request.DocumentCheckIdentifiesMissingAltAmbiguousLinkTextHeadingIssuesWithLinks}).",
            DateTimeOffset.UtcNow));
    }
}
