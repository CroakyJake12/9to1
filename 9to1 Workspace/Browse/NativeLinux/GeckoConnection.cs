using System.Diagnostics;
using Haven.Browser;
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

    // Only the exact owned process's actual successful natural exit, observed
    // before the existing termination fallback and after original cleanup, permits
    // reuse of this engine profile. Other endpoint implementations cannot assume it.
    bool OriginalNaturalExitConfirmed => false;
}

internal sealed class GeckoLease : IAsyncDisposable
{
    private readonly GeckoProfilePool _pool;
    private readonly string _profile;
    private readonly IGeckoEndpoint _connection;
    private readonly object _closeGate = new();
    private Task? _close;
    internal GeckoLease(GeckoProfilePool pool, string profile, IGeckoEndpoint connection)
    { _pool = pool; _profile = profile; _connection = connection; }
    internal IGeckoEndpoint Connection => _connection;
    public ValueTask DisposeAsync()
    {
        // Repeated disposal joins the exact original release, including a retained
        // final-close fault; it cannot decrement another lease or report fake success.
        lock (_closeGate)
            return new(_close ??= _pool.ReleaseAsync(_profile, _connection));
    }
}

internal sealed class GeckoProfilePool
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, bool, CancellationToken, Task<IGeckoEndpoint>> _connect;
    private sealed class Entry
    {
        public int RefCount;
        public Task<IGeckoEndpoint>? Connecting;
        public bool IsPrivate;
        public Task? Closing;
    }

    internal GeckoProfilePool(FirefoxRuntimeResolver? resolver = null)
    {
        var r = resolver ?? FirefoxRuntimeResolver.Instance;
        _connect = async (profile, privateProfile, token) =>
        {
            var runtime = await Task.Run(r.ForLaunch, token).ConfigureAwait(false) ?? throw new PlatformNotSupportedException(
                "No verified Firefox (Gecko) runtime is available on this Linux system.");
            return await GeckoConnection.StartAsync(profile, runtime, token, privateProfile).ConfigureAwait(false);
        };
    }

    internal GeckoProfilePool(Func<string, CancellationToken, Task<IGeckoEndpoint>> connect, FirefoxRuntimeResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(connect);
        _connect = (profile, _, token) => connect(profile, token);
    }

    internal async Task<GeckoLease> AcquireAsync(string profileDirectory, CancellationToken cancellationToken,
        bool privateProfile = false)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("A canonical engine profile is required.", nameof(profileDirectory));
        var normalized = Path.GetFullPath(profileDirectory);
        Task<IGeckoEndpoint> connecting;
        lock (_gate)
        {
            if (!_entries.TryGetValue(normalized, out var entry))
            {
                entry = new Entry { IsPrivate = privateProfile };
                _entries[normalized] = entry;
            }
            else
            {
                if (entry.IsPrivate != privateProfile)
                    throw new InvalidOperationException("A Firefox connection cannot change its privacy mode.");
                if (entry.Closing is { } closing)
                    throw new InvalidOperationException(!closing.IsCompleted
                        ? "Firefox is still retiring the original process for this profile. Reopen only after retirement settles."
                        : closing.IsCompletedSuccessfully
                            ? "Firefox closed without a verified natural exit. Its original engine profile remains reserved."
                            : "Firefox retained a previous shutdown failure for this profile. Its original process custody must settle before reopening.");
            }
            entry.RefCount++;
            connecting = entry.Connecting ??= _connect(normalized, entry.IsPrivate, cancellationToken);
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

    internal async Task ReleaseAsync(string profile, IGeckoEndpoint endpoint)
    {
        Task close;
        lock (_gate)
        {
            if (!_entries.TryGetValue(profile, out var entry) ||
                entry.Connecting is not { IsCompletedSuccessfully: true } connection ||
                !ReferenceEquals(connection.Result, endpoint) || entry.RefCount <= 0 || entry.Closing is not null)
                throw new InvalidOperationException("Retain the exact original Firefox profile connection and lease.");
            if (--entry.RefCount != 0) return;

            // Keep the exact entry at zero references until its ORIGINAL close
            // has actually settled; a pending/faulted close is never permission
            // to start a second process over that same engine profile.
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            close = entry.Closing = CloseOriginalEntryAsync(start.Task, profile, entry, endpoint);
            start.SetResult();
        }
        await close.ConfigureAwait(false);
    }

    private async Task CloseOriginalEntryAsync(Task start, string profile, Entry original, IGeckoEndpoint endpoint)
    {
        await start.ConfigureAwait(false);
        // A real timeout or cleanup exception remains in the exact retained
        // Closing task and entry. No retry, forced recovery, or removal on failure.
        await endpoint.DisposeAsync().ConfigureAwait(false);
        // Preserve a successful original close result without inferring natural
        // retirement from the existing fallback. Acquisition still refuses this
        // completed but unverified reservation for the remainder of this pool.
        if (!endpoint.OriginalNaturalExitConfirmed) return;
        lock (_gate)
        {
            if (!_entries.TryGetValue(profile, out var current) || !ReferenceEquals(current, original) ||
                original.RefCount != 0 || original.Closing is null ||
                original.Connecting is not { IsCompletedSuccessfully: true } connection ||
                !ReferenceEquals(connection.Result, endpoint))
                throw new InvalidOperationException("The original Firefox profile retirement identity changed.");
            _entries.Remove(profile);
        }
    }
}

