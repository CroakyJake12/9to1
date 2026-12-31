using Haven.Application;

namespace Haven.Desktop.ViewModels;

public sealed partial class MailPageViewModel
{
    internal Task RestoreLatestDraftAsync() => RestoreDraftAsync(null);

    internal async Task<IReadOnlyList<MailDraft>> LocalDraftsAsync()
    {
        var account = SelectedAccount;
        var drafts = await _mail.GetDraftsAsync(_lifetime.Token);
        return drafts.Where(item => item.AccountId == account?.AccountId)
            .OrderByDescending(item => item.UpdatedAt).ToArray();
    }

    internal async Task RestoreDraftAsync(Guid? id)
    {
        var account = SelectedAccount;
        if (account is null || IsComposeOpen || !CanEditCompose) return;
        var generation = ComposeGeneration;

        var drafts = await LocalDraftsAsync();
        var draft = id is null ? SelectLatestDraftForAccount(drafts, account.AccountId)
            : drafts.FirstOrDefault(item => item.LocalId == id);
        if (draft is null || !CanPublishCompose(generation) || IsComposeOpen || SelectedAccount != account) return;

        InvalidateComposeCallbacks();
        CancelDraftAutosave();
        _composeLocalDraftId = draft.LocalId == Guid.Empty ? Guid.NewGuid() : draft.LocalId;
        _composeDraftId = draft.ProviderDraftId;
        _composeResponseKind = draft.ResponseKind;
        _composeSourceMessageId = draft.SourceMessageId;
        _composeThreadId = draft.ThreadId;
        ComposeTo = string.Join("; ", draft.To.Select(item => item.Address));
        ComposeCc = string.Join("; ", draft.Cc.Select(item => item.Address));
        ComposeBcc = string.Join("; ", draft.Bcc.Select(item => item.Address));
        ComposeSubject = draft.Subject;
        ComposeHtmlBody = draft.IsHtml ? draft.Body : string.Empty;
        ComposeBody = draft.IsHtml ? ToPlainText(draft.Body) : draft.Body;

        ComposeAttachments.Clear();
        foreach (var attachment in draft.Attachments)
            ComposeAttachments.Add(new MailComposeAttachmentItem(
                attachment.FileName, attachment.ContentType, attachment.Content));

        _draftRevision = draft.UpdatedAt;
        SendUnconfirmed = draft.PersistenceState is MailDraftPersistenceState.Sending or MailDraftPersistenceState.SendUnconfirmed;
        IsComposeOpen = true;
        ComposeStatus = DescribeRecoveredDraft(draft);
    }

    internal static string DescribeRecoveredDraft(MailDraft draft) => draft.PersistenceState switch
    {
        MailDraftPersistenceState.Sending or MailDraftPersistenceState.SendUnconfirmed =>
            "Recovered draft - send status is unconfirmed. Check Sent; another submission is blocked until the previous send is reconciled.",
        MailDraftPersistenceState.SaveFailed or MailDraftPersistenceState.SendFailed =>
            "Recovered draft - previous provider action did not complete",
        MailDraftPersistenceState.Saving or MailDraftPersistenceState.Unsaved =>
            "Recovered on this device. Mailbox sync has not been confirmed.",
        _ => "Recovered saved draft"
    };

    internal static MailDraft? SelectLatestDraftForAccount(IEnumerable<MailDraft> drafts, Guid accountId) => drafts
        .Where(item => item.AccountId == accountId)
        .OrderByDescending(item => item.UpdatedAt ?? DateTimeOffset.MinValue)
        .ThenBy(item => item.LocalId)
        .FirstOrDefault();

    private static string ToPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var withoutTags = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
        return System.Net.WebUtility.HtmlDecode(withoutTags).Trim();
    }
}
