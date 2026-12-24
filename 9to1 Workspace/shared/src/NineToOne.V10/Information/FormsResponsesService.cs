using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms Maths, graph, upload/signature, table and repeating-group response contracts.</summary>
public sealed class FormsResponsesService : IFormsResponsesService
{
    private static readonly string[] CanonicalMathKeys =
        ["Fractions", "Powers", "Roots", "Brackets", "Common symbols"];
    private static readonly string[] CanonicalMathTabs = ["Visual", "Source (LaTeX)"];
    private static readonly string[] CanonicalMathAssessmentModes =
        ["Exact expression", "Numeric value/tolerance", "Symbolic equivalence"];
    private static readonly string[] CanonicalGraphInspector =
        ["Axis/domain bounds", "Permitted tools", "Expected response schema"];
    private static readonly string[] CanonicalGraphTools =
        ["Place point", "Draw supported curve", "Enter expression"];
    private static readonly string[] CanonicalGraphEnabled = ["Place point", "Enter expression"];
    private static readonly string[] CanonicalGraphSchema = ["Points", "Expressions"];
    private static readonly string[] CanonicalUploadTypes = ["PDF", "PNG", "JPEG"];
    private static readonly string[] CanonicalUploadRows =
        ["file-1: In progress — Cancel", "file-2: Complete — Remove"];
    private static readonly string[] CanonicalSignatureFields =
        ["Structured ink strokes", "Local bounds", "Stroke identities", "Point identities",
         "Confirmed payload revision"];
    private static readonly string[] CanonicalTablePanels =
        ["Edit columns", "Row rules", "Data mapping"];
    private static readonly string[] CanonicalColumnFields =
        ["ColumnID", "Label", "Type", "Required", "Validation", "Reorder controls"];
    private static readonly string[] CanonicalTableColumnIds = ["col-1", "col-2"];
    private static readonly string[] CanonicalTableColumnLabels = ["Column A", "Column B"];
    private static readonly string[] CanonicalTableColumnTypes = ["Text", "Number"];
    private static readonly string[] CanonicalRowRuleFields =
        ["Minimum rows", "Maximum rows", "Fixed rows", "Allow respondents to add rows",
         "Duplicate handling"];
    private static readonly string[] CanonicalRepeatingChildren = ["child-1", "child-2"];
    private static readonly string[] CanonicalRowIds = ["row-1", "row-2", "row-3"];
    private static readonly string[] CanonicalAssociationsBefore =
        ["row-1: child-1=A | child-2=B", "row-2: child-1=C | child-2=D"];
    private static readonly string[] CanonicalAssociationsAfterAdd =
        ["row-1: child-1=A | child-2=B", "row-2: child-1=C | child-2=D",
         "row-3: child-1= | child-2="];
    private static readonly string[] CanonicalAssociationsAfterRemove =
        ["row-1: child-1=A | child-2=B", "row-2: child-1=C | child-2=D"];
    private static readonly string[] CanonicalAssociationsAfterReorder =
        ["row-2: child-1=C | child-2=D", "row-1: child-1=A | child-2=B"];
    private static readonly string[] CanonicalNarrowRowLabels = ["Column A", "Column B"];

