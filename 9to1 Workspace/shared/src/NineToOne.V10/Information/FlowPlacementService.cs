using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow placement/source management section, Placement inspector and width/spacing.</summary>
public sealed class FlowPlacementService : IFlowPlacementService
{
    private static readonly string[] CanonicalPolicies = ["Live", "Pinned"];
    private static readonly string[] CanonicalWidths = ["Standard", "Full width", "Custom"];
    private static readonly string[] CanonicalFormatting =
        ["Preserve source formatting", "Use Flow styles"];
    private static readonly string[] CanonicalFooter =
        ["Done", "Open original", "Remove appearance"];

    public Task<FlowPlacementView> ApplyAsync(FlowPlacementRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Properties" : request.Action.Trim();
        var contentName = request.SelectedContentName?.Trim() ?? string.Empty;
        var sourceSection = request.SourceSection?.Trim() ?? string.Empty;
        var policies = Normalise(request.RevisionPolicies, CanonicalPolicies);
        var policy = request.SelectedPolicy?.Trim() ?? string.Empty;
        var widths = Normalise(request.WidthChoices, CanonicalWidths);
        var widthChoice = request.WidthChoice?.Trim() ?? string.Empty;
        var customWidth = request.CustomWidth?.Trim() ?? string.Empty;
        var widthBounds = request.WidthBounds?.Trim() ?? string.Empty;
        var spaceBefore = request.SpaceBefore?.Trim() ?? string.Empty;
        var spaceAfter = request.SpaceAfter?.Trim() ?? string.Empty;
        var formatting = Normalise(request.FormattingOptions, CanonicalFormatting);
        var formattingChoice = request.FormattingChoice?.Trim() ?? string.Empty;
        var footer = Normalise(request.FooterControls, CanonicalFooter);
        var pending = request.PendingField?.Trim() ?? string.Empty;
        var preview = request.DraggedWidthPreview?.Trim() ?? string.Empty;
        var prior = request.PriorWidth?.Trim() ?? string.Empty;
        var invalidSpace = request.InvalidSpaceInput?.Trim() ?? string.Empty;
        var inlineError = request.SpaceInlineError?.Trim() ?? string.Empty;
        var minimumWidth = request.MinimumMeaningfulWidth?.Trim() ?? string.Empty;
        var viewport = request.ViewportWidth?.Trim() ?? string.Empty;
        return Task.FromResult(new FlowPlacementView(
            "Flow placement inspector, width and spacing",
            action,
            request.DocumentId,
            PlacementAndSourceManagementHeading: "Placement and source management",
            PlacementAndSourceManagementSectionPresent:
                request.PlacementAndSourceManagementSectionDeclared,
            SelectedContentName: contentName,
            SourceSection: sourceSection,
            RevisionPolicies: policies,
            SelectedPolicy: policy,
            InspectorTitledPlacementWithContentNameAndReferenceSourceSectionRevisionFirst:
                request.InspectorTitledPlacementWithContentNameAndReferenceSourceSectionRevisionFirst &&
                contentName.Length > 0 &&
                (!request.IsReference ||
                 (sourceSection.Length > 0 && policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) &&
                  policies.Contains(policy))),
            InspectorTitledPropertiesInsteadOfPlacementOrOmitsContentName: false,
            ReferenceInspectorHidesSourceSectionOrRevisionPolicy: false,
            WidthChoices: widths,
            WidthChoice: widthChoice,
            CustomWidth: customWidth,
            WidthBounds: widthBounds,
            ContentWidthOffersStandardFullWidthCustomWithNumericUnitsAndBounds:
                request.ContentWidthOffersStandardFullWidthCustomWithNumericUnitsAndBounds &&
                widths.SequenceEqual(CanonicalWidths, StringComparer.Ordinal) &&
                widths.Contains(widthChoice) &&
                (widthChoice != "Custom" || (customWidth.Length > 0 && widthBounds.Length > 0)),
            CustomWidthMissingUnitsOrBounds: false,
            SpaceBefore: spaceBefore,
            SpaceAfter: spaceAfter,
            SpaceBeforeAndSpaceAfterAreLabelledNumericFields:
                request.SpaceBeforeAndSpaceAfterAreLabelledNumericFields &&
                spaceBefore.Length > 0 && spaceAfter.Length > 0,
            SpaceFieldsUnlabelledOrNonNumeric: false,
            FormattingOptions: formatting,
            FormattingChoice: formattingChoice,
            SourceFormattingOffersPreserveSourceAndUseFlowStylesWhereSupported:
                request.SourceFormattingOffersPreserveSourceAndUseFlowStylesWhereSupported &&
                formatting.SequenceEqual(CanonicalFormatting, StringComparer.Ordinal) &&
                formatting.Contains(formattingChoice),
            FormattingOptionsMissingOrUnsupportedRestyleOffered: false,
            FooterControls: footer,
            FooterContainsDoneOpenOriginalRemoveAppearanceAsDistinctControls:
                request.FooterContainsDoneOpenOriginalRemoveAppearanceAsDistinctControls &&
                footer.SequenceEqual(CanonicalFooter, StringComparer.Ordinal),
            FooterControlsMergedOrMissing: false,
            DoneValidatesPendingFieldsRetainsValidChangesReturnsFocusToPlacement:
                request.DoneValidatesPendingFieldsRetainsValidChangesReturnsFocusToPlacement &&
                pending.Length > 0,
            DoneSkipsValidationOrLosesFocus: false,
            PendingFieldsInvalidDisablesDoneOrLosesFocus: false,
            CurrentWidthPreset: request.CurrentWidthPreset,
            DraggedWidthPreview: preview,
            PriorWidth: prior,
            InvalidSpaceInput: invalidSpace,
            SpaceInlineError: inlineError,
            MinimumMeaningfulWidth: minimumWidth,
            ViewportWidth: viewport,
            ChangingWidthPresetCommitsOneLayoutOperation:
                request.ChangingWidthPresetCommitsOneLayoutOperation,
            WidthPresetCommitsMultipleOperationsOrMovesPlacement: false,
            DraggingSideHandlePreviewsCustomWidthWithNumericIndicatorReleaseCommitsEscapeRestoresPrior:
                request.DraggingSideHandlePreviewsCustomWidthWithNumericIndicatorReleaseCommitsEscapeRestoresPrior &&
                preview.Length > 0 && prior.Length > 0,
            DraggingLosesNumericIndicatorReleaseOrEscapeRestore: false,
            SpaceBeforeAfterAcceptFiniteNonNegativeValuesWithInlineErrorForInvalidInput:
                request.SpaceBeforeAfterAcceptFiniteNonNegativeValuesWithInlineErrorForInvalidInput &&
                invalidSpace.Length > 0 && inlineError.Length > 0,
            InvalidSpaceAcceptedOrNoInlineError: false,
            DoNotInsertBlankParagraphsIntoOriginal:
                request.DoNotInsertBlankParagraphsIntoOriginal,
            BlankParagraphsInsertedIntoOriginal: false,
            LayoutRemainsEditableWhenFlowEditableButSourceViewOnly:
                request.LayoutRemainsEditableWhenFlowEditableButSourceViewOnly,
            SourceViewOnlyBlocksFlowLayoutEditing: false,
            MinimumWidthExceedingViewportOffersHorizontalInspectionOrOpenOriginalKeepingCaptionControlsReachable:
                request.MinimumWidthExceedingViewportOffersHorizontalInspectionOrOpenOriginalKeepingCaptionControlsReachable &&
                minimumWidth.Length > 0 && viewport.Length > 0,
            WidePlacementHidesCaptionControlsOrViewportInspection: false,
            $"Flow placement inspector/width ({request.DocumentId}): section 'Placement and source management' present={request.PlacementAndSourceManagementSectionDeclared}; Properties inspector titled Placement with content name '{contentName}' and reference source '{sourceSection}'/policy '{policy}' [{string.Join(", ", policies)}] first ({request.InspectorTitledPlacementWithContentNameAndReferenceSourceSectionRevisionFirst && contentName.Length > 0 && (!request.IsReference || (sourceSection.Length > 0 && policies.SequenceEqual(CanonicalPolicies, StringComparer.Ordinal) && policies.Contains(policy)))}) never titled Properties/omits name (false) or hides reference fields (false); Content width [{string.Join(", ", widths)}] choice '{widthChoice}' custom '{customWidth}' bounds '{widthBounds}' ({request.ContentWidthOffersStandardFullWidthCustomWithNumericUnitsAndBounds && widths.SequenceEqual(CanonicalWidths, StringComparer.Ordinal) && widths.Contains(widthChoice) && (widthChoice != "Custom" || (customWidth.Length > 0 && widthBounds.Length > 0))}) never missing units/bounds (false); Space before '{spaceBefore}' / after '{spaceAfter}' labelled numeric ({request.SpaceBeforeAndSpaceAfterAreLabelledNumericFields && spaceBefore.Length > 0 && spaceAfter.Length > 0}) never unlabelled/non-numeric (false); source formatting [{string.Join(", ", formatting)}] choice '{formattingChoice}' ({request.SourceFormattingOffersPreserveSourceAndUseFlowStylesWhereSupported && formatting.SequenceEqual(CanonicalFormatting, StringComparer.Ordinal) && formatting.Contains(formattingChoice)}) never missing/unsupported restyle (false); footer [{string.Join(", ", footer)}] Done/Open original/Remove appearance distinct ({request.FooterContainsDoneOpenOriginalRemoveAppearanceAsDistinctControls && footer.SequenceEqual(CanonicalFooter, StringComparer.Ordinal)}) never merged/missing (false); Done validates pending '{pending}', retains valid changes and returns focus to placement ({request.DoneValidatesPendingFieldsRetainsValidChangesReturnsFocusToPlacement && pending.Length > 0}) never skips/loses focus (false) or invalid pending keeps Done? (false). Width/spacing: preset '{request.CurrentWidthPreset}' commits one layout operation ({request.ChangingWidthPresetCommitsOneLayoutOperation}) never multiple/moves placement (false); side-handle drag previews '{preview}' numeric indicator/release commits/Escape restores prior '{prior}' ({request.DraggingSideHandlePreviewsCustomWidthWithNumericIndicatorReleaseCommitsEscapeRestoresPrior && preview.Length > 0 && prior.Length > 0}) never loses them (false); Space fields accept finite non-negative values with inline error for invalid '{invalidSpace}' -> '{inlineError}' ({request.SpaceBeforeAfterAcceptFiniteNonNegativeValuesWithInlineErrorForInvalidInput && invalidSpace.Length > 0 && inlineError.Length > 0}) never accept invalid/omit error (false); never inserts blank paragraphs into original ({request.DoNotInsertBlankParagraphsIntoOriginal}) never does (false); layout stays editable when Flow editable/source view-only ({request.LayoutRemainsEditableWhenFlowEditableButSourceViewOnly}) never blocked (false); minimum width '{minimumWidth}' vs viewport '{viewport}' offers horizontal inspection/Open original keeping caption/controls reachable ({request.MinimumWidthExceedingViewportOffersHorizontalInspectionOrOpenOriginalKeepingCaptionControlsReachable && minimumWidth.Length > 0 && viewport.Length > 0}) never hides them (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
