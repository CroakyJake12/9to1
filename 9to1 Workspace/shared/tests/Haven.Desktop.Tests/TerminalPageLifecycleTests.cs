using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Terminal;

namespace Haven.Desktop.Tests;

/// <summary>Exercises the native page over controlled asynchronous shell providers. No shell is launched.</summary>
public sealed class TerminalPageLifecycleTests
{
    [AvaloniaTheory]
    [InlineData("directory")]
    [InlineData("generation")]
    [InlineData("session")]
    [InlineData("environment")]
    [InlineData("profile")]
    [InlineData("shell")]
    [InlineData("privileges")]
    [InlineData("ended")]
    public async Task One_shot_approval_rejects_changed_target_and_preserves_command(string change)
    {
        using var rig = new Rig(PermissionMode.Ask);
        var session = rig.Factory.Current;
        const string command = "echo reviewed-command";
        await Submit(rig.Page, command);
        var review = Field<TextBlock>(rig.Page, "_approvalText").Text!;
        Assert.Contains(session.Metadata.SessionId.ToString("N"), review);
        Assert.Contains(session.Metadata.CurrentWorkingDirectory!, review);
        Assert.Contains("Not executed", review);

        session.Metadata = change switch
        {
            "directory" => session.Metadata with { CurrentWorkingDirectory = Path.Combine(rig.Paths.DataDirectory, "different-target") },
            "generation" => session.Metadata with { Generation = session.Metadata.Generation + 1 },
            "session" => session.Metadata with { SessionId = Guid.NewGuid() },
            "environment" => session.Metadata with { EnvironmentId = new TerminalEnvironmentId("other-computer") },
            "profile" => session.Metadata with { ShellProfileId = "other-profile" },
            "shell" => session.Metadata with { ShellRuntime = "other-shell" },
            "privileges" => session.Metadata with { IsElevated = true },
            "ended" => session.Metadata with { State = TerminalSessionLifecycleState.Ended },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };

        await Invoke(rig.Page, "ApproveAsync");

        Assert.Empty(session.Commands);
        Assert.False(Field<Border>(rig.Page, "_approval").IsVisible);
        Assert.Equal(command, Field<TextBox>(rig.Page, "_input").Text);
        Assert.Contains("not executed", Status(rig.Page));
        await Invoke(rig.Page, "ApproveAsync");
        Assert.Empty(session.Commands);
    }

    [AvaloniaFact]
    public async Task Approval_runs_exact_command_once_and_new_session_cannot_retarget_review()
    {
        using var rig = new Rig(PermissionMode.Ask);
        var original = rig.Factory.Current;
        await Submit(rig.Page, "echo exact-command");

        rig.Page.NewSession();
        Assert.Single(rig.Factory.Sessions);
        Assert.False(original.Disposed);
        Assert.True(Field<Border>(rig.Page, "_approval").IsVisible);

        await Invoke(rig.Page, "ApproveAsync");
        await Invoke(rig.Page, "ApproveAsync");

        Assert.Equal("echo exact-command", Assert.Single(original.Commands));
        Assert.Contains("Succeeded", Status(rig.Page));
        Assert.False(rig.Page.IsRunning);
    }

    [AvaloniaFact]
    public async Task New_session_waits_for_the_actual_command_to_settle_after_stop()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var original = rig.Factory.Current;
        original.HoldExecution = true;
        var execution = Submit(rig.Page, "held-command");
        Assert.False(execution.IsCompleted);
        Assert.True(rig.Page.IsRunning);

        rig.Page.NewSession();
        Assert.Single(rig.Factory.Sessions);
        Assert.False(original.Disposed);
        Assert.True(rig.Page.IsRunning);

        rig.Page.CancelRunningCommand();
        Assert.True(original.LastToken.IsCancellationRequested);
        rig.Page.NewSession();
        Assert.Single(rig.Factory.Sessions);
        Assert.True(rig.Page.IsRunning);

        original.Complete(cancelled: true, reset: false);
        await execution;
        Assert.False(rig.Page.IsRunning);
        rig.Page.NewSession();

