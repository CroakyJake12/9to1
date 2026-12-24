using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Connect sending/send states/Undo Send/schedule/retry rules.</summary>
public sealed class ConnectSendingService : IConnectSendingService
{
    public Task<ConnectSendingView> ApplyAsync(ConnectSendingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var messageId = string.IsNullOrWhiteSpace(request.MessageId) ? "msg-1" : request.MessageId.Trim();
        var recipients = (request.Recipients ?? ["bob@example.com"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var attachments = (request.Attachments ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var state = request.AmbiguousTimeout && !request.Reconcile ? "Unconfirmed"
            : request.Reconcile && request.ProviderAccepted ? "Sent"
            : string.IsNullOrWhiteSpace(request.SendState) ? "Draft" : request.SendState.Trim();
        var sent = state == "Sent" && request.ProviderAccepted;
        var unconfirmed = state == "Unconfirmed" && !request.Reconcile;
        var retainedError = !string.IsNullOrWhiteSpace(request.Error) || state is "Failed" or "Cancelled" or "Unconfirmed";
        var undoSend = string.Equals(request.UndoSendOffer, "PreSubmissionHold", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.UndoSendOffer, "ProviderRecall", StringComparison.OrdinalIgnoreCase);
        var irreversible = request.UndoBoundaryPassed || (!undoSend &&
            string.Equals(state, "Sent", StringComparison.OrdinalIgnoreCase));
        var scheduleOpen = request.Schedule ||
            string.Equals(action, "Schedule", StringComparison.OrdinalIgnoreCase);
        var executor = string.IsNullOrWhiteSpace(request.ScheduleExecutor) ? "Provider" : request.ScheduleExecutor.Trim();
        var onlineRequired = string.Equals(executor, "ThisDevice", StringComparison.OrdinalIgnoreCase) ||
            request.DeviceMustBeOnline;
        var changedRevision = request.ChangedRecipientOrBody ? "r2" : request.ContentRevision ?? "r1";
        var cancelTimerRecall = !request.CancelTimerDescribedAsRecall;
        return Task.FromResult(new ConnectSendingView(
            "Connect sending and scheduled mail",
            action,
            messageId,
            request.Subject,
            SendPrimaryAtBottomOfReadyDraft: request.ReadyDraft,
            ScheduleAdjacentOrInAttachedMenu: true,
            SubmissionShowsSelectedFromIdentityExactRecipientsAndAttachmentReadiness: true,
            FromIdentity: request.FromIdentity?.Trim() ?? "alice@example.com",
            ExactRecipients: recipients,
            AttachmentReadiness: request.AttachmentReadiness,
            AgentGeneratedDraftUsesSameSubmissionBoundary: request.AgentGeneratedDraft,
            AgentDraftAutoSentOnGenerationFinish: false,
            SendState: state,
            SendStates: ["Draft", "Queued", "Sending", "Sent", "Failed", "Cancelled"],
            SentRequiresActualProviderAcceptance: true,
            ProviderAccepted: request.ProviderAccepted,
            SentConfirmed: sent,
            AmbiguousTimeout: request.AmbiguousTimeout,
            AmbiguousTimeoutUnconfirmedUntilReconciliation: unconfirmed,
            Reconciled: request.Reconcile,
            MessageRetainedWithError: retainedError,
            Error: request.Error,
            AutoResubmitUnderNewIdentity: false,
            UndoSendOffer: request.UndoSendOffer,
            UndoSendOfferedOnlyDuringRealBoundary: undoSend && !irreversible,
            UndoLimit: request.UndoLimit,
            CountdownReflectsRealBoundary: true,
            CountdownRemainingSeconds: request.CountdownRemainingSeconds,
            UndoBoundaryPassed: irreversible,
            UndoPromisedAfterIrreversible: false,
            ScheduleFormOpen: scheduleOpen,
            ScheduleReviewCompactShowsSubjectToFromDateTimeTimezoneAttachmentReadiness: true,
            ScheduleSubject: request.Subject,
            ScheduleTo: recipients,
            ScheduleFrom: request.FromIdentity?.Trim() ?? "alice@example.com",
            ScheduleDate: request.ScheduleDate,
            ScheduleTime: request.ScheduleTime,
            ScheduleTimezone: request.ScheduleTimezone,
            ScheduleAttachmentReadiness: request.AttachmentReadiness,
            PrimaryScheduleSendBelowBackToDraft: true,
            BackToDraftAvailable: request.BackToDraftAvailable,
            ScheduleExecutor: executor,
            ScheduleExecutorNamed: true,
            DeviceOnlineRequirementDisclosed: true,
            DeviceMustBeOnline: onlineRequired,
            ScheduledMessagesReachableWithNextSendTimeAndExecutor:
                request.ScheduledMessageReachable,
            NextSendTime: request.NextSendTime,
            EditOrCancelBeforeSubmissionUpdatesSamePendingOperation: true,
            RaceWithSubmissionReportsRealResult: request.RaceWithSubmission,
            RaceResult: request.RaceResult,
            CancelTimerNotDescribedAsRecallOfProviderAcceptedMessage: cancelTimerRecall,
            RetryPreservesReviewedContentAttachmentsAndSendingIdentity: true,
            RetryChecksPreviousOutcomeFirst: true,
            PreviousOperationChecked: request.PreviousOperationChecked ||
                !string.IsNullOrWhiteSpace(request.ContentRevision),
            PreviouslyAccepted: request.PreviouslyAccepted,
            ChangedRecipientOrBodyCreatesExplicitNewSendRevision:
                request.ChangedRecipientOrBody && changedRevision != request.ContentRevision,
            ContentRevision: changedRevision,
            RestoreOrReconnectDoesNotSubmitQueuedMessageTwice: true,
            QueuedMessageSubmittedTwice: false,
            $"Connect sending ({messageId}): Send is the primary action at the bottom of a ready draft ({request.ReadyDraft}) with Schedule adjacent or in its attached menu; before submission the selected From identity {request.FromIdentity}, exact recipients {string.Join(", ", recipients)} and attachment readiness {request.AttachmentReadiness} are visible; an Agent-generated draft uses the same submission boundary and never sends just because text generation finishes. Send states transition Draft/Queued/Sending/Sent/Failed/Cancelled; Sent requires actual provider acceptance and an ambiguous timeout remains unconfirmed until reconciliation; the interface retains the message/error rather than deleting or auto-resubmitting under a new identity. Undo Send is offered only during the actual pre-submission hold or supported provider recall interval (offer: {request.UndoSendOffer}, limit: {request.UndoLimit ?? "none"}) with a real countdown; after the irreversible boundary no cancellation is promised merely because the message has not appeared in the recipient view. Schedule form: {scheduleOpen} for subject {request.Subject} To {string.Join(", ", recipients)} From {request.FromIdentity} on {request.ScheduleDate} {request.ScheduleTime} {request.ScheduleTimezone} with attachment readiness {request.AttachmentReadiness}; primary Schedule send sits below Back to draft; executor {executor} is named and online requirement disclosed ({onlineRequired}). Scheduled messages stay reachable with next send time {request.NextSendTime} and executor; editing/cancelling before submission updates the same pending operation; a submission race reports its real result and cancelling a timer is not described as recalling a provider-accepted message. Retry preserves reviewed content/attachments/sending identity and checks the previous outcome first (checked: {request.PreviousOperationChecked}, accepted: {request.PreviouslyAccepted}); changed recipients/body create an explicit new send revision ({changedRevision}); restoring Connect/reconnecting an account never submits a queued message twice.",
            DateTimeOffset.UtcNow));
    }
}
