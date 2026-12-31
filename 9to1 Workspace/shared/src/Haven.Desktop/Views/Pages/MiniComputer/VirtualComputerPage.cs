using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.MiniComputer;
using HavenOS.Apps.MiniComputer;

namespace Haven.Desktop.Views.Pages.MiniComputer;

/// <summary>One Home presentation. The owner revokes this exact binding on
/// account/workspace changes. Capability hints never substitute for approval.</summary>
public interface IVirtualComputerPresentation
{
    IAssistantMiniComputerController Controller { get; }
    AssistantConversationBinding CurrentBinding { get; }
    CancellationToken Revoked { get; }
    bool Supports(AssistantMiniComputerChoice choice, CanonicalMiniComputerAction action);
    bool Supports(AssistantMiniComputerChoice choice, GuestConsoleAction action);
    Task<IGuestConsoleReservation> RequestAsync(AssistantMiniComputerView view,
        AssistantMiniComputerChoice choice, GuestConsoleAction action, CancellationToken token);
}

public sealed class VirtualComputerPage : CuiContainerControl, IAsyncDisposable
{
    private readonly IVirtualComputerPresentation _host;
    private readonly AssistantMiniComputerChoice? _boundGuest;
    private readonly CuiControlLoader _loader = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
    private readonly CuiViewModel _state = new();
    private readonly GuestDisplay _display;
    private readonly CancellationTokenRegistration _revoke;
    private readonly Dictionary<string, AssistantMiniComputerChoice> _rows = [];
    private AssistantMiniComputerView? _view;
    private AssistantMiniComputerChoice? _choice;
    private VirtualMachineLifecycleState? _observed;
    private CancellationTokenSource? _operation, _viewing;
    private Task _work = Task.CompletedTask, _pump = Task.CompletedTask;
    private bool _closed, _reset;
    private string _message = "Reading your virtual computers…";

    public VirtualComputerPage(IVirtualComputerPresentation host, CuiThemePreferenceContext? theme = null,
        AssistantMiniComputerChoice? boundGuest = null)
        : base("Overlay")
    {
        if (!host.Revoked.CanBeCanceled) throw new UnauthorizedAccessException();
        host.Revoked.ThrowIfCancellationRequested();
        _host = host;
        _boundGuest = boundGuest;
        _display = new GuestDisplay(Disconnect);
        _state.Set("Status", "");
        _state.On("guest.refresh", _ => Run(LoadAsync));
        _state.On("guest.cancel", _ => _operation?.Cancel());
        _state.On("guest.choose", value => Choose(value as string));
        _state.On("guest.assign", _ => Run(AssignAsync));
        foreach (var action in new[] { CanonicalMiniComputerAction.Inspect, CanonicalMiniComputerAction.Start,
                     CanonicalMiniComputerAction.Pause, CanonicalMiniComputerAction.Resume, CanonicalMiniComputerAction.Shutdown })
            _state.On("guest." + action.ToString().ToLowerInvariant(), _ => Run(token => TransitionAsync(action, token)));
        _state.On("guest.view", _ => Run(token => ConsoleAsync(GuestConsoleAction.View, token)));
        _state.On("guest.control", _ => Run(token => ConsoleAsync(GuestConsoleAction.Control, token)));
        _state.On("guest.snapshot", _ => Run(token => ConsoleAsync(GuestConsoleAction.Snapshot, token)));
        _state.On("guest.disconnect", _ => Disconnect());
        _state.On("guest.reset", _ =>
        {
            if (!Can(GuestConsoleAction.Reset)) return;
            _reset = true;
            Update();
        });
        _state.On("guest.keep", _ => { _reset = false; Update(); });
        _state.On("guest.confirm", _ =>
        {
            if (!_reset) return;
            _reset = false;
            Run(token => ConsoleAsync(GuestConsoleAction.Reset, token));
        });
        Update();
        _loader.SetSurface("Virtual Computer", "mini-computer");
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _loader.SetBindingContext(_state);
        _loader.SetActionDispatcher(_state);
        _loader.BindAuthoredControl("guest-display", _ => _display);
        using var stream = typeof(VirtualComputerPage).Assembly.GetManifestResourceStream("Haven.Desktop.MiniComputer.cui")
            ?? throw new InvalidDataException("Virtual Computer layout unavailable.");
        using var reader = new StreamReader(stream);
        var root = _loader.Load(new CuiDocumentSource(reader.ReadToEnd(), "MiniComputer.cui").Document)
            ?? throw new InvalidDataException("Virtual Computer layout could not be loaded.");
        _loader.WireBindings(root);
        AddChild(root);
        _revoke = host.Revoked.Register(() => Dispatcher.UIThread.Post(Dispose));
        Run(LoadAsync);
    }

    private bool Current => !_closed && !_host.Revoked.IsCancellationRequested;
    private bool Selected => Current && _choice is not null && _view?.Selected == _choice;

