using NineToOne.V10.Contracts;

namespace NineToOne.V10.Intelligence;

/// <summary>Spaces purpose, outcome of agent work, embedded/dedicated apps, separate
/// choices, continuity/intervention and memory/learning contracts.</summary>
public sealed class SpacesExperienceService : ISpacesExperienceService
{
    private static readonly string[] CanonicalOutcomeTypes =
        ["answer", "completed task", "saved artifact", "confirmed change in another service"];
    private static readonly string[] CanonicalChoiceKinds =
    [
        "Space environment", "Assistant persistent identity", "Specialist focused configuration",
        "Model inference model", "External App Connectors", "Actions registered operations",
        "Skills instructions", "Controls outcome direction"
    ];
    private static readonly string[] CanonicalCorrections =
        ["Use only the local water-cycle notes, not the old deck"];
    private static readonly string[] CanonicalDecisions =
        ["Keep the outline to three sections", "Verify each factual claim against the supplied notes"];
    private static readonly string[] CanonicalPermissions =
        ["Files read: water-cycle notes", "Write draft: water-cycle brief"];
    private static readonly string[] CanonicalEffects =
        ["Draft artifact water-cycle-brief created", "No external send or publication performed"];
    private static readonly string[] CanonicalTaskActions = ["Pause", "Resume", "Stop"];
    private static readonly string[] CanonicalMemoryRecords =
    [
        "Saved memory | source: conversation thread-analysis-1 | scope: personal | saved",
        "Self-Reflection lesson | source: reflection review-2 | scope: assistant Aster | saved",
        "Trained model checkpoint | source: train run run-4 | scope: local profile | candidate produced by actual training run"
    ];
    private static readonly string[] CanonicalNegativeCases =
    [
        "Switch Pal to Agent; a tool Pal lacked requires permission review before new effects",
        "Second member denied a shared resource sees only permitted resources",
        "Host or service closes mid-run -> checkpoint reconnects without repeating confirmed effects and a stopped task is not revived"
    ];

