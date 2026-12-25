using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 Haven host-menus, preferences
/// and responsive behaviour service.</summary>
internal sealed class V10HostMenusService
{
    private readonly V10FoundationService _foundation;

    public V10HostMenusService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<HavenHostMenusView> ApplyAsync(HavenHostMenusRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenHostMenus.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
