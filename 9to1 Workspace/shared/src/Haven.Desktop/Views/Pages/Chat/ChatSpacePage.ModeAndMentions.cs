using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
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

    /// <summary>Resolves explicit <c>@DisplayName</c> mentions against the admitted roster only,
    /// matching longest display names first with whitespace/punctuation boundaries.</summary>
    internal static IReadOnlyList<string> ResolveDirectedMentions(string? draft, CollaborativeConversation roster)
    {
        if (string.IsNullOrWhiteSpace(draft) || roster.Participants.Count == 0) return [];
        var matched = new List<string>();
        var ordered = roster.Participants
            .Where(p => !string.IsNullOrWhiteSpace(p.DisplayName))
            .OrderByDescending(p => p.DisplayName.Length)
            .ToArray();
        for (var i = 0; i < draft.Length; i++)
        {
            if (draft[i] != '@') continue;
            if (i > 0 && !char.IsWhiteSpace(draft[i - 1])) continue;
            var remaining = draft.AsSpan(i + 1);
            foreach (var participant in ordered)
            {
                if (!remaining.StartsWith(participant.DisplayName.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    continue;
                var endIdx = participant.DisplayName.Length;
                if (endIdx < remaining.Length && char.IsLetterOrDigit(remaining[endIdx]))
                    continue;
                if (!matched.Contains(participant.ParticipantId, StringComparer.Ordinal))
                    matched.Add(participant.ParticipantId);
                i += endIdx;
                break;
            }
        }
        return matched;
    }
}

public sealed partial class ChatSpacePage
{
    private sealed record RosterMemberItem(string Id, string DisplayName, string Role, string Model);
    private sealed record MentionSuggestionItem(string Id, string DisplayName, string Handle, string Badge);

    private ChatConversationMode _mode = ChatConversationMode.Team;
    private ChatConversationMode? _persistedMode;
    private bool _modeChosenByUser;
    private bool _rosterOpen;
    private bool _advancedEditorOpen;
    private bool _compactModeWidth = true;
    private Guid? _rosterConversationId;
    private CollaborativeConversation? _activeRoster;
    private IReadOnlyList<RosterMemberItem> _rosterMembers = [];
    private RosterMemberItem? _leaderMember;
    private IReadOnlyList<MentionSuggestionItem> _mentionSuggestions = [];
    private HashSet<RosterMemberItem> _memberRefs = new(ReferenceEqualityComparer.Instance);
    private HashSet<MentionSuggestionItem> _mentionRefs = new();
    private int _selectedMentionIndex;
    private string? _dismissedMentionDraft;
    private string? _modeNotice;
    private long _rosterLoadVersion;
    private Func<Guid?, ValueTask>? _hostedSingleModelReturn;

    private bool IsModeAlignedWithSavedRoster =>
        _mode == ChatConversationMode.SingleModel ||
        (_activeRoster is { Participants.Count: > 0 } && _persistedMode == _mode);

    /// <summary>Allows the owning Spaces host to return to canonical ordinary Chat
    /// when the user selects Single Model in the top-middle switcher.</summary>
    internal void BindHostedSingleModelReturn(Func<Guid?, ValueTask> onReturnToSingleModel) =>
        _hostedSingleModelReturn = onReturnToSingleModel ?? throw new ArgumentNullException(nameof(onReturnToSingleModel));

    internal void ApplyHostedInitialMode(ChatConversationMode? initialMode)
    {
        if (initialMode is not { } mode || mode == ChatConversationMode.SingleModel) return;
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring) return;
            _mode = mode;
            _modeChosenByUser = true;
            _modeNotice = null;
            if (_activeRoster is null) _rosterOpen = true;
            ApplyActiveRoster(_activeRoster);
            if (_activeRoster is null && _rosterConversationId is not null)
                _ = RefreshActiveRosterAsync(_rosterConversationId);
        });
    }

    private void InitializeModeExtensions()
    {
        _bindings.BindHostExtensions(TryGetModeExtensionValue, TryGetModeExtensionItemValue, IsModeExtensionAvailable);
        _composerView.AddHandler(InputElement.KeyDownEvent, OnMentionKeyDown, RoutingStrategies.Tunnel);
        if (_teamEditor is not null)
        {
            _teamEditor.TeamSaved += OnTeamRosterSaved;
            _teamEditor.TeamDeleted += OnTeamRosterDeleted;
        }
    }

    private void OnTeamRosterSaved(object? sender, AssistantTeam saved)
    {
        if (saved.ConversationId is { } boundId && boundId != _rosterConversationId) return;
        _modeChosenByUser = false;
        _modeNotice = null;
        _ = RefreshActiveRosterAsync(_rosterConversationId);
    }

    private void OnTeamRosterDeleted(object? sender, Guid teamId)
    {
        _modeChosenByUser = false;
        _modeNotice = null;
        _ = RefreshActiveRosterAsync(_rosterConversationId);
    }

    private void UpdateModeHeaderWidth(double width)
    {
        var compact = width <= 0 || width / Math.Max(0.5, _transcriptView.InterfaceScale) < 760;
        if (_compactModeWidth == compact) return;
        _compactModeWidth = compact;
        _bindings.Refresh();
    }

    private void SyncModeAndRosterState(ChatSpaceViewState state)
    {
        var conversationId = state.Conversation?.Id;
        if (conversationId != _rosterConversationId)
        {
            _rosterConversationId = conversationId;
            _modeChosenByUser = false;
            _persistedMode = null;
            _activeRoster = null;
            _leaderMember = null;
            _rosterMembers = [];
            _memberRefs = new(ReferenceEqualityComparer.Instance);
            _modeNotice = null;
            _dismissedMentionDraft = null;
            _ = RefreshActiveRosterAsync(conversationId);
        }
        UpdateMentionSuggestions(state.Composer.Draft);
    }

    private async Task RefreshActiveRosterAsync(Guid? conversationId)
    {
        var version = Interlocked.Increment(ref _rosterLoadVersion);
        if (conversationId is not { } id || _collaborativeRoster is null)
            return;
        CollaborativeConversation? loaded = null;
        try { loaded = await _collaborativeRoster(id, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("Roster preview unavailable: " + error.Message);
        }
        if (Interlocked.Read(ref _rosterLoadVersion) != version) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_work.IsRetiring || Interlocked.Read(ref _rosterLoadVersion) != version) return;
            ApplyActiveRoster(loaded);
        });
    }

    private void ApplyActiveRoster(CollaborativeConversation? roster)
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
        UpdateMentionSuggestions(_controller.State.Composer.Draft);
        _bindings.Refresh();
    }

    private static RosterMemberItem MapMember(CollaborativeParticipant participant) =>
        new(participant.ParticipantId,
            string.IsNullOrWhiteSpace(participant.DisplayName) ? "Assistant" : participant.DisplayName.Trim(),
            participant.Role?.Trim() ?? string.Empty,
            participant.ModelId?.Trim() ?? string.Empty);

    private void UpdateMentionSuggestions(string? draft)
    {
        if (_mode == ChatConversationMode.SingleModel || _activeRoster is null ||
            string.Equals(draft, _dismissedMentionDraft, StringComparison.Ordinal))
        {
            ClearMentionSuggestions();
            return;
        }
        var active = ChatMentionHelper.ExtractActiveQuery(draft);
        if (active is null)
        {
            _dismissedMentionDraft = null;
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
                : p.Role)).ToArray();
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

    private void OnMentionKeyDown(object? sender, KeyEventArgs e)
    {
        if (_mentionSuggestions.Count == 0) return;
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
                InsertMention(_mentionSuggestions[_selectedMentionIndex].Id);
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
        var updated = ChatMentionHelper.ReplaceActiveQuery(draft, active.Value, match.DisplayName);
        _dismissedMentionDraft = null;
        ClearMentionSuggestions();
        _controller.UpdateDraft(updated);
        _bindings.Refresh();
    }

    private void ApplyConversationMode(string modeKey)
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
            _modeNotice = "Wait for the active response to settle before switching modes.";
            _bindings.Refresh();
            return;
        }
        _mode = target;
        _modeChosenByUser = true;
        _modeNotice = null;
        if (target == ChatConversationMode.SingleModel)
        {
            if (_hostedSingleModelReturn is { } returnToSingle)
            {
                _ = returnToSingle(_controller.State.Conversation?.Id);
                return;
            }
            _rosterOpen = false;
            _advancedEditorOpen = false;
            ClearMentionSuggestions();
            if (_activeRoster is not null)
                _modeNotice = "Single Model selected. Existing history, draft, and saved roster are preserved.";
        }
        else
        {
            if (_activeRoster is null || _persistedMode != target)
                _rosterOpen = true;
            ApplyActiveRoster(_activeRoster);
            return;
        }
        _bindings.Refresh();
    }

    private (IReadOnlyList<string>? Directed, bool ToAll) ResolveCollaborativeTargets(
        CollaborativeConversation collaboration, object? explicitParameter)
    {
        if (explicitParameter is string text && text.Trim().Length > 0)
        {
            var csv = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return (csv, false);
        }
        var canonicalMode = collaboration.CoordinationMode == CollaborativeCoordinationMode.DesignatedLeader &&
                            !string.IsNullOrWhiteSpace(collaboration.LeaderParticipantId)
            ? ChatConversationMode.Swarm
            : ChatConversationMode.Team;
        if (_mode != canonicalMode)
            throw new InvalidOperationException(
                $"This conversation's saved roster is configured for {canonicalMode}, not {_mode}. Save the roster in Edit roster before sending.");
        var mentions = ChatMentionHelper.ResolveDirectedMentions(_controller.State.Composer.Draft, collaboration);
        if (mentions.Count > 0)
            return (mentions, false);
        if (_mode == ChatConversationMode.Swarm)
        {
            if (string.IsNullOrWhiteSpace(collaboration.LeaderParticipantId))
                throw new InvalidOperationException("Select a lead coordinator for Swarm mode before sending, or switch to Team mode.");
            return ([collaboration.LeaderParticipantId], false);
        }
        return (null, true);
    }

    private bool? IsModeExtensionAvailable(string command) => command switch
    {
        "chat.set-mode" => !_controller.State.Composer.IsSending,
        "chat.send-collaborative" => _controller.State.Conversation is not null &&
            !_controller.State.IsSafetyLocked && _controller.State.Composer.CanSend && IsModeAlignedWithSavedRoster,
        "chat.toggle-roster" or "chat.toggle-advanced-editor" => _mode != ChatConversationMode.SingleModel,
        "chat.insert-mention" => _mentionSuggestions.Count > 0,
        _ => null
    };

    private (bool Handled, object? Value) TryGetModeExtensionValue(string path)
    {
        var isCollaborative = _mode != ChatConversationMode.SingleModel;
        var hasRoster = _activeRoster is { Participants.Count: > 0 };
        var aligned = IsModeAlignedWithSavedRoster;
        var showSwarmLeader = _mode == ChatConversationMode.Swarm && _leaderMember is not null;
        var setupSummary = _modeNotice ?? (!hasRoster
            ? "Unconfirmed setup — no saved roster is bound yet. Save a Team or Swarm roster in Edit roster before sending."
            : !aligned
                ? _mode == ChatConversationMode.Swarm
                    ? "Unconfirmed switch to Swarm — saved roster is Team (peer mode). Save a Lead coordinator roster in Edit roster to align delivery before sending."
                    : "Unconfirmed switch to Team — saved roster is Swarm (lead coordinator). Save peer coordination in Edit roster to align delivery before sending."
                : _mode switch
                {
                    ChatConversationMode.Swarm =>
                        "Messages go to the lead coordinator by default, or use @name to address a worker. Automatic coordinator delegation requires the collaborative routing update.",
                    _ =>
                        "Messages reach the whole team by default, or use @name to direct specific members."
                });
        object? value = path switch
        {
            "Header.Columns" => _compactModeWidth ? "1fr Auto" : "1fr Auto 1fr",
            "Header.Rows" => _compactModeWidth ? "Auto Auto" : "Auto",
            "Header.ModeColumn" => _compactModeWidth ? 0 : 1,
            "Header.ModeRow" => _compactModeWidth ? 1 : 0,
            "Header.ControlsColumn" => _compactModeWidth ? 1 : 2,
            "Header.ControlsRow" => _compactModeWidth ? 1 : 0,
            "Mode.IsSingleModel" => _mode == ChatConversationMode.SingleModel,
            "Mode.IsTeam" => _mode == ChatConversationMode.Team,
            "Mode.IsSwarm" => _mode == ChatConversationMode.Swarm,
            "Mode.IsCollaborative" => isCollaborative,
            "Mode.CanSend" => isCollaborative && aligned && _controller.State.Conversation is not null &&
                !_controller.State.IsSafetyLocked && _controller.State.Composer.CanSend,
            "Mode.SendLabel" => _mode == ChatConversationMode.Swarm ? "Send to lead" : "Send to team",
            "Mode.SendAccessibleName" => !aligned
                ? "Sending is disabled until the saved roster matches the selected mode"
                : _mode == ChatConversationMode.Swarm
                    ? "Send this message to the lead coordinator or mentioned workers"
                    : "Send this message to the team or mentioned members",
            "Mode.SetupTitle" => _mode == ChatConversationMode.Swarm ? "Swarm setup" : "Team setup",
            "Mode.SetupSummary" => setupSummary,
            "Roster.ShowPanel" => isCollaborative && (_rosterOpen || !hasRoster || !aligned),
            "Roster.IsOpen" => _rosterOpen || !hasRoster || !aligned,
            "Roster.ToggleLabel" => hasRoster ? $"Roster ({_activeRoster!.Participants.Count})" : "Set up roster",
            "Roster.HasMembers" => hasRoster,
            "Roster.IsEmpty" => !hasRoster,
            "Roster.ShowSwarmLeader" => showSwarmLeader,
            "Roster.LeaderName" => _leaderMember?.DisplayName ?? string.Empty,
            "Roster.HasLeaderRole" => !string.IsNullOrWhiteSpace(_leaderMember?.Role),
            "Roster.LeaderRole" => _leaderMember?.Role ?? string.Empty,
            "Roster.HasLeaderModel" => !string.IsNullOrWhiteSpace(_leaderMember?.Model),
            "Roster.LeaderModel" => _leaderMember?.Model ?? string.Empty,
            "Roster.MembersHeading" => _mode == ChatConversationMode.Swarm ? "Workers" : "Team members",
            "Roster.Members" => _rosterMembers,
            "Roster.EditorToggleLabel" => _advancedEditorOpen ? "Hide roster editor" : "Edit roster",
            "Roster.ShowAdvancedEditor" => _teamEditor is not null && _advancedEditorOpen,
            "Mentions.IsOpen" => isCollaborative && _mentionSuggestions.Count > 0,
            "Mentions.Suggestions" => _mentionSuggestions,
            _ => null
        };
        return (value is not null, value);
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