    private void Run(Func<CancellationToken, Task> operation)
    {
        if (!Current || _operation is not null || _viewing is not null || _reset) return;
        var source = CancellationTokenSource.CreateLinkedTokenSource(_host.Revoked);
        _operation = source;
        _work = RunAsync(operation, source);
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, CancellationTokenSource source)
    {
        await Task.Yield();
        try
        {
            source.Token.ThrowIfCancellationRequested();
            Status("Checking access…");
            Update();
            await operation(source.Token);
        }
        catch (OperationCanceledException)
        {
            _observed = null;
            Status("Cancelled. Check the current state before trying again.");
        }
        catch (Exception)
        {
            _observed = null;
            _message = "The result could not be confirmed. Refresh and check the selected computer.";
            Status(_message);
        }
        finally
        {
            _operation = null;
            source.Dispose();
            Update();
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        _view = null;
        _choice = null;
        _rows.Clear();
        _observed = null;
        _message = "Reading your virtual computers…";
        Update();
        var binding = _host.CurrentBinding;
        var view = await _host.Controller.ReadAsync(binding, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(binding, _host.CurrentBinding)) throw new UnauthorizedAccessException();
        if (!view.CanBrowse)
        {
            _message = "Access to this assistant’s virtual computers is unavailable. Check the active assistant and refresh.";
            Status("");
            return;
        }
        if (_boundGuest is { } target && (view.Selected is not { } selected || !view.IsOriginalChoice(selected) ||
            selected.ProviderId != target.ProviderId || selected.VirtualMachineId != target.VirtualMachineId ||
            selected.Revision != target.Revision))
            throw new UnauthorizedAccessException();
        _view = view;
        foreach (var row in view.Choices)
            if (_boundGuest is null || ReferenceEquals(row, view.Selected))
                _rows.Add(Guid.NewGuid().ToString("N"), row);
        _choice = view.Selected;
        _message = _rows.Count == 0 ? "No virtual computers are assigned to this workspace." :
            _choice is null ? "Choose a virtual computer to see its options." : "Check the guest state to see available controls.";
        Status("");
    }

    private void Choose(string? key)
    {
        if (!Current || _operation is not null || _viewing is not null || _reset ||
            key is null || !_rows.TryGetValue(key, out var row) || _view?.IsOriginalChoice(row) != true) return;
        _choice = row;
        _observed = null;
        _message = Selected ? "Check the guest state to see available controls." :
            "Using this guest changes the assistant’s preferred virtual computer. Access is reviewed separately.";
        Status("");
        Update();
    }

    private async Task AssignAsync(CancellationToken token)
    {
        if (_boundGuest is not null || _view is null || _choice is null || Selected || !_view.IsOriginalChoice(_choice)) return;
        var result = await _host.Controller.SelectAsync(_view, _choice, token);
        if (!result.Saved) { Status("The selection changed. Refresh to choose again."); return; }
        await LoadAsync(token);
    }

    private bool Can(CanonicalMiniComputerAction action) => Selected && (action switch
    {
        CanonicalMiniComputerAction.Inspect => true,
        CanonicalMiniComputerAction.Start => _observed == VirtualMachineLifecycleState.PoweredOff,
        CanonicalMiniComputerAction.Resume => _observed == VirtualMachineLifecycleState.Paused,
        CanonicalMiniComputerAction.Pause or CanonicalMiniComputerAction.Shutdown => _observed == VirtualMachineLifecycleState.Running,
        _ => false
    }) && _host.Supports(_choice!, action);

    private async Task TransitionAsync(CanonicalMiniComputerAction action, CancellationToken token)
    {
        if (!Can(action) || _choice is not { } choice || _view is not { } view) throw new UnauthorizedAccessException();
        Status("Waiting for approval…");
        var prepared = await _host.Controller.PrepareAsync(view, action, Guid.NewGuid(), token);
        token.ThrowIfCancellationRequested();
        if (prepared.Preview is not { } preview || preview.Action != action || preview.ProviderId != choice.ProviderId ||
            preview.VirtualMachineId != choice.VirtualMachineId || !Can(action)) throw new UnauthorizedAccessException();
        var result = await _host.Controller.ExecuteAsync(preview, token);
        token.ThrowIfCancellationRequested();
        _observed = result.ObservedAt is not null && !result.IsPending &&
            Enum.TryParse<VirtualMachineLifecycleState>(result.State, true, out var state) ? state : null;
        _message = result.IsPending ? "The change is pending. Check the state again before continuing." :
            _observed switch
            {
                VirtualMachineLifecycleState.PoweredOff => "This virtual computer is off.",
                VirtualMachineLifecycleState.Running => "The guest is running.",
                VirtualMachineLifecycleState.Paused => "This virtual computer is paused.",
                _ => "No current state was confirmed. Check access and try again."
            };
        Status(result.ObservedAt is { } at ? $"Last checked {at.ToLocalTime():T}" : "");
    }

    private bool Can(GuestConsoleAction action) => Selected && _choice!.ProviderId == QemuKvmProvider.Identity.Value &&
        _observed == VirtualMachineLifecycleState.Running && _host.Supports(_choice!, action);

    private async Task ConsoleAsync(GuestConsoleAction action, CancellationToken token)
    {
        if (!Can(action) || _choice is not { } choice || _view is not { } view) throw new UnauthorizedAccessException();
        Status("Waiting for guest access…");
        var approval = await _host.RequestAsync(view, choice, action, token);
        if (token.IsCancellationRequested || !Can(action) || approval.Action != action ||
            approval.Machine.VMID.Value != choice.VirtualMachineId || approval.Machine.ProviderID.Value != choice.ProviderId ||
            approval.Machine.Revision != choice.Revision || !approval.Revoked.CanBeCanceled)
        {
            await approval.DisposeAsync();
            token.ThrowIfCancellationRequested();
            throw new UnauthorizedAccessException();
        }
        if (action == GuestConsoleAction.Reset)
        {
            await QemuKvmProvider.ResetAsync(approval, token);
            _observed = null;
            _message = "Reset requested. Check the guest state again.";
            Status("");
            return;
        }
        if (action == GuestConsoleAction.Snapshot)
        {
            await QemuKvmProvider.SnapshotAsync(approval, token);
            await LoadAsync(token);
            Status("Snapshot recorded for " + choice.Name);
            return;
        }

        var revoked = approval.Revoked;
        var viewer = await GuestFramebuffer.ConnectAsync(approval, token);
        if (!Current || token.IsCancellationRequested || revoked.IsCancellationRequested)
        {
            await viewer.DisposeAsync();
            throw new OperationCanceledException();
        }
        _viewing = CancellationTokenSource.CreateLinkedTokenSource(_host.Revoked, revoked);
        _display.Attach(viewer, _viewing.Token);
        Status(viewer.CanControl ? "Guest control · Click the display to type · Ctrl+Esc disconnects" : "View only · Guest input is off");
        _pump = PumpAsync(viewer, _viewing);
    }

    private async Task PumpAsync(GuestFramebuffer viewer, CancellationTokenSource viewing)
    {
        await Task.Yield();
        try
        {
            while (!viewing.IsCancellationRequested)
            {
                byte[]? pixels = null;
                int width = 0, height = 0;
                await viewer.ReadFrameAsync((w, h, data) => { width = w; height = h; pixels = data.ToArray(); }, viewing.Token);
                if (pixels is not null)
                {
                    try { _display.Publish(viewer, width, height, pixels); }
                    finally { Array.Clear(pixels); }
                }
                await Task.Delay(33, viewing.Token);
            }
        }
        catch (OperationCanceledException) when (viewing.IsCancellationRequested) { }
        catch (Exception) { Status("The guest display disconnected."); }
        finally
        {
            _display.Detach();
            if (viewing.IsCancellationRequested) Status("Viewer disconnected.");
            try { await viewer.DisposeAsync(); }
            catch (Exception) { Status("Could not confirm the display closed."); }
            _viewing = null;
            viewing.Dispose();
            _message = "Viewer disconnected. Check the guest state to reconnect.";
            _observed = null;
            Update();
        }
    }

    private void Disconnect()
    {
        if (_viewing is null) return;
        _viewing.Cancel();
        _display.Detach();
        Status("Closing the viewer…");
    }

    private void Status(string message)
    {
        if (Current) _state.Set("Status", message);
    }

    private void Update()
    {
        if (!Current) return;
        var ready = _operation is null && _viewing is null && !_reset;
        _state.Set("Ready", ready);
        _state.Set("Busy", _operation is not null);
        _state.Set("Connected", _viewing is not null);
        _state.Set("ShowMessage", _viewing is null);
        _state.Set("ConfirmReset", _reset);
        var message = ready && Selected && !Can(CanonicalMiniComputerAction.Inspect)
            ? "Guest access is unavailable on this device. Refresh after access is restored." : _message;
        _state.Set("Message", _reset ? $"Reset {_choice?.Name}? Unsaved guest work may be lost." : message);
        _state.Set("HasSelection", _choice is not null);
        _state.Set("Identity", _choice is null ? "" : $"{_choice.Name} · {_choice.Guest}" + (Selected ? " · Assistant guest" : ""));
        _state.Set("ShowMachines", ready && _rows.Count > 0);
        _state.Set("Machines", _rows.Select(row => new Dictionary<string, object?>
        {
            ["key"] = row.Key, ["name"] = row.Value.Name, ["detail"] = row.Value.Guest,
            ["selected"] = row.Value == _choice, ["label"] = row.Value.Name + " · " + row.Value.Guest
        }).ToArray());
        _state.Set("CanAssign", _choice is not null && !Selected);
        foreach (var action in Enum.GetValues<CanonicalMiniComputerAction>())
            _state.Set("Can" + action, ready && Can(action));
        foreach (var action in Enum.GetValues<GuestConsoleAction>())
            _state.Set("Can" + action, ready && Can(action));
    }

    public override void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _revoke.Dispose();
        _operation?.Cancel();
        Disconnect();
        _rows.Clear();
        _view = null;
        _choice = null;
        _loader.Dispose();
        base.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        try { await _work; }
        finally { await _pump; }
    }
}
