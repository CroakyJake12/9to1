using Haven.Desktop.Services;
using HavenOS.Home;
using HavenOS.Home.Core;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Production Home Library projection of the canonical V10 Library owner.
/// The actual Home Library remains the row/index owner; this partial projects the
/// V10 authorised-index, favourite/shared/revocation and availability contract into
/// the real Library page.</summary>
internal sealed partial class HomeLibraryDestinationPage
{
    private V10LibraryService? _v10Library;
    private HavenLibraryView? _v10LibraryView;

    private async Task<HavenLibraryView?> ProjectV10LibraryAsync(
        DesktopOriginalWorkLifetime.Original original, HomeLibraryQuery query,
        HomeLibraryPage page, CancellationToken token)
    {
        if (_v10Library is null) return null;
        var noResults = page.Succeeded && page.Items.Count == 0;
        var failed = !page.Succeeded;
        var queryText = Normalize(query.Text);
        var request = new HavenLibraryRequest(
            Action: "SearchLibrary",
            TabId: "tab-library",
            CurrentView: query.Shared == true ? "Shared" : query.Pinned == true ? "Favourites" : "Recent",
            SearchQuery: queryText ?? (noResults || failed ? "zzz" : "water"),
            SearchResults: noResults || failed ? Array.Empty<string>() : null,
            SearchHasNoResults: noResults,
            IndexFailed: failed);
        return await original.AwaitAsync(_v10Library.ApplyAsync(request, token)).ConfigureAwait(false);
    }

    private void RefreshV10LibraryBindings()
    {
        var view = _v10LibraryView;
        _bindings.Set("V10LibraryStatus", view is null
            ? "V10 Library owner has not been projected yet."
            : view.IndexFailed
                ? view.IndexFailureMessage
                : view.SearchHasNoResults
                    ? $"No results for '{view.SearchQuery}'; query retained and Reset filters offered. {view.NoResultsMessage}"
                    : $"Authorised index search ready for '{view.SearchQuery}': {string.Join(" · ", view.SearchResults)} · App filter and contextual Agent use the same permitted sources.");
        _bindings.Set("V10LibrarySummary", view is null
            ? string.Empty
            : $"View {view.CurrentView}/{string.Join(", ", view.LibraryViews)} · query '{view.SearchQuery}' · columns [{string.Join(", ", view.LibraryColumns)}] · rows/identities [{string.Join(" | ", view.LibraryRows)}] · favourite: {view.FavouriteControl} (no move={view.FavouriteDoesNotMoveArtifact}) · shared discoverable/accessible={view.SharedOnlyDiscoverableAccessible}; revocation: {view.RevocationOutcome} · availability [{string.Join(", ", view.AvailabilityStates)}] recovery [{string.Join(" | ", view.AvailabilityRecoveryRoutes)}] offline truthful={view.OfflineShowsCachedOrLocalTruthful} · rename/move: {view.RenameMoveIdentityResolution}");
    }
}
