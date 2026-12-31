using System.ComponentModel;
using System.Text.Json;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace HavenOS.AIStudio;

public interface IStudioFileDialogs
{
    Task<byte[]?> ImportAsync(CancellationToken cancellationToken);
    Task<bool> ExportAsync(string suggestedName, byte[] bytes, CancellationToken cancellationToken);
}

public static class StudioProjectExport
{
    public static async Task WriteAsync(Stream destination, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (destination.CanSeek) { destination.Position = 0; destination.SetLength(0); }
        await destination.WriteAsync(bytes, cancellationToken);
    }
}

public sealed record StudioCuiRow(string Id, string Kind, string Title, string Detail, object Identity) : ICuiBindingContext
{
    public bool TryGetValue(string path, out object? value)
    {
        value = path switch { "Id" => Id, "Title" => Title, "Detail" => Detail, _ => null };
        return path is "Id" or "Title" or "Detail";
    }
}

/// <summary>Typed Studio operations and projections. All controls/layout are authored in Studio.cui.</summary>
public sealed partial class StudioCuiBindings : ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    INotifyPropertyChanged, IAsyncDisposable
{
    private readonly AIStudioApi _api;
    private readonly IStudioFileDialogs _files;
    private readonly Action<Action> _publish;
    private string _page = "Home";
    private StudioProject? _project;
    private StudioResource? _resource;
    private IReadOnlyList<StudioCuiRow> _rows = [];
    private string _search = "", _name = "", _definition = "", _description = "", _instructions = "", _input = "";
    private string _noticeTitle = "", _notice = "";
    private bool _busy, _closed;
    private static readonly Dictionary<string, StudioResourceKind> ResourcePages = new(StringComparer.Ordinal)
    {
        ["Evaluations"] = StudioResourceKind.EvaluationSuite, ["Test Suites"] = StudioResourceKind.TestSuite,
        ["Schemas"] = StudioResourceKind.Schema, ["Model Routers"] = StudioResourceKind.ModelRouter,
        ["Generative UI"] = StudioResourceKind.GenerativeUi, ["Run Profiles"] = StudioResourceKind.RunProfile
    };
    private static readonly string[] Pages = ["Recovery", "Speech", "Home", "Projects", "Harnesses", "Tools", "Agents", "Playground",
        "Evaluations", "Test Suites", "Replay", "Schemas", "Model Routers", "Generative UI", "Run Profiles", "Templates", "Engine self-check"];

    public StudioCuiBindings(AIStudioApi api, IStudioFileDialogs files, Action<Action> publish, StudioAgentDestinations? destinations = null, StudioSpeech? speech = null)
    {
        _api = api;
        _files = files;
        _publish = publish;
        _destinations = destinations;
        _speech = speech;
    }

