using Haven.Core;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using Haven.UI.Components;
using HavenOS.Apps.Assistants.Contracts;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Prefabs;

/// <summary>
/// Go's existing response-management surface. Chat uses the compiled attachment
/// menu and the same catalogue search ranking and typed selection requests.
/// </summary>
internal sealed partial class ChatAddMenuSurface : IDisposable
{
    private readonly List<(HavenButton Button, AddMenu.AddMenuAction Action, object Item)> _catalogRows = [];
    private readonly bool _composerOwnsSearch;
    private readonly bool _showThreadSettings;
    private IReadOnlyList<AgentDefinition> _agents = [];
    private IReadOnlyList<AssistantDefinitionSnapshot> _assistants = [];
    private bool _assistantCatalogueAvailable;
    private string _assistantCatalogueUnavailableMessage = "Open Assistants to load the configured list.";
    private IReadOnlyList<CapabilityDefinition> _capabilities = [];
    private IReadOnlyList<PromptDefinition> _instructions = [];
    private IReadOnlyList<ModeDefinition> _apps = [];
    private AddMenu.AddMenuAction? _catalogAction;
    private string _lastSearch = string.Empty;
    private string _externalQuery = string.Empty;
    private bool _searchAll;
    private string _currentAgentName = "No Agent (Default)";
    private ChatActionMode _currentActionMode = ChatActionMode.AllowBasicActions;
    private GenerativeUiResponseMode _currentVisualMode = GenerativeUiResponseMode.Auto;
    private bool _disposed;
    private bool _isOpen;
    private long _assistantCatalogueRequestGeneration;

    public ChatAddMenuSurface(Prefab prefab, bool composerOwnsSearch = false, bool showThreadSettings = true)
    {
        Prefab = prefab ?? throw new ArgumentNullException(nameof(prefab));
        _composerOwnsSearch = composerOwnsSearch;
        _showThreadSettings = showThreadSettings;
        Overlay = prefab.GetComponent<Container>("AddOverlay");
        DismissButton = prefab.GetComponent<HavenButton>("Dismiss");
        MainMenu = prefab.GetComponent<Container>("MainMenu");
        OptionsPanel = prefab.GetComponent<Container>("OptionsPanel");
        CatalogPanel = prefab.GetComponent<Container>("CatalogPanel");
        CatalogBackButton = prefab.GetComponent<HavenButton>("CatalogBack");
        CatalogSearch = prefab.GetComponent<Input>("CatalogSearch");
        CatalogResults = prefab.GetComponent<Container>("CatalogResults");
        MenuTitle = prefab.GetComponent<HavenText>("MenuTitle");
        ToolsHeading = prefab.GetComponent<HavenText>("ToolsHeadingLabel");
        OptionsHeading = prefab.GetComponent<HavenText>("OptionsHeading");
        AttachFilesButton = prefab.GetComponent<HavenButton>("AttachFiles");
        AgentsButton = prefab.GetComponent<HavenButton>("Agents");
        AssistantsButton = prefab.GetComponent<HavenButton>("Assistants");
        InstructionsButton = prefab.GetComponent<HavenButton>("Instructions");
        CapabilitiesButton = prefab.GetComponent<HavenButton>("Capabilities");
        AppsButton = prefab.GetComponent<HavenButton>("Apps");
        AllowActionsButton = prefab.GetComponent<HavenButton>("AllowActions");
        VisualResponsesButton = prefab.GetComponent<HavenButton>("VisualResponses");
        CurrentResponseState = prefab.GetComponent<HavenText>("CurrentResponseState");

        if (_composerOwnsSearch)
        {
            CatalogSearch.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            MenuTitle.Content = "Add";
            ToolsHeading.Content = "Tools";
            AgentsButton.Content = "Specialists";
            InstructionsButton.Content = "Skills";
            CapabilitiesButton.Content = "Plugin";
            AppsButton.Content = "Apps";
            AttachFilesButton.Content = "Files";
        }
        else
        {
            MenuTitle.Content = "Manage Responses";
            ToolsHeading.Content = "Available Tools";
        }
        if (!_showThreadSettings)
        {
            OptionsPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            OptionsHeading.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            AllowActionsButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            VisualResponsesButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            CurrentResponseState.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        }
        if (UsesAttachCategories) InitializeAttachCategories();

        DismissButton.Invoked += OnDismissInvoked;
        CatalogBackButton.Invoked += OnCatalogBackInvoked;
        AttachFilesButton.Invoked += OnAttachFilesInvoked;
        AgentsButton.Invoked += OnAgentsInvoked;
        AssistantsButton.Invoked += OnAssistantsInvoked;
        InstructionsButton.Invoked += OnInstructionsInvoked;
        CapabilitiesButton.Invoked += OnCapabilitiesInvoked;
        AppsButton.Invoked += OnAppsInvoked;
        AllowActionsButton.Invoked += OnAllowActionsInvoked;
        VisualResponsesButton.Invoked += OnVisualResponsesInvoked;
        if (!_composerOwnsSearch || UsesAttachCategories)
            CatalogSearch.Invalidated += OnCatalogSearchInvalidated;
        Hide();
    }

