using Haven.Application;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views.Pages.Mail;

public sealed partial class ConnectPage
{
    private readonly Dictionary<string, AsyncRelayCommand> _operations = new();
    private readonly Dictionary<string, RelayCommand> _commands = new();

    private void BindCommands()
    {
        _operations.Add("Refresh", _mail.RefreshCommand);
        _operations.Add("Search", _mail.SearchCommand);
        _operations.Add("ReadState", _mail.ToggleReadCommand);
        _operations.Add("Flag", _mail.ToggleFlagCommand);
        _operations.Add("Spam", _mail.ToggleSpamCommand);
        _operations.Add("Important", _mail.ToggleImportantCommand);
        _operations.Add("Archive", _mail.ArchiveCommand);
        _operations.Add("BulkArchive", _mail.BulkArchiveCommand);
        _operations.Add("BulkRead", _mail.BulkMarkReadCommand);
        _operations.Add("BulkUnread", _mail.BulkMarkUnreadCommand);
        _operations.Add("BulkFlag", _mail.BulkFlagCommand);
        _operations.Add("BulkSpam", _mail.BulkSpamCommand);
        _operations.Add("BulkImportant", _mail.BulkImportantCommand);
        _operations.Add("Save", _mail.SaveDraftCommand);
        _operations.Add("Close", _mail.CloseComposeSafeCommand);
        _commands.Add("Reply", _mail.ReplyCommand);
        _commands.Add("ReplyAll", _mail.ReplyAllCommand);
        _commands.Add("Forward", _mail.ForwardCommand);
        _commands.Add("New", _mail.ComposeCommand);
        _commands.Add("NewFolder", _mail.OpenCreateFolderCommand);
        _commands.Add("Rename", _mail.OpenRenameFolderCommand);
        _commands.Add("DeleteFolder", _mail.RequestDeleteFolderCommand);
        _commands.Add("BulkDelete", _mail.RequestBulkDeleteCommand);
        _commands.Add("CloseAi", _mail.CloseAiCommand);
        _commands.Add("Review", _mail.RequestSendCommand);
        _commands.Add("Edit", _mail.CancelSendCommand);
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
        => new(_work.RunAsync(original => original.AwaitAsync(ExecuteAsync(command, parameter, token))));

    private async Task ExecuteAsync(string command, object? parameter, CancellationToken token)
    {
        if (_disposed) return;
        if (command == "Undo")
        {
            _hold?.Cancel();
            return;
        }
        if (_busy) return;
        _notice = "";
        _busy = true;
        try
        {
            if (CheckProfile is not null && !await CheckProfile(token))
            {
                _notice = "Your profile changed. Reopen Connect with the original profile.";
                return;
            }
            token.ThrowIfCancellationRequested();
            if (_disposed) return;
            if (command == "Connections")
            {
                if (!CanReviewConnections || OpenConnections?.Invoke() != true) _notice = "Open Settings from your profile to review connections.";
                return;
            }
            if (command == "CheckAccounts")
            {
                // This empty state may refresh the local account list only. Never
                // fetch a selected mailbox as a side effect of opening Messages.
                if (_mail.IsBusy || _mail.IsComposeOpen || _mail.SelectedAccount is not null ||
                    !_mail.RefreshCommand.CanExecute(null)) return;
                await _mail.RefreshCommand.ExecuteAsync();
                if (_mail.State is MailUiState.ConnectionRequired or MailUiState.Ready)
                    _notice = _messages ? HasChatAccounts ? "Choose an account in Conversations." : "No Teams accounts found."
                        : !_mail.HasAccounts ? "No accounts found on this device." : "Mailboxes updated.";
                return;
            }
            var key = parameter?.ToString() ?? "";
            if (_commands.TryGetValue(command, out var simple))
            {
                if (simple.CanExecute(null)) simple.Execute(null);
                if (command is "New" or "Reply" or "ReplyAll" or "Forward") FocusEditor();
                return;
            }
            if (_operations.TryGetValue(command, out var operation))
            {
                if (command is "Search" or "Refresh")
                {
                    _drafts = null;
                    _reading = false;
                    _moving = false;
                }
                if (operation.CanExecute(null)) await operation.ExecuteAsync();
                if (command == "Close" && !_mail.IsComposeOpen && _mail.ComposeStatus.Contains("draft", StringComparison.OrdinalIgnoreCase)) _notice = _mail.ComposeStatus;
                return;
            }
            switch (command)
            {
                case "KeepChats": _reviewClose = false; break;
                case "DiscardChats":
                    if (!_reviewClose) return;
                    _chatDrafts.Clear();
                    _unconfirmed.Clear();
                    _chatReview = _reviewClose = false;
                    break;
                case "Summary": case "Suggest":
                    await _mail.PrepareAiAsync(command == "Suggest");
                    break;
                case "RunAi": await _mail.RunReviewedAiAsync(); break;
                case "InsertAi":
                    _mail.InsertProposal();
                    if (_mail.IsComposeOpen) FocusEditor();
                    break;
                case "Mail": ShowMail(); break;
                case "Messages": _messages = true; _sidebar = true; break;
                case "Expand": _sidebar = true; break;
                case "Collapse": _sidebar = false; break;
                case "Account":
                    if (!_mail.IsComposeOpen && _mail.Accounts.FirstOrDefault(a => a.AccountId.ToString() == key) is { } account)
                    {
                        _mail.SelectedAccount = account;
                        HideCompactNav();
                    }
                    break;
                case "Folder":
                    if (_mail.Folders.FirstOrDefault(f => f.Id == key) is { } folder)
                    {
                        _drafts = null;
                        _reading = _moving = false;
                        _mail.SelectedFolder = folder;
                        HideCompactNav();
                    }
                    break;
                case "Local":
                    _drafts = await _mail.LocalDraftsAsync();
                    _reading = false;
                    HideCompactNav();
                    break;
                case "Return": _drafts = null; break;
                case "Draft":
                    if (Guid.TryParse(key, out var id))
                    {
                        await _mail.RestoreDraftAsync(id);
                        if (_mail.IsComposeOpen) FocusEditor();
                        else _notice = "That draft is no longer available.";
                    }
                    break;
                case "Back": _reading = false; break;
                case "Filters": _filters = !_filters; break;
                case "OnlyFiles": _onlyFiles = !_onlyFiles; ClearMarks(); break;
                case "Unread": _mail.UnreadOnly = !_mail.UnreadOnly; await _mail.SearchCommand.ExecuteAsync(); break;
                case "Flagged": _mail.FlaggedOnly = !_mail.FlaggedOnly; await _mail.SearchCommand.ExecuteAsync(); break;
                case "Next": await _mail.LoadMoreAsync(); break;
                case "Open":
                    if (_mail.Messages.FirstOrDefault(m => m.Id == key) is { } target)
                    {
                        ClearMarks();
                        _more = false;
                        _reading = true;
                        _mail.SelectedSummary = target;
                    }
                    break;
                case "Mark":
                    if (!_mail.IsComposeOpen && _mail.CanBulk)
                    {
                        _mail.SetMessageSelection(_mail.Messages.Where(m => _mail.IsMarked(m.Id) != (m.Id == key)).ToArray());
                        _moving = false;
                    }
                    break;
                case "Clear": ClearMarks(); break;
                case "More": _more = !_more; break;
                case "Move": _moving = !_moving; break;
                case "Target":
                    if (_mail.MoveTargets.FirstOrDefault(f => f.Id == key) is { } destination)
                    {
                        _moving = false;
                        _mail.SelectedMoveTarget = destination;
                        await _mail.MoveMessagesCommand.ExecuteAsync();
                    }
                    break;
                case "Delete": _delete = _mail.SelectedMessage is not null; break;
                case "CancelDialog":
                    _delete = false;
                    _mail.CloseFolderEditorCommand.Execute(null);
                    _mail.CancelDeleteFolderCommand.Execute(null);
                    _mail.CancelBulkDeleteCommand.Execute(null);
                    break;
                case "ConfirmDialog":
                    if (_mail.IsFolderEditorOpen) await _mail.SaveFolderCommand.ExecuteAsync();
                    else if (_mail.IsFolderDeleteConfirmationOpen) await _mail.ConfirmDeleteFolderCommand.ExecuteAsync();
                    else if (_mail.IsBulkDeleteConfirmationOpen) await _mail.ConfirmBulkDeleteCommand.ExecuteAsync();
                    else if (_delete)
                    {
                        _delete = false;
                        await _mail.DeleteCommand.ExecuteAsync();
                    }
                    break;
                case "Discard": _discard = true; break;
                case "Keep": _discard = false; break;
                case "ConfirmDiscard":
                    if (!_discard) return;
                    _discard = false;
                    await _mail.DiscardDraftCommand.ExecuteAsync();
                    break;
                case "Send": await HoldSendAsync(); break;
                case "Attach": await AttachAsync(token); break;
                case "RemoveFile":
                    if (int.TryParse(key, out var index) && _mail.ComposeAttachments.ElementAtOrDefault(index) is { } file)
                        _mail.RemoveComposeAttachmentCommand.Execute(file);
                    break;
                case "Download":
                    if (_mail.SelectedMessage?.Attachments.FirstOrDefault(a => a.Id == key) is { } attachment)
                        await DownloadAsync(attachment, token);
                    break;
                case "Copies": _copies = !_copies; break;
                case "People": _showPeople = !_showPeople; break;
                case "Address": AddAddress(key); break;
                case "RemoveAddress": RemoveAddress(key); break;
                case "Signature": InsertSignature(); break;
                case "Plain": UsePlainText(); break;
                case "Bold": case "Italic": case "Underline": case "Strike": case "Code":
                    Format(command);
                    break;
                default: await ChatActionAsync(command, key, token); break;
            }
        }
        catch (OperationCanceledException) { if (!_disposed) _notice = "The action was interrupted. Check the current status."; }
        catch (Exception) { _notice = "Connect could not complete that action. Check your account and try again."; }
        finally
        {
            _busy = false;
            Publish();
        }
    }

    private void ClearMarks()
    {
        _moving = false;
        _mail.SetMessageSelection([]);
    }

    private void HideCompactNav()
    {
        if (_layout != MailResponsiveMode.Wide) _sidebar = false;
    }

    private void FocusEditor()
    {
        _copies = _mail.ComposeBcc.Length > 0 || _mail.ComposeCc.Length > 0;
        _showPeople = _discard = false;
        _drafts = null;
        ClearMarks();
        HideCompactNav();
    }

    private async Task HoldSendAsync()
    {
        if (!_mail.IsSendConfirmationOpen || !_mail.CanSend || _mail.SendUnconfirmed) return;
        using var hold = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _hold = hold;
        try
        {
            for (_seconds = 5; _seconds > 0; _seconds--)
            {
                Publish();
                await Task.Delay(1000, hold.Token);
            }
            hold.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            _mail.CancelSendCommand.Execute(null);
            _notice = "Send cancelled. Your draft is still open.";
            return;
        }
        finally { _hold = null; }
        if (_disposed || !_mail.IsSendConfirmationOpen) return;
        _data.Set("Holding", false);
        if (CheckProfile is not null && !await CheckProfile(_lifetime.Token))
        {
            _mail.CancelSendCommand.Execute(null);
            _notice = "Sending cancelled. Reopen the original profile and review the draft.";
            return;
        }
        if (_disposed || !_mail.IsSendConfirmationOpen) return;
        await _mail.ConfirmSendCommand.ExecuteAsync();
        if (_mail.SendUnconfirmed) await NotifyUnconfirmedAsync();
    }
}