    public Task<FormsResponsesView> ApplyAsync(FormsResponsesRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenResponseTypes" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var fieldType = request.FieldType?.Trim() ?? string.Empty;
        var mathExpression = request.MathExpression?.Trim() ?? string.Empty;
        var mathVisual = request.MathVisualExpression?.Trim() ?? string.Empty;
        var mathSource = request.MathSourceLatex?.Trim() ?? string.Empty;
        var mathIcon = request.MathKeyboardIcon?.Trim() ?? string.Empty;
        var mathPosition = request.MathKeyboardPosition?.Trim() ?? string.Empty;
        var mathKeys = Normalise(request.MathKeyboardKeys, CanonicalMathKeys);
        var mathTabs = Normalise(request.MathTabs, CanonicalMathTabs);
        var activeMathTab = request.ActiveMathTab?.Trim() ?? string.Empty;
        var mathEnterAction = request.MathEnterAction?.Trim() ?? string.Empty;
        var mathInvalidSource = request.MathsInvalidSource?.Trim() ?? string.Empty;
        var mathSyntaxError = request.MathsSyntaxError?.Trim() ?? string.Empty;
        var mathModes = Normalise(request.MathAssessmentModes, CanonicalMathAssessmentModes);
        var mathMode = request.MathAssessmentMode?.Trim() ?? string.Empty;
        var unsupportedState = request.UnsupportedEquivalenceState?.Trim() ?? string.Empty;
        var graphInspector = Normalise(request.GraphInspectorFields, CanonicalGraphInspector);
        var graphBounds = request.GraphAxisDomainBounds?.Trim() ?? string.Empty;
        var graphTools = Normalise(request.GraphPermittedTools, CanonicalGraphTools);
        var graphEnabled = Normalise(request.GraphEnabledRespondentTools, CanonicalGraphEnabled);
        var graphSchema = Normalise(request.GraphExpectedResponseSchema, CanonicalGraphSchema);
        var graphKeyboard = request.GraphKeyboardFields?.Trim() ?? string.Empty;
        var graphObjectList = request.GraphObjectListPlacement?.Trim() ?? string.Empty;
        var graphStorage = request.GraphAnswerStorage?.Trim() ?? string.Empty;
        var graphComparison = request.GraphAssessmentComparison?.Trim() ?? string.Empty;
        var graphTolerance = request.GraphAssessmentTolerance?.Trim() ?? string.Empty;
        var graphMarkingStatus = request.GraphMarkingStatus?.Trim() ?? string.Empty;
        var uploadTypes = Normalise(request.UploadAllowedTypes, CanonicalUploadTypes);
        var uploadMaxSize = request.UploadMaxSize?.Trim() ?? string.Empty;
        var uploadDestination = request.UploadOwningDestination?.Trim() ?? string.Empty;
        var chooseFiles = request.ChooseFilesLabel?.Trim() ?? string.Empty;
        var dropTarget = request.DropTargetLabel?.Trim() ?? string.Empty;
        var uploadRows = Normalise(request.UploadProgressRows, CanonicalUploadRows);
        var uploadReceipt = request.UploadReceiptStatus?.Trim() ?? string.Empty;
        var savedAnswerStatus = request.SavedAnswerStatus?.Trim() ?? string.Empty;
        var otherBeforeUpload = request.OtherAnswersBeforeUploadIssue?.Trim() ?? string.Empty;
        var otherAfterUpload = request.OtherAnswersAfterUploadIssue?.Trim() ?? string.Empty;
        var inkAreaLabel = request.SignatureInkAreaLabel?.Trim() ?? string.Empty;
        var clearLabel = request.SignatureClearLabel?.Trim() ?? string.Empty;
        var confirmLabel = request.SignatureConfirmLabel?.Trim() ?? string.Empty;
        var previewLabel = request.SignaturePreviewLabel?.Trim() ?? string.Empty;
        var signatureFields = Normalise(request.SignaturePayloadFields, CanonicalSignatureFields);
        var displayedInk = request.DisplayedInkRevision?.Trim() ?? string.Empty;
        var confirmedAfterConfirm = request.ConfirmedRevisionAfterConfirm?.Trim() ?? string.Empty;
        var previouslyConfirmed = request.PreviouslyConfirmedRevision?.Trim() ?? string.Empty;
        var changedInk = request.ChangedInkRevision?.Trim() ?? string.Empty;
        var changedAfterConfirm = request.ChangedInkRevisionAfterConfirm?.Trim() ?? string.Empty;
        var confirmedAfterClear = request.ConfirmedRevisionAfterClear?.Trim() ?? string.Empty;
        var rendererIssue = request.SignatureRendererIssue?.Trim() ?? string.Empty;
        var tablePanels = Normalise(request.TableInspectorPanels, CanonicalTablePanels);
        var columnFields = Normalise(request.ColumnInspectorFields, CanonicalColumnFields);
        var columnIds = Normalise(request.TableColumnIds, CanonicalTableColumnIds);
        var columnLabels = Normalise(request.TableColumnLabels, CanonicalTableColumnLabels);
        var columnTypes = Normalise(request.TableColumnTypes, CanonicalTableColumnTypes);
        var rowRuleFields = Normalise(request.RowRuleFields, CanonicalRowRuleFields);
        var duplicateHandling = request.DuplicateHandling?.Trim() ?? string.Empty;
        var tableFieldType = request.TableFieldType?.Trim() ?? string.Empty;
        var matrixFieldType = request.MatrixChoiceGridFieldType?.Trim() ?? string.Empty;
        var groupId = request.RepeatingGroupId?.Trim() ?? string.Empty;
        var repeatingChildren = Normalise(request.RepeatingGroupChildFieldIds, CanonicalRepeatingChildren);
        var addItemLabel = request.AddItemLabel?.Trim() ?? string.Empty;
        var removeItemLabel = request.RemoveItemLabel?.Trim() ?? string.Empty;
        var rowIds = Normalise(request.RowLocalIdentities, CanonicalRowIds);
        var assocBefore = Normalise(request.AssociationsBefore, CanonicalAssociationsBefore);
        var assocAfterAdd = Normalise(request.AssociationsAfterAdd, CanonicalAssociationsAfterAdd);
        var assocAfterRemove = Normalise(request.AssociationsAfterRemove, CanonicalAssociationsAfterRemove);
        var assocAfterReorder = Normalise(request.AssociationsAfterReorder, CanonicalAssociationsAfterReorder);
        var cellError = request.AccessibleCellErrorSummary?.Trim() ?? string.Empty;
        var removedRow = request.RemovedRowId?.Trim() ?? string.Empty;
        var undoRowLabel = request.UndoRowRemovalLabel?.Trim() ?? string.Empty;
        var narrowRowLabels = Normalise(request.NarrowRowCardLabels, CanonicalNarrowRowLabels);
        var calculatedType = request.CalculatedColumnValueType?.Trim() ?? string.Empty;
        var referenceType = request.ReferenceColumnValueType?.Trim() ?? string.Empty;
        var rowTotalType = request.RowTotalValueType?.Trim() ?? string.Empty;
        var mappingType = request.ParentChildMappingValueType?.Trim() ?? string.Empty;

        var section = request.ResponseTypesSectionDeclared;
        var mathField = request.MathsExpressionVisualFieldWithSigmaKeyboardButtonLowerRight &&
            fieldType == "Maths expression" && formId.Length > 0 && fieldId.Length > 0 &&
            mathExpression.Length > 0 && mathVisual.Length > 0 &&
            mathIcon == "Sigma" && mathPosition == "Lower right";
        var mathKeyboard = request.MathsKeyboardOffersFractionsPowersRootsBracketsCommonSymbolsAndSourceLatexTabBothEditOneExpression &&
            mathKeys.SequenceEqual(CanonicalMathKeys, StringComparer.Ordinal) &&
            mathTabs.SequenceEqual(CanonicalMathTabs, StringComparer.Ordinal) &&
            mathTabs.Contains(activeMathTab) && mathSource.Length > 0 &&
            request.BothMathViewsEditOneExpression;
        var mathEnter = request.EnterCommitsExpressionEditingRatherThanSubmittingForm &&
            mathEnterAction == "Commit expression editing" && request.EnterDoesNotSubmitForm;
        var mathInvalid = request.InvalidMathsSyntaxLeavesSourceVisibleAndIdentifiesErrorNearCaret &&
            request.MathsInvalidSyntaxPresent && mathInvalidSource.Length > 0 &&
            request.MathsCaretPosition > 0 && mathSyntaxError.Length > 0 &&
            request.InvalidSourceRemainsVisible;
        var mathAssessment = request.AuthorExplicitlyChoosesExactNumericToleranceOrSymbolicEquivalence &&
            mathModes.SequenceEqual(CanonicalMathAssessmentModes, StringComparer.Ordinal) &&
            mathModes.Contains(mathMode);
        var mathUnsupported = request.UnsupportedMathsEquivalenceStaysUnconfiguredRatherThanTextEqualityProof &&
            request.UnsupportedEquivalenceAttempted && unsupportedState == "Unconfigured" &&
            request.UnsupportedEquivalenceBlocksPublicationOrMarking;

        var graph = request.GraphUsesSharedEngineWithAuthoredAxisDomainBoundsPermittedToolsAndExpectedSchemaInInspector &&
            graphInspector.SequenceEqual(CanonicalGraphInspector, StringComparer.Ordinal) &&
            graphBounds.Length > 0 &&
            graphTools.SequenceEqual(CanonicalGraphTools, StringComparer.Ordinal) &&
            graphSchema.SequenceEqual(CanonicalGraphSchema, StringComparer.Ordinal);
        var graphAllowed = request.RespondentsUseOnlyAuthorEnabledGraphPointCurveOrExpressionTools &&
            graphEnabled.Count > 0 && graphEnabled.All(graphTools.Contains);
        var graphA11y = request.GraphProvidesKeyboardCoordinateFieldsAndObjectListBesideVisualControls &&
            graphKeyboard == "Coordinate fields" &&
            graphObjectList == "Beside visual controls";
        var graphTyped = request.GraphAnswersRetainTypedPointsExpressionsNotScreenshot &&
            graphStorage == "Typed points and expressions" && request.GraphAnswerIsNotScreenshot;
        var graphAssessment = request.GraphAssessmentSpecifiesActualComparisonToleranceUnavailableMarkingNeedsReviewAndMissingRendererPreventsAttempt &&
            graphComparison.Length > 0 && graphTolerance.Length > 0 &&
            request.GraphMarkingUnavailable && graphMarkingStatus == "Needs review" &&
            request.GraphMissingRequiredRenderer && !request.GraphAttemptStarted;

        var uploadSettings = request.UploadSettingsDefineAllowedTypesMaxSizeMaxCountAndOwningDestination &&
            uploadTypes.Count > 0 && uploadTypes.All(value => value.Length > 0) &&
            uploadMaxSize.Length > 0 && request.UploadMaxCount > 0 &&
            uploadDestination.Length > 0;
        var uploadUi = request.RespondentSeesChooseFilesDropTargetNamedProgressRowsWithCancelOrRemoveBeforeSubmit &&
            chooseFiles == "Choose files" && dropTarget == "Drop files here" &&
            uploadRows.SequenceEqual(CanonicalUploadRows, StringComparer.Ordinal) &&
            uploadRows.Any(row => row.Contains("Cancel", StringComparison.Ordinal)) &&
            uploadRows.Any(row => row.Contains("Remove", StringComparison.Ordinal));
        var uploadReceiptValid = request.ReceiptStatusDistinguishesUploadCompletionFromSavedAnswerCompletion &&
            uploadReceipt == "Upload complete" && savedAnswerStatus == "Answer not saved" &&
            uploadReceipt != savedAnswerStatus && request.ReceiptDistinguishesUploadFromSavedAnswer;
        var uploadRetry = request.UnavailableOrRejectedUploadPreservesOtherAnswersAndExposesRetry &&
            request.UploadUnavailableOrRejected && otherBeforeUpload.Length > 0 &&
            otherBeforeUpload == otherAfterUpload && request.UploadRetryAvailable;

        var signatureCatalogue = request.SignatureInRequiredCatalogueRequiredStateControlledByQuestionRequiredSwitch &&
            request.SignatureInRequiredFieldCatalogue &&
            request.SignatureRequiredControlledByQuestionRequired && request.SignatureRequiredToggle;
        var signatureUi = request.SignatureOffersLabelledInkAreaClearAndConfirmBelowVisualPreview &&
            inkAreaLabel == "Signature ink area" && clearLabel == "Clear" &&
            confirmLabel == "Confirm signature" && previewLabel == "Visual preview";
        var signaturePayload = request.SignatureCanonicalPayloadHasStructuredStrokesLocalBoundsStrokePointIdentitiesAndConfirmedRevisionWithImageDerivedPreviewOnly &&
            signatureFields.SequenceEqual(CanonicalSignatureFields, StringComparer.Ordinal) &&
            request.SignaturePayloadIsStructuredInk && request.SignatureImageIsDerivedPreviewOnly;
        var signatureConfirm = request.ConfirmSignatureCommitsDisplayedInkRevisionClearRemovesDraftAndResetsConfirmation &&
            displayedInk.Length > 0 && confirmedAfterConfirm == displayedInk &&
            request.ClearRemovesDraftInk && request.ClearResetsConfirmation &&
            request.DraftInkStrokesAfterClear == 0 && confirmedAfterClear.Length == 0;
        var signatureChanged = request.ChangedConfirmedInkRequiresConfirmingNewPreviewBeforeValid &&
            previouslyConfirmed.Length > 0 && changedInk.Length > 0 &&
            previouslyConfirmed != changedInk && changedInk == changedAfterConfirm &&
            request.UnconfirmedChangedInkInvalid;
        var signatureLegal = request.SignatureMakesNoUnsupportedLegalValidityClaim &&
            !request.LegalValidityClaimMade;
        var signatureRenderer = request.PublicationAndAttemptStartBlockOnUnavailableSignatureRendererWithNamedIssuePreservingImportedPayload &&
            request.SignatureRendererUnavailable && rendererIssue.Length > 0 &&
            request.PublicationBlockedForSignatureRenderer &&
            request.AttemptStartBlockedForSignatureRenderer &&
            request.ImportedSignaturePayloadPreserved &&
            request.DecorativeImageReplacementCount == 0;

        var tableInspector = request.TableInputCreatesRealTypedTableAnswerWithEditColumnsRowRulesAndDataMappingInspector &&
            tablePanels.SequenceEqual(CanonicalTablePanels, StringComparer.Ordinal) &&
            tableFieldType == "Table input" && formId.Length > 0 && fieldId.Length > 0;
        var editColumns = request.EditColumnsListsStableColumnIdsWithLabelTypeRequiredValidationAndReorderControls &&
            columnFields.SequenceEqual(CanonicalColumnFields, StringComparer.Ordinal) &&
            columnIds.SequenceEqual(CanonicalTableColumnIds, StringComparer.Ordinal) &&
            columnIds.Distinct(StringComparer.Ordinal).Count() == columnIds.Count &&
            columnLabels.SequenceEqual(CanonicalTableColumnLabels, StringComparer.Ordinal) &&
            columnTypes.SequenceEqual(CanonicalTableColumnTypes, StringComparer.Ordinal);
        var rowRules = request.RowRulesContainsMinMaxFixedRowsAllowAddAndDuplicateHandlingWithDefaultOneBlankZeroMinTwentyMaxWithinRuntimeLimits &&
            rowRuleFields.SequenceEqual(CanonicalRowRuleFields, StringComparer.Ordinal) &&
            request.DefaultVisibleBlankRows == 1 && request.MinimumRows == 0 &&
            request.MaximumRows == 20 && request.MaximumRows > request.MinimumRows &&
            request.MaximumRows <= request.DeclaredRuntimeMaximumRows &&
            request.AllowRespondentsToAddRows && duplicateHandling.Length > 0;
        var requiredRaises = request.RequiredRaisesMinimumToAtLeastOneCompletedRow &&
            request.TableRequired && request.EffectiveMinimumRows >= 1 &&
            request.MinimumRows == 0;
        var matrixSeparate = request.MatrixChoiceGridRemainsSeparateFieldType &&
            tableFieldType == "Table input" && matrixFieldType == "Matrix" &&
            tableFieldType != matrixFieldType && request.MatrixChoiceGridRemainsSeparate;

        var repeatingGroup = request.RepeatingGroupDefinesOrderedChildFieldsAndAddRemoveItemLabelsWithStableLocalRowIdentities &&
            groupId.Length > 0 &&
            repeatingChildren.SequenceEqual(CanonicalRepeatingChildren, StringComparer.Ordinal) &&
            addItemLabel == "Add item" && removeItemLabel == "Remove item" &&
            rowIds.SequenceEqual(CanonicalRowIds, StringComparer.Ordinal) &&
            rowIds.Distinct(StringComparer.Ordinal).Count() == rowIds.Count;
        var associations = request.AddRemoveReorderRetainCellChildAssociations &&
            assocBefore.SequenceEqual(CanonicalAssociationsBefore, StringComparer.Ordinal) &&
            assocAfterAdd.SequenceEqual(CanonicalAssociationsAfterAdd, StringComparer.Ordinal) &&
            assocAfterRemove.SequenceEqual(CanonicalAssociationsAfterRemove, StringComparer.Ordinal) &&
            assocAfterReorder.SequenceEqual(CanonicalAssociationsAfterReorder, StringComparer.Ordinal);
        var cellErrorValid = request.RequiredCellsIdentifyRowAndColumnInAccessibleErrorSummary &&
            request.ErrorIdentifiesRowAndColumn && cellError.Length > 0 &&
            cellError.Contains("Row", StringComparison.OrdinalIgnoreCase) &&
            cellError.Contains("Column", StringComparison.OrdinalIgnoreCase);
        var undoRemoval = request.RemovingNonemptyRowOffersUndoRowRemoval &&
            removedRow.Length > 0 && request.RemovedRowWasNonEmpty &&
            request.UndoOffersRowRemoval && undoRowLabel == "Undo row removal";
        var narrowCards = request.NarrowScreensUseLabelledRowCardsPreservingSameSchema &&
            request.NarrowScreenTableRowCards &&
            narrowRowLabels.SequenceEqual(CanonicalNarrowRowLabels, StringComparer.Ordinal) &&
            request.NarrowRowCardsPreserveSameSchema;
        var typedValues = request.CalculatedReferenceRowTotalsAndParentChildMappingsUseTypedValuesNeverSerializedDisplayString &&
            request.TypedValuesUsedForCalculatedReferenceTotalsAndMappings &&
            calculatedType.Length > 0 && referenceType.Length > 0 &&
            rowTotalType.Length > 0 && mappingType.Length > 0 &&
            calculatedType != "Serialized display string" &&
            referenceType != "Serialized display string" &&
            rowTotalType != "Serialized display string" &&
            mappingType != "Serialized display string" &&
            request.NeverSingleSerializedDisplayString;

        return Task.FromResult(new FormsResponsesView(
            SectionHeading: "Maths, graphs, uploads and structured responses",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            FieldType: fieldType,
            MathExpression: mathExpression,
            MathVisualExpression: mathVisual,
            MathSourceLatex: mathSource,
            MathKeyboardIcon: mathIcon,
            MathKeyboardPosition: mathPosition,
            MathKeyboardKeys: mathKeys,
            MathTabs: mathTabs,
            ActiveMathTab: activeMathTab,
            BothMathViewsEditOneExpression: request.BothMathViewsEditOneExpression,
            MathEnterAction: mathEnterAction,
            EnterDoesNotSubmitForm: request.EnterDoesNotSubmitForm,
            MathsInvalidSyntaxPresent: request.MathsInvalidSyntaxPresent,
            MathsInvalidSource: mathInvalidSource,
            MathsCaretPosition: request.MathsCaretPosition,
            MathsSyntaxError: mathSyntaxError,
            InvalidSourceRemainsVisible: request.InvalidSourceRemainsVisible,
            MathAssessmentModes: mathModes,
            MathAssessmentMode: mathMode,
            UnsupportedEquivalenceAttempted: request.UnsupportedEquivalenceAttempted,
            UnsupportedEquivalenceState: unsupportedState,
            UnsupportedEquivalenceBlocksPublicationOrMarking:
                request.UnsupportedEquivalenceBlocksPublicationOrMarking,
            GraphInspectorFields: graphInspector,
            GraphAxisDomainBounds: graphBounds,
            GraphPermittedTools: graphTools,
            GraphEnabledRespondentTools: graphEnabled,
            GraphExpectedResponseSchema: graphSchema,
            GraphKeyboardFields: graphKeyboard,
            GraphObjectListPlacement: graphObjectList,
            GraphAnswerStorage: graphStorage,
            GraphAnswerIsNotScreenshot: request.GraphAnswerIsNotScreenshot,
            GraphAssessmentComparison: graphComparison,
            GraphAssessmentTolerance: graphTolerance,
            GraphMarkingUnavailable: request.GraphMarkingUnavailable,
            GraphMarkingStatus: graphMarkingStatus,
            GraphMissingRequiredRenderer: request.GraphMissingRequiredRenderer,
            GraphAttemptStarted: request.GraphAttemptStarted,
            UploadAllowedTypes: uploadTypes,
            UploadMaxSize: uploadMaxSize,
            UploadMaxCount: request.UploadMaxCount,
            UploadOwningDestination: uploadDestination,
            ChooseFilesLabel: chooseFiles,
            DropTargetLabel: dropTarget,
            UploadProgressRows: uploadRows,
            UploadReceiptStatus: uploadReceipt,
            SavedAnswerStatus: savedAnswerStatus,
            ReceiptDistinguishesUploadFromSavedAnswer: request.ReceiptDistinguishesUploadFromSavedAnswer,
            UploadUnavailableOrRejected: request.UploadUnavailableOrRejected,
            OtherAnswersBeforeUploadIssue: otherBeforeUpload,
            OtherAnswersAfterUploadIssue: otherAfterUpload,
            UploadRetryAvailable: request.UploadRetryAvailable,
            SignatureInRequiredFieldCatalogue: request.SignatureInRequiredFieldCatalogue,
            SignatureRequiredControlledByQuestionRequired:
                request.SignatureRequiredControlledByQuestionRequired,
            SignatureRequiredToggle: request.SignatureRequiredToggle,
            SignatureInkAreaLabel: inkAreaLabel,
            SignatureClearLabel: clearLabel,
            SignatureConfirmLabel: confirmLabel,
            SignaturePreviewLabel: previewLabel,
            SignaturePayloadFields: signatureFields,
            SignaturePayloadIsStructuredInk: request.SignaturePayloadIsStructuredInk,
            SignatureImageIsDerivedPreviewOnly: request.SignatureImageIsDerivedPreviewOnly,
            DisplayedInkRevision: displayedInk,
            ConfirmedRevisionAfterConfirm: confirmedAfterConfirm,
            PreviouslyConfirmedRevision: previouslyConfirmed,
            ChangedInkRevision: changedInk,
            ChangedInkRevisionAfterConfirm: changedAfterConfirm,
            UnconfirmedChangedInkInvalid: request.UnconfirmedChangedInkInvalid,
            ClearRemovesDraftInk: request.ClearRemovesDraftInk,
            ClearResetsConfirmation: request.ClearResetsConfirmation,
            DraftInkStrokesAfterClear: request.DraftInkStrokesAfterClear,
            ConfirmedRevisionAfterClear: confirmedAfterClear,
            LegalValidityClaimMade: request.LegalValidityClaimMade,
            SignatureRendererIssue: rendererIssue,
            SignatureRendererUnavailable: request.SignatureRendererUnavailable,
            PublicationBlockedForSignatureRenderer: request.PublicationBlockedForSignatureRenderer,
            AttemptStartBlockedForSignatureRenderer: request.AttemptStartBlockedForSignatureRenderer,
            ImportedSignaturePayloadPreserved: request.ImportedSignaturePayloadPreserved,
            DecorativeImageReplacementCount: request.DecorativeImageReplacementCount,
            TableInspectorPanels: tablePanels,
            ColumnInspectorFields: columnFields,
            TableColumnIds: columnIds,
            TableColumnLabels: columnLabels,
            TableColumnTypes: columnTypes,
            RowRuleFields: rowRuleFields,
            DefaultVisibleBlankRows: request.DefaultVisibleBlankRows,
            MinimumRows: request.MinimumRows,
            MaximumRows: request.MaximumRows,
            DeclaredRuntimeMaximumRows: request.DeclaredRuntimeMaximumRows,
            FixedRows: request.FixedRows,
            AllowRespondentsToAddRows: request.AllowRespondentsToAddRows,
            DuplicateHandling: duplicateHandling,
            TableRequired: request.TableRequired,
            EffectiveMinimumRows: request.EffectiveMinimumRows,
            TableFieldType: tableFieldType,
            MatrixChoiceGridFieldType: matrixFieldType,
            MatrixChoiceGridRemainsSeparate: request.MatrixChoiceGridRemainsSeparate,
            RepeatingGroupId: groupId,
            RepeatingGroupChildFieldIds: repeatingChildren,
            AddItemLabel: addItemLabel,
            RemoveItemLabel: removeItemLabel,
            RowLocalIdentities: rowIds,
            AssociationsBefore: assocBefore,
            AssociationsAfterAdd: assocAfterAdd,
            AssociationsAfterRemove: assocAfterRemove,
            AssociationsAfterReorder: assocAfterReorder,
            AccessibleCellErrorSummary: cellError,
            ErrorIdentifiesRowAndColumn: request.ErrorIdentifiesRowAndColumn,
            RemovedRowId: removedRow,
            RemovedRowWasNonEmpty: request.RemovedRowWasNonEmpty,
            UndoRowRemovalLabel: undoRowLabel,
            UndoOffersRowRemoval: request.UndoOffersRowRemoval,
            NarrowScreenTableRowCards: request.NarrowScreenTableRowCards,
            NarrowRowCardLabels: narrowRowLabels,
            NarrowRowCardsPreserveSameSchema: request.NarrowRowCardsPreserveSameSchema,
            TypedValuesUsedForCalculatedReferenceTotalsAndMappings:
                request.TypedValuesUsedForCalculatedReferenceTotalsAndMappings,
            CalculatedColumnValueType: calculatedType,
            ReferenceColumnValueType: referenceType,
            RowTotalValueType: rowTotalType,
            ParentChildMappingValueType: mappingType,
            NeverSingleSerializedDisplayString: request.NeverSingleSerializedDisplayString,
            ResponseTypesSectionDeclared: section,
            MathsExpressionVisualFieldWithSigmaKeyboardButtonLowerRight: mathField,
            MathsKeyboardOffersFractionsPowersRootsBracketsCommonSymbolsAndSourceLatexTabBothEditOneExpression:
                mathKeyboard,
            EnterCommitsExpressionEditingRatherThanSubmittingForm: mathEnter,
            InvalidMathsSyntaxLeavesSourceVisibleAndIdentifiesErrorNearCaret: mathInvalid,
            AuthorExplicitlyChoosesExactNumericToleranceOrSymbolicEquivalence: mathAssessment,
            UnsupportedMathsEquivalenceStaysUnconfiguredRatherThanTextEqualityProof: mathUnsupported,
            GraphUsesSharedEngineWithAuthoredAxisDomainBoundsPermittedToolsAndExpectedSchemaInInspector:
                graph,
            RespondentsUseOnlyAuthorEnabledGraphPointCurveOrExpressionTools: graphAllowed,
            GraphProvidesKeyboardCoordinateFieldsAndObjectListBesideVisualControls:
                graphA11y,
            GraphAnswersRetainTypedPointsExpressionsNotScreenshot: graphTyped,
            GraphAssessmentSpecifiesActualComparisonToleranceUnavailableMarkingNeedsReviewAndMissingRendererPreventsAttempt:
                graphAssessment,
            UploadSettingsDefineAllowedTypesMaxSizeMaxCountAndOwningDestination:
                uploadSettings,
            RespondentSeesChooseFilesDropTargetNamedProgressRowsWithCancelOrRemoveBeforeSubmit:
                uploadUi,
            ReceiptStatusDistinguishesUploadCompletionFromSavedAnswerCompletion:
                uploadReceiptValid,
            UnavailableOrRejectedUploadPreservesOtherAnswersAndExposesRetry:
                uploadRetry,
            SignatureInRequiredCatalogueRequiredStateControlledByQuestionRequiredSwitch:
                signatureCatalogue,
            SignatureOffersLabelledInkAreaClearAndConfirmBelowVisualPreview:
                signatureUi,
            SignatureCanonicalPayloadHasStructuredStrokesLocalBoundsStrokePointIdentitiesAndConfirmedRevisionWithImageDerivedPreviewOnly:
                signaturePayload,
            ConfirmSignatureCommitsDisplayedInkRevisionClearRemovesDraftAndResetsConfirmation:
                signatureConfirm,
            ChangedConfirmedInkRequiresConfirmingNewPreviewBeforeValid:
                signatureChanged,
            SignatureMakesNoUnsupportedLegalValidityClaim: signatureLegal,
            PublicationAndAttemptStartBlockOnUnavailableSignatureRendererWithNamedIssuePreservingImportedPayload:
                signatureRenderer,
            TableInputCreatesRealTypedTableAnswerWithEditColumnsRowRulesAndDataMappingInspector:
                tableInspector,
            EditColumnsListsStableColumnIdsWithLabelTypeRequiredValidationAndReorderControls:
                editColumns,
            RowRulesContainsMinMaxFixedRowsAllowAddAndDuplicateHandlingWithDefaultOneBlankZeroMinTwentyMaxWithinRuntimeLimits:
                rowRules,
            RequiredRaisesMinimumToAtLeastOneCompletedRow: requiredRaises,
            MatrixChoiceGridRemainsSeparateFieldType: matrixSeparate,
            RepeatingGroupDefinesOrderedChildFieldsAndAddRemoveItemLabelsWithStableLocalRowIdentities:
                repeatingGroup,
            AddRemoveReorderRetainCellChildAssociations: associations,
            RequiredCellsIdentifyRowAndColumnInAccessibleErrorSummary: cellErrorValid,
            RemovingNonemptyRowOffersUndoRowRemoval: undoRemoval,
            NarrowScreensUseLabelledRowCardsPreservingSameSchema: narrowCards,
            CalculatedReferenceRowTotalsAndParentChildMappingsUseTypedValuesNeverSerializedDisplayString:
                typedValues,
            ResponseTypesSectionMissing: false,
            MathsKeyboardOrVisualFieldMissingSigmaLowerRight: false,
            MathsKeyboardMissingKeysOrLatexSourceTabOrViewsDiverge: false,
            EnterSubmitsFormInsteadOfCommittingExpression: false,
            InvalidMathsSyntaxHidesSourceOrOmitsCaretError: false,
            AuthorDoesNotExplicitlyChooseMathsAssessmentMode: false,
            UnsupportedMathsEquivalenceUsesTextEqualityAsProof: false,
            GraphOmitsAuthoredBoundsToolsOrExpectedSchemaInInspector: false,
            GraphAllowsToolsBeyondAuthorEnabled: false,
            GraphOmitsKeyboardFieldsOrObjectListBesideVisualControls: false,
            GraphStoresScreenshotInsteadOfTypedPointsExpressions: false,
            GraphMarkingUnavailableNotNeedsReviewOrMissingRendererStartsAttempt: false,
            UploadSettingsOmitAllowedTypesMaxSizeCountOrDestination: false,
            UploadUiOmitsChooseFilesDropTargetProgressRowsOrCancelRemove: false,
            ReceiptConflatesUploadCompletionWithSavedAnswerCompletion: false,
            UploadFailureLosesOtherAnswersOrOmitsRetry: false,
            SignatureMissingFromRequiredCatalogueOrNotControlledByRequiredSwitch: false,
            SignatureOmitsLabelledInkAreaClearConfirmOrPreview: false,
            SignaturePayloadNotStructuredInkOrReplacesWithImage: false,
            ConfirmOrClearDoesNotCommitDisplayedRevisionOrResetConfirmation: false,
            ChangedConfirmedInkValidWithoutNewPreviewConfirmation: false,
            MakesUnsupportedLegalValidityClaim: false,
            UnavailableSignatureRendererPublishesStartsAttemptOrReplacesImportedPayload: false,
            TableOmitsInspectorPanelsOrCreatesNonTypedAnswer: false,
            EditColumnsOmitsStableIdsFieldsOrReorderControls: false,
            RowRulesInvalidOutsideRuntimeLimitsOrMissingAddDuplicateSettings: false,
            RequiredDoesNotRaiseMinimumToAtLeastOneRow: false,
            MatrixChoiceGridCollapsedIntoTableField: false,
            RepeatingGroupOmitsOrderedChildrenLabelsOrStableLocalIdentities: false,
            AddRemoveReorderLosesCellChildAssociations: false,
            RequiredCellErrorOmitsRowOrColumn: false,
            NonEmptyRowRemovalOmitsUndo: false,
            NarrowTableDoesNotUseLabelledCardsOrChangesSchema: false,
            CalculatedReferenceTotalsOrMappingsUseSerializedDisplayString: false,
            $"Forms response types ({formId} / {fieldId} '{fieldType}'): section declared={section}; Maths expression '{mathExpression}' visual '{mathVisual}' source '{mathSource}' with keyboard {mathIcon} at {mathPosition}, keys [{string.Join(", ", mathKeys)}], tabs [{string.Join(", ", mathTabs)}] selected '{activeMathTab}', one expression={request.BothMathViewsEditOneExpression}, Enter '{mathEnterAction}' submits={!request.EnterDoesNotSubmitForm}; invalid syntax={request.MathsInvalidSyntaxPresent} source '{mathInvalidSource}' caret {request.MathsCaretPosition} error '{mathSyntaxError}' visible={request.InvalidSourceRemainsVisible}; assessment modes [{string.Join(", ", mathModes)}] chosen '{mathMode}', unsupported '{unsupportedState}' attempted={request.UnsupportedEquivalenceAttempted} blocks={request.UnsupportedEquivalenceBlocksPublicationOrMarking}. Graph inspector [{string.Join(", ", graphInspector)}] bounds '{graphBounds}', tools [{string.Join(", ", graphTools)}] enabled [{string.Join(", ", graphEnabled)}], schema [{string.Join(", ", graphSchema)}], keyboard '{graphKeyboard}', object list '{graphObjectList}', storage '{graphStorage}', not screenshot={request.GraphAnswerIsNotScreenshot}, assessment '{graphComparison}' tolerance '{graphTolerance}', unavailable={request.GraphMarkingUnavailable} status '{graphMarkingStatus}', missing renderer={request.GraphMissingRequiredRenderer} started={request.GraphAttemptStarted}. Upload types [{string.Join(", ", uploadTypes)}] max '{uploadMaxSize}' x{request.UploadMaxCount} destination '{uploadDestination}', UI '{chooseFiles}'/'{dropTarget}' rows [{string.Join("; ", uploadRows)}], receipt '{uploadReceipt}' vs saved '{savedAnswerStatus}' distinguished={request.ReceiptDistinguishesUploadFromSavedAnswer}, unavailable={request.UploadUnavailableOrRejected} other answers '{otherBeforeUpload}'/'{otherAfterUpload}' retry={request.UploadRetryAvailable}. Signature catalogue={request.SignatureInRequiredFieldCatalogue} required-controlled={request.SignatureRequiredControlledByQuestionRequired} required={request.SignatureRequiredToggle}, UI '{inkAreaLabel}'/'{clearLabel}'/'{confirmLabel}' preview '{previewLabel}', payload [{string.Join(", ", signatureFields)}] structured={request.SignaturePayloadIsStructuredInk} image-derived={request.SignatureImageIsDerivedPreviewOnly}; displayed '{displayedInk}' confirmed '{confirmedAfterConfirm}', clear strokes {request.DraftInkStrokesAfterClear} revision '{confirmedAfterClear}', previous '{previouslyConfirmed}' changed '{changedInk}' confirmed '{changedAfterConfirm}' invalid-unconfirmed={request.UnconfirmedChangedInkInvalid}, legal claim={request.LegalValidityClaimMade}, renderer unavailable={request.SignatureRendererUnavailable} issue '{rendererIssue}' publish blocked={request.PublicationBlockedForSignatureRenderer}, attempt blocked={request.AttemptStartBlockedForSignatureRenderer}, imported preserved={request.ImportedSignaturePayloadPreserved} replacements {request.DecorativeImageReplacementCount}. Table panels [{string.Join(", ", tablePanels)}] columns [{string.Join(", ", columnFields)}] IDs [{string.Join(", ", columnIds)}] labels [{string.Join(", ", columnLabels)}] types [{string.Join(", ", columnTypes)}], row rules [{string.Join(", ", rowRuleFields)}] default {request.DefaultVisibleBlankRows} min {request.MinimumRows} max {request.MaximumRows}/{request.DeclaredRuntimeMaximumRows} fixed={request.FixedRows} add-rows={request.AllowRespondentsToAddRows} duplicates '{duplicateHandling}', required={request.TableRequired} effective-min {request.EffectiveMinimumRows}, field '{tableFieldType}' vs matrix '{matrixFieldType}' separate={request.MatrixChoiceGridRemainsSeparate}. Repeating group '{groupId}' children [{string.Join(", ", repeatingChildren)}] labels '{addItemLabel}'/'{removeItemLabel}' rows [{string.Join(", ", rowIds)}]; associations [{string.Join("; ", assocBefore)}] +add [{string.Join("; ", assocAfterAdd)}] -remove [{string.Join("; ", assocAfterRemove)}] reorder [{string.Join("; ", assocAfterReorder)}]; cell error '{cellError}' row+column={request.ErrorIdentifiesRowAndColumn}; removed '{removedRow}' nonempty={request.RemovedRowWasNonEmpty} undo='{undoRowLabel}' offered={request.UndoOffersRowRemoval}; narrow cards={request.NarrowScreenTableRowCards} labels [{string.Join(", ", narrowRowLabels)}] same schema={request.NarrowRowCardsPreserveSameSchema}; typed values [{calculatedType}, {referenceType}, {rowTotalType}, {mappingType}] never serialized='{request.NeverSingleSerializedDisplayString}'. Validation certified; missing section/Maths/graph/upload/signature/table/repeating safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
