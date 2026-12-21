using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical Control combination behaviour for ordinary
/// owner-authorised tasks. Read-only selection view; grants no additional
/// authority.</summary>
public sealed class DevelopmentCombinedControlsService : IDevelopmentCombinedControlsService
{
    private static readonly string[] KnownControls =
    [
        "Goal", "Timed Objective", "Plan", "In-Depth Plan", "Team", "Swarm",
        "Autonomous", "No Assumptions"
    ];

    private const string GeneralClarificationRule =
        "Clarification follows the selected Controls; only the confirmed combinations below add behaviour, and none grants additional authority.";

    private const string CombinedRule =
        "Only when Autonomous and No Assumptions are both selected: independently follow clear prior instructions, but clarify unresolved user-facing or significant decisions. Batch related questions, retain settled answers and continue routine authorised work within the existing specification. Only dependent work waits.";

    public Task<CombinedControlsView> OpenAsync(ControlsCombinationRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.SelectedControlId) ||
            request.EnabledControlIds is null || request.EnabledControlIds.Count == 0)
        {
            throw V10Guard.Validation("development-combined-controls.selection_invalid", "F-PLAT",
                "Combined behaviour requires a selected Control and at least one enabled Control.");
        }

        var enabled = request.EnabledControlIds.Select(Normalize).Distinct(StringComparer.Ordinal).ToList();
        var selected = Normalize(request.SelectedControlId);
        if (!enabled.Contains(selected, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("development-combined-controls.selection_invalid", "F-PLAT",
                "The selected Control must be one of the enabled Controls.");
        }

        var both = enabled.Contains("Autonomous", StringComparer.Ordinal) &&
                   enabled.Contains("No Assumptions", StringComparer.Ordinal);
        var strips = new List<CombinationExplanationStripView>();
        if (enabled.Contains("Goal", StringComparer.Ordinal) &&
            enabled.Contains("Timed Objective", StringComparer.Ordinal))
        {
            strips.Add(Strip("Goal/Timed Objective",
                "Goal's independent incomplete-stop review remains applicable when other Controls are selected; Timed Objective requires the explicit deadline action choice."));
        }

        if (enabled.Contains("Plan", StringComparer.Ordinal) &&
            enabled.Contains("In-Depth Plan", StringComparer.Ordinal))
        {
            strips.Add(Strip("Plan/In-Depth Plan",
                "With Plan and In-Depth Plan, the full product specification supplies the planning phase before implementation."));
        }

        if (enabled.Contains("Team", StringComparer.Ordinal) &&
            enabled.Contains("Swarm", StringComparer.Ordinal))
        {
            strips.Add(Strip("Team/Swarm",
                "With Team and Swarm, coordination roles remain visible and Swarm's mentor/subagent requirements apply to the delegated work."));
        }

        var rows = enabled.Select(id => new ControlCombinationRowView(id, Enabled: true,
            Selected: string.Equals(id, selected, StringComparison.Ordinal), SeparateEnabledIndicator: true)).ToArray();
        var timedRequired = enabled.Contains("Timed Objective", StringComparer.Ordinal);
        var view = new CombinedControlsView(
            selected,
            enabled,
            CombinedBehaviourCardLabel: "Combined behaviour",
            SeparateRoundedBorderedCardBelowSelectedControlSettings: true,
            GeneralClarificationRule,
            CombinedRule: both ? CombinedRule : string.Empty,
            CombinedRuleVisible: both,
            CombinedRuleExplicit: both,
            CombinedRuleVisibleWithoutOpeningAnotherMenu: true,
            AutonomousAndNoAssumptionsCompatible: both,
            ShowAutonomousNoAssumptionsBadge: both,
            AutonomousNoAssumptionsBadgeLabel: "Autonomous + No Assumptions",
            BadgeAccentTinted: both,
            BadgeFollowsCombinedRule: both,
            LeftListSeparateEnabledIndicators: rows.Length > 1,
            SelectingEitherRowDoesNotSwitchOtherOff: rows.Count(row => row.Enabled) == enabled.Count && rows.All(row => row.Enabled),
            rows,
            GoalIncompleteStopReviewAppliesWithOtherControls: true,
            TimedObjectiveDeadlineActionRequired: timedRequired,
            TimedObjectiveDeadlineActionSelected: timedRequired && request.TimedObjectiveDeadlineActionSelected,
            TimedObjectiveDeadlineActionLabel: "Set explicit deadline",
            WithoutPlanAndInDepthPlanFullSpecificationPlanningPhase:
                enabled.Contains("Plan", StringComparer.Ordinal) &&
                enabled.Contains("In-Depth Plan", StringComparer.Ordinal),
            WithTeamAndSwarmCoordinationRolesVisibleAndSwarmMentorSubagentRequirementsApply:
                enabled.Contains("Team", StringComparer.Ordinal) &&
                enabled.Contains("Swarm", StringComparer.Ordinal),
            NoAdditionalAuthorityGranted: true,
            AdditionalStripsBelowGeneralClarificationRule: true,
            OnlyEnabledCombinationStripsVisible: true,
            strips,
            both
                ? "Autonomous + No Assumptions combined behaviour is visible on its separate rounded bordered card directly below the selected Control's settings, with the combined rule followed by the accent-tinted Autonomous + No Assumptions badge; each Control row keeps its own enabled indicator. Additional applicable combination explanations appear below the general clarification rule, and none grants additional authority."
                : $"Combined behaviour card for selected Control {selected} shows the general clarification rule; only enabled combination explanations appear below it, and none grants additional authority.",
            DateTimeOffset.UtcNow);
        return Task.FromResult(view);
    }

    private static CombinationExplanationStripView Strip(string kind, string text) =>
        new(kind, text, TintedStrip: true, CircledInfoIconLeft: true, ExplanatoryTextRight: true,
            VisibilityDrivenBySelectionNotHover: true);

    private static string Normalize(string value)
    {
        var match = KnownControls.FirstOrDefault(control =>
            string.Equals(control, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-combined-controls.selection_invalid", "F-PLAT",
            $"Unknown Control '{value}' in combined behaviour selection.");
    }
}
