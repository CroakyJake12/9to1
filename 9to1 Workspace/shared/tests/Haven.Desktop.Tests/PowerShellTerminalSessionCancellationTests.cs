using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Haven.Application;
using Haven.Infrastructure;

namespace Haven.Desktop.Tests;

/// <summary>Exercises the actual persistent shell protocol in a disposable directory.</summary>
public sealed class PowerShellTerminalSessionCancellationTests
{
    [Fact]
    public async Task Pre_cancelled_command_never_enters_the_shell_or_changes_its_generation()
    {
        await using var rig = CreateRig();
        using var cancellation = new CancellationTokenSource();
        var generation = rig.Session.Metadata.Generation;
        var running = 0;
        rig.Session.MetadataChanged += (_, value) => { if (value.State == TerminalSessionLifecycleState.Running) Interlocked.Increment(ref running); };
        cancellation.Cancel();
        var marker = Path.Combine(rig.Root, "pre-cancelled.txt");
        var command = rig.Own(rig.Session.ExecuteAsync(Guid.NewGuid(), WriteMarker(marker), cancellation.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Await(command));

        Assert.Equal(0, running);
        Assert.Equal(generation, rig.Session.Metadata.Generation);
        Assert.False(File.Exists(marker));
        await AssertUsableAsync(rig);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Cancellation_from_running_notification_is_joined_before_command_admission_reopens()
    {
        await using var rig = CreateRig();
        using var cancellation = new CancellationTokenSource();
        var generation = rig.Session.Metadata.Generation;
        var marker = Path.Combine(rig.Root, "cancelled-before-write.txt");
        var once = 0;
        rig.Session.MetadataChanged += (_, value) =>
        {
            if (value.State == TerminalSessionLifecycleState.Running && Interlocked.Exchange(ref once, 1) == 0)
                cancellation.Cancel();
        };
        var id = Guid.NewGuid();

        var result = await Await(rig.Own(rig.Session.ExecuteAsync(id, WriteMarker(marker), cancellation.Token)));

        Assert.Equal(id, result.CommandId);
        Assert.Equal(rig.Session.Metadata.SessionId, result.SessionId);
        Assert.True(result.Cancelled); Assert.True(result.ShellAlive); Assert.True(result.StateWasReset);
        Assert.Equal(generation + 1, rig.Session.Metadata.Generation);
        Assert.Equal(TerminalSessionLifecycleState.Ready, rig.Session.Metadata.State);
        await AssertUsableAsync(rig);
        // The following command must not flush an earlier unexecuted cancelled frame.
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Running_cancellation_joins_the_original_process_and_delayed_interrupt_cannot_kill_its_replacement()
    {
        await using var rig = CreateRig();
        using var cancellation = new CancellationTokenSource();
        var generation = rig.Session.Metadata.Generation;
        var marker = Path.Combine(rig.Root, "cancelled-running.txt");
        var started = Signal(); var interrupting = Signal(); var release = Signal();
        var currentId = Guid.NewGuid(); var nextId = Guid.NewGuid();
        rig.Session.OutputReceived += (_, output) =>
        {
            if (output.CommandId == currentId && output.Text == "original-command-started") started.TrySetResult();
        };
        var held = 0;
        rig.Session.MetadataChanged += (_, value) =>
        {
            if (value.State != TerminalSessionLifecycleState.Interrupting || Interlocked.Exchange(ref held, 1) != 0) return;
            interrupting.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        };
        var current = rig.Own(rig.Session.ExecuteAsync(currentId,
            "Write-Output 'original-command-started'; Start-Sleep -Seconds 30; " + WriteMarker(marker), cancellation.Token));
        Task? delayedInterrupt = null;
        Task<TerminalSessionCommandResult>? next = null;
        try
        {
            await Await(started.Task);
            cancellation.Cancel();
            await Await(interrupting.Task);
            delayedInterrupt = rig.Own(rig.Session.InterruptAsync(CancellationToken.None));
            next = rig.Own(rig.Session.ExecuteAsync(nextId, "Write-Output 'replacement-command-ran'", CancellationToken.None));
            Assert.False(current.IsCompleted); Assert.False(delayedInterrupt.IsCompleted); Assert.False(next.IsCompleted);
        }
        finally { release.TrySetResult(); }

        var stopped = await Await(current);
        await Await(delayedInterrupt!);
        var following = await Await(next!);
        Assert.True(stopped.Cancelled); Assert.True(stopped.StateWasReset); Assert.True(stopped.ShellAlive);
        Assert.Equal(currentId, stopped.CommandId);
        Assert.Equal(nextId, following.CommandId);
        Assert.False(following.Cancelled); Assert.Equal(0, following.ExitCode); Assert.True(following.ShellAlive);
        Assert.Equal(generation + 1, rig.Session.Metadata.Generation);
        Assert.Contains(rig.Output, output => output.CommandId == nextId && output.Text == "replacement-command-ran");
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Claimed_interruption_cannot_be_replaced_by_a_done_frame_from_the_original_shell()
    {
        await using var rig = CreateRig();
        using var cancellation = new CancellationTokenSource();
        var started = Signal(); var doneFrame = Signal(); var interrupting = Signal(); var release = Signal();
        var id = Guid.NewGuid();
        var releaseBody = Path.Combine(rig.Root, "release-original-body.txt");
        var process = Assert.IsType<Process>(typeof(PowerShellTerminalSession)
            .GetField("_process", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Session));
        // Subscribe after the provider: this receipt observes the genuine process frame
        // after the production handler has had its chance to settle the exact command.
        DataReceivedEventHandler observeDone = (_, output) =>
        {
            if (output.Data?.StartsWith("__HAVEN_DONE__|" + id.ToString("N") + "|", StringComparison.Ordinal) == true)
                doneFrame.TrySetResult();
        };
        process.OutputDataReceived += observeDone;
        rig.Session.OutputReceived += (_, output) =>
        {
            if (output.CommandId != id) return;
            if (output.Text == "done-race-started") started.TrySetResult();
        };
        var held = 0;
        rig.Session.MetadataChanged += (_, value) =>
        {
            if (value.State != TerminalSessionLifecycleState.Interrupting || Interlocked.Exchange(ref held, 1) != 0) return;
            interrupting.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        };
        var operation = rig.Own(rig.Session.ExecuteAsync(id,
            "Write-Output 'done-race-started'; while (-not [System.IO.File]::Exists('" +
            releaseBody.Replace("'", "''", StringComparison.Ordinal) +
            "')) { Start-Sleep -Milliseconds 10 }; Write-Output 'done-race-body-finished'", cancellation.Token));
        try
        {
            await Await(started.Task); cancellation.Cancel();
            await Await(interrupting.Task);
            // The body cannot finish before interruption claims it. Physical interruption
            // stays held while this disposable marker lets the real shell produce DONE.
            File.WriteAllText(releaseBody, "continue the owned command");
            await Await(doneFrame.Task);
            Assert.Equal(TerminalSessionLifecycleState.Interrupting, rig.Session.Metadata.State);
            Assert.False(operation.IsCompleted);
        }
        finally { process.OutputDataReceived -= observeDone; release.TrySetResult(); }

        var result = await Await(operation);
        Assert.True(result.Cancelled); Assert.True(result.StateWasReset); Assert.True(result.ShellAlive);
        await AssertUsableAsync(rig);
    }

    [Fact]
    public async Task Throwing_interrupt_observer_is_preserved_after_the_captured_process_is_drained()
    {
        await using var rig = CreateRig();
        using var cancellation = new CancellationTokenSource();
        var started = Signal(); var id = Guid.NewGuid();
        var generation = rig.Session.Metadata.Generation;
        var marker = Path.Combine(rig.Root, "observer-failure.txt");
        var failure = new IOException("Controlled Interrupting observer failure.");
        rig.Session.OutputReceived += (_, output) =>
        {
            if (output.CommandId == id && output.Text == "observer-command-started") started.TrySetResult();
        };
        rig.Session.MetadataChanged += (_, value) =>
        {
            if (value.State == TerminalSessionLifecycleState.Interrupting) throw failure;
        };
        var operation = rig.Own(rig.Session.ExecuteAsync(id,
            "Write-Output 'observer-command-started'; Start-Sleep -Seconds 30; " + WriteMarker(marker), cancellation.Token));
        await Await(started.Task); cancellation.Cancel();

        var observed = await Record.ExceptionAsync(() => Await(operation));

        Assert.Same(failure, observed);
        Assert.Equal(generation + 1, rig.Session.Metadata.Generation);
        Assert.Equal(TerminalSessionLifecycleState.Ready, rig.Session.Metadata.State);
        await AssertUsableAsync(rig);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Genuine_process_exit_is_not_reclassified_as_cancellation()
    {
        await using var rig = CreateRig();
        var id = Guid.NewGuid();

        var result = await Await(rig.Own(rig.Session.ExecuteAsync(id, "exit 23", CancellationToken.None)));

        Assert.Equal(id, result.CommandId); Assert.False(result.Cancelled);
        Assert.Equal(23, result.ExitCode); Assert.False(result.ShellAlive);
        Assert.Equal(TerminalSessionLifecycleState.Ended, rig.Session.Metadata.State);
    }

    private static async Task AssertUsableAsync(ShellRig rig)
    {
        var id = Guid.NewGuid();
        var result = await Await(rig.Own(rig.Session.ExecuteAsync(id, "Write-Output 'shell-usability-confirmed'", CancellationToken.None)));
        Assert.Equal(id, result.CommandId); Assert.Equal(0, result.ExitCode);
        Assert.False(result.Cancelled); Assert.True(result.ShellAlive);
        Assert.Contains(rig.Output, output => output.CommandId == id && output.Text == "shell-usability-confirmed");
    }

    private static string WriteMarker(string path) => "[System.IO.File]::WriteAllText('" + path.Replace("'", "''", StringComparison.Ordinal) + "', 'unexpected execution')";
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Await(Task original) => original.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    private static Task<T> Await<T>(Task<T> original) => original.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private static ShellRig CreateRig()
    {
        var executable = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
        var available = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, executable)));
        Assert.SkipWhen(!available, "Requires the actual installed " + executable + " runtime; controlled provider tests do not qualify shell cancellation.");
        return new ShellRig();
    }

    private sealed class ShellRig : IAsyncDisposable
    {
        private readonly ConcurrentBag<Task> _originals = new();
        public ShellRig()
        {
            Root = Path.Combine(Path.GetTempPath(), "haven-terminal-cancellation", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            try { Session = new PowerShellTerminalSession(Root, "Owned cancellation regression"); }
            catch { Directory.Delete(Root, true); throw; }
            Session.OutputReceived += (_, value) => Output.Enqueue(value);
        }
        public string Root { get; }
        public PowerShellTerminalSession Session { get; }
        public ConcurrentQueue<TerminalSessionOutput> Output { get; } = new();
        public Task Own(Task original) { _originals.Add(original); return original; }
        public Task<T> Own<T>(Task<T> original) { _originals.Add(original); return original; }
        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            try { await Session.DisposeAsync(); } catch (Exception error) { failures.Add(error); }
            foreach (var original in _originals)
                try { await original.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch when (original.IsCompleted) { _ = original.Exception; }
                catch (Exception error) { failures.Add(error); }
            if (failures.Count != 0 || _originals.Any(original => !original.IsCompleted))
                throw new AggregateException("The owned shell did not drain; its disposable directory was retained at " + Root, failures);
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
}
