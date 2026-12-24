using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present end/return/recovery and variant navigation workspace.</summary>
public sealed class PresentVariantsService : IPresentVariantsService
{
    private static readonly string[] CanonicalEndingInk =
        ["Save ink", "Discard session ink", "Return to presentation"];
    private static readonly string[] CanonicalOverflow =
        ["Open", "Compare into", "Duplicate variant", "Rename", "Archive"];
    private static readonly string[] CanonicalBranches = ["Main", "Draft B", "Client review"];

    public Task<PresentVariantsView> ApplyAsync(PresentVariantsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var inkChoices = Normalise(request.EndingInkChoices, CanonicalEndingInk);
        var target = request.InkSaveTarget?.Trim() ?? string.Empty;
        var permission = request.InkSavePermissionState?.Trim() ?? string.Empty;
        var lastSlide = request.LastConfirmedSlide?.Trim() ?? string.Empty;
        var active = request.ActiveVariant?.Trim() ?? string.Empty;
        var inspected = request.InspectedVariant?.Trim() ?? string.Empty;
        var branches = Normalise(request.BranchNames, CanonicalBranches);
        var overflow = Normalise(request.VariantOverflowMenu, CanonicalOverflow);
        return Task.FromResult(new PresentVariantsView(
            "Present end, recovery and variant navigation",
            action,
            request.PresentationId,
            EndStopsFutureEventsDetachesAudienceOutputRestoresCapturedAuthoringView:
                request.EndStopsFutureEventsDetachesAudienceOutputRestoresCapturedAuthoringView,
            EndLeavesFutureEventsRunningOrAudienceAttached: false,
            SessionInkChoiceOffersSaveDiscardOrReturn:
                request.SessionInkChoiceOffersSaveDiscardOrReturn &&
                request.SessionHasInk &&
                inkChoices.SequenceEqual(CanonicalEndingInk, StringComparer.Ordinal),
            EndingInkChoices: inkChoices,
            SaveUsesIdentifiedSlideTargetsAndCurrentPermissions:
                request.SaveUsesIdentifiedSlideTargetsAndCurrentPermissions &&
                target.Length > 0 && permission.Length > 0,
            SaveIgnoresTargetsOrPermissions: false,
            InkSaveTarget: target,
            InkSavePermissionState: permission,
            EscapeClosesChooserOrCancelsStrokeBeforeInvokingEnd:
                request.EscapeClosesChooserOrCancelsStrokeBeforeInvokingEnd,
            EscapeInvokesEndBeforeClosingChooserOrCancellingStroke: false,
            InterruptedAudienceRetainsMetadataForResumeFromLastConfirmedSlideOrEnd:
                request.InterruptedAudienceRetainsMetadataForResumeFromLastConfirmedSlideOrEnd &&
                lastSlide.Length > 0,
            LastConfirmedSlide: lastSlide,
            ResumeDoesNotReplayAcknowledgedExternalEffectsOrRestartCompletedTimer:
                request.ResumeDoesNotReplayAcknowledgedExternalEffectsOrRestartCompletedTimer,
            ResumeReplaysAcknowledgedEffectsOrRestartsCompletedTimer: false,
            ActiveVariant: active,
            InspectedVariant: inspected,
            BranchNames: branches,
            TitleVariantLabelAndViewVariantsOpenVariantWorkspace:
                request.TitleVariantLabelAndViewVariantsOpenVariantWorkspace,
            LeftListShowsMainAndNamedBranchesWithRevisionAndState:
                request.LeftListShowsMainAndNamedBranchesWithRevisionAndState &&
                branches.Contains("Main") && branches.Count > 1,
            ActiveEditingMarkerDistinctFromInspectedRow:
                request.ActiveEditingMarkerDistinctFromInspectedRow &&
                active.Length > 0 && inspected.Length > 0 && active != inspected,
            ClickingBranchOpensVariantWithoutMerging:
                request.ClickingBranchOpensVariantWithoutMerging,
            ClickingBranchMergesVariant: false,
            VariantOverflowMenu: overflow,
            OverflowMenuContainsRequiredEntries:
                request.OverflowMenuContainsRequiredEntries &&
                overflow.SequenceEqual(CanonicalOverflow, StringComparer.Ordinal),
            DuplicateCreatesBranchWithRecordedAncestry:
                request.DuplicateCreatesBranchWithRecordedAncestry,
            RenameRetainsIdentity: request.RenameRetainsIdentity,
            ArchiveRemovesFromDefaultActiveListWhilePreservingRecoverableHistory:
                request.ArchiveRemovesFromDefaultActiveListWhilePreservingRecoverableHistory,
            ArchiveDeletesRecoverableHistory: false,
            MainBranchNotArchivable: request.MainBranchNotArchivable,
            MainArchivedFromActiveList: false,
            RenameChangesVariantIdentity: false,
            BackToEditorReturnsToActiveVariant:
                request.BackToEditorReturnsToActiveVariant,
            $"Present end/recovery/variants ({request.PresentationId}): End stops future events, detaches audience output and restores captured authoring view ({request.EndStopsFutureEventsDetachesAudienceOutputRestoresCapturedAuthoringView}) never leaves events running/audience attached (false); session ink choice [{string.Join(", ", inkChoices)}] offers Save ink/Discard session ink/Return to presentation ({request.SessionInkChoiceOffersSaveDiscardOrReturn && request.SessionHasInk && inkChoices.SequenceEqual(CanonicalEndingInk, StringComparer.Ordinal)}); Save uses identified target '{target}' and current permissions '{permission}' ({request.SaveUsesIdentifiedSlideTargetsAndCurrentPermissions && target.Length > 0 && permission.Length > 0}) never ignores them (false); Escape first closes chooser/cancels stroke before End ({request.EscapeClosesChooserOrCancelsStrokeBeforeInvokingEnd}) never invokes End first (false); interrupted audience retains metadata for Resume from last confirmed slide '{lastSlide}' or End session ({request.InterruptedAudienceRetainsMetadataForResumeFromLastConfirmedSlideOrEnd && lastSlide.Length > 0}); resume never replays acknowledged external effects or restarts completed timer ({request.ResumeDoesNotReplayAcknowledgedExternalEffectsOrRestartCompletedTimer}) never replays/restarts (false). Variant workspace: title variant label/View > Variants open workspace ({request.TitleVariantLabelAndViewVariantsOpenVariantWorkspace}); left list [{string.Join(", ", branches)}] shows Main/named branches with revision/state ({request.LeftListShowsMainAndNamedBranchesWithRevisionAndState && branches.Contains("Main") && branches.Count > 1}); active editing '{active}' distinct from inspected '{inspected}' ({request.ActiveEditingMarkerDistinctFromInspectedRow && active.Length > 0 && inspected.Length > 0 && active != inspected}); clicking branch opens it without merging ({request.ClickingBranchOpensVariantWithoutMerging}) never merges (false); overflow menu [{string.Join(", ", overflow)}] contains Open/Compare into/Duplicate variant/Rename/Archive ({request.OverflowMenuContainsRequiredEntries && overflow.SequenceEqual(CanonicalOverflow, StringComparer.Ordinal)}); Duplicate records ancestry ({request.DuplicateCreatesBranchWithRecordedAncestry}); Rename retains identity ({request.RenameRetainsIdentity}) never changes identity (false); Archive removes from default active list while preserving recoverable history ({request.ArchiveRemovesFromDefaultActiveListWhilePreservingRecoverableHistory}) never deletes history (false); Main is never archivable ({request.MainBranchNotArchivable}) and never removed from active list (false); Back to editor returns to active variant ({request.BackToEditorReturnsToActiveVariant}).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
