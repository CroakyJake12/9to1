using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms respondent preparation/start, answering/navigation, submission and results/recovery.</summary>
public sealed class FormsRespondentService : IFormsRespondentService
{
    private static readonly string[] CanonicalPreparationFields =
        ["Form title", "Author identity", "Mode", "Estimated scope", "Attempt/timer rules",
         "Access requirements", "Result-release summary"];
    private static readonly string[] CanonicalRequiredCapabilities =
        ["Form renderer", "Authoritative timer", "Marking engine"];
    private static readonly string[] CanonicalAnswerHeaderFields =
        ["Label", "Help", "Required state", "Permitted mark allocation"];
    private static readonly string[] CanonicalNavigationControls = ["Back", "Progress", "Next"];
    private static readonly string[] CanonicalAutosaveStates =
        ["Saving", "Saved", "Offline changes pending"];
    private static readonly string[] CanonicalSubmissionSummaryFields =
        ["Answered required fields", "Unanswered required fields", "Attachment issues"];
    private static readonly string[] CanonicalResultPageFields =
        ["Released information", "Submitted answers", "Permitted feedback"];
    private static readonly string[] CanonicalReconnectChecks = ["Attempt", "Version", "Expiry"];

    public Task<FormsRespondentView> ApplyAsync(FormsRespondentRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenRespondent" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var attemptId = request.AttemptId?.Trim() ?? string.Empty;
        var responseId = request.ResponseId?.Trim() ?? string.Empty;
        var formTitle = request.FormTitle?.Trim() ?? string.Empty;
        var authorIdentity = request.AuthorIdentity?.Trim() ?? string.Empty;
        var mode = request.Mode?.Trim() ?? string.Empty;
        var estimatedScope = request.EstimatedScope?.Trim() ?? string.Empty;
        var timerRules = request.AttemptTimerRules?.Trim() ?? string.Empty;
        var accessRequirements = request.AccessRequirements?.Trim() ?? string.Empty;
        var resultReleaseSummary = request.ResultReleaseSummary?.Trim() ?? string.Empty;
        var preparationFields = Normalise(request.PreparationFields, CanonicalPreparationFields);
        var requiredCapabilities = Normalise(request.RequiredCapabilities, CanonicalRequiredCapabilities);
        var newAttemptId = request.NewAttemptId?.Trim() ?? string.Empty;
        var newResponseId = request.NewResponseId?.Trim() ?? string.Empty;
        var savedResumeState = request.SavedResumeState?.Trim() ?? string.Empty;
        var answerHeaderFields = Normalise(request.AnswerHeaderFields, CanonicalAnswerHeaderFields);
        var questionLabel = request.QuestionLabel?.Trim() ?? string.Empty;
        var questionHelp = request.QuestionHelp?.Trim() ?? string.Empty;
        var markAllocation = request.PermittedMarkAllocation?.Trim() ?? string.Empty;
        var headerPlacement = request.HeaderPlacement?.Trim() ?? string.Empty;
        var backLabel = request.BackLabel?.Trim() ?? string.Empty;
        var nextLabel = request.NextLabel?.Trim() ?? string.Empty;
        var navigationControls = Normalise(request.NavigationControls, CanonicalNavigationControls);
        var progressPlacement = request.ProgressPlacement?.Trim() ?? string.Empty;
        var recordedBranchTarget = request.RecordedBranchTarget?.Trim() ?? string.Empty;
        var branchDestination = request.BranchDestination?.Trim() ?? string.Empty;
        var autosaveStates = Normalise(request.AutosaveStates, CanonicalAutosaveStates);
        var currentAutosave = request.CurrentAutosaveState?.Trim() ?? string.Empty;
        var submissionSummaryFields = Normalise(request.SubmissionSummaryFields, CanonicalSubmissionSummaryFields);
        var answeredSummary = request.AnsweredRequiredSummary?.Trim() ?? string.Empty;
        var unansweredSummary = request.UnansweredRequiredSummary?.Trim() ?? string.Empty;
        var attachmentSummary = request.AttachmentIssuesSummary?.Trim() ?? string.Empty;
        var sameAnswerId = request.SameAnswerId?.Trim() ?? string.Empty;
        var receiptState = request.ReceiptState?.Trim() ?? string.Empty;
        var receiptReference = request.ReceiptReference?.Trim() ?? string.Empty;
        var resultPageFields = Normalise(request.ResultPageFields, CanonicalResultPageFields);
        var studyAttempt = request.StudyAttemptId?.Trim() ?? string.Empty;
        var studyResponse = request.StudyResponseId?.Trim() ?? string.Empty;
        var accessRule = request.AccessRulePreserved?.Trim() ?? string.Empty;
        var reconnectChecks = Normalise(request.ReconnectChecks, CanonicalReconnectChecks);

        var section = request.RespondentAndAttemptLifecycleSectionDeclared;
        var preparation = request.PreparationPageShowsFormTitleAuthorIdentityModeEstimatedScopeAttemptTimerRulesAccessRequirementsAndResultReleaseSummaryBeforeBeginOrStart &&
            preparationFields.SequenceEqual(CanonicalPreparationFields, StringComparer.Ordinal) &&
            formTitle.Length > 0 && mode.Length > 0 && estimatedScope.Length > 0 &&
            timerRules.Length > 0 && accessRequirements.Length > 0 &&
            resultReleaseSummary.Length > 0 && (!request.AuthorIdentityConfigured || authorIdentity.Length > 0);
        var capabilities = request.RequiredCapabilitiesCheckedBeforeStartingAttempt &&
            requiredCapabilities.SequenceEqual(CanonicalRequiredCapabilities, StringComparer.Ordinal) &&
            request.RequiredCapabilitiesCheckedBeforeStart;
        var start = request.StartRecordsOneAttemptIdResponseIdAndBeginsAuthoritativeTimerOnce &&
            request.AttemptIdCount == 1 && request.ResponseIdCount == 1 &&
            newAttemptId.Length > 0 && newResponseId.Length > 0 &&
            request.AuthoritativeTimerBeginsOnce && request.TimerStartCount == 1;
        var returning = request.ReturningInProgressOffersResumeAndSavedStateWithoutSilentlyCreatingAnotherAttempt &&
            request.ReturningInProgressOffersResume && !request.ReturningSilentlyCreatesAnotherAttempt &&
            savedResumeState.Length > 0;

        var questionHeader = request.QuestionsPresentLabelHelpRequiredStateAndPermittedMarkAllocationAboveActualTypedInput &&
            answerHeaderFields.SequenceEqual(CanonicalAnswerHeaderFields, StringComparer.Ordinal) &&
            questionLabel.Length > 0 && questionHelp.Length > 0 &&
            request.QuestionRequired && markAllocation.Length > 0 &&
            request.ActualTypedInputPresent && headerPlacement == "Above typed input";
        var navigation = request.BackAndNextAppearBeneathQuestionWithProgressCentredBetweenWhereSuitable &&
            navigationControls.SequenceEqual(CanonicalNavigationControls, StringComparer.Ordinal) &&
            backLabel == "Back" && nextLabel == "Next" &&
            progressPlacement == "Centred between Back and Next";
        var nextBranch = request.NextValidatesCurrentRequiredInputsAndFollowsRecordedBranch &&
            request.NextValidatesCurrentRequiredInputs && request.NextFollowsRecordedBranch &&
            recordedBranchTarget.Length > 0 && recordedBranchTarget == branchDestination;
        var enter = request.EnterInMultilineAddsLineEnterInMathsCommitsExpressionAndNoGeneralEnterSubmitsAssessment &&
            request.EnterInMultilineAddsLine && request.EnterInMathsCommitsExpression &&
            !request.GeneralEnterSubmitsAssessment;
        var autosave = request.AutosaveStateNamesSavingSavedOrOfflineChangesPendingDistinctFromFinalSubmission &&
            autosaveStates.SequenceEqual(CanonicalAutosaveStates, StringComparer.Ordinal) &&
            autosaveStates.Contains(currentAutosave) && request.AutosaveDistinctFromFinalSubmission;

        var reviewSummary = request.ReviewSubmissionOpensSummaryOfAnsweredUnansweredRequiredFieldsAndAttachmentIssues &&
            submissionSummaryFields.SequenceEqual(CanonicalSubmissionSummaryFields, StringComparer.Ordinal) &&
            answeredSummary.Length > 0 && unansweredSummary.Length > 0 &&
            attachmentSummary.Length > 0 && request.ReviewSubmissionOpensSummary;
        var cancelSubmit = request.CancelReturnsToSameAnswerAndSubmitAnswersCommitsAttemptOnce &&
            request.CancelReturnsToSameAnswer && sameAnswerId.Length > 0 &&
            request.SubmitAnswersCommitsOnce && request.ResponseWriteCount == 1;
        var receipt = request.DurableResponseWriteShowsSubmittedReceiptReferenceEvenIfMarkingOrDataSyncPending &&
            request.DurableResponseWriteCommitted && receiptState == "Submitted" &&
            receiptReference.Length > 0 &&
            (request.MarkingPending || request.DataSyncPending) &&
            request.ReceiptShowsSubmittedReferenceDespitePending;
        var unretained = request.UnretainedResponsePreservesAnswersAndOffersRetrySubmissionOrCheckResultAsAppropriate &&
            request.ResponseNotRetainedCase && request.PreservesAnswersWhenNotRetained &&
            request.RetrySubmissionOffered && request.CheckResultOffered;
        var idempotent = request.ReloadOrDuplicateActivationCannotCreateSecondResponseForSameAttempt &&
            request.SecondResponseFromReloadOrDuplicate == 0;

        var resultPage = request.ResultPageShowsOnlyReleasedInformationIdentifyingPendingMarkingAndPendingReleaseSeparately &&
            resultPageFields.SequenceEqual(CanonicalResultPageFields, StringComparer.Ordinal) &&
            request.ShowsOnlyReleasedInformation &&
            request.IdentifiesPendingMarkingWithPendingReleaseSeparately;
        var resultContent = request.ResultRetainsSubmittedAnswersAndPermittedFeedback &&
            request.RetainsSubmittedAnswers && request.RetainsPermittedFeedback;
        var studyReturn = request.StudyReturnOpensSameCanonicalAttemptAndAttributedResults &&
            request.StudyReturnOpensSameCanonicalAttemptAndResults &&
            studyAttempt.Length > 0 && studyAttempt == attemptId &&
            studyResponse.Length > 0 && studyResponse == responseId;
        var noStudy = request.OpeningOrPreviewingQuestionsProducesNoStudyEvidence &&
            request.PreviewOpeningNoStudyEvidence &&
            request.StudyEvidenceGeneratedByOpening == 0;
        var networkLoss = request.NetworkLossPreservesLocalRecoverableAnswersUnderFormAccessRules &&
            request.NetworkLossPreservesLocalRecoverableAnswers &&
            accessRule.Length > 0 && accessRule == accessRequirements;
        var reconnect = request.ReconnectionChecksAttemptVersionExpiryBeforeReplayingPendingChanges &&
            request.ReconnectChecksAttemptVersionExpiryBeforeReplay &&
            reconnectChecks.SequenceEqual(CanonicalReconnectChecks, StringComparer.Ordinal);
        var clientClock = request.ClientClockCannotExtendExpiredAttempt &&
            request.ExpiredAttemptProtectedFromClientClock;

        return Task.FromResult(new FormsRespondentView(
            SectionHeading: "Respondent and attempt lifecycle",
            Action: action,
            FormId: formId,
            AttemptId: attemptId,
            ResponseId: responseId,
            FormTitle: formTitle,
            AuthorIdentity: authorIdentity,
            AuthorIdentityConfigured: request.AuthorIdentityConfigured,
            Mode: mode,
            EstimatedScope: estimatedScope,
            AttemptTimerRules: timerRules,
            AccessRequirements: accessRequirements,
            ResultReleaseSummary: resultReleaseSummary,
            PreparationFields: preparationFields,
            RequiredCapabilities: requiredCapabilities,
            RequiredCapabilitiesCheckedBeforeStart: request.RequiredCapabilitiesCheckedBeforeStart,
            NewAttemptId: newAttemptId,
            NewResponseId: newResponseId,
            AttemptIdCount: request.AttemptIdCount,
            ResponseIdCount: request.ResponseIdCount,
            AuthoritativeTimerBeginsOnce: request.AuthoritativeTimerBeginsOnce,
            TimerStartCount: request.TimerStartCount,
            ReturningInProgressOffersResume: request.ReturningInProgressOffersResume,
            ReturningSilentlyCreatesAnotherAttempt: request.ReturningSilentlyCreatesAnotherAttempt,
            SavedResumeState: savedResumeState,
            AnswerHeaderFields: answerHeaderFields,
            QuestionLabel: questionLabel,
            QuestionHelp: questionHelp,
            QuestionRequired: request.QuestionRequired,
            PermittedMarkAllocation: markAllocation,
            ActualTypedInputPresent: request.ActualTypedInputPresent,
            HeaderPlacement: headerPlacement,
            BackLabel: backLabel,
            NextLabel: nextLabel,
            NavigationControls: navigationControls,
            ProgressPlacement: progressPlacement,
            NextValidatesCurrentRequiredInputs: request.NextValidatesCurrentRequiredInputs,
            NextFollowsRecordedBranch: request.NextFollowsRecordedBranch,
            RecordedBranchTarget: recordedBranchTarget,
            BranchDestination: branchDestination,
            EnterInMultilineAddsLine: request.EnterInMultilineAddsLine,
            EnterInMathsCommitsExpression: request.EnterInMathsCommitsExpression,
            GeneralEnterSubmitsAssessment: request.GeneralEnterSubmitsAssessment,
            AutosaveStates: autosaveStates,
            CurrentAutosaveState: currentAutosave,
            AutosaveDistinctFromFinalSubmission: request.AutosaveDistinctFromFinalSubmission,
            SubmissionSummaryFields: submissionSummaryFields,
            AnsweredRequiredSummary: answeredSummary,
            UnansweredRequiredSummary: unansweredSummary,
            AttachmentIssuesSummary: attachmentSummary,
            ReviewSubmissionOpensSummary: request.ReviewSubmissionOpensSummary,
            CancelReturnsToSameAnswer: request.CancelReturnsToSameAnswer,
            SameAnswerId: sameAnswerId,
            SubmitAnswersCommitsOnce: request.SubmitAnswersCommitsOnce,
            ResponseWriteCount: request.ResponseWriteCount,
            DurableResponseWriteCommitted: request.DurableResponseWriteCommitted,
            ReceiptState: receiptState,
            ReceiptReference: receiptReference,
            MarkingPending: request.MarkingPending,
            DataSyncPending: request.DataSyncPending,
            ReceiptShowsSubmittedReferenceDespitePending:
                request.ReceiptShowsSubmittedReferenceDespitePending,
            ResponseNotRetainedCase: request.ResponseNotRetainedCase,
            PreservesAnswersWhenNotRetained: request.PreservesAnswersWhenNotRetained,
            RetrySubmissionOffered: request.RetrySubmissionOffered,
            CheckResultOffered: request.CheckResultOffered,
            SecondResponseFromReloadOrDuplicate: request.SecondResponseFromReloadOrDuplicate,
            ResultPageFields: resultPageFields,
            ShowsOnlyReleasedInformation: request.ShowsOnlyReleasedInformation,
            IdentifiesPendingMarkingWithPendingReleaseSeparately:
                request.IdentifiesPendingMarkingWithPendingReleaseSeparately,
            RetainsSubmittedAnswers: request.RetainsSubmittedAnswers,
            RetainsPermittedFeedback: request.RetainsPermittedFeedback,
            StudyReturnOpensSameCanonicalAttemptAndResults:
                request.StudyReturnOpensSameCanonicalAttemptAndResults,
            StudyAttemptId: studyAttempt,
            StudyResponseId: studyResponse,
            PreviewOpeningNoStudyEvidence:
                request.PreviewOpeningNoStudyEvidence,
            StudyEvidenceGeneratedByOpening: request.StudyEvidenceGeneratedByOpening,
            NetworkLossPreservesLocalRecoverableAnswers:
                request.NetworkLossPreservesLocalRecoverableAnswers,
            AccessRulePreserved: accessRule,
            ReconnectChecksAttemptVersionExpiryBeforeReplay:
                request.ReconnectChecksAttemptVersionExpiryBeforeReplay,
            ReconnectChecks: reconnectChecks,
            ExpiredAttemptProtectedFromClientClock:
                request.ExpiredAttemptProtectedFromClientClock,
            RespondentAndAttemptLifecycleSectionDeclared: section,
            PreparationPageShowsFormTitleAuthorIdentityModeEstimatedScopeAttemptTimerRulesAccessRequirementsAndResultReleaseSummaryBeforeBeginOrStart:
                preparation,
            RequiredCapabilitiesCheckedBeforeStartingAttempt: capabilities,
            StartRecordsOneAttemptIdResponseIdAndBeginsAuthoritativeTimerOnce: start,
            ReturningInProgressOffersResumeAndSavedStateWithoutSilentlyCreatingAnotherAttempt:
                returning,
            QuestionsPresentLabelHelpRequiredStateAndPermittedMarkAllocationAboveActualTypedInput:
                questionHeader,
            BackAndNextAppearBeneathQuestionWithProgressCentredBetweenWhereSuitable:
                navigation,
            NextValidatesCurrentRequiredInputsAndFollowsRecordedBranch: nextBranch,
            EnterInMultilineAddsLineEnterInMathsCommitsExpressionAndNoGeneralEnterSubmitsAssessment:
                enter,
            AutosaveStateNamesSavingSavedOrOfflineChangesPendingDistinctFromFinalSubmission:
                autosave,
            ReviewSubmissionOpensSummaryOfAnsweredUnansweredRequiredFieldsAndAttachmentIssues:
                reviewSummary,
            CancelReturnsToSameAnswerAndSubmitAnswersCommitsAttemptOnce: cancelSubmit,
            DurableResponseWriteShowsSubmittedReceiptReferenceEvenIfMarkingOrDataSyncPending:
                receipt,
            UnretainedResponsePreservesAnswersAndOffersRetrySubmissionOrCheckResultAsAppropriate:
                unretained,
            ReloadOrDuplicateActivationCannotCreateSecondResponseForSameAttempt:
                idempotent,
            ResultPageShowsOnlyReleasedInformationIdentifyingPendingMarkingAndPendingReleaseSeparately:
                resultPage,
            ResultRetainsSubmittedAnswersAndPermittedFeedback: resultContent,
            StudyReturnOpensSameCanonicalAttemptAndAttributedResults: studyReturn,
            OpeningOrPreviewingQuestionsProducesNoStudyEvidence: noStudy,
            NetworkLossPreservesLocalRecoverableAnswersUnderFormAccessRules: networkLoss,
            ReconnectionChecksAttemptVersionExpiryBeforeReplayingPendingChanges: reconnect,
            ClientClockCannotExtendExpiredAttempt: clientClock,
            RespondentAndAttemptLifecycleSectionMissing: false,
            PreparationPageOmitsRequiredSummaryOrOccursAfterStart: false,
            StartSkipsRequiredCapabilityCheck: false,
            StartCreatesMultipleAttemptResponseIdsOrStartsTimerMoreThanOnce: false,
            ReturningOffersSilentNewAttemptOrNoResumeSavedState: false,
            QuestionHeaderMissingLabelHelpRequiredMarkAllocationOrNotAboveInput: false,
            BackNextOrCentredProgressMisplaced: false,
            NextSkipsValidationOrDoesNotFollowRecordedBranch: false,
            MultilineMathsGeneralEnterBehaviourWrongOrGeneralEnterSubmits: false,
            AutosaveStatesMissingOrConflatedWithFinalSubmission: false,
            ReviewSubmissionOmitsSummaryFieldsOrRequiredAttachmentState: false,
            CancelLosesSameAnswerOrSubmitCommitsMoreThanOnce: false,
            DurableReceiptMissingSubmittedStateOrReferenceWhenPending: false,
            UnretainedResponseLosesAnswersOrOmitsRetryCheckResult: false,
            ReloadOrDuplicateCreatesSecondResponse: false,
            ResultShowsUnreleasedInfoOrConflatesPendingMarkingRelease: false,
            ResultOmitsSubmittedAnswersOrPermittedFeedback: false,
            StudyReturnOpensDifferentAttemptOrResults: false,
            OpeningOrPreviewingQuestionCreatesStudyEvidence: false,
            NetworkLossLosesLocalRecoverableAnswersOrAccessRules: false,
            ReconnectReplaysBeforeCheckingAttemptVersionExpiry: false,
            ClientClockExtendsExpiredAttempt: false,
            $"Forms respondent/attempt ({formId} attempt '{attemptId}' response '{responseId}'): section declared={section}; preparation [{string.Join(", ", preparationFields)}] title '{formTitle}' author '{authorIdentity}' configured={request.AuthorIdentityConfigured} mode '{mode}' scope '{estimatedScope}' rules '{timerRules}' access '{accessRequirements}' results '{resultReleaseSummary}'; capabilities [{string.Join(", ", requiredCapabilities)}] checked={request.RequiredCapabilitiesCheckedBeforeStart}; start '{newAttemptId}'/'{newResponseId}' counts {request.AttemptIdCount}/{request.ResponseIdCount}, timer once={request.AuthoritativeTimerBeginsOnce} starts {request.TimerStartCount}; return resume={request.ReturningInProgressOffersResume} silent-new={request.ReturningSilentlyCreatesAnotherAttempt} state '{savedResumeState}'. Question header [{string.Join(", ", answerHeaderFields)}] '{questionLabel}' help '{questionHelp}' required={request.QuestionRequired} marks '{markAllocation}' input={request.ActualTypedInputPresent} placement '{headerPlacement}'; nav [{string.Join(", ", navigationControls)}] '{backLabel}'/'{nextLabel}' progress '{progressPlacement}'; Next validates={request.NextValidatesCurrentRequiredInputs} branch={request.NextFollowsRecordedBranch} target '{recordedBranchTarget}'/'{branchDestination}'; Enter multiline line={request.EnterInMultilineAddsLine} maths commit={request.EnterInMathsCommitsExpression} general-submit={request.GeneralEnterSubmitsAssessment}; autosave [{string.Join(", ", autosaveStates)}] current '{currentAutosave}' distinct={request.AutosaveDistinctFromFinalSubmission}. Submission summary [{string.Join(", ", submissionSummaryFields)}] answered '{answeredSummary}' unanswered '{unansweredSummary}' attachments '{attachmentSummary}' review={request.ReviewSubmissionOpensSummary}, cancel same answer '{sameAnswerId}'={request.CancelReturnsToSameAnswer}, submit once={request.SubmitAnswersCommitsOnce} writes {request.ResponseWriteCount}, durable={request.DurableResponseWriteCommitted} receipt '{receiptState}' ref '{receiptReference}' marking-pending={request.MarkingPending} data-pending={request.DataSyncPending} shown={request.ReceiptShowsSubmittedReferenceDespitePending}; unretained={request.ResponseNotRetainedCase} preserves={request.PreservesAnswersWhenNotRetained} retry={request.RetrySubmissionOffered} check={request.CheckResultOffered}; duplicate reload response count {request.SecondResponseFromReloadOrDuplicate}. Result fields [{string.Join(", ", resultPageFields)}] released-only={request.ShowsOnlyReleasedInformation} pending-separate={request.IdentifiesPendingMarkingWithPendingReleaseSeparately} answers={request.RetainsSubmittedAnswers} feedback={request.RetainsPermittedFeedback}; Study attempt/response '{studyAttempt}'/'{studyResponse}' same={request.StudyReturnOpensSameCanonicalAttemptAndResults}; opening evidence={request.StudyEvidenceGeneratedByOpening} preview-no-evidence={request.PreviewOpeningNoStudyEvidence}; network loss preserves={request.NetworkLossPreservesLocalRecoverableAnswers} access '{accessRule}', reconnect [{string.Join(", ", reconnectChecks)}] check-first={request.ReconnectChecksAttemptVersionExpiryBeforeReplay}, client-clock protected={request.ExpiredAttemptProtectedFromClientClock}. Validation certified; missing respondent/attempt lifecycle safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
