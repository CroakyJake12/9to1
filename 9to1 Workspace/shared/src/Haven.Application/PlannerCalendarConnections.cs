using System.Collections.Concurrent;
using Haven.Core;

namespace Haven.Application;

/// <summary>One read projection of the same registered provider and persisted Planner account records.
/// No credentials or second connection store are retained by the presentation.</summary>
public sealed record PlannerCalendarProviderState(CalendarProviderKind Kind, bool IsConfigured, string ConfigurationStatus,
    IReadOnlyList<CalendarAccount> Accounts)
{
    public CalendarAccount? LatestAccount => Accounts.FirstOrDefault();
    public PlannerCalendarProviderStatus Status => PlannerCalendarConnections.Describe(IsConfigured, ConfigurationStatus, LatestAccount);
    public PlannerCalendarProviderStatus Describe(CalendarAccount account) =>
        PlannerCalendarConnections.Describe(IsConfigured, ConfigurationStatus, account);
}

public sealed record PlannerCalendarProviderStatus(CalendarSyncStatus SyncStatus, string Message,
    bool IsConfigured, bool IsConnected, bool RequiresReconnect, string Label);
public sealed record PlannerCalendarOperationResult(bool Succeeded, CalendarSyncStatus Status, string Message, bool SyncAttempted = false);

/// <summary>The shared calendar account workflow used by Planner and connected services. Existing
/// provider adapters still own OAuth, token storage, remote transport and sync conflict behavior.
/// Serialize operations for the same provider in this original repository/provider composition so a
/// foreground reconnect/disconnect cannot race a Planner background sync. View state stays with its caller.</summary>
public sealed class PlannerCalendarConnections(IPlannerRepository planner, ICalendarSyncProviderRegistry providers)
{
    private readonly ConcurrentDictionary<CalendarProviderKind, SemaphoreSlim> _operations = new();

    public async Task<IReadOnlyList<PlannerCalendarProviderState>> ReadAsync(CancellationToken token)
    {
        var accounts = await planner.GetCalendarAccountsAsync(token);
        return RegisteredProviders.Select(provider => provider with { Accounts = accounts.Where(account => account.Provider == provider.Kind)
            .OrderByDescending(account => account.UpdatedAt).ToArray() }).ToArray();
    }

    // A consumer gets data, never the transport handle. The owner is the only code in this workflow
    // that acquires provider operations from the registry.
    public IReadOnlyList<PlannerCalendarProviderState> RegisteredProviders => providers.Providers.OrderBy(provider => provider.Kind)
        .Select(provider => new PlannerCalendarProviderState(provider.Kind, provider.IsConfigured, provider.ConfigurationStatus, [])).ToArray();

    public static PlannerCalendarProviderStatus Describe(ICalendarSyncProvider provider, CalendarAccount? account) =>
        Describe(provider.IsConfigured, provider.ConfigurationStatus, account);

    public static PlannerCalendarProviderStatus Describe(bool configured, string configurationStatus, CalendarAccount? account)
    {
        var reconnect = account is { Status: CalendarSyncStatus.Error, StatusMessage: { } message } &&
            !string.IsNullOrWhiteSpace(message) && new[] { "connect again", "connected again", "session expired",
                "refresh token", "token refresh", "authorization expired" }
                .Any(text => message.Contains(text, StringComparison.OrdinalIgnoreCase));
        var status = account?.Status ?? (configured ? CalendarSyncStatus.Disconnected : CalendarSyncStatus.NotConfigured);
        var connected = account is not null && status is not (CalendarSyncStatus.NotConfigured or CalendarSyncStatus.Disconnected);
        var label = !configured ? "Not configured" : account is null ? "Disconnected" : status switch
        {
            CalendarSyncStatus.Ready => "Connected",
            CalendarSyncStatus.Syncing => "Syncing",
            CalendarSyncStatus.Offline => "Offline",
            CalendarSyncStatus.Error when reconnect => "Reconnect required",
            CalendarSyncStatus.Error => "Needs attention",
            _ => "Disconnected"
        };
        return new(status, account?.StatusMessage ?? configurationStatus, configured,
            connected, reconnect, label);
    }

