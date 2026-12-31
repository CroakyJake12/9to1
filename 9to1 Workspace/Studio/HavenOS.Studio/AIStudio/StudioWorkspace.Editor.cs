using System.Text.Json;
using System.Text.Json.Nodes;

namespace HavenOS.AIStudio;

// Identity edits are handed to the owning registry. No local "Agent" project is created.
public sealed record StudioAgentDestinations(Func<CancellationToken, Task>? Assistants,
    Func<CancellationToken, Task>? Specialists);

public sealed partial class StudioCuiBindings
{
    private StudioTemplate? _preview;
    private bool _previewSource;
    private ProjectRevision? _revision;
    private string _view = "Configuration", _savedText = "", _savedName = "";
    private bool _confirmDiscard, _reviewAgent, _narrow, _drawer, _collapsed;

    internal void SetViewportWidth(double width)
    {
        if (width <= 0 || _narrow == (width < 820)) return;
        _narrow = width < 820;
        _drawer = false;
        Notify();
    }

    private bool SidebarVisible => _narrow ? _drawer : !_collapsed;
    private StudioAgentDestinations? _destinations;
    private bool Dirty => _project?.Version == 0 || _name != _savedName || _definition != _savedText
        || (_page == "Agents" && (_description.Length > 0 || _instructions.Length > 0));

    private void MarkSaved()
    {
        _savedName = _name;
        _savedText = _definition;
        _confirmDiscard = false;
    }

    private static string OwnerLabel(string owner) => owner == "user" ? "You" : owner;

    private string EditorSummary()
    {
        if (_project is { } project)
        {
            var saved = project.Version == 0 ? "New draft" : $"Revision {project.Version} · Last saved {project.ModifiedAt.LocalDateTime:g}";
            return $"{project.ProjectType} · {OwnerLabel(project.OwnerScope)} · {saved}" + (Dirty ? " · Unsaved changes" : "");
        }
        if (_resource is { } resource)
            return $"{resource.Kind} · {OwnerLabel(resource.OwnerScope)} · Revision {resource.Version} · Last saved {resource.ModifiedAt.LocalDateTime:g}"
                + (Dirty ? " · Unsaved changes" : "");
        return _page switch
        {
            "Projects" => "Find a saved definition or start a draft.",
            "Agents" => "Assistants have a persistent identity. Specialists are reusable roles you can bring to a task.",
            "Templates" => "Inspect a starter definition before making your own copy.",
            "Tools" => "Create a skill, plugin or MCP plugin connection.",
            "Home" => "Start from a template or return to a saved project.",
            "Harnesses" => "Edit instructions, review versions and check responses.",
            "Playground" => "Try a prompt without changing a saved project.",
            "Replay" => "Review previous runs without running them again.",
            "Recovery" => "Restore a definition to its original library.",
            _ => "AI Studio"
        };
    }

