using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical contextual-agent registration,
/// activation, lease release and host-close lifecycle. No agent state,
/// capability grant or resource lease is owned by this adapter.</summary>
internal sealed class V10ContextualAgentService
{
    private readonly V10FoundationService _foundation;

    public V10ContextualAgentService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<IReadOnlyList<ContextualAgentRuntimeView>> ListAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ContextualAgents.ListAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ContextualAgentRuntimeView> ActivateAsync(ContextualAgentRuntimeView agent,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ContextualAgents.ActivateAsync(agent.AgentId,
            new ContextualAgentStartRequest(agent.EntryPoint, agent.ActiveWorkspaceId ?? agent.InstalledWorkspaceId),
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ContextualAgentRuntimeView> StopAsync(string agentId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ContextualAgents.StopAsync(agentId, "Stopped from Settings contextual agents",
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ContextualAgentHostCloseReceipt> CloseHostAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ContextualAgents.CloseHostAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
