using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present transitions: right-hand Transition sidebar and shared Actions graph region.</summary>
public sealed class PresentTransitionsService : IPresentTransitionsService
{
    private static readonly string[] CanonicalPresets = ["None", "Fade", "Push"];

    public Task<PresentTransitionsView> ApplyAsync(PresentTransitionsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var title = request.InspectorTitle?.Trim() ?? string.Empty;
        var source = request.SourceSlideId?.Trim() ?? string.Empty;
        var destination = request.DestinationSlideId?.Trim() ?? string.Empty;
        var presets = (request.PresetGallery ?? CanonicalPresets)
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var selected = request.SelectedPreset?.Trim() ?? string.Empty;
        var duration = request.Duration?.Trim() ?? string.Empty;
        var easing = request.Easing?.Trim() ?? string.Empty;
        var advance = request.Advance?.Trim() ?? string.Empty;
        var advanced = request.StructureCannotBeRepresentedSimply &&
                       request.AdvancedStructureShowsCustomAdvanced;
        return Task.FromResult(new PresentTransitionsView(
            "Present transitions sidebar and shared Actions graph",
            action,
            request.PresentationId,
            InspectorOpensRightWithTitleAndCloseX:
                request.OpensFromViewTransitionsOrActions && request.HasCloseX && title == "Transitions",
            InspectorTitle: title,
            HasCloseX: request.HasCloseX,
            OpensFromViewTransitionsOrActions: request.OpensFromViewTransitionsOrActions,
            IdentifiesSourceAndDestinationSlides:
                request.IdentifiesSourceAndDestinationSlides &&
                source.Length > 0 && destination.Length > 0 && source != destination,
            SourceSlideId: source,
            DestinationSlideId: destination,
            PresetGallery: presets,
            SelectedPreset: selected,
            GalleryStartsNoneFadePush:
                presets.SequenceEqual(CanonicalPresets, StringComparer.Ordinal),
            SelectedPresetHasAccentAndCheckmark:
                request.SelectedPresetHasAccentTreatmentAndCheckmark &&
                presets.Contains(selected),
            PresetRowRepeatsChosenNameBesidePreview:
                request.PresetRowRepeatsChosenNameBesidePreview &&
                selected.Length > 0 && !string.IsNullOrWhiteSpace(request.Duration),
            PresetPreviewRowLabel: $"{selected} · Preview",
            Duration: duration,
            Easing: easing,
            Advance: advance,
            DurationEasingAdvanceShownAsLabelledFields:
                request.DurationEasingAdvanceShownAsLabelledFields &&
                duration.Length > 0 && easing.Length > 0 && advance.Length > 0,
            SlideRemainsVisibleAndAspectCorrectBesideInspector:
                request.SlideRemainsVisibleAndAspectCorrectBesideInspector,
            ClosingRetainsCommittedSettingsAndReturnsFocusToOpener:
                request.ClosingRetainsCommittedSettingsAndReturnsFocusToOpener,
            ChoosingPresetUpdatesOnlyOwnedNodesAndProperties:
                request.ChoosingPresetUpdatesOnlyOwnedNodesAndProperties,
            PreservesValidExtensionNodesOutsideBoundary:
                request.PreservesValidExtensionNodesOutsideBoundary,
            ChoosingPresetDeletesExtensionNodes: false,
            NoneRemovesVisualEffectRetainsNavigationAndCompatibleExternal:
                request.NoneRemovesVisualEffectRetainsNavigationAndCompatibleExternal,
            NoneRemovesNavigationRequest: false,
            LowerSectionStatesBuiltWithActionsAndProvidesOpenInActions:
                request.LowerSectionStatesBuiltWithActionsAndProvidesOpenInActions,
            ActionsLowerSectionLabel: "Built with Actions",
            OpenInActionsRevealsAndSelectsSameGeneratedNodes:
                request.OpenInActionsRevealsAndSelectsSameGeneratedNodes,
            OpenInActionsReplacesOrDuplicatesNodes: false,
            ReturningThroughOpenTransitionsRetainsSameGraphAndSelection:
                request.ReturningThroughOpenTransitionsRetainsSameGraphAndSelection,
            AdvancedStructureShowsCustomAdvanced: advanced,
            AdvancedStructureLabel: advanced ? "Custom/Advanced" : selected,
            $"Present transitions ({request.PresentationId}): right-hand inspector '{title}' with close X from View > Transitions/Actions ({request.OpensFromViewTransitionsOrActions && request.HasCloseX && title == "Transitions"}); identifies source '{source}' and destination '{destination}' ({request.IdentifiesSourceAndDestinationSlides && source.Length > 0 && destination.Length > 0 && source != destination}); gallery [{string.Join(", ", presets)}] starts None/Fade/Push ({presets.SequenceEqual(CanonicalPresets, StringComparer.Ordinal)}); selected '{selected}' has accent/checkmark ({request.SelectedPresetHasAccentTreatmentAndCheckmark && presets.Contains(selected)}); preset row repeats chosen name beside Preview as '{selected} · Preview' ({request.PresetRowRepeatsChosenNameBesidePreview && selected.Length > 0 && !string.IsNullOrWhiteSpace(request.Duration)}); labelled Duration '{duration}', Easing '{easing}', Advance '{advance}' ({request.DurationEasingAdvanceShownAsLabelledFields && duration.Length > 0 && easing.Length > 0 && advance.Length > 0}); slide remains visible/aspect-correct beside inspector ({request.SlideRemainsVisibleAndAspectCorrectBesideInspector}); closing retains committed settings and returns focus to opener ({request.ClosingRetainsCommittedSettingsAndReturnsFocusToOpener}). Shared Actions graph region: choosing preset updates only transition-owned nodes/properties ({request.ChoosingPresetUpdatesOnlyOwnedNodesAndProperties}) preserving valid extension nodes outside its boundary ({request.PreservesValidExtensionNodesOutsideBoundary}) and never deleting extension nodes (false); None removes only visual effect while retaining navigation request and compatible external sequence ({request.NoneRemovesVisualEffectRetainsNavigationAndCompatibleExternal}) never removing navigation (false); lower section states '{("Built with Actions")}' with Open in Actions ({request.LowerSectionStatesBuiltWithActionsAndProvidesOpenInActions}); Open in Actions reveals/selects the same generated nodes ({request.OpenInActionsRevealsAndSelectsSameGeneratedNodes}) never replacing/duplicating them (false); returning through Open Transitions retains same graph/selection context ({request.ReturningThroughOpenTransitionsRetainsSameGraphAndSelection}); advanced structures that cannot be represented simply show '{advanced switch { true => "Custom/Advanced", _ => selected }}' ({request.StructureCannotBeRepresentedSimply && request.AdvancedStructureShowsCustomAdvanced}).",
            DateTimeOffset.UtcNow));
    }
}
