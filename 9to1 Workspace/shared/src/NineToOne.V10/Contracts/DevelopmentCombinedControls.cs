namespace NineToOne.V10.Contracts;

/// <summary>Confirmed Control combinations for ordinary owner-authorised tasks.
/// Autonomous + No Assumptions is the only combination that applies the
/// combined independent/clarifying rule and shows its accent badge on a
/// separate rounded bordered Combined behaviour card below the selected
/// Control's settings. Other combinations add tinted circled-info
/// explanations below the general clarification rule and grant no additional
/// authority.</summary>
public sealed record ControlsCombinationRequest(
    string SelectedControlId,
    IReadOnlyList<string> EnabledControlIds,
    bool TimedObjectiveDeadlineActionSelected = false);

public sealed record ControlCombinationRowView(
    string ControlId,
    bool Enabled,
    bool Selected,
    bool SeparateEnabledIndicator);

public sealed record CombinationExplanationStripView(
    string Kind,
    string Text,
    bool TintedStrip,
    bool CircledInfoIconLeft,
    bool ExplanatoryTextRight,
    bool VisibilityDrivenBySelectionNotHover);

public sealed record CombinedControlsView(
    string SelectedControlId,
    IReadOnlyList<string> EnabledControlIds,
    string CombinedBehaviourCardLabel,
    bool SeparateRoundedBorderedCardBelowSelectedControlSettings,
    string GeneralClarificationRule,
    string CombinedRule,
    bool CombinedRuleVisible,
    bool CombinedRuleExplicit,
    bool CombinedRuleVisibleWithoutOpeningAnotherMenu,
    bool AutonomousAndNoAssumptionsCompatible,
    bool ShowAutonomousNoAssumptionsBadge,
    string AutonomousNoAssumptionsBadgeLabel,
    bool BadgeAccentTinted,
    bool BadgeFollowsCombinedRule,
    bool LeftListSeparateEnabledIndicators,
    bool SelectingEitherRowDoesNotSwitchOtherOff,
    IReadOnlyList<ControlCombinationRowView> Rows,
    bool GoalIncompleteStopReviewAppliesWithOtherControls,
    bool TimedObjectiveDeadlineActionRequired,
    bool TimedObjectiveDeadlineActionSelected,
    string TimedObjectiveDeadlineActionLabel,
    bool WithoutPlanAndInDepthPlanFullSpecificationPlanningPhase,
    bool WithTeamAndSwarmCoordinationRolesVisibleAndSwarmMentorSubagentRequirementsApply,
    bool NoAdditionalAuthorityGranted,
    bool AdditionalStripsBelowGeneralClarificationRule,
    bool OnlyEnabledCombinationStripsVisible,
    IReadOnlyList<CombinationExplanationStripView> AdditionalStrips,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentCombinedControlsService
{
    Task<CombinedControlsView> OpenAsync(ControlsCombinationRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
