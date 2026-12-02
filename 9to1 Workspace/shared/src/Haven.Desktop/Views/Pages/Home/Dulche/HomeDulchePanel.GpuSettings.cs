using System.ComponentModel;
using System.Text.Json.Nodes;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeDulchePanel
{
    private sealed record GpuConnectionDraft(string Id, string Name, string ConnectionKind, bool Enabled, bool Available, string Reason);
    private sealed record GpuSelectionSnapshot(long Revision, long EditVersion, GpuConnectionDraft[] Devices);
    private GpuConnectionDraft[] _gpuDevices = [];
    private long? _gpuRevision;
    private long _gpuEditVersion, _gpuReadSequence;
    private bool _gpuSettingsAvailable, _gpuSettingsDirty, _gpuSettingsConflict, _gpuCanApply;
    private string _gpuApplyReason = "", _gpuQualification = "Runtime qualification has not been reported.";
    private DateTimeOffset _gpuObservedAt;
    private string _gpuStatus = "Checking connected GPUs…";

    private bool CanEditGpuSettings => _active && _connected && !_operating && !_generating &&
        !_runStopUnconfirmed && !HasActiveInferenceOperation && _gpuSettingsAvailable && _gpuCanApply && !_gpuSettingsConflict;

    private GpuSelectionSnapshot? CaptureGpuSelection() => _gpuRevision is { } revision
        ? new(revision, _gpuEditVersion, [.. _gpuDevices]) : null;

    private bool TryGetGpuValue(object item, string path, out object? value)
    {
        value = null;
        if (item is not GpuConnectionDraft gpu) return false;
        value = path.ToLowerInvariant() switch
        {
            "target" => gpu,
            "name" => gpu.Name,
            "id" or "identity" => gpu.Id,
            "enabled" => gpu.Enabled,
            "modern" => gpu.ConnectionKind == "modern",
            "v100" => gpu.ConnectionKind == "tesla-v100-vm",
            "editable" => CanEditGpuSettings,
            "togglelabel" => gpu.Enabled ? "Remove from inference" : "Use for inference",
            "togglename" => (gpu.Enabled ? "Remove " : "Select ") + gpu.Name + " for inference",
            "modernname" => "Modern Generation connection for " + gpu.Name,
            "v100name" => "Tesla V100 connection for " + gpu.Name,
            "description" => gpu.ConnectionKind == "tesla-v100-vm"
                ? "Isolated in a VM; uses Volta Forever for maximum compatibility."
                : "Connect directly through a supported native GPU backend.",
            "status" => (gpu.Enabled ? "Selected" : "Not selected") + " · " +
                (gpu.Available ? "Connected" : "Unavailable") +
                (string.IsNullOrWhiteSpace(gpu.Reason) ? "" : " · " + gpu.Reason),
            _ => null
        };
        return value is not null;
    }

    private void EditGpuSelection(string command, object? parameter)
    {
        if (!CanEditGpuSettings || parameter is not GpuConnectionDraft gpu ||
            !_gpuDevices.Any(row => ReferenceEquals(row, gpu))) return;
        var changed = command switch
        {
            "dulche.gpu.toggle" => gpu with { Enabled = !gpu.Enabled },
            "dulche.gpu.modern" => gpu with { ConnectionKind = "modern" },
            "dulche.gpu.v100" => gpu with { ConnectionKind = "tesla-v100-vm" },
            _ => gpu
        };
        if (changed == gpu) return;
        _gpuDevices = _gpuDevices.Select(row => ReferenceEquals(row, gpu) ? changed : row).ToArray();
        _gpuSettingsDirty = true;
        _gpuEditVersion++;
        _gpuStatus = "Unsaved GPU selection. Save to apply it on the next model start.";
        RenderGpuSettings();
    }

    private void RenderGpuSettings()
    {
        _bindings.Set("GpuDevices", _gpuDevices);
        _bindings.Set("GpuDevicesEmpty", _gpuSettingsAvailable && _gpuDevices.Length == 0);
        _bindings.Set("GpuSettingsStatus", _gpuSettingsConflict
            ? "GPU settings changed elsewhere. Your draft is retained; reload settings before saving."
            : !_gpuCanApply && _gpuSettingsAvailable ? "GPU changes are paused. " + _gpuApplyReason : _gpuStatus);
        _bindings.Set("GpuQualification", _gpuQualification);
        _bindings.Set("GpuSelectionSummary", _gpuDevices.Length == 0 ? "" :
            $"{_gpuDevices.Count(row => row.Enabled)} of {_gpuDevices.Length} GPUs selected. Multiple selected GPUs form the requested inference pool.");
        State(_controls["gpu-save"], "IsEnabled", CanEditGpuSettings && _gpuSettingsDirty && _gpuDevices.Length > 0);
        State(_controls["gpu-refresh"], "IsEnabled", _connected && !_operating && !_generating && !_runStopUnconfirmed && !HasActiveInferenceOperation);
        // Repeated cards also depend on current operation state, not only their row identity.
        _presentationChanged?.Invoke(this, new PropertyChangedEventArgs("GpuDevices"));
    }

    private static (long Revision, GpuConnectionDraft[] Devices) ParseGpuSettings(JsonNode observed)
    {
        if (observed is not JsonObject || observed["schema"] is not JsonValue schema || !schema.TryGetValue<int>(out var version) || version != 1 ||
            observed["revision"] is not JsonValue revisionValue || !revisionValue.TryGetValue<long>(out var revision) || revision < 0 ||
            observed["devices"] is not JsonArray devices || devices.Count > 64)
            throw new InvalidDataException("The service did not return supported GPU connection settings.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<GpuConnectionDraft>();
        foreach (var row in devices)
        {
            var id = Value(row, "id");
            var name = Value(row, "name");
            var kind = Value(row, "connection_kind");
            if (row is not JsonObject || string.IsNullOrWhiteSpace(id) || id.Length > 256 || !ids.Add(id) ||
                string.IsNullOrWhiteSpace(name) || kind is not ("modern" or "tesla-v100-vm") ||
                row?["enabled"] is not JsonValue enabledValue || !enabledValue.TryGetValue<bool>(out var enabled) ||
                row["available"] is not JsonValue availableValue || !availableValue.TryGetValue<bool>(out var available))
                throw new InvalidDataException("The service returned an invalid or duplicate GPU identity.");
            result.Add(new(id, name, kind, enabled, available, Value(row, "reason")));
        }
        return (revision, result.ToArray());
    }

    private void ObserveGpuSettings(JsonNode observed, bool discardDraft)
    {
        var (revision, devices) = ParseGpuSettings(observed);
        _gpuSettingsAvailable = true;
        _gpuCanApply = observed["can_apply"] is JsonValue canApply && canApply.TryGetValue<bool>(out var allowed) && allowed;
        _gpuApplyReason = Value(observed, "apply_reason");
        if (!_gpuCanApply && string.IsNullOrWhiteSpace(_gpuApplyReason))
            _gpuApplyReason = "The service has not reported that GPU settings can be applied.";
        _gpuQualification = string.Join("\n", new[] { ("native_thunder", "Native Thunder inference"), ("mixed_gpu", "Mixed GPU inference") }
            .Select(entry =>
            {
                var item = (observed["qualification"] as JsonObject)?[entry.Item1] as JsonObject;
                var ready = item?["ready"] is JsonValue flag && flag.TryGetValue<bool>(out var qualified) && qualified;
                var reason = Value(item, "reason");
                return entry.Item2 + (ready ? ": Qualified" : ": Not qualified") +
                    (string.IsNullOrWhiteSpace(reason) ? (ready ? "." : ". No runtime qualification has been reported.") : ". " + reason);
            }));
        _gpuObservedAt = DateTimeOffset.UtcNow;
        if (_gpuSettingsDirty && !discardDraft)
        {
            var sameInventory = _gpuDevices.Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
                .SetEquals(devices.Select(row => row.Id));
            _gpuSettingsConflict |= revision != _gpuRevision || !sameInventory;
            if (!_gpuSettingsConflict)
            {
                var current = devices.ToDictionary(row => row.Id, StringComparer.Ordinal);
                _gpuDevices = _gpuDevices.Select(row => row with
                { Available = current[row.Id].Available, Reason = current[row.Id].Reason }).ToArray();
            }
        }
        else
        {
            _gpuRevision = revision;
            _gpuDevices = devices;
            _gpuSettingsDirty = _gpuSettingsConflict = false;
            _gpuStatus = devices.Length == 0 ? "No GPUs have been reported. Refresh after connecting a device."
                : "Choose the GPUs and their connection modes. Saved choices apply on the next model start.";
        }
        RenderGpuSettings();
    }

    private async Task RefreshGpuSettingsAsync(CancellationToken token)
    {
        if (_operating || DateTimeOffset.UtcNow - _gpuObservedAt < TimeSpan.FromSeconds(20)) return;
        var sequence = ++_gpuReadSequence;
        try
        {
            var observed = await _client.GetAsync("inference/gpus", token);
            if (!_active || _operating || sequence != _gpuReadSequence) return;
            ObserveGpuSettings(observed, discardDraft: false);
        }
        // This optional endpoint may be missing or return an older schema.
        // Never turn an otherwise healthy model/status connection into a disconnection.
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidDataException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            if (!_active || sequence != _gpuReadSequence) return;
            _gpuSettingsAvailable = false;
            _gpuObservedAt = DateTimeOffset.UtcNow;
            _gpuStatus = "GPU settings unavailable. " + error.Message;
            RenderGpuSettings();
        }
    }

    private async Task ManageGpuSettingsAsync(CommandIntent intent, CancellationToken token)
    {
        if (_generating || _runStopUnconfirmed || HasActiveInferenceOperation)
            throw new InvalidOperationException("Finish the active inference operation before changing GPU settings.");
        ++_gpuReadSequence;
        if (intent.Command == "gpu-refresh")
        {
            var observed = await _client.GetAsync("inference/gpus", token);
            if (_active) ObserveGpuSettings(observed, discardDraft: true);
            return;
        }
        var snapshot = intent.GpuSelection ?? throw new InvalidOperationException("Read GPU settings before saving.");
        if (!_gpuSettingsAvailable || !_gpuCanApply || _gpuSettingsConflict || snapshot.Revision != _gpuRevision)
            throw new InvalidOperationException("Reload GPU settings before saving this selection.");
        JsonNode result;
        try
        {
            result = await _client.PostAsync("inference/gpus", new
            {
                revision = snapshot.Revision,
                devices = snapshot.Devices.Select(row => new { id = row.Id, connection_kind = row.ConnectionKind, enabled = row.Enabled }).ToArray()
            }, token);
        }
        catch (HttpRequestException error)
        {
            // A rejected save never acknowledges or replaces the retained draft. Read
            // current authority on the next poll to distinguish busy from a revision conflict.
            _gpuStatus = "GPU selection was not saved. " + error.Message;
            _gpuObservedAt = default;
            if (_active) RenderGpuSettings();
            throw;
        }
        if (!_active) return;
        if (snapshot.EditVersion != _gpuEditVersion)
        {
            _gpuSettingsConflict = true;
            RenderGpuSettings();
            return;
        }
        ObserveGpuSettings(result, discardDraft: true);
        _gpuStatus = "GPU selection saved for the next model start. Runtime availability is shown for each device.";
        RenderGpuSettings();
    }
}
