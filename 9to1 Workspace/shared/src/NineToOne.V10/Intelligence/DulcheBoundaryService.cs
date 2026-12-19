using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Shared Dulche request/agent/tool/model boundary. Applications submit
/// scoped work through the owning app's declared action rule; Guardian and source
/// permissions still govern execution. Tool work dispatches through the canonical
/// tool registry; actual runtime state is reported through this boundary.</summary>
public sealed class DulcheBoundaryService : IDulcheBoundaryService
{
    private static readonly string[] RuntimeStates = ["running", "completed", "failed", "cancelled"];

    private readonly JsonState<DulcheBoundaryStore> _state;
    private readonly IPlatformHost _platformHost;
    private readonly IPermissionAuthority _permissions;
    private readonly IToolRegistry _tools;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DulcheBoundaryService(
        string rootDirectory,
        IPlatformHost platformHost,
        IPermissionAuthority permissions,
        IToolRegistry tools,
        IAuditService audit)
    {
        _state = new JsonState<DulcheBoundaryStore>(rootDirectory, "intel.dulche-boundary");
        _platformHost = platformHost;
        _permissions = permissions;
        _tools = tools;
        _audit = audit;
    }

    public async Task<DulcheWorkState> SubmitAsync(DulcheWorkRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.WorkId, nameof(request.WorkId));
        V10Guard.Required(request.ApplicationId, nameof(request.ApplicationId));
        V10Guard.Required(request.ThreadId, nameof(request.ThreadId));
        V10Guard.Required(request.ActionId, nameof(request.ActionId));
        V10Guard.NotNull(request.Arguments, nameof(request.Arguments));
        if (request.RequiredCapabilities.Count == 0)
        {
            throw V10Guard.Validation("dulche.capabilities_required", "F-INTEL", "Dulche work must identify its required capabilities.");
        }

        var source = request.Source.WithoutRevision();
        var app = await _platformHost.FindApplicationAsync(request.ApplicationId, ctx, ct).ConfigureAwait(false);
        if (app is null)
        {
            throw V10Guard.NotFound("dulche.app_not_registered", "F-INTEL", "The submitting application is not registered.");
        }

        var action = app.Actions?.FirstOrDefault(item =>
            string.Equals(item.ActionId, request.ActionId, StringComparison.Ordinal) &&
            string.Equals(item.ResourceType, source.Type, StringComparison.Ordinal));
        if (action is null)
        {
            throw V10Guard.Validation("dulche.action_not_declared", "F-INTEL",
                "The owning application does not declare this action for the source resource type.");
        }

