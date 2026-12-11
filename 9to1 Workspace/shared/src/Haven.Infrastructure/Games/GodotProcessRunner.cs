using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Haven.Application.Games;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Games;

/// <summary>Explicit engine invocation without a shell; authoring stays in native Games views.
/// A Run/Check process remains owned until its exit is observed and its output capture settles.</summary>
public sealed class GodotProcessRunner
{
    private const string ExternalEditorUnavailable = "External editor launches are disabled; author scenes in the native Games views.";
    private const int MaximumOutputCharacters = 131072;
    private static readonly TimeSpan OutputDrainGrace = TimeSpan.FromSeconds(2);
    private sealed class RunState(Process process, GodotLaunchMode mode, bool readyToPause)
    {
        internal Process Process { get; } = process;
        internal CancellationTokenSource DrainCancellation { get; } = new();
        internal bool Stopped { get; set; }
        internal bool KillIssued { get; set; }
        internal GodotLaunchMode Mode { get; } = mode;
        internal bool ReadyToPause { get; set; } = readyToPause;
        internal bool Paused { get; set; }
        internal SafeFileHandle? PauseHandle { get; set; }
    }
    private readonly object _gate = new();
    private RunState? _run;
    private bool _pauseAvailable = OperatingSystem.IsLinux();
    /// <summary>Best-effort notification after state publication. Observers read current state and dispatch their own UI work.</summary>
    public event EventHandler? StateChanged;
    public bool IsRunning { get { lock (_gate) return _run is not null; } }
    public bool CanPause { get { lock (_gate) return _run is { } run && CanPauseCore(run); } }
    public bool IsPaused { get { lock (_gate) return _run is { Paused: true } run && CanPauseCore(run); } }

    /// <summary>Signals only the exact owned Linux process through a pidfd; never a recycled PID.</summary>
    public bool SetPaused(bool paused)
    {
        var changed = false;
        try
        {
            lock (_gate)
            {
                if (_run is not { } run || !CanPauseCore(run)) return false;
                if (run.Paused == paused) return true;
                try
                {
                    if (run.PauseHandle is null)
                    {
                        var descriptor = pidfd_open(run.Process.Id, 0);
                        if (descriptor < 0)
                        {
                            if (Marshal.GetLastPInvokeError() is 1 or 22 or 38) { _pauseAvailable = false; changed = true; }
                            return false;
                        }
                        var handle = new SafeFileHandle((nint)descriptor, ownsHandle: true);
                        // The original child object must still be live after opening the
                        // pidfd. A process that exited/recycled in between is never signalled.
                        if (run.Process.HasExited) { handle.Dispose(); return false; }
                        run.PauseHandle = handle;
                    }
                    if (pidfd_send_signal(run.PauseHandle.DangerousGetHandle().ToInt32(), paused ? 19 /* SIGSTOP */ : 18 /* SIGCONT */, 0, 0) != 0)
                        return false;
                    run.Paused = paused;
                    changed = true;
                    return true;
                }
                catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
                { _pauseAvailable = false; changed = true; return false; }
                catch (InvalidOperationException) { return false; }
            }
        }
        finally { if (changed) NotifyStateChanged(); }
    }

    private bool CanPauseCore(RunState run) => _pauseAvailable && run.Mode == GodotLaunchMode.Run
        && run.ReadyToPause && !run.Stopped && !run.Process.HasExited;

    /// <summary>The managed runtime directory a .NET-enabled engine distribution
    /// ships beside its executable. Its absence is proof that this exact build
    /// cannot load a C# script, whatever its version string says.</summary>
    public const string ManagedRuntimeDirectory = "GodotSharp";

