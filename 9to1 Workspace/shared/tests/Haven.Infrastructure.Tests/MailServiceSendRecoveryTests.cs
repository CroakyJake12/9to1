using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class MailServiceSendRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedSendCommitsItsReceiptDespiteLateCancellationAndRestart(bool needsProviderDraft)
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var draft = fixture.Draft() with { DraftId = needsProviderDraft ? null : "provider-draft" };
        fixture.Provider.Send = (_, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult(new MailOperationResult(true, "Accepted.", ProviderId: "accepted-message"));
        };

        var result = await fixture.Service().SendAsync(draft, cancellation.Token);

        Assert.True(result.Succeeded);
        var stored = await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None);
        Assert.Equal(MailDraftPersistenceState.Sent, stored?.PersistenceState);
        Assert.Equal("accepted-message", stored?.SendReceiptId);
        var replay = await fixture.Service().SendAsync(draft, CancellationToken.None);
        Assert.True(replay.Succeeded);
        Assert.Equal("accepted-message", replay.ProviderId);
        Assert.Equal(1, fixture.Provider.SendCalls);
        Assert.Equal(needsProviderDraft ? 1 : 0, fixture.Provider.SaveCalls);
        Assert.Empty(await fixture.Service().GetDraftsAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(MailFailureKind.Offline)]
    [InlineData(MailFailureKind.ProviderError)]
    public async Task AmbiguousFailureSurvivesRestartAndBlocksSendAutosaveAndDiscard(MailFailureKind failure)
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        fixture.Provider.Send = (_, _) => Task.FromResult(new MailOperationResult(false, "Ambiguous provider response.", failure));

        var result = await fixture.Service().SendAsync(draft, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(MailFailureKind.SendUnconfirmed, result.FailureKind);
        Assert.Equal(MailDraftPersistenceState.SendUnconfirmed, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.PersistenceState);
        var before = await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId));
        var restored = fixture.Service();
        var replay = await restored.SendAsync(draft, CancellationToken.None);
        var autosave = await restored.SaveDraftAsync(draft with { Body = "later unsaved edits" }, CancellationToken.None);
        var discard = await restored.DiscardDraftAsync(draft.LocalId, CancellationToken.None);

        Assert.All(new[] { replay, autosave, discard }, blocked =>
        {
            Assert.False(blocked.Succeeded);
            Assert.Equal(MailFailureKind.SendUnconfirmed, blocked.FailureKind);
        });
        Assert.Equal(1, fixture.Provider.SendCalls);
        Assert.Equal(0, fixture.Provider.SaveCalls);
        Assert.Equal(0, fixture.Provider.DeleteCalls);
        Assert.Equal(draft.Body, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.Body);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId)));
    }

    [Fact]
    public async Task CancellationDuringSubmissionKeepsUnconfirmedDraftAndCannotResubmitAfterRestart()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var draft = fixture.Draft();
        fixture.Provider.Send = (_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<MailOperationResult>(token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service().SendAsync(draft, cancellation.Token));

        var stored = await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None);
        Assert.Equal(MailDraftPersistenceState.SendUnconfirmed, stored?.PersistenceState);
        Assert.Equal(draft.Body, stored?.Body);
        Assert.Equal(MailFailureKind.SendUnconfirmed,
            (await fixture.Service().SendAsync(draft, CancellationToken.None)).FailureKind);
        Assert.Equal(1, fixture.Provider.SendCalls);
    }

    [Fact]
    public async Task ProviderExceptionAfterSubmissionKeepsUnconfirmedStatusInsteadOfRetryableFailure()
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        fixture.Provider.Send = (_, _) => Task.FromException<MailOperationResult>(new TimeoutException("No acknowledgement."));

        var result = await fixture.Service().SendAsync(draft, CancellationToken.None);

        Assert.Equal(MailFailureKind.SendUnconfirmed, result.FailureKind);
        Assert.Equal(MailDraftPersistenceState.SendUnconfirmed, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.PersistenceState);
        Assert.Equal(MailFailureKind.SendUnconfirmed,
            (await fixture.Service().SendAsync(draft, CancellationToken.None)).FailureKind);
        Assert.Equal(1, fixture.Provider.SendCalls);
    }

    [Theory]
    [InlineData(MailFailureKind.NotConnected)]
    [InlineData(MailFailureKind.ReconnectRequired)]
    [InlineData(MailFailureKind.PermissionDenied)]
    [InlineData(MailFailureKind.InvalidRequest)]
    public async Task DefiniteProviderRejectionKeepsDraftEditableAndAllowsAnExplicitRetry(MailFailureKind failure)
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        fixture.Provider.Send = (_, _) => Task.FromResult(new MailOperationResult(false, "Request rejected.", failure));
        var service = fixture.Service();

        var rejected = await service.SendAsync(draft, CancellationToken.None);

        Assert.Equal(failure, rejected.FailureKind);
        Assert.Equal(MailDraftPersistenceState.SendFailed, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.PersistenceState);
        var edited = draft with { Body = "reviewed correction" };
        Assert.True((await service.SaveDraftAsync(edited, CancellationToken.None)).Succeeded);
        fixture.Provider.Send = (_, _) => Task.FromResult(new MailOperationResult(true, "Accepted.", ProviderId: "accepted-after-correction"));
        Assert.True((await service.SendAsync(edited, CancellationToken.None)).Succeeded);
        Assert.Equal(2, fixture.Provider.SendCalls);
        Assert.Equal("reviewed correction", (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.Body);
    }

    [Fact]
    public async Task ConcurrentSendAndQueuedAutosaveRecheckTheTerminalReceipt()
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Provider.Send = async (_, _) =>
        {
            entered.TrySetResult(true);
            await release.Task;
            return new(true, "Accepted.", ProviderId: "accepted-once");
        };
        var service = fixture.Service();
        var first = service.SendAsync(draft, CancellationToken.None);
        Task<MailOperationResult>? repeated = null;
        Task<MailOperationResult>? autosave = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            repeated = service.SendAsync(draft, CancellationToken.None);
            autosave = service.SaveDraftAsync(draft with { Body = "stale autosave" }, CancellationToken.None);
            Assert.False(repeated.IsCompleted);
            Assert.False(autosave.IsCompleted);
        }
        finally { release.TrySetResult(true); }

        Assert.True((await first).Succeeded);
        Assert.True((await repeated!).Succeeded);
        Assert.False((await autosave!).Succeeded);
        Assert.Equal(1, fixture.Provider.SendCalls);
        Assert.Equal(0, fixture.Provider.SaveCalls);
        var saved = await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None);
        Assert.Equal(MailDraftPersistenceState.Sent, saved?.PersistenceState);
        Assert.Equal(draft.Body, saved?.Body);
        Assert.Equal("accepted-once", saved?.SendReceiptId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptWriteFailureReconcilesCommittedSentOrPreservesSubmissionFence(bool commitBeforeFailure)
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        var faulty = new WriteFaultStore(fixture.Reopen(), MailDraftPersistenceState.Sent, commitBeforeFailure);

        var result = await fixture.Service(faulty).SendAsync(draft, CancellationToken.None);

        var retained = await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None);
        Assert.Equal(commitBeforeFailure, result.Succeeded);
        Assert.Equal(commitBeforeFailure ? MailDraftPersistenceState.Sent : MailDraftPersistenceState.SendUnconfirmed,
            retained?.PersistenceState);
        Assert.Equal("accepted-message", retained?.SendReceiptId);
        var replay = await fixture.Service().SendAsync(draft, CancellationToken.None);
        Assert.Equal(commitBeforeFailure, replay.Succeeded);
        if (!commitBeforeFailure)
        {
            Assert.Equal(MailFailureKind.SendUnconfirmed, result.FailureKind);
            Assert.Contains("provider accepted", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(MailFailureKind.SendUnconfirmed, replay.FailureKind);
        }
        Assert.Equal(1, fixture.Provider.SendCalls);
    }

    [Fact]
    public async Task FailureToPersistSendingPreventsProviderSubmission()
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        var faulty = new WriteFaultStore(fixture.Reopen(), MailDraftPersistenceState.Sending, false);

        var result = await fixture.Service(faulty).SendAsync(draft, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, fixture.Provider.SendCalls);
        Assert.Equal(MailDraftPersistenceState.SendFailed, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.PersistenceState);
    }

    [Fact]
    public async Task CancellationBeforeSubmissionDoesNotCreateAnUnconfirmedSend()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var draft = fixture.Draft() with { DraftId = null };
        fixture.Provider.Save = (_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<MailOperationResult>(token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service().SendAsync(draft, cancellation.Token));

        Assert.Equal(0, fixture.Provider.SendCalls);
        Assert.Equal(MailDraftPersistenceState.Saving, (await fixture.Reopen().GetAsync(draft.LocalId, CancellationToken.None))?.PersistenceState);
        fixture.Provider.Save = (_, _) => Task.FromResult(new MailOperationResult(true, "Saved.", ProviderId: "provider-draft"));
        Assert.True((await fixture.Service().SendAsync(draft, CancellationToken.None)).Succeeded);
        Assert.Equal(1, fixture.Provider.SendCalls);
    }

    [Fact]
    public async Task LegacySendingMarkerCannotBeAutomaticallyResubmittedOrErased()
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft() with { PersistenceState = MailDraftPersistenceState.Sending };
        await fixture.Reopen().UpsertAsync(draft, CancellationToken.None);
        var before = await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId));
        var service = fixture.Service();

        Assert.Equal(MailFailureKind.SendUnconfirmed, (await service.SendAsync(draft, CancellationToken.None)).FailureKind);
        Assert.Equal(MailFailureKind.SendUnconfirmed, (await service.SaveDraftAsync(draft, CancellationToken.None)).FailureKind);
        Assert.Equal(MailFailureKind.SendUnconfirmed, (await service.DiscardDraftAsync(draft.LocalId, CancellationToken.None)).FailureKind);

        Assert.Equal(0, fixture.Provider.SendCalls);
        Assert.Equal(0, fixture.Provider.SaveCalls);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SentReceiptCannotBeErasedOrClaimThatChangedContentWasSent(bool changeAccount)
    {
        using var fixture = new Fixture();
        var draft = fixture.Draft();
        var service = fixture.Service();
        Assert.True((await service.SendAsync(draft, CancellationToken.None)).Succeeded);
        var before = await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId));
        var changed = changeAccount ? draft with { AccountId = Guid.NewGuid() } : draft with { Body = "different body" };

        Assert.False((await service.SendAsync(changed, CancellationToken.None)).Succeeded);
        Assert.False((await service.SaveDraftAsync(changed, CancellationToken.None)).Succeeded);
        Assert.False((await service.DiscardDraftAsync(draft.LocalId, CancellationToken.None)).Succeeded);

        Assert.Equal(1, fixture.Provider.SendCalls);
        Assert.Equal(0, fixture.Provider.SaveCalls);
        Assert.Equal(0, fixture.Provider.DeleteCalls);
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.DraftPath(draft.LocalId)));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "HavenNativeMailSendTests", Guid.NewGuid().ToString("N"));
        private readonly Guid _accountId = Guid.NewGuid();
        internal RecordingProvider Provider { get; } = new();
        internal FileMailDraftStore Reopen() => new(new TestPaths(_root));
        internal string DraftPath(Guid id) => Path.Combine(_root, "MailDrafts", id.ToString("N") + ".json");
        internal MailDraft Draft() => new(_accountId, "provider-draft", MailResponseKind.New, null, null,
            [new MailAddress("Test recipient", "recipient@example.test")], [], [], "Test subject", "reviewed body", false,
            [new MailDraftAttachment("note.txt", "text/plain", [1, 2, 3])], LocalId: Guid.NewGuid());
        internal MailService Service(IMailDraftStore? store = null)
        {
            var now = DateTimeOffset.UtcNow;
            var account = new CalendarAccount(_accountId, CalendarProviderKind.Google, "Fixture account", "sender@example.test",
                CalendarSyncStatus.Ready, null, now, now, now);
            return new MailService(new AccountRepository(account), new MailProviderRegistry([Provider]), store ?? Reopen());
        }
        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class WriteFaultStore(IMailDraftStore inner, MailDraftPersistenceState failureState, bool commitBeforeFailure) : IMailDraftStore
    {
        public Task<IReadOnlyList<MailDraft>> GetAllAsync(CancellationToken cancellationToken) => inner.GetAllAsync(cancellationToken);
        public Task<MailDraft?> GetAsync(Guid id, CancellationToken cancellationToken) => inner.GetAsync(id, cancellationToken);
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => inner.DeleteAsync(id, cancellationToken);
        public async Task UpsertAsync(MailDraft draft, CancellationToken cancellationToken)
        {
            if (draft.PersistenceState != failureState)
            {
                await inner.UpsertAsync(draft, cancellationToken);
                return;
            }
            if (commitBeforeFailure) await inner.UpsertAsync(draft, cancellationToken);
            throw new IOException("Controlled local receipt failure.");
        }
    }

    private sealed class TestPaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }

    private sealed class RecordingProvider : IMailProvider
    {
        internal int SendCalls { get; private set; }
        internal int SaveCalls { get; private set; }
        internal int DeleteCalls { get; private set; }
        internal Func<MailDraft, CancellationToken, Task<MailOperationResult>> Send { get; set; } =
            (_, _) => Task.FromResult(new MailOperationResult(true, "Accepted.", ProviderId: "accepted-message"));
        internal Func<MailDraft, CancellationToken, Task<MailOperationResult>> Save { get; set; } =
            (_, _) => Task.FromResult(new MailOperationResult(true, "Saved.", ProviderId: "provider-draft"));
        public CalendarProviderKind Kind => CalendarProviderKind.Google;
        public MailProviderCapabilities Capabilities => MailProviderCapabilities.Drafts | MailProviderCapabilities.Send | MailProviderCapabilities.Attachments;
        public IReadOnlyCollection<string> RequiredScopes => [];
        public Task<MailOperationResult> SaveDraftAsync(MailDraft draft, CancellationToken cancellationToken) { SaveCalls++; return Save(draft, cancellationToken); }
        public Task<MailOperationResult> SendAsync(MailDraft draft, CancellationToken cancellationToken) { SendCalls++; return Send(draft, cancellationToken); }
        public Task<MailOperationResult> DeleteDraftAsync(Guid accountId, string draftId, CancellationToken cancellationToken)
        {
            DeleteCalls++;
            return Task.FromResult(new MailOperationResult(true, "Deleted."));
        }
        public Task<MailOperationResult> CheckAccessAsync(Guid accountId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(Guid accountId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailPage> GetMessagesAsync(MailQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MailMessage> GetMessageAsync(Guid accountId, string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<MailMessage>> GetThreadAsync(Guid accountId, string threadId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> DownloadAttachmentAsync(Guid accountId, string messageId, string attachmentId, CancellationToken cancellationToken) => throw new NotSupportedException();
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
    }

    private sealed class AccountRepository(CalendarAccount account) : IPlannerRepository
    {
        public Task<IReadOnlyList<CalendarAccount>> GetCalendarAccountsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<CalendarAccount>>([account]);
        }
        public Task EnsureDefaultsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerCollection>> GetCollectionsAsync(bool includeArchived, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertCollectionAsync(PlannerCollection collection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ArchiveCollectionAsync(Guid id, bool archived, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PlannerTask?> GetTaskAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerTask>> GetTasksAsync(PlannerTaskQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertTaskAsync(PlannerTask task, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CompleteTaskAsync(Guid id, DateTimeOffset completedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteTaskAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerTaskCompletion>> GetCompletionHistoryAsync(Guid taskId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerCalendar>> GetCalendarsAsync(bool visibleOnly, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertCalendarAsync(PlannerCalendar calendar, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerEvent>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, Guid? calendarId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PlannerEvent?> GetEventAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertEventAsync(PlannerEvent plannerEvent, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteEventAsync(Guid id, DateTimeOffset deletedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpsertCalendarAccountAsync(CalendarAccount item, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<CalendarConflict>> GetUnresolvedConflictsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ResolveConflictAsync(Guid id, CalendarConflictResolution resolution, DateTimeOffset resolvedAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlannerReminder>> GetDueRemindersAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkReminderDeliveredAsync(PlannerReminder reminder, DateTimeOffset deliveredAt, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ApplyProposalAsync(PlannerChangeProposal proposal, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
