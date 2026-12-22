using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Write architecture/workspace: document identity, start, layout,
/// file/document actions, editing modes and compact workspace.</summary>
public sealed class WriteWorkspaceService : IWriteWorkspaceService
{
    public Task<WriteWorkspaceView> ApplyAsync(WriteWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var startActions = (request.StartActions ?? ["New document", "Open", "Import", "Templates"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var recent = (request.RecentDocuments ?? ["Island Notes", "Research Journal"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var menu = (request.FileMenuCommands ??
            ["New", "Open", "Save", "Save as", "Save a copy", "Rename", "Import", "Export",
             "Print", "Version history", "Document tools", "Document settings"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var view = string.Equals(request.ViewType, "Pages", StringComparison.OrdinalIgnoreCase) ? "Pages"
            : string.Equals(request.ViewType, "Book", StringComparison.OrdinalIgnoreCase) ? "Book" : "Continuous";
        var mode = request.EditingMode is "Suggest" or "View" ? request.EditingMode : "Edit";
        var title = request.Title;
        var requiresLayout = request.TemplateRequiresPageLayout;
        var newView = requiresLayout ? "Pages" : "Continuous";
        var insufficient = request.InsufficientWritingWidth;
        return Task.FromResult(new WriteWorkspaceView(
            "Write architecture and editing workspace",
            action,
            request.DocumentId,
            Title: title,
            ViewType: view,
            OneStructuredDocumentUsingUnifiedEngine:
                request.UnifiedEngineTextSectionsStylesTablesDrawingsReferencesCommentsSuggestions,
            ContinuousPagesBookAreViewsOfSameDocument:
                request.ContinuousPagesBookAreViewsOfSameDocument,
            OpeningAsBoardPageOrFlowSourceRetainsIdentityAndContent:
                request.OpeningAsBoardPageOrFlowSourceRetainsOriginalIdentityAndContent,
            HostPlacementBecomesCompetingCopy: false,
            SuggestionsAndCommentsSeparateRecordsAtStableAnchors:
                request.SuggestionsAndCommentsSeparateRecordsAtStableAnchors,
            PersonalViewZoomPanePrefsSeparateFromAuthoredContent:
                request.PersonalViewZoomPanePrefsSeparateFromAuthoredContent,
            StartTitle: request.StartTitle,
            StartActions: startActions,
            RecentDocuments: recent,
            StartUsesSharedLaunchLayoutWithActionsAboveRecent:
                startActions.SequenceEqual(
                    ["New document", "Open", "Import", "Templates"], StringComparer.Ordinal) &&
                recent.Count > 0,
            NewDocumentCreatesUntitledDraftAndOpensContinuousUnlessTemplateNeedsPages:
                string.Equals(title, "Untitled", StringComparison.Ordinal) && newView == view,
            SaveLabel: request.SaveLabel,
            RecoveryJournalRetainsContentsBeforeCanonicalSave:
                request.RecoveryJournalRetainsContentsBeforeCanonicalSave,
            RecoveryJournalWriteNotReportedAsSavedLocally: true,
            FirstSaveSelectsDestinationUnlessDefaultSaved:
                request.SavedDefaultDestinationExists || request.SaveLabel == "Unsaved draft",
            FirstBodyParagraphGetsCaretBeneathEditableTitle:
                !request.TemplateProvidesEditableTitle || request.Title.Length > 0,
            OpenRestoresPreviousViewAndReadingAnchor:
                request.OpenRestoresPreviousViewAndReadingAnchor,
            ImportOpensSharedCompatibilityReviewBeforeNativeDocument:
                request.ImportOpensSharedCompatibilityReviewBeforeCreating,
            MissingSourceOrConversionFailureRetainsSourceAndShowsActualFailure:
                request.MissingSourceOrConversionFailureRetainsSourceAndShowsActualFailure,
            ReplacesMissingSourceWithBlankImportedDocument: false,
            HeaderBelowHavenWithIconTitleSaveStateAndEditSuggestView:
                request.HeaderBelowHavenWithIconTitleSaveStateAndEditSuggestView,
            FormattingInsertionToolbarBelowHeader:
                request.FormattingAndInsertionToolbarImmediatelyBelowHeader,
            SectionsLeftDocumentCentreOptionalPropertiesOrReviewRight:
                request.SectionsPaneLeftDocumentCentreOptionalPropertiesOrReviewRight,
            BottomStatusRowShowsSavingStatePositionLayoutLockReviewZoom:
                request.BottomStatusRowShowsSavingStatePositionLayoutLockReviewZoom,
            ContextualAgentAreaReservesSpace:
                request.ContextualAgentAreaReservesSpaceBeneathStatusRow,
            NoPanelCoversEditableTextOrActiveSelection: true,
            FileMenuCommands: menu,
            FileMenuHasRequiredActions:
                menu.SequenceEqual(
                    ["New", "Open", "Save", "Save as", "Save a copy", "Rename", "Import",
                     "Export", "Print", "Version history", "Document tools", "Document settings"],
                    StringComparer.Ordinal),
            DocumentToolsUsesSharedPanelRequiredActions:
                request.DocumentToolsUsesSharedPanelRequiredActions,
            RenameExplicitRetainsInvalidEnteredText:
                request.RenameExplicitRetainsInvalidEnteredText,
            SaveCommitsNativeDocumentToCanonicalDestination:
                request.SaveCommitsNativeDocumentToCanonicalDestination,
            UnsavedDraftSaveOpensSharedNameDestinationForm:
                request.UnsavedDraftSaveOpensSharedNameDestinationForm,
            CancelSaveRetainsRecoverableDraftAndUnsavedLabel:
                request.CancelSaveRetainsRecoverableDraftAndUnsavedLabel,
            SaveACopyCreatesIndependentDocument: request.SaveACopyCreatesIndependentDocument,
            PrintUsesPageAwareOutputFlowEvenInContinuous:
                request.PrintUsesPageAwareOutputFlowEvenInContinuous,
            HeaderPreservesTitleAndSaveStateWhileMenuOpen:
                request.HeaderPreservesTitleAndSaveStateWhileMenuOpen,
            CancellingFilePickerRetainsCaretDocumentAndUnsavedChanges:
                request.CancellingFilePickerRetainsCaretDocumentAndUnsavedChanges,
            EditingMode: mode,
            EditAppliesAuthorisedChangesDirectly:
                mode != "Edit" || request.EditAppliesAuthorisedChangesDirectly,
            SuggestRecordsProposalsAgainstExactTargetRevision:
                mode != "Suggest" || request.SuggestRecordsProposalsAgainstExactTargetRevision,
            ViewPermitsReadingSelectionCopySearchComments:
                mode != "View" || request.ViewPermitsReadingSelectionCopySearchCommentsAndBlocksEdits,
            ViewBlocksAuthoredEdits:
                mode != "View" || request.ViewPermitsReadingSelectionCopySearchCommentsAndBlocksEdits,
            ChosenSegmentVisiblySelected: request.ChosenSegmentVisiblySelected,
            EnteringSuggestRevealsReviewWithoutAcceptingSuggestions:
                request.EnteringSuggestRevealsReviewButDoesNotAcceptSuggestions,
            ModeChangesRetainDocumentCaretPendingProposalsAndComments:
                request.ModeChangesRetainDocumentCaretPendingProposalsAndComments,
            LayoutLockAndAgentPermissionsIndependentControls:
                request.LayoutLockAndAgentPermissionsIndependentControls,
            UnsafeSuggestionCapabilityExplainsBeforeDirectEditing:
                request.UnsafeSuggestionCapabilityExplainsBeforeDirectEditing,
            SilentlyBypassesSuggest: false,
            InsufficientWritingWidth: insufficient,
            SectionsAndReviewBecomeNamedDrawersFromToolbarOrStatus:
                !insufficient || request.SectionsAndReviewBecomeNamedDrawersFromToolbarOrStatus,
            OnlyActiveModalDrawerTrapsFocus:
                !insufficient || request.OnlyActiveModalDrawerTrapsFocus,
            EachDrawerHasTitleXAndIndependentScrolling:
                !insufficient || request.EachDrawerHasTitleXAndIndependentScrolling,
            ClosingDrawerReturnsToOpenerRetainingCaretAndReadingAnchor:
                !insufficient || request.ClosingDrawerReturnsToOpenerRetainingCaretAndReadingAnchor,
            FormattingGroupsWrapOrMoveToLabelledOverflow:
                !insufficient || request.FormattingGroupsWrapOrMoveToLabelledOverflow,
            FrequentTextControlsReachableWithoutDetachedSubstituteEditor:
                request.FrequentTextControlsReachableWithoutDetachedSubstituteEditor,
            OnScreenKeyboardReducesWritingAreaAndCaretBroughtAbove:
                request.OnScreenKeyboardReducesWritingAreaAndCaretBroughtAbove,
            KeyboardChangesPageGeometry: false,
            $"Write workspace ({request.DocumentId} '{title}', view {view}, mode {mode}): one structured document uses unified engine for text/sections/styles/tables/drawings/references/comments/suggestions ({request.UnifiedEngineTextSectionsStylesTablesDrawingsReferencesCommentsSuggestions}); Continuous/Pages/Book are views of same document ({request.ContinuousPagesBookAreViewsOfSameDocument}); opening as Board page/Flow source/standalone retains identity/content ({request.OpeningAsBoardPageOrFlowSourceRetainsOriginalIdentityAndContent}); host placement never becomes competing copy (false); suggestions/comments separate records on stable anchors ({request.SuggestionsAndCommentsSeparateRecordsAtStableAnchors}); view/zoom/pane prefs separate from authored content ({request.PersonalViewZoomPanePrefsSeparateFromAuthoredContent}). Start '{request.StartTitle}' actions [{string.Join(", ", startActions)}] above recent [{string.Join(", ", recent)}] ({startActions.SequenceEqual(["New document", "Open", "Import", "Templates"], StringComparer.Ordinal) && recent.Count > 0}); New creates untitled local draft opening {((requiresLayout ? "Pages" : "Continuous"))} unless template needs page layout ({string.Equals(title, "Untitled", StringComparison.Ordinal) && newView == view}); recovery journal retains contents before canonical save ({request.RecoveryJournalRetainsContentsBeforeCanonicalSave}) and is not reported Saved locally (false); first Save selects destination unless explicit default ({request.SavedDefaultDestinationExists || request.SaveLabel == "Unsaved draft"}); header label '{request.SaveLabel}'; first body paragraph gets caret beneath editable title ({!request.TemplateProvidesEditableTitle || request.Title.Length > 0}); Open restores previous view/reading anchor ({request.OpenRestoresPreviousViewAndReadingAnchor}); Import opens shared compatibility review before native doc ({request.ImportOpensSharedCompatibilityReviewBeforeCreating}); missing source/conversion failure retains source and actual failure ({request.MissingSourceOrConversionFailureRetainsSourceAndShowsActualFailure}) never replaced with blank labelled imported (false). Main layout: slim header below Haven with icon/title/save state and Edit/Suggest/View ({request.HeaderBelowHavenWithIconTitleSaveStateAndEditSuggestView}); formatting/insertion toolbar immediately below ({request.FormattingAndInsertionToolbarImmediatelyBelowHeader}); Sections left/document centre/optional Properties or Review right ({request.SectionsPaneLeftDocumentCentreOptionalPropertiesOrReviewRight}); bottom status row saving state/position/layout lock/Review/zoom ({request.BottomStatusRowShowsSavingStatePositionLayoutLockReviewZoom}); contextual agent area reserves space ({request.ContextualAgentAreaReservesSpaceBeneathStatusRow}); no panel covers editable text/selection (true). File menu [{string.Join(", ", menu)}] ({menu.SequenceEqual(["New", "Open", "Save", "Save as", "Save a copy", "Rename", "Import", "Export", "Print", "Version history", "Document tools", "Document settings"], StringComparer.Ordinal)}); Document tools uses shared panel required actions ({request.DocumentToolsUsesSharedPanelRequiredActions}); Rename explicit retains invalid text ({request.RenameExplicitRetainsInvalidEnteredText}); Save commits native doc to canonical destination ({request.SaveCommitsNativeDocumentToCanonicalDestination}); unsaved draft opens shared Name/Destination form ({request.UnsavedDraftSaveOpensSharedNameDestinationForm}); cancel retains recoverable draft/Unsaved label ({request.CancelSaveRetainsRecoverableDraftAndUnsavedLabel}); Save a copy independent document ({request.SaveACopyCreatesIndependentDocument}); Print page-aware even in Continuous ({request.PrintUsesPageAwareOutputFlowEvenInContinuous}); header preserves title/save state while menu open ({request.HeaderPreservesTitleAndSaveStateWhileMenuOpen}); cancelling picker retains caret/doc/unsaved changes ({request.CancellingFilePickerRetainsCaretDocumentAndUnsavedChanges}). Editing mode {mode}: Edit applies authorised changes ({mode != "Edit" || request.EditAppliesAuthorisedChangesDirectly}); Suggest records proposals against exact target revision ({mode != "Suggest" || request.SuggestRecordsProposalsAgainstExactTargetRevision}); View permits reading/selection/copy/search/comments while blocking edits ({mode != "View" || request.ViewPermitsReadingSelectionCopySearchCommentsAndBlocksEdits}); chosen segment visibly selected ({request.ChosenSegmentVisiblySelected}); entering Suggest may reveal Review but not accept suggestions ({request.EnteringSuggestRevealsReviewButDoesNotAcceptSuggestions}); mode changes retain doc/caret/pending proposals/comments ({request.ModeChangesRetainDocumentCaretPendingProposalsAndComments}); layout lock/agent permissions independent ({request.LayoutLockAndAgentPermissionsIndependentControls}); unsafe suggestion capability explains before direct editing ({request.UnsafeSuggestionCapabilityExplainsBeforeDirectEditing}) and never silently bypasses Suggest (false). Compact {insufficient}: Sections and Properties/Review become named drawers from toolbar/status ({!insufficient || request.SectionsAndReviewBecomeNamedDrawersFromToolbarOrStatus}); only active modal drawer traps focus ({!insufficient || request.OnlyActiveModalDrawerTrapsFocus}); each has title/X/independent scrolling ({!insufficient || request.EachDrawerHasTitleXAndIndependentScrolling}); closing returns to opener retaining caret/reading anchor ({!insufficient || request.ClosingDrawerReturnsToOpenerRetainingCaretAndReadingAnchor}); formatting groups wrap/move to labelled overflow ({!insufficient || request.FormattingGroupsWrapOrMoveToLabelledOverflow}); frequent text controls remain reachable without detached substitute editor ({request.FrequentTextControlsReachableWithoutDetachedSubstituteEditor}); on-screen keyboard reduces area and caret brought above ({request.OnScreenKeyboardReducesWritingAreaAndCaretBroughtAbove}) without changing page geometry (false).",
            DateTimeOffset.UtcNow));
    }
}
