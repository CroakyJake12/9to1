using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 Assistant catalogue,
/// configuration, proactivity, lifecycle and secondary-conversation contracts.</summary>
internal sealed class V10AssistantService
{
    private readonly V10FoundationService _foundation;

    public V10AssistantService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<SpacesAssistantView> ApplyAsync(SpacesAssistantRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.SpacesAssistant.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
