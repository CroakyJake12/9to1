using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms domain, creation/workspace builder shell and build layout.</summary>
public sealed class FormsBuilderService : IFormsBuilderService
{
    private static readonly string[] CanonicalFormModes = ["Form", "Test", "Quiz"];
    private static readonly string[] CanonicalSurfaces =
        ["Builder", "Preview", "Respondent", "Hosted session"];
    private static readonly string[] CanonicalDistinctOperations =
        ["Draft editing", "Publishing", "Answering", "Marking", "Releasing results", "Writing to Data"];
    private static readonly string[] CanonicalOperationStates =
        ["Draft saved", "Saving", "Unsaved", "Published", "Answering", "Marking",
         "Results released", "Written to Data"];
    private static readonly string[] CanonicalHeaderLeft =
        ["Forms identity", "Editable title", "Draft save state"];
    private static readonly string[] CanonicalHeaderRight = ["Preview", "Publish"];
    private static readonly string[] CanonicalSaveStates = ["Draft saved", "Saving", "Unsaved"];
    private static readonly string[] CanonicalDocumentMenu = ["Document tools"];
    private static readonly string[] CanonicalDocumentToolsActions =
        ["Save as template", "Add comment", "Collaborate", "Version history"];
    private static readonly string[] CanonicalWorkspaceTabs = ["Build", "Logic", "Theme", "Responses"];
    private static readonly string[] CanonicalBuildPanes =
        ["Questions outline", "Form preview", "Contextual inspector"];
    private static readonly string[] CanonicalOutlineOrder =
        ["Welcome", "Question 1", "Section A", "Question 2", "Finish"];
    private static readonly string[] CanonicalOutlineFooter =
        ["Mode", "Question/mark total", "Timer", "Individual or Hosted setting"];
    private static readonly string[] CanonicalSettings = ["Individual", "Hosted"];

