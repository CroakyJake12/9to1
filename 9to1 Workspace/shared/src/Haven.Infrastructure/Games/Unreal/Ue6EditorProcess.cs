using System.Diagnostics;
using System.Text;

namespace Haven.Infrastructure.Games.Unreal;

/// <summary>One Unreal Engine 6 editor process started by 9to1 for a scaffolded
/// canonical project. The launch only starts the real UnrealEditor executable
/// against the project's .uproject; readiness is established only when the
/// plugin's authenticated loopback handshake file appears and a client can
/// connect. Closing this lease stops only the process started here.</summary>
public sealed record Ue6EditorLaunch(Process Process, string ProjectRoot, string ProjectFile, string HandshakePath, string LogPath)
{
    public bool HasExited
    {
        get { try { return Process.HasExited; } catch (InvalidOperationException) { return true; } }
    }
}

public static class Ue6EditorProcess
{
    public static string ResolveRoot(string? explicitRoot = null)
    {
        var root = explicitRoot;
        if (string.IsNullOrWhiteSpace(root)) root = Ue6EngineProbe.Discover().Qualify().Root;
        if (string.IsNullOrWhiteSpace(root))
            throw new Ue6EditorBridgeException("editor_unavailable",
                "No Unreal Engine 6 source root is configured. Set NINE_TO_ONE_UE6_ROOT to the pinned 9to1 UE6 checkout.");
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new Ue6EditorBridgeException("editor_unavailable", "The UE6 root path is not valid: " + error.Message, error); }
    }

    public static string ResolveEditorExecutable(string? explicitRoot = null, bool requireProcessId = true)
    {
        var root = ResolveRoot(explicitRoot);
        var verified = new Ue6EngineProbe(root).Qualify();
        if (!verified.EditorAvailable)
            throw new Ue6EditorBridgeException("editor_unavailable", verified.UnavailableReason ?? "Check the editor installation.");
        var versionFile = Path.Combine(root, "Engine", "Build", "Build.version");
        if (!File.Exists(versionFile))
            throw new Ue6EditorBridgeException("editor_unavailable", "No Unreal Engine 6 source tree was found at " + root + ".");
        var executable = OperatingSystem.IsWindows()
            ? Path.Combine(root, "Engine", "Binaries", "Win64", "UnrealEditor.exe")
            : OperatingSystem.IsMacOS()
                ? Path.Combine(root, "Engine", "Binaries", "Mac", "UnrealEditor.app", "Contents", "MacOS", "UnrealEditor")
                : Path.Combine(root, "Engine", "Binaries", "Linux", "UnrealEditor");
        if (!File.Exists(executable))
            throw new Ue6EditorBridgeException("editor_unavailable",
                "The Unreal Engine 6 editor binary does not exist at " + executable + ". Build UnrealEditor from the pinned UE6 checkout first.");
        if (requireProcessId && !OperatingSystem.IsWindows())
        {
            try
            {
                var mode = File.GetUnixFileMode(executable);
                if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                    throw new Ue6EditorBridgeException("editor_unavailable", "The Unreal Engine 6 editor binary is not executable.");
            }
            catch (Ue6EditorBridgeException) { throw; }
            catch (Exception) { }
        }
        return executable;
    }

    /// <summary>Starts the real UnrealEditor against a scaffolded canonical project.
    /// Does not wait for bridge readiness; callers poll <see cref="WaitForHandshakeAsync"/>.</summary>
    public static Ue6EditorLaunch Start(string projectRoot, string projectFile, string? explicitUe6Root = null)
    {
        var executable = ResolveEditorExecutable(explicitUe6Root);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        var fullProject = Path.GetFullPath(projectFile);
        if (!File.Exists(fullProject))
            throw new Ue6EditorBridgeException("project_missing", "The UE6 project file does not exist: " + fullProject + ".");
        var handshake = Path.Combine(fullRoot, "Saved", "9to1", "editor-bridge.json");
        if (File.Exists(handshake))
        {
            // A stale handshake from a previous editor launch must not be mistaken for this process's readiness.
            try { File.Delete(handshake); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Directory.CreateDirectory(Path.Combine(fullRoot, "Saved", "9to1"));
        var log = Path.Combine(fullRoot, "Saved", "9to1", "launcher.log");
        string[] arguments = [fullProject, "-log", "-nosplash", "-windowed", "-resx=1280", "-resy=800"];
        var info = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = fullRoot,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = false
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var started = DateTime.UtcNow;
        var process = Process.Start(info)
            ?? throw new Ue6EditorBridgeException("editor_launch_failed", "UnrealEditor could not be started.");
        try
        {
            File.WriteAllText(log, "Started UnrealEditor pid=" + process.Id + " at " + started.ToString("O") +
                Environment.NewLine + "Executable=" + executable + Environment.NewLine + "Arguments=" + string.Join(" ", arguments) + Environment.NewLine + Environment.NewLine,
                new UTF8Encoding(false));
        }
        catch (Exception) { }
        return new Ue6EditorLaunch(process, fullRoot, fullProject, handshake, log);
    }

    /// <summary>Waits for the plugin's handshake file to appear while the editor
    /// process remains alive. The handshake is only a discovery record; callers
    /// still authenticate with <see cref="Ue6EditorBridgeClient.ConnectAsync"/>.</summary>
    public static Task WaitForHandshakeAsync(Ue6EditorLaunch launch, TimeSpan timeout, CancellationToken token)
        => WaitForHandshakeAsync(launch, timeout, token, null);

    /// <summary>Waits for the bridge handshake and reports elapsed progress. A cold
    /// Derived Data Cache (first launch on a machine, or a new user profile) compiles
    /// engine shaders before the editor reaches plugin startup, so callers should allow
    /// several minutes and surface progress rather than treating slow startup as failure.</summary>
    public static async Task WaitForHandshakeAsync(Ue6EditorLaunch launch, TimeSpan timeout, CancellationToken token, Action<TimeSpan>? progress)
    {
        var started = DateTime.UtcNow;
        var deadline = started + timeout;
        var nextProgress = TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            if (launch.HasExited)
                throw new Ue6EditorBridgeException("editor_exited",
                    "UnrealEditor exited before the 9to1 Games Editor Bridge became ready (exit code " + SafeExitCode(launch) + ")." +
                    (File.Exists(launch.LogPath) ? " Check " + launch.LogPath : ""));
            if (File.Exists(launch.HandshakePath))
            {
                try
                {
                    // Wait briefly for the atomic replace to settle and validate the file is readable metadata.
                    Ue6EditorBridgeClient.ReadHandshake(launch.HandshakePath);
                    return;
                }
                catch (Ue6EditorBridgeException) { }
            }
            var elapsed = DateTime.UtcNow - started;
            if (progress is not null && elapsed >= nextProgress)
            {
                try { progress(elapsed); } catch (Exception) { }
                nextProgress = elapsed + TimeSpan.FromSeconds(5);
            }
            await Task.Delay(250, token).ConfigureAwait(false);
        }
        throw new Ue6EditorBridgeException("editor_timeout",
            "UnrealEditor started (pid " + SafePid(launch) + ") but the 9to1 Games Editor Bridge handshake did not appear within " +
            (int)timeout.TotalSeconds + " seconds. On a first launch, shader compilation can delay editor startup; check Saved/Logs for the editor log and Saved/9to1/launcher.log.");
    }

    private static string SafeExitCode(Ue6EditorLaunch launch)
    {
        try { return launch.Process.ExitCode.ToString(); } catch (Exception) { return "unknown"; }
    }

    private static string SafePid(Ue6EditorLaunch launch)
    {
        try { return launch.Process.Id.ToString(); } catch (Exception) { return "unknown"; }
    }

    /// <summary>Stops only the editor process started by this lease. Used when
    /// closing a project or replacing a stopped editor session.</summary>
    public static async Task StopAsync(Ue6EditorLaunch? launch, Ue6EditorBridgeClient? client, CancellationToken token)
    {
        if (client is not null)
        {
            try
            {
                if (client.IsConnected)
                    await client.SendAsync("quit", null, token).ConfigureAwait(false);
            }
            catch (Exception) { }
            try { await client.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
        }
        if (launch is null) return;
        try
        {
            if (!launch.HasExited)
            {
                if (!launch.Process.WaitForExit(6000))
                {
                    try { launch.Process.Kill(entireProcessTree: true); } catch (Exception) { }
                    try { await launch.Process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false); }
                    catch (Exception) { }
                }
            }
        }
        catch (Exception) { }
        finally
        {
            try { launch.Process.Dispose(); } catch (Exception) { }
        }
    }
}