    public Prefab Prefab { get; }
    public Container Overlay { get; }
    public HavenButton DismissButton { get; }
    public Container MainMenu { get; }
    public Container OptionsPanel { get; }
    public Container CatalogPanel { get; }
    public HavenButton CatalogBackButton { get; }
    public Input CatalogSearch { get; }
    public Container CatalogResults { get; }
    public HavenText MenuTitle { get; }
    public HavenText ToolsHeading { get; }
    public HavenText OptionsHeading { get; }
    public HavenButton AttachFilesButton { get; }
    public HavenButton AgentsButton { get; }
    public HavenButton AssistantsButton { get; }
    public HavenButton InstructionsButton { get; }
    public HavenButton CapabilitiesButton { get; }
    public HavenButton AppsButton { get; }
    public HavenButton AllowActionsButton { get; }
    public HavenButton VisualResponsesButton { get; }
    public HavenText CurrentResponseState { get; }

    public event EventHandler<AddMenu.AddMenuAction>? AddActionSelected;
    public event EventHandler<AddMenuSelection>? CatalogItemSelected;
    public event EventHandler? AssistantCatalogueRequested;
    /// <summary>Raised after the shared surface has become hidden, including when an item or the
    /// authored dismiss control closes it. Hosts may use this to retire an external popup layer.</summary>
    public event EventHandler? Dismissed;
    public bool IsOpen => _isOpen;
    public bool IsAssistantCatalogueOpen => _isOpen && _catalogAction == AddMenu.AddMenuAction.Assistant;
    public long AssistantCatalogueRequestGeneration => _assistantCatalogueRequestGeneration;

    public void SetCatalogue(
        IReadOnlyList<AgentDefinition> agents,
        IReadOnlyList<CapabilityDefinition> capabilities,
        IReadOnlyList<PromptDefinition> instructions,
        IReadOnlyList<ModeDefinition> apps)
    {
        _agents = (agents ?? []).Where(item => item.IsEnabled).OrderBy(item => item.Name).ToArray();
        _capabilities = (capabilities ?? []).Where(item => item.IsEnabled && item.IsAttachable).OrderBy(item => item.Name).ToArray();
        _instructions = (instructions ?? []).Where(item => item.IsEnabled && PromptCatalog.IsSkill(item)).OrderBy(item => item.Name).ToArray();
        _apps = (apps ?? []).Where(item => item.IsEnabled).OrderBy(item => item.Name).ToArray();
        if (_catalogAction is not null || _searchAll) RebuildCatalogue();
    }

    public void SetAssistantCatalogue(IReadOnlyList<AssistantDefinitionSnapshot>? assistants, string? unavailableMessage = null)
    {
        _assistantCatalogueAvailable = assistants is not null;
        _assistantCatalogueUnavailableMessage = assistants is null
            ? string.IsNullOrWhiteSpace(unavailableMessage) ? "Open Assistants to load the configured list." : unavailableMessage.Trim()
            : string.Empty;
        _assistants = (assistants ?? []).Where(item => item.Kind == ConfiguredIdentityKind.Assistant)
            .OrderBy(item => item.Configuration.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_catalogAction == AddMenu.AddMenuAction.Assistant || _searchAll) RebuildCatalogue();
    }

