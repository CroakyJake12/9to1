using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical Work document context. Active-item
/// conversation and document/selection pills, non-destructive proposed edits in
/// editor/difference view, original-location inspection and continued Spaces
/// conversation are owned by IWorkDocumentContextService.</summary>
internal sealed class V10WorkDocumentContextService
{
    private readonly V10FoundationService _foundation;

    public V10WorkDocumentContextService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<WorkDocumentContextView> StartAsync(WorkDocumentContextStartRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.WorkDocumentContexts.StartAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<WorkDocumentContextView> OpenAsync(string contextId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.WorkDocumentContexts.OpenAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<WorkDocumentEditView> ProposeEditAsync(string contextId,
        WorkDocumentEditRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.WorkDocumentContexts.ProposeEditAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<WorkDocumentInspectionView> InspectAtOriginalLocationAsync(string contextId,
        string editId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.WorkDocumentContexts.InspectAtOriginalLocationAsync(contextId, editId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<WorkDocumentContextView> ContinueInSpacesAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.WorkDocumentContexts.ContinueInSpacesAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
