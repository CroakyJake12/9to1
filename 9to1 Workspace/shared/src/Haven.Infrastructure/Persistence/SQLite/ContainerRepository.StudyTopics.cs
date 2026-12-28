using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ContainerRepository : IStudyTopicRepository, IStudyConfidenceRepository
{
    private const string SubjectConfidenceKey = "study.subject.confidence.";

    public async Task<IReadOnlyDictionary<Guid, int>> SubjectRatingsAsync(CancellationToken token)
    {
        var ratings = new Dictionary<Guid, int>();
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT c.id,s.value FROM containers c JOIN settings s ON s.key=$prefix || c.id
            WHERE c.mode=$mode AND c.is_archived=0;
            """;
        query.Parameters.AddWithValue("$mode", (int)HavenMode.Study);
        query.Parameters.AddWithValue("$prefix", SubjectConfidenceKey);
        await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
            if (Guid.TryParse(reader.GetString(0), out var id) && int.TryParse(reader.GetString(1), out var value)
                && value is >= 0 and <= 5) ratings[id] = value;
        return ratings;
    }

    public async Task<bool> SetSubjectConfidenceAsync(ContainerDefinition subject, int before, int rating,
        DateTimeOffset now, CancellationToken token)
    {
        if (before is < 0 or > 5 || rating is < 0 or > 5 || subject.Mode != HavenMode.Study || subject.IsArchived) return false;
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings(key,value,updated_at)
            SELECT $key,$value,$now FROM containers WHERE id=$id AND name=$name AND mode=$mode AND is_archived=0
              AND coalesce((SELECT value FROM settings WHERE key=$key),'0')=$before
            ON CONFLICT(key) DO UPDATE SET value=excluded.value,updated_at=excluded.updated_at WHERE settings.value=$before;
            """;
        cmd.Parameters.AddWithValue("$key", SubjectConfidenceKey + subject.Id);
        cmd.Parameters.AddWithValue("$id", subject.Id.ToString());
        cmd.Parameters.AddWithValue("$name", subject.Name);
        cmd.Parameters.AddWithValue("$mode", (int)HavenMode.Study);
        cmd.Parameters.AddWithValue("$value", rating.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$before", before.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
    }

    public async Task<bool> SetConfidenceAsync(Lesson reviewed, int rating, DateTimeOffset now, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        if (rating is < 0 or > 5)
            throw new ArgumentException("Choose a supported confidence level.", nameof(rating));
        await using var connection = await factory.OpenAsync(token).ConfigureAwait(false);
        await using var update = connection.CreateCommand();
        // A changed topic or a concurrent revision must never be overwritten.
        // Only the learner's own rating and its timestamp belong to this action.
        update.CommandText = """
            UPDATE lessons SET structure_json=json_set(structure_json,
                '$.havenStudy.confidenceStars',$rating,'$.havenStudy.confidenceChangedAt',$now), updated_at=$now
            WHERE id=$topic AND subject_id=$subject AND name=$name AND topic_group=$section
              AND structure_json=$structure AND json_valid(structure_json)
              AND json_type(structure_json)='object'
              AND coalesce(json_type(structure_json,'$.havenStudy'),'object')='object'
              AND EXISTS (SELECT 1 FROM containers
                  WHERE containers.id=lessons.subject_id AND mode=$mode AND is_archived=0);
            """;
        update.Parameters.AddWithValue("$topic", reviewed.Id.ToString());
        update.Parameters.AddWithValue("$subject", reviewed.SubjectId.ToString());
        update.Parameters.AddWithValue("$name", reviewed.Name);
        update.Parameters.AddWithValue("$section", reviewed.TopicGroup);
        update.Parameters.AddWithValue("$structure", reviewed.StructureJson);
        update.Parameters.AddWithValue("$mode", (int)HavenMode.Study);
        update.Parameters.AddWithValue("$rating", rating);
        update.Parameters.AddWithValue("$now", now.ToString("O"));
        return await update.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
    }

    public Task<Lesson?> CreateTopicAsync(Guid subjectId, Guid topicId, string name,
        string section, DateTimeOffset createdAt, CancellationToken cancellationToken) =>
        CreateTopicCoreAsync(subjectId, topicId, name, section, createdAt, null, cancellationToken);

    public Task<Lesson?> CreateTopicAsync(ContainerDefinition reviewedSubject, Guid topicId, string name,
        string section, DateTimeOffset createdAt, CancellationToken cancellationToken) =>
        CreateTopicCoreAsync(reviewedSubject.Id, topicId, name, section, createdAt, reviewedSubject, cancellationToken);

    private async Task<Lesson?> CreateTopicCoreAsync(Guid subjectId, Guid topicId, string name,
        string section, DateTimeOffset createdAt, ContainerDefinition? reviewedSubject, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        name = NormalizeStudyTopicName(name);
        ArgumentNullException.ThrowIfNull(section);
        section = section.Trim();
        if (section.Length > 200) throw new ArgumentException("A topic section cannot exceed 200 characters.", nameof(section));
        if (subjectId == Guid.Empty || topicId == Guid.Empty) return null;

        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (reviewedSubject is not null && !await ReviewMappingMatchesAsync(connection, transaction, reviewedSubject,
            topicId, name, section, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        var existing = await ReadStudyTopicAsync(connection, transaction, subjectId, topicId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            // A lost acknowledgement can be retried, but a later edit or evidence write
            // must never be mistaken for an instruction to replace the current record.
            if (existing.Name != name || existing.TopicGroup != section || existing.CreatedAt != createdAt ||
                existing.UpdatedAt != createdAt || existing.StructureJson != "{}")
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existing;
        }

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            // Global ID absence is checked in the same statement as the insert. An ID
            // already moved to another subject cannot be recreated or reparented here.
            insert.CommandText = """
                INSERT INTO lessons(id,subject_id,topic_group,name,structure_json,sort_order,created_at,updated_at)
                SELECT $topicId,$subjectId,$section,$name,'{}',
                       COALESCE((SELECT MAX(sort_order) FROM lessons WHERE subject_id=$subjectId),-1)+1,
                       $createdAt,$createdAt
                FROM containers
                WHERE id=$subjectId AND mode=$studyMode AND is_archived=0
                  AND NOT EXISTS (SELECT 1 FROM lessons WHERE id=$topicId)
                  AND COALESCE((SELECT MAX(sort_order) FROM lessons WHERE subject_id=$subjectId),-1)<2147483647;
                """;
            insert.Parameters.AddWithValue("$topicId", topicId.ToString());
            insert.Parameters.AddWithValue("$subjectId", subjectId.ToString());
            insert.Parameters.AddWithValue("$name", name);
            insert.Parameters.AddWithValue("$section", section);
            insert.Parameters.AddWithValue("$createdAt", createdAt.ToString("O"));
            insert.Parameters.AddWithValue("$studyMode", (int)HavenMode.Study);
            if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
        }
        var saved = await ReadStudyTopicAsync(connection, transaction, subjectId, topicId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The created topic could not be read in its owning transaction.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }

    public async Task<Lesson?> RenameTopicAsync(Guid subjectId, Guid topicId, string expectedName,
        string newName, DateTimeOffset updatedAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(expectedName);
        var name = NormalizeStudyTopicName(newName);
        if (subjectId == Guid.Empty || topicId == Guid.Empty) return null;

        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            // The compare and mutation are one statement. A completed evidence, move or
            // ordering write is preserved because no caller-supplied Lesson is replayed.
            update.CommandText = """
                UPDATE lessons SET name=$name, updated_at=$updatedAt
                WHERE id=$topicId AND subject_id=$subjectId AND name=$expectedName COLLATE BINARY
                  AND EXISTS (SELECT 1 FROM containers
                              WHERE containers.id=lessons.subject_id AND mode=$studyMode AND is_archived=0);
                """;
            update.Parameters.AddWithValue("$topicId", topicId.ToString());
            update.Parameters.AddWithValue("$subjectId", subjectId.ToString());
            update.Parameters.AddWithValue("$expectedName", expectedName);
            update.Parameters.AddWithValue("$name", name);
            update.Parameters.AddWithValue("$updatedAt", updatedAt.ToString("O"));
            update.Parameters.AddWithValue("$studyMode", (int)HavenMode.Study);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
        }

        var saved = await ReadStudyTopicAsync(connection, transaction, subjectId, topicId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The renamed topic could not be read in its owning transaction.");
        // Read under the same write transaction, then return only after the real commit.
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return saved;
    }

    private static async Task<bool> ReviewMappingMatchesAsync(SqliteConnection connection, SqliteTransaction transaction,
        ContainerDefinition reviewedSubject, Guid topicId, string name, string section, CancellationToken token)
    {
        // The read and insert are in the same write transaction; no competing
        // canonical writer can create the conflicting pair between these operations.
        if (reviewedSubject.Mode != HavenMode.Study || reviewedSubject.IsArchived) return false;
        await using (var subject = connection.CreateCommand())
        {
            subject.Transaction = transaction;
            subject.CommandText = "SELECT * FROM containers WHERE id=$subjectId;";
            subject.Parameters.AddWithValue("$subjectId", reviewedSubject.Id.ToString());
            await using var reader = await subject.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false) || Map(reader) != reviewedSubject) return false;
        }
        await using var topics = connection.CreateCommand();
        topics.Transaction = transaction;
        topics.CommandText = "SELECT id,name,topic_group FROM lessons WHERE subject_id=$subjectId;";
        topics.Parameters.AddWithValue("$subjectId", reviewedSubject.Id.ToString());
        await using var matches = await topics.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await matches.ReadAsync(token).ConfigureAwait(false))
        {
            if (matches.Guid("id") != topicId &&
                string.Equals(matches.String("name").Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(matches.String("topic_group").Trim(), section, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static string NormalizeStudyTopicName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (name.Length > 200) throw new ArgumentException("A topic name cannot exceed 200 characters.", nameof(name));
        return name;
    }

    private static async Task<Lesson?> ReadStudyTopicAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid subjectId, Guid topicId, CancellationToken cancellationToken)
    {
        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = """
            SELECT lessons.* FROM lessons JOIN containers ON containers.id=lessons.subject_id
            WHERE lessons.id=$topicId AND lessons.subject_id=$subjectId AND containers.mode=$studyMode AND containers.is_archived=0;
            """;
        select.Parameters.AddWithValue("$topicId", topicId.ToString());
        select.Parameters.AddWithValue("$subjectId", subjectId.ToString());
        select.Parameters.AddWithValue("$studyMode", (int)HavenMode.Study);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new Lesson(reader.Guid("id"), reader.Guid("subject_id"), reader.String("topic_group"), reader.String("name"),
            reader.String("structure_json"), reader.Int32("sort_order"), reader.DateTimeOffset("created_at"), reader.DateTimeOffset("updated_at"));
    }
}
