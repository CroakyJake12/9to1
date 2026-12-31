using System.IO;
using Avalonia.Controls;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Desktop.Services;
using Avalonia.Threading;
using Avalonia.Input;
using CakeOS.Cui.Runtime;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Terminal;

/// <summary>Opening or restoring this page never starts a shell. A fresh,
/// profile-scoped input lease is required even if the restored tab was live.</summary>
public sealed class TerminalWorkspacePage : CuiContainerControl, IAsyncDisposable, ILocalWorkspaceContent
{
    private readonly CuiControlLoader _loader = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
    private readonly CuiViewModel _state = new();
    private readonly ITerminalDesktopAccess? _access;
    private readonly UserPreferencesService _prefs;
    private readonly TerminalCommandActivityHub _hub;
    private readonly TerminalViewport _primary, _secondary;
    private readonly List<TerminalScreen> _tabs = [];
    private readonly List<Task> _pending = [];
    private readonly CancellationTokenSource _lifetime = new();
    private TerminalScreen? _review;
    private readonly TerminalSessionMetadata _idle;
    private readonly CancellationTokenRegistration _registration;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TerminalViewport _active;
    private CancellationTokenSource? _starting;
    private bool _closed, _available;
    private int _number;

    private readonly WorkspaceAction? _run;
    private readonly PermissionMode _permission;
    private (string Profile, bool Split, TerminalScreen? Source)? _launch;

    public TerminalWorkspacePage(ITerminalSessionFactory sessionFactory, UserPreferencesService prefs,
        TerminalCommandActivityHub hub, string? initialDirectory = null, Guid? restoredFromSessionId = null)
        : this(App.Services?.GetService(typeof(ITerminalDesktopAccess)) as ITerminalDesktopAccess,
            prefs, hub, initialDirectory, null, null, restoredFromSessionId) { }

    internal TerminalWorkspacePage(ITerminalDesktopAccess? access, UserPreferencesService prefs,
        TerminalCommandActivityHub hub, string? initialDirectory, CuiThemePreferenceContext? theme,
        WorkspaceAction? run, Guid? restoredFromSessionId = null) : base("Overlay")
    {
        _prefs = prefs;
        _hub = hub;
        // Never reinterpret a command-scoped factory as an interactive shell grant.
        _access = access;
        _permission = prefs.CommandPermission;
        _run = run;
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        var directory = string.IsNullOrWhiteSpace(initialDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : initialDirectory;
        _idle = new(Guid.Empty, string.Empty, "Terminal", directory, null,
            TerminalSessionLifecycleState.Ended, DateTimeOffset.UtcNow, 0, false);
        _primary = _active = new TerminalViewport(_access?.TerminalFontFamily ?? "monospace", Activate);
        _secondary = new TerminalViewport(_access?.TerminalFontFamily ?? "monospace", Activate);
        _state.Set("Query", "");
        _state.Set("Activity", "");
        _state.Set("HasActivity", false);
        Report(restoredFromSessionId is null ? "" : "The previous shell was closed. Start a new session to continue.");
        _state.On("shell.start", value => RequestStart(value as string, false));
        _state.On("shell.deny", _ => { _launch = null; Refresh(); Report("No shell started."); });
        _state.On("shell.approve", _ =>
        {
            var launch = _launch;
            _launch = null;
            Refresh();
            if (launch is { } choice && choice.Source == _active.Screen && Foreground &&
                TerminalCommandPolicy.Evaluate(_prefs.CommandPermission, approvedOnce: true).Decision == TerminalPermissionDecision.Allowed)
                OpenReviewed(choice.Profile, choice.Split);
        });
        _state.On("shell.select", value => Select(value as string));
        _state.On("shell.close", _ => CloseActive(false));
        _state.On("shell.confirm", _ => CloseActive(true));
        _state.On("shell.keep", _ => { _review = null; Refresh(); FocusCommandLine(); });
        _state.On("shell.cancel", _ => _starting?.Cancel());
        _state.On("shell.stop", _ => CancelRunningCommand());
        _state.On("shell.split", _ => RequestStart(_active.Screen?.Metadata.ShellProfileId, true));
        _state.On("shell.single", _ => Single());
        _state.On("shell.find", _ => _active.Screen?.Find(_state.Get("Query") as string ?? ""));
        _state.On("shell.latest", _ => { _active.ClearSelection(); _active.Screen?.Scroll(-2048); FocusCommandLine(); });
        _state.On("shell.clear", _ => ClearTranscript());
        _state.On("shell.copy", _ => Track(ClipboardAsync(false)));
        _state.On("shell.paste", _ => Track(ClipboardAsync(true)));
        _primary.SelectionChanged += UpdateClipboard;
        _secondary.SelectionChanged += UpdateClipboard;
        KeyDown += (_, e) =>
        {
            if (e.Handled || !_active.IsFocused || !Allowed ||
                e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift)) return;
            switch (e.Key)
            {
                case Key.C: Track(ClipboardAsync(false)); break;
                case Key.V: Track(ClipboardAsync(true)); break;
                case Key.T: NewSession(); break;
                default: return;
            }
            e.Handled = true;
        };
        Refresh();
        _loader.SetSurface("Terminal", "terminal");
        _loader.SetBindingContext(_state);
        _loader.SetActionDispatcher(_state);
        _loader.BindAuthoredControl("terminal-primary", _ => _primary);
        _loader.BindAuthoredControl("terminal-secondary", _ => _secondary);
        using var stream = typeof(TerminalWorkspacePage).Assembly.GetManifestResourceStream("Haven.Desktop.Terminal.cui")
            ?? throw new InvalidDataException("Terminal layout unavailable.");
        using var reader = new StreamReader(stream);
        var root = _loader.Load(new CuiDocumentSource(reader.ReadToEnd(), "Terminal.cui").Document)
            ?? throw new InvalidDataException("Terminal layout could not be loaded.");
        _loader.WireBindings(root);
        AddChild(root);
        if (_access is not null)
            _registration = _access.Revocation.Register(() => Dispatcher.UIThread.Post(Revoke));
        _hub.ActivityPublished += Activity;
        _watch.Tick += CheckAccess;
        _watch.Start();
    }