internal sealed class GeckoConnection : IGeckoEndpoint
{
    private static readonly Regex EndpointPattern = new(@"WebDriver BiDi listening on (ws://\S+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private readonly FirefoxRuntime _runtime;
    private readonly bool _privateProfile;
    private readonly GeckoBiDiClient _client = new();
    private readonly SemaphoreSlim _contextGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Process? _process;
    private Task? _stderrDrain, _stdoutDrain, _closeTask;
    private BrowserPrivateProfileManager? _snapProfiles;
    private readonly Guid _privateSession = Guid.NewGuid();
    private string? _initialContext;
    private bool _initialChecked;
    private int _originalNaturalExitConfirmed;
    public bool OriginalNaturalExitConfirmed => Volatile.Read(ref _originalNaturalExitConfirmed) != 0;

    private GeckoConnection(FirefoxRuntime runtime, bool privateProfile)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _privateProfile = privateProfile;
        _client.Event += OnClientEvent;
    }

    public event EventHandler<GeckoBiDiEvent>? Event;
    private void OnClientEvent(object? sender, GeckoBiDiEvent e) => Event?.Invoke(this, e);

    internal static Task<IGeckoEndpoint> StartAsync(string profileDirectory, FirefoxRuntime runtime, CancellationToken cancellationToken) =>
        StartAsync(profileDirectory, runtime, cancellationToken, privateProfile: false);