    public void SetResponseState(string agentName, ChatActionMode actionMode, GenerativeUiResponseMode visualMode)
    {
        _currentAgentName = string.IsNullOrWhiteSpace(agentName) ? "No Agent (Default)" : agentName.Trim();
        _currentActionMode = actionMode;
        _currentVisualMode = visualMode;
        var agent = _currentAgentName.Equals("No Agent (Default)", StringComparison.OrdinalIgnoreCase)
            ? "Default agent"
            : _currentAgentName;
        CurrentResponseState.Content = $"{agent} · {ActionModeSummary(_currentActionMode)} · {VisualModeSummary(_currentVisualMode)}";
        AgentsButton.Accessibility.Description = "Current agent: " + _currentAgentName;
        AllowActionsButton.Accessibility.Description = "Current setting: " + ActionModeSummary(_currentActionMode);
        VisualResponsesButton.Accessibility.Description = "Current setting: " + VisualModeSummary(_currentVisualMode);
        if (_catalogAction is not null || _searchAll) RebuildCatalogue();
        if (UsesAttachCategories) RefreshAttachDisclosures();
    }

    public void Show()
    {
        ResetComposerQueryNavigation();
        ResetComposerQueryResults();
        _assistantCatalogueRequestGeneration++;
        _isOpen = true;
        _catalogAction = null;
        _searchAll = false;
        _externalQuery = string.Empty;
        MainMenu.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        CatalogPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        CatalogBackButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Overlay.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        if (UsesAttachCategories) ShowAttachCategories();
    }

    public void Hide()
    {
        var wasOpen = _isOpen;
        if (wasOpen) _assistantCatalogueRequestGeneration++;
        _isOpen = false;
        _catalogAction = null;
        _searchAll = false;
        _lastSearch = string.Empty;
        _externalQuery = string.Empty;
        ResetComposerQueryNavigation();
        ResetComposerQueryResults();
        CatalogSearch.Text = string.Empty;
        CatalogPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        MainMenu.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        Overlay.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        if (UsesAttachCategories) CloseAttachCategories();
        if (wasOpen) Dismissed?.Invoke(this, EventArgs.Empty);
    }

    public void ShowMentionSearch(string? query)
    {
        if (!_composerOwnsSearch)
        {
            Show();
            FilterCatalogue(query);
            return;
        }

        _isOpen = true;
        _catalogAction = null;
        _searchAll = true;
        _externalQuery = query?.Trim() ?? string.Empty;
        if (UsesAttachCategories) ShowMentionCatalogue();
        CatalogSearch.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        CatalogBackButton.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        MainMenu.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        CatalogPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        Overlay.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        RebuildCatalogue();
    }

    public void FilterCatalogue(string? query)
    {
        if (_composerOwnsSearch)
        {
            ShowMentionSearch(query);
            return;
        }
        CatalogSearch.Text = query ?? string.Empty;
        RebuildCatalogue();
    }

    private void OpenCatalogue(AddMenu.AddMenuAction action)
    {
        if (UsesAttachCategories && IsAttachCategory(action))
        {
            ToggleAttachCategory(action);
            return;
        }
        _catalogAction = action;
        _searchAll = false;
        _externalQuery = string.Empty;
        _lastSearch = string.Empty;
        CatalogSearch.Text = string.Empty;
        CatalogSearch.Placeholder = action switch
        {
            AddMenu.AddMenuAction.Agent => "Search Specialists",
            AddMenu.AddMenuAction.Assistant => "Search Assistants",
            AddMenu.AddMenuAction.Instruction => "Search Skills",
            AddMenu.AddMenuAction.Capability => "Search Plugins",
            _ => "Search"
        };
        CatalogSearch.SetValue(
            HavenProperties.Visibility,
            !_composerOwnsSearch && action is not (AddMenu.AddMenuAction.AllowActions or AddMenu.AddMenuAction.VisualResponses)
                ? HavenVisibility.Visible
                : HavenVisibility.Collapsed);
        CatalogBackButton.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        MainMenu.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        CatalogPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        RebuildCatalogue();
    }

    private void OnCatalogBackInvoked(object? sender, EventArgs e)
    {
        _catalogAction = null;
        _searchAll = false;
        _externalQuery = string.Empty;
        _lastSearch = string.Empty;
        CatalogSearch.Text = string.Empty;
        CatalogPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        MainMenu.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        if (UsesAttachCategories) ShowAttachCategories();
    }

