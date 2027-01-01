using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Terminal;

namespace Haven.Desktop.Tests;

/// <summary>
/// The interactive desktop reviews a shell launch, not individual command submissions.
/// Use the production 9UI page and a revocable local provider. No OS shell is launched.
/// Command-scoped approvals belong to the standalone Terminal app's session tests.
/// </summary>
public sealed class TerminalPageLifecycleTests
{
    [AvaloniaTheory]
    [InlineData("environment")]
    [InlineData("profile")]
    [InlineData("privileges")]
    [InlineData("mode")]
    [InlineData("remote")]
    public async Task One_shot_approval_rejects_a_different_shell_and_retires_the_result(string change)
    {
        await using var rig = new Rig(PermissionMode.Ask);
        rig.Access.Change = change;
        rig.Page.NewSession();
        await rig.Settle();
        Assert.Empty(rig.Access.Sessions);
        Assert.Contains(rig.Text, t => t.Contains(rig.Paths.DataDirectory) && t.Contains("Test shell"));
        var approve = rig.Button("Open this shell");
        await rig.Click(approve);
        var rejected = Assert.Single(rig.Access.Sessions);
        Assert.True(rejected.Disposed);
        Assert.Empty(rejected.Input);
        Assert.False(rig.Page.IsRunning);
        Assert.Equal(Guid.Empty, rig.Page.SessionMetadata.SessionId);
        Assert.Contains("Local shell access was not authorised.", rig.Text);
        await rig.Click(approve);
        Assert.Single(rig.Access.Sessions);
    }

    [AvaloniaTheory]
    [InlineData("direct")]
    [InlineData("permission")]
    [InlineData("revocation")]
    public async Task Withdrawal_before_approval_prevents_a_stale_button_from_opening_a_shell(string change)
    {
        await using var rig = new Rig(PermissionMode.Ask);
        rig.Page.NewSession();
        await rig.Settle();
        var approve = rig.Button("Open this shell");
        switch (change)
        {
            case "direct": rig.Access.HasDirectUserControl = false; break;
            case "permission": rig.SetPermission(PermissionMode.FullAccess); break;
            case "revocation": rig.Access.Revoke(); break;
        }
        await rig.Click(approve);
        Assert.Empty(rig.Access.Sessions);
        Assert.False(rig.Page.IsRunning);
    }

