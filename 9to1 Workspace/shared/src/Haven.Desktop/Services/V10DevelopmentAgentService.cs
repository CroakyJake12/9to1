using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the development contextual-agent placement,
/// context targets, permission level, Spaces continuation, design inputs and
/// write boundaries owned by canonical IDevelopmentContextService and
/// IDevelopmentDesignInputsService.</summary>
internal sealed class V10DevelopmentAgentService
{
    private readonly V10FoundationService _foundation;

    public V10DevelopmentAgentService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<DevelopmentContextView> StartContextAsync(DevelopmentContextStartRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.StartAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentContextView> InspectContextAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.InspectAsync(contextId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentAgentPlacementView> OpenAgentPlacementAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.OpenAgentPlacementAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentAgentPlacementView> AddAgentContextTargetsAsync(string contextId,
        IReadOnlyList<DevelopmentAgentContextTargetInput> targets, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.AddAgentContextTargetsAsync(contextId, targets,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentAgentPlacementView> SelectAgentPermissionLevelAsync(string contextId,
        string permissionLevel, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.SelectAgentPermissionLevelAsync(contextId, permissionLevel,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentAgentPlacementView> OpenInSpacesAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.OpenInSpacesAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentAgentWriteBoundaryView> CheckDataWriteAsync(string contextId,
        DevelopmentDataAgentWriteRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.CheckDataWriteAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentStackAgentWriteResult> CheckStackWriteAsync(string contextId,
        DevelopmentStackAgentWriteRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.CheckStackWriteAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> OpenDesignInputsAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.OpenDesignViewAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
