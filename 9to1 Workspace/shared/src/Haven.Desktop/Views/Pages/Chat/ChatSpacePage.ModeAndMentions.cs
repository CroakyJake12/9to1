using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Pure roster-scoped <c>@</c> mention parsing and autocomplete matching.
/// Never queries outside the active conversation's admitted roster.</summary>
internal static class ChatMentionHelper
{
    internal readonly record struct ActiveQuery(int AtIndex, string Query);

    internal static ActiveQuery? ExtractActiveQuery(string? draft)
    {
        if (string.IsNullOrEmpty(draft)) return null;
        var at = draft.LastIndexOf('@');
        if (at < 0) return null;
        if (at > 0 && !char.IsWhiteSpace(draft[at - 1])) return null;
        var query = draft[(at + 1)..];
        if (query.Any(ch => ch is '\r' or '\n')) return null;
        return new ActiveQuery(at, query);
    }

    internal static IReadOnlyList<CollaborativeParticipant> FilterRoster(
        CollaborativeConversation? roster, string query, bool swarmMode)
    {
        if (roster is null || roster.Participants.Count == 0) return [];
        var trimmed = query.Trim();
        var matches = roster.Participants.Where(participant =>
            trimmed.Length == 0 ||
            participant.DisplayName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            participant.Role.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        return swarmMode && !string.IsNullOrWhiteSpace(roster.LeaderParticipantId)
            ? matches
                .OrderByDescending(p => string.Equals(p.ParticipantId, roster.LeaderParticipantId, StringComparison.Ordinal))
                .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : matches.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string ReplaceActiveQuery(string draft, ActiveQuery active, string displayName)
    {
        var prefix = draft[..active.AtIndex];
        return $"{prefix}@{displayName} ";
    }

    private const string AmbiguousName = "Several members share that name. Use a unique assistant name before sending.";
    internal const string UnknownName = "Choose a roster member or remove the unmatched @mention.";

    // An invalid address must never look like an undirected message to a caller.
    internal static IReadOnlyList<string> ResolveDirectedMentions(string? draft, CollaborativeConversation roster)
    {
        var (ids, refusal) = ReadAddresses(draft, roster.Participants);
        return refusal is null ? ids : throw new InvalidOperationException(refusal);
    }

    internal static (IReadOnlyList<string> Ids, string? Refusal) ReadAddresses(
        string? draft, IReadOnlyList<CollaborativeParticipant> members)
    {
        if (string.IsNullOrEmpty(draft) || !draft.Contains('@')) return ([], null);
        var matched = new List<string>();
        for (var i = 0; i < draft.Length; i++)
        {
            if (draft[i] != '@' || (i > 0 && !char.IsWhiteSpace(draft[i - 1]))) continue;
            var remaining = draft.AsSpan(i + 1);
            if (remaining.IsWhiteSpace()) return ([], UnknownName);
            if (char.IsWhiteSpace(remaining[0])) continue; // e.g. "meet @ noon"

            CollaborativeParticipant? best = null;
            var ambiguous = false;
            foreach (var member in members)
            {
                var name = member.DisplayName;
                if (string.IsNullOrWhiteSpace(name) ||
                    !remaining.StartsWith(name.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                    ContinuesName(remaining[name.Length..])) continue;
                if (best is null || name.Length > best.DisplayName.Length)
                {
                    best = member;
                    ambiguous = false;
                }
                else if (name.Length == best.DisplayName.Length && member.ParticipantId != best.ParticipantId)
                    ambiguous = true;
            }
            if (best is null) return ([], UnknownName);
            if (ambiguous) return ([], AmbiguousName);
            if (!matched.Contains(best.ParticipantId, StringComparer.Ordinal))
                matched.Add(best.ParticipantId);
            i += best.DisplayName.Length;
        }
        return (matched, null);
    }

    private static bool ContinuesName(ReadOnlySpan<char> suffix) =>
        !suffix.IsEmpty && (char.IsLetterOrDigit(suffix[0]) || suffix[0] is '_' or '@' ||
            ((suffix[0] is '.' or '-') && suffix.Length > 1 && char.IsLetterOrDigit(suffix[1])));
}

public sealed partial class ChatSpacePage
{
    private sealed record RosterMemberItem(string Id, string DisplayName, string Role, string Model);
    private sealed record EligibleChoiceItem(string Id, string DisplayName, string Role, bool IsSelected, bool IsLead, bool ShowSetLead);
    private sealed record MentionSuggestionItem(string Id, string DisplayName, string Handle, string Badge)
    {
        internal ToolChoice? Choice { get; init; }
    }

    private ChatConversationMode _mode = ChatConversationMode.Team;
    private ChatConversationMode? _persistedMode;
    private ChatCoordinationSnapshot? _coordination;
    private AssistantCatalogueObservation? _catalogue;
    private bool _modeChosenByUser;
    private bool _rosterOpen;
    private bool _autoOpenRosterOnLoad;
    private bool _advancedEditorOpen;
    private bool _compactModeWidth = true;
    private bool _stackedModeWidth = true;
    private bool _savingCoordination;
    private Guid? _rosterConversationId;
    private Guid? _rosterBranchId;
    private CollaborativeConversation? _activeRoster;
    private IReadOnlyList<RosterMemberItem> _rosterMembers = [];
    private RosterMemberItem? _leaderMember;
    private IReadOnlyList<EligibleChoiceItem> _eligibleChoices = [];
    private HashSet<EligibleChoiceItem> _choiceRefs = new();
    private readonly List<string> _draftParticipantIds = [];
    private string? _draftLeaderId;
    private bool _draftDirty;
    private IReadOnlyList<MentionSuggestionItem> _mentionSuggestions = [];
    private HashSet<RosterMemberItem> _memberRefs = new(ReferenceEqualityComparer.Instance);
    private HashSet<MentionSuggestionItem> _mentionRefs = new();
    private int _selectedMentionIndex;
    private string? _dismissedMentionDraft;
    private string? _modeNotice;
    private string? _catalogueNotice;
    internal delegate Task<ChatCoordinationSnapshot> HostedInitialCoordinationRunner(
        Func<Func<CancellationToken, Task>, Task<ChatCoordinationSnapshot>> saveWithAdmit,
        CancellationToken token);

    private long _rosterLoadVersion;
    private Func<Guid?, ValueTask>? _hostedSingleModelReturn;
    private HostedInitialCoordinationRunner? _hostedInitialCoordination;

    private bool IsModeAlignedWithSavedRoster =>
        _mode == ChatConversationMode.SingleModel ||
        (_coordination is { IsSingleModel: false, Roster: not null } &&
         _activeRoster is { Participants.Count: > 0 } &&
         _persistedMode == _mode);

    private bool CanSaveDraftSelection
    {
        get
        {
            if (_savingCoordination || _controller.State.Composer.IsSending || _controller.State.IsSafetyLocked ||
                _controller.State.IsLoading)
                return false;
            if (_catalogue is null || (_coordination is null && _controller.State.Conversation is not null))
                return false;
            if (_mode == ChatConversationMode.SingleModel) return false;
            if (!_draftDirty && IsModeAlignedWithSavedRoster) return false;
            if (_draftParticipantIds.Count == 0) return false;
            var eligible = EligibleAssistantIds();
            if (_draftParticipantIds.Any(id => !eligible.Contains(id))) return false;
            if (_mode == ChatConversationMode.Swarm)
                return !string.IsNullOrWhiteSpace(_draftLeaderId) &&
                       _draftParticipantIds.Contains(_draftLeaderId, StringComparer.Ordinal) &&
                       eligible.Contains(_draftLeaderId);
            return true;
        }
    }

    private HashSet<string> EligibleAssistantIds() => EligibleAssistantIds(_catalogue);

    private static HashSet<string> EligibleAssistantIds(AssistantCatalogueObservation? catalogue) =>
        catalogue is null
            ? new(StringComparer.Ordinal)
            : ChatSpaceCollaborativeRoster.Eligible(catalogue)
                .Select(ChatSpaceCollaborativeRoster.ParticipantKey)
                .ToHashSet(StringComparer.Ordinal);

    /// <summary>Allows the owning Spaces host to return to canonical ordinary Chat
    /// when the user selects Single Model in the top-middle switcher.</summary>
    internal void BindHostedSingleModelReturn(Func<Guid?, ValueTask> onReturnToSingleModel) =>
        _hostedSingleModelReturn = onReturnToSingleModel ?? throw new ArgumentNullException(nameof(onReturnToSingleModel));

    /// <summary>Allows the owning Spaces host to run initial 0-message conversation
    /// creation under its own navigation in-flight ownership and exact route epoch.</summary>
    internal void BindHostedInitialCoordination(HostedInitialCoordinationRunner runInitial) =>
        _hostedInitialCoordination = runInitial ?? throw new ArgumentNullException(nameof(runInitial));

    internal void ApplyHostedInitialMode(ChatConversationMode? initialMode)
    {
        if (initialMode is not { } mode || mode == ChatConversationMode.SingleModel) return;
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring) return;
            SyncModeAndRosterState(_controller.State);
            _mode = mode;
            _modeChosenByUser = true;
            _modeNotice = null;
            if (!IsModeAlignedWithSavedRoster) _rosterOpen = true;
            RebuildPresentationFromCoordination();
            if (_rosterConversationId is not null)
                _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
            else
                _ = RefreshCatalogueForEmptyChatAsync();
        });
    }

