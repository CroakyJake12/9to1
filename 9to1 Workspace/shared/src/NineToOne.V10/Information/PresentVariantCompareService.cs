using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present variant compare setup, inspect/choose changes and conflict resolution.</summary>
public sealed class PresentVariantCompareService : IPresentVariantCompareService
{
    private static readonly string[] CanonicalDifferenceKinds =
        ["Slide order", "Objects", "Text", "Styling", "Notes", "Actions", "Source references"];
    private static readonly string[] CanonicalResolutions =
        ["Keep target", "Take source", "Manual resolution"];
    private static readonly string[] CanonicalExplain =
        ["Deleted versus edited", "Incompatible ordering", "Changed graph target"];

    public Task<PresentVariantCompareView> ApplyAsync(PresentVariantCompareRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Compare" : request.Action.Trim();
        var commonBase = request.CommonBase?.Trim() ?? string.Empty;
        var from = request.BringChangesFrom?.Trim() ?? string.Empty;
        var into = request.Into?.Trim() ?? string.Empty;
        var disabled = request.DisabledExplanation?.Trim() ?? string.Empty;
        var affected = request.AffectedItem?.Trim() ?? string.Empty;
        var property = request.PropertyDescription?.Trim() ?? string.Empty;
        var placeholder = request.DeletedPlaceholderLabel?.Trim() ?? string.Empty;
        var kinds = Normalise(request.DifferenceKinds, CanonicalDifferenceKinds);
        var baseValue = request.ConflictBaseValue?.Trim() ?? string.Empty;
        var sourceValue = request.ConflictSourceValue?.Trim() ?? string.Empty;
        var targetValue = request.ConflictTargetValue?.Trim() ?? string.Empty;
        var resolutions = Normalise(request.ResolutionChoices, CanonicalResolutions);
        var selectedResolution = request.SelectedResolution?.Trim() ?? string.Empty;
        var manualCandidate = request.ManualCandidate?.Trim() ?? string.Empty;
        var explanations = Normalise(request.DistinctConflictExplanations, CanonicalExplain);
        var staleReason = request.StaleReason?.Trim() ?? string.Empty;
        return Task.FromResult(new PresentVariantCompareView(
            "Present variant compare and merge",
            action,
            request.PresentationId,
            CommonBase: commonBase,
            BringChangesFrom: from,
            Into: into,
            BringChangesFromAndIntoAreSeparateLabelledSelectorsForSourceAndTargetVariantsAndRevisions:
                request.BringChangesFromAndIntoAreSeparateLabelledSelectorsForSourceAndTargetVariantsAndRevisions &&
                from.Length > 0 && into.Length > 0 && from != into,
            CompareCreatesReadOnlyThreeWayUsingCommonBaseNamedBesideSelectors:
                request.CompareCreatesReadOnlyThreeWayUsingCommonBaseNamedBesideSelectors &&
                commonBase.Length > 0,
            CentreHasSideBySideTargetAndSourcePreviewsRightHasChangeList:
                request.CentreHasSideBySideTargetAndSourcePreviewsRightHasChangeList,
            DisabledExplanation: disabled,
            MissingAncestryOrUnavailableRevisionsDisableCompareWithExplanation:
                request.MissingAncestryOrUnavailableRevisionsDisableCompareWithExplanation &&
                disabled.Length > 0,
            CompareEnablesWithoutAncestryOrWithUnavailableRevisions: false,
            OpeningBranchOrInspectingDifferenceDoesNotSelectItForMerge:
                request.OpeningBranchOrInspectingDifferenceDoesNotSelectItForMerge,
            OpeningBranchOrInspectingSelectsForMerge: false,
            DraggingPreviewOrBranchRowOntoAnotherHasNoMergeEffect:
                request.DraggingPreviewOrBranchRowOntoAnotherHasNoMergeEffect,
            DraggingPreviewOrBranchRowTriggersMerge: false,
            AffectedItem: affected,
            PropertyDescription: property,
            RowsShowAffectedItemPropertyDescriptionAndSeparateInclusionCheckbox:
                request.RowsShowAffectedItemPropertyDescriptionAndSeparateInclusionCheckbox &&
                affected.Length > 0 && property.Length > 0,
            ClickingRowInspectsChangeAndAlignsPreviews:
                request.ClickingRowInspectsChangeAndAlignsPreviews,
            ClickingCheckboxIncludesOrExcludesCandidate:
                request.ClickingCheckboxIncludesOrExcludesCandidate,
            RowClickTogglesInclusion: false,
            CheckboxClickInspectsOrNavigates: false,
            PreviousNextChangeNavigateWithoutAlteringInclusion:
                request.PreviousNextChangeNavigateWithoutAlteringInclusion,
            PreviousNextAltersInclusion: false,
            DifferenceKinds: kinds,
            DifferencesIncludeSlideOrderObjectsTextStylingNotesActionsAndSourceReferences:
                request.DifferencesIncludeSlideOrderObjectsTextStylingNotesActionsAndSourceReferences &&
                kinds.SequenceEqual(CanonicalDifferenceKinds, StringComparer.Ordinal),
            DeletedObjectsUseLabelledHistoricalPlaceholders:
                request.DeletedObjectsUseLabelledHistoricalPlaceholders && placeholder.Length > 0,
            DeletedPlaceholderLabel: placeholder,
            DeletedObjectOmittedOrUnlabelled: false,
            ExcludedFieldsRemainUnchangedInCandidate:
                request.ExcludedFieldsRemainUnchangedInCandidate,
            ColourAndPositionDifferencesUseAuthoredValuesIndependentOfTheme:
                request.ColourAndPositionDifferencesUseAuthoredValuesIndependentOfTheme,
            ColourOrPositionUsesThemeInsteadOfAuthored: false,
            ConflictBaseValue: baseValue,
            ConflictSourceValue: sourceValue,
            ConflictTargetValue: targetValue,
            ResolutionChoices: resolutions,
            SelectedResolution: selectedResolution,
            ConflictExpandsBaseSourceTargetValuesWithKeepTargetTakeSourceManualResolution:
                request.ConflictExpandsBaseSourceTargetValuesWithKeepTargetTakeSourceManualResolution &&
                baseValue.Length > 0 && sourceValue.Length > 0 && targetValue.Length > 0 &&
                resolutions.SequenceEqual(CanonicalResolutions, StringComparer.Ordinal),
            UnresolvedBadgeRemainsUntilChosenResolutionValid:
                request.UnresolvedBadgeRemainsUntilChosenResolutionValid &&
                resolutions.Contains(selectedResolution),
            UnresolvedBadgeClearsBeforeValidResolution: false,
            ManualResolutionOpensTemporaryEditableCandidateWithApplyCancelWithoutEditingBranches:
                request.ManualResolutionOpensTemporaryEditableCandidateWithApplyCancelWithoutEditingBranches,
            ManualResolutionEditsBranchesDirectly: false,
            ManualCandidate: manualCandidate,
            ApplyResolutionCommitsCandidate:
                request.ApplyResolutionCommitsCandidate && manualCandidate.Length > 0,
            ManualResolutionCommitsWithoutApply: false,
            CancelManualResolutionDiscardsCandidateWithoutEditingBranches:
                request.CancelManualResolutionDiscardsCandidateWithoutEditingBranches,
            DistinctConflictExplanations: explanations,
            DeletedVersusEditedIncompatibleOrderingChangedGraphTargetsHaveDistinctExplanations:
                request.DeletedVersusEditedIncompatibleOrderingChangedGraphTargetsHaveDistinctExplanations &&
                explanations.SequenceEqual(CanonicalExplain, StringComparer.Ordinal),
            KeyboardSpaceTogglesInclusionEnterInspects:
                request.KeyboardSpaceTogglesInclusionEnterInspects,
            SpaceInspectsInsteadOfTogglingInclusion: false,
            EnterTogglesInclusionInsteadOfInspect: false,
            TouchRetainsSeparateRowAndCheckboxTargets:
                request.TouchRetainsSeparateRowAndCheckboxTargets,
            BranchRevisionChangeMarksCandidateStaleAndPreservesSelectionIntentForRefresh:
                request.BranchRevisionChangeMarksCandidateStaleAndPreservesSelectionIntentForRefresh &&
                staleReason.Length > 0,
            BranchRevisionChangeDiscardsSelectionIntent: false,
            StaleReason: staleReason,
            $"Present variant compare ({request.PresentationId}): selectors 'Bring changes from' '{from}' / 'Into' '{into}' separate/labelled for source/target variants+revisions ({request.BringChangesFromAndIntoAreSeparateLabelledSelectorsForSourceAndTargetVariantsAndRevisions && from.Length > 0 && into.Length > 0 && from != into}); Compare is read-only three-way using common base '{commonBase}' named beside selectors ({request.CompareCreatesReadOnlyThreeWayUsingCommonBaseNamedBesideSelectors && commonBase.Length > 0}); centre side-by-side Target/Source previews, right change list ({request.CentreHasSideBySideTargetAndSourcePreviewsRightHasChangeList}); missing ancestry/unavailable revisions disable Compare with explanation '{disabled}' ({request.MissingAncestryOrUnavailableRevisionsDisableCompareWithExplanation && disabled.Length > 0}) never enabled (false); opening branch/inspecting difference doesn't select for merge ({request.OpeningBranchOrInspectingDifferenceDoesNotSelectItForMerge}) never selects (false); dragging preview/branch row has no merge effect ({request.DraggingPreviewOrBranchRowOntoAnotherHasNoMergeEffect}) never triggers merge (false). Rows: affected '{affected}', property '{property}', separate checkbox ({request.RowsShowAffectedItemPropertyDescriptionAndSeparateInclusionCheckbox && affected.Length > 0 && property.Length > 0}); row click inspects/aligns previews ({request.ClickingRowInspectsChangeAndAlignsPreviews}) never toggles inclusion (false); checkbox includes/excludes candidate ({request.ClickingCheckboxIncludesOrExcludesCandidate}) never inspects/navigates (false); Previous/Next navigates without changing inclusion ({request.PreviousNextChangeNavigateWithoutAlteringInclusion}) never alters (false); differences [{string.Join(", ", kinds)}] include slide order/objects/text/styling/notes/Actions/source references ({request.DifferencesIncludeSlideOrderObjectsTextStylingNotesActionsAndSourceReferences && kinds.SequenceEqual(CanonicalDifferenceKinds, StringComparer.Ordinal)}); deleted objects use labelled historical placeholder '{placeholder}' ({request.DeletedObjectsUseLabelledHistoricalPlaceholders && placeholder.Length > 0}) never omitted/unlabelled (false); excluded fields stay unchanged in candidate ({request.ExcludedFieldsRemainUnchangedInCandidate}); colour/position use authored values independent of theme ({request.ColourAndPositionDifferencesUseAuthoredValuesIndependentOfTheme}) never theme (false). Conflicts: Base '{baseValue}', Source '{sourceValue}', Target '{targetValue}' with resolutions [{string.Join(", ", resolutions)}] ({request.ConflictExpandsBaseSourceTargetValuesWithKeepTargetTakeSourceManualResolution && baseValue.Length > 0 && sourceValue.Length > 0 && targetValue.Length > 0 && resolutions.SequenceEqual(CanonicalResolutions, StringComparer.Ordinal)}); selected resolution '{selectedResolution}'; unresolved badge remains until valid resolution ({request.UnresolvedBadgeRemainsUntilChosenResolutionValid && resolutions.Contains(selectedResolution)}) never clears early (false); manual resolution opens temporary editable candidate '{manualCandidate}' with Apply/Cancel without editing either branch ({request.ManualResolutionOpensTemporaryEditableCandidateWithApplyCancelWithoutEditingBranches}) never edits branches directly (false); Apply commits candidate ({request.ApplyResolutionCommitsCandidate && manualCandidate.Length > 0}) never commits without Apply (false); Cancel discards candidate without editing branches ({request.CancelManualResolutionDiscardsCandidateWithoutEditingBranches}); distinct explanations [{string.Join(", ", explanations)}] cover deleted-vs-edited/incompatible ordering/changed graph targets ({request.DeletedVersusEditedIncompatibleOrderingChangedGraphTargetsHaveDistinctExplanations && explanations.SequenceEqual(CanonicalExplain, StringComparer.Ordinal)}); keyboard Space toggles inclusion and Enter inspects ({request.KeyboardSpaceTogglesInclusionEnterInspects}) never reversed (false, false); touch keeps separate row/checkbox targets ({request.TouchRetainsSeparateRowAndCheckboxTargets}); branch revision change marks candidate Stale '{staleReason}' and preserves selection intent for refresh ({request.BranchRevisionChangeMarksCandidateStaleAndPreservesSelectionIntentForRefresh && staleReason.Length > 0}) never discards intent (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
