namespace NineToOne.V10.Contracts;

/// <summary>Explicit gateway adapter contract for every agent-capable execution pathway.
/// Pathways normalise their actual proposed operations into the central independent
/// ActionAuthorisation boundary and execute only allowed/approved actions.</summary>
public sealed record AgentActionGatewayRequest(
    string Pathway,
    ProposedAgentAction Action,
    ActionAuthorisationPolicy Policy,
    bool ReviewerAvailable = true,
    string? ApprovalRef = null,
    string? UntrustedInput = null,
    IReadOnlyList<ProposedAgentAction>? RecentActions = null);

public sealed record AgentGatewayAdapter(
    string Pathway,
    string CanonicalCategory,
    string ToolName,
    bool SupportsExecution,
    string Description);

public interface IAgentActionGateway
{
    Task<ActionAuthorisationDecision> PrepareAsync(AgentActionGatewayRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<ActionAuthorisationDecision> ExecuteAsync(AgentActionGatewayRequest request,
        OperationEnvelope envelope, IOperationHandler handler, RequestContext ctx, CancellationToken ct = default);
    Task<IReadOnlyList<AgentGatewayAdapter>> ListAdaptersAsync(RequestContext ctx, CancellationToken ct = default);
}
