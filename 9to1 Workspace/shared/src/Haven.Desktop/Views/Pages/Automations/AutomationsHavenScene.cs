using Haven.Application.Automations;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Automations;

internal sealed record AutomationsWorkflowCard(
    Guid Id, string Name, string Description, bool IsEnabled, bool HasSchedule, string ScheduleDetail);

internal sealed record AutomationsScheduledCard(
    Guid Id, string Name, string Detail, bool IsEnabled)
{
    internal string? GraphReviewNotice { get; init; }
}

internal sealed record AutomationsRunCard(
    Guid AutomationId, string Name, string Status, string Detail, bool IsActive);

/// <summary>All visible Automations UI. Avalonia only hosts this scene through one HavenSceneControl.</summary>
internal sealed partial class AutomationsHavenScene : IDisposable
{
    private enum DashboardSection { Running, Scheduled, Library, History }

    private readonly List<AutomationsWorkflowCard> _workflows = [];
    private readonly List<AutomationsScheduledCard> _scheduled = [];
    private readonly List<AutomationsRunCard> _runs = [];
    private readonly List<AutomationGraphHistoryEntry> _graphHistory = [];
    private DashboardSection _section = DashboardSection.Running;
    private string _query = string.Empty;
    private bool _disposed;
    private bool _buildingScene = true;
    private long _dashboardEpoch;
    private readonly string? _definitionWriteRefusal;
    private readonly Action<Action>? _originalCallbackOwner;
    private readonly Action? _demandOriginalPublication;
    private readonly Func<bool>? _canConfirmLocalDiscard;
    private readonly bool _opensOriginalTaskDashboard;

    public AutomationsHavenScene() : this(null) { }

    internal AutomationsHavenScene(string? definitionWriteRefusal)
        : this(definitionWriteRefusal, null, null, null) { }

    internal AutomationsHavenScene(string? definitionWriteRefusal, Action<Action>? originalCallbackOwner,
        Action? demandOriginalPublication, Func<bool>? canConfirmLocalDiscard)
        : this(definitionWriteRefusal, originalCallbackOwner, demandOriginalPublication, canConfirmLocalDiscard, false) { }

    internal AutomationsHavenScene(string? definitionWriteRefusal, Action<Action>? originalCallbackOwner,
        Action? demandOriginalPublication, Func<bool>? canConfirmLocalDiscard, bool opensOriginalTaskDashboard)
    {
        _definitionWriteRefusal = definitionWriteRefusal;
        _originalCallbackOwner = originalCallbackOwner;
        _demandOriginalPublication = demandOriginalPublication;
        _canConfirmLocalDiscard = canConfirmLocalDiscard;
        _opensOriginalTaskDashboard = opensOriginalTaskDashboard;
        Root = new Page { Name = "Automations.Root", Layout = HavenLayout.Overlay };
        Root.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        Root.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        Root.SetValue(HavenProperties.Background, "Surface");
        Root.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);

        DashboardLayer = BuildDashboard();
        Root.Add(DashboardLayer);
        EditorLayer = BuildEditor();
        Root.Add(EditorLayer);
        NodePickerLayer = BuildNodePicker();
        Root.Add(NodePickerLayer);

