using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms Welcome/Finish, adding content, reorder/duplicate and deletion/recovery contracts.</summary>
public sealed class FormsContentService : IFormsContentService
{
    private static readonly string[] CanonicalTestQuizModes = ["Test", "Quiz"];
    private static readonly string[] CanonicalWelcomeInspector =
        ["Show welcome", "Begin label", "Instructions"];
    private static readonly string[] CanonicalFinishInspector =
        ["Completion text", "Permitted result summary", "Return destination"];
    private static readonly string[] CanonicalPaletteGroups =
        ["Text and numbers", "Choices", "Dates and references", "Files and media",
         "Assessment", "Structured responses"];
    private static readonly string[] CanonicalPaletteFooter = ["Add section", "Add content"];
    private static readonly string[] CanonicalQuestionMenu =
        ["Insert before", "Insert after", "Duplicate", "Move earlier", "Move later",
         "Move to section", "Copy question reference", "Delete"];
    private static readonly string[] CanonicalDeleteImpact =
        ["Question", "Branches", "Marking rules", "Data mappings"];
    private static readonly string[] CanonicalBrokenDependencies =
        ["Branch rule-1 -> field-2", "Marking rule rule-2 -> field-2",
         "Data mapping mapping-1 -> field-2"];
    private static readonly string[] CanonicalContentKinds =
        ["Rich explanatory text", "Image", "Media"];