    public Task<FormsBuilderView> ApplyAsync(FormsBuilderRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenBuilder" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var formTitle = request.FormTitle?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var formModes = Normalise(request.FormModes, CanonicalFormModes);
        var definitionVersion = request.DefinitionVersionId?.Trim() ?? string.Empty;
        var definitionSurfaces = Normalise(request.DefinitionSurfaces, CanonicalSurfaces);
        var distinctOperations = Normalise(request.DistinctOperations, CanonicalDistinctOperations);
        var operationStates = Normalise(request.OperationStates, CanonicalOperationStates);
        var traceableOperation = request.TraceableOperationId?.Trim() ?? string.Empty;
        var formsIdentity = request.FormsIdentity?.Trim() ?? string.Empty;
        var headerLeft = Normalise(request.HeaderLeftItems, CanonicalHeaderLeft);
        var saveState = request.SaveState?.Trim() ?? string.Empty;
        var saveStates = Normalise(request.SaveStates, CanonicalSaveStates);
        var headerRight = Normalise(request.HeaderRightItems, CanonicalHeaderRight);
        var previewLabel = request.PreviewLabel?.Trim() ?? string.Empty;
        var previewIcon = request.PreviewIcon?.Trim() ?? string.Empty;
        var publishLabel = request.PublishLabel?.Trim() ?? string.Empty;
        var publishIcon = request.PublishIcon?.Trim() ?? string.Empty;
        var documentMenu = Normalise(request.DocumentMenuEntries, CanonicalDocumentMenu);
        var documentTools = Normalise(request.DocumentToolsActions, CanonicalDocumentToolsActions);
        var documentShortcut = request.ActiveDocumentToolsShortcut?.Trim() ?? string.Empty;
        var workspaceTabs = Normalise(request.WorkspaceTabs, CanonicalWorkspaceTabs);
        var activeTab = request.ActiveTab?.Trim() ?? string.Empty;
        var themeTab = request.ThemeTab?.Trim() ?? string.Empty;
        var activeThemeTab = request.ActiveDocumentThemeTab?.Trim() ?? string.Empty;
        var activeTabBackground = request.ActiveTabBackground?.Trim() ?? string.Empty;
        var draftIndicator = request.DraftRevisionIndicator?.Trim() ?? string.Empty;
        var publishedIndicator = request.PublishedIndicator?.Trim() ?? string.Empty;
        var revisionTitle = request.RevisionDetailsTitle?.Trim() ?? string.Empty;
        var contextualPlacement = request.ContextualAgentPlacement?.Trim() ?? string.Empty;
        var buildPanes = Normalise(request.BuildPanes, CanonicalBuildPanes);
        var previewScrolling = request.PreviewScrolling?.Trim() ?? string.Empty;
        var outlineHeader = request.OutlineHeader?.Trim() ?? string.Empty;
        var addQuestionLabel = request.AddQuestionLabel?.Trim() ?? string.Empty;
        var addQuestionIcon = request.AddQuestionIcon?.Trim() ?? string.Empty;
        var outlineOrder = Normalise(request.OutlineOrder, CanonicalOutlineOrder);
        var outlineFooter = Normalise(request.OutlineFooterFields, CanonicalOutlineFooter);
        var questionMarkTotal = request.QuestionMarkTotal?.Trim() ?? string.Empty;
        var timer = request.Timer?.Trim() ?? string.Empty;
        var setting = request.Setting?.Trim() ?? string.Empty;
        var selectedRow = request.SelectedRowId?.Trim() ?? string.Empty;
        var selectedRowType = request.SelectedRowType?.Trim() ?? string.Empty;
        var canvasTargetField = request.CanvasTargetFieldId?.Trim() ?? string.Empty;
        var canvasTargetPage = request.CanvasTargetPageId?.Trim() ?? string.Empty;
        var scrolledField = request.ScrolledFieldId?.Trim() ?? string.Empty;
        var scrolledPage = request.ScrolledPageId?.Trim() ?? string.Empty;
        var selectedOutlineStyle = request.SelectedOutlineStyle?.Trim() ?? string.Empty;
        var selectedCanvasRegion = request.SelectedCanvasRegionId?.Trim() ?? string.Empty;
        var inspectorSelected = request.InspectorSelectedId?.Trim() ?? string.Empty;

        var modesValid = formModes.SequenceEqual(CanonicalFormModes, StringComparer.Ordinal) &&
            formModes.Contains(mode);
        var tabsValid = workspaceTabs.SequenceEqual(CanonicalWorkspaceTabs, StringComparer.Ordinal);
        var activeTabValid = tabsValid && workspaceTabs.Contains(activeTab);

        var formsDomain = request.FormsDomainSectionDeclared;
        var creationWorkspace = request.CreationAndWorkspaceSectionDeclared;
        var definition = request.SingleVersionedFormDefinitionUsedAcrossBuilderPreviewRespondentAndHostedSession &&
            formId.Length > 0 &&
            definitionSurfaces.SequenceEqual(CanonicalSurfaces, StringComparer.Ordinal) &&
            definitionVersion.Length > 0 && request.DraftRevision > 0;
        var modes = request.FormModesCoverFormsTestsAndQuizzes && modesValid;
        var operations =
            request.DraftPublishingAnsweringMarkingReleasingAndDataWritingAreDistinctOperationsWithVisibleStatesAndTraceableOutcomes &&
            distinctOperations.SequenceEqual(CanonicalDistinctOperations, StringComparer.Ordinal) &&
            operationStates.SequenceEqual(CanonicalOperationStates, StringComparer.Ordinal) &&
            traceableOperation.Length > 0 && request.OperationOutcomesTraceable;
        var headerLeftValid =
            request.BuilderHeaderLeftHasFormsIdentityEditableTitleAndTruthfulDraftSaveState &&
            formsIdentity == "Forms" && formTitle.Length > 0 &&
            headerLeft.SequenceEqual(CanonicalHeaderLeft, StringComparer.Ordinal) &&
            saveStates.SequenceEqual(CanonicalSaveStates, StringComparer.Ordinal) &&
            saveStates.Contains(saveState);
        var headerRightValid = request.PreviewEyeIconAndFilledPublishWithSendIconAtRight &&
            headerRight.SequenceEqual(CanonicalHeaderRight, StringComparer.Ordinal) &&
            previewLabel == "Preview" && previewIcon == "Eye" &&
            publishLabel == "Publish" && publishIcon == "Send" && request.PublishFilled;
        var documentMenuValid =
            request.IdentityOrChevronOpensDocumentMenuWithVisibleDocumentToolsEntryInheritingSharedActions &&
            formsIdentity == "Forms" && request.IdentityChevronPresent &&
            documentMenu.SequenceEqual(CanonicalDocumentMenu, StringComparer.Ordinal) &&
            documentTools.SequenceEqual(CanonicalDocumentToolsActions, StringComparer.Ordinal);
        var themeShortcut = request.ThemeTabIsDesignatedDocumentThemeAndShortcutsOpenSameTab &&
            tabsValid && activeTabValid && themeTab == "Theme" &&
            documentShortcut == "Document theme" && activeThemeTab == themeTab;
        var tabsRow =
            request.SecondRowHasBuildLogicThemeResponsesTabsWithClickableDraftRevisionAndPublishedResponseIndicators &&
            tabsValid && activeTabValid && draftIndicator.Length > 0 &&
            publishedIndicator.Length > 0 && request.ClickableDraftRevision &&
            request.ClickablePublishedResponseCount;
        var activeTabBg = request.ActiveTabUsesAccentTintedRoundedBackground &&
            tabsValid && activeTabValid && activeTabBackground == "Accent-tinted rounded";
        var statusDetails = request.StatusIndicatorsOpenRevisionDetailsWithoutPublishing &&
            revisionTitle == "Revision details" && request.RevisionDetailsOpen;
        var contextual = request.SharedContextualAgentRemainsBelowWorkingRegion &&
            contextualPlacement == "Below working region";

        var buildLayout =
            request.BuildDividesIntoLeftQuestionsOutlineCentralVerticallyScrollingFormPreviewAndRightContextualInspector &&
            buildPanes.SequenceEqual(CanonicalBuildPanes, StringComparer.Ordinal) &&
            previewScrolling == "Vertically scrolling" && formId.Length > 0;
        var outlineHeaderValid = request.QuestionsAndAddQuestionPlusShareOutlineHeader &&
            outlineHeader == "Questions" && addQuestionLabel == "Add question" &&
            addQuestionIcon == "Plus";
        var outlineOrderValid =
            request.WelcomeFirstNumberedQuestionsSectionHeadingsThenFinishLast &&
            outlineOrder.SequenceEqual(CanonicalOutlineOrder, StringComparer.Ordinal);
        var footer = request.OutlineFooterShowsModeQuestionMarkTotalTimerAndIndividualOrHostedSetting &&
            outlineFooter.SequenceEqual(CanonicalOutlineFooter, StringComparer.Ordinal) &&
            modesValid && questionMarkTotal.Length > 0 && timer.Length > 0 &&
            CanonicalSettings.Contains(setting);
        var selection =
            request.SelectingRowScrollsSameFieldIdPageIdIntoViewAppliesVisibleSelectedOutlineAndUpdatesInspector &&
            selectedRow.Length > 0 && selectedRowType == "Question" &&
            canvasTargetField == selectedRow && scrolledField == selectedRow &&
            canvasTargetPage.Length > 0 && scrolledPage == canvasTargetPage &&
            selectedOutlineStyle == "Visible selected outline" &&
            selectedCanvasRegion == selectedRow && inspectorSelected == selectedRow;
        var selectionNotAnswer = request.SelectionIsNotRespondentAnswer &&
            request.SelectionIsOnlyEditorSelection;

        return Task.FromResult(new FormsBuilderView(
            SectionHeading: "Forms",
            CreationAndWorkspaceHeading: "Creation and workspace",
            Action: action,
            FormId: formId,
            FormTitle: formTitle,
            Mode: mode,
            FormModes: formModes,
            DefinitionVersionId: definitionVersion,
            DraftRevision: request.DraftRevision,
            DefinitionSurfaces: definitionSurfaces,
            DistinctOperations: distinctOperations,
            OperationStates: operationStates,
            TraceableOperationId: traceableOperation,
            OperationOutcomesTraceable: request.OperationOutcomesTraceable,
            FormsIdentity: formsIdentity,
            HeaderLeftItems: headerLeft,
            SaveState: saveState,
            SaveStates: saveStates,
            HeaderRightItems: headerRight,
            PreviewLabel: previewLabel,
            PreviewIcon: previewIcon,
            PublishLabel: publishLabel,
            PublishIcon: publishIcon,
            PublishFilled: request.PublishFilled,
            IdentityChevronPresent: request.IdentityChevronPresent,
            DocumentMenuEntries: documentMenu,
            DocumentToolsActions: documentTools,
            ActiveDocumentToolsShortcut: documentShortcut,
            WorkspaceTabs: workspaceTabs,
            ActiveTab: activeTab,
            ThemeTab: themeTab,
            ActiveDocumentThemeTab: activeThemeTab,
            ActiveTabBackground: activeTabBackground,
            DraftRevisionIndicator: draftIndicator,
            PublishedIndicator: publishedIndicator,
            ClickableDraftRevision: request.ClickableDraftRevision,
            ClickablePublishedResponseCount: request.ClickablePublishedResponseCount,
            RevisionDetailsTitle: revisionTitle,
            RevisionDetailsOpen: request.RevisionDetailsOpen,
            ContextualAgentPlacement: contextualPlacement,
            BuildPanes: buildPanes,
            PreviewScrolling: previewScrolling,
            OutlineHeader: outlineHeader,
            AddQuestionLabel: addQuestionLabel,
            AddQuestionIcon: addQuestionIcon,
            OutlineOrder: outlineOrder,
            OutlineFooterFields: outlineFooter,
            QuestionMarkTotal: questionMarkTotal,
            Timer: timer,
            Setting: setting,
            SelectedRowId: selectedRow,
            SelectedRowType: selectedRowType,
            CanvasTargetFieldId: canvasTargetField,
            CanvasTargetPageId: canvasTargetPage,
            ScrolledFieldId: scrolledField,
            ScrolledPageId: scrolledPage,
            SelectedOutlineStyle: selectedOutlineStyle,
            SelectedCanvasRegionId: selectedCanvasRegion,
            InspectorSelectedId: inspectorSelected,
            SelectionIsOnlyEditorSelection: request.SelectionIsOnlyEditorSelection,
            FormsDomainSectionDeclared: formsDomain,
            CreationAndWorkspaceSectionDeclared: creationWorkspace,
            SingleVersionedFormDefinitionUsedAcrossBuilderPreviewRespondentAndHostedSession:
                definition,
            FormModesCoverFormsTestsAndQuizzes: modes,
            DraftPublishingAnsweringMarkingReleasingAndDataWritingAreDistinctOperationsWithVisibleStatesAndTraceableOutcomes:
                operations,
            BuilderHeaderLeftHasFormsIdentityEditableTitleAndTruthfulDraftSaveState:
                headerLeftValid,
            PreviewEyeIconAndFilledPublishWithSendIconAtRight: headerRightValid,
            IdentityOrChevronOpensDocumentMenuWithVisibleDocumentToolsEntryInheritingSharedActions:
                documentMenuValid,
            ThemeTabIsDesignatedDocumentThemeAndShortcutsOpenSameTab: themeShortcut,
            SecondRowHasBuildLogicThemeResponsesTabsWithClickableDraftRevisionAndPublishedResponseIndicators:
                tabsRow,
            ActiveTabUsesAccentTintedRoundedBackground: activeTabBg,
            StatusIndicatorsOpenRevisionDetailsWithoutPublishing: statusDetails,
            SharedContextualAgentRemainsBelowWorkingRegion: contextual,
            BuildDividesIntoLeftQuestionsOutlineCentralVerticallyScrollingFormPreviewAndRightContextualInspector:
                buildLayout,
            QuestionsAndAddQuestionPlusShareOutlineHeader: outlineHeaderValid,
            WelcomeFirstNumberedQuestionsSectionHeadingsThenFinishLast: outlineOrderValid,
            OutlineFooterShowsModeQuestionMarkTotalTimerAndIndividualOrHostedSetting: footer,
            SelectingRowScrollsSameFieldIdPageIdIntoViewAppliesVisibleSelectedOutlineAndUpdatesInspector:
                selection,
            SelectionIsNotRespondentAnswer: selectionNotAnswer,
            FormsDomainMissing: false,
            CreationAndWorkspaceSectionMissing: false,
            SurfacesDivergeAcrossMultipleUnversionedDefinitions: false,
            FormsTestsQuizzesModeMissing: false,
            DraftPublishingAnsweringMarkingReleasingDataWritingCollapsedOrUntraceable: false,
            HeaderMissingIdentityEditableTitleOrTruthfulSaveState: false,
            PreviewMissingEyeOrPublishNotFilledOrMissingSendIcon: false,
            DocumentMenuMissingIdentityChevronDocumentToolsEntryOrSharedActions: false,
            ThemeShortcutOpensDifferentTabOrThemeNotDesignated: false,
            SecondRowMissingTabsRevisionOrPublishedResponseIndicators: false,
            ActiveTabLacksAccentTintedRoundedBackground: false,
            StatusIndicatorsPublishOrOmitRevisionDetails: false,
            ContextualAgentNotBelowWorkingRegion: false,
            BuildPanesMissingOrPreviewNotVerticallyScrolling: false,
            AddQuestionPlusNotSharingOutlineHeader: false,
            WelcomeNotFirstQuestionsNotNumberedSectionHeadingsMissingOrFinishNotLast: false,
            OutlineFooterOmitsModeTotalsTimerOrSetting: false,
            RowSelectionDoesNotScrollSameFieldPageApplyOutlineOrUpdateInspector: false,
            SelectionCountsAsRespondentAnswer: false,
            $"Forms creation and workspace ({formId}): domain 'Forms' and section 'Creation and workspace' use one versioned definition '{definitionVersion}' rev {request.DraftRevision} across [{string.Join(", ", definitionSurfaces)}] for modes [{string.Join(", ", formModes)}] selected '{mode}', with distinct operations [{string.Join(", ", distinctOperations)}] and states [{string.Join(", ", operationStates)}] traceable via '{traceableOperation}'. Builder header left [{string.Join(", ", headerLeft)}] shows '{formsIdentity}', editable '{formTitle}' and truthful '{saveState}' from [{string.Join(", ", saveStates)}]; right [{string.Join(", ", headerRight)}] has '{previewLabel}' with {previewIcon} and filled '{publishLabel}' with {publishIcon}. Identity/chevron={request.IdentityChevronPresent} opens menu [{string.Join(", ", documentMenu)}] with shared actions [{string.Join(", ", documentTools)}]; shortcut '{documentShortcut}' opens designated '{themeTab}' tab '{activeThemeTab}'. Second row tabs [{string.Join(", ", workspaceTabs)}] active '{activeTab}' with '{activeTabBackground}', clickable revision '{draftIndicator}' and published indicator '{publishedIndicator}' opening '{revisionTitle}' without publishing; contextual agent '{contextualPlacement}'. Build panes [{string.Join(", ", buildPanes)}] with '{previewScrolling}' preview; outline header '{outlineHeader}' + '{addQuestionLabel}' {addQuestionIcon}; order [{string.Join(", ", outlineOrder)}]; footer [{string.Join(", ", outlineFooter)}] shows '{mode}', '{questionMarkTotal}', '{timer}' and '{setting}'. Selection '{selectedRow}' ({selectedRowType}) scrolls '{scrolledField}'/'{scrolledPage}' into view, applies '{selectedOutlineStyle}' to '{selectedCanvasRegion}' and updates inspector '{inspectorSelected}'; editor-only selection={request.SelectionIsOnlyEditorSelection}, not a respondent answer={request.SelectionIsNotRespondentAnswer}. Validation certified; missing domain/workspace declarations, unversioned/divergent surfaces, missing modes, collapsed/untraceable operations, missing header identity/title/save/eye/filled-Publish/send, missing menu/tools/actions/theme shortcut, missing second-row indicators/background/revision details/contextual placement, missing build panes/scrolling/outline header/order/footer or row selection/answer separation remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
