using Haven.Application;

namespace Haven.Desktop.ViewModels;

public sealed partial class MailPageViewModel
{
    private readonly SemaphoreSlim _draftAutosaveGate = new(1, 1);
    private CancellationTokenSource? _draftAutosaveCancellation;
    private AsyncRelayCommand? _closeComposeSafeCommand;
    private AsyncRelayCommand? _discardDraftCommand;
    private DateTimeOffset? _draftRevision;
    private long _editRevision;
    internal bool SendUnconfirmed { get; private set; }
    internal Task<bool> SaveCurrentDraftAsync() => SavePartialDraftAsync(CancellationToken.None);

    public AsyncRelayCommand CloseComposeSafeCommand => _closeComposeSafeCommand ??= new(CloseComposeAfterAutosaveAsync, () => CanEditCompose);
    public AsyncRelayCommand DiscardDraftCommand => _discardDraftCommand ??= new(DiscardDraftAsync, () => CanEditCompose);

    public void NotifyComposeChanged()
    {
        if (!CanEditCompose || !IsComposeOpen || !CanSaveDraft || SendUnconfirmed) return;
        _editRevision++;
        IsSendConfirmationOpen = false;
        ComposeStatus = "Unsaved changes";
        CancelPendingDraftAutosave();
        var source = new CancellationTokenSource();
        _draftAutosaveCancellation = source;
        _startWork(() => AutosaveDraftAfterDelayAsync(source));
    }

    public void CancelDraftAutosave() => CancelPendingDraftAutosave();

