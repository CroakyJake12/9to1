using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Remote operations admitted against the selected device, explicit
/// execution location, capability and current scope grant. Loss of connection
/// leaves the outcome uncertain until the owning service confirms it, and
/// reconnect/execute never replays a completed action.</summary>
public sealed class RemoteOperationService : IRemoteOperationService
{
    private static readonly Dictionary<string, (string Domain, string Capability)> Kinds = new(StringComparer.Ordinal)
    {
        ["view-only"] = ("desktop", "desktop.view-only"),
        ["input-control"] = ("desktop", "desktop.input-control"),
        ["clipboard"] = ("desktop", "desktop.clipboard"),
        ["file-transfer"] = ("files", "files.file-transfer")
    };

    private static readonly string[] Outcomes = ["completed", "not-applied", "failed"];

    private readonly JsonState<RemoteOperationStore> _state;
    private readonly IDeviceScopeService _devices;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RemoteOperationService(string rootDirectory, IDeviceScopeService devices, IAuditService audit)
    {
        _state = new JsonState<RemoteOperationStore>(rootDirectory, "trust.remote-operations");
        _devices = devices;
        _audit = audit;
    }

    public async Task<RemoteOperationView> AdmitAsync(RemoteOperationRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.OperationId, nameof(request.OperationId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.SelectedDeviceId, nameof(request.SelectedDeviceId));
        V10Guard.Required(request.ExecutionLocation, nameof(request.ExecutionLocation));
        V10Guard.Required(request.Kind, nameof(request.Kind));
        V10Guard.Required(request.ScopeKind, nameof(request.ScopeKind));
        V10Guard.Required(request.ResourceOwner, nameof(request.ResourceOwner));
        V10Guard.NotNull(request.Payload, nameof(request.Payload));
        if (!Kinds.TryGetValue(request.Kind, out var capability))
        {
            throw V10Guard.Validation("remote.kind_invalid", "F-TRUST",
                "A remote operation kind must be view-only, input-control, clipboard or file-transfer.");
        }

        if (!string.Equals(request.ExecutionLocation, "device", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("remote.execution_location_invalid", "F-TRUST",
                "A remote operation must identify the selected device as its execution location.");
        }

        var existing = await _state.ReadAsync(state =>
            state.Operations.TryGetValue(request.OperationId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.Denied("remote.permission_denied", "F-TRUST",
                    "The remote operation belongs to another principal.", ctx.TraceId);
            }

            return existing with { Duplicate = true };
        }

        var decision = await _devices.AuthorizeAsync(
            new DeviceAccessRequest(request.SelectedDeviceId, capability.Domain, request.ScopeKind,
                request.ResourceOwner, capability.Capability),
            ctx,
            ct).ConfigureAwait(false);
        if (!decision.Allowed || decision.ScopeId is null)
        {
            throw V10Guard.Denied("remote.not_admitted", "F-TRUST",
                $"Remote operation not admitted: {decision.Reason}. {decision.Message}", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var admitted = await _state.MutateAsync(state =>
            {
                if (state.Operations.TryGetValue(request.OperationId, out var raced))
                {
                    return raced with { Duplicate = true };
                }

                var now = DateTimeOffset.UtcNow;
                var created = new RemoteOperationView(
                    request.OperationId,
                    ctx.Principal.PrincipalId,
                    request.TaskId,
                    request.SelectedDeviceId,
                    request.ExecutionLocation,
                    request.Kind,
                    capability.Capability,
                    request.ScopeKind,
                    request.ResourceOwner,
                    decision.ScopeId,
                    "admitted",
                    "pending",
                    Confirmed: false,
                    Duplicate: false,
                    null,
                    "Admitted against the selected device, explicit grant and separate capability.",
                    now,
                    now);
                state.Operations[created.OperationId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("remote.operation_admitted", ctx, admitted, admitted.State, ct).ConfigureAwait(false);
            return admitted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RemoteOperationView> ExecuteAsync(string operationId, IRemoteActionHandler handler,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.NotNull(handler, nameof(handler));
        var starting = await UpdateOwnedAsync(operationId, ctx, current =>
        {
            if (current.State is "completed" or "failed")
            {
                return current with { Duplicate = true };
            }

            if (current.State == "uncertain")
            {
                throw V10Guard.Conflict("remote.reconcile_required", "F-TRUST",
                    "Connection loss left this remote operation uncertain; reconcile with the owning service before retry.", ctx.TraceId);
            }

            if (current.State == "executing")
            {
                throw V10Guard.Conflict("remote.execution_in_progress", "F-TRUST",
                    "The remote operation is already executing.", ctx.TraceId);
            }

            return current with { State = "executing", Duplicate = false, UpdatedAt = DateTimeOffset.UtcNow };
        }, ct).ConfigureAwait(false);
        if (starting.Duplicate)
        {
            return starting;
        }

        try
        {
            var result = await handler.ExecuteAsync(starting, ctx, ct).ConfigureAwait(false);
            return await UpdateOwnedAsync(operationId, ctx, current =>
            {
                if (current.State is "completed" or "failed")
                {
                    return current;
                }

                return current with
                {
                    State = "completed",
                    Outcome = "completed",
                    Confirmed = true,
                    ResultSummary = result,
                    Message = "The owning service confirmed the remote action completed.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
            }, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            var uncertain = await UpdateOwnedAsync(operationId, ctx, current => current with
            {
                State = "uncertain",
                Outcome = "unknown",
                Confirmed = false,
                Message = "Connection loss left the outcome uncertain until reconciled with the owning service.",
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("remote.operation_uncertain", ctx, uncertain, "uncertain", ct).ConfigureAwait(false);
            return uncertain;
        }
    }

    public async Task<RemoteOperationView> ConnectionLostAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var view = await UpdateOwnedAsync(operationId, ctx, current =>
        {
            if (current.State is "completed" or "failed")
            {
                return current with { Duplicate = true };
            }

            if (current.State == "uncertain")
            {
                return current with { Duplicate = true };
            }

            return current with
            {
                State = "uncertain",
                Outcome = "unknown",
                Confirmed = false,
                Message = "Connection loss left the outcome uncertain until reconciled with the owning service.",
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("remote.connection_lost", ctx, view, view.State, ct).ConfigureAwait(false);
        return view;
    }

    public async Task<RemoteOperationView> ReconcileAsync(string operationId, string owningOutcome, string? detail,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        V10Guard.Required(owningOutcome, nameof(owningOutcome));
        if (!Outcomes.Contains(owningOutcome, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("remote.outcome_invalid", "F-TRUST",
                "Owning-service reconciliation outcome must be completed, not-applied or failed.");
        }

        var updated = await UpdateOwnedAsync(operationId, ctx, current =>
        {
            if (current.State != "uncertain")
            {
                throw V10Guard.Conflict("remote.not_uncertain", "F-TRUST",
                    "Only an uncertain remote operation requires owning-service reconciliation.", ctx.TraceId);
            }

            return owningOutcome switch
            {
                "completed" => current with
                {
                    State = "completed",
                    Outcome = "completed",
                    Confirmed = true,
                    ResultSummary = detail,
                    Message = "Reconciled with the owning service: the remote action completed.",
                    UpdatedAt = DateTimeOffset.UtcNow
                },
                "not-applied" => current with
                {
                    State = "admitted",
                    Outcome = "not-applied",
                    Confirmed = true,
                    ResultSummary = detail,
                    Message = "Reconciled with the owning service: the remote action was not applied.",
                    UpdatedAt = DateTimeOffset.UtcNow
                },
                _ => current with
                {
                    State = "failed",
                    Outcome = "failed",
                    Confirmed = true,
                    ResultSummary = detail,
                    Message = "Reconciled with the owning service: the remote action failed.",
                    UpdatedAt = DateTimeOffset.UtcNow
                }
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("remote.operation_reconciled", ctx, updated, owningOutcome, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<RemoteOperationView> ReconnectAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var view = await ReadOwnedAsync(operationId, ctx, ct).ConfigureAwait(false);
        if (view.State == "uncertain")
        {
            throw V10Guard.Conflict("remote.reconcile_required", "F-TRUST",
                "Connection loss left this remote operation uncertain; reconcile with the owning service before reconnecting.", ctx.TraceId);
        }

        var result = view with { Duplicate = view.State is "completed" or "failed" };
        await AuditAsync("remote.reconnected", ctx, result, result.State, ct).ConfigureAwait(false);
        return result;
    }

    public async Task<RemoteOperationView> InspectAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        return await ReadOwnedAsync(operationId, ctx, ct).ConfigureAwait(false);
    }

    private async Task<RemoteOperationView> ReadOwnedAsync(string operationId, RequestContext ctx, CancellationToken ct)
    {
        var view = await _state.ReadAsync(state =>
            state.Operations.TryGetValue(operationId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (view is null)
        {
            throw V10Guard.NotFound("remote.not_found", "F-TRUST", "The remote operation does not exist.");
        }

        if (!string.Equals(view.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("remote.permission_denied", "F-TRUST",
                "The remote operation belongs to another principal.", ctx.TraceId);
        }

        return view;
    }

    private async Task<RemoteOperationView> UpdateOwnedAsync(string operationId, RequestContext ctx,
        Func<RemoteOperationView, RemoteOperationView> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Operations.TryGetValue(operationId, out var current))
                {
                    throw V10Guard.NotFound("remote.not_found", "F-TRUST", "The remote operation does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("remote.permission_denied", "F-TRUST",
                        "The remote operation belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                state.Operations[operationId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, RemoteOperationView view, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(view.OperationId, view.PrincipalId, "remote.operation"), view.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class RemoteOperationStore
    {
        public Dictionary<string, RemoteOperationView> Operations { get; set; } = new(StringComparer.Ordinal);
    }
}
