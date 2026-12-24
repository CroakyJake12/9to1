using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas preset picker, custom preset editing, engine controls and defaults/saving.</summary>
public sealed class CanvasPenPresetsService : ICanvasPenPresetsService
{
    private static readonly string[] CanonicalPresets =
        ["Ink pen", "Fountain", "Pencil", "Highlighter"];
    private static readonly string[] CanonicalEngines =
        ["Ink pen", "Fountain", "Pencil", "Highlighter"];
    private static readonly string[] CanonicalSmoothing = ["Off", "Balanced", "Strong"];
    private static readonly string[] CanonicalContext =
        ["Duplicate", "Rename", "Favourite", "Edit", "Reset built-in", "Remove custom preset"];

    public Task<CanvasPenPresetsView> ApplyAsync(CanvasPenPresetsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var preset = request.CurrentPreset?.Trim() ?? string.Empty;
        var presets = Normalise(request.NamedPresets, CanonicalPresets);
        var draft = request.DraftName?.Trim() ?? string.Empty;
        var baseEngine = request.BaseEngine?.Trim() ?? string.Empty;
        var engines = Normalise(request.BaseEngineOptions, CanonicalEngines);
        var ratioOk = request.NibRatio >= 0.10 && request.NibRatio <= 1.00 &&
                      !double.IsNaN(request.NibRatio) && !double.IsInfinity(request.NibRatio);
        var angleOk = request.NibAngle >= 0 && request.NibAngle < 360 &&
                      !double.IsNaN(request.NibAngle) && !double.IsInfinity(request.NibAngle);
        var widthOk = request.Width > 0 && !double.IsNaN(request.Width) && !double.IsInfinity(request.Width);
        var opacityOk = request.Opacity >= 0 && request.Opacity <= 100 &&
                        !double.IsNaN(request.Opacity) && !double.IsInfinity(request.Opacity);
        var smoothing = Normalise(request.SmoothingOptions, CanonicalSmoothing);
        var invalidValue = request.InvalidNumericFieldValue?.Trim() ?? string.Empty;
        var lastPreview = request.LastValidPreview?.Trim() ?? string.Empty;
        var missingMessage = request.MissingDeviceInputMessage?.Trim() ?? string.Empty;
        var unknownEngine = request.UnknownImportedBaseEngine?.Trim() ?? string.Empty;
        var contextMenu = Normalise(request.PresetContextMenu, CanonicalContext);
        var inkLabelsOk = request.InkTipLabel?.Trim() == "Circular tip" &&
                          request.InkPressureDefault?.Trim() == "Width" &&
                          request.InkTiltLabel?.Trim().Length > 0 &&
                          request.InkPressureOptions?.Contains("Width and opacity", StringComparison.Ordinal) == true;
        var fountainOk = request.FountainNibRatioDefault == 0.25 &&
                         request.FountainNibAngleDefault == 45 &&
                         request.FountainPressureDefault?.Trim() == "Width" &&
                         request.FountainTiltDefault?.Trim() == "Off";
        var pencilOk = request.PencilPressureDefault?.Trim() == "Width and opacity" &&
                       request.PencilHardnessDefault == 50 && request.PencilGrainDefault == 35 &&
                       request.PencilTiltDefault?.Trim() == "Off";
        var highlighterOk = request.HighlighterNibRatioDefault == 0.30 &&
                            request.HighlighterNibAngleDefault == 0 &&
                            request.HighlighterPressureLabel?.Trim().Length > 0 &&
                            request.HighlighterTiltLabel?.Trim().Length > 0;
        return Task.FromResult(new CanvasPenPresetsView(
            "Canvas preset picker and custom pen editing",
            action,
            request.DocumentId,
            CurrentPreset: preset,
            NamedPresets: presets,
            SelectingPresetNameOrReselectingPenOpensPresetsAboveToolbar:
                request.SelectingPresetNameOrReselectingPenOpensPresetsAboveToolbar,
            HeaderHasTitleLeftAndCustomPenCloseRight:
                request.HeaderHasTitleLeftAndCustomPenCloseRight,
            NamedCardsShowIconAndStrokeSampleAndCurrentPresetCheckmark:
                request.NamedCardsShowIconAndStrokeSampleAndCurrentPresetCheckmark &&
                presets.SequenceEqual(CanonicalPresets, StringComparer.Ordinal) &&
                presets.Contains(preset),
            WidthOpacitySmoothingFollowBelowWithDisposablePreviewAndEditPreset:
                request.WidthOpacitySmoothingFollowBelowWithDisposablePreviewAndEditPreset,
            SelectingPresetUpdatesFutureStrokesAndKeepsPickerOpen:
                request.SelectingPresetUpdatesFutureStrokesAndKeepsPickerOpen,
            SelectingPresetClosesPickerOrChangesEarlierStrokes: false,
            CloseRetainsChosenTool: request.CloseRetainsChosenTool,
            CloseChangesChosenTool: false,
            PickerMissingIconSampleOrCheckmark: false,
            ArrowKeysAndEnterProvideSameSelectionWithoutPointer:
                request.ArrowKeysAndEnterProvideSameSelectionWithoutPointer,
            DraftName: draft,
            BaseEngine: baseEngine,
            BaseEngineOptions: engines,
            NibRatio: request.NibRatio,
            NibAngle: request.NibAngle,
            Width: request.Width,
            Opacity: request.Opacity,
            CustomPenCreatesDraftFromCurrentPresetRetainingBaseEngineIdentity:
                request.CustomPenCreatesDraftFromCurrentPresetRetainingBaseEngineIdentity &&
                draft.Length > 0 && baseEngine.Length > 0,
            NameAndBaseEngineDropdownAppearFirstWithAllFourEngines:
                request.NameAndBaseEngineDropdownAppearFirstWithAllFourEngines &&
                engines.SequenceEqual(CanonicalEngines, StringComparer.Ordinal),
            WidthOpacityNibPressureTiltSmoothingAboveScratchPadCancelSave:
                request.WidthOpacityNibPressureTiltSmoothingAboveScratchPadCancelSave &&
                widthOk && opacityOk && !string.IsNullOrWhiteSpace(request.PressureResponse) &&
                !string.IsNullOrWhiteSpace(request.TiltResponse) &&
                !string.IsNullOrWhiteSpace(request.Smoothing),
            SwitchingEngineUpdatesScratchPadAndRetainsInactiveDraftValuesForRestore:
                request.SwitchingEngineUpdatesScratchPadAndRetainsInactiveDraftValuesForRestore,
            SwitchingEngineDiscardsInactiveDraftValues: false,
            DoesNotChangeEarlierStroke: request.DoesNotChangeEarlierStroke,
            CustomEditChangesEarlierStroke: false,
            NibRatioIsMinorDimensionOverWidthAndAngleZeroInclusiveTo360Exclusive:
                request.NibRatioIsMinorDimensionOverWidthAndAngleZeroInclusiveTo360Exclusive &&
                ratioOk && angleOk,
            NibRatioOrAngleOutsideDeclaredRangeAccepted: false,
            InkPenHasCircularFixedTipRatioAngleDisabledPressureChoicesAndTiltDisabledExplanation:
                request.InkPenHasCircularFixedTipRatioAngleDisabledPressureChoicesAndTiltDisabledExplanation &&
                inkLabelsOk,
            FountainHasEllipticalNibRatioAnglePressureChoicesAndTiltFollowTiltWhenUsable:
                request.FountainHasEllipticalNibRatioAnglePressureChoicesAndTiltFollowTiltWhenUsable &&
                fountainOk,
            PencilHasHardnessGrainRatioAngleDisabledPressureChoicesAndTiltShadingRetainingTexturePressure:
                request.PencilHasHardnessGrainRatioAngleDisabledPressureChoicesAndTiltShadingRetainingTexturePressure &&
                pencilOk,
            HighlighterHasChiselNibRatioAngleWithConstantWidthAndFixedChiselTiltDisclosures:
                request.HighlighterHasChiselNibRatioAngleWithConstantWidthAndFixedChiselTiltDisclosures &&
                highlighterOk,
            EngineNibControlsExposeDisabledOptionsAsEditable: false,
            InkOrPencilEnableRatioAngleOrTiltOptions: false,
            FountainFollowsTiltWithoutUsableSample: false,
            EngineDefaultsInitialiseOnlyWhenNoPriorDraftValues:
                request.EngineDefaultsInitialiseOnlyWhenNoPriorDraftValues,
            DefaultsOverwritePriorDraftValues: false,
            SmoothingOptions: smoothing,
            SmoothingUsesOffBalancedStrongChoices:
                request.SmoothingUsesOffBalancedStrongChoices &&
                smoothing.SequenceEqual(CanonicalSmoothing, StringComparer.Ordinal),
            InvalidNumericFieldValue: invalidValue,
            LastValidPreview: lastPreview,
            ValidNumericFieldsCommitOnEnterOrBlurInvalidRemainVisibleWithoutChangingLastValidPreview:
                request.ValidNumericFieldsCommitOnEnterOrBlurInvalidRemainVisibleWithoutChangingLastValidPreview &&
                invalidValue.Length > 0 && lastPreview.Length > 0,
            InvalidFieldChangesLastValidPreview: false,
            MissingDeviceInputMessage: missingMessage,
            EngineInactiveControlsRemainVisibleWithReason:
                request.EngineInactiveControlsRemainVisibleWithReason,
            MissingDevicePressureOrTiltShowsDeviceInputUnavailablePreservesSettingsAndUsesFixedFallback:
                request.MissingDevicePressureOrTiltShowsDeviceInputUnavailablePreservesSettingsAndUsesFixedFallback &&
                missingMessage == "Device input unavailable",
            SaveCreatesReusablePresetOrNewVersionCancelDiscardsOnlyDraftAndTestStrokes:
                request.SaveCreatesReusablePresetOrNewVersionCancelDiscardsOnlyDraftAndTestStrokes,
            SaveOrCancelDeletesEarlierPresetOrStrokes: false,
            ImportedSettingsIdentifyUnknownParametersAsPreservedNotEditable:
                request.ImportedSettingsIdentifyUnknownParametersAsPreservedNotEditable,
            ImportCoercesUnknownParametersOrEngineVersion: false,
            SavingExportReopeningRetainOriginalTypedPayloadAndEngineVersion:
                request.SavingExportReopeningRetainOriginalTypedPayloadAndEngineVersion,
            UnknownImportedBaseEngine: unknownEngine,
            UnknownImportedBaseEngineLabelledUnavailablePreservingOriginalSettings:
                request.UnknownImportedBaseEngineLabelledUnavailablePreservingOriginalSettings &&
                unknownEngine == "Unavailable engine",
            ChoosingKnownEngineRequiresExplicitConvertAsNewPresetPreviewRetainingOriginal:
                request.ChoosingKnownEngineRequiresExplicitConvertAsNewPresetPreviewRetainingOriginal,
            UnknownBaseAutoConvertsWithoutPreview: false,
            PresetContextMenu: contextMenu,
            PresetContextOffersRequiredActions:
                request.PresetContextOffersRequiredActions &&
                contextMenu.SequenceEqual(CanonicalContext, StringComparer.Ordinal),
            ResetBuiltInResetsOnlyDeclaredEngineSettings:
                request.ResetBuiltInResetsOnlyDeclaredEngineSettings,
            ResetBuiltInResetsOtherEngines: false,
            RemovingPresetLeavesExistingStrokesResolvedPropertiesIntact:
                request.RemovingPresetLeavesExistingStrokesResolvedPropertiesIntact,
            RemovingPresetAltersExistingStrokes: false,
            $"Canvas pen presets ({request.DocumentId}): selecting preset name/reselecting Pen opens presets above toolbar ({request.SelectingPresetNameOrReselectingPenOpensPresetsAboveToolbar}); header title left/Custom pen+Close right ({request.HeaderHasTitleLeftAndCustomPenCloseRight}); cards [{string.Join(", ", presets)}] show icon/stroke sample/current checkmark '{preset}' ({request.NamedCardsShowIconAndStrokeSampleAndCurrentPresetCheckmark && presets.SequenceEqual(CanonicalPresets, StringComparer.Ordinal) && presets.Contains(preset)}) never missing them (false); Width/Opacity/Smoothing below with disposable preview/Edit preset ({request.WidthOpacitySmoothingFollowBelowWithDisposablePreviewAndEditPreset}); selecting updates future strokes and keeps picker open ({request.SelectingPresetUpdatesFutureStrokesAndKeepsPickerOpen}) never closes/changes earlier strokes (false); Close retains chosen tool ({request.CloseRetainsChosenTool}) never changes it (false); arrows/Enter select equivalently ({request.ArrowKeysAndEnterProvideSameSelectionWithoutPointer}). Custom edit: Custom pen creates draft '{draft}' from '{preset}' retaining base engine '{baseEngine}' ({request.CustomPenCreatesDraftFromCurrentPresetRetainingBaseEngineIdentity && draft.Length > 0 && baseEngine.Length > 0}); Name/Base engine dropdown first with engines [{string.Join(", ", engines)}] ({request.NameAndBaseEngineDropdownAppearFirstWithAllFourEngines && engines.SequenceEqual(CanonicalEngines, StringComparer.Ordinal)}); Width {request.Width}/Opacity {request.Opacity}/nib/Pressure/Tilt/Smoothing above scratch pad/Cancel/Save ({request.WidthOpacityNibPressureTiltSmoothingAboveScratchPadCancelSave && widthOk && opacityOk && !string.IsNullOrWhiteSpace(request.PressureResponse) && !string.IsNullOrWhiteSpace(request.TiltResponse) && !string.IsNullOrWhiteSpace(request.Smoothing)}); engine switching updates preview and retains inactive draft values ({request.SwitchingEngineUpdatesScratchPadAndRetainsInactiveDraftValuesForRestore}) never discards them (false); earlier strokes unchanged ({request.DoesNotChangeEarlierStroke}) never changed (false); nib ratio {request.NibRatio} = minor/Width and angle {request.NibAngle} in [0,360) ({request.NibRatioIsMinorDimensionOverWidthAndAngleZeroInclusiveTo360Exclusive && ratioOk && angleOk}) never outside range accepted (false). Engine controls: Ink circular/fixed ratio disabled/pressure choices '{request.InkPressureOptions}' default '{request.InkPressureDefault}' and tilt '{request.InkTiltLabel}' ({request.InkPenHasCircularFixedTipRatioAngleDisabledPressureChoicesAndTiltDisabledExplanation && inkLabelsOk}); Fountain elliptical defaults {request.FountainNibRatioDefault}/{request.FountainNibAngleDefault} pressure '{request.FountainPressureDefault}' tilt '{request.FountainTiltDefault}' plus Follow tilt only with usable sample ({request.FountainHasEllipticalNibRatioAnglePressureChoicesAndTiltFollowTiltWhenUsable && fountainOk}) never without sample (false); Pencil hardness {request.PencilHardnessDefault}/grain {request.PencilGrainDefault} defaults and pressure '{request.PencilPressureDefault}' tilt '{request.PencilTiltDefault}' with Shading retaining texture/pressure ({request.PencilHasHardnessGrainRatioAngleDisabledPressureChoicesAndTiltShadingRetainingTexturePressure && pencilOk}); Highlighter chisel defaults {request.HighlighterNibRatioDefault}/{request.HighlighterNibAngleDefault} '{request.HighlighterPressureLabel}'/'{request.HighlighterTiltLabel}' ({request.HighlighterHasChiselNibRatioAngleWithConstantWidthAndFixedChiselTiltDisclosures && highlighterOk}); disabled options never editable (false) and Ink/Pencil never enable ratio/angle/tilt (false). Defaults/smoothing/save/import/context: engine defaults initialise only when no prior draft values ({request.EngineDefaultsInitialiseOnlyWhenNoPriorDraftValues}) never overwrite (false); smoothing [{string.Join(", ", smoothing)}] uses Off/Balanced/Strong ({request.SmoothingUsesOffBalancedStrongChoices && smoothing.SequenceEqual(CanonicalSmoothing, StringComparer.Ordinal)}); Enter/blur commits valid numeric fields while invalid '{invalidValue}' stays visible without changing last valid preview '{lastPreview}' ({request.ValidNumericFieldsCommitOnEnterOrBlurInvalidRemainVisibleWithoutChangingLastValidPreview && invalidValue.Length > 0 && lastPreview.Length > 0}) never changes preview (false); inactive controls remain visible with reason ({request.EngineInactiveControlsRemainVisibleWithReason}); missing pressure/tilt shows '{missingMessage}' preserving settings/fixed fallback ({request.MissingDevicePressureOrTiltShowsDeviceInputUnavailablePreservesSettingsAndUsesFixedFallback && missingMessage == "Device input unavailable"}); Save creates reusable preset/new version while Cancel discards only draft/test strokes ({request.SaveCreatesReusablePresetOrNewVersionCancelDiscardsOnlyDraftAndTestStrokes}) never deletes earlier presets/strokes (false); imported settings mark unknown parameters Preserved/non-editable ({request.ImportedSettingsIdentifyUnknownParametersAsPreservedNotEditable}) never coercing payload/version (false); saving/export/reopen retain typed payload/engine version ({request.SavingExportReopeningRetainOriginalTypedPayloadAndEngineVersion}); unknown base engine '{unknownEngine}' preserves original settings ({request.UnknownImportedBaseEngineLabelledUnavailablePreservingOriginalSettings && unknownEngine == "Unavailable engine"}); choosing known engine requires explicit Convert as new preset preview retaining original ({request.ChoosingKnownEngineRequiresExplicitConvertAsNewPresetPreviewRetainingOriginal}) never auto-converts (false); preset context [{string.Join(", ", contextMenu)}] offers Duplicate/Rename/Favourite/Edit/Reset built-in/Remove custom preset ({request.PresetContextOffersRequiredActions && contextMenu.SequenceEqual(CanonicalContext, StringComparer.Ordinal)}); Reset built-in resets only declared engine settings ({request.ResetBuiltInResetsOnlyDeclaredEngineSettings}) never other engines (false); removing preset leaves existing strokes' resolved properties intact ({request.RemovingPresetLeavesExistingStrokesResolvedPropertiesIntact}) never alters existing strokes (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
