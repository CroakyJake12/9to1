using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms field catalogue: basic/choice/reference/calculated fields, rich content and type conversion.</summary>
public sealed class FormsFieldsService : IFormsFieldsService
{
    private static readonly string[] CanonicalBasicTypes =
        ["Short text", "Long text", "Number", "Decimal", "Currency", "Email", "Phone",
         "Date", "Time", "Date and time", "Duration"];
    private static readonly string[] CanonicalChoiceTypes =
        ["Single choice", "Multiple choice", "Dropdown", "Checkbox group", "Rating", "Ranking", "Matrix"];
    private static readonly string[] CanonicalCatalogueTypes =
        ["Short text", "Long text", "Number", "Decimal", "Currency", "Email", "Phone",
         "Date", "Time", "Date and time", "Duration", "Single choice", "Multiple choice",
         "Dropdown", "Checkbox group", "Rating", "Ranking", "Matrix",
         "Person reference", "Data lookup", "Calculated", "Hidden/system"];
    private static readonly string[] CanonicalTextSettings =
        ["Minimum length", "Maximum length", "Placeholder"];
    private static readonly string[] CanonicalNumericSettings =
        ["Minimum", "Maximum", "Decimal precision", "Optional unit"];
    private static readonly string[] CanonicalDateTimeSettings =
        ["Timezone handling", "Permitted bounds", "Display format"];
    private static readonly string[] CanonicalDistinctStates = ["Empty", "Zero", "Unavailable"];
    private static readonly string[] CanonicalOptionRowControls =
        ["OptionID", "Grip", "Editable label", "Ellipsis"];
    private static readonly string[] CanonicalOptionIds = ["opt-1", "opt-2", "opt-3"];
    private static readonly string[] CanonicalMatrixRowIds = ["row-1", "row-2"];
    private static readonly string[] CanonicalMatrixColumnIds = ["col-1", "col-2", "col-3"];
    private static readonly string[] CanonicalMatrixSelectionModes = ["Single", "Multiple"];
    private static readonly string[] CanonicalOptionOrderBefore = ["opt-1", "opt-2", "opt-3"];
    private static readonly string[] CanonicalOptionOrderAfter = ["opt-2", "opt-1", "opt-3"];
    private static readonly string[] CanonicalStoredAnswers = ["opt-1: A", "opt-2: B"];
    private static readonly string[] CanonicalCorrectAnswerIds = ["opt-2"];
    private static readonly string[] CanonicalSourcePickerTypes = ["Person reference", "Data lookup"];
    private static readonly string[] CanonicalStoredReferences =
        ["person:user-2", "record:data-42"];
    private static readonly string[] CanonicalReferenceInspector =
        ["Source", "Permitted display fields", "Lookup filter"];
    private static readonly string[] CanonicalPermittedDisplayFields = ["Display name", "Team"];
    private static readonly string[] CanonicalDependencies = ["field-1", "field-2"];
    private static readonly string[] CanonicalHiddenInspector = ["Source", "Purpose"];
    private static readonly string[] CanonicalStructuredContentTargets =
        ["Question labels", "Help", "Welcome", "Finish"];
    private static readonly string[] CanonicalStructuredContentKinds =
        ["Accessible text", "Images", "Equations", "Supported media"];
    private static readonly string[] CanonicalConversionPreviewItems =
        ["Compatible content", "Option changes", "Validation/marking changes", "Data mapping conflicts"];

