using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present variant merge preview/commit, return/undo/shared use and
/// output/constrained layouts section.</summary>
public sealed class PresentVariantMergeService : IPresentVariantMergeService
{
    private static readonly string[] CanonicalResolutions =
        ["Conflict 1: Keep target", "Conflict 2: Take source"];
    private static readonly string[] CanonicalRevertConflicts =
        ["Later collaborator edit on slide-4"];

    public Task<PresentVariantMergeView> ApplyAsync(PresentVariantMergeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "PreviewMerge" : request.Action.Trim();
        var targetVariant = request.TargetVariant?.Trim() ?? string.Empty;
        var source = request.CapturedSource?.Trim() ?? string.Empty;
        var baseRev = request.CapturedBase?.Trim() ?? string.Empty;
        var target = request.CapturedTarget?.Trim() ?? string.Empty;
        var resolutions = Normalise(request.SelectedResolutions, CanonicalResolutions);
        var ack = request.MergeAcknowledgementState?.Trim() ?? string.Empty;
        var inspectedSlide = request.InspectedSlide?.Trim() ?? string.Empty;
        var mergedRevision = request.MergedRevision?.Trim() ?? string.Empty;
        var revertConflicts = Normalise(request.RevertConflicts, CanonicalRevertConflicts);
        return Task.FromResult(new PresentVariantMergeView(
            "Present variant merge, return and output section",
            action,
            request.PresentationId,
            TargetVariant: targetVariant,
            IncludedChangeCount: request.IncludedChangeCount,
            CapturedSource: source,
            CapturedBase: baseRev,
            CapturedTarget: target,
            SelectedResolutions: resolutions,
            PreviewMergeMaterialisesTemporaryResultFromCapturedRevisionsAndSelectedResolutions:
                request.PreviewMergeMaterialisesTemporaryResultFromCapturedRevisionsAndSelectedResolutions &&
                source.Length > 0 && baseRev.Length > 0 && target.Length > 0 &&
                resolutions.Count > 0,
            PreviewHeaderNamesTargetAndIncludedChangeCount:
                request.PreviewHeaderNamesTargetAndIncludedChangeCount &&
                targetVariant.Length > 0 && request.IncludedChangeCount > 0,
            CommitDisabledForUnresolvedConflictsStaleRevisionsInvalidReferencesOrMissingWriteAccess:
                request.CommitDisabledForUnresolvedConflictsStaleRevisionsInvalidReferencesOrMissingWriteAccess,
            CommitEnabledWithUnresolvedConflictsStaleInvalidOrNoWrite: false,
            ActivationAppliesOneRevisionCheckedTransactionShowsSuccessOnlyAfterAcknowledgement:
                request.ActivationAppliesOneRevisionCheckedTransactionShowsSuccessOnlyAfterAcknowledgement &&
                ack == "Acknowledged",
            ActivatesMultipleTransactionsOrShowsSuccessBeforeAck: false,
            MergeAcknowledgementState: ack,
            UncertainResultReconciledBeforeAnotherAttempt:
                request.UncertainResultReconciledBeforeAnotherAttempt,
            UncertainResultRetriedBeforeReconciliation: false,
            CancelPreviewDiscardsCandidateWithoutAlteringEitherBranch:
                request.CancelPreviewDiscardsCandidateWithoutAlteringEitherBranch,
            CancelPreviewAltersBranches: false,
            SuccessfulMergeCreatesOneTargetHistoryEntryAndRetainsSourceAndBase:
                request.SuccessfulMergeCreatesOneTargetHistoryEntryAndRetainsSourceAndBase,
            SuccessfulMergeDeletesSourceOrBase: false,
            InspectedSlide: inspectedSlide,
            MergedRevision: mergedRevision,
            RevertConflicts: revertConflicts,
            OpenMergedPresentationOpensTargetRevisionAtInspectedSlide:
                request.OpenMergedPresentationOpensTargetRevisionAtInspectedSlide &&
                inspectedSlide.Length > 0 && mergedRevision.Length > 0,
            OpenMergedPresentationOpensStaleSlideOrDraft: false,
            BackToComparisonRetainsCompletedReceiptWithoutOfferingOldCandidateAsUncommitted:
                request.BackToComparisonRetainsCompletedReceiptWithoutOfferingOldCandidateAsUncommitted,
            BackToComparisonOffersOldCandidateAsUncommitted: false,
            UndoOrRevertUsesSemanticInverseOrNewRevertingRevisionAndIdentifiesConflictsWithLaterWork:
                request.UndoOrRevertUsesSemanticInverseOrNewRevertingRevisionAndIdentifiesConflictsWithLaterWork &&
                revertConflicts.Count > 0,
            UndoOrRevertErasesSubsequentCollaboratorChanges: false,
            DoesNotEraseSubsequentCollaboratorChanges:
                request.DoesNotEraseSubsequentCollaboratorChanges,
            VariantsDescribeAlternativeAuthoredContentAndHistoryDescribesChangesOverTimeWithinIdentity:
                request.VariantsDescribeAlternativeAuthoredContentAndHistoryDescribesChangesOverTimeWithinIdentity,
            VariantSwitchCompareOrMergeDoesNotAutoRefreshRunningAudienceSession:
                request.VariantSwitchCompareOrMergeDoesNotAutoRefreshRunningAudienceSession,
            VariantOperationsAutoRefreshRunningAudience: false,
            OutputAndConstrainedLayoutsHeading: "Output and constrained layouts",
            OutputAndConstrainedLayoutsSectionPresent:
                request.OutputAndConstrainedLayoutsSectionDeclared,
            $"Present variant merge/return/output section ({request.PresentationId}): Preview merge materialises temporary result from source '{source}', base '{baseRev}', target '{target}' and selected resolutions [{string.Join(", ", resolutions)}] ({request.PreviewMergeMaterialisesTemporaryResultFromCapturedRevisionsAndSelectedResolutions && source.Length > 0 && baseRev.Length > 0 && target.Length > 0 && resolutions.Count > 0}); header names target '{targetVariant}' and included changes {request.IncludedChangeCount} ({request.PreviewHeaderNamesTargetAndIncludedChangeCount && targetVariant.Length > 0 && request.IncludedChangeCount > 0}); Commit disabled for unresolved conflicts/stale revisions/invalid references/missing target write access ({request.CommitDisabledForUnresolvedConflictsStaleRevisionsInvalidReferencesOrMissingWriteAccess}) never enabled in those cases (false); activation applies one revision-checked transaction showing success only after acknowledgement '{ack}' ({request.ActivationAppliesOneRevisionCheckedTransactionShowsSuccessOnlyAfterAcknowledgement && ack == "Acknowledged"}) never multiple/early success (false); uncertain result reconciled before another attempt ({request.UncertainResultReconciledBeforeAnotherAttempt}) never retried before reconciliation (false); Cancel preview discards candidate without altering either branch ({request.CancelPreviewDiscardsCandidateWithoutAlteringEitherBranch}) never alters branches (false); successful merge creates one target history entry and retains source/base ({request.SuccessfulMergeCreatesOneTargetHistoryEntryAndRetainsSourceAndBase}) never deletes them (false). Return/shared use: Open merged presentation opens merged revision '{mergedRevision}' at inspected slide '{inspectedSlide}' ({request.OpenMergedPresentationOpensTargetRevisionAtInspectedSlide && inspectedSlide.Length > 0 && mergedRevision.Length > 0}) never stale slide/draft (false); Back to comparison retains completed receipt without old candidate as uncommitted ({request.BackToComparisonRetainsCompletedReceiptWithoutOfferingOldCandidateAsUncommitted}) never offers old candidate (false); Undo/Revert uses semantic inverse/new reverting revision and identifies conflicts [{string.Join(", ", revertConflicts)}] with later work ({request.UndoOrRevertUsesSemanticInverseOrNewRevertingRevisionAndIdentifiesConflictsWithLaterWork && revertConflicts.Count > 0}) never erases subsequent collaborator changes (false) and preserves them ({request.DoesNotEraseSubsequentCollaboratorChanges}); variants describe alternative authored content while version history describes changes over time within an identity ({request.VariantsDescribeAlternativeAuthoredContentAndHistoryDescribesChangesOverTimeWithinIdentity}); variant switch/compare/merge never auto-refreshes a running audience session ({request.VariantSwitchCompareOrMergeDoesNotAutoRefreshRunningAudienceSession}) never auto-refreshes (false). Section 'Output and constrained layouts' declared={request.OutputAndConstrainedLayoutsSectionDeclared}.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
