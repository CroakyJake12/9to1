using System.Globalization;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

/// <summary>Owns a Chat presentation. Canonical records and execution remain in the backend.</summary>
public sealed partial class ChatSpaceController
{
    public IChatQuestionSurface? QuestionSurface { get; init; }
    private const int RecentLimit = 24;
    private readonly IChatSpaceBackend _backend;
    private readonly IPlatformShellService? _clipboard;
    private readonly Func<MessageRole, (bool Visible, string? Source)>? _avatarResolver;
    private readonly RemediationCoordinator? _remediations;
    private readonly object _gate = new();
    private ChatSpaceViewState _state = ChatSpaceViewState.Empty;
    private IReadOnlyList<ModelDescriptor> _modelDescriptors = [];
    private readonly Dictionary<Guid, Conversation> _conversations = [];
    private long _navigationVersion, _composerVersion;
    // A duplicate observation of an already submitted request must not reissue its
    // action controls while the real remediation continuation is still running.
    private readonly HashSet<Guid> _submittedPermissionRequests = [];
    private Task<View?>? _composerCreation;
    private static readonly ChatSpaceThreadSettings DefaultOptions = new(ChatActionMode.AllowBasicActions, GenerativeUiResponseMode.Auto);
    private ChatSpaceThreadSettings CurrentSettings => _state.ThreadSettings ?? DefaultOptions;
    private ChatSpaceDualModelState _dualModel = new(false, null, false, DuoMode.Solo);
    private readonly record struct View(long Version, Guid? ConversationId, Guid? BranchId);

