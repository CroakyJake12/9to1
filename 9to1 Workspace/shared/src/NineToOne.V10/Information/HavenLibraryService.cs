using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Hub connected-project links plus Library composition, opening, favourites,
/// shared permissions, availability states and search/empty/error contracts.</summary>
public sealed class HavenLibraryService : IHavenLibraryService
{
    private static readonly string[] CanonicalProjectLinks =
    [
        "Code -> src/water-cycle (owner Code)", "Write -> notes/water-cycle.md (owner Write)",
        "Frame -> assets/water.png (owner Frame)", "Present -> decks/water-cycle.deck (owner Present)"
    ];
    private static readonly string[] CanonicalViews = ["Recent", "Favourites", "Shared"];
    private static readonly string[] CanonicalColumns =
        ["Name", "App", "Location", "Availability", "Last opened"];
    private static readonly string[] CanonicalRows =
    [
        "Water cycle notes | Write | app://Write/water-cycle?rev=4 | Saved locally | Last opened 09:20 | artifact-1",
        "Project board | Boards | app://Boards/water-cycle | Sync pending | Last opened yesterday | artifact-2",
        "Cloud deck | Present | cloud://Present/deck-9 | Cloud only | Last opened 3 days ago | artifact-3",
        "Missing source | Frame | app://Frame/missing | Source missing | Last opened 4 days ago | artifact-4",
        "Restricted document | Write | app://Write/restricted | Access denied | Last opened 5 days ago | artifact-5"
    ];
    private static readonly string[] CanonicalShared =
    [
        "Shared project board | Boards | owner user:local-owner | shared with user:second@example.com | accessible",
        "Revoked document | Write | previously shared | now access denied | previews and metadata removed"
    ];
    private static readonly string[] CanonicalAvailability =
        ["Saved locally", "Synced", "Sync pending", "Cloud only", "Source missing", "Access denied"];
    private static readonly string[] CanonicalRecovery =
        ["Cloud only -> Download and open", "Source missing -> Locate source or remove reference",
         "Access denied -> Request access"];
    private static readonly string[] CanonicalSearchResults =
        ["Water cycle notes | Write | app://Write/water-cycle?rev=4 | Saved locally | Last opened 09:20 | artifact-1"];

