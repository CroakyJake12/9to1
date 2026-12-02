using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Core.Forms;
using Haven.Infrastructure;

namespace Haven.Application.Tests;

public sealed class FormDataWriteRetryTests
{
    [Fact]
    public async Task Pending_operation_replays_after_target_revision_changes_and_service_restarts_without_rebasing_or_writing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await Fixture.CreateAsync(token);
        var operationID = Guid.NewGuid();
        var original = Assert.IsType<FormDataWriteAttempt>((await fixture.PrepareAsync(operationID, token)).Attempt);
        await fixture.Data.UpdateRecordAsync(fixture.TableID, fixture.RecordID,
            new Dictionary<Guid, DataScalarRecordValue> { [fixture.ColumnID] = Text("An independent edit") }, token);
        Assert.NotEqual(original.Operation.RevisionID, fixture.Data.Reference.RevisionID);
        var settingsBefore = await fixture.ReadSettingsAsync(token);
        var dataBefore = await fixture.ReadDataAsync(token);

        fixture.RestartForms();
        var replay = await fixture.PrepareAsync(operationID, token);

        Assert.True(replay.Success, replay.Code);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(replay.Attempt));
        Assert.Equal(FormsDataWriteStatus.Pending, replay.Attempt!.Status);
        Assert.Single((await fixture.Writes.ReadAsync(fixture.FormID, fixture.ResponseID, token)).Attempts);
        Assert.Equal(settingsBefore, await fixture.ReadSettingsAsync(token));
        Assert.Equal(dataBefore, await fixture.ReadDataAsync(token));
    }

    [Fact]
    public async Task Lost_data_acknowledgement_replays_the_original_operation_and_reconciles_the_committed_receipt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await Fixture.CreateAsync(token);
        var operationID = Guid.NewGuid();
        var original = Assert.IsType<FormDataWriteAttempt>((await fixture.PrepareAsync(operationID, token)).Attempt);
        // Fixture-only Data owner commit: cells and the matching receipt are persisted together.
        // Forms has not observed its acknowledgement when this service instance is replaced.
        await fixture.CommitDataFixtureAsync(original.Operation.Restore(), token);
        var dataAfterCommit = await fixture.ReadDataAsync(token);
        fixture.RestartForms();

        var pendingReplay = await fixture.PrepareAsync(operationID, token);

        Assert.True(pendingReplay.Success, pendingReplay.Code);
        Assert.Equal(original.Operation.PayloadSHA256, pendingReplay.Attempt!.Operation.PayloadSHA256);
        Assert.Equal(FormsDataWriteStatus.Pending, pendingReplay.Attempt.Status);
        Assert.Equal(dataAfterCommit, await fixture.ReadDataAsync(token));
        var reconciled = await fixture.Writes.ReconcileAsync(fixture.FormID, fixture.ResponseID, operationID, token);
        Assert.True(reconciled.Success, reconciled.Code);
        var confirmed = Assert.IsType<FormDataWriteAttempt>(reconciled.Attempt);
        Assert.Equal(FormsDataWriteStatus.Succeeded, confirmed.Status);
        Assert.Equal(operationID, confirmed.Receipt!.OperationID);
        var settingsAfterReconciliation = await fixture.ReadSettingsAsync(token);

        fixture.RestartForms();
        var confirmedReplay = await fixture.PrepareAsync(operationID, token);

        Assert.True(confirmedReplay.Success, confirmedReplay.Code);
        Assert.Equal(JsonSerializer.Serialize(confirmed), JsonSerializer.Serialize(confirmedReplay.Attempt));
        Assert.Equal(settingsAfterReconciliation, await fixture.ReadSettingsAsync(token));
        Assert.Equal(dataAfterCommit, await fixture.ReadDataAsync(token));
        Assert.Single((await fixture.Writes.ReadAsync(fixture.FormID, fixture.ResponseID, token)).Attempts);
        var workbook = (await fixture.Repository.LoadAsync(fixture.WorkbookID, token))!;
        Assert.Single(DataRecordMutationReceipts.Read(workbook));
        Assert.Equal("Submitted answer", DataTableIdentity.ReadCell(workbook, fixture.TableID, fixture.RecordID, fixture.ColumnID)!.Value);
    }

    [Theory]
    [InlineData("workbook")]
    [InlineData("table")]
    [InlineData("record")]
    public async Task Reusing_an_operation_id_for_another_target_refuses_without_changing_the_journal(string changedTarget)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await Fixture.CreateAsync(token);
        var operationID = Guid.NewGuid();
        Assert.True((await fixture.PrepareAsync(operationID, token)).Success);
        var settingsBefore = await fixture.ReadSettingsAsync(token);
        var dataBefore = await fixture.ReadDataAsync(token);

        var result = await fixture.Writes.PrepareAsync(fixture.FormID, fixture.ResponseID,
            changedTarget == "workbook" ? Guid.NewGuid() : fixture.WorkbookID,
            changedTarget == "table" ? Guid.NewGuid() : fixture.TableID,
            changedTarget == "record" ? Guid.NewGuid() : fixture.RecordID, operationID, token);

        Assert.False(result.Success);
        Assert.Equal("DataOperationConflict", result.Code);
        Assert.Null(result.Attempt);
        Assert.Equal(settingsBefore, await fixture.ReadSettingsAsync(token));
        Assert.Equal(dataBefore, await fixture.ReadDataAsync(token));
    }

    [Fact]
    public async Task Replaying_a_retained_operation_still_requires_current_response_authority()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await Fixture.CreateAsync(token);
        var operationID = Guid.NewGuid();
        Assert.True((await fixture.PrepareAsync(operationID, token)).Success);
        var settingsBefore = await fixture.ReadSettingsAsync(token);
        fixture.FormAuthority.Enabled = false;

        var denied = await fixture.PrepareAsync(operationID, token);

        Assert.False(denied.Success);
        Assert.Equal("PermissionDenied", denied.Code);
        Assert.Null(denied.Attempt);
        Assert.Equal(settingsBefore, await fixture.ReadSettingsAsync(token));
    }

    [Fact]
    public async Task A_new_explicit_operation_uses_the_current_target_without_rewriting_the_original_operation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await Fixture.CreateAsync(token);
        var original = Assert.IsType<FormDataWriteAttempt>((await fixture.PrepareAsync(Guid.NewGuid(), token)).Attempt);
        await fixture.Data.UpdateRecordAsync(fixture.TableID, fixture.RecordID,
            new Dictionary<Guid, DataScalarRecordValue> { [fixture.ColumnID] = Text("An independent edit") }, token);

        var prepared = await fixture.PrepareAsync(Guid.NewGuid(), token);

        Assert.True(prepared.Success, prepared.Code);
        Assert.NotEqual(original.Operation.OperationID, prepared.Attempt!.Operation.OperationID);
        Assert.Equal(fixture.Data.Reference.RevisionID, prepared.Attempt.Operation.RevisionID);
        var journal = await fixture.Writes.ReadAsync(fixture.FormID, fixture.ResponseID, token);
        Assert.Equal(2, journal.Attempts.Count);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(journal.Attempts.Single(
            attempt => attempt.Operation.OperationID == original.Operation.OperationID)));
    }

    private static DataScalarRecordValue Text(string value) => new(DataCellKind.Text, JsonSerializer.SerializeToElement(value));

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "forms-data-retry-" + Guid.NewGuid().ToString("N"));
        private readonly Actors _actors = new();
        private Paths _formPaths = null!;
        private Paths _dataPaths = null!;
        private DataLocalWorkbookAuthority _dataAuthority = null!;
        internal DataWorkbookRepository Repository { get; private set; } = null!;
        internal DataRecordSession Data { get; private set; } = null!;
        internal TestFormAuthority FormAuthority { get; private set; } = null!;
        internal FormDataResponseWriteService Writes { get; private set; } = null!;
        private FormPublicationService _publications = null!;
        private FormResponseSessionService _responses = null!;
        internal Guid FormID { get; private set; }
        internal Guid ResponseID { get; private set; }
        internal Guid WorkbookID { get; private set; }
        internal Guid TableID { get; private set; }
        internal Guid RecordID { get; private set; }
        internal Guid ColumnID { get; private set; }

        internal static async Task<Fixture> CreateAsync(CancellationToken token)
        {
            var fixture = new Fixture();
            try
            {
                fixture._formPaths = new(Path.Combine(fixture._root, "forms"));
                fixture._dataPaths = new(Path.Combine(fixture._root, "data"));
                fixture.Repository = new(fixture._dataPaths);
                fixture._dataAuthority = await DataLocalWorkbookAuthority.BindAsync(fixture.Repository, fixture._actors,
                    fixture._actors.Current.ProfileId, token);
                fixture.Data = new(fixture.Repository, fixture._dataAuthority, fixture._actors);
                await fixture.Data.CreateAsync(DataRecordSession.NewRecordDatabase("Forms retry fixture"), token);
                var table = Assert.Single(fixture.Data.Snapshot.Tables);
                fixture.WorkbookID = fixture.Data.Reference.WorkbookID;
                fixture.TableID = table.Id;
                fixture.ColumnID = table.RelationalSchema!.Fields.Single(field => field.Name == "Name").FieldID;
                await fixture.Data.CreateRecordAsync(table.Id,
                    new Dictionary<Guid, DataScalarRecordValue> { [fixture.ColumnID] = Text("Original value") }, token);
                fixture.RecordID = Assert.Single(Assert.Single(fixture.Data.Snapshot.Tables).Records).RecordID;
                var settings = new VersionedAtomicSettingsStore(fixture._formPaths);
                var root = await settings.GetStoreIdentityAsync(token);
                fixture.FormAuthority = new(root.StoreId, fixture._actors);
                fixture.RestartForms();

                var now = DateTimeOffset.UtcNow;
                var project = FormProjectEditor.Create("Bound response", FormModeKind.Form, now);
                var field = new FormField(Guid.NewGuid(), FormFieldKind.ShortText, "Name", null,
                    JsonSerializer.SerializeToElement(new { }), true, new());
                project = FormProjectEditor.AddField(project, project.Revision, project.Pages[0].PageID, field, now);
                project = FormProjectEditor.BindData(project, project.Revision,
                    new(Guid.NewGuid(), field.FieldID, fixture.WorkbookID, fixture.TableID, fixture.ColumnID, FormDataBindingKind.UpdateRecord), now);
                fixture.FormID = project.FormID;
                var created = await fixture._publications.CreateAsync(project.FormID, FormProjectEditor.Project(project), token);
                Assert.True(created.Success, created.Code);
                var published = await fixture._publications.PublishAsync(project.FormID, created.Publication!.Revision, token);
                Assert.True(published.Success, published.Code);
                var started = await fixture._responses.StartAsync(project.FormID, published.Publication!.Revision, token);
                Assert.True(started.Success, started.Code);
                fixture.ResponseID = started.Response!.ResponseID;
                var answered = await fixture._responses.AnswerAsync(project.FormID, fixture.ResponseID, started.Response.Revision,
                    field.FieldID, JsonSerializer.SerializeToElement("Submitted answer"), token);
                Assert.True(answered.Success, answered.Code);
                var submitted = await fixture._responses.SubmitAsync(project.FormID, fixture.ResponseID, answered.Response!.Revision, token);
                Assert.True(submitted.Success, submitted.Code);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        internal void RestartForms()
        {
            var settings = new VersionedAtomicSettingsStore(_formPaths);
            _publications = new(settings, settings, FormAuthority, new ProjectValidator(), actors: _actors);
            _responses = new(_publications, settings, settings, FormAuthority, _actors);
            var preparation = new FormDataRecordPreparationService(_responses, Repository, _dataAuthority, _actors);
            Writes = new(preparation, _responses, new FixtureReceiptSource(Repository, _actors));
        }

        internal Task<FormDataWriteJournalResult> PrepareAsync(Guid operationID, CancellationToken token) =>
            Writes.PrepareAsync(FormID, ResponseID, WorkbookID, TableID, RecordID, operationID, token);
        internal Task<byte[]> ReadSettingsAsync(CancellationToken token) =>
            File.ReadAllBytesAsync(Path.Combine(_formPaths.DataDirectory, "settings.json"), token);
        internal Task<byte[]> ReadDataAsync(CancellationToken token) =>
            File.ReadAllBytesAsync(Path.Combine(_dataPaths.DataDirectory, "Data", "Workbooks", WorkbookID.ToString("D"), "current.json"), token);

        internal async Task CommitDataFixtureAsync(DataRecordUpdateIntent intent, CancellationToken token)
        {
            var workbook = (await Repository.LoadAsync(WorkbookID, token))!;
            Assert.Equal(intent.RevisionID, workbook.RevisionId);
            var admission = await _dataAuthority.CaptureAsync(intent.StoreID, intent.WorkbookID, intent.Version,
                intent.RevisionID, DataRecordUpdateIntent.ActionId, _actors.Current, token);
            Assert.NotNull(admission);
            DataRecordEdits.UpdateRecord(workbook, intent.TableID, intent.RecordID, intent.Values);
            DataRecordMutationReceipts.Add(workbook, new(intent.OperationID, intent.PayloadSHA256, intent.TableID,
                intent.RecordID, intent.Version, intent.RevisionID, DateTimeOffset.UtcNow, intent.Origin, 1));
            await Repository.SaveAsync(workbook, "Isolated Forms receipt fixture", admission!, token);
        }

        public async ValueTask DisposeAsync()
        {
            if (Data is not null) await Data.DisposeAsync();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }

    // Explicit test authority. Production Forms still uses its existing Home ownership checks.
    private sealed class TestFormAuthority(Guid storeID, Actors actors) : IFormStoreCommitAuthority
    {
        internal bool Enabled { get; set; } = true;
        public ValueTask<bool> AuthorizeAsync(Guid store, Guid form, long revision, string action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Enabled && store == storeID && form != Guid.Empty && revision >= 0);
        }
        public ValueTask<ISettingsCommitAdmission?> CaptureCommitAdmissionAsync(Guid store, Guid form, long revision,
            string action, AuthenticatedResourceActor? expectedActor, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult<ISettingsCommitAdmission?>(Enabled && store == storeID && expectedActor is not null && expectedActor == actors.Current
                ? new Admission(this, storeID, actors, expectedActor) : null);
        }
        private sealed class Admission(TestFormAuthority owner, Guid store, Actors actors, AuthenticatedResourceActor expectedActor)
            : ISettingsCommitAdmission
        {
            public ValueTask<bool> CheckAsync(SettingsCommitContext context, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(owner.Enabled && context.StoreIdentity.StoreId == store && actors.Current == expectedActor);
            }
        }
    }

    private sealed class ProjectValidator : IFormProjectPublicationValidator
    {
        public void Validate(Guid formID, JsonElement canonicalProject)
        {
            var project = FormProjectCodec.Decode(System.Text.Encoding.UTF8.GetBytes(canonicalProject.GetRawText()));
            if (project.FormID != formID) throw new InvalidDataException("Mismatched test form identity.");
        }
    }

    private sealed class FixtureReceiptSource(DataWorkbookRepository repository, Actors actors) : IDataRecordMutationReceiptSource
    {
        public async Task<DataRecordMutationObservation> ObserveAsync(DataRecordUpdateIntent intent,
            AuthenticatedResourceActor expectedActor, CancellationToken token)
        {
            if (expectedActor != actors.Current) throw new UnauthorizedAccessException();
            var identity = await repository.GetStoreIdentityAsync(token);
            var workbook = (await repository.LoadAsync(intent.WorkbookID, token))!;
            var receipt = DataRecordMutationReceipts.Read(workbook).SingleOrDefault(item => item.OperationID == intent.OperationID);
            return new(receipt, new(identity.StoreId, workbook.Id, workbook.Version, workbook.RevisionId));
        }
        public async Task<DataRecordMutationReceipt?> ReadAsync(DataRecordUpdateIntent intent,
            AuthenticatedResourceActor expectedActor, CancellationToken token) =>
            (await ObserveAsync(intent, expectedActor, token)).Receipt;
    }

    private sealed class Actors : IAuthenticatedResourceActorSource
    {
        internal AuthenticatedResourceActor Current { get; } = new("local:forms-test", "forms-test-profile", null, null, "fixture-session");
        public ValueTask<AuthenticatedResourceActor?> GetCurrentAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return ValueTask.FromResult<AuthenticatedResourceActor?>(Current); }
    }

    private sealed class Paths(string directory) : IAppPaths
    {
        public string DataDirectory => directory;
        public string DatabasePath => Path.Combine(directory, "data.db");
        public string BrowserProfileDirectory => Path.Combine(directory, "browser");
        public string AttachmentsDirectory => Path.Combine(directory, "attachments");
        public string LogsDirectory => Path.Combine(directory, "logs");
        public string LegacyStatePath => Path.Combine(directory, "legacy.json");
    }
}
