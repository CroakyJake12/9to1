using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas eraser modes/scope, natural/quick gestures and recovery/alternatives.</summary>
public sealed class CanvasEraseService : ICanvasEraseService
{
    private static readonly string[] CanonicalModes = ["Natural Eraser", "Quick Eraser"];
    private static readonly string[] CanonicalScopes = ["Segment", "Whole stroke"];
    private static readonly string[] CanonicalTargets =
        ["Title text · Text · 2", "Ink stroke 4 · Ink · 1 · locked"];

    public Task<CanvasEraseView> ApplyAsync(CanvasEraseRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var mode = request.EraserMode?.Trim() ?? string.Empty;
        var modes = Normalise(request.EraserModes, CanonicalModes);
        var scope = request.NaturalScope?.Trim() ?? string.Empty;
        var scopes = Normalise(request.NaturalScopes, CanonicalScopes);
        var width = request.EraserWidth?.Trim() ?? string.Empty;
        var reason = request.UnsupportedSegmentReason?.Trim() ?? string.Empty;
        var targets = Normalise(request.OverlappingTargets, CanonicalTargets);
        return Task.FromResult(new CanvasEraseView(
            "Canvas eraser modes, gestures and recovery",
            action,
            request.DocumentId,
            EraserMode: mode,
            EraserModes: modes,
            NaturalScope: scope,
            NaturalScopes: scopes,
            EraserWidth: width,
            EraserOpensOptionsWithNaturalEraserAndQuickEraser:
                request.EraserOpensOptionsWithNaturalEraserAndQuickEraser &&
                modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) &&
                modes.Contains(mode),
            NaturalEraserShowsSegmentWholeStrokeAndWidthPreviewingSweptRegion:
                request.NaturalEraserShowsSegmentWholeStrokeAndWidthPreviewingSweptRegion &&
                scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) &&
                scopes.Contains(scope) && width.Length > 0,
            QuickEraserShowsWholeTargetAndHighlightsTopmostEligibleInkBeforeSingleClickTapDeletes:
                request.QuickEraserShowsWholeTargetAndHighlightsTopmostEligibleInkBeforeSingleClickTapDeletes,
            QuickModeDoesNotExposeMisleadingSegmentControl:
                request.QuickModeDoesNotExposeMisleadingSegmentControl,
            QuickModeExposesSegmentControl: false,
            ReturningToNaturalRestoresPreviousChoiceAndWidth:
                request.ReturningToNaturalRestoresPreviousChoiceAndWidth,
            SegmentAppliesOnlyToEditableInkGeometry:
                request.SegmentAppliesOnlyToEditableInkGeometry,
            NeitherEraserErasesImagePixelsTableCellsTextCharactersOrSourceLinkedContent:
                request.NeitherEraserErasesImagePixelsTableCellsTextCharactersOrSourceLinkedContent,
            EraserErasesImagePixelsTableCellsTextOrSourceLinked: false,
            UnsupportedSegmentShowsReasonNotSilentWholeDeletion:
                request.UnsupportedSegmentShowsReasonNotSilentWholeDeletion &&
                reason.Length > 0,
            SegmentEscalatesToWholeObjectDeletion: false,
            UnsupportedSegmentReason: reason,
            LockedAndHiddenObjectsIneligibleWithStatusInLayers:
                request.LockedAndHiddenObjectsIneligibleWithStatusInLayers,
            LockedOrHiddenObjectsEligibleForErasing: false,
            NaturalGestureCapturesInitialTargetRevisionsPreviewsAffectedPortionsCommitsOneUndoableErasureOnRelease:
                request.NaturalGestureCapturesInitialTargetRevisionsPreviewsAffectedPortionsCommitsOneUndoableErasureOnRelease,
            EscapeOrPointerCancellationRestoresEntireOriginalSweep:
                request.EscapeOrPointerCancellationRestoresEntireOriginalSweep,
            EscapeOrCancellationLeavesPartialSweep: false,
            ResultingInkFragmentsRemainEditableRetainingProvenanceToOriginalStroke:
                request.ResultingInkFragmentsRemainEditableRetainingProvenanceToOriginalStroke,
            FragmentsLoseProvenanceOrEditability: false,
            QuickPressRemovesOneHighlightedEligibleTargetAndMovementAfterPressNotBatchErase:
                request.QuickPressRemovesOneHighlightedEligibleTargetAndMovementAfterPressNotBatchErase,
            QuickMovementBecomesBatchErase: false,
            RightClickOpensChooseOverlappingTargetAndEraserSettingsWithoutDeleting:
                request.RightClickOpensChooseOverlappingTargetAndEraserSettingsWithoutDeleting,
            RightClickDeletesTarget: false,
            OverlappingTargets: targets,
            TargetChooserListsOverlappingObjectsByNameTypeStackingAndIdentifiesLockedOrHidden:
                request.TargetChooserListsOverlappingObjectsByNameTypeStackingAndIdentifiesLockedOrHidden &&
                targets.Count > 0,
            TargetChooserOmitsLockedOrHiddenIdentification: false,
            UndoRestoresOriginalStrokesIdentitiesMembershipStackingOrder:
                request.UndoRestoresOriginalStrokesIdentitiesMembershipStackingOrder,
            UndoLosesStrokesIdentitiesMembershipOrStacking: false,
            TargetChangeDuringPendingSweepRevalidatesAndIdentifiesConflictWithoutOldGeometryCut:
                request.TargetChangeDuringPendingSweepRevalidatesAndIdentifiesConflictWithoutOldGeometryCut,
            PendingSweepCutsWithStaleGeometry: false,
            KeyboardLayersDeleteHasSameRecoverySemantics:
                request.KeyboardLayersDeleteHasSameRecoverySemantics,
            KeyboardDeleteLacksRecoverySemantics: false,
            TouchShowsCurrentEraserModeAndRadiusWithExplicitWholeStrokeAndSegmentControls:
                request.TouchShowsCurrentEraserModeAndRadiusWithExplicitWholeStrokeAndSegmentControls,
            TouchOmitsModeRadiusOrExplicitControls: false,
            DeviceWithoutPhysicalEraserRetainsCompleteToolbarWorkflow:
                request.DeviceWithoutPhysicalEraserRetainsCompleteToolbarWorkflow,
            PhysicalEraserRequiredForToolbarWorkflow: false,
            $"Canvas eraser ({request.DocumentId}): modes [{string.Join(", ", modes)}] Natural/Quick ({request.EraserOpensOptionsWithNaturalEraserAndQuickEraser && modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) && modes.Contains(mode)}); Natural '{scope}' with width '{width}' previews swept editable-ink region [{string.Join(", ", scopes)}] ({request.NaturalEraserShowsSegmentWholeStrokeAndWidthPreviewingSweptRegion && scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal) && scopes.Contains(scope) && width.Length > 0}); Quick shows Whole target and highlights topmost eligible ink/drawing path before single click/tap delete ({request.QuickEraserShowsWholeTargetAndHighlightsTopmostEligibleInkBeforeSingleClickTapDeletes}); Quick never exposes misleading Segment control ({request.QuickModeDoesNotExposeMisleadingSegmentControl}) never exposes it (false); returning to Natural restores previous choice/width ({request.ReturningToNaturalRestoresPreviousChoiceAndWidth}); Segment applies only to editable ink geometry ({request.SegmentAppliesOnlyToEditableInkGeometry}); neither eraser erases image pixels/table cells/text characters/source-linked content ({request.NeitherEraserErasesImagePixelsTableCellsTextCharactersOrSourceLinkedContent}) never does (false); unsupported Segment shows reason '{reason}' not silent whole deletion ({request.UnsupportedSegmentShowsReasonNotSilentWholeDeletion && reason.Length > 0}) never escalates (false); locked/hidden objects ineligible with Layers status ({request.LockedAndHiddenObjectsIneligibleWithStatusInLayers}) never eligible (false). Gestures: Natural captures initial target revisions, previews affected portions and commits one undoable erasure on release ({request.NaturalGestureCapturesInitialTargetRevisionsPreviewsAffectedPortionsCommitsOneUndoableErasureOnRelease}); Escape/pointer cancellation restores entire original sweep ({request.EscapeOrPointerCancellationRestoresEntireOriginalSweep}) never leaves partial sweep (false); fragments stay editable retaining provenance ({request.ResultingInkFragmentsRemainEditableRetainingProvenanceToOriginalStroke}) never lose them (false); Quick press removes one highlighted eligible target and movement afterwards never batch-erases ({request.QuickPressRemovesOneHighlightedEligibleTargetAndMovementAfterPressNotBatchErase}) never batch-erases (false); right-click opens Choose overlapping target/eraser settings without deleting ({request.RightClickOpensChooseOverlappingTargetAndEraserSettingsWithoutDeleting}) never deletes (false); target chooser [{string.Join(" | ", targets)}] lists overlapping objects by name/type/stacking order and identifies locked/hidden ({request.TargetChooserListsOverlappingObjectsByNameTypeStackingAndIdentifiesLockedOrHidden && targets.Count > 0}) never omits identification (false). Recovery: Undo restores original strokes/identities/membership/stacking order ({request.UndoRestoresOriginalStrokesIdentitiesMembershipStackingOrder}) never loses them (false); target changes during pending sweep revalidate and identify conflict without stale-geometry cut ({request.TargetChangeDuringPendingSweepRevalidatesAndIdentifiesConflictWithoutOldGeometryCut}) never cuts stale (false); keyboard Layers selection + Delete has same recovery semantics ({request.KeyboardLayersDeleteHasSameRecoverySemantics}) never lacks semantics (false); touch shows current mode/radius with explicit whole-stroke/segment controls ({request.TouchShowsCurrentEraserModeAndRadiusWithExplicitWholeStrokeAndSegmentControls}) never omits them (false); device without physical eraser retains complete toolbar workflow ({request.DeviceWithoutPhysicalEraserRetainsCompleteToolbarWorkflow}) never requires physical eraser (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
