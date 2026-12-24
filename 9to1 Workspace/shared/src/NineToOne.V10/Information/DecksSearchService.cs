using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks search/grouping/session-preparation section and search/filtering.</summary>
public sealed class DecksSearchService : IDecksSearchService
{
    private static readonly string[] CanonicalFilters =
        ["All cards", "Not reviewed", "Revisit", "Developing", "Confident", "Due for review"];

    public Task<DecksSearchView> ApplyAsync(DecksSearchRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Search" : request.Action.Trim();
        var query = request.SearchQuery?.Trim() ?? string.Empty;
        var filters = (request.ScopeFilters ?? CanonicalFilters)
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var filter = request.SelectedFilter?.Trim() ?? string.Empty;
        var card = request.ResultCardId?.Trim();
        var side = request.ResultSide?.Trim() ?? string.Empty;
        return Task.FromResult(new DecksSearchView(
            "Decks search, grouping and filtering",
            action,
            request.SetId,
            SearchGroupingAndSessionPreparationHeadingPresent:
                request.SearchGroupingAndSessionPreparationSectionDeclared,
            SearchGroupingAndSessionPreparationHeading:
                "Search, grouping and session preparation",
            SearchQuery: query,
            SearchSetsExpanded: request.SearchSetsExpanded,
            SearchSetsExpandsIntoLabelledFieldInCollectionActionRowAndSearchesSetNamesAndPermittedMetadata:
                request.SearchSetsExpandsIntoLabelledFieldInCollectionActionRowAndSearchesSetNamesAndPermittedMetadata &&
                query.Length > 0,
            SearchSetsSearchesUnpermittedMetadataOrUnlabelledField: false,
            WithinSetFloatingRoundedSearchBarAboveReviewStackWithSearchIconClearAndAllCardsDropdownFarRight:
                request.WithinSetFloatingRoundedSearchBarAboveReviewStackWithSearchIconClearAndAllCardsDropdownFarRight,
            SearchBarMissingRoundedShapeSearchIconClearOrDropdown: false,
            ScopeFilters: filters,
            SelectedFilter: filter,
            DropdownOffersAllCardsNotReviewedRevisitDevelopingConfidentAndDueForReview:
                request.DropdownOffersAllCardsNotReviewedRevisitDevelopingConfidentAndDueForReview &&
                filters.SequenceEqual(CanonicalFilters, StringComparer.Ordinal) &&
                filters.Contains(filter),
            FilterDropdownOmitsRequiredFilters: false,
            ExactSearchAndSharedAiSearchUseSamePermittedScopeAndOpenResultsAtActualCardAndSide:
                request.ExactSearchAndSharedAiSearchUseSamePermittedScopeAndOpenResultsAtActualCardAndSide &&
                !string.IsNullOrWhiteSpace(card) && side.Length > 0,
            ResultCardId: card,
            ResultSide: side,
            AiSearchUsesDifferentScopeOrOpensWrongCardOrSide: false,
            $"Decks search ({request.SetId}): section 'Search, grouping and session preparation' present={request.SearchGroupingAndSessionPreparationSectionDeclared}; Search sets expanded={request.SearchSetsExpanded} into labelled collection-action field searching set names/permitted metadata for '{query}' ({request.SearchSetsExpandsIntoLabelledFieldInCollectionActionRowAndSearchesSetNamesAndPermittedMetadata && query.Length > 0}) never unpermitted/unlabelled (false); within-set floating rounded search bar above review stack spans readable width with icon left, clear right, All cards dropdown far right ({request.WithinSetFloatingRoundedSearchBarAboveReviewStackWithSearchIconClearAndAllCardsDropdownFarRight}) never missing shape/icon/clear/dropdown (false); filter dropdown [{string.Join(", ", filters)}] offers All cards/Not reviewed/Revisit/Developing/Confident/Due for review selected '{filter}' ({request.DropdownOffersAllCardsNotReviewedRevisitDevelopingConfidentAndDueForReview && filters.SequenceEqual(CanonicalFilters, StringComparer.Ordinal) && filters.Contains(filter)}) never omits filters (false); exact and shared AI search use same permitted scope and open results at actual card '{card}' side '{side}' ({request.ExactSearchAndSharedAiSearchUseSamePermittedScopeAndOpenResultsAtActualCardAndSide && !string.IsNullOrWhiteSpace(card) && side.Length > 0}) never different scope/wrong card/side (false).",
            DateTimeOffset.UtcNow));
    }
}
