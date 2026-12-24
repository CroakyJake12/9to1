using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Write reading, output and continuity: read aloud, print preview,
/// import/export formats, version/recovery, navigation/embedded editing and Present.</summary>
public sealed class WriteOutputService : IWriteOutputService
{
    public Task<WriteOutputView> ApplyAsync(WriteOutputRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var formats = (request.RequiredImportExportFormats ??
            ["native editable document", "DOCX", "ODT", "Markdown", "plain text"])
            .Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        var adapters = (request.OptionalAdapters ?? ["HTML import/export", "PDF-import"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var pdf = request.PdfOutputFormat?.Trim();
        var formatKeys = formats.Select(f => f.ToLowerInvariant()).ToList();
        var hasRequiredFormats =
            formatKeys.Any(f => f.Contains("native", StringComparison.Ordinal)) &&
            formatKeys.Any(f => f == "docx") &&
            formatKeys.Any(f => f == "odt") &&
            formatKeys.Any(f => f == "markdown") &&
            formatKeys.Any(f => f.Contains("plain", StringComparison.Ordinal) || f == "text") &&
            !string.IsNullOrWhiteSpace(pdf);
        var readAloudFlavoursOk =
            request.ReadAloudBelowSeparatorInViewsAndSelectionMenu &&
            request.StartingOpensTransportAboveStatusRowWithControls &&
            request.VoiceSpeedMoreAfterNextStop &&
            request.ScopeOffersSelectionCurrentSectionWholeDocument &&
            request.TransportIdentifiesScopeAndCurrentSpokenSection &&
            request.MoreEllipsisAnchoredMenuHasRestartFromBeginning &&
            request.RestartReturnsToScopeStartBeginsWithoutChangingScopeOrContent &&
            request.ActiveSpokenRangeTransientReadingHighlightNotAuthoredFormatting &&
            request.PauseRetainsPositionPlayResumesStopEndsRetainingAnchor &&
            request.StartingAgainOffersResumeOrFromBeginning;

        return Task.FromResult(new WriteOutputView(
            "Reading, output and continuity",
            action,
            request.DocumentId,
            ReadAloudAvailableInViewsAndSelectionMenu:
                request.ReadAloudBelowSeparatorInViewsAndSelectionMenu,
            TransportAboveStatusRowWithPreviousPlayPauseNextStopThenVoiceSpeedMore:
                request.StartingOpensTransportAboveStatusRowWithControls &&
                request.VoiceSpeedMoreAfterNextStop,
            ScopeSelectorOffersSelectionCurrentSectionWholeDocument:
                request.ScopeOffersSelectionCurrentSectionWholeDocument,
            ViewsStartDefaultsWholeDocument: request.ViewsStartDefaultsWholeDocument,
            SelectionMenuStartUsesSelection: request.SelectionMenuStartUsesSelection,
            TransportIdentifiesScopeAndCurrentSpokenSection:
                request.TransportIdentifiesScopeAndCurrentSpokenSection,
            MoreAnchoredMenuOffersRestartFromBeginning:
                request.MoreEllipsisAnchoredMenuHasRestartFromBeginning,
            RestartBeginsAtScopeStartWithoutChangingScopeOrContent:
                request.RestartReturnsToScopeStartBeginsWithoutChangingScopeOrContent,
            ActiveSpokenRangeTransientHighlightOnly:
                request.ActiveSpokenRangeTransientReadingHighlightNotAuthoredFormatting,
            PauseRetainsPositionPlayResumesStopRetainsAnchor:
                request.PauseRetainsPositionPlayResumesStopEndsRetainingAnchor,
            StartingAgainOffersResumeOrFromBeginningWhenPositionSaved:
                request.StartingAgainOffersResumeOrFromBeginning,
            ReadingHighlightBecomesAuthoredFormatting: false,
            PreviousNextMovesSegmentRespectingTransportState:
                request.PreviousNextMovesOneSegmentInScopeRespectingTransportState,
            SpokenSegmentBoundedByParagraphOrEmbeddedContent:
                request.SpokenSectionIsContiguousParagraphOrEmbeddedBoundary,
            SpokenNavigationChangesAuthoredSections: false,
            NavDisabledAtScopeBoundsAndPlaybackStaysInScope:
                request.NavDisabledAtScopeBoundsPlaybackStaysInScope,
            ReadFromHereSetsPassageAsNextStartPoint: request.ReadFromHereMakesPassageNextStart,
            EditingActivePassagePausesAtSurvivingAnchorWithExplanation:
                request.EditingDeletingActivePassagePausesAtSurvivingAnchorExplains,
            LeavingDocumentFollowsBackgroundAudioPreferenceWithIndicator:
                request.LeavingDocFollowsBackgroundAudioPreferenceWithIndicator,
            MissingVoiceOrFailedSynthesisPreservesPositionWithRetryOrChangeVoice:
                request.MissingVoiceOrFailedSynthesisPreservesPositionOffersRetryChangeVoice,
            SpeechFailureAltersDocumentOrCreatesRecording: false,
            PrintPreviewThumbnailsLeftPageCentreOptionsRightOrSheet:
                request.PrintPreviewThumbnailsLeftPageCentreOptionsRightOrSheet,
            PrintOptionsShowDestinationRangeCopiesOrientationPaperScaleDuplex:
                request.OptionsShowDestinationRangeCopiesOrientationPaperScaleDuplex,
            CommentSuggestionInclusionChoicesAndAppearancePreview:
                request.CommentSuggestionInclusionChoicesAndAppearancePreview,
            AuthoredPageSetupSeparateFromOneOffPrintSettings:
                request.AuthoredPageSetupSeparateFromOneOffPrintSettings,
            PrintDisabledUntilDestinationCapabilitiesKnown:
                request.PrintDisabledUntilDestinationCapabilitiesKnown,
            FailedPrintRetainsSettingsIdentifiesStatusWithoutFalseProductionClaim:
                request.FailedPrintRetainsSettingsIdentifiesStatusNoFalseProductionClaim,
            ImportExportFormats: formats,
            RequiredFormatsCoverNativeDocxOdtMarkdownTextAndPdf:
                request.RequiredFormatsCoverNativeDocxOdtMarkdownTextAndPdf && hasRequiredFormats,
            PdfOutputFormat: pdf,
            OptionalAdapters: adapters,
            MarkdownAndTextUseExplicitProfilesDisclosingLimits:
                request.MarkdownAndTextUseExplicitConversionProfilesDisclosingLimits,
            HtmlAndPdfImportOptionalAdaptersNotSubstitutes:
                request.HtmlAndPdfImportAreOptionalAdaptersNotSubstitutes,
            AvailableHtmlAdapterPreviewsUnsupportedLayoutActiveContentReferences:
                request.AvailableHtmlAdapterPreviewsLayoutActiveContentReferences,
            AvailablePdfImportShowsFidelityDistinguishesRecoveredFromImages:
                request.AvailablePdfImportShowsConversionPreviewFidelityDistinguishesRecoveredTextObjectsFromPageImages,
            PdfImportDisclosesReadingOrderFontEditabilityLimits:
                request.PdfImportDisclosesReadingOrderFontEditabilityLimitsNoEveryPagePromise,
            ExportRetainsNativeIdentifiesFormatScopeDestinationLossBeforeCommit:
                request.ExportRetainsNativeAndIdentifiesFormatScopeDestinationLossBeforeCommit,
            UnavailableRequiredAdapterShowsReasonAsImplementationGap:
                request.UnavailableRequiredAdapterShowsReasonAsGap,
            ReopeningExportReplacesOriginalIdentitySilently: false,
            VersionHistoryShowsSavedRevisionsAuthorsChangeSummaries:
                request.VersionHistoryShowsSavedRevisionsAuthorsChangeSummaries,
            InspectingRevisionReadOnlyComparisonPreservesLiveDraft:
                request.InspectingRevisionOpensReadOnlyComparisonPreservingLiveDraft,
            RestoreCreatesNewCurrentRevisionAfterScopeReviewKeepsLaterHistory:
                request.RestoreCreatesNewCurrentRevisionAfterScopeReviewKeepsLaterHistory,
            RestoreErasesLaterHistory: false,
            InterruptionOffersRecoverableDraftBesideDurableRevisionPreservesBoth:
                request.InterruptionOffersRecoverableDraftBesideLastDurableRevisionPreservesBoth,
            SaveFailureRetainsDraftWithRetryAndSaveCopy:
                request.SaveFailureRetainsDraftWithRetryAndSaveCopy,
            SavedWithPendingSyncLabelledSavedLocallyAndSyncPendingDistinct:
                request.SavedWithPendingSyncLabelledSavedLocallyAndSyncPendingDistinct,
            OpeningOtherAppChangingViewOrBoardRetainsDocumentCaretRangeReviewUnsaved:
                request.OpeningOtherAppChangingViewReturningBoardRetainsDocumentCaretRangeReviewUnsaved,
            EmbeddedEditorSendsChangesThroughCanonicalOwnerHostManagesPlacement:
                request.EmbeddedEditorSendsChangesThroughCanonicalOwnerHostManagesPlacement,
            HostUndoReplaysOrRevertsUnrelatedSourceEdits: false,
            CtrlZFirstAddressesFocusedTextOrObjectTransaction:
                request.CtrlZFirstAddressesFocusedTextOrObjectTransaction,
            InaccessibleLinkedSourceRetainsPlacementAndPolicyWithUnavailableState:
                request.InaccessibleLinkedSourceRetainsPlacementAndPolicyWithUnavailableState,
            RestoringWriteRevisionRestoresSourceFilesOrReplaysPublication: false,
            PresentUsesCapEditCapDiscAndCommonResourceActionHistory:
                request.PresentUsesCapEditCapDiscAndCommonResourceActionHistory,
            PresentPreservesGenUiCode3DObjectsWithInsertionSandboxPlaybackExportLimits:
                request.PresentPreservesGenUiCode3DObjectsWithInsertionSandboxPlaybackExportLimits,
            BasicTransitionGalleryDoesNotRetireTransitionsEasingCues:
                request.BasicTransitionGalleryDoesNotRetireTransitionsEasingCues,
            PresentUsesSharedActionsRuntimeNotSecondAnimationSystem:
                request.PresentUsesSharedActionsRuntimeNotSecondAnimationSystem,
            $"Write reading/output ({request.DocumentId}): Read aloud in Views below separator + selection menu ({request.ReadAloudBelowSeparatorInViewsAndSelectionMenu}); compact transport above status row with Previous/Play-Pause/Next/Stop then voice/speed/More ({request.StartingOpensTransportAboveStatusRowWithControls && request.VoiceSpeedMoreAfterNextStop}); scope Selection/Current section/Whole document ({request.ScopeOffersSelectionCurrentSectionWholeDocument}); Views start defaults Whole document ({request.ViewsStartDefaultsWholeDocument}); selection menu uses selection ({request.SelectionMenuStartUsesSelection}); transport identifies scope/current spoken section ({request.TransportIdentifiesScopeAndCurrentSpokenSection}); More ellipsis anchored menu has Restart from beginning ({request.MoreEllipsisAnchoredMenuHasRestartFromBeginning}); Restart starts at scope beginning without changing scope/content ({request.RestartReturnsToScopeStartBeginsWithoutChangingScopeOrContent}); transient highlight never authored formatting (false); Pause retains position/Play resumes/Stop keeps anchor ({request.PauseRetainsPositionPlayResumesStopEndsRetainingAnchor}); restarting offers Resume position or From beginning ({request.StartingAgainOffersResumeOrFromBeginning}); flavour checks {readAloudFlavoursOk}. Navigation: Previous/Next one segment respecting transport state ({request.PreviousNextMovesOneSegmentInScopeRespectingTransportState}); segment bounded by paragraph/readable embedded boundary ({request.SpokenSectionIsContiguousParagraphOrEmbeddedBoundary}); never renames/reorders authored sections (false); disabled at scope bounds and playback stays in scope ({request.NavDisabledAtScopeBoundsPlaybackStaysInScope}); Read from here sets next start ({request.ReadFromHereMakesPassageNextStart}); editing/deleting active passage pauses at surviving anchor with explanation ({request.EditingDeletingActivePassagePausesAtSurvivingAnchorExplains}); leaving follows background-audio preference with indicator ({request.LeavingDocFollowsBackgroundAudioPreferenceWithIndicator}); missing voice/failed synthesis preserves position with Retry/Change voice ({request.MissingVoiceOrFailedSynthesisPreservesPositionOffersRetryChangeVoice}); speech failure never alters doc/creates recording (false). Print: preview thumbnails left/page centre/options right or compact sheet ({request.PrintPreviewThumbnailsLeftPageCentreOptionsRightOrSheet}); options show printer/PDF, range, copies, orientation, paper, scaling, duplex ({request.OptionsShowDestinationRangeCopiesOrientationPaperScaleDuplex}); comments/suggestions inclusion choices and resulting appearance preview ({request.CommentSuggestionInclusionChoicesAndAppearancePreview}); authored page setup separate from one-off settings ({request.AuthoredPageSetupSeparateFromOneOffPrintSettings}); Print disabled until destination capabilities known ({request.PrintDisabledUntilDestinationCapabilitiesKnown}); failed print retains settings/identifies status without claiming pages produced ({request.FailedPrintRetainsSettingsIdentifiesStatusNoFalseProductionClaim}). Import/export: formats [{string.Join(", ", formats)}] covering native/DOCX/ODT/Markdown/plain text and PDF output '{pdf}' ({request.RequiredFormatsCoverNativeDocxOdtMarkdownTextAndPdf && hasRequiredFormats}); Markdown/plain text explicit conversion profiles disclosing layout/styling/media/object limits ({request.MarkdownAndTextUseExplicitConversionProfilesDisclosingLimits}); HTML import/export and PDF-import optional adapters, not substitutes ({request.HtmlAndPdfImportAreOptionalAdaptersNotSubstitutes}); available HTML adapter previews layout/active content/reference behaviour ({request.AvailableHtmlAdapterPreviewsLayoutActiveContentReferences}); available PDF-import preview/fidelity report distinguishes recovered text/objects from page images ({request.AvailablePdfImportShowsConversionPreviewFidelityDistinguishesRecoveredTextObjectsFromPageImages}); PDF-import discloses reading-order/font/editability limits without every-page promise ({request.PdfImportDisclosesReadingOrderFontEditabilityLimitsNoEveryPagePromise}); Export retains native and identifies format/scope/destination/loss before commitment ({request.ExportRetainsNativeAndIdentifiesFormatScopeDestinationLossBeforeCommit}); unavailable required adapter shown with reason as gap ({request.UnavailableRequiredAdapterShowsReasonAsGap}); reopening export never silently replaces original identity (false). Version/recovery: history shows revisions/authors/summaries ({request.VersionHistoryShowsSavedRevisionsAuthorsChangeSummaries}); inspecting opens read-only comparison preserving live draft ({request.InspectingRevisionOpensReadOnlyComparisonPreservingLiveDraft}); Restore creates new current revision after scope review and keeps later history ({request.RestoreCreatesNewCurrentRevisionAfterScopeReviewKeepsLaterHistory}); Restore never erases later history (false); interruption offers recoverable draft beside last durable revision preserving both ({request.InterruptionOffersRecoverableDraftBesideLastDurableRevisionPreservesBoth}); save failure retains draft with Retry/Save a copy ({request.SaveFailureRetainsDraftWithRetryAndSaveCopy}); saved with pending sync labelled Saved locally and Sync pending distinctly ({request.SavedWithPendingSyncLabelledSavedLocallyAndSyncPendingDistinct}). Navigation/embedded: opening other Work app/changing view/returning Board retains doc/caret/range/review/unsaved ({request.OpeningOtherAppChangingViewReturningBoardRetainsDocumentCaretRangeReviewUnsaved}); embedded editor sends changes through canonical owner while host manages placement ({request.EmbeddedEditorSendsChangesThroughCanonicalOwnerHostManagesPlacement}); host undo never replays/reverts unrelated source edits (false); Ctrl/Cmd+Z first addresses focused text/object transaction ({request.CtrlZFirstAddressesFocusedTextOrObjectTransaction}); inaccessible linked source retains placement/policy with unavailable state ({request.InaccessibleLinkedSourceRetainsPlacementAndPolicyWithUnavailableState}); restoring Write revision never restores source files/replays publication actions (false). Present: uses CAP-EDIT/CAP-DISC/common resource-action history ({request.PresentUsesCapEditCapDiscAndCommonResourceActionHistory}); preserves GenUI/code/3D objects with insertion/sandbox/playback/export limits ({request.PresentPreservesGenUiCode3DObjectsWithInsertionSandboxPlaybackExportLimits}); basic transition gallery doesn't retire transitions/easing/cues ({request.BasicTransitionGalleryDoesNotRetireTransitionsEasingCues}); uses shared Actions runtime not second animation system ({request.PresentUsesSharedActionsRuntimeNotSecondAnimationSystem}).",
            DateTimeOffset.UtcNow));
    }
}