    private void RebuildCatalogue()
    {
        ResetComposerQueryResults();
        foreach (var child in CatalogResults.Children.ToArray()) CatalogResults.Remove(child);
        _catalogRows.Clear();
        var query = ((_searchAll && _composerOwnsSearch) || ComposerQueryEnabled ? _externalQuery : CatalogSearch.Text).Trim();
        if (_searchAll)
        {
            RebuildMentionSearch(query);
            return;
        }
        if (_catalogAction is null) return;
        switch (_catalogAction.Value)
        {
            case AddMenu.AddMenuAction.File:
                AddFileSourceRows(query);
                break;
            case AddMenu.AddMenuAction.Agent:
                if (!UsesAttachCategories) AddCatalogHeading("Current: " + _currentAgentName);
                AddCatalogRows(AddMenu.AddMenuAction.Agent, _agents.Where(item => Matches(item.Name, item.Description, query)), item => item.Name, item => item.Description);
                break;
            case AddMenu.AddMenuAction.Assistant:
                if (!_assistantCatalogueAvailable)
                {
                    AddCatalogHeading(_assistantCatalogueUnavailableMessage);
                    AddOpenAssistantsRow();
                    break;
                }
                if (_assistants.Count == 0)
                {
                    AddCatalogHeading("No configured Assistants");
                    AddOpenAssistantsRow();
                    break;
                }
                var matchingAssistants = _assistants.Where(item => Matches(
                    item.Configuration.Name, item.Configuration.Description, query)).ToArray();
                if (matchingAssistants.Length == 0)
                {
                    AddCatalogHeading("No matching Assistants");
                    break;
                }
                AddCatalogHeading("Open in Assistants");
                AddAssistantRows(matchingAssistants);
                break;
            case AddMenu.AddMenuAction.Capability:
                AddCatalogRows(AddMenu.AddMenuAction.Capability, _capabilities.Where(item => Matches(item.Name, item.Description, query)), item => item.Name, item => item.Description);
                if (UsesAttachCategories)
                    AddCatalogRows(AddMenu.AddMenuAction.App, _apps.Where(item => !CapabilityNames.Contains(item.Name) && Matches(item.Name, item.Description, query)), item => item.Name, item => item.Description);
                break;
            case AddMenu.AddMenuAction.Instruction:
                AddCatalogRows(AddMenu.AddMenuAction.Instruction, _instructions.Where(item => Matches(item.Name, item.Description, query)), item => item.Name, item => item.Description);
                break;
            case AddMenu.AddMenuAction.App:
                AddCatalogRows(AddMenu.AddMenuAction.App, _apps.Where(item => Matches(item.Name, item.Description, query)), item => item.Name, item => item.Description);
                break;
            case AddMenu.AddMenuAction.AllowActions:
                AddModeRow("Allow All Actions", AddMenu.AddMenuAction.AllowActions, ChatActionMode.AllowAllActions);
                AddModeRow("Allow Basic Actions (Default)", AddMenu.AddMenuAction.AllowActions, ChatActionMode.AllowBasicActions);
                AddModeRow("Just Chat", AddMenu.AddMenuAction.AllowActions, ChatActionMode.JustChat);
                break;
            case AddMenu.AddMenuAction.VisualResponses:
                AddModeRow("Always Visual", AddMenu.AddMenuAction.VisualResponses, GenerativeUiResponseMode.AlwaysVisual);
                AddModeRow("Prefer Visual", AddMenu.AddMenuAction.VisualResponses, GenerativeUiResponseMode.PreferVisual);
                AddModeRow("Auto (Default)", AddMenu.AddMenuAction.VisualResponses, GenerativeUiResponseMode.Auto);
                AddModeRow("Prefer Text", AddMenu.AddMenuAction.VisualResponses, GenerativeUiResponseMode.PreferText);
                AddModeRow("Always Text", AddMenu.AddMenuAction.VisualResponses, GenerativeUiResponseMode.AlwaysText);
                break;
        }
        if (UsesAttachCategories && CatalogResults.Children.Count == 0)
            AddCatalogHeading(string.IsNullOrWhiteSpace(query) ? "No available items in this category." : "No matching items.");
    }