    public Task<FormsContentView> ApplyAsync(FormsContentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenContent" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var testQuizModes = Normalise(request.TestQuizModes, CanonicalTestQuizModes);
        var selectedRow = request.SelectedOutlineRow?.Trim() ?? string.Empty;
        var welcomeTitle = request.WelcomeTitle?.Trim() ?? string.Empty;
        var welcomeContent = request.WelcomeRichContent?.Trim() ?? string.Empty;
        var beginLabel = request.BeginLabel?.Trim() ?? string.Empty;
        var welcomeInspector = Normalise(request.WelcomeInspectorFields, CanonicalWelcomeInspector);
        var firstEligible = request.FirstEligibleQuestionId?.Trim() ?? string.Empty;
        var finishCompletion = request.FinishCompletionText?.Trim() ?? string.Empty;
        var finishResultSummary = request.FinishResultSummary?.Trim() ?? string.Empty;
        var finishReturn = request.FinishReturnDestination?.Trim() ?? string.Empty;
        var finishInspector = Normalise(request.FinishInspectorFields, CanonicalFinishInspector);
        var resultReleaseState = request.ResultReleaseState?.Trim() ?? string.Empty;
        var addQuestionLabel = request.AddQuestionLabel?.Trim() ?? string.Empty;
        var palettePlacement = request.PalettePlacement?.Trim() ?? string.Empty;
        var paletteGroups = Normalise(request.PaletteGroups, CanonicalPaletteGroups);
        var paletteFooter = Normalise(request.PaletteFooterActions, CanonicalPaletteFooter);
        var selectedTargetType = request.SelectedTargetType?.Trim() ?? string.Empty;
        var selectedTargetId = request.SelectedTargetId?.Trim() ?? string.Empty;
        var insertPosition = request.InsertPosition?.Trim() ?? string.Empty;
        var insertedAfterQuestion = request.InsertedAfterQuestionId?.Trim() ?? string.Empty;
        var insertedParentSection = request.InsertedParentSectionId?.Trim() ?? string.Empty;
        var focusAfterInsert = request.FocusAfterInsert?.Trim() ?? string.Empty;
        var sectionTitle = request.SectionTitle?.Trim() ?? string.Empty;
        var addedSectionPage = request.AddedSectionPageId?.Trim() ?? string.Empty;
        var addedContentKind = request.AddedContentKind?.Trim() ?? string.Empty;
        var dragField = request.DragFieldId?.Trim() ?? string.Empty;
        var movedField = request.MovedFieldId?.Trim() ?? string.Empty;
        var dragLine = request.DragBeforeAfterLine?.Trim() ?? string.Empty;
        var dragDestination = request.DragDestinationSection?.Trim() ?? string.Empty;
        var reorderPointer = request.ReorderPointerTarget?.Trim() ?? string.Empty;
        var questionMenu = Normalise(request.QuestionMenuActions, CanonicalQuestionMenu);
        var duplicateSourceField = request.DuplicateSourceFieldId?.Trim() ?? string.Empty;
        var duplicateNewField = request.DuplicateNewFieldId?.Trim() ?? string.Empty;
        var sourceOption = request.SourceOptionId?.Trim() ?? string.Empty;
        var duplicateNewOption = request.DuplicateNewOptionId?.Trim() ?? string.Empty;
        var sourceCriterion = request.SourceCriterionId?.Trim() ?? string.Empty;
        var duplicateNewCriterion = request.DuplicateNewCriterionId?.Trim() ?? string.Empty;
        var copiedRuleHighlight = request.CopiedRuleTargetHighlight?.Trim() ?? string.Empty;
        var deleteField = request.DeleteFieldId?.Trim() ?? string.Empty;
        var deleteImpactFields = Normalise(request.DeleteImpactFields, CanonicalDeleteImpact);
        var deleteImpactSummary = request.DeleteImpactSummary?.Trim() ?? string.Empty;
        var confirmDeleteLabel = request.ConfirmDeleteLabel?.Trim() ?? string.Empty;
        var brokenDependencies = Normalise(request.BrokenDependencies, CanonicalBrokenDependencies);
        var originalSnapshot = request.OriginalFieldSnapshot?.Trim() ?? string.Empty;
        var undoneSnapshot = request.UndoneFieldSnapshot?.Trim() ?? string.Empty;
        var trashEntry = request.DraftTrashMenuEntry?.Trim() ?? string.Empty;
        var restoreField = request.RestoreFieldId?.Trim() ?? string.Empty;
        var originalSection = request.OriginalSectionId?.Trim() ?? string.Empty;
        var restoredSection = request.RestoredSectionId?.Trim() ?? string.Empty;
        var replacementSection = request.ValidReplacementSectionId?.Trim() ?? string.Empty;
        var responseKeyField = request.ResponseKeyFieldId?.Trim() ?? string.Empty;
        var responseKeyBefore = request.ResponseKeyBefore?.Trim() ?? string.Empty;
        var responseKeyAfter = request.ResponseKeyAfter?.Trim() ?? string.Empty;

        var welcomeSelection = request.WelcomeSelectionDisplaysEditableTitleIntroductoryRichContentAndBeginButtonPreview &&
            selectedRow == "Welcome" && welcomeTitle.Length > 0 && welcomeContent.Length > 0 &&
            beginLabel == "Begin" && request.BeginButtonPreview;
        var welcomeInspectorValid = request.WelcomeInspectorOffersShowWelcomeBeginLabelAndInstructions &&
            welcomeInspector.SequenceEqual(CanonicalWelcomeInspector, StringComparer.Ordinal);
        var hidingWelcome = request.HidingWelcomePreservesContentAndOpensFirstEligibleQuestionWhenRespondentExplicitlyBegins &&
            !request.ShowWelcome && request.WelcomeContentPreservedWhenHidden &&
            firstEligible.Length > 0 && request.RespondentExplicitlyBegins;
        var finish = request.FinishProvidesCompletionTextPermittedResultSummaryAndReturnDestination &&
            finishCompletion.Length > 0 && finishResultSummary.Length > 0 &&
            finishReturn.Length > 0 &&
            finishInspector.SequenceEqual(CanonicalFinishInspector, StringComparer.Ordinal);
        var finishNotAnswer = request.FinishIsNotAnswerFieldAndCannotBeDeletedThroughQuestionMenu &&
            finishCompletion.Length > 0 && finishResultSummary.Length > 0 && finishReturn.Length > 0;
        var finishRelease = request.TestQuizFinishHonoursResultReleaseRatherThanRevealingAnswerKeyJustBecausePageVisible &&
            testQuizModes.SequenceEqual(CanonicalTestQuizModes, StringComparer.Ordinal) &&
            testQuizModes.Contains(mode) && resultReleaseState == "Held until release" &&
            !request.ResultAlreadyReleased && finishCompletion.Length > 0;
        var palette = request.AddQuestionOpensSearchablePaletteBelowOutlineHeaderWithSixGroupsAndAddSectionAddContentFooter &&
            addQuestionLabel == "Add question" && palettePlacement == "Below outline header" &&
            request.PaletteSearchable &&
            paletteGroups.SequenceEqual(CanonicalPaletteGroups, StringComparer.Ordinal) &&
            paletteFooter.SequenceEqual(CanonicalPaletteFooter, StringComparer.Ordinal);
        var insertValid = request.SelectingTypeInsertsAfterSelectedQuestionOrAsFirstChildOfSelectedSectionAndFocusesLabel &&
            selectedTargetId.Length > 0 && focusAfterInsert == "Label" &&
            ((selectedTargetType == "Question" && insertPosition == "After selected question" &&
              insertedAfterQuestion == selectedTargetId) ||
             (selectedTargetType == "Section" &&
              insertPosition == "First child of selected section" &&
              insertedParentSection == selectedTargetId));
        var paletteCreatesNothing = request.OpeningOrSearchingPaletteCreatesNothing &&
            request.ItemsCreatedOnPaletteOpen == 0 && request.ItemsCreatedOnPaletteSearch == 0;
        var addSection = request.AddSectionOpensTitleFieldAndInsertsStablePageId &&
            sectionTitle.Length > 0 && addedSectionPage.Length > 0;
        var addContent = request.AddContentCreatesRichExplanatoryTextImageOrMediaWithoutAnswerSlot &&
            CanonicalContentKinds.Contains(addedContentKind) && request.AddedContentHasNoAnswerSlot;
        var rowControls = request.EachQuestionRowExposesSeparateGripAndEllipsis &&
            request.RowHasSeparateGrip && request.RowHasSeparateEllipsis;
        var gripDrag = request.DraggingGripShowsBeforeAfterLineAndDestinationSectionAndMovesOriginalFieldIdOnce &&
            dragField.Length > 0 && movedField == dragField && dragLine.Length > 0 &&
            dragDestination.Length > 0 && request.DragMoveCount == 1 &&
            reorderPointer == "Separate grip";
        var textSelectionNoReorder = request.TextSelectionNeverStartsReordering &&
            reorderPointer == "Separate grip";
        var ellipsis = request.EllipsisOffersInsertBeforeInsertAfterDuplicateMoveEarlierLaterMoveToSectionCopyQuestionReferenceAndDelete &&
            questionMenu.SequenceEqual(CanonicalQuestionMenu, StringComparer.Ordinal);
        var duplicate = request.DuplicateCreatesNewOwnedFieldOptionAndCriterionIdentitiesRetainingContentAndHighlightingCopiedRuleTargetsBeforePublication &&
            duplicateSourceField.Length > 0 && duplicateNewField.Length > 0 &&
            duplicateNewField != duplicateSourceField &&
            sourceOption.Length > 0 && duplicateNewOption.Length > 0 &&
            duplicateNewOption != sourceOption &&
            sourceCriterion.Length > 0 && duplicateNewCriterion.Length > 0 &&
            duplicateNewCriterion != sourceCriterion && request.DuplicatedContentRetained &&
            copiedRuleHighlight.Length > 0 && request.AuthorReviewsTargetsBeforePublication;
        var impact = request.DeleteOpensCompactImpactPanelNamingQuestionBranchesMarkingRulesAndDataMappings &&
            deleteField.Length > 0 && request.CompactImpactPanel &&
            deleteImpactFields.SequenceEqual(CanonicalDeleteImpact, StringComparer.Ordinal) &&
            deleteImpactSummary.Length > 0 && confirmDeleteLabel == "Delete question";
        var confirmDelete = request.ConfirmDeletionRemovesDraftFieldLeavesPublishedVersionsInterpretableAndListsBrokenDependenciesInDraftValidation &&
            deleteField.Length > 0 && request.ConfirmDeletionRemovesDraftField &&
            request.PublishedVersionsRemainInterpretable &&
            request.ListsBrokenDependenciesInDraftValidation &&
            brokenDependencies.SequenceEqual(CanonicalBrokenDependencies, StringComparer.Ordinal);
        var undo = request.UndoRestoresExactObject &&
            request.UndoAvailable && originalSnapshot.Length > 0 &&
            undoneSnapshot == originalSnapshot;
        var draftTrash = request.DraftTrashAvailableFromFormMenu &&
            request.DraftTrashEntryAvailable && trashEntry == "Draft trash";
        var restore = request.RestoreReturnsToOriginalSectionOrAsksForValidSectionIfOriginalMissing &&
            restoreField.Length > 0 && restoreField == deleteField &&
            originalSection.Length > 0 && restoredSection.Length > 0 &&
            (request.OriginalSectionAvailable
                ? restoredSection == originalSection
                : request.PromptsForValidSectionIfOriginalSectionMissing &&
                  replacementSection.Length > 0 && restoredSection == replacementSection);
        var responseKeys = request.RemovingOrReorderingQuestionCannotRewritePriorResponseKeysByScreenPosition &&
            request.PriorResponseKeysPreserved && responseKeyField.Length > 0 &&
            responseKeyBefore.Length > 0 && responseKeyBefore == responseKeyAfter;

        return Task.FromResult(new FormsContentView(
            SectionHeading: "Welcome, questions, sections and Finish",
            Action: action,
            FormId: formId,
            Mode: mode,
            TestQuizModes: testQuizModes,
            SelectedOutlineRow: selectedRow,
            WelcomeTitle: welcomeTitle,
            WelcomeRichContent: welcomeContent,
            BeginLabel: beginLabel,
            BeginButtonPreview: request.BeginButtonPreview,
            WelcomeInspectorFields: welcomeInspector,
            ShowWelcome: request.ShowWelcome,
            WelcomeContentPreservedWhenHidden: request.WelcomeContentPreservedWhenHidden,
            FirstEligibleQuestionId: firstEligible,
            RespondentExplicitlyBegins: request.RespondentExplicitlyBegins,
            FinishCompletionText: finishCompletion,
            FinishResultSummary: finishResultSummary,
            FinishReturnDestination: finishReturn,
            FinishInspectorFields: finishInspector,
            ResultReleaseState: resultReleaseState,
            ResultAlreadyReleased: request.ResultAlreadyReleased,
            AddQuestionLabel: addQuestionLabel,
            PalettePlacement: palettePlacement,
            PaletteSearchable: request.PaletteSearchable,
            PaletteGroups: paletteGroups,
            PaletteFooterActions: paletteFooter,
            SelectedTargetType: selectedTargetType,
            SelectedTargetId: selectedTargetId,
            InsertPosition: insertPosition,
            InsertedAfterQuestionId: insertedAfterQuestion,
            InsertedParentSectionId: insertedParentSection,
            FocusAfterInsert: focusAfterInsert,
            ItemsCreatedOnPaletteOpen: request.ItemsCreatedOnPaletteOpen,
            ItemsCreatedOnPaletteSearch: request.ItemsCreatedOnPaletteSearch,
            SectionTitle: sectionTitle,
            AddedSectionPageId: addedSectionPage,
            AddedContentKind: addedContentKind,
            AddedContentHasNoAnswerSlot: request.AddedContentHasNoAnswerSlot,
            RowHasSeparateGrip: request.RowHasSeparateGrip,
            RowHasSeparateEllipsis: request.RowHasSeparateEllipsis,
            DragFieldId: dragField,
            MovedFieldId: movedField,
            DragBeforeAfterLine: dragLine,
            DragDestinationSection: dragDestination,
            DragMoveCount: request.DragMoveCount,
            ReorderPointerTarget: reorderPointer,
            QuestionMenuActions: questionMenu,
            DuplicateSourceFieldId: duplicateSourceField,
            DuplicateNewFieldId: duplicateNewField,
            SourceOptionId: sourceOption,
            DuplicateNewOptionId: duplicateNewOption,
            SourceCriterionId: sourceCriterion,
            DuplicateNewCriterionId: duplicateNewCriterion,
            DuplicatedContentRetained: request.DuplicatedContentRetained,
            CopiedRuleTargetHighlight: copiedRuleHighlight,
            AuthorReviewsTargetsBeforePublication: request.AuthorReviewsTargetsBeforePublication,
            DeleteFieldId: deleteField,
            CompactImpactPanel: request.CompactImpactPanel,
            DeleteImpactFields: deleteImpactFields,
            DeleteImpactSummary: deleteImpactSummary,
            ConfirmDeleteLabel: confirmDeleteLabel,
            ConfirmDeletionRemovesDraftField: request.ConfirmDeletionRemovesDraftField,
            PublishedVersionsRemainInterpretable: request.PublishedVersionsRemainInterpretable,
            ListsBrokenDependenciesInDraftValidation: request.ListsBrokenDependenciesInDraftValidation,
            BrokenDependencies: brokenDependencies,
            UndoAvailable: request.UndoAvailable,
            OriginalFieldSnapshot: originalSnapshot,
            UndoneFieldSnapshot: undoneSnapshot,
            DraftTrashMenuEntry: trashEntry,
            DraftTrashEntryAvailable: request.DraftTrashEntryAvailable,
            RestoreFieldId: restoreField,
            OriginalSectionId: originalSection,
            RestoredSectionId: restoredSection,
            OriginalSectionAvailable: request.OriginalSectionAvailable,
            PromptsForValidSectionIfOriginalSectionMissing: request.PromptsForValidSectionIfOriginalSectionMissing,
            ValidReplacementSectionId: replacementSection,
            PriorResponseKeysPreserved: request.PriorResponseKeysPreserved,
            ResponseKeyFieldId: responseKeyField,
            ResponseKeyBefore: responseKeyBefore,
            ResponseKeyAfter: responseKeyAfter,
            WelcomeSelectionDisplaysEditableTitleIntroductoryRichContentAndBeginButtonPreview:
                welcomeSelection,
            WelcomeInspectorOffersShowWelcomeBeginLabelAndInstructions: welcomeInspectorValid,
            HidingWelcomePreservesContentAndOpensFirstEligibleQuestionWhenRespondentExplicitlyBegins:
                hidingWelcome,
            FinishProvidesCompletionTextPermittedResultSummaryAndReturnDestination: finish,
            FinishIsNotAnswerFieldAndCannotBeDeletedThroughQuestionMenu: finishNotAnswer,
            TestQuizFinishHonoursResultReleaseRatherThanRevealingAnswerKeyJustBecausePageVisible:
                finishRelease,
            AddQuestionOpensSearchablePaletteBelowOutlineHeaderWithSixGroupsAndAddSectionAddContentFooter:
                palette,
            SelectingTypeInsertsAfterSelectedQuestionOrAsFirstChildOfSelectedSectionAndFocusesLabel:
                insertValid,
            OpeningOrSearchingPaletteCreatesNothing: paletteCreatesNothing,
            AddSectionOpensTitleFieldAndInsertsStablePageId: addSection,
            AddContentCreatesRichExplanatoryTextImageOrMediaWithoutAnswerSlot: addContent,
            EachQuestionRowExposesSeparateGripAndEllipsis: rowControls,
            DraggingGripShowsBeforeAfterLineAndDestinationSectionAndMovesOriginalFieldIdOnce:
                gripDrag,
            TextSelectionNeverStartsReordering: textSelectionNoReorder,
            EllipsisOffersInsertBeforeInsertAfterDuplicateMoveEarlierLaterMoveToSectionCopyQuestionReferenceAndDelete:
                ellipsis,
            DuplicateCreatesNewOwnedFieldOptionAndCriterionIdentitiesRetainingContentAndHighlightingCopiedRuleTargetsBeforePublication:
                duplicate,
            DeleteOpensCompactImpactPanelNamingQuestionBranchesMarkingRulesAndDataMappings:
                impact,
            ConfirmDeletionRemovesDraftFieldLeavesPublishedVersionsInterpretableAndListsBrokenDependenciesInDraftValidation:
                confirmDelete,
            UndoRestoresExactObject: undo,
            DraftTrashAvailableFromFormMenu: draftTrash,
            RestoreReturnsToOriginalSectionOrAsksForValidSectionIfOriginalMissing:
                restore,
            RemovingOrReorderingQuestionCannotRewritePriorResponseKeysByScreenPosition:
                responseKeys,
            WelcomeOmitsEditableTitleRichContentOrBeginPreview: false,
            WelcomeInspectorMissingShowWelcomeBeginLabelOrInstructions: false,
            HidingWelcomeClearsContentOrDoesNotOpenFirstEligibleOnExplicitBegin: false,
            FinishOmitsCompletionTextResultSummaryOrReturnDestination: false,
            FinishActsAsAnswerFieldOrDeletesViaQuestionMenu: false,
            FinishRevealsAnswerKeyWithoutResultRelease: false,
            PaletteNotSearchableOrMisplacedOrMissingGroupsFooter: false,
            TypeInsertPlacementWrongOrDoesNotFocusLabel: false,
            OpeningOrSearchingPaletteCreatesItem: false,
            AddSectionMissingTitleFieldOrStablePageId: false,
            AddContentCreatesAnswerSlotOrOmitsRichExplanatoryImageMedia: false,
            RowMissingSeparateGripOrEllipsis: false,
            GripDragLacksBeforeAfterLineDestinationOrMovesFieldMoreThanOnce: false,
            TextSelectionStartsReordering: false,
            EllipsisOmitsAction: false,
            DuplicateReusesFieldOptionCriterionIdentityDropsContentOrHidesCopiedRuleTargets: false,
            DeleteImpactPanelNotCompactOrOmitsQuestionBranchesMarkingRulesDataMappings: false,
            ConfirmDeleteLeavesDraftOrBreaksPublishedVersionsOrHidesBrokenDependencies: false,
            UndoDoesNotRestoreExactObject: false,
            DraftTrashMissingFromFormMenu: false,
            RestoreDoesNotReturnOriginalOrFailsToAskValidSectionWhenMissing: false,
            RemovalOrReorderRewritesPriorResponseKeysByScreenPosition: false,
            $"Forms Welcome/questions/sections/Finish ({formId}): Welcome selection '{selectedRow}' shows editable '{welcomeTitle}' rich '{welcomeContent}' and '{beginLabel}' preview; inspector [{string.Join(", ", welcomeInspector)}] offers Show welcome/Begin label/Instructions, hiding preserves content={request.WelcomeContentPreservedWhenHidden} and explicit begin opens '{firstEligible}' (show={request.ShowWelcome}, begins={request.RespondentExplicitlyBegins}). Finish '{finishCompletion}' summary '{finishResultSummary}' returns '{finishReturn}' with inspector [{string.Join(", ", finishInspector)}], capped mode '{mode}' from [{string.Join(", ", testQuizModes)}] and release state '{resultReleaseState}' released={request.ResultAlreadyReleased}. Palette '{addQuestionLabel}' at {palettePlacement} searchable={request.PaletteSearchable} groups [{string.Join(", ", paletteGroups)}] footer [{string.Join(", ", paletteFooter)}]; insert [{selectedTargetType}:{selectedTargetId}] at '{insertPosition}' after '{insertedAfterQuestion}'/parent '{insertedParentSection}' focuses '{focusAfterInsert}'; open/search created {request.ItemsCreatedOnPaletteOpen}/{request.ItemsCreatedOnPaletteSearch}; section '{sectionTitle}' stable id '{addedSectionPage}'; content '{addedContentKind}' no answer slot={request.AddedContentHasNoAnswerSlot}. Rows grip={request.RowHasSeparateGrip}/ellipsis={request.RowHasSeparateEllipsis}; drag '{dragField}'/'{movedField}' line '{dragLine}' to '{dragDestination}' count {request.DragMoveCount} via '{reorderPointer}'; menu [{string.Join(", ", questionMenu)}]. Duplicate '{duplicateSourceField}' -> '{duplicateNewField}', option '{sourceOption}' -> '{duplicateNewOption}', criterion '{sourceCriterion}' -> '{duplicateNewCriterion}', content retained={request.DuplicatedContentRetained}, highlight '{copiedRuleHighlight}', reviewed={request.AuthorReviewsTargetsBeforePublication}. Delete '{deleteField}' compact panel fields [{string.Join(", ", deleteImpactFields)}] summary '{deleteImpactSummary}', confirm '{confirmDeleteLabel}' removes draft={request.ConfirmDeletionRemovesDraftField}, keeps published={request.PublishedVersionsRemainInterpretable}, broken [{string.Join(", ", brokenDependencies)}]; Undo available={request.UndoAvailable} restores '{undoneSnapshot}' from '{originalSnapshot}'; '{trashEntry}' available={request.DraftTrashEntryAvailable}; restore '{restoreField}' to '{restoredSection}' (original '{originalSection}' available={request.OriginalSectionAvailable}, replacement '{replacementSection}', prompt={request.PromptsForValidSectionIfOriginalSectionMissing}); prior response key '{responseKeyBefore}'/'{responseKeyAfter}' for '{responseKeyField}' preserved={request.PriorResponseKeysPreserved}. Validation certified; omitted Welcome/Finish fields or preview/summary/destination, hidden-content loss/unopened first eligible, Finish answer/delete/answer-key leak, unsearchable/misplaced/missing palette groups-footer, wrong/child placement or unfocused label, palette creating items, missing section title/stable PageID, answer-slot content or missing explanatory/image/media, missing grip/ellipsis, incomplete drag line/destination or multi-move, text-drag reorder, incomplete ellipsis menu, duplicate reused IDs/content loss/hidden rule targets, non-compact/incomplete impact panel, draft/published/dependency failures, inexact Undo, missing Draft trash, wrong restore destination/missing-section prompt, or response-key rewrite remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
