using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Research;

/// <summary>Persisted research project state. One DTO per research
/// conversation (or per unsent draft), stored in the canonical settings
/// store; plan revisions and report revisions are counted here, never
/// invented by the interface.</summary>
internal sealed class ResearchProjectDto
{
    public List<ResearchStepDto> Steps { get; set; } = [];
    public int Revision { get; set; } = 1;
    public string Budget { get; set; } = "Deep";
    public int CustomDays { get; set; } = 7;
    public string Deliverable { get; set; } = "Report";
    public bool IncludeWeb { get; set; }
    public List<string> ExcludedSourcePaths { get; set; } = [];
    public string WorkingNote { get; set; } = "";
    public string ReportText { get; set; } = "";
    public int ReportRevision { get; set; }
    public string ReportState { get; set; } = "Not started";
    public List<ResearchOutputDto> Outputs { get; set; } = [];
}

internal sealed class ResearchStepDto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
}

internal sealed class ResearchOutputDto
{
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    public int Revision { get; set; }
    public string State { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
}

internal sealed record ResearchSourceRow(SpaceFileReference Source, bool Included)
{
    public string Id => Source.Path;
    public string Name => Source.DisplayName;
    public string Detail => $"{Source.Path} · {(Source.Permission == SpaceFilePermission.ReadWrite ? "Read/write requested" : "Read-only requested")} · {(File.Exists(Source.Path) ? "Available" : "Not found at this path")}";
    public string ToggleLabel => Included ? "Exclude source" : "Include source";
}

internal sealed record ResearchProjectRow(Guid Id, string Title, string Detail);

/// <summary>Research workspace (Specification s4.B.a.ii.5): a typed
/// environment with plan, sources, findings, report and outputs
/// alongside the research conversation. Plan/source/report state is
/// persisted per conversation in the canonical settings store; sources
/// are the Research Space's real file references. Authoring lives in
/// ResearchWorkspace.cui; navigation to the conversation or another
/// project is delegated to the owning Spaces session.</summary>
internal sealed class ResearchWorkspacePage : UserControl, ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private static readonly string[] BudgetOptions = ["Quick", "Extended", "Deep", "Custom"];
    private static readonly string[] DeliverableOptions = ["Report", "Report & Artifacts"];

    private readonly CuiSceneHost _host = new();
    private readonly SpaceRegistry _registry;
    private readonly IVersionedSettingsStore _settings;
    private readonly IConversationRepository _conversations;
    private readonly Func<string, Guid?, CancellationToken, Task> _navigate;
    private readonly Func<bool> _current;

    private ResearchProjectDto _dto = new();
    private SpaceDefinition? _space;
    private Guid _conversationId;
    private string _title = "New research";
    private string _tab = "plan";
    private bool _reviewOpen;
    private bool _retiring;
    private string _status = "";
    private string _sourceReference = "";
    private string _sourceDetail = "";
    private string _evidenceDetail = "";
    private IReadOnlyList<ResearchSourceRow> _sourceRows = [];
    private IReadOnlyList<ResearchProjectRow> _projectRows = [];
    private Task? _close;
    private Task<CuiSceneAvailability>? _show;

    internal ResearchWorkspacePage(SpaceRegistry registry, IVersionedSettingsStore settings,
        IConversationRepository conversations, Func<string, Guid?, CancellationToken, Task> navigate, Func<bool> current)
    {
        _registry = registry; _settings = settings; _conversations = conversations; _navigate = navigate; _current = current;
        Content = _host;
    }

    public new event PropertyChangedEventHandler? PropertyChanged;
    private bool CanInteract => !_retiring && _current();
    // One stable unsent-draft slot: a fresh GUID per page instance would
    // orphan the previous draft across restarts.
    private string Key() => _conversationId != Guid.Empty ? $"research:{_conversationId:N}" : "research:draft";
    private string DraftKey() => "research:draft";

    internal void SetConversation(Guid conversationId, string? title)
    {
        _conversationId = conversationId;
        _title = conversationId == Guid.Empty ? "New research"
            : string.IsNullOrWhiteSpace(title) ? "Research project" : title;
    }