    public static string? FindExecutable()
    {
        foreach (var candidate in EnumerateExecutableCandidates())
        {
            if (!Path.IsPathFullyQualified(candidate) || !File.Exists(candidate)) continue;
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    if ((File.GetUnixFileMode(candidate) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherExecute)) == 0) continue;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            }
            if (VerifyExecutable(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Bounded, standard-location discovery. Arbitrary directories are never scanned
    /// recursively; only exact install paths and the top level of the user's application folders.</summary>
    private static IEnumerable<string> EnumerateExecutableCandidates()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "godot.exe", "godot4.exe" } : new[] { "godot", "godot4" };
        yield return Path.Combine(AppContext.BaseDirectory, "engines", "godot", names[0]);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home)) home = Environment.GetEnvironmentVariable("HOME") ?? "";
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(data) || !Path.IsPathFullyQualified(data))
            data = Path.Combine(home, ".local", "share");
        yield return Path.Combine(data, "9to1", "engines", "godot", names[0]);
        yield return Path.Combine(data, "9to1", "engines", "godot", names[^1]);
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            foreach (var name in names) yield return Path.Combine(directory, name);
        }
        foreach (var name in names)
        {
            yield return Path.Combine("/usr/local/bin", name);
            yield return Path.Combine("/usr/bin", name);
            yield return Path.Combine("/opt/godot", name);
            yield return Path.Combine(home, "Applications", name);
        }
        yield return "/var/lib/flatpak/exports/bin/org.godotengine.Godot";
        yield return "/snap/bin/godot";
        yield return "/snap/bin/godot4";
        var roots = new[] { Path.Combine(home, "Applications"), Path.Combine(home, "Downloads"), Path.Combine(home, "opt") };
        foreach (var root in roots)
        {
            string[] entries;
            try
            {
                if (!Directory.Exists(root)) continue;
                entries = Directory.GetFiles(root).Take(64).ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries.OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase).Take(32))
            {
                var name = Path.GetFileName(entry);
                if (!name.Contains("godot", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                yield return entry;
            }
        }
    }

    /// <summary>True only when this exact engine distribution ships its managed
    /// runtime. The check is structural so a custom build with the official version
    /// string is not mistaken for a .NET build, and a linked launcher resolves to
    /// the distribution it actually starts. No project input reaches this check and
    /// no process is started.</summary>
    public static bool SupportsCsharpGameplay(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)) return false;
        try
        {
            var path = Path.GetFullPath(executable);
            try { if (File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            var directory = Path.GetDirectoryName(path);
            if (directory is null) return false;
            var managed = Path.Combine(directory, ManagedRuntimeDirectory);
            return Directory.Exists(managed)
                && (File.Exists(Path.Combine(managed, "Api", "Debug", "GodotSharp.dll"))
                    || File.Exists(Path.Combine(managed, "Api", "Release", "GodotSharp.dll")));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    /// <summary>The compatible engine packaged beside this app, if it is installed.
    /// This is the distribution the packaging recipe stages, so a mounted desktop and
    /// a published package resolve one identity. Public so Games authoring can
    /// structural-check (existence + managed runtime, no --version probe on the
    /// UI thread) whether the packaged engine can render a scene.</summary>
    public static string? PackagedExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "godot.exe" : "godot";
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "engines", "godot", name);
            // A packaged ELF for the wrong architecture can never start on this
            // host; refuse it here so discovery falls through to a compatible
            // engine (or reports none) instead of failing at process spawn.
            return File.Exists(path) && IsHostCompatibleEngineBinary(path) ? path : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Linux ELF machine gate for a packaged engine binary: x86-64 is
    /// 62 and AArch64 is 183 in the ELF header. Non-ELF launchers (dev wrapper
    /// scripts) keep the previous spawn-decides behaviour; only a proven
    /// wrong-architecture ELF is refused.</summary>
    internal static bool IsHostCompatibleEngineBinary(string path)
    {
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[20];
            if (stream.Read(header) < header.Length) return true;
            if (header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
                return true;
            var machine = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[18..]);
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => machine == 62,
                Architecture.Arm64 => machine == 183,
                Architecture.Arm => machine == 40,
                Architecture.X86 => machine == 3,
                _ => true
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    /// <summary>The official engine's own NuGet feed, when this distribution ships
    /// it. It lets a project restore the exact SDK version the engine runs while
    /// offline, without replacing the project's own package sources.</summary>
    internal static string? ManagedPackageFeed(string executable)
    {
        try
        {
            var path = Path.GetFullPath(executable);
            try { if (File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            var directory = Path.GetDirectoryName(path);
            if (directory is null) return null;
            var feed = Path.Combine(directory, ManagedRuntimeDirectory, "Tools", "nupkgs");
            if (!Directory.Exists(feed)) return null;
            // A package source list is ';'-separated, so a path that contains the
            // separator could add a source the engine distribution never had.
            return feed.Contains(';') ? null : feed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { return null; }
    }

    /// <summary>
    /// Resolve the engine for one launch. A saved engine choice is preserved for
    /// ordinary projects. C# gameplay needs a distribution with its managed runtime,
    /// so a saved ordinary build is not used for it: the packaged compatible engine
    /// is preferred, then a discovered compatible one. The saved choice is never
    /// overwritten, and a missing compatible engine returns null so the caller can
    /// report the real reason instead of starting a run that cannot load the
    /// project's scripts.
    /// </summary>
    /// <param name="candidates">Discovery override for one focused check. Production
    /// callers omit it and use the same bounded standard-location discovery.</param>
    public static string? FindCompatibleExecutable(string? preferred, bool requiresCsharpGameplay,
        IEnumerable<string>? candidates = null)
    {
        if (!requiresCsharpGameplay) return preferred ?? FindExecutable();
        if (preferred is not null && SupportsCsharpGameplay(preferred)) return preferred;
        var searched = candidates ?? EnumerateExecutableCandidates();
        var packaged = PackagedExecutable();
        foreach (var candidate in packaged is null ? searched : searched.Prepend(packaged))
            if (SupportsCsharpGameplay(candidate)) return candidate;
        return null;
    }

    /// <summary>A discovered path is only accepted when it actually identifies a supported
    /// engine version. The probe is bounded; no project input reaches it.</summary>
    private static bool VerifyExecutable(string executable)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                ArgumentList = { "--version" }, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (process is null) return false;
            if (!process.WaitForExit(4000)) { try { process.Kill(true); } catch (Exception) { } return false; }
            var version = process.StandardOutput.ReadToEnd().Trim();
            return process.ExitCode == 0 && version.StartsWith("4.", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    public static ProcessStartInfo Prepare(string executable, string projectRoot, GodotLaunchMode mode,
        GodotEmbeddedWindow? embeddedWindow = null, string? sceneRelativePath = null)
    {
        if (mode == GodotLaunchMode.Editor) throw new NotSupportedException(ExternalEditorUnavailable);
        if (!Enum.IsDefined(mode) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new InvalidDataException("Select the installed game engine executable before running this project.");
        if (embeddedWindow is not null)
        {
            if (mode != GodotLaunchMode.Run)
                throw new ArgumentException("A native game window is valid only for play execution.", nameof(embeddedWindow));
            if (embeddedWindow.Handle.ToInt64() <= 0 || embeddedWindow.Width is < 1 or > 8192
                || embeddedWindow.Height is < 1 or > 8192 || (long)embeddedWindow.Width * embeddedWindow.Height > 16777216)
                throw new InvalidDataException("The embedded game window is unavailable or its pixel dimensions are invalid.");
            if (!(OperatingSystem.IsLinux() && embeddedWindow.HandleDescriptor == "XID")
                && !(OperatingSystem.IsWindows() && embeddedWindow.HandleDescriptor == "HWND"))
                throw new PlatformNotSupportedException("Embedded play requires a real X11 or Windows child window. No external-window fallback is permitted.");
        }
        _ = LocalGodotProjectWorkspace.Resolve(projectRoot, "project.godot");
        if (sceneRelativePath is not null)
        {
            if (mode != GodotLaunchMode.Run)
                throw new ArgumentException("An explicit scene target is valid only for play execution.", nameof(sceneRelativePath));
            if (GodotDiagnostics.SafeProjectRelativePath(sceneRelativePath) != sceneRelativePath
                || !sceneRelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a project-contained .tscn scene for play.");
            var scene = LocalGodotProjectWorkspace.Resolve(projectRoot, sceneRelativePath);
            if (!File.Exists(scene)) throw new FileNotFoundException("The selected scene is not an existing project source file.", scene);
        }
        var result = new ProcessStartInfo(executable)
        {
            WorkingDirectory = projectRoot, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (mode == GodotLaunchMode.Check) result.ArgumentList.Add("--headless");
        if (mode == GodotLaunchMode.Check) result.ArgumentList.Add("--import");
        // Games never opens a separate engine window. When no owned native viewport
        // was supplied (automation or a failed attachment), run headless rather than
        // fall back to an external Godot window.
        if (mode == GodotLaunchMode.Run && embeddedWindow is null) result.ArgumentList.Add("--headless");
        if (embeddedWindow is not null)
        {
            result.ArgumentList.Add("--wid");
            result.ArgumentList.Add(embeddedWindow.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            result.ArgumentList.Add("--windowed");
            result.ArgumentList.Add("--single-window");
            result.ArgumentList.Add("--resolution");
            result.ArgumentList.Add(embeddedWindow.Width.ToString(CultureInfo.InvariantCulture) + "x" +
                embeddedWindow.Height.ToString(CultureInfo.InvariantCulture));
            // Godot's X11 --wid is only a request; the host verifies and explicitly
            // adopts the exact owned game window before it may become visible.
            result.ArgumentList.Add("--position"); result.ArgumentList.Add("-32000,-32000");
            if (embeddedWindow.HandleDescriptor == "XID")
            { result.ArgumentList.Add("--display-driver"); result.ArgumentList.Add("x11"); }
        }
        result.ArgumentList.Add("--path"); result.ArgumentList.Add(projectRoot);
        if (sceneRelativePath is not null) result.ArgumentList.Add("res://" + sceneRelativePath);
        // A .NET engine loads the project's gameplay assembly in its managed host,
        // so that host must see the same .NET installation the project was built
        // with. Without it the host uses the system runtime, which cannot load an
        // assembly for a newer framework. Only a .NET engine is affected, and no
        // project input is executed here.
        if (SupportsCsharpGameplay(executable) && GamesCsharpBuildRunner.FindDotNet() is { } dotnet
            && Path.GetDirectoryName(dotnet) is { Length: > 0 } installation)
            result.Environment["DOTNET_ROOT"] = installation;
        return result;
    }

    /// <summary>Retained for caller compatibility. External editor launches are never admitted.</summary>
    public int OpenEditor(string executable, string root) => throw new NotSupportedException(ExternalEditorUnavailable);

    public async Task<GodotRunResult> RunAsync(string executable, string root, GodotLaunchMode mode,
        IProgress<string>? progress = null, CancellationToken token = default, GodotEmbeddedWindow? embeddedWindow = null,
        Func<GodotOwnedProcess, CancellationToken, Task>? ensureEmbeddedAsync = null, string? sceneRelativePath = null)
    {
        if (mode == GodotLaunchMode.Editor) throw new NotSupportedException(ExternalEditorUnavailable);
        if (embeddedWindow is not null && ensureEmbeddedAsync is null)
            throw new InvalidOperationException("Embedded play requires an owned native-window attachment handshake.");
        if (embeddedWindow is null && ensureEmbeddedAsync is not null)
            throw new ArgumentException("An attachment handshake requires the owned embedded viewport.", nameof(ensureEmbeddedAsync));
        token.ThrowIfCancellationRequested();
        var process = new Process { StartInfo = Prepare(executable, root, mode, embeddedWindow, sceneRelativePath) };
        var run = new RunState(process, mode, embeddedWindow is null);
        lock (_gate)
        {
            if (_run is not null)
            { run.DrainCancellation.Dispose(); process.Dispose(); throw new InvalidOperationException("Stop the current game run before starting another."); }
            _run = run;
            try { if (!process.Start()) throw new IOException("The game engine did not start."); }
            catch { _run = null; run.DrainCancellation.Dispose(); process.Dispose(); throw; }
        }
        var pid = process.Id;
        var output = new StringBuilder();
        var outputGate = new object();
        var outputTruncated = false;
        var captureInterrupted = false;
        async Task Drain(StreamReader reader, string prefix)
        {
            var buffer = new char[2048];
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer.AsMemory(), run.DrainCancellation.Token).ConfigureAwait(false)) > 0)
                {
                    string snapshot;
                    lock (outputGate)
                    {
                        output.Append(prefix).Append(buffer, 0, count);
                        if (output.Length > MaximumOutputCharacters)
                        { output.Remove(0, output.Length - MaximumOutputCharacters); outputTruncated = true; }
                        snapshot = output.ToString();
                    }
                    progress?.Report(snapshot);
                }
            }
            catch (OperationCanceledException) when (run.DrainCancellation.IsCancellationRequested)
            { lock (outputGate) captureInterrupted = true; }
        }
        // A delayed callback from this run must never stop a subsequently started run.
        using var cancellation = token.Register(() => Stop(run));
        try
        {
            var stdout = Drain(process.StandardOutput, "");
            var stderr = Drain(process.StandardError, "[stderr] ");
            var drains = Task.WhenAll(stdout, stderr);
            NotifyStateChanged();
            Exception? attachmentFailure = null;
            if (ensureEmbeddedAsync is not null)
            {
                using var attachmentDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                attachmentDeadline.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    var identity = new GodotOwnedProcess(pid, process.StartTime.ToUniversalTime().Ticks);
                    await ensureEmbeddedAsync(identity, attachmentDeadline.Token)
                        .WaitAsync(attachmentDeadline.Token).ConfigureAwait(false);
                    lock (_gate) { if (ReferenceEquals(_run, run)) run.ReadyToPause = true; }
                    NotifyStateChanged();
                }
                catch (Exception error)
                {
                    attachmentFailure = error;
                    Stop(run);
                }
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            NotifyStateChanged();
            try { await drains.WaitAsync(OutputDrainGrace).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                // A descendant can retain an inherited pipe after the launched parent exits.
                // End only our capture: its process identity is no longer ours to terminate.
                lock (outputGate) captureInterrupted = true;
                run.DrainCancellation.Cancel();
                await drains.ConfigureAwait(false);
            }
            if (captureInterrupted)
            {
                output.Append("\n[9to1] Output capture incomplete: redirected streams did not finish closing. " +
                    "A descendant may still hold an output pipe; Games has not confirmed that it stopped.\n");
                if (output.Length > MaximumOutputCharacters)
                    output.Remove(0, output.Length - MaximumOutputCharacters);
                outputTruncated = true;
            }
            if (attachmentFailure is not null)
                throw new InvalidOperationException("The game could not attach to the native Games viewport. The owned process was stopped: "
                    + attachmentFailure.Message, attachmentFailure);
            lock (_gate)
            {
                var exitCode = process.ExitCode;
                return new(mode, pid, exitCode, output.ToString(), run.Stopped, outputTruncated)
                {
                    // 128 + SIGKILL on Linux. A spontaneous exit with the same value
                    // remains an ordinary engine failure, not an acknowledged Stop.
                    ExpectedStopExit = run.KillIssued && OperatingSystem.IsLinux() && exitCode == 128 + 9
                };
            }
        }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_run, run)) _run = null; }
            run.PauseHandle?.Dispose();
            run.DrainCancellation.Dispose();
            process.Dispose();
            NotifyStateChanged();
        }
    }

    public void Stop()
    {
        var changed = false;
        try
        {
            lock (_gate)
            { if (_run is { } run) { changed = !run.Stopped || run.Paused; StopCore(run); } }
        }
        finally { if (changed) NotifyStateChanged(); }
    }

    private void Stop(RunState expected)
    {
        var changed = false;
        try
        {
            lock (_gate)
            { if (ReferenceEquals(_run, expected)) { changed = !expected.Stopped || expected.Paused; StopCore(expected); } }
        }
        finally { if (changed) NotifyStateChanged(); }
    }

    private static void StopCore(RunState run)
    {
        run.Stopped = true;
        run.Paused = false;
        // Cancel can enter here before the explicit Stop call. Let the first
        // successful kill finish draining output instead of truncating it.
        if (run.KillIssued) return;
        try
        {
            if (!run.Process.HasExited)
            {
                run.Process.Kill(entireProcessTree: true);
                run.KillIssued = true;
            }
            else run.DrainCancellation.Cancel();
        }
        catch (InvalidOperationException) { run.DrainCancellation.Cancel(); }
    }

    private void NotifyStateChanged()
    {
        // Never call observers under the process gate, and isolate each observer:
        // an incorrect UI callback must neither strand the owned process nor
        // prevent the remaining observers from seeing readiness or retirement.
        var observers = StateChanged;
        if (observers is null) return;
        foreach (EventHandler observer in observers.GetInvocationList())
        {
            try { observer(this, EventArgs.Empty); }
            catch (Exception) { }
        }
    }

    [DllImport("libc", SetLastError = true)] private static extern int pidfd_open(int pid, uint flags);
    [DllImport("libc", SetLastError = true)] private static extern int pidfd_send_signal(int pidfd, int signal, nint info, uint flags);
}
