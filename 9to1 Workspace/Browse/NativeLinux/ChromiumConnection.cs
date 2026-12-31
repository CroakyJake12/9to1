using Haven.Browser;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Browse;

/// <summary>
/// One owned Chromium child process for a canonical engine-isolated profile
/// directory. It launches headless Chromium with a loopback-only DevTools port,
/// discovers the child-owned WebSocket endpoint from stderr, validates that it is
/// a loopback/random-port/devtools browser endpoint, performs the version
/// handshake, then exposes the multiplexed DevTools client
/// (<see cref="ChromiumClient"/>) to every attached page session. stdout/stderr
/// are drained; the child exit and every source task are joined on close. This
/// process is terminated only after the last attached tab retires.
/// </summary>
internal sealed partial class ChromiumConnection : IChromiumEndpoint
{
    private static readonly Regex EndpointPattern = new(@"DevTools listening on (ws://\S+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);

    private readonly string _profileDirectory;
    private readonly string _binaryPath;
    private readonly ChromiumClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Process? _process;
    private DirectoryInfo? _extensionStage;
    private Task? _stderrDrain, _stdoutDrain, _closeTask;

    private ChromiumConnection(string profileDirectory, string binaryPath)
    {
        _profileDirectory = profileDirectory;
        _binaryPath = binaryPath;
        _client = new ChromiumClient(new ClientWebSocketTransport());
        _client.Recv += OnClientRecv;
    }

    public event EventHandler<CdpEvent>? Recv;

    private void OnClientRecv(object? sender, CdpEvent e) => Recv?.Invoke(this, e);

    public static async Task<IChromiumEndpoint> StartAsync(string profileDirectory, string binaryPath, CancellationToken cancellationToken,
        IReadOnlyList<BrowserContentPackage>? packages = null)
    {
        ArgumentNullException.ThrowIfNull(profileDirectory);
        ArgumentNullException.ThrowIfNull(binaryPath);
        var connection = new ChromiumConnection(profileDirectory, binaryPath);
        try
        {
            await connection.StartCoreAsync(packages ?? [], cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            connection._extensionStage?.Delete(recursive: true);
            throw;
        }
    }

    private async Task StartCoreAsync(IReadOnlyList<BrowserContentPackage> packages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_profileDirectory);
        var start = new ProcessStartInfo
        {
            FileName = _binaryPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE") == "1")
            start.ArgumentList.Add("--disable-gpu");
        var display = await LinuxBrowserDisplay.CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (display != null)
            start.ArgumentList.Add("--force-device-scale-factor=" + display.Scale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (packages.Count != 0)
        {
            _extensionStage = Directory.CreateTempSubdirectory("haven-chromium-");
            start.ArgumentList.Add(await NativeBrowserExtensions.StageChromiumAsync(
                _extensionStage, packages, cancellationToken).ConfigureAwait(false));
        }
        foreach (var argument in ChromiumArguments.Build(_profileDirectory, _binaryPath)) start.ArgumentList.Add(argument);

        var endpoint = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = _process = Process.Start(start) ?? throw new InvalidOperationException("Chromium refused to start.");
        // Keep a bounded category only. Engine output may contain local
        // paths or page details and must never become UI or telemetry.
        var sandboxUnavailable = false;
        var stderr = _stderrDrain = DrainAsync(process.StandardError, line =>
        {
            if (endpoint.Task.IsCompleted) return;
            if (line.Contains("No usable sandbox", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("SUID sandbox helper binary was found", StringComparison.OrdinalIgnoreCase))
                sandboxUnavailable = true;
            TryCaptureEndpoint(line, endpoint);
        }, _lifetime.Token);
        _stdoutDrain = DrainAsync(process.StandardOutput, static _ => { }, _lifetime.Token);

        using var startupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        startupCancellation.CancelAfter(StartupTimeout);
        Uri endpointUri;
        try
        {
            // A child which closes stderr without publishing an endpoint can
            // settle immediately instead of waiting out the full startup timer.
            await Task.WhenAny(endpoint.Task, stderr).WaitAsync(startupCancellation.Token).ConfigureAwait(false);
            if (!endpoint.Task.IsCompletedSuccessfully)
                throw new InvalidOperationException("Chromium closed its startup stream before announcing an endpoint.");
            endpointUri = ChromiumEndpointPolicy.RequireValid(await endpoint.Task.ConfigureAwait(false));
        }
        catch (Exception original) when (original is OperationCanceledException or InvalidOperationException)
        {
            var failure = new InvalidOperationException("Chromium did not announce a valid loopback DevTools endpoint.", original);
            bool drainedNaturally;
            try { drainedNaturally = await DrainFailedPreHandshakeAsync(process).ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Chromium startup and its owned cleanup failed.", failure, cleanup);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (drainedNaturally) throw new ChromiumPreHandshakeUnavailable(failure, sandboxUnavailable);
            // A bounded stop of a still-running process is not proof that
            // every descendant already retired. Keep the original fault.
            throw failure;
        }

        try
        {
            await _client.StartAsync(endpointUri, startupCancellation.Token).ConfigureAwait(false);
            var version = await _client.SendAsync(null, "Browser.getVersion", null, startupCancellation.Token).ConfigureAwait(false);
            if (!version.TryGetProperty("product", out var product) ||
                product.ValueKind != JsonValueKind.String ||
                !product.GetString()!.Contains("Chrome", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The DevTools endpoint did not report a Chromium build.");
        }
        catch
        {
            KillProcess();
            try { await _client.DisposeAsync().ConfigureAwait(false); } catch { /* best effort */ }
            throw;
        }
    }

    private static void TryCaptureEndpoint(string line, TaskCompletionSource<string> endpoint)
    {
        var match = EndpointPattern.Match(line);
        if (!match.Success) return;
        endpoint.TrySetResult(match.Groups[1].Value);
    }

    private static async Task DrainAsync(StreamReader reader, Action<string> onLine, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                try { onLine(line); } catch { /* bounded: never let a log line kill the drain */ }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public Task<JsonElement> SendAsync(string? sessionId, string method, object? parameters, CancellationToken cancellationToken) =>
        _client.SendAsync(sessionId, method, parameters, cancellationToken);

    public Task<string> CreateTargetAsync(string url, CancellationToken cancellationToken) =>
        _client.CreateTargetAsync(url, cancellationToken);

    public Task<string> AttachAsync(string targetId, CancellationToken cancellationToken) =>
        _client.AttachAsync(targetId, cancellationToken);

    private async Task<bool> DrainFailedPreHandshakeAsync(Process process)
    {
        // Closing the last stderr writer can precede kernel exit notification.
        // When stdout/stderr have closed, give that exact child one short chance
        // to exit naturally. Never classify a forced stop as a drained startup.
        var naturalExit = process.HasExited;
        if (!naturalExit && _stderrDrain is { IsCompletedSuccessfully: true })
        {
            using var settle = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try { await process.WaitForExitAsync(settle.Token).ConfigureAwait(false); naturalExit = process.HasExited; }
            catch (OperationCanceledException) when (settle.IsCancellationRequested) { }
        }

        var failures = new List<Exception>();
        async Task Join(Task? task)
        {
            if (task is null) return;
            try { await task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception error)
            {
                if (task.Exception is { } graph) failures.AddRange(graph.InnerExceptions);
                else failures.Add(error);
            }
        }
        if (!naturalExit)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) { failures.Add(error); }
            await Join(process.WaitForExitAsync()).ConfigureAwait(false);
            _lifetime.Cancel();
        }
        // In the eligible natural-exit path verify actual EOF, not a canceled
        // read. A surviving redirected pipe or I/O failure isn't a clean receipt.
        await Join(Task.WhenAll(_stderrDrain!, _stdoutDrain!)).ConfigureAwait(false);
        _lifetime.Cancel();
        _client.Recv -= OnClientRecv;
        await Join(_client.DisposeAsync().AsTask()).ConfigureAwait(false);
        if (!process.HasExited) failures.Add(new InvalidOperationException("The owned Chromium startup process did not exit."));
        process.Dispose();
        _lifetime.Dispose();
        if (failures.Count != 0) throw new AggregateException("The owned Chromium startup did not drain cleanly.", failures);
        return naturalExit;
    }

    private void KillProcess()
    {
        Process? process;
        lock (_gate) process = _process;
        if (process is not null)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception) { }
        }
    }

    private async Task WaitForProcessExitAsync()
    {
        Process? process;
        lock (_gate) process = _process;
        if (process is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (Exception) { /* process already gone or timed out; bounded */ }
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
        // Last lease only. Let Chromium commit its own profile and release its
        // locks before falling back to forced termination of this owned child.
        var failures = new List<Exception>();
        if (_process is { HasExited: false } child)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _client.SendAsync(null, "Browser.close", null, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or ChromiumCdpException or
                System.Net.WebSockets.WebSocketException or InvalidOperationException or IOException)
            {
                // The browser can close the socket before acknowledging the command.
            }
            try { await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        }
        _lifetime.Cancel();
        _client.Recv -= OnClientRecv;
        async Task Join(Task? task) { if (task is null) return; try { await task.ConfigureAwait(false); } catch (Exception failure) { failures.Add(failure); } }

        await Join(_client.DisposeAsync().AsTask());
        KillProcess();
        await Join(_stderrDrain);
        await Join(_stdoutDrain);
        await Join(WaitForProcessExitAsync());
        if (_process is { HasExited: false })
            failures.Add(new InvalidOperationException("Chromium could not release its profile."));
        else
        {
            _process?.Dispose();
            try { _extensionStage?.Delete(recursive: true); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { failures.Add(failure); }
        }
        _lifetime.Dispose();
        if (failures.Count != 0) throw new AggregateException("Chromium retained its process source failures.", failures);
    }
}
