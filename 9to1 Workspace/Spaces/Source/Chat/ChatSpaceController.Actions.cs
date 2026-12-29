using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

public sealed partial class ChatSpaceController
{
    private readonly HashSet<Guid> _mutations = [];
    // Per-conversation edit-in-progress state. The correction text lives in the composer
    // while editing, but the pre-edit unsent draft must remain the saved draft: draft
    // persistence and navigation always save/restore PreEditDraft, never the correction.
    private readonly Dictionary<Guid, (Guid MessageId, string Correction, string PreEditDraft)> _editSessions = [];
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
            model = _modelDescriptors.FirstOrDefault(item => item.Name.Equals(_state.Composer.SelectedModelName, StringComparison.OrdinalIgnoreCase));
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
            var conversationId = state.Conversation!.Id;
            string preEditDraft;
            if (_editSessions.TryGetValue(conversationId, out var existing))
            {
                if (existing.MessageId == messageId)
                    return state; // Re-starting the same edit preserves the in-progress correction.
                preEditDraft = state.Composer.IsEditing ? existing.PreEditDraft : state.Composer.Draft;
            }
            else preEditDraft = state.Composer.Draft;
            _composerVersion++;
            var content = state.Conversation!.Messages.Single(message => message.Id == messageId).Content;
            _editSessions[conversationId] = (messageId, content, preEditDraft);
            return state with { Composer = state.Composer with { Draft = content,
                IsEditing = true, EditingMessageId = messageId }, Status = new("Edit the message. Updating creates a branch and preserves the original history.", ChatSpaceStatusTone.Neutral, true) };
        }, view);
    }
    public void CancelEdit()
    {
        ChatSpaceViewState next;
        lock (_gate)
        {
            // A delayed UI action is not permission to erase an ordinary unsent draft.
            if (!_state.Composer.IsEditing || _state.Composer.EditingMessageId is null) return;
            _composerVersion++;
            // Cancelling restores the exact pre-edit unsent draft, never an empty composer
            // or the message being edited.
            var restored = _state.Conversation is { } conversation
                && _editSessions.TryGetValue(conversation.Id, out var session)
                ? session.PreEditDraft : string.Empty;
            if (_state.Conversation is { } current) _editSessions.Remove(current.Id);
            next = _state with
            {
                Revision = _state.Revision + 1,
                Composer = _state.Composer with { Draft = restored, IsEditing = false, EditingMessageId = null }
            };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
    }
    private async Task ConfirmEditAsync(Guid messageId, CancellationToken token)
    {
        var view = CurrentView();
        if (!CanMutate(view) || !OwnsMessage(view, messageId, MessageRole.User)) return;
        string content; long composerVersion;
        lock (_gate) { content = _state.Composer.Draft; composerVersion = _composerVersion; }
        if (string.IsNullOrWhiteSpace(content) || !TryBeginMutation(view)) return;
        try
        {
            await _backend.EditUserMessageAsync(view.ConversationId!.Value, messageId, content, MessageEditMode.NewBranch, token).ConfigureAwait(false);
            Change(state =>
            {
                if (_composerVersion != composerVersion) return state;
                _composerVersion++;
                if (state.Conversation is { } conversation) _editSessions.Remove(conversation.Id);
                return state with { Composer = state.Composer with { Draft = string.Empty, IsEditing = false, EditingMessageId = null } };
            }, view);
            await RefreshAsync(view, "Edited message saved in a new branch", token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Fail(exception, view);
            // A failed correction must leave the pre-edit unsent draft persisted, so
            // reopening or cancelling restores it instead of losing it.
            try { await SaveCurrentDraftAsync(view, token).ConfigureAwait(false); }
            catch (Exception) { /* Original failure already reported via Fail. */ }
        }
        finally { EndMutation(view); }
    }
    public void SetThreadActionMode(ChatActionMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Change(state => { _threadSettings = _threadSettings with { ActionMode = mode }; return state with { ThreadSettings = _threadSettings }; });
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
                !expected.CanRespond || ObserveNavigation() != navigation ||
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
        Change(state => { _threadSettings = _threadSettings with { ResponseMode = mode }; return state with { ThreadSettings = _threadSettings }; });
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
