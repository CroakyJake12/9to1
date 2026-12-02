using Haven.Application;

namespace Haven.Desktop.ViewModels;

public sealed partial class MailPageViewModel
{
    private bool _isComposeSending;
    private long _composeGeneration;

    public bool CanEditCompose => !IsComposeSending;

    public bool IsComposeSending
    {
        get => _isComposeSending;
        private set
        {
            if (!SetProperty(ref _isComposeSending, value)) return;
            RaisePropertyChanged(nameof(CanEditCompose));
            ComposeCommand.RaiseCanExecuteChanged();
            CloseComposeCommand.RaiseCanExecuteChanged();
            SaveDraftCommand.RaiseCanExecuteChanged();
            RequestSendCommand.RaiseCanExecuteChanged();
            ConfirmSendCommand.RaiseCanExecuteChanged();
            CancelSendCommand.RaiseCanExecuteChanged();
            ReplyCommand.RaiseCanExecuteChanged();
            ReplyAllCommand.RaiseCanExecuteChanged();
            ForwardCommand.RaiseCanExecuteChanged();
            DraftWithAiCommand.RaiseCanExecuteChanged();
            RemoveComposeAttachmentCommand.RaiseCanExecuteChanged();
            _closeComposeSafeCommand?.RaiseCanExecuteChanged();
            _discardDraftCommand?.RaiseCanExecuteChanged();
        }
    }

    // Picker, autosave, restore and AI callbacks may finish after a send unlocks
    // the editor. They must still belong to the compose session that issued them.
    internal long ComposeGeneration => _composeGeneration;
    internal bool CanPublishCompose(long generation) => CanEditCompose && generation == _composeGeneration;
    private void InvalidateComposeCallbacks() => _composeGeneration++;

    private async Task<string> ReadInterruptedSendStatusAsync(Guid localDraftId)
    {
        try
        {
            var retained = await _mail.GetDraftAsync(localDraftId, CancellationToken.None);
            if (retained?.PersistenceState is MailDraftPersistenceState.Sending or MailDraftPersistenceState.SendUnconfirmed)
                return "Send status is unconfirmed. Check Sent; another submission is blocked until the previous send is reconciled.";
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "Send was interrupted. Your draft is retained; check its send status before continuing.";
    }
}
