using System.Globalization;
using Haven.Application;

namespace HavenOS.Home.PermissionsTrustNotifications;

/// <summary>One permission-related record supplied by the platform audit owner for the same
/// original local profile. The source owns no V10 store and never invents a receipt.</summary>
public sealed record HomePermissionAuditRecord(
    string EventId,
    DateTimeOffset Timestamp,
    string ActorId,
    string ActorDisplayName,
    string Action,
    string TargetId,
    string Outcome,
    string Severity,
    string Summary);

/// <summary>Reads the platform audit rows already visible to this original local owner.</summary>
public delegate Task<IReadOnlyList<HomePermissionAuditRecord>> HomePermissionAuditReader(
    CancellationToken cancellationToken);

/// <summary>Projects the existing permission journal into Home Events. It owns no event store
/// and exposes only requests bound to the same original local profile as this Home session.</summary>
public sealed class HomePermissionActivitySource(HomePermissionTrustService permissions,
    IAuthenticatedResourceActorSource actors, AuthenticatedResourceActor originalActor,
    HomePermissionAuditReader? platformAudit = null)
    : IHomeActivitySource, IHomeActivityAuthorization
{
    public string SourceId => "home.permissions";

    private async Task RequireActorAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (await actors.GetCurrentAsync(token).ConfigureAwait(false) != originalActor)
            throw new HomeFeatureProviderException("HomeProfileChanged", "Reopen Home to view activity for the current profile.", false);
        token.ThrowIfCancellationRequested();
    }

    public async Task<IReadOnlyList<HomeActivityEvent>> ReadAsync(HomeEventsQuery query, CancellationToken cancellationToken)
    {
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        if (query.SourceApp is not null && query.SourceApp != SourceId) return [];
        var result = new List<HomeActivityEvent>();
        var offset = 0;
        do
        {
            var snapshot = await permissions.GetSnapshotAsync(offset, 500, cancellationToken).ConfigureAwait(false);
            foreach (var entry in snapshot.RecentAuditEvents)
            {
                if (entry.RequestId is not { } requestId || query.From is { } from && entry.Timestamp < from ||
                    query.To is { } to && entry.Timestamp > to) continue;
                var request = await permissions.ReadRequestObservationAsync(requestId, cancellationToken).ConfigureAwait(false);
                if (request?.Impact.ResourceBinding?.OriginalActor != originalActor || entry.CallerId != request.Caller.CallerId)
                    continue;
                var severity = entry.RequestState is HomePermissionRequestState.Failed or HomePermissionRequestState.PartiallyCompleted
                    ? "error" : entry.RequestState is HomePermissionRequestState.Denied or HomePermissionRequestState.Blocked ? "warning" : "info";
                result.Add(new HomeActivityEvent(entry.AuditId, entry.Timestamp, SourceId, entry.Kind.ToString(),
                    entry.CallerId, request.Caller.DisplayName,
                    [new HomeDeepLink(HomeRoute.Permissions, SourceId, requestId, TargetRouteId: HomeFeatureRouteIds.Permissions)],
                    severity, "permission", $"{request.Caller.DisplayName}: {request.Scope.ActionName} · {entry.Kind}", requestId));
            }
            if (snapshot.ContinuationToken is null) break;
            if (!int.TryParse(snapshot.ContinuationToken, NumberStyles.None, CultureInfo.InvariantCulture, out var next) || next <= offset)
                throw new HomeFeatureProviderException("ActivityPaginationInvalid", "Permission activity could not be read completely.");
            offset = next;
        } while (true);
        if (platformAudit is not null)
        {
            var records = await platformAudit(cancellationToken).ConfigureAwait(false);
            foreach (var record in records)
            {
                if (string.IsNullOrWhiteSpace(record.EventId) || string.IsNullOrWhiteSpace(record.Action) ||
                    string.IsNullOrWhiteSpace(record.TargetId) || string.IsNullOrWhiteSpace(record.Outcome) ||
                    string.IsNullOrWhiteSpace(record.Summary) || record.Timestamp == default ||
                    query.From is { } from && record.Timestamp < from ||
                    query.To is { } to && record.Timestamp > to) continue;
                var severity = record.Severity is "warning" or "error" or "info" ? record.Severity : "info";
                var display = string.IsNullOrWhiteSpace(record.ActorDisplayName) ? record.ActorId : record.ActorDisplayName;
                result.Add(new HomeActivityEvent(record.EventId, record.Timestamp, SourceId, record.Action,
                    string.IsNullOrWhiteSpace(record.ActorId) ? null : record.ActorId, display,
                    [new HomeDeepLink(HomeRoute.Permissions, SourceId, record.TargetId,
                        TargetRouteId: HomeFeatureRouteIds.Permissions)],
                    severity, "permission", record.Summary));
            }
        }
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<HomeActivityEvent?> GetByIdAsync(string eventId, CancellationToken cancellationToken) =>
        (await ReadAsync(new HomeEventsQuery(), cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(item => item.EventId == eventId);

    public async Task<bool> CanReadAsync(HomeActivityEvent activity, CancellationToken cancellationToken)
    {
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        if (activity.SourceApp != SourceId) return false;
        if (activity.RequestId is { } requestId)
        {
            var request = await permissions.ReadRequestObservationAsync(requestId, cancellationToken).ConfigureAwait(false);
            await RequireActorAsync(cancellationToken).ConfigureAwait(false);
            return request?.Impact.ResourceBinding?.OriginalActor == originalActor && request.Caller.CallerId == activity.ActorIdentity;
        }
        // Platform audit rows are actor-bound by the V10 audit query on the same original local
        // profile; only permission-deep-linked receipts supplied by that reader are readable.
        if (platformAudit is null || activity.Category != "permission" ||
            string.IsNullOrWhiteSpace(activity.EventType) || string.IsNullOrWhiteSpace(activity.EventId) ||
            activity.Objects.Count != 1 || activity.Objects[0] is not { } link ||
            link.Destination != HomeRoute.Permissions || link.OwnerApp != SourceId ||
            link.TargetRouteId != HomeFeatureRouteIds.Permissions) return false;
        await RequireActorAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
