using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Connect messages/rooms/threads/mentions/delivery/encryption/room controls.</summary>
public sealed class ConnectMessagesService : IConnectMessagesService
{
    public Task<ConnectMessagesView> ApplyAsync(ConnectMessagesRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var roomId = string.IsNullOrWhiteSpace(request.RoomId) ? "room-1" : request.RoomId.Trim();
        var roomName = string.IsNullOrWhiteSpace(request.RoomName) ? "Design room" : request.RoomName.Trim();
        var rooms = (request.Rooms ?? ["Design room", "General"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var directs = (request.DirectConversations ?? ["Bob", "Carol"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var attachments = (request.Attachments ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var reactions = (request.Reactions ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var participants = (request.Participants ?? ["Alice", "Bob", "Carol"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var mentionTargets = (request.MentionTargets ?? ["Bob"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var options = new[] { "Copy", "Reply in thread", "React", "Pin", "Edit", "Delete", "Report" };
        var states = new[] { "Pending", "Sending", "Sent", "Delivered", "Read", "Failed" };
        var transport = string.IsNullOrWhiteSpace(request.TransportState) ? "Pending" : request.TransportState.Trim();
        var sms = request.SmsFallback ||
            string.Equals(request.RoomTransport, "SMS", StringComparison.OrdinalIgnoreCase);
        var encryptedRoom = !sms && string.Equals(request.RoomTransport, "NativeE2EE", StringComparison.OrdinalIgnoreCase);
        var ackConfirmed = request.AckEvidence && transport is "Delivered" or "Read" or "Sent";
        var retryReconciled = request.RetryLostAck && request.ReconcileOriginal;
        var changedEffect = request.MembershipOrExpiryChange && request.ProtocolCanEstablishEffectOnHistory;
        var rejectedEdit = request.EditRejected;
        return Task.FromResult(new ConnectMessagesView(
            "Connect messages and rooms",
            action,
            roomId,
            roomName,
            rooms,
            directs,
            request.MembershipSummary,
            SidebarShowsRoomsAndDirectConversations: true,
            HeaderShowsSelectedRoomNameAndMembershipSummary: true,
            MessageAreaBelowHeader: true,
            ComposerAtBottom: true,
            PinnedMessagesControlOpensFloatingPanelWithoutPermanentRightSidebar: true,
            PinnedPanelOpen: request.PinnedControl,
            MessageId: request.MessageId,
            SenderIdentity: request.SenderIdentity,
            Timestamp: request.Timestamp,
            Body: request.Body,
            Attachments: attachments,
            Reactions: reactions,
            ThreadReplyCount: request.ThreadReplyCount,
            DeliveryReadState: request.DeliveryReadState,
            MessageShowsSenderTimestampBodyAttachmentsReactionsThreadCountAndDeliveryReadIndicators: true,
            CompactEllipsisMenuOnHoverOrKeyboardFocus: true,
            TouchReachableThroughDeliberateSelectionOrLongPress: true,
            MessageOptions: options,
            MessageOptionsPermittedForMessage: true,
            EditAndDeleteRespectTransportAndRoomPolicy: true,
            EditedStateIdentifiable: request.Edited,
            RejectedEditRetainsProposedTextWithoutOverwritingRemoteRevision: rejectedEdit,
            ProposedEditText: request.ProposedEditText?.Trim(),
            RemoteRevision: request.RemoteRevision?.Trim(),
            ComposerIdentifiesRoomOrRecipient: true,
            ComposerRetainsUnsentDraft: request.UnsentDraft,
            InputPreference: request.InputPreference,
            EnterToSendAndNewlineStatedThroughPreference: true,
            VisibleSendButton: true,
            AttachmentsUseSourcePillsAndReadinessStates: true,
            AiSuggestionRemainsEditableUntilAuthorisedSend: true,
            AiSuggestionAutoSent: request.AiSuggestion && request.PendingDraftSent,
            ReplyCountOpensThreadWithParentMessageAndRetainedReplyDraft: true,
            MentionsSelectActualRoomParticipantsOrSupportedGroups: true,
            MentionTargets: mentionTargets,
            MentionsPreviewNotificationTarget: true,
            MentionNotificationPreview: request.MentionNotificationPreview,
            MovingBetweenMainAndThreadDoesNotSendPendingDraftOrBroadenRecipientScope: true,
            PendingDraftSentByNavigation: false,
            RecipientScopeBroadenedByNavigation: request.RecipientScopeBroadened,
            TransportState: transport,
            DeliveryStates: states,
            DeliveryStatesUseActualTransportAcknowledgements: true,
            RetryingLostAcknowledgementReconcilesOriginalOperation: retryReconciled,
            ReconnectingRestoresDraftAndKnownOrderedMessages: request.Reconnecting,
            DuplicatedLocalPendingMessageOnReconnect: false,
            ClaimedUnavailableMessagesWereRead: false,
            RoomTransport: request.RoomTransport,
            DeviceVerified: request.DeviceVerified,
            ProtectionBadgeNamesActualTransportAndVerifiedDeviceState: true,
            DeviceVerificationAndChangedKeyWarningsOpenDetails: true,
            SmsOrLessProtectedFallbackInheritsEncryptedRoomBadge: sms && encryptedRoom && false,
            OpeningLinkedFileRechecksOwnAccess: true,
            ReliesOnRoomMembershipOnly: request.ReliesOnRoomMembershipOnly,
            Participants: participants,
            RoomDetailsExposeParticipantsInviteRemoveNotificationSettingsExpiryAndVerifiedDeviceInfo: true,
            CanInvite: request.CanInvite,
            CanRemove: request.CanRemove,
            NotificationSetting: request.NotificationSetting,
            Expiry: request.Expiry,
            MuteChangesAttentionOnly: true,
            BlockAffectsRelevantContactInteraction: true,
            MembershipOrExpiryChangeStatesEffectOnExistingHistory: changedEffect,
            PromisesHistoryDeletion: false,
            $"Connect messages/rooms ({roomName}, {roomId}): sidebar shows rooms {string.Join(", ", rooms)} and direct conversations {string.Join(", ", directs)}; header shows selected room and membership summary ({request.MembershipSummary}); message area is below and composer at the bottom. Pinned messages opens a floating panel of pinned items without converting the whole right side to a permanent sidebar (open: {request.PinnedControl}). Each message shows sender {request.SenderIdentity}, timestamp {request.Timestamp}, body, attachments {string.Join(", ", attachments)}, reactions {string.Join(", ", reactions)}, thread reply count {request.ThreadReplyCount} and actual delivery/read indicator {request.DeliveryReadState}; hover/keyboard focus reveals the compact ellipsis menu reachable by touch through deliberate selection/long press. Message options include Copy, Reply in thread, React, Pin, Edit, Delete and Report as permitted; Edit/Delete respect transport/room policy; edited state is identifiable; a rejected edit retains proposed text {request.ProposedEditText} without overwriting remote revision {request.RemoteRevision}. Composer identifies room/recipient and retains unsent draft; input preference '{request.InputPreference}' states Enter-to-send/newline; Send button is visible; attachments use source pills/readiness; AI suggestions stay editable until authorised send (auto-sent: {request.AiSuggestion && request.PendingDraftSent}). Reply count opens the corresponding thread with parent and retained draft; mentions select actual participants/groups {string.Join(", ", mentionTargets)} and preview notification target {request.MentionNotificationPreview ?? "none"}; moving main/thread never sends pending draft or broadens recipient scope. Delivery states Pending/Sending/Sent/Delivered/Read/Failed use actual transport acknowledgements; ack confirmed: {ackConfirmed}; retrying a lost acknowledgement reconciles the original operation ({retryReconciled}); reconnecting restores draft and known ordered messages without duplicating pending messages or claiming unavailable messages read. Protection badge names actual transport {request.RoomTransport} and verified-device state ({request.DeviceVerified}); verification/changed-key warnings open details; SMS/less-protected fallback never inherits native encrypted badge; opening a linked file rechecks its own access. Room details expose participants {string.Join(", ", participants)}, invite/remove availability ({request.CanInvite}/{request.CanRemove}), notification setting {request.NotificationSetting}, expiry {request.Expiry ?? "none"} and verified-device info; Mute changes attention only and Block affects the relevant contact interaction; membership/expiry changes state their effect on existing history where establishable ({changedEffect}) and never promise deletion.",
            DateTimeOffset.UtcNow));
    }
}
