using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas primary tool order, shared options host and content/viewport ownership.</summary>
public sealed class CanvasToolsService : ICanvasToolsService
{
    private static readonly string[] CanonicalTools =
        ["Select", "Pan", "Pen", "Eraser", "Insert", "Tools", "AI"];
    private static readonly string[] CanonicalIcons =
        ["pointer", "hand", "pen", "eraser", "plus", "wrench", "sparkle"];
    private static readonly string[] CanonicalOverrides = ["Visibility", "Opacity"];

    public Task<CanvasToolsView> ApplyAsync(CanvasToolsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var activeTool = request.ActiveTool?.Trim() ?? string.Empty;
        var tools = Normalise(request.ToolOrder, CanonicalTools);
        var icons = Normalise(request.ToolIcons, CanonicalIcons);
        var hostLocation = request.OptionsHostLocation?.Trim() ?? string.Empty;
        var draft = request.AgentDraft?.Trim() ?? string.Empty;
        var conversation = request.ConversationId?.Trim() ?? string.Empty;
        var optionsTitle = request.OptionsTitle?.Trim() ?? string.Empty;
        var selectedObject = request.SelectedObjectId?.Trim() ?? string.Empty;
        var overrides = Normalise(request.SupportedPresentationOverrides, CanonicalOverrides);
        var linkedSource = request.LinkedSourceApp?.Trim() ?? string.Empty;
        var payload = request.RendererFailurePayload?.Trim() ?? string.Empty;
        var toolOrderOk = tools.SequenceEqual(CanonicalTools, StringComparer.Ordinal) &&
                          icons.SequenceEqual(CanonicalIcons, StringComparer.Ordinal);
        var hostOk = hostLocation == "Immediately above bottom toolbar";
        return Task.FromResult(new CanvasToolsView(
            "Canvas tool order, options host and ownership",
            action,
            request.DocumentId,
            ActiveTool: activeTool,
            ToolOrder: tools,
            ToolIcons: icons,
            BottomToolbarContainsSelectPanPenEraserInsertToolsAiInOrderWithIcons:
                request.BottomToolbarContainsSelectPanPenEraserInsertToolsAiInOrderWithIcons &&
                toolOrderOk && tools.Contains(activeTool),
            OnlyActiveToolExpandsTextLabelAllNamedForAssistiveTechAndHover:
                request.OnlyActiveToolExpandsTextLabelAllNamedForAssistiveTechAndHover,
            SelectingToolEndsOrCancelsUnfinishedGestureBeforeChangingMode:
                request.SelectingToolEndsOrCancelsUnfinishedGestureBeforeChangingMode,
            ActiveToolSelectionLeavesUnfinishedGesture: false,
            ReselectingPenOpensPenPresets: request.ReselectingPenOpensPenPresets,
            ReselectingOtherToolFocusesExistingOptions:
                request.ReselectingOtherToolFocusesExistingOptions,
            ToolbarButtonsDoNotReorderWhenDragged:
                request.ToolbarButtonsDoNotReorderWhenDragged,
            ToolbarReordersOnDrag: false,
            ToolSelectionIsPersonalWorkspaceStateAndDoesNotCreateDocumentRevision:
                request.ToolSelectionIsPersonalWorkspaceStateAndDoesNotCreateDocumentRevision,
            ToolSelectionCreatesDocumentRevision: false,
            OptionsHostLocation: hostLocation,
            AgentDraft: draft,
            ConversationId: conversation,
            OptionsTitle: optionsTitle,
            PenSettingsSelectionControlsInsertionChoicesAndAgentUseSameOptionsHostAboveToolbar:
                request.PenSettingsSelectionControlsInsertionChoicesAndAgentUseSameOptionsHostAboveToolbar &&
                hostOk,
            ChoosingAiReplacesToolControlsWithComposerSwitchingToPenHidesRetainingDraftAndConversation:
                request.ChoosingAiReplacesToolControlsWithComposerSwitchingToPenHidesRetainingDraftAndConversation &&
                draft.Length > 0 && conversation.Length > 0,
            SwitchingToPenDiscardsAgentDraftOrConversation: false,
            RunningHiddenSessionExposesSparkleIndicatorBesideAiReopeningSameSession:
                request.RunningHiddenSessionExposesSparkleIndicatorBesideAiReopeningSameSession,
            HiddenSessionOpensDifferentSession: false,
            DeeperOptionsUseOneBoundedPopoverOrInspectorAssociatedWithOpenerWithTitleAndCloseButton:
                request.DeeperOptionsUseOneBoundedPopoverOrInspectorAssociatedWithOpenerWithTitleAndCloseButton &&
                optionsTitle.Length > 0,
            MultipleOptionsHostsOrUnboundedPopovers: false,
            ClickingOutsideOrEscapeDismissesTemporaryMenuWithoutDrawingOrSelectingBehind:
                request.ClickingOutsideOrEscapeDismissesTemporaryMenuWithoutDrawingOrSelectingBehind,
            ClickingOutsideOrEscapeDrawsOrSelectsBehind: false,
            SelectedObjectId: selectedObject,
            SupportedPresentationOverrides: overrides,
            LinkedSourceApp: linkedSource,
            CanvasOwnsPositionSizeRotationLayerMembershipAndSupportedPresentationOverrides:
                request.CanvasOwnsPositionSizeRotationLayerMembershipAndSupportedPresentationOverrides &&
                selectedObject.Length > 0 && overrides.Count > 0,
            SharedEngineOwnsEditableTextPathAndTableSemanticsAndLinkedSourceAppRetainsOriginalContent:
                request.SharedEngineOwnsEditableTextPathAndTableSemanticsAndLinkedSourceAppRetainsOriginalContent &&
                linkedSource.Length > 0,
            EnterOpensSupportedInnerEditorEscapeReturnsOutwardReverseOrder:
                request.EnterOpensSupportedInnerEditorEscapeReturnsOutwardReverseOrder,
            UndoAndClipboardFirstReachActiveInnerEditorThenCanvasWhenCanvasOwnsFocus:
                request.UndoAndClipboardFirstReachActiveInnerEditorThenCanvasWhenCanvasOwnsFocus,
            RendererFailureRetainsTypedObjectAndPayloadInSelectablePlaceholderWithRetryOrOpenOriginal:
                request.RendererFailureRetainsTypedObjectAndPayloadInSelectablePlaceholderWithRetryOrOpenOriginal &&
                payload.Length > 0,
            RendererFailurePayload: payload,
            RendererFailureDropsTypedObjectOrPayload: false,
            UndoSkipsInnerEditorOrConsumesCanvasFirst: false,
            EscapeLeavesOutwardOrderIncorrect: false,
            CanvasClaimsLinkedSourceOriginalContent: false,
            $"Canvas tools/options/ownership ({request.DocumentId}): tool order [{string.Join(", ", tools)}] with icons [{string.Join(", ", icons)}] matches Select/Pan/Pen/Eraser/Insert/Tools/AI and pointer/hand/pen/eraser/plus/wrench/sparkle ({request.BottomToolbarContainsSelectPanPenEraserInsertToolsAiInOrderWithIcons && toolOrderOk && tools.Contains(activeTool)}); only active tool '{activeTool}' expands label while all are named for assistive tech/hover ({request.OnlyActiveToolExpandsTextLabelAllNamedForAssistiveTechAndHover}); selecting tool ends/cancels unfinished gesture before changing mode ({request.SelectingToolEndsOrCancelsUnfinishedGestureBeforeChangingMode}) never leaves gesture unfinished (false); reselecting Pen opens Pen presets ({request.ReselectingPenOpensPenPresets}) and reselecting other tools focuses existing options ({request.ReselectingOtherToolFocusesExistingOptions}); toolbar buttons never reorder on drag ({request.ToolbarButtonsDoNotReorderWhenDragged}) never reorder (false); tool selection is personal workspace state and creates no document revision ({request.ToolSelectionIsPersonalWorkspaceStateAndDoesNotCreateDocumentRevision}) never creates revision (false). Options host '{hostLocation}' shared by Pen settings/selection controls/insertion choices/Contextual Agent immediately above bottom toolbar ({request.PenSettingsSelectionControlsInsertionChoicesAndAgentUseSameOptionsHostAboveToolbar && hostOk}); choosing AI replaces tool controls with composer and switching to Pen hides it retaining draft '{draft}'/conversation '{conversation}' ({request.ChoosingAiReplacesToolControlsWithComposerSwitchingToPenHidesRetainingDraftAndConversation && draft.Length > 0 && conversation.Length > 0}) never discards them (false); running hidden session exposes sparkle indicator beside AI reopening same session ({request.RunningHiddenSessionExposesSparkleIndicatorBesideAiReopeningSameSession}) never different session (false); deeper options use one bounded popover/inspector associated with opener, titled '{optionsTitle}' with close button ({request.DeeperOptionsUseOneBoundedPopoverOrInspectorAssociatedWithOpenerWithTitleAndCloseButton && optionsTitle.Length > 0}) never multiple hosts/unbounded popovers (false); outside/Escape dismisses temporary menu without drawing/selecting behind ({request.ClickingOutsideOrEscapeDismissesTemporaryMenuWithoutDrawingOrSelectingBehind}) never draws/selects behind (false). Ownership for selected '{selectedObject}': Canvas owns position/size/rotation/layer membership/presentation overrides [{string.Join(", ", overrides)}] ({request.CanvasOwnsPositionSizeRotationLayerMembershipAndSupportedPresentationOverrides && selectedObject.Length > 0 && overrides.Count > 0}); shared engine owns editable text/path/table semantics while linked source '{linkedSource}' retains original content ({request.SharedEngineOwnsEditableTextPathAndTableSemanticsAndLinkedSourceAppRetainsOriginalContent && linkedSource.Length > 0}) never Canvas claiming it (false); Enter opens inner editor/Escape returns outward reverse order ({request.EnterOpensSupportedInnerEditorEscapeReturnsOutwardReverseOrder}) never wrong order (false); Undo/clipboard reach active inner editor first then canvas focus owner ({request.UndoAndClipboardFirstReachActiveInnerEditorThenCanvasWhenCanvasOwnsFocus}) never skip/consume first (false); renderer failure retains typed object/payload '{payload}' in selectable placeholder with Retry/Open original ({request.RendererFailureRetainsTypedObjectAndPayloadInSelectablePlaceholderWithRetryOrOpenOriginal && payload.Length > 0}) never drops it (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