    private async Task AutosaveDraftAfterDelayAsync(CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1200), source.Token);
            if (!ReferenceEquals(source, _draftAutosaveCancellation) || source.IsCancellationRequested || !IsComposeOpen) return;
            // Superseding a keystroke can cancel the delay, never an admitted
            // write whose provider may already have created the remote draft.
            await SavePartialDraftAsync(CancellationToken.None);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
    }

    private async Task CloseComposeAfterAutosaveAsync()
    {
        if (!CanEditCompose) return;
        var generation = ComposeGeneration;
        IsSendConfirmationOpen = false;
        CancelPendingDraftAutosave();
        if (!SendUnconfirmed && HasMeaningfulComposeContent() && !await SaveCurrentDraftAsync()) return;
        if (!CanPublishCompose(generation)) return;
        InvalidateComposeCallbacks();
        IsComposeOpen = false;
    }

    private async Task DiscardDraftAsync()
    {
        if (!CanEditCompose || SendUnconfirmed) return;
        var generation = ComposeGeneration;
        CancelPendingDraftAutosave();
        await _draftAutosaveGate.WaitAsync();
        _draftAutosaveGate.Release();
        if (!CanPublishCompose(generation)) return;
        if (_composeLocalDraftId is { } localDraftId)
        {
            try
            {
                var current = await _mail.GetDraftAsync(localDraftId, CancellationToken.None);
                if (!CanPublishCompose(generation)) return;
                if (current is not null && (current.AccountId != SelectedAccount?.AccountId
                    || _draftRevision is not null && current.UpdatedAt != _draftRevision))
                {
                    ComposeStatus = "This draft changed elsewhere. Save a separate copy before discarding.";
                    return;
                }
                var result = await _mail.DiscardDraftAsync(localDraftId, CancellationToken.None);
                if (!CanPublishCompose(generation)) return;
                if (!result.Succeeded)
                {
                    ApplyComposeFailure(result);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (CanPublishCompose(generation)) ApplyComposeFailure(ex);
                return;
            }
        }
        else if (SelectedAccount is not null && !string.IsNullOrWhiteSpace(_composeDraftId))
        {
            try
            {
                var result = await _mail.DeleteDraftAsync(SelectedAccount.AccountId, _composeDraftId, CancellationToken.None);
                if (!CanPublishCompose(generation)) return;
                if (!result.Succeeded)
                {
                    ApplyComposeFailure(result);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (CanPublishCompose(generation)) ApplyComposeFailure(ex);
                return;
            }
        }
        IsComposeOpen = false;
        ResetCompose();
        ComposeStatus = "Draft discarded.";
    }

    private async Task<bool> SavePartialDraftAsync(CancellationToken cancellationToken)
    {
        if (!CanEditCompose || !CanSaveDraft || SendUnconfirmed) return false;
        if (!HasMeaningfulComposeContent()) return true;
        var generation = ComposeGeneration;
        var edit = _editRevision;

        await _draftAutosaveGate.WaitAsync(cancellationToken);
        try
        {
            if (!CanPublishCompose(generation) || edit != _editRevision) return false;
            var draft = BuildAutosaveDraft();
            if (draft is null) return false;
            ComposeStatus = "Saving…";
            var result = await _mail.SaveDraftAsync(draft, cancellationToken);
            if (!CanPublishCompose(generation)) return false;
            if (result.LocalDraftId is { } id && result.FailureKind != MailFailureKind.SendUnconfirmed)
            {
                var persisted = await _mail.GetDraftAsync(id, cancellationToken);
                if (!CanPublishCompose(generation)) return false;
                if (persisted is not null && persisted.AccountId == draft.AccountId
                    && persisted.Subject == draft.Subject && persisted.Body == draft.Body
                    && persisted.To.SequenceEqual(draft.To) && persisted.Cc.SequenceEqual(draft.Cc)
                    && persisted.Bcc.SequenceEqual(draft.Bcc) && persisted.Attachments.Count == draft.Attachments.Count
                    && persisted.Attachments.Zip(draft.Attachments).All(pair => pair.First.FileName == pair.Second.FileName
                        && pair.First.Content.AsSpan().SequenceEqual(pair.Second.Content)))
                {
                    _composeLocalDraftId = id;
                    _draftRevision = persisted.UpdatedAt;
                    _composeDraftId = persisted.DraftId;
                }
            }
            if (edit != _editRevision) return false;
            if (!result.Succeeded)
            {
                ApplyComposeFailure(result);
                return false;
            }
            _composeLocalDraftId = result.LocalDraftId ?? _composeLocalDraftId;
            _composeDraftId = result.ProviderId ?? _composeDraftId;
            ComposeStatus = result.Message;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (CanPublishCompose(generation)) ApplyComposeFailure(ex);
            return false;
        }
        finally
        {
            _draftAutosaveGate.Release();
        }
    }

    private MailDraft? BuildAutosaveDraft()
    {
        if (!CanEditCompose || SelectedAccount is null) return null;
        var hasHtml = !string.IsNullOrWhiteSpace(ComposeHtmlBody);
        _composeLocalDraftId ??= Guid.NewGuid();
        return new MailDraft(
            SelectedAccount.AccountId, _composeDraftId, _composeResponseKind, _composeSourceMessageId, _composeThreadId,
            ParseAddresses(ComposeTo), ParseAddresses(ComposeCc), ParseAddresses(ComposeBcc), ComposeSubject.Trim(), hasHtml ? ComposeHtmlBody : ComposeBody, hasHtml,
            ComposeAttachments.Select(item => new MailDraftAttachment(item.FileName, item.ContentType, item.Content)).ToArray(),
            LocalId: _composeLocalDraftId.Value, Provider: SelectedAccount.Provider, UpdatedAt: _draftRevision);
    }

    private bool HasMeaningfulComposeContent() =>
        _composeLocalDraftId.HasValue || !string.IsNullOrWhiteSpace(ComposeTo)
        || !string.IsNullOrWhiteSpace(ComposeCc)
        || !string.IsNullOrWhiteSpace(ComposeBcc)
        || !string.IsNullOrWhiteSpace(ComposeSubject)
        || !string.IsNullOrWhiteSpace(ComposeBody)
        || ComposeAttachments.Count > 0;

    private void CancelPendingDraftAutosave()
    {
        var pending = _draftAutosaveCancellation;
        _draftAutosaveCancellation = null;
        if (pending is null) return;
        pending.Cancel();
        pending.Dispose();
    }
}
