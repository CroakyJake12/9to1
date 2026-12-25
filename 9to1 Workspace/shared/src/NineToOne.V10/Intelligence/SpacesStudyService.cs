using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Study overview, subject catalogue, topic import and topic management contracts.</summary>
public sealed class SpacesStudyService : ISpacesStudyService
{
    private static readonly string[] CanonicalViews =
        ["Overview", "Subject workspace", "Topic/Revision Bank", "Study Session"];
    private static readonly string[] CanonicalSidebar =
        ["Subjects", "My Progress", "Planner", "Revision Bank", "Recent conversations", "Revise These (up to 3 evidence-based)"];
    private static readonly string[] CanonicalOverviewPanels = ["Weekly study time", "Recorded progress"];
    private static readonly string[] CanonicalOverviewBelow = ["Review next", "Upcoming assignments"];
    private static readonly string[] CanonicalActionRow =
        ["Manage subjects | library icon", "Import topic structure | file-upload icon", "Prepare a test | clipboard/list icon"];
    private static readonly string[] CanonicalResponse = ["Presentation dropdown", "Study mode group"];
    private static readonly string[] CanonicalModes =
        ["Learn | book icon", "Practise | pencil icon", "Test | clipboard/tick icon", "Review | circular-arrow icon"];
    private static readonly string[] CanonicalIdentityFields =
        ["Name", "Optional course/specification reference", "Optional source version", "Label/coverage explanation"];
    private static readonly string[] CanonicalImportMappings =
        ["Existing topic retained", "New user-defined topic"];
    private static readonly string[] CanonicalTopicColumns = ["Section", "Topic", "Evidence", "Row actions"];
    private static readonly string[] CanonicalTopicActions =
        ["Rename", "Move", "Up arrow", "Down arrow", "Unlink"];
    private static readonly string[] CanonicalAddTopicFields = ["Topic name", "Optional Section"];

