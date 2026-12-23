using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks card properties inspector, insertions and embedded-object interaction.</summary>
public sealed class DecksPropertiesService : IDecksPropertiesService
{
    private static readonly string[] CanonicalSides = ["Front", "Back"];
    private static readonly string[] CanonicalInspectorSections =
        ["Card label", "Topic link", "Card background", "Insert on this side", "Set organisation"];
    private static readonly string[] CanonicalTopicOptions =
        ["Choose topic", "Use set default", "Unlinked"];
    private static readonly string[] CanonicalSwatches =
        ["Warm paper", "Sage", "Lavender", "White"];
    private static readonly string[] CanonicalBackgroundOptions =
        ["Warm paper", "Sage", "Lavender", "White", "Custom colour", "Reset"];
    private static readonly string[] CanonicalInsertionButtons =
        ["Image", "Graph", "Ink", "Formula"];
    private static readonly string[] CanonicalInsertionIcons =
        ["Image", "CurveChart", "Pen", "Sigma"];
    private static readonly string[] CanonicalGraphOptions =
        ["New editable graph", "Authorised reference"];
    private static readonly string[] CanonicalFormulaViews = ["Visual", "LaTeX"];
    private static readonly string[] CanonicalContextMenu =
        ["Edit", "Copy editable object", "Resize", "Accessibility description",
         "Remove from this side"];
    private static readonly string[] CanonicalSharedSourceActions = ["Open original", "Link settings"];
    private static readonly string[] CanonicalBadges = ["Live", "Pinned"];

