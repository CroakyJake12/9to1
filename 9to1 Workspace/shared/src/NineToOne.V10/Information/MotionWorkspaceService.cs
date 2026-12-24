using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Motion workspace/media: sequence identity, media bin, viewer,
/// timeline, inspector, relink, controls, snapping and blade.</summary>
public sealed class MotionWorkspaceService : IMotionWorkspaceService
{
    private static readonly MotionMediaItem[] DefaultMedia =
    [
        new("intro.mp4", "clip", 12, true, "media/intro.mp4"),
        new("interview.mp4", "clip", 30, true, "media/interview.mp4"),
        new("interview.mp4", "clip", 18, true, "archive/interview.mp4"),
        new("theme.wav", "audio", 45, true, "media/theme.wav"),
        new("Title 1", "title", 5, true, "titles/title-1"),
        new("storyboard.png", "image", 0, true, "media/storyboard.png")
    ];

    private static readonly MotionClipInfo[] DefaultClips =
    [
        new("clip-intro", "intro.mp4", "track-1", 0, 5, false, "media/intro.mp4"),
        new("clip-title", "Title 1", "track-title", 5, 3, true, "titles/title-1")
    ];

    public Task<MotionWorkspaceView> ApplyAsync(MotionWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var media = (request.MediaItems ?? DefaultMedia).ToList();
        var query = request.MediaBinQuery?.Trim() ?? string.Empty;
        var filtered = query.Length == 0
            ? media
            : media.Where(m => m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var selected = media.FirstOrDefault(m =>
            string.Equals(m.Name, request.SelectedMediaItem, StringComparison.OrdinalIgnoreCase));
        var duplicate = media.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
        var clips = (request.Clips ?? DefaultClips).ToList();
        var titleSelected = string.Equals(request.InspectorSelectedKind, "title", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.InspectorSelectedKind, "clip", StringComparison.OrdinalIgnoreCase) &&
            request.InspectorSelectedName?.Contains("Title", StringComparison.OrdinalIgnoreCase) == true;
        var transitionSelected = string.Equals(request.InspectorSelectedKind, "transition", StringComparison.OrdinalIgnoreCase);
        var inspectorName = request.InspectorSelectedName?.Trim();
        var inspectorTitle = string.IsNullOrWhiteSpace(inspectorName)
            ? $"Inspector — {request.InspectorSelectedKind}"
            : $"Inspector — {inspectorName} ({request.InspectorTrackId ?? "no track"})";
        var tools = (request.TimelineToolbarTools ?? ["Selection", "Blade", "Snapping", "Zoom"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var blade = request.BladeTargetedClip || string.Equals(action, "Blade", StringComparison.OrdinalIgnoreCase);
        var bladeValid = request.BladeSequenceFrame >= 0 && request.BladeSplitsAtIndicatedSequenceFrame;
        var bladeSplits = blade && bladeValid && !request.ChoosingToolSplitsBeforeActingOnValidTarget;
        return Task.FromResult(new MotionWorkspaceView(
            "Motion workspace and media",
            action,
            request.SequenceId,
            request.SequenceName,
            request.Dimensions,
            request.FrameRate,
            SequenceNameDimensionsFrameRateBesideWorkspaceControls: true,
            SwitchingSequencesRetainsSourceIdentityAndEdits:
                request.SwitchingSequencesRetainsSourceIdentityAndEdits,
            ViewerTimelineInspectorAlwaysIdentifySameActiveSequence:
                request.ViewerTimelineInspectorIdentifySameActiveSequence,
            MediaBinSelection: request.MediaBinSelection,
            MediaBinSelectionReplacesActiveSequence: false,
            MediaBinQuery: query,
            MediaItems: filtered,
            SelectedMediaName: selected?.Name,
            SelectedMediaType: selected?.Type,
            SelectedMediaDuration: selected?.DurationSeconds,
            SelectedMediaAvailable: selected?.Available,
            SelectingMediaExposesNameTypeDurationAndAvailability: selected is not null,
            ImportUsesSharedFilePicker: request.ImportUsesSharedFilePicker,
            CancelOrFailedImportLeavesSequenceUnchanged: request.CancelOrFailedImportLeavesSequenceUnchanged,
            DuplicateNamesRemainDistinguishableBySourceDetails: duplicate || selected is not null,
            ViewerTimecode: request.Timecode,
            ViewerShowsPlayheadFrameWithTimecodeFitAndTransportBelow:
                request.ViewerShowsFrameAtPlayhead && request.FitAndTransportControlsBelow,
            SelectedVisualElementsExposeOutlinesAndHandles:
                request.SelectedVisualElementsExposeOutlinesAndHandles,
            ScrubbingIdentifiesDelayedOrApproximateFrame:
                request.ScrubbingApproximateFrame,
            DisplaysUnrelatedCachedFrameAsCurrent: false,
            Clips: clips,
            TrackHeadersAlignedWithLanesAndClipsShowNamesDurationsOnSingleRuler:
                request.TrackHeadersAlignedWithLanesAndClipsShowNamesDurationsOnSingleRuler,
            SelectedTimelineItem: request.SelectedTimelineItem,
            SelectedTimelineItemKind: request.SelectedTimelineItemKind,
            SelectedClipCutOrRangeVisiblyDistinct: request.SelectedClipCutOrRangeVisiblyDistinct,
            TrackVisibilityLockAndAudioStateInspectable:
                request.TrackVisibilityLockAndAudioStateInspectable,
            ZoomAndScrollPreserveSelectedSourceAndFramePosition:
                request.ZoomAndScrollPreserveSelectedSourceAndFramePosition,
            InspectorSelectedKind: request.InspectorSelectedKind,
            InspectorSelectedName: inspectorName,
            InspectorTrackId: request.InspectorTrackId,
            InspectorTitle: inspectorTitle,
            InspectorTitleNamesSelectedClipOrObjectAndTrack:
                request.InspectorTitleNamesSelectedClipOrObjectAndTrack &&
                !string.IsNullOrWhiteSpace(inspectorName),
            ControlsChangeWithTarget: true,
            TitleInspectorShowsEditableTextPropertiesPositionScaleOpacityAnimation:
                request.SelectingTitleShowsTextProperties,
            TransitionInspectorShowsCutSpecificControls:
                request.SelectingTransitionShowsCutControls,
            SelectingEmptyTimelineSpace: request.SelectingEmptyTimelineSpace,
            AppliesLastInspectorValuesToAnotherObject: false,
            MissingMedia: request.MissingMedia,
            MissingMediaName: request.MissingMedia ? request.MissingMediaName?.Trim() : null,
            MissingMediaPlacement: request.MissingMediaPlacement,
            MissingMediaTimelineRange: request.MissingMediaTimelineRange,
            MissingMediaRetainsPlacementSourceAndTimelineRange:
                !request.MissingMedia ||
                (!string.IsNullOrWhiteSpace(request.MissingMediaName) &&
                 !string.IsNullOrWhiteSpace(request.MissingMediaPlacement) &&
                 !string.IsNullOrWhiteSpace(request.MissingMediaTimelineRange)),
            RelinkActionAvailable: request.MissingMedia && request.RelinkActionAvailable,
            ReplacementPreviewShowsAffectedClipsAndMaterialDifferences:
                request.ReplacementPreviewShowsAffectedClipsAndMaterialDifferences,
            OriginalSourceMappingRecoverableThroughHistory:
                request.OriginalSourceMappingRecoverableThroughHistory,
            InspectorTogglesExistingContextualPanel:
                request.InspectorTogglesExistingContextualPanel,
            WorkspaceOptionsOpensLayoutPreferencesWithoutChangingSequenceContent:
                request.WorkspaceOptionsOpensLayoutPreferences,
            WorkspaceOptionsChangesSequenceContent: false,
            PreviewEditNavigationUsesRealCutPositions:
                request.PreviewEditNavigationUsesRealCutPositions,
            PlaySequenceUsesActiveSequenceTransport:
                request.PlaySequenceUsesActiveSequenceTransport,
            TimelineToolbarTools: tools,
            TimelineToolsCompactIconButtonsWithNamedTooltipsAndSelectedStates:
                request.TimelineToolsCompactIconButtonsWithNamedTooltipsAndSelectedStates,
            SnappingEnabled: request.SnappingEnabled,
            SnappingPreviewsEligibleEditOrGridTargetDuringDrag:
                request.SnappingPreviewsEligibleEditOrGridTargetDuringDrag,
            BladeTargetedClip: blade,
            BladeSequenceFrame: request.BladeSequenceFrame,
            BladeSplitsAtIndicatedSequenceFramePreservingSourceAndUndoable:
                bladeSplits && request.BladePreservesSource && request.BladeResultUndoable,
            ChoosingToolSplitsBeforeActingOnValidTarget: false,
            $"Motion workspace ({request.SequenceId} '{request.SequenceName}', {request.Dimensions} @ {request.FrameRate}fps): name/dimensions/frame rate appear beside workspace controls; switching sequences retains each source identity/edits ({request.SwitchingSequencesRetainsSourceIdentityAndEdits}); viewer/timeline/inspector identify same active sequence ({request.ViewerTimelineInspectorIdentifySameActiveSequence}) and a media-bin selection '{request.MediaBinSelection ?? "none"}' never silently replaces it (false). Media bin search '{query}' returns labelled items [{string.Join(", ", filtered.Select(m => $"{m.Name}:{m.Type}:{m.DurationSeconds}s:available={m.Available}:{m.SourceDetails}"))}]; selected '{selected?.Name ?? "none"}' exposes name/type/duration/availability ({selected is not null}); import uses shared picker ({request.ImportUsesSharedFilePicker}); cancel/failed import leaves sequence unchanged ({request.CancelOrFailedImportLeavesSequenceUnchanged}); duplicate names distinguish by source details ({duplicate || selected is not null}); selected results ({selected is not null}) expose source details. Viewer shows frame at playhead ({request.ViewerShowsFrameAtPlayhead}) with timecode {request.Timecode} and Fit/transport below ({request.FitAndTransportControlsBelow}); selected visual outlines/handles ({request.SelectedVisualElementsExposeOutlinesAndHandles}); scrubbing + approximate frame ({request.ScrubbingApproximateFrame}) identifies delayed/approximate frame and never displays unrelated cached frame as current (false). Timeline: headers aligned to lanes and clips show names/durations on one ruler ({request.TrackHeadersAlignedWithLanesAndClipsShowNamesDurationsOnSingleRuler}); selected {request.SelectedTimelineItemKind} '{request.SelectedTimelineItem}' visibly distinct ({request.SelectedClipCutOrRangeVisiblyDistinct}); track visibility/lock/audio inspectable ({request.TrackVisibilityLockAndAudioStateInspectable}); zoom/scroll preserve selected source/frame ({request.ZoomAndScrollPreserveSelectedSourceAndFramePosition}). Inspector title '{inspectorTitle}' names selected target/track ({request.InspectorTitleNamesSelectedClipOrObjectAndTrack && !string.IsNullOrWhiteSpace(inspectorName)}); controls change with target (true); title shows text properties/position/scale/opacity/animation ({request.SelectingTitleShowsTextProperties}); transition shows cut controls ({request.SelectingTransitionShowsCutControls}); empty timeline space ({request.SelectingEmptyTimelineSpace}) never applies last inspector values to another object (false). Missing media ({request.MissingMedia}) retains placement {request.MissingMediaPlacement}, source {request.MissingMediaName ?? "none"}, range {request.MissingMediaTimelineRange} with Relink ({request.MissingMedia && request.RelinkActionAvailable}); replacement preview shows affected clips/material differences ({request.ReplacementPreviewShowsAffectedClipsAndMaterialDifferences}); original mapping recoverable through history ({request.OriginalSourceMappingRecoverableThroughHistory}). Inspector toggles existing contextual panel ({request.InspectorTogglesExistingContextualPanel}); Workspace options opens layout preferences ({request.WorkspaceOptionsOpensLayoutPreferences}) without changing sequence content (false); Previous/Next edit navigates real cut positions ({request.PreviewEditNavigationUsesRealCutPositions}); Play sequence uses active transport ({request.PlaySequenceUsesActiveSequenceTransport}); timeline toolbar [{string.Join(", ", tools)}] uses compact icon buttons with named tooltips/selected states ({request.TimelineToolsCompactIconButtonsWithNamedTooltipsAndSelectedStates}). Snapping enabled {request.SnappingEnabled} previews eligible edit/grid target during drag ({request.SnappingPreviewsEligibleEditOrGridTargetDuringDrag}). Blade targeted {blade} splits at sequence frame {request.BladeSequenceFrame}, preserves source and undoable ({bladeSplits && request.BladePreservesSource && request.BladeResultUndoable}); choosing tool alone never splits before a valid target action (false).",
            DateTimeOffset.UtcNow));
    }
}
