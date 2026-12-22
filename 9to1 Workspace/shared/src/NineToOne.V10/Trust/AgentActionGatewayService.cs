using NineToOne.V10.Contracts;

namespace NineToOne.V10.Trust;

/// <summary>Explicit adapters for agent execution pathways. Every pathway normalises
/// its pathway metadata and delegates to the central ActionAuthorisation boundary;
/// none can bypass the independent review or execute a denied action.</summary>
public sealed class AgentActionGatewayService : IAgentActionGateway
{
    private static readonly AgentGatewayAdapter[] Adapters =
    [
        new("Blitz", "application.automation", "Blitz", true,
            "Graphical computer interaction; cannot approve the protected approval surface."),
        new("Freefall", "application.automation", "Freefall", true,
            "Freefall donor command bridge mapped to canonical typed Blitz actions."),
        new("Dulche", "ai.tool", "Dulche", true,
            "Dulche tool/inference work remains under the shared action boundary."),
        new("Terminal", "shell.command", "Terminal", true,
            "Terminal shells and compound commands are inspected as actual commands."),
        new("Automations", "automation.background", "Automations", true,
            "Scheduled/background automations carry the same review and authority."),
        new("MCP", "mcp.tool", "MCP", true,
            "MCP tools are untrusted capabilities unless explicitly granted and reviewed."),
        new("Browser", "browser", "Browser", true,
            "Browser automation cannot self-approve or bypass protected surfaces."),
        new("Subagent", "subagent.delegation", "Subagent", true,
            "Delegated agents inherit the narrower of parent and child authority."),
        new("Shell", "shell.command", "Shell", true,
            "Shell commands and pipelines are reviewed before execution."),
        new("PowerShell", "powershell", "PowerShell", true,
            "PowerShell commands/scripts are reviewed before execution."),
        new("Python", "python", "Python", true,
            "Python scripts and generated scripts are reviewed before execution."),
        new("Scheduled", "scheduled.background", "Scheduled", true,
            "Scheduled actions remain reviewable and revocable before they run.")
    ];

    private readonly IActionAuthorisationService _authorisation;

    public AgentActionGatewayService(IActionAuthorisationService authorisation)
    {
        _authorisation = authorisation;
    }

    public Task<ActionAuthorisationDecision> PrepareAsync(AgentActionGatewayRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var mapped = Map(request);
        return _authorisation.ReviewAsync(mapped, ctx, ct);
    }

    public Task<ActionAuthorisationDecision> ExecuteAsync(AgentActionGatewayRequest request,
        OperationEnvelope envelope, IOperationHandler handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(envelope, nameof(envelope));
        V10Guard.NotNull(handler, nameof(handler));
        var mapped = Map(request);
        return _authorisation.ExecuteReviewedAsync(mapped, envelope, handler, ctx, ct);
    }

    public Task<IReadOnlyList<AgentGatewayAdapter>> ListAdaptersAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return Task.FromResult<IReadOnlyList<AgentGatewayAdapter>>(Adapters);
    }

    private static ActionReviewRequest Map(AgentActionGatewayRequest request)
    {
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Pathway, nameof(request.Pathway));
        V10Guard.NotNull(request.Action, nameof(request.Action));
        V10Guard.NotNull(request.Policy, nameof(request.Policy));
        var adapter = Adapters.FirstOrDefault(a =>
            string.Equals(a.Pathway, request.Pathway.Trim(), StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
        {
            throw V10Guard.Validation("action-gateway.pathway_unknown", "F-TRUST",
                $"Execution pathway '{request.Pathway}' has no registered action-authorisation adapter.");
        }
        var action = request.Action;
        var normalizedCategory = string.IsNullOrWhiteSpace(action.Category) ||
            string.Equals(action.Category, "auto", StringComparison.OrdinalIgnoreCase)
            ? adapter.CanonicalCategory
            : action.Category.Trim();
        var toolName = string.IsNullOrWhiteSpace(action.ToolName)
            ? adapter.ToolName
            : action.ToolName.Trim();
        var mapped = action with
        {
            Category = normalizedCategory,
            ToolName = toolName,
            Pathway = adapter.Pathway
        };
        return new ActionReviewRequest(mapped, request.Policy,
            request.ReviewerAvailable, request.ApprovalRef ?? action.ApprovalRef ?? string.Empty,
            null, null, request.UntrustedInput, request.RecentActions);
    }
}
