using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Training;

public sealed partial class TrainPage
{
    private static readonly Dictionary<string, (string Title, string Subtitle)> Pages = new(StringComparer.Ordinal)
    {
        ["overview"] = ("Train", "Fine-tune a model and compare results before you put it to use."),
        ["workflows"] = ("Local workflows", "Use a prepared model, dataset and worker. Each run needs your approval."),
        ["setup"] = ("Training setup", "Choose a goal, models, examples and limits."),
        ["run"] = ("Training run", "Progress and controls belong to the captured configuration."),
        ["episodes"] = ("Episodes", "Retained preparation events and worker diagnostics."),
        ["candidate"] = ("Candidate", "Training completion is separate from independent evaluation and promotion."),
        ["checkpoints"] = ("Checkpoints", "Preserved recovery points and their exact identities."),
        ["preferences"] = ("Preferences", "Requested resource limits and foreground behaviour are captured in Setup."),
        ["data"] = ("Data & eligibility", "Prepared text requires provenance, eligibility and independent held-out review."),
        ["rewards"] = ("Rewards", "Only the selected backend's declared training objective applies."),
        ["lineage"] = ("Update lineage", "Follow exact objective, workflow, checkpoint and cycle identities."),
        ["evaluation"] = ("Evaluation plan", "The independent evaluator contract owns held-out gates and promotion."),
        ["recovery"] = ("Run & recovery", "Resume through the independent owner after checkpoint and resource verification."),
        ["retention"] = ("Retention", "Serving, admitted and recovery artifacts remain with their owning stores."),
        ["adapters"] = ("Method & adapter", "ALORA uses the project's activation-profiled selected-expert implementation.")
    };

    private async Task ActObservedAsync(string action)
    {
        if (_disposed || !_active || _busy) return;
        if (action == "open-run")
        {
            if (_selectedId.Length > 0) ShowPage("run");
            return;
        }
        if (action.StartsWith("step-", StringComparison.Ordinal) || action == "continue")
        {
            if (_page != "setup") return;
            var next = action == "continue" ? _setupStep + 1 : Array.IndexOf(SetupSteps, action[5..]);
            if (next >= 0 && next < SetupSteps.Length)
            {
                _setupStep = next;
                PublishStep();
                UpdateActions();
            }
            return;
        }
        if (action == "more")
        {
            _more = !_more;
            PublishMore();
            return;
        }
        if (Pages.ContainsKey(action))
        {
            ShowPage(action);
            await RefreshObservedAsync(catalogue: action is "overview" or "workflows");
            return;
        }
        if (action == "refresh") { await RefreshObservedAsync(catalogue: true); return; }
        await ObserveCommandAsync(async token =>
        {
            switch (action)
            {
                case "choose-workflow": await ChooseWorkflowAsync(token); break;
                case "inspect-workflow": await InspectWorkflowAsync(token); break;
                case "inspect-registered": await InspectRegisteredAsync(token); break;
                case "register-workflow": await SubmitWorkflowAsync(true, token); break;
                case "launch-workflow": await SubmitWorkflowAsync(false, token); break;
                case "new":
                    if (_dirty) { ShowPage("setup"); return; }
                    LoadSetup(new TrainSetup()); _setupStep = 0; _dirty = true; ShowPage("setup");
                    Label("saved", "New setup · Unsaved");
                    break;
                case "discard":
                    LoadSetup(_session.State.Setup ?? new TrainSetup());
                    _setupStep = 0;
                    ShowPage("overview");
                    Label("status", "Changes discarded.");
                    break;
                case "choose-data":
                    await ChooseDataAsync(token);
                    break;
                case "clear-data":
                    _seed = null; Edited();
                    Label("dataset", "No existing dataset selected. The mentor will prepare candidate text from your objective.");
                    break;
                case "save":
                    await SaveSetupAsync(token);
                    break;
                case "start":
                    await StartAsync(token);
                    break;
                case "reconcile":
                    try { await _session.ReconcileAsync(token); }
                    catch (TrainReviewRequired missing)
                    {
                        await ReviewMissingReceiptAsync(missing.Pending, token);
                        break;
                    }
                    if (_session.State.Setup is { } saved) LoadSetup(saved);
                    SelectRun(_session.State.SelectedKind, _session.State.SelectedId, clearEvenIfSame: true);
                    Label("status", _session.State.Pending is not null
                        ? "Cancellation receipt reconciled. The earlier uncertain command remains retained; its action will not be replayed."
                        : "The saved command was reconciled with the independent training owner.");
                    await ReadCatalogueAsync(token);
                    await ReadSelectedAsync(token);
                    break;
                case "pause":
                case "cancel":
                case "resume":
                case "retry-gate":
                    await ControlAsync(action, token);
                    break;
                case "verify-candidate":
                    var verified = await _session.GetAsync("objectives/" + Uri.EscapeDataString(_selectedId) + "/candidate-integrity", token);
                    Label("status", "Candidate bytes revalidated. This does not attest eligibility, independent evaluation or GPU training.");
                    Label("detail-body", CandidateSummary(verified));
                    break;
                case "admit":
                    await AdmitAsync(token);
                    break;
            }
        });
    }

