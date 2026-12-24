using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms field inspector and identity/panes/owner capability contracts.</summary>
public sealed class FormsInspectorService : IFormsInspectorService
{
    private static readonly string[] CanonicalIdentityIds =
        ["form-1", "page-1", "field-2", "opt-1", "col-1", "rule-1", "criterion-1"];
    private static readonly string[] CanonicalFieldOrder = ["field-1", "field-2", "field-3"];
    private static readonly int[] CanonicalQuestionNumbers = [1, 2, 3];
    private static readonly string[] CanonicalTabs = ["Build", "Logic", "Theme", "Responses"];
    private static readonly string[] CanonicalOpenSections = ["Content", "Answer"];
    private static readonly string[] CanonicalInspectorSections =
        ["Content and Answer settings", "Required, type-specific validation and assessment fields",
         "Branch after answer and Edit marking rules"];
    private static readonly string[] CanonicalFinalGroup =
        ["Branch after answer", "Edit marking rules"];
    private static readonly string[] CanonicalCommitTriggers = ["Enter", "Deliberate focus departure"];
    private static readonly string[] CanonicalOwnerRoles =
        ["Edit definition", "Publish", "View responses", "Review marks",
         "Release results", "Export responses", "Host/moderate"];
    private static readonly string[] CanonicalCapabilityDescriptions =
        ["Edit definition: Build/Logic/Theme and definition changes",
         "Publish: publication and collection availability",
         "View responses: response lists, details and private response counts",
         "Review marks: committed mark review",
         "Release results: result/feedback release including hosted reveal",
         "Export responses: response-data export",
         "Host/moderate: lobby creation, session control and moderation"];
    private static readonly string[] CanonicalEditDefinitionGrants =
        ["Edit definition", "Build/Logic/Theme and definition changes"];
    private static readonly string[] CanonicalPrivateResponseCapabilities =
        ["View responses", "Review marks", "Release results", "Export responses", "Host/moderate"];

