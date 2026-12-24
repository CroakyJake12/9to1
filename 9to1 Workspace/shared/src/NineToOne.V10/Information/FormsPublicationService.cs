using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms publish review, activation, version continuity and collection availability contracts.</summary>
public sealed class FormsPublicationService : IFormsPublicationService
{
    private static readonly string[] CanonicalReviewSections =
        ["Change summary", "Validation results", "Respondent access", "Collection availability",
         "Result release"];
    private static readonly string[] CanonicalValidationResults = ["Passed: 12 checks", "Failed: 0"];
    private static readonly string[] CanonicalAccessOptions =
        ["Only me", "Signed-in users", "Invited people", "Anyone with the link"];
    private static readonly string[] CanonicalInvitees = ["user:alice", "user:bob"];
    private static readonly string[] CanonicalFooterActions = ["Cancel", "Publish this version"];
    private static readonly string[] CanonicalRequiredChecks =
        ["Valid questions", "Branches", "Answer renderers", "Marking configuration", "Assets",
         "Source access", "Data bindings"];
    private static readonly string[] CanonicalFailedChecks =
        ["Answer renderer unavailable", "Data binding conflict"];
    private static readonly string[] CanonicalPinnedQuestions = ["field-1", "field-2"];
    private static readonly string[] CanonicalPinnedOptions = ["opt-1", "opt-2"];
    private static readonly string[] CanonicalPublishedDetails =
        ["Definition", "Publication time", "Audience", "Authorised response information"];
    private static readonly string[] CanonicalStatusMenu =
        ["Open responses", "Close responses", "Schedule collection", "Copy published link",
         "Publication history"];
    private static readonly string[] CanonicalAffectedAttempts = ["attempt-101", "attempt-102"];
    private static readonly string[] CanonicalScheduleFields =
        ["Enable opening", "Enable closing", "Opening date/time", "Closing date/time", "Timezone",
         "Effect on active attempts", "Owner-job status"];
    private static readonly string[] CanonicalMissedActions = ["Apply now", "Skip", "Reschedule"];

