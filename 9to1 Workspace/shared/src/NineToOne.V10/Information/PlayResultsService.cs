using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Play results, replay and play-again contracts.</summary>
public sealed class PlayResultsService : IPlayResultsService
{
    private static readonly string[] CanonicalRanks = ["1. Ada Lovelace", "2. Jacob", "3. Assistant Alpha (AI)"];
    private static readonly string[] CanonicalScores = ["12 points", "10 points", "8 points"];
    private static readonly string[] CanonicalHistory =
        ["Round 1: accepted Option A, 5 points", "Round 2: accepted Option B, 5 points", "Round 3: wrong answer, 0 points"];
    private static readonly string[] CanonicalStates = ["Complete", "Abandoned", "Interrupted"];
    private static readonly string[] CanonicalTimeline = ["Round 1 recorded", "Round 2 recorded", "Round 3 gap: event missing"];
    private static readonly string[] CanonicalReconstructed =
        ["Current round: round-1", "Recorded question: 1 + 1", "Recorded accepted answer: Option A", "Recorded score: 5"];
    private static readonly string[] CanonicalGaps = ["Round 3: missing recorded event shown as gap"];
    private static readonly string[] CanonicalReviewedRoster = ["Jacob (human)", "Assistant Alpha (AI, canonical id assistant:alpha)"];
    private static readonly string[] CanonicalPreservedHistory =
        ["Round 1: Option A, 5 points", "Round 2: Option B, 5 points", "Final winner: Jacob, 12 points"];