    private void InitializeModeExtensions()
    {
        _bindings.BindHostExtensions(TryGetModeExtensionValue, TryGetModeExtensionItemValue, IsModeExtensionAvailable);
        _composerView.AddHandler(InputElement.KeyDownEvent, OnMentionKeyDown, RoutingStrategies.Tunnel);
        if (_teamEditor is not null)
        {
            _teamEditor.TeamSaved += OnTeamRosterSaved;
            _teamEditor.TeamCoordinationSaved += OnTeamCoordinationSaved;
            _teamEditor.TeamDeleted += OnTeamRosterDeleted;
        }
    }

    private void OnTeamCoordinationSaved(object? sender, ChatCoordinationSnapshot snapshot)
    {
        if (snapshot.Conversation.Id != _rosterConversationId) return;
        _modeChosenByUser = false;
        _draftDirty = false;
        _modeNotice = null;
        ApplyCoordinationSnapshot(snapshot, _catalogue);
        _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
    }

    private void OnTeamRosterSaved(object? sender, AssistantTeam saved)
    {
        if (saved.ConversationId is { } boundId && boundId != _rosterConversationId) return;
        _modeChosenByUser = false;
        _draftDirty = false;
        _modeNotice = null;
        _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
    }

    private void OnTeamRosterDeleted(object? sender, Guid teamId)
    {
        _modeChosenByUser = false;
        _draftDirty = false;
        _modeNotice = null;
        _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
    }

    private void UpdateModeHeaderWidth(double width)
    {
        var logical = width <= 0 ? 0 : width / Math.Max(0.5, _transcriptView.InterfaceScale);
        var compact = logical <= 0 || logical < 1080;
        var stacked = logical <= 0 || logical < 760;
        if (_compactModeWidth == compact && _stackedModeWidth == stacked) return;
        _compactModeWidth = compact;
        _stackedModeWidth = stacked;
        _bindings.Refresh();
    }

    private void SyncModeAndRosterState(ChatSpaceViewState state)
    {
        var conversationId = state.Conversation?.Id;
        var branchId = state.Conversation?.CurrentBranchId;
        if (conversationId != _rosterConversationId || branchId != _rosterBranchId)
        {
            if (_savingCoordination && _rosterConversationId is null && conversationId is not null)
            {
                // SaveInitialCoordinationAsync is minting and binding this exact conversation;
                // retain the user's chosen mode and draft selection until it completes or fails.
                _rosterConversationId = conversationId;
                _rosterBranchId = branchId;
                UpdateMentionSuggestions(state.Composer.Draft);
                return;
            }
            _rosterConversationId = conversationId;
            _rosterBranchId = branchId;
            _modeChosenByUser = false;
            _autoOpenRosterOnLoad = true;
            _draftDirty = false;
            _advancedEditorOpen = false;
            _teamEditor?.SetConversationId(conversationId);
            _coordination = null;
            _persistedMode = null;
            _activeRoster = null;
            _leaderMember = null;
            _rosterMembers = [];
            _memberRefs = new(ReferenceEqualityComparer.Instance);
            _draftParticipantIds.Clear();
            _draftLeaderId = null;
            _modeNotice = null;
            _dismissedMentionDraft = null;
            RebuildEligibleChoices();
            if (conversationId is not null)
                _ = RefreshCoordinationAsync(conversationId, branchId);
            else if (_mode != ChatConversationMode.SingleModel && _catalogue is null)
                _ = RefreshCatalogueForEmptyChatAsync();
        }
        UpdateMentionSuggestions(state.Composer.Draft);
    }