    public Task<SpacesStudyView> ApplyAsync(SpacesStudyRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenStudy";
        var subjectId = request.SubjectId?.Trim() ?? string.Empty;
        var subjectName = request.SubjectName?.Trim() ?? string.Empty;
        var view = request.View?.Trim() ?? string.Empty;
        var views = Normalise(request.RetainedViews, CanonicalViews);
        var sidebar = Normalise(request.ContextSidebar, CanonicalSidebar);
        var overviewPanels = Normalise(request.OverviewPanels, CanonicalOverviewPanels);
        var overviewBelow = Normalise(request.OverviewBelow, CanonicalOverviewBelow);
        var actionRow = Normalise(request.ActionRow, CanonicalActionRow);
        var response = Normalise(request.ResponseSection, CanonicalResponse);
        var modes = Normalise(request.StudyModes, CanonicalModes);
        var catalogueHeading = request.CatalogueHeading?.Trim() ?? string.Empty;
        var createPanel = request.CreateSubjectPanel?.Trim() ?? string.Empty;
        var identityFields = Normalise(request.SubjectIdentityFields, CanonicalIdentityFields);
        var importPanel = request.ImportPanel?.Trim() ?? string.Empty;
        var mappings = Normalise(request.ImportMappings, CanonicalImportMappings);
        var topicsHeading = request.TopicsHeading?.Trim() ?? string.Empty;
        var topicColumns = Normalise(request.TopicColumns, CanonicalTopicColumns);
        var topicActions = Normalise(request.TopicRowActions, CanonicalTopicActions);
        var addPanel = request.AddTopicPanel?.Trim() ?? string.Empty;
        var addFields = Normalise(request.AddTopicFields, CanonicalAddTopicFields);

        var section = subjectId.Length > 0 && subjectName.Length > 0 && action.Length > 0;
        var overviewOk = view.Length > 0 &&
            views.SequenceEqual(CanonicalViews, StringComparer.Ordinal) &&
            request.SharedComposerBelowMainContent &&
            sidebar.SequenceEqual(CanonicalSidebar, StringComparer.Ordinal) &&
            actionRow.SequenceEqual(CanonicalActionRow, StringComparer.Ordinal) &&
            overviewPanels.SequenceEqual(CanonicalOverviewPanels, StringComparer.Ordinal) &&
            overviewBelow.SequenceEqual(CanonicalOverviewBelow, StringComparer.Ordinal) &&
            response.SequenceEqual(CanonicalResponse, StringComparer.Ordinal) &&
            modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) &&
            request.SelectedModeAccentTinted &&
            request.WideModesCarryIconsNarrowOmitsIconsRetainingLabels &&
            request.AnswerSourceGroupBelowModeGroup &&
            request.ChangingModePreservesConversationTopicSourcesAndAnswerDraft;
        var catalogueOk = catalogueHeading == "Your subjects" &&
            request.CreateSubjectFilledPlusUpperRight &&
            request.FindSubjectFullWidthBelowHeader &&
            request.SubjectCardsRoundedTwoColumnsThenOneNarrow &&
            request.SubjectCardNameAboveCourseReferenceTopicCountPillSourceVersion &&
            request.OpenSubjectUpRightArrowAndUnfilledEditDetailsUnderneath &&
            createPanel == "Course identity" &&
            identityFields.SequenceEqual(CanonicalIdentityFields, StringComparer.Ordinal) &&
            request.SaveSubjectTickBeforeCancelBelowFields &&
            request.UserEnteredLabelShownAsLabelNotOfficialCoverage;
        var importOk = importPanel == "Review before adding topics" &&
            request.HierarchyTextFieldLargeLabelledAtTopAndPreviewBelowWithEyeIcon &&
            request.PreviewKeepsSuppliedTextVisibleAndAddsSectionTopicMappingTable &&
            mappings.SequenceEqual(CanonicalImportMappings, StringComparer.Ordinal) &&
            request.MappingUsesExplicitPills &&
            request.ExplanatoryNoteFollowsTableThenFilledAddReviewedTopicsWithTick &&
            request.CommitOnlyReviewedHierarchyPreservesExistingIdentitiesAttemptsResources &&
            request.InvalidOrEmptyTextInlineIssueKeepsHierarchyNoCommit;
        var topicsOk = topicsHeading == "Topics" &&
            request.SubjectNameAndTopicsHeadingAboveTableImportStructureRightFileUpload &&
            topicColumns.SequenceEqual(CanonicalTopicColumns, StringComparer.Ordinal) &&
            topicActions.SequenceEqual(CanonicalTopicActions, StringComparer.Ordinal) &&
            request.RowActionsAlwaysVisible &&
            request.RenameAndMoveOpenFocusedDialogs &&
            request.ArrowButtonsChangeDisplayedOrdering &&
            request.UnlinkRemovesDisplayedSyllabusAppearanceRetainsIdentityEvidenceResources &&
            addPanel == "Add a topic" &&
            addFields.SequenceEqual(CanonicalAddTopicFields, StringComparer.Ordinal) &&
            request.TopicNameRequired &&
            request.AddTopicFilledPlusWrapsNarrow &&
            request.NewOrImportedTopicsRemainNotAssessedUntilEvidence;