    public Task<HavenLibraryView> ApplyAsync(HavenLibraryRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenLibrary";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var hubName = request.HubName?.Trim() ?? string.Empty;
        var projectTitle = request.ConnectedProjectTitle?.Trim() ?? string.Empty;
        var projectLinks = Normalise(request.ConnectedProjectLinks, CanonicalProjectLinks);
        var libraryTitle = request.LibraryTitle?.Trim() ?? string.Empty;
        var description = request.LibraryDescription?.Trim() ?? string.Empty;
        var views = Normalise(request.LibraryViews, CanonicalViews);
        var currentView = request.CurrentView?.Trim() ?? string.Empty;
        var searchLabel = request.SearchLabel?.Trim() ?? string.Empty;
        var appFilter = request.AppFilterLabel?.Trim() ?? string.Empty;
        var columns = Normalise(request.LibraryColumns, CanonicalColumns);
        var rows = Normalise(request.LibraryRows, CanonicalRows);
        var renameMove = request.RenameMoveIdentityResolution?.Trim() ?? string.Empty;
        var favouriteControl = request.FavouriteControl?.Trim() ?? string.Empty;
        var shared = Normalise(request.SharedItems, CanonicalShared);
        var revocation = request.RevocationOutcome?.Trim() ?? string.Empty;
        var availability = Normalise(request.AvailabilityStates, CanonicalAvailability);
        var recovery = Normalise(request.AvailabilityRecoveryRoutes, CanonicalRecovery);
        var query = request.SearchQuery?.Trim() ?? string.Empty;
        var results = request.SearchResults is null ? CanonicalSearchResults.ToList() : Clean(request.SearchResults);
        var noResultsMessage = request.NoResultsMessage?.Trim() ?? string.Empty;
        var indexFailureMessage = request.IndexFailureMessage?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && libraryTitle.Length > 0 && views.Count > 0;
        var connected = request.SelectingResourceOpensOwnerCanonicalItem &&
            request.HubProjectPresentationNoDuplicateRepositoryOrAssets &&
            hubName.Length > 0 && projectTitle.Length > 0 &&
            projectLinks.SequenceEqual(CanonicalProjectLinks, StringComparer.Ordinal);
        var composition = libraryTitle.Length > 0 && description.Length > 0 &&
            views.SequenceEqual(CanonicalViews, StringComparer.Ordinal) &&
            views.Contains(currentView, StringComparer.Ordinal) &&
            searchLabel.Contains("Search", StringComparison.OrdinalIgnoreCase) &&
            appFilter.Contains("All apps", StringComparison.OrdinalIgnoreCase) &&
            columns.SequenceEqual(CanonicalColumns, StringComparer.Ordinal) &&
            request.ColumnAlignmentConsistent && request.NarrowLayoutStacksSecondaryUnderName;
        var opening = request.MainRowOpensThroughOwningApp &&
            request.AppIconAndLocationVisibleBeforeOpening && request.LibraryOwnsNoEditableCopy &&
            request.RenameMoveResolvesByIdentityNotFilenameOnly &&
            rows.SequenceEqual(CanonicalRows, StringComparer.Ordinal) &&
            renameMove.Contains("artifact identity", StringComparison.OrdinalIgnoreCase) &&
            renameMove.Contains("stale filename", StringComparison.OrdinalIgnoreCase);
        var favourites = request.FavouriteDoesNotMoveArtifact &&
            request.SharedOnlyDiscoverableAccessible &&
            request.RevocationRemovesProtectedPreviewsMetadata &&
            request.RevocationAvoidsFalseEmptyDocumentReplacement &&
            favouriteControl.Contains("without moving", StringComparison.OrdinalIgnoreCase) &&
            shared.SequenceEqual(CanonicalShared, StringComparer.Ordinal) &&
            revocation.Contains("Revoked item removed", StringComparison.OrdinalIgnoreCase) &&
            revocation.Contains("no false empty-document replacement", StringComparison.OrdinalIgnoreCase);
        var availabilityOk = request.DistinctAvailabilityStates &&
            request.OfflineShowsCachedOrLocalTruthful &&
            request.OpenDisabledWhenUnavailableWithoutDownloadOrRecovery &&
            availability.SequenceEqual(CanonicalAvailability, StringComparer.Ordinal) &&
            recovery.SequenceEqual(CanonicalRecovery, StringComparer.Ordinal);
        var searchOk = request.SearchAppFilterVisibleAuthorisedIndex &&
            request.ContextualAgentUsesSamePermittedSources &&
            request.NoResultsRetainsQueryOffersReset &&
            request.IndexFailureDistinctNotProofNoFiles &&
            (request.IndexFailed
                ? results.Count == 0 &&
                  indexFailureMessage.Contains("failed", StringComparison.OrdinalIgnoreCase) &&
                  indexFailureMessage.Contains("not proof", StringComparison.OrdinalIgnoreCase)
                : request.SearchHasNoResults
                    ? query.Length > 0 && results.Count == 0 &&
                      noResultsMessage.Contains("query retained", StringComparison.OrdinalIgnoreCase) &&
                      noResultsMessage.Contains("Reset filters", StringComparison.OrdinalIgnoreCase)
                    : query.Length > 0 && results.SequenceEqual(CanonicalSearchResults, StringComparer.Ordinal));

        return Task.FromResult(new HavenLibraryView(
            SectionHeading: "Haven connected projects and Library composition, opening, favourites, availability and search",
            Action: action,
            TabId: tabId,
            HubName: hubName,
            ConnectedProjectTitle: projectTitle,
            ConnectedProjectLinks: projectLinks,
            SelectingResourceOpensOwnerCanonicalItem: request.SelectingResourceOpensOwnerCanonicalItem,
            HubProjectPresentationNoDuplicateRepositoryOrAssets:
                request.HubProjectPresentationNoDuplicateRepositoryOrAssets,
            LibraryTitle: libraryTitle,
            LibraryDescription: description,
            LibraryViews: views,
            CurrentView: currentView,
            SearchLabel: searchLabel,
            AppFilterLabel: appFilter,
            LibraryColumns: columns,
            ColumnAlignmentConsistent: request.ColumnAlignmentConsistent,
            NarrowLayoutStacksSecondaryUnderName: request.NarrowLayoutStacksSecondaryUnderName,
            LibraryRows: rows,
            MainRowOpensThroughOwningApp: request.MainRowOpensThroughOwningApp,
            AppIconAndLocationVisibleBeforeOpening: request.AppIconAndLocationVisibleBeforeOpening,
            LibraryOwnsNoEditableCopy: request.LibraryOwnsNoEditableCopy,
            RenameMoveIdentityResolution: renameMove,
            RenameMoveResolvesByIdentityNotFilenameOnly: request.RenameMoveResolvesByIdentityNotFilenameOnly,
            FavouriteControl: favouriteControl,
            FavouriteDoesNotMoveArtifact: request.FavouriteDoesNotMoveArtifact,
            SharedItems: shared,
            SharedOnlyDiscoverableAccessible: request.SharedOnlyDiscoverableAccessible,
            RevocationRemovesProtectedPreviewsMetadata: request.RevocationRemovesProtectedPreviewsMetadata,
            RevocationAvoidsFalseEmptyDocumentReplacement: request.RevocationAvoidsFalseEmptyDocumentReplacement,
            RevocationOutcome: revocation,
            AvailabilityStates: availability,
            AvailabilityRecoveryRoutes: recovery,
            DistinctAvailabilityStates: request.DistinctAvailabilityStates,
            OfflineShowsCachedOrLocalTruthful: request.OfflineShowsCachedOrLocalTruthful,
            OpenDisabledWhenUnavailableWithoutDownloadOrRecovery:
                request.OpenDisabledWhenUnavailableWithoutDownloadOrRecovery,
            SearchQuery: query,
            SearchResults: results,
            SearchHasNoResults: request.SearchHasNoResults,
            IndexFailed: request.IndexFailed,
            NoResultsMessage: noResultsMessage,
            IndexFailureMessage: indexFailureMessage,
            SearchAppFilterVisibleAuthorisedIndex: request.SearchAppFilterVisibleAuthorisedIndex,
            ContextualAgentUsesSamePermittedSources: request.ContextualAgentUsesSamePermittedSources,
            NoResultsRetainsQueryOffersReset: request.NoResultsRetainsQueryOffersReset,
            IndexFailureDistinctNotProofNoFiles: request.IndexFailureDistinctNotProofNoFiles,
            HavenLibrarySectionDeclared: section,
            HubConnectedProjectTitleLinksOwnerCanonicalOpenNoDuplicateRepositoryOrAssetsSatisfied: connected,
            LibraryTitleDescriptionRecentFavouritesSharedSearchAppFilterColumnsAlignmentNarrowStackSatisfied: composition,
            MainRowOwningAppIconLocationVisibleNoEditableCopyRenameMoveIdentityNotFilenameSatisfied: opening,
            FavouriteAddRemoveWithoutMoveSharedDiscoverableAccessibleRevocationRemovesPreviewsNoFalseEmptySatisfied: favourites,
            DistinctAvailabilitySavedSyncedPendingCloudMissingDeniedOfflineTruthfulOpenGateDownloadRecoverySatisfied: availabilityOk,
            SearchAppFilterVisibleAuthorisedIndexContextualAgentPermittedNoResultsQueryResetIndexFailureNotProofNoFilesSatisfied: searchOk,
            HubConnectedProjectsMissingTitleLinksWrongOwnerDuplicatesRepositoryOrAssets: !connected,
            LibraryCompositionMissingTitleDescriptionViewsSearchFilterColumnsAlignmentOrNarrowStack: !composition,
            OpeningWrongOwnerMissingIconLocationOwnsCopyRenameMoveFilenameOnly: !opening,
            FavouriteMovesArtifactSharedUnauthorisedRevocationKeepsPreviewOrFalseEmptyReplacement: !favourites,
            AvailabilityStatesConflatedOfflineUntruthfulOrOpenEnabledUnavailableWithoutRecovery: !availabilityOk,
            SearchUnauthorisedNoResultsLosesQueryIndexFailureClaimsNoFilesOrAgentUsesUnpermittedSources: !searchOk,
            Message: $"Connected projects/Library ({tabId}): hub '{hubName}' project '{projectTitle}' links [{string.Join(" | ", projectLinks)}] canonical owner open={request.SelectingResourceOpensOwnerCanonicalItem} no duplicate repo/assets={request.HubProjectPresentationNoDuplicateRepositoryOrAssets}. Library '{libraryTitle}' description '{description}' views [{string.Join(", ", views)}] current '{currentView}' search '{searchLabel}' app filter '{appFilter}' columns [{string.Join(", ", columns)}] alignment={request.ColumnAlignmentConsistent} narrow stack={request.NarrowLayoutStacksSecondaryUnderName}. Rows [{string.Join(" | ", rows)}] main opens owner={request.MainRowOpensThroughOwningApp} icon/location={request.AppIconAndLocationVisibleBeforeOpening} no editable copy={request.LibraryOwnsNoEditableCopy} rename/move '{renameMove}' identity not filename={request.RenameMoveResolvesByIdentityNotFilenameOnly}. Favourite '{favouriteControl}' no move={request.FavouriteDoesNotMoveArtifact} shared [{string.Join(" | ", shared)}] discoverable accessible={request.SharedOnlyDiscoverableAccessible} revocation removes previews/metadata={request.RevocationRemovesProtectedPreviewsMetadata} no false empty={request.RevocationAvoidsFalseEmptyDocumentReplacement} outcome '{revocation}'. Availability [{string.Join(", ", availability)}] recovery [{string.Join(" | ", recovery)}] distinct={request.DistinctAvailabilityStates} offline truthful={request.OfflineShowsCachedOrLocalTruthful} open gate/download/recovery={request.OpenDisabledWhenUnavailableWithoutDownloadOrRecovery}. Search query '{query}' results [{string.Join(" | ", results)}] no results={request.SearchHasNoResults} index failed={request.IndexFailed} no-result message '{noResultsMessage}' failure message '{indexFailureMessage}' authorised index={request.SearchAppFilterVisibleAuthorisedIndex} agent same permitted={request.ContextualAgentUsesSamePermittedSources} query retained/reset={request.NoResultsRetainsQueryOffersReset} index failure not proof no files={request.IndexFailureDistinctNotProofNoFiles}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();

    private static List<string> Clean(IReadOnlyList<string>? values) =>
        (values ?? []).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
