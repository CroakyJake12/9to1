using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards native blocks/page layout: page anatomy, insertion, structural
/// typing, block actions, dragging, columns, free placement, tabbers, lists and settings.</summary>
public sealed class BoardsLayoutService : IBoardsLayoutService
{
    public Task<BoardsLayoutView> ApplyAsync(BoardsLayoutRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var catalogue = (request.CatalogueEntries ??
            ["Text", "Heading", "Bulleted list", "Numbered list", "To-do list", "Quote",
             "Callout", "Divider", "Toggle", "Columns", "Tabber", "Table", "Image", "Audio",
             "Video", "File reference", "Equation", "Graph", "Code block", "Data-linked block"])
            .Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        var blockMenu = (request.BlockMenuCommands ??
            ["Turn into", "Colour and style", "Move up", "Move down", "Move to", "Duplicate",
             "Copy block link", "Save as component", "Delete block"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var columnsMenu = (request.ColumnsMenu ??
            ["Add column", "Remove column", "Equal widths", "Stack on narrow screens"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var tabs = (request.TabberTabs ?? ["tab-1", "tab-2"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var tabMenu = (request.TabMenu ?? ["Rename", "Move left", "Move right", "Duplicate", "Delete tab"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var general = (request.GeneralSettingsFields ?? ["icon", "title visibility", "description visibility"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var layout = (request.LayoutSettingsFields ??
            ["readable width", "full-width switch", "layout lock", "snapping"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var background = (request.BackgroundSettingsFields ??
            ["plain colour", "supported pattern", "image choice"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var dragMoves = request.DragDistancePixels >= request.DragThresholdPixels;
        var columnInitial = request.ColumnCount == 2 && request.ColumnDividerPercent == 50;
        return Task.FromResult(new BoardsLayoutView(
            "Boards native blocks and page layout",
            action,
            request.PageId,
            request.PageIcon,
            request.Title,
            request.Description?.Trim(),
            NativePageStartsWithChangeableIconEditableTitleOptionalDescription:
                !string.IsNullOrWhiteSpace(request.Title),
            BodyBlocksInReadingOrderOnSeamlessSurface:
                request.BodyBlocksInReadingOrderOnSeamlessSurface,
            EmptyParagraphHintOnlyWhileEmpty:
                request.EmptyParagraphMutedHintOnlyWhileEmpty,
            LeftGutterGripAndPlusWithoutDisplacementOrEveryParagraphBorders:
                request.LeftGutterGripAndPlusOnHoverOrFocusWithoutDisplacement,
            SelectedBlockRestrainedOutlineWithHandlesOnlyWhenNeeded:
                request.SelectedBlockRestrainedOutlineWithHandlesOnlyWhenNeeded,
            PageAppearancePreservesAuthoredTextObjectColoursAndInkAcrossThemes:
                request.PageAppearancePreservesAuthoredColoursAcross9UiThemeChanges,
            CatalogueEntries: catalogue,
            ToolbarAddInlinePlusAndSlashOpenSameCatalogue:
                request.ToolbarAddInlinePlusAndSlashOpenSameCatalogue,
            CatalogueHasSearchAtTopAndLabelledRows:
                request.CatalogueHasSearchBlocksAtTopAndLabelledRows,
            CoreCatalogueEntriesComplete:
                catalogue.Count >= 20 &&
                catalogue.Contains("Data-linked block", StringComparer.Ordinal) &&
                !catalogue.Contains("Database", StringComparer.OrdinalIgnoreCase),
            EachRowIdentifiesPurposeAndOwnedContentOrReference:
                request.EachRowIdentifiesPurposeAndOwnedContentOrReference,
            OffersIndependentDatabaseBlock: false,
            OpeningCatalogueCapturesBoundaryAndShowsInsertionLine:
                request.OpeningCatalogueCapturesBlockCaretOrBoundaryShowsInsertionLine,
            TypingFiltersCatalogue: request.TypingFiltersCatalogue,
            ArrowKeysChangeHighlightWithoutCreating:
                request.ArrowKeysChangeHighlightWithoutCreatingContent,
            EnterOrPointerSelects: request.EnterOrPointerClickSelects,
            SlashType: request.SlashType,
            SimpleTypeInsertsImmediately: request.SimpleTypeInsertsImmediately,
            RequiredValueTypesOpenFormFirst:
                request.SourceDimensionsOrRequiredValuesOpensFormFirst,
            CancelCreatesNothingAndRetainsTypedText:
                request.CancelCreatesNothingAndRetainsTypedText,
            SlashInsertionReplacesOnlySlashTokenOrEligibleEmptyParagraph:
                request.SlashInsertionReplacesOnlyActiveSlashTokenOrEligibleEmptyParagraph,
            InvalidatedBoundaryRequiresNewSelection:
                request.InvalidatedBoundaryRequiresNewSelection,
            UsesUnifiedRichTextEngineAndSharedFormatting:
                request.UsesUnifiedRichTextEngineAndSharedFormatting,
            StructuralTypingBehavioursCorrect:
                request.StructuralTypingBehavioursCorrect,
            EnterSplitsParagraphAtCaret: request.EnterSplitsParagraphAtCaret,
            ShiftEnterSoftLineBreak: request.ShiftEnterInsertsSoftLineBreak,
            EnterAtEndHeadingCreatesParagraph: request.EnterAtEndOfHeadingCreatesNormalParagraph,
            EnterOnEmptyListItemExitsList: request.EnterOnEmptyListItemExitsList,
            TabShiftTabIndentOutdentWithinBounds:
                request.TabAndShiftTabIndentOutdentWithinValidBounds,
            BackspaceMergeOncePreservingTextAndMarks:
                request.BackspaceAtCompatibleBoundaryMergesOncePreservingTextAndMarks,
            ImeFinishesBeforeStructuralEnterOrShortcuts:
                request.ImeCompositionFinishesBeforeStructuralEnterOrShortcuts,
            OrdinarySelectionNeverMovesBlockOrDrawsInk:
                request.OrdinaryTextSelectionNeverMovesBlockOrDrawsInk,
            SelectedBlockId: request.SelectedBlockId,
            GripClickSelectsAndOpensMenu:
                request.GripClickSelectsBlockAndOpensActionsMenu,
            RightClickBorderAddressesSameObject:
                request.RightClickBlockBorderAddressesSameObject,
            BlockMenuCommands: blockMenu,
            BlockMenuCompleteWithUnavailableDisabledAndExplained:
                blockMenu.SequenceEqual(
                    ["Turn into", "Colour and style", "Move up", "Move down", "Move to",
                     "Duplicate", "Copy block link", "Save as component", "Delete block"],
                    StringComparer.Ordinal) &&
                request.UnavailableOperationsDisabledAndExplained,
            TurnIntoOnlyContentPreservingOrExplicitConversionReview:
                request.TurnIntoOnlyRetainsContentOrProvidesConversionReview,
            DeletingContainerIdentifiesOwnedDescendants:
                request.DeletingContainerIdentifiesOwnedDescendants,
            RemovingLinkedAppearanceRetainsOriginal:
                request.RemovingLinkedAppearanceRetainsOriginal,
            EscapeClosesMenuRestoresFocusToGripOrEditor:
                request.EscapeClosesMenuRestoresFocusToGripOrEditor,
            DraggingBlockId: request.DraggingBlockId,
            DragMoveStartsOnlyAfterThreshold:
                dragMoves && request.DragThresholdPixels > 0,
            HorizontalInsertionLineAndBoundedFreePositionPreview:
                request.HorizontalInsertionLineForFlowAndBoundedPreviewForFreePosition,
            MovingToAnotherPageUsesExplicitDestinationPicker:
                request.MovingToAnotherPageUsesExplicitDestinationPicker,
            DropCommitsOneMovePreservesIdentityAndRevealsLocation:
                request.DropCommitsOneMovePreservesIdentityAndRevealsLocation,
            EscapeCancelsPreview: request.EscapeCancelsPreview,
            MoveUpMoveDownPreciseAlternativesIncludingTouch:
                request.MoveUpMoveDownPreciseAlternativesIncludingTouch,
            TextDragWithinBlockStaysTextSelection:
                request.TextDragWithinBlockRemainsTextSelection,
            ChangedOrDeletedDestinationCancelsDropRetainingOriginal:
                request.ChangedOrDeletedDestinationDuringCollaborationCancelsDropRetainingOriginal,
            ColumnCount: request.ColumnCount,
            ColumnDividerPercent: request.ColumnDividerPercent,
            ColumnsWithOrderedChildColumnsAndNormalBlocks:
                request.ColumnsHoldOrderedChildColumnsWithNormalBlocks,
            InitialTwoColumnsEqualWithAdjustableDivider:
                columnInitial && request.InitialTwoColumnEqualWidthsAdjustableDivider,
            DividerDragPreviewsWidthsRespectingMinimumAndCommitsOneChange:
                request.DividerDragPreviewsWidthsRespectingMinimumAndReleaseCommitsOneChange &&
                request.MinimumColumnContentWidth > 0,
            ColumnsMenu: columnsMenu,
            ColumnsMenuHasAddRemoveEqualWidthsAndStackOnNarrow:
                columnsMenu.SequenceEqual(
                    ["Add column", "Remove column", "Equal widths", "Stack on narrow screens"],
                    StringComparer.Ordinal),
            RemovingNonEmptyColumnMovesChildrenOrRequiresExplicitDecision:
                request.RemovingNonEmptyColumnMovesChildrenOrRequiresDeletionDecision,
            CompactLayoutStacksColumnsInAuthoredOrderWithoutRewritingDesktop:
                request.CompactLayoutStacksColumnsInAuthoredOrderWithoutRewritingDesktop,
            DeliberateFreePlacement: request.DeliberateFreePlacement,
            PageSettingsHasLayoutLockAndSnapSwitch:
                request.PageSettingsHasLayoutLockAndSnapSwitch,
            PositionedBlocksRetainExplicitXywhDocumentCoordinates:
                request.PositionedBlocksRetainExplicitXywhInDocumentCoordinates,
            LogicalReadingOrderSeparateFromPositionedGeometry:
                request.LogicalReadingOrderSeparateFromPositionedGeometry,
            UnlockingShowsHandlesOnSelectionNotEveryParagraphFloating:
                request.UnlockingShowsHandlesOnSelectionNotEveryParagraphFloating,
            PlacementMenuOffersInFlowAndPositioned:
                request.PlacementMenuOffersInFlowAndPositioned,
            ConvertingToPositionedPreviewsAndBackShowsInsertionBoundary:
                request.ConvertingToPositionedPreviewsLocationAndBackShowsInsertionBoundary,
            SnapGuidesIdentifyEdgesCentresAndPageGrid:
                request.SnapGuidesIdentifyEdgesCentresAndPageGrid,
            PropertiesProvideNumericAlternatives: request.PropertiesProvideNumericAlternatives,
            EscapeRestoresOriginalGeometry: request.EscapeRestoresOriginalGeometry,
            TabberActiveTabId: request.TabberActiveTabId,
            TabberTabs: tabs,
            TabberHasHorizontalStripAboveOneActiveContentArea:
                request.TabberHasHorizontalStripAboveOneActiveContentArea && tabs.Count > 0,
            TabClickRestoresNestedEditorCaretAndScroll:
                request.TabClickRestoresNestedEditorCaretAndScroll,
            TabMenu: tabMenu,
            TabDragGripShowsReorderPosition: request.TabDragGripShowsReorderPosition,
            DeletingPopulatedTabDisclosesOwnedContentAndPermitsUndo:
                request.DeletingPopulatedTabDisclosesOwnedContentAndPermitsUndo,
            HiddenTabsRetainUnsavedContentAndSuspendWork:
                request.HiddenTabsRetainUnsavedContentAndSuspendRenderingMediaAndSubscriptions,
            KeyboardNavigationAcrossStripDoesNotInterceptNestedTextArrows:
                request.KeyboardNavigationAcrossStripDoesNotInterceptActiveNestedTextArrows,
            ToggleChevronBeforeLabelIndentsChildren:
                request.ToggleChevronBeforeLabelIndentsChildren,
            CollapsingToggleHidesChildrenWithoutDeletingOrAltering:
                request.CollapsingToggleHidesChildrenWithoutDeletingOrAlteringContent,
            TodoCheckboxAndSpaceOnFocusedBoxChangeOnlyTaskCompletion:
                request.TodoCheckboxChangesOnlyTaskCompletionAndSpaceOnFocusedBoxToggles,
            TypingSpaceInTodoTextRemainsOrdinaryTyping:
                request.TypingSpaceInTodoTextRemainsOrdinaryTyping,
            NumberedListOffersContinueAndRestartAtWithExplicitStart:
                request.NumberedListOffersContinueNumberingAndRestartAtWithExplicitStart,
            NestedListsCheckedStateAndCollapsedContentSurviveCopyReuseExportReopen:
                request.NestedListsCheckedStateAndCollapsedContentSurviveCopyReuseExportReopen,
            PageSettingsBelowToolbarTriggerWithBreadcrumbAndTypeTop:
                request.PageSettingsPanelBelowToolbarTriggerWithBreadcrumbTypeAtTop,
            GeneralSettingsFields: general,
            LayoutSettingsFields: layout,
            BackgroundSettingsFields: background,
            SettingsSectionsCoverGeneralLayoutBackground:
                general.Count >= 3 && layout.Count >= 4 && background.Count >= 3,
            ColourOrNumericUsesProvisionalPreviewAndCommit:
                request.ColourOrNumericUsesSharedProvisionalPreviewAndCommit,
            BackgroundChoicesAuthoredNotOverwrittenBy9UiTheme:
                request.BackgroundChoicesAreAuthoredPageValuesNotOverwrittenBy9UiTheme,
            ResetPageAppearanceShowsOverridesCleared:
                request.ResetPageAppearanceShowsWhichOverridesCleared,
            ClosingPanelPreservesSelectionDiscardsOnlyUncommittedDrafts:
                request.ClosingPanelPreservesPageSelectionDiscardsOnlyUncommittedDrafts,
            $"Boards native blocks/layout ({request.PageId} '{request.Title}'): starts with changeable icon '{request.PageIcon}', editable title and optional description; body blocks in reading order on seamless surface ({request.BodyBlocksInReadingOrderOnSeamlessSurface}); empty paragraphs show muted hint only while empty ({request.EmptyParagraphMutedHintOnlyWhileEmpty}); left gutter reveals grip/plus on hover/focus without displacement and no borders every paragraph ({request.LeftGutterGripAndPlusOnHoverOrFocusWithoutDisplacement}); selected block restrained outline/handles only when needed ({request.SelectedBlockRestrainedOutlineWithHandlesOnlyWhenNeeded}); page appearance preserves authored colours/ink across 9UI themes ({request.PageAppearancePreservesAuthoredColoursAcross9UiThemeChanges}). Catalogue entries [{string.Join(", ", catalogue)}] ({catalogue.Count >= 20}); toolbar Add/inline plus/slash open same catalogue ({request.ToolbarAddInlinePlusAndSlashOpenSameCatalogue}); Search blocks top/labelled rows ({request.CatalogueHasSearchBlocksAtTopAndLabelledRows}); each row identifies purpose/owned content or reference ({request.EachRowIdentifiesPurposeAndOwnedContentOrReference}); no independent Database block (false). Insertion captures block/caret/boundary and shows insertion line ({request.OpeningCatalogueCapturesBlockCaretOrBoundaryShowsInsertionLine}); typing filters ({request.TypingFiltersCatalogue}); arrows change highlight no content ({request.ArrowKeysChangeHighlightWithoutCreatingContent}); Enter/pointer selects ({request.EnterOrPointerClickSelects}); simple '{request.SlashType}' inserts immediately ({request.SimpleTypeInsertsImmediately}); required-value types open form first ({request.SourceDimensionsOrRequiredValuesOpensFormFirst}); cancel creates nothing retains typed text ({request.CancelCreatesNothingAndRetainsTypedText}); slash replaces only token/eligible empty paragraph ({request.SlashInsertionReplacesOnlyActiveSlashTokenOrEligibleEmptyParagraph}); invalidated boundary requires new selection ({request.InvalidatedBoundaryRequiresNewSelection}). Unified rich-text engine/shared formatting ({request.UsesUnifiedRichTextEngineAndSharedFormatting}): structural typing behaviours ({request.StructuralTypingBehavioursCorrect}); Enter splits paragraph ({request.EnterSplitsParagraphAtCaret}); Shift+Enter soft break ({request.ShiftEnterInsertsSoftLineBreak}); Enter at end heading creates paragraph ({request.EnterAtEndOfHeadingCreatesNormalParagraph}); Enter on empty list exits list ({request.EnterOnEmptyListItemExitsList}); Tab/Shift+Tab indent/outdent valid bounds ({request.TabAndShiftTabIndentOutdentWithinValidBounds}); Backspace merges once retaining text/marks ({request.BackspaceAtCompatibleBoundaryMergesOncePreservingTextAndMarks}); IME finishes first ({request.ImeCompositionFinishesBeforeStructuralEnterOrShortcuts}); ordinary selection never moves block/draws ink ({request.OrdinaryTextSelectionNeverMovesBlockOrDrawsInk}). Block {request.SelectedBlockId}: grip clicks selects/opens menu ({request.GripClickSelectsBlockAndOpensActionsMenu}); right-click border same object ({request.RightClickBlockBorderAddressesSameObject}); menu [{string.Join(", ", blockMenu)}] complete with unavailable disabled/explained ({blockMenu.SequenceEqual(["Turn into", "Colour and style", "Move up", "Move down", "Move to", "Duplicate", "Copy block link", "Save as component", "Delete block"], StringComparer.Ordinal) && request.UnavailableOperationsDisabledAndExplained}); Turn into content-preserving/explicit review ({request.TurnIntoOnlyRetainsContentOrProvidesConversionReview}); deleting container identifies descendants ({request.DeletingContainerIdentifiesOwnedDescendants}); removing linked appearance retains original ({request.RemovingLinkedAppearanceRetainsOriginal}); Escape closes menu/restores focus ({request.EscapeClosesMenuRestoresFocusToGripOrEditor}). Drag {request.DraggingBlockId} threshold {request.DragThresholdPixels}px distance {request.DragDistancePixels}px -> starts after threshold ({dragMoves && request.DragThresholdPixels > 0}); horizontal insertion line/bounded free preview ({request.HorizontalInsertionLineForFlowAndBoundedPreviewForFreePosition}); cross-page Move to picker ({request.MovingToAnotherPageUsesExplicitDestinationPicker}); drop commits one move preserving identity/reveals ({request.DropCommitsOneMovePreservesIdentityAndRevealsLocation}); Escape cancels ({request.EscapeCancelsPreview}); Move up/down touch alternatives ({request.MoveUpMoveDownPreciseAlternativesIncludingTouch}); text drag stays text selection ({request.TextDragWithinBlockRemainsTextSelection}); changed/deleted destination cancels retaining original ({request.ChangedOrDeletedDestinationDuringCollaborationCancelsDropRetainingOriginal}). Columns {request.ColumnCount}/{request.ColumnDividerPercent}% ({columnInitial}); ordered child columns/normal blocks ({request.ColumnsHoldOrderedChildColumnsWithNormalBlocks}); equal widths with adjustable divider ({request.InitialTwoColumnEqualWidthsAdjustableDivider}); divider preview respects minimum {request.MinimumColumnContentWidth} and commits one change ({request.DividerDragPreviewsWidthsRespectingMinimumAndReleaseCommitsOneChange}); container menu [{string.Join(", ", columnsMenu)}] ({columnsMenu.SequenceEqual(["Add column", "Remove column", "Equal widths", "Stack on narrow screens"], StringComparer.Ordinal)}); removing nonempty moves children/explicit decision ({request.RemovingNonEmptyColumnMovesChildrenOrRequiresDeletionDecision}); compact stacks authored order without rewriting desktop ({request.CompactLayoutStacksColumnsInAuthoredOrderWithoutRewritingDesktop}). Free placement {request.DeliberateFreePlacement}: settings layout lock/snap ({request.PageSettingsHasLayoutLockAndSnapSwitch}); explicit x/y/w/h document coords ({request.PositionedBlocksRetainExplicitXywhInDocumentCoordinates}); reading order separate ({request.LogicalReadingOrderSeparateFromPositionedGeometry}); unlocking handles on selection only ({request.UnlockingShowsHandlesOnSelectionNotEveryParagraphFloating}); Placement offers In flow/Positioned ({request.PlacementMenuOffersInFlowAndPositioned}); conversion preview/back boundary ({request.ConvertingToPositionedPreviewsLocationAndBackShowsInsertionBoundary}); snap guides edges/centres/grid ({request.SnapGuidesIdentifyEdgesCentresAndPageGrid}); numeric alternatives ({request.PropertiesProvideNumericAlternatives}); Escape restores original geometry ({request.EscapeRestoresOriginalGeometry}). Tabber tab '{request.TabberActiveTabId}' of [{string.Join(", ", tabs)}] ({request.TabberHasHorizontalStripAboveOneActiveContentArea && tabs.Count > 0}); click restores nested editor/caret/scroll ({request.TabClickRestoresNestedEditorCaretAndScroll}); menu [{string.Join(", ", tabMenu)}]; drag grip reorder ({request.TabDragGripShowsReorderPosition}); populated tab deletion discloses owned content/Undo ({request.DeletingPopulatedTabDisclosesOwnedContentAndPermitsUndo}); hidden tabs retain unsaved content/suspend work ({request.HiddenTabsRetainUnsavedContentAndSuspendRenderingMediaAndSubscriptions}); strip keyboard nav does not intercept nested text arrows ({request.KeyboardNavigationAcrossStripDoesNotInterceptActiveNestedTextArrows}). Toggle chevron before label/indents children ({request.ToggleChevronBeforeLabelIndentsChildren}); collapsing hides children without deletion/alteration ({request.CollapsingToggleHidesChildrenWithoutDeletingOrAlteringContent}); To-do checkbox/focused Space toggles only task completion ({request.TodoCheckboxChangesOnlyTaskCompletionAndSpaceOnFocusedBoxToggles}); typing Space in text stays ordinary ({request.TypingSpaceInTodoTextRemainsOrdinaryTyping}); numbered lists offer Continue numbering/Restart at with explicit start ({request.NumberedListOffersContinueNumberingAndRestartAtWithExplicitStart}); nested lists/checked/collapsed survive copy/reuse/export/reopen ({request.NestedListsCheckedStateAndCollapsedContentSurviveCopyReuseExportReopen}). Page settings below toolbar trigger with breadcrumb/type top ({request.PageSettingsPanelBelowToolbarTriggerWithBreadcrumbTypeAtTop}); General [{string.Join(", ", general)}], Layout [{string.Join(", ", layout)}], Background [{string.Join(", ", background)}] ({general.Count >= 3 && layout.Count >= 4 && background.Count >= 3}); colour/numeric provisional preview/commit ({request.ColourOrNumericUsesSharedProvisionalPreviewAndCommit}); background authored page values not overwritten by 9UI theme ({request.BackgroundChoicesAreAuthoredPageValuesNotOverwrittenBy9UiTheme}); Reset states overrides cleared ({request.ResetPageAppearanceShowsWhichOverridesCleared}); closing preserves selection/discards uncommitted drafts ({request.ClosingPanelPreservesPageSelectionDiscardsOnlyUncommittedDrafts}).",
            DateTimeOffset.UtcNow));
    }
}
