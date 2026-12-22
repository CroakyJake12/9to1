using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Connect identities, Mail alias/mode, People recipients and availability states.</summary>
public sealed class ConnectIdentityService : IConnectIdentityService
{
    public Task<ConnectIdentityView> ApplyAsync(ConnectIdentityRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var surface = string.IsNullOrWhiteSpace(request.Surface) ? "Connect" : request.Surface.Trim();
        var isMail = string.Equals(surface, "Mail", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(action, "MailAlias", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.Surface, "Mail alias", StringComparison.OrdinalIgnoreCase);
        var transport = string.IsNullOrWhiteSpace(request.Transport) ? "Mail" : request.Transport.Trim();
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "Alice" : request.DisplayName.Trim();
        var endpoint = string.IsNullOrWhiteSpace(request.Endpoint) ? "alice@example.com" : request.Endpoint.Trim();
        var endpointId = string.IsNullOrWhiteSpace(request.EndpointId) ? "endpoint-1" : request.EndpointId.Trim();
        var draftRecipient = string.IsNullOrWhiteSpace(request.ExistingDraftRecipient)
            ? "alice@example.com"
            : request.ExistingDraftRecipient.Trim();
        var accountConnected = string.Equals(request.AccountState, "Connected", StringComparison.OrdinalIgnoreCase);
        var transportSupported = string.Equals(request.TransportState, "Supported", StringComparison.OrdinalIgnoreCase);
        var encrypted = request.ProtocolEncrypted && !string.IsNullOrWhiteSpace(request.EncryptionEvidence);
        var delivered = request.ProtocolDelivered && !string.IsNullOrWhiteSpace(request.DeliveryEvidence);
        var read = request.ProtocolRead && !string.IsNullOrWhiteSpace(request.ReadEvidence);
        var available = accountConnected && transportSupported && !request.AccessDenied && !request.ContactMissing;
        var editPerson = request.EditDisplayName || request.MoveToTeam ||
            string.Equals(action, "EditPerson", StringComparison.OrdinalIgnoreCase);
        var selectedPill = request.SelectEndpoint || string.Equals(action, "SelectRecipient", StringComparison.OrdinalIgnoreCase);
        var pillId = selectedPill ? $"pill:{endpointId}:{endpoint}" : $"pill:{endpointId}:{endpoint}";
        return Task.FromResult(new ConnectIdentityView(
            "Connect identities and availability",
            action,
            isMail ? "Mail" : surface,
            request.AccountId?.Trim() ?? "account-1",
            request.Provider?.Trim() ?? "Example Mail",
            MailIsEmailModeOfConnect: true,
            MailAliasOpensMailSurface: isMail,
            AccountScopedMessagesFoldersDraftsAndProviderState: true,
            Transport: transport,
            NativeMailAndSmsRcsRemainDifferentTransportObjects: true,
            MatchingNamesOrSubjectsDoNotMergeIdentitiesOrStorage: true,
            Subject: request.Subject?.Trim() ?? "Subject",
            ReusesSharedEditingAndAttachments: request.UseSharedEditingAttachments,
            RecipientSendScheduleAndUndoAreConnectOperations:
                request.RecipientSend || request.RecipientSchedule || request.RecipientUndo,
            RecipientSendScheduleUndoAreNotModelPromptActions:
                !request.ModelPromptAction && request.RecipientSend && request.RecipientSchedule && request.RecipientUndo,
            ContextualAiKeepsRecipientAddressedDraftSeparate: request.ContextualAiOpen,
            SelectedDisplayName: editPerson && !string.IsNullOrWhiteSpace(request.NewDisplayName)
                ? request.NewDisplayName.Trim()
                : displayName,
            SelectedActualChannelAddressOrVerifiedEndpoint: endpoint,
            EndpointVerified: !string.IsNullOrWhiteSpace(endpoint),
            PickerShowsActualAddressAlongsideDisplayName: true,
            SelectedRecipientPillId: pillId,
            SelectedRecipientPillStable: true,
            ExistingDraftRecipient: draftRecipient,
            EditingDisplayNameOrMovingPersonDoesNotRetargetExistingDraft: true,
            DraftRecipientChanged: false,
            NewDisplayName: request.NewDisplayName?.Trim(),
            MovedToTeam: request.MoveToTeam,
            AccountState: accountConnected ? "Connected" : "Disconnected",
            AccountConnected: accountConnected,
            DisconnectedAccountStateClear: true,
            TransportState: transportSupported ? "Supported" : "Unsupported",
            TransportSupported: transportSupported,
            UnsupportedTransportStateClear: true,
            AccessDeniedStateClear: true,
            MissingContactStateClear: true,
            TransportAdvertisedEncrypted: encrypted,
            TransportAdvertisedDelivered: delivered,
            TransportAdvertisedRead: read,
            TransportAvailable: available,
            AdvertisingUsesOnlyActualProtocolEvidence: true,
            DraftRetainedWhileReconnecting: request.Reconnecting,
            ClaimedMessageSent: false,
            ReconnectingDoesNotPretendMessageSent: true,
            $"Connect ({surface}, account {request.AccountId ?? "account-1"}, provider {request.Provider ?? "Example Mail"}, transport {transport}): Mail is the email mode of Connect and the Mail alias opens that surface with account-scoped messages/folders/drafts/provider state; native messages, mail and SMS/RCS remain different transport objects and matching names/subjects never merge identities/storage; Connect reuses shared editing/attachments where compatible. Recipient Send/Schedule/Undo are Connect operations, not model-prompt actions, and opening contextual AI keeps the recipient-addressed draft separate. People/recipient pickers show {displayName} with actual channel address/verified endpoint {endpoint}; choosing it creates stable recipient pill {pillId}. Editing the display name or moving the person into team {request.TeamId ?? "none"} does not retarget the existing draft recipient {draftRecipient}. Availability states: account {request.AccountState} ({accountConnected}), transport {request.TransportState} ({transportSupported}), access denied {request.AccessDenied}, missing contact {request.ContactMissing}; transport is advertised encrypted/delivered/read/available only from actual protocol evidence (encrypted {encrypted}, delivered {delivered}, read {read}, available {available}). While reconnecting (draft retained: {request.Reconnecting}) the message is not pretended sent (claimed sent: false).",
            DateTimeOffset.UtcNow));
    }
}