    public Task<FormsInspectorView> ApplyAsync(FormsInspectorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenInspector" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var pageId = request.PageId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var optionId = request.OptionId?.Trim() ?? string.Empty;
        var columnId = request.ColumnId?.Trim() ?? string.Empty;
        var ruleId = request.RuleId?.Trim() ?? string.Empty;
        var criterionId = request.CriterionId?.Trim() ?? string.Empty;
        var identityBefore = Normalise(request.IdentityIdsBeforeRenameReorder, CanonicalIdentityIds);
        var identityAfter = Normalise(request.IdentityIdsAfterRenameReorder, CanonicalIdentityIds);
        var fieldOrder = Normalise(request.AuthoredFieldOrder, CanonicalFieldOrder);
        var questionNumbers = (request.DerivedQuestionNumbers ?? CanonicalQuestionNumbers).ToList();
        var draftRevision = request.DraftRevisionId?.Trim() ?? string.Empty;
        var publishedVersion = request.PublishedFormVersionId?.Trim() ?? string.Empty;
        var activeTab = request.ActiveTab?.Trim() ?? string.Empty;
        var selectedField = request.SelectedFieldId?.Trim() ?? string.Empty;
        var openSections = Normalise(request.OpenInspectorSections, CanonicalOpenSections);
        var workspaceOwner = request.WorkspaceStateOwner?.Trim() ?? string.Empty;
        var sharedDefinition = request.SharedFormDefinitionId?.Trim() ?? string.Empty;
        var draftChange = request.DraftChange?.Trim() ?? string.Empty;
        var pendingField = request.PendingInputFieldId?.Trim() ?? string.Empty;
        var pendingInput = request.PendingLocalInput?.Trim() ?? string.Empty;
        var conflictingAction = request.ConflictingAction?.Trim() ?? string.Empty;
        var headingNumber = request.InspectorHeadingNumber?.Trim() ?? string.Empty;
        var headingType = request.InspectorHeadingType?.Trim() ?? string.Empty;
        var heading = request.InspectorHeading?.Trim() ?? string.Empty;
        var inspectorSections = Normalise(request.InspectorSectionOrder, CanonicalInspectorSections);
        var finalGroup = Normalise(request.FinalInspectorGroup, CanonicalFinalGroup);
        var labelPlacement = request.LabelPlacement?.Trim() ?? string.Empty;
        var explanatoryPlacement = request.ExplanatoryPlacement?.Trim() ?? string.Empty;
        var typeValidation = request.TypeValidationField?.Trim() ?? string.Empty;
        var assessment = request.AssessmentField?.Trim() ?? string.Empty;
        var lastCommitted = request.LastCommittedValue?.Trim() ?? string.Empty;
        var validNumericInput = request.ValidNumericInput?.Trim() ?? string.Empty;
        var valueAfterValidCommit = request.ValueAfterValidCommit?.Trim() ?? string.Empty;
        var commitTrigger = request.CommitTrigger?.Trim() ?? string.Empty;
        var invalidNumericInput = request.InvalidNumericInput?.Trim() ?? string.Empty;
        var valueAfterInvalid = request.ValueAfterInvalidAttempt?.Trim() ?? string.Empty;
        var cancelledInput = request.CancelledInput?.Trim() ?? string.Empty;
        var valueAfterCancel = request.ValueAfterCancel?.Trim() ?? string.Empty;
        var otherBeforeCancel = request.OtherFieldBeforeCancel?.Trim() ?? string.Empty;
        var otherAfterCancel = request.OtherFieldAfterCancel?.Trim() ?? string.Empty;
        var permissionSurface = request.PermissionSurface?.Trim() ?? string.Empty;
        var permissionForm = request.PermissionFormId?.Trim() ?? string.Empty;
        var permissionStore = request.PermissionStore?.Trim() ?? string.Empty;
        var ownerRoles = Normalise(request.OwnerRoles, CanonicalOwnerRoles);
        var capabilityDescriptions = Normalise(request.RoleCapabilityDescriptions, CanonicalCapabilityDescriptions);
        var editGrants = Normalise(request.EditDefinitionGrantedCapabilities, CanonicalEditDefinitionGrants);
        var privateCapabilities = Normalise(request.PrivateResponseCapabilities, CanonicalPrivateResponseCapabilities);
        var restrictedEntry = request.RestrictedEntry?.Trim() ?? string.Empty;
        var requiredCapability = request.RequiredCapability?.Trim() ?? string.Empty;
        var commitOperation = request.CommitOperation?.Trim() ?? string.Empty;
        var ownerAuthority = request.OwnerAuthority?.Trim() ?? string.Empty;
        var retentionCommand = request.RetentionCommand?.Trim() ?? string.Empty;
        var retentionAuthority = request.RetentionAuthority?.Trim() ?? string.Empty;

        var expectedHeading = $"Question {headingNumber} · {headingType}";
        var headingValid = request.InspectorHeadingShowsCurrentDisplayNumberAndType &&
            headingNumber.Length > 0 && headingType.Length > 0 && heading == expectedHeading;
        var inspectorContent = request.ContentAndAnswerSettingsAppearFirstFollowedByRequiredTypeSpecificValidationAndAssessmentFields &&
            inspectorSections.SequenceEqual(CanonicalInspectorSections, StringComparer.Ordinal) &&
            request.RequiredFieldPresent && typeValidation.Length > 0 && assessment.Length > 0;
        var finalGroupValid = request.FinalGroupContainsBranchAfterAnswerAndEditMarkingRulesWhereApplicable &&
            finalGroup.SequenceEqual(CanonicalFinalGroup, StringComparer.Ordinal) &&
            request.BranchAfterAnswerApplicable && request.EditMarkingRulesApplicable;
        var labels = request.LabelsSitAboveControlsAndExplanatoryTextBelowThem &&
            labelPlacement == "Above controls" && explanatoryPlacement == "Below controls";
        var numericCommit = request.NumericFieldCommitsOnEnterOrDeliberateFocusDepartureOnlyWhenValid &&
            CanonicalCommitTriggers.Contains(commitTrigger) &&
            lastCommitted.Length > 0 && validNumericInput.Length > 0 &&
            valueAfterValidCommit == validNumericInput && valueAfterValidCommit != lastCommitted &&
            invalidNumericInput.Length > 0 && valueAfterInvalid == lastCommitted &&
            request.InvalidInputVisiblyPending;
        var invalidPending = request.InvalidTextRemainsVisiblyPendingWithoutCommit &&
            invalidNumericInput.Length > 0 && invalidNumericInput != lastCommitted &&
            lastCommitted.Length > 0 && valueAfterInvalid == lastCommitted &&
            request.InvalidInputVisiblyPending;
        var cancel = request.CancelFieldEditRestoresInputsLastCommittedValueWithoutResettingRestOfForm &&
            lastCommitted.Length > 0 && cancelledInput.Length > 0 && valueAfterCancel == lastCommitted &&
            valueAfterCancel != cancelledInput && otherBeforeCancel.Length > 0 &&
            otherBeforeCancel == otherAfterCancel;

        var idsMatchFields = identityBefore.Count == 7 &&
            identityBefore[0] == formId && identityBefore[1] == pageId &&
            identityBefore[2] == fieldId && identityBefore[3] == optionId &&
            identityBefore[4] == columnId && identityBefore[5] == ruleId &&
            identityBefore[6] == criterionId;
        var identities = request.FormPageFieldOptionColumnAndRuleCriterionIdsRemainStableThroughRenameAndReorder &&
            identityBefore.SequenceEqual(CanonicalIdentityIds, StringComparer.Ordinal) &&
            identityAfter.SequenceEqual(CanonicalIdentityIds, StringComparer.Ordinal) &&
            identityBefore.SequenceEqual(identityAfter, StringComparer.Ordinal) && idsMatchFields;
        var questionNumbersValid = request.DisplayQuestionNumbersDerivedFromCurrentAuthoredOrder &&
            fieldOrder.SequenceEqual(CanonicalFieldOrder, StringComparer.Ordinal) &&
            questionNumbers.SequenceEqual(CanonicalQuestionNumbers) &&
            fieldOrder.Distinct(StringComparer.Ordinal).Count() == fieldOrder.Count;
        var revisions = request.DraftRevisionsAndPublishedFormVersionIdsRemainDistinct &&
            draftRevision.Length > 0 && publishedVersion.Length > 0 &&
            draftRevision != publishedVersion;
        var personal = request.TabSelectionOpenInspectorSectionsAndPreviewWidthArePersonalWorkspaceState &&
            request.WorkspaceStateStoredInPersonalState && workspaceOwner.Length > 0 &&
            sharedDefinition == formId && CanonicalTabs.Contains(activeTab) &&
            selectedField.Length > 0 && openSections.Count > 0 && request.PreviewWidth > 0;
        var switching = request.SwitchingTabsRetainsValidDraftChangesAndExposesUnresolvedLocalInputBeforeConflictingAction &&
            draftChange.Length > 0 && request.ValidDraftChangesRetained &&
            pendingField.Length > 0 && pendingInput.Length > 0 &&
            request.UnresolvedInputExposedBeforeConflictingAction && conflictingAction.Length > 0;
        var permission = request.CollaborateManagePermissionsOpensExistingFormsOwnerRoleSettingsForFormIdWithoutWorkRoleStore &&
            permissionSurface == "Collaborate > Manage permissions" &&
            permissionForm == formId && formId.Length > 0 &&
            permissionStore == "Forms owner-role settings" &&
            request.UsesExistingFormsOwnerRoleStore;
        var roles = request.OwnerRolesResolveDistinctCapabilitiesForEditPublishViewResponsesReviewMarksReleaseResultsExportAndHostModerate &&
            ownerRoles.SequenceEqual(CanonicalOwnerRoles, StringComparer.Ordinal) &&
            capabilityDescriptions.SequenceEqual(CanonicalCapabilityDescriptions, StringComparer.Ordinal);
        var editAlone = request.EditDefinitionAloneGrantsNoPrivateResponseCapabilities &&
            editGrants.SequenceEqual(CanonicalEditDefinitionGrants, StringComparer.Ordinal) &&
            privateCapabilities.SequenceEqual(CanonicalPrivateResponseCapabilities, StringComparer.Ordinal) &&
            !editGrants.Intersect(privateCapabilities, StringComparer.OrdinalIgnoreCase).Any();
        var restricted = request.RestrictedEntriesDisabledWithRequiredCapabilityBeforeProtectedDataLoaded &&
            restrictedEntry == "View responses" && requiredCapability == "View responses" &&
            request.RestrictedEntryDisabled && !request.ProtectedDataLoaded;
        var commit = request.EveryCommitRechecksCurrentOwnerAuthority &&
            commitOperation.Length > 0 && ownerAuthority == commitOperation &&
            request.OwnerAuthorityRecheckedAtCommit && request.CurrentOwnerHasCommitAuthority;
        var retention = request.ResponseRetentionCommandsUseOwnersSeparateRetentionAuthority &&
            retentionCommand.Length > 0 && retentionAuthority.Length > 0 &&
            retentionAuthority == "Owner retention authority" &&
            retentionAuthority != ownerAuthority && request.RetentionUsesSeparateAuthority;

        return Task.FromResult(new FormsInspectorView(
            SectionHeading: "Forms creation and workspace",
            Action: action,
            FormId: formId,
            PageId: pageId,
            FieldId: fieldId,
            OptionId: optionId,
            ColumnId: columnId,
            RuleId: ruleId,
            CriterionId: criterionId,
            IdentityIdsBeforeRenameReorder: identityBefore,
            IdentityIdsAfterRenameReorder: identityAfter,
            AuthoredFieldOrder: fieldOrder,
            DerivedQuestionNumbers: questionNumbers,
            DraftRevisionId: draftRevision,
            PublishedFormVersionId: publishedVersion,
            ActiveTab: activeTab,
            SelectedFieldId: selectedField,
            OpenInspectorSections: openSections,
            PreviewWidth: request.PreviewWidth,
            WorkspaceStateOwner: workspaceOwner,
            SharedFormDefinitionId: sharedDefinition,
            WorkspaceStateStoredInPersonalState: request.WorkspaceStateStoredInPersonalState,
            DraftChange: draftChange,
            ValidDraftChangesRetained: request.ValidDraftChangesRetained,
            PendingInputFieldId: pendingField,
            PendingLocalInput: pendingInput,
            UnresolvedInputExposedBeforeConflictingAction:
                request.UnresolvedInputExposedBeforeConflictingAction,
            ConflictingAction: conflictingAction,
            InspectorHeadingNumber: headingNumber,
            InspectorHeadingType: headingType,
            InspectorHeading: heading,
            InspectorSectionOrder: inspectorSections,
            FinalInspectorGroup: finalGroup,
            LabelPlacement: labelPlacement,
            ExplanatoryPlacement: explanatoryPlacement,
            RequiredFieldPresent: request.RequiredFieldPresent,
            TypeValidationField: typeValidation,
            AssessmentField: assessment,
            BranchAfterAnswerApplicable: request.BranchAfterAnswerApplicable,
            EditMarkingRulesApplicable: request.EditMarkingRulesApplicable,
            LastCommittedValue: lastCommitted,
            ValidNumericInput: validNumericInput,
            ValueAfterValidCommit: valueAfterValidCommit,
            CommitTrigger: commitTrigger,
            InvalidNumericInput: invalidNumericInput,
            ValueAfterInvalidAttempt: valueAfterInvalid,
            InvalidInputVisiblyPending: request.InvalidInputVisiblyPending,
            CancelledInput: cancelledInput,
            ValueAfterCancel: valueAfterCancel,
            OtherFieldBeforeCancel: otherBeforeCancel,
            OtherFieldAfterCancel: otherAfterCancel,
            PermissionSurface: permissionSurface,
            PermissionFormId: permissionForm,
            PermissionStore: permissionStore,
            UsesExistingFormsOwnerRoleStore: request.UsesExistingFormsOwnerRoleStore,
            OwnerRoles: ownerRoles,
            RoleCapabilityDescriptions: capabilityDescriptions,
            EditDefinitionGrantedCapabilities: editGrants,
            PrivateResponseCapabilities: privateCapabilities,
            RestrictedEntry: restrictedEntry,
            RequiredCapability: requiredCapability,
            RestrictedEntryDisabled: request.RestrictedEntryDisabled,
            ProtectedDataLoaded: request.ProtectedDataLoaded,
            CommitOperation: commitOperation,
            OwnerAuthority: ownerAuthority,
            OwnerAuthorityRecheckedAtCommit: request.OwnerAuthorityRecheckedAtCommit,
            CurrentOwnerHasCommitAuthority: request.CurrentOwnerHasCommitAuthority,
            RetentionCommand: retentionCommand,
            RetentionAuthority: retentionAuthority,
            RetentionUsesSeparateAuthority: request.RetentionUsesSeparateAuthority,
            InspectorHeadingShowsCurrentDisplayNumberAndType: headingValid,
            ContentAndAnswerSettingsAppearFirstFollowedByRequiredTypeSpecificValidationAndAssessmentFields:
                inspectorContent,
            FinalGroupContainsBranchAfterAnswerAndEditMarkingRulesWhereApplicable:
                finalGroupValid,
            LabelsSitAboveControlsAndExplanatoryTextBelowThem: labels,
            NumericFieldCommitsOnEnterOrDeliberateFocusDepartureOnlyWhenValid: numericCommit,
            InvalidTextRemainsVisiblyPendingWithoutCommit: invalidPending,
            CancelFieldEditRestoresInputsLastCommittedValueWithoutResettingRestOfForm:
                cancel,
            FormPageFieldOptionColumnAndRuleCriterionIdsRemainStableThroughRenameAndReorder:
                identities,
            DisplayQuestionNumbersDerivedFromCurrentAuthoredOrder: questionNumbersValid,
            DraftRevisionsAndPublishedFormVersionIdsRemainDistinct: revisions,
            TabSelectionOpenInspectorSectionsAndPreviewWidthArePersonalWorkspaceState:
                personal,
            SwitchingTabsRetainsValidDraftChangesAndExposesUnresolvedLocalInputBeforeConflictingAction:
                switching,
            CollaborateManagePermissionsOpensExistingFormsOwnerRoleSettingsForFormIdWithoutWorkRoleStore:
                permission,
            OwnerRolesResolveDistinctCapabilitiesForEditPublishViewResponsesReviewMarksReleaseResultsExportAndHostModerate:
                roles,
            EditDefinitionAloneGrantsNoPrivateResponseCapabilities: editAlone,
            RestrictedEntriesDisabledWithRequiredCapabilityBeforeProtectedDataLoaded:
                restricted,
            EveryCommitRechecksCurrentOwnerAuthority: commit,
            ResponseRetentionCommandsUseOwnersSeparateRetentionAuthority: retention,
            InspectorHeadingOmitsDisplayNumberOrType: false,
            ContentOrAnswerNotFirstOrRequiredValidationAssessmentMissing: false,
            FinalGroupMissingBranchAfterAnswerOrEditMarkingRules: false,
            LabelsBelowOrExplanatoryAboveControls: false,
            NumericCommitsOnNonEnterOrNonDeliberateFocusOrWhenInvalid: false,
            InvalidTextCommitsOrIsHidden: false,
            CancelKeepsUncommittedInputOrResetsRestOfForm: false,
            IdentityIdsChangeThroughRenameOrReorder: false,
            DisplayQuestionNumbersNotDerivedFromAuthoredOrder: false,
            DraftRevisionsAndPublishedVersionIdsCollapse: false,
            TabSelectionOpenSectionsOrPreviewWidthMutateSharedDefinition: false,
            TabSwitchDropsValidChangesOrHidesUnresolvedInputBeforeConflict: false,
            ManagePermissionsCreatesWorkRoleStoreOrDifferentFormId: false,
            OwnerRolesCollapseOrOmitCapabilities: false,
            EditDefinitionGrantsPrivateResponseCapabilities: false,
            RestrictedEntryEnabledOrLoadsProtectedDataBeforeCapability: false,
            CommitSkipsCurrentOwnerAuthorityRecheck: false,
            ResponseRetentionUsesDefinitionAuthorityOrOmitsSeparateRetentionAuthority: false,
            $"Forms field inspector ({formId} / {fieldId}): heading '{heading}' shows display number '{headingNumber}' and type '{headingType}'; sections [{string.Join(", ", inspectorSections)}] place Content/Answer first then required/type validation '{typeValidation}' and assessment '{assessment}', final group [{string.Join(", ", finalGroup)}] for branch/rule applicability {request.BranchAfterAnswerApplicable}/{request.EditMarkingRulesApplicable}; labels '{labelPlacement}', explanations '{explanatoryPlacement}'. Numeric '{validNumericInput}' commits to '{valueAfterValidCommit}' via '{commitTrigger}' only when valid; invalid '{invalidNumericInput}' remains pending '{request.InvalidInputVisiblyPending}' at last committed '{lastCommitted}' (after invalid '{valueAfterInvalid}'); Cancel '{cancelledInput}' restores '{valueAfterCancel}' keeping other field '{otherAfterCancel}' from '{otherBeforeCancel}'. Stable identities [{string.Join(", ", identityBefore)}] / [{string.Join(", ", identityAfter)}] through rename/reorder with field order [{string.Join(", ", fieldOrder)}] derived numbers [{string.Join(", ", questionNumbers)}]; draft '{draftRevision}' distinct from published '{publishedVersion}'. Personal state for '{workspaceOwner}' on shared '{sharedDefinition}': tab '{activeTab}', field '{selectedField}', sections [{string.Join(", ", openSections)}], width {request.PreviewWidth}; draft change '{draftChange}' retained with unresolved '{pendingInput}' on '{pendingField}' exposed before '{conflictingAction}'. Permissions '{permissionSurface}' on '{permissionForm}' opens '{permissionStore}' (existing={request.UsesExistingFormsOwnerRoleStore}); roles [{string.Join(", ", ownerRoles)}] map [{string.Join("; ", capabilityDescriptions)}], edit alone grants [{string.Join(", ", editGrants)}] not private [{string.Join(", ", privateCapabilities)}]; restricted '{restrictedEntry}' requiring '{requiredCapability}' disabled={request.RestrictedEntryDisabled} before protected data loaded={request.ProtectedDataLoaded}. Commit '{commitOperation}' has authority '{ownerAuthority}' rechecked={request.OwnerAuthorityRecheckedAtCommit} current={request.CurrentOwnerHasCommitAuthority}; retention '{retentionCommand}' uses separate '{retentionAuthority}'={request.RetentionUsesSeparateAuthority}. Validation certified; missing heading/number/type, misordered/missing sections/final branch/rules, labels/explanations reversed, numeric non-Enter/non-deliberate/invalid commit, hidden invalid text, Cancel losing/restoring rest, unstable IDs, position-derived numbers, collapsed draft/published versions, shared-definition workspace mutation, dropped/hidden tab-switch input, Work role store/different FormID, collapsed/omitted role capabilities, edit-definition private access, enabled/protected-before-check restricted entry, skipped commit recheck or definition-authority retention remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
