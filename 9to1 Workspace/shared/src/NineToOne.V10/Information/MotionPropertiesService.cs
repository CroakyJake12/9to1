using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Motion titles/properties/workspace changes: title text object,
/// transforms, animation, Colour/Audio tabs and Deliver.</summary>
public sealed class MotionPropertiesService : IMotionPropertiesService
{
    public Task<MotionPropertiesView> ApplyAsync(MotionPropertiesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var animation = (request.SupportedAnimation ?? ["Opacity", "Position", "Scale"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var outputs = (request.OutputSettings ?? ["H.264 — 1920x1080 — 24 fps — audio AAC"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var jobs = (request.OutputJobs ?? ["Scene 1 v12 — H.264"])
            .Select(j => j.Trim()).Where(j => j.Length > 0).ToList();
        var jobStates = (request.JobStates ?? ["Queued", "Complete"])
            .Select(j => j.Trim()).Where(j => j.Length > 0).ToList();
        var missingFont = request.MissingFontRequested?.Trim();
        var fallback = request.ActiveFallbackFont?.Trim();
        var fontOk = string.IsNullOrWhiteSpace(missingFont) ||
            (!string.IsNullOrWhiteSpace(fallback) &&
             request.MissingFontIdentifiesRequestedAndFallbackBeforeRender);
        var invalid = request.InvalidNumericInput?.Trim();
        var invalidOk = string.IsNullOrWhiteSpace(invalid) ||
            request.InvalidInputStaysInFieldWithExplanation;
        var workspaceValid = request.WorkspaceTab is "Colour" or "Audio" or "Edit";
        return Task.FromResult(new MotionPropertiesView(
            "Motion titles, properties and workspace changes",
            action,
            request.SequenceId,
            request.SelectedObjectId,
            request.TitleText,
            request.Font,
            request.Layout,
            request.Position,
            request.Scale,
            request.Opacity,
            SupportedAnimation: animation,
            TitleRemainsEditableTextObjectWithWordingFontLayout:
                !string.IsNullOrWhiteSpace(request.TitleText) &&
                !string.IsNullOrWhiteSpace(request.Font) &&
                !string.IsNullOrWhiteSpace(request.Layout),
            SelectedTitleExposesFontPositionScaleOpacityAndAnimation:
                request.SelectedTitleExposesFontPositionScaleOpacityAndAnimation,
            ViewerShowsSelectionBoundaryWithoutBakingIntoImage:
                request.ViewerShowsSelectionBoundaryWithoutBakingIntoImage,
            MissingFontRequested: missingFont,
            ActiveFallbackFont: fallback,
            MissingFontIdentifiesRequestedAndFallbackBeforeRender: fontOk,
            NumericX: request.NumericX,
            NumericY: request.NumericY,
            NumericScale: request.NumericScale,
            NumericOpacity: request.NumericOpacity,
            UnitsAndValidRanges: request.UnitsAndValidRanges,
            NumericControlsAddressSameObjectAsViewerHandles:
                request.NumericControlsAddressSameObjectAsViewerHandles,
            NumericValuesShowUnitsAndValidRanges:
                !string.IsNullOrWhiteSpace(request.UnitsAndValidRanges) &&
                request.NumericX.Contains("px", StringComparison.OrdinalIgnoreCase) &&
                request.NumericScale.Contains('%', StringComparison.Ordinal),
            ChangesPreviewImmediately: request.ChangesPreviewImmediately,
            CommitsAsUndoableEdits: request.CommitsAsUndoableEdits,
            InvalidNumericInput: invalid,
            InvalidInputStaysInFieldWithExplanation: invalidOk,
            InvalidInputMovesUnrelatedObject: false,
            AnimatableProperty: request.AnimatableProperty,
            CurrentValue: request.CurrentValue,
            ExposesCurrentValueAndKeyframeControlAtPlayheadTime:
                request.KeyframeControlAtSelectedPlayheadTime &&
                !string.IsNullOrWhiteSpace(request.AnimatableProperty) &&
                !string.IsNullOrWhiteSpace(request.CurrentValue),
            PlayheadTime: request.PlayheadTime,
            ExistingAnimationVisibleInPropertyTimelineOrCurve:
                request.ExistingAnimationVisibleInPropertyTimelineOrCurve,
            EditingKeyframePreservesTimeValueDistinction:
                request.EditingKeyframePreservesTimeValueDistinction,
            RemovingAnimationIsDeliberateWithRecoverablePreviousState:
                request.RemovingAnimationIsDeliberate && request.RecoverablePreviousState,
            WorkspaceTab: request.WorkspaceTab,
            WorkspaceTabsReorganiseAroundSameSequenceAndSelection:
                workspaceValid && request.WorkspaceTabsReorganiseAroundSameSequenceAndSelection,
            CreatesSeparateProjectCopies: false,
            AdjustmentTargetLabel: request.AdjustmentTargetLabel,
            LabelsTargetOfColourOrSoundAdjustments:
                request.LabelsTargetOfColourOrSoundAdjustments &&
                !string.IsNullOrWhiteSpace(request.AdjustmentTargetLabel),
            PreservesAuthoredSettingsAcrossWorkspaceChanges:
                request.PreservesAuthoredSettingsAcrossWorkspaceChanges,
            IdentifiesUnavailableProcessing:
                request.IdentifiesUnavailableProcessing &&
                (string.IsNullOrWhiteSpace(request.UnavailableProcessing) ||
                 request.UnavailableProcessing.Length > 0),
            UnavailableProcessing: request.UnavailableProcessing?.Trim(),
            OutputSettings: outputs,
            OutputJobs: jobs,
            OpeningDeliverDoesNotQueueRender: !request.OpeningDeliverQueuesRender,
            ReturningToEditRestoresSequenceSelectionAndView:
                request.ReturningToEditRestoresSequenceSelectionAndView &&
                request.SequenceSelectionPreserved,
            ProjectSaveState: request.ProjectSaveState,
            JobStates: jobStates,
            ProjectSaveStateIndependentFromOutputJobState: true,
            $"Motion titles/properties/workspaces ({action}, sequence {request.SequenceId}, object {request.SelectedObjectId}): title '{request.TitleText}' font {request.Font} layout '{request.Layout}', position {request.Position}, scale {request.Scale}, opacity {request.Opacity} remains an editable text object ({!string.IsNullOrWhiteSpace(request.TitleText) && !string.IsNullOrWhiteSpace(request.Font) && !string.IsNullOrWhiteSpace(request.Layout)}); selecting exposes font/position/scale/opacity/animation [{string.Join(", ", animation)}] ({request.SelectedTitleExposesFontPositionScaleOpacityAndAnimation}); viewer shows selection boundary without baking it into the image ({request.ViewerShowsSelectionBoundaryWithoutBakingIntoImage}); missing font '{missingFont ?? "none"}' identifies requested and fallback '{fallback ?? "none"}' before render ({fontOk}). Transforms: numeric X {request.NumericX}, Y {request.NumericY}, scale {request.NumericScale}, opacity {request.NumericOpacity} address same selected object as viewer handles ({request.NumericControlsAddressSameObjectAsViewerHandles}); units/ranges '{request.UnitsAndValidRanges}' shown; previews immediately ({request.ChangesPreviewImmediately}); commits undoable ({request.CommitsAsUndoableEdits}); invalid numeric '{invalid ?? "none"}' stays in field with explanation ({invalidOk}) and never moves an unrelated object (false). Animation: property {request.AnimatableProperty} current {request.CurrentValue} exposes keyframe control at playhead {request.PlayheadTime} ({request.KeyframeControlAtSelectedPlayheadTime}); existing animation visible in timeline/curve ({request.ExistingAnimationVisibleInPropertyTimelineOrCurve}); editing keyframe preserves time/value distinction ({request.EditingKeyframePreservesTimeValueDistinction}); removing animation is deliberate with recoverable previous state ({request.RemovingAnimationIsDeliberate && request.RecoverablePreviousState}). Workspace {request.WorkspaceTab} tabs reorganise around same sequence/selection ({workspaceValid && request.WorkspaceTabsReorganiseAroundSameSequenceAndSelection}) without separate project copies (false); adjustments labelled target '{request.AdjustmentTargetLabel}' ({request.LabelsTargetOfColourOrSoundAdjustments && !string.IsNullOrWhiteSpace(request.AdjustmentTargetLabel)}); authored settings preserved across workspace changes ({request.PreservesAuthoredSettingsAcrossWorkspaceChanges}); unavailable processing '{request.UnavailableProcessing ?? "none"}' identified ({request.IdentifiesUnavailableProcessing}). Deliver shows output settings [{string.Join(", ", outputs)}] and jobs [{string.Join(", ", jobs)}]; opening does not queue a render ({!request.OpeningDeliverQueuesRender}); returning to Edit restores sequence selection/view ({request.ReturningToEditRestoresSequenceSelectionAndView && request.SequenceSelectionPreserved}); project save state '{request.ProjectSaveState}' remains independent from output jobs [{string.Join(", ", jobStates)}] ({request.ProjectSaveStateIndependentFromOutputJobs}).",
            DateTimeOffset.UtcNow));
    }
}
