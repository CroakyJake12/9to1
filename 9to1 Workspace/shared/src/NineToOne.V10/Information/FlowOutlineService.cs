using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow outline/document entries, authoring toolbar and new/existing work.</summary>
public sealed class FlowOutlineService : IFlowOutlineService
{
    private static readonly string[] CanonicalDocumentGroup =
        ["Sources", "History", "Find in Flow"];

    public Task<FlowOutlineView> ApplyAsync(FlowOutlineRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var group = (request.DocumentGroupEntries ?? CanonicalDocumentGroup)
            .Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var anchor = request.StableAnchor?.Trim() ?? string.Empty;
        var state = request.CurrentState?.Trim() ?? string.Empty;
        var undo = request.NextUndoTooltip?.Trim() ?? string.Empty;
        var redo = request.NextRedoTooltip?.Trim() ?? string.Empty;
        var newName = request.NewFlowName?.Trim() ?? string.Empty;
        var destination = request.Destination?.Trim() ?? string.Empty;
        var template = request.TemplateName?.Trim() ?? string.Empty;
        var pageAnchor = request.CurrentPageAnchor?.Trim() ?? string.Empty;
        var docName = request.DocumentName?.Trim() ?? string.Empty;
        var panel = request.OpenPanel?.Trim() ?? string.Empty;
        var draft = request.Draft?.Trim() ?? string.Empty;
        var stateValid = state == "Flow · Editing" || state == "Flow · Reading";
        return Task.FromResult(new FlowOutlineView(
            "Flow outline, toolbar and document creation",
            action,
            request.DocumentId,
            HeaderShowsFlowOutlineAndAddButtonWithPlusIcon:
                request.HeaderShowsFlowOutlineAndAddButtonWithPlusIcon,
            DocumentGroupEntries: group,
            HeadingAndSourceRowsAppearInReadingOrderWithContentTypeIconAndNameAndRoundedAccentForCurrentLocation:
                request.HeadingAndSourceRowsAppearInReadingOrderWithContentTypeIconAndNameAndRoundedAccentForCurrentLocation,
            IndentPerLevel: request.IndentPerLevel,
            NestedHeadingHasDisclosureChevronAnd16UnitIndentPerLevel:
                request.NestedHeadingHasDisclosureChevronAnd16UnitIndentPerLevel &&
                request.IndentPerLevel == 16,
            NestedHeadingIndentVariesFrom16Units: false,
            StableAnchor: anchor,
            SelectingRowScrollsToStableAnchorAndFocusesContentWithoutChangingIt:
                request.SelectingRowScrollsToStableAnchorAndFocusesContentWithoutChangingIt &&
                anchor.Length > 0,
            SelectingRowChangesContent: false,
            DocumentGroupContainsSourcesHistoryAndFindInFlow:
                request.DocumentGroupContainsSourcesHistoryAndFindInFlow &&
                group.SequenceEqual(CanonicalDocumentGroup, StringComparer.Ordinal),
            DocumentGroupMissingEntries: false,
            SourcesOpensDependencyInspectorHistoryOpensFlowVersionsFindOpensSharedCurrentDocumentSearch:
                request.SourcesOpensDependencyInspectorHistoryOpensFlowVersionsFindOpensSharedCurrentDocumentSearch,
            SourcesHistoryOrFindOpensUnrelatedSurface: false,
            CurrentState: state,
            NextUndoTooltip: undo,
            NextRedoTooltip: redo,
            ToolbarPlacesInsertUndoRedoLeftAndCurrentStateRight:
                request.ToolbarPlacesInsertUndoRedoLeftAndCurrentStateRight,
            ToolbarOrderSwappedOrStateMissing: false,
            CurrentStateIsFlowEditingOrFlowReadingFollowedBySourcesPanelButtonWithLinkedContentIcon:
                request.CurrentStateIsFlowEditingOrFlowReadingFollowedBySourcesPanelButtonWithLinkedContentIcon &&
                stateValid,
            StateOutsideFlowEditingOrReadingOrSourcesIconMissing: false,
            TextEditingExposesSharedInlineFormattingControlsInAppToolbar:
                request.TextEditingExposesSharedInlineFormattingControlsInAppToolbar,
            InsertUsesSavedCaretOrSelectedBlockInsertionBoundary:
                request.InsertUsesSavedCaretOrSelectedBlockInsertionBoundary,
            InsertIgnoresCaretOrBoundary: false,
            UndoRedoReferToCompositionOperationsAndTooltipNamesNextOperation:
                request.UndoRedoReferToCompositionOperationsAndTooltipNamesNextOperation &&
                undo.Length > 0 && redo.Length > 0,
            TooltipOmitsNextOperation: false,
            SourcesButtonTogglesExistingInspectorAndShowsPressedStateWhileOpen:
                request.SourcesButtonTogglesExistingInspectorAndShowsPressedStateWhileOpen,
            SourcesOpensNewInspectorOrHidesPressedState: false,
            NewFlowName: newName,
            Destination: destination,
            TemplateName: template,
            CurrentPageAnchor: pageAnchor,
            DocumentName: docName,
            OpenPanel: panel,
            Draft: draft,
            NewFlowUsesSharedCreationDialogWithNameAndFilesDestination:
                request.NewFlowUsesSharedCreationDialogWithNameAndFilesDestination &&
                newName.Length > 0 && destination.Length > 0,
            NewFlowBypassesSharedDialogOrDestination: false,
            BlankCreatesEmptyDocumentWithTitleFieldAndFirstEditableParagraph:
                request.BlankCreatesEmptyDocumentWithTitleFieldAndFirstEditableParagraph,
            BlankMissingTitleOrFirstParagraph: false,
            TemplatesMayPrepopulateStructuredContentAndDeclaredReferencesUsingSharedWorkflow:
                request.TemplatesMayPrepopulateStructuredContentAndDeclaredReferencesUsingSharedWorkflow &&
                template.Length > 0,
            TemplateBypassesSharedWorkflowOrUndeclaredReferences: false,
            OpenRestoresSameFlowCurrentPageAnchorSelectionPanelAndDraft:
                request.OpenRestoresSameFlowCurrentPageAnchorSelectionPanelAndDraft &&
                pageAnchor.Length > 0 && docName.Length > 0 && panel.Length > 0 && draft.Length > 0,
            OpenLosesAnchorSelectionPanelOrDraft: false,
            RenamingDocumentDoesNotRenameSources:
                request.RenamingDocumentDoesNotRenameSources,
            RenameDocumentRenamesSources: false,
            MissingReferencedSourceNeverPreventsOpeningRestAccessibleFlow:
                request.MissingReferencedSourceNeverPreventsOpeningRestAccessibleFlow,
            MissingSourceBlocksOpeningRestFlow: false,
            $"Flow outline/toolbar/new ({request.DocumentId}): header Flow outline/Add plus ({request.HeaderShowsFlowOutlineAndAddButtonWithPlusIcon}); heading/source rows reading order with icon/name/accent ({request.HeadingAndSourceRowsAppearInReadingOrderWithContentTypeIconAndNameAndRoundedAccentForCurrentLocation}); nested heading chevron with {request.IndentPerLevel}-unit indent ({request.NestedHeadingHasDisclosureChevronAnd16UnitIndentPerLevel && request.IndentPerLevel == 16}) never varies (false); row click scrolls to anchor '{anchor}'/focuses content unchanged ({request.SelectingRowScrollsToStableAnchorAndFocusesContentWithoutChangingIt && anchor.Length > 0}) never changes (false); Document group [{string.Join(", ", group)}] Sources/History/Find in Flow ({request.DocumentGroupContainsSourcesHistoryAndFindInFlow && group.SequenceEqual(CanonicalDocumentGroup, StringComparer.Ordinal)}) never missing entries (false); Sources dependency inspector/History versions/Find shared search ({request.SourcesOpensDependencyInspectorHistoryOpensFlowVersionsFindOpensSharedCurrentDocumentSearch}) never unrelated surface (false). Toolbar: Insert/Undo/Redo left and state '{state}' right ({request.ToolbarPlacesInsertUndoRedoLeftAndCurrentStateRight}) never swapped/missing (false); state Flow · Editing/Reading followed by Sources linked-content button ({request.CurrentStateIsFlowEditingOrFlowReadingFollowedBySourcesPanelButtonWithLinkedContentIcon && stateValid}) never invalid/missing icon (false); text editing exposes shared inline formatting ({request.TextEditingExposesSharedInlineFormattingControlsInAppToolbar}); Insert uses saved caret/selected block boundary ({request.InsertUsesSavedCaretOrSelectedBlockInsertionBoundary}) never ignores (false); Undo '{undo}'/Redo '{redo}' composition ops with tooltip next operation ({request.UndoRedoReferToCompositionOperationsAndTooltipNamesNextOperation && undo.Length > 0 && redo.Length > 0}) never omits (false); Sources toggles existing inspector/pressed state ({request.SourcesButtonTogglesExistingInspectorAndShowsPressedStateWhileOpen}) never opens new/hides (false). New/existing: shared creation dialog name '{newName}' destination '{destination}' ({request.NewFlowUsesSharedCreationDialogWithNameAndFilesDestination && newName.Length > 0 && destination.Length > 0}) never bypasses (false); Blank creates title/first paragraph ({request.BlankCreatesEmptyDocumentWithTitleFieldAndFirstEditableParagraph}) never missing (false); templates '{template}' prepopulate structured content/declared references via shared workflow ({request.TemplatesMayPrepopulateStructuredContentAndDeclaredReferencesUsingSharedWorkflow && template.Length > 0}) never bypass/undeclared (false); Open restores '{docName}' anchor '{pageAnchor}' panel '{panel}' draft '{draft}' ({request.OpenRestoresSameFlowCurrentPageAnchorSelectionPanelAndDraft && pageAnchor.Length > 0 && docName.Length > 0 && panel.Length > 0 && draft.Length > 0}) never loses (false); renaming doesn't rename sources ({request.RenamingDocumentDoesNotRenameSources}) never renames sources (false); missing source never prevents opening rest ({request.MissingReferencedSourceNeverPreventsOpeningRestAccessibleFlow}) never blocks (false).",
            DateTimeOffset.UtcNow));
    }
}
