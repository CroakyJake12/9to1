using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 Assistant catalogue Team message
/// visibility presentation contract.</summary>
internal sealed class V10TeamVisibilityService
{
    private readonly V10FoundationService _foundation;
    public V10TeamVisibilityService(V10FoundationService foundation) => _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    public async Task<SpacesTeamVisibilityView> ApplyAsync(SpacesTeamVisibilityRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.SpacesTeamVisibility.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
