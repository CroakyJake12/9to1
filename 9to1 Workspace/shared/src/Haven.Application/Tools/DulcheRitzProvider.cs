using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Device command owner. A session belongs to a single live conversation
/// branch and cannot be looked up from another branch's tool call.</summary>
public sealed class DulcheRitzProvider(ToolOutputArchive archive) : IPlatformToolProvider, IDisposable
{
    private readonly DulcheCommandRunner _runner = new(archive);
    private readonly ConcurrentDictionary<(string Scope, string Name), string> _directories = new();
    private readonly ConcurrentDictionary<(string Scope, string Id), Job> _jobs = new();
    private readonly object _jobGate = new();
    private bool _disposed;
    private sealed class Job(string session)
    {
        public readonly string Session = session;
        public readonly CancellationTokenSource Stop = new();
        public volatile string Tail = "";
        public Task<WorkspaceToolResult>? Completion;
        public Task? Closing;
        public string State => Completion switch
        {
            { IsCompletedSuccessfully: true } done => done.Result.Activity.WasStopped ? "stopped" :
                done.Result.Activity.Succeeded ? "completed" : "failed",
            { IsCanceled: true } => "stopped",
            { IsFaulted: true } => "failed",
            _ => "running"
        };
    }

    public string Domain => "dulche-ritz";

    public IReadOnlyList<PlatformToolDescriptor> Tools { get; } =
    [
        new(PlatformToolRuntime.Def("ritz_session_start",
            "Start or reuse a persistent Dulche_Ritz device execution session with a fixed working directory.",
            new()
            {
                ["session_id"] = PlatformToolRuntime.Str("Optional session ID (defaults to 'default')."),
                ["working_directory"] = PlatformToolRuntime.Str("Optional initial working directory on the device.")
            }), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("ritz_exec",
            "Execute a native shell, terminal, build, test, or OS command directly on the user's device inside a Ritz session.",
            new()
            {
                ["command"] = PlatformToolRuntime.Str("Command line to execute on the device."),
                ["session_id"] = PlatformToolRuntime.Str("Optional Ritz session ID (defaults to 'default')."),
                ["working_directory"] = PlatformToolRuntime.Str("Optional working directory override."),
                ["timeout_seconds"] = PlatformToolRuntime.Int("Optional timeout in seconds (default 60, max 300).")
            }, "command"), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("ritz_start_background",
            "Start an approved background command with output capture for up to five minutes. Stop it by its returned ID.",
            new()
            {
                ["command"] = PlatformToolRuntime.Str("Command to run in the background."),
                ["session_id"] = PlatformToolRuntime.Str("Optional Ritz session ID."),
                ["working_directory"] = PlatformToolRuntime.Str("Optional working directory.")
            }, "command"), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("ritz_process_status",
            "List or inspect background processes managed by Dulche_Ritz.",
            new() { ["process_id"] = PlatformToolRuntime.Str("Optional specific background process ID.") }), IsMutating: false),
        new(PlatformToolRuntime.Def("ritz_process_output",
            "Read streaming stdout/stderr output from a Dulche_Ritz background process.",
            new()
            {
                ["process_id"] = PlatformToolRuntime.Str("Background process ID."),
                ["tail_chars"] = PlatformToolRuntime.Int("Optional tail size in characters (up to 4096).")
            }, "process_id"), IsMutating: false),
        new(PlatformToolRuntime.Def("ritz_process_stop",
            "Terminate a running Dulche_Ritz background process.",
            new() { ["process_id"] = PlatformToolRuntime.Str("Background process ID to stop.") }, "process_id"), IsMutating: true, RestrictedModelCapability.RunCommands),
        new(PlatformToolRuntime.Def("ritz_system_info",
            "Inspect device OS, architecture and CPU count.",
            new()), IsMutating: false),
        new(PlatformToolRuntime.Def("ritz_session_stop",
            "Close a persistent Dulche_Ritz session.",
            new() { ["session_id"] = PlatformToolRuntime.Str("Ritz session ID to close.") }, "session_id"), IsMutating: true)
    ];

