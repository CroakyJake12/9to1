using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Tests;

public sealed class MailComposeSendCustodyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OutstandingSendFencesComposeInputsAndCommandsUntilItsActualResult(bool accepted)
    {
        var mail = new ControlledMail();
        using var viewModel = new MailPageViewModel(mail, new ControlledModels());
        Compose(viewModel, "Reviewed subject", "Reviewed body");
        viewModel.SetComposeRichBody("<p>Reviewed body</p>", "Reviewed body");
        viewModel.AddComposeAttachment("reviewed.txt", "text/plain", [1, 2, 3]);
        var attachment = Assert.Single(viewModel.ComposeAttachments);
        var originalAccount = viewModel.SelectedAccount;
        var callbacksBeforeSend = viewModel.ComposeGeneration;

        var sending = viewModel.ConfirmSendCommand.ExecuteAsync();
        try
        {
            await mail.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(viewModel.IsComposeSending);
            Assert.False(viewModel.CanEditCompose);
            Assert.False(viewModel.ComposeCommand.CanExecute(null));
            Assert.False(viewModel.ReplyCommand.CanExecute(null));
            Assert.False(viewModel.SaveDraftCommand.CanExecute(null));
            Assert.False(viewModel.DiscardDraftCommand.CanExecute(null));
            Assert.False(viewModel.CanPublishCompose(callbacksBeforeSend));

            viewModel.ComposeBody = "late body";
            viewModel.ComposeSubject = "late subject";
            viewModel.ComposeTo = "later@example.test";
            viewModel.ComposeCc = "cc@example.test";
            viewModel.ComposeBcc = "bcc@example.test";
            viewModel.SelectedAccount = mail.Accounts[1];
            viewModel.SetComposeRichBody("<p>late HTML</p>", "late HTML");
            viewModel.AddComposeAttachment("late.txt", "text/plain", [9]);
            viewModel.RemoveComposeAttachmentCommand.Execute(attachment);
            viewModel.ComposeCommand.Execute(null);
            viewModel.ReplyCommand.Execute(null);
            viewModel.ReplyAllCommand.Execute(null);
            viewModel.ForwardCommand.Execute(null);
            viewModel.CloseComposeCommand.Execute(null);
            viewModel.RequestSendCommand.Execute(null);
            await viewModel.CloseComposeSafelyAsync();
            await viewModel.SaveDraftNowAsync();
            await viewModel.DiscardDraftCommand.ExecuteAsync();
            await viewModel.DraftWithAiCommand.ExecuteAsync();
            viewModel.NotifyComposeChanged();

            Assert.True(viewModel.IsComposeOpen);
            Assert.False(viewModel.IsSendConfirmationOpen);
            Assert.Equal("Reviewed body", viewModel.ComposeBody);
            Assert.Equal("<p>Reviewed body</p>", viewModel.ComposeHtmlBody);
            Assert.Equal("Reviewed subject", viewModel.ComposeSubject);
            Assert.Equal("recipient@example.test", viewModel.ComposeTo);
            Assert.Empty(viewModel.ComposeCc);
            Assert.Empty(viewModel.ComposeBcc);
            Assert.Same(originalAccount, viewModel.SelectedAccount);
            Assert.Same(attachment, Assert.Single(viewModel.ComposeAttachments));
            Assert.Empty(mail.SavedDrafts);
            Assert.Equal(0, mail.DiscardCalls);
            Assert.Equal(1, mail.SendCalls);
            Assert.Equal("<p>Reviewed body</p>", mail.SubmittedDraft?.Body);
        }
        finally
        {
            mail.SendResult.TrySetResult(accepted
                ? new(true, "Message sent.", ProviderId: "receipt")
                : new(false, "Send status is unconfirmed; another submission is blocked.", MailFailureKind.SendUnconfirmed));
            await sending;
        }

        Assert.False(viewModel.IsComposeSending);
        Assert.True(viewModel.CanEditCompose);
        Assert.True(viewModel.ComposeCommand.CanExecute(null));
        Assert.False(viewModel.CanPublishCompose(callbacksBeforeSend));
        if (accepted)
        {
            Assert.False(viewModel.IsComposeOpen);
            Assert.Empty(viewModel.ComposeBody);
            Assert.Empty(viewModel.ComposeAttachments);
        }
        else
        {
            Assert.True(viewModel.IsComposeOpen);
            Assert.Equal("Reviewed body", viewModel.ComposeBody);
            Assert.Same(attachment, Assert.Single(viewModel.ComposeAttachments));
            Assert.Contains("unconfirmed", viewModel.ComposeStatus, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(MailDraftPersistenceState.Sending)]
    [InlineData(MailDraftPersistenceState.SendUnconfirmed)]
    [InlineData(MailDraftPersistenceState.Saving)]
    public async Task InterruptedSendReportsTheRetainedStateAndUnlocksWithoutClearingText(MailDraftPersistenceState state)
    {
        var mail = new ControlledMail();
        using var viewModel = new MailPageViewModel(mail, new ControlledModels());
        Compose(viewModel, "Reviewed subject", "Reviewed body");
        var sending = viewModel.ConfirmSendCommand.ExecuteAsync();
        await mail.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        mail.RetainedDraft = mail.SubmittedDraft! with { PersistenceState = state };

        mail.SendResult.TrySetException(new OperationCanceledException("Controlled provider interruption."));
        await sending;

        Assert.False(viewModel.IsComposeSending);
        Assert.True(viewModel.IsComposeOpen);
        Assert.Equal("Reviewed body", viewModel.ComposeBody);
        if (state is MailDraftPersistenceState.Sending or MailDraftPersistenceState.SendUnconfirmed)
        {
            Assert.Contains("unconfirmed", viewModel.ComposeStatus, StringComparison.Ordinal);
            Assert.Contains("blocked", viewModel.ComposeStatus, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("interrupted", viewModel.ComposeStatus, StringComparison.Ordinal);
            Assert.DoesNotContain("unconfirmed", viewModel.ComposeStatus, StringComparison.Ordinal);
            Assert.DoesNotContain("blocked", viewModel.ComposeStatus, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task EarlierSaveCannotPublishItsDraftIdentityIntoTheNextComposeAfterSend()
    {
        var mail = new ControlledMail();
        var saveResult = new TaskCompletionSource<MailOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        mail.Save = _ => saveResult.Task;
        using var viewModel = new MailPageViewModel(mail, new ControlledModels());
        Compose(viewModel, "First subject", "First body");
        var saving = viewModel.SaveDraftNowAsync();
        var oldDraft = Assert.Single(mail.SavedDrafts);
        var sending = viewModel.ConfirmSendCommand.ExecuteAsync();
        await mail.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        mail.SendResult.TrySetResult(new(true, "Message sent.", ProviderId: "receipt"));
        await sending;
        Compose(viewModel, "Next subject", "Next body");

        saveResult.TrySetResult(new(true, "Old draft saved.", ProviderId: "old-provider-draft", LocalDraftId: oldDraft.LocalId));
        await saving;

        Assert.True(viewModel.IsComposeOpen);
        Assert.Equal("Next subject", viewModel.ComposeSubject);
        Assert.Equal("Next body", viewModel.ComposeBody);
        Assert.Equal("New message", viewModel.ComposeStatus);
        mail.Save = draft => Task.FromResult(new MailOperationResult(true, "New draft saved.", LocalDraftId: draft.LocalId));
        await viewModel.SaveDraftNowAsync();
        var newDraft = mail.SavedDrafts.Last();
        Assert.NotEqual(oldDraft.LocalId, newDraft.LocalId);
        Assert.Null(newDraft.DraftId);
        Assert.Equal("Next body", newDraft.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierRecoveryCannotReplaceAComposeDuringOrAfterItsSend(bool releaseAfterSend)
    {
        var mail = new ControlledMail();
        using var viewModel = new MailPageViewModel(mail, new ControlledModels());
        var recovered = new MailDraft(mail.Accounts[0].AccountId, "old-draft", MailResponseKind.New, null, null,
            [new MailAddress("", "old@example.test")], [], [], "Older saved subject", "Older saved body", false,
            [new MailDraftAttachment("old.txt", "text/plain", [9])], LocalId: Guid.NewGuid());
        var recoveryResult = new TaskCompletionSource<IReadOnlyList<MailDraft>>(TaskCreationOptions.RunContinuationsAsynchronously);
        mail.Drafts = () => recoveryResult.Task;
        var restoring = viewModel.RestoreLatestDraftAsync();
        Compose(viewModel, "Reviewed subject", "Reviewed body");
        var sending = viewModel.ConfirmSendCommand.ExecuteAsync();
        await mail.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (releaseAfterSend)
        {
            mail.SendResult.TrySetResult(new(true, "Message sent.", ProviderId: "receipt"));
            await sending;
        }

        recoveryResult.TrySetResult([recovered]);
        await restoring;

        if (releaseAfterSend)
        {
            Assert.False(viewModel.IsComposeOpen);
            Assert.Empty(viewModel.ComposeBody);
        }
        else
        {
            Assert.True(viewModel.IsComposeSending);
            Assert.Equal("Reviewed body", viewModel.ComposeBody);
        }
        Assert.Empty(viewModel.ComposeAttachments);
        mail.SendResult.TrySetResult(new(true, "Message sent.", ProviderId: "receipt"));
        await sending;
        Assert.False(viewModel.IsComposeOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierAiReplyCannotReplaceTheSendingOrNextCompose(bool releaseAfterSend)
    {
        var mail = new ControlledMail();
        var models = new ControlledModels();
        using var viewModel = new MailPageViewModel(mail, models);
        Compose(viewModel, "Reviewed subject", "Reviewed body");
        var drafting = viewModel.DraftWithAiCommand.ExecuteAsync();
        await models.CompletionEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var sending = viewModel.ConfirmSendCommand.ExecuteAsync();
        await mail.SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (releaseAfterSend)
        {
            mail.SendResult.TrySetResult(new(true, "Message sent.", ProviderId: "receipt"));
            await sending;
            Compose(viewModel, "Next subject", "Next body");
        }

        models.CompletionResult.TrySetResult("Late AI reply");
        await drafting;

        Assert.Equal(releaseAfterSend ? "Next body" : "Reviewed body", viewModel.ComposeBody);
        Assert.Equal(releaseAfterSend ? "Next subject" : "Reviewed subject", viewModel.ComposeSubject);
        Assert.True(viewModel.IsComposeOpen);
        Assert.Equal("Late AI reply", viewModel.AiText);
        mail.SendResult.TrySetResult(new(true, "Message sent.", ProviderId: "receipt"));
        await sending;
        if (releaseAfterSend) Assert.Equal("Next body", viewModel.ComposeBody);
    }

    private static void Compose(MailPageViewModel viewModel, string subject, string body)
    {
        viewModel.ComposeCommand.Execute(null);
        viewModel.ComposeTo = "recipient@example.test";
        viewModel.ComposeSubject = subject;
        viewModel.ComposeBody = body;
    }

    private sealed class ControlledModels : IProviderModelClient
    {
        internal TaskCompletionSource<bool> CompletionEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<string> CompletionResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([new("fixture-model", 0, "fixture", "small", "test", new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UnixEpoch)]);
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken)
        {
            CompletionEntered.TrySetResult(true);
            return CompletionResult.Task;
        }
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ControlledMail : IMailService
    {
        internal IReadOnlyList<MailAccount> Accounts { get; } =
        [
            new(Guid.NewGuid(), CalendarProviderKind.Google, "First fixture", "first@example.test", MailProviderCapabilities.Drafts | MailProviderCapabilities.Send | MailProviderCapabilities.Attachments),
            new(Guid.NewGuid(), CalendarProviderKind.Microsoft, "Second fixture", "second@example.test", MailProviderCapabilities.Drafts | MailProviderCapabilities.Send | MailProviderCapabilities.Attachments)
        ];
        private readonly MailMessage _message = new("source", "thread", "internet-id", new("Sender", "sender@example.test"), [], [], [],
            "Incoming subject", "Incoming body", null, DateTimeOffset.UnixEpoch, true, false, false, [], []);
        internal TaskCompletionSource<bool> SendEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<MailOperationResult> SendResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MailDraft? SubmittedDraft { get; private set; }
        internal MailDraft? RetainedDraft { get; set; }
        internal int SendCalls { get; private set; }
        internal int DiscardCalls { get; private set; }
        internal List<MailDraft> SavedDrafts { get; } = [];
        internal Func<MailDraft, Task<MailOperationResult>> Save { get; set; } = draft => Task.FromResult(new MailOperationResult(true, "Draft saved.", LocalDraftId: draft.LocalId));
        internal Func<Task<IReadOnlyList<MailDraft>>> Drafts { get; set; } = () => Task.FromResult<IReadOnlyList<MailDraft>>([]);

        public Task<IReadOnlyList<MailAccount>> GetAccountsAsync(CancellationToken cancellationToken) => Task.FromResult(Accounts);
        public Task<MailOperationResult> CheckAccessAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(new MailOperationResult(true, "Fixture access."));
        public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MailFolder>>([]);
        public Task<MailPage> GetMessagesAsync(MailQuery query, CancellationToken cancellationToken) => Task.FromResult(new MailPage(
            [new(_message.Id, _message.ThreadId, _message.From, [], _message.Subject, _message.PlainTextBody, _message.ReceivedAt, true, false, false, false, [])], null, DateTimeOffset.UtcNow));
        public Task<MailMessage> GetMessageAsync(Guid accountId, string messageId, CancellationToken cancellationToken) => Task.FromResult(_message);
        public Task<IReadOnlyList<MailMessage>> GetThreadAsync(Guid accountId, string threadId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MailMessage>>([_message]);
        public Task<IReadOnlyList<MailDraft>> GetDraftsAsync(CancellationToken cancellationToken) => Drafts();
        public Task<MailOperationResult> SaveDraftAsync(MailDraft draft, CancellationToken cancellationToken)
        {
            SavedDrafts.Add(draft);
            return Save(draft);
        }
        public Task<MailOperationResult> SendAsync(MailDraft draft, CancellationToken cancellationToken)
        {
            SubmittedDraft = draft;
            SendCalls++;
            SendEntered.TrySetResult(true);
            return SendResult.Task;
        }
        public Task<MailOperationResult> DiscardDraftAsync(Guid localDraftId, CancellationToken cancellationToken)
        {
            DiscardCalls++;
            return Task.FromResult(new MailOperationResult(true, "Discarded."));
        }
        public Task<byte[]> DownloadAttachmentAsync(Guid accountId, string messageId, string attachmentId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailDraft?> GetDraftAsync(Guid localDraftId, CancellationToken cancellationToken) => Task.FromResult(RetainedDraft);
        public Task<MailOperationResult> DeleteDraftAsync(Guid accountId, string draftId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> ArchiveAsync(Guid accountId, string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> DeleteAsync(Guid accountId, string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> SetReadAsync(Guid accountId, string messageId, bool isRead, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> SetFlaggedAsync(Guid accountId, string messageId, bool isFlagged, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> CreateFolderAsync(Guid accountId, string displayName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> RenameFolderAsync(Guid accountId, string folderId, string displayName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> DeleteFolderAsync(Guid accountId, string folderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> MoveToFolderAsync(Guid accountId, string messageId, string folderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> SetSpamAsync(Guid accountId, string messageId, bool isSpam, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailOperationResult> SetImportantAsync(Guid accountId, string messageId, bool isImportant, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailBulkOperationResult> ExecuteBulkAsync(Guid accountId, IReadOnlyCollection<string> messageIds, MailBulkActionKind action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailBulkOperationResult> MoveMessagesToFolderAsync(Guid accountId, IReadOnlyCollection<string> messageIds, string folderId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
