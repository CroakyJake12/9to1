using System.Diagnostics;
using Haven.Browser;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Browse;

/// <summary>Owned Firefox process and shared WebDriver BiDi session for one
/// engine-isolated profile. Tabs acquire distinct browsing contexts inside this
/// single confined process; the last lease retains the exact original retirement,
/// including any unresolved process or cleanup custody.</summary>
internal interface IGeckoEndpoint : IAsyncDisposable
{
    event EventHandler<GeckoBiDiEvent>? Event;
    Task<JsonElement> SendAsync(string method, object? parameters, CancellationToken cancellationToken);
    async Task<byte[]?> CaptureAsync(object request, CancellationToken token)
    {
        var result = await SendAsync("browsingContext.captureScreenshot", request, token).ConfigureAwait(false);
        return result.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String
            ? data.GetBytesFromBase64() : null;
    }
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
    // Bound unresolved custody without evicting a still-owned profile. All
    // leases of an already-running profile continue to share one reservation.
    private const int MaximumReservedProfiles = 128;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<Entry, string, bool, CancellationToken, Task<IGeckoEndpoint>> _connect;
    private sealed class Entry
    {
        public int RefCount;
        public Task<IGeckoEndpoint>? Connecting;
        public bool IsPrivate;
        public string? RuntimeManifest;
        public IReadOnlyList<BrowserContentPackage> Packages = [];
        public Task? Closing;
        public Task<IGeckoEndpoint>? OriginalStartup;
        public Task<IGeckoEndpoint>? OriginalConnectionStartup;
        public GeckoConnection? OriginalStartupOwner;
        public Exception? OriginalStartupFailure;
        public bool NoOriginalOwnerAcquired;

        // A task fault or cancellation is not a no-process receipt. Only the
        // production resolver/connection can establish the exact terminal proof.
        // Readers use this only after Connecting has completed unsuccessfully,
        // which orders these writes by its exact retained startup driver.
        public bool CanReleaseFailedStartup =>
            OriginalStartupFailure is not null &&
            OriginalStartup is { IsCompleted: true, IsCompletedSuccessfully: false } &&
            (OriginalStartupOwner is { } owner
                ? OriginalConnectionStartup is { IsCompleted: true, IsCompletedSuccessfully: false } actual &&
                    ReferenceEquals(actual, owner.OriginalStartupTask) && owner.FailedStartupReleased
                : OriginalConnectionStartup is null && NoOriginalOwnerAcquired);
    }

    internal GeckoProfilePool(FirefoxRuntimeResolver? resolver = null)
    {
        var r = resolver ?? FirefoxRuntimeResolver.Instance;
        _connect = async (entry, profile, privateProfile, token) =>
        {
            FirefoxRuntime runtime;
            try
            {
                runtime = await Task.Run(() => entry.RuntimeManifest is { } manifest
                    ? r.ForAttachment(manifest) : r.ForLaunch(), token).ConfigureAwait(false) ?? throw new PlatformNotSupportedException(
                    "No verified Firefox (Gecko) runtime is available on this Linux system.");
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                // The resolver performs no connection, process or profile admission.
                entry.NoOriginalOwnerAcquired = true;
                throw;
            }
            // Keep the actual original connection in this same profile entry
            // BEFORE any start, including failure paths which return no endpoint.
            var original = entry.OriginalStartupOwner = GeckoConnection.ReserveOriginal(runtime, privateProfile, entry.Packages);
            var actual = entry.OriginalConnectionStartup = original.StartReservedAsync(profile, token);
            return await actual.ConfigureAwait(false);
        };
    }

    internal GeckoProfilePool(Func<string, CancellationToken, Task<IGeckoEndpoint>> connect, FirefoxRuntimeResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(connect);
        // This compatibility seam cannot attest to production startup custody.
        _connect = (_, profile, _, token) => connect(profile, token);
    }

