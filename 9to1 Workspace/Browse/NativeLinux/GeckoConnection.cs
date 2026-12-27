using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Browse;

/// <summary>Owned Firefox process and shared WebDriver BiDi session for one
/// engine-isolated profile. Tabs acquire distinct browsing contexts inside this
/// single confined process; the process is terminated after the last lease ends.</summary>
internal interface IGeckoEndpoint : IAsyncDisposable
{
    event EventHandler<GeckoBiDiEvent>? Event;
    Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken);
    Task<string> AcquireTabContextAsync(CancellationToken cancellationToken);
    Task CloseTabContextAsync(string context, CancellationToken cancellationToken);
}

internal sealed class GeckoLease : IAsyncDisposable
{
    private readonly GeckoProfilePool _pool;
    private readonly string _profile;
    private readonly IGeckoEndpoint _connection;
    private bool _disposed;
    internal GeckoLease(GeckoProfilePool pool, string profile, IGeckoEndpoint connection)
    { _pool = pool; _profile = profile; _connection = connection; }
    internal IGeckoEndpoint Connection => _connection;
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        return _pool.ReleaseAsync(_profile);
    }
}

internal sealed class GeckoProfilePool
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, CancellationToken, Task<IGeckoEndpoint>> _connect;
    private sealed class Entry { public int RefCount; public Task<IGeckoEndpoint>? Connecting; }

    internal GeckoProfilePool(FirefoxRuntimeResolver? resolver = null)
    {
        var r = resolver ?? FirefoxRuntimeResolver.Instance;
        _connect = async (profile, token) =>
        {
            var runtime = await Task.Run(r.ForLaunch, token).ConfigureAwait(false) ?? throw new PlatformNotSupportedException(
                "No verified Firefox (Gecko) runtime is available on this Linux system.");
            return await GeckoConnection.StartAsync(profile, runtime, token).ConfigureAwait(false);
        };
    }

    internal GeckoProfilePool(Func<string, CancellationToken, Task<IGeckoEndpoint>> connect, FirefoxRuntimeResolver? resolver = null)
    { _connect = connect ?? throw new ArgumentNullException(nameof(connect)); }

    internal async Task<GeckoLease> AcquireAsync(string profileDirectory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("A canonical engine profile is required.", nameof(profileDirectory));
        var normalized = Path.GetFullPath(profileDirectory);
        Task<IGeckoEndpoint> connecting;
        lock (_gate)
        {
            if (!_entries.TryGetValue(normalized, out var entry))
            {
                entry = new Entry();
                _entries[normalized] = entry;
            }
            entry.RefCount++;
            connecting = entry.Connecting ??= _connect(normalized, cancellationToken);
        }
        try
        {
            var endpoint = await connecting.ConfigureAwait(false);
            return new GeckoLease(this, normalized, endpoint);
        }
        catch
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(normalized, out var entry) && ReferenceEquals(entry.Connecting, connecting))
                {
                    entry.RefCount--;
                    if (entry.RefCount <= 0) _entries.Remove(normalized);
                }
            }
            throw;
        }
    }

    internal async ValueTask ReleaseAsync(string profile)
    {
        IGeckoEndpoint? toClose = null;
        lock (_gate)
        {
            if (_entries.TryGetValue(profile, out var entry))
            {
                entry.RefCount--;
                if (entry.RefCount <= 0)
                {
                    _entries.Remove(profile);
                    if (entry.Connecting is { IsCompletedSuccessfully: true }) toClose = entry.Connecting.Result;
                }
            }
        }
        if (toClose is not null) await toClose.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class GeckoConnection : IGeckoEndpoint
{
    private static readonly Regex EndpointPattern = new(@"WebDriver BiDi listening on (ws://\S+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private readonly FirefoxRuntime _runtime;
    private readonly GeckoBiDiClient _client = new();
    private readonly SemaphoreSlim _contextGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Process? _process;
    private Task? _stderrDrain, _stdoutDrain, _closeTask;
    private string? _initialContext;
    private bool _initialChecked;

    private GeckoConnection(FirefoxRuntime runtime)
    {
        _runtime = runtime;
        _client.Event += OnClientEvent;
    }

    public event EventHandler<GeckoBiDiEvent>? Event;
    private void OnClientEvent(object? sender, GeckoBiDiEvent e) => Event?.Invoke(this, e);

    internal static async Task<IGeckoEndpoint> StartAsync(string profileDirectory, FirefoxRuntime runtime, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(runtime);
        var connection = new GeckoConnection(runtime);
        await connection.StartCoreAsync(profileDirectory, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task StartCoreAsync(string profileDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mapped = _runtime.ResolveProfileDirectory(profileDirectory);
        Directory.CreateDirectory(mapped);
        var start = new ProcessStartInfo
        {
            FileName = _runtime.Launcher,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("--headless");
        start.ArgumentList.Add("--no-remote");
        start.ArgumentList.Add("--profile");
        start.ArgumentList.Add(mapped);
        start.ArgumentList.Add("--remote-debugging-port");
        start.ArgumentList.Add("0");
        start.ArgumentList.Add("about:blank");
        start.Environment["MOZ_HEADLESS"] = "1";
        start.Environment["MOZ_CRASHREPORTER"] = "0";
        start.Environment["MOZ_CRASHREPORTER_DISABLE"] = "1";

        var endpoint = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = _process = Process.Start(start) ?? throw new InvalidOperationException("Firefox refused to start.");
        var stderr = _stderrDrain = DrainAsync(process.StandardError, line =>
        {
            if (endpoint.Task.IsCompleted) return;
            var match = EndpointPattern.Match(line);
            if (match.Success) endpoint.TrySetResult(match.Groups[1].Value);
        }, _lifetime.Token);
        _stdoutDrain = DrainAsync(process.StandardOutput, static _ => { }, _lifetime.Token);

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        startup.CancelAfter(StartupTimeout);
        Uri endpointUri;
        try
        {
            await Task.WhenAny(endpoint.Task, stderr).WaitAsync(startup.Token).ConfigureAwait(false);
            if (!endpoint.Task.IsCompletedSuccessfully)
                throw new InvalidOperationException("Firefox closed its startup stream before announcing a WebDriver BiDi endpoint.");
            endpointUri = GeckoEndpointPolicy.RequireValid(await endpoint.Task.ConfigureAwait(false));
        }
        catch (Exception original) when (original is OperationCanceledException or InvalidOperationException)
        {
            var failure = new InvalidOperationException("Firefox did not announce a valid local WebDriver BiDi endpoint.", original);
            bool drained = await DrainFailedStartupAsync(process).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (drained) throw new GeckoPreHandshakeUnavailable(failure);
            throw failure;
        }

        try
        {
            await _client.ConnectAsync(endpointUri, startup.Token).ConfigureAwait(false);
            var session = await _client.SendAsync("session.new", new Dictionary<string, object?>
            {
                ["capabilities"] = new Dictionary<string, object?> { ["alwaysMatch"] = new Dictionary<string, object?>() }
            }, startup.Token).ConfigureAwait(false);
            if (!session.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object ||
                !capabilities.TryGetProperty("browserName", out var browserName) ||
                browserName.ValueKind != JsonValueKind.String ||
                !string.Equals(browserName.GetString(), "firefox", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The WebDriver BiDi endpoint did not report a Firefox browser.");
            await _client.SendAsync("session.subscribe", new Dictionary<string, object?>
            {
                ["events"] = new[]
                {
                    "browsingContext.load", "browsingContext.navigationStarted",
                    "browsingContext.fragmentNavigated", "browsingContext.contextCreated",
                    "browsingContext.contextDestroyed"
                }
            }, startup.Token).ConfigureAwait(false);
        }
        catch
        {
            KillProcess();
            try { await _client.DisposeAsync().ConfigureAwait(false); } catch { }
            throw;
        }
    }

    private static async Task DrainAsync(StreamReader reader, Action<string> onLine, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                try { onLine(line); } catch { }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task<bool> DrainFailedStartupAsync(Process process)
    {
        var naturalExit = process.HasExited;
        if (!naturalExit && _stderrDrain is { IsCompletedSuccessfully: true })
        {
            using var settle = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try { await process.WaitForExitAsync(settle.Token).ConfigureAwait(false); naturalExit = process.HasExited; }
            catch (OperationCanceledException) when (settle.IsCancellationRequested) { }
        }
        if (!naturalExit)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            _lifetime.Cancel();
        }
        try { await Task.WhenAll(_stderrDrain!, _stdoutDrain!).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        _lifetime.Cancel();
        _client.Event -= OnClientEvent;
        try { await _client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        var exited = process.HasExited;
        process.Dispose();
        _lifetime.Dispose();
        return naturalExit && exited;
    }

    public Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        _client.SendAsync(method, parameters, cancellationToken);

    public async Task<string> AcquireTabContextAsync(CancellationToken cancellationToken)
    {
        await _contextGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialChecked)
            {
                _initialChecked = true;
                var tree = await _client.SendAsync("browsingContext.getTree",
                    new Dictionary<string, object?> { ["maxDepth"] = 1 }, cancellationToken).ConfigureAwait(false);
                if (tree.TryGetProperty("contexts", out var contexts) && contexts.ValueKind == JsonValueKind.Array &&
                    contexts.GetArrayLength() > 0 && contexts[0].TryGetProperty("context", out var contextEl) &&
                    contextEl.ValueKind == JsonValueKind.String)
                    _initialContext = contextEl.GetString();
            }
            if (_initialContext is { } initial)
            {
                _initialContext = null;
                return initial;
            }
            var created = await _client.SendAsync("browsingContext.create", new Dictionary<string, object?>
            {
                ["type"] = "tab", ["background"] = true
            }, cancellationToken).ConfigureAwait(false);
            if (created.TryGetProperty("context", out var createdEl) && createdEl.ValueKind == JsonValueKind.String &&
                createdEl.GetString() is { Length: > 0 } createdId) return createdId;
            throw new InvalidOperationException("Firefox did not create a browsing context for the tab.");
        }
        finally { _contextGate.Release(); }
    }

    public async Task CloseTabContextAsync(string context, CancellationToken cancellationToken)
    {
        try
        {
            await _client.SendAsync("browsingContext.close",
                new Dictionary<string, object?> { ["context"] = context }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) { /* the owned context may already be gone with the renderer */ }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closeTask is not null) return new(_closeTask);
            _closeTask = CloseCoreAsync();
        }
        return new(_closeTask);
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _client.SendAsync("session.end", new Dictionary<string, object?>(), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception) { }
        await _client.DisposeAsync().ConfigureAwait(false);
        KillProcess();
        var process = _process;
        if (process is not null)
        {
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            process.Dispose();
        }
        _lifetime.Cancel();
        foreach (var drain in new[] { _stderrDrain, _stdoutDrain })
        {
            if (drain is null) continue;
            try { await drain.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }
        _lifetime.Dispose();
    }

    private void KillProcess()
    {
        Process? process;
        lock (_gate) process = _process;
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { }
    }
}

internal sealed class GeckoPreHandshakeUnavailable(Exception original)
    : InvalidOperationException("Firefox could not start its local Gecko renderer.", original);