    [AvaloniaFact]
    public async Task Review_stays_on_original_profile_and_can_run_only_once()
    {
        await using var rig = new Rig(PermissionMode.Ask);
        rig.Page.NewSession();
        await rig.Settle();
        rig.Access.PreferredProfileId = "second";
        rig.Page.NewSession();
        Assert.Empty(rig.Access.Sessions);
        var approve = rig.Button("Open this shell");
        await rig.Click(approve);
        await rig.Click(approve);
        var session = Assert.Single(rig.Access.Sessions);
        Assert.Equal("first", session.Metadata.ShellProfileId);
        Assert.Equal(rig.Paths.DataDirectory, session.Metadata.InitialWorkingDirectory);
        Assert.Equal(session.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        Assert.True(rig.Page.IsRunning);
    }

    [AvaloniaFact]
    public async Task A_cancelled_open_must_settle_before_another_session_can_start()
    {
        await using var rig = new Rig();
        var pending = rig.Access.Hold();
        rig.Page.NewSession();
        await rig.Settle();
        await rig.Click(rig.Button("Cancel"));
        Assert.True(rig.Access.LastToken.IsCancellationRequested);
        rig.Page.NewSession();
        Assert.Single(rig.Access.Sessions);
        pending.SetResult();
        await rig.Settle();
        Assert.True(rig.Access.Sessions[0].Disposed);
        Assert.False(rig.Page.IsRunning);
        rig.Page.NewSession();
        await rig.Settle();
        Assert.Equal(2, rig.Access.Sessions.Count);
        Assert.Equal(rig.Access.Sessions[1].Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
    }

    [AvaloniaFact]
    public async Task Queued_old_session_output_and_metadata_cannot_corrupt_the_active_session()
    {
        await using var rig = new Rig();
        var first = await rig.Start();
        first.Output("late old output");
        first.End();
        var second = await rig.Start();
        Assert.True(rig.Page.IsRunning);
        Assert.Equal(second.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        var screen = Assert.Single(rig.Page.GetVisualDescendants().OfType<TerminalViewport>(),
            pane => pane.IsEffectivelyVisible).Screen!;
        screen.Snapshot();
        Assert.DoesNotContain((uint)'l', screen.Frame.Where((_, i) => i % 9 == 0));
        Assert.False(second.Disposed);
    }

    [AvaloniaFact]
    public async Task Obsolete_metadata_event_cannot_replace_current_session_state()
    {
        await using var rig = new Rig();
        var session = await rig.Start();
        session.End();
        session.Metadata = session.Metadata with { State = TerminalSessionLifecycleState.Ready, Revision = 3 };
        await rig.Settle();
        Assert.True(rig.Page.IsRunning);
        Assert.Equal(3, rig.Page.SessionMetadata.Revision);
    }

    [AvaloniaFact]
    public async Task Disposal_cancels_owned_open_and_retires_a_late_result()
    {
        await using var rig = new Rig();
        var held = rig.Access.Hold();
        rig.Page.NewSession();
        var session = Assert.Single(rig.Access.Sessions);
        var retirement = rig.Page.DisposeAsync().AsTask();
        Assert.True(rig.Access.LastToken.IsCancellationRequested);
        Assert.False(retirement.IsCompleted);
        held.SetResult();
        await retirement.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(session.Disposed);
        Assert.False(rig.Page.IsRunning);
        rig.Page.NewSession();
        Assert.Single(rig.Access.Sessions);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_a_live_session_only_ends_the_exact_reviewed_session(bool switchTab)
    {
        await using var rig = new Rig();
        var first = await rig.Start();
        var second = await rig.Start();
        await rig.Click(rig.Button("Close session"));
        var confirm = rig.Button("End session");
        if (switchTab) await rig.Click(rig.Button(first.Metadata.DisplayName));
        await rig.Click(confirm);
        Assert.False(first.Disposed);
        Assert.Equal(!switchTab, second.Disposed);
        Assert.Equal(first.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        Assert.True(rig.Page.IsRunning);
    }

    [AvaloniaFact]
    public async Task Interrupt_routes_control_c_to_the_active_session_without_claiming_a_restart()
    {
        await using var rig = new Rig();
        var first = await rig.Start();
        var active = await rig.Start();
        await rig.Click(rig.Button("Interrupt"));
        await active.Received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 3 }, active.Input);
        Assert.Empty(first.Input);
        Assert.True(rig.Page.IsRunning);
        Assert.Equal(active.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        Assert.DoesNotContain(rig.Text, t => t.Contains("restarted", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task Failed_new_session_preserves_the_previous_shell_and_its_scrollback()
    {
        await using var rig = new Rig();
        var first = await rig.Start();
        first.Output(string.Concat(Enumerable.Repeat("retained-history\r\n", 160)));
        await rig.Settle();
        rig.Access.FailNextStart = true;
        rig.Page.NewSession();
        await rig.Settle();
        Assert.Single(rig.Access.Sessions);
        Assert.False(first.Disposed);
        Assert.Equal(first.Metadata.SessionId, rig.Page.SessionMetadata.SessionId);
        Assert.Contains(rig.Text, t => t.StartsWith("Could not open this shell."));
        var screen = Assert.Single(rig.Page.GetVisualDescendants().OfType<TerminalViewport>(),
            pane => pane.IsEffectivelyVisible).Screen!;
        screen.Scroll(5);
        Assert.Contains("retained-history", screen.HistoryLines);
    }

    private sealed class Rig : IAsyncDisposable
    {
        public Paths Paths { get; } = new();
        public Access Access { get; } = new();
        public TerminalWorkspacePage Page { get; }
        private readonly UserPreferencesService _preferences;
        private readonly Window _window;
        public Rig(PermissionMode permission = PermissionMode.FullAccess)
        {
            _preferences = new UserPreferencesService(Paths);
            SetPermission(permission);
            Page = new(Access, _preferences, new TerminalCommandActivityHub(), Paths.DataDirectory, null, null);
            _window = new Window { Width = 1080, Height = 680, Content = Page };
            _window.Show();
            _window.Activate();
            // The headless backend queues activation at input priority.
            Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
            Assert.True(_window.IsActive);
            Assert.Empty(Access.Sessions);
        }

        public void SetPermission(PermissionMode permission) =>
            _preferences.SetToolPermissions(PermissionMode.Ask, permission, PermissionMode.Ask, PermissionMode.Ask);

        public IEnumerable<string> Text => Page.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");

        public Button Button(string label) => Assert.Single(Page.GetVisualDescendants().OfType<Button>(),
            b => b.IsEffectivelyVisible && (Equals(b.Content, label) ||
                b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label)));

        public async Task Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Settle();
        }
        public async Task<Session> Start()
        {
            int count = Access.Sessions.Count;
            Page.NewSession();
            await Settle();
            Assert.Equal(count + 1, Access.Sessions.Count);
            Assert.True(Page.IsRunning);
            return Access.Sessions[^1];
        }
        public async Task Settle()
        {
            await Dispatcher.UIThread.InvokeAsync(() => _window.UpdateLayout(), DispatcherPriority.Background);
            await Dispatcher.UIThread.InvokeAsync(() => _window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
        }
        public async ValueTask DisposeAsync()
        {
            Access.Release();
            try { await Page.DisposeAsync(); }
            finally { _window.Close(); Access.Dispose(); Paths.Dispose(); }
        }
    }

    private sealed class Access : ITerminalDesktopAccess, IDisposable
    {
        private readonly CancellationTokenSource _lifetime = new();
        private TaskCompletionSource? _pending;
        public CancellationToken Revocation => _lifetime.Token;
        public bool HasDirectUserControl { get; set; } = true;
        public IPlatformShellService? Clipboard => null;
        public string? PreferredProfileId { get; set; } = "first";
        public string TerminalFontFamily => "monospace";
        public TerminalEnvironmentId EnvironmentId { get; } = new("test-local");
        public IReadOnlyList<TerminalShellProfile> Profiles { get; } =
        [
            new("first", "Test shell", "controlled", [], "test", false, TerminalEnvironmentConnectionState.Ready),
            new("second", "Second shell", "controlled", [], "test", false, TerminalEnvironmentConnectionState.Ready)
        ];
        public List<Session> Sessions { get; } = [];
        public string? Change { get; set; }
        public bool FailNextStart { get; set; }
        public CancellationToken LastToken { get; private set; }
        public void Revoke() => _lifetime.Cancel();
        public TaskCompletionSource Hold() => _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _pending?.TrySetResult();
        public async Task<ITerminalInteractiveSession> OpenAsync(TerminalSessionStartRequest request, CancellationToken token)
        {
            if (FailNextStart) { FailNextStart = false; throw new IOException("Controlled provider startup failure."); }
            LastToken = token;
            var session = new Session(request, Change);
            Sessions.Add(session);
            // Deliberately settle after cancellation to exercise retirement of late results.
            if (_pending is not null) await _pending.Task;
            return session;
        }
        public void Dispose() => _lifetime.Dispose();
    }

    private sealed class Session : ITerminalInteractiveSession
    {
        public Session(TerminalSessionStartRequest request, string? change)
        {
            var id = change == "environment" ? new TerminalEnvironmentId("other") : request.EnvironmentId;
            Environment = new(id, "test", change == "remote" ? TerminalEnvironmentKind.Ssh : TerminalEnvironmentKind.LocalHost,
                "Test", TerminalEnvironmentConnectionState.Ready, "Linux", "x64", TerminalEnvironmentCapability.InteractivePty);
            Metadata = new(Guid.NewGuid(), "controlled", request.Title!, request.WorkingDirectory,
                request.WorkingDirectory, TerminalSessionLifecycleState.Ready, DateTimeOffset.UtcNow, 0, false)
            {
                EnvironmentId = id, ShellProfileId = change == "profile" ? "unknown" : request.ShellProfileId,
                IsElevated = change == "privileges", Mode = change == "mode" ? TerminalSessionMode.Ai : TerminalSessionMode.Command,
                Revision = 1
            };
        }
        public TerminalEnvironmentDescriptor Environment { get; }
        public TerminalSessionMode Mode => Metadata.Mode;
        public TerminalSessionMetadata Metadata { get; set; }
        public int? ProcessId => null;
        public bool Disposed { get; private set; }
        public List<byte> Input { get; } = [];
        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public event EventHandler<TerminalSessionOutput>? OutputReceived;
        public event EventHandler<TerminalSessionMetadata>? MetadataChanged;
        public void Output(string text) => OutputReceived?.Invoke(this, new(Metadata.SessionId, null,
            TerminalOutputStream.StandardOutput, text, DateTimeOffset.UtcNow) { RawBytes = System.Text.Encoding.UTF8.GetBytes(text) });
        public void End()
        {
            Metadata = Metadata with { State = TerminalSessionLifecycleState.Ended, Revision = Metadata.Revision + 1 };
            MetadataChanged?.Invoke(this, Metadata);
        }
        public ValueTask SendInputAsync(ReadOnlyMemory<byte> input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Input.AddRange(input.ToArray());
            Received.TrySetResult();
            return ValueTask.CompletedTask;
        }
        public ValueTask ResizeAsync(ushort columns, ushort rows, CancellationToken token) => ValueTask.CompletedTask;
        public Task SetModeAsync(TerminalSessionMode mode, CancellationToken token) => throw new NotSupportedException();
        public Task SignalAsync(TerminalProcessSignal signal, CancellationToken token) => throw new NotSupportedException();
        public Task<TerminalSessionCommandResult> ExecuteAsync(Guid id, string command, CancellationToken token) => throw new NotSupportedException();
        public Task InterruptAsync(CancellationToken token) => throw new NotSupportedException();
        public Task SetWorkingDirectoryAsync(string path, CancellationToken token) => throw new NotSupportedException();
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
