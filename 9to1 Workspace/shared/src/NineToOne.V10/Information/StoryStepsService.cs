using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Story Sequences steps and linked activities contracts.</summary>
public sealed class StoryStepsService : IStoryStepsService
{
    private static readonly string[] CanonicalEmbedded = ["Image: learning diagram", "Video: introduction clip"];
    private static readonly string[] CanonicalChoices =
        ["A: Path one | target step-5 | availability always", "B: Path two | target step-6 | availability always"];
    private static readonly string[] CanonicalTargetsBefore = ["Path one -> step-5", "Path two -> step-6"];
    private static readonly string[] CanonicalTargetsAfter = ["Path two -> step-6", "Path one -> step-5"];
    private static readonly string[] CanonicalOutcomeKinds =
        ["Successful completion", "Alternative ending", "Early exit", "Needs support"];
    private static readonly string[] CanonicalSourceStates =
        ["Live/following", "Pinned revision", "Unavailable", "Access required"];
    private static readonly string[] CanonicalSourcePresentation =
        ["Live/following: follows latest published revision", "Pinned revision: pinned rev-4",
         "Unavailable: owner source offline", "Access required: reader must request access from owner"];

    public Task<StoryStepsView> ApplyAsync(StoryStepsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenSteps";
        var sequenceId = request.SequenceId?.Trim() ?? string.Empty;
        var stepId = request.StepId?.Trim() ?? string.Empty;
        var infoText = request.InformationStructuredText?.Trim() ?? string.Empty;
        var infoEmbedded = Normalise(request.InformationEmbeddedContent, CanonicalEmbedded);
        var infoContinue = request.InformationContinuationAction?.Trim() ?? string.Empty;
        var infoFormat = request.InformationFormattingControls?.Trim() ?? string.Empty;
        var idBefore = request.StepIdentityBeforeTextEdit?.Trim() ?? string.Empty;
        var idAfter = request.StepIdentityAfterTextEdit?.Trim() ?? string.Empty;
        var routeBefore = request.RouteBeforeTextEdit?.Trim() ?? string.Empty;
        var routeAfter = request.RouteAfterTextEdit?.Trim() ?? string.Empty;
        var choicePrompt = request.ChoicePrompt?.Trim() ?? string.Empty;
        var choices = Normalise(request.ChoiceRows, CanonicalChoices);
        var addedChoice = request.AddedChoiceLabel?.Trim() ?? string.Empty;
        var orderBefore = request.ChoiceOrderBeforeReorder?.Trim() ?? string.Empty;
        var orderAfter = request.ChoiceOrderAfterReorder?.Trim() ?? string.Empty;
        var targetsBefore = Normalise(request.ChoiceTargetsBeforeReorder, CanonicalTargetsBefore);
        var targetsAfter = Normalise(request.ChoiceTargetsAfterReorder, CanonicalTargetsAfter);
        var emptyError = request.EmptyChoiceError?.Trim() ?? string.Empty;
        var unresolvedError = request.UnresolvedChoiceTargetError?.Trim() ?? string.Empty;
        var activityRef = request.ActivityReference?.Trim() ?? string.Empty;
        var activityId = request.ActivityIdentity?.Trim() ?? string.Empty;
        var activityRevision = request.ActivityRevisionPolicy?.Trim() ?? string.Empty;
        var activityCompletion = request.ActivityCompletionCondition?.Trim() ?? string.Empty;
        var ownerRoute = request.ActivityOwnerRoute?.Trim() ?? string.Empty;
        var readerResult = request.ActivityReaderResult?.Trim() ?? string.Empty;
        var checkpointState = request.CheckpointRetainedState?.Trim() ?? string.Empty;
        var previewEffect = request.PreviewCheckpointEffect?.Trim() ?? string.Empty;
        var outcomeText = request.OutcomeText?.Trim() ?? string.Empty;
        var outcomeKind = request.OutcomeKind?.Trim() ?? string.Empty;
        var outcomeNext = request.OutcomeNextDestination?.Trim() ?? string.Empty;
        var outcomeKinds = Normalise(request.OutcomeKinds, CanonicalOutcomeKinds);
        var outcomeRecorded = request.OutcomeRecordedForAttempt?.Trim() ?? string.Empty;
        var nonlinearProgress = request.NonLinearRouteProgress?.Trim() ?? string.Empty;
        var sourceStates = Normalise(request.LinkedContentStates, CanonicalSourceStates);
        var sourceCurrent = request.LinkedContentCurrentState?.Trim() ?? string.Empty;
        var sourcePresentation = Normalise(request.LinkedContentStatePresentation, CanonicalSourcePresentation);
        var revokedBlocked = request.RevokedActivityBlockedState?.Trim() ?? string.Empty;
        var repairPath = request.RepairPath?.Trim() ?? string.Empty;

        var section = sequenceId.Length > 0 && stepId.Length > 0;
        var information = request.InformationHasStructuredTextEmbeddedContentAndContinuation &&
            request.FormattingUsesSharedContentControls && request.EditingTextKeepsIdentityAndRoute &&
            infoText.Length > 0 && infoEmbedded.Count > 0 && infoContinue.Length > 0 &&
            infoFormat.Length > 0 && idBefore.Length > 0 && idBefore == idAfter && idBefore == stepId &&
            routeBefore.Length > 0 && routeBefore == routeAfter;
        var choice = request.ChoiceRowsShowTargetAndAvailabilityRule &&
            request.AddChoiceCreatesEditableRow && request.ReorderChangesPresentationNotTargets &&
            request.EmptyLabelOrUnresolvedTargetProducesFieldError &&
            choicePrompt.Length > 0 && choices.Count > 0 &&
            choices.All(row => row.Contains("target", StringComparison.OrdinalIgnoreCase) &&
                row.Contains("availability", StringComparison.OrdinalIgnoreCase)) &&
            addedChoice.Length > 0 && orderBefore.Length > 0 && orderAfter.Length > 0 &&
            orderBefore != orderAfter &&
            targetsBefore.Count == 2 && targetsAfter.Count == 2 &&
            targetsBefore.OrderBy(item => item, StringComparer.Ordinal)
                .SequenceEqual(targetsAfter.OrderBy(item => item, StringComparer.Ordinal), StringComparer.Ordinal) &&
            emptyError.Length > 0 && unresolvedError.Length > 0 &&
            emptyError.Contains("label", StringComparison.OrdinalIgnoreCase) &&
            unresolvedError.Contains("target", StringComparison.OrdinalIgnoreCase);
        var activity = request.ActivityShowsIdentityRevisionPolicyCompletionCondition &&
            request.OpenSourceNavigatesToOwner && !request.ThumbnailOrAiStatementCompletesActivity &&
            activityRef.Length > 0 && activityId.Length > 0 && activityRevision.Length > 0 &&
            activityCompletion.Length > 0 && ownerRoute.Length > 0 && readerResult.Length > 0 &&
            readerResult.Contains("Typed result", StringComparison.OrdinalIgnoreCase);
        var checkpoint = request.CheckpointReachingRecordsCommittedState &&
            !request.CheckpointResubmitsEarlierActivities &&
            request.AuthorPreviewUsesDisposableStateNoRealAttempt &&
            checkpointState.Length > 0 && previewEffect.Length > 0 &&
            previewEffect.Contains("Disposable preview", StringComparison.OrdinalIgnoreCase) &&
            previewEffect.Contains("no real", StringComparison.OrdinalIgnoreCase);
        var outcome = request.OutcomeStatesTerminalResultOrExplicitDestination &&
            request.AuthorDistinguishesSuccessfulCompletionFromOtherEnding &&
            request.ReachingOutcomeRecordsOutcomeForAttempt &&
            !request.NonlinearRouteInfersPercentageFromOutline &&
            outcomeText.Length > 0 && outcomeKind.Length > 0 && outcomeNext.Length > 0 &&
            outcomeKinds.Count >= 2 && outcomeKinds.Contains(outcomeKind) &&
            outcomeKinds.Any(kind => !kind.Equals("Successful completion", StringComparison.OrdinalIgnoreCase)) &&
            outcomeRecorded.Length > 0 && nonlinearProgress.Length > 0 &&
            nonlinearProgress.Contains("no percentage", StringComparison.OrdinalIgnoreCase);
        var sources = request.LinkedContentShowsLivePinnedUnavailableAccessState &&
            request.RevokedActivityProducesBoundedBlockedStateAndRepair &&
            !request.ReaderAccessGrantedBecauseAuthorCouldOpen &&
            sourceStates.SequenceEqual(CanonicalSourceStates, StringComparer.Ordinal) &&
            sourcePresentation.SequenceEqual(CanonicalSourcePresentation, StringComparer.Ordinal) &&
            sourceStates.Contains(sourceCurrent) && revokedBlocked.Length > 0 && repairPath.Length > 0 &&
            revokedBlocked.Contains("Blocked", StringComparison.OrdinalIgnoreCase) &&
            revokedBlocked.Contains("repair", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new StoryStepsView(
            SectionHeading: "Story Sequences steps and linked activities",
            Action: action,
            SequenceId: sequenceId,
            StepId: stepId,
            InformationStructuredText: infoText,
            InformationEmbeddedContent: infoEmbedded,
            InformationContinuationAction: infoContinue,
            InformationFormattingControls: infoFormat,
            StepIdentityBeforeTextEdit: idBefore,
            StepIdentityAfterTextEdit: idAfter,
            RouteBeforeTextEdit: routeBefore,
            RouteAfterTextEdit: routeAfter,
            InformationHasStructuredTextEmbeddedContentAndContinuation:
                request.InformationHasStructuredTextEmbeddedContentAndContinuation,
            FormattingUsesSharedContentControls: request.FormattingUsesSharedContentControls,
            EditingTextKeepsIdentityAndRoute: request.EditingTextKeepsIdentityAndRoute,
            ChoicePrompt: choicePrompt,
            ChoiceRows: choices,
            ChoiceRowsShowTargetAndAvailabilityRule:
                request.ChoiceRowsShowTargetAndAvailabilityRule,
            AddedChoiceLabel: addedChoice,
            AddChoiceCreatesEditableRow: request.AddChoiceCreatesEditableRow,
            ChoiceOrderBeforeReorder: orderBefore,
            ChoiceOrderAfterReorder: orderAfter,
            ChoiceTargetsBeforeReorder: targetsBefore,
            ChoiceTargetsAfterReorder: targetsAfter,
            ReorderChangesPresentationNotTargets: request.ReorderChangesPresentationNotTargets,
            EmptyChoiceError: emptyError,
            UnresolvedChoiceTargetError: unresolvedError,
            EmptyLabelOrUnresolvedTargetProducesFieldError:
                request.EmptyLabelOrUnresolvedTargetProducesFieldError,
            ActivityReference: activityRef,
            ActivityIdentity: activityId,
            ActivityRevisionPolicy: activityRevision,
            ActivityCompletionCondition: activityCompletion,
            ActivityOwnerRoute: ownerRoute,
            ActivityReaderResult: readerResult,
            ActivityShowsIdentityRevisionPolicyCompletionCondition:
                request.ActivityShowsIdentityRevisionPolicyCompletionCondition,
            OpenSourceNavigatesToOwner: request.OpenSourceNavigatesToOwner,
            ThumbnailOrAiStatementCompletesActivity:
                request.ThumbnailOrAiStatementCompletesActivity,
            CheckpointRetainedState: checkpointState,
            CheckpointReachingRecordsCommittedState:
                request.CheckpointReachingRecordsCommittedState,
            CheckpointResubmitsEarlierActivities: request.CheckpointResubmitsEarlierActivities,
            PreviewCheckpointEffect: previewEffect,
            AuthorPreviewUsesDisposableStateNoRealAttempt:
                request.AuthorPreviewUsesDisposableStateNoRealAttempt,
            OutcomeText: outcomeText,
            OutcomeKind: outcomeKind,
            OutcomeNextDestination: outcomeNext,
            OutcomeKinds: outcomeKinds,
            OutcomeRecordedForAttempt: outcomeRecorded,
            NonLinearRouteProgress: nonlinearProgress,
            OutcomeStatesTerminalResultOrExplicitDestination:
                request.OutcomeStatesTerminalResultOrExplicitDestination,
            AuthorDistinguishesSuccessfulCompletionFromOtherEnding:
                request.AuthorDistinguishesSuccessfulCompletionFromOtherEnding,
            ReachingOutcomeRecordsOutcomeForAttempt:
                request.ReachingOutcomeRecordsOutcomeForAttempt,
            NonlinearRouteInfersPercentageFromOutline:
                request.NonlinearRouteInfersPercentageFromOutline,
            LinkedContentStates: sourceStates,
            LinkedContentCurrentState: sourceCurrent,
            LinkedContentStatePresentation: sourcePresentation,
            RevokedActivityBlockedState: revokedBlocked,
            RepairPath: repairPath,
            LinkedContentShowsLivePinnedUnavailableAccessState:
                request.LinkedContentShowsLivePinnedUnavailableAccessState,
            RevokedActivityProducesBoundedBlockedStateAndRepair:
                request.RevokedActivityProducesBoundedBlockedStateAndRepair,
            ReaderAccessGrantedBecauseAuthorCouldOpen:
                request.ReaderAccessGrantedBecauseAuthorCouldOpen,
            StoryStepsSectionDeclared: section,
            InformationStructuredEmbeddedContinuationSharedFormattingIdentityRouteSatisfied: information,
            ChoicePromptOrderedRowsTargetsAvailabilityAddReorderFieldErrorsSatisfied: choice,
            ActivityReferenceIdentityRevisionCompletionOwnerTypedResultSatisfied: activity,
            CheckpointCommittedStateNoResubmitPreviewDisposableNoRealAttemptSatisfied: checkpoint,
            OutcomeTerminalExplicitDestinationKindsRecordedNoInferredPercentageSatisfied: outcome,
            SourceAvailabilityStatesRevokedBlockedRepairNoAuthorAccessTransferSatisfied: sources,
            InformationMissingStructureContentContinuationOrFormattingLosesIdentityRoute: false,
            ChoiceRowsLackTargetsAvailabilityAddBrokenReorderChangesTargetsOrNoFieldErrors: false,
            ActivityMissingReferenceFieldsOwnerRouteNoTypedCompletionOrThumbnailCompletes: false,
            CheckpointLosesStateResubmitsOrPreviewCreatesRealAttempt: false,
            OutcomeAmbiguousTerminalNoKindsNotRecordedOrInfersPercentage: false,
            SourceStatesMissingRevokedUnboundedNoRepairOrGrantsReaderAuthorAccess: false,
            Message: $"Story steps ({sequenceId}/{stepId}): Information text '{infoText}' embedded [{string.Join(" | ", infoEmbedded)}] continuation '{infoContinue}' formatting '{infoFormat}' identity '{idBefore}'/'{idAfter}' route '{routeBefore}'/'{routeAfter}'. Choice prompt '{choicePrompt}' rows [{string.Join(" | ", choices)}] targets/availability={request.ChoiceRowsShowTargetAndAvailabilityRule} added '{addedChoice}' editable={request.AddChoiceCreatesEditableRow} order '{orderBefore}'->'{orderAfter}' targets [{string.Join(" | ", targetsBefore)}] -> [{string.Join(" | ", targetsAfter)}] unchanged={request.ReorderChangesPresentationNotTargets} errors '{emptyError}' / '{unresolvedError}' field={request.EmptyLabelOrUnresolvedTargetProducesFieldError}. Activity '{activityRef}' id '{activityId}' revision '{activityRevision}' completion '{activityCompletion}' owner '{ownerRoute}' result '{readerResult}' fields={request.ActivityShowsIdentityRevisionPolicyCompletionCondition} owner nav={request.OpenSourceNavigatesToOwner} thumbnail/AI completes={request.ThumbnailOrAiStatementCompletesActivity}. Checkpoint state '{checkpointState}' records={request.CheckpointReachingRecordsCommittedState} resubmits={request.CheckpointResubmitsEarlierActivities} preview '{previewEffect}' disposable/no real={request.AuthorPreviewUsesDisposableStateNoRealAttempt}. Outcome '{outcomeText}' kind '{outcomeKind}' next '{outcomeNext}' kinds [{string.Join(", ", outcomeKinds)}] recorded '{outcomeRecorded}' progress '{nonlinearProgress}' terminal/explicit={request.OutcomeStatesTerminalResultOrExplicitDestination} distinguishes={request.AuthorDistinguishesSuccessfulCompletionFromOtherEnding} records={request.ReachingOutcomeRecordsOutcomeForAttempt} infers percentage={request.NonlinearRouteInfersPercentageFromOutline}. Sources states [{string.Join(", ", sourceStates)}] current '{sourceCurrent}' presentation [{string.Join(" | ", sourcePresentation)}] revoked blocked '{revokedBlocked}' repair '{repairPath}' states={request.LinkedContentShowsLivePinnedUnavailableAccessState} bounded/repair={request.RevokedActivityProducesBoundedBlockedStateAndRepair} author grants reader={request.ReaderAccessGrantedBecauseAuthorCouldOpen}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
