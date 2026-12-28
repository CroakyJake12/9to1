using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Binds the inline Chat permission card to the current remediation request and its real actions.</summary>
public sealed class ChatPermissionCardBindings : ICuiWritableBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
{
    private readonly Func<RemediationRequest?> _request;
    private readonly Func<string, CancellationToken, Task> _resolve;

    public ChatPermissionCardBindings(
        Func<RemediationRequest?> request,
        Func<string, CancellationToken, Task> resolve)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public bool TryGetValue(string path, out object? value)
    {
        var request = _request();
        switch (path)
        {
            case "PermissionCardVisible": value = request is not null; return true;
            case "PermissionCard.Title": value = request?.Title ?? string.Empty; return true;
            case "PermissionCard.Explanation": value = request?.Explanation ?? string.Empty; return true;
            case "PermissionCard.CanRespond": value = request is
                { State: RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended }; return true;
            default: value = null; return false;
        }
    }

    public bool TrySetValue(string path, object? value) => false;

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        var action = command switch
        {
            "permission.approve-once" => "Approve once",
            "permission.allow-conversation" => "Allow for this conversation",
            "permission.always-allow" => "Always allow",
            "permission.cancel" => "Cancel",
            _ => throw new InvalidOperationException($"Chat permission command '{command}' is not owned by this binding.")
        };
        return new ValueTask(_resolve(action, cancellationToken));
    }
}
