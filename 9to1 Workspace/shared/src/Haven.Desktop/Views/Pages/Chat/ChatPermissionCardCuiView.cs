using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>The single real native inline permission card, mounted by either Chat owner.
/// It owns only presentation/action admission; it never approves, resumes or grants access.</summary>
internal sealed class ChatPermissionCardCuiView : ContentControl
{
    private readonly CuiSceneHost _host = new();
    private readonly ChatPermissionCardBindings _bindings;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly object _gate = new();
    private Task<CuiSceneAvailability>? _show;
    private Task? _close;
    private volatile bool _closing;

    internal ChatPermissionCardCuiView(ChatPermissionCardBindings bindings, CuiThemePreferenceContext? theme = null)
    {
        _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        _theme = theme;
        Content = _host;
        AutomationProperties.SetAutomationId(this, "ChatPermissionCardCuiView");
        AutomationProperties.SetName(this, "Inline Chat permission");
        IsVisible = false;
    }

    internal Task<CuiSceneAvailability> InitializeAsync(CancellationToken token = default)
    {
        lock (_gate)
        {
            if (_closing) throw new ObjectDisposedException(nameof(ChatPermissionCardCuiView));
            return _show ??= _host.ShowAsync(new CuiNativeScene(
                "chat.permission-card", "Permission", "Chat", ChatPermissionCardCuiDocument.Load(),
                _bindings, _bindings, ChatSpacePage.ImmediateReadinessInstance)
            { ThemePreference = _theme, IsPublicationCurrent = () => !_closing }, token);
        }
    }

    internal void Refresh()
    {
        Dispatcher.UIThread.VerifyAccess();
        _bindings.Refresh();
        IsVisible = !_closing && _bindings.HasCurrent;
    }

    internal Task CaptureOriginalActionSettlement()
    {
        Dispatcher.UIThread.VerifyAccess();
        Task<CuiSceneAvailability>? show;
        lock (_gate) show = _show;
        if (_closing || show is not { IsCompletedSuccessfully: true } || show.Result.State != CuiSceneAvailabilityState.Ready)
            throw new InvalidOperationException("The original permission card scene is unavailable.");
        return _host.CaptureOriginalActionSettlement(show);
    }

    /// <summary>Withdraw admission and publish the same child close before caller joins its originals.
    /// Closing never resolves or cancels the actual remediation implicitly.</summary>
    internal Task CloseAsync()
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            _closing = true;
            _bindings.Retire();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _close = CloseOriginalAsync(start.Task);
            start.SetResult();
            return _close;
        }
    }

    private async Task CloseOriginalAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var actual = _host.CloseOriginalAsync();
        // The guarded host owns and joins its exact original Show and loader action settlement.
        await actual.ConfigureAwait(false);
    }

    internal void Release()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_close is not { IsCompletedSuccessfully: true })
            throw new InvalidOperationException("The original permission card has not acknowledged retirement.");
        Content = null;
    }
}