        Assert.Equal(2, rig.Factory.Sessions.Count);
        Assert.True(original.Disposed);
        Assert.Equal(rig.Factory.Current.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        Assert.StartsWith("Ready", Status(rig.Page));
        Assert.DoesNotContain("held-command", Transcript(rig.Page));
    }

    [AvaloniaFact]
    public async Task Queued_old_session_output_and_metadata_cannot_corrupt_new_session()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var original = rig.Factory.Current;
        original.EmitOutput("late-old-session-output");
        original.EmitMetadata(original.Metadata with { State = TerminalSessionLifecycleState.Ended, Revision = 2 });

        rig.Page.NewSession();
        await DrainUi();

        Assert.Equal(2, rig.Factory.Sessions.Count);
        Assert.DoesNotContain("late-old-session-output", Transcript(rig.Page));
        Assert.StartsWith("Ready", Status(rig.Page));
        Assert.Equal(rig.Factory.Current.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
    }

    [AvaloniaFact]
    public async Task Obsolete_metadata_event_cannot_replace_current_session_state()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var current = rig.Factory.Current;
        current.EmitMetadata(current.Metadata with { State = TerminalSessionLifecycleState.Ended, Revision = 2 });
        current.Metadata = current.Metadata with { State = TerminalSessionLifecycleState.Ready, Revision = 3 };
        await DrainUi();

