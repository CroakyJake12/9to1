using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Plan;

internal sealed partial class PlannerWorkspace
{
    private IReadOnlyList<PlannerCalendarProviderState> _providerStates = [];
    private IReadOnlyList<CalendarConflict> _calendarConflicts = [];
    private ProviderTarget? _providerDisconnect;
    private sealed record ProviderTarget(CalendarProviderKind Kind, Guid? AccountId, DateTimeOffset? UpdatedAt);

    private async Task RefreshConnectionsAsync(CancellationToken token)
    {
        var states = await _calendarConnections.ReadAsync(token);
        var conflicts = await _calendarConnections.ReadConflictsAsync(token);
        token.ThrowIfCancellationRequested();
        if (!_active) return;
        _providerStates = states;
        _calendarConflicts = conflicts;
        if (_providerDisconnect is { } pending && !_providerStates.Any(state => state.Kind == pending.Kind &&
            state.Accounts.Any(account => account.Id == pending.AccountId && account.UpdatedAt == pending.UpdatedAt)))
            _providerDisconnect = null;
    }

    private void PresentConnections()
    {
        if (_section != "Connections")
        {
            Set("providerRows", Array.Empty<Row>());
            Set("conflictRows", Array.Empty<Row>());
            Set("noConflicts", false);
            return;
        }
        var rows = new List<Row>();
        foreach (var state in _providerStates)
        {
            var provider = state;
            if (!provider.IsConfigured && provider.Accounts.Count == 0) continue;
            var name = ServiceConnectionItemViewModel.ServiceName(provider.Kind);
            var status = state.Status;
            rows.Add(new Row
            {
                ["id"] = $"provider-{provider.Kind}", ["target"] = new ProviderTarget(provider.Kind, null, null),
                ["title"] = name,
                ["detail"] = provider.IsConfigured ? ServiceConnectionItemViewModel.RequestedAccess(provider.Kind)
                    : provider.ConfigurationStatus,
                ["status"] = status.Label,
                ["isProvider"] = provider.IsConfigured, ["connect"] = provider.IsConfigured && _providerDisconnect is null,
                ["isAccount"] = false, ["sync"] = false, ["disconnect"] = false, ["confirming"] = false
            });
            foreach (var account in state.Accounts)
            {
                var accountStatus = provider.Describe(account);
                var target = new ProviderTarget(provider.Kind, account.Id, account.UpdatedAt);
                var confirming = _providerDisconnect == target;
                rows.Add(new Row
                {
                    ["id"] = $"account-{account.Id:D}", ["target"] = target,
                    ["title"] = account.DisplayName,
                    ["detail"] = (account.LastSyncedAt is { } date ? $"Last synced {date.LocalDateTime:g}" : "Never synced") +
                        " · " + accountStatus.Message,
                    ["status"] = accountStatus.Label, ["isProvider"] = false, ["connect"] = false,
                    ["isAccount"] = true, ["sync"] = provider.IsConfigured && accountStatus.IsConnected &&
                        !accountStatus.RequiresReconnect && _providerDisconnect is null,
                    ["disconnect"] = accountStatus.IsConnected && _providerDisconnect is null, ["confirming"] = confirming
                });
            }
        }
        Set("accountIntro", _providerStates.Any(state => state.IsConfigured)
            ? "Calendar and mail share one account. Review the requested permissions before signing in."
            : "Account sign-in is unavailable on this device. You can still use your local calendars.");
        Set("providerRows", rows.ToArray());
        Set("conflictRows", _calendarConflicts.Select(conflict =>
        {
            var view = new CalendarConflictItemViewModel(conflict);
            return new Row { ["id"] = conflict.Id, ["target"] = conflict.Id, ["title"] = view.Title,
                ["detected"] = view.Detected, ["haven"] = view.HavenVersion, ["provider"] = view.ProviderVersion };
        }).ToArray());
        Set("noConflicts", _calendarConflicts.Count == 0);
    }

    private async Task ConnectionActionAsync(string action, object? parameter, CancellationToken token)
    {
        if (action == "ProviderCancelDisconnect")
        {
            _providerDisconnect = null;
            PresentConnections();
            return;
        }
        if (action.StartsWith("Conflict", StringComparison.Ordinal) && parameter is Guid conflictId)
        {
            if (_providerDisconnect is not null) throw new InvalidOperationException("Finish or cancel the account confirmation first.");
            var conflict = _calendarConflicts.SingleOrDefault(item => item.Id == conflictId) ?? throw Changed();
            var resolution = action switch
            {
                "ConflictKeepHaven" => CalendarConflictResolution.KeepHaven,
                "ConflictKeepProvider" => CalendarConflictResolution.KeepProvider,
                "ConflictDuplicate" => CalendarConflictResolution.Duplicate,
                _ => throw Changed()
            };
            await _calendarConnections.ResolveConflictAsync(conflict, resolution, token);
            await RefreshAsync(token);
            Notice(resolution switch
            {
                CalendarConflictResolution.KeepHaven => "Kept 9to1's version; it will be sent on the next calendar sync.",
                CalendarConflictResolution.KeepProvider => "Kept the calendar provider's version.",
                _ => "Kept the provider version and saved the 9to1 edit as a private local copy."
            });
            return;
        }
        if (parameter is not ProviderTarget target ||
            _providerStates.SingleOrDefault(state => state.Kind == target.Kind) is not { } provider)
            throw Changed();
        var account = provider.Accounts.SingleOrDefault(item => item.Id == target.AccountId && item.UpdatedAt == target.UpdatedAt);
        if (action == "ProviderConnect" && target.AccountId is null && provider.IsConfigured && _providerDisconnect is null)
        {
            var result = await _calendarConnections.ConnectAsync(target.Kind, true, update => Notice(update.Message), token);
            await RefreshAsync(token);
            Notice(result.Message);
            return;
        }
        if (account is null) throw Changed();
        var status = provider.Describe(account);
        if (action == "ProviderSync" && _providerDisconnect is null && status.IsConfigured && status.IsConnected && !status.RequiresReconnect)
        {
            var result = await _calendarConnections.SyncAsync(target.Kind, account.Id, account.UpdatedAt, token);
            await RefreshAsync(token);
            Notice(result?.Message ?? "Connect this account before synchronising.");
        }
        else if (action == "ProviderDisconnect" && _providerDisconnect is null && status.IsConnected)
        {
            _providerDisconnect = target;
            PresentConnections();
        }
        else if (action == "ProviderConfirmDisconnect" && _providerDisconnect == target && status.IsConnected)
        {
            _providerDisconnect = null;
            PresentConnections();
            await _calendarConnections.DisconnectAsync(target.Kind, account.Id, account.UpdatedAt, token);
            await RefreshAsync(token);
            Notice("Calendar account disconnected. Local calendar data is retained.");
        }
        else throw Changed();
    }
}
