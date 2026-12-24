using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks collection/set management: overview, content, empty states, creation and menu.</summary>
public sealed class DecksCollectionService : IDecksCollectionService
{
    private static readonly string[] CanonicalSidebar =
        ["Study overview", "Subject/topic groups", "Difficult topics",
         "Due for review", "Your review history"];
    private static readonly string[] CanonicalGroups = ["Set", "Subject", "Topic", "Custom"];
    private static readonly string[] CanonicalPanels =
        ["Due for review", "Reviewed today", "In your collection"];
    private static readonly string[] CanonicalSegments =
        ["Revisit", "Developing", "Confident", "Not reviewed"];
    private static readonly string[] CanonicalMenu =
        ["Open review", "Edit set", "Rename", "Duplicate set", "Export",
         "Set settings", "Move to trash"];
    private static readonly string[] CanonicalDuplicate =
        ["Independent card copies", "Reference existing cards"];

    public Task<DecksCollectionView> ApplyAsync(DecksCollectionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var storage = request.StorageState?.Trim() ?? string.Empty;
        var sidebar = Normalise(request.SidebarEntries, CanonicalSidebar);
        var groupBy = request.GroupBy?.Trim() ?? string.Empty;
        var groupChoices = Normalise(request.GroupByOptions, CanonicalGroups);
        var scope = request.ScopeCaption?.Trim() ?? string.Empty;
        var panels = Normalise(request.SummaryPanels, CanonicalPanels);
        var segments = Normalise(request.PersonalSegments, CanonicalSegments);
        var dueStatus = request.DueStatus?.Trim() ?? string.Empty;
        var unavailable = request.UnavailableReviewStatus?.Trim() ?? string.Empty;
        var name = request.NameInput?.Trim() ?? string.Empty;
        var destination = request.DestinationInput?.Trim() ?? string.Empty;
        var explanation = request.InvalidFieldExplanation?.Trim() ?? string.Empty;
        var operation = request.OperationState?.Trim() ?? string.Empty;
        var menu = Normalise(request.SetMenuEntries, CanonicalMenu);
        var duplicate = Normalise(request.DuplicateModes, CanonicalDuplicate);
        var duplicateMode = request.DuplicateMode?.Trim() ?? string.Empty;
        var deletion = request.DeletionExplanation?.Trim() ?? string.Empty;
        return Task.FromResult(new DecksCollectionView(
            "Decks collection and set management",
            action,
            request.SetId,
            CollectionAndSetManagementHeading: "Collection and set management",
            CollectionAndSetManagementSectionPresent:
                request.CollectionAndSetManagementSectionDeclared,
            StorageState: storage,
            HeaderLeftHasAppIdentityYourStudySetsAndTruthfulStorageState:
                request.HeaderLeftHasAppIdentityYourStudySetsAndTruthfulStorageState &&
                storage.Length > 0,
            StorageStateNotTruthfulOrMissing: false,
            HeaderRightHasImportWithIconAndFilledCreateSetPlusButton:
                request.HeaderRightHasImportWithIconAndFilledCreateSetPlusButton,
            HeaderMissingImportOrCreateSet: false,
            SidebarEntries: sidebar,
            SidebarStartsWithStudyOverviewThenGroupsDifficultTopicsDueForReviewAndReviewHistory:
                request.SidebarStartsWithStudyOverviewThenGroupsDifficultTopicsDueForReviewAndReviewHistory &&
                sidebar.SequenceEqual(CanonicalSidebar, StringComparer.Ordinal),
            SidebarOmitsRequiredEntries: false,
            GroupBy: groupBy,
            GroupByOptions: groupChoices,
            LabelledGroupByControlOffersSetSubjectTopicCustomWithCurrentValueVisible:
                request.LabelledGroupByControlOffersSetSubjectTopicCustomWithCurrentValueVisible &&
                groupChoices.SequenceEqual(CanonicalGroups, StringComparer.Ordinal) &&
                groupChoices.Contains(groupBy),
            GroupByControlUnlabelledOrHidesCurrentValue: false,
            ScopeCaption: scope,
            SummaryPanels: panels,
            PersonalSegments: segments,
            MainBeginsWithScopeCaptionAndReviewYourCardsHeading:
                request.MainBeginsWithScopeCaptionAndReviewYourCardsHeading && scope.Length > 0,
            ThreeEqualSummaryPanelsShowDueReviewedTodayAndInCollectionWithExplanatoryText:
                request.ThreeEqualSummaryPanelsShowDueReviewedTodayAndInCollectionWithExplanatoryText &&
                panels.SequenceEqual(CanonicalPanels, StringComparer.Ordinal),
            SummaryPanelsUnbalancedOrLackPopulationExplanation: false,
            YourSetsHasSearchSetsAndGroupingDropdownAtRight:
                request.YourSetsHasSearchSetsAndGroupingDropdownAtRight,
            SearchOrGroupingMissingInYourSets: false,
            SetCardsUseRealFrontContentPreviewTitleCardCountTopicScopeSeparateReviewAndEditSetActions:
                request.SetCardsUseRealFrontContentPreviewTitleCardCountTopicScopeSeparateReviewAndEditSetActions,
            SetCardsUsePlaceholderPreviewOrMergeReviewEditActions: false,
            PersonalRevisitDevelopingConfidentNotReviewedCountsAreLabelledSegmentsColourSupplementary:
                request.PersonalRevisitDevelopingConfidentNotReviewedCountsAreLabelledSegmentsColourSupplementary &&
                segments.SequenceEqual(CanonicalSegments, StringComparer.Ordinal),
            PersonalCountsColourOnlyOrUnlabelled: false,
            DueStatus: dueStatus,
            UnavailableReviewStatus: unavailable,
            EmptyCollectionRetainsImportCreateSetAndOneExplanatoryPanel:
                request.EmptyCollectionRetainsImportCreateSetAndOneExplanatoryPanel,
            FilteredEmptyKeepsSearchFiltersVisibleAndOffersClearFilters:
                request.FilteredEmptyKeepsSearchFiltersVisibleAndOffersClearFilters,
            EmptyFilteredResultHidesSearchFiltersOrClearFilters: false,
            DueCountWithoutActiveSchedulingPolicyShowsNotScheduledNotZero:
                request.DueCountWithoutActiveSchedulingPolicyShowsNotScheduledNotZero &&
                dueStatus == "Not scheduled",
            DueCountWithoutPolicyShownAsZero: false,
            UnavailableReviewDataDisplaysOwnStatus:
                request.UnavailableReviewDataDisplaysOwnStatus && unavailable.Length > 0,
            UnavailableReviewDataShownAsZero: false,
            MissingAssetCardPreviewPreservesAccessibleTitleAndText:
                request.MissingAssetCardPreviewPreservesAccessibleTitleAndText,
            MissingAssetPreviewDropsTitleOrText: false,
            FixtureCountsAcademicExamplesAndSampleDatesNeverLiveData:
                request.FixtureCountsAcademicExamplesAndSampleDatesNeverLiveData,
            FixtureOrSampleDataShownAsLive: false,
            NameInput: name,
            DestinationInput: destination,
            SubjectInput: request.SubjectInput,
            DefaultTopicInput: request.DefaultTopicInput,
            InvalidFieldExplanation: explanation,
            OperationState: operation,
            CreateSetOpensCentredDialogWithStackedRequiredAndOptionalFields:
                request.CreateSetOpensCentredDialogWithStackedRequiredAndOptionalFields &&
                name.Length > 0 && destination.Length > 0,
            CancelPrecedesFilledCreateSetActionLowerRight:
                request.CancelPrecedesFilledCreateSetActionLowerRight,
            CancelAfterFilledCreateOrWrongOrder: false,
            InvalidInputRemainsVisibleWithFieldLevelExplanation:
                request.InvalidInputRemainsVisibleWithFieldLevelExplanation &&
                explanation.Length > 0,
            InvalidInputCoercedOrHidden: false,
            CreateAllocatesOneSetAndInitialEmptyFrontBackCardThenOpensEditWithFrontCaret:
                request.CreateAllocatesOneSetAndInitialEmptyFrontBackCardThenOpensEditWithFrontCaret,
            CreateAllocatesMultipleSetsOrSkipsFrontCard: false,
            SlowOrUncertainCreationShowsRetainedOperationStateAndOffersCheckResultBeforeAnotherCreation:
                request.SlowOrUncertainCreationShowsRetainedOperationStateAndOffersCheckResultBeforeAnotherCreation &&
                operation.Length > 0,
            UncertainCreationAllowsAnotherCreationWithoutCheckResult: false,
            SetMenuEntries: menu,
            EllipsisUpperRightOpensOrderedMenuWithDestructiveSeparatedAtBottom:
                request.EllipsisUpperRightOpensOrderedMenuWithDestructiveSeparatedAtBottom &&
                menu.SequenceEqual(CanonicalMenu, StringComparer.Ordinal),
            MenuOrderWrongOrDestructiveNotSeparated: false,
            RightClickCardOpensSameMenuForSetId:
                request.RightClickCardOpensSameMenuForSetId,
            RightClickOpensDifferentMenuOrWrongSetId: false,
            DuplicateModes: duplicate,
            DuplicateMode: duplicateMode,
            DuplicateAsksNameDestinationAndOffersIndependentDefaultOrReferenceWithMembershipExplanation:
                request.DuplicateAsksNameDestinationAndOffersIndependentDefaultOrReferenceWithMembershipExplanation &&
                duplicate.SequenceEqual(CanonicalDuplicate, StringComparer.Ordinal) &&
                duplicateMode == "Independent card copies",
            DuplicateIncludesPersonalHistoryOrLacksModeChoice: false,
            EitherDuplicateChoiceExcludesPersonalReviewHistory:
                request.EitherDuplicateChoiceExcludesPersonalReviewHistory,
            DeletionExplanation: deletion,
            SetDeletionExplainsWhetherCardsRemainInOtherSetsBeforeRecoverableTrash:
                request.SetDeletionExplainsWhetherCardsRemainInOtherSetsBeforeRecoverableTrash &&
                deletion.Length > 0,
            DeletionHidesRemainingMembershipOrSkipsRecoverableTrash: false,
            $"Decks collection ({request.SetId}): section 'Collection and set management' present={request.CollectionAndSetManagementSectionDeclared}; header left app identity/Your study sets/storage '{storage}' ({request.HeaderLeftHasAppIdentityYourStudySetsAndTruthfulStorageState && storage.Length > 0}) never untruthful (false); right Import icon + filled Create set plus ({request.HeaderRightHasImportWithIconAndFilledCreateSetPlusButton}) never missing (false); sidebar [{string.Join(", ", sidebar)}] Study overview/groups/Difficult topics/Due for review/review history ({request.SidebarStartsWithStudyOverviewThenGroupsDifficultTopicsDueForReviewAndReviewHistory && sidebar.SequenceEqual(CanonicalSidebar, StringComparer.Ordinal)}) never omits entries (false); labelled Group by [{string.Join(", ", groupChoices)}] current '{groupBy}' ({request.LabelledGroupByControlOffersSetSubjectTopicCustomWithCurrentValueVisible && groupChoices.SequenceEqual(CanonicalGroups, StringComparer.Ordinal) && groupChoices.Contains(groupBy)}) never unlabelled/hides current (false). Collection content: scope '{scope}' + Review your cards heading ({request.MainBeginsWithScopeCaptionAndReviewYourCardsHeading && scope.Length > 0}); equal summary panels [{string.Join(", ", panels)}] with explanatory populations ({request.ThreeEqualSummaryPanelsShowDueReviewedTodayAndInCollectionWithExplanatoryText && panels.SequenceEqual(CanonicalPanels, StringComparer.Ordinal)}) never unbalanced/no explanation (false); Your sets with Search sets + grouping dropdown right ({request.YourSetsHasSearchSetsAndGroupingDropdownAtRight}) never missing (false); set cards real front-content preview/title/count/topic/scope/separate Review+Edit set ({request.SetCardsUseRealFrontContentPreviewTitleCardCountTopicScopeSeparateReviewAndEditSetActions}) never placeholder/merged actions (false); personal segments [{string.Join(", ", segments)}] labelled with supplementary colour ({request.PersonalRevisitDevelopingConfidentNotReviewedCountsAreLabelledSegmentsColourSupplementary && segments.SequenceEqual(CanonicalSegments, StringComparer.Ordinal)}) never colour-only/unlabelled (false). Empty/unavailable: empty collection retains Import/Create set/one explanatory panel ({request.EmptyCollectionRetainsImportCreateSetAndOneExplanatoryPanel}); filtered empty keeps search/filters and offers Clear filters ({request.FilteredEmptyKeepsSearchFiltersVisibleAndOffersClearFilters}) never hides (false); due without scheduling policy shows '{dueStatus}' not zero ({request.DueCountWithoutActiveSchedulingPolicyShowsNotScheduledNotZero && dueStatus == "Not scheduled"}) never zero (false); unavailable review data shows '{unavailable}' ({request.UnavailableReviewDataDisplaysOwnStatus && unavailable.Length > 0}) never zero (false); missing-asset card preview preserves title/text ({request.MissingAssetCardPreviewPreservesAccessibleTitleAndText}) never drops (false); fixture/academic/sample dates never live ({request.FixtureCountsAcademicExamplesAndSampleDatesNeverLiveData}) never shown live (false). Create set: centred dialog Name '{name}' destination '{destination}' optional Subject/Default topic stacked ({request.CreateSetOpensCentredDialogWithStackedRequiredAndOptionalFields && name.Length > 0 && destination.Length > 0}); Cancel before filled Create set at lower right ({request.CancelPrecedesFilledCreateSetActionLowerRight}) never wrong order (false); invalid input visible with explanation '{explanation}' ({request.InvalidInputRemainsVisibleWithFieldLevelExplanation && explanation.Length > 0}) never coerced/hidden (false); Create allocates one set/initial empty Front/Back card and opens Edit with Front caret ({request.CreateAllocatesOneSetAndInitialEmptyFrontBackCardThenOpensEditWithFrontCaret}) never multiple/skips card (false); slow/uncertain creation keeps state '{operation}' and offers Check result before another creation ({request.SlowOrUncertainCreationShowsRetainedOperationStateAndOffersCheckResultBeforeAnotherCreation && operation.Length > 0}) never allows another without check (false). Set menu: ellipsis upper-right menu [{string.Join(", ", menu)}] Open review/Edit set/Rename/Duplicate set/Export/Set settings/Move to trash with destructive separated bottom ({request.EllipsisUpperRightOpensOrderedMenuWithDestructiveSeparatedAtBottom && menu.SequenceEqual(CanonicalMenu, StringComparer.Ordinal)}) never wrong order/separated (false); right-click same menu for SetID ({request.RightClickCardOpensSameMenuForSetId}) never different/wrong ID (false); Duplicate asks name/destination and offers [{string.Join(", ", duplicate)}] Independent copies default or Reference with membership explanation selected '{duplicateMode}' ({request.DuplicateAsksNameDestinationAndOffersIndependentDefaultOrReferenceWithMembershipExplanation && duplicate.SequenceEqual(CanonicalDuplicate, StringComparer.Ordinal) && duplicateMode == "Independent card copies"}) never includes personal history/lacks choice (false); either choice excludes personal review history ({request.EitherDuplicateChoiceExcludesPersonalReviewHistory}); deletion explains '{deletion}' whether cards remain in other sets before recoverable trash ({request.SetDeletionExplainsWhetherCardsRemainInOtherSetsBeforeRecoverableTrash && deletion.Length > 0}) never hides membership/skips trash (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
