/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/AutomationRepository.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns AutomationRepository. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using Haven.Application;
using Haven.Application.Automations;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents automation repository and keeps its related state and behavior together.
/// </summary>
public sealed class AutomationRepository(ISqliteConnectionFactory factory) : IAutomationRepository, IAutomationRunContinuationStore,
    IAutomationDueRunOwner, IAutomationRunSettlementReader, IAutomationObservedRunSettlementOwner
{
    /// <summary>Exact maintained factory observation only; no READ, WRITE or scheduler authority.</summary>
    public bool HasOriginalSqliteFactory(ISqliteConnectionFactory sameActual) => ReferenceEquals(factory, sameActual);

    /// <summary>
    /// Retrieves all async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<AutomationDefinition>> GetAllAsync(CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM automations ORDER BY updated_at DESC;";
        return await ReadAutomationsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Retrieves due async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<AutomationDefinition>> GetDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM automations
            WHERE is_enabled=1 AND next_run_at IS NOT NULL AND next_run_at <= $now
              AND (lease_until IS NULL OR lease_until < $now)
            ORDER BY next_run_at;
            """;
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        return await ReadAutomationsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs upsert asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task UpsertAsync(AutomationDefinition automation, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO automations(id,name,mode,instruction,schedule_kind,schedule_json,next_run_at,container_id,is_enabled,created_at,updated_at)
            VALUES($id,$name,$mode,$instruction,$scheduleKind,$scheduleJson,$nextRunAt,$containerId,$isEnabled,$createdAt,$updatedAt)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,mode=excluded.mode,instruction=excluded.instruction,
              schedule_kind=excluded.schedule_kind,schedule_json=excluded.schedule_json,next_run_at=excluded.next_run_at,
              container_id=excluded.container_id,is_enabled=excluded.is_enabled,updated_at=excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", automation.Id.ToString());
        command.Parameters.AddWithValue("$name", automation.Name);
        command.Parameters.AddWithValue("$mode", (int)automation.Mode);
        command.Parameters.AddWithValue("$instruction", automation.Instruction);
        command.Parameters.AddWithValue("$scheduleKind", (int)automation.ScheduleKind);
        command.Parameters.AddWithValue("$scheduleJson", automation.ScheduleJson);
        command.Parameters.AddWithValue("$nextRunAt", (object?)automation.NextRunAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$containerId", (object?)automation.ContainerId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$isEnabled", automation.IsEnabled ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", automation.CreatedAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$updatedAt", automation.UpdatedAt.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }


    /// <summary>
    /// Performs delete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM automations WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Attempts to acquire lease async and reports the result without using failure for normal control flow.
    /// </summary>
    public async Task<bool> TryAcquireLeaseAsync(Guid automationId, string leaseToken, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE automations SET lease_token=$leaseToken, lease_until=$leaseUntil
            WHERE id=$id AND (lease_until IS NULL OR lease_until < $now);
            """;
        command.Parameters.AddWithValue("$leaseToken", leaseToken);
        command.Parameters.AddWithValue("$leaseUntil", leaseUntil.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$id", automationId.ToString());
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    // This is the maintained legacy table's complete stored execution fingerprint. It has
    // no canonical definition-revision column, so timestamps alone are not trusted as a revision.
    private const string DueFingerprint = """
        is_enabled=1 AND next_run_at IS $observedNext AND updated_at=$observedUpdated
        AND created_at=$observedCreated AND name=$observedName AND mode=$observedMode
        AND instruction=$observedInstruction AND schedule_kind=$observedKind
        AND schedule_json=$observedSchedule AND container_id IS $observedContainer
        """;

    private static void BindDueFingerprint(Microsoft.Data.Sqlite.SqliteCommand command, AutomationDefinition observed)
    {
        command.Parameters.AddWithValue("$observedNext", (object?)observed.NextRunAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$observedUpdated", observed.UpdatedAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$observedCreated", observed.CreatedAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$observedName", observed.Name);
        command.Parameters.AddWithValue("$observedMode", (int)observed.Mode);
        command.Parameters.AddWithValue("$observedInstruction", observed.Instruction);
        command.Parameters.AddWithValue("$observedKind", (int)observed.ScheduleKind);
        command.Parameters.AddWithValue("$observedSchedule", observed.ScheduleJson);
        command.Parameters.AddWithValue("$observedContainer", (object?)observed.ContainerId?.ToString() ?? DBNull.Value);
    }

    public async Task<bool> TryAcquireDueLeaseAsync(AutomationDefinition observed, DateTimeOffset dueAt, DateTimeOffset claimingAt, string leaseToken,
        DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observed);
        if (!observed.IsEnabled || observed.NextRunAt is not { } scheduled || scheduled > dueAt ||
            scheduled > claimingAt || leaseUntil <= claimingAt)
            return false;
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE automations SET lease_token=$leaseToken, lease_until=$leaseUntil
            WHERE id=$id AND (lease_until IS NULL OR lease_until < $claimingAt)
              AND next_run_at <= $dueAt AND next_run_at <= $claimingAt AND {DueFingerprint};
            """;
        BindDueFingerprint(command, observed);
        command.Parameters.AddWithValue("$leaseToken", leaseToken);
        command.Parameters.AddWithValue("$leaseUntil", leaseUntil.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$id", observed.Id.ToString());
        command.Parameters.AddWithValue("$dueAt", dueAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$claimingAt", claimingAt.ToUniversalTime().ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public Task CompleteDueRunAsync(AutomationDefinition observed, AutomationRun run, DateTimeOffset? nextRunAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observed);
        if (observed.Id != run.AutomationId || observed.NextRunAt != run.ScheduledFor || string.IsNullOrEmpty(run.LeaseToken))
            throw new InvalidOperationException("The result does not belong to the leased scheduled occurrence.");
        return CompleteRunCoreAsync(run, nextRunAt, observed, cancellationToken);
    }

    public Task CompleteRunAsync(AutomationRun run, DateTimeOffset? nextRunAt, CancellationToken cancellationToken)
        => CompleteRunCoreAsync(run, nextRunAt, null, cancellationToken);

    public Task CompleteObservedRunAsync(AutomationDefinition observed, AutomationRun run, DateTimeOffset? nextRunAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observed);
        ArgumentNullException.ThrowIfNull(run);
        if (observed.Id != run.AutomationId || string.IsNullOrWhiteSpace(run.LeaseToken))
            throw new InvalidOperationException("The result does not belong to the captured definition and execution lease.");
        // Manual ScheduledFor is the request time, not the stored next occurrence.
        // Retain the real observed definition for the same preservation guard.
        return CompleteRunCoreAsync(run, nextRunAt, observed, cancellationToken);
    }

    private async Task CompleteRunCoreAsync(AutomationRun run, DateTimeOffset? nextRunAt, AutomationDefinition? observed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var alreadyStored = false;
        await using (var receipt = connection.CreateCommand())
        {
            receipt.Transaction = transaction;
            receipt.CommandText = """
                SELECT * FROM automation_runs WHERE id=$id
                  OR ($leaseToken IS NOT NULL AND $leaseToken<>'' AND automation_id=$automationId AND lease_token=$leaseToken);
                """;
            receipt.Parameters.AddWithValue("$id", run.Id.ToString());
            receipt.Parameters.AddWithValue("$automationId", run.AutomationId.ToString());
            receipt.Parameters.AddWithValue("$leaseToken", (object?)run.LeaseToken ?? DBNull.Value);
            await using var reader = await receipt.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (ReadRun(reader) != run)
                    throw new InvalidOperationException("This Run identity or execution lease already has different persisted evidence.");
                alreadyStored = true;
            }
        }
        if (!alreadyStored)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO automation_runs(id,automation_id,status,scheduled_for,started_at,completed_at,result,error,lease_token,
                    revision,definition_revision,pinned_graph_json,admission_snapshot_json,continuation_descriptor_json,details_json)
                VALUES($id,$automationId,$status,$scheduledFor,$startedAt,$completedAt,$result,$error,$leaseToken,
                    $revision,$definitionRevision,$pinnedGraph,$admissionSnapshot,$continuation,$details);
                """;
            insert.Parameters.AddWithValue("$id", run.Id.ToString());
            insert.Parameters.AddWithValue("$automationId", run.AutomationId.ToString());
            insert.Parameters.AddWithValue("$status", (int)run.Status);
            insert.Parameters.AddWithValue("$scheduledFor", run.ScheduledFor.ToUniversalTime().ToString("O"));
            insert.Parameters.AddWithValue("$startedAt", (object?)run.StartedAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
            insert.Parameters.AddWithValue("$completedAt", (object?)run.CompletedAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
            insert.Parameters.AddWithValue("$result", (object?)run.Result ?? DBNull.Value);
            insert.Parameters.AddWithValue("$error", (object?)run.Error ?? DBNull.Value);
            insert.Parameters.AddWithValue("$leaseToken", (object?)run.LeaseToken ?? DBNull.Value);
            AddCanonicalRunParameters(insert, run);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (var update = connection.CreateCommand())
        {
            // A matching history row can also come from the continuation store.
            // Finish its original lease if still held; otherwise this WHERE guard
            // leaves a newer lease and any newer schedule completely untouched.
            update.Transaction = transaction;
            if (observed is null)
                update.CommandText = "UPDATE automations SET next_run_at=$nextRunAt, lease_token=NULL, lease_until=NULL, updated_at=$updatedAt WHERE id=$id AND lease_token=$leaseToken;";
            else
            {
                // Record the actual old Run, but release only its lease and never overwrite a
                // schedule edited or disabled while that already-admitted work was running.
                update.CommandText = $"""
                    UPDATE automations SET
                      next_run_at=CASE WHEN $observedEnabled=1 AND {DueFingerprint} THEN $nextRunAt ELSE next_run_at END,
                      updated_at=CASE WHEN $observedEnabled=1 AND {DueFingerprint} THEN $updatedAt ELSE updated_at END,
                      lease_token=NULL, lease_until=NULL
                    WHERE id=$id AND lease_token=$leaseToken;
                    """;
                BindDueFingerprint(update, observed);
                update.Parameters.AddWithValue("$observedEnabled", observed.IsEnabled ? 1 : 0);
            }
            update.Parameters.AddWithValue("$nextRunAt", (object?)nextRunAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
            update.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            update.Parameters.AddWithValue("$id", run.AutomationId.ToString());
            update.Parameters.AddWithValue("$leaseToken", (object?)run.LeaseToken ?? DBNull.Value);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationRunSettlementObservation?> ReadRunSettlementAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run.*, definition.lease_token AS settlement_current_lease,
              EXISTS(SELECT 1 FROM automation_runs AS other
                WHERE run.lease_token IS NOT NULL AND run.lease_token<>''
                  AND other.automation_id=run.automation_id AND other.lease_token=run.lease_token
                  AND other.id<>run.id) AS settlement_conflicting_lease
            FROM automation_runs AS run LEFT JOIN automations AS definition ON definition.id=run.automation_id
            WHERE run.id=$id;
            """;
        command.Parameters.AddWithValue("$id", runId.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        if (reader.GetInt64(reader.GetOrdinal("settlement_conflicting_lease")) != 0)
            throw new InvalidOperationException("This execution lease has conflicting persisted Run identities.");
        var run = ReadRun(reader);
        var leaseHeld = !string.IsNullOrEmpty(run.LeaseToken) && reader.NullableString("settlement_current_lease") == run.LeaseToken;
        return new AutomationRunSettlementObservation(run, leaseHeld);
    }

    /// <summary>
    /// Retrieves runs async for the current operation.
    /// </summary>
    public async Task<IReadOnlyList<AutomationRun>> GetRunsAsync(Guid automationId, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM automation_runs WHERE automation_id=$automationId ORDER BY scheduled_for DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$automationId", automationId.ToString());
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<AutomationRun>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(ReadRun(reader));
        }
        return result;
    }

    /// <summary>Reads Runs that are durably waiting to be resumed: a Wait/Delay or approval
    /// continuation whose due time has arrived. The caller resumes from the persisted continuation
    /// instead of restarting the graph, so already-committed node side effects are not repeated.</summary>
    public async Task<IReadOnlyList<AutomationRun>> GetResumableRunsAsync(DateTimeOffset now, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT * FROM automation_runs
            WHERE status IN ({(int)AutomationRunStatus.Waiting},{(int)AutomationRunStatus.ApprovalRequired},{(int)AutomationRunStatus.RetryPending})
              AND scheduled_for <= $now
            ORDER BY scheduled_for LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<AutomationRun>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadRun(reader));
        return result;
    }

    /// <summary>Persists a Run that has released its execution resource while it waits. This touches
    /// only the Run row: it never advances the definition's schedule or clears its lease, because the
    /// definition is still occupied by the suspended Run.</summary>
    public async Task SuspendRunAsync(AutomationRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO automation_runs(id,automation_id,status,scheduled_for,started_at,completed_at,result,error,lease_token,
                revision,definition_revision,pinned_graph_json,admission_snapshot_json,continuation_descriptor_json,details_json)
            VALUES($id,$automationId,$status,$scheduledFor,$startedAt,$completedAt,$result,$error,$leaseToken,
                $revision,$definitionRevision,$pinnedGraph,$admissionSnapshot,$continuation,$details)
            ON CONFLICT(id) DO UPDATE SET
                status=excluded.status, scheduled_for=excluded.scheduled_for, started_at=excluded.started_at,
                completed_at=excluded.completed_at, result=excluded.result, error=excluded.error,
                lease_token=excluded.lease_token, revision=excluded.revision,
                definition_revision=excluded.definition_revision, pinned_graph_json=excluded.pinned_graph_json,
                admission_snapshot_json=excluded.admission_snapshot_json,
                continuation_descriptor_json=excluded.continuation_descriptor_json,
                details_json=excluded.details_json;
            """;
        command.Parameters.AddWithValue("$id", run.Id.ToString());
        command.Parameters.AddWithValue("$automationId", run.AutomationId.ToString());
        command.Parameters.AddWithValue("$status", (int)run.Status);
        command.Parameters.AddWithValue("$scheduledFor", run.ScheduledFor.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$startedAt", (object?)run.StartedAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$completedAt", (object?)run.CompletedAt?.ToUniversalTime().ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$result", (object?)run.Result ?? DBNull.Value);
        command.Parameters.AddWithValue("$error", (object?)run.Error ?? DBNull.Value);
        command.Parameters.AddWithValue("$leaseToken", (object?)run.LeaseToken ?? DBNull.Value);
        AddCanonicalRunParameters(command, run);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the canonical run state that a restarted process needs in order to resume
    /// without replaying committed work or re-pointing a historical Run at a newer definition.</summary>
    private static void AddCanonicalRunParameters(Microsoft.Data.Sqlite.SqliteCommand command, AutomationRun run)
    {
        command.Parameters.AddWithValue("$revision", run.Revision);
        command.Parameters.AddWithValue("$definitionRevision", (object?)run.DefinitionRevision ?? DBNull.Value);
        command.Parameters.AddWithValue("$pinnedGraph", run.PinnedGraph is { } binding
            ? System.Text.Json.JsonSerializer.Serialize(binding) : (object)DBNull.Value);
        command.Parameters.AddWithValue("$admissionSnapshot", (object?)run.AdmissionSnapshotJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$continuation", (object?)run.ContinuationDescriptorJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$details", run.Details is { } details
            ? System.Text.Json.JsonSerializer.Serialize(details) : (object)DBNull.Value);
    }

    private static AutomationRun ReadRun(Microsoft.Data.Sqlite.SqliteDataReader reader)
    {
        var ordinal = reader.GetOrdinal("pinned_graph_json");
        var pinned = reader.IsDBNull(ordinal) ? null : System.Text.Json.JsonSerializer.Deserialize<AutomationGraphBinding>(reader.GetString(ordinal));
        ordinal = reader.GetOrdinal("definition_revision");
        var definitionRevision = reader.IsDBNull(ordinal) ? (long?)null : reader.GetInt64(ordinal);
        ordinal = reader.GetOrdinal("details_json");
        var detailsJson = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        ordinal = reader.GetOrdinal("continuation_descriptor_json");
        var continuation = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        ordinal = reader.GetOrdinal("admission_snapshot_json");
        var admission = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        return new AutomationRun(reader.Guid("id"), reader.Guid("automation_id"),
            (AutomationRunStatus)reader.Int32("status"), reader.DateTimeOffset("scheduled_for"),
            reader.NullableDateTimeOffset("started_at"), reader.NullableDateTimeOffset("completed_at"),
            reader.NullableString("result"), reader.NullableString("error"), reader.NullableString("lease_token"))
        {
            Revision = reader.GetInt64(reader.GetOrdinal("revision")),
            DefinitionRevision = definitionRevision,
            PinnedGraph = pinned,
            AdmissionSnapshotJson = admission,
            ContinuationDescriptorJson = continuation,
            Details = detailsJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<AutomationRunDetails>(detailsJson)
        };
    }

    /// <summary>
    /// Performs read automations asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private static async Task<IReadOnlyList<AutomationDefinition>> ReadAutomationsAsync(Microsoft.Data.Sqlite.SqliteCommand command, CancellationToken cancellationToken)
    {
        var result = new List<AutomationDefinition>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new AutomationDefinition(reader.Guid("id"), reader.String("name"), (HavenMode)reader.Int32("mode"), reader.String("instruction"),
                (AutomationScheduleKind)reader.Int32("schedule_kind"), reader.String("schedule_json"), reader.NullableDateTimeOffset("next_run_at"),
                reader.NullableGuid("container_id"), reader.Boolean("is_enabled"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at")));
        }
        return result;
    }
}
