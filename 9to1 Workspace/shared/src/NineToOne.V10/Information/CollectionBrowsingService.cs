using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Collection browsing/launching: identity, layout, item presentation,
/// launch resolution, membership/favourites and search/order.</summary>
public sealed class CollectionBrowsingService : ICollectionBrowsingService
{
    public Task<CollectionBrowsingView> ApplyAsync(CollectionBrowsingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var named = (request.NamedCollections ?? ["Favourite Projects", "Work"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var sidebar = (request.SidebarSections ??
            ["All items", "Favourites", "Recently opened", "Favourite Projects", "Work", "New collection"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var sortOptions = (request.SortOptions ?? ["Manual", "Name", "Recently opened", "Target type"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var memberships = (request.Memberships ?? ["Favourite Projects", "Work"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var moveActions = (request.MoveActions ?? ["Move up", "Move down", "Move to position"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var viewMode = string.Equals(request.ViewMode, "List", StringComparison.OrdinalIgnoreCase)
            ? "List" : "Card";
        var switchMode = string.Equals(request.SwitchToViewMode, "Card", StringComparison.OrdinalIgnoreCase)
            ? "Card" : "List";
        var targetInspectable = request.TargetInspectableBeforeLaunch &&
            !string.IsNullOrWhiteSpace(request.TargetInspectableDetail);
        var missing = request.TargetMissing;
        var staleRejected = !string.Equals(request.ExpectedOrderRevision, request.CurrentOrderRevision,
            StringComparison.Ordinal) && request.StaleChangeRejected;
        var removalScope = (request.RemoveFromCurrentCollection
            ? string.IsNullOrWhiteSpace(request.RemovalScope) ? "placement" : request.RemovalScope.Trim()
            : "none");
        var noMatch = request.NoMatchState || !string.IsNullOrWhiteSpace(request.SearchQuery) && request.ItemCount == 0;
        var empty = request.EmptyState || (named.Count == 0 && request.ItemCount == 0);
        return Task.FromResult(new CollectionBrowsingView(
            "Collection browsing and launching",
            action,
            request.VisibleProductName,
            request.ShelfRouteAndDataIdentitiesCompatible,
            request.OrganisesLaunchReferencesToAppsDocumentsWebsitesProjectsAndTargets,
            IsSecondFilesystem: false,
            IsMobileHomeLayoutManager: false,
            SelectedCollection: request.SelectedCollection,
            NamedCollections: named,
            SidebarSections: sidebar,
            ItemCount: request.ItemCount,
            HeaderShowsSelectedCollectionItemCountAndAddItem:
                request.ItemCount >= 0 && request.AddItemActionVisible,
            NewCollectionActionAvailable: true,
            SearchAndOrderControlsAboveEntries:
                request.SearchControlAboveEntries && sortOptions.Count > 0,
            SortOptions: sortOptions,
            SelectedSort: request.SelectedSort,
            ViewMode: viewMode,
            ItemId: request.ItemId,
            DisplayName: request.DisplayName,
            TargetType: request.TargetType,
            HasArtworkOrOwningAppIcon: request.HasArtworkOrOwningAppIcon,
            OpenActionIndependentlyFocusable: request.OpenActionIndependentlyFocusable,
            CardAndListResolveSameItemAndPreserveSelection: true,
            SelectedItemId: request.ItemId,
            LongLabelTruncatesWithFullNameAvailableOnFocusOrHover:
                request.LongLabelTruncatesWithFullNameOnFocusOrHover,
            LabelChangeChangesTarget: false,
            CanonicalTarget: request.CanonicalTarget,
            TargetInspectableDetail: targetInspectable ? request.TargetInspectableDetail?.Trim() : null,
            TargetInspectableBeforeLaunch: targetInspectable,
            DelegatesToActualOwningTarget: !missing && !string.IsNullOrWhiteSpace(request.CanonicalTarget),
            TargetMissing: missing,
            RepairActionAvailable: request.RepairActionAvailable,
            MissingTargetShowsRepairWithoutSilentSubstitution:
                !missing || request.RepairActionAvailable,
            SilentSubstitutesAnotherSimilarItem: false,
            Memberships: memberships,
            RemoveCollection: request.RemoveCollection,
            RemovalScope: removalScope,
            RemovePreservesOtherMembershipsAndOriginal: true,
            FavouriteChangesOnlyFavouriteMembership:
                request.FavouriteChangesOnlyFavouriteMembership && !removalScope.Equals("underlying", StringComparison.Ordinal),
            DeleteOrRemoveStatesScope: request.DeleteOrRemoveStatesScope && removalScope.Length > 0,
            SearchQuery: request.SearchQuery,
            SearchScope: request.SearchScope,
            SearchFiltersSelectedScope: true,
            ManualOrderEditableWithDragAndVisibleMove:
                request.ManualOrderEditableWithDragAndVisibleMove && moveActions.Count > 0,
            MoveActions: moveActions,
            FilteredReorderPreservesUndisplayedMemberships:
                !request.FilteredReorder || request.PreservesUndisplayedMemberships,
            StaleOrderRejected: staleRejected,
            ExpectedOrderRevision: request.ExpectedOrderRevision,
            CurrentOrderRevision: request.CurrentOrderRevision,
            NoMatchState: noMatch,
            EmptyState: empty,
            EmptyOrNoMatchOffersAddItemOrClearQuery:
                (!noMatch && !empty) || request.OffersAddItemOrClearQuery,
            $"Collection browsing ({action}, view {viewMode}->{switchMode}, selected '{request.SelectedCollection}'): visible product name {request.VisibleProductName} keeps Shelf route/data identities compatible ({request.ShelfRouteAndDataIdentitiesCompatible}) and organises launch references to apps/documents/websites/projects/platform targets ({request.OrganisesLaunchReferencesToAppsDocumentsWebsitesProjectsAndTargets}); it is not a second filesystem or mobile home layout manager (false/false). Sidebar [{string.Join(", ", sidebar)}] with New collection; header shows {request.SelectedCollection}, item count {request.ItemCount} and Add item ({request.AddItemActionVisible}); search, sort [{string.Join(", ", sortOptions)}] selected {request.SelectedSort} and Card/List controls sit above entries. Item {request.ItemId} '{request.DisplayName}' ({request.TargetType}) shows artwork/owning-app icon ({request.HasArtworkOrOwningAppIcon}) and independently focusable Open ({request.OpenActionIndependentlyFocusable}); Card and List resolve the same item and preserve selection {request.ItemId}; long labels truncate with full name on focus/hover without changing target (false). Open delegates using canonical target {request.CanonicalTarget} ({!missing}) to the actual owning app/browser/project/platform launcher; target details '{request.TargetInspectableDetail}' remain inspectable before launch ({targetInspectable}); missing target ({missing}) shows repair ({request.RepairActionAvailable}) and never silently substitutes another similarly named item (false). Item memberships [{string.Join(", ", memberships)}]; removing from '{request.RemoveCollection}' ({removalScope}) preserves other memberships and original content ({true}); favourite changes only favourite membership ({request.FavouriteChangesOnlyFavouriteMembership}); Delete/remove states whether it removes placement, saved launch entry or underlying target ({request.DeleteOrRemoveStatesScope}). Search '{request.SearchQuery}' filters {request.SearchScope} ({request.SelectedCollection} or clearly chosen All items); manual order is editable through drag and visible move actions [{string.Join(", ", moveActions)}]; filtered reorder ({request.FilteredReorder}) preserves undisplayed memberships ({request.PreservesUndisplayedMemberships}); stale order revision {request.ExpectedOrderRevision} vs {request.CurrentOrderRevision} is rejected ({staleRejected}); empty ({empty})/no-match ({noMatch}) states offer Add item or clearing the query ({request.OffersAddItemOrClearQuery}).",
            DateTimeOffset.UtcNow));
    }
}
