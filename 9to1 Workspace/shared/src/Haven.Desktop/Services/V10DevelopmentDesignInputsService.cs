using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical development design inputs: Visual
/// Planning, In-Depth Plan, Ping Pong exchange, accepted designs and
/// implementation changes/decision blocks. Every proposal, source, revision,
/// handover, accepted requirement and blocked dependent-work decision is owned
/// by the shared IDevelopmentDesignInputsService; this adapter owns no design
/// state.</summary>
internal sealed class V10DevelopmentDesignInputsService
{
    private readonly V10FoundationService _foundation;

    public V10DevelopmentDesignInputsService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<DevelopmentDesignInputsView> OpenDesignViewAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.OpenDesignViewAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> SelectVisualInterfaceProposalAsync(string contextId,
        DevelopmentVisualInterfaceProposalRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.SelectVisualInterfaceProposalAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> RecordInDepthPlanAsync(string contextId,
        DevelopmentInDepthPlanRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.RecordInDepthPlanAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> RetainPingPongSourceAsync(string contextId,
        DevelopmentPingPongSourceRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.RetainPingPongSourceAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> AcceptDesignAsync(string contextId,
        DevelopmentDesignAcceptanceRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.AcceptDesignAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentImplementationChangeView> RecordImplementationChangeAsync(string contextId,
        DevelopmentImplementationChangeRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.RecordImplementationChangeAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentDesignInputsView> ResolveDesignDecisionAsync(string contextId, string changeId,
        string resolution, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.ResolveDesignDecisionAsync(contextId, changeId, resolution,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentVisualPlanningDetailView> OpenVisualPlanningDetailAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.OpenVisualPlanningDetailAsync(contextId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentVisualPlanningDetailView> SaveVisualPlanningNotesAsync(string contextId,
        DevelopmentVisualPlanningNotesRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.SaveVisualPlanningNotesAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentGenerativeUiStudyView> OpenGenerativeUiStudyAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.OpenGenerativeUiStudyAsync(contextId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentPingPongDetailView> OpenPingPongDetailAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.OpenPingPongDetailAsync(contextId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentPingPongHandoverView> HandOverToAgentAsync(string contextId,
        DevelopmentPingPongHandoverRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentDesignInputs.HandOverToAgentAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
