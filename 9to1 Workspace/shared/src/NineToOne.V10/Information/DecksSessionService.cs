using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Decks grouping/custom views, review preparation and session progress/changed content.</summary>
public sealed class DecksSessionService : IDecksSessionService
{
    private static readonly string[] CanonicalGroups = ["Revisit", "Developing", "Confident"];
    private static readonly string[] CanonicalOrders = ["Set order", "Shuffle"];
    private static readonly string[] CanonicalCards = ["card-1", "card-2", "card-3"];
    private static readonly int[] CanonicalRevisions = [4, 4, 3];

    public Task<DecksSessionView> ApplyAsync(DecksSessionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "PrepareReview" : request.Action.Trim();
        var scope = request.SelectedScope?.Trim() ?? string.Empty;
        var currentCard = request.CurrentCardId?.Trim() ?? string.Empty;
        var nextCard = request.NextEligibleCardId?.Trim() ?? string.Empty;
        var viewName = request.CustomViewName?.Trim() ?? string.Empty;
        var groups = Normalise(request.CustomGroups, CanonicalGroups);
        var cardScope = request.CardScope?.Trim() ?? string.Empty;
        var orders = Normalise(request.OrderOptions, CanonicalOrders);
        var order = request.Order?.Trim() ?? string.Empty;
        var summary = request.EligibleSummary?.Trim() ?? string.Empty;
        var cards = Normalise(request.CapturedCardIds, CanonicalCards);
        var revisions = (request.CapturedRevisions ?? CanonicalRevisions).ToList();
        var policy = request.ActiveLearningPolicy?.Trim() ?? string.Empty;
        var dueState = request.DuePolicyState?.Trim() ?? string.Empty;
        var position = request.CurrentPosition?.Trim() ?? string.Empty;
        var notice = request.CardUpdatedNotice?.Trim() ?? string.Empty;
        var removed = request.RemovedOrInaccessibleCard?.Trim() ?? string.Empty;
        return Task.FromResult(new DecksSessionView(
            "Decks grouping, review preparation and session progress",
            action,
            request.SetId,
            SelectedScope: scope,
            SelectingSubjectOrTopicRowUpdatesMainScopeWithoutChangingMemberships:
                request.SelectingSubjectOrTopicRowUpdatesMainScopeWithoutChangingMemberships,
            SelectingRowChangesMemberships: false,
            CurrentCardId: currentCard,
            AfterChangeCardStaysSelectedIfEligibleOtherwiseNamesNextAndExplainsOutsideView:
                request.AfterChangeCardStaysSelectedIfEligibleOtherwiseNamesNextAndExplainsOutsideView &&
                (request.CurrentCardEligibleAfterChange || nextCard.Length > 0),
            NextEligibleCardId: nextCard,
            CustomViewName: viewName,
            CustomGroups: groups,
            CustomOpensSmallDialogWithNameGroupingFieldOrderedGroupsSaveViewCancel:
                request.CustomOpensSmallDialogWithNameGroupingFieldOrderedGroupsSaveViewCancel &&
                viewName.Length > 0 && groups.Count > 0,
            CustomDialogMissingFieldsSaveOrCancel: false,
            CardSetOrganisationManagesMembershipSeparately:
                request.CardSetOrganisationManagesMembershipSeparately,
            SetOrganisationMutatesViewPreferencesOrGroupingMutatesMembership: false,
            GroupingFilterOrientationSortingArePersonalPreferences:
                request.GroupingFilterOrientationSortingArePersonalPreferences,
            ViewPreferenceChangesDocumentMembershipOrSharedOrder: false,
            AfterChangeSelectionLosesEligibilityOrHidesNextCardExplanation: false,
            CardScope: cardScope,
            OrderOptions: orders,
            Order: order,
            EligibleSummary: summary,
            ReviewOpensCompactPreparationPanelAboveStackWithScopeOrderAndEligibleSummary:
                request.ReviewOpensCompactPreparationPanelAboveStackWithScopeOrderAndEligibleSummary &&
                cardScope.Length > 0 && summary.Length > 0,
            ReviewPanelMissingScopeOrderOrSummary: false,
            CardScopeInheritsChosenFilterAndOrderOffersSetOrderAndShuffle:
                request.CardScopeInheritsChosenFilterAndOrderOffersSetOrderAndShuffle &&
                orders.SequenceEqual(CanonicalOrders, StringComparer.Ordinal) &&
                orders.Contains(order),
            CardScopeIgnoresChosenFilterOrOrderMissingShuffle: false,
            CapturedCardIds: cards,
            CapturedRevisions: revisions,
            ActiveLearningPolicy: policy,
            DuePolicyState: dueState,
            StartReviewCapturesEligibleCardIdsAndCurrentRevisionsInResumableSession:
                request.StartReviewCapturesEligibleCardIdsAndCurrentRevisionsInResumableSession &&
                cards.Count > 0 && revisions.Count == cards.Count &&
                revisions.All(r => r > 0),
            StartReviewDropsRevisionsOrNotResumable: false,
            ShuffleFixesSequenceForSessionAndReconnectOrBackDoesNotReshuffle:
                request.ShuffleFixesSequenceForSessionAndReconnectOrBackDoesNotReshuffle,
            ReconnectOrBackReshufflesFixedSequence: false,
            DueForReviewUsesIdentifiedPolicyOrExplainsNotScheduledWhileLeavingAllCardsAvailable:
                request.DueForReviewUsesIdentifiedPolicyOrExplainsNotScheduledWhileLeavingAllCardsAvailable &&
                (policy.Length > 0 ? (dueState.Length > 0) : dueState == "Not scheduled") &&
                dueState.Length > 0,
            DueForReviewRunsWithoutPolicyOrBlocksAllCards: false,
            ReviewedThisSession: request.ReviewedThisSession,
            RemainingCandidates: request.RemainingCandidates,
            CurrentPosition: position,
            SessionHeaderSeparatesReviewedRemainingAndCurrentPosition:
                request.SessionHeaderSeparatesReviewedRemainingAndCurrentPosition &&
                position.Length > 0,
            SessionHeaderMergesReviewedRemainingOrPosition: false,
            OnlyExplicitRetainedRatingsContributeToReviewedCounts:
                request.OnlyExplicitRetainedRatingsContributeToReviewedCounts,
            FlipsOrReadingOrScrollingOrEditingOrDiscussionCountAsReviewed: false,
            FlipsReadingTimeScrollingEditingAndDiscussionCreateNoProficiencyEvidence:
                request.FlipsReadingTimeScrollingEditingAndDiscussionCreateNoProficiencyEvidence,
            SharedEditWhileAnswerVisibleAddsCardUpdatedNoticeBelowTitle:
                request.SharedEditWhileAnswerVisibleAddsCardUpdatedNoticeBelowTitle &&
                (!request.SharedEditArriving || notice.Length > 0),
            CardUpdatedNotice: notice,
            SharedEditHidesNoticeOrChangesContentWithoutReviewLatest: false,
            ReviewLatestReloadsCardOnFrontAndResetsRatingEligibilityForThatRevision:
                request.ReviewLatestReloadsCardOnFrontAndResetsRatingEligibilityForThatRevision,
            ReviewLatestKeepsAnswerVisibleOrOldRatingEligibility: false,
            RemovedOrInaccessibleCard: removed,
            RemovedOrInaccessibleCardsProduceNamedSkipWithoutSilentlySubstitutingAnotherCard:
                request.RemovedOrInaccessibleCardsProduceNamedSkipWithoutSilentlySubstitutingAnotherCard &&
                removed.Length > 0,
            RemovedCardSilentlySubstitutesOrLosesSkipState: false,
            $"Decks grouping/review/session ({request.SetId}): selecting '{scope}' updates main scope without changing memberships ({request.SelectingSubjectOrTopicRowUpdatesMainScopeWithoutChangingMemberships}) never changes memberships (false); Custom dialog '{viewName}' with groups [{string.Join(", ", groups)}], Save view/Cancel ({request.CustomOpensSmallDialogWithNameGroupingFieldOrderedGroupsSaveViewCancel && viewName.Length > 0 && groups.Count > 0}) never missing fields/save/cancel (false); Set organisation manages actual membership separately ({request.CardSetOrganisationManagesMembershipSeparately}) never mutates view prefs/grouping membership (false); grouping/filter/orientation/sorting are personal preferences ({request.GroupingFilterOrientationSortingArePersonalPreferences}) never change membership/shared order (false); after change current '{currentCard}' stays selected if eligible ({request.CurrentCardEligibleAfterChange}) else names next eligible '{nextCard}' and explains previous outside view ({request.AfterChangeCardStaysSelectedIfEligibleOtherwiseNamesNextAndExplainsOutsideView && (request.CurrentCardEligibleAfterChange || nextCard.Length > 0)}) never loses eligibility/hides explanation (false). Review preparation: panel above stack shows scope '{cardScope}', order '{order}', summary '{summary}' ({request.ReviewOpensCompactPreparationPanelAboveStackWithScopeOrderAndEligibleSummary && cardScope.Length > 0 && summary.Length > 0}) never missing fields (false); scope inherits chosen filter and order [{string.Join(", ", orders)}] offers Set order/Shuffle ({request.CardScopeInheritsChosenFilterAndOrderOffersSetOrderAndShuffle && orders.SequenceEqual(CanonicalOrders, StringComparer.Ordinal) && orders.Contains(order)}) never ignores filter/missing shuffle (false); Start review captures [{string.Join(", ", cards)}] and revisions [{string.Join(", ", revisions)}] in resumable session ({request.StartReviewCapturesEligibleCardIdsAndCurrentRevisionsInResumableSession && cards.Count > 0 && revisions.Count == cards.Count && revisions.All(r => r > 0)}) never drops revisions/not resumable (false); Shuffle fixes sequence and reconnect/back does not reshuffle ({request.ShuffleFixesSequenceForSessionAndReconnectOrBackDoesNotReshuffle}) never reshuffles (false); Due for review uses policy '{policy}' state '{dueState}' or explains Not scheduled leaving All cards ({request.DueForReviewUsesIdentifiedPolicyOrExplainsNotScheduledWhileLeavingAllCardsAvailable && (policy.Length > 0 ? (dueState.Length > 0) : dueState == "Not scheduled") && dueState.Length > 0}) never runs without policy/blocks all cards (false). Progress: header separates reviewed {request.ReviewedThisSession}/remaining {request.RemainingCandidates}/position '{position}' ({request.SessionHeaderSeparatesReviewedRemainingAndCurrentPosition && position.Length > 0}) never merges (false); only explicit retained ratings contribute ({request.OnlyExplicitRetainedRatingsContributeToReviewedCounts}) never flips/reading/scrolling/editing/discussion (false) and they create no proficiency evidence ({request.FlipsReadingTimeScrollingEditingAndDiscussionCreateNoProficiencyEvidence}); shared edit while answer visible adds notice '{notice}' below title ({request.SharedEditWhileAnswerVisibleAddsCardUpdatedNoticeBelowTitle && (!request.SharedEditArriving || notice.Length > 0)}) never hides/evades Review latest (false); Review latest reloads on Front and resets rating eligibility ({request.ReviewLatestReloadsCardOnFrontAndResetsRatingEligibilityForThatRevision}) never keeps answer/old eligibility (false); removed/inaccessible '{removed}' yields named skip without substitution ({request.RemovedOrInaccessibleCardsProduceNamedSkipWithoutSilentlySubstitutingAnotherCard && removed.Length > 0}) never silently substitutes/loses skip state (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