    public Task<PlannerCalendarOperationResult> ConnectAsync(CalendarProviderKind kind, bool initialSync,
        Action<PlannerCalendarOperationResult>? progress, CancellationToken token) => InProviderAsync(kind, async provider =>
    {
        var authorization = await provider.ConnectAsync(token);
        var result = new PlannerCalendarOperationResult(authorization.Succeeded, authorization.Status, authorization.Message);
        progress?.Invoke(result);
        if (!authorization.Succeeded || !initialSync) return result;
        var latest = (await planner.GetCalendarAccountsAsync(token)).Where(account => account.Provider == kind)
            .OrderByDescending(account => account.UpdatedAt).FirstOrDefault();
        if (latest is null) return result;
        progress?.Invoke(new(false, CalendarSyncStatus.Syncing, "Running the initial calendar sync…"));
        var sync = await provider.SyncAsync(SyncRequest(latest.Id, true), token);
        result = FromSync(sync);
        progress?.Invoke(result);
        return result;
    }, token);

    /// <summary>Exact account targets cannot be changed by selecting a different provider or by
    /// reconnecting after a displayed row was captured. The compatibility caller may omit both
    /// account ID and revision to preserve its existing first-account manual sync behavior.</summary>
    public Task<PlannerCalendarOperationResult?> SyncAsync(CalendarProviderKind kind, Guid? accountId,
        DateTimeOffset? expectedUpdatedAt, CancellationToken token) => InProviderAsync<PlannerCalendarOperationResult?>(kind, async provider =>
    {
        var account = await ReadAccountAsync(kind, accountId, expectedUpdatedAt, token);
        if (account is null) return null;
        return FromSync(await provider.SyncAsync(SyncRequest(account.Id, false), token));
    }, token);

    /// <summary>The already permission-admitted Connection tool submits its exact bounded request
    /// rather than inheriting the UI's default window. This method does not issue tool permission.</summary>
    public async Task<CalendarSyncResult> SyncAdmittedWindowAsync(CalendarProviderKind kind, CalendarSyncRequest request,
        DateTimeOffset expectedUpdatedAt, CancellationToken token)
    {
        if (request.WindowEnd <= request.WindowStart || request.WindowEnd - request.WindowStart > TimeSpan.FromDays(366))
            throw new ArgumentException("Calendar Connection requests require a positive window of at most 366 days.");
        token.ThrowIfCancellationRequested();
        var provider = providers.Get(kind);
        var operation = _operations.GetOrAdd(kind, _ => new SemaphoreSlim(1, 1));
        // Do not queue a one-action-approved tool request behind an unrelated OAuth flow. A busy
        // provider refuses now so a later attempt must pass the original tool's permission checks again.
        if (!await operation.WaitAsync(0, token))
            return new(false, CalendarSyncStatus.Syncing, 0, 0, 0, 0, "Calendar provider is busy; retry with current approval.");
        try
        {
            var account = await ReadAccountAsync(kind, request.AccountId, expectedUpdatedAt, token);
            if (account is null || account.Status is CalendarSyncStatus.NotConfigured or CalendarSyncStatus.Disconnected)
                return new(false, CalendarSyncStatus.Disconnected, 0, 0, 0, 0, "Calendar account must be reconnected.");
            token.ThrowIfCancellationRequested();
            return await provider.SyncAsync(request, token);
        }
        finally { operation.Release(); }
    }

    public Task DisconnectAsync(CalendarProviderKind kind, Guid accountId, DateTimeOffset? expectedUpdatedAt,
        CancellationToken token) => InProviderAsync(kind, async provider =>
    {
        // The original transport deletes tokens by ID, so validate provider membership BEFORE it is called.
        var account = await ReadAccountAsync(kind, accountId, expectedUpdatedAt, token)
            ?? throw new InvalidOperationException("That calendar account changed. Refresh before disconnecting.");
        await provider.DisconnectAsync(account.Id, token);
        return true;
    }, token);