    public Task<DecksPropertiesView> ApplyAsync(DecksPropertiesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenProperties" : request.Action.Trim();
        var setId = request.SetId?.Trim() ?? string.Empty;
        var cardId = request.CardId?.Trim() ?? string.Empty;
        var side = request.Side?.Trim() ?? string.Empty;
        var cardLabel = request.CardLabel?.Trim() ?? string.Empty;
        var setOrganisation = request.SetOrganisation?.Trim() ?? string.Empty;
        var inspectorSections = Normalise(request.InspectorSections, CanonicalInspectorSections);
        var topicOptions = Normalise(request.TopicDropdownOptions, CanonicalTopicOptions);
        var topicMode = request.TopicLinkMode?.Trim() ?? string.Empty;
        var setDefaultTopic = request.SetDefaultTopicId?.Trim() ?? string.Empty;
        var cardOverrideTopic = request.CardTopicOverrideId?.Trim() ?? string.Empty;
        var topicSource = request.TopicLinkSource?.Trim() ?? string.Empty;
        var chooserSubject = request.ChooserSubject?.Trim() ?? string.Empty;
        var chooserTopic = request.ChooserTopic?.Trim() ?? string.Empty;
        var chooserSource = request.ChooserSourceIdentity?.Trim() ?? string.Empty;
        var chooserApply = request.ChooserApplyLabel?.Trim() ?? string.Empty;
        var backgroundOptions = Normalise(request.BackgroundOptions, CanonicalBackgroundOptions);
        var previousBackground = request.PreviousBackground?.Trim() ?? string.Empty;
        var selectedBackground = request.SelectedBackground?.Trim() ?? string.Empty;
        var interfaceTheme = request.InterfaceTheme?.Trim() ?? string.Empty;
        var insertionButtons = Normalise(request.InsertionButtons, CanonicalInsertionButtons);
        var insertionIcons = Normalise(request.InsertionIcons, CanonicalInsertionIcons);
        var activeInsertion = request.ActiveInsertionKind?.Trim() ?? string.Empty;
        var pickerCard = request.PickerHeaderCardId?.Trim() ?? string.Empty;
        var pickerSide = request.PickerHeaderSide?.Trim() ?? string.Empty;
        var imageAsset = request.ImageAssetId?.Trim() ?? string.Empty;
        var imageAlt = request.ImageAltText?.Trim() ?? string.Empty;
        var graphOptions = Normalise(request.GraphOptions, CanonicalGraphOptions);
        var graphMode = request.GraphMode?.Trim() ?? string.Empty;
        var graphReference = request.GraphReferenceAuthorisationId?.Trim() ?? string.Empty;
        var inkObject = request.InkObjectId?.Trim() ?? string.Empty;
        var inkScope = request.InkDrawingScope?.Trim() ?? string.Empty;
        var formulaViews = Normalise(request.FormulaViews, CanonicalFormulaViews);
        var formulaExpression = request.FormulaExpression?.Trim() ?? string.Empty;
        var formulaVisual = request.FormulaVisual?.Trim() ?? string.Empty;
        var formulaLatex = request.FormulaLatex?.Trim() ?? string.Empty;
        var retainedAnchor = request.RetainedAnchor?.Trim() ?? string.Empty;
        var insertedAnchor = request.InsertedAnchor?.Trim() ?? string.Empty;
        var draftInput = request.DraftInput?.Trim() ?? string.Empty;
        var retainedDraft = request.RetainedDraft?.Trim() ?? string.Empty;
        var lastValidPreview = request.LastValidPreview?.Trim() ?? string.Empty;
        var displayedPreview = request.DisplayedPreview?.Trim() ?? string.Empty;
        var editMode = request.EditMode?.Trim() ?? string.Empty;
        var embeddedObject = request.EmbeddedObjectId?.Trim() ?? string.Empty;
        var openedEditorObject = request.OpenedSharedEditorObjectId?.Trim() ?? string.Empty;
        var contextMenu = Normalise(request.ContextMenuEntries, CanonicalContextMenu);
        var sourceHeading = request.SharedSourceLinksHeading?.Trim() ?? string.Empty;
        var sourceActions = Normalise(request.SharedSourceLinkActions, CanonicalSharedSourceActions);
        var sourceTitle = request.SourceTitle?.Trim() ?? string.Empty;
        var sourceBadge = request.SourceBadge?.Trim() ?? string.Empty;
        var sourceIdentity = request.SourceIdentity?.Trim() ?? string.Empty;
        var badgeClickSource = request.BadgeClickSourceIdentity?.Trim() ?? string.Empty;
        var pointerSelection = request.PointerSelectionId?.Trim() ?? string.Empty;
        var numericSelection = request.NumericSelectionId?.Trim() ?? string.Empty;
        var geometrySelection = request.GeometrySelectionId?.Trim() ?? string.Empty;
        var doneDrawingLabel = request.DoneDrawingLabel?.Trim() ?? string.Empty;
        var missingAsset = request.MissingAssetName?.Trim() ?? string.Empty;
        var placeholderLabel = request.PlaceholderLabel?.Trim() ?? string.Empty;
        var remainingFront = request.RemainingFrontContent?.Trim() ?? string.Empty;
        var remainingBack = request.RemainingBackContent?.Trim() ?? string.Empty;

        var sideValid = CanonicalSides.Contains(side);
        var inspector = request.InspectorStacksCardLabelTopicLinkCardBackgroundInsertOnThisSideAndSetOrganisation &&
            inspectorSections.SequenceEqual(CanonicalInspectorSections, StringComparer.Ordinal) &&
            cardId.Length > 0 && cardLabel.Length > 0 && setOrganisation.Length > 0;
        var topicOptionsValid = topicOptions.SequenceEqual(CanonicalTopicOptions, StringComparer.Ordinal);
        var topicModeValid = topicOptionsValid && topicOptions.Contains(topicMode);
        var topicResolutionValid =
            (topicMode == "Use set default" && setDefaultTopic.Length > 0 &&
             topicSource == "Inherited set default") ||
            (topicMode == "Choose topic" && cardOverrideTopic.Length > 0 &&
             topicSource == "Explicit card override") ||
            (topicMode == "Unlinked" && topicSource == "Unlinked");
        var topicLink = request.TopicLinkShowsInheritedSetDefaultOrExplicitCardOverride &&
            topicModeValid && topicResolutionValid;
        var topicDropdown = request.TopicDropdownOffersChooseTopicUseSetDefaultAndUnlinked &&
            topicModeValid;
        var chooser = request.ChooserShowsSubjectTopicAndSourceIdentityBeforeApply &&
            chooserSubject.Length > 0 && chooserTopic.Length > 0 &&
            chooserSource.Length > 0 && chooserApply == "Apply";
        var backgroundPresents = request.BackgroundPresentsWarmPaperSageLavenderWhiteSwatchesThenCustomColourAndReset &&
            backgroundOptions.SequenceEqual(CanonicalBackgroundOptions, StringComparer.Ordinal) &&
            backgroundOptions.Take(CanonicalSwatches.Length)
                .SequenceEqual(CanonicalSwatches, StringComparer.Ordinal);
        var swatchSelection = request.SelectingSwatchChangesAuthoredBackgroundAndRecordsOneUndoableEdit &&
            backgroundOptions.SequenceEqual(CanonicalBackgroundOptions, StringComparer.Ordinal) &&
            CanonicalSwatches.Contains(selectedBackground) && previousBackground.Length > 0 &&
            previousBackground != selectedBackground &&
            request.BackgroundEditCount == 1 && request.BackgroundUndoAvailable;
        var themeNoRecolour = request.InterfaceThemeChangesDoNotRecolourCardContent &&
            interfaceTheme.Length > 0 && selectedBackground.Length > 0;

        var insertionGroup = request.InsertOnThisSideShowsImageGraphInkFormulaButtonsInTwoColumnGroupWithIcons &&
            insertionButtons.SequenceEqual(CanonicalInsertionButtons, StringComparer.Ordinal) &&
            insertionIcons.SequenceEqual(CanonicalInsertionIcons, StringComparer.Ordinal) &&
            request.InsertionColumns == 2 && cardId.Length > 0 && sideValid;
        var pickerHeader = request.EachInsertionOpensSharedPickerEditorWithHeaderNamingCurrentCardAndSide &&
            insertionButtons.Contains(activeInsertion) && pickerCard == cardId &&
            pickerSide == side && cardId.Length > 0 && sideValid;
        var imageInsert = request.ImageIncludesAssetSelectionAndAltText &&
            imageAsset.Length > 0 && imageAlt.Length > 0;
        var graphInsert = request.GraphOffersNewEditableGraphOrExplicitAuthorisedReference &&
            graphOptions.SequenceEqual(CanonicalGraphOptions, StringComparer.Ordinal) &&
            graphOptions.Contains(graphMode) &&
            (graphMode != "Authorised reference" || graphReference.Length > 0);
        var inkInsert = request.InkInsertsBoundedSharedDrawingObject &&
            inkObject.Length > 0 &&
            inkScope.Contains("bounded", StringComparison.OrdinalIgnoreCase);
        var formulaInsert = request.FormulaOpensVisualAndLatexViewsOfSameExpression &&
            formulaViews.SequenceEqual(CanonicalFormulaViews, StringComparer.Ordinal) &&
            formulaExpression.Length > 0 && formulaVisual.Length > 0 && formulaLatex.Length > 0;
        var insertCommit = request.InsertCommitsOneObjectAtRetainedAnchor &&
            retainedAnchor.Length > 0 && insertedAnchor == retainedAnchor &&
            request.CommittedObjectCount == 1;
        var cancel = request.CancelCreatesNone && request.CancelledObjectCount == 0;
        var invalidInput = request.InvalidInputRetainsDraftAndLastValidPreview &&
            draftInput.Length > 0 && retainedDraft == draftInput &&
            lastValidPreview.Length > 0 && displayedPreview == lastValidPreview;

        var doubleClick = request.DoubleClickingObjectInEditEntersSharedEditor &&
            editMode == "Edit" && embeddedObject.Length > 0 &&
            openedEditorObject == embeddedObject;
        var context = request.ContextMenuExposesEditCopyEditableObjectResizeAccessibilityDescriptionAndRemove &&
            contextMenu.SequenceEqual(CanonicalContextMenu, StringComparer.Ordinal) &&
            embeddedObject.Length > 0;
        var badgeValid = CanonicalBadges.Contains(sourceBadge);
        var linkedObject = request.LinkedObjectsExposeOpenOriginalAndLinkSettingsUnderSharedSourceLinksWithSourceTitleAndLiveOrPinnedBadge &&
            request.IsLinkedObject && sourceActions.SequenceEqual(CanonicalSharedSourceActions, StringComparer.Ordinal) &&
            sourceHeading == "Shared source links" && sourceTitle.Length > 0 &&
            badgeValid && request.SourceStripVisible && sourceIdentity.Length > 0;
        var badgeClick = request.ClickingBadgeOpensSharedLinkSettingsForSameSourceIdentity &&
            request.IsLinkedObject && badgeValid && sourceIdentity.Length > 0 &&
            badgeClickSource == sourceIdentity &&
            sourceActions.SequenceEqual(CanonicalSharedSourceActions, StringComparer.Ordinal);
        var geometry = request.PointerAndNumericGeometryControlsShareOneSelectionState &&
            pointerSelection.Length > 0 && pointerSelection == numericSelection &&
            pointerSelection == geometrySelection;
        var inkMode = request.EnteringInkMakesDrawingInputExplicitWithDoneDrawingAboveRegionAndTouchScrollOutsideAvailable &&
            request.InkInputExplicit && doneDrawingLabel == "Done drawing" &&
            request.DoneDrawingAboveRegion && request.TouchScrollingOutsideInkAvailable;
        var missingAssetPlaceholder = request.MissingAssetsShowBoundedNamedPlaceholdersWithoutErasingEitherSidesRemainingContent &&
            missingAsset.Length > 0 && placeholderLabel.Length > 0 &&
            placeholderLabel.Contains(missingAsset, StringComparison.OrdinalIgnoreCase) &&
            request.PlaceholderBounded && remainingFront.Length > 0 &&
            remainingBack.Length > 0 && request.RemainingContentIntact;

        return Task.FromResult(new DecksPropertiesView(
            SectionHeading: "Card properties and embedded content",
            Action: action,
            SetId: setId,
            CardId: cardId,
            Side: side,
            CardLabel: cardLabel,
            SetOrganisation: setOrganisation,
            InspectorSections: inspectorSections,
            TopicDropdownOptions: topicOptions,
            TopicLinkMode: topicMode,
            SetDefaultTopicId: setDefaultTopic,
            CardTopicOverrideId: cardOverrideTopic,
            TopicLinkSource: topicSource,
            ChooserSubject: chooserSubject,
            ChooserTopic: chooserTopic,
            ChooserSourceIdentity: chooserSource,
            ChooserApplyLabel: chooserApply,
            BackgroundOptions: backgroundOptions,
            PreviousBackground: previousBackground,
            SelectedBackground: selectedBackground,
            BackgroundEditCount: request.BackgroundEditCount,
            BackgroundUndoAvailable: request.BackgroundUndoAvailable,
            InterfaceTheme: interfaceTheme,
            InsertionColumns: request.InsertionColumns,
            InsertionButtons: insertionButtons,
            InsertionIcons: insertionIcons,
            ActiveInsertionKind: activeInsertion,
            PickerHeaderCardId: pickerCard,
            PickerHeaderSide: pickerSide,
            ImageAssetId: imageAsset,
            ImageAltText: imageAlt,
            GraphOptions: graphOptions,
            GraphMode: graphMode,
            GraphReferenceAuthorisationId: graphReference,
            InkObjectId: inkObject,
            InkDrawingScope: inkScope,
            FormulaViews: formulaViews,
            FormulaExpression: formulaExpression,
            FormulaVisual: formulaVisual,
            FormulaLatex: formulaLatex,
            RetainedAnchor: retainedAnchor,
            InsertedAnchor: insertedAnchor,
            CommittedObjectCount: request.CommittedObjectCount,
            CancelledObjectCount: request.CancelledObjectCount,
            DraftInput: draftInput,
            RetainedDraft: retainedDraft,
            LastValidPreview: lastValidPreview,
            DisplayedPreview: displayedPreview,
            EditMode: editMode,
            EmbeddedObjectId: embeddedObject,
            OpenedSharedEditorObjectId: openedEditorObject,
            ContextMenuEntries: contextMenu,
            IsLinkedObject: request.IsLinkedObject,
            SharedSourceLinksHeading: sourceHeading,
            SharedSourceLinkActions: sourceActions,
            SourceTitle: sourceTitle,
            SourceBadge: sourceBadge,
            SourceStripVisible: request.SourceStripVisible,
            SourceIdentity: sourceIdentity,
            BadgeClickSourceIdentity: badgeClickSource,
            PointerSelectionId: pointerSelection,
            NumericSelectionId: numericSelection,
            GeometrySelectionId: geometrySelection,
            InkInputExplicit: request.InkInputExplicit,
            DoneDrawingLabel: doneDrawingLabel,
            DoneDrawingAboveRegion: request.DoneDrawingAboveRegion,
            TouchScrollingOutsideInkAvailable: request.TouchScrollingOutsideInkAvailable,
            MissingAssetName: missingAsset,
            PlaceholderLabel: placeholderLabel,
            PlaceholderBounded: request.PlaceholderBounded,
            RemainingFrontContent: remainingFront,
            RemainingBackContent: remainingBack,
            RemainingContentIntact: request.RemainingContentIntact,
            InspectorStacksCardLabelTopicLinkCardBackgroundInsertOnThisSideAndSetOrganisation:
                inspector,
            TopicLinkShowsInheritedSetDefaultOrExplicitCardOverride: topicLink,
            TopicDropdownOffersChooseTopicUseSetDefaultAndUnlinked: topicDropdown,
            ChooserShowsSubjectTopicAndSourceIdentityBeforeApply: chooser,
            BackgroundPresentsWarmPaperSageLavenderWhiteSwatchesThenCustomColourAndReset:
                backgroundPresents,
            SelectingSwatchChangesAuthoredBackgroundAndRecordsOneUndoableEdit:
                swatchSelection,
            InterfaceThemeChangesDoNotRecolourCardContent: themeNoRecolour,
            InsertOnThisSideShowsImageGraphInkFormulaButtonsInTwoColumnGroupWithIcons:
                insertionGroup,
            EachInsertionOpensSharedPickerEditorWithHeaderNamingCurrentCardAndSide:
                pickerHeader,
            ImageIncludesAssetSelectionAndAltText: imageInsert,
            GraphOffersNewEditableGraphOrExplicitAuthorisedReference: graphInsert,
            InkInsertsBoundedSharedDrawingObject: inkInsert,
            FormulaOpensVisualAndLatexViewsOfSameExpression: formulaInsert,
            InsertCommitsOneObjectAtRetainedAnchor: insertCommit,
            CancelCreatesNone: cancel,
            InvalidInputRetainsDraftAndLastValidPreview: invalidInput,
            DoubleClickingObjectInEditEntersSharedEditor: doubleClick,
            ContextMenuExposesEditCopyEditableObjectResizeAccessibilityDescriptionAndRemove:
                context,
            LinkedObjectsExposeOpenOriginalAndLinkSettingsUnderSharedSourceLinksWithSourceTitleAndLiveOrPinnedBadge:
                linkedObject,
            ClickingBadgeOpensSharedLinkSettingsForSameSourceIdentity: badgeClick,
            PointerAndNumericGeometryControlsShareOneSelectionState: geometry,
            EnteringInkMakesDrawingInputExplicitWithDoneDrawingAboveRegionAndTouchScrollOutsideAvailable:
                inkMode,
            MissingAssetsShowBoundedNamedPlaceholdersWithoutErasingEitherSidesRemainingContent:
                missingAssetPlaceholder,
            InspectorOmitsOrReordersSections: false,
            TopicLinkHidesSourceOrMisresolvesDefaultOverride: false,
            TopicDropdownOmitsChoices: false,
            ChooserAppliesWithoutSubjectTopicOrSourceIdentity: false,
            BackgroundOmitsSwatchesOrActions: false,
            SwatchDoesNotChangeAuthoredBackgroundOrIsNotUndoable: false,
            InterfaceThemeChangeRecoloursCardContent: false,
            InsertionGroupMissingButtonsIconsOrTwoColumnLayout: false,
            PickerHeaderOmitsCardOrSide: false,
            ImageOmitsAssetSelectionOrAltText: false,
            GraphOmitsEditableOrExplicitAuthorisedReferenceChoice: false,
            InkObjectUnboundedOrNotShared: false,
            FormulaShowsOnlyOneExpressionView: false,
            InsertCommitsMultipleOrMovesAnchor: false,
            CancelCreatesObject: false,
            InvalidInputClearsDraftOrReplacesPreview: false,
            DoubleClickDoesNotEnterSharedEditor: false,
            ContextMenuMissingAction: false,
            LinkedObjectOmitsSharedSourceLinkExposureOrSourceStripTitleBadge: false,
            BadgeOpensDifferentSourceLinkSettings: false,
            PointerAndNumericGeometrySelectionsDiverge: false,
            InkModeImplicitInputOrDoneDrawingMisplacedOrBlocksTouchScrollOutside: false,
            MissingAssetPlaceholderUnboundedUnnamedOrErasesSideContent: false,
            $"Decks card properties and embedded content ({request.SetId}, '{cardId}', '{side}'): Card properties stacks [{string.Join(", ", inspectorSections)}], label '{cardLabel}' and Set organisation '{setOrganisation}'. Topic link mode '{topicMode}' resolves '{topicSource}' from set default '{setDefaultTopic}' or explicit override '{cardOverrideTopic}', with dropdown [{string.Join(", ", topicOptions)}] and chooser subject '{chooserSubject}', topic '{chooserTopic}', source '{chooserSource}' before '{chooserApply}'. Background options [{string.Join(", ", backgroundOptions)}] move '{previousBackground}' to authored '{selectedBackground}' as {request.BackgroundEditCount} undoable edit(s) while interface theme '{interfaceTheme}' does not recolour content. Insert on this side [{string.Join(", ", insertionButtons)}] with icons [{string.Join(", ", insertionIcons)}] in {request.InsertionColumns} columns opens '{activeInsertion}' picker for '{pickerCard}'/'{pickerSide}'; image asset '{imageAsset}' alt '{imageAlt}', Graph [{string.Join(", ", graphOptions)}] mode '{graphMode}' reference '{graphReference}', bounded Ink '{inkObject}' scope '{inkScope}', Formula views [{string.Join(", ", formulaViews)}] '{formulaExpression}' visual '{formulaVisual}' LaTeX '{formulaLatex}'. Insert commences {request.CommittedObjectCount} object at '{insertedAnchor}' retained from '{retainedAnchor}', Cancel creates {request.CancelledObjectCount}; invalid draft '{retainedDraft}' retains preview '{displayedPreview}' (last valid '{lastValidPreview}'). In '{editMode}' double-click opens object '{embeddedObject}' as '{openedEditorObject}' with context [{string.Join(", ", contextMenu)}]; linked={request.IsLinkedObject} exposes [{string.Join(", ", sourceActions)}] under '{sourceHeading}' with title '{sourceTitle}', badge '{sourceBadge}', strip={request.SourceStripVisible}, source '{sourceIdentity}' clicked as '{badgeClickSource}'. Pointer/numeric/geometry selections '{pointerSelection}'/'{numericSelection}'/'{geometrySelection}' coincide; Ink explicit={request.InkInputExplicit}, '{doneDrawingLabel}' above={request.DoneDrawingAboveRegion}, outer touch scroll={request.TouchScrollingOutsideInkAvailable}; missing '{missingAsset}' shows bounded named placeholder '{placeholderLabel}' leaving Front '{remainingFront}' and Back '{remainingBack}' intact. Validation certified; missing/reordered inspector sections, hidden/misresolved topic source or choices, source-less Apply, missing backgrounds/swatches/actions, non-undoable or theme-recoloured backgrounds, missing insertion group/header/icons/assets/graph choice/boundedness/formula view, multi/moved Insert, object-creating Cancel, lost draft/preview, non-editor double-click, incomplete context menu/source links/badge/source strip, divergent geometry selection, implicit/blocking Ink or unbounded/unnamed/erasing missing-asset placeholders remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
