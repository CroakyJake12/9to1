namespace NineToOne.V10.Contracts;

/// <summary>Decks search/grouping/session-preparation section and collection/review search/filtering.</summary>
public sealed record DecksSearchRequest(
    string Action = "Search",
    string SetId = "deck-set-1",
    string SearchQuery = "mitochondria",
    bool SearchSetsExpanded = true,
    IReadOnlyList<string>? ScopeFilters = null,
    string SelectedFilter = "All cards",
    string? ResultCardId = "card-1",
    string ResultSide = "Front",
    bool SearchSetsExpandsIntoLabelledFieldInCollectionActionRowAndSearchesSetNamesAndPermittedMetadata = true,
    bool SearchSetsSearchesUnpermittedMetadataOrUnlabelledField = false,
    bool WithinSetFloatingRoundedSearchBarAboveReviewStackWithSearchIconClearAndAllCardsDropdownFarRight = true,
    bool SearchBarMissingRoundedShapeSearchIconClearOrDropdown = false,
    bool DropdownOffersAllCardsNotReviewedRevisitDevelopingConfidentAndDueForReview = true,
    bool FilterDropdownOmitsRequiredFilters = false,
    bool ExactSearchAndSharedAiSearchUseSamePermittedScopeAndOpenResultsAtActualCardAndSide = true,
    bool AiSearchUsesDifferentScopeOrOpensWrongCardOrSide = false,
    bool SearchGroupingAndSessionPreparationSectionDeclared = true);

public interface IDecksSearchService
{
    Task<DecksSearchView> ApplyAsync(DecksSearchRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record DecksSearchView(
    string SectionHeading,
    string Action,
    string SetId,
    bool SearchGroupingAndSessionPreparationHeadingPresent,
    string SearchGroupingAndSessionPreparationHeading,
    string SearchQuery,
    bool SearchSetsExpanded,
    bool SearchSetsExpandsIntoLabelledFieldInCollectionActionRowAndSearchesSetNamesAndPermittedMetadata,
    bool SearchSetsSearchesUnpermittedMetadataOrUnlabelledField,
    bool WithinSetFloatingRoundedSearchBarAboveReviewStackWithSearchIconClearAndAllCardsDropdownFarRight,
    bool SearchBarMissingRoundedShapeSearchIconClearOrDropdown,
    IReadOnlyList<string> ScopeFilters,
    string SelectedFilter,
    bool DropdownOffersAllCardsNotReviewedRevisitDevelopingConfidentAndDueForReview,
    bool FilterDropdownOmitsRequiredFilters,
    bool ExactSearchAndSharedAiSearchUseSamePermittedScopeAndOpenResultsAtActualCardAndSide,
    string? ResultCardId,
    string ResultSide,
    bool AiSearchUsesDifferentScopeOrOpensWrongCardOrSide,
    string Message,
    DateTimeOffset At);
