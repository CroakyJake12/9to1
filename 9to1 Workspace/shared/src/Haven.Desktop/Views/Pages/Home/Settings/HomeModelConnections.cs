using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>A read-only native Connections projection. It borrows the same
/// actor-bound metadata reader as the existing Models connection owner.
/// No provider registry, configuration mutation, key read, health check,
/// discovery or request is admitted by this surface.</summary>
internal sealed class HomeModelConnections : UserControl, IDisposable
{
    private readonly DesktopCloudModels _owner;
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
        Func<CancellationToken, Task<bool>> admitted, CuiThemePreferenceContext? theme)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _admitted = admitted ?? throw new ArgumentNullException(nameof(admitted));
        _work = new(StopAsync, CleanupAsync);
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _bindings.Set("ConnectionRows", Array.Empty<Dictionary<string, object?>>());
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
    private void Render()
    {
        if (!_disposed) Set(_refresh, "IsEnabled", _active && !_busy && !_work.IsRetiring);
    }

    internal void SetActive(bool active)
    {
        if (_disposed || _active == active || active && _work.IsRetiring) return;
        _active = active;
        ++_view;
        _bindings.Set("ConnectionRows", Array.Empty<Dictionary<string, object?>>());
        Message(active ? "Reading saved connection settings…" : "");
        Render();
        if (active) _ = RefreshAsync();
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

    private static Dictionary<string, object?> Describe(string id, ProviderConfiguration? configuration)
    {
        if (configuration is null || configuration.Id != id)
            return Row(id, "Unavailable", "No connection metadata was returned.");
        // ReadAsync has already refused another connectedProfile at the
        // authenticated owner. A legacy row without that marker must not disclose
        // its endpoint/model or be presented as this actor's saved connection.
        if (!configuration.Metadata.TryGetValue("connectedProfile", out var profile) ||
            string.IsNullOrWhiteSpace(profile))
            return configuration.IsEnabled
                ? Row(id, "Legacy", "Use the existing service connections panel to manage this connection.")
                : Row(id, "Not connected", "No connection is saved for this profile.");

        var lines = new List<string>();
        // Reuse the existing provider-specific URL validator for metadata
        // projection. Never display credentials/query/host aliases from
        // malformed historic settings.
        try
        {
            if (DesktopCloudModels.BaseUrl(id, configuration.Endpoint) == configuration.Endpoint &&
                !HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(configuration.Endpoint))
                lines.Add(configuration.Endpoint);
        }
        catch (ArgumentException) { }
        if (configuration.Metadata.TryGetValue("specifiedModel", out var model) &&
            model is { Length: > 0 and <= 256 } && !model.Any(char.IsControl) &&
            !HavenOS.Apps.Dev.Autonomous.DeveloperWorkforceRedaction.ContainsSecret(model))
            lines.Add("Configured model ID: " + model);
        if (configuration.Metadata.TryGetValue("contextBudget", out var budget) &&
            int.TryParse(budget, out var tokens) && tokens > 0)
            lines.Add("Configured context budget: " + tokens.ToString("N0") + " tokens");
        lines.Add(configuration.IsEnabled
            ? "Saved as enabled. Endpoint health, credential validity and inference readiness are not checked here."
            : "Saved as disabled. No endpoint check was performed.");
        return Row(id, configuration.IsEnabled ? "Configured" : "Disabled", string.Join("\n", lines));
    }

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
            await original.AwaitAsync(_run(async token =>
            {
                if (!Current()) return;
                entered = true;
                _bindings.Set("ConnectionRows", Array.Empty<Dictionary<string, object?>>());
                var rows = new List<Dictionary<string, object?>>();
                foreach (var id in DesktopCloudModels.Ids)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Current()) return;
                    try
                    {
                        // Metadata only. This API never retrieves a secret or
                        // enumerates/probes the registered provider endpoint.
                        var saved = await _owner.ReadAsync(id, token);
                        if (!Current()) return;
                        rows.Add(Describe(id, saved));
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (!Current()) return;
                        rows.Add(Row(id, "Unavailable", "Connection metadata is unavailable for this profile."));
                    }
                }
                if (!Current()) return;
                // Re-admit through the same Home settings request before
                // exposing metadata read while the actor/route might change.
                if (!await _admitted(token))
                {
                    if (Current()) Message("Reopen Settings for the current profile.");
                    return;
                }
                if (!Current()) return;
                _bindings.Set("ConnectionRows", rows.ToArray());
                Message("Saved metadata only. No model provider requests were sent.");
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
        _loader.Dispose();
        await _loader.WhenActionsIdleAsync();
        Content = null;
    }
}