    internal static async Task<IGeckoEndpoint> StartAsync(string profileDirectory, FirefoxRuntime runtime,
        CancellationToken cancellationToken, bool privateProfile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(runtime);
        var connection = new GeckoConnection(runtime, privateProfile);
        await connection.StartCoreAsync(profileDirectory, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task StartCoreAsync(string profileDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mapped = _runtime.ResolveProfileDirectory(profileDirectory);
        if (_privateProfile && _runtime.IsSnap)
        {
            // The outer Browse owner retires the normal per-tab directory.
            // Snap confines us to a separate tree. Retire only a private leaf
            // issued by our own manager, never a supplied directory.
            _snapProfiles = new BrowserPrivateProfileManager(mapped);
            mapped = await _snapProfiles.CreateAsync(_privateSession, cancellationToken).ConfigureAwait(false);
        }
        else Directory.CreateDirectory(mapped);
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
        ApplyMinimalEnvironment(start, _runtime);
        var display = await LinuxBrowserDisplay.CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (display != null)
        {
            start.Environment["MOZ_HEADLESS_WIDTH"] = display.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["MOZ_HEADLESS_HEIGHT"] = display.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var endpoint = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Process process;
        try
        {
            process = _process = Process.Start(start) ?? throw new InvalidOperationException("Firefox refused to start.");
        }
        catch (Exception failure)
        {
            if (_snapProfiles is not null)
            {
                try { await CleanSnapProfileAsync().ConfigureAwait(false); }
                catch (Exception cleanup)
                {
                    _lifetime.Dispose();
                    throw new AggregateException("Firefox could not start and its private profile could not be cleaned up.", failure, cleanup);
                }
            }
            _lifetime.Dispose();
            throw;
        }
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
        catch (Exception original) when (original is OperationCanceledException or InvalidOperationException or TimeoutException)
        {
            var drain = await DrainFailedStartupAsync(process, process.HasExited).ConfigureAwait(false);
            var exit = drain.ExitCode is { } code ? $" (exit code {code})" : "";
            var failure = new InvalidOperationException("Firefox could not start its local browser session" + exit + ".", original);
            if (drain.CleanupFailure is not null)
                throw new AggregateException("Firefox startup failed and its process or session did not drain cleanly.", failure, drain.CleanupFailure);
            cancellationToken.ThrowIfCancellationRequested();
            if (drain.NaturalExit && drain.Exited) throw new GeckoPreHandshakeUnavailable(failure);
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
        catch (Exception failure)
        {
            var drain = await DrainFailedStartupAsync(process, process.HasExited).ConfigureAwait(false);
            if (drain.CleanupFailure is not null)
                throw new AggregateException("Firefox handshake failed and its process or session did not drain cleanly.", failure, drain.CleanupFailure);
            throw;
        }
    }

    private async Task<StartupDrain> DrainFailedStartupAsync(Process process, bool naturalExitHint)
    {
        Exception? cleanupFailure = null;
        var naturalExit = naturalExitHint || process.HasExited;
        if (!naturalExit && _stderrDrain is { IsCompletedSuccessfully: true })
        {
            using var settle = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await process.WaitForExitAsync(settle.Token).ConfigureAwait(false);
                naturalExit = process.HasExited;
            }
            catch (OperationCanceledException) when (settle.IsCancellationRequested) { }
            catch (Exception failure) { cleanupFailure = failure; }
        }
        if (!naturalExit)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception failure) { cleanupFailure ??= failure; }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception failure) { cleanupFailure ??= failure; }
        }
        else
        {
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception failure) { cleanupFailure ??= failure; }
        }
        _lifetime.Cancel();
        try { await Task.WhenAll(_stderrDrain!, _stdoutDrain!).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception failure) { cleanupFailure ??= failure; }
        _client.Event -= OnClientEvent;
        try { await _client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception failure) { cleanupFailure ??= failure; }
        var exited = false;
        int? exitCode = null;
        try
        {
            exited = process.HasExited;
            if (exited) exitCode = process.ExitCode;
        }
        catch (Exception failure) { cleanupFailure ??= failure; }
        if (!exited) cleanupFailure ??= new InvalidOperationException("The owned Firefox process did not exit after startup failed.");
        try { process.Dispose(); } catch (Exception failure) { cleanupFailure ??= failure; }
        _lifetime.Dispose();
        if (exited && _snapProfiles is not null)
        {
            try { await CleanSnapProfileAsync().ConfigureAwait(false); }
            catch (Exception failure) { cleanupFailure ??= failure; }
        }
        return new StartupDrain(naturalExit, exited, exitCode, cleanupFailure);
    }

    private sealed record StartupDrain(bool NaturalExit, bool Exited, int? ExitCode, Exception? CleanupFailure);

    private Task CleanSnapProfileAsync() =>
        _snapProfiles?.CleanupAsync(_privateSession, CancellationToken.None) ?? Task.CompletedTask;

    private static void ApplyMinimalEnvironment(ProcessStartInfo start, FirefoxRuntime runtime)
    {
        start.Environment.Clear();
        var home = FirefoxRuntime.RealUserHome();
        if (!string.IsNullOrWhiteSpace(home)) start.Environment["HOME"] = home;
        start.Environment["PATH"] = runtime.IsSnap ? "/snap/bin:/usr/bin:/bin" : "/usr/bin:/bin";
        foreach (var key in new[] { "LANG", "LC_ALL", "LC_CTYPE" })
        {
            var value = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.IndexOfAny(['\0', '\r', '\n']) >= 0) continue;
            start.Environment[key] = value;
        }
        if (!start.Environment.ContainsKey("LANG") && !start.Environment.ContainsKey("LC_ALL"))
            start.Environment["LANG"] = "C.UTF-8";
        if (runtime.IsSnap)
        {
            var runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(runtimeDirectory) && runtimeDirectory.Length <= 512 &&
                Path.IsPathFullyQualified(runtimeDirectory) && runtimeDirectory.IndexOfAny(['\0', '\r', '\n']) < 0 &&
                Directory.Exists(runtimeDirectory))
                start.Environment["XDG_RUNTIME_DIR"] = runtimeDirectory;
        }
        start.Environment["MOZ_HEADLESS"] = "1";
        start.Environment["MOZ_CRASHREPORTER"] = "0";
        start.Environment["MOZ_CRASHREPORTER_DISABLE"] = "1";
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
        var failures = new List<Exception>();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _client.SendAsync("session.end", new Dictionary<string, object?>(), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception) { }
        try { await _client.DisposeAsync().ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(failure); }
        // Observation only: preserve the existing termination path unchanged.
        // Its successful exit is NOT evidence of natural retirement if this
        // exact process had not already exited before the fallback.
        var process = _process;
        var exitedBeforeFallback = false;
        if (process is not null)
        {
            try { exitedBeforeFallback = process.HasExited; }
            catch (Exception failure) { failures.Add(failure); }
        }
        KillProcess();
        var exited = false;
        var naturalSuccess = false;
        if (process is not null)
        {
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                exited = process.HasExited;
                naturalSuccess = exitedBeforeFallback && exited && process.ExitCode == 0;
            }
            catch (Exception failure) { failures.Add(failure); }
            try { process.Dispose(); } catch (Exception failure) { failures.Add(failure); }
        }
        _lifetime.Cancel();
        foreach (var drain in new[] { _stderrDrain, _stdoutDrain })
        {
            if (drain is null) continue;
            try { await drain.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        _lifetime.Dispose();
        if (exited && _snapProfiles is not null)
        {
            try { await CleanSnapProfileAsync().ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
            throw new AggregateException("Firefox retained its process, session or private-profile cleanup failure.", failures);
        if (naturalSuccess) Volatile.Write(ref _originalNaturalExitConfirmed, 1);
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
    : InvalidOperationException("Firefox could not start its local Gecko renderer.", original), IEnginePreHandshakeUnavailable
{
    internal string Guidance =>
        "Firefox couldn’t start its renderer on this system. Retry, or choose Chromium if it is available. Your address has been kept.";
    string IEnginePreHandshakeUnavailable.Guidance => Guidance;
}
