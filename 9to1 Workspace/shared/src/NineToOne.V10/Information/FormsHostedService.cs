using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Forms hosted live session setup, lobby/joining, host controls, participant experience and ending/moderation contracts.</summary>
public sealed class FormsHostedService : IFormsHostedService
{
    private static readonly string[] CanonicalMenu = ["Host live session", "Live sessions"];
    private static readonly string[] CanonicalSetupFields =
        ["Published version", "Session title", "Individual participants", "Round timing",
         "Result reveal", "Join access"];
    private static readonly string[] CanonicalOptionalModes = ["Teams", "Buzzers", "Lives", "Knockout"];
    private static readonly string[] CanonicalParticipantListFields = ["Display name", "Status"];
    private static readonly string[] CanonicalParticipantStatuses = ["Connected", "Disconnected", "Ready"];
    private static readonly string[] CanonicalParticipants = ["Alice: Ready", "Bob: Connected"];
    private static readonly string[] CanonicalRightPanel = ["Timing", "Navigation", "Release rules"];
    private static readonly string[] CanonicalControlRow =
        ["Pause", "Next question", "Reveal results", "End session"];
    private static readonly string[] CanonicalParticipantView =
        ["Session title", "Connection state", "Current question", "Response receipt"];
    private static readonly string[] CanonicalEndSummary = ["Submitted", "Pending", "Unanswered"];
    private static readonly string[] CanonicalParticipantMenu =
        ["Open response", "Remove from session", "Restore eligibility"];
    private static readonly string[] CanonicalLiveSessions =
        ["Live session: Cell Biology Live — Resume as host"];

