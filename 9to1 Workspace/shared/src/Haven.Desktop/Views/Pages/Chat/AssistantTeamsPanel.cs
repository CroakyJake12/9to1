using Avalonia.Controls;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Assistants.Contracts;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>The regular and advanced roster editors use one eligible Assistants
/// catalogue and one SQLite coordination store. Stable identities stay in the
/// selections. Display names never become persisted participant keys.</summary>
public sealed class AssistantTeamsPanel : UserControl, IDisposable
{
    private sealed record TeamItem(string Id, string Label, AssistantTeam Team)
    {
        public override string ToString() => Label;
    }

    private sealed record Member(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record Target(Guid? Conversation, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly CollaborativeCoordinationMode[] Modes =
        [CollaborativeCoordinationMode.Automatic, CollaborativeCoordinationMode.DesignatedLeader];
    private static readonly AssistantAssistantChatVisibility[] VisibilityModes =
        [AssistantAssistantChatVisibility.All, AssistantAssistantChatVisibility.Relevant, AssistantAssistantChatVisibility.None];
    private readonly List<string> _participants = [];
    private readonly Dictionary<string, Member> _eligible = new(StringComparer.Ordinal);
    private Guid? _confirmDelete;
    private long _generation;

    private readonly IAssistantTeamStore _store;
    private readonly Func<IAssistantCanonicalBridge?>? _bridgeProvider;
    private readonly Func<CancellationToken, Task<AssistantCatalogueObservation>>? _catalogueReader;
    private Func<CancellationToken, Task<ChatCoordinationSnapshot>>? _readCoordination;
    private Func<ChatCoordinationSnapshot, AssistantTeam?, CancellationToken, Task<ChatCoordinationSnapshot>>? _saveCoordination;
    private readonly CuiControlLoader _loader;
    private readonly Dictionary<string, Control> _controls = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Guid? _conversationId;
    private Guid? _editingTeamId;
    private long _editingRevision;
    private DateTimeOffset _editingCreatedAt;
    private ChatCoordinationSnapshot? _boundSnapshot;
    private bool _busy;
    private bool _suspendSelection;
    private bool _disposed;

    public event EventHandler<AssistantTeam>? TeamSaved;
    public event EventHandler<ChatCoordinationSnapshot>? TeamCoordinationSaved;
    public event EventHandler<Guid>? TeamDeleted;

    public AssistantTeamsPanel(IAssistantTeamStore store, IAssistantCanonicalBridge? bridge = null,
        Guid? conversationId = null)
        : this(store, () => bridge, conversationId)
    {
    }

    public AssistantTeamsPanel(IAssistantTeamStore store, Func<IAssistantCanonicalBridge?> bridgeProvider,
        Guid? conversationId = null)
        : this(store, bridgeProvider, null, conversationId)
    {
    }

    public AssistantTeamsPanel(IAssistantTeamStore store,
        Func<CancellationToken, Task<AssistantCatalogueObservation>> catalogueReader,
        Guid? conversationId = null)
        : this(store, null, catalogueReader ?? throw new ArgumentNullException(nameof(catalogueReader)), conversationId)
    {
    }

    private AssistantTeamsPanel(IAssistantTeamStore store,
        Func<IAssistantCanonicalBridge?>? bridgeProvider,
        Func<CancellationToken, Task<AssistantCatalogueObservation>>? catalogueReader,
        Guid? conversationId)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _bridgeProvider = bridgeProvider;
        _catalogueReader = catalogueReader;
        _conversationId = conversationId;
        _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
        Mount("teams", new ComboBox());
        Mount("mode", new ComboBox { ItemsSource = new[] { "Team", "Swarm" }, SelectedIndex = 0 });
        Mount("visibility", new ComboBox { ItemsSource = new[] { "All", "Relevant", "None" }, SelectedIndex = 1 });
        foreach (var id in new[] { "name", "rounds" }) Mount(id, new TextBox());
        foreach (var id in new[] { "leader", "participants", "available", "conversation" }) Mount(id, new ComboBox());
        foreach (var id in new[] { "status", "catalogue" })
            Mount(id, new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        foreach (var id in new[] { "refresh", "new", "save", "delete", "add", "remove" })
        {
            var button = new Button();
            Mount(id, button);
            button.Click += async (_, _) => await RunGuardedAsync(id, _lifetime.Token);
        }
        Input("rounds").Text = "8";
        Select("teams").SelectionChanged += (_, _) =>
        {
            if (!_suspendSelection) LoadSelectedIntoEditor();
        };
        using var stream = typeof(AssistantTeamsPanel).Assembly.GetManifestResourceStream("Haven.Desktop.Chat.AssistantTeams.cui")
            ?? throw new InvalidDataException("Missing AssistantTeams CUI resource.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "AssistantTeams.cui");
        var result = _loader.TryLoad(document);
        if (result.Root is null || parser.Diagnostics.Diagnostics.Concat(result.Diagnostics).Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("AssistantTeams CUI failed to render: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Content = result.Root;
        _loader.WireBindings(result.Root);
        Select("mode").SelectionChanged += (_, _) =>
        {
            if (!_suspendSelection) RenderButtons();
        };
        ClearEditor();
        RenderButtons();
        SetStatus("Refresh teams to load saved rosters.");
    }

    /// <summary>Invalidate a stale edit when the host switches chats.</summary>
    public void SetConversationId(Guid? conversationId)
    {
        if (_conversationId != conversationId)
        {
            _conversationId = conversationId;
            _boundSnapshot = null;
            _editingTeamId = null;
            _confirmDelete = null;
            Interlocked.Increment(ref _generation);
            if (!_disposed) ClearEditor();
        }
    }

    /// <summary>Binds the owning controller's transactional coordination API so edits to the
    /// currently open conversation's roster compare-and-exchange against its active branch.</summary>
    public void BindCoordination(
        Func<CancellationToken, Task<ChatCoordinationSnapshot>> readCoordination,
        Func<ChatCoordinationSnapshot, AssistantTeam?, CancellationToken, Task<ChatCoordinationSnapshot>> saveCoordination)
    {
        _readCoordination = readCoordination ?? throw new ArgumentNullException(nameof(readCoordination));
        _saveCoordination = saveCoordination ?? throw new ArgumentNullException(nameof(saveCoordination));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    /// <summary>Refresh both lists from the canonical roster and assistant owners.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        var generation = Interlocked.Increment(ref _generation);
        var opening = _conversationId;
        _busy = true;
        _confirmDelete = null;
        RenderButtons();
        try
        {
            if (_readCoordination is not null && _conversationId is not null)
            {
                try
                {
                    var receipt = await _readCoordination(cancellationToken);
                    if (_disposed || generation != _generation) return;
                    _boundSnapshot = receipt.Conversation.Id == opening ? receipt : null;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _boundSnapshot = null;
                    System.Diagnostics.Debug.WriteLine("Coordination snapshot unavailable during editor refresh: " + error.Message);
                }
            }
            var teams = await _store.ListAsync(cancellationToken);
            var members = await ReadMembersAsync(cancellationToken);
            if (_disposed || generation != _generation) return;
            _eligible.Clear();
            foreach (var member in members) _eligible.Add(member.Id, member);
            _suspendSelection = true;
            try
            {
                var items = teams.Select(team => new TeamItem(
                    team.TeamId.ToString("D"),
                    team.Name + (team.NeedsLinkReview ? " · previous chat unavailable" :
                        team.ConversationId is null ? " · reusable" :
                        team.ConversationId == opening ? " · this chat" : " · another chat"),
                    team)).ToArray();
                var select = Select("teams");
                select.ItemsSource = items;
                select.SelectedItem = items.FirstOrDefault(item => item.Team.TeamId == _editingTeamId)
                    ?? items.FirstOrDefault(item => item.Team.ConversationId == opening)
                    ?? items.FirstOrDefault(item => item.Team.ConversationId is null)
                    ?? items.FirstOrDefault();
            }
            finally { _suspendSelection = false; }
            if (teams.Count == 0) ClearEditor();
            else LoadSelectedIntoEditor();
            if (!_disposed && teams.Count == 0)
                SetStatus("No saved teams. Enter a name and add assistants, then save the roster.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!_disposed && generation == _generation)
            {
                _eligible.Clear();
                ClearEditor();
                SetStatus("Teams unavailable. Reopen Assistants and refresh the roster.");
            }
        }
        finally
        {
            _busy = false;
            RenderButtons();
        }
    }

    private async Task<Member[]> ReadMembersAsync(CancellationToken token)
    {
        var catalogue = _catalogueReader is not null ? await _catalogueReader(token) :
            _bridgeProvider?.Invoke() is { } bridge ? await bridge.ListAsync(token) :
            throw new InvalidOperationException("Reopen Assistants to load the current catalogue.");
        var eligible = ChatSpaceCollaborativeRoster.Eligible(catalogue);
        return eligible.OrderBy(ChatSpaceCollaborativeRoster.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(ChatSpaceCollaborativeRoster.ParticipantKey, StringComparer.Ordinal)
            .GroupBy(ChatSpaceCollaborativeRoster.DisplayName, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select((member, index) => new Member(
                ChatSpaceCollaborativeRoster.ParticipantKey(member),
                group.Count() > 1 ? $"{group.Key} ({index + 1})" : group.Key))).ToArray();
    }

    private void RenderMembers(string? leader, string? selected = null)
    {
        var members = _participants.Select((id, index) =>
            _eligible.TryGetValue(id, out var member) ? member : new Member(id, $"Unavailable member {index + 1}")).ToArray();
        var available = _eligible.Values.Where(member => !_participants.Contains(member.Id)).ToArray();
        Select("available").ItemsSource = available;
        Select("available").SelectedIndex = available.Length == 0 ? -1 : 0;
        Select("participants").ItemsSource = members;
        Select("participants").SelectedItem = members.FirstOrDefault(member => member.Id == selected) ?? members.FirstOrDefault();
        Select("leader").ItemsSource = members;
        Select("leader").SelectedItem = members.FirstOrDefault(member => member.Id == leader);
        State(Select("available"), "PlaceholderText", available.Length > 0 ? "" :
            members.Length == 0 ? "No enabled assistants" : "All assistants added");
        State(Select("participants"), "PlaceholderText", members.Length == 0 ? "Add your first member" : "");
        SetCatalogue(members.Length > 0 ? string.Join(" · ", members.Select(member => member.Label)) :
            available.Length == 0 ? "Create an enabled assistant to start a roster." : "Select an assistant and press Add.");
    }

    private void RenderTarget(Guid? bound)
    {
        var choices = new List<Target> { new(null, "No chat (reusable)") };
        if (_conversationId is { } current && (bound is null || current == bound))
            choices.Add(new(current, "This chat"));
        if (bound is not null && bound != _conversationId) choices.Add(new(bound, "Previously linked chat"));
        Select("conversation").ItemsSource = choices;
        Select("conversation").SelectedItem = choices.Single(item => item.Conversation == bound);
    }

    private async Task RunGuardedAsync(string command, CancellationToken cancellationToken)
    {
        if (_busy || _disposed) return;
        _busy = true;
        RenderButtons();
        try
        {
            if (command != "delete") _confirmDelete = null;
            switch (command)
            {
                case "refresh":
                    await RefreshAsync(cancellationToken);
                    return;
                case "new":
                    ClearEditor();
                    SetStatus("Name the team and add assistants before saving.");
                    break;
                case "add":
                    if (Select("available").SelectedItem is Member added && _eligible.ContainsKey(added.Id) &&
                        !_participants.Contains(added.Id))
                    {
                        var leader = (Select("leader").SelectedItem as Member)?.Id;
                        _participants.Add(added.Id);
                        RenderMembers(leader, added.Id);
                        SetStatus($"Added {added.Label}. Save to apply the change.");
                    }
                    break;
                case "remove":
                    if (Select("participants").SelectedItem is Member removed && _participants.Remove(removed.Id))
                    {
                        RenderMembers((Select("leader").SelectedItem as Member)?.Id);
                        SetStatus($"Removed {removed.Label}. Save to apply the change.");
                    }
                    break;
                case "save":
                    await SaveAsync(cancellationToken);
                    break;
                case "delete":
                    await DeleteAsync(cancellationToken);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_disposed) SetStatus("Assistant teams unavailable: " + error.Message);
        }
        finally
        {
            _busy = false;
            RenderButtons();
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        AssistantTeam draft;
        try
        {
            if (!int.TryParse(Input("rounds").Text?.Trim(), out var rounds))
            {
                SetStatus("Enter a maximum rounds value between 1 and 256.");
                return;
            }
            if (Select("conversation").SelectedItem is not Target target ||
                Select("mode").SelectedIndex < 0 || Select("visibility").SelectedIndex < 0)
            {
                SetStatus("Choose a chat and a coordination mode.");
                return;
            }
            var bound = target.Conversation;
            var mode = Modes[Select("mode").SelectedIndex];
            var visibility = VisibilityModes[Select("visibility").SelectedIndex];
            var participants = _participants.ToArray();
            var leader = mode == CollaborativeCoordinationMode.DesignatedLeader
                ? (Select("leader").SelectedItem as Member)?.Id : null;
            if (mode == CollaborativeCoordinationMode.DesignatedLeader && leader is null)
            {
                SetStatus("Choose the assistant who will lead the swarm.");
                return;
            }
            if (participants.Length == 0 || participants.Any(id => !_eligible.ContainsKey(id)))
            {
                SetStatus("Choose at least one enabled assistant and remove any unavailable members.");
                return;
            }
            draft = AssistantTeam.Create(Input("name").Text ?? "", participants,
                conversationId: bound, coordinationMode: mode,
                leaderParticipantId: string.IsNullOrWhiteSpace(leader) ? null : leader,
                assistantAssistantVisibility: visibility, maximumRounds: rounds,
                teamId: _editingTeamId) with
            {
                Revision = _editingRevision,
                CreatedAt = _editingCreatedAt
            };
        }
        catch (ArgumentException error)
        {
            SetStatus("Team not saved: " + error.Message);
            return;
        }
        AssistantTeam saved;
        ChatCoordinationSnapshot? updatedSnapshot = null;
        try
        {
            var generation = _generation;
            var active = await ReadMembersAsync(cancellationToken);
            if (_disposed || generation != _generation) return;
            if (draft.ParticipantIds.Any(id => !active.Any(member => member.Id == id)))
            {
                SetStatus("An assistant is no longer available. Refresh the team before saving.");
                return;
            }
            if (draft.ConversationId is { } targetConversation && targetConversation == _conversationId &&
                _readCoordination is not null && _saveCoordination is not null)
            {
                if (_boundSnapshot is not { } expected || expected.Conversation.Id != targetConversation)
                    throw new InvalidOperationException("Refresh the roster for the current chat before saving.");
                if (expected.Roster is { } assigned && assigned.TeamId != draft.TeamId)
                    throw new InvalidOperationException("This chat already has a team. Edit or unlink it first.");
                updatedSnapshot = await _saveCoordination(expected, draft, cancellationToken);
                _boundSnapshot = updatedSnapshot;
                saved = updatedSnapshot.Roster ?? throw new InvalidOperationException("The coordination owner returned no saved roster.");
            }
            else
            {
                saved = await _store.SaveAsync(draft, cancellationToken);
            }
        }
        catch (InvalidOperationException error)
        {
            SetStatus("Team not saved: " + error.Message);
            return;
        }
        catch (UnauthorizedAccessException error)
        {
            SetStatus("Team not saved: " + error.Message);
            return;
        }
        _editingTeamId = saved.TeamId;
        _editingRevision = saved.Revision;
        _editingCreatedAt = saved.CreatedAt;
        _busy = false;
        await RefreshAsync(cancellationToken);
        if (!_disposed)
            SetStatus(saved.ConversationId is null ? $"Saved “{saved.Name}” for reuse." :
                saved.ConversationId == _conversationId ? $"Saved “{saved.Name}” in this chat." : $"Saved “{saved.Name}”.");
        if (updatedSnapshot is not null)
            TeamCoordinationSaved?.Invoke(this, updatedSnapshot);
        TeamSaved?.Invoke(this, saved);
    }

    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        if (_editingTeamId is not { } teamId)
        {
            SetStatus("Select a saved team before deleting.");
            return;
        }
        if (_confirmDelete != teamId)
        {
            _confirmDelete = teamId;
            SetStatus("Press Confirm delete to remove this saved team. Chat messages will stay in place.");
            return;
        }
        _confirmDelete = null;
        var deletedBound = _boundSnapshot?.Roster?.TeamId == teamId;
        var removed = await _store.DeleteIfCurrentAsync(teamId, _editingRevision, cancellationToken);
        if (removed && deletedBound) _boundSnapshot = null;
        _editingTeamId = null;
        _editingRevision = 0;
        _editingCreatedAt = default;
        ClearEditor();
        _busy = false;
        await RefreshAsync(cancellationToken);
        if (!_disposed)
            SetStatus(removed ? "Team deleted." : "Team was already gone; refreshed the saved list.");
        if (removed) TeamDeleted?.Invoke(this, teamId);
    }

    private void LoadSelectedIntoEditor()
    {
        if (Select("teams").SelectedItem is not TeamItem item) return;
        var team = item.Team;
        _confirmDelete = null;
        _editingTeamId = team.TeamId;
        _editingRevision = team.Revision;
        _editingCreatedAt = team.CreatedAt;
        _suspendSelection = true;
        try
        {
            Input("name").Text = team.Name;
            _participants.Clear();
            _participants.AddRange(team.ParticipantIds);
            RenderMembers(team.LeaderParticipantId);
            Select("mode").SelectedIndex = Array.IndexOf(Modes, team.CoordinationMode);
            Select("visibility").SelectedIndex = Array.IndexOf(VisibilityModes, team.AssistantAssistantVisibility);
            Input("rounds").Text = team.MaximumRounds.ToString();
            RenderTarget(team.ConversationId);
            SetStatus(team.NeedsLinkReview
                ? "The previous chat was not found. Review the members, then choose this chat or save the roster for reuse."
                : team.ConversationId is null ? "This roster can be used in a chat." :
                    team.ConversationId == _conversationId ? "This roster belongs to this chat." : "This roster belongs to another chat.");
        }
        finally { _suspendSelection = false; RenderButtons(); }
    }

    private void ClearEditor()
    {
        _editingTeamId = null;
        _editingRevision = 0;
        _editingCreatedAt = default;
        _suspendSelection = true;
        try
        {
            Select("teams").SelectedItem = null;
            Input("name").Text = "";
            _participants.Clear();
            RenderMembers(null);
            Select("mode").SelectedIndex = 0;
            Select("visibility").SelectedIndex = 1;
            Input("rounds").Text = "8";
            RenderTarget(_boundSnapshot?.Roster is null ? _conversationId : null);
        }
        finally { _suspendSelection = false; RenderButtons(); }
    }

    private void RenderButtons()
    {
        if (_disposed) return;
        foreach (var id in new[] { "refresh", "new", "save", "name", "rounds", "teams", "participants", "available", "conversation", "mode", "visibility" })
            State(_controls[id], "IsEnabled", !_busy);
        State(_controls["add"], "IsEnabled", !_busy && Select("available").SelectedItem is Member);
        State(_controls["remove"], "IsEnabled", !_busy && Select("participants").SelectedItem is Member);
        State(Select("leader"), "PlaceholderText", Select("mode").SelectedIndex == 0 ?
            "Team members are peers" : "Choose a lead");
        State(_controls["leader"], "IsEnabled", !_busy && Select("mode").SelectedIndex == 1 && _participants.Count > 0);
        State(_controls["delete"], "IsEnabled", !_busy && _editingTeamId is not null);
        State(_controls["delete"], "Content", _confirmDelete is null ? "Delete team" : "Confirm delete");
    }

    private void Mount(string name, Control control)
    {
        _controls.Add(name, control);
        _loader.BindAuthoredControl("team-" + name, _ => control);
    }

    private ComboBox Select(string key) => (ComboBox)_controls[key];
    private TextBox Input(string key) => (TextBox)_controls[key];
    private void SetStatus(string text) => State(_controls["status"], "Text", text);
    private void SetCatalogue(string text) => State(_controls["catalogue"], "Text", text);

    private static void State(Control control, string property, object? value) =>
        CuiPropertyPresentation.Set(control, property, value, CuiPropertyLevel.Instance, "Assistant teams", order: 2);
}
