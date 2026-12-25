using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical Haven browser address-row,
/// browser content, tools, inspector and New Tab sidebar foundation services.
/// This adapter owns no browser state; every operation calls the shared runtime
/// with the runtime owner context.</summary>
internal sealed class V10HavenBrowserService
{
    private readonly V10FoundationService _foundation;

    public V10HavenBrowserService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<HavenAddressRowView> ApplyAddressRowAsync(
        HavenAddressRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenAddressRow.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserView> ApplyBrowserContentAsync(
        HavenBrowserRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContent.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserToolsView> ApplyBrowserToolsAsync(
        HavenBrowserToolsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserTools.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenInspectorView> ApplyInspectorAsync(
        HavenInspectorRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenInspector.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenNewTabSidebarView> ApplyNewTabSidebarAsync(
        HavenNewTabSidebarRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenNewTabSidebar.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