    public ChatSpaceController(IChatSpaceBackend backend, IPlatformShellService? clipboard = null,
        Func<MessageRole, (bool Visible, string? Source)>? avatarResolver = null,
        RemediationCoordinator? remediations = null)
    { _backend = backend ?? throw new ArgumentNullException(nameof(backend)); _clipboard = clipboard;
        _avatarResolver = avatarResolver; _remediations = remediations; }
    public ChatSpaceViewState State => Volatile.Read(ref _state);
    public event Action<ChatSpaceViewState>? StateChanged;
    private View CurrentView() { lock (_gate) return new(_navigationVersion, _state.Conversation?.Id, _state.Conversation?.CurrentBranchId); }
    private bool Matches(View view) => view.Version == _navigationVersion && view.ConversationId == _state.Conversation?.Id
        && view.BranchId == _state.Conversation?.CurrentBranchId;
    private void Change(Func<ChatSpaceViewState, ChatSpaceViewState> update, View? view = null)
    {
        ChatSpaceViewState next;
        lock (_gate)
        {
            if (view is { } expected && !Matches(expected)) return;
            next = update(_state) with { Revision = _state.Revision + 1 };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
    }
    private sealed record SavedDeparture(NavigationReceipt Navigation, ChatSpaceComposer Composer, ConversationDraftWriteOwner Owner);
    private SavedDeparture? _savedDeparture;

    private long BeginNavigation(NavigationReceipt? expected, bool create, out ChatSpaceViewState previous,
        out ConversationDraftWriteOwner? previousOwner, out bool alreadySaved)
    {
        long version;
        ChatSpaceViewState next;
        lock (_gate)
        {
            previous = _state;
            previousOwner = CaptureDraftOwner(CurrentView());
            if (previous.Conversation is { } outgoing && _mutations.Contains(outgoing.Id))
                throw new InvalidOperationException("Wait for the current conversation action to finish before navigating.");
            if (expected is not null && (ObserveNavigation() != expected || previous.IsLoading || _composerCreation is not null))
                throw new InvalidOperationException("The Team chat changed before navigation.");
            if (expected is not null && previous.Conversation is null && !create &&
                (!string.IsNullOrWhiteSpace(previous.Composer.Draft) || previous.Composer.Attachments.Count > 0))
                throw new InvalidOperationException("Start a Team chat or clear this unsent draft before opening another chat.");
            // Single Model may now own a newer draft on this same branch.
            // Never replay the old Team text after an acknowledged handoff.
            // Any new local input, navigation or owner still needs a guarded save.
            alreadySaved = _savedDeparture is { } saved && expected == saved.Navigation &&
                ReferenceEquals(previous.Composer, saved.Composer) && ReferenceEquals(previousOwner, saved.Owner);
            _savedDeparture = null;
            version = ++_navigationVersion;
            _composerVersion++;
            next = previous with { IsLoading = true, Status = new("Loading Chat Space", ChatSpaceStatusTone.Progress, true),
                Revision = previous.Revision + 1 };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
        return version;
    }
    /// <summary>Exact publication receipt; not a resource grant. The host must retain its own
    /// profile, selected-Space and route admission while consuming this result.</summary>
    public sealed record NavigationReceipt(long Version, Guid? ConversationId, Guid? BranchId);
    public bool HasConversationWork(Guid conversationId)
    {
        lock (_gate) return _turns.ContainsKey(conversationId) || _mutations.Contains(conversationId);
    }
    public NavigationReceipt ObserveNavigation()
    {
        lock (_gate) return new(_navigationVersion, _state.Conversation?.Id, _state.Conversation?.CurrentBranchId);
    }

    public async Task InitializeAsync(Guid? conversationId = null, CancellationToken cancellationToken = default)
        => _ = await NavigateAsync(conversationId, create: false, null, null, cancellationToken).ConfigureAwait(false);
    public Task OpenChatAsync(Guid conversationId, CancellationToken cancellationToken = default)
        => InitializeAsync(conversationId, cancellationToken);
    public async Task NewChatAsync(CancellationToken cancellationToken = default)
        => _ = await NavigateAsync(null, create: true, null, null, cancellationToken).ConfigureAwait(false);

    /// <summary>One read path for the controller and its authenticated hosted navigation.
    /// The backend retains the actual Space membership and legacy Chat compatibility.</summary>
    public Task<IReadOnlyList<Conversation>> ReadNavigationRecentAsync(CancellationToken token)
        => _backend.GetRecentChatsAsync(RecentLimit, token);

    /// <summary>Reuses the same controller navigation as the standalone presentation.
    /// A caught load/save failure, stale generation, or wrong ID never produces a receipt.</summary>
    public sealed record NavigationOutcome(NavigationReceipt? Receipt, string? Refusal);

    public async Task<NavigationOutcome> NavigateHostedAsync(Guid? conversationId, bool create,
        NavigationReceipt expected, Func<CancellationToken, Task> admit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(admit);
        if (create == conversationId.HasValue) throw new ArgumentException("Choose New or one exact conversation.");
        try
        {
            var receipt = await NavigateAsync(conversationId, create, expected, admit, token).ConfigureAwait(false);
            return receipt is null ? new(null, State.Status.Message) : new(receipt, null);
        }
        catch (InvalidOperationException refusal) { return new(null, refusal.Message); }
    }

    private async Task<NavigationReceipt?> NavigateAsync(Guid? conversationId, bool create,
        NavigationReceipt? expected, Func<CancellationToken, Task>? admit, CancellationToken token)
    {
        if (admit is not null) await admit(token).ConfigureAwait(false);
        var version = BeginNavigation(expected, create, out var previous, out var previousOwner, out var alreadySaved);
        try
        {
            if (!alreadySaved && previous.Conversation is { } current)
                await SaveDraftSnapshotAsync(current.Id, current.CurrentBranchId, previous.Composer, token, previousOwner).ConfigureAwait(false);
            if (admit is not null) await admit(token).ConfigureAwait(false);
            if (create)
            {
                var conversation = await _backend.CreateChatAsync(token).ConfigureAwait(false);
                conversationId = conversation.Id;
            }
            lock (_gate) if (_navigationVersion != version) return null;
            // A hosted New from the original empty composer may already have authored text.
            // Keep it in the first actual conversation instead of silently dropping it.
            var preserveInitialDraft = expected is not null && create && previous.Conversation is null &&
                !string.IsNullOrWhiteSpace(previous.Composer.Draft);
            await LoadAsync(conversationId, version, token, preserveComposer: preserveInitialDraft,
                admit: admit, bindNewComposer: create && previous.Conversation is null).ConfigureAwait(false);
            NavigationReceipt result;
            lock (_gate)
            {
                if (_navigationVersion != version || _state.IsLoading || _state.Status.Tone == ChatSpaceStatusTone.Error ||
                    _state.Conversation?.Id != conversationId || conversationId is not null && _state.Conversation?.CurrentBranchId is null)
                    return null;
                result = ObserveNavigation();
            }
            if (preserveInitialDraft)
                await SaveCurrentDraftAsync(new(result.Version, result.ConversationId, result.BranchId), token).ConfigureAwait(false);
            return result;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { FailNavigation(exception, version); return null; }
        catch (OperationCanceledException exception)
        { FailNavigation(exception, version); throw; }
    }
    private async Task<View?> EnsureComposerConversationAsync(CancellationToken token)
    {
        Task<View?> creation;
        lock (_gate)
        {
            if (_state.Conversation is not null) return CurrentView();
            if (_composerCreation is null && _state.IsLoading) return null;
            creation = _composerCreation ??= CreateForComposerAsync(token);
        }
        try { return await creation.ConfigureAwait(false); }
        finally { lock (_gate) if (ReferenceEquals(_composerCreation, creation)) _composerCreation = null; }
    }
    private async Task<View?> CreateForComposerAsync(CancellationToken token)
    {
        var version = BeginNavigation(null, create: true, out _, out _, out _);
        try
        {
            var conversation = await _backend.CreateChatAsync(token).ConfigureAwait(false);
            lock (_gate) if (_navigationVersion != version) return null;
            await LoadAsync(conversation.Id, version, token, preserveComposer: true, bindNewComposer: true).ConfigureAwait(false);
            lock (_gate) return _navigationVersion == version && _state.Conversation?.Id == conversation.Id
                ? CurrentView() : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { FailNavigation(exception, version); return null; }
    }
    private async Task LoadAsync(Guid? conversationId, long version, CancellationToken token, bool preserveComposer = false,
        Func<CancellationToken, Task>? admit = null, bool bindNewComposer = false)
    {
        try
        {
            var recent = _backend.GetRecentChatsAsync(RecentLimit, token);
            var models = _backend.GetModelInventoryAsync(token);
            var data = conversationId is { } id ? await _backend.GetConversationAsync(id, token).ConfigureAwait(false) : null;
            var safety = data is null ? null : await _backend.GetSafetySnapshotAsync(data.Conversation.Id, token).ConfigureAwait(false);
            await recent.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ChatSpaceModelInventory? inventory = null;
            Exception? modelFailure = null;
            try
            {
                inventory = await models.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                modelFailure = exception;
            }
            token.ThrowIfCancellationRequested();
            if (admit is not null) await admit(token).ConfigureAwait(false);
            if (data is not null && _backend is IChatSpacePresentationSnapshotOwner presentation)
                await presentation.DemandPresentationCurrentAsync(data, requireDraftRevision: !preserveComposer, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ChatSpaceViewState next;
            lock (_gate)
            {
                if (_navigationVersion != version) return;
                if (inventory is not null)
                {
                    _modelDescriptors = inventory.Models;
                    var prior = _state.Composer.IsModelSelectionExplicit ? _state.Composer.SelectedModelName : null;
                    var selected = ResolveSelectedModel(prior, inventory);
                    var selectionInvalidated = prior is not null && selected is null;
                    var status = inventory.PolicyNotice ?? (selectionInvalidated
                        ? "Your previously selected model is no longer eligible under this Space's current policy. Choose an eligible model."
                        : "Chat Space ready");
                    next = Loaded(recent.Result, data, selected, status,
                        safety?.State == ConversationSafetyState.Locked, prior is not null && selected is not null, bindNewComposer);
                }
                else
                {
                    _modelDescriptors = [];
                    next = Loaded(recent.Result, data, null,
                        modelFailure?.Message ?? "Model inventory unavailable", safety?.State == ConversationSafetyState.Locked,
                        modelSelectionExplicit: false, bindNewComposer: bindNewComposer);
                }
                if (data is not null)
                {
                    _conversations[data.Conversation.Id] = data.Conversation;
                    PublishDraftOwner(data, replace: !preserveComposer);
                }
                if (preserveComposer)
                    next = next with { Composer = _state.Composer with
                        { SelectedModelName = next.Composer.SelectedModelName, SelectedModelIndex = next.Composer.SelectedModelIndex,
                            IsModelSelectionExplicit = next.Composer.IsModelSelectionExplicit } };
                next = RestoreConflictedRecovery(next, data);
                next = RestoreEdit(next, data);
                Volatile.Write(ref _state, next);
            }
            StateChanged?.Invoke(next);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { FailNavigation(exception, version); }
        catch (OperationCanceledException)
        { FailNavigation(new OperationCanceledException("Opening Chat Space was cancelled."), version); throw; }
    }
    private void FailNavigation(Exception exception, long version)
    {
        ChatSpaceViewState next;
        lock (_gate)
        {
            if (_navigationVersion != version) return;
            next = _state with { IsLoading = false, Revision = _state.Revision + 1, Status = new(exception.Message, ChatSpaceStatusTone.Error, true) };
            Volatile.Write(ref _state, next);
        }
        StateChanged?.Invoke(next);
    }
    public void UpdateDraft(string? draft) => UpdateDraft(draft, null);
    public void UpdateDraft(string? draft, IReadOnlyList<ChatInlinePosition>? positions) => Change(state =>
    {
        _composerVersion++;
        var text = draft ?? string.Empty;
        if (state.Composer.IsEditing && state.Conversation is { } conversation
            && _editSessions.TryGetValue((conversation.Id, conversation.CurrentBranchId), out var session)
            && session.Original.Id == state.Composer.EditingMessageId && session.Correction != text)
            _editSessions[(conversation.Id, conversation.CurrentBranchId)] = session with { Correction = text };
        var inline = state.Composer.IsEditing ? state.Composer.Inline : positions?.ToArray() ??
            ChatInlinePosition.Rebase(state.Composer.Inline, state.Composer.Draft, text);
        return state with { Composer = state.Composer with { Draft = text, Inline = inline } };
    });
    public Task SaveDraftAsync(CancellationToken cancellationToken = default) => SaveCurrentDraftAsync(CurrentView(), cancellationToken);

    /// <summary>Hosted reversible departure needs the exact typed draft refusal as
    /// a disposition, not a failed lifecycle original. All other failures propagate.</summary>
    public async Task<ConversationDraftConflictException?> TrySaveDraftForDepartureAsync(CancellationToken cancellationToken = default)
    {
        View original;
        SavedDeparture? candidate;
        lock (_gate)
        {
            original = CurrentView();
            _savedDeparture = null;
            candidate = CaptureDraftOwner(original) is { } owner
                ? new(ObserveNavigation(), _state.Composer, owner) : null;
        }
        try { await SaveCurrentDraftAsync(original, cancellationToken).ConfigureAwait(false); }
        catch (ConversationDraftConflictException conflict) { return conflict; }
        lock (_gate)
        {
            if (candidate is not null && candidate.Navigation == ObserveNavigation() &&
                ReferenceEquals(candidate.Composer, _state.Composer) &&
                ReferenceEquals(candidate.Owner, CaptureDraftOwner(CurrentView())))
                _savedDeparture = candidate;
        }
        return null;
    }

    public Task AddAttachmentAsync(string path, CancellationToken cancellationToken = default) =>
        AddAttachmentAsync(path, cancellationToken, new(State.Composer.Draft.Length, int.MaxValue));

    public async Task AddAttachmentAsync(string path, CancellationToken cancellationToken, ChatInlineAnchor anchor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var ensured = await EnsureComposerConversationAsync(cancellationToken).ConfigureAwait(false);
        if (ensured is not { } view) return;
        if (view.ConversationId is not { } id || State.IsLoading || State.IsSafetyLocked) return;
        try
        {
            var attachment = await _backend.ImportAttachmentAsync(id, view.BranchId, path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (attachment.ConversationId != id) throw new InvalidOperationException("The imported attachment belongs to a different conversation.");
            Change(state =>
            {
                _composerVersion++;
                return state with { Composer = state.Composer with
                    {
                        Attachments = [.. state.Composer.Attachments, attachment],
                        Inline = anchor.Insert(state.Composer.Inline, state.Composer.Draft, "attachment", attachment.Id)
                    },
                    Status = new($"Attached {attachment.OriginalName}", ChatSpaceStatusTone.Success, false) { IsDiagnostic = true } };
            }, view);
            await SaveCurrentDraftAsync(view, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
    }
    public async Task RemoveAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        var view = CurrentView();
        if (view.ConversationId is not { } conversationId || State.IsSafetyLocked || !State.Composer.Attachments.Any(item => item.Id == attachmentId)) return;
        ConversationDraftWriteOwner? owner;
        lock (_gate) owner = CaptureDraftOwner(view);
        if (owner is not null)
        {
            if (!TryBeginMutation(view)) return;
            MessageAttachment? removed = null;
            var original = State.Composer;
            try
            {
                ChatSpaceComposer? detached = null;
                Change(state =>
                {
                    removed = state.Composer.Attachments.SingleOrDefault(item => item.Id == attachmentId);
                    if (removed is null) return state;
                    _composerVersion++;
                    detached = state.Composer with
                    {
                        Attachments = state.Composer.Attachments.Where(item => item.Id != attachmentId).ToArray(),
                        Inline = state.Composer.Inline.Where(item => item.Kind != "attachment" || item.Id != attachmentId).ToArray()
                    };
                    return state with { Composer = detached };
                }, view);
                if (detached is null) return;
                await SaveDraftSnapshotAsync(conversationId, view.BranchId, detached, cancellationToken, owner, [attachmentId]).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // No canonical detach was acknowledged. Restore the chip to this
                // exact composer, preserving any newer edits made while saving.
                if (removed is not null)
                    Change(state => state with
                    { Composer = state.Composer with
                        {
                            Attachments = state.Composer.Attachments.Append(removed).DistinctBy(item => item.Id).ToArray(),
                            Inline = ChatInlinePosition.Rebase(original.Inline, original.Draft, state.Composer.Draft)
                        } }, view);
                if (exception is OperationCanceledException) throw;
                Fail(exception, view);
            }
            finally { EndMutation(view); }
            return;
        }
        try
        {
            await _backend.RemoveAttachmentAsync(conversationId, view.BranchId, attachmentId, cancellationToken).ConfigureAwait(false);
            Change(state => { _composerVersion++; return state with { Composer = state.Composer with
                {
                    Attachments = state.Composer.Attachments.Where(item => item.Id != attachmentId).ToArray(),
                    Inline = state.Composer.Inline.Where(item => item.Kind != "attachment" || item.Id != attachmentId).ToArray()
                } }; }, view);
            await SaveCurrentDraftAsync(view, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { Fail(exception, view); }
    }
    private Task SaveCurrentDraftAsync(View view, CancellationToken token)
    {
        ChatSpaceComposer composer;
        ConversationDraftWriteOwner? owner;
        lock (_gate)
        {
            if (!Matches(view) || view.ConversationId is null) return Task.CompletedTask;
            composer = _state.Composer;
            owner = CaptureDraftOwner(view);
        }
        return SaveDraftSnapshotAsync(view.ConversationId.Value, view.BranchId, composer, token, owner);
    }
    private readonly SemaphoreSlim _draftSaveGate = new(1, 1);
    private sealed record DraftWrite(ChatSpaceComposer Composer, ConversationDraftWriteOwner? Owner, string PersistedText);
    private readonly Dictionary<(Guid Conversation, Guid? Branch), DraftWrite> _draftWrites = [];
    private readonly Dictionary<(Guid Conversation, Guid? Branch), ConversationDraftWriteOwner> _draftOwners = [];
    // Active recovery can finish after standalone navigation. If exact storage
    // refuses, retain the original unsent composer and baseline instead of
    // replacing the other owner's draft or abandoning the recovered local input.
    private readonly Dictionary<(Guid Conversation, Guid? Branch), DraftWrite> _conflictedRecoveryDrafts = [];

    private ChatSpaceViewState RestoreConflictedRecovery(ChatSpaceViewState state, ChatSpaceConversationData? data)
    {
        if (data?.PresentationSnapshot is not { } snapshot ||
            !_conflictedRecoveryDrafts.Remove((snapshot.Conversation.Id, snapshot.CurrentBranch.Id), out var recovery) ||
            recovery.Owner is null) return state;
        _draftOwners[(snapshot.Conversation.Id, snapshot.CurrentBranch.Id)] = recovery.Owner;
        return state with
        {
            Composer = state.Composer with { Draft = recovery.Composer.Draft, Attachments = recovery.Composer.Attachments,
                Inline = recovery.Composer.Inline, Tools = recovery.Composer.Tools },
            // The destination itself loaded; its retained local draft was not saved.
            // Do not make a hosted route receipt depend on a fake successful save.
            Status = new(new ConversationDraftConflictException().Message, ChatSpaceStatusTone.Neutral, true)
        };
    }

    private bool UsesExactDraftWrite(Conversation conversation) =>
        _backend is IChatSpaceDraftWriteOwner { SupportsExactDraftWrites: true } &&
        conversation.Mode == HavenMode.Chat && conversation.Kind == ConversationKind.Chat && !conversation.IsTemporary && !conversation.IsArchived;

    // Called only at an actual load/refresh publication under the controller gate.
    // A response refresh preserving the live composer must NEVER rebase its owner.
    private void PublishDraftOwner(ChatSpaceConversationData data, bool replace)
    {
        if (!UsesExactDraftWrite(data.Conversation)) return;
        var snapshot = data.PresentationSnapshot is { CanonicalBranchSequence: true } value
            ? value : throw new InvalidOperationException("The original persisted draft baseline is unavailable.");
        var key = (data.Conversation.Id, (Guid?)snapshot.CurrentBranch.Id);
        if (replace || !_draftOwners.ContainsKey(key))
            _draftOwners[key] = new(snapshot.Conversation, snapshot.CurrentBranch.Id, snapshot.Draft);
    }

    private ConversationDraftWriteOwner? CaptureDraftOwner(View view)
    {
        if (view.ConversationId is not { } id || !_conversations.TryGetValue(id, out var conversation) || !UsesExactDraftWrite(conversation))
            return null;
        return _draftOwners.TryGetValue((id, view.BranchId), out var owner)
            ? owner : throw new InvalidOperationException("The original composer has no admitted draft baseline. Reopen it before editing.");
    }

    public async Task RemoveSelectedToolAsync(ChatSpaceToolReference expected, CancellationToken token)
    {
        var view = CurrentView();
        if (_backend is not IChatSpaceDraftWriteOwner exact || !TryBeginMutation(view)) return;
        try
        {
            ConversationDraftWriteOwner owner;
            lock (_gate)
            {
                if (!Matches(view) || !_state.Composer.Tools.Any(tool => ReferenceEquals(expected, tool))) return;
                owner = CaptureDraftOwner(view) ?? throw new InvalidOperationException("Reopen the original chat draft.");
            }
            // Persist pending edits first. Then remove only the selected ID from
            // this owner's exact baseline, preserving other tools and attachments.
            await SaveCurrentDraftAsync(view, token).ConfigureAwait(false);
            var saved = await exact.RemoveSelectedToolAsync(owner, expected.Id, token).ConfigureAwait(false);
            if (saved.Disposition != ConversationDraftWriteDisposition.Committed)
                throw new ConversationDraftConflictException();
            Change(state => state with
            {
                Composer = state.Composer with
                {
                    Tools = state.Composer.Tools.Where(tool => tool.Id != expected.Id).ToArray(),
                    Inline = state.Composer.Inline.Where(item => item.Kind != "capability" || item.Id != expected.Id).ToArray()
                },
                Status = new("Tool removed from this draft.", ChatSpaceStatusTone.Success, false) { IsDiagnostic = true }
            }, view);
        }
        catch (Exception error) when (error is not OperationCanceledException) { Fail(error, view); }
        finally { EndMutation(view); }
    }

    private async Task SaveDraftSnapshotAsync(Guid conversationId, Guid? branchId, ChatSpaceComposer composer, CancellationToken token,
        ConversationDraftWriteOwner? originalOwner = null, IReadOnlyList<Guid>? removePending = null)
    {
        var key = (conversationId, branchId);
        DraftWrite write;
        lock (_gate)
        {
            // While editing, the saved draft remains the pre-edit unsent text;
            // freeze it NOW rather than querying a later correction session.
            var draftText = composer.Draft;
            if (composer.IsEditing)
            {
                if (!_editSessions.TryGetValue(key, out var session) || session.Original.Id != composer.EditingMessageId)
                    throw new ConversationDraftConflictException();
                draftText = session.PreEditDraft;
            }
            var owner = originalOwner ?? CaptureDraftOwner(new(0, conversationId, branchId));
            if (owner is not null && (owner.Conversation.Id != conversationId || owner.BranchId != branchId))
                throw new InvalidOperationException("The original queued draft belongs to a different branch.");
            write = new(composer, owner, draftText);
            _draftWrites[key] = write;
        }
        var remove = removePending?.ToArray() ?? [];
        await _draftSaveGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Only coalesce ordinary snapshots from the same owner. Explicit
            // detach dispositions must settle even if newer composer edits queue.
            lock (_gate)
                if (remove.Length == 0 && !ReferenceEquals(_draftWrites[key], write) &&
                    ReferenceEquals(_draftWrites[key].Owner, write.Owner)) return;
            var attachmentIds = write.Composer.Attachments.Select(item => item.Id).ToArray();
            if (write.Owner is { } owner && _backend is IChatSpaceDraftWriteOwner exact)
                await exact.SaveInlineDraftAsync(owner, write.PersistedText, attachmentIds, remove,
                    new(write.Composer.Inline, write.Composer.Tools.Select(t => t.Id).ToArray()), token).ConfigureAwait(false);
            else
                await _backend.SaveDraftAsync(conversationId, branchId, write.PersistedText, attachmentIds, token).ConfigureAwait(false);
        }
        finally { _draftSaveGate.Release(); }
    }

    private async Task RefreshAsync(View view, string status, CancellationToken token, bool preserveComposer = true)
    {
        if (view.ConversationId is not { } id) return;
        var data = _backend.GetConversationAsync(id, token);
        var recent = _backend.GetRecentChatsAsync(RecentLimit, token);
        var safety = _backend.GetSafetySnapshotAsync(id, token);
        await Task.WhenAll(data, recent, safety).ConfigureAwait(false);
        var keep = preserveComposer && data.Result.Branches.SingleOrDefault(branch => branch.IsCurrent)?.Id == view.BranchId;
        if (_backend is IChatSpacePresentationSnapshotOwner presentation)
            await presentation.DemandPresentationCurrentAsync(data.Result, requireDraftRevision: !keep, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Change(state =>
        {
            _conversations[id] = data.Result.Conversation;
            PublishDraftOwner(data.Result, replace: !keep);
            var next = Loaded(recent.Result, data.Result, state.Composer.SelectedModelName, status,
                safety.Result.State == ConversationSafetyState.Locked, state.Composer.IsModelSelectionExplicit);
            next = keep
                ? next with { Composer = state.Composer with { IsSending = _turns.ContainsKey(id) } }
                : RestoreConflictedRecovery(next, data.Result);
            return RestoreEdit(next, data.Result);
        }, view);
    }
    private ChatSpaceViewState Loaded(IReadOnlyList<Conversation> recent, ChatSpaceConversationData? data, string? model,
        string status, bool locked, bool modelSelectionExplicit, bool bindNewComposer = false)
    {
        var conversation = data is null ? null : ChatSpaceProjection.Project(data);
        var threadSettings = ResolveThreadSettings(data, locked, bindNewComposer);
        _presentedMessages = data?.PresentationSnapshot?.Messages ?? data?.Messages ?? [];
        if (conversation is not null && _avatarResolver is not null)
        {
            var messages = conversation.Messages.Select(message =>
            {
                var (visible, source) = _avatarResolver(message.Role);
                return message with { AvatarVisible = visible, AvatarSource = source };
            }).ToArray();
            conversation = conversation with { Messages = messages };
        }
        var pending = (data?.PresentationSnapshot?.VisibleAttachments() ?? data?.Attachments)?.Where(item => item.MessageId is null && (item.BranchId is null || item.BranchId == conversation?.CurrentBranchId)).ToArray() ?? [];
        if (data is not null && UsesExactDraftWrite(data.Conversation))
        {
            // Same saved membership as ordinary Chat; an unclaimed old pending
            // source is not an instruction to re-attach it to the composer.
            var savedIds = ConversationDraftWriteValue.From(data.Draft).AttachmentIds.ToHashSet();
            pending = pending.Where(item => savedIds.Contains(item.Id)).ToArray();
        }
        var modelIndex = UniqueModelIndex(_modelDescriptors, model);
        var branchIndex = conversation is null ? -1 : Array.FindIndex(conversation.Branches.ToArray(), item => item.Id == conversation.CurrentBranchId);
        return new(recent.Select(item => new ChatSpaceRecentChat(item.Id, string.IsNullOrWhiteSpace(item.Title) ? "Untitled chat" : item.Title,
                item.UpdatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), item.UpdatedAt, item.Id == conversation?.Id)).ToArray(),
            conversation, _modelDescriptors.Select(item => new ChatSpaceModelChoice(item.Name, item.Label,
                $"{item.Family} · {item.ParameterSize} · {item.SizeLabel}", item.Capabilities)
                { ProviderIdentity = item.ProviderIdentity }).ToArray(),
            new(data?.Draft?.Content ?? string.Empty, pending, modelIndex >= 0 ? model : null, conversation is not null && _turns.ContainsKey(conversation.Id),
                modelIndex, IsModelSelectionExplicit: modelSelectionExplicit)
                {
                    Tools = data?.Tools ?? [],
                    Inline = ReadPositions(data?.Draft, pending, data?.Tools ?? [])
                },
            new(status, ChatSpaceStatusTone.Success, true), false, _state.Revision + 1, new ChatSpaceLayout("280px 1fr", "1fr", 1, 0, null), locked, threadSettings, _dualModel, branchIndex);
    }
    private void Fail(Exception exception, View view) => Change(state => state with
    { IsLoading = false, Status = new(exception.Message, ChatSpaceStatusTone.Error, true) }, view);
}
