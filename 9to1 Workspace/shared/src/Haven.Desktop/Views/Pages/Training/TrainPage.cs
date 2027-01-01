using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;

namespace Haven.Desktop.Views.Pages.Training;

/// <summary>
/// Native Atlas Train workspace. This page observes independently supervised work;
/// deactivation or disposal cancels observation, never the training owner.
/// </summary>
public sealed partial class TrainPage : UserControl, ILocalWorkspaceContent
{
    private sealed record Choice(string Id, string Label, JsonNode? Record = null)
    {
        public override string ToString() => Label;
    }

    private readonly DulcheLocalClient _client;
    private readonly TrainServiceSession _session;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _bindings = new();
    private readonly Dictionary<string, Control> _ui = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private CancellationTokenSource? _view;
    private JsonNode? _capabilities, _observed, _admission, _checkpoint, _gate, _linkedCycle;
    private string _admissionKey = "", _checkpointKey = "", _logId = "", _logText = "";
    private long _logOffset;
    private DateTimeOffset _admissionCheckedAt;
    private bool _forceEvidence;
    private TrainFileReference? _seed;
    private string _page = "overview", _selectedKind = "objectives", _selectedId = "";
    private string _observedKind = "", _observedId = "", _retainedHistory = "";
    private long _generation;
    private bool _active, _initialized, _assigning, _busy, _refreshing, _dirty, _disposed;

    internal WorkspaceAction RunInTab { get; init; } = action => action();
    bool ILocalWorkspaceContent.CanLeave => !_busy && !_dirty && _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    Task ILocalWorkspaceContent.FinishAsync() => _loader.WhenActionsIdleAsync();

