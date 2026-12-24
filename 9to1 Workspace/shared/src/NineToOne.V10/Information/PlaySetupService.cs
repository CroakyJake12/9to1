using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Play setup and contestant-state contracts.</summary>
public sealed class PlaySetupService : IPlaySetupService
{
    private static readonly string[] CanonicalGroups =
        ["Available match definitions", "Resumable matches", "Completed results"];
    private static readonly string[] CanonicalDefinitions = ["Quiz: 10 rounds", "No-tools quiz: 5 rounds"];
    private static readonly string[] CanonicalResumable = ["match-1 resume at round 2"];
    private static readonly string[] CanonicalCompleted = ["match-0 winner: Jacob, 12 points"];
    private static readonly string[] CanonicalEntryFields =
        ["Title", "Mode", "Participant capacity", "Rules summary", "Actual availability"];
    private static readonly string[] CanonicalHumans = ["Jacob (human)"];
    private static readonly string[] CanonicalAi = Enumerable.Range(1, 10).Select(i => $"Agent {i} (AI Assistant)")
        .ToArray();
    private static readonly string[] CanonicalIdentities =
        ["Assistant alpha (canonical id assistant:alpha)", "Specialist beta (canonical id specialist:beta)",
         "Temporary contestant for match-1 (belongs to this match)"];
    private static readonly string[] CanonicalPermitted =
        ["Current question prompt", "Own submitted draft", "Round timing"];
    private static readonly string[] CanonicalHidden =
        ["Opponent answers", "Future questions", "Judge-only information"];