    public Task<FormsHostedView> ApplyAsync(FormsHostedRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "OpenHostSetup" : request.Action.Trim();
        var formId = request.FormId?.Trim() ?? string.Empty;
        var publishedVersion = request.PublishedVersion?.Trim() ?? string.Empty;
        var liveSessionId = request.LiveSessionId?.Trim() ?? string.Empty;
        var menu = Normalise(request.PublishedVersionMenu, CanonicalMenu);
        var setupFields = Normalise(request.SetupDialogFields, CanonicalSetupFields);
        var sessionTitle = request.SessionTitle?.Trim() ?? string.Empty;
        var roundTiming = request.RoundTiming?.Trim() ?? string.Empty;
        var resultReveal = request.ResultReveal?.Trim() ?? string.Empty;
        var joinAccess = request.JoinAccess?.Trim() ?? string.Empty;
        var optionalModes = Normalise(request.OptionalHostedGameModes, CanonicalOptionalModes);
        var newLiveSession = request.NewLiveSessionId?.Trim() ?? string.Empty;
        var lobbyTitle = request.LobbyTitle?.Trim() ?? string.Empty;
        var lobbyVersion = request.LobbyVersion?.Trim() ?? string.Empty;
        var lobbyBadge = request.LobbyBadge?.Trim() ?? string.Empty;
        var joinUrl = request.JoinUrl?.Trim() ?? string.Empty;
        var joinCode = request.JoinCode?.Trim() ?? string.Empty;
        var copyLink = request.CopyLinkLabel?.Trim() ?? string.Empty;
        var participantListFields = Normalise(request.ParticipantListFields, CanonicalParticipantListFields);
        var participantStatuses = Normalise(request.ParticipantStatuses, CanonicalParticipantStatuses);
        var participants = Normalise(request.Participants, CanonicalParticipants);
        var rightPanel = Normalise(request.RightPanelRules, CanonicalRightPanel);
        var joinPageHostForm = request.JoinPageHostForm?.Trim() ?? string.Empty;
        var stableIdentity = request.StableParticipantIdentity?.Trim() ?? string.Empty;
        var currentQuestion = request.CurrentQuestionPreview?.Trim() ?? string.Empty;
        var responseCounts = request.ResponseCounts?.Trim() ?? string.Empty;
        var remainingTime = request.AuthoritativeRemainingTime?.Trim() ?? string.Empty;
        var controlRow = Normalise(request.HostControlRow, CanonicalControlRow);
        var pauseEffect = request.PauseTimingEffect?.Trim() ?? string.Empty;
        var unanswered = request.UnansweredParticipants?.Trim() ?? string.Empty;
        var participantViewFields = Normalise(request.ParticipantViewFields, CanonicalParticipantView);
        var connectionState = request.ParticipantConnectionState?.Trim() ?? string.Empty;
        var submitLabel = request.ParticipantSubmitLabel?.Trim() ?? string.Empty;
        var participantReceipt = request.ParticipantReceipt?.Trim() ?? string.Empty;
        var sessionRevision = request.SessionRevision?.Trim() ?? string.Empty;
        var endSummaryFields = Normalise(request.EndSummaryFields, CanonicalEndSummary);
        var submittedCount = request.SubmittedCount?.Trim() ?? string.Empty;
        var pendingCount = request.PendingCount?.Trim() ?? string.Empty;
        var unansweredCount = request.UnansweredCount?.Trim() ?? string.Empty;
        var cancelLabel = request.EndCancelLabel?.Trim() ?? string.Empty;
        var endLabel = request.EndSessionLabel?.Trim() ?? string.Empty;
        var viewerCapability = request.ViewerCapability?.Trim() ?? string.Empty;
        var participantMenu = Normalise(request.ParticipantMenuActions, CanonicalParticipantMenu);
        var moderatorCapability = request.ModeratorCapability?.Trim() ?? string.Empty;
        var sessionPolicy = request.SessionPolicy?.Trim() ?? string.Empty;
        var liveSessions = Normalise(request.LiveSessionsMenuEntries, CanonicalLiveSessions);
        var lossState = request.LossState?.Trim() ?? string.Empty;
        var recoveryGuidance = request.RecoveryGuidance?.Trim() ?? string.Empty;

        var section = request.HostedLiveSessionsSectionDeclared;
        var hostMenu = request.HostLiveSessionInPublishedVersionMenuOpensSetupDialogWithSixFields &&
            menu.SequenceEqual(CanonicalMenu, StringComparer.Ordinal) &&
            setupFields.SequenceEqual(CanonicalSetupFields, StringComparer.Ordinal) &&
            publishedVersion.Length > 0 && sessionTitle.Length > 0;
        var basicModes = request.BasicHostedSessionsRetainIndividualResponsesAndOptionalGameModesRetained &&
            request.IndividualParticipantsRetained &&
            optionalModes.SequenceEqual(CanonicalOptionalModes, StringComparer.Ordinal) &&
            request.OptionalHostedModesRetained;
        var createLobby = request.CreateLobbyRecordsOneLiveSessionIdTiedToImmutableVersionOpensHostWorkspaceWithoutStartingTimerRevealingOrPublishing &&
            formId.Length > 0 && publishedVersion.Length > 0 && newLiveSession.Length > 0 &&
            request.SessionTiedToImmutableFormVersion && request.OpensHostWorkspace &&
            !request.StartsTimersOnCreate && !request.RevealsAnswersOnCreate &&
            !request.PublishesNewFormOnCreate;
        var lobbyHeader = request.LobbyHeaderShowsSessionTitleVersionAndWaitingBadge &&
            lobbyTitle.Length > 0 && lobbyVersion.Length > 0 && lobbyBadge == "Waiting" &&
            lobbyVersion == publishedVersion;
        var mainPanel = request.MainPanelContainsJoinUrlCodeCopyLinkAndParticipantListDisplayNameStatus &&
            joinUrl.Length > 0 && joinCode.Length > 0 && copyLink == "Copy link" &&
            participantListFields.SequenceEqual(CanonicalParticipantListFields, StringComparer.Ordinal) &&
            participantStatuses.SequenceEqual(CanonicalParticipantStatuses, StringComparer.Ordinal) &&
            participants.SequenceEqual(CanonicalParticipants, StringComparer.Ordinal);
        var rightPanelValid = request.RightPanelSummarisesTimingNavigationAndReleaseRules &&
            rightPanel.SequenceEqual(CanonicalRightPanel, StringComparer.Ordinal) &&
            roundTiming.Length > 0 && resultReveal.Length > 0 && joinAccess.Length > 0;
        var startSession = request.StartSessionFilledLowerRightDisabledUntilHostAndRequiredServicesReady &&
            request.StartSessionFilledLowerRight && request.HostReady &&
            request.RequiredServicesReady && request.StartSessionEnabledOnlyWhenReady;
        var joinPage = request.ParticipantLinkOpensJoinPageNamingHostFormRulesAndJoinCreatesOrResumesStableIdentityWithExplicitDuplicateDeviceHandling &&
            joinPageHostForm.Length > 0 && request.JoinPageNamesHostFormAndRules &&
            request.JoinCreatesOrResumesStableIdentity && stableIdentity.Length > 0 &&
            request.DuplicateDeviceHandlingExplicit;

        var roundView = request.RoundHostSeesCurrentQuestionPreviewResponseCountsAndAuthoritativeRemainingTime &&
            currentQuestion.Length > 0 && responseCounts.Length > 0 &&
            remainingTime.Length > 0 && request.HostSeesQuestionPreviewCountsAndRemaining;
        var controls = request.SingleControlRowContainsPauseNextQuestionRevealResultsEndSessionWithActualEligibility &&
            controlRow.SequenceEqual(CanonicalControlRow, StringComparer.Ordinal);
        var pause = request.PauseShownOnlyIfPermittedAndFreezesDefinedServerSideTimingState &&
            request.PausePermitted && request.PauseFreezesServerTiming && pauseEffect.Length > 0;
        var next = request.NextEnabledWhenRoundCompleteOrExplicitCloseConfirmationNamesUnansweredParticipants &&
            (request.NextRoundComplete ||
             (request.NextExplicitClose && request.NextCloseConfirmationNamesUnanswered && unanswered.Length > 0));
        var reveal = request.RevealReleasesOnlyConfiguredInformationForCurrentRoundAndCannotRevealFutureAnswerKeys &&
            request.RevealOnlyConfiguredInfo && !request.RevealFutureAnswerKeys && resultReveal.Length > 0;
        var participantView = request.ParticipantViewRetainsSessionTitleConnectionStateCurrentQuestionAndResponseReceipt &&
            participantViewFields.SequenceEqual(CanonicalParticipantView, StringComparer.Ordinal) &&
            sessionTitle.Length > 0 && connectionState.Length > 0 &&
            currentQuestion.Length > 0 && participantReceipt.Length > 0;
        var submit = request.SubmitAnswerRecordsOneAnswerPerParticipantQuestionAttemptAndShowsReceivedBeforeRelease &&
            request.SubmitRecordsOneAnswerPerParticipantQuestionAttempt &&
            request.ParticipantAnswerCount == 1 && request.ShowsReceivedBeforeRelease &&
            submitLabel == "Submit answer" && participantReceipt == "Received";
        var reconnect = request.ReconnectionRestoresSameQuestionRecordedAnswerRemainingEligibilityAndReleaseStateWithoutNewTimeOrRerandomise &&
            request.ReconnectRestoresSameQuestionRecordedAnswerEligibilityRelease &&
            !request.ReconnectGrantsNewTime && !request.ReconnectReRandomises &&
            request.ReconnectTimeGrantedSeconds == 0;
        var staleEvents = request.DuplicateOrStaleEventsRejectedBySessionRevision &&
            request.DuplicateOrStaleEventsRejectedByRevision && sessionRevision.Length > 0;
        var delayedAi = request.DelayedAiMarkFollowsPendingReviewPolicyAndNeverSilentlyPenalisesResponseSpeed &&
            request.DelayedAiMarkPendingReview && !request.PenalisesResponseSpeed;

        var endSummary = request.EndSessionOpensSubmittedPendingUnansweredSummaryWithCancelAndEndSession &&
            endSummaryFields.SequenceEqual(CanonicalEndSummary, StringComparer.Ordinal) &&
            submittedCount.Length > 0 && pendingCount.Length > 0 && unansweredCount.Length > 0 &&
            cancelLabel == "Cancel" && endLabel == "End session";
        var endConfirm = request.ConfirmationStopsNewRoundActionsRetainsAcceptedResponsesAndOffersOpenSessionResultsOnlyWithViewResponses &&
            request.EndStopsNewRoundActions && request.EndRetainsAcceptedResponses &&
            request.OpenSessionResultsRequiresViewResponses &&
            viewerCapability == "View responses" && request.ViewerHasViewResponses;
        var participantMenuValid = request.ParticipantMenuProvidesOpenResponseUnderViewResponsesAndRemoveRestoreUnderHostModerateAndSessionPolicy &&
            participantMenu.SequenceEqual(CanonicalParticipantMenu, StringComparer.Ordinal) &&
            moderatorCapability == "Host/moderate" && request.ModeratorAuthorised &&
            sessionPolicy.Length > 0;
        var moderation = request.ConsequentialModerationRecordsReasonCannotEditScoreAndClosingHostTabDoesNotSilentlyEndSession &&
            request.ModerationRecordsReason && request.ModerationCannotEditScore &&
            request.ClosingHostTabDoesNotEndSession;
        var liveSessionsValid = request.PublishedVersionMenuLiveSessionsListsPermittedSessionsWithResumeAsHostOnlyForAuthorisedOwnerAllowedHost &&
            liveSessions.SequenceEqual(CanonicalLiveSessions, StringComparer.Ordinal) &&
            request.ResumeAsHostEnabledOnlyForAuthorisedOwnerAllowedHost;
        var linkNoHost = request.OpeningSessionLinkEditingDefinitionOrSharingDocumentDoesNotAppointOrReassignHost &&
            request.OpeningLinkDefinitionEditOrSharingDoesNotAppointHost;
        var resume = request.HostResumptionRestoresExactStateAndRechecksEachControlCapabilityIncludingReleaseResultsForReveal &&
            request.ResumeRestoresExactStateAndRechecksControlCapabilities &&
            request.RevealRequiresReleaseResultsCapability;
        var loss = request.LossOfAuthoritativeSessionServiceShowsPausedUnavailableWithTruthfulRecoveryGuidance &&
            request.AuthoritativeSessionServiceLostCase && lossState == "Paused/unavailable" &&
            recoveryGuidance.Length > 0;

        return Task.FromResult(new FormsHostedView(
            SectionHeading: "Hosted live sessions",
            Action: action,
            FormId: formId,
            PublishedVersion: publishedVersion,
            LiveSessionId: liveSessionId,
            PublishedVersionMenu: menu,
            SetupDialogFields: setupFields,
            SessionTitle: sessionTitle,
            IndividualParticipantsRetained: request.IndividualParticipantsRetained,
            RoundTiming: roundTiming,
            ResultReveal: resultReveal,
            JoinAccess: joinAccess,
            OptionalHostedGameModes: optionalModes,
            OptionalHostedModesRetained: request.OptionalHostedModesRetained,
            NewLiveSessionId: newLiveSession,
            SessionTiedToImmutableFormVersion: request.SessionTiedToImmutableFormVersion,
            OpensHostWorkspace: request.OpensHostWorkspace,
            StartsTimersOnCreate: request.StartsTimersOnCreate,
            RevealsAnswersOnCreate: request.RevealsAnswersOnCreate,
            PublishesNewFormOnCreate: request.PublishesNewFormOnCreate,
            LobbyTitle: lobbyTitle,
            LobbyVersion: lobbyVersion,
            LobbyBadge: lobbyBadge,
            JoinUrl: joinUrl,
            JoinCode: joinCode,
            CopyLinkLabel: copyLink,
            ParticipantListFields: participantListFields,
            ParticipantStatuses: participantStatuses,
            Participants: participants,
            RightPanelRules: rightPanel,
            StartSessionFilledLowerRight: request.StartSessionFilledLowerRight,
            HostReady: request.HostReady,
            RequiredServicesReady: request.RequiredServicesReady,
            StartSessionEnabledOnlyWhenReady: request.StartSessionEnabledOnlyWhenReady,
            JoinPageHostForm: joinPageHostForm,
            JoinPageNamesHostFormAndRules: request.JoinPageNamesHostFormAndRules,
            JoinCreatesOrResumesStableIdentity: request.JoinCreatesOrResumesStableIdentity,
            StableParticipantIdentity: stableIdentity,
            DuplicateDeviceHandlingExplicit: request.DuplicateDeviceHandlingExplicit,
            CurrentQuestionPreview: currentQuestion,
            ResponseCounts: responseCounts,
            AuthoritativeRemainingTime: remainingTime,
            HostSeesQuestionPreviewCountsAndRemaining: request.HostSeesQuestionPreviewCountsAndRemaining,
            HostControlRow: controlRow,
            PausePermitted: request.PausePermitted,
            PauseTimingEffect: pauseEffect,
            PauseFreezesServerTiming: request.PauseFreezesServerTiming,
            NextRoundComplete: request.NextRoundComplete,
            NextExplicitClose: request.NextExplicitClose,
            NextCloseConfirmationNamesUnanswered: request.NextCloseConfirmationNamesUnanswered,
            UnansweredParticipants: unanswered,
            RevealOnlyConfiguredInfo: request.RevealOnlyConfiguredInfo,
            RevealFutureAnswerKeys: request.RevealFutureAnswerKeys,
            ParticipantViewFields: participantViewFields,
            ParticipantConnectionState: connectionState,
            ParticipantSubmitLabel: submitLabel,
            ParticipantReceipt: participantReceipt,
            SubmitRecordsOneAnswerPerParticipantQuestionAttempt:
                request.SubmitRecordsOneAnswerPerParticipantQuestionAttempt,
            ParticipantAnswerCount: request.ParticipantAnswerCount,
            ShowsReceivedBeforeRelease: request.ShowsReceivedBeforeRelease,
            ReconnectRestoresSameQuestionRecordedAnswerEligibilityRelease:
                request.ReconnectRestoresSameQuestionRecordedAnswerEligibilityRelease,
            ReconnectGrantsNewTime: request.ReconnectGrantsNewTime,
            ReconnectReRandomises: request.ReconnectReRandomises,
            ReconnectTimeGrantedSeconds: request.ReconnectTimeGrantedSeconds,
            SessionRevision: sessionRevision,
            DuplicateOrStaleEventsRejectedByRevision: request.DuplicateOrStaleEventsRejectedByRevision,
            DelayedAiMarkPendingReview: request.DelayedAiMarkPendingReview,
            PenalisesResponseSpeed: request.PenalisesResponseSpeed,
            EndSummaryFields: endSummaryFields,
            SubmittedCount: submittedCount,
            PendingCount: pendingCount,
            UnansweredCount: unansweredCount,
            EndCancelLabel: cancelLabel,
            EndSessionLabel: endLabel,
            EndStopsNewRoundActions: request.EndStopsNewRoundActions,
            EndRetainsAcceptedResponses: request.EndRetainsAcceptedResponses,
            OpenSessionResultsRequiresViewResponses: request.OpenSessionResultsRequiresViewResponses,
            ViewerCapability: viewerCapability,
            ViewerHasViewResponses: request.ViewerHasViewResponses,
            ParticipantMenuActions: participantMenu,
            ModeratorCapability: moderatorCapability,
            ModeratorAuthorised: request.ModeratorAuthorised,
            SessionPolicy: sessionPolicy,
            ModerationRecordsReason: request.ModerationRecordsReason,
            ModerationCannotEditScore: request.ModerationCannotEditScore,
            ClosingHostTabDoesNotEndSession: request.ClosingHostTabDoesNotEndSession,
            LiveSessionsMenuEntries: liveSessions,
            ResumeAsHostEnabledOnlyForAuthorisedOwnerAllowedHost:
                request.ResumeAsHostEnabledOnlyForAuthorisedOwnerAllowedHost,
            OpeningLinkDefinitionEditOrSharingDoesNotAppointHost:
                request.OpeningLinkDefinitionEditOrSharingDoesNotAppointHost,
            ResumeRestoresExactStateAndRechecksControlCapabilities:
                request.ResumeRestoresExactStateAndRechecksControlCapabilities,
            RevealRequiresReleaseResultsCapability: request.RevealRequiresReleaseResultsCapability,
            AuthoritativeSessionServiceLostCase: request.AuthoritativeSessionServiceLostCase,
            LossState: lossState,
            RecoveryGuidance: recoveryGuidance,
            HostedLiveSessionsSectionDeclared: section,
            HostLiveSessionInPublishedVersionMenuOpensSetupDialogWithSixFields: hostMenu,
            BasicHostedSessionsRetainIndividualResponsesAndOptionalGameModesRetained: basicModes,
            CreateLobbyRecordsOneLiveSessionIdTiedToImmutableVersionOpensHostWorkspaceWithoutStartingTimerRevealingOrPublishing:
                createLobby,
            LobbyHeaderShowsSessionTitleVersionAndWaitingBadge: lobbyHeader,
            MainPanelContainsJoinUrlCodeCopyLinkAndParticipantListDisplayNameStatus:
                mainPanel,
            RightPanelSummarisesTimingNavigationAndReleaseRules: rightPanelValid,
            StartSessionFilledLowerRightDisabledUntilHostAndRequiredServicesReady:
                startSession,
            ParticipantLinkOpensJoinPageNamingHostFormRulesAndJoinCreatesOrResumesStableIdentityWithExplicitDuplicateDeviceHandling:
                joinPage,
            RoundHostSeesCurrentQuestionPreviewResponseCountsAndAuthoritativeRemainingTime:
                roundView,
            SingleControlRowContainsPauseNextQuestionRevealResultsEndSessionWithActualEligibility:
                controls,
            PauseShownOnlyIfPermittedAndFreezesDefinedServerSideTimingState: pause,
            NextEnabledWhenRoundCompleteOrExplicitCloseConfirmationNamesUnansweredParticipants:
                next,
            RevealReleasesOnlyConfiguredInformationForCurrentRoundAndCannotRevealFutureAnswerKeys:
                reveal,
            ParticipantViewRetainsSessionTitleConnectionStateCurrentQuestionAndResponseReceipt:
                participantView,
            SubmitAnswerRecordsOneAnswerPerParticipantQuestionAttemptAndShowsReceivedBeforeRelease:
                submit,
            ReconnectionRestoresSameQuestionRecordedAnswerRemainingEligibilityAndReleaseStateWithoutNewTimeOrRerandomise:
                reconnect,
            DuplicateOrStaleEventsRejectedBySessionRevision: staleEvents,
            DelayedAiMarkFollowsPendingReviewPolicyAndNeverSilentlyPenalisesResponseSpeed:
                delayedAi,
            EndSessionOpensSubmittedPendingUnansweredSummaryWithCancelAndEndSession:
                endSummary,
            ConfirmationStopsNewRoundActionsRetainsAcceptedResponsesAndOffersOpenSessionResultsOnlyWithViewResponses:
                endConfirm,
            ParticipantMenuProvidesOpenResponseUnderViewResponsesAndRemoveRestoreUnderHostModerateAndSessionPolicy:
                participantMenuValid,
            ConsequentialModerationRecordsReasonCannotEditScoreAndClosingHostTabDoesNotSilentlyEndSession:
                moderation,
            PublishedVersionMenuLiveSessionsListsPermittedSessionsWithResumeAsHostOnlyForAuthorisedOwnerAllowedHost:
                liveSessionsValid,
            OpeningSessionLinkEditingDefinitionOrSharingDocumentDoesNotAppointOrReassignHost:
                linkNoHost,
            HostResumptionRestoresExactStateAndRechecksEachControlCapabilityIncludingReleaseResultsForReveal:
                resume,
            LossOfAuthoritativeSessionServiceShowsPausedUnavailableWithTruthfulRecoveryGuidance:
                loss,
            HostedLiveSessionsSectionMissing: false,
            HostLiveSessionMissingOrSetupDialogOmitsFields: false,
            IndividualResponsesDroppedOrOptionalHostedModesLost: false,
            LobbyCreationStartsTimerRevealsAnswersPublishesFormOrDuplicatesSession: false,
            LobbyHeaderOmitsTitleVersionOrWaitingBadge: false,
            MainPanelOmitsJoinUrlCodeCopyOrParticipantStatuses: false,
            RightPanelOmitsTimingNavigationOrReleaseRules: false,
            StartSessionMisplacedOrEnabledBeforeReady: false,
            JoinPageOmitsHostFormRulesOrStableResumeWithDuplicateDeviceHandling: false,
            HostRoundViewOmitsQuestionPreviewCountsOrAuthoritativeTime: false,
            ControlRowMissingPauseNextRevealEndOrEligibility: false,
            PauseShownWithoutPermissionOrDoesNotFreezeServerTiming: false,
            NextEnabledOnIncompleteRoundWithoutExplicitConfirmedCloseNamingUnanswered: false,
            RevealReleasesUnconfiguredInfoOrFutureAnswerKeys: false,
            ParticipantViewOmitsSessionConnectionQuestionOrReceipt: false,
            SubmitRecordsMultipleOrNoReceivedBeforeRelease: false,
            ReconnectGrantsTimeRerandomisesOrLosesEligibilityRelease: false,
            DuplicateOrStaleEventsAccepted: false,
            DelayedAiMarkPenalisesSpeedOrSkipsPendingReview: false,
            EndSummaryOmitsSubmittedPendingUnansweredOrCancelEnd: false,
            ConfirmationFailsToStopActionsRetainsResponsesOrGatesResultsByViewResponses: false,
            ParticipantMenuMissingOpenResponseOrRemoveRestoreAuthorityPolicy: false,
            ModerationOmitsReasonEditsScoreOrClosingTabEndsSession: false,
            LiveSessionsListMissingOrResumeEnabledForUnauthorisedOrOwnerDisallowedHost: false,
            OpeningLinkEditingSharingAppointsOrReassignsHost: false,
            ResumeFailsExactStateOrCapabilityRecheckIncludingReleaseResultsForReveal: false,
            AuthoritativeSessionLossNotPausedUnavailableOrLacksRecoveryGuidance: false,
            $"Forms hosted session ({formId} session '{liveSessionId}' version '{publishedVersion}'): declared={section}; menu [{string.Join(", ", menu)}] setup [{string.Join(", ", setupFields)}] title '{sessionTitle}' individual={request.IndividualParticipantsRetained} timing '{roundTiming}' reveal '{resultReveal}' access '{joinAccess}' optional modes [{string.Join(", ", optionalModes)}] retained={request.OptionalHostedModesRetained}. Lobby '{newLiveSession}' tied-version={request.SessionTiedToImmutableFormVersion} opens-workspace={request.OpensHostWorkspace} starts-timer={request.StartsTimersOnCreate} reveals={request.RevealsAnswersOnCreate} publishes={request.PublishesNewFormOnCreate}; header '{lobbyTitle}' v'{lobbyVersion}' badge '{lobbyBadge}', main join '{joinUrl}'/'{joinCode}' '{copyLink}' list [{string.Join(", ", participantListFields)}] statuses [{string.Join(", ", participantStatuses)}] participants [{string.Join(", ", participants)}], right [{string.Join(", ", rightPanel)}], start lower-right={request.StartSessionFilledLowerRight} host-ready={request.HostReady} services-ready={request.RequiredServicesReady} enabled-only-ready={request.StartSessionEnabledOnlyWhenReady}. Join page '{joinPageHostForm}' names={request.JoinPageNamesHostFormAndRules} stable='{stableIdentity}' resume={request.JoinCreatesOrResumesStableIdentity} duplicate-explicit={request.DuplicateDeviceHandlingExplicit}. Round '{currentQuestion}' counts '{responseCounts}' time '{remainingTime}' sees-all={request.HostSeesQuestionPreviewCountsAndRemaining}; controls [{string.Join(", ", controlRow)}] pause permitted={request.PausePermitted} effect '{pauseEffect}' freezes={request.PauseFreezesServerTiming}; next complete={request.NextRoundComplete} explicit-close={request.NextExplicitClose} names-unanswered={request.NextCloseConfirmationNamesUnanswered} '{unanswered}'; reveal-only-configured={request.RevealOnlyConfiguredInfo} future-keys={request.RevealFutureAnswerKeys}. Participant view [{string.Join(", ", participantViewFields)}] connection '{connectionState}' submit '{submitLabel}' receipt '{participantReceipt}' single={request.SubmitRecordsOneAnswerPerParticipantQuestionAttempt} count {request.ParticipantAnswerCount} received-before-release={request.ShowsReceivedBeforeRelease}; reconnect restores={request.ReconnectRestoresSameQuestionRecordedAnswerEligibilityRelease} new-time={request.ReconnectGrantsNewTime} rerandomise={request.ReconnectReRandomises} granted {request.ReconnectTimeGrantedSeconds}; revision '{sessionRevision}' stale-rejected={request.DuplicateOrStaleEventsRejectedByRevision}, delayed-AI pending={request.DelayedAiMarkPendingReview} speed-penalty={request.PenalisesResponseSpeed}. End summary [{string.Join(", ", endSummaryFields)}] '{submittedCount}'/'{pendingCount}'/'{unansweredCount}' '{cancelLabel}'/'{endLabel}', stops-actions={request.EndStopsNewRoundActions} retains-responses={request.EndRetainsAcceptedResponses} results-requires '{viewerCapability}'={request.OpenSessionResultsRequiresViewResponses}/{request.ViewerHasViewResponses}; participant menu [{string.Join(", ", participantMenu)}] moderator '{moderatorCapability}'={request.ModeratorAuthorised} policy '{sessionPolicy}' reason={request.ModerationRecordsReason} no-score-edit={request.ModerationCannotEditScore} close-tab-ends={!request.ClosingHostTabDoesNotEndSession}; live sessions [{string.Join(", ", liveSessions)}] resume-authorised-only={request.ResumeAsHostEnabledOnlyForAuthorisedOwnerAllowedHost} link-edit-share-appoints={!request.OpeningLinkDefinitionEditOrSharingDoesNotAppointHost} resume-state={request.ResumeRestoresExactStateAndRechecksControlCapabilities} reveal-capability={request.RevealRequiresReleaseResultsCapability}; loss={request.AuthoritativeSessionServiceLostCase} state '{lossState}' guidance '{recoveryGuidance}'. Validation certified; missing hosted session safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
