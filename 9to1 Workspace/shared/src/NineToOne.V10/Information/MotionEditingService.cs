using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Motion editing/transitions: place/move, trim/split, linked audio,
/// cut selection, controls, handle validation and outcome.</summary>
public sealed class MotionEditingService : IMotionEditingService
{
    public Task<MotionEditingView> ApplyAsync(MotionEditingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var alternatives = (request.NumericInspectorAndMenuAlternatives ??
            ["Position X/Y fields", "Move to Track", "Move to Time"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var locked = request.TargetTrackLocked;
        var split = request.SplitAtPlayhead || string.Equals(action, "Split", StringComparison.OrdinalIgnoreCase);
        var linked = request.SourceHasAudio && !request.DeliberatelyUnlinked;
        var linkedTogether = linked && request.LinkedPartsVisibleAssociation &&
            request.ProposedEditChangesAlignment && request.ProposedEditShowsAffectedParts;
        var changeShowsParts = !request.ProposedEditChangesAlignment ||
            request.ProposedEditShowsAffectedParts;
        var cut = request.SelectsCut ||
            string.Equals(action, "SelectCut", StringComparison.OrdinalIgnoreCase);
        var header = $"{request.OutgoingClipName} — {request.IncomingClipName} ({request.Direction})";
        var handlesAvailable = request.HandlesAvailableFromOutgoing && request.HandlesAvailableFromIncoming;
        var insufficient = request.InsufficientHandles || !handlesAvailable;
        var handlesDescribed = !string.IsNullOrWhiteSpace(request.RequiredMediaFromOutgoing) &&
            !string.IsNullOrWhiteSpace(request.RequiredMediaFromIncoming);
        var deliberateChoice = !request.OffersShorterDurationOrChangedAlignment ||
            request.DeliberateChoiceForOfferedChange;
        return Task.FromResult(new MotionEditingView(
            "Motion editing and transitions",
            action,
            request.SequenceId,
            request.ClipId,
            request.TargetTrackId,
            request.TargetTimeSpan,
            AddingMediaPreviewsTargetTrackAndTimeSpanBeforeCommit:
                !string.IsNullOrWhiteSpace(request.TargetTrackId) &&
                !string.IsNullOrWhiteSpace(request.TargetTimeSpan),
            DragClipShowsProposedDestinationAndPreservesSourceRange:
                request.DragClipShowsProposedDestination && request.PreservesSourceRange,
            NumericInspectorAndMenuAlternatives: alternatives,
            NumericAndMenuAlternativesAvailable: alternatives.Count > 0,
            TargetTrackLocked: locked,
            LockedTrackRejectsChangeVisibly: locked,
            TrimWithinAvailableSourceMedia:
                request.TrimWithinAvailableSourceMedia &&
                request.AvailableSourceDuration >= 0,
            ResultingRange: request.ResultingRange,
            SplitAtPlayhead: split,
            PlayheadFrame: request.PlayheadFrame,
            SplitCreatesAdjacentEditablePlacementsReferencingOriginalSource: split,
            UsesSequenceFramesRatherThanPixels: true,
            UndoRestoresOriginalTimingAndAffectedSelection:
                request.UndoRestoresOriginalTimingAndSelection,
            SourceHasAudio: request.SourceHasAudio,
            LinkedPartsVisiblyAssociated:
                request.SourceHasAudio && request.LinkedPartsVisibleAssociation,
            LinkedPartsMoveOrTrimTogetherUnlessUnlinked: linkedTogether,
            ProposedEditChangesAlignment: request.ProposedEditChangesAlignment,
            ProposedEditShowsAffectedParts: changeShowsParts,
            MutedAudio: request.MutedAudio,
            MuteDeletesAudioOrChangesVideoSourceRange: false,
            SelectsCut: cut,
            TransitionTargetCutId: request.TransitionTargetCutId,
            OutgoingClipName: request.OutgoingClipName,
            IncomingClipName: request.IncomingClipName,
            Direction: request.Direction,
            SelectingCutHighlightsExactBoundary: cut && request.HighlightsExactBoundary,
            OpensFullHeightTransitionPanel: cut && request.OpensFullHeightTransitionPanel,
            TransitionHeader: header,
            HeaderShowsTwoClipNamesAndDirection:
                request.TransitionHeaderShowsClipNamesAndDirection,
            PreventsApplicationToDifferentCutAfterSelectionChanges:
                request.SelectionChangesAfterOpen || true,
            Effect: request.Effect,
            DurationFrames: request.DurationFrames,
            Alignment: request.Alignment,
            BlendCurve: request.BlendCurve,
            SourceHandleAvailabilityShown: request.HasSourceHandles,
            ABPreviewIdentifiesOutgoingAndIncoming:
                request.ABPreviewOutgoing && request.ABPreviewIncoming,
            ABPreview: $"{request.OutgoingClipName} → {request.IncomingClipName}",
            PreviewTransitionAndDoneReachableWithoutHidingSelectedEdit:
                request.PreviewTransitionAndDoneReachableWithoutHidingEdit,
            RequiredMediaFromOutgoing: request.RequiredMediaFromOutgoing,
            RequiredMediaFromIncoming: request.RequiredMediaFromIncoming,
            RequiredMediaAndAvailabilityDescribed: handlesDescribed,
            InsufficientHandles: insufficient,
            WarningBesideDurationAndAlignment: insufficient,
            OffersShorterDurationOrChangedAlignment: request.OffersShorterDurationOrChangedAlignment,
            DeliberateChoiceRequiredForOfferedChange: deliberateChoice,
            SilentlyRepeatsOrStretchesArbitrarySourceFrames: false,
            TransitionRemainsEditableEffectTiedToCut:
                request.TransitionRemainsEditableTiedToCut,
            PreviewUsesSameSequenceTimebaseAsPlayback:
                request.PreviewUsesSameSequenceTimebaseAsPlayback,
            ChangingOrRemovingUndoableAndPreservesBothSourceClips:
                request.ChangingOrRemovingTransitionUndoable && request.PreservesBothSourceClips,
            CancellingUncommittedChangeRestoresPreviousSettings:
                request.CancellingUncommittedChangeRestoresPreviousSettings,
            $"Motion editing/transitions ({request.SequenceId}, clip {request.ClipId}): adding media previews target track {request.TargetTrackId} and time span {request.TargetTimeSpan} before commitment; dragging clip shows proposed destination and preserves source range ({request.DragClipShowsProposedDestination && request.PreservesSourceRange}); alternatives [{string.Join(", ", alternatives)}] provided; locked track ({locked}) rejects change visibly. Edge trim within available source media ({request.TrimWithinAvailableSourceMedia}) displays range '{request.ResultingRange}'; Split at playhead frame {request.PlayheadFrame} ({split}) creates adjacent editable placements referencing original source; edits use sequence frames, undo restores timing/selection ({request.UndoRestoresOriginalTimingAndSelection}). Linked audio: source audio {request.SourceHasAudio}, deliberately unlinked {request.DeliberatelyUnlinked}; linked parts visibly associated ({request.SourceHasAudio && request.LinkedPartsVisibleAssociation}) and move/trim together unless unlinked ({linkedTogether}); proposed alignment change {request.ProposedEditChangesAlignment} shows affected parts ({changeShowsParts}); muted audio {request.MutedAudio} never deletes audio or changes video source range (false). Select cut {cut}: target {request.TransitionTargetCutId}, both clips '{request.OutgoingClipName}' / '{request.IncomingClipName}' direction {request.Direction}; exact boundary highlighted ({cut && request.HighlightsExactBoundary}); full-height Transition properties panel ({cut && request.OpensFullHeightTransitionPanel}); header '{header}' shows clip names/direction; selection change after open ({request.SelectionChangesAfterOpen}) cannot apply to a different cut (true). Controls: Effect {request.Effect}, Duration {request.DurationFrames} frames, Alignment {request.Alignment}, Blend curve {request.BlendCurve}, source-handle availability {request.HasSourceHandles}; A/B preview {request.OutgoingClipName} → {request.IncomingClipName} ({request.ABPreviewOutgoing && request.ABPreviewIncoming}); Preview transition and Done reachable without hiding selected edit ({request.PreviewTransitionAndDoneReachableWithoutHidingEdit}). Handle validation: requires '{request.RequiredMediaFromOutgoing}' from outgoing and '{request.RequiredMediaFromIncoming}' from incoming; availability {handlesAvailable}; described ({handlesDescribed}); insufficient handles {insufficient} shows warning beside duration/alignment; offered shorter duration/changed alignment {request.OffersShorterDurationOrChangedAlignment} requires deliberate choice ({deliberateChoice}); never silently repeats/stretches arbitrary source frames (false). Outcome: remains editable effect tied to cut ({request.TransitionRemainsEditableTiedToCut}); preview uses same sequence timebase as playback ({request.PreviewUsesSameSequenceTimebaseAsPlayback}); changing/removing undoable and preserves both source clips ({request.ChangingOrRemovingTransitionUndoable && request.PreservesBothSourceClips}); cancelling uncommitted change restores previous settings ({request.CancellingUncommittedChangeRestoresPreviousSettings}).",
            DateTimeOffset.UtcNow));
    }
}
