using Avalonia.Controls;
using CakeOS.Cui.Runtime;
using Avalonia.Threading;
using CakeOS.Apps.Boards.Contract;

namespace CakeOS.Apps.Boards.App;

public sealed partial class BoardsViewModel
{
    private bool? _showNavigation;
    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (!_disposed && args.WidthChanged) UpdateWindowLayout();
    }

    private void UpdateWindowLayout()
    {
        var root = _attachedRoot;
        var width = root is { Bounds.Width: > 0 }
            ? CuiInterfaceScale.LogicalWidth(root.Bounds.Width, CuiInterfaceScale.For(root))
            : 1250;
        var expanded = _showNavigation ?? width >= 830;
        var compact = width < 1010;
        var narrow = width < 815;
        var revealNavigation = expanded && !IsLanding && Get("ShowBoardNav") is not true;
        Set("ShowBoardNav", !IsLanding && expanded);
        Set("BoardColumns", !IsLanding && expanded ? (compact ? "208 1fr" : "238 1fr") : "0 1fr");
        Set("NavActionLabel", expanded ? "Hide pages" : "Show pages");
        Set("BoardTitleWidth", narrow ? 127d : compact ? 152d : width < 1200 ? 174d : 202d);
        Set("ShowHistoryButtons", IsEditMode && width >= 820);
        Set("BoardDirectHistoryHidden", IsEditMode && width < 820);
        Set("ShowBoardTypography", width >= 1230);
        Set("BoardShowModeNames", width >= 884);
        Set("BoardUseModeIcons", width < 884);
        Set("BoardSearchWidth", width < 700 ? 208d : 294d);
        Set("BoardContentInsets", width < 935 ? "56 14 14 24" : "76 18 32 24");
        if (revealNavigation && root is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && ReferenceEquals(root, _attachedRoot) && Get("ShowBoardNav") is true)
                    RequestNavRebuild();
            }, DispatcherPriority.Loaded);
    }

    private void RefreshSaveIndicator(string state)
    {
        var issue = state.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            state.Contains("refused", StringComparison.OrdinalIgnoreCase);
        var saved = !issue && (state.StartsWith("Saved", StringComparison.OrdinalIgnoreCase) ||
            state.Equals("Loaded locally", StringComparison.OrdinalIgnoreCase));
        var readOnly = state.StartsWith("Read-only", StringComparison.OrdinalIgnoreCase);
        var saving = !issue && state.StartsWith("Saving", StringComparison.OrdinalIgnoreCase);
        var detail = state switch
        {
            "Saved source revision" => "Saved in Files",
            "Loaded locally" => "Saved on this device",
            "Read-only source" => "Read only",
            _ => state
        };
        Set("BoardSaveHint", readOnly ? detail : "Save  ·  Ctrl+S  ·  " + detail);
        Set("BoardSaved", saved);
        Set("BoardSaving", saving);
        Set("BoardSaveIssue", issue);
        Set("BoardPending", !issue && !saved && !saving && !readOnly);
    }

    private void RefreshSnapState()
    {
        Set("IsSnapEnabled", IsSnapEnabled);
        Set("SnapLabel", SnapLabel);
        Set("SnapAccessibleName", SnapAccessibleName);
        Set("CanChangeSnap", CanChangeSnap);
    }

    private bool _headerPresentationDetached;

    private void PublishHeaderAvailability(string property, bool available)
    {
        // Status and document refreshes also reach this owner during typing; don't wake unchanged menus.
        if (!Equals(Get(property), available)) Set(property, available);
    }

    private void RefreshBoardMutationAvailability()
    {
        // The name and identity icon have one authority, and both are authored CUI bindings.
        // Republish together whenever the header's mode or document lifetime changes.
        PublishHeaderAvailability("CanRenameBoard", CanRenameBoard);
        PublishHeaderAvailability("CanSetBoardIcon", CanSetBoardIcon);
        PublishHeaderAvailability("CanManageStyles", IsStandalonePresentation && IsEditMode && CanEdit);
        RefreshTrashAvailability();
    }

    private void RefreshHistoryAvailability()
    {
        RefreshBoardMutationAvailability();
        Set("CanUndo", HasOpenBoard && CanEdit && IsEditMode && _session.CanUndo);
        Set("CanRedo", HasOpenBoard && CanEdit && IsEditMode && _session.CanRedo);
    }

    private void FinishBoardRename()
    {
        // TextChanged is posted after rendering. Commit the current input before
        // hiding it triggers a binding refresh, including a quick type-and-Enter.
        if (_attachedRoot is { } root)
        {
            if (BoardsCuiControlFinder.FindByAutomationId<TextBox>(root, "BoardTitleBox") is { } title)
                EditText("BoardTitleBox", title.Text ?? string.Empty);
            Set("BoardRenameVisible", false);
            BoardsCuiControlFinder.FindByAutomationId<MenuItem>(root, "BoardSwitcher")?.Focus();
        }
        else Set("BoardRenameVisible", false);
    }

    private async ValueTask<bool> DispatchHeaderAsync(string command, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case "RenameBoard":
                if (!CanRenameBoard) return true;
                _showNavigation = true;
                UpdateWindowLayout();
                Set("BoardRenameVisible", true);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_disposed || Get("BoardRenameVisible") is not true || _attachedRoot is null) return;
                    if (BoardsCuiControlFinder.FindByAutomationId<TextBox>(_attachedRoot, "BoardTitleBox") is { } title)
                    {
                        // This is the first moment the board-name editor is live, and the CUI loader may
                        // materialise it after Attach walked the tree, so the single-undo-owner rule is
                        // applied here too (see BoardsTextUndoOwner).
                        BoardsTextUndoOwner.SingleUndoOwner(title);
                        title.Focus();
                        title.SelectAll();
                    }
                }, DispatcherPriority.Loaded);
                return true;
            case "CloseAdaptiveProperties":
                SetAdaptiveProperties(false);
                return true;
            case "FinishBoardRename":
                FinishBoardRename();
                return true;
            case "ToggleTabView":
                TrySetValue("TabViewEnabled", !TabViewEnabled);
                return true;
            case "SetEditModeOn" or "SetEditModeOff":
                // The persistent Edit/View switch in the top-right chrome. Clicking the mode that is
                // already active must do nothing: an editor whose own label flips the page state when
                // the user is only trying to confirm which mode they are in is a data risk in View mode.
                var wantEdit = command == "SetEditModeOn";
                if (CanToggleEditMode && wantEdit != IsEditMode)
                    SetEditMode(wantEdit);
                return true;
            case "ToggleLayoutMode":
                if (CanChangeLayoutMode)
                    await SetLayoutModeAsync(IsFreeLayout ? HavenRichPageLayoutModes.Locked : HavenRichPageLayoutModes.Unlocked, cancellationToken);
                return true;
            case "ToggleSnap":
                // The third independent dimension in the reference: it changes where a spatial edit
                // commits. Turning it is a document change, so it needs the edit permission, but it is
                // not gated on the layout mode or on View mode's own lock.
                if (_session is ContractSessionAdapter snapAdapter && CanChangeSnap)
                {
                    await snapAdapter.SetSnapAsync(SelectedPageId, !IsSnapEnabled, cancellationToken);
                    RefreshSnapState();
                }
                return true;
            default:
                return false;
        }
    }
}
