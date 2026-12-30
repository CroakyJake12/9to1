using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>One inference-device editor in Connections and Models. Physical
/// selections are durable only in Dulche. Changing this draft never starts,
/// stops, qualifies or reallocates an engine.</summary>
internal sealed class DulcheGpuConnections : UserControl, ICuiWritableBindingContext, ICuiRepeatItemBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    internal sealed record Device(string Id, string Name, string Kind, bool Enabled, bool Available)
    {
        internal bool ModeMatches => Name.Contains("v100", StringComparison.OrdinalIgnoreCase) == (Kind == "tesla-v100-vm");
    }

    internal sealed record Selection(long Revision, long EditVersion, Device[] Devices);
    private sealed record Report(long Revision, Device[] Devices, bool CanApply, string Qualification);

    private readonly DulcheLocalClient _client;
    private readonly Func<bool> _canUse;
    private readonly Func<string, Task> _command;
    private readonly CuiViewModel _bindings = new();
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly Button _save = new(), _refresh = new();
    private readonly Dictionary<string, string> _memory = new(StringComparer.OrdinalIgnoreCase);
    private Report? _saved;
    private Device[] _devices = [];
    private bool _conflict, _disposed;
    private long _edit, _read;
    private DateTimeOffset _sampled;
    private string _notice = string.Empty;

    internal DulcheGpuConnections(DulcheLocalClient client, Func<bool> canUse,
        Func<string, Task> command, CuiThemePreferenceContext? theme)
    {
        _client = client;
        _canUse = canUse;
        _command = command;
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _bindings.PropertyChanged += Changed;
        _loader.BindAuthoredControl("dulche-gpu-save", _ => _save);
        _loader.BindAuthoredControl("dulche-gpu-refresh", _ => _refresh);
        _loader.SetBindingContext(this);
        _loader.SetActionDispatcher(this);
        using var stream = typeof(DulcheGpuConnections).Assembly
            .GetManifestResourceStream("Haven.Desktop.Home.GpuConnections.cui")
            ?? throw new InvalidDataException("Missing inference GPU controls.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var result = _loader.TryLoad(parser.Parse(reader.ReadToEnd(), "GpuConnections.cui"));
        if (result.Root is null || parser.Diagnostics.Diagnostics.Concat(result.Diagnostics)
                .Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The GPU connection settings could not be displayed.");
        _loader.WireBindings(result.Root);
        Content = result.Root;
        _refresh.Click += OnRefresh;
        _save.Click += OnSave;
        Render();
    }

    private event PropertyChangedEventHandler? _changed;
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    { add => _changed += value; remove => _changed -= value; }
    private void Changed(object? sender, PropertyChangedEventArgs args) => _changed?.Invoke(this, args);
    public bool TryGetValue(string path, out object? value) => _bindings.TryGetValue(path, out value);
    public bool TrySetValue(string path, object? value) => false;
    public bool TrySetItemValue(object item, string path, object? value) => false;

    private bool Dirty => _saved is { } saved && !EqualSelection(_devices, saved.Devices);
    private bool CanEdit => !_disposed && _canUse() && !_conflict && _saved is { CanApply: true };
    private bool CanSave => CanEdit && Dirty && _devices.Length > 0 && _devices.All(d => d.ModeMatches);

    private async void OnSave(object? sender, EventArgs args)
    {
        if (CanSave) await _command("gpu-save");
    }
    private async void OnRefresh(object? sender, EventArgs args)
    {
        if (!_disposed && _canUse()) await _command("gpu-refresh");
    }
    internal Selection? Capture() => CanSave && _saved is { } saved ? new(saved.Revision, _edit, [.. _devices]) : null;
    private static bool EqualSelection(Device[] left, Device[] right) =>
        left.Length == right.Length && left.All(a => right.Any(b =>
            b.Id == a.Id && b.Kind == a.Kind && b.Enabled == a.Enabled));

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        if (item is not Device gpu) return false;
        value = path.ToLowerInvariant() switch
        {
            "target" => gpu,
            "id" => gpu.Id,
            "name" => gpu.Name,
            "memory" => _memory.GetValueOrDefault(gpu.Id, "No recent memory reading"),
            "enabled" => gpu.Enabled,
            "modern" => gpu.Kind == "modern",
            "v100" => gpu.Kind == "tesla-v100-vm",
            "editable" => CanEdit,
            "togglelabel" => gpu.Enabled ? "Remove from inference" : "Use for inference",
            "togglename" => (gpu.Enabled ? "Remove " : "Select ") + gpu.Name + " for inference",
            "modernname" => "Modern Generation connection for " + gpu.Name,
            "v100name" => "Tesla V100 connection for " + gpu.Name,
            "description" => gpu.Kind == "tesla-v100-vm"
                ? "Isolated in a VM. Uses Volta Forever for maximum compatibility."
                : "Connect directly through a supported native GPU backend.",
            "status" => (gpu.Enabled ? "Selected" : "Not selected") + " · " +
                (!gpu.ModeMatches ? "Incompatible connection mode" :
                    gpu.Available ? "Available" : "Unavailable. Check the runtime connection."),
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "dulche.gpu.toggle" or "dulche.gpu.modern" or "dulche.gpu.v100" => CanEdit,
        _ => null
    };

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsActionAvailable(command) != true || parameter is not Device gpu ||
            !_devices.Any(d => ReferenceEquals(d, gpu))) return ValueTask.CompletedTask;
        var next = command switch
        {
            "dulche.gpu.toggle" => gpu with { Enabled = !gpu.Enabled },
            "dulche.gpu.modern" => gpu with { Kind = "modern" },
            "dulche.gpu.v100" => gpu with { Kind = "tesla-v100-vm" },
            _ => gpu
        };
        if (next == gpu) return ValueTask.CompletedTask;
        _devices = _devices.Select(d => ReferenceEquals(d, gpu) ? next : d).ToArray();
        _edit++;
        _notice = "";
        Render();
        return ValueTask.CompletedTask;
    }

    internal void Reset()
    {
        _read++;
        _edit++;
        _saved = null;
        _devices = [];
        _memory.Clear();
        _conflict = false;
        _sampled = default;
        _notice = "";
        Render();
    }

    internal void Render()
    {
        if (_disposed) return;
        var incompatible = _devices.FirstOrDefault(d => !d.ModeMatches);
        var status = _conflict ? "The GPU list or settings changed. Reload to review the current selection." :
            _notice.Length > 0 ? _notice :
            _saved is null ? "Read the current selection from Dulche on this device." :
            !_saved.CanApply ? "Changes are paused. Wait for Dulche to become idle, then reload." :
            incompatible is not null ? $"Choose the compatible connection mode for {incompatible.Name}." :
            Dirty ? "Unsaved changes. Running models keep their current placement." :
            "Saved settings apply at the next model start.";
        _bindings.Set("GpuDevices", _devices);
        _bindings.Set("GpuObserved", _saved is not null);
        _bindings.Set("GpuDevicesEmpty", _saved is not null && _devices.Length == 0);
        _bindings.Set("GpuSettingsStatus", status);
        _bindings.Set("GpuQualification", _saved?.Qualification ?? "");
        _bindings.Set("GpuSelectionSummary", _devices.Length == 0 ? "" :
            $"{_devices.Count(row => row.Enabled)} of {_devices.Length} selected · {_devices.Count(row => row.Available && row.ModeMatches)} available");
        _bindings.Set("GpuSaveLabel", "Save GPU selection");
        _bindings.Set("GpuRefreshLabel", _saved is null ? "Review GPUs" : Dirty ? "Discard changes and reload" : "Reload GPU settings");
        Set(_save, CanSave);
        Set(_refresh, _canUse());
        _changed?.Invoke(this, new("GpuDevices"));
    }

    private static void Set(Button control, bool enabled) => CuiPropertyPresentation.Set(control, "IsEnabled", enabled,
        CuiPropertyLevel.Instance, "Dulche inference devices", order: 2);

    private static string Read(JsonNode? row, string key) =>
        row is JsonObject obj && obj[key] is JsonValue text && text.TryGetValue<string>(out var value) ? value : "";

    private static Report Parse(JsonNode observed)
    {
        if (observed is not JsonObject || observed["schema"] is not JsonValue schema ||
            !schema.TryGetValue<int>(out var version) || version != 1 ||
            observed["revision"] is not JsonValue number || !number.TryGetValue<long>(out var revision) || revision < 0 ||
            observed["devices"] is not JsonArray devices || devices.Count > 64 ||
            Read(observed, "apply") != "next-start")
            throw new InvalidDataException("Dulche returned unsupported GPU settings.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<Device>();
        foreach (var row in devices)
        {
            var id = Read(row, "id");
            var name = Read(row, "name");
            var kind = Read(row, "connection_kind");
            if (row is not JsonObject || !id.StartsWith("GPU-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(id[4..], "D", out var physical) || physical == Guid.Empty || !ids.Add(id) ||
                string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl) ||
                kind is not ("modern" or "tesla-v100-vm") ||
                row["enabled"] is not JsonValue enabledValue || !enabledValue.TryGetValue<bool>(out var enabled) ||
                row["available"] is not JsonValue availableValue || !availableValue.TryGetValue<bool>(out var available))
                throw new InvalidDataException("Invalid or duplicate physical GPU.");
            result.Add(new(id, name, kind, enabled, available));
        }
        var qualification = observed["qualification"] as JsonObject;
        string Status(string key) => qualification?[key] is not JsonObject state ||
            state["ready"] is not JsonValue flag || !flag.TryGetValue<bool>(out var ready)
                ? "not reported" : ready ? "qualified" : "not qualified";
        var description = $"Native Thunder across devices · {Status("native_thunder")}\nMixed GPU inference · {Status("mixed_gpu")}";
        var canApply = observed["can_apply"] is JsonValue permitted && permitted.TryGetValue<bool>(out var allowed) && allowed;
        return new(revision, result.ToArray(), canApply, description);
    }

    private void ReadMemory(JsonObject? resources)
    {
        _memory.Clear();
        if (resources?["gpus"] is not JsonArray gpus || gpus.Count > 64) return;
        foreach (var group in gpus.OfType<JsonObject>().GroupBy(gpu => Read(gpu, "uuid"), StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 1) continue;
            var row = group.First();
            if (row["total_mib"] is JsonValue capacity && capacity.TryGetValue<long>(out var total) &&
                row["free_mib"] is JsonValue available && available.TryGetValue<long>(out var free) &&
                total > 0 && free >= 0 && free <= total)
                _memory[group.Key] = $"{free:N0} MiB free of {total:N0} MiB";
        }
    }

    private void Observe(Report report, bool discardDraft)
    {
        _sampled = DateTimeOffset.UtcNow;
        _notice = "";
        if (Dirty && !discardDraft && _saved is { } basis)
        {
            _conflict |= report.Revision != basis.Revision || !EqualSelection(basis.Devices, report.Devices);
            if (!_conflict)
            {
                _saved = report;
                _devices = _devices.Select(row =>
                    report.Devices.Single(observed => observed.Id == row.Id) with
                    { Kind = row.Kind, Enabled = row.Enabled }).ToArray();
            }
        }
        else
        {
            _saved = report;
            _devices = [.. report.Devices];
            _conflict = false;
            _edit++;
        }
        Render();
    }

    private static bool ExpectedFailure(Exception error, CancellationToken token) =>
        error is IOException or HttpRequestException or InvalidDataException or JsonException ||
        error is OperationCanceledException && !token.IsCancellationRequested;

    // Models already polls status. Retain an unsaved draft over those reads.
    internal async Task ObserveAsync(JsonObject? resources, CancellationToken token)
    {
        if (_disposed || !_canUse()) return;
        ReadMemory(resources);
        if (DateTimeOffset.UtcNow - _sampled < TimeSpan.FromSeconds(20)) { Render(); return; }
        var read = ++_read;
        try
        {
            var observed = Parse(await _client.GetAsync("inference/gpus", token));
            if (_disposed || !_canUse() || read != _read) return;
            Observe(observed, discardDraft: false);
        }
        catch (Exception error) when (ExpectedFailure(error, token))
        {
            if (!_disposed && read == _read) Failed(false);
        }
    }

    private void Failed(bool saving)
    {
        _sampled = DateTimeOffset.UtcNow;
        _notice = saving ? "Dulche could not confirm this save. Reload before making another change." :
            "GPU settings unavailable. Check the local Dulche connection and try again.";
        if (_saved is not null) _saved = _saved with { CanApply = false };
        _memory.Clear();
        Render();
    }

    internal async Task ManageAsync(string command, Selection? submitted,
        Func<CancellationToken, Task<bool>> admitted, CancellationToken token)
    {
        if (_disposed || command is not ("gpu-save" or "gpu-refresh")) return;
        var saving = command == "gpu-save";
        var read = ++_read;
        async Task<bool> CurrentAsync()
        {
            token.ThrowIfCancellationRequested();
            return !_disposed && read == _read && await admitted(token) && !_disposed && read == _read;
        }
        try
        {
            if (!await CurrentAsync()) return;
            var live = Parse(await _client.GetAsync("inference/gpus", token));
            if (!await CurrentAsync()) return;
            if (saving)
            {
                if (submitted is null || _saved is not { CanApply: true } basis || _conflict ||
                    submitted.EditVersion != _edit || submitted.Revision != basis.Revision ||
                    !EqualSelection(submitted.Devices, _devices) || !Dirty || submitted.Devices.Length == 0 ||
                    submitted.Devices.Any(gpu => !gpu.ModeMatches))
                    throw new InvalidDataException("The submitted GPU selection is no longer current.");
                if (!live.CanApply || live.Revision != basis.Revision || !EqualSelection(basis.Devices, live.Devices))
                {
                    Observe(live, discardDraft: false);
                    return;
                }
                var payload = new
                {
                    revision = submitted.Revision,
                    devices = submitted.Devices.Select(row =>
                        new { id = row.Id, connection_kind = row.Kind, enabled = row.Enabled }).ToArray()
                };
                // The device-local owner rechecks identity, revision, active jobs
                // and mode compatibility under its lifecycle lock. Never auto-retry.
                var saved = Parse(await _client.PostAsync("inference/gpus", payload, token));
                if (!await CurrentAsync()) return;
                live = Parse(await _client.GetAsync("inference/gpus", token));
                if (!await CurrentAsync()) return;
                if (submitted.EditVersion != _edit || saved.Revision != checked(submitted.Revision + 1) ||
                    live.Revision != saved.Revision || !EqualSelection(saved.Devices, submitted.Devices) ||
                    !EqualSelection(live.Devices, submitted.Devices))
                {
                    _conflict = true;
                    Render();
                    return;
                }
            }
            JsonObject? resources = null;
            try
            {
                var status = await _client.GetAsync("status", token);
                resources = (status as JsonObject)?["resources"] as JsonObject;
            }
            catch (Exception ex) when (ExpectedFailure(ex, token)) { /* Telemetry is optional. */ }
            if (!await CurrentAsync()) return;
            ReadMemory(resources);
            Observe(live, discardDraft: true);
            if (saving)
            {
                _notice = "Dulche confirmed your selection for the next model start.";
                Render();
            }
        }
        catch (Exception error) when (ExpectedFailure(error, token))
        {
            if (!_disposed && read == _read) Failed(saving);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        ++_read;
        _bindings.PropertyChanged -= Changed;
        _refresh.Click -= OnRefresh;
        _save.Click -= OnSave;
        _loader.Dispose();
        Content = null;
    }
}
