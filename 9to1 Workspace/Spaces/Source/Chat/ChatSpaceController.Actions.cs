using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    private readonly HashSet<Guid> _mutations = [];
    // A fork can contain the same message ID with different text. Keep the
    // correction on its original branch, separate from the unsent draft.
    private sealed record EditSession(Conversation Scope, ChatMessage Original, string Correction, string PreEditDraft);
    private readonly Dictionary<(Guid Chat, Guid? Branch), EditSession> _editSessions = [];
    private IReadOnlyList<ChatMessage> _presentedMessages = [];
    private static readonly ChatSpaceStatus EditInstruction = new(
        "Edit the message. Updating creates a branch and preserves the original history.", ChatSpaceStatusTone.Neutral, true);

    private bool CanMutate(View view)
    {
        lock (_gate) return Matches(view) && !_state.IsLoading && !_state.IsSafetyLocked
            && view.ConversationId is { } id && !_turns.ContainsKey(id) && !_mutations.Contains(id);
    }
    private bool TryBeginMutation(View view, bool allowSafetyLocked = false)
    {
        lock (_gate)
        {
            if (!Matches(view) || _state.IsLoading || (!allowSafetyLocked && _state.IsSafetyLocked)
                || view.ConversationId is not { } id || _turns.ContainsKey(id) || !_mutations.Add(id)) return false;
            return true;
        }
    }
    private void EndMutation(View view)
    {
        lock (_gate) if (view.ConversationId is { } id) _mutations.Remove(id);
    }
    private bool OwnsMessage(View view, Guid messageId, MessageRole? role = null)
    {
        lock (_gate) return Matches(view) && _state.Conversation?.Messages.Any(message =>
            message.Id == messageId && (role is null || message.Role == role)) == true;
    }
    public async Task BranchAsync(Guid messageId, string? name = null, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (!OwnsMessage(view, messageId) || !TryBeginMutation(view)) return;
        try
        {
            await SaveCurrentDraftAsync(view, cancellationToken).ConfigureAwait(false);
            await _backend.CreateBranchAsync(view.ConversationId!.Value, messageId, name, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(view, "Branch created", cancellationToken, false).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
        finally { EndMutation(view); }
    }
    public async Task SwitchBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (view.BranchId == branchId || State.Conversation?.Branches.Any(branch => branch.Id == branchId) != true || !TryBeginMutation(view)) return;
        try
        {
            await SaveCurrentDraftAsync(view, cancellationToken).ConfigureAwait(false);
            await _backend.SwitchBranchAsync(view.ConversationId!.Value, branchId, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(view, "Branch selected", cancellationToken, false).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
        finally { EndMutation(view); }
    }
    public Task RegenerateAsync(Guid assistantMessageId, CancellationToken cancellationToken = default) =>
        RegenerateCoreAsync(assistantMessageId, null, cancellationToken);

    public Task RegenerateFromOriginalAsync(Guid assistantMessageId, Action<Action> originalSource, CancellationToken token) =>
        RegenerateCoreAsync(assistantMessageId, originalSource ?? throw new ArgumentNullException(nameof(originalSource)), token);

    private async Task RegenerateCoreAsync(Guid assistantMessageId, Action<Action>? originalSource, CancellationToken cancellationToken)
    {
        var view = CurrentView();
        ModelDescriptor? model;
        lock (_gate)
        {
            if (!CanMutate(view) || !OwnsMessage(view, assistantMessageId, MessageRole.Assistant)) return;
            model = SelectedModel(_state.Composer);
            if (model is not null) _mutations.Add(view.ConversationId!.Value);
        }
        if (model is null) throw new InvalidOperationException("Choose an available model before regenerating.");
        try
        {
            Change(state => state with { Composer = state.Composer with { IsSending = true }, Status = new("Regenerating response", ChatSpaceStatusTone.Progress, true) }, view);
            if (originalSource is not null)
                await _backend.RegenerateFromOriginalAsync(view.ConversationId!.Value, assistantMessageId, model,
                    originalSource, cancellationToken).ConfigureAwait(false);
            else await _backend.RegenerateAsync(view.ConversationId!.Value, assistantMessageId, model, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(view, "Response regenerated", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
        finally
        {
            lock (_gate) _mutations.Remove(view.ConversationId!.Value);
            Change(state => state with { Composer = state.Composer with { IsSending = _turns.ContainsKey(view.ConversationId!.Value) } }, view);
        }
    }
    public async Task CopyMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (!OwnsMessage(view, messageId)) return;
        try
        {
            if (_clipboard is null) throw new NotSupportedException("Clipboard access is unavailable in this host.");
            var content = await _backend.GetMessageContentAsync(view.ConversationId!.Value, messageId, cancellationToken).ConfigureAwait(false);
            await _clipboard.SetClipboardTextAsync(content, cancellationToken).ConfigureAwait(false);
            Change(state => state with { Status = new("Message copied", ChatSpaceStatusTone.Success, true) }, view);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
    }
    public async Task DeleteMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (!OwnsMessage(view, messageId) || !TryBeginMutation(view, allowSafetyLocked: true)) return;
        try
        {
            await _backend.DeleteMessageAsync(view.ConversationId!.Value, messageId, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(view, "Message deleted", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
        finally { EndMutation(view); }
    }
    public async Task ForgetMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (!OwnsMessage(view, messageId) || !TryBeginMutation(view)) return;
        try
        {
            await _backend.ForgetMessageAsync(view.ConversationId!.Value, messageId, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(view, "Message removed from active context", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
        finally { EndMutation(view); }
    }
    public void StartEditMessage(Guid messageId)
    {
        var view = CurrentView();
        if (!CanMutate(view) || !OwnsMessage(view, messageId, MessageRole.User)) return;
        Change(state =>
        {
            var id = state.Conversation!.Id;
            var key = (id, view.BranchId);
            var original = _presentedMessages.SingleOrDefault(row =>
                row.ConversationId == id && row.Id == messageId && row.Role == MessageRole.User);
            if (original is null || !_conversations.TryGetValue(id, out var scope)) return state;
            if (_editSessions.TryGetValue(key, out var existing) && existing.Original == original)
                return state;
            _composerVersion++;
            var draft = state.Composer.IsEditing && existing is not null ? existing.PreEditDraft : state.Composer.Draft;
            _editSessions[key] = new(scope, original, original.Content, draft);
            return Editing(state, _editSessions[key]);
        }, view);
    }

    private static ChatSpaceViewState Editing(ChatSpaceViewState state, EditSession edit) => state with
    {
        Composer = state.Composer with { Draft = edit.Correction, IsEditing = true, EditingMessageId = edit.Original.Id },
        Status = EditInstruction
    };

    // Called under the publication gate after loading the branch's own draft,
    // attachments and tools. A newer draft from another tab stays authoritative.
    private ChatSpaceViewState RestoreEdit(ChatSpaceViewState state, ChatSpaceConversationData? data)
    {
        if (data is null || state.Conversation is not { } conversation) return state;
        var key = (conversation.Id, conversation.CurrentBranchId);
        if (!_editSessions.TryGetValue(key, out var session)) return state;
        if (state.IsSafetyLocked || !_presentedMessages.Contains(session.Original))
        {
            _editSessions.Remove(key);
            return state.Composer.IsEditing ? EndEdit(state, session) : state;
        }
        ConversationPresentationReader.DemandSameScope(session.Scope, data.Conversation);
        if (state.Composer.IsEditing) return state;
        var resumed = session with { PreEditDraft = state.Composer.Draft };
        _editSessions[key] = resumed;
        return Editing(state, resumed);
    }

    private static ChatSpaceViewState EndEdit(ChatSpaceViewState state, EditSession session) => state with
    {
        Composer = state.Composer with { Draft = session.PreEditDraft, IsEditing = false, EditingMessageId = null },
        Status = state.Status == EditInstruction ? new("Ready", ChatSpaceStatusTone.Neutral, false) : state.Status
    };

    public void CancelEdit()
    {
        ChatSpaceViewState next;
        lock (_gate)
        {
            if (_state.Conversation is not { } chat || !_state.Composer.IsEditing ||
                !_editSessions.TryGetValue((chat.Id, chat.CurrentBranchId), out var session) ||
                _state.Composer.EditingMessageId != session.Original.Id) return;
            _editSessions.Remove((chat.Id, chat.CurrentBranchId));
            _composerVersion++;
            next = EndEdit(_state, session) with { Revision = _state.Revision + 1 };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
    }

    private async Task ConfirmEditAsync(Guid messageId, CancellationToken token)
    {
        var view = CurrentView();
        if (view.ConversationId is not { } id) return;
        var key = (id, view.BranchId);
        EditSession edit;
        lock (_gate)
        {
            if (!_editSessions.TryGetValue(key, out var session) || session.Original.Id != messageId ||
                !_state.Composer.IsEditing || _state.Composer.EditingMessageId != messageId ||
                _state.Composer.Draft != session.Correction || string.IsNullOrWhiteSpace(session.Correction) ||
                !TryBeginMutation(view)) return;
            edit = session;
        }
        try
        {
            // A successful edit changes the active branch. Save the source draft
            // through its original compare-and-exchange owner before the fork.
            await SaveCurrentDraftAsync(view, token).ConfigureAwait(false);
            var current = await _backend.GetConversationAsync(id, token).ConfigureAwait(false);
            ConversationPresentationReader.DemandSameScope(edit.Scope, current.Conversation);
            if (current.Branches.SingleOrDefault(branch => branch.IsCurrent)?.Id != view.BranchId ||
                !(current.PresentationSnapshot?.Messages ?? current.Messages).Contains(edit.Original))
                throw new InvalidOperationException("The original message changed. Reopen it before editing.");
            if (_backend is IChatSpacePresentationSnapshotOwner owner)
                await owner.DemandPresentationCurrentAsync(current, requireDraftRevision: true, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_gate)
                if (!Matches(view) || _state.IsSafetyLocked || !_editSessions.TryGetValue(key, out var live) ||
                    !ReferenceEquals(live, edit)) return;

            await _backend.EditUserMessageAsync(id, messageId, edit.Correction, MessageEditMode.NewBranch, token).ConfigureAwait(false);
            Change(state =>
            {
                if (!_editSessions.TryGetValue(key, out var committed) || !ReferenceEquals(committed, edit)) return state;
                _editSessions.Remove(key);
                _composerVersion++;
                return EndEdit(state, edit);
            }, view);
            var status = string.IsNullOrEmpty(edit.PreEditDraft)
                ? "Edited message saved in a new branch"
                : "Edit saved in a new branch. Your unsent draft is on the original branch.";
            await RefreshAsync(view, status, token, preserveComposer: false).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Fail(exception, view);
        }
        finally { EndMutation(view); }
    }

    public void SetThreadActionMode(ChatActionMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Change(state =>
        {
            if (CurrentSettings.Original is not null)
                throw new InvalidOperationException("Use Save in this chat’s options.");
            return state with { ThreadSettings = CurrentSettings with { ActionMode = mode } };
        });
    }

    /// <summary>Resolves the exact current inline permission observation through the shared
    /// canonical remediation owner. A stale view, request or undeclared action is not authority.</summary>
    public async Task ResolvePermissionAsync(ChatSpacePermissionCard expected, NavigationReceipt navigation,
        string action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        cancellationToken.ThrowIfCancellationRequested();
        var remediations = _remediations ??
            throw new InvalidOperationException("Permission resolution is unavailable for this Chat surface.");
        View originalView;
        ChatSpaceViewState submitted;
        lock (_gate)
        {
            if (_state.IsLoading || !ReferenceEquals(_state.PermissionCard, expected) ||
                !expected.CanRespond || !remediations.CanResume(expected.RequestId) || ObserveNavigation() != navigation ||
                !expected.Actions.Any(candidate => candidate.Equals(action, StringComparison.OrdinalIgnoreCase)) ||
                !_submittedPermissionRequests.Add(expected.RequestId))
                throw new InvalidOperationException("The original Team permission request is no longer current or does not offer that action.");
            originalView = CurrentView();
            submitted = _state with
            {
                PermissionCard = null,
                Status = new("Submitting permission response…", ChatSpaceStatusTone.Progress, false),
                Revision = _state.Revision + 1
            };
            Volatile.Write(ref _state, submitted);
        }
        StateChanged?.Invoke(submitted);
        try
        {
            await remediations.ResolveActionAsync(expected.RequestId, action, cancellationToken).ConfigureAwait(false);
            Change(state => state.PermissionCard is null
                ? state with { Status = new("Permission response recorded", ChatSpaceStatusTone.Neutral, false) }
                : state, originalView);
        }
        catch
        {
            // A failure may occur after a canonical decision was recorded; do not reissue
            // the stale card or automatically retry. The actual failure remains observable.
            Change(state => state.PermissionCard is null
                ? state with { Status = new("Could not apply the permission response. Review the current action.", ChatSpaceStatusTone.Error, true) }
                : state, originalView);
            throw;
        }
    }
    public void SetThreadResponseMode(GenerativeUiResponseMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Change(state =>
        {
            if (CurrentSettings.Original is not null)
                throw new InvalidOperationException("Use Save in this chat’s options.");
            return state with { ThreadSettings = CurrentSettings with { ResponseMode = mode } };
        });
    }
    public void ToggleDualModel() => Change(state =>
    { _dualModel = _dualModel with { IsActive = !_dualModel.IsActive }; return state with { DualModel = _dualModel }; });
    public void SelectDualSecondModel(string modelName) => Change(state =>
    {
        var model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(modelName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Choose a model in the current governed inventory.", nameof(modelName));
        _dualModel = _dualModel with { SecondModelName = model.Name }; return state with { DualModel = _dualModel };
    });
    public void SelectDualMode(DuoMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Change(state => { _dualModel = _dualModel with { Mode = mode }; return state with { DualModel = _dualModel }; });
    }
}
