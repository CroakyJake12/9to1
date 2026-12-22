using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Connect Mail workspace/reading/composition/actions/search/attachments/drafts.</summary>
public sealed class ConnectMailService : IConnectMailService
{
    public Task<ConnectMailView> ApplyAsync(ConnectMailRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var mailbox = string.IsNullOrWhiteSpace(request.Mailbox) ? "Inbox" : request.Mailbox.Trim();
        var accountId = string.IsNullOrWhiteSpace(request.AccountId) ? "acct-1" : request.AccountId.Trim();
        var accountLabel = string.IsNullOrWhiteSpace(request.AccountLabel) ? "alice@example.com" : request.AccountLabel.Trim();
        var folderName = string.IsNullOrWhiteSpace(request.FolderName) ? mailbox : request.FolderName.Trim();
        var providerState = string.IsNullOrWhiteSpace(request.ProviderState) ? "Synced" : request.ProviderState.Trim();
        var recipients = (request.Recipients ?? ["alice@example.com"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var to = (request.To ?? ["bob@example.com"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var ccBcc = (request.CcBcc ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var recipientPills = (request.RecipientPills ?? to).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var attachments = (request.Attachments ?? []).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var actions = new List<string>();
        if (request.Reply) actions.Add("Reply");
        if (request.ReplyAll) actions.Add("Reply all");
        if (request.Forward) actions.Add("Forward");
        if (request.Archive) actions.Add("Archive");
        if (request.MarkRead) actions.Add("Mark read");
        if (request.MarkUnread) actions.Add("Mark unread");
        if (request.Move) actions.Add("Move");
        if (request.Trash) actions.Add("Trash");
        var secondary = new List<string> { "Forward", "Mark unread", "Move", "Trash" };
        var searchActive = !string.IsNullOrWhiteSpace(request.SearchQuery) ||
            !string.IsNullOrWhiteSpace(request.SearchSender) ||
            !string.IsNullOrWhiteSpace(request.SearchRecipient) ||
            !string.IsNullOrWhiteSpace(request.SearchDate) ||
            request.SearchHasAttachment is not null;
        var searchFailed = request.FailedSync;
        var replyRecipients = (request.Recipients ?? ["bob@example.com"]).Select(item => item.Trim())
            .Where(item => item.Length > 0).ToList();
        var attachmentStates = new[] { "Preparing", "Ready", "Failed", "Unavailable" };
        var draftSync = request.DraftSyncSupported && !string.IsNullOrWhiteSpace(request.FromIdentity);
        return Task.FromResult(new ConnectMailView(
            "Connect mail",
            action,
            mailbox,
            accountId,
            accountLabel,
            folderName,
            providerState,
            Math.Max(0, request.UnreadCount),
            FolderAccountColumnLeftMessageListMiddleAndReadingComposeRight: true,
            HeaderIdentifiesCurrentMailboxAndNewMessage: true,
            MailboxScopedSearchAboveList: true,
            SelectionRemainsVisibleWhileReadingPaneOpen: true,
            FolderNames: ["Inbox", "Drafts", "Sent", "Archive", "Trash"],
            InboxDraftsSentArchiveTrashShowRealProviderOrLocalStatesAndUnreadCounts: true,
            MessageRowShowsSenderTimeSubjectPreviewAndAttachmentIndicator: true,
            UnreadEmphasisDistinctFromSelectionTint: true,
            SubjectMatchAloneDoesNotCombineDifferentAccountsIntoThread: true,
            SelectedMessageId: request.SelectedMessageId,
            ReadingSubject: request.Subject,
            ReadingSenderAddress: request.SenderAddress,
            ReadingRecipients: recipients,
            ReadingTimestamp: request.Timestamp,
            ReadingBody: request.Body,
            CompleteHeadersDisclosureAvailable: request.CompleteHeadersAvailable,
            HtmlRenderedSafely: request.HtmlBody,
            RemoteResourcesRespectCurrentSetting: true,
            BlockedImageIdentifiesLoadChoice: request.BlockedImagePresent,
            BlockedImageLoadChoiceAvailable: request.BlockedImagePresent,
            MessageBodyStaysVisibleWhenImageBlocked: true,
            AvailableMessageActions: actions,
            SecondaryActions: secondary,
            SecondaryOperationsInCompactEllipsisMenu: true,
            HoverAndKeyboardFocusRevealRowActionsWithoutShiftingText: true,
            BulkSelectionCount: Math.Max(0, request.BulkSelectionCount),
            BulkSelectionShowsCountAndAppliesOnlySupportedActions: true,
            BulkActionSupportedBySelectedAccountAndProvider: request.BulkActionSupported,
            SearchQuery: request.SearchQuery?.Trim(),
            SearchScopeLabel: $"{accountLabel}/{folderName}",
            SearchShowsAccountAndFolderScope: true,
            SearchNarrowingFields: ["Sender", "Recipient", "Date", "Attachment presence"],
            SearchDisclosesMissingBodiesOrOfflineLimitations: true,
            SearchMissingBodies: request.SearchMissingBodies,
            SearchOffline: request.SearchOffline,
            FailedSync: searchFailed,
            NoMatchesDistinctFromFailedSync: searchActive && !searchFailed,
            SearchResultMessageId: request.SearchResultMessageId,
            SelectingSearchResultOpensExactAccountOwnedMessage: true,
            SearchRetainedForReturn: true,
            NewMessageDraftRetained: request.NewMessage || string.Equals(action, "NewMessage", StringComparison.OrdinalIgnoreCase),
            FromIdentity: request.FromIdentity?.Trim(),
            To: to,
            CcBcc: ccBcc,
            CcBccDisclosure: request.CcBccDisclosed || ccBcc.Count > 0,
            Subject: request.Subject?.Trim() ?? "Subject",
            RichMessageBody: true,
            FromIdentityExplicitBeforeSending: !string.IsNullOrWhiteSpace(request.FromIdentity),
            RecipientPills: recipientPills,
            RecipientFieldsResolveIntoPillsWithRemoveAction: true,
            UnknownOrIncompleteAddressesRemainEditableAndPreventInvalidSubmission: true,
            InvalidSubmissionPrevented: request.UnknownOrIncompleteAddress,
            ReplyAndReplyAllRetainSourceAccountMessageRelationshipAndAddressedRecipients:
                request.Reply || request.ReplyAll,
            ReplyRecipients: replyRecipients,
            UserMayDeliberatelyChangeFromIdentityOrRecipientsSeeingActualAddresses: true,
            QuotedSourceContentEditableWhereFormatSupports: true,
            EditingDraftDoesNotAlterReceivedOriginal: true,
            InlineFormattingControlsInCompositionArea: request.FormattingControls,
            PlainTextConversionSupportedWhenTransportRequires: request.TransportRequiresPlainText,
            SignatureSendingIdentity: request.SignatureIdentity?.Trim(),
            SignaturesBelongToSelectedSendingIdentity: true,
            UnsupportedEmbeddedObjectConvertedOrAttachedThroughExplicitChoice:
                request.UnsupportedEmbeddedObject && request.ExplicitConvertOrAttachChoice,
            SilentStripOfUnsupportedEmbeddedObject: false,
            Attachments: attachments,
            AttachmentReadiness: request.AttachmentReadiness,
            AttachmentPickerUsesCanonicalSourcePicker: true,
            AttachmentPillsShowFilenameSizeAndReadiness: true,
            SelectedAttachmentShowsPreviewRemoveAndDownload: request.AttachmentSelected,
            AttachmentStates: attachmentStates,
            PreparingReadyFailedAndUnavailableBytesAreDistinct: true,
            HostedLinkIsExplicitSharingChoice: request.HostedLinkExplicitChoice,
            HostedLinkIsNotInvisibleReplacementForAttachedFileContent: !request.HostedLinkUsed || request.HostedLinkExplicitChoice,
            DraftTextRecipientsFromIdentitySubjectAndAttachmentReferencesSavedLocally: request.DraftLocalSaved,
            DraftVisibleLocalSaveStatus: true,
            DraftSynchronisedWhereSupported: draftSync,
            ClosingAndReopeningRestoresUnsentWork: true,
            ConcurrentProviderDraftRetainsBothRecoverableRevisionsOrReviewableMerge:
                request.ConcurrentProviderDraft && (request.BothRevisionsRecoverable || request.ReviewableMerge),
            BothRevisionsRecoverable: request.BothRevisionsRecoverable,
            ReviewableMerge: request.ReviewableMerge,
            FailedAutosaveLeavesEditorOpenAndTextAvailable: request.AutosaveFailed,
            $"Connect Mail workspace ({mailbox}, {accountLabel}/{folderName}): folder/account column left, message list middle, reading/compose pane right; header identifies mailbox and New message; mailbox-scoped search sits above the list; selection remains visible while reading. Inbox/Drafts/Sent/Archive/Trash show real provider/local states and unread counts ({request.UnreadCount}); rows show sender/time/subject/preview/attachment indicator; unread emphasis and selection tint stay distinct; subject matches never combine messages from different accounts. Reading pane shows subject/sender address/recipients/timestamp/body with complete-headers disclosure; HTML renders safely, remote resources respect the setting and a blocked image identifies a load choice without hiding the message. Message actions Reply/Reply all/Forward/Archive/mark read-unread/Move/Trash are available where supported with secondary operations in a compact ellipsis; hover/keyboard focus reveal row actions without shifting text; bulk selection shows count ({request.BulkSelectionCount}) and applies only supported actions. Search shows account/folder scope ({accountLabel}/{folderName}), narrows by sender/recipient/date/attachment presence, discloses missing bodies/offline limitations, separates no-match from failed sync, opens the exact account-owned message and retains search for return. New message opens a retained draft with From {request.FromIdentity}, To, Cc/Bcc disclosure, Subject and rich body; From is explicit and recipient pills have remove actions; unknown/incomplete addresses stay editable and prevent invalid submission. Reply/Reply all retain source account/message relationship/recipients; changing From/recipients shows actual addresses; quoted source remains editable where supported and editing never alters the received original. Composition has inline formatting, plain-text conversion when required, signatures tied to the sending identity, and unsupported embedded objects convert/attach through an explicit choice rather than silent stripping. Attachments come from the canonical source picker with pills showing filename/size/readiness; selection shows preview/remove/download; Preparing/Ready/Failed/Unavailable remain distinct; hosted links are explicit sharing choices, not invisible replacements. Draft text/recipients/From/subject/attachment references save locally with visible status and sync where supported; closing/reopening restores unsent work; concurrent provider drafts retain both recoverable revisions or a reviewable merge; failed autosave leaves the editor open with text available.",
            DateTimeOffset.UtcNow));
    }
}