    private static readonly string[] SetupSteps = ["goal", "models", "data", "limits"];
    private int _setupStep;
    private bool _more;
    private void PublishStep()
    {
        for (var i = 0; i < SetupSteps.Length; i++)
            _bindings.Set("Train.Step." + SetupSteps[i], i == _setupStep);
        _bindings.Set("Train.HasNextStep", _setupStep < SetupSteps.Length - 1);
        _bindings.Set("Train.ContinueLabel", _setupStep switch
        {
            0 => "Choose models",
            1 => "Add examples",
            _ => "Set limits"
        });
    }
    private void PublishMore()
    {
        _bindings.Set("Train.More", _more && _page is not ("overview" or "setup" or "workflows"));
        _bindings.Set("Train.MoreLabel", _more ? "Less" : "More");
    }

    private void ShowPage(string page)
    {
        if (_disposed) return;
        if (_page != page && !_busy) Label("status", "");
        if (_page == "workflows" && page != "workflows") ShowWorkflow(null);
        _page = page;
        if (page is "overview" or "setup" or "workflows") _more = false;
        _bindings.Set("Train.Workflows", page == "workflows");
        PublishStep();
        PublishMore();
        var (title, subtitle) = Pages[page];
        foreach (var name in Pages.Keys) _bindings.Set("Train.Nav." + name, name == page);
        Label("heading", title); Label("subtitle", subtitle);
        _bindings.Set("Train.Overview", page == "overview");
        _bindings.Set("Train.ShowBack", page != "overview");
        _bindings.Set("Train.ShowSubtitle", page is not ("overview" or "setup"));
        _bindings.Set("Train.ShowRunPages", page is not ("overview" or "setup" or "workflows"));
        UpdateActions();
        _bindings.Set("Train.Setup", page == "setup");
        _bindings.Set("Train.Run", page == "run");
        _bindings.Set("Train.Detail", page is not ("overview" or "setup" or "run" or "workflows"));
        _bindings.Set("Train.ShowCandidateCheck", page == "data" && _selectedKind == "objectives");
        _bindings.Set("Train.ShowRetryGate", page is "evaluation" or "candidate" or "recovery");
        PresentRun();
    }

    private async Task SaveSetupAsync(CancellationToken token)
    {
        var setup = CaptureSetup();
        await _session.SaveAsync(setup, token);
        SelectRun("objectives", setup.Id);
        if (!_disposed)
        {
            LoadSetup(setup);
            Label("status", "Configuration saved. No preparation or training has started.");
            await ReadCatalogueAsync(token);
            await ReadSelectedAsync(token);
        }
    }

    private async Task StartAsync(CancellationToken token)
    {
        if (_page == "setup" && (_dirty || _session.State.ConfirmedSetup is null))
            throw new InvalidOperationException("Save the configuration revision before starting its workflow.");
        if (_page == "setup" && _session.State.ConfirmedSetup is { } captured)
        {
            SelectRun("objectives", captured.Id);
            await _session.SelectAsync(_selectedKind, _selectedId, token);
        }
        if (_selectedId.Length == 0)
            throw new InvalidOperationException("Save a configuration or select an existing run.");
        if (_selectedKind == "cycles")
        {
            if (!HasObservedSelection) throw new InvalidOperationException("Refresh the selected cycle before starting its supervisor.");
            await _session.CommandAsync("cycles/" + Uri.EscapeDataString(_selectedId) + "/start", new JsonObject(), token);
        }
        else if (_selectedKind == "objectives")
        {
            var setup = _session.State.ConfirmedSetup;
            if (setup?.Id != _selectedId || string.IsNullOrWhiteSpace(setup.WorkflowId) ||
                !TrainSetup.IsDigest(setup.WorkflowSha256))
                throw new InvalidOperationException("Select an exact registered training workflow in Setup and save its revision before Start.");
            // The service retains this intent and advances preparation/admission after
            // this page closes. It must bind the new corpus; a historical recipe is
            // never launched here as a substitute for the requested objective.
            await _session.CommandAsync("objectives/" + Uri.EscapeDataString(_selectedId) + "/start",
                new JsonObject { ["workflow_id"] = setup.WorkflowId, ["workflow_sha256"] = setup.WorkflowSha256 }, token);
        }
        else throw new InvalidOperationException("This training attempt is already registered. Use its checkpoint controls.");
        Label("status", "Start requested. The service owns preparation and admission; observed state below confirms what has actually begun.");
        ShowPage("run");
        await ReadSelectedAsync(token);
    }

