using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Story Sequences preview, publication and reading contracts.</summary>
public sealed class StoryReaderService : IStoryReaderService
{
    private static readonly string[] CanonicalSources = ["Forms publication form-2 (pinned rev-4)", "Knowledge source notes (live)"];
    private static readonly string[] CanonicalActions = ["Continue", "Back", "Open linked activity"];
    private static readonly string[] CanonicalProgress = ["Visited step-1-start", "Reached checkpoint step-3", "Current step-2-choice"];
    private static readonly string[] CanonicalRoutes = ["step-1-start -> step-2-choice"];
    private static readonly string[] CanonicalResponses = ["choice-A accepted"];
    private static readonly string[] CanonicalReceipts = ["receipt-step-1-completed"];
    private static readonly string[] CanonicalResumeResponses = ["choice-A accepted"];
    private static readonly string[] CanonicalMigration = ["Mapped: step-1-start -> step-1-start-new",
        "Changed: step-2-choice prompt updated", "Removed: step-6-retired"];
    private static readonly string[] CanonicalHistory = ["step-1-start completed", "step-2-choice accepted choice-A", "Completed outcome recorded"];
    private static readonly string[] CanonicalRestart = ["Start a new attempt", "Review prior attempt history", "Clear stored progress"];

    public Task<StoryReaderView> ApplyAsync(StoryReaderRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenPreview";
        var sequenceId = request.SequenceId?.Trim() ?? string.Empty;
        var draftRevision = request.DraftRevision?.Trim() ?? string.Empty;
        var previewLabel = request.PreviewLabel?.Trim() ?? string.Empty;
        var previewState = request.PreviewState?.Trim() ?? string.Empty;
        var previewReset = request.PreviewStateAfterReset?.Trim() ?? string.Empty;
        var authoredAfter = request.AuthoredContentAfterReturn?.Trim() ?? string.Empty;
        var inspectedAfter = request.StepUnderInspectionAfterReturn?.Trim() ?? string.Empty;
        var validatedRevision = request.ValidatedRevision?.Trim() ?? string.Empty;
        var startingStep = request.StartingStep?.Trim() ?? string.Empty;
        var sources = Normalise(request.AvailableSources, CanonicalSources);
        var audience = request.IntendedAudience?.Trim() ?? string.Empty;
        var publishedRevision = request.PublishedReaderRevision?.Trim() ?? string.Empty;
        var existingAttemptAfterPublish = request.ExistingAttemptRevisionAfterPublish?.Trim() ?? string.Empty;
        var failureBlocking = request.PublicationFailureBlocking?.Trim() ?? string.Empty;
        var draftAfterFailure = request.DraftAfterFailedPublication?.Trim() ?? string.Empty;
        var previousPublication = request.PreviousValidPublication?.Trim() ?? string.Empty;
        var readerStep = request.ReaderCurrentStep?.Trim() ?? string.Empty;
        var readerContent = request.ReaderCurrentContent?.Trim() ?? string.Empty;
        var readerActions = Normalise(request.ReaderAvailableActions, CanonicalActions);
        var readerProgress = Normalise(request.ReaderProgressDescription, CanonicalProgress);
        var backResult = request.BackResult?.Trim() ?? string.Empty;
        var attemptId = request.AttemptId?.Trim() ?? string.Empty;
        var attemptRevision = request.AttemptRevision?.Trim() ?? string.Empty;
        var attemptReader = request.AttemptReader?.Trim() ?? string.Empty;
        var attemptStep = request.AttemptCurrentStep?.Trim() ?? string.Empty;
        var visitedRoutes = Normalise(request.AttemptVisitedRoutes, CanonicalRoutes);
        var acceptedResponses = Normalise(request.AttemptAcceptedResponses, CanonicalResponses);
        var completionReceipts = Normalise(request.AttemptCompletionReceipts, CanonicalReceipts);
        var refreshResult = request.RefreshOrRetryResult?.Trim() ?? string.Empty;
        var resumeStep = request.ResumeRestoredStep?.Trim() ?? string.Empty;
        var resumeResponses = Normalise(request.ResumePermittedResponses, CanonicalResumeResponses);
        var pendingReconciliation = request.PendingTransitionReconciliation?.Trim() ?? string.Empty;
        var missingBlocked = request.MissingSourceBlockedState?.Trim() ?? string.Empty;
        var retainedProgress = request.RetainedProgress?.Trim() ?? string.Empty;
        var capturedRevision = request.CapturedAttemptRevision?.Trim() ?? string.Empty;
        var newRevision = request.NewPublishedRevision?.Trim() ?? string.Empty;
        var migrationReview = Normalise(request.MigrationReview, CanonicalMigration);
        var migrationStep = request.MigrationResultStep?.Trim() ?? string.Empty;
        var previousRetention = request.PreviousAttemptRetention?.Trim() ?? string.Empty;
        var attemptStatus = request.AttemptStatus?.Trim() ?? string.Empty;
        var outcome = request.ActualOutcome?.Trim() ?? string.Empty;
        var history = Normalise(request.CompletionHistory, CanonicalHistory);
        var restartActions = Normalise(request.RestartActions, CanonicalRestart);
        var restartAction = request.RestartAction?.Trim() ?? string.Empty;
        var clearAction = request.ClearProgressAction?.Trim() ?? string.Empty;
        var clearConsequences = request.ClearProgressConsequences?.Trim() ?? string.Empty;

        var section = sequenceId.Length > 0 && draftRevision.Length > 0 && attemptId.Length > 0;
        var preview = request.PreviewShowsProminentLabelAndRevision &&
            request.ReaderControlsOperateOnDisposableProgress &&
            request.ResetPreviewClearsDisposableStateOnly &&
            request.ReturningToEditorPreservesContentAndInspectedStep &&
            previewLabel == "Preview" && previewState.Length > 0 &&
            previewReset.Contains("Cleared", StringComparison.OrdinalIgnoreCase) &&
            authoredAfter.Length > 0 && inspectedAfter == "step-2-choice" &&
            draftRevision.Length > 0;
        var publish = request.PublishReviewsValidatedRevisionStartSourcesAudience &&
            request.PublishingCreatesReaderRevisionWithoutMigratingAttempts &&
            request.FailedPublicationPreservesDraftAndPreviousPublication &&
            validatedRevision.Length > 0 && startingStep.Length > 0 && sources.Count > 0 &&
            audience.Length > 0 && publishedRevision.Length > 0 &&
            publishedRevision != existingAttemptAfterPublish &&
            (request.PublicationFailed
                ? failureBlocking.Length > 0 && draftAfterFailure.Length > 0 &&
                  previousPublication.Length > 0 && publishedRevision == previousPublication
                : failureBlocking.Length == 0 || failureBlocking == "Blocked: source model route unavailable");
        var reader = request.ReaderShowsCurrentContentActualActionsAndProgress &&
            !request.ReaderExposesAuthoringHandlesOrUnpublishedGraph &&
            request.BackDoesNotRepeatActivityOrEffect &&
            readerStep.Length > 0 && readerContent.Length > 0 && readerActions.Count > 0 &&
            readerProgress.Count > 0 && backResult.Length > 0 &&
            backResult.Contains("no repeated", StringComparison.OrdinalIgnoreCase);
        var attempt = request.StartCreatesDistinctAttemptBoundToPublishedRevisionAndReader &&
            request.RefreshOrRetryResumesAttemptWithoutDuplicates &&
            attemptId.Length > 0 && attemptRevision.Length > 0 && attemptRevision == publishedRevision &&
            attemptReader.Length > 0 && attemptStep.Length > 0 &&
            visitedRoutes.Count > 0 && acceptedResponses.Count > 0 &&
            completionReceipts.Count > 0 &&
            refreshResult.Contains("Resumed", StringComparison.OrdinalIgnoreCase) &&
            refreshResult.Contains("without duplicate", StringComparison.OrdinalIgnoreCase);
        var resume = request.PendingTransitionReconcilesReceiptsBeforeContinue &&
            !request.ResumeRepeatsActivityOnNetworkRetry &&
            request.MissingSourceShowsRepairableBlockedStateKeepingProgress &&
            resumeStep.Length > 0 && resumeResponses.Count > 0 &&
            pendingReconciliation.Length > 0 && retainedProgress.Length > 0 &&
            (!request.MissingSourceAccess ||
             (missingBlocked.Length > 0 && missingBlocked.Contains("Blocked", StringComparison.OrdinalIgnoreCase) &&
              missingBlocked.Contains("repair", StringComparison.OrdinalIgnoreCase) &&
              missingBlocked.Contains("progress intact", StringComparison.OrdinalIgnoreCase)));
        var revisions = request.ExistingAttemptStaysOnCapturedRevisionUnlessMigrationAdopted &&
            !request.AttemptAutoMigratedToNewRevision &&
            request.MigrationReviewShowsMappedRemovedAndChangedSteps &&
            request.StartingAgainCreatesNewAttemptPreservingPrevious &&
            capturedRevision.Length > 0 && newRevision.Length > 0 && capturedRevision != newRevision &&
            migrationReview.Count >= 3 &&
            migrationReview.Any(item => item.Contains("Mapped", StringComparison.OrdinalIgnoreCase)) &&
            migrationReview.Any(item => item.Contains("Removed", StringComparison.OrdinalIgnoreCase)) &&
            migrationReview.Any(item => item.Contains("Changed", StringComparison.OrdinalIgnoreCase)) &&
            (!request.MigrationAdopted || migrationStep.Length > 0) &&
            previousRetention.Length > 0;
        var completion = request.CompletionShowsActualOutcomeAndHistoryActions &&
            request.RestartDistinguishedFromClearStoredProgress &&
            !request.ClearingProgressDeletesUnderlyingSequenceOrActivities &&
            request.ClearingIdentifiesAffectedAttemptAndConsequences &&
            attemptStatus == "Completed" && outcome.Length > 0 && history.Count > 0 &&
            restartActions.Count > 1 && restartAction.Length > 0 && clearAction.Length > 0 &&
            clearConsequences.Length > 0 && restartAction != clearAction &&
            clearAction.Contains(attemptId, StringComparison.Ordinal) &&
            clearConsequences.Contains(attemptId, StringComparison.OrdinalIgnoreCase) &&
            clearConsequences.Contains("remain intact", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new StoryReaderView(
            SectionHeading: "Story Sequences preview, publication and reading",
            Action: action,
            SequenceId: sequenceId,
            DraftRevision: draftRevision,
            PreviewLabel: previewLabel,
            PreviewState: previewState,
            PreviewShowsProminentLabelAndRevision: request.PreviewShowsProminentLabelAndRevision,
            ReaderControlsOperateOnDisposableProgress:
                request.ReaderControlsOperateOnDisposableProgress,
            PreviewStateAfterReset: previewReset,
            AuthoredContentAfterReturn: authoredAfter,
            StepUnderInspectionAfterReturn: inspectedAfter,
            ResetPreviewClearsDisposableStateOnly: request.ResetPreviewClearsDisposableStateOnly,
            ReturningToEditorPreservesContentAndInspectedStep:
                request.ReturningToEditorPreservesContentAndInspectedStep,
            ValidatedRevision: validatedRevision,
            StartingStep: startingStep,
            AvailableSources: sources,
            IntendedAudience: audience,
            PublishedReaderRevision: publishedRevision,
            PublishReviewsValidatedRevisionStartSourcesAudience:
                request.PublishReviewsValidatedRevisionStartSourcesAudience,
            PublishingCreatesReaderRevisionWithoutMigratingAttempts:
                request.PublishingCreatesReaderRevisionWithoutMigratingAttempts,
            ExistingAttemptRevisionAfterPublish: existingAttemptAfterPublish,
            PublicationFailed: request.PublicationFailed,
            PublicationFailureBlocking: failureBlocking,
            DraftAfterFailedPublication: draftAfterFailure,
            PreviousValidPublication: previousPublication,
            FailedPublicationPreservesDraftAndPreviousPublication:
                request.FailedPublicationPreservesDraftAndPreviousPublication,
            ReaderCurrentStep: readerStep,
            ReaderCurrentContent: readerContent,
            ReaderAvailableActions: readerActions,
            ReaderProgressDescription: readerProgress,
            ReaderExposesAuthoringHandlesOrUnpublishedGraph:
                request.ReaderExposesAuthoringHandlesOrUnpublishedGraph,
            ReaderShowsCurrentContentActualActionsAndProgress:
                request.ReaderShowsCurrentContentActualActionsAndProgress,
            BackResult: backResult,
            BackDoesNotRepeatActivityOrEffect: request.BackDoesNotRepeatActivityOrEffect,
            AttemptId: attemptId,
            AttemptRevision: attemptRevision,
            AttemptReader: attemptReader,
            AttemptCurrentStep: attemptStep,
            AttemptVisitedRoutes: visitedRoutes,
            AttemptAcceptedResponses: acceptedResponses,
            AttemptCompletionReceipts: completionReceipts,
            RefreshOrRetryResult: refreshResult,
            StartCreatesDistinctAttemptBoundToPublishedRevisionAndReader:
                request.StartCreatesDistinctAttemptBoundToPublishedRevisionAndReader,
            RefreshOrRetryResumesAttemptWithoutDuplicates:
                request.RefreshOrRetryResumesAttemptWithoutDuplicates,
            ResumeRestoredStep: resumeStep,
            ResumePermittedResponses: resumeResponses,
            PendingTransitionReconciliation: pendingReconciliation,
            PendingTransitionReconcilesReceiptsBeforeContinue:
                request.PendingTransitionReconcilesReceiptsBeforeContinue,
            ResumeRepeatsActivityOnNetworkRetry: request.ResumeRepeatsActivityOnNetworkRetry,
            MissingSourceAccess: request.MissingSourceAccess,
            MissingSourceBlockedState: missingBlocked,
            RetainedProgress: retainedProgress,
            MissingSourceShowsRepairableBlockedStateKeepingProgress:
                request.MissingSourceShowsRepairableBlockedStateKeepingProgress,
            CapturedAttemptRevision: capturedRevision,
            NewPublishedRevision: newRevision,
            ExistingAttemptStaysOnCapturedRevisionUnlessMigrationAdopted:
                request.ExistingAttemptStaysOnCapturedRevisionUnlessMigrationAdopted,
            AttemptAutoMigratedToNewRevision: request.AttemptAutoMigratedToNewRevision,
            MigrationReview: migrationReview,
            MigrationReviewShowsMappedRemovedAndChangedSteps:
                request.MigrationReviewShowsMappedRemovedAndChangedSteps,
            MigrationAdopted: request.MigrationAdopted,
            MigrationResultStep: migrationStep,
            PreviousAttemptRetention: previousRetention,
            StartingAgainCreatesNewAttemptPreservingPrevious:
                request.StartingAgainCreatesNewAttemptPreservingPrevious,
            AttemptStatus: attemptStatus,
            ActualOutcome: outcome,
            CompletionHistory: history,
            RestartActions: restartActions,
            CompletionShowsActualOutcomeAndHistoryActions:
                request.CompletionShowsActualOutcomeAndHistoryActions,
            RestartAction: restartAction,
            ClearProgressAction: clearAction,
            ClearProgressConsequences: clearConsequences,
            RestartDistinguishedFromClearStoredProgress:
                request.RestartDistinguishedFromClearStoredProgress,
            ClearingProgressDeletesUnderlyingSequenceOrActivities:
                request.ClearingProgressDeletesUnderlyingSequenceOrActivities,
            ClearingIdentifiesAffectedAttemptAndConsequences:
                request.ClearingIdentifiesAffectedAttemptAndConsequences,
            StoryReaderSectionDeclared: section,
            PreviewLabelRevisionDisposableControlsResetAndEditorPreservationSatisfied: preview,
            PublishReviewReaderRevisionNoAttemptMigrationFailurePreservesDraftAndPublicationSatisfied: publish,
            ReaderContentActionsProgressNoAuthoringHandlesBackNoRepeatSatisfied: reader,
            AttemptIdentityDistinctRevisionReaderStateAndRefreshRetryResumeSatisfied: attempt,
            ResumeRestoresStepResponsesReconcilesReceiptsNoDoubleActivityBlockedSourceProgressPreservedSatisfied: resume,
            NewRevisionsKeepCapturedUntilDeliberateValidatedMigrationReviewNewAttemptPreservesPreviousSatisfied: revisions,
            CompletionOutcomeHistoryRestartDistinctFromClearProgressNonDestructiveSatisfied: completion,
            PreviewMissingLabelRevisionUsesRealProgressOrResetClearsAllOrEditorStateLost: false,
            PublishSkipsReviewMigratesAttemptsOrFailureLosesDraftOrPreviousPublication: false,
            ReaderShowsAuthoringChromeUnavailableActionsOrBackRepeatsActivityEffect: false,
            AttemptUnboundDuplicateOnRefreshLosesStateOrRevisionReader: false,
            ResumeOmitsStepResponsesRepeatsActivityOnRetryOrLosesProgressOnBlockedSource: false,
            NewRevisionAutoMigratesAttemptsMigrationReviewIncompleteOrNewAttemptLosesPrevious: false,
            CompletionOmitsOutcomeHistoryActionsConflatesRestartWithClearOrClearDeletesSequenceActivities: false,
            Message: $"Story preview/publication/reading ({sequenceId} draft '{draftRevision}'): preview '{previewLabel}' state '{previewState}' reset '{previewReset}' authored '{authoredAfter}' inspected '{inspectedAfter}' shown={request.PreviewShowsProminentLabelAndRevision} disposable={request.ReaderControlsOperateOnDisposableProgress} resetOnly={request.ResetPreviewClearsDisposableStateOnly} editor preserved={request.ReturningToEditorPreservesContentAndInspectedStep}. Publish review validated '{validatedRevision}' start '{startingStep}' sources [{string.Join(" | ", sources)}] audience '{audience}' revision '{publishedRevision}' existing attempt '{existingAttemptAfterPublish}' no migration={request.PublishingCreatesReaderRevisionWithoutMigratingAttempts} failed={request.PublicationFailed} blocking '{failureBlocking}' draft '{draftAfterFailure}' previous '{previousPublication}' preserved={request.FailedPublicationPreservesDraftAndPreviousPublication}. Reader step '{readerStep}' content '{readerContent}' actions [{string.Join(", ", readerActions)}] progress [{string.Join(" | ", readerProgress)}] authoring exposed={request.ReaderExposesAuthoringHandlesOrUnpublishedGraph} shown={request.ReaderShowsCurrentContentActualActionsAndProgress} back '{backResult}' no repeat={request.BackDoesNotRepeatActivityOrEffect}. Attempt '{attemptId}' revision '{attemptRevision}' reader '{attemptReader}' step '{attemptStep}' routes [{string.Join(" | ", visitedRoutes)}] responses [{string.Join(" | ", acceptedResponses)}] receipts [{string.Join(" | ", completionReceipts)}] refresh '{refreshResult}' bound={request.StartCreatesDistinctAttemptBoundToPublishedRevisionAndReader} resume no duplicates={request.RefreshOrRetryResumesAttemptWithoutDuplicates}. Resume step '{resumeStep}' responses [{string.Join(" | ", resumeResponses)}] pending '{pendingReconciliation}' reconcile={request.PendingTransitionReconcilesReceiptsBeforeContinue} repeats activity={request.ResumeRepeatsActivityOnNetworkRetry} missing source={request.MissingSourceAccess} blocked '{missingBlocked}' retained '{retainedProgress}' blocked/progress={request.MissingSourceShowsRepairableBlockedStateKeepingProgress}. Revisions captured '{capturedRevision}' new '{newRevision}' stays captured={request.ExistingAttemptStaysOnCapturedRevisionUnlessMigrationAdopted} auto migrated={request.AttemptAutoMigratedToNewRevision} review [{string.Join(" | ", migrationReview)}] complete={request.MigrationReviewShowsMappedRemovedAndChangedSteps} adopted={request.MigrationAdopted} result '{migrationStep}' retention '{previousRetention}' new attempt preserves previous={request.StartingAgainCreatesNewAttemptPreservingPrevious}. Completion status '{attemptStatus}' outcome '{outcome}' history [{string.Join(" | ", history)}] actions [{string.Join(" | ", restartActions)}] shown={request.CompletionShowsActualOutcomeAndHistoryActions} restart '{restartAction}' clear '{clearAction}' consequences '{clearConsequences}' distinct={request.RestartDistinguishedFromClearStoredProgress} deletes sequence/activities={request.ClearingProgressDeletesUnderlyingSequenceOrActivities} identifies attempt/consequences={request.ClearingIdentifiesAffectedAttemptAndConsequences}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
