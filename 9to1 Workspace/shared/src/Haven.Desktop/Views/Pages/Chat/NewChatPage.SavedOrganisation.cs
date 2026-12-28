using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal delegate Task<SavedConversationOrganisationResult> OriginalSavedOrganisationHost(NewChatPage page,
    object? identity, Conversation expected, SavedConversationOrganisationAction action, string? title,
    CancellationToken cancellationToken);

public sealed partial class NewChatPage
{
    private OriginalSavedOrganisationHost? _savedOrganisationHost;
    internal void BindOriginalSavedOrganisationHost(OriginalSavedOrganisationHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_disposed || _savedOrganisationHost is not null)
            throw new InvalidOperationException("The original saved conversation host is already bound or retired.");
        _savedOrganisationHost = host;
    }

    // One actual page admission, not a safety-policy toggle or another saved
    // conversation store. No new send may start while this owner settles.
    private int _savedOrganisationInProgress;
    internal bool SavedOrganisationPending => Volatile.Read(ref _savedOrganisationInProgress) != 0;

    private bool SavedOrganisationBusy => IsSending || HasAdmittedOriginalSend() ||
        Volatile.Read(ref _temporarySaveInProgress) != 0 ||
        Volatile.Read(ref _contextCompactionInProgress) != 0 ||
        _scene.HasQueuedComposerMessages || !string.IsNullOrWhiteSpace(_pendingInstruction);

    private static bool SameSavedOrganisationIdentity(Conversation actual, Conversation expected) =>
        actual.Id == expected.Id && actual.Mode == expected.Mode && actual.Kind == expected.Kind &&
        actual.CreatedAt == expected.CreatedAt && actual.ParentConversationId == expected.ParentConversationId &&
        actual.ContainerId == expected.ContainerId && actual.LessonId == expected.LessonId &&
        actual.SpaceId == expected.SpaceId && actual.IsTemporary == expected.IsTemporary &&
        actual.IsArchived == expected.IsArchived;

    private bool IsExactSavedOrganisationTarget(OriginalConversationTarget target, Conversation expected) =>
        IsOriginalPromptTarget(target) && HasSavedConversationRoute &&
        SameSavedOrganisationIdentity(_conversation, expected) &&
        !expected.IsTemporary && !expected.IsArchived &&
        SameSavedOrganisationIdentity(OriginalDraftInputOwner, expected);

    private bool TryBeginSavedOrganisation()
    {
        lock (_originalSendGate)
        {
            if (_savedOrganisationInProgress != 0 || _originalSend is { IsCompleted: false }) return false;
            Volatile.Write(ref _savedOrganisationInProgress, 1);
            return true;
        }
    }

    internal Task<SavedConversationOrganisationResult> OrganiseOriginalSavedSidebarConversationAsync(
        object? identity, Conversation expected, SavedConversationOrganisationAction action, string? title,
        ISavedConversationOrganisationStore store, Func<CancellationToken, Task<bool>> isStillAdmitted,
        CancellationToken cancellationToken) =>
        identity is OriginalConversationTarget target
            ? OrganiseOriginalSavedConversationAsync(target, expected, action, title, store, isStillAdmitted, cancellationToken)
            : Task.FromResult(SavedConversationOrganisationResult.Conflict());

    private async Task<SavedConversationOrganisationResult> OrganiseOriginalSavedConversationAsync(
        OriginalConversationTarget target, Conversation expected, SavedConversationOrganisationAction action, string? title,
        ISavedConversationOrganisationStore store, Func<CancellationToken, Task<bool>> isStillAdmitted,
        CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(store, _conversations) ||
            !IsExactSavedOrganisationTarget(target, expected)) return SavedConversationOrganisationResult.Conflict();
        // Do not broaden the existing draft-only destructive lifecycle here.
        if (action != SavedConversationOrganisationAction.Rename && !HasStarted)
            return SavedConversationOrganisationResult.Refused("This draft-only chat cannot be safely archived or deleted while its page is retained. Close its chat tab first.");
        if (SavedOrganisationBusy || !TryBeginSavedOrganisation())
            return SavedConversationOrganisationResult.Refused("Finish the current chat operation before changing this saved chat.");

        var wasEnabled = IsEnabled;
        try
        {
            if (wasEnabled) IsEnabled = false; // Only this actual page, never the shell or security state.
            var revision = Volatile.Read(ref _originalComposerRevision);
            if (SavedOrganisationBusy || !IsExactSavedOrganisationTarget(target, expected) ||
                !await isStillAdmitted(cancellationToken)) return SavedConversationOrganisationResult.Conflict();

            // Same reversible draft flush already used by the real workspace
            // navigation owner. No permanent retirement or discard on refusal.
            try { await PrepareWorkspaceNavigationAsync(); }
            catch (Exception error) when (error is InvalidOperationException or IOException or AggregateException)
            {
                return SavedConversationOrganisationResult.Refused("The exact draft could not be stored safely. Leave this chat open and try again.");
            }

            if (SavedOrganisationBusy || !IsExactSavedOrganisationTarget(target, expected) ||
                Volatile.Read(ref _originalComposerRevision) != revision ||
                !await isStillAdmitted(cancellationToken)) return SavedConversationOrganisationResult.Conflict();
            if (!_originalWork.HasQuiescentOriginalLedger)
                return SavedConversationOrganisationResult.Refused("Other chat work is still settling or requires attention. The original page is unchanged.");

            // Atomically acquire the SAME actual page lifetime only if its
            // prior owner ledger stayed quiescent after the reversible flush.
            // No separately admitted page mutation can enter the CAS window.
            var admitted = _originalWork.TryRunQuiescentExclusiveAsync(async original =>
            {
                BindOriginalConversationTarget(original, target);
                original.DemandPublication();
                if (SavedOrganisationBusy || !IsExactSavedOrganisationTarget(target, expected) ||
                    Volatile.Read(ref _originalComposerRevision) != revision)
                    return SavedConversationOrganisationResult.Conflict();
                cancellationToken.ThrowIfCancellationRequested();
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Token);
                if (!await original.AwaitAsync(isStillAdmitted(cancellation.Token)) ||
                    !IsExactSavedOrganisationTarget(target, expected) ||
                    Volatile.Read(ref _originalComposerRevision) != revision)
                    return SavedConversationOrganisationResult.Conflict();
                original.DemandPublication();

                // Keep the actual store receipt even if later navigation has
                // replaced the UI. Never report a guessed denial after commit.
                var receipt = await original.AwaitAsync(store.TryOrganiseSavedConversationAsync(
                    expected, action, title, cancellation.Token));
                if (!receipt.Applied) return receipt;

                if (!IsOriginalPromptTarget(target)) return receipt; // No replacement-page publication.
                Conversation? fresh = null;
                var inputChanged = false;
                await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!IsOriginalPromptTarget(target) || !original.IsPublicationCurrent) return;
                    original.DemandPublication();
                    if (action == SavedConversationOrganisationAction.Rename)
                    {
                        var updated = receipt.Conversation ?? throw new InvalidDataException("The rename returned no committed conversation.");
                        _conversation = updated;
                        if (_originalDraftInputOwner is not null &&
                            SameSavedOrganisationIdentity(_originalDraftInputOwner, expected))
                            _originalDraftInputOwner = updated; // Same exact settled draft owner, new acknowledged metadata.
                        ConversationStateChanged?.Invoke(this, EventArgs.Empty);
                        SetProjectionStatus(receipt.Message);
                        return;
                    }
                    // Normal UI input, explicit setters and every separately
                    // admitted page original are fenced. Preserve unexpected
                    // late text as a fresh unsent draft rather than leaving
                    // a deleted/archived thread mounted or erasing that text.
                    var lateText = Volatile.Read(ref _originalComposerRevision) != revision
                        ? _composerInput.Text : null;
                    inputChanged = lateText is not null;

                    // Draft settlement was acknowledged for the exact outgoing
                    // row; archive keeps it in storage, delete's actual CAS
                    // removes that row. Reset this SAME page, with SAME scope,
                    // only after that receipt. Do not flush the old deleted row.
                    _unpublishedFreshChat.TryRemove(expected.Id, out _);
                    ClearOriginalComposerDraft();
                    ResetToFreshConversation(expected.Mode, expected.ContainerId, expected.LessonId, expected.SpaceId);
                    fresh = _conversation;
                    if (lateText is not null) PublishOriginalComposerText(lateText, placeCaretAtEnd: true);
                    NotifyFreshConversationReady();
                    SetProjectionStatus(receipt.Message + (inputChanged ? " New unsent text is kept in this fresh chat." : string.Empty));
                }).GetTask());
                if (fresh is not null && ReferenceEquals(_conversation, fresh) && !_unpublishedFreshChat.ContainsKey(fresh.Id))
                    await AwaitChatOriginalAsync(PersistFreshConversationAsync(fresh));
                return inputChanged
                    ? receipt with { Message = receipt.Message + " New unsent text is kept in the fresh chat." }
                    : receipt;
            });
            if (admitted is null)
                return SavedConversationOrganisationResult.Refused("Another chat operation acquired this page. No saved conversation change was made.");
            var receipt = await admitted;
            // External join only after the actual exclusive body returned. Its
            // already-admitted descendants (e.g. fresh page context read) must
            // settle before reopening this page to normal input/retirement.
            try { await JoinAdmittedOriginalWorkAsync(); }
            catch (Exception error) when (error is InvalidOperationException or IOException or AggregateException)
            {
                // Do not undo or mislabel an acknowledged SQLite commit.
                return receipt with { Message = receipt.Message + " Follow-up chat work could not be confirmed: " + error.Message };
            }
            return receipt;
        }
        finally
        {
            Volatile.Write(ref _savedOrganisationInProgress, 0);
            if (wasEnabled && !_disposed && !_originalWork.IsRetiring) IsEnabled = true;
        }
    }

    private async Task OrganiseCurrentSavedConversationAsync(OriginalConversationTarget target,
        SavedConversationOrganisationAction action, string? title = null)
    {
        if (!IsOriginalPromptTarget(target)) return;
        if (_savedOrganisationHost is not { } host)
        {
            SetProjectionStatus("The original saved conversation host is unavailable.");
            return;
        }

        var visible = _conversation;
        var expected = await _conversations.GetAsync(visible.Id, CancellationToken.None);
        if (!IsOriginalPromptTarget(target)) return;
        if (expected is null || !SameSavedOrganisationIdentity(_conversation, expected))
        {
            SetProjectionStatus("This saved chat changed. Reopen it before changing its organisation.");
            return;
        }
        // The original shell keeps the SAME full action joined before closing
        // its actual page/tab; no orphan exclusive operation during shutdown.
        var result = await host(this, target, expected, action, title, CancellationToken.None);
        if (!result.Applied && IsOriginalPromptTarget(target)) SetProjectionStatus(result.Message);
    }
}
