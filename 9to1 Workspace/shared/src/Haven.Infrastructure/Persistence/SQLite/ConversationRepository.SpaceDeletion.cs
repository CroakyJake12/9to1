using System.Text.Json;
using System.Runtime.CompilerServices;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : ISpaceDeletionConversationSourceIssuer
{
    /// <summary>Bind the SAME actual conversation repository and protected SQLite owner.
    /// No new database, actor, ownership or privilege is produced by this binding.
    /// Callers must supply the actual independent scoped Home/registry/retained-owner
    /// admission, not bind this capability to an unconditional callback.</summary>
    public ISpaceDeletionConversationSource BindOriginalSpaceDeletionSource(
        CanonicalSqliteOriginalStoreOwner sameStore, ResourceStoreIdentity expectedStore,
        AuthenticatedResourceActor actor, Guid admittedSpaceId, ISpaceDeletionConversationAdmission admission,
        Action<Action> scope, Action<Task> retain)
    {
        ArgumentNullException.ThrowIfNull(sameStore);
        ArgumentNullException.ThrowIfNull(expectedStore);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(retain);
        if (!sameStore.HasOriginalDatabase(factory) || expectedStore.SchemaVersion != 1 ||
            expectedStore.StoreId == Guid.Empty || expectedStore.NewlyCreated ||
            admittedSpaceId == Guid.Empty || actor.AccountId is not null || actor.OrganisationId is not null ||
            string.IsNullOrWhiteSpace(actor.ProfileId) || string.IsNullOrWhiteSpace(actor.ActorId) ||
            string.IsNullOrWhiteSpace(actor.AuthenticationRevision))
            throw new UnauthorizedAccessException("Deletion requires the actual existing protected conversation store and actor.");
        return new SpaceDeletionSource(this, sameStore, expectedStore, actor, admittedSpaceId, admission, scope, retain);
    }

    public bool IsIssuedOriginalSpaceDeletionSource(ISpaceDeletionConversationSource source,
        ISpaceDeletionWriteAuthority sameAdmissionAuthority) =>
        source is SpaceDeletionSource actual && actual.IsOriginalRepository(this) &&
        actual.HasOriginalAdmissionAuthority(sameAdmissionAuthority);

    public bool IsIssuedOriginalMembershipPage(ISpaceDeletionConversationSource source, ConversationSpaceMembershipPage page) =>
        source is SpaceDeletionSource actual && actual.IsOriginalRepository(this) && actual.IsOriginalPage(page);

    public bool IsIssuedOriginalDetachReceipt(ISpaceDeletionConversationSource source, SpaceConversationDetachReceipt receipt) =>
        source is SpaceDeletionSource actual && actual.IsOriginalRepository(this) && actual.IsOriginalReceipt(receipt);

    private bool HasOriginalSpaceDeletionStore(CanonicalSqliteOriginalStoreOwner actual) =>
        actual.HasOriginalDatabase(factory);

    private sealed class SpaceDeletionSource(ConversationRepository repository,
        CanonicalSqliteOriginalStoreOwner store, ResourceStoreIdentity expectedStore,
        AuthenticatedResourceActor actor, Guid admittedSpaceId, ISpaceDeletionConversationAdmission admission,
        Action<Action> scope, Action<Task> retain) : ISpaceDeletionConversationSource
    {
        private const int MaximumRows = 1000;
        private const string ReceiptPrefix = "canonical.space-deletion.detach.v1.";
        private readonly ConditionalWeakTable<ConversationSpaceMembershipPage, object> _issuedPages = new();
        private readonly ConditionalWeakTable<SpaceConversationDetachReceipt, object> _issuedReceipts = new();
        public ResourceStoreIdentity StoreIdentity => expectedStore;
        public string ProfileId => actor.ProfileId;
        public AuthenticatedResourceActor Actor => actor;
        public Guid SpaceId => admittedSpaceId;
        public bool IsOriginalRepository(ConversationRepository actual) => ReferenceEquals(repository, actual);
        public bool HasOriginalAdmissionAuthority(ISpaceDeletionWriteAuthority actual) => ReferenceEquals(admission, actual);
        public bool IsOriginalPage(ConversationSpaceMembershipPage actual) => actual is not null && _issuedPages.TryGetValue(actual, out _);
        public bool IsOriginalReceipt(SpaceConversationDetachReceipt actual) => actual is not null && _issuedReceipts.TryGetValue(actual, out _);

        public async Task<ConversationSpaceMembershipPage> ReadMembershipAsync(Guid spaceId, CancellationToken token)
        {
            if (spaceId != admittedSpaceId)
                throw new UnauthorizedAccessException("The bound deletion source belongs to another Space.");
            var actual = await WithLeaseAsync<ConversationSpaceMembershipPage>(false, async (lease, source) =>
            {
                if (!Matches(lease))
                    return new(ConversationSpaceReadStatus.StoreMismatch, expectedStore, spaceId, [], false);
                if (!await Admit(source, spaceId, null, [], null, ConversationSpaceCommitPhase.Admission, null, token).ConfigureAwait(false))
                    return new(ConversationSpaceReadStatus.AdmissionRejected, expectedStore, spaceId, [], false);
                var rows = await ReadRowsAsync(lease, source, spaceId, token).ConfigureAwait(false);
                await source.Read(() => lease.RevalidateWithinSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false);
                if (!await Admit(source, spaceId, null, [], null, ConversationSpaceCommitPhase.Publication, null, token).ConfigureAwait(false))
                    return new(ConversationSpaceReadStatus.AdmissionRejected, expectedStore, spaceId, [], false);
                return new ConversationSpaceMembershipPage(ConversationSpaceReadStatus.Available,
                    expectedStore, spaceId, Array.AsReadOnly(rows.Take(MaximumRows).ToArray()), rows.Count > MaximumRows);
            }, token).ConfigureAwait(false);
            if (actual.Status == ConversationSpaceReadStatus.Available && !actual.HasMore)
                _issuedPages.Add(actual, this);
            return actual;
        }

        public async Task<SpaceConversationDetachResult> DetachAsync(SpaceDeletionOperation operation,
            IReadOnlyList<Conversation> expectedRows, ISpaceDeletionWriteClaim actualClaim, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(expectedRows);
            ArgumentNullException.ThrowIfNull(actualClaim);
            if (operation.Stage is not (SpaceDeletionStage.AwaitingConversationDetach or SpaceDeletionStage.Complete) ||
                operation.SpaceId != admittedSpaceId || operation.OperationId == Guid.Empty ||
                operation.ArchivedRevision < 2 || operation.RequestedAt == default ||
                operation.Authority is not { IsValid: true } bound || bound.ConversationStore != expectedStore ||
                bound.ProfileId != actor.ProfileId)
                throw new ArgumentException("The exact durable registry deletion is required.", nameof(operation));
            // Bound and retain a single actual caller observation. No paging loop,
            // guessing or protected/system-managed row detachment.
            if (expectedRows.Count > MaximumRows)
                return new(ConversationSpaceCommitStatus.AdmissionRejected);
            var expected = expectedRows.ToArray();
            if (expected.Any(row => !Eligible(row, operation.SpaceId)) ||
                expected.Select(row => row.Id).Distinct().Count() != expected.Length ||
                actualClaim.Intent.OperationId != operation.OperationId ||
                actualClaim.Intent.Space.Id != operation.SpaceId || actualClaim.Intent.Actor != actor ||
                actualClaim.Intent.Binding != operation.Authority ||
                !actualClaim.Intent.Membership.Rows.OrderBy(row => row.Id).SequenceEqual(expected.OrderBy(row => row.Id)))
                return new(ConversationSpaceCommitStatus.AdmissionRejected);
            // A Complete registry stage can only verify its previous durable
            // receipt. It uses a read lease and must never obtain new write
            // authority or create a replacement receipt.
            ISpaceDeletionCommitFence? fence = null;
            if (operation.Stage == SpaceDeletionStage.AwaitingConversationDetach)
            {
                // Capture current actual Home claim and both receipts BEFORE
                // acquiring the SQLite owner transaction, never from inside it.
                fence = await actualClaim.CaptureFenceAsync(SpaceDeletionCommitStage.DetachConversations,
                    operation, null, token).ConfigureAwait(false);
                if (fence is null) return new(ConversationSpaceCommitStatus.AdmissionRejected);
                if (fence.Stage != SpaceDeletionCommitStage.DetachConversations)
                {
                    await fence.DisposeAsync().ConfigureAwait(false);
                    return new(ConversationSpaceCommitStatus.AdmissionRejected);
                }
            }
            SpaceConversationDetachResult? actual = null;
            var failures = new List<Exception>();
            try
            {
                actual = await WithLeaseAsync<SpaceConversationDetachResult>(operation.Stage == SpaceDeletionStage.AwaitingConversationDetach, async (lease, source) =>
            {
                if (!Matches(lease)) return new(ConversationSpaceCommitStatus.StoreMismatch);
                var changes = Array.AsReadOnly(expected.OrderBy(row => row.Id).Select(row =>
                    new ConversationSpaceChange(row, row with
                    {
                        SpaceId = null,
                        UpdatedAt = row.UpdatedAt > operation.RequestedAt ? row.UpdatedAt : operation.RequestedAt
                    })).ToArray());
                // The writer lease reserves the original store, but grants no
                // right to read rows or detach them. Check current authority first.
                if (!await Admit(source, operation.SpaceId, operation, changes, null, ConversationSpaceCommitPhase.Admission, actualClaim, token).ConfigureAwait(false))
                    return new(ConversationSpaceCommitStatus.AdmissionRejected);
                var receipt = await ReadReceiptAsync(lease, source, operation, token).ConfigureAwait(false);
                var rows = await ReadRowsAsync(lease, source, operation.SpaceId, token).ConfigureAwait(false);
                if (receipt is not null)
                {
                    // A retry cannot detach a newly attached row under the old
                    // receipt, overwrite it, or pretend an inconsistent scope
                    // is complete. Caller must reconcile the actual new state.
                    if (rows.Count != 0) return new(ConversationSpaceCommitStatus.RevisionConflict);
                    await source.Read(() => lease.RevalidateWithinSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false);
                    if (!await Admit(source, operation.SpaceId, operation, [], receipt, ConversationSpaceCommitPhase.Publication, actualClaim, token).ConfigureAwait(false))
                        return new(ConversationSpaceCommitStatus.AdmissionRejected);
                    return new(ConversationSpaceCommitStatus.Committed, receipt);
                }
                if (operation.Stage == SpaceDeletionStage.Complete)
                    return new(ConversationSpaceCommitStatus.RevisionConflict);
                if (rows.Count > MaximumRows || rows.Any(row => !Eligible(row, operation.SpaceId)) ||
                    !rows.OrderBy(row => row.Id).SequenceEqual(expected.OrderBy(row => row.Id)))
                    return new(ConversationSpaceCommitStatus.RevisionConflict);

                // Refresh actor and physical/logical identity before any
                // write. After the receipt writes the settings table, opening
                // a second reader could conflict with this shared-cache writer;
                // the actual reservation's own commit guard revalidates physical
                // custody/current actor instead.
                await source.Read(() => lease.RevalidateWithinSourceAsync(source.Run, source.Retain, token)).ConfigureAwait(false);

                // Exact full-row observation was compared under an immediate
                // writer reservation. Update only membership and timestamp.
                // No insert/upsert or message/branch/draft write exists here.
                foreach (var change in changes)
                {
                    var affected = await ExecuteAsync(lease, source, command =>
                    {
                        command.CommandText = "UPDATE conversations SET space_id=NULL,updated_at=$updated WHERE id COLLATE NOCASE=$id AND space_id COLLATE NOCASE=$space;";
                        command.Parameters.AddWithValue("$updated", change.Proposed.UpdatedAt.ToString("O"));
                        command.Parameters.AddWithValue("$id", change.Proposed.Id.ToString("D"));
                        command.Parameters.AddWithValue("$space", operation.SpaceId.ToString("D"));
                    }, token).ConfigureAwait(false);
                    if (affected != 1) throw new InvalidDataException("The exact admitted Space row was not detached.");
                }
                if ((await ReadRowsAsync(lease, source, operation.SpaceId, token).ConfigureAwait(false)).Count != 0)
                    throw new InvalidDataException("The admitted Space still has attached conversation rows.");
                var observed = DateTimeOffset.UtcNow;
                var committedAt = observed < operation.RequestedAt ? operation.RequestedAt : observed;
                receipt = new(1, operation.Authority!.RegistryStore, expectedStore, actor.ProfileId, operation.OperationId, operation.SpaceId,
                    operation.ArchivedRevision, operation.RequestedAt, committedAt,
                    Array.AsReadOnly(changes.Select(change => change.Proposed.Id).ToArray()));
                var receiptJson = JsonSerializer.Serialize(receipt);
                var written = await ExecuteAsync(lease, source, command =>
                {
                    command.CommandText = "INSERT INTO settings(key,value,updated_at) VALUES($key,$value,$at);";
                    command.Parameters.AddWithValue("$key", ReceiptKey(operation.OperationId));
                    command.Parameters.AddWithValue("$value", receiptJson);
                    command.Parameters.AddWithValue("$at", committedAt.ToString("O"));
                }, token).ConfigureAwait(false);
                if (written != 1) throw new InvalidDataException("The Space detach receipt was not recorded.");

                // Both actor/scope admission and the actual protected physical
                // identity are checked before commit. Refusal rolls back the
                // entire operation, including the receipt. Once committed,
                // recovery uses the durable receipt instead of replaying effects.
                if (!await Admit(source, operation.SpaceId, operation, changes, null, ConversationSpaceCommitPhase.Publication, actualClaim, token).ConfigureAwait(false))
                    return new(ConversationSpaceCommitStatus.AdmissionRejected);
                if (fence is null || !await source.Read(() => fence.ValidateAsync(token).AsTask()).ConfigureAwait(false))
                    return new(ConversationSpaceCommitStatus.AdmissionRejected);
                // The actual Home entry is held now. CommitOriginalAsync would
                // re-enter Home's actor source; the pure pinned commit demands
                // the SAME held entry and protected physical reservation only.
                await source.Read(() => lease.CommitPinnedOriginalAsync(fence.DemandCurrent,
                    CancellationToken.None)).ConfigureAwait(false);
                return new(ConversationSpaceCommitStatus.Committed, receipt);
                }, token).ConfigureAwait(false);
            }
            catch (Exception cause) { failures.Add(cause); }
            // The actual SQLite child and attempted native release have settled
            // before the held Home entry closes. Failure remains an explicit
            // recovery outcome, never a successful receipt or another effect.
            if (fence is not null)
                try { await fence.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cause) { failures.Add(cause); }
            CanonicalSqliteOriginalStoreOwner.Throw(failures);
            if (actual?.Status == ConversationSpaceCommitStatus.Committed && actual.Receipt is { } received)
                _issuedReceipts.Add(received, this);
            return actual ?? throw new InvalidOperationException("No exact Space detach outcome was returned.");
        }

        private bool Matches(CanonicalSqliteOriginalStoreLease lease) =>
            repository.HasOriginalSpaceDeletionStore(store) && store.IsIssuedOriginalLease(lease) &&
            lease.OriginalIdentity == expectedStore && lease.Actor == actor;

        private static bool Eligible(Conversation? row, Guid spaceId) =>
            row is { IsTemporary: false, Mode: HavenMode.Chat, Kind: ConversationKind.Chat } &&
            row.Id != Guid.Empty && row.SpaceId == spaceId && row.LessonId is null;

        private Task<bool> Admit(CanonicalSqliteOriginalSourceScope source, Guid spaceId,
            SpaceDeletionOperation? operation, IReadOnlyList<ConversationSpaceChange> changes,
            SpaceConversationDetachReceipt? previous, ConversationSpaceCommitPhase phase,
            ISpaceDeletionWriteClaim? actualClaim, CancellationToken token) =>
            source.Read(() => admission.CheckAsync(new(expectedStore, spaceId, operation, changes, previous, phase, actualClaim), token).AsTask());

        private static string ReceiptKey(Guid operationId) => ReceiptPrefix + operationId.ToString("D");

        private async Task<SpaceConversationDetachReceipt?> ReadReceiptAsync(
            CanonicalSqliteOriginalStoreLease lease, CanonicalSqliteOriginalSourceScope source,
            SpaceDeletionOperation operation, CancellationToken token)
        {
            var raw = await WithCommandAsync(lease, source, command =>
            {
                command.CommandText = "SELECT value FROM settings WHERE key=$key;";
                command.Parameters.AddWithValue("$key", ReceiptKey(operation.OperationId));
            }, command => source.Read(() => lease.ReadOriginalSourceAsync(() => command.ExecuteScalarAsync(token)))).ConfigureAwait(false);
            if (raw is null or DBNull) return null;
            SpaceConversationDetachReceipt receipt;
            try { receipt = JsonSerializer.Deserialize<SpaceConversationDetachReceipt>((string)raw) ?? throw new JsonException(); }
            catch (Exception cause) when (cause is JsonException or InvalidCastException)
            { throw new InvalidDataException("Preserve the invalid durable Space detach receipt for recovery.", cause); }
            if (receipt.SchemaVersion != 1 || receipt.StoreIdentity != expectedStore ||
                receipt.RegistryStoreIdentity != operation.Authority?.RegistryStore ||
                receipt.ProfileId != actor.ProfileId || receipt.OperationId != operation.OperationId ||
                receipt.SpaceId != operation.SpaceId || receipt.ArchivedRevision != operation.ArchivedRevision ||
                receipt.RequestedAt != operation.RequestedAt || receipt.CommittedAt < receipt.RequestedAt ||
                receipt.ConversationIds is null || receipt.ConversationIds.Count > MaximumRows ||
                receipt.ConversationIds.Any(id => id == Guid.Empty) ||
                receipt.ConversationIds.Count != receipt.ConversationIds.Distinct().Count())
                throw new InvalidDataException("Preserve the foreign or inconsistent Space detach receipt for recovery.");
            return receipt with { ConversationIds = Array.AsReadOnly(receipt.ConversationIds.ToArray()) };
        }

        private Task<IReadOnlyList<Conversation>> ReadRowsAsync(CanonicalSqliteOriginalStoreLease lease,
            CanonicalSqliteOriginalSourceScope source, Guid spaceId, CancellationToken token) =>
            WithCommandAsync<IReadOnlyList<Conversation>>(lease, source, command =>
            {
                command.CommandText = "SELECT * FROM conversations WHERE space_id COLLATE NOCASE=$space ORDER BY id LIMIT $limit;";
                command.Parameters.AddWithValue("$space", spaceId.ToString("D"));
                command.Parameters.AddWithValue("$limit", MaximumRows + 1);
            }, async command =>
            {
                SqliteDataReader? reader = null;
                Task<SqliteDataReader>? rawReader = null;
                var rows = new List<Conversation>();
                var failures = new List<Exception>();
                try
                {
                    // Let the protected lease be the sole resource owner. Capture
                    // the raw reader's Task before any external retention/callback
                    // can fail, and settle that exact result for cleanup.
                    try
                    {
                        await source.Read(async () =>
                        {
                            reader = await lease.ReadOriginalSourceAsync(() => rawReader = command.ExecuteReaderAsync(token)).ConfigureAwait(false);
                        }).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (rawReader is not null)
                            try { reader = await rawReader.ConfigureAwait(false); }
                            catch (Exception cause) { CanonicalSqliteOriginalStoreOwner.Capture(failures, rawReader, cause); }
                    }
                    while (await source.Read(() => lease.ReadOriginalSourceAsync(() => reader!.ReadAsync(token))).ConfigureAwait(false))
                    {
                        source.Run(() => lease.InvokeOriginalSource(() => rows.Add(MapOriginalDatabaseRow(reader!))));
                        if (rows.Count > MaximumRows + 1)
                            throw new InvalidDataException("The actual Space membership read exceeded its explicit bound.");
                    }
                }
                catch (Exception cause) { failures.Add(cause); }
                if (reader is not null)
                    try { await source.Read(() => lease.CloseOriginalResourceAsync(reader)).ConfigureAwait(false); }
                    catch (Exception cause) { failures.Add(cause); }
                CanonicalSqliteOriginalStoreOwner.Throw(failures);
                return rows.AsReadOnly();
            });

        private static Task<int> ExecuteAsync(CanonicalSqliteOriginalStoreLease lease,
            CanonicalSqliteOriginalSourceScope source, Action<SqliteCommand> configure, CancellationToken token) =>
            WithCommandAsync(lease, source, configure,
                command => source.Read(() => lease.ReadOriginalSourceAsync(() => command.ExecuteNonQueryAsync(token))));

        private static async Task<T> WithCommandAsync<T>(CanonicalSqliteOriginalStoreLease lease,
            CanonicalSqliteOriginalSourceScope source, Action<SqliteCommand> configure, Func<SqliteCommand, Task<T>> body)
        {
            SqliteCommand? command = null; T result = default!;
            var failures = new List<Exception>();
            try
            {
                // Returning this actual command from the lease callback registers
                // its custody even if caller publication fails after acquisition.
                source.Run(() => lease.InvokeOriginalSource(() => command = lease.Connection.CreateCommand()));
                source.Run(() => lease.InvokeOriginalSource(() =>
                {
                    command!.Transaction = lease.Transaction;
                    configure(command);
                }));
                result = await body(command!).ConfigureAwait(false);
            }
            catch (Exception cause) { failures.Add(cause); }
            if (command is not null)
                try { await source.Read(() => lease.CloseOriginalResourceAsync(command)).ConfigureAwait(false); }
                catch (Exception cause) { failures.Add(cause); }
            CanonicalSqliteOriginalStoreOwner.Throw(failures);
            return result;
        }

        private Task<T> WithLeaseAsync<T>(bool writer,
            Func<CanonicalSqliteOriginalStoreLease, CanonicalSqliteOriginalSourceScope, Task<T>> body,
            CancellationToken token)
        {
            var source = new CanonicalSqliteOriginalSourceScope(store, scope, retain);
            return store.RetainOriginalReader(source, async () =>
            {
                CanonicalSqliteOriginalStoreLease? lease = null; T result = default!;
                var failures = new List<Exception>();
                try
                {
                    await source.ReadCapture(() => store.AcquireOriginalProtectedReadWithinSourceAsync(actor, writer,
                        source.Run, source.Retain, token), actual => lease = actual).ConfigureAwait(false);
                    result = await body(lease!, source).ConfigureAwait(false);
                }
                catch (Exception cause) { failures.Add(cause); }
                if (lease is not null)
                    try { await source.Read(() => lease.CloseAndDrainAsync()).ConfigureAwait(false); }
                    catch (Exception cause) { failures.Add(cause); }
                try { await source.JoinAllAsync().ConfigureAwait(false); }
                catch (Exception cause) { failures.Add(cause); }
                CanonicalSqliteOriginalStoreOwner.Throw(failures);
                return result;
            });
        }
    }
}