    private void AddCatalogRows<T>(
        AddMenu.AddMenuAction action,
        IEnumerable<T> items,
        Func<T, string> label,
        Func<T, string> description)
        where T : notnull
    {
        foreach (var item in items)
        {
            var button = MenuButton(label(item), 260, IconFor(action));
            button.Accessibility.Description = description(item);
            var boxed = (object)item;
            if (UsesAttachCategories)
                button.Accessibility.Description = ContextDescription(boxed, button.Accessibility.Description);
            button.Invoked += (_, _) => SelectCatalogue(new AddMenuSelection(action, boxed), button);
            _catalogRows.Add((button, action, boxed));
            AddResultRow(button, action, boxed);
        }
    }

    private void AddAssistantRows(IEnumerable<AssistantDefinitionSnapshot> assistants)
    {
        foreach (var assistant in assistants)
        {
            var button = MenuButton(assistant.Configuration.Name, 260, "chat");
            button.Accessibility.Description = AssistantDescription(assistant.Configuration.Description);
            var boxed = (object)assistant;
            button.Invoked += (_, _) => SelectCatalogue(new AddMenuSelection(AddMenu.AddMenuAction.Assistant, boxed), button);
            _catalogRows.Add((button, AddMenu.AddMenuAction.Assistant, boxed));
            AddResultRow(button, AddMenu.AddMenuAction.Assistant, boxed);
        }
    }

    private void AddModeRow(string label, AddMenu.AddMenuAction action, object item)
    {
        var button = MenuButton(label, 260, IconFor(action));
        button.Invoked += (_, _) => SelectCatalogue(new AddMenuSelection(action, item), button);
        _catalogRows.Add((button, action, item));
        AddResultRow(button, action, item);
    }

    private void AddCatalogHeading(string text)
    {
        var heading = new HavenText(text) { Level = TextLevel.Caption };
        heading.SetValue(HavenProperties.FontWeight, 700);
        heading.SetValue(HavenProperties.Foreground, "TextSecondary");
        CatalogResults.Add(heading);
    }

    private void AddOpenAssistantsRow()
    {
        var button = MenuButton("Open Assistants", 260, "chat");
        button.Accessibility.Description = "Open the Assistants workspace to create or choose an Assistant.";
        button.Invoked += (_, _) => SelectCatalogue(new AddMenuSelection(
            AddMenu.AddMenuAction.Assistant, OpenAssistantsRequest.Instance), button);
        AddResultRow(button, AddMenu.AddMenuAction.Assistant, OpenAssistantsRequest.Instance);
    }

