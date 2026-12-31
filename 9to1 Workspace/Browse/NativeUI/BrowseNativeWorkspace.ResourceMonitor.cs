using Haven.Application.Haven;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private bool _monitorOpen;
    private CancellationTokenSource? _monitorSession;
    private HavenResourceMonitorSnapshot? _monitor;
    private string? _monitorError;

    private void CloseResourceMonitor()
    {
        _monitorOpen = false;
        var session = _monitorSession;
        _monitorSession = null;
        session?.Cancel();
        _monitor = null;
        _monitorError = null;
    }

    private void OpenResourceMonitor()
    {
        if (!_profileMenuOpen || _hostContext is not IHavenResourceMonitorContext provider) return;
        lock (_sourceGate) CheckAdmission(_originalOperations);
        CloseResourceMonitor();
        _toolsOpen = _managePageOpen = _storagePanelOpen = _workspaceToolsOpen = false;
        _monitorOpen = true;
        _monitorSession = new CancellationTokenSource();
        var read = ObserveResourceMonitorAsync(provider, _monitorSession);
        lock (_sourceGate) Retain(_originalOperations, read);
        Changed();
    }

    // The session starts only on expansion. Serial reads never pile up when
    // Dulche is slow. Closing or changing the tab invalidates late responses.
    private async Task ObserveResourceMonitorAsync(IHavenResourceMonitorContext provider, CancellationTokenSource session)
    {
        await Task.Yield();
        using (session)
        {
            try
            {
                while (ReferenceEquals(_monitorSession, session) && IsOriginalPublicationCurrent)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    var snapshot = await provider.ReadResourceMonitorAsync(timeout.Token);
                    if (!ReferenceEquals(_monitorSession, session) || !IsOriginalPublicationCurrent) return;
                    _monitor = snapshot;
                    _monitorError = snapshot is null ? "Local measurements unavailable." : snapshot.UnavailableReason;
                    Changed();
                    if (_monitorError is not null) break;
                    await Task.Delay(TimeSpan.FromSeconds(_toolbarLayout.MonitorIntervalSeconds), session.Token);
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception failure)
            {
                if (!ReferenceEquals(_monitorSession, session) || !IsOriginalPublicationCurrent) return;
                _monitor = null;
                _monitorError = failure is OperationCanceledException
                    ? "The model service took too long. Try refreshing."
                    : "Local measurements unavailable. Try refreshing.";
                Changed();
            }
            finally
            {
                // A failed read leaves the panel open for an explicit retry.
                if (ReferenceEquals(_monitorSession, session))
                    _monitorSession = null;
            }
        }
    }

    private string MonitorModel()
    {
        if (_monitor is not { } data) return _monitorError is null ? "Reading local activity…" : "Model unavailable";
        var name = string.IsNullOrWhiteSpace(data.SelectedModel) ? "No model selected" : data.SelectedModel;
        var phase = data.RuntimePhase.ToLowerInvariant() switch
        {
            "loading" or "starting" => "Loading",
            "unloading" or "stopping" => "Unloading",
            "error" or "failed" => "Failed",
            "queued" or "waiting" => "Waiting",
            "unavailable" or "unknown" => "Unavailable",
            "ready" or "idle" or "loaded" => "Idle",
            _ => MonitorDebug ? data.RuntimePhase : "Unavailable"
        };
        if (data.ActiveRequests > 0 && phase == "Idle") phase = "Working";
        return $"{name} · {phase}";
    }

    private string MonitorRate() => _monitor switch
    {
        { ActiveRequests: > 1 } => "Speed varies across active requests",
        { ActiveRequests: 1, TokensPerSecond: { } rate } => $"Current request · {rate:N1} tokens/s",
        { ActiveRequests: 1 } => "Waiting for a measured rate",
        { TokensPerSecond: { } rate } => $"Last request · {rate:N1} tokens/s",
        _ => "No measured generation speed yet"
    };

    private bool MonitorDebug => _hostContext is IHavenResourceMonitorContext { ShowResourceDiagnostics: true };

    private string MonitorActivity()
    {
        if (_monitor is not { } data) return string.Empty;
        var parts = new List<string>(2);
        if (MonitorDebug || data.ActiveRequests > 0)
            parts.Add(data.ActiveRequests == 1 ? "1 request" : $"{data.ActiveRequests} requests");
        if (data.ActiveAgents is { } agents && (agents > 0 || MonitorDebug))
            parts.Add(agents == 1 ? "1 agent task" : $"{agents} agent tasks");
        return string.Join(" · ", parts);
    }

    private sealed record MemoryRow(string Key, string Name, string Label, string Description, long Used, long Total);

    private MemoryRow[] MonitorMemory()
    {
        if (_monitor is not { } data) return [];
        var rows = new List<MemoryRow>();
        void Add(string key, string title, string fullName, long used, long total, long free)
        {
            if (total <= 0 || used < 0 || used > total || free < 0 || free > total) return;
            var label = $"{used / 1024d:N1} / {total / 1024d:N1} GiB";
            var description = $"{fullName} · {label} used · {free / 1024d:N1} GiB free";
            rows.Add(new(key, title, label, description, used, total));
        }
        Add("ram", "RAM", "System memory", data.RamTotalMiB - data.RamAvailableMiB,
            data.RamTotalMiB, data.RamAvailableMiB);
        for (var i = 0; i < data.Gpus.Count; ++i)
        {
            var gpu = data.Gpus[i];
            var name = gpu.Name.Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase)
                .Replace("GeForce ", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (string.IsNullOrEmpty(name)) name = $"GPU {i + 1}";
            Add($"gpu-{i}", name, string.IsNullOrWhiteSpace(gpu.Name) ? name : gpu.Name,
                gpu.UsedMiB, gpu.TotalMiB, gpu.FreeMiB);
        }
        return rows.ToArray();
    }
}