        Assert.StartsWith("Ready", Status(rig.Page));
    }

    [AvaloniaFact]
    public async Task Disposal_cancels_owned_command_and_late_completion_does_not_publish()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var original = rig.Factory.Current;
        original.HoldExecution = true;
        var execution = Submit(rig.Page, "held-disposal-command");
        var transcript = Transcript(rig.Page);
        var status = Status(rig.Page);

        rig.Page.Dispose();
        Assert.True(original.LastToken.IsCancellationRequested);
        Assert.True(original.Disposed);
        original.Complete();
        await execution;
        await DrainUi();

        Assert.Equal(transcript, Transcript(rig.Page));
        Assert.Equal(status, Status(rig.Page));
        rig.Page.NewSession();
        Assert.Single(rig.Factory.Sessions);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_command_or_session_result_cannot_report_success(bool anotherSession)
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var session = rig.Factory.Current;
        session.HoldExecution = true;
        var execution = Submit(rig.Page, "actual-command");
        session.Complete(resultSession: anotherSession ? Guid.NewGuid() : null,
            resultCommand: anotherSession ? null : Guid.NewGuid());
        await execution;

        Assert.Contains("Outcome unavailable", Status(rig.Page));
        Assert.Contains("could not be verified", Transcript(rig.Page));
        Assert.False(rig.Page.IsRunning);
    }

    [AvaloniaFact]
    public async Task Interrupt_without_provider_reset_does_not_claim_shell_restart()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var session = rig.Factory.Current;
        session.HoldExecution = true;
        var execution = Submit(rig.Page, "cancel-without-reset");
        session.Complete(cancelled: true, reset: false);
        await execution;

        Assert.Contains("Interrupted", Status(rig.Page));
        Assert.DoesNotContain("restarted", Status(rig.Page));
        Assert.Contains("shell remains available", Transcript(rig.Page));
    }

    [AvaloniaFact]
    public async Task Failed_new_session_preserves_previous_shell_and_transcript()
    {
        using var rig = new Rig(PermissionMode.FullAccess);
        var original = rig.Factory.Current;
        await Submit(rig.Page, "echo retained-history");
        rig.Factory.FailNextStart = true;

        rig.Page.NewSession();

        Assert.Single(rig.Factory.Sessions);
        Assert.False(original.Disposed);
        Assert.Contains("retained-history", Transcript(rig.Page));
        Assert.Contains("New session unavailable", Status(rig.Page));
        await Submit(rig.Page, "echo still-usable");
        Assert.Equal(2, original.Commands.Count);
        Assert.Contains("Succeeded", Status(rig.Page));
    }

    private static Task Submit(TerminalPage page, string command)
    {
        Field<TextBox>(page, "_input").Text = command;
        return Invoke(page, "SubmitAsync");
    }

    private static Task Invoke(TerminalPage page, string method) =>
        (Task)typeof(TerminalPage).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, null)!;
    private static T Field<T>(TerminalPage page, string name) =>
        (T)typeof(TerminalPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
    private static string Status(TerminalPage page) => Field<TextBlock>(page, "_status").Text ?? "";
    private static string Transcript(TerminalPage page) => string.Join("\n",
        Field<StackPanel>(page, "_lines").Children.OfType<SelectableTextBlock>().Select(line => line.Text));
    private static async Task DrainUi() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    private sealed class Rig : IDisposable
    {
        public Rig(PermissionMode permission)
        {
            Paths = new();
            var preferences = new UserPreferencesService(Paths);
            preferences.SetToolPermissions(PermissionMode.Ask, permission, PermissionMode.Ask, PermissionMode.Ask);
            Factory = new();
            Page = new(Factory, preferences, new TerminalCommandActivityHub(), Paths.DataDirectory);
        }
        public Paths Paths { get; }
        public SessionFactory Factory { get; }
        public TerminalPage Page { get; }
        public void Dispose() { Page.Dispose(); Paths.Dispose(); }
    }

    private sealed class SessionFactory : ITerminalSessionFactory
    {
        public List<Session> Sessions { get; } = [];
        public Session Current => Sessions[^1];
        public bool FailNextStart { get; set; }
        public ITerminalSession Create(string initialDirectory, string? displayName = null)
        {
            if (FailNextStart) { FailNextStart = false; throw new IOException("Controlled provider startup failure."); }
            var session = new Session(initialDirectory); Sessions.Add(session); return session;
        }
    }

    private sealed class Session : ITerminalSession
    {
        private TaskCompletionSource<TerminalSessionCommandResult>? _completion;
        private Guid _commandId;
        public Session(string directory) => Metadata = new(Guid.NewGuid(), "controlled-shell", "Terminal", directory,
            directory, TerminalSessionLifecycleState.Ready, DateTimeOffset.UtcNow, 1, false)
        { EnvironmentId = new TerminalEnvironmentId("test-local"), ShellProfileId = "test-shell", Revision = 1 };
        public TerminalSessionMetadata Metadata { get; set; }
        public int? ProcessId => 123;
        public bool Disposed { get; private set; }
        public bool HoldExecution { get; set; }
        public CancellationToken LastToken { get; private set; }
        public List<string> Commands { get; } = [];
        public event EventHandler<TerminalSessionOutput>? OutputReceived;
        public event EventHandler<TerminalSessionMetadata>? MetadataChanged;
        public Task<TerminalSessionCommandResult> ExecuteAsync(Guid commandId, string command, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            Commands.Add(command); LastToken = token; _commandId = commandId;
            if (!HoldExecution) return Task.FromResult(Result(commandId, Metadata.SessionId, false, false));
            _completion = new(TaskCreationOptions.RunContinuationsAsynchronously); return _completion.Task;
        }
        public void Complete(bool cancelled = false, bool reset = false, Guid? resultSession = null, Guid? resultCommand = null) =>
            _completion!.SetResult(Result(resultCommand ?? _commandId, resultSession ?? Metadata.SessionId, cancelled, reset));
        private TerminalSessionCommandResult Result(Guid command, Guid session, bool cancelled, bool reset) =>
            new(session, command, cancelled ? null : 0, cancelled, TimeSpan.FromMilliseconds(5), Metadata.CurrentWorkingDirectory, !Disposed, reset);
        public Task InterruptAsync(CancellationToken token) => Task.CompletedTask;
        public Task SetWorkingDirectoryAsync(string path, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Metadata = Metadata with { CurrentWorkingDirectory = path }; return Task.CompletedTask; }
        public void EmitOutput(string text) => OutputReceived?.Invoke(this,
            new(Metadata.SessionId, null, TerminalOutputStream.StandardOutput, text, DateTimeOffset.UtcNow));
        public void EmitMetadata(TerminalSessionMetadata metadata) { Metadata = metadata; MetadataChanged?.Invoke(this, metadata); }
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class Paths : IAppPaths, IDisposable
    {
        public Paths() { DataDirectory = Path.Combine(Path.GetTempPath(), "haven-terminal-lifecycle", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(DataDirectory); }
        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
        public void Dispose() => Directory.Delete(DataDirectory, true);
    }
}
