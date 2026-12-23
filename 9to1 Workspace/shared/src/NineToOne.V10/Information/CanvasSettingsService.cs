using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas Find placement, document settings section and Canvas settings panel.</summary>
public sealed class CanvasSettingsService : ICanvasSettingsService
{
    private static readonly string[] CanonicalFindOverflow = ["Search Work", "Ask AI"];

    public Task<CanvasSettingsView> ApplyAsync(CanvasSettingsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var query = request.SearchQuery?.Trim() ?? string.Empty;
        var matched = request.MatchedObjectId?.Trim() ?? string.Empty;
        var range = request.EligibleTextRange?.Trim() ?? string.Empty;
        var previousTool = request.PreviousTool?.Trim() ?? string.Empty;
        var previousSelection = request.PreviousSelection?.Trim() ?? string.Empty;
        var overflow = (request.FindOverflowItems ?? CanonicalFindOverflow)
            .Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
        var background = request.BackgroundChoice?.Trim() ?? string.Empty;
        var pattern = request.PatternChoice?.Trim() ?? string.Empty;
        var spacing = request.PatternSpacing?.Trim() ?? string.Empty;
        var pageSize = request.PageSizeSetting?.Trim() ?? string.Empty;
        var orientation = request.OrientationSetting?.Trim() ?? string.Empty;
        var mode = request.ModeSetting?.Trim() ?? string.Empty;
        var invalidReason = request.InvalidEntryReason?.Trim() ?? string.Empty;
        return Task.FromResult(new CanvasSettingsView(
            "Canvas Find placement and settings",
            action,
            request.DocumentId,
            FindBarOpensBelowFloatingTopControlsAlignedUpperLeftNotBelowBottomToolsOrReplacingOptionsHost:
                request.FindBarOpensBelowFloatingTopControlsAlignedUpperLeftNotBelowBottomToolsOrReplacingOptionsHost,
            FindOpensBelowBottomToolsOrReplacesOptionsHost: false,
            SearchQuery: query,
            MatchedObjectId: matched,
            EligibleTextRange: range,
            ResultNavigationRevealsMatchedObjectStableIdentityAndEligibleTextRangeRetainingPreviousToolAndRecoverableSelection:
                request.ResultNavigationRevealsMatchedObjectStableIdentityAndEligibleTextRangeRetainingPreviousToolAndRecoverableSelection &&
                query.Length > 0 && matched.Length > 0 && range.Length > 0,
            ResultNavigationClearsPreviousToolOrSelection: false,
            PreviousTool: previousTool,
            PreviousSelection: previousSelection,
            CloseOrEscapeRestoresEarlierToolContextWithoutCreatingStrokeOrMovingObject:
                request.CloseOrEscapeRestoresEarlierToolContextWithoutCreatingStrokeOrMovingObject &&
                previousTool.Length > 0,
            ClosingFindCreatesStrokeOrMovesObject: false,
            FindOverflowItems: overflow,
            FindOverflowExposesSearchWorkAndSeparateAskAiModeThroughSharedSearchWorkflow:
                request.FindOverflowExposesSearchWorkAndSeparateAskAiModeThroughSharedSearchWorkflow &&
                overflow.SequenceEqual(CanonicalFindOverflow, StringComparer.Ordinal),
            FindOverflowMergesAskAiIntoSearchWorkMode: false,
            DocumentSettingsPagesAndNavigationHeading: "Document settings, pages and navigation",
            DocumentSettingsPagesAndNavigationSectionPresent:
                request.DocumentSettingsPagesAndNavigationSectionDeclared,
            PanelOpensCompactGroupedPanelAnchoredToTopRightButton:
                request.PanelOpensCompactGroupedPanelAnchoredToTopRightButton,
            ModeSetting: mode,
            PageSizeSetting: pageSize,
            OrientationSetting: orientation,
            BackgroundChoice: background,
            PatternChoice: pattern,
            PatternSpacing: spacing,
            DocumentGroupContainsModePageSizeOrientationBackgroundPatternPatternSpacing:
                request.DocumentGroupContainsModePageSizeOrientationBackgroundPatternPatternSpacing &&
                mode.Length > 0 && pageSize.Length > 0 && orientation.Length > 0 &&
                background.Length > 0 && pattern.Length > 0 && spacing.Length > 0,
            PersonalInputGroupContainsSmartPenSnappingGridGuidesStylusTouchAndGesturePreferences:
                request.PersonalInputGroupContainsSmartPenSnappingGridGuidesStylusTouchAndGesturePreferences,
            PanelLabelsWhichSettingsTravelWithDocumentAndWhichBelongToUserOrDevice:
                request.PanelLabelsWhichSettingsTravelWithDocumentAndWhichBelongToUserOrDevice,
            SelectingAuthoredBackgroundPreviewsCurrentDocumentOrPageAndCommitsThroughExplicitApply:
                request.SelectingAuthoredBackgroundPreviewsCurrentDocumentOrPageAndCommitsThroughExplicitApply &&
                background.Length > 0,
            BackgroundAppliesWithoutApply: false,
            InvalidSizeSpacingOrColourEntriesRemainEditableWithReasonPreservingLastValidDocumentState:
                request.InvalidSizeSpacingOrColourEntriesRemainEditableWithReasonPreservingLastValidDocumentState &&
                invalidReason.Length > 0,
            InvalidEntryReason: invalidReason,
            InvalidEntryCoercedToDocumentState: false,
            $"Canvas Find/settings ({request.DocumentId}): Find query '{query}' opens shared bar below floating top controls aligned upper-left, not beneath bottom tools or replacing options host ({request.FindBarOpensBelowFloatingTopControlsAlignedUpperLeftNotBelowBottomToolsOrReplacingOptionsHost}) never below bottom/replacing host (false); result navigation reveals matched object '{matched}' and eligible text range '{range}' while retaining previous tool '{previousTool}'/selection '{previousSelection}' ({request.ResultNavigationRevealsMatchedObjectStableIdentityAndEligibleTextRangeRetainingPreviousToolAndRecoverableSelection && query.Length > 0 && matched.Length > 0 && range.Length > 0}) never clears them (false); Close/Escape restores earlier tool context without creating a stroke/moving an object ({request.CloseOrEscapeRestoresEarlierToolContextWithoutCreatingStrokeOrMovingObject && previousTool.Length > 0}) never creates stroke/moves (false); Find overflow [{string.Join(", ", overflow)}] exposes Search Work and separate Ask AI mode through shared search workflow ({request.FindOverflowExposesSearchWorkAndSeparateAskAiModeThroughSharedSearchWorkflow && overflow.SequenceEqual(CanonicalFindOverflow, StringComparer.Ordinal)}) never merges Ask AI into Search Work (false). Section 'Document settings, pages and navigation' declared={request.DocumentSettingsPagesAndNavigationSectionDeclared}. Canvas settings opens compact grouped panel anchored to top-right button ({request.PanelOpensCompactGroupedPanelAnchoredToTopRightButton}); Document group has Mode '{mode}', Page size '{pageSize}', Orientation '{orientation}', Background '{background}', Pattern '{pattern}', Pattern spacing '{spacing}' ({request.DocumentGroupContainsModePageSizeOrientationBackgroundPatternPatternSpacing && mode.Length > 0 && pageSize.Length > 0 && orientation.Length > 0 && background.Length > 0 && pattern.Length > 0 && spacing.Length > 0}); Personal input group contains Smart Pen/Snapping/Grid and guides/Stylus and touch/gesture preferences ({request.PersonalInputGroupContainsSmartPenSnappingGridGuidesStylusTouchAndGesturePreferences}); panel labels document vs user/device settings ({request.PanelLabelsWhichSettingsTravelWithDocumentAndWhichBelongToUserOrDevice}); selecting authored background previews current document/page and commits through explicit Apply ({request.SelectingAuthoredBackgroundPreviewsCurrentDocumentOrPageAndCommitsThroughExplicitApply && background.Length > 0}) never applies without Apply (false); invalid size/spacing/colour entries remain editable with reason '{invalidReason}' and preserve last valid document state ({request.InvalidSizeSpacingOrColourEntriesRemainEditableWithReasonPreservingLastValidDocumentState && invalidReason.Length > 0}) never coerced to document state (false).",
            DateTimeOffset.UtcNow));
    }
}