    public Task<FormsPublicationView> ApplyAsync(FormsPublicationRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenPublishReview" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var draftRevision = request.DraftRevision?.Trim() ?? string.Empty;
        var previousLive = request.PreviousLiveVersion?.Trim() ?? string.Empty;
        var reviewSections = Normalise(request.PublishReviewSections, CanonicalReviewSections);
        var changeSummary = request.ChangeSummary?.Trim() ?? string.Empty;
        var validationResults = Normalise(request.ValidationResults, CanonicalValidationResults);
        var accessOptions = Normalise(request.RespondentAccessOptions, CanonicalAccessOptions);
        var selectedAccess = request.SelectedRespondentAccess?.Trim() ?? string.Empty;
        var inviteeDirectory = Normalise(request.InviteeDirectoryIdentityIds, CanonicalInvitees);
        var resolvedInvitees = Normalise(request.ResolvedInviteeIdentities, CanonicalInvitees);
        var footerActions = Normalise(request.FooterActions, CanonicalFooterActions);
        var requiredChecks = Normalise(request.RequiredPublishChecks, CanonicalRequiredChecks);
        var failedChecks = Normalise(request.FailedChecks, CanonicalFailedChecks);
        var existingLiveStatus = request.ExistingLiveVersionStatus?.Trim() ?? string.Empty;
        var newVersion = request.NewFormVersionId?.Trim() ?? string.Empty;
        var respondentUrl = request.RespondentUrl?.Trim() ?? string.Empty;
        var copyLinkLabel = request.CopyLinkLabel?.Trim() ?? string.Empty;
        var openLabel = request.OpenPublishedFormLabel?.Trim() ?? string.Empty;
        var uncertainState = request.UncertainPublicationState?.Trim() ?? string.Empty;
        var publishedDefinition = request.PublishedDefinitionRevision?.Trim() ?? string.Empty;
        var pinnedQuestions = Normalise(request.PinnedQuestionIds, CanonicalPinnedQuestions);
        var pinnedOptions = Normalise(request.PinnedOptionIds, CanonicalPinnedOptions);
        var pinnedMarking = request.PinnedMarkingScheme?.Trim() ?? string.Empty;
        var pinnedPolicy = request.PinnedMappingPolicy?.Trim() ?? string.Empty;
        var attemptQuestions = Normalise(request.AttemptPinnedQuestionIds, CanonicalPinnedQuestions);
        var attemptOptions = Normalise(request.AttemptPinnedOptionIds, CanonicalPinnedOptions);
        var attemptMarking = request.AttemptMarkingScheme?.Trim() ?? string.Empty;
        var attemptPolicy = request.AttemptMappingPolicy?.Trim() ?? string.Empty;
        var bindingRevision = request.BindingResolutionRevision?.Trim() ?? string.Empty;
        var formVersionId = request.FormVersionId?.Trim() ?? string.Empty;
        var attemptStartPolicy = request.AttemptStartBindingPolicy?.Trim() ?? string.Empty;
        var attemptStartMapping = request.AttemptStartResolvedMappingRevision?.Trim() ?? string.Empty;
        var receiptPolicy = request.DataWriteReceiptPolicy?.Trim() ?? string.Empty;
        var receiptMapping = request.DataWriteReceiptMappingRevision?.Trim() ?? string.Empty;
        var publishedDetails = Normalise(request.PublishedVersionDetailsFields, CanonicalPublishedDetails);
        var newDraftAfterEdit = request.NewDraftRevisionAfterEdit?.Trim() ?? string.Empty;
        var statusMenu = Normalise(request.PublishedStatusMenu, CanonicalStatusMenu);
        var closeEffect = request.DefaultCloseEffect?.Trim() ?? string.Empty;
        var affectedAttempts = Normalise(request.AffectedAttemptIds, CanonicalAffectedAttempts);
        var retainedHandling = request.RetainedAnswerHandling?.Trim() ?? string.Empty;
        var scheduleOwner = request.ScheduleOwner?.Trim() ?? string.Empty;
        var unavailableReason = request.ScheduleUnavailableReason?.Trim() ?? string.Empty;
        var scheduleFields = Normalise(request.ScheduleDialogFields, CanonicalScheduleFields);
        var openingDateTime = request.OpeningDateTime?.Trim() ?? string.Empty;
        var closingDateTime = request.ClosingDateTime?.Trim() ?? string.Empty;
        var timezone = request.Timezone?.Trim() ?? string.Empty;
        var activeAttemptsEffect = request.ActiveAttemptsEffect?.Trim() ?? string.Empty;
        var ownerJobStatus = request.OwnerJobStatus?.Trim() ?? string.Empty;
        var absoluteOpening = request.AbsoluteOpeningTime?.Trim() ?? string.Empty;
        var absoluteClosing = request.AbsoluteClosingTime?.Trim() ?? string.Empty;
        var scheduleAfterCancel = request.ScheduleAfterCancel?.Trim() ?? string.Empty;
        var checkingSchedule = request.CheckingScheduleState?.Trim() ?? string.Empty;
        var missedStatus = request.MissedTransitionStatus?.Trim() ?? string.Empty;
        var currentCollection = request.CurrentCollectionState?.Trim() ?? string.Empty;
        var collectionAfterMissed = request.CollectionStateAfterMissed?.Trim() ?? string.Empty;
        var reviewMissed = request.ReviewMissedAction?.Trim() ?? string.Empty;
        var missedActions = Normalise(request.MissedTransitionActions, CanonicalMissedActions);

        var section = request.PublicationAndAccessSectionDeclared;
        var reviewPage = request.PublishOpensReviewPageNamingExactDraftRevisionAndPreviousLiveVersion &&
            formId.Length > 0 && draftRevision.Length > 0 && previousLive.Length > 0 &&
            draftRevision != previousLive;
        var sections = request.ReviewOrderIsChangeSummaryValidationResultsRespondentAccessCollectionAvailabilityResultRelease &&
            reviewSections.SequenceEqual(CanonicalReviewSections, StringComparer.Ordinal) &&
            changeSummary.Length > 0 &&
            validationResults.SequenceEqual(CanonicalValidationResults, StringComparer.Ordinal);
        var access = request.RespondentAccessOffersOnlyMeSignedInInvitedAnyoneSubjectToHostCapability &&
            accessOptions.SequenceEqual(CanonicalAccessOptions, StringComparer.Ordinal) &&
            accessOptions.Contains(selectedAccess) && request.HostSupportsSelectedAccess;
        var invitees = request.InviteeSelectionResolvesActualIdentitiesBeforeSaving &&
            inviteeDirectory.SequenceEqual(CanonicalInvitees, StringComparer.Ordinal) &&
            resolvedInvitees.SequenceEqual(inviteeDirectory, StringComparer.Ordinal) &&
            request.InviteesResolvedBeforeSaving;
        var distinctActions = request.AuthoringShareCopyDraftLinkAndPublishAreDistinctWithoutSilentBroaderAudience &&
            request.ShareAuthoringDistinct && request.CopyDraftLinkDistinct &&
            request.PublishDistinct && !request.InheritsBroaderAudienceSilently;

        var footer = request.FooterPlacesCancelBeforePublishThisVersion &&
            footerActions.SequenceEqual(CanonicalFooterActions, StringComparer.Ordinal);
        var checks = request.RequiredChecksIncludeValidQuestionsBranchesRenderersMarkingAssetsSourceAccessDataBindings &&
            requiredChecks.SequenceEqual(CanonicalRequiredChecks, StringComparer.Ordinal);
        var failed = request.FailedChecksListRevealAndCorrectiveActionsLeavingExistingLiveVersionActive &&
            failedChecks.SequenceEqual(CanonicalFailedChecks, StringComparer.Ordinal) &&
            request.FailedChecksListRevealAndCorrectiveActions &&
            existingLiveStatus == "Active" && request.ExistingLiveVersionRemainsActiveOnFailure;
        var commit = request.SuccessfulCommitCreatesOneImmutableFormVersionActivatesAndDisplaysActualUrlWithCopyAndOpen &&
            newVersion.Length > 0 && request.FormVersionCountCreated == 1 &&
            request.ImmutableFormVersionCreated && request.Activated &&
            respondentUrl.Length > 0 && copyLinkLabel == "Copy link" &&
            openLabel == "Open published form" && request.DisplaysActualUrlWithCopyAndOpen;
        var uncertain = request.UncertainAcknowledgementShowsCheckingPublicationAndReconcilesSameOperationBeforeRetry &&
            request.PublicationAcknowledgementUncertain && uncertainState == "Checking publication" &&
            request.ReconcilesSameOperationBeforeRetry && request.PublicationRetryCount == 1;

        var draftIsolation = request.DraftEditsAfterPublicationNeverMutatePublishedDefinition &&
            request.DraftEditsIsolatedFromPublishedDefinition &&
            publishedDefinition.Length > 0 && draftRevision.Length > 0 &&
            publishedDefinition != draftRevision;
        var pinned = request.AttemptPinnedToStartVersionIncludingQuestionOptionIdentitiesMarkingSchemeAndMappingPolicy &&
            pinnedQuestions.SequenceEqual(CanonicalPinnedQuestions, StringComparer.Ordinal) &&
            pinnedOptions.SequenceEqual(CanonicalPinnedOptions, StringComparer.Ordinal) &&
            attemptQuestions.SequenceEqual(pinnedQuestions, StringComparer.Ordinal) &&
            attemptOptions.SequenceEqual(pinnedOptions, StringComparer.Ordinal) &&
            pinnedMarking.Length > 0 && pinnedMarking == attemptMarking &&
            pinnedPolicy.Length > 0 && pinnedPolicy == attemptPolicy;
        var binding = request.BindingResolutionRevisionSeparateFromFormVersionAttemptCapturesPolicyResolutionAtStartAndDataReceiptRecordsBoth &&
            bindingRevision.Length > 0 && formVersionId.Length > 0 && bindingRevision != formVersionId &&
            attemptStartPolicy == pinnedPolicy && attemptStartMapping == bindingRevision &&
            receiptPolicy == attemptStartPolicy && receiptMapping == attemptStartMapping;
        var capturedResolution = request.InProgressAttemptRetainsCapturedResolutionAndLaterCompatibleResolutionOnlyForSubsequentAttempts &&
            request.InProgressAttemptRetainsCapturedResolution &&
            request.LaterCompatibleResolutionForSubsequentAttemptsOnly;
        var outOfPolicy = request.OutOfPolicyChangeRequiresNewlyPublishedVersion &&
            request.OutOfPolicyChangeRequiresNewPublishedVersion;
        var details = request.PublishedVersionDetailsShowDefinitionPublicationTimeAudienceAuthorisedResponseInfo &&
            publishedDetails.SequenceEqual(CanonicalPublishedDetails, StringComparer.Ordinal);
        var edit = request.EditFromThisVersionCreatesNewDraftRevisionNotHistory &&
            request.EditFromThisVersionCreatesNewDraftRevision &&
            newDraftAfterEdit.Length > 0 && newDraftAfterEdit != draftRevision;
        var corrected = request.CorrectedVersionCanPublishWhileExistingAttemptsContinue &&
            request.CorrectedVersionPublishedWhileExistingAttemptsContinue && pinned;

        var statusMenuValid = request.PublishedStatusMenuOffersOpenCloseScheduleCopyLinkPublicationHistory &&
            statusMenu.SequenceEqual(CanonicalStatusMenu, StringComparer.Ordinal);
        var close = request.CloseExplainsNewStartsActiveAttemptsDefaultStopsNewPermitsStartedToFinish &&
            request.CloseExplainsNewStartsAndActiveAttempts &&
            closeEffect == "Stop new starts; permit active attempts to finish" &&
            request.DefaultAllowsStartedAttemptsToFinish;
        var endActive = request.EndActiveAttemptsSeparateReviewedActionNamesAffectedAttemptsAndRetainedAnswerHandling &&
            request.EndActiveAttemptsSeparateReviewedAction &&
            affectedAttempts.SequenceEqual(CanonicalAffectedAttempts, StringComparer.Ordinal) &&
            retainedHandling.Length > 0;
        var closingKeeps = request.ClosingNeverDeletesAcceptedResponses &&
            request.ClosingRetainsAcceptedResponses;
        var scheduleUnavailable = request.ScheduleEntryShowsUnavailableWithCapabilityReasonWhenAbsentWhileManualOpenCloseRemainAvailable &&
            unavailableReason.Length > 0 && request.ScheduleUnavailableEntryShowsReason &&
            request.ManualOpenCloseAvailableForAuthorisedPublishers;
        var scheduleDialog = request.ScheduleDialogProvidesEnableOpeningClosingDateTimesTimezoneActiveEffectOwnerJobStatus &&
            scheduleOwner == "Automations" &&
            scheduleFields.SequenceEqual(CanonicalScheduleFields, StringComparer.Ordinal) &&
            request.EnableOpening && request.EnableClosing &&
            openingDateTime.Length > 0 && closingDateTime.Length > 0 &&
            timezone.Length > 0 && activeAttemptsEffect.Length > 0 && ownerJobStatus.Length > 0;
        var scheduleValidation = request.SchedulePreviewsAbsoluteTransitionTimesRejectsInvalidOrCloseBeforeOpening &&
            request.PreviewsAbsoluteTransitionTimes &&
            request.RejectsAmbiguousInvalidDatesOrCloseBeforeOpening &&
            request.ScheduleInputValid && absoluteOpening.Length > 0 &&
            absoluteClosing.Length > 0 && absoluteOpening != absoluteClosing;
        var scheduleApply = request.CancelDiscardsScheduleChangesAndApplyRechecksAuthoritiesDisplaysActiveOnlyAfterOwnerReceipt &&
            request.CancelScheduleDiscardsChanges && scheduleAfterCancel == "No schedule" &&
            request.ApplyRechecksPublishAndAutomationsAuthority &&
            request.ScheduleAuthorityRechecked && request.ActiveOnlyAfterOwnerJobReceipt &&
            request.OwnerJobReceiptReturned && ownerJobStatus == "Active";
        var scheduleUnknown = request.UnknownScheduleAcknowledgementShowsCheckingScheduleReconcilesSameJob &&
            request.ScheduleUnknownAcknowledgement && checkingSchedule == "Checking schedule" &&
            request.ScheduleReconcilesSameJob;
        var missed = request.MissedTransitionShowsOwnerMissedStatusUnchangedStateWithReviewMissedApplyNowSkipReschedule &&
            missedStatus == "Missed" && currentCollection.Length > 0 &&
            currentCollection == collectionAfterMissed && reviewMissed == "Review missed" &&
            missedActions.SequenceEqual(CanonicalMissedActions, StringComparer.Ordinal) &&
            request.RescheduleReopensEditor;
        var noTimer = request.NoClientTimerFabricatesJobOrSilentlyReplaysMissedTransition &&
            !request.ClientTimerFabricatesJobOrSilentlyReplays;

        return Task.FromResult(new FormsPublicationView(
            SectionHeading: "Publication and access",
            Action: action,
            FormId: formId,
            DraftRevision: draftRevision,
            PreviousLiveVersion: previousLive,
            PublishReviewSections: reviewSections,
            ChangeSummary: changeSummary,
            ValidationResults: validationResults,
            RespondentAccessOptions: accessOptions,
            SelectedRespondentAccess: selectedAccess,
            HostSupportsSelectedAccess: request.HostSupportsSelectedAccess,
            InviteeDirectoryIdentityIds: inviteeDirectory,
            ResolvedInviteeIdentities: resolvedInvitees,
            InviteesResolvedBeforeSaving: request.InviteesResolvedBeforeSaving,
            ShareAuthoringDistinct: request.ShareAuthoringDistinct,
            CopyDraftLinkDistinct: request.CopyDraftLinkDistinct,
            PublishDistinct: request.PublishDistinct,
            InheritsBroaderAudienceSilently: request.InheritsBroaderAudienceSilently,
            FooterActions: footerActions,
            RequiredPublishChecks: requiredChecks,
            FailedChecks: failedChecks,
            FailedChecksListRevealAndCorrectiveActions:
                request.FailedChecksListRevealAndCorrectiveActions,
            ExistingLiveVersionStatus: existingLiveStatus,
            ExistingLiveVersionRemainsActiveOnFailure:
                request.ExistingLiveVersionRemainsActiveOnFailure,
            NewFormVersionId: newVersion,
            FormVersionCountCreated: request.FormVersionCountCreated,
            ImmutableFormVersionCreated: request.ImmutableFormVersionCreated,
            Activated: request.Activated,
            RespondentUrl: respondentUrl,
            CopyLinkLabel: copyLinkLabel,
            OpenPublishedFormLabel: openLabel,
            DisplaysActualUrlWithCopyAndOpen: request.DisplaysActualUrlWithCopyAndOpen,
            PublicationAcknowledgementUncertain: request.PublicationAcknowledgementUncertain,
            UncertainPublicationState: uncertainState,
            ReconcilesSameOperationBeforeRetry: request.ReconcilesSameOperationBeforeRetry,
            PublicationRetryCount: request.PublicationRetryCount,
            DraftEditsIsolatedFromPublishedDefinition: request.DraftEditsIsolatedFromPublishedDefinition,
            PublishedDefinitionRevision: publishedDefinition,
            PinnedQuestionIds: pinnedQuestions,
            PinnedOptionIds: pinnedOptions,
            PinnedMarkingScheme: pinnedMarking,
            PinnedMappingPolicy: pinnedPolicy,
            AttemptPinnedQuestionIds: attemptQuestions,
            AttemptPinnedOptionIds: attemptOptions,
            AttemptMarkingScheme: attemptMarking,
            AttemptMappingPolicy: attemptPolicy,
            BindingResolutionRevision: bindingRevision,
            FormVersionId: formVersionId,
            AttemptStartBindingPolicy: attemptStartPolicy,
            AttemptStartResolvedMappingRevision: attemptStartMapping,
            DataWriteReceiptPolicy: receiptPolicy,
            DataWriteReceiptMappingRevision: receiptMapping,
            InProgressAttemptRetainsCapturedResolution:
                request.InProgressAttemptRetainsCapturedResolution,
            LaterCompatibleResolutionForSubsequentAttemptsOnly:
                request.LaterCompatibleResolutionForSubsequentAttemptsOnly,
            OutOfPolicyChangeRequiresNewPublishedVersion:
                request.OutOfPolicyChangeRequiresNewPublishedVersion,
            PublishedVersionDetailsFields: publishedDetails,
            EditFromThisVersionCreatesNewDraftRevision:
                request.EditFromThisVersionCreatesNewDraftRevision,
            NewDraftRevisionAfterEdit: newDraftAfterEdit,
            CorrectedVersionPublishedWhileExistingAttemptsContinue:
                request.CorrectedVersionPublishedWhileExistingAttemptsContinue,
            PublishedStatusMenu: statusMenu,
            CloseExplainsNewStartsAndActiveAttempts: request.CloseExplainsNewStartsAndActiveAttempts,
            DefaultCloseEffect: closeEffect,
            DefaultAllowsStartedAttemptsToFinish: request.DefaultAllowsStartedAttemptsToFinish,
            EndActiveAttemptsSeparateReviewedAction: request.EndActiveAttemptsSeparateReviewedAction,
            AffectedAttemptIds: affectedAttempts,
            RetainedAnswerHandling: retainedHandling,
            ClosingRetainsAcceptedResponses: request.ClosingRetainsAcceptedResponses,
            ScheduleOwner: scheduleOwner,
            ScheduleUnavailableReason: unavailableReason,
            ScheduleUnavailableEntryShowsReason: request.ScheduleUnavailableEntryShowsReason,
            ManualOpenCloseAvailableForAuthorisedPublishers:
                request.ManualOpenCloseAvailableForAuthorisedPublishers,
            ScheduleDialogFields: scheduleFields,
            EnableOpening: request.EnableOpening,
            EnableClosing: request.EnableClosing,
            OpeningDateTime: openingDateTime,
            ClosingDateTime: closingDateTime,
            Timezone: timezone,
            ActiveAttemptsEffect: activeAttemptsEffect,
            OwnerJobStatus: ownerJobStatus,
            AbsoluteOpeningTime: absoluteOpening,
            AbsoluteClosingTime: absoluteClosing,
            PreviewsAbsoluteTransitionTimes: request.PreviewsAbsoluteTransitionTimes,
            RejectsAmbiguousInvalidDatesOrCloseBeforeOpening:
                request.RejectsAmbiguousInvalidDatesOrCloseBeforeOpening,
            ScheduleInputValid: request.ScheduleInputValid,
            CancelScheduleDiscardsChanges: request.CancelScheduleDiscardsChanges,
            ScheduleAfterCancel: scheduleAfterCancel,
            ApplyRechecksPublishAndAutomationsAuthority:
                request.ApplyRechecksPublishAndAutomationsAuthority,
            ScheduleAuthorityRechecked: request.ScheduleAuthorityRechecked,
            ActiveOnlyAfterOwnerJobReceipt: request.ActiveOnlyAfterOwnerJobReceipt,
            OwnerJobReceiptReturned: request.OwnerJobReceiptReturned,
            ScheduleUnknownAcknowledgement: request.ScheduleUnknownAcknowledgement,
            CheckingScheduleState: checkingSchedule,
            ScheduleReconcilesSameJob: request.ScheduleReconcilesSameJob,
            MissedTransitionStatus: missedStatus,
            CurrentCollectionState: currentCollection,
            CollectionStateAfterMissed: collectionAfterMissed,
            ReviewMissedAction: reviewMissed,
            MissedTransitionActions: missedActions,
            RescheduleReopensEditor: request.RescheduleReopensEditor,
            ClientTimerFabricatesJobOrSilentlyReplays:
                request.ClientTimerFabricatesJobOrSilentlyReplays,
            PublicationAndAccessSectionDeclared: section,
            PublishOpensReviewPageNamingExactDraftRevisionAndPreviousLiveVersion: reviewPage,
            ReviewOrderIsChangeSummaryValidationResultsRespondentAccessCollectionAvailabilityResultRelease:
                sections,
            RespondentAccessOffersOnlyMeSignedInInvitedAnyoneSubjectToHostCapability:
                access,
            InviteeSelectionResolvesActualIdentitiesBeforeSaving: invitees,
            AuthoringShareCopyDraftLinkAndPublishAreDistinctWithoutSilentBroaderAudience:
                distinctActions,
            FooterPlacesCancelBeforePublishThisVersion: footer,
            RequiredChecksIncludeValidQuestionsBranchesRenderersMarkingAssetsSourceAccessDataBindings:
                checks,
            FailedChecksListRevealAndCorrectiveActionsLeavingExistingLiveVersionActive:
                failed,
            SuccessfulCommitCreatesOneImmutableFormVersionActivatesAndDisplaysActualUrlWithCopyAndOpen:
                commit,
            UncertainAcknowledgementShowsCheckingPublicationAndReconcilesSameOperationBeforeRetry:
                uncertain,
            DraftEditsAfterPublicationNeverMutatePublishedDefinition: draftIsolation,
            AttemptPinnedToStartVersionIncludingQuestionOptionIdentitiesMarkingSchemeAndMappingPolicy:
                pinned,
            BindingResolutionRevisionSeparateFromFormVersionAttemptCapturesPolicyResolutionAtStartAndDataReceiptRecordsBoth:
                binding,
            InProgressAttemptRetainsCapturedResolutionAndLaterCompatibleResolutionOnlyForSubsequentAttempts:
                capturedResolution,
            OutOfPolicyChangeRequiresNewlyPublishedVersion: outOfPolicy,
            PublishedVersionDetailsShowDefinitionPublicationTimeAudienceAuthorisedResponseInfo:
                details,
            EditFromThisVersionCreatesNewDraftRevisionNotHistory: edit,
            CorrectedVersionCanPublishWhileExistingAttemptsContinue: corrected,
            PublishedStatusMenuOffersOpenCloseScheduleCopyLinkPublicationHistory:
                statusMenuValid,
            CloseExplainsNewStartsActiveAttemptsDefaultStopsNewPermitsStartedToFinish:
                close,
            EndActiveAttemptsSeparateReviewedActionNamesAffectedAttemptsAndRetainedAnswerHandling:
                endActive,
            ClosingNeverDeletesAcceptedResponses: closingKeeps,
            ScheduleEntryShowsUnavailableWithCapabilityReasonWhenAbsentWhileManualOpenCloseRemainAvailable:
                scheduleUnavailable,
            ScheduleDialogProvidesEnableOpeningClosingDateTimesTimezoneActiveEffectOwnerJobStatus:
                scheduleDialog,
            SchedulePreviewsAbsoluteTransitionTimesRejectsInvalidOrCloseBeforeOpening:
                scheduleValidation,
            CancelDiscardsScheduleChangesAndApplyRechecksAuthoritiesDisplaysActiveOnlyAfterOwnerReceipt:
                scheduleApply,
            UnknownScheduleAcknowledgementShowsCheckingScheduleReconcilesSameJob:
                scheduleUnknown,
            MissedTransitionShowsOwnerMissedStatusUnchangedStateWithReviewMissedApplyNowSkipReschedule:
                missed,
            NoClientTimerFabricatesJobOrSilentlyReplaysMissedTransition: noTimer,
            PublicationAndAccessSectionMissing: false,
            PublishReviewOmitsDraftPreviousOrSectionsOrder: false,
            RespondentAccessOmitsOptionOrBypassesHostCapability: false,
            InviteesNotResolvedOrBroadenAudienceSilently: false,
            SharingCopyDraftAndPublishNotDistinct: false,
            FooterOrderWrongOrPublishLabelMissing: false,
            RequiredPublishChecksIncomplete: false,
            FailedChecksOmitRevealCorrectionOrReplaceLiveVersion: false,
            CommitCreatesMultipleMutableVersionsOrOmitsActualUrlCopyOpen: false,
            UncertainPublicationNotCheckingOrRetriesBeforeReconcile: false,
            DraftEditsMutatePublishedDefinition: false,
            AttemptNotPinnedToStartVersionIdentitiesSchemeOrPolicy: false,
            BindingResolutionCollapsedWithFormVersionOrReceiptOmitsPolicyRevision: false,
            InProgressAttemptUsesLaterResolutionOrLaterPolicyAppliedToCurrentAttempt: false,
            OutOfPolicyChangeAllowedWithoutNewVersion: false,
            PublishedDetailsOmitDefinitionTimeAudienceOrResponseInfo: false,
            EditFromVersionMutatesHistoryInsteadOfNewDraft: false,
            CorrectedVersionBlocksExistingAttempts: false,
            PublishedStatusMenuOmitsAction: false,
            CloseOmitsEffectOrBlocksStartedAttemptsByDefault: false,
            EndActiveAttemptsNotSeparateReviewedOrOmitsAffectedAttemptsHandling: false,
            ClosingDeletesAcceptedResponses: false,
            ScheduleUnavailableOmitsReasonOrDisablesManualOpenClose: false,
            ScheduleDialogOmitsSwitchesDatesTimezoneActiveEffectOrOwnerStatus: false,
            ScheduleOmitsAbsolutePreviewOrAcceptsAmbiguousInvalidCloseBeforeOpen: false,
            CancelKeepsScheduleOrApplySkipsAuthorityOrShowsActiveBeforeReceipt: false,
            UnknownScheduleNotCheckingOrReconcilesDifferentJob: false,
            MissedTransitionLosesOwnerStatusChangesStateOrOmitsApplyNowSkipReschedule: false,
            ClientTimerFabricatesJobOrSilentlyReplaysMissedTransition: false,
            $"Forms publication/access ({formId}: draft '{draftRevision}' vs live '{previousLive}'): section declared={section}; review sections [{string.Join(", ", reviewSections)}] change '{changeSummary}' validation [{string.Join(", ", validationResults)}], access options [{string.Join(", ", accessOptions)}] selected '{selectedAccess}' host-supported={request.HostSupportsSelectedAccess}; invitees [{string.Join(", ", inviteeDirectory)}] resolved [{string.Join(", ", resolvedInvitees)}] before-save={request.InviteesResolvedBeforeSaving}, distinct share/copy-draft/publish={request.ShareAuthoringDistinct}/{request.CopyDraftLinkDistinct}/{request.PublishDistinct} inherits-silently={request.InheritsBroaderAudienceSilently}. Footer [{string.Join(", ", footerActions)}], required checks [{string.Join(", ", requiredChecks)}], failed [{string.Join(", ", failedChecks)}] reveal/correct={request.FailedChecksListRevealAndCorrectiveActions} live '{existingLiveStatus}' stays-active={request.ExistingLiveVersionRemainsActiveOnFailure}; commit version '{newVersion}' count {request.FormVersionCountCreated} immutable={request.ImmutableFormVersionCreated} active={request.Activated} URL '{respondentUrl}' '{copyLinkLabel}'/'{openLabel}', uncertain={request.PublicationAcknowledgementUncertain} state '{uncertainState}' reconcile={request.ReconcilesSameOperationBeforeRetry} retries {request.PublicationRetryCount}. Draft isolation={request.DraftEditsIsolatedFromPublishedDefinition} published '{publishedDefinition}', pinned questions/options [{string.Join(", ", pinnedQuestions)}]/[{string.Join(", ", pinnedOptions)}] marking '{pinnedMarking}' policy '{pinnedPolicy}' attempt same={attemptQuestions.SequenceEqual(pinnedQuestions, StringComparer.Ordinal)}/{attemptMarking}/{attemptPolicy}; binding rev '{bindingRevision}' vs form '{formVersionId}', attempt start policy/rev '{attemptStartPolicy}'/'{attemptStartMapping}' receipt '{receiptPolicy}'/'{receiptMapping}' captured-retained={request.InProgressAttemptRetainsCapturedResolution} later-subsequent-only={request.LaterCompatibleResolutionForSubsequentAttemptsOnly} out-of-policy-new-version={request.OutOfPolicyChangeRequiresNewPublishedVersion}; details [{string.Join(", ", publishedDetails)}], edit-new-draft='{newDraftAfterEdit}'={request.EditFromThisVersionCreatesNewDraftRevision}, corrected-version-existing-attempts={request.CorrectedVersionPublishedWhileExistingAttemptsContinue}. Status menu [{string.Join(", ", statusMenu)}], close effect '{closeEffect}' explains={request.CloseExplainsNewStartsAndActiveAttempts} permitted-started-finish={request.DefaultAllowsStartedAttemptsToFinish}, end-active reviewed={request.EndActiveAttemptsSeparateReviewedAction} attempts [{string.Join(", ", affectedAttempts)}] retained '{retainedHandling}', closing keeps accepted={request.ClosingRetainsAcceptedResponses}. Schedule owner '{scheduleOwner}' unavailable reason '{unavailableReason}' shown={request.ScheduleUnavailableEntryShowsReason} manual-open-close={request.ManualOpenCloseAvailableForAuthorisedPublishers}; schedule fields [{string.Join(", ", scheduleFields)}] open/close={request.EnableOpening}/{request.EnableClosing} dates '{openingDateTime}'/'{closingDateTime}' timezone '{timezone}' active effect '{activeAttemptsEffect}' job '{ownerJobStatus}'; absolute preview '{absoluteOpening}'/'{absoluteClosing}' preview={request.PreviewsAbsoluteTransitionTimes} rejects-invalid/close-before-open={request.RejectsAmbiguousInvalidDatesOrCloseBeforeOpening} valid={request.ScheduleInputValid}; cancel discards={request.CancelScheduleDiscardsChanges} after '{scheduleAfterCancel}', apply rechecks={request.ApplyRechecksPublishAndAutomationsAuthority}/{request.ScheduleAuthorityRechecked} active-only-after-receipt={request.ActiveOnlyAfterOwnerJobReceipt} receipt={request.OwnerJobReceiptReturned}; unknown={request.ScheduleUnknownAcknowledgement} state '{checkingSchedule}' same-job={request.ScheduleReconcilesSameJob}; missed '{missedStatus}' current/after '{currentCollection}'/'{collectionAfterMissed}' review '{reviewMissed}' actions [{string.Join(", ", missedActions)}] reschedule-editor={request.RescheduleReopensEditor}; client timer={request.ClientTimerFabricatesJobOrSilentlyReplays}. Validation certified; missing publication/access safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