    private async Task ControlAsync(string action, CancellationToken token)
    {
        if (_selectedId.Length == 0) throw new InvalidOperationException("Select a saved objective or run.");
        if (!HasObservedSelection)
            throw new InvalidOperationException("The selected run has no matching owner observation. Refresh its state before controlling it.");
        var kind = _selectedKind; var id = _selectedId;
        if (action == "cancel")
        {
            // An objective's durable cancellation owns its preparation/conversion
            // intent and any linked cycle. Cancelling only that cycle could leave
            // the original objective eligible to advance again.
            var ownerKind = kind; var ownerId = id;
            if (kind == "jobs" && TrainJson.Text(_observed, "cycle") is { Length: > 0 } cycleOwner)
            {
                ownerKind = "cycles"; ownerId = cycleOwner;
            }
            await _session.CancelObservedAsync(kind, id, ownerKind, ownerId, token);
            Label("status", "Cancellation requested for the freshly observed owner. The earlier uncertain command, if any, remains retained; acknowledgement is not proof of process exit.");
            await ReadSelectedAsync(token);
            return;
        }
        if (kind == "objectives" && TrainJson.Text(_admission, "cycle_id") is { Length: > 0 } linked)
        {
            kind = "cycles"; id = linked;
        }
        else if (kind == "jobs" && TrainJson.Text(_observed, "cycle") is { Length: > 0 } owner)
        {
            kind = "cycles"; id = owner;
        }
        var ownerPhase = TrainJson.Text(_linkedCycle ?? _observed, "phase");
        if (kind == "cycles" && IsTerminalCycle(ownerPhase))
            throw new InvalidOperationException("This cycle is terminal. Its artifacts remain available; save a new setup revision for further training.");
        if (kind == "cycles" && action == "resume" && ownerPhase is not ("paused" or "blocked" or "interrupted"))
            throw new InvalidOperationException("The owning cycle is not in a resumable paused state.");
        if (kind == "objectives" && action != "cancel")
            throw new InvalidOperationException("Candidate preparation supports cancellation. It has no pause or resume endpoint.");
        if (kind == "jobs" && action == "retry-gate")
            throw new InvalidOperationException("Evaluation gates are controlled by their owning cycle.");
        if (kind == "jobs" && action == "resume")
        {
            await ResumeJobAsync(id, token);
            return;
        }
        await _session.CommandAsync(kind + "/" + Uri.EscapeDataString(id) + "/" + action, new JsonObject(), token);
        Label("status", action is "pause" or "cancel"
            ? "Checkpoint-and-stop requested. Acknowledgement is not proof of process exit; observe the persisted owner state and release evidence."
            : "The independent owner accepted the control request. Its observed state remains authoritative.");
        await ReadSelectedAsync(token);
    }

    private async Task AdmitAsync(CancellationToken token)
    {
        if (_selectedKind != "objectives") throw new InvalidOperationException("Select a prepared objective.");
        _forceEvidence = true;
        await ReadSelectedAsync(token);
        if (!TrainJson.True(_admission, "ready") || _admission?["ticket"] is not JsonObject ticket ||
            string.IsNullOrWhiteSpace(TrainJson.Text(ticket, "id")) || !TrainSetup.IsDigest(TrainJson.Text(ticket, "sha256")))
            throw new InvalidOperationException("This objective has no current, verified admission ticket.");
        var result = await _session.CommandAsync("objectives/" + Uri.EscapeDataString(_selectedId) + "/admit",
            new JsonObject { ["ticket_id"] = TrainJson.Text(ticket, "id"), ["ticket_sha256"] = TrainJson.Text(ticket, "sha256") }, token);
        Label("status", "Exact admission submitted. The training owner revalidates the ticket, corpus, evaluator and device guards.");
        await ReadSelectedAsync(token);
    }

