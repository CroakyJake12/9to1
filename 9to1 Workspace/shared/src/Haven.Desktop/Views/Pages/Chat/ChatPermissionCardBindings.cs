using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Presentation of an observed request, including its actual owner receipt. This
/// is not a permission grant. Each caller must revalidate its own original on resolution.</summary>
internal sealed record ChatPermissionPresentation(Guid RequestId, string Title, string Explanation,
    IReadOnlyList<string> Actions, bool CanRespond, object OwnerReceipt)
{
    internal static bool IsInlinePermission(RemediationRequest request) =>
        request.Id != Guid.Empty && (request.Type is RemediationType.PermissionRequest or RemediationType.Confirmation);

    internal static bool IsWaiting(RemediationRequest request) =>
        request.State is RemediationState.Waiting or RemediationState.InProgress or RemediationState.Suspended;
}

/// <summary>One issued action from the same currently mounted native permission card.</summary>
internal sealed record ChatPermissionIntent(ChatPermissionPresentation Presentation, string Action);

/// <summary>Single binding/action owner for the native inline permission presentation in
/// ordinary and Team Chat. The original resolution owner remains responsible for authority.
/// An action string, arbitrary request GUID or stale rendered control alone grants nothing.</summary>
internal sealed class ChatPermissionCardBindings : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, INotifyPropertyChanged
{
    private static readonly (string Command, string Key, string Label)[] Known =
    [
        ("permission.approve-once", "ApproveOnce", "Approve once"),
        ("permission.allow-conversation", "AllowConversation", "Allow for this conversation"),
        ("permission.always-allow", "AlwaysAllow", "Always allow"),
        ("permission.cancel", "Cancel", "Cancel")
    ];

    private readonly Func<ChatPermissionPresentation?> _current;
    private readonly Func<ChatPermissionIntent, CancellationToken, Task> _resolve;
    private ChatPermissionPresentation? _published;
    private readonly Dictionary<string, ChatPermissionIntent> _issued = new(StringComparer.Ordinal);
    private volatile bool _retired;

    internal ChatPermissionCardBindings(Func<ChatPermissionPresentation?> current,
        Func<ChatPermissionIntent, CancellationToken, Task> resolve)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private ChatPermissionPresentation? Current => !_retired &&
        ReferenceEquals(_published, _current()) ? _published : null;
    internal bool HasCurrent => Current is not null;

    internal void Refresh()
    {
        var next = _retired ? null : _current();
        if (ReferenceEquals(next, _published)) return;
        _issued.Clear();
        _published = next;
        if (next is not null)
            foreach (var known in Known)
                if (next.Actions.FirstOrDefault(action => action.Equals(known.Label, StringComparison.OrdinalIgnoreCase)) is { } declared)
                    _issued.Add(known.Command, new(next, declared));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    internal void Retire() => _retired = true;

    public bool TryGetValue(string path, out object? value)
    {
        var request = Current;
        switch (path)
        {
            case "PermissionCardVisible": value = request is not null; return true;
            case "PermissionCard.Title": value = request?.Title ?? string.Empty; return true;
            case "PermissionCard.Explanation": value = request?.Explanation ?? string.Empty; return true;
            case "PermissionCard.CanRespond": value = request?.CanRespond == true; return true;
        }
        foreach (var known in Known)
        {
            var intent = request is null ? null : _issued.GetValueOrDefault(known.Command);
            if (path == $"PermissionCard.{known.Key}Visible") { value = intent is not null; return true; }
            if (path == $"PermissionCard.{known.Key}Intent") { value = intent; return true; }
        }
        value = null;
        return false;
    }

    public bool TrySetValue(string path, object? value) => false;
    public bool? IsActionAvailable(string command) =>
        Current is { CanRespond: true } && _issued.ContainsKey(command);

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsActionAvailable(command) != true || parameter is not ChatPermissionIntent intent ||
            !_issued.TryGetValue(command, out var issued) || !ReferenceEquals(issued, intent) ||
            !ReferenceEquals(Current, intent.Presentation))
            return ValueTask.FromException(new InvalidOperationException("This permission card action is no longer available. Review the current request."));
        return new ValueTask(_resolve(intent, cancellationToken));
    }
}
