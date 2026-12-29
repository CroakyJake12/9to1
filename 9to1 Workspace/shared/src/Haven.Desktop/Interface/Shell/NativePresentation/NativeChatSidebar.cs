using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Shell.NativePresentation;

/// <summary>
/// Platform host and production coordinator for the Haven-owned Chat sidebar. Avalonia supplies only
/// the single scene host; visible sidebar controls and runtime rows are Haven.UI/DynamicUI.
/// </summary>
internal sealed partial class NativeChatSidebar : UserControl, IDisposable
{
    private readonly IConversationRepository _conversations;
    private readonly IContainerRepository _containers;
    private readonly Func<Conversation, Task> _openConversation;
    private readonly Func<HavenMode, Guid?, Task> _startChat;
    private readonly Func<ContainerDefinition, Task> _openGroup;
    private readonly NativeChatUiStateStore _stateStore;
    private readonly IConversationProductionRepository? _production;
    private readonly SpaceRegistry? _spaces;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ChatSidebarHavenScene _scene;

    private IReadOnlyList<Conversation> _conversationRows = [];
    private IReadOnlyList<ContainerDefinition> _groupRows = [];
    private IReadOnlyList<MessageAttachment> _fileRows = [];
    private IReadOnlyList<SpaceDefinition> _spaceRows = [];
    private IReadOnlyDictionary<Guid, NativeChatItemState> _states = new Dictionary<Guid, NativeChatItemState>();
    private Guid? _activeConversationId;
    private Guid? _activeGroupId;
    private Guid? _currentSpaceId;
    private HavenMode _currentMode = HavenMode.Chat;
    private string _query = string.Empty;
    // Queue state and published snapshots belong to the UI dispatcher.
    private Task? _refreshTask;
    private bool _refreshPending;
    private long _refreshGeneration;
    private long _publishedGeneration = -1;
    private long _scopeRevision;
    private long _publishedScopeRevision = -1;
    private bool _scopeReady;
    private Func<bool>? _teamChatOwnerAvailable;
    private bool _teamChatOffered;
    private IReadOnlyDictionary<Guid, DateTimeOffset> _groupUpdates = new Dictionary<Guid, DateTimeOffset>();

    private sealed record RefreshRequest(HavenMode Mode, Guid? SpaceId, long Generation);
    private bool _startingChat;
    private bool _disposed;

    public NativeChatSidebar(
        IConversationRepository conversations,
        IContainerRepository containers,
        Func<Conversation, Task> openConversation,
        Func<HavenMode, Guid?, Task> startChat,
        Func<ContainerDefinition, Task> openGroup,
        NativeChatUiStateStore? stateStore = null,
        IConversationProductionRepository? production = null,
        SpaceRegistry? spaces = null,
        bool loadOnConstruct = true)
    {
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _openConversation = openConversation ?? throw new ArgumentNullException(nameof(openConversation));
        _startChat = startChat ?? throw new ArgumentNullException(nameof(startChat));
        _openGroup = openGroup ?? throw new ArgumentNullException(nameof(openGroup));
        _stateStore = stateStore ?? new NativeChatUiStateStore();
        _production = production;
        _spaces = spaces;
        _scopeReady = spaces is null;

        _scene = new ChatSidebarHavenScene();
        SceneHost = new HavenSceneControl { Root = _scene.Root };
        AutomationProperties.SetAutomationId(this, "HavenNativeChatSidebar");
        AutomationProperties.SetName(this, "9to1-native Chat sidebar");
        AutomationProperties.SetAutomationId(SceneHost, "HavenNativeChatSidebarScene");
        Content = SceneHost;

        _scene.SearchChanged += OnSearchChanged;
        _scene.NewChatRequested += OnNewChatRequested;
        _scene.TeamChatRequested += OnTeamChatRequested;
        _scene.NewGroupRequested += OnNewGroupRequested;
        _scene.SpacePickerRequested += OnSpacePickerRequested;
        _scene.ConversationActionRequested += OnConversationActionRequested;
        _scene.GroupActionRequested += OnGroupActionRequested;
        _scene.FileRequested += OnFileRequested;
        if (loadOnConstruct) _ = ReloadSpaceScopeAsync();
    }