    private async Task RefreshCatalogueForEmptyChatAsync()
    {
        var version = Interlocked.Increment(ref _rosterLoadVersion);
        AssistantCatalogueObservation? catalogue = null;
        string? notice = null;
        try
        {
            if (_catalogueReader is not null)
                catalogue = await _catalogueReader(CancellationToken.None).ConfigureAwait(false);
            else
                notice = "The canonical Assistants catalogue is unavailable.";
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            notice = error.Message;
        }
        if (Interlocked.Read(ref _rosterLoadVersion) != version) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring || Interlocked.Read(ref _rosterLoadVersion) != version) return;
            if (_rosterConversationId is not null) return;
            if (catalogue is not null)
            {
                _catalogue = catalogue;
                _catalogueNotice = null;
            }
            else
            {
                _catalogueNotice = notice;
            }
            RebuildEligibleChoices();
            _bindings.Refresh();
        });
    }

    private async Task RefreshCoordinationAsync(Guid? conversationId, Guid? branchId)
    {
        var version = Interlocked.Increment(ref _rosterLoadVersion);
        if (conversationId is not { } id || branchId is not { } branch || branch == Guid.Empty)
            return;
        ChatCoordinationSnapshot? snapshot = null;
        AssistantCatalogueObservation? catalogue = null;
        string? notice = null;
        try
        {
            if (_catalogueReader is not null)
            {
                catalogue = await _catalogueReader(CancellationToken.None).ConfigureAwait(false);
                snapshot = await _controller.ReadCoordinationAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else if (_collaborativeRoster is not null)
            {
                var legacy = await _collaborativeRoster(id, CancellationToken.None).ConfigureAwait(false);
                if (Interlocked.Read(ref _rosterLoadVersion) != version) return;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_work.IsRetiring || Interlocked.Read(ref _rosterLoadVersion) != version) return;
                    if (_rosterConversationId != id || _rosterBranchId != branch) return;
                    ApplyLegacyRoster(legacy);
                });
                return;
            }
            else
            {
                notice = "Shared roster storage is unavailable on this host.";
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            notice = error.Message;
        }
        if (Interlocked.Read(ref _rosterLoadVersion) != version) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring || Interlocked.Read(ref _rosterLoadVersion) != version) return;
            if (_rosterConversationId != id || _rosterBranchId != branch) return;
            if (catalogue is not null) _catalogue = catalogue;
            if (snapshot is not null && snapshot.Conversation.Id == id && snapshot.BranchId == branch)
            {
                _catalogueNotice = null;
                ApplyCoordinationSnapshot(snapshot, _catalogue);
            }
            else
            {
                _catalogueNotice = notice;
                RebuildEligibleChoices();
                _bindings.Refresh();
            }
        });
    }

    private void ApplyCoordinationSnapshot(ChatCoordinationSnapshot snapshot, AssistantCatalogueObservation? catalogue)
    {
        _coordination = snapshot;
        _catalogue = catalogue;
        if (!_draftDirty)
        {
            _draftParticipantIds.Clear();
            if (snapshot.Roster is { } saved)
            {
                _draftParticipantIds.AddRange(saved.ParticipantIds);
                _draftLeaderId = saved.LeaderParticipantId;
            }
            else
            {
                _draftLeaderId = null;
            }
        }
        var savedMode = snapshot.IsSingleModel || snapshot.Roster is null
            ? (ChatConversationMode?)null
            : snapshot.Roster.CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader &&
              !string.IsNullOrWhiteSpace(snapshot.Roster.LeaderParticipantId)
                ? ChatConversationMode.Swarm
                : ChatConversationMode.Team;
        _persistedMode = savedMode;
        if (!_modeChosenByUser && savedMode is { } persisted)
            _mode = persisted;
        RebuildPresentationFromCoordination();
        if (_autoOpenRosterOnLoad)
        {
            _autoOpenRosterOnLoad = false;
            if (_mode != ChatConversationMode.SingleModel && (_activeRoster is null || !IsModeAlignedWithSavedRoster))
            {
                _rosterOpen = true;
                _bindings.Refresh();
            }
        }
    }

    private void ApplyLegacyRoster(CollaborativeConversation? roster)
    {
        _activeRoster = roster;
        if (roster is null)
        {
            _persistedMode = null;
            _leaderMember = null;
            _rosterMembers = [];
            _memberRefs = new(ReferenceEqualityComparer.Instance);
        }
        else
        {
            var savedMode = roster.CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader &&
                            !string.IsNullOrWhiteSpace(roster.LeaderParticipantId)
                ? ChatConversationMode.Swarm
                : ChatConversationMode.Team;
            _persistedMode = savedMode;
            if (!_modeChosenByUser)
                _mode = savedMode;
            ApplyActiveMembers(roster);
        }
        if (_autoOpenRosterOnLoad)
        {
            _autoOpenRosterOnLoad = false;
            if (_mode != ChatConversationMode.SingleModel && (_activeRoster is null || !IsModeAlignedWithSavedRoster))
                _rosterOpen = true;
        }
        UpdateMentionSuggestions(_controller.State.Composer.Draft);
        _bindings.Refresh();
    }

    private void RebuildPresentationFromCoordination()
    {
        CollaborativeConversation? built = null;
        string? fault = null;
        if (_coordination is { IsSingleModel: false, Roster: { } team } snapshot && _catalogue is not null)
        {
            try
            {
                built = ChatSpaceCollaborativeRoster.Build(snapshot.Conversation.Id, _catalogue, team);
                if (built is null)
                    fault = "No eligible enabled Assistants remain in this conversation's saved roster.";
            }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                fault = error.Message;
            }
        }
        _activeRoster = built;
        if (built is null)
        {
            _leaderMember = null;
            _rosterMembers = [];
            _memberRefs = new(ReferenceEqualityComparer.Instance);
            if (fault is not null && string.IsNullOrWhiteSpace(_modeNotice))
                _modeNotice = fault;
        }
        else
        {
            ApplyActiveMembers(built);
        }
        RebuildEligibleChoices();
        UpdateMentionSuggestions(_controller.State.Composer.Draft);
        _bindings.Refresh();
    }

    private void ApplyActiveMembers(CollaborativeConversation roster)
    {
        var leaderId = _mode == ChatConversationMode.Swarm ? roster.LeaderParticipantId : null;
        _leaderMember = leaderId is null
            ? null
            : roster.Participants
                .Where(p => string.Equals(p.ParticipantId, leaderId, StringComparison.Ordinal))
                .Select(MapMember)
                .FirstOrDefault();
        _rosterMembers = roster.Participants
            .Where(p => leaderId is null || !string.Equals(p.ParticipantId, leaderId, StringComparison.Ordinal))
            .Select(MapMember)
            .ToArray();
        _memberRefs = new(_rosterMembers, ReferenceEqualityComparer.Instance);
    }

    private void RebuildEligibleChoices()
    {
        var showSetLead = _mode == ChatConversationMode.Swarm;
        var next = _catalogue is null
            ? []
            : ChatSpaceCollaborativeRoster.Eligible(_catalogue)
                .Select(d =>
                {
                    var id = ChatSpaceCollaborativeRoster.ParticipantKey(d);
                    var name = ChatSpaceCollaborativeRoster.DisplayName(d);
                    var role = d.Configuration.Role?.Trim() ?? string.Empty;
                    return new EligibleChoiceItem(
                        id,
                        name,
                        role,
                        _draftParticipantIds.Contains(id, StringComparer.Ordinal),
                        showSetLead && string.Equals(_draftLeaderId, id, StringComparison.Ordinal),
                        showSetLead);
                })
                .OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        if (_eligibleChoices.SequenceEqual(next)) return;
        _eligibleChoices = next;
        _choiceRefs = new(next);
    }

    private void ToggleDraftParticipant(string participantId)
    {
        if (!EligibleAssistantIds().Contains(participantId)) return;
        _draftDirty = true;
        _modeNotice = null;
        var index = _draftParticipantIds.FindIndex(id => string.Equals(id, participantId, StringComparison.Ordinal));
        if (index >= 0)
        {
            _draftParticipantIds.RemoveAt(index);
            if (string.Equals(_draftLeaderId, participantId, StringComparison.Ordinal))
                _draftLeaderId = null;
        }
        else
        {
            _draftParticipantIds.Add(participantId);
        }
        RebuildEligibleChoices();
        _bindings.Refresh();
    }

    private void SelectDraftLeader(string leaderId)
    {
        if (!EligibleAssistantIds().Contains(leaderId)) return;
        _draftDirty = true;
        _modeNotice = null;
        if (!_draftParticipantIds.Contains(leaderId, StringComparer.Ordinal))
            _draftParticipantIds.Add(leaderId);
        _draftLeaderId = leaderId;
        RebuildEligibleChoices();
        _bindings.Refresh();
    }

    private async Task SaveDraftCoordinationAsync(CancellationToken token)
    {
        if (_savingCoordination || _catalogueReader is null) return;
        var mode = _mode;
        if (mode == ChatConversationMode.SingleModel) return;
        if (_draftParticipantIds.Count == 0)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _modeNotice = "Choose at least one enabled Assistant before saving.";
                _bindings.Refresh();
            });
            return;
        }
        if (mode == ChatConversationMode.Swarm && string.IsNullOrWhiteSpace(_draftLeaderId))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _modeNotice = "Choose an eligible lead coordinator for Swarm mode before saving.";
                _bindings.Refresh();
            });
            return;
        }
        var selectedIds = _draftParticipantIds.Distinct(StringComparer.Ordinal).ToArray();
        var selectedLeader = mode == ChatConversationMode.Swarm ? _draftLeaderId : null;
        var creatingNew = _controller.State.Conversation is null;
        _savingCoordination = true;
        await Dispatcher.UIThread.InvokeAsync(() => { _modeNotice = null; _bindings.Refresh(); });
        AssistantCatalogueObservation? catalogue = null;
        try
        {
            catalogue = await _catalogueReader(token).ConfigureAwait(false);
            var eligible = EligibleAssistantIds(catalogue);
            if (selectedIds.Any(id => !eligible.Contains(id)) ||
                (mode == ChatConversationMode.Swarm && (string.IsNullOrWhiteSpace(selectedLeader) || !eligible.Contains(selectedLeader))))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_work.IsRetiring) return;
                    _catalogue = catalogue;
                    _catalogueNotice = null;
                    _modeNotice = "One or more selected Assistants are no longer eligible. Refresh your selection before saving.";
                    _rosterOpen = true;
                    RebuildEligibleChoices();
                    _bindings.Refresh();
                });
                return;
            }
            ChatCoordinationSnapshot saved;
            if (creatingNew)
            {
                var initialName = mode == ChatConversationMode.Swarm ? "Swarm roster" : "Team roster";
                var unbound = AssistantTeam.Create(
                    initialName,
                    selectedIds,
                    conversationId: null,
                    coordinationMode: mode == ChatConversationMode.Swarm
                        ? CollaborativeCoordinationMode.DesignatedLeader
                        : CollaborativeCoordinationMode.Automatic,
                    leaderParticipantId: selectedLeader,
                    assistantAssistantVisibility: AssistantAssistantChatVisibility.Relevant,
                    maximumRounds: 8);
                var expectedNav = _controller.ObserveNavigation();
                Task<ChatCoordinationSnapshot> RunInitial(Func<CancellationToken, Task>? admit) =>
                    _controller.SaveInitialCoordinationAsync(unbound, expectedNav, admit, token);
                saved = _hostedInitialCoordination is { } runHosted
                    ? await runHosted(RunInitial, token).ConfigureAwait(false)
                    : await RunInitial(null).ConfigureAwait(false);
            }
            else
            {
                var expected = _coordination ?? await _controller.ReadCoordinationAsync(token).ConfigureAwait(false);
                var existing = expected.Roster;
                var name = existing?.Name;
                if (string.IsNullOrWhiteSpace(name))
                    name = mode == ChatConversationMode.Swarm ? "Swarm roster" : "Team roster";
                var desired = AssistantTeam.Create(
                    name,
                    selectedIds,
                    conversationId: expected.Conversation.Id,
                    coordinationMode: mode == ChatConversationMode.Swarm
                        ? CollaborativeCoordinationMode.DesignatedLeader
                        : CollaborativeCoordinationMode.Automatic,
                    leaderParticipantId: selectedLeader,
                    assistantAssistantVisibility: existing?.AssistantAssistantVisibility ?? AssistantAssistantChatVisibility.Relevant,
                    maximumRounds: existing?.MaximumRounds ?? 8,
                    teamId: existing?.TeamId) with
                {
                    Revision = existing?.Revision ?? 0,
                    CreatedAt = existing?.CreatedAt ?? default
                };
                saved = await _controller.SaveCoordinationAsync(expected, desired, token).ConfigureAwait(false);
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_work.IsRetiring) return;
                _rosterConversationId = saved.Conversation.Id;
                _rosterBranchId = saved.BranchId;
                _modeChosenByUser = false;
                _draftDirty = false;
                _modeNotice = null;
                _rosterOpen = false;
                ApplyCoordinationSnapshot(saved, catalogue);
            });
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_work.IsRetiring) return;
                if (catalogue is not null) _catalogue = catalogue;
                _modeNotice = error.Message;
                _rosterOpen = true;
                RebuildEligibleChoices();
                _bindings.Refresh();
            });
            if (_rosterConversationId is not null)
                _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
            else if (catalogue is null)
                _ = RefreshCatalogueForEmptyChatAsync();
        }
        finally
        {
            _savingCoordination = false;
            await Dispatcher.UIThread.InvokeAsync(() => { if (!_work.IsRetiring) _bindings.Refresh(); });
        }
    }

    private static RosterMemberItem MapMember(CollaborativeParticipant participant) =>
        new(participant.ParticipantId,
            string.IsNullOrWhiteSpace(participant.DisplayName) ? "Assistant" : participant.DisplayName.Trim(),
            participant.Role?.Trim() ?? string.Empty,
            participant.ModelId?.Trim() ?? string.Empty);

    private void UpdateMentionSuggestions(string? draft)
    {
        // Expire a dismissal on a real edit, not a delayed projection of older text.
        if (draft != _controller.State.Composer.Draft) return;
        if (draft != _dismissedMentionDraft) _dismissedMentionDraft = null;
        if (_mode == ChatConversationMode.SingleModel || _activeRoster is null ||
            string.Equals(draft, _dismissedMentionDraft, StringComparison.Ordinal))
        {
            ClearMentionSuggestions();
            return;
        }
        var active = ChatMentionHelper.ExtractActiveQuery(draft);
        if (active is null)
        {
            ClearMentionSuggestions();
            return;
        }
        var matches = ChatMentionHelper.FilterRoster(_activeRoster, active.Value.Query, _mode == ChatConversationMode.Swarm);
        var next = matches.Select(p => new MentionSuggestionItem(
            p.ParticipantId,
            p.DisplayName,
            "@" + p.DisplayName,
            _mode == ChatConversationMode.Swarm &&
            string.Equals(p.ParticipantId, _activeRoster.LeaderParticipantId, StringComparison.Ordinal)
                ? "Lead"
                : p.Role)).Concat(MatchingTools(draft ?? "")).ToArray();
        if (_mentionSuggestions.SequenceEqual(next))
            return;
        _mentionSuggestions = next;
        _mentionRefs = new(next);
        if (_selectedMentionIndex >= next.Length) _selectedMentionIndex = 0;
    }

    private void ClearMentionSuggestions()
    {
        if (_mentionSuggestions.Count == 0 && _mentionRefs.Count == 0)
            return;
        _mentionSuggestions = [];
        _mentionRefs = new();
        _selectedMentionIndex = 0;
    }

    private bool IsComposerInputEvent(object? source)
    {
        for (var node = source as Visual; node is not null; node = node.GetVisualParent())
        {
            if (node is TextBox box && AutomationProperties.GetAutomationId(box) == "composer-input")
                return true;
            if (ReferenceEquals(node, _composerView))
                return false;
        }
        return false;
    }

    private bool CanApplyMentionCompletion(string participantId)
    {
        var draft = _controller.State.Composer.Draft;
        var active = ChatMentionHelper.ExtractActiveQuery(draft);
        var match = _mentionSuggestions.FirstOrDefault(item => string.Equals(item.Id, participantId, StringComparison.Ordinal));
        if (active is null || match is null) return false;
        if (match.Choice is { } tool) return ReferenceEquals(tool.Draft, _controller.State.Composer);
        var updated = ChatMentionHelper.ReplaceActiveQuery(draft, active.Value, match.DisplayName);
        return !string.Equals(draft, updated, StringComparison.Ordinal);
    }

    private void OnMentionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _mentionSuggestions.Count == 0 || e.KeyModifiers != KeyModifiers.None ||
            !IsComposerInputEvent(e.Source))
            return;
        switch (e.Key)
        {
            case Key.Down:
                _selectedMentionIndex = (_selectedMentionIndex + 1) % _mentionSuggestions.Count;
                _bindings.Refresh();
                e.Handled = true;
                break;
            case Key.Up:
                _selectedMentionIndex = (_selectedMentionIndex - 1 + _mentionSuggestions.Count) % _mentionSuggestions.Count;
                _bindings.Refresh();
                e.Handled = true;
                break;
            case Key.Escape:
                _dismissedMentionDraft = _controller.State.Composer.Draft;
                ClearMentionSuggestions();
                _bindings.Refresh();
                e.Handled = true;
                break;
            case Key.Tab or Key.Enter:
                var selectedId = _mentionSuggestions[_selectedMentionIndex].Id;
                if (!CanApplyMentionCompletion(selectedId)) return;
                InsertMention(selectedId);
                e.Handled = true;
                break;
        }
    }

    private void InsertMention(string participantId)
    {
        var draft = _controller.State.Composer.Draft;
        var active = ChatMentionHelper.ExtractActiveQuery(draft);
        var match = _mentionSuggestions.FirstOrDefault(item => string.Equals(item.Id, participantId, StringComparison.Ordinal));
        if (active is null || match is null) return;
        if (match.Choice is { } tool)
        {
            // Tool mentions consume only their exact token. They are never
            // interpreted as addresses or sent to a roster participant.
            if (!ReferenceEquals(tool.Draft, _controller.State.Composer)) return;
            _dismissedMentionDraft = tool.Text;
            ClearMentionSuggestions();
            _ = DispatchAsync("chat.attach", tool);
            return;
        }
        // A completion writes text only. It cannot disambiguate two identical names.
        var (ids, refusal) = ChatMentionHelper.ReadAddresses("@" + match.DisplayName, _activeRoster?.Participants ?? []);
        if (refusal is not null || ids.Count != 1 || ids[0] != participantId)
        {
            _dismissedMentionDraft = draft;
            ClearMentionSuggestions();
            _bindings.Refresh();
            _bindings.ExplainSendRefusal(refusal ?? ChatMentionHelper.UnknownName);
            return;
        }
        var updated = ChatMentionHelper.ReplaceActiveQuery(draft, active.Value, match.DisplayName);
        long generation;
        lock (_gate) generation = _generation;
        var navigation = _controller.ObserveNavigation();
        var roster = _activeRoster;
        var coordination = _coordination;
        var mode = _mode;
        var rosterVersion = Interlocked.Read(ref _rosterLoadVersion);
        var owner = TopLevel.GetTopLevel(this);
        var previousFocus = owner?.FocusManager?.GetFocusedElement() as Visual;
        var ownedFocus = previousFocus is not null && this.IsVisualAncestorOf(previousFocus);

        _dismissedMentionDraft = updated;
        ClearMentionSuggestions();
        _controller.UpdateDraft(updated);
        var completed = _controller.State.Composer;
        _bindings.Refresh();

        // The suggestion may be removed during layout. Restore only this
        // completion, never focus a newer draft or a replacement tab.
        if (!ownedFocus || owner is null || roster is null || navigation.ConversationId is null ||
            navigation.BranchId is null || completed.Draft != updated) return;
        var input = _composerView.Input;
        bool Current() => IsCurrent(generation) && HostedMutationAvailable() &&
            navigation == _controller.ObserveNavigation() && ReferenceEquals(roster, _activeRoster) &&
            ReferenceEquals(coordination, _coordination) && mode == _mode &&
            rosterVersion == Interlocked.Read(ref _rosterLoadVersion) && !_savingCoordination &&
            ReferenceEquals(completed, _controller.State.Composer) && input.Text == updated &&
            owner is not Window { IsActive: false } && ReferenceEquals(owner, TopLevel.GetTopLevel(this)) &&
            ReferenceEquals(owner, TopLevel.GetTopLevel(_composerView)) &&
            _composerView.IsEffectivelyVisible && _composerView.IsEffectivelyEnabled;
        Dispatcher.UIThread.Post(() =>
        {
            if (!Current()) return;
            var focused = owner.FocusManager?.GetFocusedElement();
            if (!input.IsFocused && focused is not null && !ReferenceEquals(focused, previousFocus)) return;
            if (!input.IsFocused) input.Focus();
            if (Current() && input.IsFocused) input.PlaceCaretAtEnd();
        }, DispatcherPriority.Input);
    }

    private async Task ApplyConversationModeAsync(string modeKey, CancellationToken token)
    {
        var target = modeKey switch
        {
            "single" => ChatConversationMode.SingleModel,
            "team" => ChatConversationMode.Team,
            "swarm" => ChatConversationMode.Swarm,
            _ => _mode
        };
        if (_controller.State.Composer.IsSending)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _modeNotice = "Wait for the active response to settle before switching modes.";
                _bindings.Refresh();
            });
            return;
        }
        if (target == ChatConversationMode.SingleModel)
        {
            if (_catalogueReader is not null && _coordination is { IsSingleModel: false } current)
            {
                try
                {
                    var saved = await _controller.SaveCoordinationAsync(current, null, token).ConfigureAwait(false);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_work.IsRetiring) return;
                        _modeNotice = null;
                        _draftDirty = false;
                        _coordination = saved;
                        _persistedMode = saved.IsSingleModel || saved.Roster is null
                            ? null
                            : saved.Roster.CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader
                                ? ChatConversationMode.Swarm
                                : ChatConversationMode.Team;
                        _bindings.Refresh();
                    });
                }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_work.IsRetiring) return;
                        _modeNotice = error.Message;
                        _rosterOpen = true;
                        _bindings.Refresh();
                    });
                    _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
                    return;
                }
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_work.IsRetiring) return;
                if (_hostedSingleModelReturn is { } returnToSingle)
                {
                    // Keep _mode aligned with the still-mounted Team/Swarm page until the hosted
                    // return succeeds, and wait for this exact retained chat.set-mode loader
                    // pipeline to settle before Spaces calls DemandHostedActionsSettledAsync.
                    _bindings.Refresh();
                    var conversationId = _controller.State.Conversation?.Id;
                    var show = _hostedOriginalShow;
                    var settlement = show is { IsCompletedSuccessfully: true } &&
                                     show.Result.State == CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready
                        ? _host.CaptureOriginalActionSettlement(show)
                        : null;
                    _ = ReturnAfterActionSettledAsync(settlement, returnToSingle, conversationId);
                    return;
                }
                _mode = ChatConversationMode.SingleModel;
                _modeChosenByUser = true;
                _rosterOpen = false;
                _advancedEditorOpen = false;
                ClearMentionSuggestions();
                if (_coordination?.Roster is not null)
                    _modeNotice = "Single Model selected. Existing history, draft, and saved roster are preserved.";
                _bindings.Refresh();
            });
            return;
        }

        // Switching to Team or Swarm: commit immediately only when the bound saved roster
        // already satisfies the target mode's exact invariants; otherwise stay fail-closed.
        if (_catalogueReader is not null && _coordination is { Roster: { ParticipantIds.Count: > 0 } existing } snapshot &&
            _catalogue is not null)
        {
            var eligible = EligibleAssistantIds();
            var participantsValid = existing.ParticipantIds.All(eligible.Contains);
            var canAutoCommitTeam = target == ChatConversationMode.Team && participantsValid;
            var canAutoCommitSwarm = target == ChatConversationMode.Swarm &&
                                     participantsValid &&
                                     !string.IsNullOrWhiteSpace(existing.LeaderParticipantId) &&
                                     existing.ParticipantIds.Contains(existing.LeaderParticipantId, StringComparer.Ordinal);
            if (!_draftDirty && (canAutoCommitTeam || canAutoCommitSwarm))
            {
                var updated = existing with
                {
                    CoordinationMode = target == ChatConversationMode.Swarm
                        ? CollaborativeCoordinationMode.DesignatedLeader
                        : CollaborativeCoordinationMode.Automatic,
                    LeaderParticipantId = target == ChatConversationMode.Swarm ? existing.LeaderParticipantId : null
                };
                try
                {
                    var saved = await _controller.SaveCoordinationAsync(snapshot, updated, token).ConfigureAwait(false);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_work.IsRetiring) return;
                        _mode = target;
                        _modeChosenByUser = true;
                        _draftDirty = false;
                        _modeNotice = null;
                        ApplyCoordinationSnapshot(saved, _catalogue);
                    });
                    return;
                }
                catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_work.IsRetiring) return;
                        _modeNotice = error.Message;
                        _rosterOpen = true;
                        _bindings.Refresh();
                    });
                    _ = RefreshCoordinationAsync(_rosterConversationId, _rosterBranchId);
                    return;
                }
            }
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring) return;
            _mode = target;
            _modeChosenByUser = true;
            _modeNotice = null;
            _rosterOpen = true;
            RebuildPresentationFromCoordination();
            if (_rosterConversationId is null && _catalogue is null)
                _ = RefreshCatalogueForEmptyChatAsync();
        });
    }

    private async Task ReturnAfterActionSettledAsync(
        Task? settlement, Func<Guid?, ValueTask> returnToSingle, Guid? conversationId)
    {
        if (settlement is not null)
        {
            var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = settlement.ContinueWith(_ => settled.TrySetResult(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await settled.Task.ConfigureAwait(false);
            // Never launch Single Model handoff over a faulted or cancelled action;
            // the original fault remains preserved on settlement and CuiSceneHost.
            if (!settlement.IsCompletedSuccessfully) return;
        }
        await Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            if (_work.IsRetiring || !HostedMutationAvailable()) return;
            await returnToSingle(conversationId);
        }).GetTask().Unwrap().ConfigureAwait(false);
    }

    private sealed record DeliveryTargets(IReadOnlyList<string>? Directed, bool ToAll,
        string Label, string AccessibleName, string? Refusal = null)
    {
        public static DeliveryTargets Blocked(string reason) => new(null, false, "Check recipient", reason, reason);
    }

    private DeliveryTargets ResolveCollaborativeTargets(ChatSpaceViewState state, object? explicitParameter)
    {
        const string saveRoster = "Choose and save the roster before sending.";
        if (_draftDirty || !IsModeAlignedWithSavedRoster ||
            _coordination is not { IsSingleModel: false, Roster: not null } shown ||
            shown.Conversation.Id != state.Conversation?.Id || shown.BranchId != state.Conversation?.CurrentBranchId ||
            _activeRoster is not { } roster)
            return DeliveryTargets.Blocked(saveRoster);
        try { shown.DemandRoster(roster); }
        catch (InvalidOperationException) { return DeliveryTargets.Blocked(saveRoster); }

        var members = roster.Participants;
        var lead = roster.LeaderParticipantId;
        if (_mode == ChatConversationMode.Swarm)
        {
            if (roster.CoordinationMode != CollaborativeCoordinationMode.DesignatedLeader ||
                string.IsNullOrWhiteSpace(lead) || !members.Any(p => p.ParticipantId == lead))
                return DeliveryTargets.Blocked("Choose and save a Swarm lead before sending.");
        }
        else if (_mode != ChatConversationMode.Team || roster.CoordinationMode != CollaborativeCoordinationMode.Automatic)
            return DeliveryTargets.Blocked(saveRoster);

        var (ids, refusal) = ChatMentionHelper.ReadAddresses(state.Composer.Draft, members);
        if (refusal is not null) return DeliveryTargets.Blocked(refusal);
        if (explicitParameter is not null)
        {
            const string checkMembers = "Check the selected recipients against the saved roster and @mentions.";
            if (explicitParameter is not string csv) return DeliveryTargets.Blocked(checkMembers);
            var selected = csv.Split(',', StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
            if (selected.Any(id => id.Length == 0 || !members.Any(p => p.ParticipantId == id)) ||
                (ids.Count > 0 && !selected.ToHashSet(StringComparer.Ordinal).SetEquals(ids)))
                return DeliveryTargets.Blocked(checkMembers);
            ids = selected;
        }
        if (ids.Count == 0)
            return _mode == ChatConversationMode.Team
                ? new(null, true, "Send to team", "Send this message to the whole team")
                : new([lead!], false, "Send to lead", "Send this message to the lead coordinator");

        var names = ids.Select(id => members.First(p => p.ParticipantId == id).DisplayName).ToArray();
        if (names.Length > 1)
            return new(ids, false, $"Send to {names.Length}", $"Send this message to {string.Join(", ", names)}");
        var name = new System.Globalization.StringInfo(names[0]);
        var shortName = name.LengthInTextElements > 10 ? name.SubstringByTextElements(0, 9) + "…" : names[0];
        return new(ids, false, $"Send to {shortName}", $"Send this message to {names[0]}");
    }

    private bool? IsModeExtensionAvailable(string command) => command switch
    {
        "chat.set-mode" => !_controller.State.Composer.IsSending && !_savingCoordination,
        "chat.send-collaborative" => _controller.State.Conversation is not null &&
            !_controller.State.IsSafetyLocked && _controller.State.Composer.CanSend && IsModeAlignedWithSavedRoster,
        "chat.toggle-roster" => _mode != ChatConversationMode.SingleModel,
        "chat.toggle-advanced-editor" => _mode != ChatConversationMode.SingleModel && _teamEditor is not null && !_savingCoordination,
        "chat.toggle-participant" or "chat.select-leader" => _mode != ChatConversationMode.SingleModel && _catalogue is not null && !_savingCoordination,
        "chat.save-coordination" => CanSaveDraftSelection,
        "chat.insert-mention" => _mentionSuggestions.Count > 0,
        _ => null
    };

    private (bool Handled, object? Value) TryGetModeExtensionValue(string path)
    {
        var isCollaborative = _mode != ChatConversationMode.SingleModel;
        var hasRoster = _activeRoster is { Participants.Count: > 0 };
        var hasRetainedRoster = _coordination is { IsSingleModel: true, Roster.ParticipantIds.Count: > 0 };
        var aligned = IsModeAlignedWithSavedRoster;
        var showSwarmLeader = _mode == ChatConversationMode.Swarm && _leaderMember is not null;
        var hasEligibleChoices = _eligibleChoices.Count > 0;
        var showingCatalogueNoticeInSummary = string.IsNullOrWhiteSpace(_modeNotice) &&
            (_controller.State.Conversation is null ? _catalogue is null : _coordination is null) &&
            !string.IsNullOrWhiteSpace(_catalogueNotice);
        var emptyReason = showingCatalogueNoticeInSummary
            ? string.Empty
            : _catalogueNotice
                ?? _catalogue?.HostCapabilities
                    .Where(item => item.State != AssistantSupportState.Available)
                    .Select(item => item.Reason)
                    .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))
                ?? "No enabled Assistants are available yet. Add or enable one in Assistants.";
        var statusBadge = _savingCoordination
            ? "Saving…"
            : !aligned || !hasRoster
                ? _mode == ChatConversationMode.Swarm && hasEligibleChoices && _draftParticipantIds.Count > 0 && string.IsNullOrWhiteSpace(_draftLeaderId)
                    ? "Lead needed"
                    : hasRetainedRoster
                        ? "Confirm roster"
                        : "Setup needed"
                : _draftDirty
                    ? "Unsaved changes"
                    : "Saved";
        var draftSummary = BuildDraftSelectionSummary(hasRoster, hasRetainedRoster, aligned, hasEligibleChoices);
        var setupSummary = _modeNotice ?? (_controller.State.Conversation is null
            ? !string.IsNullOrWhiteSpace(_catalogueNotice)
                ? _catalogueNotice
                : _mode == ChatConversationMode.Swarm
                    ? "Choose an eligible lead coordinator and workers, then save to start this Swarm chat."
                    : "Choose enabled assistants, then save to start this Team chat."
            : _coordination is null && !string.IsNullOrWhiteSpace(_catalogueNotice)
                ? _catalogueNotice
                : !hasRoster
                    ? hasRetainedRoster
                        ? _mode == ChatConversationMode.Swarm
                            ? "Saved roster is retained from Single Model — review your lead coordinator and workers, then save to confirm Swarm mode before sending."
                            : "Saved roster is retained from Single Model — review the peer assistants, then save to confirm Team mode before sending."
                        : "Unconfirmed setup — no saved roster is bound to this branch yet. Choose assistants and save before sending."
                    : !aligned
                        ? _mode == ChatConversationMode.Swarm
                            ? "Unconfirmed switch to Swarm — choose an eligible lead coordinator and save to align delivery before sending."
                            : "Unconfirmed switch to Team — save peer coordination to align delivery before sending."
                        : _mode switch
                        {
                            ChatConversationMode.Swarm =>
                                "Messages go to the lead coordinator by default, or use @name to address a worker.",
                            _ =>
                                "Messages reach the whole team by default, or use @name to direct specific members."
                        });
        var columns = _stackedModeWidth ? "1fr" : (_compactModeWidth ? "1fr Auto" : "1fr Auto 1fr");
        var rows = _stackedModeWidth ? "Auto Auto Auto" : (_compactModeWidth ? "Auto Auto" : "Auto");
        var modeColumn = _stackedModeWidth ? 0 : (_compactModeWidth ? 0 : 1);
        var modeRow = _compactModeWidth || _stackedModeWidth ? 1 : 0;
        var controlsColumn = _stackedModeWidth ? 0 : (_compactModeWidth ? 1 : 2);
        var controlsRow = _stackedModeWidth ? 2 : (_compactModeWidth ? 1 : 0);
        var showPanel = isCollaborative && _rosterOpen;
        var hasNoMessages = _controller.State.Conversation is null || _controller.State.Conversation.Messages.Count == 0;
        var hasUnsavedDraftChanges = _draftDirty && hasRoster && aligned;
        // Hosted routes rebuild an in-memory CollaborativeConversation without queued
        // assignments via _catalogueReader, so manual assignment/procedure buttons cannot
        // admit waiting work there. Preserve them only for an authentic alternate owner.
        var showManualAssignmentActions = hasRoster && _catalogueReader is null && _hostedNavigation is null &&
            _collaborativeRoster is not null;
        var (emptyTitle, emptyBody, emptyHint, emptyActionLabel) = BuildCollaborativeEmptyState(
            hasRoster, hasRetainedRoster, aligned);
        object? value = path switch
        {
            "Header.Columns" => columns,
            "Header.Rows" => rows,
            "Header.ModeColumn" => modeColumn,
            "Header.ModeRow" => modeRow,
            "Header.ControlsColumn" => controlsColumn,
            "Header.ControlsRow" => controlsRow,
            "Header.NoModels" => _controller.State.Models.Count == 0,
            "Header.NoBranches" => _controller.State.Conversation is not { Branches.Count: > 0 },
            "Mode.IsSingleModel" => _mode == ChatConversationMode.SingleModel,
            "Mode.IsTeam" => _mode == ChatConversationMode.Team,
            "Mode.IsSwarm" => _mode == ChatConversationMode.Swarm,
            "Mode.IsCollaborative" => isCollaborative,
            "Mode.CanSend" => isCollaborative && aligned && _controller.State.Conversation is not null &&
                !_controller.State.IsSafetyLocked && _controller.State.Composer.CanSend,
            "Mode.SendLabel" => ResolveCollaborativeTargets(_controller.State, null).Label,
            "Mode.SendAccessibleName" => ResolveCollaborativeTargets(_controller.State, null).AccessibleName,
            "Mode.SetupTitle" => _mode == ChatConversationMode.Swarm ? "Swarm setup" : "Team setup",
            "Mode.SetupSummary" => setupSummary,
            "EmptyState.Visible" => isCollaborative && !showPanel && hasNoMessages,
            "EmptyState.Title" => emptyTitle,
            "EmptyState.Body" => emptyBody,
            "EmptyState.HasHint" => !string.IsNullOrWhiteSpace(emptyHint),
            "EmptyState.Hint" => emptyHint,
            "EmptyState.ActionLabel" => emptyActionLabel,
            "Roster.ShowPanel" => showPanel,
            "Roster.IsOpen" => showPanel,
            "Roster.ToggleLabel" => hasRoster ? $"Roster ({_activeRoster!.Participants.Count})" : "Set up roster",
            "Roster.StatusBadge" => statusBadge,
            "Roster.HasDraftSummary" => !_advancedEditorOpen && !string.IsNullOrWhiteSpace(draftSummary),
            "Roster.DraftSummary" => draftSummary,
            "Roster.MemberRoleTag" => _mode == ChatConversationMode.Swarm ? "Worker" : "Peer",
            "Roster.HasMembers" => hasRoster,
            "Roster.ShowManualAssignmentActions" => showManualAssignmentActions,
            "Roster.IsEmpty" => !hasRoster,
            "Roster.ShowEmptyHint" => !hasRoster && !hasEligibleChoices && !showingCatalogueNoticeInSummary && !string.IsNullOrWhiteSpace(emptyReason),
            "Roster.EmptyHint" => emptyReason,
            "Roster.HasEligibleChoices" => isCollaborative && hasEligibleChoices && !_advancedEditorOpen,
            "Roster.EligibleChoices" => _eligibleChoices,
            "Roster.PickerHeading" => _mode == ChatConversationMode.Swarm
                ? "Choose lead coordinator and workers"
                : "Add or remove team peers",
            "Roster.ShowSaveButton" => isCollaborative && !_advancedEditorOpen && _catalogueReader is not null && (hasEligibleChoices || _draftDirty || !aligned || !hasRoster),
            "Roster.CanSaveDraft" => CanSaveDraftSelection,
            "Roster.SaveLabel" => _mode == ChatConversationMode.Swarm ? "Save swarm" : "Save team",
            "Roster.SaveAccessibleName" => _mode == ChatConversationMode.Swarm
                ? "Save selected lead coordinator and workers for this branch"
                : "Save selected peer team for this branch",
            "Roster.ShowSwarmLeader" => showSwarmLeader,
            "Roster.LeaderHeading" => hasUnsavedDraftChanges ? "Saved lead coordinator" : "Lead coordinator",
            "Roster.LeaderName" => _leaderMember?.DisplayName ?? string.Empty,
            "Roster.HasLeaderRole" => !string.IsNullOrWhiteSpace(_leaderMember?.Role),
            "Roster.LeaderRole" => _leaderMember?.Role ?? string.Empty,
            "Roster.HasLeaderModel" => !string.IsNullOrWhiteSpace(_leaderMember?.Model),
            "Roster.LeaderModel" => _leaderMember?.Model ?? string.Empty,
            "Roster.MembersHeading" => _mode == ChatConversationMode.Swarm
                ? (hasUnsavedDraftChanges ? "Saved workers" : "Workers")
                : (hasUnsavedDraftChanges ? "Saved team peers" : "Team peers"),
            "Roster.Members" => _rosterMembers,
            "Roster.HasAdvancedEditor" => _teamEditor is not null,
            "Roster.EditorToggleLabel" => _advancedEditorOpen ? "Hide advanced" : "Advanced editor",
            "Roster.ShowAdvancedEditor" => _teamEditor is not null && _advancedEditorOpen,
            "Mentions.IsOpen" => isCollaborative && _mentionSuggestions.Count > 0,
            "Mentions.Suggestions" => _mentionSuggestions,
            _ => null
        };
        return (value is not null, value);
    }

    private (string Title, string Body, string Hint, string ActionLabel) BuildCollaborativeEmptyState(
        bool hasRoster, bool hasRetainedRoster, bool aligned)
    {
        var modelHint = _controller.State.Models.Count == 0
            ? "Choose an available model or connect a provider before sending."
            : string.Empty;
        if (!hasRoster || !aligned)
        {
            var title = _mode == ChatConversationMode.Swarm ? "Finish Swarm setup" : "Finish Team setup";
            var body = hasRetainedRoster
                ? "Your saved roster is retained from Single Model. Review and save to confirm routing before sending. Draft and selections stay here."
                : "Choose assistants and save the roster before sending. Your draft and selections stay here until you save.";
            return (title, body, modelHint, "Set up roster");
        }
        if (_mode == ChatConversationMode.Swarm && _leaderMember is not null)
        {
            var workers = _rosterMembers.Select(member => member.DisplayName).ToArray();
            var body = workers.Length == 0
                ? $"Configured with {_leaderMember.DisplayName} as lead coordinator. Messages go to {_leaderMember.DisplayName} by default, or use @{_leaderMember.DisplayName} to mention them directly."
                : $"Configured with {_leaderMember.DisplayName} as lead coordinator and {workers.Length} worker{(workers.Length == 1 ? "" : "s")}: {string.Join(", ", workers)}. Messages go to {_leaderMember.DisplayName} by default, or use @name to address a specific assistant.";
            return ("Swarm ready", body, modelHint, "View roster");
        }
        var peers = _activeRoster?.Participants.Select(participant => participant.DisplayName).ToArray() ?? [];
        var teamBody = peers.Length == 0
            ? "Configured team roster ready. Messages reach the team by default, or use @name to direct specific members."
            : $"Configured with {peers.Length} peer assistant{(peers.Length == 1 ? "" : "s")}: {string.Join(", ", peers)}. Messages reach the whole team by default, or use @name to direct specific members.";
        return ("Team ready", teamBody, modelHint, "View roster");
    }

    private string BuildDraftSelectionSummary(bool hasRoster, bool hasRetainedRoster, bool aligned, bool hasEligibleChoices)
    {
        if (_savingCoordination) return "Saving roster to this branch…";
        if (!hasEligibleChoices) return string.Empty;
        var selected = _eligibleChoices.Where(item => item.IsSelected).ToArray();
        if (selected.Length == 0)
            return _mode == ChatConversationMode.Swarm
                ? "Select at least one assistant and choose a lead coordinator to save."
                : "Select at least one peer assistant to save.";
        var isUnsavedEditToSavedRoster = _draftDirty && hasRoster && aligned;
        var saveAction = _mode == ChatConversationMode.Swarm ? "Save swarm" : "Save team";
        var suffix = !_draftDirty && hasRetainedRoster
            ? "retained — ready to confirm."
            : isUnsavedEditToSavedRoster
                ? $"click {saveAction} to update active routing."
                : _draftDirty || !aligned || !hasRoster
                    ? "ready to save."
                    : "saved to this branch.";
        var prefix = isUnsavedEditToSavedRoster ? "Draft (unsaved): " : string.Empty;
        if (_mode == ChatConversationMode.Swarm)
        {
            var lead = selected.FirstOrDefault(item => item.IsLead);
            var workers = selected.Where(item => !item.IsLead).Select(item => item.DisplayName).ToArray();
            if (lead is null)
                return $"{prefix}Selected: {string.Join(", ", selected.Select(item => item.DisplayName))} — choose a lead coordinator to enable saving.";
            var workerText = workers.Length == 0 ? "No workers added yet" : $"Workers: {string.Join(", ", workers)}";
            return $"{prefix}Lead: {lead.DisplayName} · {workerText} — {suffix}";
        }
        var peers = string.Join(", ", selected.Select(item => item.DisplayName));
        return $"{prefix}Peers: {peers} — {suffix}";
    }

    private (bool Handled, object? Value) TryGetModeExtensionItemValue(object item, string path)
    {
        if (item is RosterMemberItem member && _memberRefs.Contains(member))
        {
            object? value = path switch
            {
                "Id" => member.Id,
                "DisplayName" => member.DisplayName,
                "HasRole" => !string.IsNullOrWhiteSpace(member.Role),
                "Role" => member.Role,
                "HasModel" => !string.IsNullOrWhiteSpace(member.Model),
                "Model" => member.Model,
                _ => null
            };
            return (value is not null, value);
        }
        if (item is EligibleChoiceItem choice && _choiceRefs.Contains(choice))
        {
            object? value = path switch
            {
                "Id" => choice.Id,
                "DisplayName" => choice.DisplayName,
                "HasRole" => !string.IsNullOrWhiteSpace(choice.Role),
                "Role" => choice.Role,
                "IsSelected" => choice.IsSelected,
                "ActionGlyph" => choice.IsSelected ? "×" : "+",
                "HasSelectionRoleLabel" => choice.IsSelected && (_mode != ChatConversationMode.Swarm || !choice.IsLead),
                "SelectionRoleLabel" => _mode == ChatConversationMode.Swarm ? "Worker" : "Peer",
                "IsLead" => choice.IsLead,
                "ShowSetLead" => choice.ShowSetLead,
                "LeadButtonLabel" => choice.IsLead ? "Lead" : "Set lead",
                "AccessibleName" => choice.IsSelected
                    ? $"Remove {choice.DisplayName} from roster"
                    : $"Add {choice.DisplayName} to roster",
                "LeadAccessibleName" => choice.IsLead
                    ? $"{choice.DisplayName} is the lead coordinator"
                    : $"Set {choice.DisplayName} as lead coordinator",
                _ => null
            };
            return (value is not null, value);
        }
        if (item is MentionSuggestionItem mention && _mentionRefs.Contains(mention))
        {
            var isSelected = _mentionSuggestions.Count > 0 &&
                             _selectedMentionIndex >= 0 &&
                             _selectedMentionIndex < _mentionSuggestions.Count &&
                             string.Equals(_mentionSuggestions[_selectedMentionIndex].Id, mention.Id, StringComparison.Ordinal);
            object? value = path switch
            {
                "Id" => mention.Id,
                "Handle" => mention.Handle,
                "HasBadge" => !string.IsNullOrWhiteSpace(mention.Badge),
                "Badge" => mention.Badge,
                "IsSelected" => isSelected,
                "AccessibleName" => string.IsNullOrWhiteSpace(mention.Badge)
                    ? $"Mention {mention.DisplayName}"
                    : $"Mention {mention.DisplayName}, {mention.Badge}",
                _ => null
            };
            return (value is not null, value);
        }
        return (false, null);
    }
}
