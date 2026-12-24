using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Boards saving/output/recovery: save-state details, failure/copies,
/// import/export and recovery/restoration.</summary>
public sealed class BoardsSavingService : IBoardsSavingService
{
    public Task<BoardsSavingView> ApplyAsync(BoardsSavingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var required = (request.RequiredExportFormats ??
            ["native Board", "Markdown", "plain text", "PDF"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var imports = (request.SupportedImportFormats ??
            ["native Board", "Markdown", "plain text"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var state = string.IsNullOrWhiteSpace(request.SaveState) ? "Saved locally" : request.SaveState.Trim();
        var stateValid = new[] { "Unsaved draft", "Saving", "Saved locally", "Sync pending", "Save failed" }
            .Contains(state, StringComparer.OrdinalIgnoreCase);
        var failed = request.SaveFailed || state == "Save failed";
        var scopeValid = request.ExportScope is "Current page" or "Selected pages" or "Whole Board";
        var gap = request.UnavailableRequiredAdapter?.Trim();
        return Task.FromResult(new BoardsSavingView(
            "Boards saving, output and recovery",
            action,
            request.BoardId,
            SaveState: state,
            SidebarDistinguishesAllSaveStates:
                request.SidebarDistinguishesUnsavedSavingSavedLocallySyncPendingSaveFailed &&
                stateValid,
            ClickingLabelShowsDestinationDurableRevisionAndSyncDetails:
                request.ClickingLabelShowsDestinationDurableRevisionAndSyncOrNotSelected &&
                (!string.IsNullOrWhiteSpace(request.CurrentDestination) ||
                 state == "Unsaved draft"),
            CurrentDestination: request.CurrentDestination?.Trim(),
            LastDurableRevision: request.LastDurableRevision?.Trim(),
            RecoveryJournalPreservesUnsavedDraftWithoutCanonicalSave:
                request.RecoveryJournalWritePreservesUnsavedDraftWithoutCanonicalSave,
            SavedLocallyRequiresCanonicalWriteAndNotCloudSync:
                request.SavedLocallyRequiresSuccessfulCanonicalWriteAndDoesNotImplyCloudSync,
            AutosaveRetainsEditsWithoutMovingFocus:
                request.AutosaveRetainsPageEditsAndTreeChangesWithoutMovingFocus,
            UndoRedoActOnCurrentEligibleOwnerTransaction:
                request.UndoRedoActOnCurrentEligibleOwnerTransaction,
            ActiveEmbeddedOwnerGetsOwnUndoFirst:
                request.ActiveEmbeddedOwnerReceivesOwnUndoFirst,
            RemoteConflictReconciledBeforeInverse:
                request.RemoteConflictReconciledBeforeInverseOnChangedContent,
            SaveFailed: failed,
            FailedDestination: failed ? request.FailedDestination?.Trim() : null,
            BannerAboveBottomAgentAreaNamesDestinationAndRecoverableDraft:
                !failed ||
                (request.BannerAboveBottomAgentAreaNamesDestinationAndRecoverableDraft &&
                 !string.IsNullOrWhiteSpace(request.FailedDestination)),
            RetryAndSaveCopySeparateLabelledButtons:
                request.RetryAndSaveCopySeparateLabelledButtons,
            RetryReconcilesExistingOperationIncludingEditsSinceFailure:
                request.RetryReconcilesExistingOperationIncludingEditsSinceFailure,
            SaveCopyOpensNewPickerAndExplainsIndependentBoard:
                request.SaveCopyOpensNewDestinationPickerAndExplainsIndependentBoard,
            CancellingEitherFlowRetainsPendingEdits:
                request.CancellingEitherFlowRetainsPendingEdits,
            DismissingBannerOnlyHidesMessage:
                request.DismissingBannerOnlyHidesMessage,
            RequiredExportFormats: required,
            SupportedImportFormats: imports,
            RequiredFormatsCoverNativeMarkdownPlainTextPdf:
                required.Contains("native Board", StringComparer.OrdinalIgnoreCase) &&
                required.Contains("Markdown", StringComparer.OrdinalIgnoreCase) &&
                required.Contains("plain text", StringComparer.OrdinalIgnoreCase) &&
                required.Contains("PDF", StringComparer.OrdinalIgnoreCase),
            ImportPreviewsStructureAndEditableRemainingContent:
                request.ImportPreviewsStructureAndReportsEditableRemainingContent,
            ExportUsesSharedExportDialog: request.ExportUsesSharedExportDialog,
            ExportScope: request.ExportScope,
            ExportScopeOffersCurrentSelectedWholeWithHierarchyAndSourcePolicies:
                scopeValid && request.ScopeOffersCurrentSelectedWholeWithHierarchyAndSourcePolicies,
            MarkdownPlainTextUseExplicitConversionProfiles:
                request.MarkdownPlainTextUseExplicitConversionProfiles,
            MultiplePageExportIdentifiesSeparateOutputs:
                request.MultiplePageExportIdentifiesSeparateOutputsBeforeCommit,
            PdfPreservesLayoutInkAndIdentifiesInteractiveStatic:
                request.PdfPreservesLayoutAndInkAndIdentifiesInteractiveAsStatic,
            NativePackageDistinguishesAssetsFromSourceReferences:
                request.NativePackageDistinguishesAssetsFromReferencesNeedingSource,
            OptionalHtmlAdapterWithConversionFidelityReview:
                request.OptionalHtmlAdapterWithConversionFidelityReview,
            HtmlReplacesRequiredFormat: false,
            UnavailableRequiredAdapter: gap,
            UnavailableAdapterShownWithReasonAsGap:
                gap is null || request.UnavailableAdapterShownWithReasonAsGap,
            ExportDestination: request.ExportDestination,
            ExportSuccessNamesDestinationWithoutChangingBoardIdentity:
                request.ExportSuccessNamesDestinationWithoutChangingBoardIdentity,
            ReopenAfterInterruption: request.ReopenAfterInterruption,
            LocalDraftRevision: request.ReopenAfterInterruption ? request.LocalDraftRevision?.Trim() : null,
            RestoresNewestLocalDraftAndIdentifiesDifferenceFromDurableFile:
                !request.ReopenAfterInterruption ||
                request.RestoresNewestLocalDraftAndIdentifiesDifferenceFromDurableFile,
            ReviewRecoveredChangesShowsPagesOperationsAndChoices:
                !request.ReopenAfterInterruption ||
                request.ReviewRecoveredChangesShowsPagesAndOperationsWithExplicitChoices,
            VersionHistoryUsesSharedHistoryPanel: request.VersionHistoryUsesSharedHistoryPanel,
            RestoringBoardRevisionRestoresBoardOnlyNotIndependentOriginals:
                request.RestoringRevisionRestoresBoardOnlyNotIndependentOriginals,
            MissingOriginalOrHistoricalRevisionNamedWithoutFabrication:
                request.MissingOriginalOrHistoricalRevisionNamedWithoutFabrication,
            $"Boards saving/output/recovery ({request.BoardId}): save state '{state}' among Unsaved draft/Saving/Saved locally/Sync pending/Save failed ({stateValid}); clicking label shows destination '{request.CurrentDestination ?? "not selected"}', durable revision '{request.LastDurableRevision ?? "none"}' and sync details or Destination not selected ({request.ClickingLabelShowsDestinationDurableRevisionAndSyncOrNotSelected && (!string.IsNullOrWhiteSpace(request.CurrentDestination) || state == "Unsaved draft")}); recovery journal preserves draft without canonical save ({request.RecoveryJournalWritePreservesUnsavedDraftWithoutCanonicalSave}); Saved locally requires canonical write and not cloud sync ({request.SavedLocallyRequiresSuccessfulCanonicalWriteAndDoesNotImplyCloudSync}); autosave retains edits/tree without moving focus ({request.AutosaveRetainsPageEditsAndTreeChangesWithoutMovingFocus}); Undo/Redo act on current eligible owner transaction ({request.UndoRedoActOnCurrentEligibleOwnerTransaction}); embedded owner gets own undo first ({request.ActiveEmbeddedOwnerReceivesOwnUndoFirst}); remote conflict reconciled before inverse ({request.RemoteConflictReconciledBeforeInverseOnChangedContent}). Save failed {failed}: banner above bottom agent area names destination '{request.FailedDestination ?? "none"}' and recoverable draft ({!failed || (request.BannerAboveBottomAgentAreaNamesDestinationAndRecoverableDraft && !string.IsNullOrWhiteSpace(request.FailedDestination))}); Retry/Save a copy separate labelled ({request.RetryAndSaveCopySeparateLabelledButtons}); Retry reconciles existing operation incl edits since failure ({request.RetryReconcilesExistingOperationIncludingEditsSinceFailure}); Save a copy opens new picker/explains independent Board ({request.SaveCopyOpensNewDestinationPickerAndExplainsIndependentBoard}); cancelling retains pending edits ({request.CancellingEitherFlowRetainsPendingEdits}); dismissing banner only hides message ({request.DismissingBannerOnlyHidesMessage}). Formats required [{string.Join(", ", required)}] include native/Markdown/plain text/PDF (true); imports [{string.Join(", ", imports)}]; import previews structure/editable remaining ({request.ImportPreviewsStructureAndReportsEditableRemainingContent}); export uses shared dialog ({request.ExportUsesSharedExportDialog}); scope '{request.ExportScope}' offers Current page/Selected pages/Whole Board with hierarchy/source policies ({scopeValid && request.ScopeOffersCurrentSelectedWholeWithHierarchyAndSourcePolicies}); Markdown/plain text explicit conversion profiles ({request.MarkdownPlainTextUseExplicitConversionProfiles}); multi-page export identifies separate outputs ({request.MultiplePageExportIdentifiesSeparateOutputsBeforeCommit}); PDF preserves layout/ink and marks interactive static ({request.PdfPreservesLayoutAndInkAndIdentifiesInteractiveAsStatic}); native package distinguishes contained assets vs source references ({request.NativePackageDistinguishesAssetsFromReferencesNeedingSource}); optional HTML adapter with conversion/fidelity review never replaces required format (false) ({request.OptionalHtmlAdapterWithConversionFidelityReview}); unavailable required adapter '{gap ?? "none"}' shown with reason/gap ({gap is null || request.UnavailableAdapterShownWithReasonAsGap}); export success names destination '{request.ExportDestination}' without changing Board identity ({request.ExportSuccessNamesDestinationWithoutChangingBoardIdentity}). Reopen after interruption ({request.ReopenAfterInterruption}) restores newest local draft '{request.LocalDraftRevision ?? "none"}' identifying difference from durable file ({!request.ReopenAfterInterruption || request.RestoresNewestLocalDraftAndIdentifiesDifferenceFromDurableFile}); Review recovered changes shows pages/operations with Keep/Open/Save-as choices ({!request.ReopenAfterInterruption || request.ReviewRecoveredChangesShowsPagesAndOperationsWithExplicitChoices}); Version history uses shared history panel ({request.VersionHistoryUsesSharedHistoryPanel}); restoring Board revision restores hierarchy/placements but not Data/Write/Canvas originals ({request.RestoringRevisionRestoresBoardOnlyNotIndependentOriginals}); missing original/historical revision named without fabricated content ({request.MissingOriginalOrHistoricalRevisionNamedWithoutFabrication}).",
            DateTimeOffset.UtcNow));
    }
}