    private async Task ChooseDataAsync(CancellationToken token)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanOpen) throw new InvalidOperationException("The native file picker is unavailable in this host.");
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose existing training dataset", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Training JSON") { Patterns = ["*.json"] }]
        });
        try
        {
            if (files.Count != 1) return;
            token.ThrowIfCancellationRequested();
            var path = files[0].TryGetLocalPath();
            if (path is null) throw new InvalidDataException("Copy the selected dataset to a local file before admission.");
            var reference = await TrainFileReference.InspectSeedAsync(path, token);
            if (_disposed) return;
            _seed = reference; Edited();
            Label("dataset", Path.GetFileName(reference.Path) + "\nSHA-256 " + reference.Sha256 +
                "\nThe original file is preserved. Dulche pins these bytes when the revision is saved.");
        }
        finally { foreach (var file in files) file.Dispose(); }
    }

    private void PresentReadiness()
    {
        if (_disposed || !_ui.ContainsKey("readiness")) return;
        var backend = Selected("backend")?.Record;
        var lines = new List<string>();
        if (backend is null) lines.Add("Choose a backend reported by the installed training service.");
        else
        {
            lines.Add("Backend: " + Selected("backend")!.Id);
            var reason = TrainJson.Text(backend, "reason");
            if (reason.Length != 0) lines.Add(reason);
            lines.AddRange(TrainJson.Rows(backend["missing"]).Select(x => x.ToString()));
            lines.Add("Hardware qualification: " + TrainJson.Text(backend, "hardware_qualification",
                TrainJson.True(backend, "gpu_qualified") ? "reported qualified by backend" : "not established"));
        }
        if (Selected("workflow") is { } workflow)
            lines.Add("Requested workflow: " + workflow.Id + "\nSHA-256 " + TrainJson.Text(workflow.Record, "sha256"));
        else lines.Add("No registered workflow selected. Start requires a pinned workflow for the exact target and new corpus.");
        if (Selected("device-two") is { Id.Length: > 0 } &&
            !TrainJson.True(_capabilities?["multi_gpu_training"], "supported"))
            lines.Add(TrainJson.Text(_capabilities?["multi_gpu_training"], "reason",
                "The installed backend has not declared support for this device combination."));
        if (Selected("promotion")?.Id == "after_gates")
            lines.Add("Automatic promotion after declared gates is unavailable. The current cycle records a qualified candidate for manual review; it does not change serving registrations.");
        lines.Add("ALORA: activation-profiled selected-expert LoRA. Source presence alone does not establish admission or GPU qualification.");
        Label("readiness", string.Join("\n\n", lines));
    }

    private void PresentRun()
    {
        if (_disposed || !_ui.ContainsKey("progress")) return;
        var actualRun = _linkedCycle ?? _observed;
        var phase = TrainJson.Text(actualRun, "state", TrainJson.Text(actualRun, "phase",
            _selectedId.Length == 0 ? "No run selected" : "Owner state unavailable"));
        var reason = TrainJson.Text(actualRun, "reason", TrainJson.Text(actualRun, "error"));
        var linked = TrainJson.Text(_linkedCycle, "id", TrainJson.Text(_admission, "cycle_id"));
        var lines = new List<string> { TrainJson.Pretty(phase) };
        if (_selectedId.Length != 0) lines.Add("Selection: " + _selectedId);
        if (linked.Length != 0) lines.Add("Owning training cycle: " + linked);
        if (_selectedKind == "jobs" && _linkedCycle is not null)
            lines.Add("Attempt's recorded phase: " + TrainJson.Pretty(TrainJson.Text(_observed, "phase")) +
                ". Workflow controls use the owning cycle's current phase.");
        var stage = TrainJson.Text(_observed, "stage");
        if (stage.Length != 0) lines.Add("Observed preparation stage: " + TrainJson.Pretty(stage));
        if (reason.Length != 0) lines.Add(reason);
        if (TrainJson.True(actualRun?["cancellation"], "requested"))
            lines.Add("Cancellation requested. The observed owner phase remains authoritative; a request does not prove process exit.");
        var live = actualRun?["active"]?["live"] ?? actualRun;
        foreach (var metric in new[] { "steps", "health", "worker_stop_verified", "last_progress_epoch", "mean_compute_pct" })
            if (TrainJson.Text(live, metric) is { Length: > 0 } value)
                lines.Add(TrainJson.Pretty(metric) + ": " + value);
        if (_selectedKind == "objectives" && TrainJson.Text(_observed, "state") == "prepared" && _linkedCycle is null)
            lines.Add("Candidate text is prepared. This alone does not mean that training or independent evaluation ran.");
        if (_admission is not null)
        {
            var automatic = TrainJson.Text(_admission["automatic_intent"], "state");
            if (automatic.Length != 0) lines.Add("Automatic continuation: " + TrainJson.Pretty(automatic));
            lines.AddRange(TrainJson.Rows(_admission["blockers"]).Select(x => "Admission: " + x));
            if (TrainJson.Text(_admission, "profile_provenance") is { Length: > 0 } provenance)
                lines.Add("Activation profile source: " + TrainJson.Pretty(provenance));
            if (_admission["initialization_policy"] is JsonObject policy)
            {
                if (TrainJson.Text(policy, "seed_native_updates") is { Length: > 0 } updates)
                    lines.Add("Seed checkpoint native updates: " + updates);
                if (TrainJson.Text(policy, "first_run") is { Length: > 0 } first)
                    lines.Add("First training use: " + first);
                if (TrainJson.Text(policy, "supervisor_resume") is { Length: > 0 } resume)
                    lines.Add("Supervisor resume: " + resume);
                if (policy["fresh_calibration"] is JsonValue flag && flag.TryGetValue<bool>(out var fresh))
                    lines.Add("Fresh activation calibration declared by backend: " + (fresh ? "yes" : "no"));
            }
        }
        var direct = _selectedKind == "jobs" && _linkedCycle is null;
        if (direct && actualRun is not null)
        {
            lines.Clear();
            if (phase == "running") lines.Add("Dulche is updating the model.");
            else if (phase == "paused" && reason == "operator-pause")
                lines.Add(TrainJson.True(actualRun["cancellation"], "requested") ? "Cancelled at a checkpoint." : "Paused at your request.");
            else if (phase == "completed") lines.Add("Dulche verified the final update and checkpoint.");
            else if (reason.Length != 0) lines.Add(TrainJson.Pretty(reason));
            if (actualRun["last_progress_epoch"] is JsonValue time && time.TryGetValue<double>(out var epoch) &&
                epoch is > 0 and < 253402300799)
                lines.Add("Last update   " + DateTimeOffset.FromUnixTimeSeconds((long)epoch).ToLocalTime().ToString("G"));
            if (actualRun["mean_compute_pct"] is JsonValue reading && reading.TryGetValue<double>(out var usage))
                lines.Add($"Average compute   {usage:N1}%");
            if (actualRun["checkpoint"] is { } saved)
                lines.Add("Saved checkpoint   update " + TrainJson.Text(saved, "steps", "–"));
            if (TrainJson.True(actualRun, "worker_stop_verified")) lines.Add("Worker exit confirmed");
            else if (phase is "paused" or "failed" or "completed") lines.Add("Worker exit unconfirmed");
        }
        var activeJob = direct && HasObservedSelection && phase is not ("paused" or "completed" or "failed" or "cancelled");
        var interval = TimeSpan.FromSeconds(activeJob && _page == "run" ? 1 : 5);
        if (_timer.Interval != interval) _timer.Interval = interval;
        _bindings.Set("Train.Mentored", !direct);
        _bindings.Set("Train.ServingCaption", direct ? "Completed updates" : "Serving checkpoint");
        _bindings.Set("Train.ThirdCaption", direct ? "Worker" : "Dreaming");
        if (direct && HasObservedSelection && _page == "run" && !_busy)
        {
            Label("status", phase switch
            {
                "completed" => "Training finished. Review the checkpoint before using it.",
                "paused" when TrainJson.True(_observed, "worker_stop_verified") => "Paused. Dulche confirmed the worker has stopped.",
                "running" => "Training in Dulche. You can close Train while the worker runs.",
                "admission-wait" => "Waiting for resources.",
                _ => ""
            });
        }
        Label("current", direct && phase.Length > 0 ? char.ToUpperInvariant(phase[0]) + TrainJson.Pretty(phase)[1..] : TrainJson.Pretty(phase));
        _bindings.Set("Train.HistoryLabel", _selectedKind == "jobs" ? "Worker log" : "Episodes");
        if (_page == "episodes" && _selectedKind == "jobs")
        {
            Label("heading", "Worker log");
            Label("subtitle", "Output from the selected training attempt.");
        }
        Label("serving", direct ? TrainJson.Text(actualRun, "steps", "–") :
            TrainJson.Text(actualRun, "serving_checkpoint", "No serving checkpoint reported for this selection."));
        Label("dreaming", direct ? TrainJson.True(actualRun, "worker_stop_verified") ? "Stopped" :
            TrainJson.Text(actualRun, "device", "Waiting") : "No automatic Dreaming policy is enabled by this setup.");
        Label("progress", string.Join("\n\n", lines));
        Label("run-identity", _selectedId.Length == 0 ? "No saved objective or run selected." : _selectedKind + " · " + _selectedId);
        Label("captured", CapturedSummary());
        if (_observed?["history"] is { } history) _retainedHistory = FormatHistory(history);
        else if (_observed?["events"] is { } events) _retainedHistory = FormatHistory(events);
        Label("history", _retainedHistory.Length == 0 ? "No retained events reported." : _retainedHistory);
        Label("detail-heading", _page == "episodes" && _selectedKind == "jobs" ? "Worker output" : Pages[_page].Title);
        Label("detail-body", DetailText());
        UpdateActions();
    }

    private string CapturedSummary()
    {
        if (_observed is null) return "Select a saved objective or training run to inspect its captured configuration.";
        var lines = new List<string>();
        if (_selectedKind == "jobs" && _linkedCycle is null)
        {
            lines.Add(TrainJson.Text(_observed, "model", "Local model"));
            lines.Add("Workflow   " + TrainJson.Text(_observed, "workflow"));
            var device = TrainJson.Text(_observed, "device");
            lines.Add("Device   " + (device == "cpu" ? "CPU" : device));
            if (TrainJson.Text(_observed, "resume_of") is { Length: > 0 } prior)
                lines.Add("Resumed from   " + prior);
            lines.Add("Workflow SHA-256\n" + TrainJson.Text(_observed, "workflow_digest"));
            return string.Join("\n\n", lines);
        }
        foreach (var key in new[] { "model", "objective", "mentor_model", "target_model", "workflow", "workflow_sha256", "workflow_digest", "device", "parent", "resume_of", "cycle", "cutoff" })
            if (TrainJson.Text(_observed, key) is { Length: > 0 } value)
                lines.Add(TrainJson.Pretty(key) + ": " + value);
        if (_observed["device_ids"] is JsonArray devices) lines.Add("Selected devices: " + string.Join(", ", devices.Select(x => x?.ToString())));
        if (_observed["training_setup"] is JsonObject setup)
        {
            lines.Add("Backend: " + TrainJson.Text(setup, "backend_id"));
            lines.Add("Independent reviewer: " + TrainJson.Text(setup, "reviewer_model"));
            lines.Add("Promotion policy: " + TrainJson.Pretty(TrainJson.Text(setup, "promotion_policy", "manual")));
            lines.Add("Starting artifact: " + TrainJson.Text(setup["starting_artifact"], "kind") + " " +
                TrainJson.Text(setup["starting_artifact"], "sha256"));
            if (setup["resources"] is JsonObject resources)
                foreach (var item in resources) lines.Add(TrainJson.Pretty(item.Key) + ": " + (item.Value?.ToString() ?? "not requested"));
        }
        lines.Add("Requested limits are separate from effective admission. Only the independent owner can attest device/resource acceptance.");
        return string.Join("\n", lines);
    }

    private string DetailText() => _page switch
    {
        "data" => CandidateSummary(_observed?["candidate"]) + "\n\n" +
            (TrainJson.True(_observed, "seed_selected") ? "A selected seed dataset is retained by the owner." : "No selected seed dataset is reported."),
        "candidate" => CandidateIdentity() + "\n\nIndependent gate\n\n" + GateSummary() +
            "\n\nA completed training attempt does not promote a model. A qualified candidate needs the declared independent evaluation and serving gates.",
        "checkpoints" or "recovery" => CheckpointSummary() + "\n\n" +
            "Pause and Cancel request checkpoint-and-stop. Resume revalidates the exact checkpoint and process/resource release. Existing artifacts are retained." +
            "\n\n" + GateSummary(),
        "evaluation" => GateSummary() + "\n\n" +
            "Held-out evidence must belong to the selected candidate and independent evaluator. Retry gate requests the existing controller to reconcile its retained gate.",
        "lineage" => CapturedSummary() + (_admission is null ? "" : "\n\nBound training cycle: " + TrainJson.Text(_admission, "cycle_id", "not admitted")),
        "retention" => "This interface does not delete datasets, adapters, checkpoints or logs. The training owner retains recovery and admitted references. No retention policy is inferred from a finished job.",
        "preferences" => "Set resource ceilings and optional power/inactivity constraints in Setup. Unsupported constraints produce admission blockers. The selected backend owns checkpoint-and-yield behaviour; closing Train does not cancel work.",
        "rewards" => TrainJson.Text(_observed?["strategy"], "strategy", "No mentor training strategy has been returned for this selection.") +
            "\n\nNo preference optimisation or reinforcement-learning method is implied by ALORA selection.",
        "adapters" => "ALORA uses activation-profiled selected experts. Existing adapters and checkpoints require their exact SHA-256 and a compatible registered workflow.\n\n" +
            (Selected("backend") is { } backend ? backend.Label : "No backend selected.") + "\n\n" + CapturedSummary(),
        "episodes" => _selectedKind == "jobs" && _logId == _selectedId && _logText.Length != 0 ? _logText :
            _retainedHistory.Length == 0 ? "No retained events reported." : _retainedHistory,
        _ => ""
    };

    private string CandidateIdentity()
    {
        var cycle = _linkedCycle ?? _observed;
        var best = cycle?["best"];
        if (best is null) return "No independently reviewed best checkpoint is reported for this selection.";
        return "Reviewed candidate SHA-256: " + TrainJson.Text(best, "sha256", "not reported") +
            "\nSource attempt: " + TrainJson.Text(best, "attempt", "not reported") +
            "\nObserved score: " + TrainJson.Text(cycle, "best_score", "not reported") +
            "\nCycle phase: " + TrainJson.Pretty(TrainJson.Text(cycle, "phase", "not reported")) +
            "\nThe current cycle records candidate qualification. It does not change the serving model registration.";
    }

    private string CheckpointSummary()
    {
        if (_checkpoint is null)
            return _selectedKind == "jobs" ? "No checkpoint has been observed on this page yet." :
                "Select the actual training attempt to inspect its independently verified checkpoint. A cycle retains its own checkpoint and gate state.";
        return (TrainJson.True(_checkpoint, "verified_now") ? "Checkpoint bytes verified by owner." : "Checkpoint verification is not established.") +
            "\n" + TrainJson.Text(_checkpoint, "reason") + "\n" +
            "Completed updates   " + TrainJson.Text(_checkpoint["checkpoint"], "steps") + "\n" +
            TrainJson.Text(_checkpoint["checkpoint"], "path") + "\nSHA-256 " +
            TrainJson.Text(_checkpoint["checkpoint"], "sha256", "unavailable");
    }

    private string GateSummary()
    {
        var request = _gate?["request"];
        if (request is null) return TrainJson.Text(_gate, "reason", "No independent evaluation request is reported for this selection.");
        var lines = new List<string>();
        foreach (var key in new[] { "kind", "stage", "cycle", "candidate", "checkpoint_sha256", "reviewer", "state", "reason" })
            if (TrainJson.Text(request, key) is { Length: > 0 } text) lines.Add(TrainJson.Pretty(key) + ": " + text);
        return lines.Count == 0 ? "A retained evaluation request is available from the owning cycle. No passing evaluation is inferred." : string.Join("\n", lines);
    }

    private static string CandidateSummary(JsonNode? candidate)
    {
        if (candidate is null) return "No prepared dataset splits are reported.";
        var splits = candidate["splits"];
        if (splits is not JsonObject rows) return "Candidate integrity response received; no split rows were returned.";
        var lines = rows.Select(pair => TrainJson.Pretty(pair.Key) + ": " + TrainJson.Text(pair.Value, "rows", "?") +
            " rows\nSHA-256 " + TrainJson.Text(pair.Value, "sha256", "not reported")).ToList();
        lines.Add("Candidate text is not automatically an eligible training corpus or an independently authored held-out evaluation.");
        return string.Join("\n\n", lines);
    }

    private static string FormatHistory(JsonNode? history)
    {
        var rows = TrainJson.Rows(history).ToArray();
        if (rows.Length == 0) return "No retained events reported.";
        return string.Join("\n\n", rows.TakeLast(100).Select(row =>
        {
            if (row is not JsonObject obj) return row.ToString();
            return string.Join(" · ", new[] { "at", "time", "timestamp", "epoch", "stage", "event", "state", "phase", "message", "reason", "detail", "error" }
                .Select(key => TrainJson.Text(obj, key)).Where(text => text.Length != 0));
        }));
    }

    private static bool IsTerminalCycle(string phase) => phase is "completed" or "failed" or "final_failed" or "no_training";

    private void UpdateActions()
    {
        if (_disposed || !_ui.ContainsKey("start")) return;
        var ordinaryPending = _session.State.Pending is not null;
        var cancellationPending = _session.State.PendingCancellation is not null;
        var pending = ordinaryPending || cancellationPending;
        var free = _initialized && !_busy && !pending;
        foreach (var key in "save choose-data clear-data".Split(' ')) Enabled(key, free);
        Enabled("new", free && !_dirty);
        Enabled("workflows", free && !_dirty);
        foreach (var key in new[] { "manifest", "choose-workflow", "direct-select" }) Enabled(key, free && !_dirty);
        Enabled("inspect-workflow", free && !_dirty && Value("manifest").Length > 0);
        Enabled("inspect-registered", free && !_dirty && Selected("direct-select") is not null);
        Enabled("register-workflow", free && !_dirty && _reviewed?.Source is not null);
        Enabled("launch-workflow", free && !_dirty && _reviewed is { Source: null });
        Enabled("discard", _initialized && !_busy && _dirty);
        _bindings.Set("Train.Unsaved", _dirty);
        _bindings.Set("Train.HasDataset", _seed is not null);
        _bindings.Set("Train.ShowRuns", _page == "overview" && Select("runs").ItemCount > 0);
        _bindings.Set("Train.CanShowNew", !_dirty);
        _bindings.Set("Train.HasSetup", _dirty || _session.State.Setup is not null);
        _bindings.Set("Train.SetupLabel", _dirty || _session.State.ConfirmedSetup is null ? "Resume draft" : "Edit saved setup");
        _bindings.Set("Train.ShowStart", _page == "setup" && _setupStep == SetupSteps.Length - 1 ||
            _page is not ("setup" or "overview" or "workflows") && _selectedId.Length > 0);
        _bindings.Set("Train.HasSelection", _selectedId.Length > 0);
        foreach (var key in "mentor target reviewer backend promotion workflow device-one device-two starting-kind objective instructions constraints checkpoint-digest ram vram temperature wall power inactivity rows tokens".Split(' '))
            Enabled(key, free);
        // Selecting/observing an existing owner is not a training mutation. It must
        // remain possible while an earlier command's outcome is uncertain.
        Enabled("runs", _initialized && !_busy);
        Enabled("refresh", !_busy && !_refreshing);
        Enabled("reconcile", _initialized && !_busy && pending);
        var actualRun = _linkedCycle ?? _observed;
        var phase = TrainJson.Text(actualRun, "state", TrainJson.Text(actualRun, "phase"));
        var cycle = _selectedKind == "cycles" || _linkedCycle is not null;
        var terminalCycle = cycle && IsTerminalCycle(phase);
        var setup = _session.State.ConfirmedSetup;
        var ready = setup is { WorkflowId.Length: > 0 } && TrainSetup.IsDigest(setup.WorkflowSha256);
        var canStart = (_page == "setup" && !_dirty && ready) || (_page != "setup" && HasObservedSelection &&
            (_selectedKind == "objectives" && ready && setup?.Id == _selectedId && phase == "saved" ||
             _selectedKind == "cycles" && phase is "baseline" or "plan"));
        var resumable = cycle ? phase is "paused" or "interrupted" or "blocked" :
            _selectedKind == "jobs" && phase is "paused" or "interrupted" or "failed" or "blocked";
        _bindings.Set("Train.CanOfferStart", canStart);
        Enabled("start", free && canStart);
        Enabled("pause", free && HasObservedSelection && !terminalCycle &&
            (cycle || _selectedKind == "jobs") && phase is not ("paused" or "completed" or "cancelled" or "failed"));
        Enabled("resume", free && HasObservedSelection && !terminalCycle && resumable &&
            (cycle || TrainSetup.IsDigest(TrainJson.Text(_observed?["checkpoint"], "sha256"))));
        var cancellationPhase = _selectedKind == "objectives" ? TrainJson.Text(_observed, "state") : phase;
        Enabled("cancel", _initialized && !_busy && !cancellationPending && HasObservedSelection &&
            !(!cycle && _selectedKind == "jobs" && phase is "failed" or "paused") &&
            (_selectedKind == "objectives" || !terminalCycle) && cancellationPhase is not ("cancelled" or "completed"));
        Enabled("retry-gate", free && HasObservedSelection && cycle && !terminalCycle);
        Enabled("verify-candidate", free && HasObservedSelection && _selectedKind == "objectives" &&
            TrainJson.Text(_observed, "state") == "prepared");
        Enabled("admit", free && HasObservedSelection && _selectedKind == "objectives" && TrainJson.True(_admission, "ready"));
        Label("pending", cancellationPending
            ? "Cancellation outcome unconfirmed. Its independent request and any earlier uncertain command are saved; reconcile the cancellation first."
            : ordinaryPending && _session.State.StopFence is not null
                ? "The earlier command remains uncertain. Cancellation fenced its replay; its request is preserved for owner intervention."
                : ordinaryPending
                    ? "Command outcome unconfirmed. Its exact request is saved. You can select an observed owner and request cancellation; other mutations require reconciliation."
                    : "");
        _bindings.Set("Train.HasPending", pending);
    }
}
