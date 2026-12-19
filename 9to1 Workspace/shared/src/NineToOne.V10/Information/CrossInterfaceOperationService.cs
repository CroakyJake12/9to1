using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Routes UI control, agent and Automation calls through the same
/// canonical typed editing operation and maps outcomes to the UI states
/// saved/pending/conflicted/unavailable, enforcing host-mode, Data review
/// and publication prerequisites for every interface.</summary>
public sealed class CrossInterfaceOperationService : ICrossInterfaceOperationService
{
    private static readonly string[] Interfaces = ["ui-control", "agent", "automation"];
    private static readonly string[] HostModes = ["edit", "suggest", "view"];

    private readonly ITypedOperationService _typed;
    private readonly IAuditService _audit;

    public CrossInterfaceOperationService(ITypedOperationService typed, IAuditService audit)
    {
        _typed = typed;
        _audit = audit;
    }

    public async Task<CrossInterfaceOperationResult> ExecuteAsync(CrossInterfaceOperationRequest request,
        IOperationHandler handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Interface, nameof(request.Interface));
        V10Guard.NotNull(request.Operation, nameof(request.Operation));
        if (!Interfaces.Contains(request.Interface, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("cross.interface_invalid", "F-INFO",
                "Typed operations must come from a UI control, agent or Automation interface.");
        }

        var hostMode = string.IsNullOrWhiteSpace(request.HostMode) ? "edit" : request.HostMode;
        if (!HostModes.Contains(hostMode, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("cross.host_mode_invalid", "F-INFO",
                "The host mode must be edit, suggest or view.");
        }

        var operation = request.Operation;
        if (hostMode != "edit")
        {
            return await RejectAsync(request, operation, "host-mode-restricted", "unavailable",
                $"The host mode '{hostMode}' does not permit this editing operation; the alternative interface cannot bypass the restriction.",
                ctx, ct).ConfigureAwait(false);
        }

        if (request.DataMutation && !request.Reviewed)
        {
            return await RejectAsync(request, operation, "review-required", "pending",
                "This Data mutation requires review before applying; an alternative interface cannot bypass the review requirement.",
                ctx, ct).ConfigureAwait(false);
        }

        if (request.RequiresPublication && string.IsNullOrWhiteSpace(request.PublicationContract))
        {
            return await RejectAsync(request, operation, "publication-required", "pending",
                "The publication contract is required before applying this operation; an alternative interface cannot bypass publication.",
                ctx, ct).ConfigureAwait(false);
        }

        var result = await _typed.ExecuteAsync(operation, handler, ctx, ct).ConfigureAwait(false);
        var mapped = result.Outcome switch
        {
            "completed" => "saved",
            "accepted" => "pending",
            "conflict" => "conflicted",
            _ => "unavailable"
        };
        var mappedResult = new CrossInterfaceOperationResult(
            request.Interface,
            result.OperationId,
            result.ActionId,
            result.Outcome,
            mapped,
            result.Acceptance,
            result.TransportAck,
            result.JobId,
            result.ResultingRevision,
            result.ResultingResources,
            result.ConfirmedEffects,
            result.Message,
            DateTimeOffset.UtcNow);
        await AuditAsync("cross.operation", ctx, operation, mappedResult.Interface, mappedResult.Outcome, mapped, ct).ConfigureAwait(false);
        return mappedResult;
    }

    private async Task<CrossInterfaceOperationResult> RejectAsync(CrossInterfaceOperationRequest request,
        TypedOperationRequest operation, string outcome, string uiState, string message,
        RequestContext ctx, CancellationToken ct)
    {
        var targets = operation.Targets.Select(target => target.WithoutRevision()).ToArray();
        var rejected = new CrossInterfaceOperationResult(
            request.Interface,
            operation.OperationId,
            operation.ActionId,
            outcome,
            uiState,
            "rejected",
            "acknowledged",
            JobId: null,
            ResultingRevision: null,
            ResultingResources: [],
            ConfirmedEffects: [],
            message,
            DateTimeOffset.UtcNow);
        await AuditAsync("cross.operation", ctx, operation, rejected.Interface, outcome, uiState, ct).ConfigureAwait(false);
        _ = targets;
        return rejected;
    }

    private async Task AuditAsync(string action, RequestContext ctx, TypedOperationRequest operation,
        string interfaceKind, string outcome, string uiState, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                operation.Targets.Count > 0 ? operation.Targets[0].WithoutRevision() : new ResourceRef(operation.OperationId, ctx.Principal.PrincipalId, "typed.operation"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>
                {
                    ["interface"] = interfaceKind,
                    ["uiState"] = uiState
                }),
            ctx,
            ct).ConfigureAwait(false);
    }
}
