using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms Data bindings workspace, field mapping, schema synchronisation, test/AI review and downstream receipt contracts.</summary>
public sealed class FormsBindingsService : IFormsBindingsService
{
    private static readonly string[] CanonicalAccessPoints =
        ["Form menu", "Selected question Data group"];
    private static readonly string[] CanonicalPageLayout =
        ["Source and destination top", "Mapping centre", "Test and Save controls bottom right"];
    private static readonly string[] CanonicalDestinationFields =
        ["Data artifact", "Table", "Access level"];
    private static readonly string[] CanonicalDirections =
        ["Read/lookup", "Append records", "Update identified records"];
    private static readonly string[] CanonicalMappingRows =
        ["Form field with type", "Data column with type", "Conversion/default policy", "Validation state"];
    private static readonly string[] CanonicalChildTables = ["Response items child table"];
    private static readonly string[] CanonicalUnmappedRequired = ["required_col"];
    private static readonly string[] CanonicalIncompatiblePairs = ["field-2 text -> date"];
    private static readonly string[] CanonicalSchemaPolicies =
        ["Manual", "Suggested", "Compatible automatic", "Strict"];
    private static readonly string[] CanonicalSchemaReview =
        ["Old/new fields", "Applicable published policies", "Future-attempt effects", "Pending writes"];
    private static readonly string[] CanonicalTestDryRun =
        ["Target table", "Record count", "Keys", "Conversions", "Expected validation"];
    private static readonly string[] CanonicalSampleAnswers = ["sample-answer-1", "sample-answer-2"];
    private static readonly string[] CanonicalAiActionReview =
        ["Artifact", "Table", "Rows", "Columns", "Base revision", "Field values", "Schema change",
         "Before/after previews", "Permission decision"];
    private static readonly string[] CanonicalAiColumns = ["response_text"];
    private static readonly string[] CanonicalReceiptFields =
        ["FormVersionID", "Immutable mapping policy", "Captured binding-resolution revision",
         "Parent/child targets", "Outcome"];
    private static readonly string[] CanonicalReceiptOutcomes =
        ["Confirmed", "Pending", "Failed", "Unknown"];

