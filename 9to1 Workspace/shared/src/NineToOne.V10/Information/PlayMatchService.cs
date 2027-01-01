using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Play match interface contracts.</summary>
public sealed class PlayMatchService : IPlayMatchService
{
    private static readonly string[] CanonicalRenderers =
        ["Mathematical notation renderer", "Media renderer"];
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
        var singleChoiceAnswers = Normalise(request.SingleChoiceAnswers, []);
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
        var recoverable = request.UnsupportedOrMissingContentBlocksRoundWithRecoverableError &&
            blockedError.Length > 0;
        var question = section && prompt.Length is > 0 and <= 2048 &&
            !prompt.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) &&
            instructions.Length > 0 && contentType.Length > 0 &&
            renderers.SequenceEqual(CanonicalRenderers, StringComparer.Ordinal);
        var content = question && recoverable && !request.SilentlySubstitutesDifferentQuestion;
        var localDraft = request.KeyboardFocusSeparateFromSelection &&
            request.ChoosingAnswerKeepsLocalDraftUntilSubmit;
        var choices = request.SingleChoiceAnswersAreGenerouslySizedLabelledRowsOrCards &&
            request.SingleChoiceAnswersHaveLeadingLetterAndResponseText &&
            request.ClickingOrTappingShowsSelectedFillOrOutline &&
            request.MultipleChoiceHasDistinctSelectionAffordance &&
            request.InputsShowUnitsAndFormat && unitsFormat.Length > 0 &&
            request.AnswersSelectableByKeyboardAndTouch && !request.HoverOnlyLabels &&
            HasDistinctChoices(singleChoiceAnswers);
        var answers = choices && localDraft;
        var control = submitLabel == "Submit answer" && submitPlacement == "Below choices" &&
            request.SubmitDisabledUntilValidDraft &&
            request.StatusTextDistinguishesSelectedSubmittingAndSubmitted &&
            draftText == "Answer selected but not submitted" &&
            submittingText == "Submitting answer" && submittedText == "Answer submitted";
        var safeRetry = !request.DoubleActivationCreatesMultipleAnswers &&
            request.FailedSubmissionRetainsSelectedDraft &&
            request.FailedSubmissionExplainsDeadlineEligibility && failureMessage.Length > 0;
        var submit = control && safeRetry;
        var rankings = request.LeaderboardShowsRankAvatarNameAiIdentificationAndScore &&
            request.CurrentContestantRecognisableWithoutObscuringRankings &&
            leaderboardSubtitle == "Last completed round included: Round 1" &&
            leaderboardRows.SequenceEqual(CanonicalLeaderboardRows, StringComparer.Ordinal);
        var stableScore = scoreBefore == scoreAfter && scoreBefore.Length > 0 &&
            unresolvedState == "Unresolved";
        var leaderboard = rankings && stableScore;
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
            QuestionContentMissingOrUnsupportedWithoutRecoverableBlock: !recoverable,
            QuestionSubstitutesDifferentContent: request.SilentlySubstitutesDifferentQuestion,
            AnswerChoiceLacksSizeLetterOrSelectionState: !choices,
            KeyboardFocusEqualsSelectionOrChoosingSubmitsEarly: !localDraft,
            SubmissionControlMissingOrEnabledWithoutValidDraftOrStatusIndistinct: !control,
            DoubleActivationCreatesDuplicateOrFailureLosesDraftOrDeadlineEligibility: !safeRetry,
            LeaderboardOmitsRankIdentityAiScoreSubtitleOrObscuresRankings: !rankings,
            DraftSelectionChangesDisplayedScoreForUnresolvedRound: scoreBefore != scoreAfter,
            RulesPanelOmitsPoliciesOrNoToolsBesideQuestionOrChangesDraftClock: !rules,
            NarrowScreenDemotesQuestionOrDisclosuresUnsafeOrLosesDraftTimerSubmittedState: !narrow,
            Message: !question && recoverable ? blockedError :
                content && answers && submit && leaderboard && rules && narrow
                    ? "The question and answer controls passed the match checks."
                    : "The round is blocked. Check the question, choices and match controls.",
            DateTimeOffset.UtcNow));
    }

    // Keep positions even for malformed input. Dropping an empty row would
    // associate the next response with a different answer letter.
    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value?.Trim() ?? string.Empty).ToList();

    private static bool HasDistinctChoices(IReadOnlyList<string> rows)
    {
        if (rows.Count is < 2 or > 8) return false;
        var choices = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Length < 4 || row[0] != 'A' + i || row[1] != '.' || row[2] != ' ' ||
                row.Any(char.IsControl))
                return false;
            var text = row[3..].Trim();
            if (text.Length is < 1 or > 512 || !choices.Add(text)) return false;
        }
        return true;
    }
}
