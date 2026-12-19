using System.Diagnostics;
using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Trusted live time awareness: resolves the authenticated session/device
/// or configured user timezone with explicit UTC fallback, produces fresh
/// read-only snapshots for tool dispatch and model turns, and keeps monotonic
/// elapsed timing separate from explicit wall-clock durable deadlines.</summary>
public sealed class LiveTimeService : ILiveTimeService
{
    private static readonly string[] RouteKinds = ["local", "remote", "embedded-app"];

    private readonly JsonState<LiveTimeStore> _state;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LiveTimeService(string rootDirectory, Func<DateTimeOffset>? clock = null)
    {
        _state = new JsonState<LiveTimeStore>(rootDirectory, "intel.live-time");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<TimeSnapshot> CaptureAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var now = _clock();
        var sessionKey = SessionKey(ctx);
        var userKey = UserKey(ctx);
        var stored = await _state.ReadAsync(state => new StoredZones(
            sessionKey is not null && state.SessionTimeZones.TryGetValue(sessionKey, out var sessionZone) ? sessionZone : null,
            state.UserTimeZones.TryGetValue(userKey, out var userZone) ? userZone : null), ct).ConfigureAwait(false);

        string provenance;
        string? fallbackReason = null;
        var fallback = false;
        TimeZoneInfo? zone = null;
        string? unavailableZone = null;
        if (!string.IsNullOrWhiteSpace(stored.SessionZone))
        {
            if (TryFindZone(stored.SessionZone, out var sessionZone))
            {
                zone = sessionZone;
                provenance = "authenticated-session:" + stored.SessionZone;
            }
            else
            {
                unavailableZone = stored.SessionZone;
                provenance = "fallback:UTC";
            }
        }
        else if (!string.IsNullOrWhiteSpace(stored.UserZone))
        {
            if (TryFindZone(stored.UserZone, out var userZone))
            {
                zone = userZone;
                provenance = "configured-user:" + stored.UserZone;
            }
            else
            {
                unavailableZone = stored.UserZone;
                provenance = "fallback:UTC";
            }
        }
        else
        {
            provenance = "fallback:UTC";
        }

        if (unavailableZone is not null)
        {
            fallback = true;
            fallbackReason = $"Configured timezone '{unavailableZone}' is unavailable in this runtime; explicit UTC fallback used instead of assuming the inference server timezone.";
        }
        else if (zone is null)
        {
            fallback = true;
            fallbackReason = "No authenticated session/device timezone or configured user timezone is available; explicit UTC fallback used instead of assuming the inference server timezone.";
        }

        zone ??= TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var localIso = local.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
        var offset = local.ToString("zzz", CultureInfo.InvariantCulture);
        var weekday = local.ToString("dddd", CultureInfo.InvariantCulture);
        var utcInstant = now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        return new TimeSnapshot(
            localIso,
            offset,
            weekday,
            zone.Id,
            utcInstant,
            now.ToUnixTimeSeconds(),
            provenance,
            "system-utc",
            fallback,
            fallbackReason,
            ReadOnly: true,
            "tools.get_current_time",
            HistoricalMessagesIncluded: false,
            "trusted-current-time");
    }