    private JsonObject? ReadDraft()
    {
        if (_project is null) return null;
        try { return JsonNode.Parse(_definition, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private string InstructionKey => _project?.ProjectType == StudioProjectType.Harness ? "prompt" : "instructions";

    private bool EditField(string key, string text)
    {
        var draft = ReadDraft();
        if (draft is null) return false;
        if (draft[key]?.ToString() == text) return true;
        draft[key] = text;
        _definition = draft.ToJsonString(StudioJson.Options);
        return true;
    }

    private string PolicyDetails()
    {
        static string Describe(JsonNode? value) => value switch
        {
            null => "Unspecified",
            JsonArray { Count: 0 } or JsonObject { Count: 0 } => "None",
            _ => value.ToString()
        };
        if (ReadDraft() is not { } draft) return "Open Logic to repair the definition.";
        if (_project?.ProjectType == StudioProjectType.Tool)
            return $"Version · {draft["version"]}\nDependencies · {Describe(draft["dependencies"])}\nRequested permissions · {Describe(draft["declaredPermissions"])}";
        return $"Model policy · {draft["modelPolicy"]}\nRun profile · {draft["runProfileId"]?.ToString() ?? "Default"}\n"
            + $"Max steps · {draft["maxSteps"]}   Max collaborators · {draft["maxSubagents"]}\n"
            + $"Knowledge · {Describe(draft["contextReferences"])}\nSkills · {Describe(draft["skillIds"])}\nPlugins · {Describe(draft["pluginIds"])}\n"
            + $"Tools · {Describe(draft["toolIds"])}\nMCP connections · {Describe(draft["mcpCapabilityIds"])}\n"
            + $"External effects require approval in this draft · {draft["requireApprovalForExternalEffects"]}\n"
            + "Your shared permissions still apply.";
    }

    private IEnumerable<ProjectRevision> Revisions()
    {
        if (_project is not { Version: > 0 } project) yield break;
        yield return new(project.Version, project.ModifiedAt, project.DefinitionJson, "Current");
        foreach (var revision in project.Revisions.OrderByDescending(r => r.Version)) yield return revision;
    }

    private static string PreviewText(StudioTemplate template)
    {
        var requirements = template.Dependencies.Count == 0 ? "No additional packages" :
            string.Join(", ", template.Dependencies.Select(item => $"{item.Kind} · {item.StableId} ({item.VersionPolicy})"));
        var operation = template.ProjectType == StudioProjectType.Harness ? "Dulche for tests" : "Package review before installation";
        var definition = JsonNode.Parse(template.DefinitionJson);
        var purpose = definition?[template.ProjectType == StudioProjectType.Harness ? "prompt" : "description"]?.ToString();
        return $"9to1 · {template.Name} · Version {template.Version}\n{template.Description}\n{requirements} · {operation}\n\n{purpose}";
    }

    private object? EditorValue(string path) => path switch
    {
        "Preview" => _preview is not null,
        "ShowSource" => _previewSource,
        "SourceLabel" => _previewSource ? "Hide definition" : "View definition",
        "TemplateSourceText" => _preview?.DefinitionJson ?? "",
        "PreviewText" => _preview is null ? "" : PreviewText(_preview),
        "ConfirmDiscard" => _confirmDiscard, "Dirty" => Dirty, "Saved" => !Dirty,
        "Configuration" or "Logic" or "Versions" => _view == path,
        "ToolManifest" => ReadDraft()?["manifestJson"]?.ToString() ?? "",
        "OutputSchema" => ReadDraft()?["outputSchemaJson"]?.ToString() ?? "",
        "Graph" => ReadDraft()?["graphJson"]?.ToString() ?? "",
        "DraftInstructions" => ReadDraft()?[InstructionKey]?.ToString() ?? "",
        "ToolDescription" => ReadDraft()?["description"]?.ToString() ?? "",
        "Structured" => ReadDraft() is not null,
        "Policy" => PolicyDetails(),
        "SavedProject" => _project?.Version > 0 && !Dirty && _review == "",
        "RevisionRows" => Revisions().Select(rev => new StudioCuiRow(rev.Version.ToString(), "revision",
            $"Revision {rev.Version}", $"{rev.SavedAt.LocalDateTime:g} · {rev.Note}", rev)).ToArray(),
        "RevisionText" => _revision is null ? "Select a saved revision to inspect it." :
            $"Read only · Revision {_revision.Version}\n{_revision.SnapshotJson}",
        "CanRestore" => _revision is not null && !Dirty && _revision.Version != _project?.Version,
        "HasRuntime" => _api.HasRuntime,
        "Offline" => !_api.HasRuntime,
        "HasAssistants" => _destinations?.Assistants is not null,
        "HasSpecialists" => _destinations?.Specialists is not null,
        "AgentBuilder" => _api.HasAgentBuilder,
        "NoAgents" => !_api.HasAgentBuilder && _destinations?.Assistants is null && _destinations?.Specialists is null,
        "ReviewAgent" => _reviewAgent,
        "AgentSummary" => $"{_name} · {_description}\n{_instructions}",
        "CanTest" => _review == "" && _api.HasRuntime && !Dirty && _project is { Version: > 0, ProjectType: StudioProjectType.Harness },
        "RunScope" => _api.RunScope,
        "CanInstall" => _review == "" && _api.CanInstall && !Dirty && _project is { Version: > 0, ProjectType: StudioProjectType.Tool },
        "Sidebar" => SidebarVisible, "ShowMenu" => !SidebarVisible,
        "Columns" => _narrow || _collapsed ? "0 1fr" : "276 1fr",
        "SidebarSpan" => _narrow ? 2 : 1, "Drawer" => _drawer,
        "CanClear" => _search.Length > 0,
        "ChooseHarness" => _page is "Evaluations" or "Test Suites",
        "CreateResourceFromSource" => _page is not ("Evaluations" or "Test Suites"),
        "HasRuns" => _observed.Count > 0,
        "RunRows" => _observed.Select(item => new StudioCuiRow(item.RunId.ToString(), "run",
            RunLabel(item), _baseline?.RunId == item.RunId ? "Clear baseline" : "Compare", item)).ToArray(),
        "CanCreateAgent" => _api.HasAgentBuilder || _destinations?.Assistants is not null || _destinations?.Specialists is not null,
        "Running" => _run is not null,
        _ => ReviewValue(path)
    };

    private void PreviewTemplate(string id)
    {
        _previewSource = false;
        _preview = StudioTemplateCatalog.Find(id) ?? throw new InvalidOperationException("Template unavailable.");
        _page = "Templates";
    }

    private void UseTemplate()
    {
        if (_preview is not { } template) return;
        _preview = null;
        var projectId = Guid.NewGuid();
        var draft = JsonNode.Parse(template.DefinitionJson)!.AsObject();
        if (template.ToolType is not null)
        {
            var manifest = JsonNode.Parse(draft["manifestJson"]!.GetValue<string>())!.AsObject();
            manifest["id"] = $"tool-{projectId:N}";
            draft["manifestJson"] = manifest.ToJsonString();
        }
        OpenProject(new(projectId, template.ProjectType, "New " + template.Name, 0, default, default,
            "user", template.TemplateId, template.Version, draft.ToJsonString(StudioJson.Options),
            template.Dependencies, new Dictionary<string, string>(), []));
    }

    private void ValidateDefinition()
    {
        if (_project is null) return;
        var report = AIStudioApi.ValidateDraft(_project with { Name = _name, DefinitionJson = _definition });
        if (!Success(report)) return;
        var label = Dirty ? "Unsaved draft" : $"Revision {_project.Version}";
        Notice(report.Value!.IsValid ? $"{label} · Structure valid" : $"{label} · Review these fields",
            report.Value.ValidationScope + "\n" + string.Join("\n", report.Value.Issues.Select(issue => $"{issue.Path} · {issue.Message}")));
    }

    private async Task SaveProjectAsync(CancellationToken token)
    {
        if (_project is not { } project || !Dirty) return;
        var result = project.Version == 0
            ? await _api.CreateProjectAsync(project.ProjectType, project.TemplateId, _name, project.OwnerScope, token, _definition)
            : await _api.SaveProjectAsync(project.ProjectId, project.Version, _definition,
                note: "Edited in AI Studio", cancellationToken: token, name: _name);
        if (!Success(result)) return;
        var view = _view;
        OpenProject(result.Value!);
        _view = view;
        Notice("Draft saved", $"{_project!.Name} · Revision {_project.Version}");
    }
}