        if (action.RequiredCapabilities.Any(capability => !request.RequiredCapabilities.Contains(capability, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("dulche.capability_missing", "F-INTEL",
                "The scoped work does not declare the capabilities required by the owning application action.");
        }

        var argumentsDigest = V10Hashing.Sha256(request.Arguments);
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version, source,
                ctx.Scope, ["read"], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            var refused = new DulcheWorkState(request.WorkId, ctx.Principal.PrincipalId, request.ApplicationId,
                request.ThreadId, source, request.ActionId, argumentsDigest, "denied", "refused",
                request.ToolId, request.ModelRouteId, "not-started", null, "source-permission-denied",
                "The work is not permitted for this source.", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            await SaveAsync(refused, "dulche.work_refused", ct).ConfigureAwait(false);
            await AuditAsync("dulche.work_refused", ctx, source, refused.State, ct).ConfigureAwait(false);
            return refused;
        }

        var modelExecution = string.IsNullOrWhiteSpace(request.ModelRouteId) ? "not-requested" : "routed";
        if (!string.IsNullOrWhiteSpace(request.ToolId))
        {
            var tools = await _tools.DiscoverAsync(request.ToolId, source, ctx, ct).ConfigureAwait(false);
            if (!tools.Any(tool => string.Equals(tool.CapabilityId, request.ToolId, StringComparison.Ordinal)))
            {
                throw V10Guard.NotFound("dulche.tool_unavailable", "F-INTEL", "The requested Dulche tool is not available to this application work.");
            }

            var tool = tools.First(item => string.Equals(item.CapabilityId, request.ToolId, StringComparison.Ordinal));
            var operation = new OperationEnvelope(
                request.WorkId,
                ctx.Principal,
                tool.CapabilityId,
                tool.Version,
                source,
                request.Source.Revision,
                ctx.Scope,
                EffectClass.LocalWrite,
                request.WorkId,
                null,
                argumentsDigest,
                request.ActionId,
                RiskClass.Medium,
                ctx.SessionId,
                request.ThreadId);
            var dispatch = await _tools.InvokeAsync(operation, request.Arguments, ctx, ct).ConfigureAwait(false);
            var completed = dispatch.Receipt.State == OperationState.Committed;
            var state = new DulcheWorkState(
                request.WorkId,
                ctx.Principal.PrincipalId,
                request.ApplicationId,
                request.ThreadId,
                source,
                request.ActionId,
                argumentsDigest,
                completed ? "completed" : "failed",
                completed ? "completed" : "failed",
                request.ToolId,
                request.ModelRouteId,
                modelExecution,
                dispatch.Data,
                completed ? null : dispatch.Receipt.Error?.Code ?? "tool-dispatch-failed",
                completed ? "The Dulche tool work completed through the shared boundary." : "The Dulche tool work did not complete.",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);
            await SaveAsync(state, "dulche.work_dispatched", ct).ConfigureAwait(false);
            await AuditAsync("dulche.work_dispatched", ctx, source, state.State, ct).ConfigureAwait(false);
            return state;
        }

        var running = new DulcheWorkState(
            request.WorkId,
            ctx.Principal.PrincipalId,
            request.ApplicationId,
            request.ThreadId,
            source,
            request.ActionId,
            argumentsDigest,
            "running",
            "running",
            request.ToolId,
            request.ModelRouteId,
            modelExecution,
            null,
            null,
            "The Dulche work is running; the application can observe its actual runtime state.",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        await SaveAsync(running, "dulche.work_submitted", ct).ConfigureAwait(false);
        await AuditAsync("dulche.work_submitted", ctx, source, running.State, ct).ConfigureAwait(false);
        return running;
    }

    public async Task<DulcheWorkState> InspectAsync(string workId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        return await ReadOwnedAsync(workId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<DulcheWorkState> ReportRuntimeAsync(string workId, string state, string? resultSummary,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(state, nameof(state));
        if (!RuntimeStates.Contains(state, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("dulche.state_invalid", "F-INTEL", "Reported Dulche runtime state must be running, completed, failed or cancelled.");
        }

        var existing = await ReadOwnedAsync(workId, ctx, ct).ConfigureAwait(false);
        if (existing.State is "denied" || existing.RuntimeState == "refused")
        {
            throw V10Guard.Conflict("dulche.work_refused", "F-INTEL", "Refused Dulche work cannot report an executing runtime state.", ctx.TraceId);
        }

        var updated = await UpdateAsync(workId, current => current with
        {
            State = state,
            RuntimeState = state,
            ResultSummary = resultSummary ?? current.ResultSummary,
            ErrorCode = state == "failed" ? "runtime-failed" : current.ErrorCode,
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("dulche.runtime_reported", ctx, updated.Source, updated.RuntimeState, ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<DulcheWorkState> ReadOwnedAsync(string workId, RequestContext ctx, CancellationToken ct)
    {
        var state = await _state.ReadAsync(persisted => persisted.Works.TryGetValue(workId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (state is null)
        {
            throw V10Guard.NotFound("dulche.work_not_found", "F-INTEL", "The Dulche work does not exist.");
        }

        if (!string.Equals(state.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("dulche.work_permission_denied", "F-INTEL", "The Dulche work belongs to another principal.", ctx.TraceId);
        }

        return state;
    }

    private async Task<DulcheWorkState> UpdateAsync(string workId, Func<DulcheWorkState, DulcheWorkState> update,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Works.TryGetValue(workId, out var current))
                {
                    throw V10Guard.NotFound("dulche.work_not_found", "F-INTEL", "The Dulche work does not exist.");
                }

                var updated = update(current);
                persisted.Works[workId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SaveAsync(DulcheWorkState state, string action, CancellationToken ct)
    {
        _ = action;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                persisted.Works[state.WorkId] = state;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class DulcheBoundaryStore
    {
        public Dictionary<string, DulcheWorkState> Works { get; set; } = new(StringComparer.Ordinal);
    }
}