    public async Task<WorkspaceToolResult> ExecuteAsync(OllamaToolCall call, PlatformToolInvocation invocation, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        if (token.IsCancellationRequested) return PlatformToolRuntime.StoppedBeforeStart(call.Name, start);
        var session = PlatformToolRuntime.TextArg(call, "session_id", "default");
        if (session.Length is 0 or > 64 || session.Any(char.IsControl))
            throw new ArgumentException("Use a short, nonempty session name.");
        var scope = invocation.Scope;
        var key = (scope, session);
        WorkspaceToolResult Ok(string detail, string output) => PlatformToolRuntime.Ok(call.Name, detail, output, start);
        switch (call.Name)
        {
            case "ritz_system_info":
                return Ok("Device information", JsonSerializer.Serialize(new
                {
                    os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.OSArchitecture.ToString(),
                    processors = Environment.ProcessorCount
                }));
            case "ritz_process_status":
                var filter = PlatformToolRuntime.TextArg(call, "process_id");
                return Ok("Session processes", JsonSerializer.Serialize(_jobs
                    .Where(kv => kv.Key.Scope == scope && (filter.Length == 0 || kv.Key.Id == filter))
                    .Select(kv => new { id = kv.Key.Id, session = kv.Value.Session, state = kv.Value.State })));
            case "ritz_process_output" or "ritz_process_stop":
                var id = PlatformToolRuntime.RequiredTextArg(call, "process_id");
                if (!_jobs.TryGetValue((scope, id), out var job) || job.Completion is not { } completion)
                    throw new InvalidOperationException("No such process on this branch.");
                if (call.Name == "ritz_process_stop")
                {
                    await StopAsync((scope, id), job).ConfigureAwait(false);
                    return Ok("Process closed", id);
                }
                if (completion.IsCompleted) return await completion.ConfigureAwait(false);
                var tail = job.Tail;
                var length = Math.Clamp(PlatformToolRuntime.IntArg(call, "tail_chars") ?? 4096, 1, 4096);
                return Ok("Process running", tail.Length <= length ? tail : tail[^length..]);
            case "ritz_session_stop":
                foreach (var item in _jobs.Where(kv => kv.Key.Scope == scope && kv.Value.Session == session))
                    await StopAsync(item.Key, item.Value).ConfigureAwait(false);
                _directories.TryRemove(key, out _);
                return Ok("Session closed", session);
            case "ritz_session_start" or "ritz_exec" or "ritz_start_background":
                break;
            default: throw new InvalidOperationException("Unknown Ritz action.");
        }
        var directory = PlatformToolRuntime.TextArg(call, "working_directory");
        if (string.IsNullOrWhiteSpace(directory))
            directory = _directories.GetValueOrDefault(key) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("Choose an existing absolute working directory.");
        if (call.Name == "ritz_session_start")
        {
            _directories[key] = directory;
            return Ok("Session ready", SensitiveTextRedactor.Redact(directory));
        }
        var command = PlatformToolRuntime.RequiredTextArg(call, "command");
        if (command.Length > 960 || command.Any(c => char.IsControl(c) && c != '\n'))
            throw new ArgumentException("Use a command of up to 960 visible characters.");
        var info = DulcheCommandRunner.StartInfo("/bin/bash", directory);
        foreach (var arg in new[] { "--noprofile", "--norc", "-c", command }) info.ArgumentList.Add(arg);
        var timeout = Math.Clamp(PlatformToolRuntime.IntArg(call, "timeout_seconds") ?? 60, 1, 300);
        if (call.Name == "ritz_exec")
            return await _runner.RunAsync(call.Name, info, timeout, invocation, token).ConfigureAwait(false);

        var jobId = Guid.NewGuid().ToString("N");
        Job background;
        PlatformToolInvocation scoped;
        lock (_jobGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_jobs.Count >= 8) throw new InvalidOperationException("Close a managed process before starting another.");
            if (token.IsCancellationRequested) return PlatformToolRuntime.StoppedBeforeStart(call.Name, start);
            background = new Job(session);
            scoped = new PlatformToolInvocation(invocation.ConversationId, invocation.BranchId, [],
                invocation.Nested, line => background.Tail = line, invocation.TurnLifetime, invocation.Commands, invocation.Deadline);
            background.Completion = StartBackgroundAsync();
            invocation.Commands?.Track(background.Completion);
            _jobs[(scope, jobId)] = background;
        }
        if (background.Completion.IsCompleted)
        {
            // A command that ended before acknowledgement returned no process
            // handle. Release its slot here instead of leaving an unreachable job.
            try { return await background.Completion.ConfigureAwait(false); }
            finally { await StopAsync((scope, jobId), background).ConfigureAwait(false); }
        }
        return Ok("Background command started", jobId);

        async Task<WorkspaceToolResult> StartBackgroundAsync()
        {
            // A per-call permit is disposed once the start is acknowledged.
            // Stop on the still-running original turn must continue to reach the child.
            using var lease = CancellationTokenSource.CreateLinkedTokenSource(
                token, background.Stop.Token, invocation.TurnLifetime, invocation.Commands?.Lifetime ?? default);
            try { return await _runner.RunAsync(call.Name, info, 300, scoped, lease.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (lease.IsCancellationRequested)
            {
                return new(new ToolActivity(Guid.NewGuid(), "Background command", "Stopped", false,
                    Stopwatch.GetElapsedTime(start), DateTimeOffset.UtcNow) { WasStopped = true }, "Command stopped.");
            }
            catch (Exception ex) { return PlatformToolRuntime.Fail(call.Name, "Command failed", SensitiveTextRedactor.Redact(ex.Message), start); }
        }
    }

    private Task StopAsync((string Scope, string Id) key, Job job)
    {
        lock (_jobGate)
            return job.Closing ??= CloseAsync(key, job);
    }

    private async Task CloseAsync((string Scope, string Id) key, Job job)
    {
        try
        {
            var settled = Task.WhenAll(job.Stop.CancelAsync(), job.Completion ?? Task.CompletedTask);
            try { await settled.ConfigureAwait(false); }
            catch (Exception) when (settled.IsFaulted) { throw settled.Exception!; }
        }
        finally
        {
            lock (_jobGate)
            {
                if (_jobs.TryGetValue(key, out var actual) && ReferenceEquals(actual, job)) _jobs.TryRemove(key, out _);
                job.Stop.Dispose();
            }
        }
    }

    public void Dispose()
    {
        Task[] pending;
        lock (_jobGate)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _jobs.ToArray().Select(item => StopAsync(item.Key, item.Value)).ToArray();
        }
        Task.WhenAll(pending).GetAwaiter().GetResult();
    }
}