    private bool Allowed => !_closed && !_lifetime.IsCancellationRequested && _access is { HasDirectUserControl: true, Revocation.CanBeCanceled: true,
        Revocation.IsCancellationRequested: false } &&
        _permission == _prefs.CommandPermission &&
        TerminalCommandPolicy.Evaluate(_permission).Decision != TerminalPermissionDecision.Denied;

    private bool Foreground => Allowed && IsEffectivelyVisible &&
        TopLevel.GetTopLevel(this) is Window { IsActive: true };
    bool ILocalWorkspaceContent.CanLeave => _starting is null && !IsRunning;
    public Task ActivateAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public void Deactivate()
    {
        if (_closed || _lifetime.IsCancellationRequested) return;
        _launch = null;
        _starting?.Cancel();
        _lifetime.Cancel();
    }

    async Task ILocalWorkspaceContent.FinishAsync()
    {
        try { await _loader.WhenActionsIdleAsync(); }
        finally { await DisposeAsync(); }
    }

    public bool IsRunning => _tabs.Any(t => t.Live);
    public TerminalSessionMetadata SessionMetadata => _active.Screen?.Metadata ?? _idle;
    public string WorkingDirectory => SessionMetadata.InitialWorkingDirectory;
    public void FocusCommandLine() { if (!_closed && _active.Screen is not null) _active.Focus(); }
    public void CancelRunningCommand() { if (Allowed) _active.Screen?.Send([3]); }
    public void ClearTranscript()
    {
        _active.ClearSelection();
        _active.Screen?.Clear();
        if (_active.Screen is not null) Report("Scrollback cleared.");
    }

    private void UpdateClipboard()
    {
        if (_closed) return;
        var enabled = Allowed && _access?.Clipboard is not null;
        _state.Set("CanCopy", enabled && _active.Selection is not null);
        _state.Set("CanPaste", enabled && _active.Screen?.Live == true);
    }