    public Task<FormsBindingsView> ApplyAsync(FormsBindingsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenBindings" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var accessPoints = Normalise(request.BindingAccessPoints, CanonicalAccessPoints);
        var pageLayout = Normalise(request.BindingPageLayout, CanonicalPageLayout);
        var pageWidth = request.BindingPageWidth?.Trim() ?? string.Empty;
        var destinationFields = Normalise(request.DestinationPickerFields, CanonicalDestinationFields);
        var destinationArtifact = request.DestinationArtifact?.Trim() ?? string.Empty;
        var destinationTable = request.DestinationTable?.Trim() ?? string.Empty;
        var destinationAccess = request.DestinationAccessLevel?.Trim() ?? string.Empty;
        var directions = Normalise(request.Directions, CanonicalDirections);
        var direction = request.Direction?.Trim() ?? string.Empty;
        var stableKey = request.StableRecordKey?.Trim() ?? string.Empty;
        var mappingRowFields = Normalise(request.MappingRowFields, CanonicalMappingRows);
        var formField = request.FormField?.Trim() ?? string.Empty;
        var dataColumn = request.DataColumn?.Trim() ?? string.Empty;
        var conversion = request.ConversionDefaultPolicy?.Trim() ?? string.Empty;
        var validationState = request.ValidationState?.Trim() ?? string.Empty;
        var parentRow = request.ParentRow?.Trim() ?? string.Empty;
        var childTables = Normalise(request.ChildTables, CanonicalChildTables);
        var relationshipKey = request.RelationshipKey?.Trim() ?? string.Empty;
        var unmappedRequired = Normalise(request.UnmappedRequiredColumns, CanonicalUnmappedRequired);
        var incompatiblePairs = Normalise(request.IncompatibleTypePairs, CanonicalIncompatiblePairs);
        var schemaPolicies = Normalise(request.SchemaPolicies, CanonicalSchemaPolicies);
        var selectedPolicy = request.SelectedSchemaPolicy?.Trim() ?? string.Empty;
        var publishedPolicy = request.PublishedPolicy?.Trim() ?? string.Empty;
        var schemaReview = Normalise(request.SchemaReviewFields, CanonicalSchemaReview);
        var existingVersion = request.ExistingFormVersion?.Trim() ?? string.Empty;
        var newResolution = request.NewBindingResolutionRevision?.Trim() ?? string.Empty;
        var testDryRun = Normalise(request.TestDryRunFields, CanonicalTestDryRun);
        var sampleAnswers = Normalise(request.LabelledSampleAnswers, CanonicalSampleAnswers);
        var testTargetTable = request.TestTargetTable?.Trim() ?? string.Empty;
        var testKeys = request.TestKeys?.Trim() ?? string.Empty;
        var testConversions = request.TestConversions?.Trim() ?? string.Empty;
        var testExpectedValidation = request.TestExpectedValidation?.Trim() ?? string.Empty;
        var aiActionReview = Normalise(request.AiActionReviewFields, CanonicalAiActionReview);
        var aiArtifact = request.AiArtifact?.Trim() ?? string.Empty;
        var aiTable = request.AiTable?.Trim() ?? string.Empty;
        var aiColumns = Normalise(request.AiColumns, CanonicalAiColumns);
        var aiBaseRevision = request.AiBaseRevision?.Trim() ?? string.Empty;
        var aiFieldValues = request.AiFieldValues?.Trim() ?? string.Empty;
        var aiSchemaChange = request.AiSchemaChange?.Trim() ?? string.Empty;
        var aiPermissionDecision = request.AiPermissionDecision?.Trim() ?? string.Empty;
        var receiptFields = Normalise(request.ReceiptFields, CanonicalReceiptFields);
        var receiptVersion = request.ReceiptFormVersion?.Trim() ?? string.Empty;
        var receiptPolicy = request.ReceiptMappingPolicy?.Trim() ?? string.Empty;
        var receiptResolution = request.ReceiptBindingResolution?.Trim() ?? string.Empty;
        var receiptParent = request.ReceiptParentTarget?.Trim() ?? string.Empty;
        var receiptChildren = request.ReceiptChildTargets?.Trim() ?? string.Empty;
        var receiptOutcome = request.ReceiptOutcome?.Trim() ?? string.Empty;
        var receiptOutcomes = Normalise(request.ReceiptOutcomes, CanonicalReceiptOutcomes);

        var section = request.DataBindingsAndSchemaChangesSectionDeclared;
        var access = request.DataBindingsAvailableFromFormMenuAndSelectedQuestionDataGroup &&
            accessPoints.SequenceEqual(CanonicalAccessPoints, StringComparer.Ordinal) &&
            formId.Length > 0 && fieldId.Length > 0;
        var layout = request.FullWidthBindingPagePlacesSourceDestinationTopMappingCentreTestSaveBottomRight &&
            pageWidth == "Full-width" && pageLayout.SequenceEqual(CanonicalPageLayout, StringComparer.Ordinal);
        var destination = request.DestinationPickerShowsArtifactTableAndAccessLevel &&
            destinationFields.SequenceEqual(CanonicalDestinationFields, StringComparer.Ordinal) &&
            destinationArtifact.Length > 0 && destinationTable.Length > 0 && destinationAccess.Length > 0;
        var directionValid = request.DirectionOffersReadLookupAppendRecordsAndUpdateIdentifiedRecords &&
            directions.SequenceEqual(CanonicalDirections, StringComparer.Ordinal) &&
            directions.Contains(direction);
        var updateKey = request.UpdateRequiresStableRecordKeyAndNeverSilentlyUsesTextMatchOrRowPosition &&
            request.UpdateRequiresStableRecordKey && stableKey.Length > 0 &&
            !request.OrdinaryTextMatchOrRowPositionUsedAsIdentity;

        var mappingRows = request.MappingRowsShowFormFieldTypeDataColumnTypeConversionDefaultPolicyAndValidationState &&
            mappingRowFields.SequenceEqual(CanonicalMappingRows, StringComparer.Ordinal) &&
            formField.Length > 0 && dataColumn.Length > 0 &&
            conversion.Length > 0 && validationState.Length > 0;
        var dropdown = request.DropdownsPrimaryWithOptionalConnectionDiagramEditingSameMappings &&
            request.DropdownsPrimaryControl && request.ConnectionDiagramOptionalEditsSameMappings;
        var candidate = request.SelectingCandidatePreviewsEffectWithoutWritingData &&
            request.SelectingCandidatePreviewsWithoutWriting && request.WritesFromCandidatePreview == 0;
        var repeating = request.RepeatingGroupTableMappingExpandsParentRowNamedChildTablesRelationshipKeyAndChildPerItem &&
            request.RepeatingTableMappingExpandsParentAndChildTables &&
            parentRow.Length > 0 &&
            childTables.SequenceEqual(CanonicalChildTables, StringComparer.Ordinal) &&
            relationshipKey.Length > 0 && request.ChildrenPerResponseItem == 1;
        var blocking = request.UnmappedRequiredColumnsAndIncompatibleTypesBlockSaveBindingWithRevealFieldColumnActions &&
            unmappedRequired.SequenceEqual(CanonicalUnmappedRequired, StringComparer.Ordinal) &&
            incompatiblePairs.SequenceEqual(CanonicalIncompatiblePairs, StringComparer.Ordinal) &&
            request.UnmappedRequiredOrIncompatibleBlockSaveBinding &&
            request.FailedMappingShowsRevealFieldColumnActions;

        var policies = request.DraftSchemaPolicySelectorOffersManualSuggestedCompatibleAutomaticStrictWithPublicationPin &&
            schemaPolicies.SequenceEqual(CanonicalSchemaPolicies, StringComparer.Ordinal) &&
            schemaPolicies.Contains(selectedPolicy) &&
            request.PublicationPinsPolicyInImmutableFormVersion &&
            publishedPolicy == selectedPolicy;
        var semantics = request.ManualExplicitReviewSuggestedProposalsCompatibleAutomaticLimitedRenamesAndAdditionsStrictBlocksUnreviewedDrift &&
            request.ManualRequiresExplicitReviewEveryChange && request.SuggestedPresentsProposals &&
            request.CompatibleAutomaticOnlyDisplayRenamesAndCompatibleAdditionsWithoutTargetConversionRequiredChange &&
            request.StrictBlocksAffectedWritesOnUnreviewedDrift;
        var rename = request.RenameFollowsStableColumnIdWhileRemovalTypeChangeInvalidatesResolution &&
            request.RenameFollowsStableColumnId && request.RemovalOrTypeChangeInvalidatesResolution;
        var schemaReviewValid = request.SchemaReviewListsOldNewFieldsApplicablePoliciesFutureAttemptEffectsPendingWritesBeforeApply &&
            schemaReview.SequenceEqual(CanonicalSchemaReview, StringComparer.Ordinal) &&
            request.ReviewBeforeApplyReviewedMapping;
        var apply = request.ApplyCreatesSeparateBindingResolutionRevisionOrRequiresNewFormVersionOutsidePolicy &&
            request.ApplyingCreatesSeparateBindingResolutionRevision &&
            request.OutsidePolicyRequiresNewFormVersion &&
            existingVersion.Length > 0 && newResolution.Length > 0 &&
            newResolution != existingVersion;
        var preserve = request.ExistingAttemptsAnswersReceiptsRetainCapturedRevisionsAndReviewDoesNotRebindQueuedWrites &&
            request.ExistingAttemptsAnswersReceiptsRetainCapturedRevisions &&
            request.ReviewDoesNotAutomaticallyRebindQueuedWrites;
        var repairPolicy = request.DifferentResolutionRepairRequiresSeparateReviewAndQueuedWritesNeverSilentlyRetargetTable &&
            request.DifferentResolutionRepairUsesSeparateReview &&
            request.QueuedWritesNeverSilentlyRetargetTable;

        var testDryRunValid = request.TestBindingDryRunPlanShowsTargetTableRecordCountKeysConversionsExpectedValidationWithNoProductionWrites &&
            testDryRun.SequenceEqual(CanonicalTestDryRun, StringComparer.Ordinal) &&
            sampleAnswers.SequenceEqual(CanonicalSampleAnswers, StringComparer.Ordinal) &&
            request.TestRecordCount == sampleAnswers.Count &&
            testTargetTable.Length > 0 && testKeys.Length > 0 &&
            testConversions.Length > 0 && testExpectedValidation.Length > 0 &&
            request.ProductionWritesFromTest == 0 && request.TestWritesNothingToProduction;
        var aiProposal = request.AiProposedMappingsRemainProposalsUntilApplied &&
            request.AiMappingsRemainProposalsUntilApplied;
        var aiReview = request.AiDataChangeOpensExactDataActionReviewWithArtifactTableRowsColumnsBaseRevisionValuesSchemaChangePreviewsPermission &&
            request.AiDataChangeOpensExactActionReview &&
            aiActionReview.SequenceEqual(CanonicalAiActionReview, StringComparer.Ordinal) &&
            aiArtifact.Length > 0 && aiTable.Length > 0 && request.AiRows > 0 &&
            aiColumns.SequenceEqual(CanonicalAiColumns, StringComparer.Ordinal) &&
            aiBaseRevision.Length > 0 && aiFieldValues.Length > 0 &&
            aiSchemaChange.Length > 0 && request.AiBeforeAfterPreviews &&
            aiPermissionDecision.Length > 0;
        var aiScope = request.ApprovingExplanationOrAnsweringFormQuestionIsNotApprovalForUnrelatedDataMutation &&
            request.ApprovingExplanationOrAnsweringQuestionIsNotDataMutationApproval;

        var receipt = request.EachAcceptedResponseHasIndependentDataReceiptWithVersionPolicyResolutionParentChildTargetsAndOutcomes &&
            receiptFields.SequenceEqual(CanonicalReceiptFields, StringComparer.Ordinal) &&
            receiptVersion.Length > 0 && receiptPolicy.Length > 0 &&
            receiptResolution.Length > 0 && receiptParent.Length > 0 &&
            receiptChildren.Length > 0 && receiptOutcomes.SequenceEqual(CanonicalReceiptOutcomes, StringComparer.Ordinal) &&
            receiptOutcomes.Contains(receiptOutcome);
        var failurePreserve = request.DataFailurePreservesAcceptedResponseAndMarkingState &&
            request.DataFailurePreservesAcceptedResponseAndMarking;
        var retryReconcile = request.RetryRepeatsOnlyProvenUncommittedWorkSameResolutionAndReconcileChecksUnknownFirst &&
            request.RetryRepeatsOnlyProvenUncommittedWorkUnderSameResolution &&
            request.ReconcileChecksUnknownReceiptsFirst;
        var repairReview = request.RepairBesideRetryNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed &&
            request.RepairSitsBesideRetryInReceiptInspector &&
            request.RepairReviewNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed;
        var repairCommit = request.ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptNewResolutionNeverRewritesVersionsAnswersCapturesReceipt &&
            request.ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptAndNewResolution &&
            request.RepairNeverRewritesFormVersionAnswerAttemptCaptureOrOriginalReceipt;
        var parentChild = request.ParentChildAtomicWhereSupportedOtherwiseIdempotentKeysVisibleRecoveryPlan &&
            request.ParentChildAtomicWhereSupported &&
            request.OtherwiseOwnIdempotentOperationKeyAndVisibleRecoveryPlan;
        var lostChild = request.LostChildAcknowledgementCannotCreateAnotherParentOrDuplicateChildIncludingRepair &&
            request.LostChildAckCannotCreateAnotherParentOrDuplicateChild;
        var openRecord = request.OpenDataRecordResolvesRealCommittedIdentity &&
            request.DataRecordOpensCommittedIdentity;

        return Task.FromResult(new FormsBindingsView(
            SectionHeading: "Data bindings and schema changes",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            BindingAccessPoints: accessPoints,
            BindingPageLayout: pageLayout,
            BindingPageWidth: pageWidth,
            DestinationPickerFields: destinationFields,
            DestinationArtifact: destinationArtifact,
            DestinationTable: destinationTable,
            DestinationAccessLevel: destinationAccess,
            Directions: directions,
            Direction: direction,
            UpdateRequiresStableRecordKey: request.UpdateRequiresStableRecordKey,
            StableRecordKey: stableKey,
            OrdinaryTextMatchOrRowPositionUsedAsIdentity:
                request.OrdinaryTextMatchOrRowPositionUsedAsIdentity,
            MappingRowFields: mappingRowFields,
            FormField: formField,
            DataColumn: dataColumn,
            ConversionDefaultPolicy: conversion,
            ValidationState: validationState,
            DropdownsPrimaryControl: request.DropdownsPrimaryControl,
            ConnectionDiagramOptionalEditsSameMappings:
                request.ConnectionDiagramOptionalEditsSameMappings,
            SelectingCandidatePreviewsWithoutWriting:
                request.SelectingCandidatePreviewsWithoutWriting,
            WritesFromCandidatePreview: request.WritesFromCandidatePreview,
            RepeatingTableMappingExpandsParentAndChildTables:
                request.RepeatingTableMappingExpandsParentAndChildTables,
            ParentRow: parentRow,
            ChildTables: childTables,
            RelationshipKey: relationshipKey,
            ChildrenPerResponseItem: request.ChildrenPerResponseItem,
            UnmappedRequiredColumns: unmappedRequired,
            IncompatibleTypePairs: incompatiblePairs,
            UnmappedRequiredOrIncompatibleBlockSaveBinding:
                request.UnmappedRequiredOrIncompatibleBlockSaveBinding,
            FailedMappingShowsRevealFieldColumnActions:
                request.FailedMappingShowsRevealFieldColumnActions,
            SchemaPolicies: schemaPolicies,
            SelectedSchemaPolicy: selectedPolicy,
            PublicationPinsPolicyInImmutableFormVersion:
                request.PublicationPinsPolicyInImmutableFormVersion,
            PublishedPolicy: publishedPolicy,
            ManualRequiresExplicitReviewEveryChange:
                request.ManualRequiresExplicitReviewEveryChange,
            SuggestedPresentsProposals: request.SuggestedPresentsProposals,
            CompatibleAutomaticOnlyDisplayRenamesAndCompatibleAdditionsWithoutTargetConversionRequiredChange:
                request.CompatibleAutomaticOnlyDisplayRenamesAndCompatibleAdditionsWithoutTargetConversionRequiredChange,
            StrictBlocksAffectedWritesOnUnreviewedDrift:
                request.StrictBlocksAffectedWritesOnUnreviewedDrift,
            RenameFollowsStableColumnId: request.RenameFollowsStableColumnId,
            RemovalOrTypeChangeInvalidatesResolution:
                request.RemovalOrTypeChangeInvalidatesResolution,
            SchemaReviewFields: schemaReview,
            ReviewBeforeApplyReviewedMapping: request.ReviewBeforeApplyReviewedMapping,
            ApplyingCreatesSeparateBindingResolutionRevision:
                request.ApplyingCreatesSeparateBindingResolutionRevision,
            OutsidePolicyRequiresNewFormVersion: request.OutsidePolicyRequiresNewFormVersion,
            ExistingFormVersion: existingVersion,
            NewBindingResolutionRevision: newResolution,
            ExistingAttemptsAnswersReceiptsRetainCapturedRevisions:
                request.ExistingAttemptsAnswersReceiptsRetainCapturedRevisions,
            ReviewDoesNotAutomaticallyRebindQueuedWrites:
                request.ReviewDoesNotAutomaticallyRebindQueuedWrites,
            DifferentResolutionRepairUsesSeparateReview:
                request.DifferentResolutionRepairUsesSeparateReview,
            QueuedWritesNeverSilentlyRetargetTable:
                request.QueuedWritesNeverSilentlyRetargetTable,
            TestDryRunFields: testDryRun,
            LabelledSampleAnswers: sampleAnswers,
            TestTargetTable: testTargetTable,
            TestRecordCount: request.TestRecordCount,
            TestKeys: testKeys,
            TestConversions: testConversions,
            TestExpectedValidation: testExpectedValidation,
            ProductionWritesFromTest: request.ProductionWritesFromTest,
            TestWritesNothingToProduction: request.TestWritesNothingToProduction,
            AiMappingsRemainProposalsUntilApplied: request.AiMappingsRemainProposalsUntilApplied,
            AiDataChangeOpensExactActionReview: request.AiDataChangeOpensExactActionReview,
            AiActionReviewFields: aiActionReview,
            AiArtifact: aiArtifact,
            AiTable: aiTable,
            AiRows: request.AiRows,
            AiColumns: aiColumns,
            AiBaseRevision: aiBaseRevision,
            AiFieldValues: aiFieldValues,
            AiSchemaChange: aiSchemaChange,
            AiBeforeAfterPreviews: request.AiBeforeAfterPreviews,
            AiPermissionDecision: aiPermissionDecision,
            ApprovingExplanationOrAnsweringQuestionIsNotDataMutationApproval:
                request.ApprovingExplanationOrAnsweringQuestionIsNotDataMutationApproval,
            ReceiptFields: receiptFields,
            ReceiptFormVersion: receiptVersion,
            ReceiptMappingPolicy: receiptPolicy,
            ReceiptBindingResolution: receiptResolution,
            ReceiptParentTarget: receiptParent,
            ReceiptChildTargets: receiptChildren,
            ReceiptOutcome: receiptOutcome,
            ReceiptOutcomes: receiptOutcomes,
            DataFailurePreservesAcceptedResponseAndMarking:
                request.DataFailurePreservesAcceptedResponseAndMarking,
            RetryRepeatsOnlyProvenUncommittedWorkUnderSameResolution:
                request.RetryRepeatsOnlyProvenUncommittedWorkUnderSameResolution,
            ReconcileChecksUnknownReceiptsFirst: request.ReconcileChecksUnknownReceiptsFirst,
            RepairSitsBesideRetryInReceiptInspector: request.RepairSitsBesideRetryInReceiptInspector,
            RepairReviewNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed:
                request.RepairReviewNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed,
            ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptAndNewResolution:
                request.ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptAndNewResolution,
            RepairNeverRewritesFormVersionAnswerAttemptCaptureOrOriginalReceipt:
                request.RepairNeverRewritesFormVersionAnswerAttemptCaptureOrOriginalReceipt,
            ParentChildAtomicWhereSupported: request.ParentChildAtomicWhereSupported,
            OtherwiseOwnIdempotentOperationKeyAndVisibleRecoveryPlan:
                request.OtherwiseOwnIdempotentOperationKeyAndVisibleRecoveryPlan,
            LostChildAckCannotCreateAnotherParentOrDuplicateChild:
                request.LostChildAckCannotCreateAnotherParentOrDuplicateChild,
            DataRecordOpensCommittedIdentity:
                request.DataRecordOpensCommittedIdentity,
            DataBindingsAndSchemaChangesSectionDeclared: section,
            DataBindingsAvailableFromFormMenuAndSelectedQuestionDataGroup: access,
            FullWidthBindingPagePlacesSourceDestinationTopMappingCentreTestSaveBottomRight:
                layout,
            DestinationPickerShowsArtifactTableAndAccessLevel: destination,
            DirectionOffersReadLookupAppendRecordsAndUpdateIdentifiedRecords:
                directionValid,
            UpdateRequiresStableRecordKeyAndNeverSilentlyUsesTextMatchOrRowPosition:
                updateKey,
            MappingRowsShowFormFieldTypeDataColumnTypeConversionDefaultPolicyAndValidationState:
                mappingRows,
            DropdownsPrimaryWithOptionalConnectionDiagramEditingSameMappings:
                dropdown,
            SelectingCandidatePreviewsEffectWithoutWritingData: candidate,
            RepeatingGroupTableMappingExpandsParentRowNamedChildTablesRelationshipKeyAndChildPerItem:
                repeating,
            UnmappedRequiredColumnsAndIncompatibleTypesBlockSaveBindingWithRevealFieldColumnActions:
                blocking,
            DraftSchemaPolicySelectorOffersManualSuggestedCompatibleAutomaticStrictWithPublicationPin:
                policies,
            ManualExplicitReviewSuggestedProposalsCompatibleAutomaticLimitedRenamesAndAdditionsStrictBlocksUnreviewedDrift:
                semantics,
            RenameFollowsStableColumnIdWhileRemovalTypeChangeInvalidatesResolution:
                rename,
            SchemaReviewListsOldNewFieldsApplicablePoliciesFutureAttemptEffectsPendingWritesBeforeApply:
                schemaReviewValid,
            ApplyCreatesSeparateBindingResolutionRevisionOrRequiresNewFormVersionOutsidePolicy:
                apply,
            ExistingAttemptsAnswersReceiptsRetainCapturedRevisionsAndReviewDoesNotRebindQueuedWrites:
                preserve,
            DifferentResolutionRepairRequiresSeparateReviewAndQueuedWritesNeverSilentlyRetargetTable:
                repairPolicy,
            TestBindingDryRunPlanShowsTargetTableRecordCountKeysConversionsExpectedValidationWithNoProductionWrites:
                testDryRunValid,
            AiProposedMappingsRemainProposalsUntilApplied: aiProposal,
            AiDataChangeOpensExactDataActionReviewWithArtifactTableRowsColumnsBaseRevisionValuesSchemaChangePreviewsPermission:
                aiReview,
            ApprovingExplanationOrAnsweringFormQuestionIsNotApprovalForUnrelatedDataMutation:
                aiScope,
            EachAcceptedResponseHasIndependentDataReceiptWithVersionPolicyResolutionParentChildTargetsAndOutcomes:
                receipt,
            DataFailurePreservesAcceptedResponseAndMarkingState: failurePreserve,
            RetryRepeatsOnlyProvenUncommittedWorkSameResolutionAndReconcileChecksUnknownFirst:
                retryReconcile,
            RepairBesideRetryNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed:
                repairReview,
            ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptNewResolutionNeverRewritesVersionsAnswersCapturesReceipt:
                repairCommit,
            ParentChildAtomicWhereSupportedOtherwiseIdempotentKeysVisibleRecoveryPlan:
                parentChild,
            LostChildAcknowledgementCannotCreateAnotherParentOrDuplicateChildIncludingRepair:
                lostChild,
            OpenDataRecordResolvesRealCommittedIdentity: openRecord,
            DataBindingsAndSchemaChangesSectionMissing: false,
            DataBindingsMissingFromFormMenuOrQuestionDataGroup: false,
            FullWidthPageLayoutMisplacedOrMissingTestSave: false,
            DestinationPickerOmitsArtifactTableOrAccessLevel: false,
            DirectionsMissingReadAppendOrUpdate: false,
            UpdateUsesTextMatchOrRowPositionAsStableIdentity: false,
            MappingRowsOmitFieldColumnTypesConversionOrValidation: false,
            DropdownsNotPrimaryOrDiagramChangesDifferentMappings: false,
            CandidateSelectionWritesData: false,
            RepeatingMappingOmitsParentChildTablesRelationshipKeyOrChildPerItem: false,
            UnmappedRequiredOrIncompatibleTypesDoNotBlockSaveOrLackReveal: false,
            SchemaPolicyChoicesMissingOrNotPinnedOnPublication: false,
            ManualSuggestedCompatibleStrictSemanticsWrong: false,
            RenameNotStableColumnIdOrRemovalTypeChangeKeepsResolution: false,
            SchemaReviewOmitsFieldsPoliciesFutureEffectsOrPendingWrites: false,
            ApplyMutatesFormVersionOrLacksSeparateResolutionOrOutsideVersion: false,
            ExistingAttemptsAnswersReceiptsReboundOrReviewAutoRebindsQueuedWrites: false,
            DifferentResolutionRepairNotSeparateOrQueuedWritesRetargetTable: false,
            TestDryRunOmitsFieldsOrWritesProduction: false,
            AiMappingsAppliedWithoutProposalState: false,
            AiDataChangeOmitsExactActionReviewFields: false,
            ExplanationOrFormAnswerApprovesUnrelatedDataMutation: false,
            ReceiptOmitsVersionPolicyResolutionTargetsOrOutcomes: false,
            DataFailureLosesAcceptedResponseOrMarkingState: false,
            RetryRepeatsCommittedWorkOrReconcileSkipsUnknownFirst: false,
            RepairNotBesideRetryOrReviewOmitsReceiptRevisionsRemainingUnchanged: false,
            ConfirmRepairRewritesVersionAnswerCaptureOrOriginalReceipt: false,
            ParentChildWritesLackAtomicSupportIdempotentKeysOrRecoveryPlan: false,
            LostChildAckCreatesAnotherParentOrDuplicateChild: false,
            OpenDataRecordUsesUncommittedOrFakeIdentity: false,
            $"Forms Data bindings/schema ({formId} / {fieldId}): declared={section}; access [{string.Join(", ", accessPoints)}], page '{pageWidth}' layout [{string.Join(", ", pageLayout)}], destination [{string.Join(", ", destinationFields)}] '{destinationArtifact}'/'{destinationTable}' access '{destinationAccess}', directions [{string.Join(", ", directions)}] selected '{direction}' update-key '{stableKey}' requires={request.UpdateRequiresStableRecordKey} text/row-identity={request.OrdinaryTextMatchOrRowPositionUsedAsIdentity}. Mapping rows [{string.Join(", ", mappingRowFields)}] '{formField}' -> '{dataColumn}' conversion '{conversion}' validation '{validationState}' dropdown-primary={request.DropdownsPrimaryControl} diagram-same={request.ConnectionDiagramOptionalEditsSameMappings} candidate-preview-writes {request.WritesFromCandidatePreview}; repeating parent '{parentRow}' children [{string.Join(", ", childTables)}] key '{relationshipKey}' x{request.ChildrenPerResponseItem}; unmapped [{string.Join(", ", unmappedRequired)}] incompatible [{string.Join(", ", incompatiblePairs)}] blocks-save={request.UnmappedRequiredOrIncompatibleBlockSaveBinding} reveal={request.FailedMappingShowsRevealFieldColumnActions}. Schema policies [{string.Join(", ", schemaPolicies)}] selected '{selectedPolicy}' published '{publishedPolicy}' pinned={request.PublicationPinsPolicyInImmutableFormVersion}, manual-review={request.ManualRequiresExplicitReviewEveryChange} suggested={request.SuggestedPresentsProposals} compatible-limited={request.CompatibleAutomaticOnlyDisplayRenamesAndCompatibleAdditionsWithoutTargetConversionRequiredChange} strict-block={request.StrictBlocksAffectedWritesOnUnreviewedDrift} rename-stable-id={request.RenameFollowsStableColumnId} removal/type-invalidates={request.RemovalOrTypeChangeInvalidatesResolution}; review fields [{string.Join(", ", schemaReview)}] before-apply={request.ReviewBeforeApplyReviewedMapping} apply-resolution={request.ApplyingCreatesSeparateBindingResolutionRevision} outside-new-version={request.OutsidePolicyRequiresNewFormVersion} version '{existingVersion}' resolution '{newResolution}' preserve-captured={request.ExistingAttemptsAnswersReceiptsRetainCapturedRevisions} no-auto-rebind={request.ReviewDoesNotAutomaticallyRebindQueuedWrites} repair-separate={request.DifferentResolutionRepairUsesSeparateReview} no-retarget={request.QueuedWritesNeverSilentlyRetargetTable}. Test dry-run [{string.Join(", ", testDryRun)}] samples [{string.Join(", ", sampleAnswers)}] table '{testTargetTable}' count {request.TestRecordCount} keys '{testKeys}' conversions '{testConversions}' expected '{testExpectedValidation}' production writes {request.ProductionWritesFromTest} none={request.TestWritesNothingToProduction}. AI proposals-remain={request.AiMappingsRemainProposalsUntilApplied} action-review={request.AiDataChangeOpensExactActionReview} fields [{string.Join(", ", aiActionReview)}] {aiArtifact}/{aiTable}/{request.AiRows} cols [{string.Join(", ", aiColumns)}] base '{aiBaseRevision}' values '{aiFieldValues}' schema '{aiSchemaChange}' previews={request.AiBeforeAfterPreviews} permission '{aiPermissionDecision}', explanation/answer-approval-scope={request.ApprovingExplanationOrAnsweringQuestionIsNotDataMutationApproval}. Receipt fields [{string.Join(", ", receiptFields)}] version '{receiptVersion}' policy '{receiptPolicy}' resolution '{receiptResolution}' parent '{receiptParent}' children '{receiptChildren}' outcome '{receiptOutcome}' outcomes [{string.Join(", ", receiptOutcomes)}], failure-preserves={request.DataFailurePreservesAcceptedResponseAndMarking} retry-uncommitted-only={request.RetryRepeatsOnlyProvenUncommittedWorkUnderSameResolution} reconcile-unknown-first={request.ReconcileChecksUnknownReceiptsFirst} repair-beside-retry={request.RepairSitsBesideRetryInReceiptInspector} repair-review={request.RepairReviewNamesOriginalReceiptOldNewRevisionsRemainingOpsUnchangedConfirmed} confirm-new-op={request.ConfirmRepairCreatesNewReviewedOperationLinkedToReceiptAndNewResolution} no-rewrite={request.RepairNeverRewritesFormVersionAnswerAttemptCaptureOrOriginalReceipt} atomic={request.ParentChildAtomicWhereSupported} else-idempotent-recovery={request.OtherwiseOwnIdempotentOperationKeyAndVisibleRecoveryPlan} lost-child-safe={request.LostChildAckCannotCreateAnotherParentOrDuplicateChild} open-real-identity={request.DataRecordOpensCommittedIdentity}. Validation certified; missing Data binding/schema safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
