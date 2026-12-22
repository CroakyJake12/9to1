using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical editable output cards, claim
/// evidence links and multi-item change tracking. Native structure, card
/// artifact distinctions, claim links/limitations and per-item change states
/// remain owned by IEditableOutputService.</summary>
internal sealed class V10EditableOutputService
{
    private readonly V10FoundationService _foundation;

    public V10EditableOutputService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<EditableOutputCardView> OpenEditableResultAsync(EditableOutputOpenRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.OpenEditableResultAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<EditableOutputCardView> OpenOutputCardAsync(string outputId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.OpenOutputCardAsync(outputId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<EditableOutputClaimLinkView> LinkClaimAsync(string outputId,
        EditableOutputEvidenceRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.LinkClaimAsync(outputId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<EditableOutputChangeSetView> StartChangeSetAsync(EditableOutputChangeSetRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.StartChangeSetAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<EditableOutputChangeSetView> OpenChangeSetAsync(string changeSetId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.OpenChangeSetAsync(changeSetId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<EditableOutputChangeItemView> RecordChangeResultAsync(string changeSetId, string itemId,
        EditableOutputChangeResultRequest result, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.EditableOutputs.RecordChangeResultAsync(changeSetId, itemId, result,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