    public TrainPage(DulcheLocalClient client, IAppPaths paths)
    {
        _client = client;
        _loader.SetSurface("Train");
        _loader.SetAppearance(CuiThemeScopeApplier.DetectAppearance());
        _session = new TrainServiceSession(client, new TrainWorkspaceStore(paths));
        using var resource = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.Train.cui")
            ?? throw new InvalidDataException("The Train CUI resource is missing.");
        using var reader = new StreamReader(resource);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "Train.cui");
        foreach (var key in "mentor target reviewer backend promotion workflow device-one device-two starting-kind runs direct-select".Split(' '))
            Mount(key, new ComboBox());
        foreach (var key in "objective instructions constraints checkpoint-digest ram vram temperature wall power inactivity rows tokens".Split(' '))
            Mount(key, new TextBox());
        Mount("manifest", new TextBox());
        foreach (var key in "workflow-title workflow-review status heading subtitle readiness dataset saved current serving dreaming recent progress captured history detail-heading detail-body run-identity pending".Split(' '))
            Mount(key, new TextBlock());
        foreach (var key in ("overview setup run episodes candidate checkpoints preferences data rewards lineage evaluation recovery retention adapters more " +
            "workflows choose-workflow inspect-workflow inspect-registered register-workflow launch-workflow step-goal step-models step-data step-limits continue open-run " +
            "new refresh save discard choose-data clear-data start pause resume cancel reconcile retry-gate verify-candidate admit").Split(' '))
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) => await RunInTab(() => ActObservedAsync(key));
        }
        Layout();
        _bindings.Set("Train.MoreLabel", "More");
        _loader.SetBindingContext(_bindings);
        var view = _loader.TryLoad(document);
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(d => d.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root is null || errors.Length > 0)
        {
            // This is the bundled, authored document before any profile data or
            // training service is read. Keep diagnostic text out of the card.
            if (Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE") is { Length: > 0 })
                foreach (var error in errors.Take(6)) Console.Error.WriteLine($"[Train CUI] {error}");
            Dispose();
            throw new InvalidDataException("Train CUI could not be rendered.");
        }
        _loader.WireBindings(view.Root);
        Content = view.Root;
        foreach (var key in "objective instructions constraints checkpoint-digest ram vram temperature wall power inactivity rows tokens".Split(' '))
            Input(key).TextChanging += (_, _) => Edited();
        foreach (var key in "mentor target reviewer backend promotion workflow device-one device-two starting-kind".Split(' '))
            Select(key).SelectionChanged += (_, _) =>
            {
                _bindings.Set("Train.HasStartingArtifact", Selected("starting-kind")?.Id is "adapter" or "checkpoint");
                Edited();
                PresentReadiness();
            };
        Select("direct-select").SelectionChanged += (_, _) => { if (!_assigning) ShowWorkflow(null); };
        Input("manifest").TextChanging += (_, _) =>
        {
            if (!_disposed && !_busy) ShowWorkflow(null);
        };
        Select("runs").SelectionChanged += async (_, _) =>
        {
            if (_assigning || Selected("runs") is not { } selected) return;
            await RunInTab(() => ObserveCommandAsync(async token =>
            {
                var split = selected.Id.IndexOf(':');
                if (split < 0) return;
                SelectRun(selected.Id[..split], selected.Id[(split + 1)..]);
                await _session.SelectAsync(_selectedKind, _selectedId, token);
                await ReadSelectedAsync(token);
                if (_active) ShowPage("run");
            }));
        };
        SizeChanged += (_, _) => Layout();
        _timer.Tick += OnTick;
        Choices("promotion", [new("manual", "Manual review"), new("after_gates", "Automatic after declared gates · unavailable")], "manual");
        Choices("starting-kind", [new("base", "Base model"), new("checkpoint", "Continue checkpoint"), new("adapter", "Existing adapter")], "base");
        Choices("device-two", [new("", "No second device")], "");
        LoadSetup(new TrainSetup());
        Layout();
        ShowPage("overview");
        UpdateActions();
    }

    private void Mount(string key, Control control)
    {
        _ui[key] = control;
        _loader.BindAuthoredControl("train-" + key, _ => control);
    }
    private ComboBox Select(string key) => (ComboBox)_ui[key];
    private TextBox Input(string key) => (TextBox)_ui[key];
    private Choice? Selected(string key) => Select(key).SelectedItem as Choice;
    private string Value(string key) => Input(key).Text?.Trim() ?? "";
    private void Label(string key, string value)
    {
        if (_disposed) return;
        if (key == "status") _bindings.Set("Train.HasStatus", !string.IsNullOrWhiteSpace(value));
        if ((_ui[key] as TextBlock)?.Text != value)
            CuiPropertyPresentation.Set(_ui[key], "Text", value, CuiPropertyLevel.Instance, "Train", order: 2);
    }
    private void Enabled(string key, bool value)
    {
        if (!_disposed) CuiPropertyPresentation.Set(_ui[key], "IsEnabled", value, CuiPropertyLevel.Instance, "Train", order: 2);
    }

    private void Choices(string key, IEnumerable<Choice> values, string? preferred = null)
    {
        var next = values.ToArray();
        var selected = preferred ?? Selected(key)?.Id;
        var box = Select(key);
        var previous = _assigning;
        _assigning = true;
        try
        {
            if (box.ItemsSource is not Choice[] old || old.Length != next.Length ||
                !old.Zip(next).All(x => x.First.Id == x.Second.Id && x.First.Label == x.Second.Label &&
                    JsonNode.DeepEquals(x.First.Record, x.Second.Record)))
                box.ItemsSource = next;
            else next = old;
            box.SelectedItem = next.FirstOrDefault(x => x.Id == selected);
            // Explicit draft selections that have disappeared are never silently
            // replaced by the first available model, device or workflow.
        }
        finally { _assigning = previous; }
    }

    private bool HasObservedSelection => _observed is not null && _observedKind == _selectedKind &&
        _observedId == _selectedId && TrainJson.Text(_observed, "id") == _selectedId;

    private void SelectRun(string kind, string id, bool clearEvenIfSame = false)
    {
        if (_disposed) return;
        if (!clearEvenIfSame && kind == _selectedKind && id == _selectedId) return;
        _selectedKind = kind; _selectedId = id; _generation++;
        // Selection publication and previous-owner invalidation are synchronous.
        // Neither a failed disk write nor a late HTTP response can leave controls
        // for the new selection borrowing a previous run's cycle/checkpoint.
        _observed = _admission = _checkpoint = _gate = _linkedCycle = null;
        _observedKind = _observedId = _admissionKey = _checkpointKey = "";
        _logId = _logText = _retainedHistory = ""; _logOffset = 0;
        _forceEvidence = true;
        var previous = _assigning;
        _assigning = true;
        try
        {
            Select("runs").SelectedItem = (Select("runs").ItemsSource as Choice[])?
                .FirstOrDefault(x => x.Id == kind + ":" + id);
        }
        finally { _assigning = previous; }
        PresentRun();
    }

    private void Edited()
    {
        if (_assigning || _disposed || !_active) return;
        _dirty = true;
        Label("saved", "Unsaved changes");
        UpdateActions();
    }

    private void Layout()
    {
        if (_disposed) return;
        var narrow = Bounds.Width is > 0 and < 860;
        _bindings.Set("Train.Columns", narrow ? "1fr" : "1fr 1fr");
        _bindings.Set("Train.Rows", narrow ? "Auto Auto" : "Auto");
        _bindings.Set("Train.RightColumn", narrow ? 0 : 1);
        _bindings.Set("Train.RightRow", narrow ? 1 : 0);
        _bindings.Set("Train.Padding", narrow ? "12" : "24");
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        _active = true;
        _view?.Cancel();
        _view?.Dispose();
        _view = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _generation++;
        _timer.Start();
        await RefreshObservedAsync(catalogue: true);
    }

    public void Deactivate()
    {
        if (_disposed) return;
        _active = false; _generation++;
        _timer.Stop();
        _view?.Cancel();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_active && !_refreshing && !_busy && IsEffectivelyVisible)
            await RunInTab(() => RefreshObservedAsync(catalogue: false));
    }

    private async Task RefreshObservedAsync(bool catalogue)
    {
        if (!_active || _disposed || _refreshing || _busy || _view is null) return;
        _refreshing = true;
        var token = _view.Token;
        var generation = _generation;
        try
        {
            if (!_initialized)
            {
                await _session.LoadAsync(token);
                if (!Current(generation)) return;
                var saved = _session.State;
                SelectRun(saved.SelectedKind, saved.SelectedId);
                generation = _generation;
                if (saved.Setup is { } setup) LoadSetup(setup);
                _initialized = true;
            }
            if (catalogue) { _forceEvidence = true; await ReadCatalogueAsync(token); }
            if (!Current(generation)) return;
            await ReadSelectedAsync(token);
            if (Current(generation) && catalogue && !(_selectedKind == "jobs" && _page == "run")) Label("status", "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (Current(generation))
            {
                var disconnected = error is HttpRequestException || error is IOException { InnerException: System.Net.Sockets.SocketException };
                Label("status", disconnected ? "Dulche is offline. Reconnect to save or start a run." : error.Message);

            }
        }
        finally
        {
            _refreshing = false;
            if (!_disposed) UpdateActions();
        }
    }

    private bool Current(long generation) => !_disposed && _active && generation == _generation;

    private async Task ReadCatalogueAsync(CancellationToken token)
    {
        var generation = _generation;
        // These reads are independent. Parsing/network work stays off the UI thread;
        // only the captured, still-current projection is published below.
        var statusTask = Task.Run(() => _client.GetAsync("status", token), token);
        var capabilityTask = _session.GetAsync("capabilities", token);
        var workflowTask = _session.GetAsync("workflows", token);
        var objectiveTask = _session.GetAsync("objectives", token);
        var cycleTask = _session.GetAsync("cycles", token);
        var jobTask = _session.GetAsync("jobs", token);
        await Task.WhenAll(statusTask, capabilityTask, workflowTask, objectiveTask, cycleTask, jobTask);
        if (!Current(generation)) return;
        var status = await statusTask;
        _capabilities = await capabilityTask;
        var setup = _dirty ? null : _session.State.Setup;
        var modelChoices = TrainJson.Rows(status["models"]).Select(row =>
            new Choice(TrainJson.Text(row, "id"), TrainJson.Text(row, "name", TrainJson.Text(row, "id")),
                row.DeepClone())).Where(x => x.Id.Length != 0).ToArray();
        var targets = modelChoices.Concat(TrainJson.Rows((await workflowTask)["items"])
            .Select(row => new Choice(TrainJson.Text(row, "model"), "Registered target · " + TrainJson.Text(row, "model"))))
            .Where(x => x.Id.Length != 0).DistinctBy(x => x.Id).ToArray();
        foreach (var key in new[] { "mentor", "target", "reviewer" })
        {
            var preferred = Selected(key)?.Id ?? (key switch
            { "mentor" => setup?.MentorModel, "target" => setup?.TargetModel, _ => setup?.ReviewerModel });
            Choices(key, key == "target" ? targets : modelChoices, preferred);
        }
        Choices("backend", TrainJson.Rows(_capabilities["backends"])
            .Select(row => new Choice(TrainJson.Text(row, "id"), TrainJson.Text(row, "name",
                TrainJson.Text(row, "id")), row.DeepClone())), Selected("backend")?.Id ?? setup?.BackendId);
        _bindings.Set("Train.HasBackends", Select("backend").ItemCount > 0);
        Choices("workflow", TrainJson.Rows((await workflowTask)["items"]).Select(row =>
            new Choice(TrainJson.Text(row, "id"),
                TrainJson.Text(row, "id") + " · " + TrainJson.Text(row, "model") + " · " + TrainJson.Text(row, "device"),
                row.DeepClone())), Selected("workflow")?.Id ?? setup?.WorkflowId);
        var direct = (Choice[])Select("workflow").ItemsSource!;
        Choices("direct-select", direct);
        _bindings.Set("Train.HasWorkflows", direct.Length > 0);
        if (_reviewed is { Source: null } review && (Selected("direct-select")?.Id != review.Id ||
            TrainJson.Text(Selected("direct-select")?.Record, "sha256") != review.Digest)) ShowWorkflow(null);
        var gpuValues = status["resources"]?["gpus"];
        var gpuRows = gpuValues is JsonObject map ? map.Select(x => x.Value).OfType<JsonNode>() : TrainJson.Rows(gpuValues);
        var devices = gpuRows.Select(row =>
        {
            var id = TrainJson.Text(row, "uuid", TrainJson.Text(row, "id"));
            return new Choice(id, TrainJson.Text(row, "name", id) + " · " +
                TrainJson.Text(row, "total_mib", "?") + " MiB · " + TrainJson.Text(row, "temperature_c", "?") + " °C",
                row.DeepClone());
        }).Where(x => x.Id.Length != 0).ToArray();
        Choices("device-one", devices, Selected("device-one")?.Id ?? setup?.DeviceIds.FirstOrDefault());
        Choices("device-two", new[] { new Choice("", "No second device") }.Concat(devices),
            Selected("device-two")?.Id ?? setup?.DeviceIds.Skip(1).FirstOrDefault() ?? "");
        var runs = new List<Choice>();
        foreach (var (kind, result) in new[] { ("objectives", await objectiveTask), ("cycles", await cycleTask), ("jobs", await jobTask) })
            runs.AddRange(TrainJson.Rows(result["items"]).Select(row => RunChoice(kind, row)));
        Choices("runs", runs, _selectedKind + ":" + _selectedId);
        Label("recent", runs.Count == 1 ? "1 saved" : $"{runs.Count:N0} saved");
        PresentReadiness();
    }

    private static Choice RunChoice(string kind, JsonNode row)
    {
        var id = TrainJson.Text(row, "id");
        var state = TrainJson.Text(row, "state", TrainJson.Text(row, "phase", "unknown"));
        var title = kind == "objectives" ? TrainJson.Text(row, "objective") : TrainJson.Text(row, "workflow", id);
        if (title.Length > 90) title = title[..90] + "…";
        if (kind == "jobs" && id.Length >= 8) title += " · " + id[..8];
        return new Choice(kind + ":" + id, title + "  ·  " + TrainJson.Pretty(state));
    }

    private async Task ReadSelectedAsync(CancellationToken token)
    {
        if (_selectedId.Length == 0) { PresentRun(); return; }
        var generation = _generation;
        var kind = _selectedKind; var id = _selectedId;
        var observed = await _session.GetAsync(kind + "/" + Uri.EscapeDataString(id), token);
        if (TrainJson.Text(observed, "id") != id)
            throw new InvalidDataException("The training owner returned a different run identity. No controls were redirected.");
        JsonNode? admission = _admission, checkpoint = _checkpoint, gate = null, linkedCycle = null;
        var admissionKey = _admissionKey; var checkpointKey = _checkpointKey;
        var checkedAdmission = false;
        if (kind == "objectives")
        {
            var setup = _session.State.Setup;
            if (setup?.Id == id && setup.WorkflowId.Length != 0)
            {
                var state = TrainJson.Text(observed, "state");
                var key = id + ":" + setup.WorkflowSha256 + ":" + state;
                var pending = state is "queued" or "planning" or "generating" or "prepared";
                // Admission hashes candidate/binding/evaluator evidence. Revalidate on
                // selection/state changes, explicit Refresh, or every 15s while pending.
                if (_forceEvidence || admission is null || key != _admissionKey ||
                    pending && DateTimeOffset.UtcNow - _admissionCheckedAt >= TimeSpan.FromSeconds(15))
                {
                    var query = "objectives/" + Uri.EscapeDataString(id) + "/admission?workflow_id=" +
                        Uri.EscapeDataString(setup.WorkflowId) + "&workflow_sha256=" + Uri.EscapeDataString(setup.WorkflowSha256);
                    try { admission = await _session.GetAsync(query, token); }
                    catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        admission = new JsonObject { ["objective_id"] = id, ["ready"] = false,
                            ["blockers"] = new JsonArray("The installed training service does not expose objective admission.") };
                    }
                    if (TrainJson.Text(admission, "objective_id") != id)
                        throw new InvalidDataException("The admission observation belongs to a different objective.");
                    admissionKey = key; checkedAdmission = true;
                }
                if (TrainJson.Text(admission, "cycle_id") is { Length: > 0 } linked)
                {
                    linkedCycle = await _session.GetAsync("cycles/" + Uri.EscapeDataString(linked), token);
                    if (TrainJson.Text(linkedCycle, "id") != linked)
                        throw new InvalidDataException("The training owner returned a different linked cycle identity.");
                }
            }
            else admission = null;
        }
        else admission = null;
        if (kind == "jobs" && TrainJson.Text(observed, "cycle") is { Length: > 0 } owner)
        {
            linkedCycle = await _session.GetAsync("cycles/" + Uri.EscapeDataString(owner), token);
            if (TrainJson.Text(linkedCycle, "id") != owner)
                throw new InvalidDataException("The training owner returned a different attempt-owner cycle identity.");
        }
        if (kind == "jobs" && (TrainJson.Text(checkpoint, "job") != id ||
            TrainJson.Text(checkpoint?["checkpoint"], "sha256") != TrainJson.Text(observed["checkpoint"], "sha256")))
            checkpoint = null;
        if (kind == "jobs" && observed["checkpoint"] is JsonObject && (_page is "checkpoints" or "recovery"))
        {
            var key = id + ":" + TrainJson.Text(observed["checkpoint"], "sha256");
            if (_forceEvidence || checkpoint is null || key != _checkpointKey)
                checkpoint = await _session.GetAsync("jobs/" + Uri.EscapeDataString(id) + "/checkpoint", token);
            checkpointKey = key;
        }
        var cycleId = kind == "cycles" ? id : TrainJson.Text(linkedCycle, "id", TrainJson.Text(admission, "cycle_id"));
        if (cycleId.Length != 0 && (_page is "candidate" or "evaluation" or "recovery"))
            gate = await _session.GetAsync("cycles/" + Uri.EscapeDataString(cycleId) + "/gate", token);
        if (!Current(generation) || kind != _selectedKind || id != _selectedId) return;
        // Labels are snapshots from the last catalogue read. Advance the
        // selection with its own observation even when polling a single job.
        var choice = RunChoice(kind, observed);
        if (Selected("runs") is { } entry && entry.Id == choice.Id && entry.Label != choice.Label &&
            Select("runs").ItemsSource is Choice[] choices)
            Choices("runs", choices.Select(x => x.Id == choice.Id ? choice : x), choice.Id);
        _observedKind = kind; _observedId = id;
        _observed = observed; _admission = admission; _checkpoint = checkpoint; _gate = gate; _linkedCycle = linkedCycle;
        _admissionKey = admissionKey; _checkpointKey = checkpointKey; _forceEvidence = false;
        if (checkedAdmission) _admissionCheckedAt = DateTimeOffset.UtcNow;
        PresentRun();
        if (cycleId.Length != 0 && (_page is "run" or "episodes"))
        {
            var currentCycle = linkedCycle ?? observed;
            var count = currentCycle["event_count"] is JsonValue n && n.TryGetValue<int>(out var total) ? total : 0;
            var events = await _session.GetAsync("cycles/" + Uri.EscapeDataString(cycleId) +
                "/events?after=" + Math.Max(0, count - 100).ToString(CultureInfo.InvariantCulture) + "&limit=100", token);
            if (Current(generation) && kind == _selectedKind && id == _selectedId)
            {
                var history = FormatHistory(events["items"]);
                _retainedHistory = history;
                Label("history", history);
                if (_page == "episodes") Label("detail-body", history);
            }
        }
        if (kind == "jobs" && _page == "episodes")
        {
            var offset = _logId == id ? _logOffset : 0;
            var logs = await _session.GetAsync("jobs/" + Uri.EscapeDataString(id) +
                "/logs?stream=worker&offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&limit=16384", token);
            if (Current(generation) && kind == _selectedKind && id == _selectedId)
            {
                var previous = _logId == id && !TrainJson.True(logs, "truncated_since_offset") ? _logText : "";
                _logText = previous + TrainJson.Text(logs, "text");
                if (_logText.Length > 32768) _logText = _logText[^32768..];
                _logId = id;
                if (logs["next_offset"] is JsonValue next && next.TryGetValue<long>(out var nextOffset)) _logOffset = nextOffset;
                Label("detail-body", _logText.Length == 0 ? "No worker log bytes returned." : _logText);
            }
        }
    }

    private async Task ObserveCommandAsync(Func<CancellationToken, Task> action)
    {
        if (_disposed || _busy || !_initialized) return;
        _busy = true; _generation++;
        UpdateActions();
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_disposed) Label("status", error.Message); }
        finally { _busy = false; if (!_disposed) UpdateActions(); }
    }

    private void LoadSetup(TrainSetup setup)
    {
        if (_disposed) return;
        var previous = _assigning;
        _assigning = true;
        try
        {
            Input("objective").Text = setup.Objective;
            Input("instructions").Text = setup.Instructions;
            Input("constraints").Text = setup.Constraints;
            Input("checkpoint-digest").Text = setup.StartingSha256 ?? "";
            Input("ram").Text = (setup.RamMib / 1024.0).ToString("0.###", CultureInfo.InvariantCulture);
            Input("vram").Text = (setup.VramMib / 1024.0).ToString("0.###", CultureInfo.InvariantCulture);
            Input("temperature").Text = setup.MaxGpuTemperatureC.ToString(CultureInfo.InvariantCulture);
            Input("wall").Text = (setup.MaxWallSeconds / 60.0).ToString("0.###", CultureInfo.InvariantCulture);
            Input("power").Text = setup.PowerWatts?.ToString(CultureInfo.InvariantCulture) ?? "";
            Input("inactivity").Text = setup.InactivitySeconds is { } seconds ? (seconds / 60.0).ToString("0.###", CultureInfo.InvariantCulture) : "";
            Input("rows").Text = setup.GeneratedRows.ToString(CultureInfo.InvariantCulture);
            Input("tokens").Text = setup.MaxOutputTokens.ToString(CultureInfo.InvariantCulture);
            foreach (var (key, id) in new[] { ("mentor", setup.MentorModel), ("target", setup.TargetModel),
                ("reviewer", setup.ReviewerModel), ("backend", setup.BackendId), ("promotion", setup.PromotionPolicy), ("workflow", setup.WorkflowId),
                ("device-one", setup.DeviceIds.FirstOrDefault() ?? ""), ("device-two", setup.DeviceIds.Skip(1).FirstOrDefault() ?? ""),
                ("starting-kind", setup.StartingKind) })
                Select(key).SelectedItem = (Select(key).ItemsSource as Choice[])?.FirstOrDefault(x => x.Id == id);
            _seed = setup.SeedDataset;
            _dirty = false;
            Label("dataset", _seed is null ? "No existing dataset selected. The mentor will prepare candidate text from your objective." :
                Path.GetFileName(_seed.Path) + "\nSHA-256 " + _seed.Sha256 + "\nThe original file is preserved.");
            Label("saved", _session.State.Setup?.Id != setup.Id ? "" :
                _session.State.ConfirmedSetup is not null ? "Saved " + setup.SavedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) :
                _session.State.Pending?.Route == "objectives" ? "Awaiting confirmation. Reconcile the saved request." :
                "Local draft. Review and save this setup before starting.");
        }
        finally { _assigning = previous; }
    }

    private TrainSetup CaptureSetup()
    {
        static double Number(string text, string label)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
                throw new InvalidDataException(label + " must be a finite number.");
            return value;
        }
        int Integer(string key, string label, double scale = 1)
        {
            var number = Number(Value(key), label) * scale;
            if (number != Math.Truncate(number) || number is < 0 or > int.MaxValue)
                throw new InvalidDataException(label + " must resolve to a whole supported value.");
            return (int)number;
        }
        int? Optional(string key, string label, double scale = 1) =>
            Value(key).Length == 0 ? null : Integer(key, label, scale);
        var start = Selected("starting-kind")?.Id ?? "base";
        return new TrainSetup
        {
            Objective = Value("objective"), Instructions = Value("instructions"),
            Constraints = Value("constraints"), MentorModel = Selected("mentor")?.Id ?? "",
            TargetModel = Selected("target")?.Id ?? "", ReviewerModel = Selected("reviewer")?.Id ?? "",
            BackendId = Selected("backend")?.Id ?? "", PromotionPolicy = Selected("promotion")?.Id ?? "manual", WorkflowId = Selected("workflow")?.Id ?? "",
            WorkflowSha256 = TrainJson.Text(Selected("workflow")?.Record, "sha256"),
            DeviceIds = new[] { Selected("device-one")?.Id ?? "", Selected("device-two")?.Id ?? "" }.Where(x => x.Length != 0).ToArray(),
            SeedDataset = _seed, StartingKind = start, StartingSha256 = start == "base" ? null : Value("checkpoint-digest").ToLowerInvariant(),
            RamMib = Integer("ram", "RAM ceiling", 1024), VramMib = Integer("vram", "Device memory ceiling", 1024),
            MaxGpuTemperatureC = Number(Value("temperature"), "Temperature ceiling"),
            MaxWallSeconds = Integer("wall", "Time limit", 60), PowerWatts = Optional("power", "Power ceiling"),
            InactivitySeconds = Optional("inactivity", "Inactivity threshold", 60),
            GeneratedRows = Integer("rows", "Candidate rows"), MaxOutputTokens = Integer("tokens", "Mentor output tokens")
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        Deactivate();
        _disposed = true;
        _timer.Tick -= OnTick;
        _view?.Dispose();
        try { _lifetime.Cancel(); }
        finally
        {
            try { _loader.Dispose(); }
            finally { _lifetime.Dispose(); Content = null; }
        }
        // No pause/cancel request is emitted: Dulche owns the durable objective.
        // Late HTTP acknowledgements retain/reconcile their journal without
        // publishing into this retired authored presentation.
    }
}
