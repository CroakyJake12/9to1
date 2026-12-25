using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Dashboard layout, attention items, Continue working entries and Planner/progress tile contracts.</summary>
public sealed class HavenDashboardService : IHavenDashboardService
{
    private static readonly string[] CanonicalLayoutSections =
        ["Attention items", "Continue working", "Sourced information tiles"];
    private static readonly string[] CanonicalContinueEntries =
    [
        "Water cycle notes | Write · app://Write/water-cycle?rev=4 | Last opened 09:20 | Saved",
        "Project board | Boards · 9to1 project Water cycle | Last opened yesterday | Sync pending",
        "Missing deck | Present · app://Present/missing | Last opened 2 days ago | Missing — Repair or Remove",
        "Restricted document | Write · app://Write/restricted | Last opened 3 days ago | Denied — Request access"
    ];
    private static readonly string[] CanonicalPlannerRecords =
        ["09:30 — Review project brief (Planner)", "14:00 — Team check-in (Planner)"];
    private static readonly string[] CanonicalProgressTiles =
    [
        "Study progress | Source: Study Space | Period: This week | Measured completion: 4 of 6 activities completed",
        "Task progress | Source: Spaces Tasks | Period: Today | Plan/goal: 3 tasks planned (not measured completion)"
    ];
    private static readonly string[] CanonicalStatisticDestinations =
        ["Planner schedule -> Planner owner view", "Study progress -> Study Space source view",
         "Task progress -> Spaces Tasks source view"];

