using Avalonia.Controls;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Assistants.Contracts;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Teams roster editor over the canonical <see cref="IAssistantTeamStore"/>: list,
/// create and edit persistent Assistant Teams and bind one to a conversation, so the Chat
/// Space "Send to team" factory resolves the saved roster at send time. Participant identities
/// are the stable catalogue ids (<c>namespace:definition</c>); the eligible catalogue is shown
/// as a hint from the same canonical bridge the roster factory reads. Validation errors are
/// reported in place and never write a partial team.</summary>
public sealed class AssistantTeamsPanel : UserControl, IDisposable
{
    private sealed record TeamItem(string Id, string Label, AssistantTeam Team)
    {
        public override string ToString() => Label;
    }

    private static readonly string[] ModeNames =
        Enum.GetNames<CollaborativeCoordinationMode>();
    private static readonly string[] VisibilityNames =
        Enum.GetNames<AssistantAssistantChatVisibility>();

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
        Mount("mode", new ComboBox { ItemsSource = ModeNames, SelectedIndex = 0 });
        Mount("visibility", new ComboBox { ItemsSource = VisibilityNames, SelectedIndex = 1 });
        foreach (var id in new[] { "name", "leader", "rounds", "conversation" })
            Mount(id, new TextBox());
        var participants = new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 56 };
        Mount("participants", participants);
        foreach (var id in new[] { "status", "catalogue" })
            Mount(id, new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        foreach (var id in new[] { "refresh", "new", "save", "delete", "bind-current" })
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
        SetStatus("Refresh teams to load saved rosters.");
    }

    /// <summary>Sets the conversation "Bind to this conversation" targets. The Chat Space page
    /// supplies its initial conversation; the field stays editable to bind any conversation.</summary>
    public void SetConversationId(Guid? conversationId)
    {
        if (_conversationId != conversationId)
        {
            _conversationId = conversationId;
            _boundSnapshot = null;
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

    /// <summary>Reloads saved teams and the eligible-assistant hint from the canonical owners.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        _busy = true;
        RenderButtons();
        try
        {
            if (_readCoordination is not null && _conversationId is not null)
            {
                try { _boundSnapshot = await _readCoordination(cancellationToken); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _boundSnapshot = null;
                    System.Diagnostics.Debug.WriteLine("Coordination snapshot unavailable during editor refresh: " + error.Message);
                }
            }
            var teams = await _store.ListAsync(cancellationToken);
            _suspendSelection = true;
            try
            {
                var items = teams.Select(team => new TeamItem(
                    team.TeamId.ToString("D"),
                    team.Name + (team.ConversationId is { } bound ? $" · bound to {bound:D}" : ""),
                    team)).ToArray();
                var select = Select("teams");
                select.ItemsSource = items;
                select.SelectedItem = items.FirstOrDefault(item => item.Team.TeamId == _editingTeamId)
                    ?? items.FirstOrDefault();
            }
            finally { _suspendSelection = false; }
            LoadSelectedIntoEditor();
            await RefreshCatalogueHintAsync(cancellationToken);
            if (!_disposed)
                SetStatus(teams.Count == 0
                    ? "No saved teams. Enter a name and participants, then Save team."
                    : $"{teams.Count} saved team(s). Select one to edit it.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!_disposed) SetStatus("Teams unavailable: " + error.Message);
        }
        finally
        {
            _busy = false;
            RenderButtons();
        }
    }

    private async Task RefreshCatalogueHintAsync(CancellationToken cancellationToken)
    {
        AssistantCatalogueObservation catalogue;
        try
        {
            if (_catalogueReader is not null)
                catalogue = await _catalogueReader(cancellationToken);
            else if (_bridgeProvider?.Invoke() is { } bridge)
                catalogue = await bridge.ListAsync(cancellationToken);
            else
            {
                SetCatalogue("Assistant catalogue unavailable here; enter participant identities exactly as namespace:definition.");
                return;
            }
            var eligible = catalogue.Definitions
                .Where(d => d.Kind == ConfiguredIdentityKind.Assistant)
                .Where(d => d.Configuration.Enabled && !d.Configuration.Archived)
                .Select(d => $"{d.Identity.NamespaceId}:{d.Identity.DefinitionId} — {d.Configuration.Name}")
                .ToArray();
            if (eligible.Length > 0)
            {
                SetCatalogue("Eligible Assistants:\n" + string.Join("\n", eligible));
                return;
            }
            var reason = catalogue.HostCapabilities
                .Select(item => item.Reason)
                .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
            SetCatalogue(reason ?? "No eligible Assistants in the catalogue.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            SetCatalogue("Assistant catalogue unavailable: " + error.Message);
        }
    }

    private async Task RunGuardedAsync(string command, CancellationToken cancellationToken)
    {
        if (_busy || _disposed) return;
        _busy = true;
        RenderButtons();
        try
        {
            switch (command)
            {
                case "refresh":
                    await RefreshAsync(cancellationToken);
                    return;
                case "new":
                    ClearEditor();
                    SetStatus("New team — enter a name and participants, then Save team.");
                    break;
                case "bind-current":
                    if (_conversationId is { } current)
                    {
                        Input("conversation").Text = current.ToString("D");
                        SetStatus($"Bound to conversation {current:D} in the editor. Save team to persist the binding.");
                    }
                    else SetStatus("No conversation is open in this Chat Space; enter a conversation Guid manually.");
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
            Guid? bound = null;
            var conversationText = Input("conversation").Text?.Trim() ?? "";
            if (conversationText.Length > 0)
            {
                if (!Guid.TryParse(conversationText, out var parsed))
                {
                    SetStatus("Bound conversation must be a Guid, or empty to leave the team unbound.");
                    return;
                }
                bound = parsed;
            }
            var mode = Enum.Parse<CollaborativeCoordinationMode>(
                ModeNames[Math.Clamp(Select("mode").SelectedIndex, 0, ModeNames.Length - 1)]);
            var visibility = Enum.Parse<AssistantAssistantChatVisibility>(
                VisibilityNames[Math.Clamp(Select("visibility").SelectedIndex, 0, VisibilityNames.Length - 1)]);
            var participants = (Input("participants").Text ?? "")
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var leader = Input("leader").Text?.Trim();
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
            if (draft.ConversationId is { } targetConversation && targetConversation == _conversationId &&
                _readCoordination is not null && _saveCoordination is not null)
            {
                var expected = _boundSnapshot is { } current && current.Conversation.Id == targetConversation
                    ? current
                    : await _readCoordination(cancellationToken);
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
            SetStatus($"Saved '{saved.Name}' (revision {saved.Revision})" +
                (saved.ConversationId is { } boundId ? $" bound to conversation {boundId:D}." : "."));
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
        var deletedBound = _boundSnapshot?.Roster?.TeamId == teamId;
        var removed = await _store.DeleteAsync(teamId, cancellationToken);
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
        _editingTeamId = team.TeamId;
        _editingRevision = team.Revision;
        _editingCreatedAt = team.CreatedAt;
        _suspendSelection = true;
        try
        {
            Input("name").Text = team.Name;
            Input("participants").Text = string.Join("\n", team.ParticipantIds);
            Input("leader").Text = team.LeaderParticipantId ?? "";
            Select("mode").SelectedIndex = Math.Max(0, Array.IndexOf(ModeNames, team.CoordinationMode.ToString()));
            Select("visibility").SelectedIndex = Math.Max(0, Array.IndexOf(VisibilityNames, team.AssistantAssistantVisibility.ToString()));
            Input("rounds").Text = team.MaximumRounds.ToString();
            Input("conversation").Text = team.ConversationId?.ToString("D") ?? "";
        }
        finally { _suspendSelection = false; }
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
            Input("participants").Text = "";
            Input("leader").Text = "";
            Select("mode").SelectedIndex = 0;
            Select("visibility").SelectedIndex = 1;
            Input("rounds").Text = "8";
            Input("conversation").Text = _conversationId?.ToString("D") ?? "";
        }
        finally { _suspendSelection = false; }
    }

    private void RenderButtons()
    {
        if (_disposed) return;
        foreach (var id in new[] { "refresh", "new", "save", "delete", "bind-current" })
            State(_controls[id], "IsEnabled", !_busy);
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
