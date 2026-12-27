using System.Globalization;
using System.Text.Json.Nodes;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeDulchePanel
{
    private static readonly string[] CatalogueQueryFields = ["search", "filter-architecture", "filter-size", "filter-capability", "filter-quant"];
    private bool _catalogueObserved, _transfersObserved;
    private int _catalogueSelectionUpdateDepth;

    private void UpdateCatalogueSelection(Action update)
    {
        // Changing ItemsSource can synchronously raise SelectionChanged while Avalonia
        // still owns its selection batch. Hiding that same authored control then would
        // detach it and try to change the selection source a second time. Finish the
        // actual source/selection update before publishing catalogue visibility.
        _catalogueSelectionUpdateDepth++;
        try { update(); }
        finally { _catalogueSelectionUpdateDepth--; }
    }

    private void ClearRepositoryFiles()
    {
        _removeConfirmation = null;
        _inspectedRevision = null;
        UpdateCatalogueSelection(() =>
        {
            Select("files").ItemsSource = Array.Empty<Item>();
            Select("files").SelectedItem = null;
        });
    }

    private void InvalidateCatalogueQuery()
    {
        // Editing a query prepares another read. Its previous repository/file choices
        // cannot become targets under the newly displayed filters.
        _catalogueObserved = false;
        UpdateCatalogueSelection(() =>
        {
            ClearRepositoryFiles();
            Select("results").ItemsSource = Array.Empty<Item>();
            Select("results").SelectedItem = null;
        });
        ShowDetails();
        RenderCataloguePresentation();
    }

    private bool IsCurrentCatalogueQuery(CommandIntent intent) => CatalogueQueryFields.All(field =>
        string.Equals(intent.Text(field), Input(field).Text, StringComparison.Ordinal));

    private Item? CurrentCatalogueSelection(string key, bool allowEmptyId = false) =>
        Select(key).SelectedItem is Item item && (allowEmptyId || !string.IsNullOrWhiteSpace(item.Id)) &&
        Select(key).ItemsSource is Item[] items && items.Any(current => ReferenceEquals(current, item)) ? item : null;

    private void RenderCataloguePresentation()
    {
        if (_catalogueSelectionUpdateDepth != 0) return;
        var available = _connected && !_operating && !_generating && !_runStopUnconfirmed;
        var result = _catalogueObserved ? CurrentCatalogueSelection("results") : null;
        var file = CurrentCatalogueSelection("files", allowEmptyId: true);
        var job = _transfersObserved ? CurrentCatalogueSelection("jobs") : null;
        var resultCount = (Select("results").ItemsSource as Item[])?.Length ?? 0;
        var fileCount = (Select("files").ItemsSource as Item[])?.Length ?? 0;
        var jobCount = (Select("jobs").ItemsSource as Item[])?.Length ?? 0;
        var ownership = Value(result?.Data, "ownership");
        var transferState = Value(job?.Data, "state");
        foreach (var command in new[] { "find", "installed" }) State(_controls[command], "IsEnabled", available);
        State(_controls["inspect"], "IsEnabled", available && result is not null);
        State(_controls["download"], "IsEnabled", available && _projects && result is not null && file is not null &&
            !string.IsNullOrWhiteSpace(_inspectedRevision));
        State(_controls["remove"], "IsEnabled", available && !_projects && result is not null && ownership is ("managed" or "external"));
        State(_controls["import"], "IsEnabled", available && Path.IsPathFullyQualified(Input("import-path").Text?.Trim() ?? ""));
        State(_controls["pause"], "IsEnabled", available && job is not null && transferState is ("queued" or "running"));
        State(_controls["resume"], "IsEnabled", available && job is not null && transferState is ("paused" or "paused_storage" or "failed"));
        State(_controls["cancel"], "IsEnabled", available && job is not null && transferState is ("queued" or "running" or "paused" or "paused_storage" or "failed"));
        State(_controls["results"], "IsEnabled", available && _catalogueObserved && resultCount > 0);
        State(_controls["files"], "IsEnabled", available && _projects && result is not null && fileCount > 0);
        State(_controls["jobs"], "IsEnabled", available && _transfersObserved && jobCount > 0);
        _bindings.Set("CatalogueObserved", _catalogueObserved);
        _bindings.Set("CatalogueHasResults", _catalogueObserved && resultCount > 0);
        _bindings.Set("CatalogueHasFiles", _projects && result is not null && fileCount > 0);
        _bindings.Set("CatalogueHasTransfers", _transfersObserved && jobCount > 0);
        _bindings.Set("TransferLabel", $"Transfers · {jobCount}");
        _bindings.Set("TransferSelected", job is not null);
        _bindings.Set("TransferMayPause", transferState is "queued" or "running");
        _bindings.Set("TransferMayResume", transferState is "paused" or "paused_storage" or "failed");
        _bindings.Set("TransferMayCancel", transferState is "queued" or "running" or "paused" or "paused_storage" or "failed");
        _bindings.Set("ShowFileChoices", _projects && result is not null);
        _bindings.Set("CatalogueResultsStatus", !_catalogueObserved ? "Search the catalogue or choose Installed files to read available records." :
            resultCount == 0 ? (_projects ? "No catalogue results match these filters." : "No installed model files were reported.") :
            $"{resultCount} {(_projects ? "catalogue result" : "installed file")}{(resultCount == 1 ? "" : "s")} · Choose a result to inspect it.");
        _bindings.Set("CatalogueFilesStatus", !_projects || result is null ? "Choose a catalogue result, then open Details and files to read its weights." :
            _inspectedRevision is null ? "Open Details and files to read this repository's available weights." :
            string.IsNullOrWhiteSpace(_inspectedRevision) ? "The repository did not report a revision. Download is unavailable." :
            fileCount == 0 ? "This repository has no supported GGUF or SafeTensors weights." :
            file is null ? $"{fileCount} file option{(fileCount == 1 ? "" : "s")} · Choose the weights to download." :
            "Download uses the inspected version of this repository.");
        var removal = _projects || result is null ? "" : ownership switch
        {
            "managed" => "Uninstall removes this catalogue entry and its managed files.",
            "external" => "Uninstall removes the catalogue entry; external files stay on this device.",
            _ => "Removal is unavailable because file ownership has not been reported."
        };
        _bindings.Set("CatalogueRemovalStatus", removal);
        _bindings.Set("CatalogueHasRemovalStatus", removal.Length > 0);
        _bindings.Set("CatalogueTransfersStatus", !_transfersObserved ? "Transfer status has not been read." :
            jobCount == 0 ? "No model transfers were reported." : job is null ? $"{jobCount} transfer{(jobCount == 1 ? "" : "s")} · Choose a transfer to manage it." :
            $"Selected transfer: {transferState.Replace('_', ' ')}" + (Value(job.Data, "error") is { Length: > 0 } error ? " · " + error : ""));
    }

    private async Task ManageAsync(CommandIntent intent, CancellationToken token)
    {
        var command = intent.Command;
        var model = intent.Model;
        var repo = intent.Selected("results")?.Id;
        var file = intent.Selected("files")?.Id;
        var job = intent.Selected("jobs")?.Id;
        var agent = intent.Selected("agents")?.Id;
        var profile = intent.Selected("profiles")?.Id;
        if ((command is "profile-select" or "profile-rename" or "profile-save" or "profile-agent-preview" or "profile-agent-apply") &&
            (model is null || intent.LoadedProfiles != model.Id || _loadedProfiles != model.Id || profile is null || _generating || HasActiveInferenceOperation))
            throw new InvalidOperationException("Read the current model's profiles before applying a profile change.");
        if ((command is "profile-agent-retry" or "profile-agent-restore") &&
            (model is null || intent.LoadedProfiles != model.Id || _loadedProfiles != model.Id || _generating || HasActiveInferenceOperation))
            throw new InvalidOperationException("Read the current model's profiles before retrying or restoring an agent-concurrency application.");
        string modelPath() => $"models/{Esc(model?.Id)}";
        switch (command)
        {
            case "gpu-save":
            case "gpu-refresh":
                await ManageGpuSettingsAsync(intent, token);
                return;
            case "optimise":
            case "optimise-restore":
            case "adapter-attach":
            case "adapter-detach":
            case "adapter-refresh":
                await ManageInferenceAsync(intent, token);
                return;
            case "find":
            case "installed":
                var remote = command == "find";
                var result = await _client.GetAsync(remote ? BuildSearchRoute(intent) : "catalog/installed", token);
                if (remote && !IsCurrentCatalogueQuery(intent)) return;
                _projects = remote;
                _catalogueObserved = result["items"] is JsonArray;
                ClearRepositoryFiles();
                Replace("results", Rows(result["items"]).Where(x => !remote ||
                    Haven.Application.ApprovedLocalModels.IsEligibleName(Value(x, "repo")) &&
                    Haven.Application.ApprovedLocalModels.IsEligibleName(Value(x, "name"))).Select(x => new Item(
                    remote ? Value(x, "repo") : Value(x, "id"),
                    remote ? Value(x, "name") : $"{Path.GetFileName(Value(x, "path"))} · {Value(x, "ownership")}", x)), null);
                ShowDetails();
                return;
            case "inspect":
                if (!intent.Projects)
                {
                    ShowDetails();
                    return;
                }
                var detail = await _client.GetAsync("catalog/detail?repo=" + Esc(repo), token);
                if ((Select("results").SelectedItem as Item)?.Id != repo) return;
                ClearRepositoryFiles();
                _inspectedRevision = Value(detail,"revision");
                var files = Rows(detail["files"]).Where(x => Value(x,"path").EndsWith(".gguf",StringComparison.OrdinalIgnoreCase) &&
                    Haven.Application.ApprovedLocalModels.IsEligibleName(Value(x, "path")))
                    .Select(x => new Item(Value(x,"path"), Value(x,"path"), x)).ToList();
                if (Rows(detail["files"]).Any(x => Value(x,"path").EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase)))
                    files.Insert(0,new Item("", "Complete SafeTensors directory", detail));
                Replace("files",files,null);
                Text("catalog-detail", Describe(detail));
                return;
            case "download":
                if (!intent.Projects || file is null || string.IsNullOrWhiteSpace(intent.InspectedRevision))
                    throw new InvalidOperationException("Inspect a repository and select its weights.");
                var download = await _client.PostAsync("catalog/download", new
                {
                    repo, filename = file.Length == 0 ? null : file, revision = intent.InspectedRevision,
                    base_model = intent.Text("import-base")
                }, token);
                _profileTransfer = Value(download, "id");
                break;
            case "import":
                var import = await _client.PostAsync("catalog/import", new
                {
                    path = intent.Need("import-path"),
                    base_model = intent.Text("import-base")
                }, token);
                _profileTransfer = Value(import, "id");
                break;
            case "remove":
                if (intent.Projects || repo is null)
                    throw new InvalidOperationException("Select an installed file.");
                if (_removeConfirmation != repo)
                {
                    _removeConfirmation = repo;
                    Text("message", $"Select Uninstall again to confirm removal of {repo}.");
                    return;
                }
                _removeConfirmation = null;
                await _client.PostAsync("catalog/uninstall", new
                {
                    id = repo
                }, token);
                await ManageAsync(intent with { Command = "installed" }, token);
                break;
            case "pause":
            case "cancel":
            case "resume":
                await _client.PostAsync($"catalog/jobs/{Esc(job)}/{command}", new { }, token);
                break;
            case "profile-agent-preview":
                // Read-only apply preview (s4.C.b.i.12): the service derives the confirmed
                // plan from current observations; nothing is saved or loaded by previewing.
                var preview = await _client.GetAsync($"{modelPath()}/profiles/{Esc(profile)}/agent-preview", token);
                Text("agent-preview-status", DescribeAgentConcurrencyPreview(preview));
                break;
            case "profile-agent-apply":
            case "profile-agent-retry":
            case "profile-agent-restore":
                // Per-session apply (s4.C.b.i.12): the service records the attempt, stores
                // the confirmed allocation only when admitted, and reports each active
                // session as confirmed or refused-retained. A refused attempt is a 200
                // response carrying the refusal, so the outcome stays visible here.
                var applyRoute = command switch
                {
                    "profile-agent-apply" => $"{modelPath()}/profiles/{Esc(profile)}/agent-apply",
                    "profile-agent-retry" => $"{modelPath()}/agent-apply-retry",
                    _ => $"{modelPath()}/agent-apply-restore"
                };
                var applyBody = new JsonObject();
                if (command == "profile-agent-retry" && _lastAgentApplyAttemptId is { Length: > 0 } lastAttempt)
                    applyBody["attempt_id"] = lastAttempt;
                var applied = await _client.PostAsync(applyRoute, applyBody, token);
                if (Value(applied, "id") is { Length: > 0 } attemptId)
                    _lastAgentApplyAttemptId = attemptId;
                Text("agent-apply-status", DescribeAgentApply(applied));
                _loadedProfiles = null;
                break;
            case "profile-select":
            case "profile-rename":
                await _client.PostAsync($"{modelPath()}/profiles/{Esc(profile)}/{(command == "profile-select" ? "select" : "rename")}",
                    command == "profile-select" ? new JsonObject() : new JsonObject { ["name"] = intent.Need("profile-name") }, token);
                _loadedProfiles = null;
                break;
            case "profile-save":
                var props = JsonNode.Parse(intent.Text("profile-settings") is { Length: > 0 } settings ? settings : "{}") as JsonObject
                    ?? throw new InvalidOperationException("Profile settings must be a JSON object.");
                if (!string.IsNullOrWhiteSpace(intent.Text("profile-device")))
                    props["gpu"] = intent.Text("profile-device")!.Trim();
                ApplyAgentConcurrencySettings(props, intent);
                if (!string.IsNullOrWhiteSpace(intent.Text("profile-context")))
                {
                    if (!int.TryParse(intent.Text("profile-context"), out var context) || context < 1)
                        throw new InvalidOperationException("Enter a positive context length.");
                    props.Remove("context_length");
                    props["context"] = context;
                }
                // Agent concurrency (s4.C.b.i.12): empty fields leave the legacy single-worker
                // profile untouched; any filled field requires a complete valid policy. The
                // minimum context is a guaranteed floor and is never shrunk to fit more workers.
                var agentMode = intent.Text("profile-agent-mode")?.Trim().ToLowerInvariant() ?? "";
                var agentMaximumText = intent.Text("profile-agent-maximum")?.Trim() ?? "";
                var agentMinimumWorkersText = intent.Text("profile-agent-minimum-workers")?.Trim() ?? "";
                var agentMinimumContextText = intent.Text("profile-agent-minimum-context")?.Trim() ?? "";
                var agentContextText = intent.Text("profile-agent-context")?.Trim() ?? "";
                var requestsPerEndpointText = intent.Text("profile-requests-per-endpoint")?.Trim() ?? "";
                var anyAgentField = agentMode.Length > 0 || agentMaximumText.Length > 0 || agentMinimumWorkersText.Length > 0
                    || agentMinimumContextText.Length > 0 || agentContextText.Length > 0 || requestsPerEndpointText.Length > 0;
                if (anyAgentField)
                {
                    if (agentMode is not ("single" or "fixed" or "dynamic"))
                        throw new InvalidOperationException("Agent concurrency mode must be single, fixed or dynamic.");
                    if (!int.TryParse(agentMaximumText, out var agentMaximum) || agentMaximum is < 1 or > 4096)
                        throw new InvalidOperationException("Enter a maximum worker count between 1 and 4096.");
                    if (agentMode == "single" && agentMaximum != 1)
                        throw new InvalidOperationException("Single mode admits exactly one worker; use fixed or dynamic for more.");
                    if (!int.TryParse(agentMinimumContextText, out var agentMinimumContext) || agentMinimumContext < 1)
                        throw new InvalidOperationException("Enter a positive minimum context per worker (the guaranteed floor).");
                    int? agentMinimumWorkers = null;
                    if (agentMinimumWorkersText.Length > 0)
                    {
                        if (!int.TryParse(agentMinimumWorkersText, out var parsedMinimum) || parsedMinimum < 1 || parsedMinimum > agentMaximum)
                            throw new InvalidOperationException("Minimum workers must be between 1 and the maximum worker count.");
                        agentMinimumWorkers = parsedMinimum;
                    }
                    int? agentContext = null;
                    if (agentContextText.Length > 0)
                    {
                        if (!int.TryParse(agentContextText, out var parsedContext) || parsedContext < agentMinimumContext)
                            throw new InvalidOperationException("Context per worker cannot be below the guaranteed minimum context floor.");
                        agentContext = parsedContext;
                    }
                    int? requestsPerEndpoint = null;
                    if (requestsPerEndpointText.Length > 0)
                    {
                        if (!int.TryParse(requestsPerEndpointText, out var parsedRequests) || parsedRequests is < 1 or > 4096)
                            throw new InvalidOperationException("Requests per endpoint must be between 1 and 4096.");
                        requestsPerEndpoint = parsedRequests;
                    }
                    props["agent_concurrency_mode"] = agentMode;
                    props["agent_maximum_workers"] = agentMaximum;
                    if (agentMinimumWorkers is { } minimumWorkers) props["agent_minimum_workers"] = minimumWorkers; else props.Remove("agent_minimum_workers");
                    props["agent_minimum_context_tokens"] = agentMinimumContext;
                    if (agentContext is { } contextPerWorker) props["agent_context_tokens"] = contextPerWorker; else props.Remove("agent_context_tokens");
                    if (requestsPerEndpoint is { } requests) props["requests_per_endpoint"] = requests; else props.Remove("requests_per_endpoint");
                }
                await _client.PostAsync($"{modelPath()}/profiles", new
                {
                    name = intent.Need("profile-name"),
                    settings = props,
                    source_id = profile
                }, token);
                _loadedProfiles = null;
                break;
            case "benchmark-start":
                if (model is null || !CanGenerate(ModelState(model)) || _generating || HasActiveInferenceOperation)
                    throw new InvalidOperationException("Load this model and finish its active response before starting a benchmark.");
                var benchmark = await _client.PostAsync("benchmarks", new
                {
                    model = model?.Id,
                    repeats = 1,
                    max_tokens = 1536
                }, token);
                Text("benchmark-results", "Local benchmark queued · " + Value(benchmark, "id"));
                return;
            case "candidates":
                var screen = await _client.GetAsync("benchmarks/candidates", token);
                _bindings.Set("CandidatesVisible", true);
                Replace("candidate", Rows(screen["items"]).Select(row => new Item(Value(row, "id"), Value(row, "name"), row)), null);
                ShowCandidate();
                return;
            case "training":
                var training = await _client.GetAsync("training/status", token);
                if (!_active || token.IsCancellationRequested) return;
                Text("training-status", TrainingSummary(training));
                try
                {
                    var objectives = await _client.GetAsync("training/objectives", token);
                    if (!_active || token.IsCancellationRequested) return;
                    if (objectives["items"] is not JsonArray)
                        throw new InvalidDataException("Objective list was not returned.");
                    var prepared = Rows(objectives["items"]).ToArray();
                    var lines = prepared.Select(row => string.Join(" · ", new[]
                    {
                        Value(row, "id"), Value(row, "state"), Value(row, "stage"), Value(row, "reason")
                    }.Where(value => value.Length > 0)));
                    Text("training-status", TrainingSummary(training) + "\nObjective preparation: " +
                        (prepared.Length == 0 ? "No saved objectives." : "\n" + string.Join("\n", lines)) +
                        "\nPrepared text is not eligible training data or a trained model.");
                }
                catch (Exception error) when (error is IOException or HttpRequestException)
                {
                    if (_active && !token.IsCancellationRequested)
                        Text("training-status", TrainingSummary(training) + "\nObjective preparation status unavailable: " + error.Message);
                }
                return;
            case "schedule-refresh":
            case "schedule-enable":
            case "schedule-disable":
            case "schedule-check":
                await ManageSchedulesAsync(intent, token);
                return;
            case "load-policy-apply":
                if (_generating || HasActiveInferenceOperation)
                    throw new InvalidOperationException("Finish the active inference operation before changing the loading policy.");
                var index = intent.LoadPolicyIndex;
                if (index < 0 || index >= DulcheLocalClient.Policies.Length)
                    throw new InvalidOperationException("Choose a loading policy.");
                await _client.SelectPolicyAsync(DulcheLocalClient.Policies[index], token);
                Text("message", "Loading policy saved: " + DulcheLocalClient.PolicyNames[index] + ".");
                return;
            case "benchmarks":
                _bindings.Set("CandidatesVisible", false);
                var benchmarkRows = Rows((await _client.GetAsync("benchmarks", token))["items"])
                    .OfType<JsonObject>().Where(row => Value(row, "model") == model?.Id)
                    .OrderByDescending(row => Number(row["started_epoch"]) ?? 0).ToArray();
                PublishBenchmarkRows(benchmarkRows);
                return;
            case "agent-resume":
                await _client.PostAsync($"agents/{Esc(agent)}/resume", new { }, token);
                break;
            case "allow":
                await _client.PostAsync("agents/allow-new", new { }, token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
        Text("message", "Dulche accepted the operation.");
    }

    private bool _schedulesObserved;
    private string _scheduleNotice = "Refresh to read saved schedules from Dulche.";

    private void RenderSchedules()
    {
        var selected = Select("schedules").SelectedItem as Item;
        var enabled = selected?.Data["enabled"] is JsonValue flag && flag.TryGetValue<bool>(out var value)
            ? (bool?)value : null;
        var available = _active && _connected && !_operating && !_generating && !_runStopUnconfirmed;
        State(_controls["schedule-refresh"], "IsEnabled", available);
        State(_controls["schedules"], "IsEnabled", available && _schedulesObserved);
        State(_controls["schedule-enable"], "IsEnabled", available && _schedulesObserved && enabled == false && _acceptingRequests);
        State(_controls["schedule-disable"], "IsEnabled", available && _schedulesObserved && enabled == true);
        State(_controls["schedule-check"], "IsEnabled", available && _schedulesObserved && enabled == true && _acceptingRequests);
        var detail = selected is null || !_schedulesObserved ? "" : "\n" + string.Join(" · ", new[]
        {
            "Schedule " + selected.Id,
            Value(selected.Data, "phase"),
            Value(selected.Data, "reason"),
            Value(selected.Data, "active_run") is { Length: > 0 } run ? "Active run " + run : "",
            Value(selected.Data["latest_occurrence"], "run_state") is { Length: > 0 } state ? "Last run " + state : ""
        }.Where(value => value.Length > 0));
        Text("schedule-status", _scheduleNotice + detail);
    }

    private async Task ManageSchedulesAsync(CommandIntent intent, CancellationToken token)
    {
        var selected = intent.Selected("schedules");
        var command = intent.Command;
        if (command != "schedule-refresh" &&
            (!_schedulesObserved || selected is null || !ReferenceEquals(selected, Select("schedules").SelectedItem)))
            throw new InvalidOperationException("Refresh and select the exact schedule first.");
        _schedulesObserved = false;
        _scheduleNotice = "Reading current schedule state…";
        RenderSchedules();
        try
        {
            if (command != "schedule-refresh")
            {
                var route = "agents/schedules/" + Esc(selected!.Id);
                if (command == "schedule-check")
                    await _client.PostAsync(route + "/check-now", new { }, token);
                else
                    await _client.PostAsync(route + "/enable", new { enabled = command == "schedule-enable" }, token);
            }
            var page = await _client.GetAsync("agents/schedules?limit=100&offset=0", token);
            if (!_active || token.IsCancellationRequested) return;
            if (page["items"] is not JsonArray)
                throw new InvalidDataException("Schedule list was not returned.");
            var rows = Rows(page["items"]).OfType<JsonObject>().Select(row => new Item(
                Value(row, "id"), Value(row, "title") + " · " + Value(row, "phase"), row)).ToArray();
            if (rows.Any(row => string.IsNullOrWhiteSpace(row.Id)) ||
                rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new InvalidDataException("Schedule list contains invalid identities.");
            Replace("schedules", rows, selected?.Id);
            _schedulesObserved = true;
            _scheduleNotice = rows.Length == 0 ? "No saved schedules." :
                $"{rows.Length} saved schedules shown (up to 100). Select one to inspect its last observed state.";
        }
        catch
        {
            _scheduleNotice = "Schedule state unconfirmed. Refresh before making another change.";
            throw;
        }
        finally
        {
            if (_active && !token.IsCancellationRequested) RenderSchedules();
        }
    }

    private void ShowCandidate()
    {
        if (Select("candidate").SelectedItem is not Item selected)
            return;
        var row = selected.Data;
        var entries = new List<string> { $"{selected.Label} · {Value(row,"generation")} · {Value(row,"architecture")}",
            Value(row,"execution_note") };
        foreach (var reference in Rows(row["quality_evidence"]).Take(3))
            entries.Add($"Published · {Value(reference, "origin")} · {Value(reference, "benchmark")} · {Value(reference, "candidate_score")}");
        var local = Rows(row["local_measurements"]).OrderByDescending(result => Value(result, "run_utc")).ToArray();
        entries.Add(local.Length == 0 ? "No local measurement for this checkpoint." : $"Local measurements: {local.Length}.");
        foreach (var result in local.Take(4))
            entries.Add($"Local · {Value(result, "cell")} · {Value(result, "verified")}/{Value(result, "offered")} verified · {Value(result, "aggregate_generated_tps")} generated tokens/s");
        Text("benchmark-results", string.Join("\n", entries.Where(v => v.Length > 0)));
    }

    private static string TrainingSummary(JsonNode observation)
    {
        var rows = Rows(observation["jobs"] ?? observation["items"]).ToArray();
        var lines = new List<string>();
        foreach (var name in new[] { "status", "state", "message", "note", "reason" })
            if (Value(observation, name) is { Length: > 0 } value)
                lines.Add(value);
        foreach (var job in rows)
            lines.Add(string.Join(" · ", new[] { "id", "state", "model", "step", "checkpoint", "last_progress", "error" }
                .Select(key => Value(job, key)).Where(value => value.Length > 0)));
        if (lines.Count == 0)
            lines.Add(observation.ToJsonString());
        return string.Join("\n", lines);
    }

    private static string BuildSearchRoute(CommandIntent intent)
    {
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["q"] = intent.Text("search"),
            ["architecture"] = intent.Text("filter-architecture"),
            ["capability"] = intent.Text("filter-capability"),
            ["quantization"] = intent.Text("filter-quant")
        };
        if (intent.Text("filter-size") is { Length: > 0 } max)
        {
            if (!decimal.TryParse(max, NumberStyles.Number, CultureInfo.CurrentCulture, out var billions) || billions <= 0 || billions > 500)
                throw new InvalidOperationException("Enter a model size greater than 0 and at most 500 billion parameters.");
            fields["max_parameters"] = decimal.Truncate(billions * 1_000_000_000).ToString(CultureInfo.InvariantCulture);
        }
        return "catalog/search?" + string.Join("&", fields.Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value!.Trim())));
    }

    private static string Describe(JsonNode? model)
    {
        if (model is null)
            return "";
        (string Key, string Label)[] keys =
        [
            ("id","Model"), ("developer","Developer"), ("created_at","Created"), ("generation","Generation"),
            ("parameters","Parameters"), ("active_parameters","Active parameters"), ("architecture","Architecture"),
            ("quantization","Quantisation"), ("format","Format"), ("context_length","Context"),
            ("capability","Capability"), ("backend","Backend"), ("compatibility","Compatibility"),
            ("license","Licence"), ("bytes","Installed bytes"), ("estimated_weight_bytes","Estimated weight bytes"),
            ("estimated_ram_bytes","Estimated RAM bytes"), ("estimated_vram_bytes","Estimated VRAM bytes"),
            ("measured_tokens_per_second","Measured tokens/s"), ("ownership","Ownership"), ("state","State"), ("error","Error")
        ];
        return string.Join(" · ", keys.Where(field => model[field.Key] is not null).Select(field => field.Label + ": " + Value(model, field.Key)));
    }
    private void ShowDetails() => Text("catalog-detail", Describe((Select("results").SelectedItem as Item)?.Data));
    internal Func<string, CancellationToken, Task>? ConfigureInstalled { get; set; }
    private string? _profileTransfer;

    private async Task RefreshManagementAsync(CancellationToken token)
    {
        if (_catalogueVisible)
        {
            var jobs = await _client.GetAsync("catalog/jobs", token);
            if (!_active || !_catalogueVisible) return;
            // Follow only a transfer started by this view, and only after the
            // service reports its installed identity in the live model list.
            if (!string.IsNullOrWhiteSpace(_profileTransfer) && ConfigureInstalled is { } configure)
            {
                var transfer = Rows(jobs["items"]).FirstOrDefault(row => Value(row, "id") == _profileTransfer);
                var state = Value(transfer, "state");
                if (state is "cancelled" or "canceled" or "failed") _profileTransfer = null;
                if (state == "completed" && Value(transfer, "installed_id") is { Length: > 0 } installed &&
                    Select("model").ItemsSource is Item[] current && current.Any(row => row.Id == installed))
                {
                    _profileTransfer = null;
                    await configure(installed, token);
                    if (!_active || !_catalogueVisible || token.IsCancellationRequested) return;
                }
            }
            _transfersObserved = jobs["items"] is JsonArray;
            Replace("jobs", Rows(jobs["items"]).OfType<JsonObject>().Select(x => new Item(Value(x, "id"), $"{Value(x, "name")} {Value(x, "state")} · {Value(x, "done_bytes")}/{Value(x, "total_bytes")} bytes", x)), (Select("jobs").SelectedItem as Item)?.Id);
        }
        if (Model is not { } model || !(_managing || _modelSection == "performance")) return;
        var previous = Epoch;
        if (_modelSection == "performance")
        {
            try { await RefreshPerformanceAsync(model.Id, token); }
            catch (Exception error) when (error is IOException or HttpRequestException)
            { Text("metrics", "Recorded measurements are unavailable. " + error.Message); }
        }
        if (previous != Epoch || Model?.Id != model.Id || !_active) return;
        if (_loadedProfiles == model.Id) return;
        var profiles = await _client.GetAsync("models/" + Uri.EscapeDataString(model.Id) + "/profiles", token);
        if (previous != Epoch || !_active)
            return;
        AdmitProfileDraftCatalogue(model.Id);
        Replace("profiles", Rows(profiles["items"]).OfType<JsonObject>().Select(x => new Item(Value(x, "id"), Value(x, "name"), x)),
            Value(model.Data, "profile_id") is { Length: > 0 } profile ? profile : "current");
        ApplySelectedProfileDraft();
        _loadedProfiles = model.Id;
        RenderModelPresentation();
    }
    /// <summary>Validates the requested agent-concurrency fields and writes the canonical profile
    /// settings keys (agent_concurrency_mode, agent_maximum_workers, agent_minimum_workers,
    /// agent_minimum_context_tokens, agent_context_tokens, requests_per_endpoint). All fields empty
    /// removes any concurrency keys (legacy single worker). Partial input is refused with an
    /// actionable message instead of silently dropping values; nothing is saved on error because
    /// the caller throws before posting.</summary>
    private static string DescribeAgentConcurrencyPreview(JsonNode? preview)
    {
        if (preview is null) return "Agent concurrency preview unavailable: the service returned no preview.";
        var reason = Value(preview, "reason");
        var requested = preview["requested"] as JsonObject;
        if (requested is null)
            return "Preview: " + (reason.Length > 0 ? reason : "no agent-concurrency policy to preview.");
        var admitted = preview["admitted"] is JsonValue flag && flag.TryGetValue<bool>(out var ok) && ok;
        var slots = Value(preview, "confirmed_slots");
        var guaranteed = Value(preview, "guaranteed_context_tokens_per_worker");
        var limiting = Value(preview, "limiting_factor");
        var mode = Value(requested, "mode");
        var maximum = Value(requested, "maximum_workers");
        return admitted
            ? $"Preview (requested mode {mode}, maximum {maximum} workers): confirmed {slots} slot(s) at {guaranteed} guaranteed tokens per worker, limited by {limiting}. {reason}"
            : $"Preview refused (requested mode {mode}, maximum {maximum} workers): {reason} Nothing was saved or loaded, and the context floor will not be shrunk.";
    }

    /// <summary>Formats a recorded agent-apply attempt: overall state with requested vs
    /// confirmed allocation kept separate, then one line per active session showing its
    /// outcome and the allocation it retained or was confirmed under.</summary>
    private static string DescribeAgentApply(JsonNode? attempt)
    {
        if (attempt is null) return "Agent concurrency application unavailable: the service returned no attempt.";
        var state = Value(attempt, "state") is { Length: > 0 } reported ? reported : "unknown";
        var profileId = Value(attempt, "profile_id");
        var reason = Value(attempt, "reason");
        var requested = attempt["requested"] as JsonObject;
        var admitted = attempt["admitted"] is JsonValue flag && flag.TryGetValue<bool>(out var ok) && ok;
        string Allocation(string slotsKey, string guaranteedKey)
        {
            var slots = Value(attempt, slotsKey);
            var guaranteed = Value(attempt, guaranteedKey);
            return slots.Length > 0
                ? $"{slots} slot(s) at {guaranteed} guaranteed tokens per worker"
                : "legacy capacity";
        }
        var header = admitted
            ? $"Apply {state} (profile {profileId}): confirmed {Allocation("confirmed_slots", "guaranteed_context_tokens_per_worker")}, limited by {Value(attempt, "limiting_factor")}. {reason}"
            : $"Apply {state} (profile {profileId}): refused. {reason} Previous allocation retained.";
        var sessionRows = Rows(attempt["sessions"]).OfType<JsonObject>().ToArray();
        // s4.C.b.i.5: mixed per-session acknowledgements surface as a Partial result, not
        // a blanket success. New attempts carry the service-computed flag; attempts recorded
        // before it existed derive the same rollup from their session outcomes.
        var reportedPartial = attempt["partial_result"] is JsonValue partialFlag
            && partialFlag.TryGetValue<bool>(out var partialValue) && partialValue;
        var retainedCount = sessionRows.Count(session => Value(session, "outcome") == "refused_retained");
        var partialResult = admitted && (reportedPartial
            || (attempt["partial_result"] is null && retainedCount > 0));
        if (partialResult)
            header += $" Partial result: {retainedCount} session(s) retained their previous allocation; the apply did not confirm every session.";
        if (requested is not null && Value(attempt, "retry_of").Length == 0 && Value(attempt, "restore_of").Length == 0)
            header += $" Requested mode {Value(requested, "mode")}, maximum {Value(requested, "maximum_workers")} workers.";
        var lines = new List<string> { header.Trim() };
        foreach (var session in sessionRows)
        {
            var run = Value(session, "run_id");
            var outcome = Value(session, "outcome");
            var slots = Value(session, "confirmed_slots");
            var guaranteed = Value(session, "guaranteed_context_tokens_per_worker");
            lines.Add($"{run}: {outcome}" + (slots.Length > 0
                ? $" ({slots} slot(s), {guaranteed} guaranteed tokens)"
                : " (legacy capacity)"));
        }
        return string.Join("\n", lines);
    }

    private static void ApplyAgentConcurrencySettings(JsonObject props, CommandIntent intent)
    {
        var mode = intent.Text("profile-agent-mode")?.Trim().ToLowerInvariant() ?? "";
        var maximum = intent.Text("profile-agent-maximum")?.Trim() ?? "";
        var minimumWorkers = intent.Text("profile-agent-minimum-workers")?.Trim() ?? "";
        var minimumContext = intent.Text("profile-agent-minimum-context")?.Trim() ?? "";
        var context = intent.Text("profile-agent-context")?.Trim() ?? "";
        var requests = intent.Text("profile-requests-per-endpoint")?.Trim() ?? "";
        foreach (var key in new[] { "agent_concurrency_mode", "agent_maximum_workers", "agent_minimum_workers", "agent_minimum_context_tokens", "agent_context_tokens", "requests_per_endpoint" })
            props.Remove(key);
        if (mode.Length == 0 && maximum.Length == 0 && minimumWorkers.Length == 0
            && minimumContext.Length == 0 && context.Length == 0 && requests.Length == 0)
            return;
        if (mode is not ("single" or "fixed" or "dynamic"))
            throw new InvalidOperationException("Agent concurrency mode must be single, fixed or dynamic (leave all agent concurrency fields empty for the legacy single-worker profile).");
        int ParsePositive(string value, string label)
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
                throw new InvalidOperationException($"Enter a positive whole number for {label}.");
            return parsed;
        }
        var maxWorkers = ParsePositive(maximum, "maximum workers");
        var floor = ParsePositive(minimumContext, "minimum context per worker");
        if (mode == "single" && maxWorkers != 1)
            throw new InvalidOperationException("Single agent concurrency admits exactly one worker; choose fixed or dynamic for more.");
        int? minWorkers = minimumWorkers.Length == 0 ? null : ParsePositive(minimumWorkers, "minimum workers");
        if (minWorkers is { } minimum && minimum > maxWorkers)
            throw new InvalidOperationException("Minimum workers cannot exceed maximum workers.");
        int? perWorker = context.Length == 0 ? null : ParsePositive(context, "context tokens per worker");
        if (perWorker is { } requested && requested < floor)
            throw new InvalidOperationException("Context tokens per worker cannot be below the guaranteed minimum context floor.");
        int? perEndpoint = requests.Length == 0 ? null : ParsePositive(requests, "requests per endpoint");
        props["agent_concurrency_mode"] = mode;
        props["agent_maximum_workers"] = maxWorkers;
        if (minWorkers is { } mw) props["agent_minimum_workers"] = mw;
        props["agent_minimum_context_tokens"] = floor;
        if (perWorker is { } pw) props["agent_context_tokens"] = pw;
        if (perEndpoint is { } pe) props["requests_per_endpoint"] = pe;
    }

}
