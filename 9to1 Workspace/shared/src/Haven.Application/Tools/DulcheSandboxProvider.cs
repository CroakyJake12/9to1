using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One private working directory per conversation branch and session. Even file
/// operations run inside the mount namespace so links cannot escape into the host profile.</summary>
public sealed class DulcheSandboxProvider(ToolOutputArchive outputs) : IPlatformToolProvider, IDisposable
{
    private sealed class Session
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly string Root = Directory.CreateTempSubdirectory("9to1-code-").FullName;
        public bool Closed;
    }
    private readonly ConcurrentDictionary<(string Scope, string Name), Lazy<Session>> _sessions = new();
    private readonly object _admission = new();
    private readonly DulcheCommandRunner _runner = new(outputs);

    public string Domain => "dulche-sandbox";

    public IReadOnlyList<PlatformToolDescriptor> Tools { get; } = !File.Exists("/usr/bin/bwrap") || !File.Exists("/usr/bin/python3") ||
        !File.Exists("/usr/bin/prlimit") || !File.Exists("/bin/bash") ? [] :
    [
        new(PlatformToolRuntime.Def("sandbox_session_start", "Start or reuse an isolated session on this conversation branch.",
            new() { ["session_id"] = PlatformToolRuntime.Str("Optional session name.") }), IsMutating: true),
        new(PlatformToolRuntime.Def("sandbox_exec",
            "Run a shell command inside an isolated Dulche_Sandbox session (never escalates to host device). Prefer native 9to1 tools when suitable.",
            new()
            {
                ["command"] = PlatformToolRuntime.Str("Shell command to execute inside the sandbox."),
                ["session_id"] = PlatformToolRuntime.Str("Optional sandbox session ID (defaults to 'default')."),
                ["timeout_seconds"] = PlatformToolRuntime.Int("Optional timeout in seconds (default 30, max 120).")
            }, "command"), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("sandbox_run_python",
            "Run a Python script inside an isolated Dulche_Sandbox session for calculations, data analysis, file/document/media generation, or code testing.",
            new()
            {
                ["code"] = PlatformToolRuntime.Str("Python source code to execute."),
                ["session_id"] = PlatformToolRuntime.Str("Optional sandbox session ID (defaults to 'default')."),
                ["timeout_seconds"] = PlatformToolRuntime.Int("Optional timeout in seconds (default 45, max 120).")
            }, "code"), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("sandbox_write_file",
            "Write a file inside a Dulche_Sandbox session working directory.",
            new()
            {
                ["relative_path"] = PlatformToolRuntime.Str("Relative path inside the sandbox."),
                ["content"] = PlatformToolRuntime.Str("Text content to write."),
                ["session_id"] = PlatformToolRuntime.Str("Optional sandbox session ID (defaults to 'default').")
            }, "relative_path", "content"), IsMutating: true, RestrictedModelCapability.EditFiles),
        new(PlatformToolRuntime.Def("sandbox_read_file",
            "Read a file from a Dulche_Sandbox session working directory.",
            new()
            {
                ["relative_path"] = PlatformToolRuntime.Str("Relative path inside the sandbox."),
                ["session_id"] = PlatformToolRuntime.Str("Optional sandbox session ID (defaults to 'default').")
            }, "relative_path"), IsMutating: false),
        new(PlatformToolRuntime.Def("sandbox_list_files",
            "List files inside a Dulche_Sandbox session working directory.",
            new()
            {
                ["session_id"] = PlatformToolRuntime.Str("Optional sandbox session ID (defaults to 'default').")
            }), IsMutating: false),
        new(PlatformToolRuntime.Def("sandbox_session_stop",
            "Stop and clean up a Dulche_Sandbox session.",
            new() { ["session_id"] = PlatformToolRuntime.Str("Sandbox session ID to close.") }, "session_id"), IsMutating: true),
        new(PlatformToolRuntime.Def("code_mode_execute",
            "Run isolated Python. Use `ninetoone_mcp` and print(mcp.discover()), mcp.schema(name), or mcp.call(name, **args). Every call needs separate permission. No network or host filesystem.",
            new()
            {
                ["script"] = PlatformToolRuntime.Str("Python orchestration script using `import ninetoone_mcp as mcp`."),
                ["session_id"] = PlatformToolRuntime.Str("Optional persistent sandbox session ID (defaults to 'codemode')."),
                ["timeout_seconds"] = PlatformToolRuntime.Int("Optional timeout in seconds (default 60, max 180).")
            }, "script"), IsMutating: true, RestrictedModelCapability.RunCommands)
    ];

    internal static string SessionName(OllamaToolCall call) =>
        PlatformToolRuntime.TextArg(call, "session_id", call.Name == "code_mode_execute" ? "codemode" : "default");

    public async Task<WorkspaceToolResult> ExecuteAsync(OllamaToolCall call, PlatformToolInvocation invocation,
        CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        var name = SessionName(call);
        if (name.Length is 0 or > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("Use a short session name containing only letters, numbers, - or _.");
        var key = (invocation.Scope, name);
        // Parallel observations in separate sessions must share the same
        // admission bound. Retain the per-session gate for real execution.
        Session session;
        lock (_admission)
        {
            if (_sessions.Count >= 64 && !_sessions.ContainsKey(key))
                throw new InvalidOperationException("Close an unused sandbox session before starting another.");
            session = _sessions.GetOrAdd(key, static _ => new Lazy<Session>()).Value;
        }
        var admission = session.Gate.WaitAsync(token);
        try { await admission.ConfigureAwait(false); }
        catch (OperationCanceledException stopped) when (admission.IsCanceled &&
            token.IsCancellationRequested && stopped.CancellationToken == token)
        { return PlatformToolRuntime.StoppedBeforeStart(call.Name, start); }
        try
        {
            if (token.IsCancellationRequested) return PlatformToolRuntime.StoppedBeforeStart(call.Name, start);
            if (session.Closed) throw new InvalidOperationException("This sandbox session was closed.");
            if (call.Name == "sandbox_session_stop")
            {
                Directory.Delete(session.Root, recursive: true);
                session.Closed = true;
                _sessions.TryRemove(key, out _);
                return PlatformToolRuntime.Ok(call.Name, "Session closed", name, start);
            }

            var info = DulcheCommandRunner.StartInfo("/usr/bin/bwrap", session.Root);
            var args = info.ArgumentList;
            // Do not fall back to host execution when the OS refuses isolation.
            foreach (var arg in new[] { "--die-with-parent", "--new-session", "--unshare-all",
                "--clearenv", "--ro-bind", "/usr", "/usr", "--symlink", "usr/bin", "/bin",
                "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
                "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--bind", session.Root, "/work",
                "--chdir", "/work", "--setenv", "HOME", "/work", "--setenv", "LANG", "C.UTF-8",
                "--setenv", "PATH", "/usr/bin:/bin" }) args.Add(arg);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            var (usual, maximum) = call.Name switch
            {
                "sandbox_exec" => (30, 120),
                "sandbox_run_python" => (45, 120),
                "code_mode_execute" => (60, 180),
                _ => (30, 60)
            };
            var timeout = Math.Clamp(PlatformToolRuntime.IntArg(call, "timeout_seconds") ?? usual, 1, maximum);
            await using var bridge = call.Name == "code_mode_execute"
                ? await CodeModeBridge.OpenAsync(invocation, PlatformToolRuntime.RequiredTextArg(call, "script"),
                    TimeSpan.FromSeconds(timeout), deadline.Token)
                    .ConfigureAwait(false) : null;
            if (bridge is not null)
            {
                args.Add("--ro-bind"); args.Add(bridge.DirectoryPath); args.Add("/run/9to1");
            }

            // Bounds apply to descendants, including user scripts and shell pipelines.
            foreach (var arg in new[] { "/usr/bin/prlimit", "--as=2147483648", "--fsize=67108864",
                "--nofile=256", "--cpu=180", "--core=0", "--" }) args.Add(arg);
            if (call.Name == "sandbox_exec")
            {
                args.Add("/bin/bash"); args.Add("--noprofile"); args.Add("--norc");
                args.Add("-c"); args.Add(PlatformToolRuntime.RequiredTextArg(call, "command"));
            }
            else
            {
                args.Add("/usr/bin/python3"); args.Add("-I"); args.Add("-B"); args.Add("-c");
                args.Add(call.Name switch
                {
                    "code_mode_execute" => "import sys,runpy; sys.path.insert(0,'/run/9to1'); runpy.run_path('/run/9to1/task.py', run_name='__main__')",
                    "sandbox_session_start" => "print('Session ready')",
                    "sandbox_run_python" => PlatformToolRuntime.RequiredTextArg(call, "code"),
                    "sandbox_list_files" => "import pathlib; print('\\n'.join(str(p) for p in sorted(pathlib.Path('.').rglob('*')) if p.is_file()))",
                    "sandbox_read_file" => "import sys,pathlib; p=pathlib.Path(sys.argv[1]).resolve(); p.relative_to('/work'); print(p.read_text(),end='')",
                    "sandbox_write_file" => "import sys,pathlib; p=pathlib.Path(sys.argv[1]).resolve(); p.relative_to('/work'); p.parent.mkdir(parents=True,exist_ok=True); print(p.write_text(sys.argv[2]),'characters written')",
                    _ => throw new InvalidOperationException("Unknown sandbox operation.")
                });
                if (call.Name is "sandbox_read_file" or "sandbox_write_file")
                    args.Add(PlatformToolRuntime.RequiredTextArg(call, "relative_path"));
                if (call.Name == "sandbox_write_file") args.Add(PlatformToolRuntime.TextArg(call, "content"));
            }
            try { return await _runner.RunAsync(call.Name, info, timeout, invocation, deadline.Token).ConfigureAwait(false); }
            finally { await deadline.CancelAsync().ConfigureAwait(false); }
        }
        finally { session.Gate.Release(); }
    }

    public void Dispose()
    {
        foreach (var item in _sessions.Values.Where(item => item.IsValueCreated))
        {
            try { Directory.Delete(item.Value.Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _sessions.Clear();
    }
}
