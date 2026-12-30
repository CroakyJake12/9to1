using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>The provider overview reads actor-bound metadata only. An explicit
/// GPU action uses that same Home lifetime and the device-local Dulche owner.
/// No key, provider inference or engine lifecycle action is needed.</summary>
internal sealed class HomeModelConnections : UserControl, IDisposable
{
    private readonly DesktopCloudModels _owner;
    private readonly DulcheGpuConnections? _gpus;
    private bool _gpuAdmitted;
    private readonly Func<Func<CancellationToken, Task>, CancellationToken, Task> _run;
    private readonly Func<CancellationToken, Task<bool>> _admitted;
    private readonly CuiControlLoader _loader = new();
    private readonly CuiViewModel _bindings = new();
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly Button _refresh = new();
    private readonly TextBlock _status = new();
    private bool _active, _busy, _disposed;
    private long _view;

    internal HomeModelConnections(DesktopCloudModels owner,
        Func<Func<CancellationToken, Task>, CancellationToken, Task> run,
        Func<CancellationToken, Task<bool>> admitted, CuiThemePreferenceContext? theme, DulcheLocalClient? dulche = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _admitted = admitted ?? throw new ArgumentNullException(nameof(admitted));
        _work = new(StopAsync, CleanupAsync);
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        if (dulche is not null)
        {
            _gpus = new(dulche, CanUseGpus, RunGpuActionAsync, theme);
            _loader.BindAuthoredControl("connections-gpu-mount", _ => _gpus);
        }
        ClearRows();
        _loader.BindAuthoredControl("connections-refresh", _ => _refresh);
        _loader.BindAuthoredControl("connections-status", _ => _status);
        _loader.SetBindingContext(_bindings);
        using var stream = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.Home.ModelConnections.cui")
            ?? throw new InvalidDataException("The saved model connection layout is unavailable.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "HomeModelConnections.cui");
        var result = _loader.TryLoad(document);
        if (result.Root is null || parser.Diagnostics.Diagnostics.Concat(result.Diagnostics)
                .Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The saved model connection layout failed to render.");
        _loader.WireBindings(result.Root);
        Content = result.Root;
        _refresh.Click += OnRefresh;
        Render();
    }

    internal bool IsBusy => _busy;
    internal event EventHandler? BusyChanged;

    private static void Set(Control control, string property, object? value) =>
        CuiPropertyPresentation.Set(control, property, value, CuiPropertyLevel.Instance,
            "Saved model connection metadata", order: 2);
    private void Message(string value) => Set(_status, "Text", value);
    private void ClearRows()
    {
        _gpuAdmitted = false;
        _bindings.Set("ShowGpuSettings", false);
        _bindings.Set("ShowLocalRoutes", false);
        _bindings.Set("ConnectionRows", Array.Empty<Dictionary<string, object?>>());
        _bindings.Set("LocalRouteRows", Array.Empty<Dictionary<string, object?>>());
    }
    private void Render()
    {
        if (_disposed) return;
        Set(_refresh, "IsEnabled", _active && !_busy && !_work.IsRetiring);
        _gpus?.Render();
    }

    internal void SetActive(bool active)
    {
        if (_disposed || _active == active || active && _work.IsRetiring) return;
        _active = active;
        ++_view;
        _gpus?.Reset();
        ClearRows();
        Message(active ? "Reading saved connection settings…" : "");
        Render();
        if (active) _ = RefreshAsync();
    }

    private bool CanUseGpus() => _active && _gpuAdmitted && !_disposed && !_busy && !_work.IsRetiring;

    private async Task RunGpuActionAsync(string command)
    {
        if (_gpus is not { } editor || !CanUseGpus()) return;
        var selection = command == "gpu-save" ? editor.Capture() : null;
        if (command == "gpu-save" && selection is null) return;
        var view = _view;
        bool Current() => view == _view && _active && _gpuAdmitted && !_disposed && !_work.IsRetiring;
        _busy = true;
        BusyChanged?.Invoke(this, EventArgs.Empty);
        Render();
        try
        {
            var entered = false;
            await _work.RunAsync(async original =>
            {
                await original.AwaitAsync(_run(async token =>
                {
                    if (!Current()) return;
                    entered = true;
                    async Task<bool> StillAdmittedAsync(CancellationToken ct)
                    {
                        if (!Current()) return false;
                        if (await _admitted(ct)) return Current();
                        if (Current()) WithdrawGpuSettings();
                        return false;
                    }
                    await editor.ManageAsync(command, selection, StillAdmittedAsync, token);
                }, original.Token));
            });
            if (!entered && Current()) WithdrawGpuSettings();
        }
        catch (Exception)
        {
            // The original operation owns unexpected faults. Never expose raw
            // service payloads or keep a draft belonging to a departed actor.
            if (Current()) WithdrawGpuSettings();
        }
        finally
        {
            _busy = false;
            BusyChanged?.Invoke(this, EventArgs.Empty);
            Render();
            if (_active && !_work.IsRetiring && view != _view) _ = RefreshAsync();
        }
    }

    private void WithdrawGpuSettings()
    {
        _gpus?.Reset();
        ClearRows();
        Message("Reopen Settings to check the current profile and device.");
    }

    private async void OnRefresh(object? sender, EventArgs args) => await RefreshAsync();

    private static string ProviderName(string id) => id switch
    {
        "openai-compatible" => "OpenAI-compatible",
        "openai" => "OpenAI",
        "openrouter" => "OpenRouter",
        _ => id
    };

    private static Dictionary<string, object?> Row(string id, string state, string detail) => new()
    {
        ["Id"] = id, ["Name"] = ProviderName(id), ["State"] = state, ["Detail"] = detail
    };

    private static Dictionary<string, object?> Describe(DesktopCloudModels.ConnectionOverview configuration)
    {
        var id = configuration.Id;
        switch (configuration.State)
        {
            case DesktopCloudModels.ConnectionOverviewState.Missing:
                return Row(id, "Unavailable", "No connection metadata was returned.");
            case DesktopCloudModels.ConnectionOverviewState.Unavailable:
                return Row(id, "Unavailable", "Connection metadata is unavailable for this profile.");
            case DesktopCloudModels.ConnectionOverviewState.Legacy:
                return Row(id, "Legacy", "Use the existing service connections panel to manage this connection.");
            case DesktopCloudModels.ConnectionOverviewState.NotConnected:
                return Row(id, "Not connected", "No connection is saved for this profile.");
            case DesktopCloudModels.ConnectionOverviewState.Configured:
            case DesktopCloudModels.ConnectionOverviewState.Disabled:
                break;
            default:
                throw new InvalidDataException("The original saved connection state is invalid.");
        }

        var lines = new List<string>();
        if (configuration.Endpoint is { } endpoint) lines.Add(endpoint);
        if (configuration.ModelId is { } model) lines.Add("Configured model ID: " + model);
        if (configuration.ContextBudget is { } tokens)
            lines.Add("Configured context budget: " + tokens.ToString("N0") + " tokens");
        var enabled = configuration.State == DesktopCloudModels.ConnectionOverviewState.Configured;
        lines.Add(enabled
            ? "Saved as enabled. Endpoint health, credential validity and inference readiness are not checked here."
            : "Saved as disabled. No endpoint check was performed.");
        return Row(id, enabled ? "Configured" : "Disabled", string.Join("\n", lines));
    }

    private static Dictionary<string, object?> DescribeLocal(DesktopCloudModels.LocalConnectionOverview configuration)
    {
        var name = configuration.Id switch
        {
            "strata-local" => "Strata on this device",
            "dulche-local" => "Dulche on this device",
            "llama-cpp" => "Local llama.cpp",
            _ => throw new InvalidDataException("The local connection metadata identity is invalid.")
        };
        var (state, detail) = configuration.State switch
        {
            DesktopCloudModels.LocalConnectionState.NotRegistered =>
                ("Unavailable", "This local provider is not registered in this installation."),
            DesktopCloudModels.LocalConnectionState.Missing =>
                ("No metadata", "No configuration metadata was returned."),
            DesktopCloudModels.LocalConnectionState.Unavailable =>
                ("Unavailable", "Device-local route metadata could not be admitted."),
            DesktopCloudModels.LocalConnectionState.Enabled =>
                ("Metadata enabled", LocalRouteDescription(configuration)),
            DesktopCloudModels.LocalConnectionState.Disabled =>
                ("Metadata disabled", LocalRouteDescription(configuration)),
            _ => throw new InvalidDataException("The local connection metadata state is invalid.")
        };
        return new() { ["Id"] = configuration.Id, ["Name"] = name, ["State"] = state, ["Detail"] = detail };
    }

    private static string LocalRouteDescription(DesktopCloudModels.LocalConnectionOverview configuration) =>
        configuration.Id switch
        {
            "strata-local" when configuration.Endpoint is { } endpoint => endpoint,
            "dulche-local" or "llama-cpp" => "Local Unix socket route (AF_UNIX).",
            _ => throw new InvalidDataException("The local route metadata is invalid.")
        };

    private async Task RefreshAsync()
    {
        if (!_active || _busy || _disposed || _work.IsRetiring) return;
        try { await _work.RunAsync(RefreshCoreAsync); }
        catch (Exception)
        {
            // The exact original retains the failure. Do not leak raw provider
            // or credential-store exception content through a native callback.
            if (_active && !_disposed && !_work.IsRetiring)
                Message("Saved connection settings are unavailable for this profile. Refresh to try again.");
        }
    }

    private async Task RefreshCoreAsync(DesktopOriginalWorkLifetime.Original original)
    {
        if (!_active || _busy || _disposed || _work.IsRetiring) return;
        var view = _view;
        bool Current() => _active && !_disposed && !_work.IsRetiring && view == _view;
        _busy = true;
        BusyChanged?.Invoke(this, EventArgs.Empty);
        Render();
        var entered = false;
        try
        {
            // Withdraw both prior projections before asking Home to admit a
            // refresh. A refused/failed admission cannot retain stale metadata.
            ClearRows();
            await original.AwaitAsync(_run(async token =>
            {
                if (!Current()) return;
                entered = true;
                // The actual owner admits the full original actor and observes
                // one coherent typed store revision. No raw row reaches this UI.
                var overview = await _owner.ReadConnectionsOverviewAsync(token);
                if (!Current()) return;
                // Re-admit through the same Home settings request before
                // exposing metadata read while the actor/route might change.
                if (!await _admitted(token))
                {
                    if (Current()) Message("Reopen Settings for the current profile.");
                    return;
                }
                if (!Current()) return;
                switch (overview.Availability)
                {
                    case DesktopCloudModels.ConnectionOverviewAvailability.ActorChanged:
                        Message("Reopen Settings for the current profile.");
                        return;
                    case DesktopCloudModels.ConnectionOverviewAvailability.UnsupportedStore:
                        Message("The configured store cannot supply one coherent saved connection metadata snapshot. Use the existing service connections panel.");
                        return;
                    case DesktopCloudModels.ConnectionOverviewAvailability.Ready:
                        break;
                    default:
                        throw new InvalidDataException("The original connection metadata disposition is invalid.");
                }
                var connectionRows = overview.Rows.Select(Describe).ToArray();
                var localRouteRows = overview.LocalRoutes.Select(DescribeLocal).ToArray();
                _bindings.Set("ConnectionRows", connectionRows);
                _bindings.Set("LocalRouteRows", localRouteRows);
                _bindings.Set("ShowLocalRoutes", localRouteRows.Length != 0);
                _gpuAdmitted = _gpus is not null && overview.LocalRoutes.Any(route =>
                    route.Id == "dulche-local" && route.State == DesktopCloudModels.LocalConnectionState.Enabled);
                if (!_gpuAdmitted) _gpus?.Reset();
                _bindings.Set("ShowGpuSettings", _gpuAdmitted);
                Message("Provider settings refreshed. No generation or credential check was requested.");
            }, original.Token));
            if (!entered && Current()) Message("The current workspace did not admit this connection metadata read.");
        }
        catch (OperationCanceledException) when (!Current()) { }
        finally
        {
            _busy = false;
            BusyChanged?.Invoke(this, EventArgs.Empty);
            Render();
            if (_active && !_work.IsRetiring && view != _view) _ = RefreshAsync();
        }
    }

    public void Dispose() => _work.RequestRetirement();
    internal Task CloseAndDrainAsync() => _work.CloseAndDrainAsync();

    private Task StopAsync()
    {
        SetActive(false);
        _refresh.Click -= OnRefresh;
        return Task.CompletedTask;
    }

    private async Task CleanupAsync()
    {
        _disposed = true;
        BusyChanged = null;
        _gpus?.Dispose();
        _loader.Dispose();
        await _loader.WhenActionsIdleAsync();
        Content = null;
    }
}