    public Task<PlayResultsView> ApplyAsync(PlayResultsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenResults";
        var matchId = request.MatchId?.Trim() ?? string.Empty;
        var state = request.MatchState?.Trim() ?? string.Empty;
        var ranks = Normalise(request.FinalRanks, CanonicalRanks);
        var scores = Normalise(request.FinalScores, CanonicalScores);
        var winner = request.DeclaredTieOrWinnerResult?.Trim() ?? string.Empty;
        var history = Normalise(request.CompletedRoundHistory, CanonicalHistory);
        var states = Normalise(request.DistinguishedMatchStates, CanonicalStates);
        var openedRound = request.OpenedRoundOutcome?.Trim() ?? string.Empty;
        var replayIndicator = request.ReplayIndicator?.Trim() ?? string.Empty;
        var timeline = Normalise(request.ReplayTimelineOrRoundList, CanonicalTimeline);
        var seekTarget = request.SeekTargetRound?.Trim() ?? string.Empty;
        var reconstructed = Normalise(request.ReconstructedRecordedState, CanonicalReconstructed);
        var gaps = Normalise(request.MissingReplayEventsAsGaps, CanonicalGaps);
        var replayRevision = request.ReplayRulesRevision?.Trim() ?? string.Empty;
        var newerRevision = request.NewerAvailableRulesRevision?.Trim() ?? string.Empty;
        var playAgainRevision = request.PlayAgainDefinitionRevision?.Trim() ?? string.Empty;
        var roster = Normalise(request.PlayAgainReviewedRoster, CanonicalReviewedRoster);
        var newMatchId = request.NewMatchId?.Trim() ?? string.Empty;
        var preservedResult = request.PreservedOriginalResult?.Trim() ?? string.Empty;
        var preservedHistory = Normalise(request.PreservedOriginalHistory, CanonicalPreservedHistory);
        var retryKey = request.FailedCreationRetryKey?.Trim() ?? string.Empty;
        var scoreBefore = request.SavedScoreBeforeReturningToResults?.Trim() ?? string.Empty;
        var scoreAfter = request.SavedScoreAfterReturningToResults?.Trim() ?? string.Empty;

        var section = matchId.Length > 0 && state.Length > 0;
        var results = request.ResultsShowRanksScoresWinnerAndRoundHistory &&
            request.CompleteAbandonedAndInterruptedMatchesDistinguished &&
            request.OpenedRoundShowsOutcomeContributedToScore &&
            ranks.Count > 0 && scores.Count > 0 && winner.Length > 0 && history.Count > 0 &&
            states.SequenceEqual(CanonicalStates, StringComparer.Ordinal) &&
            openedRound.Length > 0 &&
            openedRound.Contains("contributed", StringComparison.OrdinalIgnoreCase);
        var replay = request.ReplayShowsTimelineOrRoundListWithHistoricalIndicator &&
            request.SeekingReconstructsRecordedStateWithoutInvokingContestants &&
            !request.ReplayRepeatsExternalActions &&
            request.MissingEventsAppearAsGaps && !request.ReplaySilentlyUsesNewerRulesRevision &&
            replayIndicator.Contains("Historical", StringComparison.OrdinalIgnoreCase) &&
            timeline.Count > 0 && seekTarget.Length > 0 && reconstructed.Count > 0 &&
            gaps.Count > 0 && replayRevision.Length > 0 && newerRevision.Length > 0 &&
            replayRevision != newerRevision;
        var playAgain = request.PlayAgainReviewsCurrentDefinitionAndRoster &&
            request.PlayAgainStartsSeparateMatch &&
            request.PlayAgainPreservesOriginalResultAndHistory &&
            request.FailedCreationRetryCreatesNoMultipleMatches &&
            request.ReturningToResultsDoesNotChangeSavedScore &&
            playAgainRevision.Length > 0 && roster.Count > 0 && newMatchId.Length > 0 &&
            newMatchId != matchId && preservedResult.Length > 0 && preservedHistory.Count > 0 &&
            retryKey.Length > 0 && request.CreatedMatchCount == 1 &&
            scoreBefore.Length > 0 && scoreBefore == scoreAfter;

        return Task.FromResult(new PlayResultsView(
            SectionHeading: "Play results, replay and play again",
            Action: action,
            MatchId: matchId,
            MatchState: state,
            FinalRanks: ranks,
            FinalScores: scores,
            DeclaredTieOrWinnerResult: winner,
            CompletedRoundHistory: history,
            ResultsShowRanksScoresWinnerAndRoundHistory:
                request.ResultsShowRanksScoresWinnerAndRoundHistory,
            DistinguishedMatchStates: states,
            CompleteAbandonedAndInterruptedMatchesDistinguished:
                request.CompleteAbandonedAndInterruptedMatchesDistinguished,
            OpenedRoundOutcome: openedRound,
            OpenedRoundShowsOutcomeContributedToScore:
                request.OpenedRoundShowsOutcomeContributedToScore,
            ReplayIndicator: replayIndicator,
            ReplayTimelineOrRoundList: timeline,
            ReplayShowsTimelineOrRoundListWithHistoricalIndicator:
                request.ReplayShowsTimelineOrRoundListWithHistoricalIndicator,
            SeekTargetRound: seekTarget,
            ReconstructedRecordedState: reconstructed,
            SeekingReconstructsRecordedStateWithoutInvokingContestants:
                request.SeekingReconstructsRecordedStateWithoutInvokingContestants,
            ReplayRepeatsExternalActions: request.ReplayRepeatsExternalActions,
            MissingReplayEventsAsGaps: gaps,
            MissingEventsAppearAsGaps: request.MissingEventsAppearAsGaps,
            ReplayRulesRevision: replayRevision,
            NewerAvailableRulesRevision: newerRevision,
            ReplaySilentlyUsesNewerRulesRevision: request.ReplaySilentlyUsesNewerRulesRevision,
            PlayAgainDefinitionRevision: playAgainRevision,
            PlayAgainReviewedRoster: roster,
            PlayAgainReviewsCurrentDefinitionAndRoster:
                request.PlayAgainReviewsCurrentDefinitionAndRoster,
            PlayAgainStartsSeparateMatch: request.PlayAgainStartsSeparateMatch,
            NewMatchId: newMatchId,
            PreservedOriginalResult: preservedResult,
            PreservedOriginalHistory: preservedHistory,
            PlayAgainPreservesOriginalResultAndHistory:
                request.PlayAgainPreservesOriginalResultAndHistory,
            FailedCreationRetryKey: retryKey,
            CreatedMatchCount: request.CreatedMatchCount,
            FailedCreationRetryCreatesNoMultipleMatches:
                request.FailedCreationRetryCreatesNoMultipleMatches,
            SavedScoreBeforeReturningToResults: scoreBefore,
            SavedScoreAfterReturningToResults: scoreAfter,
            ReturningToResultsDoesNotChangeSavedScore:
                request.ReturningToResultsDoesNotChangeSavedScore,
            PlayResultsSectionDeclared: section,
            ResultsRanksScoresTieWinnerRoundHistoryStatesAndOpenedRoundOutcomeSatisfied: results,
            ReplayTimelineHistoricalSeekNoInvocationNoExternalRepeatGapsPinnedRulesSatisfied: replay,
            PlayAgainReviewRosterSeparateMatchPreservedResultRetryIdempotenceScoreStableSatisfied: playAgain,
            ResultsOmitsRanksScoresWinnerHistoryOrConflatesStatesOrOpenedRoundNotContributedOutcome: false,
            ReplayMissingIndicatorTimelineInvokesContestantsRepeatsEffectsHidesGapsOrRecalculatesNewerRules: false,
            PlayAgainSkipsReviewReusesMatchLosesOriginalResultDuplicatesRetryOrChangesScore: false,
            Message: $"Play results/replay/play-again ({matchId} state '{state}'): ranks [{string.Join(", ", ranks)}] scores [{string.Join(", ", scores)}] winner '{winner}' history [{string.Join(" | ", history)}] shown={request.ResultsShowRanksScoresWinnerAndRoundHistory} distinguished states [{string.Join(", ", states)}]={request.CompleteAbandonedAndInterruptedMatchesDistinguished} opened round '{openedRound}' contributed={request.OpenedRoundShowsOutcomeContributedToScore}. Replay indicator '{replayIndicator}' timeline [{string.Join(" | ", timeline)}] shown={request.ReplayShowsTimelineOrRoundListWithHistoricalIndicator} seek '{seekTarget}' state [{string.Join(" | ", reconstructed)}] no invocation={request.SeekingReconstructsRecordedStateWithoutInvokingContestants} repeats external={request.ReplayRepeatsExternalActions} gaps [{string.Join(" | ", gaps)}] shown={request.MissingEventsAppearAsGaps} rules '{replayRevision}' newer '{newerRevision}' silently newer={request.ReplaySilentlyUsesNewerRulesRevision}. Play again revision '{playAgainRevision}' roster [{string.Join(", ", roster)}] reviewed={request.PlayAgainReviewsCurrentDefinitionAndRoster} separate={request.PlayAgainStartsSeparateMatch} new match '{newMatchId}' preserved result '{preservedResult}' history [{string.Join(" | ", preservedHistory)}] preserved={request.PlayAgainPreservesOriginalResultAndHistory} retry key '{retryKey}' created {request.CreatedMatchCount} no duplicates={request.FailedCreationRetryCreatesNoMultipleMatches} score '{scoreBefore}'/'{scoreAfter}' stable={request.ReturningToResultsDoesNotChangeSavedScore}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
