using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical V10 hub connected-project and Library
/// composition, opening, favourites, availability and search contracts.</summary>
internal sealed class V10LibraryService
{
    private readonly V10FoundationService _foundation;

    public V10LibraryService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<HavenLibraryView> ApplyAsync(HavenLibraryRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenLibrary.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