    internal async Task<GeckoLease> AcquireAsync(string profileDirectory, CancellationToken cancellationToken,
        bool privateProfile = false, IReadOnlyList<BrowserContentPackage>? packages = null, string? runtimeManifest = null)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("A canonical engine profile is required.", nameof(profileDirectory));
        var normalized = Path.GetFullPath(profileDirectory);
        TaskCompletionSource? start = null;
        Task<IGeckoEndpoint> connecting;
        lock (_gate)
        {
            if (!_entries.TryGetValue(normalized, out var entry))
            {
                if (_entries.Count >= MaximumReservedProfiles)
                    throw new InvalidOperationException("Firefox retains too many original profile reservations. Settle the existing owners before opening another profile.");
                entry = new Entry { IsPrivate = privateProfile, Packages = privateProfile ? [] : packages ?? [], RuntimeManifest = runtimeManifest };
                start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connecting = entry.Connecting = ConnectOriginalAsync(start.Task, normalized, entry, cancellationToken);
                _entries[normalized] = entry;
            }
            else
            {
                if (entry.RuntimeManifest != runtimeManifest)
                    throw new InvalidOperationException("Close Firefox tabs before switching packages.");
                if (entry.IsPrivate != privateProfile)
                    throw new InvalidOperationException("A Firefox connection cannot change its privacy mode.");
                if (entry.Closing is { } closing)
                    throw new InvalidOperationException(!closing.IsCompleted
                        ? "Firefox is still retiring the original process for this profile. Reopen only after retirement settles."
                        : closing.IsCompletedSuccessfully
                            ? "Firefox closed without a verified natural exit. Its original engine profile remains reserved."
                            : "Firefox retained a previous shutdown failure for this profile. Its original process custody must settle before reopening.");
                connecting = entry.Connecting ?? throw new InvalidOperationException("Retain the original Firefox startup task.");
                if (connecting is { IsCompleted: true, IsCompletedSuccessfully: false })
                    throw new InvalidOperationException(entry.CanReleaseFailedStartup
                        ? "Firefox is settling the released original startup. Reopen only after its existing callers finish."
                        : "Firefox retained a previous startup failure for this profile. Its original process custody must settle before reopening.");
            }
            entry.RefCount++;
        }
        // Reserve the connecting task and every reference before any resolver,
        // injected factory or actual process startup can execute.
        start?.SetResult();
        try
        {
            var endpoint = await connecting.ConfigureAwait(false);
            return new GeckoLease(this, normalized, endpoint);
        }
        catch
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(normalized, out var entry) && ReferenceEquals(entry.Connecting, connecting) && entry.RefCount > 0)
                {
                    if (--entry.RefCount == 0 && entry.CanReleaseFailedStartup)
                        _entries.Remove(normalized);
                }
            }
            // All waiters of this same startup see its genuine original failure.
            // Any unresolved process remains in the exact entry at zero refs.
            throw;
        }
    }

    private async Task<IGeckoEndpoint> ConnectOriginalAsync(Task start, string profile, Entry entry, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        try
        {
            var original = entry.OriginalStartup = _connect(entry, profile, entry.IsPrivate, token)
                ?? throw new InvalidOperationException("Firefox did not return its original startup task.");
            return await original.ConfigureAwait(false)
                ?? throw new InvalidOperationException("Firefox did not return its original connection.");
        }
        catch (Exception failure)
        {
            // Including cancellation and a synchronous injected-factory fault.
            // Store the exact original failure, never a synthetic no-owner result.
            entry.OriginalStartupFailure = failure;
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

internal sealed partial class GeckoConnection : IGeckoEndpoint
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
    private Task? _originalStartupSettleWait, _originalStartupExitWait, _originalCloseExitWait, _originalStartupClientClose, _originalCloseClientClose;
    private Task<IGeckoEndpoint>? _originalOwnedStartup;
    private int _failedStartupReleased;
    private bool _originalLaunchAttempted;
    internal bool FailedStartupReleased => Volatile.Read(ref _failedStartupReleased) != 0;
    internal Task<IGeckoEndpoint>? OriginalStartupTask => _originalOwnedStartup;
    private BrowserPrivateProfileManager? _snapProfiles;
    private readonly Guid _privateSession = Guid.NewGuid();
    private string? _initialContext;
    private bool _initialChecked;
    private int _originalNaturalExitConfirmed;
    public bool OriginalNaturalExitConfirmed => Volatile.Read(ref _originalNaturalExitConfirmed) != 0;

    private readonly IReadOnlyList<BrowserContentPackage> _packages;
    private GeckoConnection(FirefoxRuntime runtime, bool privateProfile, IReadOnlyList<BrowserContentPackage>? packages)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _privateProfile = privateProfile;
        _packages = privateProfile ? [] : packages ?? [];
        _client.Event += OnClientEvent;
    }

    public event EventHandler<GeckoBiDiEvent>? Event;
    private void OnClientEvent(object? sender, GeckoBiDiEvent e) => Event?.Invoke(this, e);

    internal static GeckoConnection ReserveOriginal(FirefoxRuntime runtime, bool privateProfile,
        IReadOnlyList<BrowserContentPackage>? packages = null) => new(runtime, privateProfile, packages);

    internal Task<IGeckoEndpoint> StartReservedAsync(string profileDirectory, CancellationToken cancellationToken)
    {
        Task<IGeckoEndpoint> actual;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_originalOwnedStartup is not null)
                throw new InvalidOperationException("The original Firefox connection is already starting or retained.");
            actual = _originalOwnedStartup = StartReservedCoreAsync(start.Task, profileDirectory, cancellationToken);
        }
        // The profile entry already holds this connection. Its exact start
        // task is now also retained before the original launch can execute.
        start.SetResult();
        return actual;
    }

    private async Task<IGeckoEndpoint> StartReservedCoreAsync(Task start, string profileDirectory,
        CancellationToken cancellationToken)
    {
        await start.ConfigureAwait(false);
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
            await StartCoreAsync(profileDirectory, cancellationToken).ConfigureAwait(false);
            return this;
        }
        catch (Exception original)
        {
            // An attempted Process.Start may have acquired an OS process even
            // when no Process handle was returned. Do not infer no-owner from
            // a null handle or delete a possibly still-owned profile.
            if (!_originalLaunchAttempted && _snapProfiles is null)
            {
                try
                {
                    // No process, private snap leaf, context or connected session
                    // was acquired. Retire only this connection's unused client.
                    _client.Event -= OnClientEvent;
                    var close = _originalStartupClientClose = _client.DisposeAsync().AsTask();
                    await close.ConfigureAwait(false);
                    _contextGate.Dispose();
                    _lifetime.Dispose();
                    Volatile.Write(ref _failedStartupReleased, 1);
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException("Firefox startup failed before launch and its unused connection did not retire.", original, cleanup);
                }
            }
            throw;
        }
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
        ApplyMinimalEnvironment(start, _runtime, mapped);
        var display = await LinuxBrowserDisplay.CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (display != null)
        {
            start.Environment["MOZ_HEADLESS_WIDTH"] = display.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["MOZ_HEADLESS_HEIGHT"] = display.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var endpoint = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.ThrowIfCancellationRequested();
        // Record the actual launch attempt before invoking Process.Start.
        // A failed/uncertain launch retains this connection and any profile leaf;
        // only an actual later exit proof permits normal original cleanup.
        _originalLaunchAttempted = true;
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
        catch (Exception original) when (original is OperationCanceledException or InvalidOperationException or TimeoutException)
        {
            var drain = await DrainFailedStartupAsync(process).ConfigureAwait(false);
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
            // A headless browser cannot show the normal save prompt. Do not
            // let its default folder bypass Haven's original-transfer review.
            await _client.SendAsync("browser.setDownloadBehavior",
                new { downloadBehavior = new { type = "denied" } }, startup.Token).ConfigureAwait(false);
            foreach (var package in _packages)
                await NativeBrowserExtensions.InstallFirefoxAsync(_client, package, startup.Token).ConfigureAwait(false);
            await _client.SendAsync("session.subscribe", new Dictionary<string, object?>
            {
                ["events"] = new[]
                {
                    "browsingContext.load", "browsingContext.navigationStarted",
                    "browsingContext.fragmentNavigated", "browsingContext.contextCreated",
                    "browsingContext.contextDestroyed", "browsingContext.downloadWillBegin",
                    "browsingContext.domContentLoaded", "browsingContext.historyUpdated"
                }
            }, startup.Token).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var drain = await DrainFailedStartupAsync(process).ConfigureAwait(false);
            if (drain.CleanupFailure is not null)
                throw new AggregateException("Firefox handshake failed and its process or session did not drain cleanly.", failure, drain.CleanupFailure);
            throw;
        }
    }

    private async Task<StartupDrain> DrainFailedStartupAsync(Process process)
    {
        var failures = new List<Exception>();
        var naturalExit = false;
        var observedExit = false;
        try { naturalExit = process.HasExited; observedExit = true; }
        catch (Exception failure) { failures.Add(failure); }
        if (observedExit && !naturalExit && _stderrDrain is { IsCompletedSuccessfully: true })
        {
            using var settle = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                var wait = _originalStartupSettleWait = process.WaitForExitAsync(settle.Token);
                await wait.ConfigureAwait(false);
                naturalExit = process.HasExited;
            }
            catch (OperationCanceledException) when (settle.IsCancellationRequested) { }
            catch (Exception failure) { failures.Add(failure); observedExit = false; }
        }
        // Existing startup fallback only for the previously observed non-exited
        // original process; do not add, repeat or broaden any termination path.
        if (observedExit && !naturalExit)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception failure) { failures.Add(failure); }
        }
        var waitCompleted = false;
        try
        {
            var wait = _originalStartupExitWait = process.WaitForExitAsync();
            await wait.WaitAsync(TimeSpan.FromSeconds(naturalExit ? 2 : 5)).ConfigureAwait(false);
            waitCompleted = true;
        }
        catch (Exception failure) { failures.Add(failure); }
        try { _lifetime.Cancel(); } catch (Exception failure) { failures.Add(failure); }
        try { await Task.WhenAll(_stderrDrain!, _stdoutDrain!).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(failure); }
        _client.Event -= OnClientEvent;
        try
        {
            var close = _originalStartupClientClose = _client.DisposeAsync().AsTask();
            await close.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception failure) { failures.Add(failure); }
        var exited = false;
        int? exitCode = null;
        if (waitCompleted)
        {
            try
            {
                if (process.HasExited)
                {
                    exitCode = process.ExitCode;
                    exited = true;
                }
            }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (!exited && failures.Count == 0)
            failures.Add(new InvalidOperationException("The owned Firefox process did not exit after startup failed."));
        // Never destroy the original observation handle or delete its private
        // profile while the exact process/wait remains unresolved. Keep the
        // actual readers' resources alive until those tasks have settled too.
        if (_stderrDrain?.IsCompleted == true && _stdoutDrain?.IsCompleted == true)
        {
            if (exited)
            {
                try { process.Dispose(); } catch (Exception failure) { failures.Add(failure); }
            }
            try { _lifetime.Dispose(); } catch (Exception failure) { failures.Add(failure); }
        }
        if (exited && _snapProfiles is not null)
        {
            try { await CleanSnapProfileAsync().ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        Exception? cleanupFailure = failures.Count switch
        {
            0 => null,
            1 => failures[0],
            _ => new AggregateException("Firefox retained its original startup cleanup failures.", failures)
        };
        // Reuse is not inferred from a forced-fallback exit, a timeout or a
        // generic exception. Preserve the original failure even when it drained.
        if (naturalExit && exited && cleanupFailure is null)
            Volatile.Write(ref _failedStartupReleased, 1);
        return new StartupDrain(naturalExit, exited, exitCode, cleanupFailure);
    }

    private sealed record StartupDrain(bool NaturalExit, bool Exited, int? ExitCode, Exception? CleanupFailure);

    private Task CleanSnapProfileAsync() =>
        _snapProfiles?.CleanupAsync(_privateSession, CancellationToken.None) ?? Task.CompletedTask;

    private static void ApplyMinimalEnvironment(ProcessStartInfo start, FirefoxRuntime runtime, string profile)
    {
        start.Environment.Clear();
        // Only Snap requires the login home for confinement. A bundled
        // renderer's auxiliary browser data belongs to the same tab profile,
        // including the private profile owner's cleanup boundary.
        var home = runtime.IsSnap ? FirefoxRuntime.RealUserHome() : profile;
        if (Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE") == "1")
        {
            start.Environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
            start.Environment["VK_DRIVER_FILES"] = "/dev/null";
            start.Environment["NVIDIA_VISIBLE_DEVICES"] = "none";
            start.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
        }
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

    public Task<byte[]?> CaptureAsync(object request, CancellationToken token) =>
        _client.CaptureAsync(request, token);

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
            // The last browsingContext.close intentionally leaves one tab.
            // Only the last profile lease reaches here. Ask that exact owned
            // browser to finish and flush its profile before closing transport.
            await _client.SendAsync("browser.close", new { }, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is GeckoBiDiException or OperationCanceledException or
            System.Net.WebSockets.WebSocketException or IOException or InvalidOperationException)
        {
            // A natural exit may precede the protocol acknowledgement.
            // The original process and stream observations below decide reuse.
        }
        try
        {
            var close = _originalCloseClientClose = _client.DisposeAsync().AsTask();
            await close.ConfigureAwait(false);
        }
        catch (Exception failure) { failures.Add(failure); }
        // Give the original process time to finish. Only a verified natural
        // zero exit plus joined stream cleanup can release the reservation.
        var process = _process;
        var exitedBeforeFallback = false;
        var observedBeforeFallback = false;
        if (process is not null)
        {
            try
            {
                _originalCloseExitWait = process.WaitForExitAsync();
                try { await _originalCloseExitWait.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (TimeoutException) { }
                exitedBeforeFallback = process.HasExited;
                observedBeforeFallback = true;
            }
            catch (Exception failure) { failures.Add(failure); }
        }
        // No new termination action. Keep the existing fallback only when the
        // original process is known not to have exited, never on ambiguity.
        if (observedBeforeFallback && !exitedBeforeFallback && KillProcess() is { } fallbackFailure)
            failures.Add(fallbackFailure);
        var exited = false;
        var naturalSuccess = false;
        if (process is not null)
        {
            try
            {
                var wait = _originalCloseExitWait ??= process.WaitForExitAsync();
                await wait.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                if (process.HasExited)
                {
                    var exitCode = process.ExitCode;
                    exited = true;
                    naturalSuccess = exitedBeforeFallback && exitCode == 0;
                }
                else failures.Add(new InvalidOperationException("The original Firefox process has not exited."));
            }
            catch (Exception failure) { failures.Add(failure); }
        }
        else failures.Add(new InvalidOperationException("The original Firefox process is unavailable at retirement."));
        try { _lifetime.Cancel(); } catch (Exception failure) { failures.Add(failure); }
        foreach (var drain in new[] { _stderrDrain, _stdoutDrain })
        {
            if (drain is null)
            {
                failures.Add(new InvalidOperationException("The original Firefox stream retirement task is unavailable."));
                continue;
            }
            try { await drain.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (_stderrDrain?.IsCompleted == true && _stdoutDrain?.IsCompleted == true)
        {
            if (exited && process is not null)
            {
                try { process.Dispose(); } catch (Exception failure) { failures.Add(failure); }
            }
            try { _lifetime.Dispose(); } catch (Exception failure) { failures.Add(failure); }
        }
        if (exited && _snapProfiles is not null)
        {
            try { await CleanSnapProfileAsync().ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
            throw new AggregateException("Firefox retained its process, session or private-profile cleanup failure.", failures);
        if (naturalSuccess) Volatile.Write(ref _originalNaturalExitConfirmed, 1);
    }

    private Exception? KillProcess()
    {
        Process? process;
        lock (_gate) process = _process;
        if (process is null) return new InvalidOperationException("The original Firefox process is unavailable.");
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception failure) { return failure; }
        return null;
    }
}

internal sealed class GeckoPreHandshakeUnavailable(Exception original)
    : InvalidOperationException("Firefox could not start its local Gecko renderer.", original), IEnginePreHandshakeUnavailable
{
    internal string Guidance =>
        "Firefox couldn’t start its renderer on this system. Retry, or choose Chromium if it is available. Your address has been kept.";
    string IEnginePreHandshakeUnavailable.Guidance => Guidance;
}