        SetVisible(EditorLayer, false);
        SetVisible(NodePickerLayer, false);
        RefreshDashboard();
        _buildingScene = false;
    }

    private void OwnOriginalCallback(Action callback)
    {
        if (_disposed) return;
        if (_buildingScene || _originalCallbackOwner is null) callback();
        else _originalCallbackOwner(callback);
    }
    private void DemandOriginalPublication()
    {
        if (!_buildingScene) _demandOriginalPublication?.Invoke();
    }
    internal long DashboardEpoch => Volatile.Read(ref _dashboardEpoch);
    internal bool IsCurrentDashboard(long epoch) => !_disposed && DashboardLayer is not null &&
        DashboardLayer.GetValue(HavenProperties.Visibility) == HavenVisibility.Visible && epoch == DashboardEpoch;

    public Page Root { get; }
    public Container DashboardLayer { get; }
    public Container EditorLayer { get; private set; } = null!;
    public Container NodePickerLayer { get; private set; } = null!;
    public Input SearchInput { get; private set; } = null!;
    public HavenText StatusText { get; private set; } = null!;
    public Container DashboardContent { get; private set; } = null!;
    public HavenButton RunningTab { get; private set; } = null!;
    public HavenButton HistoryTab { get; private set; } = null!;
    public HavenButton ScheduledTab { get; private set; } = null!;
    public HavenButton LibraryTab { get; private set; } = null!;
    public HavenButton WorkflowsTab => LibraryTab;

    public event EventHandler? RefreshRequested;
    public event EventHandler? OpenTasksRequested;
    public event EventHandler? NewWorkflowRequested;
    public event Action<Guid>? RunWorkflowRequested;
    public event Action<Guid>? EditWorkflowRequested;
    public event Action<Guid>? TestWorkflowRequested;
    public event Action<Guid>? DeleteWorkflowRequested;
    public event Action<Guid, bool>? SetWorkflowEnabledRequested;
    public event Action<Guid>? OpenScheduledRequested;

    public void SetDashboardData(
        IEnumerable<AutomationsWorkflowCard> workflows,
        IEnumerable<AutomationsScheduledCard> scheduled,
        IEnumerable<AutomationsRunCard> runs,
        IEnumerable<AutomationGraphHistoryEntry> graphHistory)
    {
        DemandOriginalPublication();
        _workflows.Clear();
        _workflows.AddRange(workflows ?? []);
        DemandOriginalPublication();
        _scheduled.Clear();
        _scheduled.AddRange(scheduled ?? []);
        _runs.Clear();
        _runs.AddRange(runs ?? []);
        _graphHistory.Clear();
        _graphHistory.AddRange(graphHistory ?? []);
        DemandOriginalPublication();
        RefreshDashboard();
        DemandOriginalPublication();
    }

    public void SetStatus(string text, bool isError = false)
    {
        DemandOriginalPublication();
        StatusText.Content = text ?? string.Empty;
        StatusText.SetValue(HavenProperties.Foreground, isError ? "Danger" : "TextSecondary");
        // The editor is a separate visible layer: keep the real result/error in sight.
        DemandOriginalPublication();
        _editorStatus.Content = StatusText.Content;
        _editorStatus.SetValue(HavenProperties.Foreground, isError ? "Danger" : "TextSecondary");
        DemandOriginalPublication();
    }

    public void ShowDashboard()
    {
        DemandOriginalPublication();
        if (_originalCallbackOwner is not null && HasDirtyOriginalEditor)
        {
            SetStatus(DirtyEditorStatus, true);
            return;
        }
        ShowDashboardCore();
    }

    private void ShowDashboardCore()
    {
        AdvanceEditorEpoch();
        _editorBaseline = null;
        CloseNodePicker();
        SetVisible(EditorLayer, false);
        SetVisible(DashboardLayer, true);
        RefreshDashboard();
        DemandOriginalPublication();
    }

    private Container BuildDashboard()
    {
        var layer = new Container { Name = "Automations.Dashboard", Layout = HavenLayout.Grid, Columns = "232px 1fr", Rows = "1fr" };
        layer.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        layer.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        layer.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        var main = new Container { Name = "Automations.Dashboard.Main", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto Auto Auto 1fr" };
        main.SetValue(HavenProperties.Column, 1);
        main.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        main.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        main.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        main.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        var rail = new Container { Name = "Automations.Dashboard.Rail", Layout = HavenLayout.Vertical };
        rail.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        rail.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        rail.SetValue(HavenProperties.Background, "SurfaceRaised");
        rail.SetValue(HavenProperties.Padding, HavenThickness.Parse("16px 12px"));
        rail.SetValue(HavenProperties.Gap, HavenLength.Px(16));
        rail.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        rail.Add(Heading(null, "Automations", TextLevel.H2));
        layer.Add(rail);
        layer.Add(main);

        var header = new Container { Name = "Automations.Header", Layout = HavenLayout.Vertical };
        header.SetValue(HavenProperties.Padding, HavenThickness.Parse("12px 20px"));
        header.SetValue(HavenProperties.MinHeight, HavenLength.Px(64));
        header.SetValue(HavenProperties.Background, "SurfaceRaised");
        header.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        header.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        var copy = new Container { Layout = HavenLayout.Vertical };
        copy.SetValue(HavenProperties.Gap, HavenLength.Px(3));
        copy.Add(Heading("Automations.Title", "Automations", TextLevel.H1));
        copy.Add(Muted("Automations.Subtitle", _definitionWriteRefusal is null
            ? "Build, schedule, test, and inspect reusable workflows as typed node graphs."
            : "Inspect, test and explicitly run existing workflows."));
        if (_definitionWriteRefusal is not null) copy.Add(Muted(null, _definitionWriteRefusal));
        header.Add(copy);

        var refresh = ActionButton("Automations.Refresh", "Refresh", ButtonVariant.Ghost, (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty));
        var headerActions = new Container { Layout = HavenLayout.Wrap };
        headerActions.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        headerActions.Add(refresh);
        var oneTime = ActionButton("Automations.OpenTasks", _opensOriginalTaskDashboard ? "Open Tasks" : "One-time task",
            ButtonVariant.Secondary, (_, _) => OpenTasksRequested?.Invoke(this, EventArgs.Empty));
        headerActions.Add(oneTime);
        headerActions.Add(ActionButton("Automations.New", _definitionWriteRefusal is null ? "+ New workflow" : "Test new graph",
            ButtonVariant.Primary, (_, _) => NewWorkflowRequested?.Invoke(this, EventArgs.Empty)));
        header.Add(headerActions);
        main.Add(header);

        var tabs = new Container { Name = "Automations.Tabs", Layout = HavenLayout.Vertical };
        tabs.SetValue(HavenProperties.Gap, HavenLength.Px(5));
        RunningTab = ActionButton("Automations.Tab.Running", "Running", ButtonVariant.Primary, (_, _) => SelectSection(DashboardSection.Running));
        HistoryTab = ActionButton("Automations.Tab.History", "History", ButtonVariant.Tertiary, (_, _) => SelectSection(DashboardSection.History));
        ScheduledTab = ActionButton("Automations.Tab.Scheduled", "Scheduled", ButtonVariant.Tertiary, (_, _) => SelectSection(DashboardSection.Scheduled));
        LibraryTab = ActionButton("Automations.Tab.Library", "Library", ButtonVariant.Tertiary, (_, _) => SelectSection(DashboardSection.Library));
        foreach (var tab in new[] { RunningTab, ScheduledTab, LibraryTab, HistoryTab })
        {
            tab.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            tabs.Add(tab);
        }
        rail.Add(tabs);

        SearchInput = new Input { Name = "Automations.Search", Placeholder = "Search workflows, schedules and runs" };
        SearchInput.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        SearchInput.SetValue(HavenProperties.MinHeight, HavenLength.Px(36));
        SearchInput.SetValue(HavenProperties.Margin, HavenThickness.Parse("0px 20px"));
        SearchInput.SetValue(HavenProperties.Row, 1);
        SearchInput.Invalidated += OnSearchInvalidated;
        main.Add(SearchInput);

        StatusText = Muted("Automations.Status", string.Empty);
        StatusText.SetValue(HavenProperties.MinHeight, HavenLength.Px(20));
        StatusText.SetValue(HavenProperties.Row, 2);
        StatusText.SetValue(HavenProperties.Margin, HavenThickness.Parse("0px 20px"));
        main.Add(StatusText);

        DashboardContent = new Container { Name = "Automations.Dashboard.Content", Layout = HavenLayout.Vertical };
        DashboardContent.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        DashboardContent.SetValue(HavenProperties.Row, 3);
        DashboardContent.SetValue(HavenProperties.Height, HavenLength.Percent(100));
        DashboardContent.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 20px 24px 20px"));
        DashboardContent.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        DashboardContent.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        main.Add(DashboardContent);
        return layer;
    }

    private void SelectSection(DashboardSection section)
    {
        _section = section;
        RefreshDashboard();
    }

    private void RefreshDashboard()
    {
        DemandOriginalPublication();
        if (DashboardContent is null) return;
        Interlocked.Increment(ref _dashboardEpoch);
        RunningTab.Variant = _section == DashboardSection.Running ? ButtonVariant.Primary : ButtonVariant.Tertiary;
        HistoryTab.Variant = _section == DashboardSection.History ? ButtonVariant.Primary : ButtonVariant.Tertiary;
        ScheduledTab.Variant = _section == DashboardSection.Scheduled ? ButtonVariant.Primary : ButtonVariant.Tertiary;
        LibraryTab.Variant = _section == DashboardSection.Library ? ButtonVariant.Primary : ButtonVariant.Tertiary;
        Clear(DashboardContent);

        switch (_section)
        {
            case DashboardSection.Running:
                RenderRunning();
                break;
            case DashboardSection.Scheduled:
                RenderScheduled();
                break;
            case DashboardSection.Library:
                RenderLibrary();
                break;
            default:
                RenderHistory();
                break;
        }
    }

    private void RenderRunning()
    {
        DashboardContent.Add(Heading("Automations.Running.Title", "Running now", TextLevel.H2));
        var active = _runs.Where(item => item.IsActive && Matches(item.Name, item.Detail, item.Status)).ToArray();
        if (active.Length == 0)
        {
            DashboardContent.Add(EmptyCard("Automations.Running.Empty", "Nothing is running", "Pending and active scheduled graph runs appear here."));
            return;
        }
        foreach (var run in active) DashboardContent.Add(BuildRunCard(run));
    }

    private void RenderHistory()
    {
        DashboardContent.Add(Heading("Automations.History.Title", "Automation history", TextLevel.H2));
        var persisted = _runs.Where(item => !item.IsActive && Matches(item.Name, item.Detail, item.Status)).ToArray();
        foreach (var run in persisted) DashboardContent.Add(BuildRunCard(run));
        var graph = _graphHistory.Where(entry => Matches(entry.WorkflowName, entry.FailureMessage ?? string.Empty, entry.Mode.ToString())).ToArray();
        foreach (var entry in graph) DashboardContent.Add(BuildGraphHistoryCard(entry));
        if (persisted.Length == 0 && graph.Length == 0)
            DashboardContent.Add(EmptyCard("Automations.History.Empty", "No run history yet", "Test or run a graph and its real result will appear here."));
    }

    private void RenderScheduled()
    {
        DashboardContent.Add(Heading("Automations.Scheduled.Title", "Scheduled automations", TextLevel.H2));
        var scheduledWorkflows = _workflows.Where(item => item.HasSchedule && Matches(item.Name, item.Description, item.ScheduleDetail)).OrderBy(item => item.Name).ToArray();
        var scheduledOnly = _scheduled.Where(item => !_workflows.Any(workflow => workflow.Id == item.Id) && Matches(item.Name, item.Detail)).OrderBy(item => item.Name).ToArray();

        foreach (var item in scheduledWorkflows) DashboardContent.Add(BuildWorkflowCard(item));
        foreach (var item in scheduledOnly) DashboardContent.Add(BuildScheduledCard(item));

        if (scheduledWorkflows.Length == 0 && scheduledOnly.Length == 0)
            DashboardContent.Add(EmptyCard("Automations.Scheduled.Empty", "Nothing is scheduled", "Workflows with real schedules or triggers will appear here."));
    }

    private void RenderLibrary()
    {
        DashboardContent.Add(Heading("Automations.Library.Title", "Workflow library", TextLevel.H2));
        var manual = _workflows.Where(item => !item.HasSchedule && Matches(item.Name, item.Description, item.ScheduleDetail)).OrderBy(item => item.Name).ToArray();
        var automatic = _workflows.Where(item => item.HasSchedule && Matches(item.Name, item.Description, item.ScheduleDetail)).OrderBy(item => item.Name).ToArray();

        RenderWorkflowGroup("Manual workflows", manual);
        RenderWorkflowGroup("Scheduled workflows", automatic);

        if (manual.Length == 0 && automatic.Length == 0)
            DashboardContent.Add(EmptyCard("Automations.Library.Empty", "No workflows found", _definitionWriteRefusal is null
                ? "Create a workflow, add nodes, connect them, then test and save it."
                : "Test an unsaved graph here, or use the protected Automations library to create a saved workflow."));
    }

    private void RenderWorkflowGroup(string title, IReadOnlyList<AutomationsWorkflowCard> items)
    {
        if (items.Count == 0) return;
        DashboardContent.Add(Heading(null, title, TextLevel.H3));
        foreach (var item in items) DashboardContent.Add(BuildWorkflowCard(item));
    }

    private Container BuildWorkflowCard(AutomationsWorkflowCard item)
    {
        var card = Card($"Automations.Workflow.{item.Id:N}");
        var row = new Container { Layout = HavenLayout.Grid, Columns = "1fr", Rows = "Auto Auto" };
        row.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        row.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        var copy = new Container { Layout = HavenLayout.Vertical };
        copy.SetValue(HavenProperties.Gap, HavenLength.Px(3));
        copy.Add(Heading(null, item.Name, TextLevel.H3));
        copy.Add(Muted(null, string.IsNullOrWhiteSpace(item.Description) ? "No description" : item.Description));
        copy.Add(Muted(null, item.IsEnabled ? "Enabled" : "Paused"));
        if (item.HasSchedule) copy.Add(Muted(null, item.ScheduleDetail));
        row.Add(copy);
        var actions = new Container { Layout = HavenLayout.Wrap };
        actions.SetValue(HavenProperties.Row, 1);
        actions.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        var epoch = DashboardEpoch;
        var run = ActionButton($"Automations.Workflow.{item.Id:N}.Run", "Run", ButtonVariant.Primary,
            (_, _) => { if (IsCurrentDashboard(epoch)) RunWorkflowRequested?.Invoke(item.Id); });
        run.SetState(HavenElementState.Disabled, !item.IsEnabled);
        actions.Add(run);
        actions.Add(ActionButton($"Automations.Workflow.{item.Id:N}.Test", "Test", ButtonVariant.Secondary, (_, _) => { if (IsCurrentDashboard(epoch)) TestWorkflowRequested?.Invoke(item.Id); }));
        actions.Add(ActionButton($"Automations.Workflow.{item.Id:N}.Edit", _definitionWriteRefusal is null ? "Edit" : "Inspect", ButtonVariant.Tertiary, (_, _) => { if (IsCurrentDashboard(epoch)) EditWorkflowRequested?.Invoke(item.Id); }));
        if (_definitionWriteRefusal is null)
        {
            actions.Add(ActionButton($"Automations.Workflow.{item.Id:N}.Enabled", item.IsEnabled ? "Pause" : "Resume", ButtonVariant.Tertiary,
                (_, _) => { if (IsCurrentDashboard(epoch)) SetWorkflowEnabledRequested?.Invoke(item.Id, !item.IsEnabled); }));
            actions.Add(ActionButton($"Automations.Workflow.{item.Id:N}.Delete", "Delete", ButtonVariant.Danger,
                (_, _) => { if (IsCurrentDashboard(epoch)) DeleteWorkflowRequested?.Invoke(item.Id); }));
        }
        row.Add(actions);
        card.Add(row);
        return card;
    }

    private Container BuildScheduledCard(AutomationsScheduledCard item)
    {
        var card = Card($"Automations.Scheduled.{item.Id:N}");
        card.Add(Heading(null, item.Name, TextLevel.H3));
        card.Add(Muted(null, item.Detail));
        if (item.GraphReviewNotice is { } notice)
            card.Add(Muted(null, notice));
        else
        {
            var epoch = DashboardEpoch;
            card.Add(ActionButton(null, "Open scheduled graph", ButtonVariant.Secondary,
                (_, _) => { if (IsCurrentDashboard(epoch)) OpenScheduledRequested?.Invoke(item.Id); }));
        }
        return card;
    }

    private static Container BuildRunCard(AutomationsRunCard run)
    {
        var card = Card($"Automations.Run.{run.AutomationId:N}.{run.Status}");
        card.Add(Heading(null, $"{run.Name} · {run.Status}", TextLevel.H3));
        card.Add(Muted(null, run.Detail));
        return card;
    }

    private static Container BuildGraphHistoryCard(AutomationGraphHistoryEntry entry)
    {
        var card = Card($"Automations.GraphHistory.{entry.Id:N}");
        var outcome = entry.Succeeded ? "Succeeded" : "Failed";
        card.Add(Heading(null, entry.WorkflowName, TextLevel.H3));
        card.Add(Muted(null, $"{entry.Mode.ToString().ToUpperInvariant()} · {outcome} · {entry.CompletedAt.LocalDateTime:g}"));
        card.Add(Muted(null, entry.Succeeded
            ? $"{entry.Trace.Count} node{(entry.Trace.Count == 1 ? string.Empty : "s")} traced"
            : entry.FailureMessage ?? entry.ValidationIssues.FirstOrDefault()?.Message ?? "Graph run failed."));
        return card;
    }

    private static Container EmptyCard(string name, string title, string detail)
    {
        var card = Card(name);
        card.Add(Heading(null, title, TextLevel.H3));
        card.Add(Muted(null, detail));
        return card;
    }

    private bool Matches(params string[] values)
    {
        if (string.IsNullOrWhiteSpace(_query)) return true;
        return values.Any(value => (value ?? string.Empty).Contains(_query, StringComparison.OrdinalIgnoreCase));
    }

    private void OnSearchInvalidated(object? sender, EventArgs e) => OwnOriginalCallback(() =>
    {
        var value = SearchInput.Text.Trim();
        if (string.Equals(value, _query, StringComparison.Ordinal)) return;
        _query = value;
        RefreshDashboard();
    });

    private static Container Card(string? name)
    {
        var card = new Container { Name = name, Layout = HavenLayout.Vertical };
        card.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        card.SetValue(HavenProperties.Background, "SurfaceRaised");
        card.SetValue(HavenProperties.BorderColor, "Border");
        card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        card.SetValue(HavenProperties.Shadow, "Card");
        card.SetValue(HavenProperties.Padding, HavenThickness.Parse("14px 16px"));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        return card;
    }

    private HavenButton ActionButton(string? name, string content, ButtonVariant variant, EventHandler handler)
    {
        var button = new HavenButton { Name = name, Content = content, Variant = variant };
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("7px 12px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(9)));
        button.SetValue(HavenProperties.FontSize, 12d);
        button.SetValue(HavenProperties.FontWeight, 600);
        button.Invoked += (sender, args) => OwnOriginalCallback(() => handler(sender, args));
        return button;
    }

    private static HavenText Heading(string? name, string content, TextLevel level) => new(content) { Name = name, Level = level };

    private static HavenText Muted(string? name, string content)
    {
        var text = new HavenText(content) { Name = name, Level = TextLevel.Paragraph };
        text.SetValue(HavenProperties.Foreground, "TextSecondary");
        text.SetValue(HavenProperties.FontSize, 12d);
        return text;
    }

    private static void Clear(Container container)
    {
        foreach (var child in container.Children.ToArray()) container.Remove(child);
    }

    private static void SetVisible(HavenElement element, bool visible) =>
        element.SetValue(HavenProperties.Visibility, visible ? HavenVisibility.Visible : HavenVisibility.Collapsed);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AdvanceEditorEpoch();
        SearchInput.Invalidated -= OnSearchInvalidated;
        DisposeEditor();
    }
}
