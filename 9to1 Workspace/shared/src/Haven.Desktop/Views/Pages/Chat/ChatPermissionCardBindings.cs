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
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    private static readonly (string Command, string Key, string[] Aliases)[] Known =
    [
        ("permission.cancel", "Cancel", ["Deny", "Cancel"]),
        ("permission.approve-once", "ApproveOnce", ["Allow Once", "Approve once"]),
        ("permission.allow-conversation", "AllowConversation", ["Allow in this Thread", "Allow for this conversation"]),
        ("permission.always-allow", "AlwaysAllow", ["Always Allow", "Always allow"])
    ];

    // Each rendered publication gets a fresh stable Repeat key. The runtime's
    // live action parameter resolves in that exact row scope after its start gate,
    // so an old/retired row cannot resolve a newer permission request.
    private sealed record CardRow(string Key, ChatPermissionPresentation Presentation,
        IReadOnlyDictionary<string, ChatPermissionIntent> Intents);
    private readonly Func<ChatPermissionPresentation?> _current;
    private readonly Func<ChatPermissionIntent, CancellationToken, Task> _resolve;
    private CardRow? _published;
    private CardRow? _inFlight;
    private volatile bool _retired;

    internal ChatPermissionCardBindings(Func<ChatPermissionPresentation?> current,
        Func<ChatPermissionIntent, CancellationToken, Task> resolve)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private CardRow? Current => !_retired && _published is { } row &&
        ReferenceEquals(row.Presentation, _current()) ? row : null;
    internal bool HasCurrent => Current is not null;

    internal void Refresh()
    {
        var next = _retired ? null : _current();
        if (ReferenceEquals(next, _published?.Presentation)) return;
        _inFlight = null;
        _published = null;
        if (next is not null)
        {
            var issued = new Dictionary<string, ChatPermissionIntent>(StringComparer.Ordinal);
            foreach (var known in Known)
                if (next.Actions.FirstOrDefault(action => known.Aliases.Any(alias => action.Equals(alias, StringComparison.OrdinalIgnoreCase))) is { } declared)
                    issued.Add(known.Command, new(next, declared));
            _published = new(Guid.NewGuid().ToString("N"), next,
                new System.Collections.ObjectModel.ReadOnlyDictionary<string, ChatPermissionIntent>(issued));
        }
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    internal void Retire() => _retired = true;

    public bool TryGetValue(string path, out object? value)
    {
        var row = Current;
        switch (path)
        {
            case "PermissionCardVisible": value = row is not null; return true;
            case "PermissionCard.Rows": value = row is null ? Array.Empty<CardRow>() : new[] { row }; return true;
            default: value = null; return false;
        }
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (Current is not { } row || !ReferenceEquals(item, row))
        { value = null; return false; }
        var request = row.Presentation;
        switch (path)
        {
            case "Key": value = row.Key; return true;
            case "Title": value = request.Title; return true;
            case "Explanation": value = request.Explanation; return true;
            case "CanRespond": value = CanRespond(row); return true;
        }
        foreach (var known in Known)
        {
            var intent = row.Intents.GetValueOrDefault(known.Command);
            if (path == $"{known.Key}Visible") { value = intent is not null; return true; }
            if (path == $"{known.Key}Intent") { value = intent; return true; }
        }
        value = null;
        return false;
    }

    private bool CanRespond(CardRow row) => row.Presentation.CanRespond && !ReferenceEquals(_inFlight, row);
    public bool TrySetValue(string path, object? value) => false;
    public bool TrySetItemValue(object item, string path, object? value) => false;
    public bool? IsActionAvailable(string command) =>
        Current is { } row && CanRespond(row) && row.Intents.ContainsKey(command);

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Current is not { } row || !CanRespond(row) || parameter is not ChatPermissionIntent intent ||
            !row.Intents.TryGetValue(command, out var issued) || !ReferenceEquals(issued, intent) ||
            !ReferenceEquals(row.Presentation, intent.Presentation))
            return ValueTask.FromException(new InvalidOperationException("This permission card action is no longer available. Review the current request."));
        // Do not admit two choices from the same visible publication while the actual
        // owning action is still being admitted/resolved, even before it hides the card.
        _inFlight = row;
        return new ValueTask(ResolveOriginalAsync(row, intent, cancellationToken));
    }

    private async Task ResolveOriginalAsync(CardRow row, ChatPermissionIntent intent, CancellationToken token)
    {
        try
        {
            Notify();
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Current, row))
                throw new InvalidOperationException("This permission card action is no longer available. Review the current request.");
            await _resolve(intent, token);
        }
        finally
        {
            // A replacement row's independent admission must never be cleared by the
            // old action's completion. The authoritative owner controls whether the same
            // presentation remains current after an unsuccessful admission.
            if (ReferenceEquals(_inFlight, row))
            {
                _inFlight = null;
                if (ReferenceEquals(Current, row)) Notify();
            }
        }
    }
}