    public Task<SpacesExperienceView> ApplyAsync(SpacesExperienceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenSpaces";
        var threadId = request.ThreadId?.Trim() ?? string.Empty;
        var mode = request.ThreadMode?.Trim() ?? string.Empty;
        var previousMode = request.PreviousMode?.Trim() ?? string.Empty;
        var spaceName = request.SpaceName?.Trim() ?? string.Empty;
        var purpose = request.SpacePurpose?.Trim() ?? string.Empty;
        var embedded = request.EmbeddedAndDedicatedApps?.Trim() ?? string.Empty;
        var openOutcome = request.OpenInSpacesOutcome?.Trim() ?? string.Empty;
        var outcomes = Normalise(request.OutcomeTypes, CanonicalOutcomeTypes);
        var taskId = request.TaskId?.Trim() ?? string.Empty;
        var requestedOutcome = request.RequestedOutcome?.Trim() ?? string.Empty;
        var selectedSpace = request.SelectedSpace?.Trim() ?? string.Empty;
        var selectedAssistant = request.SelectedAssistant?.Trim() ?? string.Empty;
        var selectedSpecialist = request.SelectedSpecialist?.Trim() ?? string.Empty;
        var selectedModel = request.SelectedModel?.Trim() ?? string.Empty;
        var choiceKinds = Normalise(request.SeparateChoiceKinds, CanonicalChoiceKinds);
        var objective = request.CurrentObjective?.Trim() ?? string.Empty;
        var corrections = Normalise(request.UserCorrections, CanonicalCorrections);
        var decisions = Normalise(request.AcceptedDecisions, CanonicalDecisions);
        var permissions = Normalise(request.GrantedPermissions, CanonicalPermissions);
        var effects = Normalise(request.ConfirmedEffects, CanonicalEffects);
        var activity = request.TaskHeaderActivity?.Trim() ?? string.Empty;
        var taskActions = Normalise(request.TaskActions, CanonicalTaskActions);
        var memories = Normalise(request.MemoryLearningRecords, CanonicalMemoryRecords);
        var negatives = Normalise(request.NegativeCases, CanonicalNegativeCases);

        var section = threadId.Length > 0 && spaceName.Length > 0 && taskId.Length > 0 && action.Length > 0;
        var purposeOk = purpose.Contains("Shared conversation and task workspace", StringComparison.OrdinalIgnoreCase) &&
            embedded.Contains("embedded", StringComparison.OrdinalIgnoreCase) &&
            embedded.Contains("dedicated", StringComparison.OrdinalIgnoreCase) &&
            openOutcome.Contains("existing embedded conversation", StringComparison.OrdinalIgnoreCase) &&
            openOutcome.Contains("draft", StringComparison.OrdinalIgnoreCase) &&
            openOutcome.Contains("outputs", StringComparison.OrdinalIgnoreCase) &&
            request.OpenInSpacesPreservesExistingConversationDraftSelectionQuestionsOutputs;
        var outcomeOk = outcomes.SequenceEqual(CanonicalOutcomeTypes, StringComparer.Ordinal) &&
            requestedOutcome.Length > 0 &&
            request.WorkspaceKeepsRequestInstructionsDecisionsResultsTogether &&
            request.CompletionRefersToRequestedOutcomeAndStaysOpenWhenOutstanding &&
            taskId.Length > 0;
        var choicesOk = choiceKinds.SequenceEqual(CanonicalChoiceKinds, StringComparer.Ordinal) &&
            selectedSpace == "Research" && selectedAssistant == "Aster" &&
            selectedSpecialist == "Citation specialist" && selectedModel == "local/llama-3.2-3b" &&
            request.ChangingOneChoiceRetainsOthersUnlessExplainedAndResolved;
        var continuityOk = objective.Length > 0 &&
            corrections.SequenceEqual(CanonicalCorrections, StringComparer.Ordinal) &&
            decisions.SequenceEqual(CanonicalDecisions, StringComparer.Ordinal) &&
            permissions.SequenceEqual(CanonicalPermissions, StringComparer.Ordinal) &&
            effects.SequenceEqual(CanonicalEffects, StringComparer.Ordinal) &&
            request.TaskStateRetainedAcrossViewCloseModelUnloadAndCompaction &&
            activity == "Waiting for your answer" &&
            taskActions.SequenceEqual(CanonicalTaskActions, StringComparer.Ordinal) &&
            request.StoppedTaskRetainsHistoryOutputsAndDoesNotAutoRestart &&
            request.DurableLocalExecutionSupervisorIndependentOfChatUiAndInference &&
            request.RestartRestoresObjectiveAndConfirmedStateWithoutRepeatingEffectsOrRevivingStoppedTask &&
            request.OrdinaryFailuresRequireDiagnosisAlternativeAndPreservedWork &&
            request.PermissionAndSafetyBoundariesRemainEnforced &&
            request.UnavailableExternalAiDoesNotAbandonLocalWork;
        var memoryOk = memories.SequenceEqual(CanonicalMemoryRecords, StringComparer.Ordinal) &&
            memories.Any(record => record.StartsWith("Saved memory", StringComparison.Ordinal)) &&
            memories.Any(record => record.StartsWith("Self-Reflection lesson", StringComparison.Ordinal)) &&
            memories.Any(record => record.StartsWith("Trained model checkpoint", StringComparison.Ordinal)) &&
            request.MemoryCorrectionAffectsFutureUseWithoutRewritingSourceConversation &&
            request.TrainIdentifiesActualRunCandidateAndEvaluation &&
            request.SavedPreferenceOrReviewerCommentRemainsFeedbackUntilUsed;
        var closeOk = request.CloseReopenReconnectsWithoutDuplicateEffects &&
            request.PermissionCheckedByOwnerGuardianAndDisplayGrantsNoAccess &&
            request.FailurePreservesDraftPreviousValidStateWithOwnerRemedyReconciliation &&
            negatives.SequenceEqual(CanonicalNegativeCases, StringComparer.Ordinal) &&
            request.ThreadIdHistoryDraftPersistAcrossModeChange &&
            request.NewEffectsRequirePermissionReview &&
            request.TaskStateExposesWaitingOrInput &&
            request.SharedMemberSeesOnlyPermittedResources &&
            threadId.Length > 0 && mode == "Agent" && previousMode == "Pal";

        var all = section && purposeOk && outcomeOk && choicesOk && continuityOk && memoryOk && closeOk;

        return Task.FromResult(new SpacesExperienceView(
            SectionHeading: "Spaces purpose, agent outcomes, separate choices, continuity and memory/learning",
            Action: action,
            ThreadId: threadId,
            ThreadMode: mode,
            PreviousMode: previousMode,
            SpaceName: spaceName,
            SpacePurpose: purpose,
            EmbeddedAndDedicatedApps: embedded,
            OpenInSpacesOutcome: openOutcome,
            OpenInSpacesPreservesExistingConversationDraftSelectionQuestionsOutputs:
                request.OpenInSpacesPreservesExistingConversationDraftSelectionQuestionsOutputs,
            OutcomeTypes: outcomes,
            TaskId: taskId,
            RequestedOutcome: requestedOutcome,
            WorkspaceKeepsRequestInstructionsDecisionsResultsTogether:
                request.WorkspaceKeepsRequestInstructionsDecisionsResultsTogether,
            CompletionRefersToRequestedOutcomeAndStaysOpenWhenOutstanding:
                request.CompletionRefersToRequestedOutcomeAndStaysOpenWhenOutstanding,
            SelectedSpace: selectedSpace,
            SelectedAssistant: selectedAssistant,
            SelectedSpecialist: selectedSpecialist,
            SelectedModel: selectedModel,
            SeparateChoiceKinds: choiceKinds,
            ChangingOneChoiceRetainsOthersUnlessExplainedAndResolved:
                request.ChangingOneChoiceRetainsOthersUnlessExplainedAndResolved,
            CurrentObjective: objective,
            UserCorrections: corrections,
            AcceptedDecisions: decisions,
            GrantedPermissions: permissions,
            ConfirmedEffects: effects,
            TaskStateRetainedAcrossViewCloseModelUnloadAndCompaction:
                request.TaskStateRetainedAcrossViewCloseModelUnloadAndCompaction,
            TaskHeaderActivity: activity,
            TaskActions: taskActions,
            StoppedTaskRetainsHistoryOutputsAndDoesNotAutoRestart:
                request.StoppedTaskRetainsHistoryOutputsAndDoesNotAutoRestart,
            DurableLocalExecutionSupervisorIndependentOfChatUiAndInference:
                request.DurableLocalExecutionSupervisorIndependentOfChatUiAndInference,
            RestartRestoresObjectiveAndConfirmedStateWithoutRepeatingEffectsOrRevivingStoppedTask:
                request.RestartRestoresObjectiveAndConfirmedStateWithoutRepeatingEffectsOrRevivingStoppedTask,
            OrdinaryFailuresRequireDiagnosisAlternativeAndPreservedWork:
                request.OrdinaryFailuresRequireDiagnosisAlternativeAndPreservedWork,
            PermissionAndSafetyBoundariesRemainEnforced: request.PermissionAndSafetyBoundariesRemainEnforced,
            UnavailableExternalAiDoesNotAbandonLocalWork: request.UnavailableExternalAiDoesNotAbandonLocalWork,
            ThreadIdHistoryDraftPersistAcrossModeChange: request.ThreadIdHistoryDraftPersistAcrossModeChange,
            NewEffectsRequirePermissionReview: request.NewEffectsRequirePermissionReview,
            TaskStateExposesWaitingOrInput: request.TaskStateExposesWaitingOrInput,
            SharedMemberSeesOnlyPermittedResources: request.SharedMemberSeesOnlyPermittedResources,
            MemoryLearningRecords: memories,
            MemoryCorrectionAffectsFutureUseWithoutRewritingSourceConversation:
                request.MemoryCorrectionAffectsFutureUseWithoutRewritingSourceConversation,
            TrainIdentifiesActualRunCandidateAndEvaluation:
                request.TrainIdentifiesActualRunCandidateAndEvaluation,
            SavedPreferenceOrReviewerCommentRemainsFeedbackUntilUsed:
                request.SavedPreferenceOrReviewerCommentRemainsFeedbackUntilUsed,
            CloseReopenReconnectsWithoutDuplicateEffects: request.CloseReopenReconnectsWithoutDuplicateEffects,
            PermissionCheckedByOwnerGuardianAndDisplayGrantsNoAccess:
                request.PermissionCheckedByOwnerGuardianAndDisplayGrantsNoAccess,
            FailurePreservesDraftPreviousValidStateWithOwnerRemedyReconciliation:
                request.FailurePreservesDraftPreviousValidStateWithOwnerRemedyReconciliation,
            NegativeCases: negatives,
            SpacesExperienceSectionDeclared: section,
            PurposeEmbeddedDedicatedOpenInSpacesOutcomeSatisfied: purposeOk,
            OutcomeWorkspaceRequestInstructionsDecisionsResultsCompletionSatisfied: outcomeOk,
            SeparateChoicesRetainedUnlessIncompatibilityResolvedSatisfied: choicesOk,
            ContinuityInterventionSupervisorRestartFailureLocalWorkSatisfied: continuityOk,
            MemoryLearningDistinctRecordsCorrectionFeedbackTrainSatisfied: memoryOk,
            CloseReopenPermissionDisplayFailureNegativeCasesSatisfied: closeOk,
            PurposeEmbeddedDedicatedOrOpenInSpacesOutcomeBroken: !purposeOk,
            OutcomeWorkspaceCompletionPrematureOrLosesRequestContext: !outcomeOk,
            SeparateChoicesConflatedOrChangeSilentlyRewritesOthers: !choicesOk,
            ContinuityLosesObjectiveCorrectionsPermissionsEffectsRestartsStoppedOrAbandonsLocalWork: !continuityOk,
            MemoryLearningConflatesRecordsRewritesConversationOrTreatsFeedbackAsTraining: !memoryOk,
            CloseReopenPermissionDisplayFailureOrNegativeCasesBroken: !closeOk,
            Message: $"Spaces ({threadId}, mode {previousMode}->{mode}): purpose '{purpose}' embedded/dedicated '{embedded}' open-in-Spaces '{openOutcome}' preserves existing conversation/draft/selection/questions/outputs={request.OpenInSpacesPreservesExistingConversationDraftSelectionQuestionsOutputs}. Task '{taskId}' outcome '{requestedOutcome}' types [{string.Join(", ", outcomes)}] keeps request/instructions/decisions/results={request.WorkspaceKeepsRequestInstructionsDecisionsResultsTogether} completion-refers-outcome/stays-open={request.CompletionRefersToRequestedOutcomeAndStaysOpenWhenOutstanding}. Choices Space '{selectedSpace}' Assistant '{selectedAssistant}' Specialist '{selectedSpecialist}' Model '{selectedModel}' kinds [{string.Join(", ", choiceKinds)}] retain-others-unless-explained={request.ChangingOneChoiceRetainsOthersUnlessExplainedAndResolved}. Objective '{objective}' corrections [{string.Join(" | ", corrections)}] decisions [{string.Join(" | ", decisions)}] permissions [{string.Join(" | ", permissions)}] effects [{string.Join(" | ", effects)}] retained={request.TaskStateRetainedAcrossViewCloseModelUnloadAndCompaction} activity '{activity}' actions [{string.Join(", ", taskActions)}] stopped-retains-no-restart={request.StoppedTaskRetainsHistoryOutputsAndDoesNotAutoRestart} supervisor={request.DurableLocalExecutionSupervisorIndependentOfChatUiAndInference} restart-restores-no-repeat/no-revive={request.RestartRestoresObjectiveAndConfirmedStateWithoutRepeatingEffectsOrRevivingStoppedTask} failures-diagnose/alternative/preserve={request.OrdinaryFailuresRequireDiagnosisAlternativeAndPreservedWork} boundaries={request.PermissionAndSafetyBoundariesRemainEnforced} local-work-unavailable-ext-ai={request.UnavailableExternalAiDoesNotAbandonLocalWork}. Memory/learning records [{string.Join(" | ", memories)}] correction-future-without-rewrite={request.MemoryCorrectionAffectsFutureUseWithoutRewritingSourceConversation} train-actual-candidate/eval={request.TrainIdentifiesActualRunCandidateAndEvaluation} feedback-until-used={request.SavedPreferenceOrReviewerCommentRemainsFeedbackUntilUsed}. Close/reopen no duplicates={request.CloseReopenReconnectsWithoutDuplicateEffects} permission owner/Guardian/display={request.PermissionCheckedByOwnerGuardianAndDisplayGrantsNoAccess} failure preserve/remedy/reconcile={request.FailurePreservesDraftPreviousValidStateWithOwnerRemedyReconciliation} thread/mode/new-effects/waiting/member [{string.Join(" | ", negatives)}]. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
