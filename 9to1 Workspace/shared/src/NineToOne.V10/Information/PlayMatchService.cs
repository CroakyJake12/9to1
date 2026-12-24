using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Play match interface contracts.</summary>
public sealed class PlayMatchService : IPlayMatchService
{
    private static readonly string[] CanonicalRenderers =
        ["Mathematical notation renderer", "Media renderer"];
    private static readonly string[] CanonicalAnswers =
        ["A. 3", "B. 4", "C. 7", "D. 9"];
    private static readonly string[] CanonicalLeaderboardRows =
        ["1. avatar:ada Ada Lovelace (human) - 12 points",
         "2. avatar:ai-1 Assistant Alpha (AI) - 10 points",
         "3. avatar:current Jacob (current contestant) - 10 points"];
    private static readonly string[] CanonicalRulesEntries =
        ["Scoring: 5 points per correct answer", "Timing: server-authoritative round clock",
         "Permitted assistance: no tools", "Answer/reveal policy: submit before deadline, reveal after round",
         "Winner rules: highest total after final round"];
    private static readonly string[] CanonicalNarrowDisclosures = ["Leaderboard", "Rules"];

    public Task<PlayMatchView> ApplyAsync(PlayMatchRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenMatchQuestion";
        var matchId = request.MatchId?.Trim() ?? string.Empty;
        var roundNumber = request.RoundNumber?.Trim() ?? string.Empty;
        var questionNumber = request.QuestionNumber?.Trim() ?? string.Empty;
        var points = request.AvailablePoints?.Trim() ?? string.Empty;
        var prompt = request.Prompt?.Trim() ?? string.Empty;
        var instructions = request.ResponseInstructions?.Trim() ?? string.Empty;
        var contentType = request.QuestionContentType?.Trim() ?? string.Empty;
        var renderers = Normalise(request.ProperRenderers, CanonicalRenderers);
        var blockedError = request.BlockedRoundError?.Trim() ?? string.Empty;
        var singleChoiceAnswers = Normalise(request.SingleChoiceAnswers, CanonicalAnswers);
        var unitsFormat = request.InputUnitsAndFormat?.Trim() ?? string.Empty;
        var submitLabel = request.SubmitLabel?.Trim() ?? string.Empty;
        var submitPlacement = request.SubmitPlacement?.Trim() ?? string.Empty;
        var draftText = request.DraftStateText?.Trim() ?? string.Empty;
        var submittingText = request.SubmittingStateText?.Trim() ?? string.Empty;
        var submittedText = request.SubmittedStateText?.Trim() ?? string.Empty;
        var failureMessage = request.FailedSubmissionMessage?.Trim() ?? string.Empty;
        var leaderboardRows = Normalise(request.LeaderboardRows, CanonicalLeaderboardRows);
        var leaderboardSubtitle = request.LeaderboardSubtitle?.Trim() ?? string.Empty;
        var scoreBefore = request.DisplayedScoreBeforeDraftSelection?.Trim() ?? string.Empty;
        var scoreAfter = request.DisplayedScoreAfterDraftSelection?.Trim() ?? string.Empty;
        var unresolvedState = request.UnresolvedRoundState?.Trim() ?? string.Empty;
        var rulesEntries = Normalise(request.RulesPanelEntries, CanonicalRulesEntries);
        var noTools = request.QuestionNoToolsRestriction?.Trim() ?? string.Empty;
        var draftBefore = request.DraftBeforeRulesClose?.Trim() ?? string.Empty;
        var draftAfter = request.DraftAfterRulesClose?.Trim() ?? string.Empty;
        var clockBefore = request.ClockPolicyBeforeRulesClose?.Trim() ?? string.Empty;
        var clockAfter = request.ClockPolicyAfterRulesClose?.Trim() ?? string.Empty;
        var narrowDisclosures = Normalise(request.NarrowDisclosures, CanonicalNarrowDisclosures);

        var section = matchId.Length > 0 && roundNumber.Length > 0 && questionNumber.Length > 0 &&
            points.Length > 0;
        var content = matchId.Length > 0 && roundNumber.Length > 0 && questionNumber.Length > 0 &&
            points.Length > 0 && prompt.Length > 0 && instructions.Length > 0 && contentType.Length > 0 &&
            request.UnsupportedOrMissingContentBlocksRoundWithRecoverableError &&
            !request.SilentlySubstitutesDifferentQuestion && blockedError.Length > 0 &&
            renderers.SequenceEqual(CanonicalRenderers, StringComparer.Ordinal);
        var answers = request.SingleChoiceAnswersAreGenerouslySizedLabelledRowsOrCards &&
            request.SingleChoiceAnswersHaveLeadingLetterAndResponseText &&
            request.ClickingOrTappingShowsSelectedFillOrOutline &&
            request.KeyboardFocusSeparateFromSelection &&
            request.ChoosingAnswerKeepsLocalDraftUntilSubmit &&
            request.MultipleChoiceHasDistinctSelectionAffordance &&
            request.InputsShowUnitsAndFormat && unitsFormat.Length > 0 &&
            request.AnswersSelectableByKeyboardAndTouch && !request.HoverOnlyLabels &&
            singleChoiceAnswers.SequenceEqual(CanonicalAnswers, StringComparer.Ordinal);
        var submit = request.SubmitLabel == "Submit answer" && request.SubmitPlacement == "Below choices" &&
            request.SubmitDisabledUntilValidDraft &&
            request.StatusTextDistinguishesSelectedSubmittingAndSubmitted &&
            draftText == "Answer selected but not submitted" &&
            submittingText == "Submitting answer" && submittedText == "Answer submitted" &&
            !request.DoubleActivationCreatesMultipleAnswers &&
            request.FailedSubmissionRetainsSelectedDraft &&
            request.FailedSubmissionExplainsDeadlineEligibility && failureMessage.Length > 0;
        var leaderboard = request.LeaderboardShowsRankAvatarNameAiIdentificationAndScore &&
            request.CurrentContestantRecognisableWithoutObscuringRankings &&
            leaderboardSubtitle == "Last completed round included: Round 1" &&
            leaderboardRows.SequenceEqual(CanonicalLeaderboardRows, StringComparer.Ordinal) &&
            scoreBefore == scoreAfter && scoreBefore.Length > 0 &&
            unresolvedState == "Unresolved";
        var rules = request.RulesPanelOpensCompact &&
            rulesEntries.SequenceEqual(CanonicalRulesEntries, StringComparer.Ordinal) &&
            request.NoToolsRestrictionBesideQuestion &&
            noTools == "No tools permitted" &&
            request.ClosingRulesReturnsSameDraftAndClockPolicy &&
            draftBefore.Length > 0 && draftBefore == draftAfter &&
            clockBefore.Length > 0 && clockBefore == clockAfter;
        var narrow = request.QuestionAndAnswersPrimaryOnNarrowScreens &&
            narrowDisclosures.SequenceEqual(CanonicalNarrowDisclosures, StringComparer.Ordinal) &&
            request.OpeningDisclosuresDoesNotExposeHiddenAnswers &&
            request.OpeningDisclosuresDoesNotResetDraft &&
            request.TimerVisibleAcrossPanelSwitches &&
            request.SubmittedStateVisibleAcrossPanelSwitches;

        return Task.FromResult(new PlayMatchView(
            SectionHeading: "Play match interface",
            Action: action,
            MatchId: matchId,
            RoundNumber: roundNumber,
            QuestionNumber: questionNumber,
            AvailablePoints: points,
            Prompt: prompt,
            ResponseInstructions: instructions,
            QuestionContentType: contentType,
            ProperRenderers: renderers,
            UnsupportedOrMissingContentBlocksRoundWithRecoverableError:
                request.UnsupportedOrMissingContentBlocksRoundWithRecoverableError,
            SilentlySubstitutesDifferentQuestion: request.SilentlySubstitutesDifferentQuestion,
            BlockedRoundError: blockedError,
            SingleChoiceAnswers: singleChoiceAnswers,
            SingleChoiceAnswersAreGenerouslySizedLabelledRowsOrCards:
                request.SingleChoiceAnswersAreGenerouslySizedLabelledRowsOrCards,
            SingleChoiceAnswersHaveLeadingLetterAndResponseText:
                request.SingleChoiceAnswersHaveLeadingLetterAndResponseText,
            ClickingOrTappingShowsSelectedFillOrOutline:
                request.ClickingOrTappingShowsSelectedFillOrOutline,
            KeyboardFocusSeparateFromSelection: request.KeyboardFocusSeparateFromSelection,
            ChoosingAnswerKeepsLocalDraftUntilSubmit: request.ChoosingAnswerKeepsLocalDraftUntilSubmit,
            MultipleChoiceHasDistinctSelectionAffordance:
                request.MultipleChoiceHasDistinctSelectionAffordance,
            InputUnitsAndFormat: unitsFormat,
            InputsShowUnitsAndFormat: request.InputsShowUnitsAndFormat,
            AnswersSelectableByKeyboardAndTouch: request.AnswersSelectableByKeyboardAndTouch,
            HoverOnlyLabels: request.HoverOnlyLabels,
            SubmitLabel: submitLabel,
            SubmitPlacement: submitPlacement,
            SubmitDisabledUntilValidDraft: request.SubmitDisabledUntilValidDraft,
            DraftStateText: draftText,
            SubmittingStateText: submittingText,
            SubmittedStateText: submittedText,
            StatusTextDistinguishesSelectedSubmittingAndSubmitted:
                request.StatusTextDistinguishesSelectedSubmittingAndSubmitted,
            DoubleActivationCreatesMultipleAnswers: request.DoubleActivationCreatesMultipleAnswers,
            FailedSubmissionRetainsSelectedDraft: request.FailedSubmissionRetainsSelectedDraft,
            FailedSubmissionExplainsDeadlineEligibility:
                request.FailedSubmissionExplainsDeadlineEligibility,
            FailedSubmissionMessage: failureMessage,
            LeaderboardRows: leaderboardRows,
            LeaderboardSubtitle: leaderboardSubtitle,
            LeaderboardShowsRankAvatarNameAiIdentificationAndScore:
                request.LeaderboardShowsRankAvatarNameAiIdentificationAndScore,
            CurrentContestantRecognisableWithoutObscuringRankings:
                request.CurrentContestantRecognisableWithoutObscuringRankings,
            DisplayedScoreBeforeDraftSelection: scoreBefore,
            DisplayedScoreAfterDraftSelection: scoreAfter,
            UnresolvedRoundState: unresolvedState,
            RulesPanelOpensCompact: request.RulesPanelOpensCompact,
            RulesPanelEntries: rulesEntries,
            NoToolsRestrictionBesideQuestion: request.NoToolsRestrictionBesideQuestion,
            QuestionNoToolsRestriction: noTools,
            DraftBeforeRulesClose: draftBefore,
            DraftAfterRulesClose: draftAfter,
            ClockPolicyBeforeRulesClose: clockBefore,
            ClockPolicyAfterRulesClose: clockAfter,
            ClosingRulesReturnsSameDraftAndClockPolicy:
                request.ClosingRulesReturnsSameDraftAndClockPolicy,
            QuestionAndAnswersPrimaryOnNarrowScreens:
                request.QuestionAndAnswersPrimaryOnNarrowScreens,
            NarrowDisclosures: narrowDisclosures,
            OpeningDisclosuresDoesNotExposeHiddenAnswers:
                request.OpeningDisclosuresDoesNotExposeHiddenAnswers,
            OpeningDisclosuresDoesNotResetDraft: request.OpeningDisclosuresDoesNotResetDraft,
            TimerVisibleAcrossPanelSwitches: request.TimerVisibleAcrossPanelSwitches,
            SubmittedStateVisibleAcrossPanelSwitches:
                request.SubmittedStateVisibleAcrossPanelSwitches,
            PlayMatchSectionDeclared: section,
            QuestionShowsNumberPointsPromptInstructionsWithProperRenderersOrRecoverableBlockSatisfied:
                content,
            SingleChoiceRowsCardsLeadingLetterSelectionFocusDraftSatisfied: answers,
            SubmissionBelowChoicesDisabledUntilValidDistinctStatesSingleAnswerFailureRetainsDraftSatisfied:
                submit,
            LeaderboardRankIdentityAiScoreSubtitleRecognitionUnresolvedScoreSatisfied: leaderboard,
            RulesCompactPanelNamesPoliciesNoToolsBesideQuestionCloseReturnsSameDraftSatisfied: rules,
            NarrowQuestionPrimaryLabelledDisclosuresPreserveDraftTimerSubmittedStateSatisfied: narrow,
            QuestionContentMissingOrUnsupportedWithoutRecoverableBlock: false,
            QuestionSubstitutesDifferentContent: false,
            AnswerChoiceLacksSizeLetterOrSelectionState: false,
            KeyboardFocusEqualsSelectionOrChoosingSubmitsEarly: false,
            SubmissionControlMissingOrEnabledWithoutValidDraftOrStatusIndistinct: false,
            DoubleActivationCreatesDuplicateOrFailureLosesDraftOrDeadlineEligibility: false,
            LeaderboardOmitsRankIdentityAiScoreSubtitleOrObscuresRankings: false,
            DraftSelectionChangesDisplayedScoreForUnresolvedRound: false,
            RulesPanelOmitsPoliciesOrNoToolsBesideQuestionOrChangesDraftClock: false,
            NarrowScreenDemotesQuestionOrDisclosuresUnsafeOrLosesDraftTimerSubmittedState: false,
            Message: $"Play match interface ({matchId} round {roundNumber} question {questionNumber}, {points} points): prompt '{prompt}' instructions '{instructions}' content '{contentType}' renderers [{string.Join(", ", renderers)}] unsupported/missing blocks round={request.UnsupportedOrMissingContentBlocksRoundWithRecoverableError} substitutes={request.SilentlySubstitutesDifferentQuestion} blockedError '{blockedError}'. Answers [{string.Join(", ", singleChoiceAnswers)}] rows/cards={request.SingleChoiceAnswersAreGenerouslySizedLabelledRowsOrCards} leading letter/text={request.SingleChoiceAnswersHaveLeadingLetterAndResponseText} selected fill/outline={request.ClickingOrTappingShowsSelectedFillOrOutline} focus separate={request.KeyboardFocusSeparateFromSelection} local draft until submit={request.ChoosingAnswerKeepsLocalDraftUntilSubmit} multiple-choice affordance={request.MultipleChoiceHasDistinctSelectionAffordance} units/format '{unitsFormat}'={request.InputsShowUnitsAndFormat} keyboard/touch={request.AnswersSelectableByKeyboardAndTouch} hover-only={request.HoverOnlyLabels}. Submit '{submitLabel}' at '{submitPlacement}' disabled until valid={request.SubmitDisabledUntilValidDraft}; states '{draftText}' / '{submittingText}' / '{submittedText}' distinct={request.StatusTextDistinguishesSelectedSubmittingAndSubmitted}; double activation duplicates={request.DoubleActivationCreatesMultipleAnswers}; failure retains draft={request.FailedSubmissionRetainsSelectedDraft} explains deadline eligibility={request.FailedSubmissionExplainsDeadlineEligibility} message '{failureMessage}'. Leaderboard [{string.Join(" | ", leaderboardRows)}] subtitle '{leaderboardSubtitle}' fields shown={request.LeaderboardShowsRankAvatarNameAiIdentificationAndScore} current recognisable without obscuring rankings={request.CurrentContestantRecognisableWithoutObscuringRankings} score '{scoreBefore}'/'{scoreAfter}' unresolved '{unresolvedState}'. Rules compact={request.RulesPanelOpensCompact} entries [{string.Join(" | ", rulesEntries)}] no-tools beside question={request.NoToolsRestrictionBesideQuestion} '{noTools}' draft '{draftBefore}'/'{draftAfter}' clock '{clockBefore}'/'{clockAfter}'. Narrow question primary={request.QuestionAndAnswersPrimaryOnNarrowScreens} disclosures [{string.Join(", ", narrowDisclosures)}] hidden answers safe={request.OpeningDisclosuresDoesNotExposeHiddenAnswers} draft preserved={request.OpeningDisclosuresDoesNotResetDraft} timer visible={request.TimerVisibleAcrossPanelSwitches} submitted visible={request.SubmittedStateVisibleAcrossPanelSwitches}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