    internal async Task NewDraftAsync(CancellationToken token)
    {
        _conversationId = Guid.Empty;
        _title = "New research";
        _dto = new ResearchProjectDto();
        _tab = "plan"; _reviewOpen = false; _sourceDetail = ""; _evidenceDetail = "";
        await _settings.RemoveAsync(DraftKey(), token);
    }

    internal void SetTab(string tab)
    {
        _tab = tab;
        if (tab != "plan") _reviewOpen = false;
        Notify();
    }

    internal async Task RefreshAsync(CancellationToken token)
    {
        _space = await _registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token);
        if (_space is null) { _dto = new ResearchProjectDto(); _sourceRows = []; _projectRows = []; Notify(); return; }
        var dto = await _settings.GetAsync<ResearchProjectDto>(Key(), token);
        if (dto is null && _conversationId != Guid.Empty)
        {
            // First save of an unsent draft: adopt the draft project so the
            // plan written before the first message is not lost.
            var draft = await _settings.GetAsync<ResearchProjectDto>(DraftKey(), token);
            if (draft is not null)
            {
                dto = draft;
                await _settings.SetAsync(Key(), dto, token);
                await _settings.RemoveAsync(DraftKey(), token);
            }
        }
        _dto = dto ?? new ResearchProjectDto();
        _sourceRows = _space.Files
            .Select(file => new ResearchSourceRow(file, !_dto.ExcludedSourcePaths.Contains(file.Path, StringComparer.OrdinalIgnoreCase)))
            .ToArray();
        var conversations = await _conversations.GetBySpaceAsync(SpaceRegistry.ResearchSpaceId, 50, token);
        var projects = new List<ResearchProjectRow>();
        foreach (var conversation in conversations)
        {
            if (conversation.IsArchived || conversation.IsTemporary) continue;
            var saved = await _settings.GetAsync<ResearchProjectDto>($"research:{conversation.Id:N}", token);
            var phase = saved?.ReportState == "Completed" ? "Completed" : "Draft";
            projects.Add(new(conversation.Id,
                string.IsNullOrWhiteSpace(conversation.Title) ? "Untitled research" : conversation.Title,
                $"{phase} · Plan revision {saved?.Revision ?? 1} · {saved?.Deliverable ?? "Report"}"));
        }
        _projectRows = projects;
        Notify();
    }

    private Task SaveAsync(CancellationToken token) => _settings.SetAsync(Key(), _dto, token);
    private void SaveQuietly() => _ = SaveAsync(CancellationToken.None);

    internal Task<CuiSceneAvailability> ShowAsync(ICuiSceneReadiness readiness, CancellationToken token)
    {
        if (_show is not null) return _show;
        using var stream = typeof(ResearchWorkspacePage).Assembly.GetManifestResourceStream("Haven.Desktop.Research.Workspace.cui")
            ?? throw new InvalidOperationException("The authored Research workspace is unavailable.");
        using var reader = new StreamReader(stream);
        var document = new CuiRichParser().Parse(reader.ReadToEnd(), "ResearchWorkspace.cui");
        return _show = _host.ShowAsync(new("research.workspace", "Research", "Research", document, this, this, readiness)
            { IsPublicationCurrent = () => !_retiring && _current() }, token);
    }

    internal Task CloseAsync()
    {
        if (_close is not null) return _close;
        _retiring = true;
        return _close = _host.CloseOriginalAsync();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new(null));
    private void SetStatus(string message) { _status = message; Notify(); }

    private string BudgetHelp => _dto.Budget switch
    {
        "Quick" => "Shortest budget for a focused question.",
        "Extended" => "More room for broader investigation.",
        "Custom" => "Set an active-time cap below. Durations are budgets, not completion promises.",
        _ => "Largest budget for complex, multi-source questions."
    };

    private string PhaseLabel => _dto.ReportState == "Completed" ? "Completed" : _reviewOpen ? "In review" : "Draft";

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "research.title" => _title,
            "research.phaseLabel" => PhaseLabel,
            "research.status" => _status,
            "research.hasStatus" => _status.Length != 0,
            "research.canReview" => !_reviewOpen && _tab != "list",
            "research.reviewOpen" => _reviewOpen,
            "research.tabConversation" => _tab == "conversation",
            "research.tabSources" => _tab == "sources",
            "research.tabPlan" => _tab == "plan",
            "research.tabFindings" => _tab == "findings",
            "research.tabReport" => _tab == "report",
            "research.tabOutputs" => _tab == "outputs",
            "research.tabList" => _tab == "list",
            "research.steps" => _dto.Steps,
            "research.hasNoSteps" => _dto.Steps.Count == 0,
            "research.planEmpty" => "No plan steps yet. Add a step to describe how this research should proceed.",
            "research.budgetOptions" => BudgetOptions,
            "research.budgetIndex" => Math.Max(0, Array.IndexOf(BudgetOptions, _dto.Budget)),
            "research.budgetHelp" => BudgetHelp,
            "research.budgetCustom" => _dto.Budget == "Custom",
            "research.customDays" => _dto.CustomDays,
            "research.deliverableOptions" => DeliverableOptions,
            "research.deliverableIndex" => Math.Max(0, Array.IndexOf(DeliverableOptions, _dto.Deliverable)),
            "research.planRevisionLabel" => $"Plan revision {_dto.Revision}",
            "research.sources" => _sourceRows,
            "research.sourcesEmpty" => _sourceRows.Count == 0,
            "research.sourceReference" => _sourceReference,
            "research.sourceDetail" => _sourceDetail,
            "research.hasSourceDetail" => _sourceDetail.Length != 0,
            "research.webIncluded" => _dto.IncludeWeb,
            "research.findings" => Array.Empty<object>(),
            "research.findingsEmpty" => true,
            "research.noteText" => _dto.WorkingNote,
            "research.evidenceDetail" => _evidenceDetail,
            "research.hasEvidenceDetail" => _evidenceDetail.Length != 0,
            "research.reportText" => _dto.ReportText,
            "research.reportStateLabel" => _dto.ReportState,
            "research.reportRevisionLabel" => $"Revision {_dto.ReportRevision}",
            "research.reportHelp" => "The report is saved per revision. Source references and earlier revisions stay attributable; exporting never broadens permissions.",
            "research.outputs" => _dto.Outputs,
            "research.outputsEmpty" => _dto.Outputs.Count == 0,
            "research.projects" => _projectRows,
            "research.projectsEmpty" => _projectRows.Count == 0,
            "research.reviewSteps" => string.Join("\n", _dto.Steps.Select((step, i) => $"{i + 1}. {step.Text}")),
            "research.reviewBudget" => _dto.Budget == "Custom" ? $"Custom · {_dto.CustomDays} day cap" : _dto.Budget,
            "research.reviewDeliverable" => _dto.Deliverable,
            "research.reviewSources" => $"{_sourceRows.Count(row => row.Included)} of {_sourceRows.Count} sources included · Public web {(_dto.IncludeWeb ? "included" : "excluded")}",
            "research.reviewRevision" => $"Plan revision {_dto.Revision} · Phase {PhaseLabel}",
            "research.canInteract" => CanInteract,
            _ => null
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_retiring || !CanInteract) return false;
        switch (path)
        {
            case "research.sourceReference": _sourceReference = value as string ?? ""; break;
            case "research.noteText": _dto.WorkingNote = value as string ?? ""; SaveQuietly(); break;
            case "research.reportText": _dto.ReportText = value as string ?? ""; SaveQuietly(); break;
            case "research.budgetIndex":
                if (value is int budgetIndex && budgetIndex >= 0 && budgetIndex < BudgetOptions.Length)
                { _dto.Budget = BudgetOptions[budgetIndex]; SaveQuietly(); }
                else return false;
                break;
            case "research.deliverableIndex":
                if (value is int deliverableIndex && deliverableIndex >= 0 && deliverableIndex < DeliverableOptions.Length)
                { _dto.Deliverable = DeliverableOptions[deliverableIndex]; SaveQuietly(); }
                else return false;
                break;
            case "research.customDays":
                if (value is int days)
                {
                    if (days < 1 || days > 28) { SetStatus("The active-time cap must be between 1 and 28 days."); return false; }
                    _dto.CustomDays = days; SaveQuietly();
                }
                else return false;
                break;
            case "research.webIncluded":
                _dto.IncludeWeb = value is true; SaveQuietly(); break;
            default: return false;
        }
        Notify();
        return true;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = item switch
        {
            ResearchStepDto step => path switch
            {
                "id" => step.Id.ToString("N"),
                "number" => (_dto.Steps.IndexOf(step) + 1).ToString(),
                "text" => step.Text,
                _ => null
            },
            ResearchSourceRow source => path switch
            {
                "id" => source.Id,
                "name" => source.Name,
                "detail" => source.Detail,
                "included" => source.Included,
                "toggleLabel" => source.ToggleLabel,
                _ => null
            },
            ResearchOutputDto output => path switch
            {
                "id" => output.Path,
                "title" => output.Title,
                "detail" => $"Revision {output.Revision} · {output.State} · {output.SavedAt:yyyy-MM-dd HH:mm}",
                _ => null
            },
            ResearchProjectRow project => path switch
            {
                "id" => project.Id.ToString("N"),
                "title" => project.Title,
                "detail" => project.Detail,
                _ => null
            },
            _ => null
        };
        return value is not null;
    }

    public bool TrySetItemValue(object item, string path, object? value)
    {
        if (_retiring || !CanInteract) return false;
        switch (item)
        {
            case ResearchStepDto step when path == "text":
                step.Text = value as string ?? ""; SaveQuietly(); return true;
            case ResearchSourceRow source when path == "included":
                SetSourceIncluded(source, value is true); return true;
            default: return false;
        }
    }

    private void SetSourceIncluded(ResearchSourceRow source, bool included)
    {
        if (included) _dto.ExcludedSourcePaths.RemoveAll(p => string.Equals(p, source.Id, StringComparison.OrdinalIgnoreCase));
        else if (!_dto.ExcludedSourcePaths.Contains(source.Id, StringComparer.OrdinalIgnoreCase)) _dto.ExcludedSourcePaths.Add(source.Id);
        SaveQuietly();
        _sourceRows = _sourceRows.Select(row => row.Source.Path == source.Id
            ? row with { Included = included } : row).ToArray();
        Notify();
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "research.tab-conversation" or "research.tab-sources" or "research.tab-plan" or "research.tab-findings"
        or "research.tab-report" or "research.tab-outputs" or "research.step-add" or "research.step-remove"
        or "research.review" or "research.review-start" or "research.review-edit"
        or "research.source-toggle" or "research.source-inspect" or "research.source-add" or "research.source-pick"
        or "research.web-toggle" or "research.note-save" or "research.report-save" or "research.report-export"
        or "research.report-write" or "research.output-open" or "research.project-open" or "research.new-research"
            => CanInteract,
        _ => null
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_retiring) return;
        switch (command)
        {
            case "research.tab-conversation":
                await _navigate("conversation", _conversationId == Guid.Empty ? null : _conversationId, token);
                return;
            case "research.tab-sources": SetTab("sources"); return;
            case "research.tab-plan": SetTab("plan"); return;
            case "research.tab-findings": SetTab("findings"); return;
            case "research.tab-report": SetTab("report"); return;
            case "research.tab-outputs": SetTab("outputs"); return;
            case "research.review":
                _reviewOpen = true; Notify(); return;
            case "research.review-edit":
                _reviewOpen = false; _tab = "plan"; Notify(); return;
            case "research.review-start":
                SetStatus("Research runtime is not available in this host yet. Your plan, budget and sources are saved; nothing was started and no report was produced.");
                return;
            case "research.step-add":
                _dto.Steps.Add(new ResearchStepDto()); SaveQuietly(); Notify(); return;
            case "research.step-remove":
                if (parameter is ResearchStepDto step && _dto.Steps.Remove(step))
                { _dto.Revision++; SaveQuietly(); }
                Notify(); return;
            case "research.source-toggle":
                if (parameter is ResearchSourceRow source) SetSourceIncluded(source, !source.Included);
                return;
            case "research.source-inspect":
                if (parameter is ResearchSourceRow inspected)
                {
                    _sourceDetail = $"{inspected.Name} — {inspected.Source.Path} · {(inspected.Source.Permission == SpaceFilePermission.ReadWrite ? "Read/write requested" : "Read-only requested")} · {(File.Exists(inspected.Source.Path) ? "Available" : "Not found at this path")} · Added {inspected.Source.AddedAt:yyyy-MM-dd}";
                    Notify();
                }
                return;
            case "research.source-add":
                await AddSourceAsync(_sourceReference, token); return;
            case "research.source-pick":
                await PickSourceAsync(token); return;
            case "research.web-toggle":
                _dto.IncludeWeb = !_dto.IncludeWeb; SaveQuietly(); Notify(); return;
            case "research.note-save":
                await SaveAsync(token); SetStatus("Working note saved."); return;
            case "research.report-save":
                _dto.ReportRevision++; _dto.ReportState = "Incomplete";
                await SaveAsync(token); SetStatus($"Incomplete report saved as revision {_dto.ReportRevision}."); Notify(); return;
            case "research.report-export":
                await ExportReportAsync(token); return;
            case "research.report-write":
                SetStatus("Opening in Write is not available in this host yet. Use Export text to save this report revision as a file.");
                return;
            case "research.output-open":
                if (parameter is ResearchOutputDto output) await OpenOutputAsync(output, token);
                return;
            case "research.project-open":
                if (parameter is ResearchProjectRow project) await _navigate("open-project", project.Id, token);
                return;
            case "research.new-research":
                await _navigate("new-research", null, token); return;
            default: return;
        }
    }

    private async Task AddSourceAsync(string path, CancellationToken token)
    {
        path = path.Trim().Trim('"');
        if (path.Length == 0) { SetStatus("Enter a source file path first."); return; }
        if (!File.Exists(path)) { SetStatus($"No file exists at {path}. The source was not added."); return; }
        var space = await _registry.ReadExistingAsync(SpaceRegistry.ResearchSpaceId, token);
        if (space is null) { SetStatus("The Research Space is unavailable."); return; }
        try
        {
            await _registry.AddFileAsync(SpaceRegistry.ResearchSpaceId, path, SpaceFilePermission.ReadOnly, space.Revision, token);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            SetStatus($"Could not add source: {failure.Message}"); return;
        }
        _sourceReference = "";
        await RefreshAsync(token);
        SetStatus($"Source added: {Path.GetFileName(path)}.");
    }

    private async Task PickSourceAsync(CancellationToken token)
    {
        var top = TopLevel.GetTopLevel(this);
        var files = top?.StorageProvider is { } provider
            ? await provider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a source file", AllowMultiple = false })
            : [];
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path)) await AddSourceAsync(path, token);
    }

    private async Task ExportReportAsync(CancellationToken token)
    {
        var top = TopLevel.GetTopLevel(this);
        var file = top?.StorageProvider is { } provider
            ? await provider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export research report", DefaultExtension = "txt", SuggestedFileName = "research-report.txt" })
            : null;
        var path = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        var sources = _sourceRows.Where(row => row.Included).Select(row => $"- {row.Name} ({row.Source.Path})");
        var text = _dto.ReportText.Length == 0
            ? "Research report not written yet."
            : _dto.ReportText + "\n\nSources:\n" + string.Join("\n", sources)
              + $"\n\nPlan revision {_dto.Revision} · Report revision {_dto.ReportRevision} · Exported {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC";
        await File.WriteAllTextAsync(path, text, token);
        _dto.Outputs.Add(new ResearchOutputDto
        {
            Title = Path.GetFileName(path),
            Path = path,
            Revision = _dto.ReportRevision,
            State = _dto.ReportState,
            SavedAt = DateTimeOffset.UtcNow
        });
        await SaveAsync(token);
        SetStatus($"Report revision {_dto.ReportRevision} exported to {path}.");
        Notify();
    }

    private async Task OpenOutputAsync(ResearchOutputDto output, CancellationToken token)
    {
        try
        {
            var launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher is null || !File.Exists(output.Path))
            { SetStatus($"Output is not available at {output.Path}."); return; }
            await launcher.LaunchUriAsync(new Uri(Path.GetFullPath(output.Path)));
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            SetStatus($"Could not open output: {failure.Message}");
        }
    }
}
