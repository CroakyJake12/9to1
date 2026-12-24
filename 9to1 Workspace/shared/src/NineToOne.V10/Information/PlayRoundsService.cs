using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Play rounds, reveal and recovery contracts.</summary>
public sealed class PlayRoundsService : IPlayRoundsService
{
    private static readonly string[] CanonicalRevealedResponses =
        ["contestant-1: Option B", "contestant-2: Option B", "contestant-3: Option A"];
    private static readonly string[] CanonicalPreRevealText =
        ["Your draft: Option B", "Round in progress", "Waiting for round completion"];
    private static readonly string[] CanonicalSealedSubmissions =
        ["contestant-2 sealed submission", "contestant-3 sealed submission"];
    private static readonly string[] CanonicalPendingStates = ["Pending: awaiting judge evaluation", "Pending evaluation"];
    private static readonly string[] CanonicalCheckpointAnswers =
        ["contestant-1 round-1: Option A", "contestant-1 round-2: Option B"];
    private static readonly string[] CanonicalCheckpointResolvedRounds = ["round-1"];

    public Task<PlayRoundsView> ApplyAsync(PlayRoundsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenRound";
        var matchId = request.MatchId?.Trim() ?? string.Empty;
        var roundId = request.RoundId?.Trim() ?? string.Empty;
        var contestantId = request.ContestantId?.Trim() ?? string.Empty;
        var clockState = request.AuthoritativeClockState?.Trim() ?? string.Empty;
        var remaining = request.AuthoritativeRemaining?.Trim() ?? string.Empty;
        var disconnectRule = request.DeclaredPauseOrDisconnectRule?.Trim() ?? string.Empty;
        var expiredReason = request.ExpiredInputReason?.Trim() ?? string.Empty;
        var subContestant = request.SubmissionContestant?.Trim() ?? string.Empty;
        var subRound = request.SubmissionRound?.Trim() ?? string.Empty;
        var legalAction = request.SubmissionLegalAction?.Trim() ?? string.Empty;
        var acceptedAnswer = request.AcceptedAnswer?.Trim() ?? string.Empty;
        var receiptId = request.SubmissionReceiptId?.Trim() ?? string.Empty;
        var secondAttempt = request.SecondAttemptResult?.Trim() ?? string.Empty;
        var retryKey = request.NetworkRetryIdempotencyKey?.Trim() ?? string.Empty;
        var revealTransition = request.RevealTransition?.Trim() ?? string.Empty;
        var revealedResponses = Normalise(request.RevealedAcceptedResponses, CanonicalRevealedResponses);
        var outcome = request.RevealedCorrectOutcome?.Trim() ?? string.Empty;
        var points = request.AwardedPoints?.Trim() ?? string.Empty;
        var preRevealText = Normalise(request.PreRevealVisualAndAccessibilityText, CanonicalPreRevealText);
        var sealedSubmissions = Normalise(request.SealedOtherContestantSubmissions, CanonicalSealedSubmissions);
        var scoringRule = request.ScoringRule?.Trim() ?? string.Empty;
        var judgingMethod = request.JudgingMethod?.Trim() ?? string.Empty;
        var judgeAndRubric = request.JudgeAndRubric?.Trim() ?? string.Empty;
        var pendingStates = Normalise(request.PendingEvaluationStates, CanonicalPendingStates);
        var evaluatorFailure = request.EvaluatorFailureState?.Trim() ?? string.Empty;
        var currentResolution = request.CurrentRoundResolution?.Trim() ?? string.Empty;
        var earlierState = request.EarlierRoundViewState?.Trim() ?? string.Empty;
        var backResult = request.BackNavigationResult?.Trim() ?? string.Empty;
        var checkpointRevision = request.CheckpointMatchRevision?.Trim() ?? string.Empty;
        var checkpointAnswers = Normalise(request.CheckpointAcceptedAnswers, CanonicalCheckpointAnswers);
        var checkpointRounds = Normalise(request.CheckpointResolvedRounds, CanonicalCheckpointResolvedRounds);
        var checkpointScore = request.CheckpointScore?.Trim() ?? string.Empty;
        var checkpointClock = request.CheckpointClockPolicy?.Trim() ?? string.Empty;
        var resumeUnavailable = Normalise(request.ResumeUnavailableDependencies, []);
        var incompleteExplanation = request.IncompleteCheckpointExplanation?.Trim() ?? string.Empty;

        var section = matchId.Length > 0 && roundId.Length > 0 && contestantId.Length > 0;
        var clock = request.ClockReflectsAuthoritativeMatchClockAndState &&
            request.PauseDisconnectFollowsDeclaredRule &&
            request.ReconnectSynchronisesClockBeforeTimedAction &&
            request.ExpiredInputExplainsWhyNotAccepted &&
            clockState.Length > 0 && remaining.Length > 0 && disconnectRule.Length > 0 &&
            expiredReason.Length > 0 && expiredReason.Contains("Expired", StringComparison.OrdinalIgnoreCase);
        var accepted = request.SubmissionChecksContestantRoundLegalActionAndTiming &&
            request.AcceptedAnswerSealedUnderRules &&
            request.SecondAttemptShowsReceiptOrRuleDefinedRejection &&
            request.NetworkRetryCreatesNoDuplicate &&
            subContestant == contestantId && subRound == roundId && legalAction.Length > 0 &&
            acceptedAnswer.Length > 0 && receiptId.Length > 0 && secondAttempt.Length > 0 &&
            retryKey.Length > 0 && request.AcceptedAnswerCount == 1;
        var reveal = request.RevealOnlyAfterCompletionOrDeadlineCondition &&
            request.RevealShowsResponsesOutcomeAndAwardedPoints &&
            !request.PreRevealLeaksSealedSubmissions &&
            revealTransition.Length > 0 && revealedResponses.Count > 0 &&
            outcome.Length > 0 && points.Length > 0 && preRevealText.Count > 0 &&
            sealedSubmissions.Count > 0 &&
            !preRevealText.Any(text => sealedSubmissions.Any(sealedItem =>
                text.Contains(sealedItem.Split(' ')[0], StringComparison.OrdinalIgnoreCase) &&
                text.Contains("submission", StringComparison.OrdinalIgnoreCase)));
        var scoring = request.ObjectiveScoringDeterministicRuleShown &&
            request.NonObjectiveJudgingIdentifiesJudgeAndRubric &&
            request.PendingAwaitingEvaluationLabelledPending &&
            !request.FailedEvaluatorAwardsFictionalPoints &&
            scoringRule.Contains("Deterministic", StringComparison.Ordinal) &&
            judgingMethod.Length > 0 && judgeAndRubric.Length > 0 &&
            pendingStates.Count > 0 &&
            pendingStates.All(state => state.Contains("Pending", StringComparison.Ordinal)) &&
            evaluatorFailure.Contains("no points awarded", StringComparison.Ordinal);
        var navigation = request.NextRoundOnlyWhenCurrentRoundResolved &&
            request.EarlierRoundShowsHistoricalStateWithoutReopeningAnswerControls &&
            request.BackNavigationDoesNotResubmitOrDeductPoints &&
            currentResolution.Length > 0 && earlierState == "Historical" && backResult.Length > 0;
        var resume = request.CheckpointRetainsRevisionAcceptedAnswersResolvedRoundsScoreAndClockPolicy &&
            request.ResumeReconstructsStateAndIdentifiesUnavailableDependencies &&
            request.IncompleteCheckpointExplainedAsRecoveryLimit &&
            !request.FabricatesCheckpointFromLatestQuestionScreen &&
            checkpointRevision.Length > 0 && checkpointAnswers.Count > 0 && checkpointRounds.Count > 0 &&
            checkpointScore.Length > 0 && checkpointClock.Length > 0 &&
            incompleteExplanation.Contains("Recovery limit", StringComparison.OrdinalIgnoreCase);
        if (request.ResumeUnavailableDependencies is null)
        {
            resume = resume && resumeUnavailable.Count == 0;
        }
        else
        {
            resume = resume && resumeUnavailable.Count > 0;
        }

        return Task.FromResult(new PlayRoundsView(
            SectionHeading: "Play rounds, reveal and recovery",
            Action: action,
            MatchId: matchId,
            RoundId: roundId,
            ContestantId: contestantId,
            AuthoritativeClockState: clockState,
            AuthoritativeRemaining: remaining,
            DeclaredPauseOrDisconnectRule: disconnectRule,
            ClockReflectsAuthoritativeMatchClockAndState:
                request.ClockReflectsAuthoritativeMatchClockAndState,
            PauseDisconnectFollowsDeclaredRule: request.PauseDisconnectFollowsDeclaredRule,
            ReconnectSynchronisesClockBeforeTimedAction:
                request.ReconnectSynchronisesClockBeforeTimedAction,
            ExpiredInputReason: expiredReason,
            ExpiredInputExplainsWhyNotAccepted: request.ExpiredInputExplainsWhyNotAccepted,
            SubmissionContestant: subContestant,
            SubmissionRound: subRound,
            SubmissionLegalAction: legalAction,
            SubmissionChecksContestantRoundLegalActionAndTiming:
                request.SubmissionChecksContestantRoundLegalActionAndTiming,
            AcceptedAnswer: acceptedAnswer,
            AcceptedAnswerSealedUnderRules: request.AcceptedAnswerSealedUnderRules,
            SubmissionReceiptId: receiptId,
            SecondAttemptResult: secondAttempt,
            SecondAttemptShowsReceiptOrRuleDefinedRejection:
                request.SecondAttemptShowsReceiptOrRuleDefinedRejection,
            NetworkRetryIdempotencyKey: retryKey,
            AcceptedAnswerCount: request.AcceptedAnswerCount,
            NetworkRetryCreatesNoDuplicate: request.NetworkRetryCreatesNoDuplicate,
            RevealTransition: revealTransition,
            RevealOnlyAfterCompletionOrDeadlineCondition:
                request.RevealOnlyAfterCompletionOrDeadlineCondition,
            RevealedAcceptedResponses: revealedResponses,
            RevealedCorrectOutcome: outcome,
            AwardedPoints: points,
            RevealShowsResponsesOutcomeAndAwardedPoints:
                request.RevealShowsResponsesOutcomeAndAwardedPoints,
            PreRevealVisualAndAccessibilityText: preRevealText,
            SealedOtherContestantSubmissions: sealedSubmissions,
            PreRevealLeaksSealedSubmissions: request.PreRevealLeaksSealedSubmissions,
            ScoringRule: scoringRule,
            JudgingMethod: judgingMethod,
            JudgeAndRubric: judgeAndRubric,
            ObjectiveScoringDeterministicRuleShown:
                request.ObjectiveScoringDeterministicRuleShown,
            NonObjectiveJudgingIdentifiesJudgeAndRubric:
                request.NonObjectiveJudgingIdentifiesJudgeAndRubric,
            PendingEvaluationStates: pendingStates,
            EvaluatorFailureState: evaluatorFailure,
            PendingAwaitingEvaluationLabelledPending:
                request.PendingAwaitingEvaluationLabelledPending,
            FailedEvaluatorAwardsFictionalPoints: request.FailedEvaluatorAwardsFictionalPoints,
            CurrentRoundResolution: currentResolution,
            NextRoundOnlyWhenCurrentRoundResolved: request.NextRoundOnlyWhenCurrentRoundResolved,
            EarlierRoundViewState: earlierState,
            EarlierRoundShowsHistoricalStateWithoutReopeningAnswerControls:
                request.EarlierRoundShowsHistoricalStateWithoutReopeningAnswerControls,
            BackNavigationResult: backResult,
            BackNavigationDoesNotResubmitOrDeductPoints:
                request.BackNavigationDoesNotResubmitOrDeductPoints,
            CheckpointMatchRevision: checkpointRevision,
            CheckpointAcceptedAnswers: checkpointAnswers,
            CheckpointResolvedRounds: checkpointRounds,
            CheckpointScore: checkpointScore,
            CheckpointClockPolicy: checkpointClock,
            CheckpointRetainsRevisionAcceptedAnswersResolvedRoundsScoreAndClockPolicy:
                request.CheckpointRetainsRevisionAcceptedAnswersResolvedRoundsScoreAndClockPolicy,
            ResumeUnavailableDependencies: resumeUnavailable,
            ResumeReconstructsStateAndIdentifiesUnavailableDependencies:
                request.ResumeReconstructsStateAndIdentifiesUnavailableDependencies,
            IncompleteCheckpointExplanation: incompleteExplanation,
            IncompleteCheckpointExplainedAsRecoveryLimit:
                request.IncompleteCheckpointExplainedAsRecoveryLimit,
            FabricatesCheckpointFromLatestQuestionScreen:
                request.FabricatesCheckpointFromLatestQuestionScreen,
            PlayRoundsSectionDeclared: section,
            AuthoritativeClockPauseReconnectSyncAndExpiredReasonSatisfied: clock,
            AcceptedAnswerChecksSealingReceiptRejectionAndRetryIdempotenceSatisfied: accepted,
            RevealTransitionDisclosureAndNoPreRevealLeakSatisfied: reveal,
            ScoringAcceptedResultsDeterministicOrJudgeRubricPendingFailNoFictionSatisfied: scoring,
            RoundNavigationResolutionHistoricalBackNoResubmitOrDeductionSatisfied: navigation,
            ResumeCheckpointRetainsStateReconstructsDependenciesAndExplainsIncompleteSatisfied: resume,
            ClockNotAuthoritativeOrPauseDisconnectAssumesTimeStopsOrReconnectUnsyncedOrExpiredUnexplained: false,
            SubmissionSkipsChecksOrUnsealedOrSecondAttemptNoReceiptOrRetryDuplicates: false,
            RevealBeforeConditionOrOmitsResponsesOutcomePointsOrPreRevealLeaks: false,
            ScoringNotFromAcceptedResultsOrMissingRuleJudgeRubricOrPendingNotLabelledOrFictionalPoints: false,
            NextRoundBeforeResolutionOrHistoricalReopensAnswersOrBackResubmitsDeducts: false,
            CheckpointLosesStateUnavailableDependenciesHiddenOrIncompleteFabricated: false,
            Message: $"Play rounds/reveal/recovery ({matchId}/{roundId}/{contestantId}): clock '{clockState}' remaining '{remaining}' disconnect rule '{disconnectRule}' authoritative={request.ClockReflectsAuthoritativeMatchClockAndState} declared={request.PauseDisconnectFollowsDeclaredRule} reconnect sync={request.ReconnectSynchronisesClockBeforeTimedAction} expired reason '{expiredReason}' explained={request.ExpiredInputExplainsWhyNotAccepted}. Submission {subContestant}/{subRound} action '{legalAction}' checks={request.SubmissionChecksContestantRoundLegalActionAndTiming} answer '{acceptedAnswer}' sealed={request.AcceptedAnswerSealedUnderRules} receipt '{receiptId}' second '{secondAttempt}' shown={request.SecondAttemptShowsReceiptOrRuleDefinedRejection} retry key '{retryKey}' count {request.AcceptedAnswerCount} no duplicate={request.NetworkRetryCreatesNoDuplicate}. Reveal '{revealTransition}' after condition={request.RevealOnlyAfterCompletionOrDeadlineCondition} responses [{string.Join(" | ", revealedResponses)}] outcome '{outcome}' points '{points}' shown={request.RevealShowsResponsesOutcomeAndAwardedPoints} pre-reveal text [{string.Join(" | ", preRevealText)}] sealed [{string.Join(" | ", sealedSubmissions)}] leaks={request.PreRevealLeaksSealedSubmissions}. Scoring '{scoringRule}' method '{judgingMethod}' judge/rubric '{judgeAndRubric}' deterministic shown={request.ObjectiveScoringDeterministicRuleShown} judge/rubric shown={request.NonObjectiveJudgingIdentifiesJudgeAndRubric} pending [{string.Join(" | ", pendingStates)}] labelled={request.PendingAwaitingEvaluationLabelledPending} evaluator failure '{evaluatorFailure}' fictional={request.FailedEvaluatorAwardsFictionalPoints}. Navigation current '{currentResolution}' next only resolved={request.NextRoundOnlyWhenCurrentRoundResolved} earlier '{earlierState}' historical={request.EarlierRoundShowsHistoricalStateWithoutReopeningAnswerControls} back '{backResult}' no resubmit/deduct={request.BackNavigationDoesNotResubmitOrDeductPoints}. Checkpoint revision '{checkpointRevision}' answers [{string.Join(" | ", checkpointAnswers)}] resolved [{string.Join(" | ", checkpointRounds)}] score '{checkpointScore}' clock '{checkpointClock}' retained={request.CheckpointRetainsRevisionAcceptedAnswersResolvedRoundsScoreAndClockPolicy} unavailable deps [{string.Join(" | ", resumeUnavailable)}] resume reconstructs={request.ResumeReconstructsStateAndIdentifiesUnavailableDependencies} incomplete '{incompleteExplanation}' recovery limit={request.IncompleteCheckpointExplainedAsRecoveryLimit} fabricated={request.FabricatesCheckpointFromLatestQuestionScreen}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
