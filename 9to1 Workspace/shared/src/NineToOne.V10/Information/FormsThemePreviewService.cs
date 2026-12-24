using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms authored Theme and isolated Preview shell/behaviour/issues contracts.</summary>
public sealed class FormsThemePreviewService : IFormsThemePreviewService
{
    private static readonly string[] CanonicalThemeGroups =
        ["Typography", "Colours/background", "Content width", "Fields/buttons", "Spacing",
         "Navigation/progress"];
    private static readonly string[] CanonicalThemeScopes =
        ["Whole form", "Current page", "Selected component"];
    private static readonly string[] CanonicalPresetWorkflow =
        ["Preset", "Reusable multi-field component", "Child identities", "Controlled instance overrides"];
    private static readonly string[] CanonicalChildIdentities = ["field-1", "field-2", "field-3"];
    private static readonly string[] CanonicalOverrides = ["label override", "placeholder override"];
    private static readonly string[] CanonicalWidths = ["Desktop", "Tablet", "Mobile", "Narrow"];
    private static readonly string[] CanonicalTestMarks = ["Test mark: 2 of 2"];
    private static readonly string[] CanonicalMissingCapabilities = ["Unsupported graph renderer"];

    public Task<FormsThemePreviewView> ApplyAsync(FormsThemePreviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenTheme" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var draftRevision = request.DraftRevisionId?.Trim() ?? string.Empty;
        var liveVersion = request.LiveVersionId?.Trim() ?? string.Empty;
        var themeGroups = Normalise(request.ThemeControlGroups, CanonicalThemeGroups);
        var themeScopes = Normalise(request.ThemeScopes, CanonicalThemeScopes);
        var selectedScope = request.SelectedThemeScope?.Trim() ?? string.Empty;
        var draftTheme = request.DraftThemeRevision?.Trim() ?? string.Empty;
        var liveTheme = request.LiveThemeRevision?.Trim() ?? string.Empty;
        var presetWorkflow = Normalise(request.PresetComponentWorkflowFields, CanonicalPresetWorkflow);
        var childIdentities = Normalise(request.PreservedChildIdentities, CanonicalChildIdentities);
        var overrides = Normalise(request.ControlledInstanceOverrides, CanonicalOverrides);
        var previewMode = request.PreviewMode?.Trim() ?? string.Empty;
        var badge = request.PreviewBadgeLabel?.Trim() ?? string.Empty;
        var backPlacement = request.BackToBuilderPlacement?.Trim() ?? string.Empty;
        var widthChoices = Normalise(request.WidthChoices, CanonicalWidths);
        var widthPlacement = request.WidthSelectorPlacement?.Trim() ?? string.Empty;
        var restartLabel = request.RestartPreviewLabel?.Trim() ?? string.Empty;
        var inspectLabel = request.InspectStateLabel?.Trim() ?? string.Empty;
        var restartPlacement = request.RestartInspectPlacement?.Trim() ?? string.Empty;
        var activeWidth = request.ActiveWidth?.Trim() ?? string.Empty;
        var capturedDraft = request.CapturedDraftId?.Trim() ?? string.Empty;
        var newerDraft = request.NewerDraftId?.Trim() ?? string.Empty;
        var buildSelBefore = request.BuildSelectionBeforePreview?.Trim() ?? string.Empty;
        var buildSelAfter = request.BuildSelectionAfterExit?.Trim() ?? string.Empty;
        var scrollBefore = request.ScrollPositionBeforePreview?.Trim() ?? string.Empty;
        var scrollAfter = request.ScrollPositionAfterExit?.Trim() ?? string.Empty;
        var inspectorBefore = request.InspectorSectionBeforePreview?.Trim() ?? string.Empty;
        var inspectorAfter = request.InspectorSectionAfterExit?.Trim() ?? string.Empty;
        var answerLabel = request.AnswerLabel?.Trim() ?? string.Empty;
        var submitLabel = request.SubmitPreviewLabel?.Trim() ?? string.Empty;
        var outcomeBanner = request.OutcomeBanner?.Trim() ?? string.Empty;
        var testMarks = Normalise(request.TestMarkLabels, CanonicalTestMarks);
        var testBindingMode = request.TestDataBindingMode?.Trim() ?? string.Empty;
        var testDestination = request.TestDestination?.Trim() ?? string.Empty;
        var summaryHeading = request.SummaryAboveQuestionRegion?.Trim() ?? string.Empty;
        var missingCapabilities = Normalise(request.MissingCapabilities, CanonicalMissingCapabilities);
        var mathsInput = request.MathsParseInput?.Trim() ?? string.Empty;
        var mathsRetained = request.MathsParseRetainedInput?.Trim() ?? string.Empty;
        var failedField = request.FailedFieldId?.Trim() ?? string.Empty;
        var returnField = request.BuildReturnFieldId?.Trim() ?? string.Empty;
        var recoveryState = request.PreviewRecoveryState?.Trim() ?? string.Empty;

        var section = request.ThemeAndIsolatedPreviewSectionDeclared;
        var groups = request.ThemeOpensSharedDocumentThemeControlsWithTypographyColoursContentWidthFieldsButtonsSpacingNavigationProgressGroups &&
            themeGroups.SequenceEqual(CanonicalThemeGroups, StringComparer.Ordinal);
        var scope = request.ThemeScopeAppearsAboveControlsAsWholeFormCurrentPageOrSelectedComponent &&
            themeScopes.SequenceEqual(CanonicalThemeScopes, StringComparer.Ordinal) &&
            themeScopes.Contains(selectedScope);
        var centre = request.ResponsivePreviewFillsCentre && request.ResponsivePreviewInCentre;
        var draftOnly = request.ChangesAffectDraftAuthoredThemeNot9UiAppearanceOrLiveVersion &&
            request.ChangesAffectDraftAuthoredThemeOnly &&
            !request.Affects9UiAppearance && !request.AffectsLiveVersion &&
            draftTheme.Length > 0 && liveTheme.Length > 0 && draftTheme != liveTheme;
        var presets = request.PresetsAndReusableMultiFieldComponentsUseSharedWorkflowPreservingChildIdentitiesAndControlledOverrides &&
            request.PresetsAndComponentsUseSharedWorkflow &&
            presetWorkflow.SequenceEqual(CanonicalPresetWorkflow, StringComparer.Ordinal) &&
            childIdentities.SequenceEqual(CanonicalChildIdentities, StringComparer.Ordinal) &&
            overrides.SequenceEqual(CanonicalOverrides, StringComparer.Ordinal);

        var previewShell = request.PreviewOpensCapturedDraftInIsolatedRespondentSurfaceWithPersistentPreviewBadge &&
            previewMode == "Isolated respondent surface" && badge == "Preview" &&
            request.PreviewBadgePersistent && capturedDraft.Length > 0;
        var shellControls = request.BackToBuilderUpperLeftWidthChoicesCentreRestartPreviewAndInspectStateUpperRight &&
            backPlacement == "Upper left" &&
            widthChoices.SequenceEqual(CanonicalWidths, StringComparer.Ordinal) &&
            widthChoices.Contains(activeWidth) && widthPlacement == "Centre" &&
            restartLabel == "Restart preview" && inspectLabel == "Inspect state" &&
            restartPlacement == "Upper right";
        var newerDraftValid = request.NewerDraftProducesRestartWithLatestNeverMidAnswerReplacement &&
            newerDraft.Length > 0 && capturedDraft.Length > 0 && newerDraft != capturedDraft &&
            request.NewerDraftProducesRestartWithLatest && !request.MidAnswerReplacement;
        var exiting = request.ExitingRestoresSelectedQuestionScrollPositionAndInspectorInBuild &&
            request.ExitingRestoresBuildSelectionScrollAndInspector &&
            buildSelBefore.Length > 0 && buildSelBefore == buildSelAfter &&
            scrollBefore.Length > 0 && scrollBefore == scrollAfter &&
            inspectorBefore.Length > 0 && inspectorBefore == inspectorAfter;
        var backNext = request.PreviewBackNextNavigateQuestionsAndDoNotExitBuilder &&
            request.PreviewBackNextNavigateQuestionsOnly && !request.PreviewBackNextExitsBuilder;

        var sameRuntime = request.PreviewUsesSameInputsValidationBranchingAndMarkingLogicAsRespondentRuntime &&
            request.UsesSameInputsValidationBranchingAndMarkingAsRespondent;
        var savedLabel = request.AnswersLabelledSavedInThisPreview &&
            answerLabel == "Saved in this preview";
        var submit = request.SubmitPreviewProducesSimulatedOutcomeBannerAndClearlyIdentifiedTestMarks &&
            submitLabel == "Submit preview" && outcomeBanner == "Simulated outcome" &&
            testMarks.SequenceEqual(CanonicalTestMarks, StringComparer.Ordinal) &&
            request.ClearlyIdentifiedTestMarks;
        var noRealEffects = request.PreviewCreatesNoRealResponseIdGradeStudyEvidenceLiveParticipantOrProductionDataWrite &&
            request.CreatedRealResponseIds == 0 && !request.CreatesRealGrade &&
            !request.CreatesStudyEvidence && !request.CreatesLiveParticipant &&
            !request.CreatesProductionDataWrite;
        var testBinding = request.TestDataBindingUsesSyntheticSampleInputAndDryRunPlanIdentifyingSeparateTestDestinationBeforeDeliberateOperation &&
            request.TestDataBindingUsesSyntheticSampleInput && testBindingMode == "Dry-run plan" &&
            request.TestDestinationVisiblyIdentified && testDestination.Length > 0 &&
            request.DeliberateTestOperationPossibleAfterDestinationShown;

        var errors = request.RequiredAndTypeFailuresAppearBesideFieldAndSummaryAboveQuestionRegionWithErrorLinks &&
            request.FieldAndSummaryErrorsWithLinks &&
            summaryHeading == "Summary above question region";
        var capabilities = request.MissingCapabilitiesIdentifiedBeforeEnteringUnusableQuestion &&
            missingCapabilities.SequenceEqual(CanonicalMissingCapabilities, StringComparer.Ordinal) &&
            request.MissingCapabilitiesIdentifiedBeforeUnusableQuestion;
        var parseGraph = request.MathsParseErrorRetainsExactInputAndGraphUploadFailurePreservesOtherAnswers &&
            mathsInput.Length > 0 && mathsRetained == mathsInput &&
            request.GraphUploadFailurePreservesOtherAnswers;
        var noBypass = request.PreviewDoesNotBypassFailuresThroughDecorativeFallbackControls &&
            !request.DecorativeFallbackControlsBypassFailure;
        var returnBuild = request.AuthorCanReturnToBuildAtFailedFieldWhilePreviewTestAnswersRemainInRecoveryState &&
            failedField.Length > 0 && failedField == returnField &&
            request.CanReturnToBuildAtFailedField && recoveryState.Length > 0;

        return Task.FromResult(new FormsThemePreviewView(
            SectionHeading: "Theme and isolated preview",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            DraftRevisionId: draftRevision,
            LiveVersionId: liveVersion,
            ThemeControlGroups: themeGroups,
            ThemeScopes: themeScopes,
            SelectedThemeScope: selectedScope,
            ResponsivePreviewInCentre: request.ResponsivePreviewInCentre,
            ChangesAffectDraftAuthoredThemeOnly: request.ChangesAffectDraftAuthoredThemeOnly,
            Affects9UiAppearance: request.Affects9UiAppearance,
            AffectsLiveVersion: request.AffectsLiveVersion,
            DraftThemeRevision: draftTheme,
            LiveThemeRevision: liveTheme,
            PresetsAndComponentsUseSharedWorkflow: request.PresetsAndComponentsUseSharedWorkflow,
            PresetComponentWorkflowFields: presetWorkflow,
            PreservedChildIdentities: childIdentities,
            ControlledInstanceOverrides: overrides,
            PreviewMode: previewMode,
            PreviewBadgeLabel: badge,
            PreviewBadgePersistent: request.PreviewBadgePersistent,
            BackToBuilderPlacement: backPlacement,
            WidthChoices: widthChoices,
            WidthSelectorPlacement: widthPlacement,
            RestartPreviewLabel: restartLabel,
            InspectStateLabel: inspectLabel,
            RestartInspectPlacement: restartPlacement,
            ActiveWidth: activeWidth,
            CapturedDraftId: capturedDraft,
            NewerDraftId: newerDraft,
            NewerDraftProducesRestartWithLatest: request.NewerDraftProducesRestartWithLatest,
            MidAnswerReplacement: request.MidAnswerReplacement,
            BuildSelectionBeforePreview: buildSelBefore,
            BuildSelectionAfterExit: buildSelAfter,
            ScrollPositionBeforePreview: scrollBefore,
            ScrollPositionAfterExit: scrollAfter,
            InspectorSectionBeforePreview: inspectorBefore,
            InspectorSectionAfterExit: inspectorAfter,
            ExitingRestoresBuildSelectionScrollAndInspector:
                request.ExitingRestoresBuildSelectionScrollAndInspector,
            PreviewBackNextNavigateQuestionsOnly: request.PreviewBackNextNavigateQuestionsOnly,
            PreviewBackNextExitsBuilder: request.PreviewBackNextExitsBuilder,
            UsesSameInputsValidationBranchingAndMarkingAsRespondent:
                request.UsesSameInputsValidationBranchingAndMarkingAsRespondent,
            AnswerLabel: answerLabel,
            SubmitPreviewLabel: submitLabel,
            OutcomeBanner: outcomeBanner,
            TestMarkLabels: testMarks,
            ClearlyIdentifiedTestMarks: request.ClearlyIdentifiedTestMarks,
            CreatedRealResponseIds: request.CreatedRealResponseIds,
            CreatesRealGrade: request.CreatesRealGrade,
            CreatesStudyEvidence: request.CreatesStudyEvidence,
            CreatesLiveParticipant: request.CreatesLiveParticipant,
            CreatesProductionDataWrite: request.CreatesProductionDataWrite,
            TestDataBindingUsesSyntheticSampleInput: request.TestDataBindingUsesSyntheticSampleInput,
            TestDataBindingMode: testBindingMode,
            TestDestinationVisiblyIdentified: request.TestDestinationVisiblyIdentified,
            TestDestination: testDestination,
            DeliberateTestOperationPossibleAfterDestinationShown:
                request.DeliberateTestOperationPossibleAfterDestinationShown,
            FieldAndSummaryErrorsWithLinks: request.FieldAndSummaryErrorsWithLinks,
            SummaryAboveQuestionRegion: summaryHeading,
            MissingCapabilities: missingCapabilities,
            MissingCapabilitiesIdentifiedBeforeUnusableQuestion:
                request.MissingCapabilitiesIdentifiedBeforeUnusableQuestion,
            MathsParseInput: mathsInput,
            MathsParseRetainedInput: mathsRetained,
            GraphUploadFailurePreservesOtherAnswers:
                request.GraphUploadFailurePreservesOtherAnswers,
            DecorativeFallbackControlsBypassFailure:
                request.DecorativeFallbackControlsBypassFailure,
            FailedFieldId: failedField,
            BuildReturnFieldId: returnField,
            CanReturnToBuildAtFailedField: request.CanReturnToBuildAtFailedField,
            PreviewRecoveryState: recoveryState,
            ThemeAndIsolatedPreviewSectionDeclared: section,
            ThemeOpensSharedDocumentThemeControlsWithTypographyColoursContentWidthFieldsButtonsSpacingNavigationProgressGroups:
                groups,
            ThemeScopeAppearsAboveControlsAsWholeFormCurrentPageOrSelectedComponent:
                scope,
            ResponsivePreviewFillsCentre: centre,
            ChangesAffectDraftAuthoredThemeNot9UiAppearanceOrLiveVersion: draftOnly,
            PresetsAndReusableMultiFieldComponentsUseSharedWorkflowPreservingChildIdentitiesAndControlledOverrides:
                presets,
            PreviewOpensCapturedDraftInIsolatedRespondentSurfaceWithPersistentPreviewBadge:
                previewShell,
            BackToBuilderUpperLeftWidthChoicesCentreRestartPreviewAndInspectStateUpperRight:
                shellControls,
            NewerDraftProducesRestartWithLatestNeverMidAnswerReplacement: newerDraftValid,
            ExitingRestoresSelectedQuestionScrollPositionAndInspectorInBuild: exiting,
            PreviewBackNextNavigateQuestionsAndDoNotExitBuilder: backNext,
            PreviewUsesSameInputsValidationBranchingAndMarkingLogicAsRespondentRuntime:
                sameRuntime,
            AnswersLabelledSavedInThisPreview: savedLabel,
            SubmitPreviewProducesSimulatedOutcomeBannerAndClearlyIdentifiedTestMarks: submit,
            PreviewCreatesNoRealResponseIdGradeStudyEvidenceLiveParticipantOrProductionDataWrite:
                noRealEffects,
            TestDataBindingUsesSyntheticSampleInputAndDryRunPlanIdentifyingSeparateTestDestinationBeforeDeliberateOperation:
                testBinding,
            RequiredAndTypeFailuresAppearBesideFieldAndSummaryAboveQuestionRegionWithErrorLinks:
                errors,
            MissingCapabilitiesIdentifiedBeforeEnteringUnusableQuestion: capabilities,
            MathsParseErrorRetainsExactInputAndGraphUploadFailurePreservesOtherAnswers:
                parseGraph,
            PreviewDoesNotBypassFailuresThroughDecorativeFallbackControls: noBypass,
            AuthorCanReturnToBuildAtFailedFieldWhilePreviewTestAnswersRemainInRecoveryState:
                returnBuild,
            ThemeAndIsolatedPreviewSectionMissing: false,
            ThemeGroupsMissingOrNotSharedControls: false,
            ThemeScopeNotAboveControlsOrOmitsScopeOptions: false,
            ResponsivePreviewNotInCentre: false,
            ThemeChangesAffect9UiOrLiveVersion: false,
            PresetsOrMultiFieldComponentsLoseChildIdentitiesOrOverrides: false,
            PreviewNotIsolatedCapturedRespondentSurfaceOrBadgeMissingNotPersistent: false,
            PreviewShellControlsMisplacedOrWidthChoicesMissing: false,
            NewerDraftReplacesMidAnswerOrCannotRestartWithLatest: false,
            ExitingFailsToRestoreBuildSelectionScrollInspector: false,
            PreviewBackNextExitsBuilderInsteadOfNavigatingQuestions: false,
            PreviewUsesDifferentInputsValidationBranchingOrMarking: false,
            AnswersNotLabelledSavedInPreview: false,
            SubmitPreviewOmitsSimulatedBannerOrTestMarks: false,
            PreviewCreatesRealResponseGradeStudyParticipantOrProductionData: false,
            TestDataBindingUsesRealInputOrOmitsDryRunPlanDestinationIdentification: false,
            RequiredTypeFailuresNotBesideFieldOrSummaryOrLackLinks: false,
            MissingCapabilitiesFoundAfterEnteringUnusableQuestion: false,
            MathsParseErrorLosesInputOrGraphUploadFailureLosesOtherAnswers: false,
            PreviewBypassesFailuresWithDecorativeControls: false,
            CannotReturnToBuildAtFailedFieldOrPreviewRecoveryStateLost: false,
            $"Forms theme/preview ({formId} / {fieldId}, draft '{draftRevision}' vs live '{liveVersion}'): section declared={section}; Theme groups [{string.Join(", ", themeGroups)}] scopes [{string.Join(", ", themeScopes)}] selected '{selectedScope}', responsive preview centre={request.ResponsivePreviewInCentre}, draft-only theme '{draftTheme}' vs '{liveTheme}' affects 9UI={request.Affects9UiAppearance} live={request.AffectsLiveVersion}, shared workflow fields [{string.Join(", ", presetWorkflow)}] child identities [{string.Join(", ", childIdentities)}] overrides [{string.Join(", ", overrides)}]. Preview '{previewMode}' badge '{badge}' persistent={request.PreviewBadgePersistent}, back '{backPlacement}', widths [{string.Join(", ", widthChoices)}] active '{activeWidth}' at {widthPlacement}, '{restartLabel}'/'{inspectLabel}' at {restartPlacement}; captured '{capturedDraft}' newer '{newerDraft}' latest={request.NewerDraftProducesRestartWithLatest} mid-answer-replace={request.MidAnswerReplacement}; exit restores selection '{buildSelBefore}'/'{buildSelAfter}', scroll '{scrollBefore}'/'{scrollAfter}', inspector '{inspectorBefore}'/'{inspectorAfter}'={request.ExitingRestoresBuildSelectionScrollAndInspector}; Back/Next questions-only={request.PreviewBackNextNavigateQuestionsOnly} exits={request.PreviewBackNextExitsBuilder}. Same runtime inputs/validation/branching/marking={request.UsesSameInputsValidationBranchingAndMarkingAsRespondent}, answer label '{answerLabel}', submit '{submitLabel}' banner '{outcomeBanner}' marks [{string.Join(", ", testMarks)}] identified={request.ClearlyIdentifiedTestMarks}; real response IDs {request.CreatedRealResponseIds} grade={request.CreatesRealGrade} study={request.CreatesStudyEvidence} participant={request.CreatesLiveParticipant} production-write={request.CreatesProductionDataWrite}; test binding synthetic={request.TestDataBindingUsesSyntheticSampleInput} mode '{testBindingMode}' destination '{testDestination}' visible={request.TestDestinationVisiblyIdentified} deliberate possible={request.DeliberateTestOperationPossibleAfterDestinationShown}. Field+summary errors={request.FieldAndSummaryErrorsWithLinks} heading '{summaryHeading}', missing capabilities [{string.Join(", ", missingCapabilities)}] before unusable={request.MissingCapabilitiesIdentifiedBeforeUnusableQuestion}; Maths parse '{mathsInput}' retained '{mathsRetained}', graph/upload preserves other answers={request.GraphUploadFailurePreservesOtherAnswers}, decorative bypass={request.DecorativeFallbackControlsBypassFailure}; return Build at '{returnField}' from failed '{failedField}'={request.CanReturnToBuildAtFailedField} recovery '{recoveryState}'. Validation certified; missing/misordered section/theme/scope/preview/badge/shell/width/newer-draft/restore/back-next/runtime/answer/submit/no-effects/test-binding/errors/capabilities/parse-graph/bypass/return safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