    /// <summary>Compatibility operation for the established provider-level legacy button only.
    /// Canonical account rows use DisconnectAsync with the exact displayed account.</summary>
    public Task DisconnectProviderAccountsAsync(CalendarProviderKind kind, CancellationToken token) =>
        InProviderAsync(kind, async provider =>
        {
            foreach (var account in (await planner.GetCalendarAccountsAsync(token)).Where(account => account.Provider == kind))
            {
                token.ThrowIfCancellationRequested();
                await provider.DisconnectAsync(account.Id, token);
            }
            return true;
        }, token);

    public async Task<string?> SyncDueAsync(Action<CalendarProviderKind, PlannerCalendarOperationResult>? progress,
        CancellationToken token)
    {
        var accounts = await planner.GetCalendarAccountsAsync(token);
        string? last = null;
        foreach (var account in accounts.Where(account => Due(account, DateTimeOffset.UtcNow)))
        {
            token.ThrowIfCancellationRequested();
            // Re-observe only the exact account once its provider lane is available; a completed
            // foreground sync or disconnect must not trigger a stale background send.
            var result = await InProviderAsync<PlannerCalendarOperationResult?>(account.Provider, async provider =>
            {
                var current = await ReadAccountAsync(account.Provider, account.Id, null, token);
                if (!provider.IsConfigured || current is null || !Due(current, DateTimeOffset.UtcNow)) return null;
                progress?.Invoke(provider.Kind, new(false, CalendarSyncStatus.Syncing, "Synchronising in the background…"));
                var sync = FromSync(await provider.SyncAsync(SyncRequest(current.Id, false), token));
                progress?.Invoke(provider.Kind, sync);
                return sync;
            }, token);
            if (result is not null) last = result.Message;
        }
        return last;
    }

    public Task<IReadOnlyList<CalendarConflict>> ReadConflictsAsync(CancellationToken token) =>
        planner.GetUnresolvedConflictsAsync(token);

    public async Task ResolveConflictAsync(CalendarConflict expected, CalendarConflictResolution resolution, CancellationToken token)
    {
        var current = (await planner.GetUnresolvedConflictsAsync(token)).SingleOrDefault(conflict => conflict.Id == expected.Id);
        if (current != expected) throw new InvalidOperationException("This calendar conflict changed. Refresh and review both versions again.");
        await planner.ResolveConflictAsync(expected.Id, resolution, DateTimeOffset.UtcNow, token);
    }

    private static bool Due(CalendarAccount account, DateTimeOffset now) =>
        account.Provider != CalendarProviderKind.Local && account.Status != CalendarSyncStatus.Disconnected &&
        (account.LastSyncedAt is null || account.LastSyncedAt <= now.AddMinutes(-5));

    private async Task<CalendarAccount?> ReadAccountAsync(CalendarProviderKind kind, Guid? id,
        DateTimeOffset? expectedUpdatedAt, CancellationToken token)
    {
        var account = (await planner.GetCalendarAccountsAsync(token))
            .FirstOrDefault(account => account.Provider == kind && (id is null || account.Id == id));
        if (expectedUpdatedAt is { } stamp && (account is null || account.UpdatedAt != stamp))
            throw new InvalidOperationException("That calendar account changed. Refresh and choose it again.");
        return account;
    }

    private async Task<T> InProviderAsync<T>(CalendarProviderKind kind, Func<ICalendarSyncProvider, Task<T>> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var provider = providers.Get(kind);
        var operation = _operations.GetOrAdd(kind, _ => new SemaphoreSlim(1, 1));
        await operation.WaitAsync(token);
        try { token.ThrowIfCancellationRequested(); return await action(provider); }
        finally { operation.Release(); }
    }

    private static CalendarSyncRequest SyncRequest(Guid account, bool full)
    {
        var now = DateTimeOffset.Now;
        return new(account, full, now.AddMonths(-1), now.AddMonths(12));
    }
    private static PlannerCalendarOperationResult FromSync(CalendarSyncResult result) =>
        new(result.Succeeded, result.Status, result.Message, SyncAttempted: true);
}
