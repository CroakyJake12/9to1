using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical development context. Context
/// identity, conversation placement, context pills, task header, existing
/// instructions/configuration and proposed-change review are owned by the shared
/// IDevelopmentContextService; this adapter owns no context, proposal or review
/// state.</summary>
internal sealed class V10DevelopmentContextService
{
    private readonly V10FoundationService _foundation;

    public V10DevelopmentContextService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<DevelopmentContextView> StartAsync(DevelopmentContextStartRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.StartAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    /// <summary>Registers the active product Build project in the canonical
    /// Projects owner so the canonical development context can resolve its
    /// project identity. Foundation currently has no idempotent bridge from a
    /// product Dev project identity (requested as R-0025); the canonical
    /// project carries the actual project name, type, destination, environment
    /// and targets, and its returned ProjectId is the context's project owner.</summary>
    public async Task<string> RegisterDevelopmentProjectAsync(string name, string type, string destination,
        string environment, IReadOnlyList<string> targets, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var receipt = await runtime.Projects.CreateAsync(new ProjectCreateRequest(
            name, type, destination, environment, true, targets), runtime.OwnerContext, token)
            .ConfigureAwait(false);
        return receipt.ProjectId;
    }

    public async Task<DevelopmentContextView?> TryInspectAsync(string contextId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        try
        {
            return await runtime.DevelopmentContexts.InspectAsync(contextId, runtime.OwnerContext, token)
                .ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Code == "development-context.not_found")
        {
            return null;
        }
    }

    public async Task<DevelopmentContextView> ProposeChangeAsync(string contextId,
        DevelopmentConfigChangeRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.ProposeChangeAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentReviewView> OpenReviewAsync(string contextId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentContexts.OpenReviewAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
