namespace NineToOne.V10.Contracts;

/// <summary>Delegated work surface for child runs: child cards and detail
/// inspection, explicit model/route/attempt/state/result, join and execution
/// policies, scoped cancellation, linked retry attempts and recovery
/// checkpoints. Limits remain visible controls and never replace actual
/// resource availability; completed effects are not replayed and explicit
/// model selections are never silently substituted.</summary>
public sealed record DelegatedWorkRequest(
    string RootRunId);

public sealed record DelegatedChildCreateRequest(
    string RootRunId,
    string Name,
    string Objective,
    string ExplicitModel,
    string ProviderRoute,
    string ParentRunId,
    string StartingContextKind,
    string RequestedScope,
    long TokenReservation,
    string? StartingContext = null,
    string? RunId = null);

public sealed record DelegatedPoliciesRequest(
    string RootRunId,
    string JoinPolicy,
    string AfterJoinAnyWinner,
    string WhenParentPauses,
    int MaximumActiveChildren,
    int MaximumDepth,
    long AggregateTokenBudget);

public sealed record DelegatedChildActionRequest(
    string RootRunId,
    string RunId);

public sealed record DelegatedChildFinishRequest(
    string RootRunId,
    string RunId,
    string? Output,
    string? Error,
    long SpentTokens);

public sealed record DelegatedCheckpointRestoreRequest(
    string RootRunId,
    string CheckpointId);

public sealed record DelegatedChildRunEventView(
    string EventId,
    string Kind,
    string Summary,
    string PrincipalId,
    DateTimeOffset At);

public sealed record DelegatedChildRunView(
    string RunId,
    string Name,
    string Objective,
    string ExplicitModel,
    string ProviderRoute,
    string ModelRoute,
    int Attempt,
    string State,
    string StateBadge,
    string Output,
    string Error,
    string ResultText,
    string ParentRunId,
    bool ParentIsRoot,
    string CausalParent,
    string StartingContextKind,
    string StartingContext,
    string RequestedScope,
    bool RequestedScopeWithinParentAuthorisation,
    int Depth,
    string ContinuationType,
    string? PreviousAttemptId,
    bool RetainsPriorEvidence,
    bool IsRestored,
    bool IsReconstructed,
    bool ExactContinuation,
    string CurrentPermission,
    long TokenReservation,
    long SpentTokens,
    bool CompletedEffectsReplayed,
    bool ExplicitModelNotSubstituted,
    bool NameLeftStateBadgeRight,
    bool ObjectiveUnderName,
    bool ModelRouteAttemptResultUnderneath,
    bool InspectBelowResult,
    IReadOnlyList<AssumptionActionView> Actions,
    bool ActionsVisibleWhenLifecycleApplies,
    bool ActionsVisibleWithoutHover,
    IReadOnlyList<DelegatedChildRunEventView> Events,
    DateTimeOffset At);

public sealed record DelegatedNewChildRunFormView(
    string NameLabel,
    string ObjectiveLabel,
    string ExplicitModelLabel,
    string ProviderRouteLabel,
    string ParentRunLabel,
    string StartingContextLabel,
    string RequestedScopeLabel,
    string TokenReservationLabel,
    IReadOnlyList<string> StartingContextOptions,
    string CreateChildRunLabel,
    string CreateChildRunIcon,
    bool NameAboveObjective,
    bool ModelAndRouteShareNextRow,
    bool ParentStartingContextScopeReservationStacked,
    bool CreateBelowFields,
    bool PairedFieldsStackOnMobile,
    DateTimeOffset At);

public sealed record DelegatedPoliciesView(
    string JoinPolicy,
    IReadOnlyList<string> JoinPolicyOptions,
    string AfterJoinAnyWinner,
    IReadOnlyList<string> AfterJoinAnyWinnerOptions,
    string WhenParentPauses,
    IReadOnlyList<string> WhenParentPausesOptions,
    int MaximumActiveChildren,
    int MaximumDepth,
    long AggregateTokenBudget,
    string SavePoliciesLabel,
    string ApplyJoinPolicyLabel,
    string PauseChildrenLabel,
    bool JoinPolicyAboveAfterJoinAnyWinner,
    bool AfterJoinAnyWinnerAboveWhenParentPauses,
    bool MaximumActiveChildrenPairedWithMaximumDepth,
    bool AggregateTokenBudgetBelowPairedFields,
    bool SavePoliciesBelowBudget,
    bool ApplyJoinPolicyAndPauseChildrenShareActionRow,
    bool PairedFieldsStackOnMobile,
    bool LimitsDoNotReplaceResourceAvailability,
    string ResourceAvailabilityNote,
    bool Saved,
    DateTimeOffset At);