    private bool _engineEnabled = false;
    partial void ReadEngine(string path, ref object? value);
    partial void RequestEngine(string command, object? parameter, CancellationToken token, ref Task? operation);
    partial void CloseEngine(ref Task? operation);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify() { if (!_closed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); }
    private void Notice(string title, string message) { _noticeTitle = title; _notice = message; Notify(); }
    public void ReportHostNotice(string title, string message) => Notice(title, message);
    private bool Success<T>(StudioResult<T> result)
    { if (result.IsSuccess) return true; Notice("Action unavailable", result.Error!.Code switch
        {
            "PersistenceUnavailable" => "Couldn’t access storage. Check that the draft is current and try again.",
            "RuntimeUnavailable" => AIStudioApi.RuntimeUnavailableMessage,
            "RevisionConflict" => "This definition changed. Keep your edits and review the latest revision.",
            _ => result.Error.Message
        }); return false; }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Page" => _page == "Replay" ? "Run history" : _page,
            "Title" => _project is not null ? (string.IsNullOrWhiteSpace(_name) ? "Untitled project" : _name)
                : _resource?.Name ?? (_page == "Home" ? "Build with Dulche" : _page == "Replay" ? "Run history" : _page),
            "AtHome" => _page == "Home", "AtProjects" => _page == "Projects", "AtRecovery" => _page == "Recovery",
            "AtHarnesses" => _page == "Harnesses", "AtAgents" => _page == "Agents", "AtTools" => _page == "Tools",
            "AtPlayground" => _page == "Playground", "AtEvaluations" => _page == "Evaluations",
            "AtTestSuites" => _page == "Test Suites", "AtReplay" => _page == "Replay",
            "AtEngineCheck" => _page == "Engine self-check", "AtSchemas" => _page == "Schemas",
            "AtModelRouters" => _page == "Model Routers", "AtGenerativeUi" => _page == "Generative UI",
            "AtRunProfiles" => _page == "Run Profiles", "AtSpeech" => _page == "Speech",
            "AtTemplates" => _page == "Templates",
            "Subtitle" => EditorSummary(),
            "Search" => _search, "Name" => _name, "Definition" => _definition, "Description" => _description,
            "Instructions" => _instructions, "Input" => _input, "Rows" => _rows, "RowsEmpty" => _rows.Count == 0,
            "EmptyProjects" => string.IsNullOrWhiteSpace(_search) ? "No saved projects yet." : "No projects match this search.",
            "Busy" => _busy, "CanEdit" => !_busy && !_closed && _review == "",
            "CanDismiss" => !_confirmDiscard && _run is null,
            "NoticeTitle" => _noticeTitle, "Notice" => _notice, "HasNotice" => _notice.Length != 0,
            "ShowHome" => _page == "Home", "ShowProjectEditor" => _project is not null,
            "ShowResourceEditor" => _resource is not null, "ShowResourceCreate" => _resource is null && ResourcePages.ContainsKey(_page),
            "ShowProjectList" => _project is null && _page is "Home" or "Projects" or "Harnesses" or "Tools",
            "ShowHarnessCreation" => _project is null && (_page is "Projects" or "Harnesses"),
            "ShowTemplates" => _page == "Templates" && _preview is null, "ShowToolTypes" => _page == "Tools" && _project is null,
            "ShowAgents" => _page == "Agents", "ShowPlayground" => _page == "Playground", "ShowReplay" => _page == "Replay",
            "ShowEngine" => _engineEnabled && _page == "Engine self-check", "ShowSearch" => _preview is null && _project is null && _resource is null && _page is "Projects" or "Templates" or "Harnesses" or "Tools",
            "IsHarness" => _project?.ProjectType == StudioProjectType.Harness, "IsTool" => _project?.ProjectType == StudioProjectType.Tool,
            "IsEvaluation" => _api.HasRuntime && !Dirty && _resource?.Kind == StudioResourceKind.EvaluationSuite, "IsTestSuite" => _api.HasRuntime && !Dirty && _resource?.Kind == StudioResourceKind.TestSuite,
            "EngineEnabled" => _engineEnabled,
            "Recovery" => _page == "Recovery",
            "SpeechAvailable" => _speech?.Available() == true,
            "Speech" => _page == "Speech", "SpeechText" => _text,
            "CanSpeak" => _speech?.Available() == true && !_busy && !string.IsNullOrWhiteSpace(_text),
            "Voices" => Options(true), "Outputs" => Options(false),
            _ => EditorValue(path)
        };
        if (value is null && _engineEnabled) ReadEngine(path, ref value);
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_closed || _busy || value is not string text || text.Length > (path == "Definition" ? 1024 * 1024 : 16384)) return false;
        if (_review != "" && path is not ("CaseName" or "CaseInput" or "Expected")) return false;
        if (TryGetValue(path, out var previous) && previous is string old && old == text) return true;
        switch (path)
        {
            case "OutputSchema": if (!EditField("outputSchemaJson", text)) return false; break;
            case "ToolManifest": if (!EditField("manifestJson", text)) return false; break;
            case "Graph": if (!EditField("graphJson", text)) return false; break;
            case "DraftInstructions": if (!EditField(InstructionKey, text)) return false; break;
            case "ToolDescription": if (!EditField("description", text)) return false; break;
            case "CaseName": _caseName = text; break;
            case "CaseInput": _caseInput = text; break;
            case "Expected": _expected = text; break;
            case "SpeechText": _text = text; break;
            case "Search": _search = text; break; case "Name": _name = text; break;
            case "Definition": _definition = text; break; case "Description": _description = text; break;
            case "Instructions": _instructions = text; break; case "Input": _input = text; break;
            default: return false;
        }
        _reviewAgent = false;
        _confirmDiscard = false;
        if (path != "Search" && path != "Input") _notice = "";
        Notify();
        return true;
    }

    public bool? IsActionAvailable(string command) => !_closed && (_run is null
        ? !_busy || command is "DismissNotice" or "EnginePause" : command == "StopRun");
    public Task InitializeAsync(CancellationToken token = default) => LoadPageAsync(token);

    internal Func<Func<Task>, Task>? InTab { get; set; }

    internal bool CanLeave()
    {
        if (_busy || _run is not null) return false;
        if (CreatingSuite)
        {
            Notice("Finish the case first", "Save or cancel the suite before leaving.");
            return false;
        }
        if (!Dirty) return true;
        _confirmDiscard = true;
        Notice("Unsaved changes", "Save the draft or discard changes before leaving.");
        return false;
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
        Task Run() => ExecuteAsync(command, parameter, cancellationToken);
        return new ValueTask(InTab is null || command == "StopRun" ? Run() : InTab(Run));
    }

    private async Task ExecuteAsync(string command, object? parameter, CancellationToken cancellationToken)
    {
        if (IsActionAvailable(command) != true) return;
        if (command == "DismissNotice") { _notice = ""; Notify(); return; }
        if (command == "StopRun") { _run?.Cancel(); return; }
        if (command == "Sidebar")
        {
            if (_narrow) _drawer = !_drawer;
            else _collapsed = !_collapsed;
            Notify();
            return;
        }
        if (_drawer) _drawer = false;
        if (CreatingSuite && command is not ("SaveSuite" or "CancelReview"))
        {
            Notice("Finish the case first", "Save or cancel the suite before leaving.");
            return;
        }
        if (Dirty && command is ("Navigate" or "OpenRow" or "Import" or "RecoverProject" or "RecoverResource" or "DuplicateProject"))
        {
            _confirmDiscard = true;
            Notice("Unsaved changes", "Save the draft or discard changes before leaving.");
            return;
        }
        if (command == "Speak" && _page == "Speech" && _speech?.Available() == true && !string.IsNullOrWhiteSpace(_text))
        {
            _run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _busy = true;
            _running = SpeakAsync(_run);
            Notice("Reading aloud", "Speech is active.");
            return;
        }
        if (command is "RunPlayground" or "RunEvaluation" or "RunTestSuite" or "PreviewProject")
        {
            StartRun(command, cancellationToken);
            return;
        }
        _busy = true; Notify();
        try
        {
            switch (command)
            {
                case "ChooseAudio" when parameter is StudioCuiRow option && Options(option.Kind == "voice").Contains(option):
                    if (option.Kind == "voice") _voice = option.Id;
                    else _device = option.Id;
                    break;
                case "CompareRun" when parameter is StudioCuiRow { Identity: StudioRun comparison } && _observed.Contains(comparison):
                    await CompareRunAsync(comparison, cancellationToken);
                    break;
                case "RecordedRuns": await ShowRecordedRunsAsync(cancellationToken); break;
                case "Evaluation" or "TestSuite" when !Dirty && _project?.ProjectType == StudioProjectType.Harness:
                    _review = command;
                    _caseInput = _input;
                    break;
                case "SaveSuite": await CreateSuiteAsync(cancellationToken); break;
                case "CancelReview": _notice = _review = _caseName = _caseInput = _expected = ""; break;
                case "ReviewInstall": _notice = ""; _review = "Install"; break;
                case "ReviewExport": _notice = ""; _review = "Export"; break;
                case "ConfirmPackage": await ConfirmPackageAsync(cancellationToken); break;
                case "ClearSearch": _search = ""; await LoadPageAsync(cancellationToken); break;
                case "InspectRun" when parameter is StudioCuiRow { Identity: StudioRun run } && _observed.Contains(run):
                    Notice("Historical run · Read only", RunText(run));
                    break;
                case "Discard":
                    _confirmDiscard = false;
                    _notice = "";
                    if (_project is { Version: > 0 }) OpenProject(_project);
                    else if (_resource is not null) OpenResource(_resource);
                    else
                    {
                        _project = null;
                        _page = "Projects";
                        _definition = _name = _description = _instructions = "";
                        MarkSaved();
                        await LoadPageAsync(cancellationToken);
                    }
                    break;
                case "CancelDiscard": _confirmDiscard = false; _notice = ""; break;
                case "Configuration": case "Logic": case "Versions": _view = command; break;
                case "InspectRevision" when parameter is StudioCuiRow { Identity: ProjectRevision rev }:
                    _revision = Revisions().FirstOrDefault(r => r == rev);
                    break;
                case "Restore" when !Dirty && _revision is not null:
                    _definition = Format(_revision.SnapshotJson);
                    _view = "Configuration";
                    break;
                case "UseTemplate": UseTemplate(); break;
                case "TemplateSource" when _preview is not null: _previewSource = !_previewSource; break;
                case "CancelPreview": _preview = null; await LoadPageAsync(cancellationToken); break;
                case "OpenAssistants" when _destinations?.Assistants is { } assistants: await assistants(cancellationToken); break;
                case "OpenSpecialists" when _destinations?.Specialists is { } specialists: await specialists(cancellationToken); break;
                case "ReviewAgent":
                    if (string.IsNullOrWhiteSpace(_name) || string.IsNullOrWhiteSpace(_instructions))
                        Notice("Complete the draft", "Add a name and instructions before reviewing.");
                    else _reviewAgent = true;
                    break;
                case "Navigate":
                    if (parameter is not string page || !Pages.Contains(page, StringComparer.Ordinal)) throw new InvalidOperationException("Unknown Studio destination.");
                    if (page == "Engine self-check" && !_engineEnabled) return;
                    _review = "";
                    _preview = null;
                    _reviewAgent = false;
                    _notice = _search = _definition = "";
                    _page = page; _project = null; _resource = null; _rows = []; _name = "";
                    _description = ""; _instructions = ""; _input = "";
                    if (ResourcePages.TryGetValue(page, out var kind)) _definition = NewResourceDefinition(kind);
                    MarkSaved();
                    await LoadPageAsync(cancellationToken); break;
                case "Refresh": await LoadPageAsync(cancellationToken); break;
                case "OpenRow": await OpenRowAsync(parameter, cancellationToken); break;
                case "CreateHarness": PreviewTemplate("harness.assistant.v1"); break;
                case "CreateSkill": PreviewTemplate("tool.skill.v1"); break;
                case "CreatePlugin": PreviewTemplate("tool.plugin.v1"); break;
                case "CreateMcp": PreviewTemplate("tool.mcp-client.v1"); break;
                case "Import":
                    var bytes = await _files.ImportAsync(cancellationToken);
                    if (bytes is not null)
                    {
                        var imported = await _api.ImportProjectAsync(bytes, cancellationToken: cancellationToken);
                        if (Success(imported))
                        {
                            OpenProject(imported.Value!);
                            Notice("Imported a separate copy", $"{_name} · Revision {imported.Value!.Version}. Your other projects are unchanged.");
                        }
                    }
                    break;
                case "SaveProject": await SaveProjectAsync(cancellationToken); break;
                case "ValidateProject": ValidateDefinition(); break;
                case "DuplicateProject": if (_project is { } duplicate) { var copied = await _api.DuplicateProjectAsync(duplicate.ProjectId, duplicate.Name + " copy", cancellationToken); if (Success(copied)) OpenProject(copied.Value!); } break;
                case "RecoverProject" when _project is { } deleted:
                    var removed = await _api.DeleteProjectAsync(deleted.ProjectId, deleted.Version, cancellationToken);
                    if (Success(removed)) await ShowRecoveryAsync(cancellationToken);
                    break;
                case "CreateAgent" when _reviewAgent && _api.HasAgentBuilder:
                    var agent = await _api.CreateAgentAsync(new(Guid.Empty, _name, _description, _instructions, "{}", 0, true), cancellationToken);
                    if (Success(agent))
                    {
                        _reviewAgent = false;
                        _name = _description = _instructions = "";
                        MarkSaved();
                        Notice("Agent draft created", $"Revision {agent.Value!.DefinitionRevision}");
                    }
                    break;
                case "CreateResource":
                    if (ResourcePages.TryGetValue(_page, out var resourceKind)) { var created = await _api.CreateResourceAsync(resourceKind, _name, _definition, cancellationToken: cancellationToken); if (Success(created)) { _name = ""; _definition = NewResourceDefinition(resourceKind); MarkSaved(); await LoadPageAsync(cancellationToken); } } break;
                case "SaveResource": if (_resource is { } saved) { var result = await _api.SaveResourceAsync(saved.ResourceId, saved.Version, _name, _definition, cancellationToken); if (Success(result)) OpenResource(result.Value!); } break;
                case "ResourceHistory": if (_resource is { } historyResource) { var history = await _api.ResourceHistoryAsync(historyResource.ResourceId, cancellationToken); if (Success(history)) ShowHistory(history.Value!); } break;
                case "RecoverResource" when _resource is { } resource:
                    var archived = await _api.DeleteResourceAsync(resource.ResourceId, resource.Version, cancellationToken);
                    if (Success(archived)) await ShowRecoveryAsync(cancellationToken);
                    break;
                case "EngineRun" or "EngineRecover" or "EnginePause" or "EngineRefresh" or "EngineMore" or "SelectAttempt" when _engineEnabled:
                    Task? operation = null;
                    RequestEngine(command, parameter, cancellationToken, ref operation);
                    if (operation is not null) await operation;
                    break;
                default: throw new InvalidOperationException("Unknown Studio action.");
            }
        }
        catch (OperationCanceledException) { Notice("Cancelled", "The operation was cancelled; retained work remains available."); }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        { Notice("Action unavailable", "Check the definition and your access, then try again."); }
        finally { _busy = false; Notify(); }
    }

    private async Task ShowRecoveryAsync(CancellationToken token)
    {
        _project = null;
        _resource = null;
        _page = "Recovery";
        _rows = [];
        _notice = _definition = _name = _search = "";
        MarkSaved();
        await LoadPageAsync(token);
    }

    private async Task LoadPageAsync(CancellationToken token)
    {
        if (_page == "Engine self-check" && _engineEnabled)
        {
            Task? operation = null;
            RequestEngine("EngineRefresh", null, token, ref operation);
            if (operation is not null) await operation;
            return;
        }
        if (_page == "Templates")
            _rows = StudioTemplateCatalog.Search(_search).Select(template => new StudioCuiRow(template.TemplateId, "template", template.Name, $"v{template.Version} · {template.Description}", template.TemplateId)).ToArray();
        else if (ResourcePages.TryGetValue(_page, out var kind) && _resource is null)
        {
            var result = await _api.ListResourcesAsync(kind, cancellationToken: token);
            if (Success(result)) _rows = result.Value!.Select(resource => new StudioCuiRow(resource.ResourceId.ToString("D"), "resource", resource.Name, $"v{resource.Version} · {resource.ModifiedAt:g}", resource.ResourceId)).ToArray();
        }
        else if (_project is null && _page is "Home" or "Projects" or "Harnesses" or "Tools" or "Recovery")
        {
            var rows = new List<StudioCuiRow>();
            string? cursor = null;
            do
            {
                var result = await _api.ListProjectsAsync(200, cursor, includeDeleted: _page == "Recovery", search: _page == "Home" ? null : _search,
                    type: _page == "Harnesses" ? StudioProjectType.Harness : _page == "Tools" ? StudioProjectType.Tool : null, cancellationToken: token);
                if (!Success(result)) return;
                rows.AddRange(result.Value!.Items.Where(project => project.IsDeleted == (_page == "Recovery"))
                    .Select(project => new StudioCuiRow(project.ProjectId.ToString("D"), project.IsDeleted ? "deleted" : "project", project.Name,
                    $"{project.ProjectType} · {OwnerLabel(project.OwnerScope)} · Revision {project.Version} · Last saved {project.ModifiedAt.LocalDateTime:g}", project.ProjectId)));
                cursor = result.Value.NextCursor;
            } while (cursor is not null);
            if (_page == "Recovery")
            {
                var deleted = await _api.DeletedResourcesAsync(token);
                rows.AddRange(deleted.Where(item => item.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(item => new StudioCuiRow($"resource-{item.ResourceId}", "deletedResource", item.Name,
                        $"{item.Kind} · Revision {item.Version}", item.ResourceId)));
            }
            _rows = rows;
        }
        Notify();
    }

    private async Task OpenRowAsync(object? parameter, CancellationToken token)
    {
        if (parameter is not StudioCuiRow row || !_rows.Contains(row)) throw new InvalidOperationException("Select a current Studio row.");
        if (_page == "Recovery" && row.Kind == "deleted")
        {
            var recovered = await _api.RecoverProjectAsync((Guid)row.Identity, token);
            if (Success(recovered)) OpenProject(recovered.Value!);
        }
        else if (_page == "Recovery" && row.Kind == "deletedResource")
        {
            var recovered = await _api.RecoverResourceAsync((Guid)row.Identity, token);
            if (Success(recovered))
            {
                _page = ResourcePages.First(entry => entry.Value == recovered.Value!.Kind).Key;
                OpenResource(recovered.Value!);
            }
        }
        else if (row.Kind == "template") PreviewTemplate((string)row.Identity);
        else if (row.Kind == "project") { var result = await _api.OpenProjectAsync((Guid)row.Identity, token); if (Success(result)) OpenProject(result.Value!); }
        else if (row.Kind == "resource") { var result = await _api.OpenResourceAsync((Guid)row.Identity, cancellationToken: token); if (Success(result)) OpenResource(result.Value!); }
    }

    private void OpenProject(StudioProject project)
    {
        _definition = Format(project.DefinitionJson);
        if (_project?.ProjectId != project.ProjectId) _input = "";
        _review = "";
        _project = project;
        _resource = null;
        _revision = null;
        _preview = null;
        _view = "Configuration";
        _notice = "";
        _page = project.ProjectType == StudioProjectType.Harness ? "Harnesses" : "Tools";
        _name = project.Name;
        MarkSaved();
        Notify();
    }
    private void OpenResource(StudioResource resource)
    {
        _definition = Format(resource.DefinitionJson);
        _resource = resource;
        _project = null;
        _name = resource.Name;
        _notice = _review = "";
        MarkSaved();
        Notify();
    }
    private static string Format(string json) { using var document = JsonDocument.Parse(json); return JsonSerializer.Serialize(document.RootElement, StudioJson.Options); }
    private void ShowHistory(IReadOnlyList<ProjectRevision> revisions) => Notice("History", revisions.Count == 0 ? "No saved revisions yet."
        : string.Join("\n", revisions.Select(row => $"v{row.Version} · {row.SavedAt:g} · {row.Note}")));

    private static string NewResourceDefinition(StudioResourceKind kind)
    {
        if (kind is StudioResourceKind.EvaluationSuite or StudioResourceKind.TestSuite) return "";
        var id = Guid.NewGuid();
        object definition = kind switch
        {
            StudioResourceKind.Schema => new { schemaId = id.ToString(), type = "object", properties = new { } },
            StudioResourceKind.ModelRouter => new { routes = Array.Empty<object>() },
            StudioResourceKind.GenerativeUi => new { components = Array.Empty<object>(), actions = Array.Empty<object>() },
            StudioResourceKind.RunProfile => new { revision = 1, modelPolicy = "default", limits = new { maxSteps = 20 } }, _ => new { }
        };
        return JsonSerializer.Serialize(definition, StudioJson.Options);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _run?.Cancel();
        if (_running is not null) await _running;
        Task? operation = null;
        CloseEngine(ref operation);
        if (operation is not null) await operation;
        PropertyChanged = null;
    }
}
