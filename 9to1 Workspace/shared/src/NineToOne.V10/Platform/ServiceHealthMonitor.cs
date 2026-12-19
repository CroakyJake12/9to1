using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Actual service health states and a resource monitor that keeps
/// availability, current use, live throughput and last-request measurements
/// distinct. Missing telemetry is shown unavailable with its last known
/// freshness, and sample values are refused rather than presented as
/// measurements.</summary>
public sealed class ServiceHealthMonitor : IServiceHealthMonitor
{
    private static readonly string[] ServiceStates = ["starting", "ready", "degraded", "restarting", "stopped"];

    private readonly JsonState<ServiceHealthStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ServiceHealthMonitor(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<ServiceHealthStore>(rootDirectory, "platform.service-health");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ServiceHealthRecord> ReportHealthAsync(ServiceHealthInput input, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.ServiceId, nameof(input.ServiceId));
        V10Guard.Required(input.State, nameof(input.State));
        if (!ServiceStates.Contains(input.State, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("health.state_invalid", "F-PLAT",
                "A shared service health state must be starting, ready, degraded, restarting or stopped.");
        }

        await RequireAsync(ctx, "report service health", ct).ConfigureAwait(false);
        var record = new ServiceHealthRecord(
            input.ServiceId,
            input.State,
            input.Detail,
            input.ObservedAt ?? DateTimeOffset.UtcNow,
            "reported-service");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Services[record.ServiceId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("health.service_reported", ctx, "platform.service/" + record.ServiceId, record.State, ct).ConfigureAwait(false);
        return record;
    }

    public async Task<ServiceHealthRecord> InspectHealthAsync(string serviceId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(serviceId, nameof(serviceId));
        await RequireAsync(ctx, "inspect service health", ct).ConfigureAwait(false);
        var record = await _state.ReadAsync(state =>
            state.Services.TryGetValue(serviceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("health.service_not_registered", "F-PLAT",
                "The shared service has not reported an actual health state.");
        }

        return record;
    }

    public async Task<IReadOnlyList<ServiceHealthRecord>> ListHealthAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await RequireAsync(ctx, "list service health", ct).ConfigureAwait(false);
        return await _state.ReadAsync(state => state.Services.Values
            .OrderBy(item => item.ServiceId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
    }

    public async Task<ResourceMonitorView> ReportResourceAsync(ResourceTelemetryInput input, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.ResourceId, nameof(input.ResourceId));
        V10Guard.Required(input.Kind, nameof(input.Kind));
        if (input.SampleValue)
        {
            throw V10Guard.Validation("health.sample_not_measurement", "F-PLAT",
                "Sample values are not measurements and are never presented as resource telemetry.");
        }

        if (input.AvailableUnits < 0 || input.InUseUnits < 0 ||
            input.LiveThroughputPerSecond < 0 || input.LastRequestMilliseconds < 0)
        {
            throw V10Guard.Validation("health.measurement_invalid", "F-PLAT",
                "Resource availability, use, throughput and last-request measurements cannot be negative.");
        }

        if (input.AvailableUnits is not null && input.InUseUnits is not null &&
            input.InUseUnits > input.AvailableUnits)
        {
            throw V10Guard.Validation("health.measurement_invalid", "F-PLAT",
                "Current use cannot exceed the available resource units.");
        }

        await RequireAsync(ctx, "report resource telemetry", ct).ConfigureAwait(false);
        var observedAt = input.ObservedAt ?? DateTimeOffset.UtcNow;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var view = await _state.MutateAsync(state =>
            {
                state.Resources.TryGetValue(input.ResourceId, out var previous);
                var availabilityObservedAt = input.AvailableUnits is null ? previous?.AvailabilityObservedAt : observedAt;
                var useObservedAt = input.InUseUnits is null ? previous?.UseObservedAt : observedAt;
                var throughputObservedAt = input.LiveThroughputPerSecond is null ? previous?.ThroughputObservedAt : observedAt;
                var lastRequestObservedAt = input.LastRequestMilliseconds is null ? previous?.LastRequestObservedAt : observedAt;
                var missing = new List<string>();
                if (input.AvailableUnits is null) missing.Add("availability");
                if (input.InUseUnits is null) missing.Add("use");
                if (input.LiveThroughputPerSecond is null) missing.Add("throughput");
                if (input.LastRequestMilliseconds is null) missing.Add("last-request");
                var missingKnown = new List<DateTimeOffset>();
                if (input.AvailableUnits is null && availabilityObservedAt is not null) missingKnown.Add(availabilityObservedAt.Value);
                if (input.InUseUnits is null && useObservedAt is not null) missingKnown.Add(useObservedAt.Value);
                if (input.LiveThroughputPerSecond is null && throughputObservedAt is not null) missingKnown.Add(throughputObservedAt.Value);
                if (input.LastRequestMilliseconds is null && lastRequestObservedAt is not null) missingKnown.Add(lastRequestObservedAt.Value);
                var freshness = missing.Count == 0
                    ? "current"
                    : missingKnown.Count == 0
                        ? "none"
                        : "last-known:" + missingKnown.Max().ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
                var updated = new ResourceMonitorView(
                    input.ResourceId,
                    input.Kind,
                    input.AvailableUnits is null ? "unavailable" : "measured",
                    input.AvailableUnits,
                    availabilityObservedAt,
                    input.InUseUnits is null ? "unavailable" : "measured",
                    input.InUseUnits,
                    useObservedAt,
                    input.LiveThroughputPerSecond is null ? "unavailable" : "measured",
                    input.LiveThroughputPerSecond,
                    throughputObservedAt,
                    input.LastRequestMilliseconds is null ? "unavailable" : "measured",
                    input.LastRequestMilliseconds,
                    input.LastRequestMilliseconds is null ? null : input.LastRequestId,
                    input.LastRequestMilliseconds is null ? null : input.LastRequestAt,
                    lastRequestObservedAt,
                    freshness,
                    missing.Count == 0 ? null : string.Join(',', missing),
                    SampleValuesExcluded: true,
                    observedAt);
                state.Resources[updated.ResourceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync("health.resource_reported", ctx, "platform.resource/" + view.ResourceId,
                view.Freshness, ct).ConfigureAwait(false);
            return view;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ResourceMonitorView> InspectResourceAsync(string resourceId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(resourceId, nameof(resourceId));
        await RequireAsync(ctx, "inspect resource telemetry", ct).ConfigureAwait(false);
        var view = await _state.ReadAsync(state =>
            state.Resources.TryGetValue(resourceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (view is null)
        {
            throw V10Guard.NotFound("health.resource_not_registered", "F-PLAT",
                "The resource has not reported telemetry to the resource monitor.");
        }

        return view;
    }

    public async Task<IReadOnlyList<ResourceMonitorView>> ListResourcesAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await RequireAsync(ctx, "list resource telemetry", ct).ConfigureAwait(false);
        return await _state.ReadAsync(state => state.Resources.Values
            .OrderBy(item => item.ResourceId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(RequestContext ctx, string action, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "platform.monitor", V10Contract.Version,
                new ResourceRef("health", ctx.Principal.PrincipalId, "platform"), ctx.Scope, ["use"],
                EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("health.permission_denied", "F-PLAT",
                $"The principal is not authorised to {action}.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string target, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(target, ctx.Principal.PrincipalId, "platform.health"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ServiceHealthStore
    {
        public Dictionary<string, ServiceHealthRecord> Services { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ResourceMonitorView> Resources { get; set; } = new(StringComparer.Ordinal);
    }
}
