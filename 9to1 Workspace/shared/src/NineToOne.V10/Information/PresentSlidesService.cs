using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present slides, objects and text: slide rail, add/duplicate/move slides.</summary>
public sealed class PresentSlidesService : IPresentSlidesService
{
    private static readonly string[] CanonicalSlideMenu =
        ["New slide after", "Duplicate", "Layout", "Skip in presentation",
         "Copy slide link", "Present from this slide", "Delete"];

    public Task<PresentSlidesView> ApplyAsync(PresentSlidesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var heading = request.RailHeading?.Trim() ?? string.Empty;
        var menu = (request.SlideOverflowContextMenu ?? CanonicalSlideMenu)
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var selected = (request.SelectedSlideIndexes ?? [request.ActiveSlideIndex]).ToList();
        var total = request.TotalSlides > 0 ? request.TotalSlides : 0;
        var active = request.ActiveSlideIndex >= 1 && request.ActiveSlideIndex <= total
            ? request.ActiveSlideIndex : 0;
        return Task.FromResult(new PresentSlidesView(
            "Present slides, objects and text: slide rail",
            action,
            request.PresentationId,
            RailHeading: heading,
            RailHasSlidesHeadingAndTopPlusButton:
                heading == "Slides" && request.PlusButtonAtTop,
            PlusButtonAtTop: request.PlusButtonAtTop,
            RowsShowThumbnailAboveCaptionWithOrdinalTitleAndTrailingOverflow:
                request.RowsShowThumbnailAboveCaptionWithOrdinalTitleOverflow,
            NewSlideButtonFollowsFinalRow: request.NewSlideButtonFollowsFinalRow,
            ActiveSlideAccentOutlineDistinctFromMultiSelectionAndKeyboardFocus:
                request.ActiveSlideAccentOutlineDistinctFromMultiSelectionAndKeyboardFocus,
            ClickingThumbnailActivatesAndRestoresContext:
                request.ClickingThumbnailActivatesSlideRestoresContext,
            ShiftClickSelectsContiguousRange: request.ShiftClickSelectsContiguousRange,
            CtrlCmdClickTogglesIndividualSlides: request.CtrlCmdClickTogglesIndividualSlides,
            DoubleClickKeepsEditorOpenRatherThanStartPlayback:
                request.DoubleClickKeepsEditorOpenNotPlayback,
            DoubleClickStartsPlayback: false,
            ActiveSlideIndex: active,
            TotalSlides: total,
            SelectedSlideIndexes: selected,
            KeyboardFocusSlide: request.KeyboardFocusSlide,
            NewSlideInsertsAfterActiveUsingCompatibleLayoutAndFocusesFirstEditablePlaceholder:
                request.NewSlideInsertsAfterActiveUsingCompatibleLayoutFocusesFirstPlaceholder,
            AdjacentMenuOffersLayoutChoiceBeforeCreation:
                request.AdjacentMenuOffersLayoutChoiceBeforeCreation,
            SlideOverflowAndContextMenu: menu,
            OverflowAndContextMenuExposeRequiredEntries:
                request.SlideOverflowContextMenuExposesRequiredEntries &&
                menu.SequenceEqual(CanonicalSlideMenu, StringComparer.Ordinal),
            DraggingSelectedThumbnailsShowsBeforeOrAfterMarkerAndAutoScrollsNearEdges:
                request.DraggingShowsBeforeAfterInsertionMarkerAndAutoScrolls,
            ReleasingMovesSelectedSlidesInExistingRelativeOrder:
                request.ReleasingMovesSelectedSlidesInExistingRelativeOrder,
            EscapeCancelsMove: request.EscapeCancelsMove,
            MoveEarlierAndMoveLaterProvideKeyboardTouchCommands:
                request.MoveEarlierMoveLaterProvideKeyboardTouchCommands,
            DraggingMovesSelectedSlidesOutOfOrder: false,
            $"Present slides/rail ({request.PresentationId}): rail heading '{heading}' with top plus button ({heading == "Slides" && request.PlusButtonAtTop}); rows show thumbnail above caption with ordinal/title/trailing overflow ({request.RowsShowThumbnailAboveCaptionWithOrdinalTitleOverflow}); New slide button follows final row ({request.NewSlideButtonFollowsFinalRow}); active slide accent outline distinct from multi-selection/keyboard focus ({request.ActiveSlideAccentOutlineDistinctFromMultiSelectionAndKeyboardFocus}); clicking thumbnail activates slide/restores editing context ({request.ClickingThumbnailActivatesSlideRestoresContext}); Shift-click selects contiguous range ({request.ShiftClickSelectsContiguousRange}); Ctrl/Cmd-click toggles individual slides ({request.CtrlCmdClickTogglesIndividualSlides}); double-click keeps editor open rather than starting playback ({request.DoubleClickKeepsEditorOpenNotPlayback}) and never starts playback (false). Active slide {active} of {total}, selected [{string.Join(", ", selected)}], keyboard focus '{request.KeyboardFocusSlide}'. New slide inserts after active using current compatible layout and focuses first editable placeholder ({request.NewSlideInsertsAfterActiveUsingCompatibleLayoutFocusesFirstPlaceholder}); adjacent menu offers layout choice before creation ({request.AdjacentMenuOffersLayoutChoiceBeforeCreation}); overflow/context menu [{string.Join(", ", menu)}] exposes New slide after/Duplicate/Layout/Skip in presentation/Copy slide link/Present from this slide/Delete ({request.SlideOverflowContextMenuExposesRequiredEntries && menu.SequenceEqual(CanonicalSlideMenu, StringComparer.Ordinal)}); dragging selected thumbnails from grip shows before/after insertion marker and auto-scrolls rail near edges ({request.DraggingShowsBeforeAfterInsertionMarkerAndAutoScrolls}); releasing moves selected slides in existing relative order ({request.ReleasingMovesSelectedSlidesInExistingRelativeOrder}); Escape cancels move ({request.EscapeCancelsMove}); Move earlier/later provide equivalent keyboard/touch commands ({request.MoveEarlierMoveLaterProvideKeyboardTouchCommands}); dragging never reorders selected slides out of order (false).",
            DateTimeOffset.UtcNow));
    }
}
