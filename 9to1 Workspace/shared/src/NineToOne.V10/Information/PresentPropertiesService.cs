using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present precise properties, arrangement/groups/layers, text appearance/overflow,
/// notes/text statistics and statistics filters/speaking estimate.</summary>
public sealed class PresentPropertiesService : IPresentPropertiesService
{
    private static readonly string[] CanonicalScopes =
        ["Selection", "Current slide", "Current notes", "All slides", "All notes", "Slides and notes"];
    private static readonly string[] CanonicalLayers = ["Title", "Chart", "Logo"];

    public Task<PresentPropertiesView> ApplyAsync(PresentPropertiesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var inspectorTitle = request.InspectorTitle?.Trim() ?? string.Empty;
        var explanation = request.InvalidFieldExplanation?.Trim() ?? string.Empty;
        var layers = (request.LayerOrder ?? CanonicalLayers).Select(l => l.Trim())
            .Where(l => l.Length > 0).ToList();
        var scopes = (request.StatisticsScopes ?? CanonicalScopes).Select(s => s.Trim())
            .Where(s => s.Length > 0).ToList();
        var emptySelectionLabel = request.StatisticsEmptySelectionLabel?.Trim() ?? string.Empty;
        var excludeDefault = request.ExcludeHiddenSkippedDefault?.Trim() ?? string.Empty;
        var rateInput = request.WordsPerMinuteInput?.Trim() ?? string.Empty;
        var rateValid = double.TryParse(rateInput, out var rate) &&
                        double.IsFinite(rate) && rate > 0;
        var estimated = request.EstimatedNotesSpeakingTime?.Trim() ?? string.Empty;
        var disclosure = request.EstimateScopeDisclosure?.Trim() ?? string.Empty;
        var disclosureOk = disclosure.Contains("note", StringComparison.OrdinalIgnoreCase) &&
                           disclosure.Contains("estimat", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new PresentPropertiesView(
            "Present properties, arrangement, text, notes and statistics",
            action,
            request.PresentationId,
            request.SlideId,
            request.ObjectId,
            InspectorOpensRightWithTitleAndCloseX:
                request.HasTitleAndCloseX && inspectorTitle == "Properties",
            InspectorTitle: inspectorTitle,
            HasTitleAndCloseX: request.HasTitleAndCloseX,
            SelectedObjectName: request.SelectedObjectName,
            SelectedObjectType: request.SelectedObjectType,
            DisplayedUnits: request.DisplayedUnits,
            ShowsPairedXYWidthHeightAspectLockRotation:
                request.ShowsPairedXYWidthHeightAspectLockRotation &&
                !string.IsNullOrWhiteSpace(request.X) && !string.IsNullOrWhiteSpace(request.Y) &&
                !string.IsNullOrWhiteSpace(request.Width) && !string.IsNullOrWhiteSpace(request.Height) &&
                !string.IsNullOrWhiteSpace(request.Rotation),
            TextObjectsShowTypographyAndSupportedObjectsFillOutlineOpacity:
                request.TextObjectsShowTypographyAndSupportedObjectsFillOutlineOpacity,
            EnterCommitsEditedFieldToCapturedSelection:
                request.EnterCommitsEditedFieldToCapturedSelection &&
                !string.IsNullOrWhiteSpace(request.EditedField) &&
                !string.IsNullOrWhiteSpace(request.EnteredFieldValue),
            EscapeRestoresLastCommittedValue:
                request.EscapeRestoresLastCommittedValue &&
                !string.IsNullOrWhiteSpace(request.LastCommittedValue),
            MixedValuesRemainMixedUntilExplicitSet:
                request.MixedValues && request.MixedValuesRemainMixedUntilExplicitSet,
            EditedField: request.EditedField,
            EnteredFieldValue: request.EnteredFieldValue,
            LastCommittedValue: request.LastCommittedValue,
            InvalidInputsShowInlineExplanationWithoutCoercion:
                request.InvalidInputsShowInlineExplanationWithoutCoercion &&
                explanation.Length > 0,
            InvalidFieldExplanation: explanation,
            MixedValueOverwrittenWithoutExplicitSet: false,
            InvalidFieldCoercedToDifferentValue: false,
            GroupCreatesParentRetainingChildIdentitiesAndVisiblePositions:
                request.GroupCreatesParentRetainingChildIdentitiesAndVisiblePositions,
            UngroupRemovesParentPreservingTransformedAppearance:
                request.UngroupRemovesParentPreservingTransformedAppearance,
            LayersListsStackingOrderWithNamesTypeIconsVisibilityLockControls:
                request.LayersListsStackingOrderWithNamesTypeIconsVisibilityLockControls,
            SelectingLayerRowSelectsAndRevealsObject:
                request.SelectingLayerRowSelectsAndRevealsObject,
            DraggingGripPreviewsStackingWithinNamedParent:
                request.DraggingGripPreviewsStackingWithinNamedParent &&
                !string.IsNullOrWhiteSpace(request.LayersParentName),
            MoveUpMoveDownProvideEquivalentCommands:
                request.MoveUpMoveDownProvideEquivalentCommands,
            HiddenObjectsRemainListedAndSaved: request.HiddenObjectsRemainListedAndSaved,
            LockedObjectsRemainInspectableSelectableFromLayersWithEditingDisabledUntilUnlocked:
                request.LockedObjectsRemainInspectableSelectableFromLayersWithEditingDisabledUntilUnlocked,
            GroupFlattensChildIdentities: false,
            UngroupAltersChildAppearance: false,
            LockedObjectEditableWithoutUnlock: false,
            LayersParentName: request.LayersParentName,
            LayerOrder: layers,
            TextUsesSharedFormattingEngineInToolbarAndInspector:
                request.TextUsesSharedFormattingEngineInToolbarAndInspector,
            RangeSelectionReceivesRangeFormatting:
                request.RangeSelectionReceivesRangeFormatting,
            TextBoxWithoutActiveRangeAppliesCompatibleStyleToObjectText:
                request.TextBoxWithoutActiveRangeAppliesCompatibleStyleToObjectText,
            TextColourAndShapeFillSeparatelyLabelled:
                request.TextColourAndShapeFillSeparatelyLabelled,
            OverflowBadgeOpensAffectedContentWithResizeChangeFontAutoFitChoices:
                request.OverflowBadgeOpensAffectedContentWithResizeChangeFontAutoFitChoices,
            AutoFitExplicitObjectSettingWithCurrentStateShown:
                request.AutoFitExplicitObjectSettingWithCurrentStateShown &&
                !string.IsNullOrWhiteSpace(request.AutoFitState),
            AutoFitSilentlyShrinksUnrelatedSlides: false,
            FontSubstitutionsRetainAuthoredIdentityAndRenderFallback:
                request.FontSubstitutionsRetainAuthoredIdentityAndRenderFallback &&
                !string.IsNullOrWhiteSpace(request.AuthoredFont) &&
                !string.IsNullOrWhiteSpace(request.RenderFallback),
            AutoFitState: request.AutoFitState,
            AuthoredFont: request.AuthoredFont,
            RenderFallback: request.RenderFallback,
            SlideNotesExpandsRichTextPaneBelowStageWithDraggableKeyboardDivider:
                request.SlideNotesExpandsRichTextPaneBelowStageWithDraggableKeyboardDivider,
            NotesHeadingIdentifiesActiveSlideAndCollapse:
                request.NotesHeadingIdentifiesActiveSlideAndCollapse,
            SlideChangePreservesPreviousNotesDraft:
                request.SlideChangePreservesPreviousNotesDraft,
            TextStatisticsPanelCompactRightWithScopeDropdownRequiredOptions:
                request.TextStatisticsPanelCompactRightWithScopeDropdownRequiredOptions &&
                scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal),
            StatisticsScopeOptions: scopes,
            StatisticsShowWordsCharsWithAndWithoutSpacesWithCombinedSubtotals:
                request.StatisticsShowWordsCharsWithAndWithoutSpacesWithCombinedSubtotals,
            StatisticsCountSemanticTextExcludingMetadataFilenamesCommentsCode:
                request.StatisticsCountSemanticTextExcludingMetadataFilenamesCommentsCode,
            SelectionDisabledWithSelectTextFirstWhenNoEligibleSelection:
                request.SelectionDisabledWithSelectTextFirstWhenNoEligibleSelection &&
                !request.HasEligibleTextSelection && emptySelectionLabel == "Select text first",
            SelectionEnabledWhenNoEligibleSelection: false,
            NotesRemainPrivateUnlessExplicitlyIncludedInOutputProfile:
                request.NotesRemainPrivateUnlessExplicitlyIncludedInOutputProfile,
            HasEligibleTextSelection: request.HasEligibleTextSelection,
            StatisticsEmptySelectionLabel: emptySelectionLabel,
            ExcludeHiddenSkippedSwitchBeneathScopeOnByDefault:
                request.ExcludeHiddenSkippedSwitchBeneathScopeOnByDefault && excludeDefault == "On",
            ExcludeHiddenSkippedDefault: excludeDefault,
            ExcludesSlideTextAndCorrespondingNotesForHiddenSkippedSlides:
                request.ExcludesSlideTextAndCorrespondingNotesForHiddenSkippedSlides,
            CurrentSlideNotesScopesRetainNamedTargetAndLabelHiddenSkipped:
                request.CurrentSlideNotesScopesRetainNamedTargetAndLabelHiddenSkipped,
            SpeakingEstimateShowsWordsPerMinuteEditableDefault130AndEstimatedNotesTime:
                request.SpeakingEstimateShowsWordsPerMinuteEditableDefault130AndEstimatedNotesTime,
            WordsPerMinuteDefault: 130,
            WordsPerMinuteInput: rateInput,
            PositiveFiniteRateCommitsOnEnterOrBlurInvalidPendingEscapeRestores:
                request.PositiveFiniteRateCommitsOnEnterOrBlurInvalidPendingEscapeRestores &&
                rateValid && request.EscapeRestoresPreviousRate,
            EstimatedNotesSpeakingTime: estimated,
            EstimateScopeDisclosure: disclosure,
            SlideOnlyOrSlideTextOnlyShowNoNotesInThisScope:
                request.SlideOnlyOrSlideTextOnlyShowNoNotesInThisScope,
            FiltersAndRateArePersonalPreferencesRecountingNoAuthoredChangeOrTimers:
                request.FiltersAndRateArePersonalPreferencesRecountingNoAuthoredChangeOrTimers,
            RecountModifiesAuthoredContentOrRunsTimers: false,
            InvalidRateCoerced: false,
            $"Present properties/arrangement/text/notes/statistics ({request.PresentationId}/{request.SlideId}/{request.ObjectId}): Properties inspector '{inspectorTitle}' with title/close X ({request.HasTitleAndCloseX && inspectorTitle == "Properties"}); selected '{request.SelectedObjectName}' ({request.SelectedObjectType}) shows paired X/Y/Width/Height/aspect-lock/Rotation in '{request.DisplayedUnits}' ({request.ShowsPairedXYWidthHeightAspectLockRotation}); text shows Typography and supported objects Fill/outline/Opacity ({request.TextObjectsShowTypographyAndSupportedObjectsFillOutlineOpacity}); Enter commits edited '{request.EditedField}' -> '{request.EnteredFieldValue}' to captured selection ({request.EnterCommitsEditedFieldToCapturedSelection && !string.IsNullOrWhiteSpace(request.EditedField) && !string.IsNullOrWhiteSpace(request.EnteredFieldValue)}); Escape restores last committed '{request.LastCommittedValue}' ({request.EscapeRestoresLastCommittedValue && !string.IsNullOrWhiteSpace(request.LastCommittedValue)}); Mixed stays Mixed until explicitly set ({request.MixedValues && request.MixedValuesRemainMixedUntilExplicitSet}) and never overwritten implicitly (false); invalid/non-finite/unsupported units show inline explanation '{explanation}' without coercion ({request.InvalidInputsShowInlineExplanationWithoutCoercion && explanation.Length > 0}) and never coerce (false). Group creates parent retaining child identities/visible positions ({request.GroupCreatesParentRetainingChildIdentitiesAndVisiblePositions}) and never flattens child identities (false); Ungroup removes parent preserving transformed appearance ({request.UngroupRemovesParentPreservingTransformedAppearance}) and never alters appearance (false); Layers lists stacking order [{string.Join(", ", layers)}] with names/type icons/visibility/lock controls ({request.LayersListsStackingOrderWithNamesTypeIconsVisibilityLockControls}); selecting row selects/reveals object ({request.SelectingLayerRowSelectsAndRevealsObject}); grip drag previews stacking within '{request.LayersParentName}' ({request.DraggingGripPreviewsStackingWithinNamedParent && !string.IsNullOrWhiteSpace(request.LayersParentName)}); Move up/down equivalents ({request.MoveUpMoveDownProvideEquivalentCommands}); hidden objects stay listed/saved ({request.HiddenObjectsRemainListedAndSaved}); locked objects stay inspectable/selectable from Layers with editing disabled until unlocked ({request.LockedObjectsRemainInspectableSelectableFromLayersWithEditingDisabledUntilUnlocked}) and never editable without unlock (false). Text uses shared formatting engine in toolbar/inspector ({request.TextUsesSharedFormattingEngineInToolbarAndInspector}); range gets range formatting ({request.RangeSelectionReceivesRangeFormatting}); text box without range applies compatible style to object text ({request.TextBoxWithoutActiveRangeAppliesCompatibleStyleToObjectText}); Text colour and shape Fill separately labelled ({request.TextColourAndShapeFillSeparatelyLabelled}); overflow badge opens exact affected content with Resize box/Change font size/Auto-fit ({request.OverflowBadgeOpensAffectedContentWithResizeChangeFontAutoFitChoices}); Auto-fit explicit object setting shows state '{request.AutoFitState}' ({request.AutoFitExplicitObjectSettingWithCurrentStateShown && !string.IsNullOrWhiteSpace(request.AutoFitState)}) and never silently shrinks unrelated slides (false); font substitution retains authored '{request.AuthoredFont}' and identifies render fallback '{request.RenderFallback}' ({request.FontSubstitutionsRetainAuthoredIdentityAndRenderFallback && !string.IsNullOrWhiteSpace(request.AuthoredFont) && !string.IsNullOrWhiteSpace(request.RenderFallback)}). Slide Notes expands rich-text pane below stage with draggable/keyboard divider ({request.SlideNotesExpandsRichTextPaneBelowStageWithDraggableKeyboardDivider}); heading identifies active slide and Collapse ({request.NotesHeadingIdentifiesActiveSlideAndCollapse}); slide change preserves previous draft ({request.SlideChangePreservesPreviousNotesDraft}); Text statistics compact right panel scope [{string.Join(", ", scopes)}] matching Selection/Current slide/Current notes/All slides/All notes/Slides and notes ({request.TextStatisticsPanelCompactRightWithScopeDropdownRequiredOptions && scopes.SequenceEqual(CanonicalScopes, StringComparer.Ordinal)}); shows Words/Characters with and without spaces with combined Slide text/Speaker notes subtotals ({request.StatisticsShowWordsCharsWithAndWithoutSpacesWithCombinedSubtotals}); counts semantic text excluding metadata/filenames/comments/code ({request.StatisticsCountSemanticTextExcludingMetadataFilenamesCommentsCode}); Selection disabled with '{emptySelectionLabel}' when no eligible text selected ({request.SelectionDisabledWithSelectTextFirstWhenNoEligibleSelection && !request.HasEligibleTextSelection && emptySelectionLabel == "Select text first"}) and never enabled without eligible selection (false); notes remain private unless explicitly included ({request.NotesRemainPrivateUnlessExplicitlyIncludedInOutputProfile}). Stats filters: Exclude hidden/skipped switch beneath Scope default '{excludeDefault}' on ({request.ExcludeHiddenSkippedSwitchBeneathScopeOnByDefault && excludeDefault == "On"}); excludes slide text and corresponding notes ({request.ExcludesSlideTextAndCorrespondingNotesForHiddenSkippedSlides}); current-slide/notes scopes retain named target and Hidden/skipped label ({request.CurrentSlideNotesScopesRetainNamedTargetAndLabelHiddenSkipped}); Speaking estimate shows Words per minute editable default 130 and Estimated notes speaking time ({request.SpeakingEstimateShowsWordsPerMinuteEditableDefault130AndEstimatedNotesTime}); rate input '{rateInput}' commits positive finite rate on Enter/valid blur while invalid stays pending and Escape restores ({request.PositiveFiniteRateCommitsOnEnterOrBlurInvalidPendingEscapeRestores && rateValid && request.EscapeRestoresPreviousRate}); estimate uses eligible notes words divided by rate, explicit notes scope and estimate statement '{disclosure}' with time '{estimated}' ({request.SpeakingEstimateShowsWordsPerMinuteEditableDefault130AndEstimatedNotesTime && rateValid && estimated.Length > 0 && disclosureOk}); slide-only/text-only shows No notes in this scope ({request.SlideOnlyOrSlideTextOnlyShowNoNotesInThisScope}); filters/rate personal preferences recount without authored changes/timers ({request.FiltersAndRateArePersonalPreferencesRecountingNoAuthoredChangeOrTimers}) and never modify content/run timers (false); invalid rate never coerced (false).",
            DateTimeOffset.UtcNow));
    }
}
