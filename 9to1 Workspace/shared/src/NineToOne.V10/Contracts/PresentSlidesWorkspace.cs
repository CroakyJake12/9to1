namespace NineToOne.V10.Contracts;

/// <summary>Present slides, objects and text: slide rail, add/duplicate/move slides,
/// selection, insertion markers, overflow/context menus and keyboard/touch moves.</summary>
public sealed record PresentSlidesRequest(
    string Action = "Open",
    string PresentationId = "present-deck-1",
    string RailHeading = "Slides",
    bool PlusButtonAtTop = true,
    bool RowsShowThumbnailAboveCaptionWithOrdinalTitleOverflow = true,
    bool NewSlideButtonFollowsFinalRow = true,
    bool ActiveSlideAccentOutlineDistinctFromMultiSelectionAndKeyboardFocus = true,
    bool ClickingThumbnailActivatesSlideRestoresContext = true,
    bool ShiftClickSelectsContiguousRange = true,
    bool CtrlCmdClickTogglesIndividualSlides = true,
    bool DoubleClickKeepsEditorOpenNotPlayback = true,
    bool DoubleClickStartsPlayback = false,
    int ActiveSlideIndex = 2,
    int TotalSlides = 5,
    IReadOnlyList<int>? SelectedSlideIndexes = null,
    string? KeyboardFocusSlide = "slide-3",
    bool NewSlideInsertsAfterActiveUsingCompatibleLayoutFocusesFirstPlaceholder = true,
    bool AdjacentMenuOffersLayoutChoiceBeforeCreation = true,
    IReadOnlyList<string>? SlideOverflowContextMenu = null,
    bool SlideOverflowContextMenuExposesRequiredEntries = true,
    bool DraggingShowsBeforeAfterInsertionMarkerAndAutoScrolls = true,
    bool ReleasingMovesSelectedSlidesInExistingRelativeOrder = true,
    bool EscapeCancelsMove = true,
    bool MoveEarlierMoveLaterProvideKeyboardTouchCommands = true,
    bool DraggingMovesSelectedSlidesOutOfOrder = false);

public interface IPresentSlidesService
{
    Task<PresentSlidesView> ApplyAsync(PresentSlidesRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record PresentSlidesView(
    string SectionHeading,
    string Action,
    string PresentationId,
    string RailHeading,
    bool RailHasSlidesHeadingAndTopPlusButton,
    bool PlusButtonAtTop,
    bool RowsShowThumbnailAboveCaptionWithOrdinalTitleAndTrailingOverflow,
    bool NewSlideButtonFollowsFinalRow,
    bool ActiveSlideAccentOutlineDistinctFromMultiSelectionAndKeyboardFocus,
    bool ClickingThumbnailActivatesAndRestoresContext,
    bool ShiftClickSelectsContiguousRange,
    bool CtrlCmdClickTogglesIndividualSlides,
    bool DoubleClickKeepsEditorOpenRatherThanStartPlayback,
    bool DoubleClickStartsPlayback,
    int ActiveSlideIndex,
    int TotalSlides,
    IReadOnlyList<int> SelectedSlideIndexes,
    string? KeyboardFocusSlide,
    bool NewSlideInsertsAfterActiveUsingCompatibleLayoutAndFocusesFirstEditablePlaceholder,
    bool AdjacentMenuOffersLayoutChoiceBeforeCreation,
    IReadOnlyList<string> SlideOverflowAndContextMenu,
    bool OverflowAndContextMenuExposeRequiredEntries,
    bool DraggingSelectedThumbnailsShowsBeforeOrAfterMarkerAndAutoScrollsNearEdges,
    bool ReleasingMovesSelectedSlidesInExistingRelativeOrder,
    bool EscapeCancelsMove,
    bool MoveEarlierAndMoveLaterProvideKeyboardTouchCommands,
    bool DraggingMovesSelectedSlidesOutOfOrder,
    string Message,
    DateTimeOffset At);