    internal HavenSceneControl SceneHost { get; }
    internal ChatSidebarHavenScene Scene => _scene;

    /// <summary>The Space the sidebar is currently scoped to, or null for unscoped Chat.</summary>
    internal Guid? CurrentSpaceId => _currentMode == HavenMode.Chat ? _currentSpaceId : null;

    /// <summary>Raised when the user asks to manage Spaces from the sidebar picker.</summary>
    internal event EventHandler? ManageSpacesRequested;

    /// <summary>Raised when the user asks to open multi-agent Team Chat from the sidebar.</summary>
    internal event EventHandler? TeamChatRequested;
    internal event EventHandler? TeamChatAvailabilityChanged;

    // Exact observed selection, not an arbitrary Space ID or a second history owner.
    internal sealed record TeamChatSelection(long ScopeRevision, long HistoryGeneration, long SpaceRevision);

    internal TeamChatSelection? CaptureTeamChatSelection()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || !_scopeReady || _currentMode != HavenMode.Chat ||
            _currentSpaceId != SpaceRegistry.ChatSpaceId || _publishedScopeRevision != _scopeRevision ||
            _publishedGeneration != _refreshGeneration)
            return null;
        var rows = _spaceRows.Where(space => space.Id == SpaceRegistry.ChatSpaceId).Take(2).ToArray();
        return rows.Length == 1 && rows[0] is { IsBuiltIn: true, IsArchived: false }
            ? new(_scopeRevision, _refreshGeneration, rows[0].Revision) : null;
    }

    internal bool CanOfferTeamChat => CaptureTeamChatSelection() is not null &&
        _teamChatOwnerAvailable?.Invoke() == true;

    internal void BindTeamChatOwner(Func<bool> ownerAvailable)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(ownerAvailable);
        if (_teamChatOwnerAvailable is not null)
            throw new InvalidOperationException("The original Team Chat shell owner is already bound.");
        _teamChatOwnerAvailable = ownerAvailable;
        RefreshTeamChatAvailability();
    }

    internal void RefreshTeamChatAvailability()
    {
        if (_disposed) return;
        var available = CanOfferTeamChat;
        if (available == _teamChatOffered) return;
        _teamChatOffered = available;
        _scene.SetTeamChatAvailable(available);
        TeamChatAvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadSpaceScopeAsync()
    {
        if (_spaces is null || _disposed) return;
        var revision = ++_scopeRevision;
        RefreshTeamChatAvailability();
        var token = _lifetime.Token;
        try
        {
            var spaces = await _spaces.GetAllAsync(false, token);
            var selected = await _spaces.GetCurrentSpaceIdAsync(token);
            if (_disposed || revision != _scopeRevision) return;
            var ready = selected is null || spaces.Any(space => space.Id == selected);
            var changed = _scopeReady != ready || _currentSpaceId != selected;
            _spaceRows = spaces;
            _currentSpaceId = selected;
            _scopeReady = ready;
            _publishedScopeRevision = revision;
            ApplySpaceScopeToScene();
            if (changed && _currentMode == HavenMode.Chat) InvalidateHistory();
            RefreshTeamChatAvailability();
            if (!_scopeReady && _currentMode == HavenMode.Chat)
                _scene.SetStatus("The saved Space is unavailable. Select a Space to load its history.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            if (!_disposed && revision == _scopeRevision)
                _scene.SetStatus("Spaces could not be loaded: " + exception.Message);
        }
    }

    private void ApplySpaceScopeToScene()
    {
        var name = _currentSpaceId is { } id
            ? _spaceRows.FirstOrDefault(space => space.Id == id)?.Name
            : null;
        // An unresolved saved scope must not silently become General.
        _scene.SetSpaceScope(_currentSpaceId is not null && name is null ? "Unavailable Space" : name);
    }

    private async void OnSpacePickerRequested(object? sender, EventArgs e)
    {
        if (_spaces is null || _disposed || _currentMode != HavenMode.Chat) return;
        var token = _lifetime.Token;
        try
        {
            var spaces = await _spaces.GetAllAsync(false, token);
            if (_disposed || _currentMode != HavenMode.Chat) return;
            _spaceRows = spaces;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            if (!_disposed) _scene.SetStatus("Spaces could not be loaded: " + exception.Message);
            return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (_disposed || _currentMode != HavenMode.Chat) return;

        var choices = new List<(string Label, Action Action)>
        {
            ("General (no Space)", () => _ = SelectSpaceAsync(null))
        };
        choices.AddRange(_spaceRows
            .OrderBy(space => space.Name, StringComparer.OrdinalIgnoreCase)
            .Select(space => (space.Name, (Action)(() => _ = SelectSpaceAsync(space.Id)))));
        choices.Add(("Manage Spaces…", () => ManageSpacesRequested?.Invoke(this, EventArgs.Empty)));
        _scene.ShowChoices("Spaces", choices);
    }

    internal Task SelectSpaceFromShellAsync(Guid? spaceId) => SelectSpaceAsync(spaceId);

    internal async Task ReloadSpaceScopeAsync()
    {
        if (Dispatcher.UIThread.CheckAccess())
            await LoadSpaceScopeAsync();
        else
        {
            Task? load = null;
            await Dispatcher.UIThread.InvokeAsync(() => { load = LoadSpaceScopeAsync(); });
            await load!;
        }
        await RefreshAsync();
    }

    private async Task SelectSpaceAsync(Guid? spaceId)
    {
        if (_disposed || _currentMode != HavenMode.Chat) return;
        var revision = ++_scopeRevision;
        RefreshTeamChatAvailability();
        var token = _lifetime.Token;
        try
        {
            if (_spaces is not null)
            {
                await _spaces.SetCurrentSpaceIdAsync(spaceId, token);
                var spaces = await _spaces.GetAllAsync(false, token);
                if (_disposed || revision != _scopeRevision) return;
                _spaceRows = spaces;
            }
            if (_disposed || revision != _scopeRevision) return;
            _currentSpaceId = spaceId;
            _scopeReady = spaceId is null || _spaceRows.Any(space => space.Id == spaceId);
            _publishedScopeRevision = revision;
            ApplySpaceScopeToScene();
            if (_currentMode != HavenMode.Chat) return;
            InvalidateHistory();
            if (!_scopeReady)
            {
                _scene.SetStatus("The selected Space is unavailable.");
                return;
            }
            var generation = _refreshGeneration;
            bool SelectionIsCurrent() => !_disposed && revision == _scopeRevision &&
                generation == _refreshGeneration && _currentMode == HavenMode.Chat && _currentSpaceId == spaceId;
            await RefreshAsync();
            if (!SelectionIsCurrent() || _publishedGeneration != generation) return;
            // A failed refresh is not evidence of an empty Space.
            var existing = _conversationRows
                .Where(chat => chat.Mode == HavenMode.Chat && chat.Kind == ConversationKind.Chat && !chat.IsTemporary && chat.SpaceId == spaceId)
                .OrderByDescending(chat => chat.UpdatedAt)
                .FirstOrDefault();
            if (existing is not null)
            {
                await OpenObservedConversationAsync(existing, SelectionIsCurrent);
                if (SelectionIsCurrent()) await RefreshAsync();
                return;
            }

            _scene.SetStatus("This Space has no conversations yet. Starting a new Chat in this Space.");
            await StartChatAsync(null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or System.Data.Common.DbException)
        {
            if (!_disposed && revision == _scopeRevision) _scene.SetStatus("Space could not be selected: " + exception.Message);
        }
    }

    public async Task RefreshAsync()
    {
        Task? refresh = null;
        if (Dispatcher.UIThread.CheckAccess()) refresh = QueueRefresh();
        else await Dispatcher.UIThread.InvokeAsync(() => { refresh = QueueRefresh(); });
        await refresh!;
    }

    private Task QueueRefresh()
    {
        if (_disposed) return Task.CompletedTask;
        _refreshPending = true;
        if (_refreshTask is not null) return _refreshTask;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _refreshTask = completion.Task;
        _ = DrainRefreshAsync(completion, _lifetime.Token);
        return completion.Task;
    }

    private async Task DrainRefreshAsync(TaskCompletionSource<bool> completion, CancellationToken token)
    {
        try
        {
            while (true)
            {
                // Complete and admit on the same dispatcher turn: joined callers
                // must await the drained request rather than act on stale rows.
                var request = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || !_refreshPending)
                    {
                        _refreshTask = null;
                        completion.TrySetResult(true);
                        return (RefreshRequest?)null;
                    }
                    _refreshPending = false;
                    if (_currentMode == HavenMode.Chat && !_scopeReady)
                    {
                        _refreshTask = null;
                        completion.TrySetResult(true);
                        return (RefreshRequest?)null;
                    }
                    return new RefreshRequest(_currentMode, CurrentSpaceId, _refreshGeneration);
                });
                if (request is null) return;

                try
                {
                    var conversationTask = request.SpaceId is { } id
                        ? _conversations.GetBySpaceAsync(id, 500, token)
                        : _conversations.GetRecentAsync(request.Mode, 500, token);
                    var groupTask = _containers.GetByModeAsync(request.Mode, token);
                    var stateTask = _stateStore.GetAllAsync(token);
                    var fileTask = _production is null || request.Mode != HavenMode.Chat
                        ? Task.FromResult<IReadOnlyList<MessageAttachment>>([])
                        : _production.GetRecentAttachmentsAsync(100, token);
                    await Task.WhenAll(conversationTask, groupTask, stateTask, fileTask).ConfigureAwait(false);
                    var conversations = conversationTask.Result.Where(item => item.Mode == request.Mode &&
                        !item.IsArchived && !item.IsTemporary && item.Kind != ConversationKind.Call &&
                        item.SpaceId == request.SpaceId).ToArray();
                    var groups = groupTask.Result.Where(item => !item.IsArchived).ToArray();
                    var updates = conversations.Where(item => item.ContainerId.HasValue)
                        .GroupBy(item => item.ContainerId!.Value)
                        .ToDictionary(group => group.Key, group => group.Max(item => item.UpdatedAt));
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_disposed || request.Generation != _refreshGeneration) return;
                        _conversationRows = conversations;
                        _groupRows = groups;
                        _groupUpdates = updates;
                        _fileRows = fileTask.Result;
                        _states = stateTask.Result;
                        _publishedGeneration = request.Generation;
                        Render();
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.Data.Common.DbException)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_disposed || request.Generation != _refreshGeneration) return;
                        _publishedGeneration = -1;
                        _scene.SetStatus("Chat history could not be refreshed: " + exception.Message);
                        RefreshTeamChatAvailability();
                    });
                }
            }
        }
        catch (Exception exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _refreshTask = null;
                completion.TrySetException(exception);
            });
        }
    }

    private void InvalidateHistory()
    {
        _refreshGeneration++;
        _publishedGeneration = -1;
        _activeConversationId = null;
        _activeGroupId = null;
        _conversationRows = [];
        _groupRows = [];
        _fileRows = [];
        _groupUpdates = new Dictionary<Guid, DateTimeOffset>();
        _scene.SetRows([], [], [], [], []);
        _scene.SetStatus("Loading history…");
        RefreshTeamChatAvailability();
    }

    internal HavenMode CurrentMode => _currentMode;
    internal Guid? ActiveGroupId => _activeGroupId;
    internal event EventHandler<NativeChatSidebarContext>? ContextChanged;

    public void SetActiveConversation(Guid? conversationId, Guid? groupId)
    {
        if (_disposed) return;
        _activeConversationId = conversationId;
        _activeGroupId = groupId;
        if (_publishedGeneration == _refreshGeneration) Render();
        ContextChanged?.Invoke(this, new NativeChatSidebarContext(_currentMode, _activeGroupId));
    }

    public void SetMode(HavenMode mode)
    {
        if (_disposed || mode == HavenMode.Studio || _currentMode == mode) return;
        _currentMode = mode;
        _scene.SetMode(mode);
        InvalidateHistory();
        ContextChanged?.Invoke(this, new NativeChatSidebarContext(_currentMode, _activeGroupId));
        _ = RefreshAsync();
    }

    private void Render()
    {
        if (_disposed) return;
        bool Matches(string value) => _query.Length == 0 || value.Contains(_query, StringComparison.OrdinalIgnoreCase);
        bool InScope(Conversation chat) => chat.Mode == _currentMode && chat.SpaceId == CurrentSpaceId;

        var scoped = CurrentSpaceId is not null;
        var groups = scoped
            ? []
            : _groupRows
                .Where(group => Matches(group.Name))
                .OrderByDescending(GroupUpdatedAt)
                .ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        var conversations = _conversationRows
            .Where(chat => InScope(chat) && Matches(chat.Title))
            .OrderByDescending(chat => chat.UpdatedAt)
            .ThenBy(chat => chat.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var pinned = new List<ChatSidebarEntry>();
        pinned.AddRange(groups.Where(IsGroupPinned).Select(GroupEntry));
        pinned.AddRange(conversations.Where(chat => chat.IsPinned).Select(chat => ConversationEntry(chat, false)));

        var unread = conversations
            .Where(chat => !chat.IsPinned && IsUnread(chat))
            .Select(chat => ConversationEntry(chat, false))
            .ToArray();

        var groupEntries = new List<ChatSidebarEntry>();
        var childrenByGroup = _conversationRows.Where(InScope).ToLookup(chat => chat.ContainerId);
        foreach (var group in groups.Where(group => !IsGroupPinned(group)))
        {
            var state = State(group.Id);
            groupEntries.Add(GroupEntry(group));
            if (!state.IsExpanded) continue;
            groupEntries.AddRange(childrenByGroup[group.Id]
                .Where(chat => !chat.IsArchived && chat.Kind != ConversationKind.Call)
                .OrderByDescending(chat => chat.UpdatedAt)
                .Select(chat => ConversationEntry(chat, true)));
        }

        // File-name search must not also require the source chat title to match.
        var sourceConversationIds = _conversationRows.Where(InScope).Select(chat => chat.Id).ToHashSet();
        var files = _currentMode == HavenMode.Chat
            ? _fileRows
                .Where(file => sourceConversationIds.Contains(file.ConversationId) && Matches(file.OriginalName))
                .Take(20)
                .Select(FileEntry)
                .ToArray()
            : [];

        var chats = conversations
            .Where(chat => chat.ContainerId is null && !chat.IsPinned && !IsUnread(chat))
            .Select(chat => ConversationEntry(chat, false))
            .ToArray();

        _scene.SetRows(pinned, unread, groupEntries, files, chats);
        RefreshTeamChatAvailability();
        _scene.SetStatus(conversations.Length == 0 && groups.Length == 0 && files.Length == 0
            ? $"No saved {ModeName(_currentMode)} chats or {GroupName(_currentMode, plural: true)} yet."
            : null);
    }

    private ChatSidebarEntry ConversationEntry(Conversation chat, bool indented) => new(
        ChatSidebarEntryKind.Conversation,
        chat.Id,
        chat.Title,
        _activeConversationId == chat.Id,
        IsUnread(chat),
        chat.IsPinned,
        false,
        indented);

    private ChatSidebarEntry FileEntry(MessageAttachment file) => new(
        ChatSidebarEntryKind.File,
        file.Id,
        file.OriginalName,
        _activeConversationId == file.ConversationId,
        false,
        false);

    private ChatSidebarEntry GroupEntry(ContainerDefinition group)
    {
        var state = State(group.Id);
        return new ChatSidebarEntry(
            ChatSidebarEntryKind.Group,
            group.Id,
            group.Name,
            _activeGroupId == group.Id,
            IsGroupUnread(group),
            state.IsPinned,
            state.IsExpanded);
    }

    private void OnSearchChanged(object? sender, string query)
    {
        if (StringComparer.Ordinal.Equals(_query, query)) return;
        _query = query;
        if (_publishedGeneration == _refreshGeneration) Render();
    }

    private void OnTeamChatRequested(object? sender, EventArgs e)
    {
        if (!CanOfferTeamChat)
        {
            if (!_disposed) _scene.SetStatus("Team Chat requires the current built-in Chat Space and authenticated Home.");
            return;
        }
        TeamChatRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void OnNewChatRequested(object? sender, EventArgs e)
    {
        try { await StartChatAsync(null); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException) { _scene.SetStatus(exception.Message); }
    }

    private void OnNewGroupRequested(object? sender, EventArgs e) => ShowCreateGroupPrompt();

    private async void OnFileRequested(object? sender, Guid attachmentId)
    {
        var file = _fileRows.FirstOrDefault(item => item.Id == attachmentId);
        if (file is null) return;
        var chat = _conversationRows.FirstOrDefault(item => item.Id == file.ConversationId);
        if (chat is null)
        {
            _scene.SetStatus("The chat that owns this file is no longer available.");
            return;
        }

        try
        {
            await OpenObservedConversationAsync(chat);
            await RefreshAsync();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _scene.SetStatus(exception.Message);
        }
    }

    private async void OnConversationActionRequested(object? sender, ChatSidebarConversationRequest request)
    {
        var chat = _conversationRows.FirstOrDefault(item => item.Id == request.ConversationId);
        if (chat is null) return;
        try
        {
            switch (request.Action)
            {
                case ChatSidebarConversationAction.Open:
                    await OpenObservedConversationAsync(chat);
                    await RefreshAsync();
                    break;
                case ChatSidebarConversationAction.Rename:
                    ShowRenameOrganisationPrompt(chat);
                    break;
                case ChatSidebarConversationAction.TogglePin:
                    await ToggleConversationPinAsync(chat);
                    break;
                case ChatSidebarConversationAction.ToggleRead:
                    await ToggleConversationReadAsync(chat);
                    break;
                case ChatSidebarConversationAction.Move:
                    ShowMoveChoices(chat);
                    break;
                case ChatSidebarConversationAction.MoveToSpace:
                    ShowSpaceChoices(chat);
                    break;
                case ChatSidebarConversationAction.Archive:
                    await ArchiveObservedConversationAsync(chat);
                    break;
                case ChatSidebarConversationAction.Delete:
                    ShowDeleteOrganisationPrompt(chat);
                    break;
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _scene.SetStatus(exception.Message);
        }
    }

    private async void OnGroupActionRequested(object? sender, ChatSidebarGroupRequest request)
    {
        var group = _groupRows.FirstOrDefault(item => item.Id == request.GroupId);
        if (group is null) return;
        var state = State(group.Id);
        try
        {
            switch (request.Action)
            {
                case ChatSidebarGroupAction.Open:
                    await _stateStore.MarkReadAsync(group.Id, DateTimeOffset.UtcNow, _lifetime.Token);
                    _activeGroupId = group.Id;
                    await _openGroup(group);
                    await RefreshAsync();
                    break;
                case ChatSidebarGroupAction.Toggle:
                case ChatSidebarGroupAction.ToggleExpand:
                    await _stateStore.SetExpandedAsync(group.Id, !state.IsExpanded, _lifetime.Token);
                    await RefreshAsync();
                    break;
                case ChatSidebarGroupAction.Rename:
                    _scene.ShowTextPrompt($"Rename {GroupName(_currentMode, false)}", group.Name, "Save", async name =>
                    {
                        await _containers.UpsertAsync(group with { Name = name, UpdatedAt = DateTimeOffset.UtcNow }, _lifetime.Token);
                        await RefreshAsync();
                    });
                    break;
                case ChatSidebarGroupAction.TogglePin:
                    await _stateStore.SetPinnedAsync(group.Id, !state.IsPinned, _lifetime.Token);
                    await RefreshAsync();
                    break;
                case ChatSidebarGroupAction.NewChat:
                    await StartChatAsync(group.Id);
                    break;
                case ChatSidebarGroupAction.Archive:
                    await ArchiveGroupAsync(group);
                    break;
                case ChatSidebarGroupAction.Delete:
                    _scene.ShowChoices("Delete group",
                    [
                        ($"Delete \"{group.Name}\" — its conversations stay in this Space", () => _ = DeleteGroupConfirmedAsync(group))
                    ]);
                    break;
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            _scene.SetStatus(exception.Message);
        }
    }

    private void ShowCreateGroupPrompt()
    {
        var groupName = GroupName(_currentMode, false);
        _scene.ShowTextPrompt($"New {groupName}", string.Empty, $"Create {groupName}", async name =>
        {
            var now = DateTimeOffset.UtcNow;
            var group = new ContainerDefinition(Guid.NewGuid(), _currentMode, name, null, string.Empty, string.Empty, now, now);
            if (_currentMode == HavenMode.Study) await _containers.CreateSubjectAsync(group, _lifetime.Token);
            else await _containers.UpsertAsync(group, _lifetime.Token);
            await _stateStore.SetExpandedAsync(group.Id, true, _lifetime.Token);
            await _openGroup(group);
            _activeGroupId = group.Id;
            await RefreshAsync();
        });
    }

    private void ShowMoveChoices(Conversation chat)
    {
        var choices = new List<(string Label, Action Action)>
        {
            ("No group", () => _ = MoveConversationAsync(chat, null))
        };
        choices.AddRange(_groupRows
            .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Name, (Action)(() => _ = MoveConversationAsync(chat, group.Id)))));
        _scene.ShowChoices($"Move to {GroupName(_currentMode, false)}", choices);
    }

    private void ShowSpaceChoices(Conversation chat)
    {
        var current = chat.SpaceId;
        var choices = new List<(string Label, Action Action)>
        {
            ("No Space", () => _ = MoveConversationToSpaceAsync(chat, null))
        };
        choices.AddRange(_spaceRows
            .OrderBy(space => space.Name, StringComparer.OrdinalIgnoreCase)
            .Where(space => space.Id != current)
            .Select(space => (space.Name, (Action)(() => _ = MoveConversationToSpaceAsync(chat, space.Id)))));
        _scene.ShowChoices("Move to Space", choices);
    }

    private async Task MoveConversationToSpaceAsync(Conversation chat, Guid? spaceId)
    {
        await _conversations.UpsertConversationAsync(chat with { SpaceId = spaceId, UpdatedAt = DateTimeOffset.UtcNow }, _lifetime.Token);
        await RefreshAsync();
    }

    private async Task StartChatAsync(Guid? groupId)
    {
        if (_disposed || _startingChat || (_currentMode == HavenMode.Chat && !_scopeReady)) return;
        _startingChat = true;
        _scene.SetNewChatBusy(true);
        try
        {
            if (groupId is Guid id) await _stateStore.SetExpandedAsync(id, true, _lifetime.Token);
            await _startChat(_currentMode, groupId);
            _activeGroupId = groupId;
            await RefreshAsync();
        }
        finally
        {
            _startingChat = false;
            if (!_disposed) _scene.SetNewChatBusy(false);
        }
    }

    private async Task ToggleConversationPinAsync(Conversation chat)
    {
        await _conversations.UpsertConversationAsync(chat with { IsPinned = !chat.IsPinned, UpdatedAt = DateTimeOffset.UtcNow }, _lifetime.Token);
        await RefreshAsync();
    }

    private async Task ToggleConversationReadAsync(Conversation chat)
    {
        if (IsUnread(chat)) await _stateStore.MarkReadAsync(chat.Id, DateTimeOffset.UtcNow, _lifetime.Token);
        else await _stateStore.MarkUnreadAsync(chat.Id, _lifetime.Token);
        await RefreshAsync();
    }

    private async Task MoveConversationAsync(Conversation chat, Guid? groupId)
    {
        await _conversations.UpsertConversationAsync(chat with { ContainerId = groupId, UpdatedAt = DateTimeOffset.UtcNow }, _lifetime.Token);
        await RefreshAsync();
    }

    private async Task DeleteGroupConfirmedAsync(ContainerDefinition group)
    {
        try { await DeleteGroupAsync(group); }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            if (!_disposed) _scene.SetStatus(exception.Message);
        }
    }

    private async Task ArchiveGroupAsync(ContainerDefinition group)
    {
        await _containers.UpsertAsync(group with { IsArchived = true, UpdatedAt = DateTimeOffset.UtcNow }, _lifetime.Token);
        await RefreshAsync();
    }

    private async Task DeleteGroupAsync(ContainerDefinition group)
    {
        await _containers.DeleteAndDetachConversationsAsync(group.Id, _lifetime.Token);
        if (_activeGroupId == group.Id) _activeGroupId = null;
        await RefreshAsync();
    }

    private NativeChatItemState State(Guid id) => _states.TryGetValue(id, out var state) ? state : NativeChatItemState.Empty;
    private bool IsUnread(Conversation chat) => _activeConversationId != chat.Id && State(chat.Id).IsUnread(chat.UpdatedAt);
    private bool IsGroupPinned(ContainerDefinition group) => State(group.Id).IsPinned;
    private bool IsGroupUnread(ContainerDefinition group) => _activeGroupId != group.Id && State(group.Id).IsUnread(GroupUpdatedAt(group));

    private DateTimeOffset GroupUpdatedAt(ContainerDefinition group)
    {
        return _groupUpdates.TryGetValue(group.Id, out var childUpdate) && childUpdate > group.UpdatedAt
            ? childUpdate : group.UpdatedAt;
    }

    private static string ModeName(HavenMode mode) => mode switch
    {
        HavenMode.Study => "Study",
        HavenMode.Tasks => "Tasks",
        _ => "Chat"
    };

    private static string GroupName(HavenMode mode, bool plural) => mode switch
    {
        HavenMode.Study => plural ? "Subjects" : "Subject",
        HavenMode.Tasks => plural ? "Task Groups" : "Task Group",
        _ => plural ? "Chat Groups" : "Chat Group"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scene.SearchChanged -= OnSearchChanged;
        _scene.NewChatRequested -= OnNewChatRequested;
        _scene.TeamChatRequested -= OnTeamChatRequested;
        _scene.NewGroupRequested -= OnNewGroupRequested;
        _scene.SpacePickerRequested -= OnSpacePickerRequested;
        _scene.ConversationActionRequested -= OnConversationActionRequested;
        _scene.GroupActionRequested -= OnGroupActionRequested;
        _scene.FileRequested -= OnFileRequested;
        _scene.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
        SceneHost.Root = null;
    }
}
