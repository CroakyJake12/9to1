using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical Haven active-work continuation and
/// interruption state. Listing, opening, returning and closing are all owned by
/// the shared IHavenActiveWorkService; this adapter owns no work state.</summary>
internal sealed class V10HavenActiveWorkService
{
    private readonly V10FoundationService _foundation;

    public V10HavenActiveWorkService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<IReadOnlyList<HavenActiveWorkView>> ListAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenActiveWork.ListAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenActiveWorkView> OpenAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenActiveWork.OpenAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenActiveWorkView> ReturnToAppAsync(string workId, string appId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenActiveWork.ReturnToAppAsync(workId, appId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenActiveWorkView> CloseViewAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenActiveWork.CloseViewAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