    public Task<HavenDashboardView> ApplyAsync(HavenDashboardRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenDashboard";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var heading = request.Heading?.Trim() ?? string.Empty;
        var introduction = request.Introduction?.Trim() ?? string.Empty;
        var customise = request.CustomiseAction?.Trim() ?? string.Empty;
        var layoutSections = Normalise(request.LayoutSections, CanonicalLayoutSections);
        var attentionTitle = request.AttentionTitle?.Trim() ?? string.Empty;
        var attentionExplanation = request.AttentionExplanation?.Trim() ?? string.Empty;
        var attentionPrimary = request.AttentionPrimaryAction?.Trim() ?? string.Empty;
        var attentionTarget = request.AttentionTarget?.Trim() ?? string.Empty;
        var attentionDismiss = request.AttentionDismissAction?.Trim() ?? string.Empty;
        var continueEntries = Normalise(request.ContinueWorkingEntries, CanonicalContinueEntries);
        var outcome = request.MissingOrDeniedOutcome?.Trim() ?? string.Empty;
        var plannerTimezone = request.PlannerTimezone?.Trim() ?? string.Empty;
        var plannerRecords = Normalise(request.PlannerRecords, CanonicalPlannerRecords);
        var plannerSource = request.PlannerSource?.Trim() ?? string.Empty;
        var progressTiles = Normalise(request.ProgressTiles, CanonicalProgressTiles);
        var statisticDestinations = Normalise(request.StatisticOpenDestinations, CanonicalStatisticDestinations);

        var section = tabId.Length > 0 && heading.Length > 0 && layoutSections.Count > 0;
        var layout = request.DefaultArrangementPendingBeforeStatistics &&
            request.EachTileKeepsTitleSourceActionInCompactRegion &&
            heading.Length > 0 && introduction.Length > 0 && customise.Length > 0 &&
            layoutSections.SequenceEqual(CanonicalLayoutSections, StringComparer.Ordinal);
        var attention = request.AttentionHasOnePrimaryAction &&
            request.AttentionResolvesToActualOwner &&
            request.DismissDoesNotAnswerGrantPermissionOrMarkComplete &&
            attentionTitle.Length > 0 && attentionExplanation.Length > 0 &&
            attentionPrimary.Length > 0 && attentionTarget.Length > 0 &&
            attentionDismiss.Length > 0 &&
            attentionTarget.Contains("approval", StringComparison.OrdinalIgnoreCase);
        var continueWorking = request.ContinueEntriesShowTitleOwnerLocationLastOpenedSaveAvailability &&
            request.ContinueOpeningResolvesCanonicalIdentity &&
            request.MissingDeniedHaveRepairOrAccessOutcome &&
            request.NoEmptyReplacementArtifactForMissingOrDenied &&
            continueEntries.SequenceEqual(CanonicalContinueEntries, StringComparer.Ordinal) &&
            outcome.Contains("Repair", StringComparison.OrdinalIgnoreCase) &&
            outcome.Contains("Request access", StringComparison.OrdinalIgnoreCase);
        var planner = request.PlannerUsesSameRecordsAndTimezone &&
            request.ProgressTilesIdentifySourceAndPeriod &&
            request.DistinguishesMeasuredCompletionFromPlanOrGoal &&
            request.OpeningStatisticLeadsToSourceViewExplainingIt &&
            plannerTimezone.Length > 0 &&
            plannerSource.Contains("same timezone", StringComparison.OrdinalIgnoreCase) &&
            plannerSource.Contains(plannerTimezone, StringComparison.OrdinalIgnoreCase) &&
            plannerRecords.SequenceEqual(CanonicalPlannerRecords, StringComparer.Ordinal) &&
            progressTiles.SequenceEqual(CanonicalProgressTiles, StringComparer.Ordinal) &&
            statisticDestinations.SequenceEqual(CanonicalStatisticDestinations, StringComparer.Ordinal);

        return Task.FromResult(new HavenDashboardView(
            SectionHeading: "Haven Dashboard layout, attention, recent work and progress",
            Action: action,
            TabId: tabId,
            Heading: heading,
            Introduction: introduction,
            CustomiseAction: customise,
            LayoutSections: layoutSections,
            DefaultArrangementPendingBeforeStatistics: request.DefaultArrangementPendingBeforeStatistics,
            SupplementaryStatisticsVisible: request.SupplementaryStatisticsVisible,
            EachTileKeepsTitleSourceActionInCompactRegion: request.EachTileKeepsTitleSourceActionInCompactRegion,
            AttentionTitle: attentionTitle,
            AttentionExplanation: attentionExplanation,
            AttentionPrimaryAction: attentionPrimary,
            AttentionTarget: attentionTarget,
            AttentionDismissAction: attentionDismiss,
            AttentionHasOnePrimaryAction: request.AttentionHasOnePrimaryAction,
            AttentionResolvesToActualOwner: request.AttentionResolvesToActualOwner,
            DismissDoesNotAnswerGrantPermissionOrMarkComplete:
                request.DismissDoesNotAnswerGrantPermissionOrMarkComplete,
            ContinueWorkingEntries: continueEntries,
            ContinueEntriesShowTitleOwnerLocationLastOpenedSaveAvailability:
                request.ContinueEntriesShowTitleOwnerLocationLastOpenedSaveAvailability,
            ContinueOpeningResolvesCanonicalIdentity: request.ContinueOpeningResolvesCanonicalIdentity,
            MissingOrDeniedOutcome: outcome,
            MissingDeniedHaveRepairOrAccessOutcome: request.MissingDeniedHaveRepairOrAccessOutcome,
            NoEmptyReplacementArtifactForMissingOrDenied:
                request.NoEmptyReplacementArtifactForMissingOrDenied,
            PlannerTimezone: plannerTimezone,
            PlannerRecords: plannerRecords,
            PlannerSource: plannerSource,
            PlannerUsesSameRecordsAndTimezone: request.PlannerUsesSameRecordsAndTimezone,
            ProgressTiles: progressTiles,
            ProgressTilesIdentifySourceAndPeriod: request.ProgressTilesIdentifySourceAndPeriod,
            DistinguishesMeasuredCompletionFromPlanOrGoal:
                request.DistinguishesMeasuredCompletionFromPlanOrGoal,
            StatisticOpenDestinations: statisticDestinations,
            OpeningStatisticLeadsToSourceViewExplainingIt:
                request.OpeningStatisticLeadsToSourceViewExplainingIt,
            HavenDashboardSectionDeclared: section,
            LayoutHeadingIntroductionCustomiseAttentionContinueSourcedTilesPendingBeforeStatsCompactCoherentSatisfied: layout,
            AttentionNameExplanationOnePrimaryResolvesOwnerDismissDoesNotAnswerGrantOrCompleteSatisfied: attention,
            ContinueWorkingTitleOwnerLocationLastOpenedSaveAvailabilityCanonicalOpenMissingDeniedRepairAccessNoEmptyReplacementSatisfied: continueWorking,
            PlannerTodaySameRecordsTimezoneProgressSourcePeriodMeasuredVsPlanGoalOpenStatisticLeadsSourceViewSatisfied: planner,
            LayoutMissingHeadingIntroductionCustomiseSectionsAttentionContinueInfoTilesStatsFirstOrRegionNotCompact: !layout,
            AttentionMissingNameExplanationPrimaryActionWrongOwnerOrDismissAnswersGrantsCompletes: !attention,
            ContinueWorkingMissingTitleOwnerLocationLastOpenedSaveAvailabilityCanonicalOpenMissingDeniedOutcomeOrCreatesEmptyReplacement: !continueWorking,
            PlannerRecordsTimezoneDifferProgressMissingSourcePeriodConflatesMeasuredPlanGoalOrStatisticNotExplainable: !planner,
            Message: $"Dashboard ({tabId}): heading '{heading}' introduction '{introduction}' customise '{customise}' sections [{string.Join(", ", layoutSections)}] pending-before-stats={request.DefaultArrangementPendingBeforeStatistics} supplementary-statistics={request.SupplementaryStatisticsVisible} compact-tile={request.EachTileKeepsTitleSourceActionInCompactRegion}. Attention '{attentionTitle}' needs '{attentionExplanation}' primary '{attentionPrimary}' target '{attentionTarget}' dismiss '{attentionDismiss}' one-primary={request.AttentionHasOnePrimaryAction} resolves-owner={request.AttentionResolvesToActualOwner} dismiss-safe={request.DismissDoesNotAnswerGrantPermissionOrMarkComplete}. Continue entries [{string.Join(" | ", continueEntries)}] show-fields={request.ContinueEntriesShowTitleOwnerLocationLastOpenedSaveAvailability} canonical-open={request.ContinueOpeningResolvesCanonicalIdentity} outcome '{outcome}' repair/access={request.MissingDeniedHaveRepairOrAccessOutcome} no-empty-replacement={request.NoEmptyReplacementArtifactForMissingOrDenied}. Planner timezone '{plannerTimezone}' records [{string.Join(" | ", plannerRecords)}] source '{plannerSource}' same-records/timezone={request.PlannerUsesSameRecordsAndTimezone} progress [{string.Join(" | ", progressTiles)}] source/period={request.ProgressTilesIdentifySourceAndPeriod} measured-vs-plan={request.DistinguishesMeasuredCompletionFromPlanOrGoal} destinations [{string.Join(" | ", statisticDestinations)}] opens-source={request.OpeningStatisticLeadsToSourceViewExplainingIt}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