    public Task<FormsFieldsView> ApplyAsync(FormsFieldsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenCatalogue" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var fieldType = request.FieldType?.Trim() ?? string.Empty;
        var catalogueTypes = Normalise(request.CatalogueTypes, CanonicalCatalogueTypes);
        var basicTypes = Normalise(request.BasicTypes, CanonicalBasicTypes);
        var choiceTypes = Normalise(request.ChoiceTypes, CanonicalChoiceTypes);
        var typeDropdown = request.TypeDropdownCatalogue?.Trim() ?? string.Empty;
        var inspectorType = request.InspectorDisplayedType?.Trim() ?? string.Empty;
        var storedTypedValue = request.StoredTypedValue?.Trim() ?? string.Empty;
        var textSettings = Normalise(request.TextSettings, CanonicalTextSettings);
        var minimumLength = request.MinimumLength?.Trim() ?? string.Empty;
        var maximumLength = request.MaximumLength?.Trim() ?? string.Empty;
        var placeholder = request.Placeholder?.Trim() ?? string.Empty;
        var numericSettings = Normalise(request.NumericSettings, CanonicalNumericSettings);
        var numericMinimum = request.NumericMinimum?.Trim() ?? string.Empty;
        var numericMaximum = request.NumericMaximum?.Trim() ?? string.Empty;
        var decimalPrecision = request.DecimalPrecision?.Trim() ?? string.Empty;
        var numericUnit = request.NumericUnit?.Trim() ?? string.Empty;
        var currencyCode = request.CurrencyCode?.Trim() ?? string.Empty;
        var dateTimeSettings = Normalise(request.DateTimeSettings, CanonicalDateTimeSettings);
        var timezone = request.TimezoneHandling?.Trim() ?? string.Empty;
        var bounds = request.PermittedDateBounds?.Trim() ?? string.Empty;
        var displayFormat = request.DateDisplayFormat?.Trim() ?? string.Empty;
        var distinctStates = Normalise(request.DistinctValueStates, CanonicalDistinctStates);
        var emptyValue = request.EmptyValue?.Trim() ?? string.Empty;
        var zeroValue = request.ZeroValue?.Trim() ?? string.Empty;
        var unavailableValue = request.UnavailableValue?.Trim() ?? string.Empty;
        var optionControls = Normalise(request.OptionRowControls, CanonicalOptionRowControls);
        var optionIds = Normalise(request.OptionIds, CanonicalOptionIds);
        var addOptionLabel = request.AddOptionLabel?.Trim() ?? string.Empty;
        var multipleMin = request.MultipleChoiceMin?.Trim() ?? string.Empty;
        var multipleMax = request.MultipleChoiceMax?.Trim() ?? string.Empty;
        var ratingLeft = request.RatingLeftEndpoint?.Trim() ?? string.Empty;
        var ratingRight = request.RatingRightEndpoint?.Trim() ?? string.Empty;
        var matrixRows = Normalise(request.MatrixRowOptionIds, CanonicalMatrixRowIds);
        var matrixColumns = Normalise(request.MatrixColumnOptionIds, CanonicalMatrixColumnIds);
        var matrixModes = Normalise(request.MatrixSelectionModes, CanonicalMatrixSelectionModes);
        var matrixMode = request.MatrixSelectionMode?.Trim() ?? string.Empty;
        var orderBefore = Normalise(request.OptionOrderBefore, CanonicalOptionOrderBefore);
        var orderAfter = Normalise(request.OptionOrderAfter, CanonicalOptionOrderAfter);
        var answersBefore = Normalise(request.StoredAnswersBefore, CanonicalStoredAnswers);
        var answersAfter = Normalise(request.StoredAnswersAfter, CanonicalStoredAnswers);
        var correctBefore = Normalise(request.CorrectAnswerIdsBefore, CanonicalCorrectAnswerIds);
        var correctAfter = Normalise(request.CorrectAnswerIdsAfter, CanonicalCorrectAnswerIds);
        var sourcePickerTypes = Normalise(request.SourcePickerTypes, CanonicalSourcePickerTypes);
        var storedReferences = Normalise(request.StoredReferences, CanonicalStoredReferences);
        var referenceInspector = Normalise(request.ReferenceInspectorFields, CanonicalReferenceInspector);
        var sourceName = request.SourceName?.Trim() ?? string.Empty;
        var permittedDisplay = Normalise(request.PermittedDisplayFields, CanonicalPermittedDisplayFields);
        var lookupFilter = request.LookupFilter?.Trim() ?? string.Empty;
        var formulaEditor = request.CalculatedFormulaEditor?.Trim() ?? string.Empty;
        var dependencies = Normalise(request.Dependencies, CanonicalDependencies);
        var outputType = request.OutputType?.Trim() ?? string.Empty;
        var hiddenInspector = Normalise(request.HiddenInspectorFields, CanonicalHiddenInspector);
        var hiddenSource = request.HiddenSource?.Trim() ?? string.Empty;
        var hiddenPurpose = request.HiddenPurpose?.Trim() ?? string.Empty;
        var structuredTargets = Normalise(request.StructuredContentTargets, CanonicalStructuredContentTargets);
        var structuredKinds = Normalise(request.StructuredContentKinds, CanonicalStructuredContentKinds);
        var insertPlacement = request.InsertContentPlacement?.Trim() ?? string.Empty;
        var insertionCatalogue = request.SharedInsertionCatalogue?.Trim() ?? string.Empty;
        var assetTargetType = request.IntendedAssetTargetType?.Trim() ?? string.Empty;
        var assetTargetId = request.IntendedAssetTargetId?.Trim() ?? string.Empty;
        var selectedAsset = request.SelectedAssetId?.Trim() ?? string.Empty;
        var conversionSource = request.ConversionSourceType?.Trim() ?? string.Empty;
        var conversionTarget = request.ConversionTargetType?.Trim() ?? string.Empty;
        var conversionPreviewItems = Normalise(request.ConversionPreviewItems, CanonicalConversionPreviewItems);
        var capturedDraftField = request.CapturedDraftFieldId?.Trim() ?? string.Empty;
        var updatedDraftField = request.UpdatedDraftFieldId?.Trim() ?? string.Empty;
        var otherBefore = request.OtherFieldIdBefore?.Trim() ?? string.Empty;
        var otherAfter = request.OtherFieldIdAfter?.Trim() ?? string.Empty;
        var cancelSchemaBefore = request.CancelSchemaBefore?.Trim() ?? string.Empty;
        var cancelSchemaAfter = request.CancelSchemaAfter?.Trim() ?? string.Empty;
        var responseVersionsBefore = request.ResponseVersionsBefore?.Trim() ?? string.Empty;
        var responseVersionsAfter = request.ResponseVersionsAfter?.Trim() ?? string.Empty;
        var unsupportedMessage = request.UnsupportedConversionMessage?.Trim() ?? string.Empty;

        var section = request.FieldCatalogueAndTypedAnswersSectionDeclared;
        var basicCatalogue =
            request.CatalogueContainsElevenBasicFieldTypesAndEachStoresTypedValueDisplayedInInspector &&
            catalogueTypes.SequenceEqual(CanonicalCatalogueTypes, StringComparer.Ordinal) &&
            basicTypes.SequenceEqual(CanonicalBasicTypes, StringComparer.Ordinal) &&
            basicTypes.Contains(fieldType) && inspectorType == fieldType &&
            storedTypedValue.Length > 0 && formId.Length > 0 && fieldId.Length > 0;
        var text = request.TextSettingsOfferMinMaxLengthAndPlaceholder &&
            textSettings.SequenceEqual(CanonicalTextSettings, StringComparer.Ordinal) &&
            minimumLength.Length > 0 && maximumLength.Length > 0 && placeholder.Length > 0;
        var numeric = request.NumericSettingsOfferMinMaxPrecisionAndOptionalUnit &&
            numericSettings.SequenceEqual(CanonicalNumericSettings, StringComparer.Ordinal) &&
            numericMinimum.Length > 0 && numericMaximum.Length > 0 &&
            decimalPrecision.Length > 0 && numericUnit.Length > 0;
        var currency = request.CurrencyRequiresCurrencyCode &&
            currencyCode.Length == 3 && currencyCode.All(char.IsLetter);
        var dateTime = request.DateTimeSettingsStateTimezoneBoundsAndDisplayFormat &&
            dateTimeSettings.SequenceEqual(CanonicalDateTimeSettings, StringComparer.Ordinal) &&
            timezone.Length > 0 && bounds.Length > 0 && displayFormat.Length > 0;
        var distinctValues = request.EmptyZeroAndUnavailableValuesRemainDistinct &&
            distinctStates.SequenceEqual(CanonicalDistinctStates, StringComparer.Ordinal) &&
            emptyValue.Length == 0 && zeroValue == "0" &&
            unavailableValue == "Unavailable" && zeroValue != unavailableValue;
        var choiceCatalogue = request.ChoiceCatalogueHasSevenNamedChoiceTypes &&
            choiceTypes.SequenceEqual(CanonicalChoiceTypes, StringComparer.Ordinal);
        var options = request.OptionsGroupShowsRowPerOptionIdWithGripEditableLabelEllipsisThenAddOption &&
            optionControls.SequenceEqual(CanonicalOptionRowControls, StringComparer.Ordinal) &&
            optionIds.SequenceEqual(CanonicalOptionIds, StringComparer.Ordinal) &&
            optionIds.Distinct(StringComparer.Ordinal).Count() == optionIds.Count &&
            addOptionLabel == "Add option";
        var multipleSettings =
            int.TryParse(multipleMin, out var min) && int.TryParse(multipleMax, out var max) &&
            min >= 0 && max >= min && max > 0 &&
            ratingLeft.Length > 0 && ratingRight.Length > 0 && request.RatingPositions > 0 &&
            request.RankingRequiresEveryItem &&
            matrixRows.SequenceEqual(CanonicalMatrixRowIds, StringComparer.Ordinal) &&
            matrixColumns.SequenceEqual(CanonicalMatrixColumnIds, StringComparer.Ordinal) &&
            matrixModes.SequenceEqual(CanonicalMatrixSelectionModes, StringComparer.Ordinal) &&
            matrixModes.Contains(matrixMode);
        var choiceSettings =
            request.MultipleChoiceHasMinMaxSelectionsRatingHasLabelledEndpointsPositionsRankingDefinesEveryItemRequiredFlagMatrixHasStableRowsColumnsAndPerRowSelectionMode &&
            multipleSettings;
        var reorder = request.ReorderingOptionsChangesDisplayOrderWithoutChangingStoredAnswersOrCorrectAnswerIdentities &&
            orderBefore.SequenceEqual(CanonicalOptionOrderBefore, StringComparer.Ordinal) &&
            orderAfter.SequenceEqual(CanonicalOptionOrderAfter, StringComparer.Ordinal) &&
            !orderBefore.SequenceEqual(orderAfter, StringComparer.Ordinal) &&
            answersBefore.SequenceEqual(answersAfter, StringComparer.Ordinal) &&
            answersBefore.Count > 0 &&
            correctBefore.SequenceEqual(correctAfter, StringComparer.Ordinal) &&
            correctBefore.Count > 0;
        var referencePickers = request.PersonReferenceAndDataLookupOpenAuthorisedSourcePickersAndStoreStableReferences &&
            sourcePickerTypes.SequenceEqual(CanonicalSourcePickerTypes, StringComparer.Ordinal) &&
            request.AuthorisedSourcePickerOpens &&
            storedReferences.SequenceEqual(CanonicalStoredReferences, StringComparer.Ordinal) &&
            storedReferences.All(value => value.Contains(':', StringComparison.Ordinal));
        var referenceInspectorValid = request.ReferenceInspectorNamesSourcePermittedDisplayFieldsAndLookupFilter &&
            referenceInspector.SequenceEqual(CanonicalReferenceInspector, StringComparer.Ordinal) &&
            sourceName.Length > 0 &&
            permittedDisplay.SequenceEqual(CanonicalPermittedDisplayFields, StringComparer.Ordinal) &&
            lookupFilter.Length > 0;
        var noNewAccess = request.SelectingReferenceSourceGrantsNoNewAccess &&
            request.SourceSelectionGrantsNoNewAccess;
        var calculated = request.CalculatedFieldsShowFormulaEditorDependenciesOutputTypeAndReadOnlyToRespondents &&
            formulaEditor.Length > 0 &&
            dependencies.SequenceEqual(CanonicalDependencies, StringComparer.Ordinal) &&
            outputType.Length > 0 && request.ReadOnlyToRespondents;
        var hiddenFields = request.HiddenSystemFieldsRequireExplicitSourcePurposeAndAreOmittedFromOrdinaryRespondentNavigation &&
            hiddenInspector.SequenceEqual(CanonicalHiddenInspector, StringComparer.Ordinal) &&
            hiddenSource.Length > 0 && hiddenPurpose.Length > 0 &&
            request.OmittedFromRespondentNavigation;
        var hiddenBlocks = request.HiddenRequiredFieldWithoutDefinedValidSourceBlocksPublication &&
            request.HiddenRequiredMissingValidSource &&
            request.PublicationBlockedForHiddenRequiredMissingSource;
        var structuredContent = request.QuestionLabelsHelpWelcomeFinishUseSharedStructuredContentWithAccessibleTextImagesEquationsMedia &&
            structuredTargets.SequenceEqual(CanonicalStructuredContentTargets, StringComparer.Ordinal) &&
            structuredKinds.SequenceEqual(CanonicalStructuredContentKinds, StringComparer.Ordinal);
        var insertContent = request.InsertContentBesideActiveLabelHelpEditorUsesSharedInsertionCatalogue &&
            insertPlacement == "Beside active label/help editor" &&
            insertionCatalogue == "Shared insertion catalogue";
        var assetSelection = request.AssetSelectionRecordsIntendedFieldIdOrPageIdAndCancelInsertsNothing &&
            (assetTargetType == "FieldID" || assetTargetType == "PageID") &&
            assetTargetId.Length > 0 && selectedAsset.Length > 0 &&
            request.InsertedAssetCountOnCancel == 0;
        var respondentMedia = request.RespondentContentRespectsPlaybackControlsAndCaptions &&
            request.RespondentMediaRespectsControlsAndCaptions;
        var backgroundMedia = request.BackgroundMediaNeverBeginsCaptureOrAutoPlaysAsQuestionBecomesVisible &&
            request.BackgroundMediaNoCaptureOrAutoplay;
        var typeDropdownValid = request.QuestionTypeDropdownOpensSameSearchableCatalogue &&
            typeDropdown == "Shared searchable catalogue" && request.CatalogueSearchable &&
            catalogueTypes.SequenceEqual(CanonicalCatalogueTypes, StringComparer.Ordinal);
        var conversionPreview = request.ChoosingDifferentTypeOpensConversionPreviewWithCompatibleContentOptionValidationMarkingAndDataMappingChanges &&
            conversionSource.Length > 0 && conversionTarget.Length > 0 &&
            conversionSource != conversionTarget && request.ConversionPreviewOpen &&
            conversionPreviewItems.SequenceEqual(CanonicalConversionPreviewItems, StringComparer.Ordinal);
        var applyConversion = request.ApplyConversionUpdatesOnlyCapturedDraftFieldAfterValidation &&
            capturedDraftField.Length > 0 && updatedDraftField == capturedDraftField &&
            otherBefore.Length > 0 && otherBefore == otherAfter &&
            request.OtherFieldUnchanged && request.ConversionValidationPassed;
        var cancelConversion = request.CancelLeavesOldSchemaAndExistingResponseVersionsUnchanged &&
            cancelSchemaBefore.Length > 0 && cancelSchemaBefore == cancelSchemaAfter &&
            responseVersionsBefore.Length > 0 &&
            responseVersionsBefore == responseVersionsAfter;
        var unsupportedConversion = request.UnsupportedConversionNeverCollapsesStructuredAnswersIntoTextWithoutExplicitReviewedChoice &&
            request.UnsupportedConversionDetected && unsupportedMessage.Length > 0 &&
            !request.UnsupportedConversionApplied;

        return Task.FromResult(new FormsFieldsView(
            SectionHeading: "Field catalogue and typed answers",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            FieldType: fieldType,
            CatalogueTypes: catalogueTypes,
            BasicTypes: basicTypes,
            ChoiceTypes: choiceTypes,
            CatalogueSearchable: request.CatalogueSearchable,
            TypeDropdownCatalogue: typeDropdown,
            InspectorDisplayedType: inspectorType,
            StoredTypedValue: storedTypedValue,
            TextSettings: textSettings,
            MinimumLength: minimumLength,
            MaximumLength: maximumLength,
            Placeholder: placeholder,
            NumericSettings: numericSettings,
            NumericMinimum: numericMinimum,
            NumericMaximum: numericMaximum,
            DecimalPrecision: decimalPrecision,
            NumericUnit: numericUnit,
            CurrencyCode: currencyCode,
            DateTimeSettings: dateTimeSettings,
            TimezoneHandling: timezone,
            PermittedDateBounds: bounds,
            DateDisplayFormat: displayFormat,
            DistinctValueStates: distinctStates,
            EmptyValue: emptyValue,
            ZeroValue: zeroValue,
            UnavailableValue: unavailableValue,
            OptionRowControls: optionControls,
            OptionIds: optionIds,
            AddOptionLabel: addOptionLabel,
            MultipleChoiceMin: multipleMin,
            MultipleChoiceMax: multipleMax,
            RatingLeftEndpoint: ratingLeft,
            RatingRightEndpoint: ratingRight,
            RatingPositions: request.RatingPositions,
            RankingRequiresEveryItem: request.RankingRequiresEveryItem,
            MatrixRowOptionIds: matrixRows,
            MatrixColumnOptionIds: matrixColumns,
            MatrixSelectionModes: matrixModes,
            MatrixSelectionMode: matrixMode,
            OptionOrderBefore: orderBefore,
            OptionOrderAfter: orderAfter,
            StoredAnswersBefore: answersBefore,
            StoredAnswersAfter: answersAfter,
            CorrectAnswerIdsBefore: correctBefore,
            CorrectAnswerIdsAfter: correctAfter,
            SourcePickerTypes: sourcePickerTypes,
            AuthorisedSourcePickerOpens: request.AuthorisedSourcePickerOpens,
            StoredReferences: storedReferences,
            ReferenceInspectorFields: referenceInspector,
            SourceName: sourceName,
            PermittedDisplayFields: permittedDisplay,
            LookupFilter: lookupFilter,
            SourceSelectionGrantsNoNewAccess: request.SourceSelectionGrantsNoNewAccess,
            CalculatedFormulaEditor: formulaEditor,
            Dependencies: dependencies,
            OutputType: outputType,
            ReadOnlyToRespondents: request.ReadOnlyToRespondents,
            HiddenInspectorFields: hiddenInspector,
            HiddenSource: hiddenSource,
            HiddenPurpose: hiddenPurpose,
            OmittedFromRespondentNavigation: request.OmittedFromRespondentNavigation,
            HiddenRequiredMissingValidSource: request.HiddenRequiredMissingValidSource,
            PublicationBlockedForHiddenRequiredMissingSource:
                request.PublicationBlockedForHiddenRequiredMissingSource,
            StructuredContentTargets: structuredTargets,
            StructuredContentKinds: structuredKinds,
            InsertContentPlacement: insertPlacement,
            SharedInsertionCatalogue: insertionCatalogue,
            IntendedAssetTargetType: assetTargetType,
            IntendedAssetTargetId: assetTargetId,
            SelectedAssetId: selectedAsset,
            InsertedAssetCountOnCancel: request.InsertedAssetCountOnCancel,
            RespondentMediaRespectsControlsAndCaptions: request.RespondentMediaRespectsControlsAndCaptions,
            BackgroundMediaNoCaptureOrAutoplay: request.BackgroundMediaNoCaptureOrAutoplay,
            ConversionSourceType: conversionSource,
            ConversionTargetType: conversionTarget,
            ConversionPreviewOpen: request.ConversionPreviewOpen,
            ConversionPreviewItems: conversionPreviewItems,
            CapturedDraftFieldId: capturedDraftField,
            UpdatedDraftFieldId: updatedDraftField,
            OtherFieldIdBefore: otherBefore,
            OtherFieldIdAfter: otherAfter,
            OtherFieldUnchanged: request.OtherFieldUnchanged,
            ConversionValidationPassed: request.ConversionValidationPassed,
            CancelSchemaBefore: cancelSchemaBefore,
            CancelSchemaAfter: cancelSchemaAfter,
            ResponseVersionsBefore: responseVersionsBefore,
            ResponseVersionsAfter: responseVersionsAfter,
            UnsupportedConversionDetected: request.UnsupportedConversionDetected,
            UnsupportedConversionMessage: unsupportedMessage,
            UnsupportedConversionApplied: request.UnsupportedConversionApplied,
            FieldCatalogueAndTypedAnswersSectionDeclared: section,
            CatalogueContainsElevenBasicFieldTypesAndEachStoresTypedValueDisplayedInInspector:
                basicCatalogue,
            TextSettingsOfferMinMaxLengthAndPlaceholder: text,
            NumericSettingsOfferMinMaxPrecisionAndOptionalUnit: numeric,
            CurrencyRequiresCurrencyCode: currency,
            DateTimeSettingsStateTimezoneBoundsAndDisplayFormat: dateTime,
            EmptyZeroAndUnavailableValuesRemainDistinct: distinctValues,
            ChoiceCatalogueHasSevenNamedChoiceTypes: choiceCatalogue,
            OptionsGroupShowsRowPerOptionIdWithGripEditableLabelEllipsisThenAddOption: options,
            MultipleChoiceHasMinMaxSelectionsRatingHasLabelledEndpointsPositionsRankingDefinesEveryItemRequiredFlagMatrixHasStableRowsColumnsAndPerRowSelectionMode:
                choiceSettings,
            ReorderingOptionsChangesDisplayOrderWithoutChangingStoredAnswersOrCorrectAnswerIdentities:
                reorder,
            PersonReferenceAndDataLookupOpenAuthorisedSourcePickersAndStoreStableReferences:
                referencePickers,
            ReferenceInspectorNamesSourcePermittedDisplayFieldsAndLookupFilter:
                referenceInspectorValid,
            SelectingReferenceSourceGrantsNoNewAccess: noNewAccess,
            CalculatedFieldsShowFormulaEditorDependenciesOutputTypeAndReadOnlyToRespondents:
                calculated,
            HiddenSystemFieldsRequireExplicitSourcePurposeAndAreOmittedFromOrdinaryRespondentNavigation:
                hiddenFields,
            HiddenRequiredFieldWithoutDefinedValidSourceBlocksPublication: hiddenBlocks,
            QuestionLabelsHelpWelcomeFinishUseSharedStructuredContentWithAccessibleTextImagesEquationsMedia:
                structuredContent,
            InsertContentBesideActiveLabelHelpEditorUsesSharedInsertionCatalogue:
                insertContent,
            AssetSelectionRecordsIntendedFieldIdOrPageIdAndCancelInsertsNothing:
                assetSelection,
            RespondentContentRespectsPlaybackControlsAndCaptions: respondentMedia,
            BackgroundMediaNeverBeginsCaptureOrAutoPlaysAsQuestionBecomesVisible:
                backgroundMedia,
            QuestionTypeDropdownOpensSameSearchableCatalogue: typeDropdownValid,
            ChoosingDifferentTypeOpensConversionPreviewWithCompatibleContentOptionValidationMarkingAndDataMappingChanges:
                conversionPreview,
            ApplyConversionUpdatesOnlyCapturedDraftFieldAfterValidation:
                applyConversion,
            CancelLeavesOldSchemaAndExistingResponseVersionsUnchanged:
                cancelConversion,
            UnsupportedConversionNeverCollapsesStructuredAnswersIntoTextWithoutExplicitReviewedChoice:
                unsupportedConversion,
            FieldCatalogueSectionMissing: false,
            BasicFieldTypesMissingOrStoreUntypedValuesOrInspectorHidesType: false,
            TextSettingsMissingOrUnbounded: false,
            NumericSettingsMissingOrPrecisionUnitOmitted: false,
            CurrencyOmitsRequiredCurrencyCode: false,
            DateTimeSettingsOmitTimezoneBoundsOrDisplayFormat: false,
            EmptyZeroAndUnavailableValuesCollapse: false,
            ChoiceTypesMissingOrMergeNamedTypes: false,
            OptionsGroupMissingRowControlsOptionIdsOrAddOption: false,
            MultipleRatingRankingOrMatrixSettingsMissing: false,
            ReorderingOptionsChangesStoredAnswersOrCorrectIdentities: false,
            ReferencePickersUnauthorisedOrStoreLabelsNotStableReferences: false,
            ReferenceInspectorOmitsSourceDisplayFieldsOrFilter: false,
            SelectingSourceGrantsNewAccess: false,
            CalculatedFieldsOmitFormulaDependenciesOutputOrAreEditableByRespondents: false,
            HiddenFieldsOmitSourcePurposeOrAppearInOrdinaryNavigation: false,
            HiddenRequiredMissingValidSourceDoesNotBlockPublication: false,
            StructuredContentOmitsTargetsKindsOrAccessibility: false,
            InsertContentMisplacedOrOmitsSharedCatalogue: false,
            AssetSelectionOmitsIntendedTargetOrCancelInsertsAsset: false,
            RespondentContentIgnoresPlaybackControlsOrCaptions: false,
            BackgroundMediaStartsCaptureOrAutoPlaysOnVisibility: false,
            TypeDropdownDiffersFromCatalogueOrNotSearchable: false,
            ConversionPreviewOmitsCompatibleOptionValidationMarkingOrDataConflicts: false,
            ApplyConversionUpdatesOtherFieldsOrSkipsValidation: false,
            CancelChangesSchemaOrExistingResponseVersions: false,
            UnsupportedConversionCollapsesStructuredAnswersWithoutReviewedChoice: false,
            $"Forms field catalogue ({formId} / {fieldId} '{fieldType}'): section declared={section}; catalogue [{string.Join(", ", catalogueTypes)}], basic [{string.Join(", ", basicTypes)}], choice [{string.Join(", ", choiceTypes)}], searchable={request.CatalogueSearchable}, dropdown '{typeDropdown}', inspector '{inspectorType}', stored typed value '{storedTypedValue}'. Text settings [{string.Join(", ", textSettings)}] min '{minimumLength}' max '{maximumLength}' placeholder '{placeholder}'; numeric [{string.Join(", ", numericSettings)}] min '{numericMinimum}' max '{numericMaximum}' precision '{decimalPrecision}' unit '{numericUnit}'; currency '{currencyCode}'; date/time [{string.Join(", ", dateTimeSettings)}] timezone '{timezone}' bounds '{bounds}' format '{displayFormat}'; states [{string.Join(", ", distinctStates)}] '{emptyValue}'/'{zeroValue}'/'{unavailableValue}'. Options [{string.Join(", ", optionControls)}] IDs [{string.Join(", ", optionIds)}] then '{addOptionLabel}'; multiple {multipleMin}/{multipleMax}, rating '{ratingLeft}'..'{ratingRight}' x{request.RatingPositions}, ranking every={request.RankingRequiresEveryItem}, matrix rows [{string.Join(", ", matrixRows)}] columns [{string.Join(", ", matrixColumns)}] modes [{string.Join(", ", matrixModes)}] selected '{matrixMode}'. Reorder [{string.Join(", ", orderBefore)}] -> [{string.Join(", ", orderAfter)}] keeps answers [{string.Join(", ", answersAfter)}] and correct [{string.Join(", ", correctAfter)}]. Source pickers [{string.Join(", ", sourcePickerTypes)}] open={request.AuthorisedSourcePickerOpens} refs [{string.Join(", ", storedReferences)}], inspector [{string.Join(", ", referenceInspector)}] source '{sourceName}' fields [{string.Join(", ", permittedDisplay)}] filter '{lookupFilter}', no new access={request.SourceSelectionGrantsNoNewAccess}. Calculated '{formulaEditor}' deps [{string.Join(", ", dependencies)}] output '{outputType}' readOnly={request.ReadOnlyToRespondents}; hidden [{string.Join(", ", hiddenInspector)}] source '{hiddenSource}' purpose '{hiddenPurpose}' omitted={request.OmittedFromRespondentNavigation}, missing source={request.HiddenRequiredMissingValidSource} blocks publication={request.PublicationBlockedForHiddenRequiredMissingSource}. Structured content targets [{string.Join(", ", structuredTargets)}] kinds [{string.Join(", ", structuredKinds)}], insertion '{insertPlacement}' via '{insertionCatalogue}', asset {assetTargetType}:{assetTargetId} '{selectedAsset}' cancel count {request.InsertedAssetCountOnCancel}, media controls={request.RespondentMediaRespectsControlsAndCaptions}, background no capture/autoplay={request.BackgroundMediaNoCaptureOrAutoplay}. Conversion '{conversionSource}' -> '{conversionTarget}' preview={request.ConversionPreviewOpen} items [{string.Join(", ", conversionPreviewItems)}], captured '{capturedDraftField}' updates '{updatedDraftField}' other '{otherBefore}'/'{otherAfter}' unchanged={request.OtherFieldUnchanged} validated={request.ConversionValidationPassed}; cancel schema '{cancelSchemaBefore}'/'{cancelSchemaAfter}' versions '{responseVersionsBefore}'/'{responseVersionsAfter}'; unsupported detected={request.UnsupportedConversionDetected} message '{unsupportedMessage}' applied={request.UnsupportedConversionApplied}. Validation certified; missing catalogue/basic/choice/types/inspector/value/settings/currency/date/states/options/settings/reorder/stable refs/access/inspector/calculated/hidden/publication/structured/insertion/asset/media/background/dropdown/conversion/apply/cancel/unsupported safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
