/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/PlannerRepository.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns PlannerRepository. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

/// <summary>
/// Represents planner repository and keeps its related state and behavior together.
/// </summary>
public sealed class PlannerRepository(ISqliteConnectionFactory factory) : IPlannerRepository, ICalendarSyncStore,
    IPlannerStructuredEntityRepository, IPlannerTaskMutationRepository, IPlannerEventMutationRepository, IPlannerCollectionMutationRepository
{
    public bool HasOriginalSqliteFactory(ISqliteConnectionFactory sameActual) => ReferenceEquals(factory, sameActual);
    internal static CalendarConnectionCapabilityMetadata ReadOriginalCapabilityMetadata(SqliteDataReader reader) => new(
        reader.Guid("id"), (CalendarProviderKind)reader.Int32("provider"), (CalendarSyncStatus)reader.Int32("status"),
        reader.NullableDateTimeOffset("last_synced_at"), reader.DateTimeOffset("updated_at"));
    /// <summary>
    /// Performs ensure defaults asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task EnsureDefaultsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await InsertDefaultCollectionAsync(connection, transaction, PlannerDefaults.PersonalCollectionId, "Personal", 0, now, cancellationToken).ConfigureAwait(false);
        await InsertDefaultCollectionAsync(connection, transaction, PlannerDefaults.CollegeCollectionId, "College", 1, now, cancellationToken).ConfigureAwait(false);
        await InsertDefaultCollectionAsync(connection, transaction, PlannerDefaults.WorkCollectionId, "Work", 2, now, cancellationToken).ConfigureAwait(false);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO planner_calendars(id,account_id,provider,provider_calendar_id,name,color,permission,is_visible,updated_at)
                VALUES($id,NULL,$provider,'local','Haven','#74E5C1',$permission,1,$updatedAt);
                """;
            command.Parameters.AddWithValue("$id", PlannerDefaults.LocalCalendarId.ToString());
            command.Parameters.AddWithValue("$provider", (int)CalendarProviderKind.Local);
            command.Parameters.AddWithValue("$permission", (int)CalendarPermission.Owner);
            command.Parameters.AddWithValue("$updatedAt", Timestamp(now));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves collections async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerCollection>> GetCollectionsAsync(bool includeArchived, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadCollectionsAsync(connection, null, includeArchived, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<PlannerCollection>> ReadCollectionsAsync(SqliteConnection connection,
        SqliteTransaction? transaction, bool includeArchived, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // A final stable identity tie-breaker also handles old duplicate ranks
        // (including duplicate display names), without changing any collection.
        command.CommandText = includeArchived
            ? "SELECT * FROM planner_collections ORDER BY is_archived,sort_order,name COLLATE NOCASE,id;"
            : "SELECT * FROM planner_collections WHERE is_archived=0 ORDER BY sort_order,name COLLATE NOCASE,id;";
        var result = new List<PlannerCollection>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadCollection(reader));
        return result;
    }

    /// <summary>
    /// Performs upsert collection asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertCollectionAsync(PlannerCollection collection, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(collection.Name)) throw new ArgumentException("Collection name is required.", nameof(collection));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (collection.IsArchived &&
            await ReadCollectionAsync(connection, transaction, collection.Id, cancellationToken).ConfigureAwait(false) is { IsArchived: false })
            await DemandAnotherActiveListAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await WriteCollectionAsync(connection, transaction, collection with { Name = collection.Name.Trim() }, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteCollectionAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerCollection collection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO planner_collections(id,name,sort_order,is_archived,created_at,updated_at)
            VALUES($id,$name,$sortOrder,$isArchived,$createdAt,$updatedAt)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,sort_order=excluded.sort_order,is_archived=excluded.is_archived,updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", collection.Id.ToString());
        command.Parameters.AddWithValue("$name", collection.Name);
        command.Parameters.AddWithValue("$sortOrder", collection.SortOrder);
        command.Parameters.AddWithValue("$isArchived", collection.IsArchived ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", Timestamp(collection.CreatedAt));
        command.Parameters.AddWithValue("$updatedAt", Timestamp(collection.UpdatedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs archive collection asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task ArchiveCollectionAsync(Guid id, bool archived, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var current = await ReadCollectionAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false);
        if (current is not null)
        {
            if (archived && !current.IsArchived)
                await DemandAnotherActiveListAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            // Preserve the raw compatibility API's existing rank/identity.
            await WriteCollectionAsync(connection, transaction, current with
            { IsArchived = archived, UpdatedAt = DateTimeOffset.UtcNow }, cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    async Task<PlannerCollection> IPlannerCollectionMutationRepository.CreateListAsync(Guid newId, string name, CancellationToken token)
    {
        name = PlannerCollectionOperations.ValidateName(name);
        if (newId == Guid.Empty) throw new InvalidOperationException("A list identity is required.");
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        if (await ReadCollectionAsync(connection, transaction, newId, token).ConfigureAwait(false) is not null)
            throw new InvalidOperationException("This list identity is already in use.");
        var now = DateTimeOffset.UtcNow;
        var rank = await AppendActiveRankAsync(connection, transaction, now, token).ConfigureAwait(false);
        var created = new PlannerCollection(newId, name, rank, false, now, now);
        await WriteCollectionAsync(connection, transaction, created, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return created;
    }

    async Task<PlannerCollection> IPlannerCollectionMutationRepository.RenameListAsync(PlannerCollection expected,
        string name, CancellationToken token)
    {
        name = PlannerCollectionOperations.ValidateName(name);
        if (expected.IsArchived) throw new InvalidOperationException("Restore this list before renaming it.");
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        await DemandExactCollectionAsync(connection, transaction, expected, token).ConfigureAwait(false);
        var edited = expected.Name == name ? expected : expected with { Name = name, UpdatedAt = DateTimeOffset.UtcNow };
        if (edited != expected) await WriteCollectionAsync(connection, transaction, edited, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return edited;
    }

    async Task<PlannerCollection> IPlannerCollectionMutationRepository.SetListArchivedAsync(PlannerCollection expected,
        bool archive, CancellationToken token)
    {
        if (expected.IsArchived == archive) throw new InvalidOperationException("The requested list state is already current.");
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        await DemandExactCollectionAsync(connection, transaction, expected, token).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (archive) await DemandAnotherActiveListAsync(connection, transaction, token).ConfigureAwait(false);
        // Archived rank/identity survive archival; explicit restore appends to
        // the actual current active order without replacing any task rows.
        var rank = archive ? expected.SortOrder : await AppendActiveRankAsync(connection, transaction, now, token).ConfigureAwait(false);
        var edited = expected with { IsArchived = archive, SortOrder = rank, UpdatedAt = now };
        await WriteCollectionAsync(connection, transaction, edited, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return edited;
    }

    async Task<PlannerCollection> IPlannerCollectionMutationRepository.MoveActiveListAsync(
        IReadOnlyList<PlannerCollection> expectedOrder, Guid targetId, int direction, CancellationToken token)
    {
        var captured = expectedOrder.ToArray();
        if (direction is not (-1 or 1) || targetId == Guid.Empty ||
            captured.Any(list => list.Id == Guid.Empty || list.IsArchived) ||
            captured.Select(list => list.Id).Distinct().Count() != captured.Length)
            throw new InvalidOperationException("Choose the current active list order.");
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        var current = await ReadCollectionsAsync(connection, transaction, false, token).ConfigureAwait(false);
        if (!current.SequenceEqual(captured))
            throw new InvalidOperationException("The list order changed. Refresh Planner before moving a list.");
        var index = Array.FindIndex(captured, list => list.Id == targetId);
        if (index < 0 || index + direction < 0 || index + direction >= captured.Length)
            throw new InvalidOperationException("Choose an adjacent active list.");
        (captured[index], captured[index + direction]) = (captured[index + direction], captured[index]);
        var now = DateTimeOffset.UtcNow;
        // Normalize actual displayed ordering only in this transaction. Old
        // equal/gapped ranks cannot cause a no-op or accidentally move a third
        // list. No task order, list assignment or history is touched.
        for (var i = 0; i < captured.Length; i++)
        {
            if (captured[i].SortOrder == i) continue;
            captured[i] = captured[i] with { SortOrder = i, UpdatedAt = now };
            await WriteCollectionAsync(connection, transaction, captured[i], token).ConfigureAwait(false);
        }
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return captured[index + direction];
    }

    private static async Task<PlannerCollection?> ReadCollectionAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid id, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM planner_collections WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false) ? ReadCollection(reader) : null;
    }

    private static async Task DemandExactCollectionAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerCollection expected, CancellationToken token)
    {
        if (expected.Id == Guid.Empty ||
            await ReadCollectionAsync(connection, transaction, expected.Id, token).ConfigureAwait(false) != expected)
            throw new InvalidOperationException("This list changed or is unavailable. Refresh Planner before editing it again.");
    }

    private static async Task DemandAnotherActiveListAsync(SqliteConnection connection, SqliteTransaction transaction,
        CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM planner_collections WHERE is_archived=0;";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) <= 1)
            throw new InvalidOperationException("At least one active list is required. Create or restore another list first.");
    }

    private static async Task<int> AppendActiveRankAsync(SqliteConnection connection, SqliteTransaction transaction,
        DateTimeOffset now, CancellationToken token)
    {
        var active = await ReadCollectionsAsync(connection, transaction, false, token).ConfigureAwait(false);
        if (active.Count == 0) return 0;
        var max = active.Max(list => list.SortOrder);
        if (max < int.MaxValue) return max + 1;
        // A previously imported extreme rank should not make adding a list
        // impossible. Compact in current displayed order with the same writer.
        for (var i = 0; i < active.Count; i++)
            if (active[i].SortOrder != i)
                await WriteCollectionAsync(connection, transaction, active[i] with
                { SortOrder = i, UpdatedAt = now }, token).ConfigureAwait(false);
        return active.Count;
    }

    /// <summary>
    /// Retrieves task async for the current operation.
    /// </summary>
    public async Task<PlannerTask?> GetTaskAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_tasks WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadTask(reader) : null;
    }

    /// <summary>
    /// Retrieves tasks async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerTask>> GetTasksAsync(PlannerTaskQuery query, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var clauses = new List<string>();
        if (query.CollectionId is not null) { clauses.Add("collection_id=$collectionId"); command.Parameters.AddWithValue("$collectionId", query.CollectionId.Value.ToString()); }
        if (query.Status is not null) { clauses.Add("status=$status"); command.Parameters.AddWithValue("$status", (int)query.Status.Value); }
        else if (!query.IncludeCompleted) clauses.Add("status NOT IN ($completed,$cancelled)");
        if (!query.IncludeCompleted)
        {
            command.Parameters.AddWithValue("$completed", (int)PlannerTaskStatus.Completed);
            command.Parameters.AddWithValue("$cancelled", (int)PlannerTaskStatus.Cancelled);
        }
        if (query.RangeStart is not null)
        {
            clauses.Add("(COALESCE(due_at,starts_at) >= $rangeStart OR (starts_at IS NOT NULL AND estimated_minutes > 0 AND julianday(starts_at) + (estimated_minutes / 1440.0) > julianday($rangeStart)))");
            command.Parameters.AddWithValue("$rangeStart", Timestamp(query.RangeStart.Value));
        }
        if (query.RangeEnd is not null) { clauses.Add("COALESCE(starts_at,due_at) < $rangeEnd"); command.Parameters.AddWithValue("$rangeEnd", Timestamp(query.RangeEnd.Value)); }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            clauses.Add("(title LIKE $search ESCAPE '\\' OR notes LIKE $search ESCAPE '\\' OR tags_json LIKE $search ESCAPE '\\')");
            command.Parameters.AddWithValue("$search", $"%{EscapeLike(query.Search.Trim())}%");
        }
        command.CommandText = $"SELECT * FROM planner_tasks{(clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses))} ORDER BY CASE WHEN due_at IS NULL THEN 1 ELSE 0 END,due_at,sort_order,created_at;";
        var result = new List<PlannerTask>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadTask(reader));
        return result;
    }

    /// <summary>
    /// Performs upsert task asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertTaskAsync(PlannerTask task, CancellationToken cancellationToken)
    {
        ValidateTask(task);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await ValidateTaskHierarchyAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
        await UpsertTaskAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs complete task asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task CompleteTaskAsync(Guid id, DateTimeOffset completedAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var task = await GetTaskAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false)
                   ?? throw new InvalidOperationException("The task no longer exists.");
        await CompleteTaskAsync(connection, transaction, task, completedAt, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs delete task asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task DeleteTaskAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM planner_tasks WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    async Task<PlannerTask> IPlannerTaskMutationRepository.CommitTaskMutationAsync(PlannerTaskMutation mutation,
        CancellationToken cancellationToken)
    {
        var candidate = mutation.Candidate;
        var expected = mutation.Expected;
        if (!Enum.IsDefined(mutation.ListPolicy) || !Enum.IsDefined(candidate.Priority) || !Enum.IsDefined(candidate.Status) ||
            mutation.Destination.Id != candidate.CollectionId || candidate.Id == Guid.Empty ||
            expected is not null && (candidate.Id != expected.Task.Id || candidate.CreatedAt != expected.Task.CreatedAt ||
                expected.Task.CollectionId != expected.Collection.Id) ||
            mutation.CompleteAfterSave && (candidate.Status != (expected?.Task.Status ?? PlannerTaskStatus.Inbox) ||
                candidate.Status == PlannerTaskStatus.Completed) ||
            mutation.CompletionAt is not null && (!mutation.CompleteAfterSave || expected is null || candidate != expected.Task) ||
            candidate.Status == PlannerTaskStatus.Completed && expected?.Task.Status != PlannerTaskStatus.Completed)
            throw new InvalidOperationException("That task edit no longer has a valid target or completion state.");
        ValidateTask(candidate);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var actual = await GetTaskAsync(connection, transaction, candidate.Id, cancellationToken).ConfigureAwait(false);
        if (actual != expected?.Task)
            throw new InvalidOperationException("This task changed or was removed. Refresh before editing it again.");
        if (expected is not null)
        {
            await DemandTaskCollectionAsync(connection, transaction, expected.Collection, mutation.ListPolicy, cancellationToken)
                .ConfigureAwait(false);
            // Moving only a parent would leave its children in a different list.
            if (expected.Task.CollectionId != candidate.CollectionId &&
                await HasTaskChildrenAsync(connection, transaction, candidate.Id, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Move or detach the subtasks before moving their parent to another list.");
        }
        if (expected?.Collection != mutation.Destination)
            await DemandTaskCollectionAsync(connection, transaction, mutation.Destination, mutation.ListPolicy, cancellationToken)
                .ConfigureAwait(false);
        if (mutation.ExpectedParent is { } parent &&
            (candidate.ParentTaskId != parent.Id ||
                await GetTaskAsync(connection, transaction, parent.Id, cancellationToken).ConfigureAwait(false) != parent))
            throw new InvalidOperationException("The parent task changed. Refresh before creating the subtask.");
        await ValidateTaskHierarchyAsync(connection, transaction, candidate, cancellationToken).ConfigureAwait(false);
        if (actual != candidate)
            await UpsertTaskAsync(connection, transaction, candidate, cancellationToken).ConfigureAwait(false);
        if (mutation.CompleteAfterSave)
            await CompleteTaskAsync(connection, transaction, candidate, mutation.CompletionAt ?? candidate.UpdatedAt, cancellationToken)
                .ConfigureAwait(false);
        var saved = await GetTaskAsync(connection, transaction, candidate.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The task mutation did not produce the saved task.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }

    async Task IPlannerTaskMutationRepository.RemoveTaskMutationAsync(PlannerTaskRemoval removal,
        CancellationToken cancellationToken)
    {
        var expected = removal.Expected;
        if (expected.Task.Id == Guid.Empty || expected.Collection.Id != expected.Task.CollectionId ||
            !Enum.IsDefined(removal.ListPolicy) || !Enum.IsDefined(removal.ChildPolicy))
            throw new InvalidOperationException("Choose the current task and list.");
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await GetTaskAsync(connection, transaction, expected.Task.Id, cancellationToken).ConfigureAwait(false) != expected.Task)
            throw new InvalidOperationException("This task changed or was removed. Refresh before deleting it.");
        await DemandTaskCollectionAsync(connection, transaction, expected.Collection, removal.ListPolicy, cancellationToken)
            .ConfigureAwait(false);
        if (removal.ChildPolicy == PlannerTaskChildDeletion.RequireNoChildren &&
            await HasTaskChildrenAsync(connection, transaction, expected.Task.Id, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Move the subtasks before deleting this task.");
        // DetachChildren preserves the original legacy FK ON DELETE SET NULL behavior;
        // task completion history keeps its existing FK cascade semantics.
        await ExecuteAsync(connection, transaction, "DELETE FROM planner_tasks WHERE id=$id;", cancellationToken,
            ("$id", expected.Task.Id.ToString())).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task DemandTaskCollectionAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerCollection expected, PlannerTaskListPolicy policy, CancellationToken token)
    {
        var current = await ReadCollectionAsync(connection, transaction, expected.Id, token).ConfigureAwait(false);
        if (current is null || current != expected || (policy == PlannerTaskListPolicy.ActiveOnly && current.IsArchived))
            throw new InvalidOperationException("The task list changed or is no longer available. Refresh before editing.");
    }

    private static async Task<bool> HasTaskChildrenAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid taskId, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM planner_tasks WHERE parent_task_id=$id);";
        command.Parameters.AddWithValue("$id", taskId.ToString());
        return Convert.ToInt32(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>
    /// Retrieves completion history async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerTaskCompletion>> GetCompletionHistoryAsync(Guid taskId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_task_completions WHERE task_id=$taskId ORDER BY completed_at DESC;";
        command.Parameters.AddWithValue("$taskId", taskId.ToString());
        var result = new List<PlannerTaskCompletion>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new(reader.Guid("id"), reader.Guid("task_id"), reader.DateTimeOffset("completed_at"), reader.NullableDateTimeOffset("occurrence_due_at")));
        return result;
    }

    /// <summary>
    /// Retrieves calendars async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerCalendar>> GetCalendarsAsync(bool visibleOnly, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = visibleOnly ? "SELECT * FROM planner_calendars WHERE is_visible=1 ORDER BY provider,name;" : "SELECT * FROM planner_calendars ORDER BY provider,name;";
        var result = new List<PlannerCalendar>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadCalendar(reader));
        return result;
    }

    /// <summary>
    /// Performs upsert calendar asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertCalendarAsync(PlannerCalendar calendar, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(calendar.Name)) throw new ArgumentException("Calendar name is required.", nameof(calendar));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO planner_calendars(id,account_id,provider,provider_calendar_id,name,color,permission,is_visible,updated_at)
            VALUES($id,$accountId,$provider,$providerCalendarId,$name,$color,$permission,$isVisible,$updatedAt)
            ON CONFLICT(id) DO UPDATE SET account_id=excluded.account_id,provider=excluded.provider,provider_calendar_id=excluded.provider_calendar_id,
              name=excluded.name,color=excluded.color,permission=excluded.permission,is_visible=excluded.is_visible,updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", calendar.Id.ToString());
        command.Parameters.AddWithValue("$accountId", Db(calendar.AccountId?.ToString()));
        command.Parameters.AddWithValue("$provider", (int)calendar.Provider);
        command.Parameters.AddWithValue("$providerCalendarId", calendar.ProviderCalendarId);
        command.Parameters.AddWithValue("$name", calendar.Name.Trim());
        command.Parameters.AddWithValue("$color", calendar.Color);
        command.Parameters.AddWithValue("$permission", (int)calendar.Permission);
        command.Parameters.AddWithValue("$isVisible", calendar.IsVisible ? 1 : 0);
        command.Parameters.AddWithValue("$updatedAt", Timestamp(calendar.UpdatedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves events async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerEvent>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, Guid? calendarId, CancellationToken cancellationToken)
    {
        if (rangeEnd <= rangeStart) throw new ArgumentException("The calendar range must end after it starts.", nameof(rangeEnd));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = calendarId is null
            ? "SELECT * FROM planner_events WHERE deleted_at IS NULL AND starts_at < $rangeEnd AND (recurrence_rule IS NOT NULL OR ends_at > $rangeStart) ORDER BY starts_at,ends_at;"
            : "SELECT * FROM planner_events WHERE deleted_at IS NULL AND calendar_id=$calendarId AND starts_at < $rangeEnd AND (recurrence_rule IS NOT NULL OR ends_at > $rangeStart) ORDER BY starts_at,ends_at;";
        command.Parameters.AddWithValue("$rangeStart", Timestamp(rangeStart));
        command.Parameters.AddWithValue("$rangeEnd", Timestamp(rangeEnd));
        if (calendarId is not null) command.Parameters.AddWithValue("$calendarId", calendarId.Value.ToString());
        var result = new List<PlannerEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = ReadEvent(reader);
            if (string.IsNullOrWhiteSpace(item.RecurrenceRule))
            {
                if (item.EndsAt > rangeStart) result.Add(item);
            }
            else result.AddRange(ExpandRecurringEvent(item, rangeStart, rangeEnd, cancellationToken));
        }
        return result.OrderBy(item => item.StartsAt).ThenBy(item => item.EndsAt).ToArray();
    }

    /// <summary>
    /// Retrieves event async for the current operation.
    /// </summary>
    public async Task<PlannerEvent?> GetEventAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_events WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEvent(reader) : null;
    }

    /// <summary>
    /// Performs upsert event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertEventAsync(PlannerEvent plannerEvent, CancellationToken cancellationToken)
    {
        ValidateEvent(plannerEvent);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureCalendarWritableAsync(connection, transaction, plannerEvent.CalendarId, cancellationToken).ConfigureAwait(false);
        var existing = await GetEventAsync(connection, transaction, plannerEvent.Id, cancellationToken).ConfigureAwait(false);
        if (existing?.IsReadOnly == true) throw new InvalidOperationException("This provider event is read-only.");
        await WriteEventWithOutboxAsync(connection, transaction, plannerEvent, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs delete event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task DeleteEventAsync(Guid id, DateTimeOffset deletedAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var existing = await GetEventAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false);
        if (existing is null) return;
        if (existing.IsReadOnly) throw new InvalidOperationException("This provider event is read-only.");
        await RemoveEventWithOutboxAsync(connection, transaction, existing, deletedAt, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    async Task<PlannerEvent> IPlannerEventMutationRepository.CommitEventMutationAsync(PlannerEventMutation mutation, CancellationToken token)
    {
        var candidate = mutation.Candidate;
        ValidateEvent(candidate);
        if (candidate.CalendarId != mutation.Destination.Id || candidate.IsReadOnly || candidate.DeletedAt is not null)
            throw new InvalidOperationException("The event destination or identity is invalid.");
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        var actual = await GetEventAsync(connection, transaction, candidate.Id, token).ConfigureAwait(false);
        if (mutation.Expected is { } expected)
        {
            await DemandExactEventAsync(connection, transaction, expected, actual, mutation.CalendarPolicy, token).ConfigureAwait(false);
            if (candidate.Id != expected.Series.Id || candidate.CreatedAt != expected.Series.CreatedAt ||
                candidate.ProviderEventId != expected.Series.ProviderEventId || candidate.ProviderETag != expected.Series.ProviderETag)
                throw new InvalidOperationException("The event identity or provider binding changed.");
            if (mutation.Destination.Id != expected.Calendar.Id &&
                (mutation.Destination.Provider != CalendarProviderKind.Local || expected.Calendar.Provider != CalendarProviderKind.Local))
                throw new InvalidOperationException("Moving an event between provider calendars is not supported.");
        }
        else if (actual is not null || candidate.ProviderEventId is not null || candidate.ProviderETag is not null)
            throw new InvalidOperationException("The new event identity is already in use.");

        await DemandExactCalendarAsync(connection, transaction, mutation.Destination, mutation.CalendarPolicy, token).ConfigureAwait(false);
        await WriteEventWithOutboxAsync(connection, transaction, candidate, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return candidate;
    }

    async Task IPlannerEventMutationRepository.RemoveEventMutationAsync(PlannerEventRemoval removal, CancellationToken token)
    {
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        var actual = await GetEventAsync(connection, transaction, removal.Expected.Series.Id, token).ConfigureAwait(false);
        await DemandExactEventAsync(connection, transaction, removal.Expected, actual, removal.CalendarPolicy, token).ConfigureAwait(false);
        await RemoveEventWithOutboxAsync(connection, transaction, actual!, removal.DeletedAt, token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
    }

    private static async Task DemandExactEventAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerEventTarget expected, PlannerEvent? actual, PlannerEventCalendarPolicy policy, CancellationToken token)
    {
        if (actual is null || actual != expected.Series || actual.DeletedAt is not null ||
            actual.CalendarId != expected.Calendar.Id || actual.IsReadOnly)
            throw new InvalidOperationException("This event changed or was removed. Refresh Planner before editing it again.");
        await DemandExactCalendarAsync(connection, transaction, expected.Calendar, policy, token).ConfigureAwait(false);
    }

    private static async Task DemandExactCalendarAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerCalendar expected, PlannerEventCalendarPolicy policy, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM planner_calendars WHERE id=$id;";
        command.Parameters.AddWithValue("$id", expected.Id.ToString());
        PlannerCalendar? actual;
        await using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            actual = await reader.ReadAsync(token).ConfigureAwait(false) ? ReadCalendar(reader) : null;
        if (actual is null || actual != expected || !PlannerEventOperations.CanWrite(actual, policy))
            throw new InvalidOperationException("This calendar changed or is no longer editable. Refresh Planner first.");
        await EnsureCalendarWritableAsync(connection, transaction, expected.Id, token).ConfigureAwait(false);
    }

    // Single persistence/outbox paths shared with the original raw API. No
    // transport is invoked here; the same transactional outbox owns remote effects.
    private static async Task WriteEventWithOutboxAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerEvent item, CancellationToken token)
    {
        await UpsertEventAsync(connection, transaction, item, token).ConfigureAwait(false);
        await QueueOutboxIfRemoteAsync(connection, transaction, item, item.ProviderEventId is null ? "create" : "update", token).ConfigureAwait(false);
    }

    private static async Task RemoveEventWithOutboxAsync(SqliteConnection connection, SqliteTransaction transaction,
        PlannerEvent item, DateTimeOffset deletedAt, CancellationToken token)
    {
        await QueueOutboxIfRemoteAsync(connection, transaction, item, "delete", token).ConfigureAwait(false);
        await SoftDeleteEventAsync(connection, transaction, item.Id, deletedAt, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves calendar accounts async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<CalendarAccount>> GetCalendarAccountsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM calendar_accounts ORDER BY provider,display_name;";
        var result = new List<CalendarAccount>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadAccount(reader));
        return result;
    }

    /// <summary>
    /// Performs upsert calendar account asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertCalendarAccountAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        if (account.Provider == CalendarProviderKind.Local) throw new ArgumentException("Local calendars do not use provider accounts.", nameof(account));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO calendar_accounts(id,provider,display_name,account_identifier,status,status_message,last_synced_at,created_at,updated_at)
            VALUES($id,$provider,$displayName,$accountIdentifier,$status,$statusMessage,$lastSyncedAt,$createdAt,$updatedAt)
            ON CONFLICT(id) DO UPDATE SET display_name=excluded.display_name,account_identifier=excluded.account_identifier,status=excluded.status,
              status_message=excluded.status_message,last_synced_at=excluded.last_synced_at,updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", account.Id.ToString());
        command.Parameters.AddWithValue("$provider", (int)account.Provider);
        command.Parameters.AddWithValue("$displayName", account.DisplayName);
        command.Parameters.AddWithValue("$accountIdentifier", account.AccountIdentifier);
        command.Parameters.AddWithValue("$status", (int)account.Status);
        command.Parameters.AddWithValue("$statusMessage", Db(account.StatusMessage));
        command.Parameters.AddWithValue("$lastSyncedAt", Db(account.LastSyncedAt));
        command.Parameters.AddWithValue("$createdAt", Timestamp(account.CreatedAt));
        command.Parameters.AddWithValue("$updatedAt", Timestamp(account.UpdatedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves unresolved conflicts async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<CalendarConflict>> GetUnresolvedConflictsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM calendar_conflicts WHERE resolved_at IS NULL ORDER BY detected_at DESC;";
        var result = new List<CalendarConflict>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadConflict(reader));
        return result;
    }

    /// <summary>
    /// Performs resolve conflict asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task ResolveConflictAsync(Guid id, CalendarConflictResolution resolution, DateTimeOffset resolvedAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        CalendarConflict conflict;
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT * FROM calendar_conflicts WHERE id=$id AND resolved_at IS NULL;";
            select.Parameters.AddWithValue("$id", id.ToString());
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The calendar conflict no longer exists or has already been resolved.");
            conflict = ReadConflict(reader);
        }

        var haven = JsonSerializer.Deserialize<PlannerEvent>(conflict.HavenSnapshotJson)
                    ?? throw new InvalidOperationException("The saved 9to1 conflict snapshot is invalid.");
        var provider = JsonSerializer.Deserialize<PlannerEvent>(conflict.ProviderSnapshotJson)
                       ?? throw new InvalidOperationException("The saved provider conflict snapshot is invalid.");

        switch (resolution)
        {
            case CalendarConflictResolution.KeepHaven:
            {
                var retained = provider.DeletedAt is null
                    ? haven
                    : haven with { ProviderEventId = null, ProviderETag = null, DeletedAt = null, UpdatedAt = resolvedAt };
                await UpsertEventAsync(connection, transaction, retained, cancellationToken).ConfigureAwait(false);
                await QueueOutboxIfRemoteAsync(connection, transaction, retained,
                    retained.ProviderEventId is null ? "create" : "update", cancellationToken).ConfigureAwait(false);
                break;
            }
            case CalendarConflictResolution.KeepProvider:
                await ExecuteAsync(connection, transaction, "DELETE FROM calendar_outbox WHERE event_id=$eventId;",
                    cancellationToken, ("$eventId", haven.Id.ToString())).ConfigureAwait(false);
                if (provider.DeletedAt is null)
                    await UpsertEventAsync(connection, transaction, provider, cancellationToken).ConfigureAwait(false);
                else
                    await SoftDeleteEventAsync(connection, transaction, haven.Id, resolvedAt, cancellationToken).ConfigureAwait(false);
                break;
            case CalendarConflictResolution.Duplicate:
            {
                await ExecuteAsync(connection, transaction, "DELETE FROM calendar_outbox WHERE event_id=$eventId;",
                    cancellationToken, ("$eventId", haven.Id.ToString())).ConfigureAwait(false);
                if (provider.DeletedAt is null)
                    await UpsertEventAsync(connection, transaction, provider, cancellationToken).ConfigureAwait(false);
                else
                    await SoftDeleteEventAsync(connection, transaction, haven.Id, resolvedAt, cancellationToken).ConfigureAwait(false);

                // Keep the Haven edit as a private local copy. This deliberately avoids creating
                // duplicate meetings or sending provider invitations while preserving both versions.
                var localCopy = haven with
                {
                    Id = Guid.NewGuid(),
                    CalendarId = PlannerDefaults.LocalCalendarId,
                    Title = haven.Title + " (9to1 copy)",
                    IsReadOnly = false,
                    ProviderEventId = null,
                    ProviderETag = null,
                    CreatedAt = resolvedAt,
                    UpdatedAt = resolvedAt,
                    DeletedAt = null
                };
                await UpsertEventAsync(connection, transaction, localCopy, cancellationToken).ConfigureAwait(false);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(resolution));
        }

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE calendar_conflicts SET resolved_at=$resolvedAt,resolution=$resolution WHERE id=$id AND resolved_at IS NULL;";
            update.Parameters.AddWithValue("$resolvedAt", Timestamp(resolvedAt));
            update.Parameters.AddWithValue("$resolution", (int)resolution);
            update.Parameters.AddWithValue("$id", id.ToString());
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves due reminders async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<PlannerReminder>> GetDueRemindersAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT $taskKind AS entity_kind,id AS entity_id,title,reminder_at,COALESCE(due_at,starts_at,reminder_at) AS occurrence_at
              FROM planner_tasks task
             WHERE reminder_at IS NOT NULL AND reminder_at <= $now AND status NOT IN ($completed,$cancelled)
               AND NOT EXISTS(SELECT 1 FROM planner_reminder_deliveries delivery
                    WHERE delivery.entity_kind=$taskKind AND delivery.entity_id=task.id
                      AND delivery.occurrence_at=COALESCE(task.due_at,task.starts_at,task.reminder_at))
            UNION ALL
            SELECT $eventKind AS entity_kind,id AS entity_id,title,reminder_at,starts_at AS occurrence_at
              FROM planner_events event
             WHERE deleted_at IS NULL AND reminder_at IS NOT NULL AND reminder_at <= $now
               AND (recurrence_rule IS NULL OR trim(recurrence_rule) = '')
               AND NOT EXISTS(SELECT 1 FROM planner_reminder_deliveries delivery
                    WHERE delivery.entity_kind=$eventKind AND delivery.entity_id=event.id AND delivery.occurrence_at=event.starts_at)
            ORDER BY reminder_at,entity_kind,entity_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$taskKind", (int)PlannerReminderKind.Task);
        command.Parameters.AddWithValue("$eventKind", (int)PlannerReminderKind.Event);
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.Parameters.AddWithValue("$completed", (int)PlannerTaskStatus.Completed);
        command.Parameters.AddWithValue("$cancelled", (int)PlannerTaskStatus.Cancelled);
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<PlannerReminder>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(new((PlannerReminderKind)reader.Int32("entity_kind"), reader.Guid("entity_id"), reader.String("title"), reader.DateTimeOffset("reminder_at"), reader.DateTimeOffset("occurrence_at")));

        // A series has one row, but delivery receipts are per occurrence. On
        // recovery consider only the latest due start, never the missed backlog.
        await using var recurring = connection.CreateCommand();
        recurring.CommandText = """
            SELECT * FROM planner_events
            WHERE deleted_at IS NULL AND reminder_at IS NOT NULL AND reminder_at <= $now
              AND recurrence_rule IS NOT NULL AND trim(recurrence_rule) <> '';
            """;
        recurring.Parameters.AddWithValue("$now", Timestamp(now));
        await using var delivered = connection.CreateCommand();
        delivered.CommandText = """
            SELECT EXISTS(SELECT 1 FROM planner_reminder_deliveries
                WHERE entity_kind=$eventKind AND entity_id=$id AND occurrence_at=$occurrence);
            """;
        delivered.Parameters.AddWithValue("$eventKind", (int)PlannerReminderKind.Event);
        var id = delivered.Parameters.Add("$id", SqliteType.Text);
        var at = delivered.Parameters.Add("$occurrence", SqliteType.Text);
        await using (var reader = await recurring.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var series = ReadEvent(reader);
                var through = series.StartsAt.UtcTicks + (now - series.ReminderAt!.Value).Ticks;
                var latest = PlannerRecurrence.LatestOccurrence(series.StartsAt, series.RecurrenceRule!, series.TimeZoneId,
                    new DateTimeOffset(Math.Min(through, DateTimeOffset.MaxValue.Ticks), TimeSpan.Zero), cancellationToken, series.IsAllDay);
                if (latest is not { } start) continue;
                var occurrence = ProjectOccurrence(series, start);
                var reminder = occurrence.ReminderAt!.Value;
                if (reminder < occurrence.EndsAt && occurrence.EndsAt <= now) continue;
                id.Value = series.Id.ToString();
                at.Value = Timestamp(start);
                if (Convert.ToInt32(await delivered.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0)
                    continue;
                result.Add(new(PlannerReminderKind.Event, series.Id, series.Title, reminder, start));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.OrderBy(item => item.ReminderAt).ThenBy(item => item.Kind)
            .ThenBy(item => item.EntityId).Take(limit).ToArray();
    }

    /// <summary>
    /// Performs mark reminder delivered asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task MarkReminderDeliveredAsync(PlannerReminder reminder, DateTimeOffset deliveredAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO planner_reminder_deliveries(entity_kind,entity_id,occurrence_at,delivered_at) VALUES($kind,$entityId,$occurrenceAt,$deliveredAt);";
        command.Parameters.AddWithValue("$kind", (int)reminder.Kind);
        command.Parameters.AddWithValue("$entityId", reminder.EntityId.ToString());
        command.Parameters.AddWithValue("$occurrenceAt", Timestamp(reminder.OccurrenceAt));
        command.Parameters.AddWithValue("$deliveredAt", Timestamp(deliveredAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlannerStructuredEntityEnvelope?> GetAsync(PlannerStructuredEntityKind kind, Guid id, CancellationToken cancellationToken)
    {
        ValidateStructuredKind(kind);
        if (id == Guid.Empty) throw new ArgumentException("A stable entity ID is required.", nameof(id));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_rich_entities WHERE entity_type=$kind AND id=$id AND deleted_at IS NULL;";
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadStructuredEntity(reader) : null;
    }

    public async Task<PlannerStructuredEntityPage> ListAsync(PlannerStructuredEntityQuery query, CancellationToken cancellationToken)
    {
        ValidateStructuredKind(query.Kind);
        if (query.PageSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(query), "Page size must be between 1 and 200.");
        if (query.DueBefore is { } before && query.DueAfter is { } after && before <= after)
            throw new ArgumentException("DueBefore must be later than DueAfter.", nameof(query));

        var filterHash = StructuredQueryHash(query);
        var cursor = ParseStructuredCursor(query.ContinuationToken, query.Kind, filterHash);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var clauses = new List<string> { "entity_type=$kind" };
        command.Parameters.AddWithValue("$kind", (int)query.Kind);
        if (!query.IncludeDeleted) clauses.Add("deleted_at IS NULL");
        if (query.Status is { } status) { clauses.Add("status=$status"); command.Parameters.AddWithValue("$status", status); }
        if (query.DueAfter is { } dueAfter) { clauses.Add("due_at >= $dueAfter"); command.Parameters.AddWithValue("$dueAfter", Timestamp(dueAfter)); }
        if (query.DueBefore is { } dueBefore) { clauses.Add("due_at < $dueBefore"); command.Parameters.AddWithValue("$dueBefore", Timestamp(dueBefore)); }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            clauses.Add("name LIKE $search ESCAPE '\\'");
            command.Parameters.AddWithValue("$search", $"%{EscapeLike(query.Search.Trim())}%");
        }
        if (cursor is not null)
        {
            clauses.Add("(modified_at < $cursorTime OR (modified_at = $cursorTime AND id > $cursorId))");
            command.Parameters.AddWithValue("$cursorTime", cursor.ModifiedAt);
            command.Parameters.AddWithValue("$cursorId", cursor.Id);
        }
        command.CommandText = $"SELECT * FROM planner_rich_entities WHERE {string.Join(" AND ", clauses)} ORDER BY modified_at DESC,id ASC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", query.PageSize + 1);
        var rows = new List<PlannerStructuredEntityEnvelope>(query.PageSize + 1);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(ReadStructuredEntity(reader));

        var hasMore = rows.Count > query.PageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var next = hasMore && rows.Count > 0
            ? SerializeStructuredCursor(new StructuredEntityCursor(query.Kind, filterHash, Timestamp(rows[^1].ModifiedAt), rows[^1].Id.ToString()))
            : null;
        return new PlannerStructuredEntityPage(rows, next);
    }

    public async Task<PlannerStructuredEntityEnvelope> UpsertAsync(
        PlannerStructuredEntityEnvelope entity,
        long? expectedRevision,
        string? eventType,
        string? occurrenceId,
        string eventPayloadJson,
        CancellationToken cancellationToken)
    {
        ValidateStructuredEntity(entity);
        if (!IsJsonObject(entity.PayloadJson)) throw new ArgumentException("Entity payload must be a JSON object.", nameof(entity));
        if (!IsValidJson(eventPayloadJson)) throw new ArgumentException("Automation event payload must be valid JSON.", nameof(eventPayloadJson));
        if (!string.IsNullOrWhiteSpace(eventType) && string.IsNullOrWhiteSpace(eventType.Trim()))
            throw new ArgumentException("Event type cannot be blank.", nameof(eventType));

        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var current = await GetStructuredEntityAsync(connection, transaction, entity.Kind, entity.Id, cancellationToken).ConfigureAwait(false);
        if (expectedRevision is null)
        {
            if (current is not null) throw new PlannerRevisionConflictException(entity.Kind, entity.Id, expectedRevision, current.Revision);
            entity = entity with { Revision = 1, DeletedAt = null };
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO planner_rich_entities(id,entity_type,schema_version,name,status,due_at,revision,payload_json,created_at,modified_at,deleted_at) VALUES($id,$kind,$schemaVersion,$name,$status,$dueAt,$revision,$payload,$createdAt,$modifiedAt,NULL);";
            AddStructuredEntityParameters(insert, entity);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (current is null || current.Revision != expectedRevision.Value)
                throw new PlannerRevisionConflictException(entity.Kind, entity.Id, expectedRevision, current?.Revision);
            entity = entity with { Revision = checked(current.Revision + 1), CreatedAt = current.CreatedAt, DeletedAt = null };
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE planner_rich_entities SET schema_version=$schemaVersion,name=$name,status=$status,due_at=$dueAt,revision=$revision,payload_json=$payload,modified_at=$modifiedAt,deleted_at=NULL WHERE id=$id AND entity_type=$kind AND revision=$expectedRevision AND deleted_at IS NULL;";
            AddStructuredEntityParameters(update, entity);
            update.Parameters.AddWithValue("$expectedRevision", expectedRevision.Value);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new PlannerRevisionConflictException(entity.Kind, entity.Id, expectedRevision, current.Revision);
        }
        if (!string.IsNullOrWhiteSpace(eventType))
            await InsertPlannerAutomationEventAsync(connection, transaction, entity, eventType.Trim(), occurrenceId, eventPayloadJson, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return entity;
    }

    public async Task<PlannerStructuredEntityEnvelope> SetDeletedAsync(
        PlannerStructuredEntityKind kind,
        Guid id,
        long expectedRevision,
        DateTimeOffset? deletedAt,
        CancellationToken cancellationToken)
    {
        ValidateStructuredKind(kind);
        if (id == Guid.Empty) throw new ArgumentException("A stable entity ID is required.", nameof(id));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var current = await GetStructuredEntityAsync(connection, transaction, kind, id, cancellationToken).ConfigureAwait(false);
        if (current is null || current.Revision != expectedRevision)
            throw new PlannerRevisionConflictException(kind, id, expectedRevision, current?.Revision);
        var modifiedAt = deletedAt ?? DateTimeOffset.UtcNow;
        var updated = current with { Revision = checked(current.Revision + 1), ModifiedAt = modifiedAt, DeletedAt = deletedAt,
            PayloadJson = UpdateStructuredPayloadMetadata(current.PayloadJson, checked(current.Revision + 1), deletedAt) };
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE planner_rich_entities SET revision=$revision,modified_at=$modifiedAt,deleted_at=$deletedAt,payload_json=$payload WHERE id=$id AND entity_type=$kind AND revision=$expectedRevision AND (($restore=0 AND deleted_at IS NULL) OR ($restore=1 AND deleted_at IS NOT NULL));";
            update.Parameters.AddWithValue("$revision", updated.Revision);
            update.Parameters.AddWithValue("$modifiedAt", Timestamp(updated.ModifiedAt));
            update.Parameters.AddWithValue("$deletedAt", Db(updated.DeletedAt));
            update.Parameters.AddWithValue("$payload", updated.PayloadJson);
            update.Parameters.AddWithValue("$id", id.ToString());
            update.Parameters.AddWithValue("$kind", (int)kind);
            update.Parameters.AddWithValue("$expectedRevision", expectedRevision);
            update.Parameters.AddWithValue("$restore", deletedAt is null ? 1 : 0);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new PlannerRevisionConflictException(kind, id, expectedRevision, current.Revision);
        }
        var eventType = deletedAt is null ? "PlannerEntityRestored" : "PlannerEntityDeleted";
        var payload = JsonSerializer.Serialize(new { entityId = id, entityKind = kind, revision = updated.Revision });
        await InsertPlannerAutomationEventAsync(connection, transaction, updated, eventType, null, payload, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<IReadOnlyList<PlannerAutomationEventRecord>> GetPendingAutomationEventsAsync(int limit, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_automation_event_outbox WHERE published_at IS NULL ORDER BY created_at,event_id LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);
        var events = new List<PlannerAutomationEventRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) events.Add(ReadPlannerAutomationEvent(reader));
        return events;
    }

    public async Task MarkAutomationEventPublishedAsync(Guid eventId, DateTimeOffset publishedAt, CancellationToken cancellationToken)
    {
        if (eventId == Guid.Empty) throw new ArgumentException("A stable event ID is required.", nameof(eventId));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE planner_automation_event_outbox SET published_at=$publishedAt,last_error=NULL WHERE event_id=$id AND published_at IS NULL;";
        command.Parameters.AddWithValue("$publishedAt", Timestamp(publishedAt));
        command.Parameters.AddWithValue("$id", eventId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordAutomationEventFailureAsync(Guid eventId, string error, CancellationToken cancellationToken)
    {
        if (eventId == Guid.Empty) throw new ArgumentException("A stable event ID is required.", nameof(eventId));
        if (string.IsNullOrWhiteSpace(error)) throw new ArgumentException("An error description is required.", nameof(error));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE planner_automation_event_outbox SET attempt_count=attempt_count+1,last_error=$error WHERE event_id=$id AND published_at IS NULL;";
        command.Parameters.AddWithValue("$error", error.Trim());
        command.Parameters.AddWithValue("$id", eventId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private const int CurrentStructuredSchemaVersion = 1;
    private sealed record StructuredEntityCursor(PlannerStructuredEntityKind Kind, string FilterHash, string ModifiedAt, string Id);

    private static void ValidateStructuredKind(PlannerStructuredEntityKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
    }

    private static void ValidateStructuredEntity(PlannerStructuredEntityEnvelope entity)
    {
        ValidateStructuredKind(entity.Kind);
        if (entity.Id == Guid.Empty) throw new ArgumentException("A stable entity ID is required.", nameof(entity));
        if (entity.SchemaVersion != CurrentStructuredSchemaVersion) throw new InvalidDataException($"Unsupported Planner entity schema version {entity.SchemaVersion}.");
        if (string.IsNullOrWhiteSpace(entity.Name)) throw new ArgumentException("Entity name is required.", nameof(entity));
        if (entity.Revision < 1) throw new ArgumentOutOfRangeException(nameof(entity), "Entity revision must be positive.");
    }

    private static string StructuredQueryHash(PlannerStructuredEntityQuery query)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            kind = (int)query.Kind,
            query.Status,
            dueBefore = query.DueBefore is null ? null : Timestamp(query.DueBefore.Value),
            dueAfter = query.DueAfter is null ? null : Timestamp(query.DueAfter.Value),
            search = query.Search?.Trim(),
            query.IncludeDeleted
        });
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    private static string SerializeStructuredCursor(StructuredEntityCursor cursor) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(cursor)));

    private static StructuredEntityCursor? ParseStructuredCursor(string? token, PlannerStructuredEntityKind kind, string filterHash)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var cursor = JsonSerializer.Deserialize<StructuredEntityCursor>(json);
            if (cursor is null || cursor.Kind != kind || !string.Equals(cursor.FilterHash, filterHash, StringComparison.Ordinal)
                || !Guid.TryParse(cursor.Id, out _))
                throw new ArgumentException("Continuation token does not match this Planner query.", nameof(token));
            return cursor;
        }
        catch (FormatException exception) { throw new ArgumentException("Continuation token is invalid.", nameof(token), exception); }
        catch (JsonException exception) { throw new ArgumentException("Continuation token is invalid.", nameof(token), exception); }
    }

    private static PlannerStructuredEntityEnvelope ReadStructuredEntity(SqliteDataReader reader)
    {
        var version = reader.Int32("schema_version");
        if (version != CurrentStructuredSchemaVersion) throw new InvalidDataException($"Unsupported Planner entity schema version {version}.");
        var kind = (PlannerStructuredEntityKind)reader.Int32("entity_type");
        ValidateStructuredKind(kind);
        return new PlannerStructuredEntityEnvelope(
            reader.Guid("id"),
            kind,
            version,
            reader.String("name"),
            NullableInt32(reader, "status"),
            reader.NullableDateTimeOffset("due_at"),
            Convert.ToInt64(reader["revision"], CultureInfo.InvariantCulture),
            reader.String("payload_json"),
            reader.DateTimeOffset("created_at"),
            reader.DateTimeOffset("modified_at"),
            reader.NullableDateTimeOffset("deleted_at"));
    }

    private static void AddStructuredEntityParameters(SqliteCommand command, PlannerStructuredEntityEnvelope entity)
    {
        command.Parameters.AddWithValue("$id", entity.Id.ToString());
        command.Parameters.AddWithValue("$kind", (int)entity.Kind);
        command.Parameters.AddWithValue("$schemaVersion", entity.SchemaVersion);
        command.Parameters.AddWithValue("$name", entity.Name.Trim());
        command.Parameters.AddWithValue("$status", entity.Status is null ? DBNull.Value : entity.Status.Value);
        command.Parameters.AddWithValue("$dueAt", Db(entity.DueAt));
        command.Parameters.AddWithValue("$revision", entity.Revision);
        command.Parameters.AddWithValue("$payload", entity.PayloadJson);
        command.Parameters.AddWithValue("$createdAt", Timestamp(entity.CreatedAt));
        command.Parameters.AddWithValue("$modifiedAt", Timestamp(entity.ModifiedAt));
    }

    private static string UpdateStructuredPayloadMetadata(string payloadJson, long revision, DateTimeOffset? deletedAt)
    {
        var payload = JsonNode.Parse(payloadJson) as JsonObject
            ?? throw new InvalidDataException("Structured Planner payload must be a JSON object.");
        payload["revision"] = revision;
        if (payload["schedule"] is JsonObject schedule) schedule["revision"] = revision;
        payload["deletedAt"] = deletedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return payload.ToJsonString();
    }

    private static async Task<PlannerStructuredEntityEnvelope?> GetStructuredEntityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        PlannerStructuredEntityKind kind,
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM planner_rich_entities WHERE entity_type=$kind AND id=$id;";
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadStructuredEntity(reader) : null;
    }

    private static async Task InsertPlannerAutomationEventAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        PlannerStructuredEntityEnvelope entity,
        string eventType,
        string? occurrenceId,
        string payload,
        CancellationToken cancellationToken)
    {
        var eventIdentity = $"{(int)entity.Kind}|{entity.Id:N}|{entity.Revision}|{eventType}|{occurrenceId ?? string.Empty}";
        var eventId = new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(eventIdentity)).AsSpan(0, 16));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO planner_automation_event_outbox(event_id,entity_type,entity_id,entity_revision,event_type,occurrence_id,payload_json,created_at,published_at,attempt_count,last_error) VALUES($eventId,$kind,$entityId,$revision,$eventType,$occurrenceId,$payload,$createdAt,NULL,0,NULL);";
        command.Parameters.AddWithValue("$eventId", eventId.ToString());
        command.Parameters.AddWithValue("$kind", (int)entity.Kind);
        command.Parameters.AddWithValue("$entityId", entity.Id.ToString());
        command.Parameters.AddWithValue("$revision", entity.Revision);
        command.Parameters.AddWithValue("$eventType", eventType);
        command.Parameters.AddWithValue("$occurrenceId", Db(occurrenceId));
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$createdAt", Timestamp(entity.ModifiedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static PlannerAutomationEventRecord ReadPlannerAutomationEvent(SqliteDataReader reader)
    {
        var kind = (PlannerStructuredEntityKind)reader.Int32("entity_type");
        ValidateStructuredKind(kind);
        return new(reader.Guid("event_id"), kind, reader.Guid("entity_id"),
            Convert.ToInt64(reader["entity_revision"], CultureInfo.InvariantCulture), reader.String("event_type"),
            reader.NullableString("occurrence_id"), reader.String("payload_json"), reader.DateTimeOffset("created_at"),
            reader.NullableDateTimeOffset("published_at"), reader.Int32("attempt_count"), reader.NullableString("last_error"));
    }

    /// <summary>
    /// Retrieves calendar async for the current operation.
    /// </summary>
    public async Task<PlannerCalendar?> GetCalendarAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_calendars WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadCalendar(reader) : null;
    }

    /// <summary>
    /// Retrieves calendar by provider id async for the current operation.
    /// </summary>
    public async Task<PlannerCalendar?> GetCalendarByProviderIdAsync(Guid accountId, string providerCalendarId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_calendars WHERE account_id=$accountId AND provider_calendar_id=$providerCalendarId;";
        command.Parameters.AddWithValue("$accountId", accountId.ToString());
        command.Parameters.AddWithValue("$providerCalendarId", providerCalendarId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadCalendar(reader) : null;
    }

    /// <summary>
    /// Retrieves event by provider id async for the current operation.
    /// </summary>
    public async Task<PlannerEvent?> GetEventByProviderIdAsync(Guid calendarId, string providerEventId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM planner_events WHERE calendar_id=$calendarId AND provider_event_id=$providerEventId;";
        command.Parameters.AddWithValue("$calendarId", calendarId.ToString());
        command.Parameters.AddWithValue("$providerEventId", providerEventId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEvent(reader) : null;
    }

    /// <summary>
    /// Performs upsert provider event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertProviderEventAsync(PlannerEvent plannerEvent, CancellationToken cancellationToken)
    {
        ValidateEvent(plannerEvent);
        if (string.IsNullOrWhiteSpace(plannerEvent.ProviderEventId)) throw new ArgumentException("Provider event ID is required.", nameof(plannerEvent));
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await UpsertEventAsync(connection, transaction, plannerEvent, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs delete provider event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task DeleteProviderEventAsync(Guid calendarId, string providerEventId, DateTimeOffset deletedAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE planner_events SET deleted_at=$deletedAt,updated_at=$deletedAt WHERE calendar_id=$calendarId AND provider_event_id=$providerEventId;";
        command.Parameters.AddWithValue("$deletedAt", Timestamp(deletedAt));
        command.Parameters.AddWithValue("$calendarId", calendarId.ToString());
        command.Parameters.AddWithValue("$providerEventId", providerEventId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves sync cursor async for the current operation.
    /// </summary>
    public async Task<CalendarSyncCursor?> GetSyncCursorAsync(Guid accountId, Guid calendarId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM calendar_sync_state WHERE account_id=$accountId AND calendar_id=$calendarId;";
        command.Parameters.AddWithValue("$accountId", accountId.ToString());
        command.Parameters.AddWithValue("$calendarId", calendarId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new(accountId, calendarId, reader.NullableString("sync_cursor"), reader.NullableString("delta_link"), reader.NullableDateTimeOffset("window_start"), reader.NullableDateTimeOffset("window_end"), reader.NullableDateTimeOffset("last_synced_at"))
            : null;
    }

    /// <summary>
    /// Performs upsert sync cursor asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertSyncCursorAsync(CalendarSyncCursor cursor, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO calendar_sync_state(account_id,calendar_id,sync_cursor,delta_link,window_start,window_end,last_synced_at)
            VALUES($accountId,$calendarId,$syncCursor,$deltaLink,$windowStart,$windowEnd,$lastSyncedAt)
            ON CONFLICT(account_id,calendar_id) DO UPDATE SET sync_cursor=excluded.sync_cursor,delta_link=excluded.delta_link,
              window_start=excluded.window_start,window_end=excluded.window_end,last_synced_at=excluded.last_synced_at;
            """;
        command.Parameters.AddWithValue("$accountId", cursor.AccountId.ToString());
        command.Parameters.AddWithValue("$calendarId", cursor.CalendarId.ToString());
        command.Parameters.AddWithValue("$syncCursor", Db(cursor.SyncCursor));
        command.Parameters.AddWithValue("$deltaLink", Db(cursor.DeltaLink));
        command.Parameters.AddWithValue("$windowStart", Db(cursor.WindowStart));
        command.Parameters.AddWithValue("$windowEnd", Db(cursor.WindowEnd));
        command.Parameters.AddWithValue("$lastSyncedAt", Db(cursor.LastSyncedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves due outbox async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<CalendarOutboxItem>> GetDueOutboxAsync(Guid accountId, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM calendar_outbox WHERE account_id=$accountId AND next_attempt_at <= $now ORDER BY created_at LIMIT $limit;";
        command.Parameters.AddWithValue("$accountId", accountId.ToString());
        command.Parameters.AddWithValue("$now", Timestamp(now));
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        var result = new List<CalendarOutboxItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new(reader.Guid("id"), reader.Guid("account_id"), reader.NullableGuid("event_id"), reader.String("operation"), reader.String("payload_json"),
                reader.Int32("attempt_count"), reader.DateTimeOffset("next_attempt_at"), reader.NullableString("last_error"), reader.DateTimeOffset("created_at")));
        return result;
    }

    /// <summary>
    /// Performs complete outbox asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task CompleteOutboxAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM calendar_outbox WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs fail outbox asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task FailOutboxAsync(Guid id, string error, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE calendar_outbox SET attempt_count=attempt_count+1,last_error=$error,next_attempt_at=$nextAttemptAt WHERE id=$id;";
        command.Parameters.AddWithValue("$error", error.Length > 2000 ? error[..2000] : error);
        command.Parameters.AddWithValue("$nextAttemptAt", Timestamp(nextAttemptAt));
        command.Parameters.AddWithValue("$id", id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs add conflict asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task AddConflictAsync(CalendarConflict conflict, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO calendar_conflicts(id,event_id,account_id,haven_snapshot_json,provider_snapshot_json,detected_at,resolved_at,resolution)
            VALUES($id,$eventId,$accountId,$haven,$provider,$detectedAt,$resolvedAt,$resolution);
            """;
        command.Parameters.AddWithValue("$id", conflict.Id.ToString());
        command.Parameters.AddWithValue("$eventId", conflict.EventId.ToString());
        command.Parameters.AddWithValue("$accountId", conflict.AccountId.ToString());
        command.Parameters.AddWithValue("$haven", conflict.HavenSnapshotJson);
        command.Parameters.AddWithValue("$provider", conflict.ProviderSnapshotJson);
        command.Parameters.AddWithValue("$detectedAt", Timestamp(conflict.DetectedAt));
        command.Parameters.AddWithValue("$resolvedAt", Db(conflict.ResolvedAt));
        command.Parameters.AddWithValue("$resolution", conflict.Resolution is null ? DBNull.Value : (int)conflict.Resolution.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reports whether unresolved conflict async applies to the current state.
    /// </summary>
    public async Task<bool> HasUnresolvedConflictAsync(Guid eventId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM calendar_conflicts WHERE event_id=$eventId AND resolved_at IS NULL);";
        command.Parameters.AddWithValue("$eventId", eventId.ToString());
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>
    /// Performs apply proposal asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task ApplyProposalAsync(PlannerChangeProposal proposal, CancellationToken cancellationToken)
    {
        var changes = proposal.Changes.ToArray();
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await ValidateProposalReplayAsync(connection, transaction, changes, cancellationToken).ConfigureAwait(false);
        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var payload = JsonDocument.Parse(change.PayloadJson);
            await ApplyChangeAsync(connection, transaction, change, payload.RootElement, cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ValidateProposalReplayAsync(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<PlannerProposedChange> changes, CancellationToken cancellationToken)
    {
        var identities = new HashSet<Guid>();
        var recordedCompletions = 0;
        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!identities.Add(change.Id))
                throw new InvalidOperationException("A proposal must not reuse a change identity. Review the proposed changes before applying them.");
            if (change.Kind != PlannerChangeKind.CompleteTask) continue;
            if (change.Id == Guid.Empty)
                throw new InvalidOperationException("A task completion change requires a stable identity.");
            var taskId = RequiredId(change);
            await using var receipt = connection.CreateCommand();
            receipt.Transaction = transaction;
            receipt.CommandText = "SELECT task_id FROM planner_task_completions WHERE id=$id;";
            receipt.Parameters.AddWithValue("$id", change.Id.ToString());
            var owner = await receipt.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (owner is not string recordedTask) continue;
            if (recordedTask != taskId.ToString())
                throw new InvalidOperationException("The completion change identity belongs to another task.");
            recordedCompletions++;
        }

        // A completion receipt proves only that exact completion. Replaying other
        // changes could rewind its occurrence or overwrite later edits before the
        // completion itself is skipped. Admit only a fully receipted completion-only
        // retry, or a proposal with no recorded completion, before any mutation.
        if (recordedCompletions != 0 && recordedCompletions != changes.Count)
            throw new InvalidOperationException("This proposal contains an already recorded task completion and other changes. Review the remaining changes before applying a new proposal. No changes were applied.");
    }

    /// <summary>
    /// Performs apply change asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task ApplyChangeAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerProposedChange change, JsonElement payload, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        switch (change.Kind)
        {
            case PlannerChangeKind.CreateTask:
            {
                if (await GetTaskAsync(connection, transaction, change.Id, cancellationToken).ConfigureAwait(false) is not null) break;
                var task = NewTask(change.Id, payload, now);
                ValidateTask(task);
                await ValidateTaskHierarchyAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
                await UpsertTaskAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
                break;
            }
            case PlannerChangeKind.UpdateTask:
            {
                var existing = await GetTaskAsync(connection, transaction, RequiredId(change), cancellationToken).ConfigureAwait(false)
                               ?? throw new InvalidOperationException("The task in this proposal no longer exists.");
                var task = MergeTask(existing, payload, now);
                ValidateTask(task);
                await ValidateTaskHierarchyAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
                await UpsertTaskAsync(connection, transaction, task, cancellationToken).ConfigureAwait(false);
                break;
            }
            case PlannerChangeKind.CompleteTask:
            {
                var task = await GetTaskAsync(connection, transaction, RequiredId(change), cancellationToken).ConfigureAwait(false)
                           ?? throw new InvalidOperationException("The task in this proposal no longer exists.");
                await CompleteTaskAsync(connection, transaction, task, now, cancellationToken, change.Id).ConfigureAwait(false);
                break;
            }
            case PlannerChangeKind.DeleteTask:
                await ExecuteAsync(connection, transaction, "DELETE FROM planner_tasks WHERE id=$id;", cancellationToken,
                    ("$id", RequiredId(change).ToString())).ConfigureAwait(false);
                break;
            case PlannerChangeKind.CreateEvent:
            {
                if (await GetEventAsync(connection, transaction, change.Id, cancellationToken).ConfigureAwait(false) is not null) break;
                var plannerEvent = NewEvent(change.Id, payload, now);
                ValidateEvent(plannerEvent);
                await EnsureCalendarWritableAsync(connection, transaction, plannerEvent.CalendarId, cancellationToken).ConfigureAwait(false);
                await UpsertEventAsync(connection, transaction, plannerEvent, cancellationToken).ConfigureAwait(false);
                await QueueOutboxIfRemoteAsync(connection, transaction, plannerEvent, "create", cancellationToken).ConfigureAwait(false);
                break;
            }
            case PlannerChangeKind.UpdateEvent:
            {
                var existing = await GetEventAsync(connection, transaction, RequiredId(change), cancellationToken).ConfigureAwait(false)
                               ?? throw new InvalidOperationException("The event in this proposal no longer exists.");
                if (existing.IsReadOnly) throw new InvalidOperationException("The proposal cannot change a read-only provider event.");
                var plannerEvent = MergeEvent(existing, payload, now);
                ValidateEvent(plannerEvent);
                await EnsureCalendarWritableAsync(connection, transaction, plannerEvent.CalendarId, cancellationToken).ConfigureAwait(false);
                await UpsertEventAsync(connection, transaction, plannerEvent, cancellationToken).ConfigureAwait(false);
                await QueueOutboxIfRemoteAsync(connection, transaction, plannerEvent, plannerEvent.ProviderEventId is null ? "create" : "update", cancellationToken).ConfigureAwait(false);
                break;
            }
            case PlannerChangeKind.DeleteEvent:
            {
                var existing = await GetEventAsync(connection, transaction, RequiredId(change), cancellationToken).ConfigureAwait(false);
                if (existing?.IsReadOnly == true) throw new InvalidOperationException("The proposal cannot delete a read-only provider event.");
                if (existing is not null)
                {
                    await QueueOutboxIfRemoteAsync(connection, transaction, existing, "delete", cancellationToken).ConfigureAwait(false);
                    await SoftDeleteEventAsync(connection, transaction, existing.Id, now, cancellationToken).ConfigureAwait(false);
                }
                break;
            }
            default: throw new ArgumentOutOfRangeException(nameof(change), change.Kind, "Unsupported planner operation.");
        }
    }

    /// <summary>
    /// Performs the new task step owned by this component.
    /// </summary>
    private static PlannerTask NewTask(Guid id, JsonElement value, DateTimeOffset now) => new(
        id, RequiredGuid(value, "collectionId"), OptionalGuid(value, "parentTaskId"), RequiredString(value, "title"),
        OptionalString(value, "notes") ?? string.Empty, OptionalEnum(value, "priority", PlannerPriority.None),
        OptionalEnum(value, "status", PlannerTaskStatus.Inbox), JsonValue(value, "tags", "[]"), OptionalInt(value, "estimatedMinutes"),
        OptionalDate(value, "startsAt"), OptionalDate(value, "dueAt"), OptionalString(value, "recurrenceRule"), OptionalDate(value, "reminderAt"),
        null, OptionalInt(value, "sortOrder") ?? 0, now, now, OptionalString(value, "timeZoneId") ?? "UTC");

    /// <summary>
    /// Performs the merge task step owned by this component.
    /// </summary>
    private static PlannerTask MergeTask(PlannerTask task, JsonElement value, DateTimeOffset now) => task with
    {
        CollectionId = OptionalGuid(value, "collectionId") ?? task.CollectionId,
        ParentTaskId = HasProperty(value, "parentTaskId") ? OptionalGuid(value, "parentTaskId") : task.ParentTaskId,
        Title = OptionalString(value, "title") ?? task.Title,
        Notes = OptionalString(value, "notes") ?? task.Notes,
        Priority = OptionalEnum(value, "priority", task.Priority),
        Status = OptionalEnum(value, "status", task.Status),
        TagsJson = HasProperty(value, "tags") ? JsonValue(value, "tags", "[]") : task.TagsJson,
        EstimatedMinutes = HasProperty(value, "estimatedMinutes") ? OptionalInt(value, "estimatedMinutes") : task.EstimatedMinutes,
        StartsAt = HasProperty(value, "startsAt") ? OptionalDate(value, "startsAt") : task.StartsAt,
        DueAt = HasProperty(value, "dueAt") ? OptionalDate(value, "dueAt") : task.DueAt,
        RecurrenceRule = HasProperty(value, "recurrenceRule") ? OptionalString(value, "recurrenceRule") : task.RecurrenceRule,
        ReminderAt = HasProperty(value, "reminderAt") ? OptionalDate(value, "reminderAt") : task.ReminderAt,
        SortOrder = OptionalInt(value, "sortOrder") ?? task.SortOrder,
        TimeZoneId = OptionalString(value, "timeZoneId") ?? task.TimeZoneId,
        UpdatedAt = now
    };

    /// <summary>
    /// Performs the new event step owned by this component.
    /// </summary>
    private static PlannerEvent NewEvent(Guid id, JsonElement value, DateTimeOffset now) => new(
        id, RequiredGuid(value, "calendarId"), RequiredString(value, "title"), OptionalString(value, "notes") ?? string.Empty,
        OptionalString(value, "location") ?? string.Empty, RequiredDate(value, "startsAt"), RequiredDate(value, "endsAt"),
        OptionalBool(value, "isAllDay"), OptionalString(value, "recurrenceRule"), OptionalDate(value, "reminderAt"), false, null, null,
        now, now, null, OptionalString(value, "timeZoneId") ?? "UTC");

    /// <summary>
    /// Performs the merge event step owned by this component.
    /// </summary>
    private static PlannerEvent MergeEvent(PlannerEvent item, JsonElement value, DateTimeOffset now) => item with
    {
        CalendarId = OptionalGuid(value, "calendarId") ?? item.CalendarId,
        Title = OptionalString(value, "title") ?? item.Title,
        Notes = OptionalString(value, "notes") ?? item.Notes,
        Location = OptionalString(value, "location") ?? item.Location,
        StartsAt = OptionalDate(value, "startsAt") ?? item.StartsAt,
        EndsAt = OptionalDate(value, "endsAt") ?? item.EndsAt,
        IsAllDay = HasProperty(value, "isAllDay") ? OptionalBool(value, "isAllDay") : item.IsAllDay,
        RecurrenceRule = HasProperty(value, "recurrenceRule") ? OptionalString(value, "recurrenceRule") : item.RecurrenceRule,
        ReminderAt = HasProperty(value, "reminderAt") ? OptionalDate(value, "reminderAt") : item.ReminderAt,
        TimeZoneId = OptionalString(value, "timeZoneId") ?? item.TimeZoneId,
        UpdatedAt = now
    };

    /// <summary>
    /// Validates task before it crosses the next trust or persistence boundary.
    /// </summary>
    private static void ValidateTask(PlannerTask task)
    {
        if (task.Id == Guid.Empty || task.CollectionId == Guid.Empty) throw new ArgumentException("Task and collection IDs are required.", nameof(task));
        if (string.IsNullOrWhiteSpace(task.Title)) throw new ArgumentException("Task title is required.", nameof(task));
        if (task.ParentTaskId == task.Id) throw new ArgumentException("A task cannot be its own parent.", nameof(task));
        if (task.EstimatedMinutes < 0) throw new ArgumentException("Estimated minutes cannot be negative.", nameof(task));
        if (task.StartsAt is not null && task.DueAt is not null && task.DueAt < task.StartsAt) throw new ArgumentException("Task due time cannot be before its start.", nameof(task));
        using var tags = JsonDocument.Parse(string.IsNullOrWhiteSpace(task.TagsJson) ? "[]" : task.TagsJson);
        if (tags.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException("Task tags must be a JSON array.", nameof(task));
        _ = ResolveTimeZone(task.TimeZoneId);
        PlannerRecurrence.Validate(task.RecurrenceRule, task.DueAt ?? task.StartsAt, task.TimeZoneId);
    }

    /// <summary>
    /// Validates event before it crosses the next trust or persistence boundary.
    /// </summary>
    private static void ValidateEvent(PlannerEvent plannerEvent)
    {
        if (plannerEvent.Id == Guid.Empty || plannerEvent.CalendarId == Guid.Empty) throw new ArgumentException("Event and calendar IDs are required.", nameof(plannerEvent));
        if (string.IsNullOrWhiteSpace(plannerEvent.Title)) throw new ArgumentException("Event title is required.", nameof(plannerEvent));
        if (plannerEvent.EndsAt <= plannerEvent.StartsAt) throw new ArgumentException("An event must end after it starts.", nameof(plannerEvent));
        _ = ResolveTimeZone(plannerEvent.TimeZoneId);
        PlannerRecurrence.Validate(plannerEvent.RecurrenceRule, plannerEvent.StartsAt, plannerEvent.TimeZoneId);
    }

    private static IEnumerable<PlannerEvent> ExpandRecurringEvent(PlannerEvent item, DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd, CancellationToken token)
    {
        // Look back far enough to include a multi-day occurrence that began
        // before the requested range, including offset changes at either end.
        var fromTicks = rangeStart.UtcTicks - (item.EndsAt - item.StartsAt).Ticks -
            (item.IsAllDay ? TimeSpan.FromDays(2).Ticks : 0);
        var from = new DateTimeOffset(Math.Max(0, fromTicks), TimeSpan.Zero);
        var returned = 0;
        foreach (var start in PlannerRecurrence.GetOccurrenceStarts(item.StartsAt, item.RecurrenceRule!, item.TimeZoneId,
                     from, rangeEnd.ToUniversalTime().AddTicks(-1), token, item.IsAllDay))
        {
            var occurrence = ProjectOccurrence(item, start);
            if (occurrence.EndsAt <= rangeStart) continue;
            if (++returned > 10_000)
                throw new InvalidOperationException("This series has more than 10,000 events in the selected range. Choose a shorter period.");
            yield return occurrence;
        }
    }

    private static PlannerEvent ProjectOccurrence(PlannerEvent series, DateTimeOffset start)
    {
        if (start == series.StartsAt) return series;
        DateTimeOffset end;
        if (series.IsAllDay)
        {
            // An all-day span counts source calendar dates, even on 23/25-hour days.
            var zone = ResolveTimeZone(series.TimeZoneId);
            var dates = Math.Max(1, (TimeZoneInfo.ConvertTime(series.EndsAt, zone).Date -
                TimeZoneInfo.ConvertTime(series.StartsAt, zone).Date).Days);
            var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime);
            end = PlannerDayTimeline.StartOfDay(firstDate.AddDays(dates), zone);
        }
        else end = start + (series.EndsAt - series.StartsAt);
        return series with { StartsAt = start, EndsAt = end, ReminderAt = series.ReminderAt + (start - series.StartsAt) };
    }

    /// <summary>
    /// Performs the resolve time zone step owned by this component.
    /// </summary>
    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(id) ? "UTC" : id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { throw new ArgumentException($"Unknown time zone '{id}'.", nameof(id), ex); }
    }

    /// <summary>
    /// Validates task hierarchy async before it crosses the next trust or persistence boundary.
    /// </summary>
    private static async Task ValidateTaskHierarchyAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerTask task, CancellationToken cancellationToken)
    {
        if (task.ParentTaskId is null) return;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE ancestors(id,parent_task_id,collection_id) AS (
                SELECT id,parent_task_id,collection_id FROM planner_tasks WHERE id=$parentId
                UNION ALL
                SELECT task.id,task.parent_task_id,task.collection_id FROM planner_tasks task JOIN ancestors ON task.id=ancestors.parent_task_id
            )
            SELECT id,parent_task_id,collection_id FROM ancestors;
            """;
        command.Parameters.AddWithValue("$parentId", task.ParentTaskId.Value.ToString());
        var found = false;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found = true;
            if (reader.String("collection_id") != task.CollectionId.ToString()) throw new InvalidOperationException("A subtask must be in the same collection as its parent.");
            if (reader.Guid("id") == task.Id) throw new InvalidOperationException("That parent would create a task cycle.");
        }
        if (!found) throw new InvalidOperationException("The selected parent task does not exist.");
    }

    /// <summary>
    /// Performs complete task asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task CompleteTaskAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerTask task, DateTimeOffset completedAt, CancellationToken cancellationToken, Guid? changeId = null)
    {
        // A reviewed proposal keeps its change identity even if the caller loses
        // the commit acknowledgement and supplies a different clock instant.
        // Bind the completion history row to that identity in the same transaction.
        if (changeId is Guid operationId)
        {
            if (operationId == Guid.Empty)
                throw new InvalidOperationException("A task completion change requires a stable identity.");
            await using var operation = connection.CreateCommand();
            operation.Transaction = transaction;
            operation.CommandText = "SELECT task_id FROM planner_task_completions WHERE id=$id;";
            operation.Parameters.AddWithValue("$id", operationId.ToString());
            var owner = await operation.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (owner is string taskId)
            {
                if (taskId != task.Id.ToString())
                    throw new InvalidOperationException("The completion change identity belongs to another task.");
                return;
            }
        }
        // A completed task is terminal until explicitly reopened. Repeated UI/agent
        // completion must not add another history row or change its completion time.
        if (task.Status == PlannerTaskStatus.Completed)
        {
            // A new reviewed change did not perform this completion. Do not
            // acknowledge it as committed without a receipt that survives reopen.
            if (changeId is not null)
                throw new InvalidOperationException("The task is already completed by another change.");
            return;
        }

        // A caller retrying the same captured completion instant must not advance a
        // recurring task a second time after losing the first acknowledgement.
        if (changeId is null)
        {
            await using var receipt = connection.CreateCommand();
            receipt.Transaction = transaction;
            receipt.CommandText = "SELECT EXISTS(SELECT 1 FROM planner_task_completions WHERE task_id=$taskId AND completed_at=$completedAt);";
            receipt.Parameters.AddWithValue("$taskId", task.Id.ToString());
            receipt.Parameters.AddWithValue("$completedAt", Timestamp(completedAt));
            if (Convert.ToInt32(await receipt.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0)
                return;
        }

        await using (var history = connection.CreateCommand())
        {
            history.Transaction = transaction;
            history.CommandText = "INSERT INTO planner_task_completions(id,task_id,completed_at,occurrence_due_at) VALUES($id,$taskId,$completedAt,$occurrenceDueAt);";
            history.Parameters.AddWithValue("$id", (changeId ?? Guid.NewGuid()).ToString());
            history.Parameters.AddWithValue("$taskId", task.Id.ToString());
            history.Parameters.AddWithValue("$completedAt", Timestamp(completedAt));
            history.Parameters.AddWithValue("$occurrenceDueAt", Db(task.DueAt));
            await history.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var occurrence = task.DueAt ?? task.StartsAt ?? completedAt;
        var (next, remainingRule) = PlannerRecurrence.AdvanceTask(occurrence, task.RecurrenceRule, task.TimeZoneId);
        PlannerTask updated;
        if (next is null) updated = task with { Status = PlannerTaskStatus.Completed, CompletedAt = completedAt, UpdatedAt = completedAt };
        else
        {
            var startDelta = task.StartsAt is not null ? occurrence - task.StartsAt.Value : (TimeSpan?)null;
            var reminderDelta = task.ReminderAt is not null ? occurrence - task.ReminderAt.Value : (TimeSpan?)null;
            updated = task with
            {
                Status = PlannerTaskStatus.Planned,
                StartsAt = startDelta is null ? null : next.Value - startDelta.Value,
                DueAt = task.DueAt is null ? null : next,
                RecurrenceRule = remainingRule,
                ReminderAt = reminderDelta is null ? null : next.Value - reminderDelta.Value,
                CompletedAt = null,
                UpdatedAt = completedAt
            };
        }
        await UpsertTaskAsync(connection, transaction, updated, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves task async for the current operation.
    /// </summary>
    private static async Task<PlannerTask?> GetTaskAsync(SqliteConnection connection, SqliteTransaction transaction, Guid id, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM planner_tasks WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadTask(reader) : null;
    }

    /// <summary>
    /// Retrieves event async for the current operation.
    /// </summary>
    private static async Task<PlannerEvent?> GetEventAsync(SqliteConnection connection, SqliteTransaction transaction, Guid id, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM planner_events WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadEvent(reader) : null;
    }

    /// <summary>
    /// Performs ensure calendar writable asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task EnsureCalendarWritableAsync(SqliteConnection connection, SqliteTransaction transaction, Guid calendarId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT permission FROM planner_calendars WHERE id=$id;";
        command.Parameters.AddWithValue("$id", calendarId.ToString());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null) throw new InvalidOperationException("The selected calendar no longer exists.");
        if ((CalendarPermission)Convert.ToInt32(value, CultureInfo.InvariantCulture) == CalendarPermission.Reader)
            throw new InvalidOperationException("The selected provider calendar is read-only.");
    }

    /// <summary>
    /// Performs upsert task asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task UpsertTaskAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerTask task, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO planner_tasks(id,collection_id,parent_task_id,title,notes,priority,status,tags_json,estimated_minutes,starts_at,due_at,recurrence_rule,reminder_at,completed_at,sort_order,time_zone_id,created_at,updated_at)
            VALUES($id,$collectionId,$parentTaskId,$title,$notes,$priority,$status,$tagsJson,$estimatedMinutes,$startsAt,$dueAt,$recurrenceRule,$reminderAt,$completedAt,$sortOrder,$timeZoneId,$createdAt,$updatedAt)
            ON CONFLICT(id) DO UPDATE SET collection_id=excluded.collection_id,parent_task_id=excluded.parent_task_id,title=excluded.title,notes=excluded.notes,
              priority=excluded.priority,status=excluded.status,tags_json=excluded.tags_json,estimated_minutes=excluded.estimated_minutes,starts_at=excluded.starts_at,
              due_at=excluded.due_at,recurrence_rule=excluded.recurrence_rule,reminder_at=excluded.reminder_at,completed_at=excluded.completed_at,
              sort_order=excluded.sort_order,time_zone_id=excluded.time_zone_id,updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", task.Id.ToString());
        command.Parameters.AddWithValue("$collectionId", task.CollectionId.ToString());
        command.Parameters.AddWithValue("$parentTaskId", Db(task.ParentTaskId?.ToString()));
        command.Parameters.AddWithValue("$title", task.Title.Trim());
        command.Parameters.AddWithValue("$notes", task.Notes);
        command.Parameters.AddWithValue("$priority", (int)task.Priority);
        command.Parameters.AddWithValue("$status", (int)task.Status);
        command.Parameters.AddWithValue("$tagsJson", string.IsNullOrWhiteSpace(task.TagsJson) ? "[]" : task.TagsJson);
        command.Parameters.AddWithValue("$estimatedMinutes", task.EstimatedMinutes is null ? DBNull.Value : task.EstimatedMinutes.Value);
        command.Parameters.AddWithValue("$startsAt", Db(task.StartsAt));
        command.Parameters.AddWithValue("$dueAt", Db(task.DueAt));
        command.Parameters.AddWithValue("$recurrenceRule", Db(task.RecurrenceRule));
        command.Parameters.AddWithValue("$reminderAt", Db(task.ReminderAt));
        command.Parameters.AddWithValue("$completedAt", Db(task.CompletedAt));
        command.Parameters.AddWithValue("$sortOrder", task.SortOrder);
        command.Parameters.AddWithValue("$timeZoneId", task.TimeZoneId);
        command.Parameters.AddWithValue("$createdAt", Timestamp(task.CreatedAt));
        command.Parameters.AddWithValue("$updatedAt", Timestamp(task.UpdatedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs upsert event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task UpsertEventAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerEvent item, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO planner_events(id,calendar_id,title,notes,location,starts_at,ends_at,is_all_day,recurrence_rule,reminder_at,is_read_only,provider_event_id,provider_etag,time_zone_id,created_at,updated_at,deleted_at)
            VALUES($id,$calendarId,$title,$notes,$location,$startsAt,$endsAt,$isAllDay,$recurrenceRule,$reminderAt,$isReadOnly,$providerEventId,$providerETag,$timeZoneId,$createdAt,$updatedAt,$deletedAt)
            ON CONFLICT(id) DO UPDATE SET calendar_id=excluded.calendar_id,title=excluded.title,notes=excluded.notes,location=excluded.location,
              starts_at=excluded.starts_at,ends_at=excluded.ends_at,is_all_day=excluded.is_all_day,recurrence_rule=excluded.recurrence_rule,
              reminder_at=excluded.reminder_at,is_read_only=excluded.is_read_only,provider_event_id=excluded.provider_event_id,provider_etag=excluded.provider_etag,
              time_zone_id=excluded.time_zone_id,updated_at=excluded.updated_at,deleted_at=excluded.deleted_at;
            """;
        command.Parameters.AddWithValue("$id", item.Id.ToString());
        command.Parameters.AddWithValue("$calendarId", item.CalendarId.ToString());
        command.Parameters.AddWithValue("$title", item.Title.Trim());
        command.Parameters.AddWithValue("$notes", item.Notes);
        command.Parameters.AddWithValue("$location", item.Location);
        command.Parameters.AddWithValue("$startsAt", Timestamp(item.StartsAt));
        command.Parameters.AddWithValue("$endsAt", Timestamp(item.EndsAt));
        command.Parameters.AddWithValue("$isAllDay", item.IsAllDay ? 1 : 0);
        command.Parameters.AddWithValue("$recurrenceRule", Db(item.RecurrenceRule));
        command.Parameters.AddWithValue("$reminderAt", Db(item.ReminderAt));
        command.Parameters.AddWithValue("$isReadOnly", item.IsReadOnly ? 1 : 0);
        command.Parameters.AddWithValue("$providerEventId", Db(item.ProviderEventId));
        command.Parameters.AddWithValue("$providerETag", Db(item.ProviderETag));
        command.Parameters.AddWithValue("$timeZoneId", item.TimeZoneId);
        command.Parameters.AddWithValue("$createdAt", Timestamp(item.CreatedAt));
        command.Parameters.AddWithValue("$updatedAt", Timestamp(item.UpdatedAt));
        command.Parameters.AddWithValue("$deletedAt", Db(item.DeletedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs soft delete event asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task SoftDeleteEventAsync(SqliteConnection connection, SqliteTransaction transaction, Guid id, DateTimeOffset deletedAt, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, "UPDATE planner_events SET deleted_at=$deletedAt,updated_at=$deletedAt WHERE id=$id;",
            cancellationToken, ("$deletedAt", Timestamp(deletedAt)), ("$id", id.ToString())).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs queue outbox if remote asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task QueueOutboxIfRemoteAsync(SqliteConnection connection, SqliteTransaction transaction, PlannerEvent item, string operation, CancellationToken cancellationToken)
    {
        Guid? accountId;
        await using (var calendar = connection.CreateCommand())
        {
            calendar.Transaction = transaction;
            calendar.CommandText = "SELECT account_id FROM planner_calendars WHERE id=$id AND provider<>$local;";
            calendar.Parameters.AddWithValue("$id", item.CalendarId.ToString());
            calendar.Parameters.AddWithValue("$local", (int)CalendarProviderKind.Local);
            var value = await calendar.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            accountId = value is string text && Guid.TryParse(text, out var parsed) ? parsed : null;
        }
        if (accountId is null) return;

        Guid? existingId = null;
        string? existingOperation = null;
        await using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT id,operation FROM calendar_outbox WHERE account_id=$accountId AND event_id=$eventId ORDER BY created_at LIMIT 1;";
            existing.Parameters.AddWithValue("$accountId", accountId.Value.ToString());
            existing.Parameters.AddWithValue("$eventId", item.Id.ToString());
            await using var reader = await existing.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existingId = reader.Guid("id");
                existingOperation = reader.String("operation");
            }
        }

        if (existingId is not null && existingOperation == "create" && operation == "delete")
        {
            await ExecuteAsync(connection, transaction, "DELETE FROM calendar_outbox WHERE id=$id;", cancellationToken, ("$id", existingId.Value.ToString())).ConfigureAwait(false);
            return;
        }

        var effectiveOperation = existingOperation == "create" ? "create" : operation;
        var payload = JsonSerializer.Serialize(item);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (existingId is null)
        {
            command.CommandText = """
                INSERT INTO calendar_outbox(id,account_id,event_id,operation,payload_json,attempt_count,next_attempt_at,last_error,created_at)
                VALUES($id,$accountId,$eventId,$operation,$payload,0,$now,NULL,$now);
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
            command.Parameters.AddWithValue("$accountId", accountId.Value.ToString());
            command.Parameters.AddWithValue("$eventId", item.Id.ToString());
        }
        else
        {
            command.CommandText = "UPDATE calendar_outbox SET operation=$operation,payload_json=$payload,attempt_count=0,next_attempt_at=$now,last_error=NULL WHERE id=$id;";
            command.Parameters.AddWithValue("$id", existingId.Value.ToString());
        }
        command.Parameters.AddWithValue("$operation", effectiveOperation);
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs insert default collection asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task InsertDefaultCollectionAsync(SqliteConnection connection, SqliteTransaction transaction, Guid id, string name, int sortOrder, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction,
            "INSERT OR IGNORE INTO planner_collections(id,name,sort_order,is_archived,created_at,updated_at) VALUES($id,$name,$sortOrder,0,$now,$now);",
            cancellationToken, ("$id", id.ToString()), ("$name", name), ("$sortOrder", sortOrder), ("$now", Timestamp(now))).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs execute async while preserving the surrounding cancellation and error-handling contract.
    /// </summary>
    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] values)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var pair in values) command.Parameters.AddWithValue(pair.Name, pair.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs the read collection step owned by this component.
    /// </summary>
    private static PlannerCollection ReadCollection(SqliteDataReader reader) => new(reader.Guid("id"), reader.String("name"), reader.Int32("sort_order"), reader.Boolean("is_archived"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at"));
    /// <summary>
    /// Performs the read task step owned by this component.
    /// </summary>
    private static PlannerTask ReadTask(SqliteDataReader reader) => new(reader.Guid("id"), reader.Guid("collection_id"), reader.NullableGuid("parent_task_id"), reader.String("title"), reader.String("notes"),
        (PlannerPriority)reader.Int32("priority"), (PlannerTaskStatus)reader.Int32("status"), reader.String("tags_json"), NullableInt32(reader, "estimated_minutes"),
        reader.NullableDateTimeOffset("starts_at"), reader.NullableDateTimeOffset("due_at"), reader.NullableString("recurrence_rule"), reader.NullableDateTimeOffset("reminder_at"),
        reader.NullableDateTimeOffset("completed_at"), reader.Int32("sort_order"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at"), reader.String("time_zone_id"));
    /// <summary>
    /// Performs the read calendar step owned by this component.
    /// </summary>
    private static PlannerCalendar ReadCalendar(SqliteDataReader reader) => new(reader.Guid("id"), reader.NullableGuid("account_id"), (CalendarProviderKind)reader.Int32("provider"), reader.String("provider_calendar_id"), reader.String("name"), reader.String("color"), (CalendarPermission)reader.Int32("permission"), reader.Boolean("is_visible"), reader.DateTimeOffset("updated_at"));
    /// <summary>
    /// Performs the read event step owned by this component.
    /// </summary>
    private static PlannerEvent ReadEvent(SqliteDataReader reader) => new(reader.Guid("id"), reader.Guid("calendar_id"), reader.String("title"), reader.String("notes"), reader.String("location"), reader.DateTimeOffset("starts_at"), reader.DateTimeOffset("ends_at"), reader.Boolean("is_all_day"), reader.NullableString("recurrence_rule"), reader.NullableDateTimeOffset("reminder_at"), reader.Boolean("is_read_only"), reader.NullableString("provider_event_id"), reader.NullableString("provider_etag"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at"), reader.NullableDateTimeOffset("deleted_at"), reader.String("time_zone_id"));
    /// <summary>
    /// Performs the read account step owned by this component.
    /// </summary>
    private static CalendarAccount ReadAccount(SqliteDataReader reader) => new(reader.Guid("id"), (CalendarProviderKind)reader.Int32("provider"), reader.String("display_name"), reader.String("account_identifier"), (CalendarSyncStatus)reader.Int32("status"), reader.NullableString("status_message"), reader.NullableDateTimeOffset("last_synced_at"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at"));
    /// <summary>
    /// Performs the read conflict step owned by this component.
    /// </summary>
    private static CalendarConflict ReadConflict(SqliteDataReader reader)
    {
        var ordinal = reader.GetOrdinal("resolution");
        var resolution = reader.IsDBNull(ordinal) ? (CalendarConflictResolution?)null : (CalendarConflictResolution)reader.GetInt32(ordinal);
        return new(reader.Guid("id"), reader.Guid("event_id"), reader.Guid("account_id"), reader.String("haven_snapshot_json"), reader.String("provider_snapshot_json"), reader.DateTimeOffset("detected_at"), reader.NullableDateTimeOffset("resolved_at"), resolution);
    }

    /// <summary>
    /// Performs the nullable int32 step owned by this component.
    /// </summary>
    private static int? NullableInt32(SqliteDataReader reader, string name) { var ordinal = reader.GetOrdinal(name); return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal); }
    /// <summary>
    /// Reports whether a JSON document is syntactically valid.
    /// </summary>
    private static bool IsValidJson(string json)
    {
        try { using var document = JsonDocument.Parse(json); return true; }
        catch (JsonException) { return false; }
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Performs the timestamp step owned by this component.
    /// </summary>
    private static string Timestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    /// <summary>
    /// Performs the db step owned by this component.
    /// </summary>
    private static object Db(string? value) => (object?)value ?? DBNull.Value;
    /// <summary>
    /// Performs the db step owned by this component.
    /// </summary>
    private static object Db(DateTimeOffset? value) => value is null ? DBNull.Value : Timestamp(value.Value);
    /// <summary>
    /// Performs the escape like step owned by this component.
    /// </summary>
    private static string EscapeLike(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
    /// <summary>
    /// Performs the required id step owned by this component.
    /// </summary>
    private static Guid RequiredId(PlannerProposedChange change) => change.EntityId ?? throw new InvalidOperationException($"{change.Kind} requires an entity ID.");
    /// <summary>
    /// Reports whether property applies to the current state.
    /// </summary>
    private static bool HasProperty(JsonElement value, string name) => value.TryGetProperty(name, out _);
    /// <summary>
    /// Performs the required string step owned by this component.
    /// </summary>
    private static string RequiredString(JsonElement value, string name) => OptionalString(value, name) ?? throw new InvalidOperationException($"{name} is required.");
    /// <summary>
    /// Performs the optional string step owned by this component.
    /// </summary>
    private static string? OptionalString(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetString() : null;
    /// <summary>
    /// Performs the required guid step owned by this component.
    /// </summary>
    private static Guid RequiredGuid(JsonElement value, string name) => OptionalGuid(value, name) ?? throw new InvalidOperationException($"{name} is required.");
    /// <summary>
    /// Performs the optional guid step owned by this component.
    /// </summary>
    private static Guid? OptionalGuid(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? Guid.Parse(item.GetString()!) : null;
    /// <summary>
    /// Performs the optional int step owned by this component.
    /// </summary>
    private static int? OptionalInt(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetInt32() : null;
    /// <summary>
    /// Performs the optional bool step owned by this component.
    /// </summary>
    private static bool OptionalBool(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.True;
    /// <summary>
    /// Performs the required date step owned by this component.
    /// </summary>
    private static DateTimeOffset RequiredDate(JsonElement value, string name) => OptionalDate(value, name) ?? throw new InvalidOperationException($"{name} is required.");
    /// <summary>
    /// Performs the optional date step owned by this component.
    /// </summary>
    private static DateTimeOffset? OptionalDate(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? DateTimeOffset.Parse(item.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null;
    private static T OptionalEnum<T>(JsonElement value, string name, T fallback) where T : struct, Enum => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? Enum.Parse<T>(item.GetString()!, true) : fallback;
    /// <summary>
    /// Performs the json value step owned by this component.
    /// </summary>
    private static string JsonValue(JsonElement value, string name, string fallback) => value.TryGetProperty(name, out var item) ? item.GetRawText() : fallback;
}