        var all = section && overviewOk && catalogueOk && importOk && topicsOk;
        return Task.FromResult(new SpacesStudyView(
            SectionHeading: "Study overview, subject catalogue, topic import and topic management",
            Action: action,
            SubjectId: subjectId,
            SubjectName: subjectName,
            View: view,
            RetainedViews: views,
            SharedComposerBelowMainContent: request.SharedComposerBelowMainContent,
            ContextSidebar: sidebar,
            OverviewPanels: overviewPanels,
            OverviewBelow: overviewBelow,
            ActionRow: actionRow,
            ResponseSection: response,
            StudyModes: modes,
            SelectedModeAccentTinted: request.SelectedModeAccentTinted,
            WideModesCarryIconsNarrowOmitsIconsRetainingLabels:
                request.WideModesCarryIconsNarrowOmitsIconsRetainingLabels,
            AnswerSourceGroupBelowModeGroup: request.AnswerSourceGroupBelowModeGroup,
            ChangingModePreservesConversationTopicSourcesAndAnswerDraft:
                request.ChangingModePreservesConversationTopicSourcesAndAnswerDraft,
            CatalogueHeading: catalogueHeading,
            CreateSubjectFilledPlusUpperRight: request.CreateSubjectFilledPlusUpperRight,
            FindSubjectFullWidthBelowHeader: request.FindSubjectFullWidthBelowHeader,
            SubjectCardsRoundedTwoColumnsThenOneNarrow: request.SubjectCardsRoundedTwoColumnsThenOneNarrow,
            SubjectCardNameAboveCourseReferenceTopicCountPillSourceVersion:
                request.SubjectCardNameAboveCourseReferenceTopicCountPillSourceVersion,
            OpenSubjectUpRightArrowAndUnfilledEditDetailsUnderneath:
                request.OpenSubjectUpRightArrowAndUnfilledEditDetailsUnderneath,
            CreateSubjectPanel: createPanel,
            SubjectIdentityFields: identityFields,
            SaveSubjectTickBeforeCancelBelowFields: request.SaveSubjectTickBeforeCancelBelowFields,
            UserEnteredLabelShownAsLabelNotOfficialCoverage: request.UserEnteredLabelShownAsLabelNotOfficialCoverage,
            ImportPanel: importPanel,
            HierarchyTextFieldLargeLabelledAtTopAndPreviewBelowWithEyeIcon:
                request.HierarchyTextFieldLargeLabelledAtTopAndPreviewBelowWithEyeIcon,
            PreviewKeepsSuppliedTextVisibleAndAddsSectionTopicMappingTable:
                request.PreviewKeepsSuppliedTextVisibleAndAddsSectionTopicMappingTable,
            ImportMappings: mappings,
            MappingUsesExplicitPills: request.MappingUsesExplicitPills,
            ExplanatoryNoteFollowsTableThenFilledAddReviewedTopicsWithTick:
                request.ExplanatoryNoteFollowsTableThenFilledAddReviewedTopicsWithTick,
            CommitOnlyReviewedHierarchyPreservesExistingIdentitiesAttemptsResources:
                request.CommitOnlyReviewedHierarchyPreservesExistingIdentitiesAttemptsResources,
            InvalidOrEmptyTextInlineIssueKeepsHierarchyNoCommit:
                request.InvalidOrEmptyTextInlineIssueKeepsHierarchyNoCommit,
            TopicsHeading: topicsHeading,
            SubjectNameAndTopicsHeadingAboveTableImportStructureRightFileUpload:
                request.SubjectNameAndTopicsHeadingAboveTableImportStructureRightFileUpload,
            TopicColumns: topicColumns,
            TopicRowActions: topicActions,
            RowActionsAlwaysVisible: request.RowActionsAlwaysVisible,
            RenameAndMoveOpenFocusedDialogs: request.RenameAndMoveOpenFocusedDialogs,
            ArrowButtonsChangeDisplayedOrdering: request.ArrowButtonsChangeDisplayedOrdering,
            UnlinkRemovesDisplayedSyllabusAppearanceRetainsIdentityEvidenceResources:
                request.UnlinkRemovesDisplayedSyllabusAppearanceRetainsIdentityEvidenceResources,
            AddTopicPanel: addPanel,
            AddTopicFields: addFields,
            TopicNameRequired: request.TopicNameRequired,
            AddTopicFilledPlusWrapsNarrow: request.AddTopicFilledPlusWrapsNarrow,
            NewOrImportedTopicsRemainNotAssessedUntilEvidence:
                request.NewOrImportedTopicsRemainNotAssessedUntilEvidence,
            SpacesStudySectionDeclared: section,
            StudyOverviewViewsSidebarActionRowResponsePanelModesChangePreservesSatisfied: overviewOk,
            SubjectCatalogueCreateIdentityLabelCoverageSearchCardsOpenEditSatisfied: catalogueOk,
            ImportReviewHierarchyPreviewMappingPillsCommitInvalidIssueSatisfied: importOk,
            TopicManagementColumnsActionsRenameMoveArrowsUnlinkAddTopicNotAssessedSatisfied: topicsOk,
            StudyOverviewViewsSidebarActionRowResponsePanelModesChangePreservesBroken: !overviewOk,
            SubjectCatalogueCreateIdentitySearchCardsOpenEditLabelCoverageBroken: !catalogueOk,
            ImportReviewHierarchyPreviewMappingCommitInvalidIssueBroken: !importOk,
            TopicManagementColumnsActionsRenameMoveArrowsUnlinkAddTopicNotAssessedBroken: !topicsOk,
            Message: $"Study ({subjectId}, '{subjectName}', view '{view}'): retained views [{string.Join(", ", views)}] shared composer below content={request.SharedComposerBelowMainContent} sidebar [{string.Join(", ", sidebar)}] action row [{string.Join(" | ", actionRow)}] overview panels [{string.Join(", ", overviewPanels)}] below [{string.Join(", ", overviewBelow)}] response [{string.Join(", ", response)}] modes [{string.Join(", ", modes)}] accent selected={request.SelectedModeAccentTinted} wide icons/narrow labels retained={request.WideModesCarryIconsNarrowOmitsIconsRetainingLabels} answer sources below modes={request.AnswerSourceGroupBelowModeGroup} mode change preserves conversation/topic/sources/draft={request.ChangingModePreservesConversationTopicSourcesAndAnswerDraft}. Subject catalogue '{catalogueHeading}' create plus upper-right={request.CreateSubjectFilledPlusUpperRight} find full-width below header={request.FindSubjectFullWidthBelowHeader} rounded 2->1 narrow={request.SubjectCardsRoundedTwoColumnsThenOneNarrow} card name/course/ref/count-pill/source-version={request.SubjectCardNameAboveCourseReferenceTopicCountPillSourceVersion} open up-right/edit details={request.OpenSubjectUpRightArrowAndUnfilledEditDetailsUnderneath} create panel '{createPanel}' fields [{string.Join(", ", identityFields)}] save tick before cancel below={request.SaveSubjectTickBeforeCancelBelowFields} label not official coverage={request.UserEnteredLabelShownAsLabelNotOfficialCoverage}. Import panel '{importPanel}' large hierarchy top/preview below eye={request.HierarchyTextFieldLargeLabelledAtTopAndPreviewBelowWithEyeIcon} preview keeps text/table={request.PreviewKeepsSuppliedTextVisibleAndAddsSectionTopicMappingTable} mappings [{string.Join(", ", mappings)}] pills={request.MappingUsesExplicitPills} note then filled add tick={request.ExplanatoryNoteFollowsTableThenFilledAddReviewedTopicsWithTick} commit only reviewed/preserves identities attempts resources={request.CommitOnlyReviewedHierarchyPreservesExistingIdentitiesAttemptsResources} invalid/empty inline issue/keeps hierarchy/no commit={request.InvalidOrEmptyTextInlineIssueKeepsHierarchyNoCommit}. Topics heading '{topicsHeading}' subject/heading above table/import right file-upload={request.SubjectNameAndTopicsHeadingAboveTableImportStructureRightFileUpload} columns [{string.Join(", ", topicColumns)}] actions [{string.Join(", ", topicActions)}] always visible={request.RowActionsAlwaysVisible} rename/move dialogs={request.RenameAndMoveOpenFocusedDialogs} arrows reorder={request.ArrowButtonsChangeDisplayedOrdering} unlink retains identity/evidence/resources={request.UnlinkRemovesDisplayedSyllabusAppearanceRetainsIdentityEvidenceResources} add panel '{addPanel}' fields [{string.Join(", ", addFields)}] name required={request.TopicNameRequired} filled plus wraps narrow={request.AddTopicFilledPlusWrapsNarrow} new/imported Not assessed={request.NewOrImportedTopicsRemainNotAssessedUntilEvidence}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