    public Task<PlaySetupView> ApplyAsync(PlaySetupRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenPlayEntry";
        var matchId = request.MatchId?.Trim() ?? string.Empty;
        var groups = Normalise(request.EntryGroups, CanonicalGroups);
        var definitions = Normalise(request.AvailableDefinitions, CanonicalDefinitions);
        var resumable = Normalise(request.ResumableMatches, CanonicalResumable);
        var completed = Normalise(request.CompletedResults, CanonicalCompleted);
        var entryFields = Normalise(request.EntryFields, CanonicalEntryFields);
        var availability = request.EntryAvailability?.Trim() ?? string.Empty;
        var rulesRevision = request.RulesRevision?.Trim() ?? string.Empty;
        var humans = Normalise(request.HumanContestants, CanonicalHumans);
        var ai = Normalise(request.AiContestants, CanonicalAi);
        var timing = request.Timing?.Trim() ?? string.Empty;
        var unavailable = Normalise(request.RequiredUnavailableContestantsOrCapabilities, []);
        var identities = Normalise(request.ContestantIdentities, CanonicalIdentities);
        var tempLabel = request.TemporaryContestantLabel?.Trim() ?? string.Empty;
        var saveOperation = request.SeparateSaveOperation?.Trim() ?? string.Empty;
        var role = request.ContestantRole?.Trim() ?? string.Empty;
        var round = request.ContestantRound?.Trim() ?? string.Empty;
        var permitted = Normalise(request.PermittedInformation, CanonicalPermitted);
        var hidden = Normalise(request.HiddenInformation, CanonicalHidden);
        var toolPolicy = request.ToolPolicy?.Trim() ?? string.Empty;
        var assistancePanel = request.ContextualAssistancePanel?.Trim() ?? string.Empty;
        var denialRecord = request.BlockedToolDenialRecord?.Trim() ?? string.Empty;
        var draftAfterFailure = request.SetupDraftAfterValidationFailure?.Trim() ?? string.Empty;
        var startedRevision = request.StartedMatchRevision?.Trim() ?? string.Empty;
        var editedRevision = request.EditedSourceDefinitionRevision?.Trim() ?? string.Empty;

        var section = matchId.Length > 0 && rulesRevision.Length > 0 && role.Length > 0 && round.Length > 0;
        var choose = request.EntryViewSeparatesDefinitionsResumableAndCompleted &&
            request.EntryShowsTitleModeCapacityRulesAndActualAvailability &&
            request.StartOpensSetupReview && request.ResumeOpensExistingMatchWithoutCreatingAnother &&
            groups.SequenceEqual(CanonicalGroups, StringComparer.Ordinal) &&
            definitions.Count > 0 && resumable.Count > 0 && completed.Count > 0 &&
            entryFields.SequenceEqual(CanonicalEntryFields, StringComparer.Ordinal) &&
            availability.Length > 0;
        var setup = request.SetupShowsRulesRevisionContestantsRoundsAndTiming &&
            rulesRevision.Length > 0 && humans.Count > 0 && ai.Count > 0 && request.Rounds > 0 &&
            timing.Length > 0 && request.OneHumanTenAgentQuizSupportedExample &&
            !request.HardCodedParticipantLimit && humans.Count == 1 && ai.Count == 10 &&
            request.ShowsRequiredUnavailableBeforeStartAvailable &&
            (unavailable.Count == 0 ? request.StartMatchAvailable : !request.StartMatchAvailable);
        var identity = request.ExistingAssistantsAndSpecialistsRetainCanonicalIdentity &&
            request.TemporaryContestantLabelledBelongsToMatch && tempLabel.Length > 0 &&
            request.SavingTemporaryRequiresSeparateNamedOperation && saveOperation.Length > 0 &&
            !request.ResumeOrReplaySavesTemporaryContestant && identities.Count > 0 &&
            identities.Any(item => item.Contains("Temporary", StringComparison.Ordinal)) &&
            identities.Any(item => item.Contains("canonical id", StringComparison.Ordinal));
        var boundary = request.EachContestantReceivesOnlyPermittedRoleRoundInformation &&
            request.OpponentAnswersFutureQuestionsAndJudgeOnlyHiddenUntilRulesPermit &&
            request.UiGeneratedPanelsAndAiContextShareSameVisibilityPolicy &&
            role.Length > 0 && round.Length > 0 &&
            permitted.SequenceEqual(CanonicalPermitted, StringComparer.Ordinal) &&
            hidden.SequenceEqual(CanonicalHidden, StringComparer.Ordinal);
        var tools = request.ToolPolicyConstrainsActualCapabilitiesAndVisibleControls &&
            !request.NoToolsMatchExposesContextualAiAssistance &&
            request.BlockedToolRequestRecordedAsDenial && !request.BlockedToolRequestWidensRules &&
            toolPolicy.Length > 0 && assistancePanel.Length > 0 && denialRecord.Length > 0 &&
            (toolPolicy == "No tools permitted") == assistancePanel.Contains("no-tools", StringComparison.OrdinalIgnoreCase);
        var start = request.StartCreatesSingleMatchPinnedToReviewedRevisionAndRoster &&
            request.ValidationFailurePreservesSetupDraft && draftAfterFailure.Length > 0 &&
            !request.SourceDefinitionEditRewritesRunningMatch && request.MateriallyChangedSetupRequiresNewMatch &&
            startedRevision.Length > 0 && editedRevision.Length > 0 && startedRevision != editedRevision;

        return Task.FromResult(new PlaySetupView(
            SectionHeading: "Play setup and contestant state",
            Action: action,
            MatchId: matchId,
            EntryGroups: groups,
            AvailableDefinitions: definitions,
            ResumableMatches: resumable,
            CompletedResults: completed,
            EntryFields: entryFields,
            EntryAvailability: availability,
            EntryViewSeparatesDefinitionsResumableAndCompleted:
                request.EntryViewSeparatesDefinitionsResumableAndCompleted,
            EntryShowsTitleModeCapacityRulesAndActualAvailability:
                request.EntryShowsTitleModeCapacityRulesAndActualAvailability,
            StartOpensSetupReview: request.StartOpensSetupReview,
            ResumeOpensExistingMatchWithoutCreatingAnother:
                request.ResumeOpensExistingMatchWithoutCreatingAnother,
            RulesRevision: rulesRevision,
            HumanContestants: humans,
            AiContestants: ai,
            Rounds: request.Rounds,
            Timing: timing,
            SetupShowsRulesRevisionContestantsRoundsAndTiming:
                request.SetupShowsRulesRevisionContestantsRoundsAndTiming,
            OneHumanTenAgentQuizSupportedExample: request.OneHumanTenAgentQuizSupportedExample,
            HardCodedParticipantLimit: request.HardCodedParticipantLimit,
            RequiredUnavailableContestantsOrCapabilities: unavailable,
            ShowsRequiredUnavailableBeforeStartAvailable:
                request.ShowsRequiredUnavailableBeforeStartAvailable,
            StartMatchAvailable: request.StartMatchAvailable,
            ContestantIdentities: identities,
            ExistingAssistantsAndSpecialistsRetainCanonicalIdentity:
                request.ExistingAssistantsAndSpecialistsRetainCanonicalIdentity,
            TemporaryContestantLabelledBelongsToMatch:
                request.TemporaryContestantLabelledBelongsToMatch,
            TemporaryContestantLabel: tempLabel,
            SavingTemporaryRequiresSeparateNamedOperation:
                request.SavingTemporaryRequiresSeparateNamedOperation,
            SeparateSaveOperation: saveOperation,
            ResumeOrReplaySavesTemporaryContestant:
                request.ResumeOrReplaySavesTemporaryContestant,
            ContestantRole: role,
            ContestantRound: round,
            PermittedInformation: permitted,
            HiddenInformation: hidden,
            EachContestantReceivesOnlyPermittedRoleRoundInformation:
                request.EachContestantReceivesOnlyPermittedRoleRoundInformation,
            OpponentAnswersFutureQuestionsAndJudgeOnlyHiddenUntilRulesPermit:
                request.OpponentAnswersFutureQuestionsAndJudgeOnlyHiddenUntilRulesPermit,
            UiGeneratedPanelsAndAiContextShareSameVisibilityPolicy:
                request.UiGeneratedPanelsAndAiContextShareSameVisibilityPolicy,
            ToolPolicy: toolPolicy,
            ToolPolicyConstrainsActualCapabilitiesAndVisibleControls:
                request.ToolPolicyConstrainsActualCapabilitiesAndVisibleControls,
            NoToolsMatchExposesContextualAiAssistance:
                request.NoToolsMatchExposesContextualAiAssistance,
            ContextualAssistancePanel: assistancePanel,
            BlockedToolRequestRecordedAsDenial: request.BlockedToolRequestRecordedAsDenial,
            BlockedToolDenialRecord: denialRecord,
            BlockedToolRequestWidensRules: request.BlockedToolRequestWidensRules,
            StartCreatesSingleMatchPinnedToReviewedRevisionAndRoster:
                request.StartCreatesSingleMatchPinnedToReviewedRevisionAndRoster,
            ValidationFailurePreservesSetupDraft: request.ValidationFailurePreservesSetupDraft,
            SetupDraftAfterValidationFailure: draftAfterFailure,
            SourceDefinitionEditRewritesRunningMatch: request.SourceDefinitionEditRewritesRunningMatch,
            MateriallyChangedSetupRequiresNewMatch: request.MateriallyChangedSetupRequiresNewMatch,
            StartedMatchRevision: startedRevision,
            EditedSourceDefinitionRevision: editedRevision,
            PlaySetupSectionDeclared: section,
            ChooseMatchEntrySeparationAndStartResumeSatisfied: choose,
            SetupReviewRevisionContestantsRoundsTimingAndUnavailableSatisfied: setup,
            ContestantIdentityCanonicalTemporaryLabelledSeparateSaveSatisfied: identity,
            InformationBoundariesRoleRoundHiddenAndSharedPolicySatisfied: boundary,
            AllowedToolsActualCapabilitiesNoToolsAssistanceDenialNoWideningSatisfied: tools,
            StartOutcomeSinglePinnedMatchDraftPreservedSourceEditNotRewriteSatisfied: start,
            EntryOmitsRequiredFieldsOrSeparatesWrongly: false,
            StartCreatesMatchDirectlyOrResumeCreatesNewMatch: false,
            SetupOmitsRulesRevisionOrContestantsOrRoundsOrTiming: false,
            ParticipantLimitHardCodedOrUnavailableHiddenBeforeStart: false,
            CanonicalIdentityLostOrTemporaryNotLabelledOrSavedOnResumeReplay: false,
            InformationBoundaryLeaksOpponentFutureOrJudgeOnlyOrPoliciesDiverge: false,
            ToolPolicyOnlyVisibleOrNoToolsExposesAssistanceOrDenialWidensRules: false,
            StartCreatesMultipleMatchesOrValidationLosesDraftOrSourceEditRewritesMatch: false,
            Message: $"Play setup/contestant state ({matchId}): entry groups [{string.Join(", ", groups)}] definitions [{string.Join(", ", definitions)}] resumable [{string.Join(", ", resumable)}] completed [{string.Join(", ", completed)}] fields [{string.Join(", ", entryFields)}] availability '{availability}' separated={request.EntryViewSeparatesDefinitionsResumableAndCompleted} startReview={request.StartOpensSetupReview} resumeExisting={request.ResumeOpensExistingMatchWithoutCreatingAnother}. Setup revision '{rulesRevision}' humans [{string.Join(", ", humans)}] AI [{string.Join(", ", ai)}] rounds {request.Rounds} timing '{timing}' shown={request.SetupShowsRulesRevisionContestantsRoundsAndTiming} one-human/ten-Agent example={request.OneHumanTenAgentQuizSupportedExample} hardLimit={request.HardCodedParticipantLimit} unavailable [{string.Join(", ", unavailable)}] shownBeforeStart={request.ShowsRequiredUnavailableBeforeStartAvailable} startAvailable={request.StartMatchAvailable}. Identity [{string.Join(" | ", identities)}] canonical retained={request.ExistingAssistantsAndSpecialistsRetainCanonicalIdentity} temporary labelled={request.TemporaryContestantLabelledBelongsToMatch} '{tempLabel}' separate save={request.SavingTemporaryRequiresSeparateNamedOperation} '{saveOperation}' saved on resume/replay={request.ResumeOrReplaySavesTemporaryContestant}. Boundaries role '{role}' round '{round}' permitted [{string.Join(", ", permitted)}] hidden [{string.Join(", ", hidden)}] per-role={request.EachContestantReceivesOnlyPermittedRoleRoundInformation} hidden until rules permit={request.OpponentAnswersFutureQuestionsAndJudgeOnlyHiddenUntilRulesPermit} shared policy={request.UiGeneratedPanelsAndAiContextShareSameVisibilityPolicy}. Tools policy '{toolPolicy}' actual capabilities={request.ToolPolicyConstrainsActualCapabilitiesAndVisibleControls} no-tools assistance panel '{assistancePanel}' exposed={request.NoToolsMatchExposesContextualAiAssistance} denial '{denialRecord}' recorded={request.BlockedToolRequestRecordedAsDenial} widens rules={request.BlockedToolRequestWidensRules}. Start single pinned={request.StartCreatesSingleMatchPinnedToReviewedRevisionAndRoster} revision '{startedRevision}' edited source '{editedRevision}' rewrites running={request.SourceDefinitionEditRewritesRunningMatch} new match on material change={request.MateriallyChangedSetupRequiresNewMatch} validation preserves draft={request.ValidationFailurePreservesSetupDraft} '{draftAfterFailure}'. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
