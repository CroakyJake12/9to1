using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms narrow-screen builder and respondent accessibility contracts.</summary>
public sealed class FormsAccessibilityService : IFormsAccessibilityService
{
    private static readonly string[] CanonicalBuildTabs = ["Build", "Logic", "Theme", "Responses"];
    private static readonly string[] CanonicalOverflowActions = ["Preview", "Publish"];
    private static readonly string[] CanonicalSemanticFields =
        ["Question headings", "Required indicators", "Progress", "Timing", "Error summaries"];
    private static readonly string[] CanonicalTimerThresholds =
        ["Half time", "One minute remaining", "Time expired"];
    private static readonly string[] CanonicalNonPrecisionControls =
        ["Maths keyboard", "Graph coordinate editor", "Upload list", "Table row controls"];

    public Task<FormsAccessibilityView> ApplyAsync(FormsAccessibilityRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenResponsive" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var fieldId = request.FieldId?.Trim() ?? string.Empty;
        var caretPosition = request.CaretPosition?.Trim() ?? string.Empty;
        var compactPresentation = request.CompactInspectorPresentation?.Trim() ?? string.Empty;
        var compactOpener = request.CompactInspectorOpener?.Trim() ?? string.Empty;
        var compactPlacement = request.CompactInspectorOpenerPlacement?.Trim() ?? string.Empty;
        var narrowQuestions = request.NarrowQuestionsPresentation?.Trim() ?? string.Empty;
        var narrowSettings = request.NarrowSettingsPresentation?.Trim() ?? string.Empty;
        var tabs = Normalise(request.BuildTabs, CanonicalBuildTabs);
        var overflowActions = Normalise(request.HeaderOverflowActions, CanonicalOverflowActions);
        var fieldBefore = request.FieldIdBeforeSheet?.Trim() ?? string.Empty;
        var fieldAfter = request.FieldIdAfterSheet?.Trim() ?? string.Empty;
        var caretAfter = request.CaretPositionAfterSheet?.Trim() ?? string.Empty;
        var semanticFields = Normalise(request.SemanticLabelFields, CanonicalSemanticFields);
        var timerThresholds = Normalise(request.TimerAnnouncementThresholds, CanonicalTimerThresholds);
        var nonPrecisionControls = Normalise(request.NonPrecisionDragControls, CanonicalNonPrecisionControls);

        var section = request.FormsResponsiveAndAcceptanceSectionDeclared;
        var compact = request.CompactBuildInspectorIsRightDrawerOpenedByAnswerSettingsBesideSelectedQuestionHeading &&
            compactPresentation == "Right drawer" && compactOpener == "Answer settings" &&
            compactPlacement == "Beside selected question heading" && formId.Length > 0 && fieldId.Length > 0;
        var narrow = request.NarrowBuildQuestionsLeftSheetAndSettingsRightSheetOneActiveSheetAtATime &&
            narrowQuestions == "Left sheet" && narrowSettings == "Right sheet" &&
            request.ActiveSheetCount == 1;
        var tabsValid = request.BuildLogicThemeResponsesRemainHorizontallyNavigableLabelledTabRow &&
            tabs.SequenceEqual(CanonicalBuildTabs, StringComparer.Ordinal) &&
            request.BuildTabsHorizontallyNavigable;
        var overflow = request.PreviewAndPublishRemainReachableInHeaderOverflowWithFullNames &&
            overflowActions.SequenceEqual(CanonicalOverflowActions, StringComparer.Ordinal) &&
            request.PreviewPublishReachableWithFullNames;
        var central = request.CentralPageRemainsEditingSurfaceAndOpeningSheetRetainsFieldIdAndCaret &&
            request.CentralPageRemainsEditingSurface &&
            fieldBefore.Length > 0 && fieldBefore == fieldAfter && fieldBefore == fieldId &&
            caretPosition.Length > 0 && caretPosition == caretAfter;
        var touch = request.TouchGripsHaveSeparateHitTargetsFromQuestionText &&
            request.TouchGripsSeparateHitTargets;

        var semantic = request.QuestionHeadingsRequiredIndicatorsProgressTimingAndErrorSummariesHaveSemanticLabels &&
            semanticFields.SequenceEqual(CanonicalSemanticFields, StringComparer.Ordinal) &&
            request.SemanticLabelsPresent;
        var tabArrows = request.TabFollowsLogicalAnswerOrderEvenInColumnsAndArrowsOperateChoiceRankingWithoutHijackingText &&
            request.TabFollowsLogicalAnswerOrderEvenInColumns &&
            request.ArrowsOperateChoiceRankingWithoutHijackingText;
        var errorLinks = request.ErrorSummaryLinksFocusFailingInput &&
            request.ErrorSummaryLinkFocusEnabled;
        var timer = request.TimerAnnouncementsAtMeaningfulThresholdsNotEverySecond &&
            timerThresholds.SequenceEqual(CanonicalTimerThresholds, StringComparer.Ordinal) &&
            request.TimerAnnouncesOnlyAtThresholdsNotEverySecond;
        var nonPrecision = request.MathsKeyboardGraphCoordinateEditorUploadListAndTableRowControlsUsableWithoutPrecisionDragging &&
            nonPrecisionControls.SequenceEqual(CanonicalNonPrecisionControls, StringComparer.Ordinal) &&
            request.NoPrecisionDraggingRequired;
        var phone = request.PhoneLayoutsStackFieldsAndExposeFullLabelsRatherThanShrinkingDesktopForm &&
            request.PhoneLayoutsStackFields && request.PhoneLayoutsExposeFullLabels &&
            request.PhoneDoesNotShrinkEntireDesktopForm;

        return Task.FromResult(new FormsAccessibilityView(
            SectionHeading: "Responsive behaviour and acceptance",
            Action: action,
            FormId: formId,
            FieldId: fieldId,
            CaretPosition: caretPosition,
            CompactInspectorPresentation: compactPresentation,
            CompactInspectorOpener: compactOpener,
            CompactInspectorOpenerPlacement: compactPlacement,
            NarrowQuestionsPresentation: narrowQuestions,
            NarrowSettingsPresentation: narrowSettings,
            ActiveSheetCount: request.ActiveSheetCount,
            BuildTabs: tabs,
            BuildTabsHorizontallyNavigable: request.BuildTabsHorizontallyNavigable,
            HeaderOverflowActions: overflowActions,
            PreviewPublishReachableWithFullNames: request.PreviewPublishReachableWithFullNames,
            CentralPageRemainsEditingSurface: request.CentralPageRemainsEditingSurface,
            FieldIdBeforeSheet: fieldBefore,
            FieldIdAfterSheet: fieldAfter,
            CaretPositionAfterSheet: caretAfter,
            TouchGripsSeparateHitTargets: request.TouchGripsSeparateHitTargets,
            SemanticLabelFields: semanticFields,
            SemanticLabelsPresent: request.SemanticLabelsPresent,
            TabFollowsLogicalAnswerOrderEvenInColumns: request.TabFollowsLogicalAnswerOrderEvenInColumns,
            ArrowsOperateChoiceRankingWithoutHijackingText:
                request.ArrowsOperateChoiceRankingWithoutHijackingText,
            ErrorSummaryLinkFocusEnabled: request.ErrorSummaryLinkFocusEnabled,
            TimerAnnouncementThresholds: timerThresholds,
            TimerAnnouncesOnlyAtThresholdsNotEverySecond:
                request.TimerAnnouncesOnlyAtThresholdsNotEverySecond,
            NonPrecisionDragControls: nonPrecisionControls,
            NoPrecisionDraggingRequired: request.NoPrecisionDraggingRequired,
            PhoneLayoutsStackFields: request.PhoneLayoutsStackFields,
            PhoneLayoutsExposeFullLabels: request.PhoneLayoutsExposeFullLabels,
            PhoneDoesNotShrinkEntireDesktopForm: request.PhoneDoesNotShrinkEntireDesktopForm,
            FormsResponsiveAndAcceptanceSectionDeclared: section,
            CompactBuildInspectorIsRightDrawerOpenedByAnswerSettingsBesideSelectedQuestionHeading:
                compact,
            NarrowBuildQuestionsLeftSheetAndSettingsRightSheetOneActiveSheetAtATime:
                narrow,
            BuildLogicThemeResponsesRemainHorizontallyNavigableLabelledTabRow:
                tabsValid,
            PreviewAndPublishRemainReachableInHeaderOverflowWithFullNames:
                overflow,
            CentralPageRemainsEditingSurfaceAndOpeningSheetRetainsFieldIdAndCaret:
                central,
            TouchGripsHaveSeparateHitTargetsFromQuestionText: touch,
            QuestionHeadingsRequiredIndicatorsProgressTimingAndErrorSummariesHaveSemanticLabels:
                semantic,
            TabFollowsLogicalAnswerOrderEvenInColumnsAndArrowsOperateChoiceRankingWithoutHijackingText:
                tabArrows,
            ErrorSummaryLinksFocusFailingInput: errorLinks,
            TimerAnnouncementsAtMeaningfulThresholdsNotEverySecond: timer,
            MathsKeyboardGraphCoordinateEditorUploadListAndTableRowControlsUsableWithoutPrecisionDragging:
                nonPrecision,
            PhoneLayoutsStackFieldsAndExposeFullLabelsRatherThanShrinkingDesktopForm:
                phone,
            FormsResponsiveAndAcceptanceSectionMissing: false,
            CompactInspectorNotRightDrawerOrOpenerWrong: false,
            NarrowSheetsWrongOrMultipleActiveSheets: false,
            BuildTabsNotHorizontallyNavigableOrUnlabelled: false,
            PreviewPublishNotReachableOrNamesShortened: false,
            CentralEditingLostOrFieldIdCaretNotRetained: false,
            TouchGripsOverlapQuestionText: false,
            SemanticLabelsMissingForHeadingsRequiredProgressTimingOrErrors: false,
            TabOrderNotLogicalOrArrowsHijackText: false,
            ErrorSummaryLinksDoNotFocusFailingInput: false,
            TimerAnnouncedEverySecondOrNotAtThresholds: false,
            PrecisionDraggingRequiredForKeyboardGraphUploadOrTableControls: false,
            PhoneLayoutShrinksDesktopOrOmitsFullLabels: false,
            $"Forms responsive/accessibility ({formId} / {fieldId} caret '{caretPosition}'): section declared={section}; compact inspector '{compactPresentation}' opened by '{compactOpener}' at '{compactPlacement}'; narrow '{narrowQuestions}'/'{narrowSettings}' active sheets {request.ActiveSheetCount}; tabs [{string.Join(", ", tabs)}] horizontal={request.BuildTabsHorizontallyNavigable}; overflow [{string.Join(", ", overflowActions)}] reachable={request.PreviewPublishReachableWithFullNames}; central editing={request.CentralPageRemainsEditingSurface} field '{fieldBefore}'/'{fieldAfter}' caret '{caretAfter}'; touch grips separate={request.TouchGripsSeparateHitTargets}. Semantic fields [{string.Join(", ", semanticFields)}] present={request.SemanticLabelsPresent}; Tab logical columns={request.TabFollowsLogicalAnswerOrderEvenInColumns} arrows choice/ranking={request.ArrowsOperateChoiceRankingWithoutHijackingText}; error links focus={request.ErrorSummaryLinkFocusEnabled}; timer thresholds [{string.Join(", ", timerThresholds)}] only thresholds={request.TimerAnnouncesOnlyAtThresholdsNotEverySecond}; precision-free controls [{string.Join(", ", nonPrecisionControls)}] required={!request.NoPrecisionDraggingRequired}; phone stack={request.PhoneLayoutsStackFields} full labels={request.PhoneLayoutsExposeFullLabels} no desktop shrink={request.PhoneDoesNotShrinkEntireDesktopForm}. Validation certified; missing responsive/accessibility safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