    // Names exposed as attachable capabilities; the same apps also arrive as modes and
    // must not be listed a second time in merged catalogues.
    private HashSet<string> CapabilityNames => _capabilities
        .Select(item => item.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void RebuildMentionSearch(string query)
    {
        var candidates = new List<(AddMenu.AddMenuAction Action, object Item, string Name, string Description, int Score)>();

        void AddCandidates<T>(AddMenu.AddMenuAction action, IEnumerable<T> items, Func<T, string> name, Func<T, string> description)
            where T : notnull
        {
            foreach (var item in items)
            {
                var label = name(item);
                var detail = description(item);
                var score = SearchScore(label, detail, query);
                if (score >= 0) candidates.Add((action, item, label, detail, score));
            }
        }

        AddCandidates(AddMenu.AddMenuAction.Agent, _agents, item => item.Name, item => item.Description);
        AddCandidates(AddMenu.AddMenuAction.Assistant, _assistants,
            item => item.Configuration.Name, item => item.Configuration.Description);
        AddCandidates(AddMenu.AddMenuAction.Capability, _capabilities, item => item.Name, item => item.Description);
        AddCandidates(AddMenu.AddMenuAction.Instruction, _instructions, item => item.Name, item => item.Description);
        // Capabilities are discovered per app, so the same app also appears as a mode:
        // listing both shows two identical rows (e.g. two "Build" entries). The merged
        // catalogue keeps the capability row and drops the duplicate app row.
        AddCandidates(AddMenu.AddMenuAction.App, _apps.Where(item => !CapabilityNames.Contains(item.Name)),
            item => item.Name, item => item.Description);

        if (SearchScore("Files", "Attach files from this device", query) >= 0)
        {
            var files = MenuButton("Files", 260, "file");
            files.Accessibility.Description = "Attach files from this device";
            files.Invoked += OnChooseFilesInvoked;
            AddResultRow(files, AddMenu.AddMenuAction.File, null);
        }

        // One visible row per label: the same name can arrive from several catalogues
        // (e.g. an instruction and an app both named "Build") and identical rows are
        // indistinguishable to the user. Keep the highest-scored row per name.
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Files" };
        foreach (var candidate in candidates
                     .OrderByDescending(item => item.Score)
                     .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                     .Take(30))
        {
            if (!seenNames.Add(candidate.Name)) continue;
            var button = MenuButton(candidate.Name, 260, IconFor(candidate.Action));
            button.Accessibility.Description = candidate.Action == AddMenu.AddMenuAction.Assistant
                ? AssistantDescription(candidate.Description)
                : UsesAttachCategories ? ContextDescription(candidate.Item, candidate.Description) : candidate.Description;
            var selection = new AddMenuSelection(candidate.Action, candidate.Item);
            button.Invoked += (_, _) => SelectCatalogue(selection, button);
            _catalogRows.Add((button, candidate.Action, candidate.Item));
            AddResultRow(button, candidate.Action, candidate.Item);
        }

        if (CatalogResults.Children.Count == 0)
            AddCatalogHeading("No matching attachments");
    }

    internal static int SearchScore(string name, string description, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 100;
        var q = NormalizeSearchText(query);
        var n = NormalizeSearchText(name);
        var d = NormalizeSearchText(description);
        if (q.Length == 0) return 100;
        if (n.Equals(q, StringComparison.Ordinal)) return 1000;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 850 - Math.Min(100, n.Length - q.Length);
        if (n.Contains(q, StringComparison.Ordinal)) return 700;
        if (d.Contains(q, StringComparison.Ordinal)) return 520;

        foreach (var word in (name + " " + description).Split([' ', '-', '_', '/', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalizedWord = NormalizeSearchText(word);
            if (normalizedWord.StartsWith(q, StringComparison.Ordinal)) return 650;
            var wordDistance = LevenshteinDistance(q, normalizedWord);
            var wordThreshold = q.Length <= 3 ? 1 : Math.Max(2, q.Length / 3);
            if (wordDistance <= wordThreshold) return 430 - wordDistance * 30;
        }

        var prefixLength = Math.Min(n.Length, Math.Max(q.Length, Math.Min(n.Length, q.Length + 2)));
        var prefix = n[..prefixLength];
        var distance = LevenshteinDistance(q, prefix);
        var threshold = q.Length <= 3 ? 1 : Math.Max(2, q.Length / 3);
        return distance <= threshold ? 400 - distance * 30 : -1;
    }

    private static string NormalizeSearchText(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static int LevenshteinDistance(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    private void SelectCatalogue(AddMenuSelection selection, HavenButton source)
    {
        if (_disposed || !_isOpen || ComposerQueryEnabled && !OwnsComposerQueryResult(source, selection.Kind, selection.Item)) return;
        void Apply(Func<bool> canPublish)
        {
            Hide();
            // Close/focus callbacks may retire this owner or open another menu.
            // Admit the original row again before it reaches a resource owner.
            if (_disposed || _isOpen || !canPublish()) return;
            CatalogItemSelected?.Invoke(this, selection);
        }
        if (ComposerQueryEnabled) ExecuteComposerSelection!(selection.Kind, selection.Item, Apply);
        else Apply(static () => true);
    }

    private static HavenButton MenuButton(string label, double width, string iconKey)
    {
        var button = new HavenButton { Content = label, IconKey = iconKey, Variant = ButtonVariant.Ghost };
        button.Accessibility.AccessibleName = label;
        button.SetValue(HavenProperties.Width, HavenLength.Px(width));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 9px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        button.SetValue(HavenProperties.FontSize, 12d);
        button.SetValue(HavenProperties.FontWeight, 500);
        return button;
    }

    private static string IconFor(AddMenu.AddMenuAction action) => action switch
    {
        AddMenu.AddMenuAction.File => "file",
        AddMenu.AddMenuAction.Agent => "agents",
        AddMenu.AddMenuAction.Assistant => "chat",
        AddMenu.AddMenuAction.Instruction => "skills",
        AddMenu.AddMenuAction.Capability => "plugin",
        AddMenu.AddMenuAction.App => "apps",
        AddMenu.AddMenuAction.AllowActions => "bolt",
        AddMenu.AddMenuAction.VisualResponses => "browse",
        _ => "plus"
    };

    private static string AssistantDescription(string description) =>
        string.IsNullOrWhiteSpace(description)
            ? "Open this Assistant and its main conversation."
            : description.Trim() + " Open this Assistant and its main conversation.";

    internal sealed record OpenAssistantsRequest
    {
        public static OpenAssistantsRequest Instance { get; } = new();
        private OpenAssistantsRequest() { }
    }

    private static string ActionModeSummary(ChatActionMode mode) => mode switch
    {
        ChatActionMode.AllowAllActions => "All actions",
        ChatActionMode.JustChat => "Just chat",
        _ => "Basic actions"
    };

    private static string VisualModeSummary(GenerativeUiResponseMode mode) => mode switch
    {
        GenerativeUiResponseMode.AlwaysVisual => "Always visual",
        GenerativeUiResponseMode.PreferVisual => "Prefer visual",
        GenerativeUiResponseMode.PreferText => "Prefer text",
        GenerativeUiResponseMode.AlwaysText => "Always text",
        _ => "Auto"
    };

    private static bool Matches(string name, string description, string query) =>
        string.IsNullOrWhiteSpace(query)
        || name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || description.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void OnDismissInvoked(object? sender, EventArgs e) => Hide();
    private void OnAttachFilesInvoked(object? sender, EventArgs e)
    {
        if (UsesAttachCategories) OpenCatalogue(AddMenu.AddMenuAction.File);
        else OnChooseFilesInvoked(sender, e);
    }
    private void OnChooseFilesInvoked(object? sender, EventArgs e)
    {
        if (_disposed || !_isOpen || ComposerQueryEnabled &&
            (sender is not HavenButton source || !OwnsComposerQueryResult(source, AddMenu.AddMenuAction.File, null))) return;
        void Apply(Func<bool> canPublish)
        {
            Hide();
            if (_disposed || _isOpen || !canPublish()) return;
            AddActionSelected?.Invoke(this, AddMenu.AddMenuAction.File);
        }
        if (ComposerQueryEnabled) ExecuteComposerSelection!(AddMenu.AddMenuAction.File, null, Apply);
        else Apply(static () => true);
    }
    private void OnAgentsInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.Agent);
    private void OnAssistantsInvoked(object? sender, EventArgs e)
    {
        OpenCatalogue(AddMenu.AddMenuAction.Assistant);
        if (_catalogAction != AddMenu.AddMenuAction.Assistant) return;
        _assistantCatalogueRequestGeneration++;
        AssistantCatalogueRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnInstructionsInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.Instruction);
    private void OnCapabilitiesInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.Capability);
    private void OnAppsInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.App);
    private void OnAllowActionsInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.AllowActions);
    private void OnVisualResponsesInvoked(object? sender, EventArgs e) => OpenCatalogue(AddMenu.AddMenuAction.VisualResponses);

    private void OnCatalogSearchInvalidated(object? sender, EventArgs e)
    {
        var next = CatalogSearch.Text;
        if (next == _lastSearch) return;
        _lastSearch = next;
        if (_catalogAction is not null || _searchAll) RebuildCatalogue();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DismissButton.Invoked -= OnDismissInvoked;
        CatalogBackButton.Invoked -= OnCatalogBackInvoked;
        AttachFilesButton.Invoked -= OnAttachFilesInvoked;
        AgentsButton.Invoked -= OnAgentsInvoked;
        AssistantsButton.Invoked -= OnAssistantsInvoked;
        InstructionsButton.Invoked -= OnInstructionsInvoked;
        CapabilitiesButton.Invoked -= OnCapabilitiesInvoked;
        AppsButton.Invoked -= OnAppsInvoked;
        AllowActionsButton.Invoked -= OnAllowActionsInvoked;
        VisualResponsesButton.Invoked -= OnVisualResponsesInvoked;
        if (!_composerOwnsSearch || UsesAttachCategories)
            CatalogSearch.Invalidated -= OnCatalogSearchInvalidated;
        _catalogRows.Clear();
        ResetComposerQueryResults();
        ExecuteComposerSelection = null;
        AttachCategoryChanged = null;
    }
}