    private async Task ClipboardAsync(bool paste)
    {
        if (!Foreground || _access is not { Clipboard: { } clipboard } || _active.Screen is not { } screen) return;
        var pane = _active;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_access.Revocation, _lifetime.Token);
        try
        {
            if (paste && screen.Live)
            {
                var text = await clipboard.GetClipboardTextAsync(stop.Token);
                if (!Foreground || pane != _active || pane.Screen != screen || !screen.Live) return;
                pane.ClearSelection();
                screen.Paste(text);
                pane.Focus();
            }
            else if (!paste && pane.Selection is { } selection)
            {
                await clipboard.SetClipboardTextAsync(selection, stop.Token);
            }
        }
        catch (Exception) { Report("Clipboard access was unavailable."); }
    }
    public void NewSession() => RequestStart(_access?.PreferredProfileId ?? _access?.Profiles.FirstOrDefault()?.Id, false);

    private void RequestStart(string? id, bool split)
    {
        if (!Foreground || _starting is not null || _launch is not null || _review is not null ||
            _access?.Profiles.FirstOrDefault(p => p.Id == id) is not { } profile) return;
        var permission = TerminalCommandPolicy.Evaluate(_prefs.CommandPermission);
        if (permission.Decision == TerminalPermissionDecision.Allowed) OpenReviewed(profile.Id, split);
        else if (permission.Decision == TerminalPermissionDecision.RequiresApproval)
        {
            _launch = (profile.Id, split, _active.Screen);
            _state.Set("StartMessage", $"Open {profile.DisplayName} in {_idle.InitialWorkingDirectory}? Commands you type in this shell run with your local account. This does not grant access to an assistant.");
            Refresh();
        }
    }

    private void OpenReviewed(string id, bool split)
    {
        if (!Foreground) return;
        if (_run is null) Track(StartAsync(id, split));
        else Track(_run(() => StartAsync(id, split)));
    }

    private void Track(Task task)
    {
        _pending.RemoveAll(item => item.IsCompletedSuccessfully);
        _pending.Add(task);
    }

    private void CheckAccess(object? sender, EventArgs args)
    {
        if (_available && !Allowed) Revoke();
        else if (_available != Allowed) Refresh();
    }

    private void Activity(object? sender, TerminalCommandActivity activity)
    {
        if (activity.Origin != TerminalCommandOrigin.Agent) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!Allowed) return;
            _state.Set("Activity", $"Agent command · {activity.State}");
            _state.Set("HasActivity", true);
        });
    }

    private void Revoke()
    {
        if (_closed) return;
        _starting?.Cancel();
        _primary.Screen = _secondary.Screen = null;
        _active = _primary;
        foreach (var screen in _tabs) Track(screen.DisposeAsync().AsTask());
        _tabs.Clear();
        _state.Set("Query", "");
        _state.Set("Activity", "");
        _state.Set("HasActivity", false);
        Report("Local control ended. Shell sessions have been disconnected.");
        Refresh();
    }

    private async Task StartAsync(string? profileId, bool split)
    {
        if (!Foreground || _starting is not null || _access is null || _tabs.Count >= 12 ||
            (split && (_primary.Screen is null || _secondary.Screen is not null))) return;
        var profile = _access.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (profile is null) return;
        using var start = CancellationTokenSource.CreateLinkedTokenSource(_access.Revocation, _lifetime.Token);
        _starting = start;
        Refresh();
        Report($"Opening {profile.DisplayName}…");
        ITerminalInteractiveSession? session = null;
        try
        {
            var request = new TerminalSessionStartRequest(_access.EnvironmentId, profile.Id,
                _idle.InitialWorkingDirectory, Title: $"{profile.DisplayName} {_number + 1}");
            session = await _access.OpenAsync(request, start.Token);
            start.Token.ThrowIfCancellationRequested();
            if (!Foreground || session.Metadata.EnvironmentId != request.EnvironmentId ||
                session.Metadata.ShellProfileId != profile.Id || session.Metadata.IsElevated ||
                session.Mode != TerminalSessionMode.Command || session.Environment.Kind != TerminalEnvironmentKind.LocalHost)
                throw new UnauthorizedAccessException();
            var screen = new TerminalScreen(session, _access.Revocation, () => Allowed, Changed, SessionChanged, Report);
            session = null;
            _number++;
            _tabs.Add(screen);
            if (split && _primary.Screen is not null) _active = _secondary;
            _active.Screen = screen;
            Report("Ctrl+C interrupts the foreground process. End live sessions before closing Terminal.");
        }
        catch (OperationCanceledException) { Report("Opening cancelled."); }
        catch (UnauthorizedAccessException) { Report("Local shell access was not authorised."); }
        catch (Exception) { Report("Could not open this shell. Check the selected shell and working folder."); }
        finally
        {
            _starting = null;
            Refresh();
            FocusCommandLine();
            if (session is not null)
            {
                try { await session.DisposeAsync(); }
                catch (Exception) { Report("Could not confirm that the shell closed."); throw; }
            }
        }
    }

    private void Activate(TerminalViewport pane)
    {
        if (pane.Screen is null || _active == pane) return;
        _active = pane;
        Report(pane.Screen.ScrollStatus);
        Refresh();
    }

    private void Select(string? id)
    {
        var screen = _tabs.FirstOrDefault(t => t.Metadata.SessionId.ToString("N") == id);
        if (!Allowed || screen is null) return;
        if (_primary.Screen == screen) _active = _primary;
        else if (_secondary.Screen == screen) _active = _secondary;
        else _active.Screen = screen;
        Report(screen.ScrollStatus);
        Refresh();
        FocusCommandLine();
    }

    private void Single()
    {
        var keep = _active.Screen;
        _secondary.Screen = null;
        _primary.Screen = keep;
        _active = _primary;
        Refresh();
        FocusCommandLine();
    }

    private void CloseActive(bool confirmed)
    {
        if (!Allowed || _active.Screen is not { } screen || _starting is not null) return;
        if (confirmed && _review != screen) return;
        if (screen.Live && !confirmed)
        {
            _review = screen;
            Refresh();
            return;
        }
        _review = null;
        _tabs.Remove(screen);
        var next = _active == _primary ? _secondary.Screen : _primary.Screen;
        _secondary.Screen = null;
        _primary.Screen = next ?? _tabs.LastOrDefault();
        _active = _primary;
        Track(screen.DisposeAsync().AsTask());
        Report(_active.Screen?.ScrollStatus ?? "");
        Refresh();
        FocusCommandLine();
    }

    private void Report(string message)
    {
        if (!_closed) _state.Set("Status", message);
    }

    private void SessionChanged()
    {
        if (_closed) return;
        Changed();
        // An inactive pane can finish without the focused shell changing state.
        Refresh();
    }

    private void Changed()
    {
        if (_closed) return;
        _primary.InvalidateFrame();
        _secondary.InvalidateFrame();
        if (_active.Screen is { Live: false } && Equals(_state.Get("Live"), true))
        {
            Report("Shell closed · Scrollback is still available.");
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_closed) return;
        _available = Allowed;
        if (!_available || _launch?.Source != _active.Screen || _starting is not null) _launch = null;
        _state.Set("ReviewStart", _launch is not null);
        if (_active.Screen != _review || _starting is not null) _review = null;
        _state.Set("Review", _review is not null);
        _state.Set("CloseMessage", _review is null ? "" :
            $"End {_review.Metadata.DisplayName}? Running work in this shell may be lost.");
        _state.Set("CanClose", _active.Screen is not null && _starting is null && _review is null && _launch is null);
        var selected = _active.Screen is not null;
        var split = _secondary.Screen is not null;
        var canStart = _available && _starting is null && _tabs.Count < 12 && _launch is null && _review is null;
        var profiles = canStart ? _access!.Profiles : Array.Empty<TerminalShellProfile>();
        _state.Set("Guidance", _starting is not null ? "Waiting for local access…" :
            _permission != _prefs.CommandPermission ? "Command permissions changed. Reopen Terminal to start a new session." :
            profiles.Count == 0 ? "Interactive shells need local control and command permission." :
            "Choose a shell to start on this computer. Closing a session ends its shell.");
        _state.Set("Profiles", profiles.OrderByDescending(p => p.Id == _access?.PreferredProfileId)
            .Select(p => new Dictionary<string, object?> { ["id"] = p.Id, ["label"] = "+ " + p.DisplayName }).ToArray());
        _state.Set("Sessions", _tabs.Select(t => new Dictionary<string, object?>
        {
            ["id"] = t.Metadata.SessionId.ToString("N"), ["active"] = t == _active.Screen,
            ["title"] = t.Metadata.DisplayName + (t.Live ? "" : " · Closed")
        }).ToArray());
        _state.Set("Selected", selected);
        _state.Set("Empty", !selected && _launch is null);
        _state.Set("Starting", _starting is not null);
        _state.Set("Split", split);
        _state.Set("Columns", split ? "1fr 1fr" : "1fr 0");
        _state.Set("CanSplit", canStart && _active.Screen?.Live == true && !split);
        _state.Set("Live", _active.Screen?.Live == true);
        UpdateClipboard();
    }

    public override void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _registration.Dispose();
        _lifetime.Cancel();
        _review = null;
        _watch.Stop();
        _watch.Tick -= CheckAccess;
        _hub.ActivityPublished -= Activity;
        _starting?.Cancel();
        _primary.Screen = _secondary.Screen = null;
        foreach (var screen in _tabs) Track(screen.DisposeAsync().AsTask());
        _tabs.Clear();
        _loader.Dispose();
        base.Dispose();
        _lifetime.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await Task.WhenAll(_pending);
    }
}