    public async Task<TimeSnapshot> CaptureForToolAsync(OperationEnvelope operation, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.NotNull(operation, nameof(operation));
        if (!string.Equals(operation.CapabilityId, "tools.get_current_time", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("time.tool_capability_mismatch", "F-INTEL",
                "The live time snapshot is only returned by the registered read-only tools.get_current_time capability.");
        }

        return await CaptureAsync(ctx, ct).ConfigureAwait(false);
    }

    public async Task<TimeZonePreference> SetSessionTimeZoneAsync(string timeZoneId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(timeZoneId, nameof(timeZoneId));
        if (string.IsNullOrWhiteSpace(ctx.SessionId))
        {
            throw V10Guard.Validation("time.session_required", "F-INTEL",
                "An authenticated session or device is required to set a session timezone.");
        }

        var zone = RequireZone(timeZoneId);
        var key = SessionKey(ctx)!;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.SessionTimeZones[key] = zone.Id;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new TimeZonePreference(zone.Id, "authenticated-session", ctx.Principal.PrincipalId, ctx.SessionId!,
            ctx.Scope.DeviceId ?? string.Empty, ctx.Scope.WorkspaceId, Explicit: true);
    }

    public async Task<TimeZonePreference> SetUserTimeZoneAsync(string timeZoneId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(timeZoneId, nameof(timeZoneId));
        var zone = RequireZone(timeZoneId);
        var key = UserKey(ctx);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.UserTimeZones[key] = zone.Id;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new TimeZonePreference(zone.Id, "configured-user", ctx.Principal.PrincipalId,
            ctx.SessionId ?? string.Empty, ctx.Scope.DeviceId ?? string.Empty, ctx.Scope.WorkspaceId, Explicit: true);
    }

    public async Task<TimeRouteDeclaration> DeclareRouteAsync(TimeRouteDeclaration route, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(route, nameof(route));
        V10Guard.Required(route.RouteId, nameof(route.RouteId));
        V10Guard.Required(route.Kind, nameof(route.Kind));
        if (!RouteKinds.Contains(route.Kind, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("time.route_kind_invalid", "F-INTEL",
                "An inference route kind must be local, remote or embedded-app.");
        }

        var declared = route with { Kind = route.Kind };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Routes[declared.RouteId] = declared;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return declared;
    }

    public async Task<TimeTurnContext> InjectTurnContextAsync(string turnId, string routeId,
        string? resumedObjectiveId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(turnId, nameof(turnId));
        V10Guard.Required(routeId, nameof(routeId));
        var route = await _state.ReadAsync(state =>
            state.Routes.TryGetValue(routeId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (route is null)
        {
            throw V10Guard.NotFound("time.route_unknown", "F-INTEL", "The model inference route is not registered.");
        }

        if (!route.SupportsTimeContext)
        {
            throw V10Guard.Unsupported("time.route_unsupported", "F-INTEL",
                $"Missing support remains visible: the {route.Kind} route '{route.RouteId}' does not support trusted current-time context.");
        }

        var snapshot = await CaptureAsync(ctx, ct).ConfigureAwait(false);
        var context = new TimeTurnContext(
            turnId,
            ctx.Principal.PrincipalId,
            ctx.SessionId ?? string.Empty,
            route.RouteId,
            route.Kind,
            string.IsNullOrWhiteSpace(resumedObjectiveId) ? null : resumedObjectiveId,
            Resumed: !string.IsNullOrWhiteSpace(resumedObjectiveId),
            snapshot,
            Injected: true,
            "trusted-current-time",
            HistoricalMessagesIncluded: false,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Turns[turnId] = context;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return context;
    }

    public async Task<TimeTurnContext> InspectTurnContextAsync(string turnId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(turnId, nameof(turnId));
        var context = await _state.ReadAsync(state =>
            state.Turns.TryGetValue(turnId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (context is null)
        {
            throw V10Guard.NotFound("time.turn_not_found", "F-INTEL", "The model turn time context does not exist.");
        }

        if (!string.Equals(context.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("time.turn_permission_denied", "F-INTEL",
                "The model turn time context belongs to another principal.", ctx.TraceId);
        }

        return context;
    }

    public Task<IReadOnlyList<TimeZoneOffsetObservation>> ObserveOffsetsAsync(string timeZoneId,
        IReadOnlyList<DateTimeOffset> instants, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(timeZoneId, nameof(timeZoneId));
        V10Guard.NotNull(instants, nameof(instants));
        var zone = RequireZone(timeZoneId);
        var observations = instants.Select(instant =>
        {
            var local = TimeZoneInfo.ConvertTime(instant, zone);
            return new TimeZoneOffsetObservation(
                zone.Id,
                instant.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                local.ToString("zzz", CultureInfo.InvariantCulture),
                zone.IsDaylightSavingTime(instant));
        }).ToArray();
        return Task.FromResult<IReadOnlyList<TimeZoneOffsetObservation>>(observations);
    }

    public MonotonicMark StartMonotonicTimer() =>
        new(Stopwatch.GetTimestamp(), Stopwatch.Frequency, "Stopwatch.GetTimestamp");

    public ElapsedMeasurement MeasureElapsed(MonotonicMark start)
    {
        V10Guard.NotNull(start, nameof(start));
        var end = Stopwatch.GetTimestamp();
        var elapsed = (double)(end - start.Ticks) * 1000.0 / start.Frequency;
        return new ElapsedMeasurement(start.Ticks, end, start.Frequency, Math.Max(0, elapsed),
            "monotonic:" + start.Source, WallClockUsed: false);
    }

    public async Task<DurableDeadline> DeclareDeadlineAsync(string deadlineId, DateTimeOffset wallClockInstant,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deadlineId, nameof(deadlineId));
        var deadline = new DurableDeadline(
            deadlineId,
            ctx.Principal.PrincipalId,
            wallClockInstant,
            wallClockInstant.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
            ExplicitWallClock: true,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Deadlines[deadlineId] = deadline;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return deadline;
    }

    public async Task<DurableDeadline> InspectDeadlineAsync(string deadlineId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deadlineId, nameof(deadlineId));
        var deadline = await _state.ReadAsync(state =>
            state.Deadlines.TryGetValue(deadlineId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (deadline is null)
        {
            throw V10Guard.NotFound("time.deadline_not_found", "F-INTEL", "The durable deadline does not exist.");
        }

        if (!string.Equals(deadline.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("time.deadline_permission_denied", "F-INTEL",
                "The durable deadline belongs to another principal.", ctx.TraceId);
        }

        return deadline;
    }

    private static string? SessionKey(RequestContext ctx)
    {
        if (string.IsNullOrWhiteSpace(ctx.SessionId))
        {
            return null;
        }

        return string.Join('|', "session", ctx.Principal.PrincipalId, ctx.Scope.TenantId, ctx.Scope.WorkspaceId,
            ctx.Scope.DeviceId ?? string.Empty, ctx.SessionId);
    }

    private static string UserKey(RequestContext ctx) =>
        string.Join('|', "user", ctx.Principal.PrincipalId, ctx.Scope.TenantId, ctx.Scope.WorkspaceId);

    private static TimeZoneInfo RequireZone(string timeZoneId)
    {
        if (!TryFindZone(timeZoneId, out var zone))
        {
            throw V10Guard.Validation("time.invalid_zone", "F-INTEL",
                $"'{timeZoneId}' is not an available IANA timezone identifier in this runtime.");
        }

        return zone;
    }

    private static bool TryFindZone(string timeZoneId, out TimeZoneInfo zone)
    {
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.Utc;
            return false;
        }
    }

    private sealed record StoredZones(string? SessionZone, string? UserZone);

    private sealed class LiveTimeStore
    {
        public Dictionary<string, string> SessionTimeZones { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> UserTimeZones { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, TimeRouteDeclaration> Routes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, TimeTurnContext> Turns { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, DurableDeadline> Deadlines { get; set; } = new(StringComparer.Ordinal);
    }
}
