
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Terminal;

public sealed partial class TerminalPage : UserControl, IDisposable
{
    private readonly ITerminalSessionFactory _sessionFactory;
    private ITerminalSession _session;
    private readonly UserPreferencesService _prefs;
    private readonly TerminalCommandActivityHub _hub;
    private readonly StackPanel _lines = new() { Spacing = 2 };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _input = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontFamily = new("Cascadia Mono, Consolas"), FontSize = 14, MinHeight = 36 };
    private readonly TextBlock _prompt = Mono("");
    private readonly TextBlock _status = Mono("Ready");
    private readonly TextBlock _approvalText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _approval = new() { IsVisible = false, Padding = new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = B("#8B6F2A"), Background = B("#30260F") };
    private readonly Button _stop = Btn("Stop");
    private readonly List<string> _history = [];
    private readonly string _home;
    // A one-shot approval belongs to this exact shell instance and target, not whichever
    // session or directory happens to be current when the Run once button is pressed.
    private sealed record CommandTarget(ITerminalSession Session, Guid SessionId, int Generation,
        string ShellRuntime, string? ShellProfileId, TerminalEnvironmentId? EnvironmentId,
        string WorkingDirectory, bool IsElevated);
    private sealed record PendingCommand(string Command, CommandTarget Target);
    private PendingCommand? _pending;
    private int _historyIndex;
    private bool _running;
    private bool _attached;
    private bool _disposed;
    private CancellationTokenSource? _commandCancellation;

    public TerminalPage(ITerminalSessionFactory sessionFactory, UserPreferencesService prefs, TerminalCommandActivityHub hub, string? initialDirectory = null, Guid? restoredFromSessionId = null)
    {
        _sessionFactory = sessionFactory; _prefs = prefs; _hub = hub;
        _home = StartDirectory(initialDirectory);
        _session = CreateSession(_home);
        InitializeComponent();
        Content = BuildHuiWorkspace();
        _input.KeyDown += InputKeyDown; _stop.Click += (_, _) => CancelRunningCommand();
        AttachedToVisualTree += Attached; DetachedFromVisualTree += Detached;
        UpdatePrompt();
        SystemLine($"9to1 Terminal · session {_session.Metadata.SessionId:N} · persistent {_session.Metadata.ShellRuntime} · PID {_session.ProcessId?.ToString() ?? "starting"}");
        if (restoredFromSessionId is { } previousSessionId)
            SystemLine($"Restored Terminal tab from 9to1 session {previousSessionId:N}; the prior OS shell did not survive. This is a new shell session/process.");
        SystemLine("cwd, environment variables, functions and shell variables persist inside this tab's live shell process.");
        SystemLine("Shell processes are runtime-only: reopening 9to1 creates a fresh shell even when the Terminal tab is restored.");
        SystemLine("Visible history is memory-only and secret-redacted. Every submitted command still uses 9to1's command permission policy.");
    }

    public bool IsRunning => _running;
    public string WorkingDirectory => _session.Metadata.CurrentWorkingDirectory ?? _home;
    public TerminalSessionMetadata SessionMetadata => _session.Metadata;
    public void FocusCommandLine() { if (_huiScene is not null && _huiCommandInput is not null) _huiScene.FocusElement(_huiCommandInput); else _input.Focus(); }
    public void CancelRunningCommand()
    {
        if (!_running) return;
        Status("Interrupting…");
        _commandCancellation?.Cancel();
    }
    public void ClearTranscript() { _lines.Children.Clear(); SystemLine("Transcript cleared."); }
    public void NewSession() => _ = NewSessionAsync();

    private Control Build()
    {
        var folder = Btn("Working folder"); folder.Click += async (_, _) => await PickFolderAsync();
        var fresh = Btn("New session"); fresh.Click += (_, _) => NewSession();
        var clear = Btn("Clear"); clear.Click += (_, _) => ClearTranscript(); _stop.IsEnabled = false;
        var header = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(18, 12),
            Children = { new StackPanel { Children = { new TextBlock { Text = "Terminal", FontSize = 22, FontWeight = FontWeight.Bold }, _status } }, Col(folder,1), Col(fresh,2), Col(clear,3), Col(_stop,4) } };
        _scroll.Content = _lines;
        var body = new Border { Background = B("#0B0E14"), BorderBrush = B("#343A46"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Margin = new Thickness(18,0,18,10), Child = _scroll };
        var run = Btn("Run once"); run.Click += async (_, _) => await ApproveAsync();
        var deny = Btn("Deny"); deny.Click += (_, _) => Deny();
        _approvalText.Foreground = Brushes.White;
        _approval.Child = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8, Children = { _approvalText, Col(run,1), Col(deny,2) } };
        _prompt.Foreground = B("#7EE787"); _input.Foreground = Brushes.White; _input.CaretBrush = Brushes.White;
        var composer = new Border { Background = B("#10151E"), BorderBrush = B("#343A46"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10,4),
            Child = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, Children = { _prompt, Col(_input,1) } } };
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(18,0,18,16), Children = { _approval, composer,
            new TextBlock { Text = "Enter run · ↑/↓ history · Ctrl+C interrupt · cd/pwd run in the live shell · clear clears this transcript", FontSize = 11, Foreground = B("#7D8590") } } };
        return new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { header, Row(body,1), Row(footer,2) } };
    }

    private async void InputKeyDown(object? _, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; CancelRunningCommand(); return; }
        if (e.Key == Key.Up) { e.Handled = true; History(-1); return; }
        if (e.Key == Key.Down) { e.Handled = true; History(1); return; }
        if (e.Key == Key.Enter && !_running) { e.Handled = true; await SubmitAsync(); }
    }

    private async Task SubmitAsync()
    {
        if (_disposed || _running || _pending is not null) return;
        var command = (_input.Text ?? "").Trim(); if (command.Length == 0) return; _input.Text = "";
        if (SessionCommand(command)) return;
        var safe = SensitiveTextRedactor.Redact(command, 8_000); _history.Add(safe); _historyIndex = _history.Count;
        var permission = TerminalCommandPolicy.Evaluate(_prefs.CommandPermission);
        if (permission.Decision == TerminalPermissionDecision.Denied) { CommandLine(safe); ErrorLine(permission.Reason); Status("Denied"); return; }
        if (permission.Decision == TerminalPermissionDecision.RequiresApproval)
        {
            var target = CaptureCommandTarget();
            _pending = new(command, target);
            _approvalText.Text = permission.Reason + "\nNot executed\n" +
                $"Session: {target.SessionId:N}\nShell: {SensitiveTextRedactor.Redact(target.ShellRuntime)}\n" +
                $"Working directory: {SensitiveTextRedactor.Redact(target.WorkingDirectory)}\n" +
                $"Privileges: {(target.IsElevated ? "Elevated" : "Standard")}\n\n" + safe;
            _approval.IsVisible = true; _input.IsEnabled = false; SyncHuiInputState(); Status("Permission required"); return;
        }
        await RunAsync(command);
    }

    private async Task ApproveAsync()
    {
        if (_disposed || _running || _pending is not { } pending) return;
        _pending = null; _approval.IsVisible = false; _input.IsEnabled = true; SyncHuiInputState();
        if (!IsCommandTargetCurrent(pending.Target))
        {
            // Preserve the unexecuted command for a fresh review at the new target.
            _input.Text = pending.Command; SyncHuiCommandTextFromNative();
            ErrorLine("The reviewed shell or working directory changed. The command was not executed; review it again for the current target.");
            Status("Target changed · not executed"); FocusCommandLine(); return;
        }
        var permission = TerminalCommandPolicy.Evaluate(_prefs.CommandPermission, true);
        if (permission.Decision != TerminalPermissionDecision.Allowed) { CommandLine(SensitiveTextRedactor.Redact(pending.Command)); ErrorLine(permission.Reason); Status("Denied"); return; }
        await RunAsync(pending.Command);
    }

    private void Deny()
    {
        if (_disposed) return;
        if (_pending is { } pending) { CommandLine(SensitiveTextRedactor.Redact(pending.Command)); ErrorLine("Command denied by user."); }
        _pending = null; _approval.IsVisible = false; _input.IsEnabled = true; Status("Denied"); SyncHuiInputState(); FocusCommandLine();
    }

    private async Task RunAsync(string command)
    {
        if (_disposed || _running) return;
        var session = _session;
        var sessionId = session.Metadata.SessionId;
        var commandId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        CommandLine(SensitiveTextRedactor.Redact(command, 8_000));
        _commandCancellation = cancellation; Running(true); Status("Running…");
        try
        {
            var result = await session.ExecuteAsync(commandId, command, cancellation.Token);
            if (!IsCurrentSession(session)) return;
            if (result.SessionId != sessionId || result.CommandId != commandId)
            {
                ErrorLine("The shell returned a result for another session or command. This command's outcome could not be verified.");
                Status("Outcome unavailable"); return;
            }
            UpdatePrompt();
            if (result.Cancelled)
            {
                if (result.StateWasReset && result.ShellAlive)
                {
                    SystemLine("Interrupted · this shell process ended and a fresh shell was started. Process-local shell state was reset.");
                    Status("Interrupted · shell restarted");
                }
                else
                {
                    SystemLine(result.ShellAlive ? "Command interrupted; the shell remains available." : "Command interrupted; the shell session ended.");
                    Status(result.ShellAlive ? "Interrupted" : "Interrupted · session ended");
                }
            }
            else
            {
                var exit = result.ExitCode?.ToString() ?? "unknown";
                SystemLine($"Exit {exit} · {result.Duration.TotalSeconds:0.0}s");
                Status(!result.ShellAlive ? "Session ended" : result.ExitCode is null ? "Outcome unknown · no exit code returned" :
                    $"{(result.ExitCode == 0 ? "Succeeded" : "Failed")} · exit {exit}");
            }
        }
        catch (OperationCanceledException) { if (IsCurrentSession(session)) Status("Interrupted"); }
        catch (Exception ex) { if (IsCurrentSession(session)) { ErrorLine(SensitiveTextRedactor.Redact(ex.Message)); Status("Session unavailable"); } }
        finally
        {
            if (ReferenceEquals(_commandCancellation, cancellation)) _commandCancellation = null;
            if (IsCurrentSession(session)) { Running(false); UpdatePrompt(); FocusCommandLine(); }
        }
    }

    private bool IsCurrentSession(ITerminalSession session) => !_disposed && ReferenceEquals(_session, session);

    private CommandTarget CaptureCommandTarget()
    {
        var session = _session; var metadata = session.Metadata;
        return new(session, metadata.SessionId, metadata.Generation, metadata.ShellRuntime, metadata.ShellProfileId,
            metadata.EnvironmentId, metadata.CurrentWorkingDirectory ?? metadata.InitialWorkingDirectory, metadata.IsElevated);
    }

    private bool IsCommandTargetCurrent(CommandTarget target)
    {
        if (!IsCurrentSession(target.Session)) return false;
        var current = _session.Metadata;
        return current.SessionId == target.SessionId && current.Generation == target.Generation &&
            current.ShellRuntime == target.ShellRuntime && current.ShellProfileId == target.ShellProfileId &&
            current.EnvironmentId == target.EnvironmentId && current.IsElevated == target.IsElevated &&
            StringComparer.Ordinal.Equals(current.CurrentWorkingDirectory ?? current.InitialWorkingDirectory, target.WorkingDirectory) &&
            current.State is not (TerminalSessionLifecycleState.Ended or TerminalSessionLifecycleState.Faulted or TerminalSessionLifecycleState.Disposed);
    }

    private bool SessionCommand(string command)
    {
        var value = command.Trim();
        if (!value.Equals("clear", StringComparison.OrdinalIgnoreCase) && !value.Equals("cls", StringComparison.OrdinalIgnoreCase)) return false;
        Remember("clear");
        ClearTranscript();
        return true;
    }

    private async Task PickFolderAsync()
    {
        if (_disposed) return;
        if (_running || _pending is not null) { Status("Finish the current command or close its review before changing the working folder."); return; }
        var target = CaptureCommandTarget();
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider; if (storage is null) return;
        var selected = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose Terminal working folder", AllowMultiple = false });
        var path = selected.FirstOrDefault()?.TryGetLocalPath(); if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        if (_disposed) return;
        if (_running || _pending is not null || !IsCommandTargetCurrent(target))
        { Status("The terminal target changed while choosing a folder. Its working directory was kept."); return; }
        using var cancellation = new CancellationTokenSource();
        _commandCancellation = cancellation; Running(true); Status("Changing working folder…");
        try
        {
            await target.Session.SetWorkingDirectoryAsync(path, cancellation.Token);
            if (!IsCurrentSession(target.Session)) return;
            UpdatePrompt(); SystemLine("Working folder: " + SensitiveTextRedactor.Redact(WorkingDirectory)); Status("Ready");
        }
        catch (Exception ex) { if (IsCurrentSession(target.Session)) { ErrorLine(SensitiveTextRedactor.Redact(ex.Message)); Status("Working folder change was not confirmed"); } }
        finally
        {
            if (ReferenceEquals(_commandCancellation, cancellation)) _commandCancellation = null;
            if (IsCurrentSession(target.Session)) { Running(false); UpdatePrompt(); }
        }
    }

    private void Attached(object? _, Avalonia.VisualTreeAttachmentEventArgs e) { if (_attached) return; _attached = true; _hub.ActivityPublished += AgentActivity; }
    private void Detached(object? _, Avalonia.VisualTreeAttachmentEventArgs e) { if (!_attached) return; _attached = false; _hub.ActivityPublished -= AgentActivity; }
    private void AgentActivity(object? _, TerminalCommandActivity activity)
    {
        if (activity.Origin != TerminalCommandOrigin.Agent) return;
        var observedSession = _session;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_attached || !IsCurrentSession(observedSession)) return;
            if (activity.State == TerminalExecutionState.Requested) Line($"[agent] PS {activity.WorkingDirectory}> {activity.Command}", "#D2A8FF");
            else if (activity.State == TerminalExecutionState.Running) Status("Agent command running…");
            else if (activity.State is TerminalExecutionState.Succeeded or TerminalExecutionState.Failed)
            {
                if (!string.IsNullOrWhiteSpace(activity.Result?.StandardOutput)) OutputLine(activity.Result.StandardOutput);
                if (!string.IsNullOrWhiteSpace(activity.Result?.StandardError)) ErrorLine(activity.Result.StandardError);
                if (activity.Result is { } r) SystemLine($"[agent] Exit {r.ExitCode} · {r.Duration.TotalSeconds:0.0}s");
                Status(activity.State == TerminalExecutionState.Succeeded ? "Agent command succeeded" : "Agent command failed");
            }
            else if (activity.State == TerminalExecutionState.Cancelled) { SystemLine("[agent] Command cancelled."); Status("Agent command cancelled"); }
            else if (activity.State == TerminalExecutionState.Denied) { ErrorLine(activity.Error ?? "[agent] Command denied."); Status("Agent command denied"); }
        });
    }

    private ITerminalSession CreateSession(string directory)
    {
        var session = _sessionFactory.Create(directory, "Terminal");
        session.OutputReceived += SessionOutputReceived;
        session.MetadataChanged += SessionMetadataChanged;
        return session;
    }

    private Task NewSessionAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (_running) { Status("The current command is still running. Stop it and wait for it to finish before starting a new session."); return Task.CompletedTask; }
        if (_pending is not null) { Status("Run or close the current command review before starting a new session."); return Task.CompletedTask; }
        var old = _session;
        ITerminalSession replacement;
        try
        {
            // A failed provider start keeps the previous session and its transcript available.
            replacement = CreateSession(_home);
            try { old.Dispose(); }
            catch
            {
                replacement.OutputReceived -= SessionOutputReceived;
                replacement.MetadataChanged -= SessionMetadataChanged;
                replacement.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        { ErrorLine(SensitiveTextRedactor.Redact(ex.Message)); Status("New session unavailable"); return Task.CompletedTask; }
        old.OutputReceived -= SessionOutputReceived;
        old.MetadataChanged -= SessionMetadataChanged;
        _session = replacement;
        _history.Clear();
        _historyIndex = 0;
        _lines.Children.Clear();
        Running(false);
        UpdatePrompt();
        SystemLine($"New persistent shell session · PID {_session.ProcessId?.ToString() ?? "starting"} · cwd {SensitiveTextRedactor.Redact(WorkingDirectory)}");
        SystemLine("Previous process-local cwd/environment/functions/variables were discarded with the old shell.");
        Status("Ready");
        return Task.CompletedTask;
    }

    private void SessionOutputReceived(object? sender, TerminalSessionOutput output)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !ReferenceEquals(sender, _session) || output.SessionId != _session.Metadata.SessionId) return;
            if (output.Stream == TerminalOutputStream.StandardError) ErrorLine(output.Text);
            else if (output.Stream == TerminalOutputStream.StandardOutput) OutputLine(output.Text);
            else SystemLine(output.Text);
        });
    }

    private void SessionMetadataChanged(object? sender, TerminalSessionMetadata metadata)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !ReferenceEquals(sender, _session)) return;
            var current = _session.Metadata;
            if (metadata.SessionId != current.SessionId || metadata.Generation != current.Generation || metadata.Revision != current.Revision) return;
            UpdatePrompt();
            if (metadata.State == TerminalSessionLifecycleState.Ended) Status("Session ended");
            else if (metadata.State == TerminalSessionLifecycleState.Faulted) Status("Session faulted");
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _commandCancellation?.Cancel(); }
        finally
        {
            // The executing async operation owns and disposes its own CTS after settlement.
            _commandCancellation = null;
            if (_attached) { _hub.ActivityPublished -= AgentActivity; _attached = false; }
            _session.OutputReceived -= SessionOutputReceived;
            _session.MetadataChanged -= SessionMetadataChanged;
            _session.Dispose();
        }
    }

    private void Remember(string value) { _history.Add(value); _historyIndex = _history.Count; }
    private void History(int delta) { if (_history.Count == 0) return; _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count); _input.Text = _historyIndex == _history.Count ? "" : _history[_historyIndex]; _input.CaretIndex = _input.Text?.Length ?? 0; }
    private void Running(bool value) { _running = value; _stop.IsEnabled = value; _input.IsEnabled = !value && _pending is null; SyncHuiInputState(); }
    private void UpdatePrompt() { _prompt.Text = $"PS {SensitiveTextRedactor.Redact(WorkingDirectory)}> "; SyncHuiChrome(); }
    private void Status(string value) { _status.Text = $"{value} · command permission: {_prefs.CommandPermission}"; SyncHuiChrome(value); }
    private void CommandLine(string value) => Line($"PS {SensitiveTextRedactor.Redact(WorkingDirectory)}> {value}", "#7EE787");
    private void OutputLine(string value) => Multiline(value, "#E6EDF3");
    private void ErrorLine(string value) => Multiline(value, "#FF7B72");
    private void SystemLine(string value) => Multiline(value, "#8B949E");
    private void Multiline(string value, string color) { foreach (var line in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')) Line(line, color); }
    private void Line(string value, string color) { _lines.Children.Add(new SelectableTextBlock { Text = value, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 13, Foreground = B(color), TextWrapping = TextWrapping.NoWrap }); Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd()); }
    private static string StartDirectory(string? path) { if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) return Path.GetFullPath(path); var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return Directory.Exists(home) ? home : Environment.CurrentDirectory; }
    private static TextBlock Mono(string text) => new() { Text = text, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private static Button Btn(string text) => new() { Content = text, MinHeight = 34, Padding = new Thickness(12, 5) };
    private static SolidColorBrush B(string color) => new(Color.Parse(color));
    private static T Row<T>(T c, int row) where T : Control { Grid.SetRow(c,row); return c; }
    private static T Col<T>(T c, int col) where T : Control { Grid.SetColumn(c,col); return c; }
}
