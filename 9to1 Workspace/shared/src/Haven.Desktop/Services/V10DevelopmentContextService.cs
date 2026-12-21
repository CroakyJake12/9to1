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

    /// <summary>Binds the existing product Dev project identity to the canonical
    /// Projects owner. The canonical BindProductProjectAsync is idempotent, uses
    /// the product ProjectId as the canonical project identity, preserves the
    /// product workspace/project revisions, root reference and destination, and
    /// creates no duplicate project record or access grant.</summary>
    public async Task<ProductProjectBindingReceipt> BindDevelopmentProjectAsync(
        string projectId, string projectRevision, string workspaceRevision, string name, string type,
        string rootRef, string destination, IReadOnlyList<string> targets, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var request = new ProductProjectBindingRequest(
            runtime.OwnerContext.Scope.WorkspaceId, workspaceRevision, projectId, projectRevision, name, type,
            rootRef, destination, targets);
        return await runtime.Projects.BindProductProjectAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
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