public sealed record DelegatedCheckpointView(
    string CheckpointId,
    DateTimeOffset SavedAt,
    int ChildCount,
    string StateSummary,
    long SpentTokens,
    long ReservedTokens,
    string RestoreLabel,
    string RestoreIcon,
    bool RestoreAsPausedWorkBelowTimestampAndChildCount,
    bool DistinguishesReconstructedFromExactContinuation,
    bool UsesCurrentPermission,
    bool CompletedEffectsNotReplayed,
    bool ExplicitModelNotSubstituted);

public sealed record DelegatedWorkView(
    string RootRunId,
    string PrincipalId,
    bool RootStopped,
    int RunningCount,
    int QueuedCount,
    int CompletedCount,
    int FailedCount,
    int StoppedCount,
    int PausedCount,
    long SpentTokens,
    long ReservedTokens,
    long AggregateTokenBudget,
    bool BadgesFormRowAboveTwoColumnWorkArea,
    bool WiderLeftColumn,
    string ChildRunsLabel,
    string NewChildRunLabel,
    bool ChildRunsThenNewChildRun,
    bool NarrowerRightColumn,
    string JoinAndExecutionPolicyLabel,
    string RecoveryCheckpointsLabel,
    bool PolicyCardThenRecoveryCheckpoints,
    string AllWorkersLabel,
    string AllWorkersIcon,
    string AllWorkersPosition,
    IReadOnlyList<DelegatedChildRunView> ChildRuns,
    DelegatedNewChildRunFormView NewChildRunForm,
    DelegatedPoliciesView Policies,
    IReadOnlyList<DelegatedCheckpointView> RecoveryCheckpoints,
    string SaveCheckpointLabel,
    string SaveCheckpointIcon,
    bool SaveCheckpointOutlinedFlagIcon,
    bool RecoveryCheckpointsAboveSaveCheckpoint,
    bool ActionsVisibleWhenLifecycleApplies,
    bool ActionsVisibleWithoutHover,
    bool SupportedFallbackVisibleAndAuthorised,
    bool ExplicitRetryOrRestoreNotAutomaticAfterRootStop,
    bool RestoredWorkDistinguishesReconstructedFromExactContinuation,
    bool RestoredWorkUsesCurrentPermission,
    bool CompletedEffectsNotReplayed,
    bool ExplicitModelNotSilentlySubstituted,
    string Message,
    DateTimeOffset At);

public sealed record DelegatedChildDetailView(
    string RootRunId,
    string RunId,
    string AllWorkersLabel,
    string AllWorkersIcon,
    string AllWorkersPosition,
    bool RunIdentityAndScopeAboveOutputAndErrors,
    bool StateAboveRunEvents,
    bool TwoColumnDetail,
    DelegatedChildRunView Run,
    IReadOnlyList<DelegatedChildRunEventView> RunEvents,
    IReadOnlyList<AssumptionActionView> DetailActions,
    bool ActionsBelowStateAndUsageBadges,
    bool ActionsVisibleWhenLifecycleApplies,
    bool ActionsVisibleWithoutHover,
    bool DistinguishesReconstructedFromExactContinuation,
    bool UsesCurrentPermission,
    bool CompletedEffectsNotReplayed,
    string Message,
    DateTimeOffset At);

public interface IDelegatedWorkService
{
    Task<DelegatedWorkView> OpenAsync(string rootRunId, RequestContext ctx, CancellationToken ct = default);
    Task<DelegatedWorkView> CreateChildRunAsync(DelegatedChildCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> SavePoliciesAsync(DelegatedPoliciesRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> StartChildAsync(DelegatedChildActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> CompleteChildAsync(DelegatedChildFinishRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedChildDetailView> InspectChildAsync(DelegatedChildActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> RetryChildAsync(DelegatedChildActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> StopSubtreeAsync(DelegatedChildActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> StopRootAsync(string rootRunId, RequestContext ctx, CancellationToken ct = default);
    Task<DelegatedWorkView> ResumeChildAsync(DelegatedChildActionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DelegatedWorkView> SaveCheckpointAsync(string rootRunId, RequestContext ctx, CancellationToken ct = default);
    Task<DelegatedWorkView> RestoreCheckpointAsync(DelegatedCheckpointRestoreRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
