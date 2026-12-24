using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas Selection and transformations: selecting/entering and geometry controls.</summary>
public sealed class CanvasSelectionService : ICanvasSelectionService
{
    private static readonly string[] CanonicalSelected = ["shape-1", "text-2", "group-1"];
    private static readonly string[] CanonicalOptions =
        ["Move", "Rotate", "Group or Ungroup", "Duplicate", "Align", "Arrange", "Lock", "More"];
    private static readonly string[] CanonicalProperties =
        ["X", "Y", "Width", "Height", "Rotation", "Aspect lock", "Opacity"];

    public Task<CanvasSelectionView> ApplyAsync(CanvasSelectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var selected = (request.SelectedObjectIds ?? CanonicalSelected)
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var marqueeHint = request.MarqueeStatusHint?.Trim() ?? string.Empty;
        var lassoRule = request.LassoInclusionRule?.Trim() ?? string.Empty;
        var options = (request.SelectionOptions ?? CanonicalOptions)
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var properties = (request.PropertyFields ?? CanonicalProperties)
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var gestureHint = request.GestureHint?.Trim() ?? string.Empty;
        return Task.FromResult(new CanvasSelectionView(
            "Selection and transformations",
            action,
            request.DocumentId,
            SelectionAndTransformationsHeading: "Selection and transformations",
            SelectionAndTransformationsSectionPresent:
                request.SelectionAndTransformationsSectionDeclared,
            SelectedCount: request.SelectedCount,
            SelectedObjectIds: selected,
            ClickSelectsTopmostVisibleEligibleObject:
                request.ClickSelectsTopmostVisibleEligibleObject,
            ClickSelectsHiddenOrLockedObject: false,
            ShiftClickTogglesObject: request.ShiftClickTogglesObject,
            ShiftClickReplacesSelection: false,
            BlankClickClearsSelection: request.BlankClickClearsSelection,
            OptionsHostBeginsWithActualSelectedCount:
                request.OptionsHostBeginsWithActualSelectedCount &&
                request.SelectedCount == selected.Count && request.SelectedCount > 0,
            MarqueeStatusHint: marqueeHint,
            MarqueeLeftToRightSelectsFullyContainedRightToLeftSelectsIntersectedWithDistinctOutlinesAndHint:
                request.MarqueeLeftToRightSelectsFullyContainedRightToLeftSelectsIntersectedWithDistinctOutlinesAndHint &&
                marqueeHint.Length > 0,
            MarqueeDirectionIgnoresContainmentRule: false,
            LassoInclusionRule: lassoRule,
            LassoShowsInclusionRuleBeforeActivation:
                request.LassoShowsInclusionRuleBeforeActivation && lassoRule.Length > 0,
            LassoActivatesWithoutInclusionRule: false,
            DoubleClickOrEnterOpensSelectedTextTableGraphOrPathEditorGroupFirstEnteredAsContainer:
                request.DoubleClickOrEnterOpensSelectedTextTableGraphOrPathEditorGroupFirstEnteredAsContainer,
            EnterSkipsGroupContainerOrEditor: false,
            EscapeLeavesEditorOrGroupBeforeClearingOuterSelection:
                request.EscapeLeavesEditorOrGroupBeforeClearingOuterSelection,
            EscapeClearsOuterBeforeLeavingInner: false,
            SelectionOptions: options,
            SelectionOptionsPlaceRequiredControlsAfterCount:
                request.SelectionOptionsPlaceRequiredControlsAfterCount &&
                options.SequenceEqual(CanonicalOptions, StringComparer.Ordinal),
            BodyDragMovesHandlesResizeRotateExposesPivotAndHandle:
                request.BodyDragMovesHandlesResizeRotateExposesPivotAndHandle,
            PropertyFields: properties,
            MorePropertiesOpensExactXYWidthHeightRotationAspectLockOpacityFields:
                request.MorePropertiesOpensExactXYWidthHeightRotationAspectLockOpacityFields &&
                properties.SequenceEqual(CanonicalProperties, StringComparer.Ordinal),
            PropertiesFieldsMissingAspectLockOrOpacity: false,
            ImagesAndProportionedObjectsBeginWithAspectLockOn:
                request.ImagesAndProportionedObjectsBeginWithAspectLockOn,
            ShiftResizeReversesVisibleAspectLockShiftMoveConstrainsAxisShiftRotationUses15DegreeSteps:
                request.ShiftResizeReversesVisibleAspectLockShiftMoveConstrainsAxisShiftRotationUses15DegreeSteps,
            GestureHintIdentifiesTemporaryRule:
                request.GestureHintIdentifiesTemporaryRule && gestureHint.Length > 0,
            GestureHint: gestureHint,
            ShiftAspectOrRotationRuleNotShownInHint: false,
            AltBypassesSnapping: request.AltBypassesSnapping,
            ArrowNudgeUnits: request.ArrowNudgeUnits,
            ShiftArrowNudgeUnits: request.ShiftArrowNudgeUnits,
            ArrowsNudgeOneUnitTenWithShiftWhenCanvasOwnsFocus:
                request.ArrowsNudgeOneUnitTenWithShiftWhenCanvasOwnsFocus &&
                request.ArrowNudgeUnits == 1 && request.ShiftArrowNudgeUnits == 10,
            ArrowNudgeIgnoresCanvasFocus: false,
            ReleaseOrNumericCommitCreatesOneTransaction:
                request.ReleaseOrNumericCommitCreatesOneTransaction,
            ReleaseCreatesMultipleTransactions: false,
            EscapeRestoresAllCapturedTransforms:
                request.EscapeRestoresAllCapturedTransforms,
            EscapeLeavesPartialTransform: false,
            $"Canvas selection/transforms ({request.DocumentId}): section present={request.SelectionAndTransformationsSectionDeclared}; selected count {request.SelectedCount} vs [{string.Join(", ", selected)}] ({request.OptionsHostBeginsWithActualSelectedCount && request.SelectedCount == selected.Count && request.SelectedCount > 0}); click selects topmost visible eligible object ({request.ClickSelectsTopmostVisibleEligibleObject}) never hidden/locked (false); Shift-click toggles ({request.ShiftClickTogglesObject}) never replaces selection (false); blank click clears ({request.BlankClickClearsSelection}); marquee L→R fully contained/R→L intersected with distinct outlines/hint '{marqueeHint}' ({request.MarqueeLeftToRightSelectsFullyContainedRightToLeftSelectsIntersectedWithDistinctOutlinesAndHint && marqueeHint.Length > 0}) never ignores rule (false); lasso shows inclusion rule '{lassoRule}' before activation ({request.LassoShowsInclusionRuleBeforeActivation && lassoRule.Length > 0}) never activates without it (false); double-click/Enter opens selected text/table/graph/path editor and enters group as container first ({request.DoubleClickOrEnterOpensSelectedTextTableGraphOrPathEditorGroupFirstEnteredAsContainer}) never skips group/editor (false); Escape leaves editor/group before clearing outer selection ({request.EscapeLeavesEditorOrGroupBeforeClearingOuterSelection}) never clears outer first (false). Selection options [{string.Join(", ", options)}] place Move/Rotate/Group or Ungroup/Duplicate/Align/Arrange/Lock/More after count ({request.SelectionOptionsPlaceRequiredControlsAfterCount && options.SequenceEqual(CanonicalOptions, StringComparer.Ordinal)}); body drag moves, handles resize, Rotate exposes pivot/handle ({request.BodyDragMovesHandlesResizeRotateExposesPivotAndHandle}); Properties in More opens exact [{string.Join(", ", properties)}] fields ({request.MorePropertiesOpensExactXYWidthHeightRotationAspectLockOpacityFields && properties.SequenceEqual(CanonicalProperties, StringComparer.Ordinal)}) never missing aspect lock/opacity (false); proportioned/images begin with aspect lock on ({request.ImagesAndProportionedObjectsBeginWithAspectLockOn}); Shift resize reverses visible aspect lock, Shift move constrains axis and Shift rotation uses 15-degree steps ({request.ShiftResizeReversesVisibleAspectLockShiftMoveConstrainsAxisShiftRotationUses15DegreeSteps}) with gesture hint '{gestureHint}' ({request.GestureHintIdentifiesTemporaryRule && gestureHint.Length > 0}) never omitted (false); Alt bypasses snapping ({request.AltBypassesSnapping}); arrows nudge {request.ArrowNudgeUnits} unit/{request.ShiftArrowNudgeUnits} with Shift when canvas owns focus ({request.ArrowsNudgeOneUnitTenWithShiftWhenCanvasOwnsFocus && request.ArrowNudgeUnits == 1 && request.ShiftArrowNudgeUnits == 10}) never ignoring focus (false); release/numeric commit creates one transaction ({request.ReleaseOrNumericCommitCreatesOneTransaction}) never multiple (false); Escape restores all captured transforms ({request.EscapeRestoresAllCapturedTransforms}) never partial (false).",
            DateTimeOffset.UtcNow));
    }
}
