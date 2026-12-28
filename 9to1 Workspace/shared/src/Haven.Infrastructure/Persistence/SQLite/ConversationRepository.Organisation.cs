using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed partial class ConversationRepository : ISavedConversationOrganisationStore
{
    public async Task<SavedConversationOrganisationResult> TryOrganiseSavedConversationAsync(
        Conversation expected, SavedConversationOrganisationAction action, string? title,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.Id == Guid.Empty || expected.IsTemporary || expected.IsArchived ||
            expected.Kind == ConversationKind.Call || !Enum.IsDefined(action))
            return SavedConversationOrganisationResult.Refused("Only an admitted saved, active conversation can be organised here.");
        // Canonical Assistant membership has null Space placement, as can
        // ordinary legacy history. The current caller cannot prove absence
        // across legacy/native owners. Do not reuse Assistant-only CAS or
        // treat unassigned visibility as permission to rename/archive/delete.
        if (expected.SpaceId is null)
            return SavedConversationOrganisationResult.Refused("This unassigned chat's ordinary ownership cannot be confirmed. No saved data was changed.");

        var name = title?.Trim();
        if (action == SavedConversationOrganisationAction.Rename && string.IsNullOrWhiteSpace(name))
            return SavedConversationOrganisationResult.Refused("Enter a conversation name.");

        // The SAME canonical SQLite store compares the complete observed row
        // under an immediate transaction. No Upsert, no replacement ID or row.
        await using var connection = await factory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM conversations WHERE id=$id;";
        command.Parameters.AddWithValue("$id", expected.Id.ToString());
        var rows = await ReadConversationsAsync(command, cancellationToken).ConfigureAwait(false);
        if (rows.Count != 1 || rows[0] != expected) return SavedConversationOrganisationResult.Conflict();

        Conversation? acknowledged;
        string message;
        switch (action)
        {
            case SavedConversationOrganisationAction.Rename:
                if (expected.Title == name)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new(SavedConversationOrganisationStatus.Applied, expected, "Chat name unchanged.");
                }
                acknowledged = expected with { Title = name!, UpdatedAt = DateTimeOffset.UtcNow };
                command.CommandText = "UPDATE conversations SET title=$title, updated_at=$updatedAt WHERE id=$id;";
                command.Parameters.AddWithValue("$title", acknowledged.Title);
                command.Parameters.AddWithValue("$updatedAt", acknowledged.UpdatedAt.ToString("O"));
                message = "Chat renamed.";
                break;
            case SavedConversationOrganisationAction.Archive:
                acknowledged = expected with { IsArchived = true, UpdatedAt = DateTimeOffset.UtcNow };
                command.CommandText = "UPDATE conversations SET is_archived=1, updated_at=$updatedAt WHERE id=$id;";
                command.Parameters.AddWithValue("$updatedAt", acknowledged.UpdatedAt.ToString("O"));
                message = "Chat archived. It remains available from Archive.";
                break;
            case SavedConversationOrganisationAction.Delete:
                acknowledged = null;
                command.CommandText = "DELETE FROM conversations WHERE id=$id;";
                message = "Chat deleted.";
                break;
            default:
                return SavedConversationOrganisationResult.Refused("Unknown conversation operation.");
        }

        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidDataException("The saved conversation operation did not affect its exact observed row.");
        // Local bounded commit must settle once effect is acquired; cancellation
        // before the SQL effect rolls back rather than guessing at publication.
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return new(SavedConversationOrganisationStatus.Applied, acknowledged, message);
    }
}
