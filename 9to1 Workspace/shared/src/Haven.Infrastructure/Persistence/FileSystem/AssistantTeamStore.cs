using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>JSON-file backed <see cref="IAssistantTeamStore"/> under the canonical app-data
/// directory. Every operation re-reads the file under a process gate and writes go through a
/// flushed temp file moved over the primary, so a saved team survives restart. Corrupt JSON is
/// quarantined beside the original and reported — never silently replaced with an empty roster.</summary>
public sealed class AssistantTeamStore(IAppPaths paths) : IAssistantTeamStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    private string TeamsPath => Path.Combine(paths.DataDirectory, "assistant-teams.json");

    public async Task<IReadOnlyList<AssistantTeam>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadUnsafeAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<AssistantTeam?> GetAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        var teams = await ListAsync(cancellationToken).ConfigureAwait(false);
        return teams.FirstOrDefault(team => team.TeamId == teamId);
    }

    public async Task<AssistantTeam?> FindByConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        var teams = await ListAsync(cancellationToken).ConfigureAwait(false);
        return teams.Where(team => team.ConversationId == conversationId)
            .OrderByDescending(team => team.UpdatedAt)
            .ThenBy(team => team.TeamId.ToString(), StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public async Task<AssistantTeam> SaveAsync(AssistantTeam team, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(team);
        var normalized = team.Validate();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = (await ReadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            if (normalized.ConversationId is { } bound &&
                existing.Any(other => other.TeamId != normalized.TeamId && other.ConversationId == bound))
                throw new InvalidOperationException(
                    $"Another team is already bound to conversation '{bound}'; unbind or delete it before binding this team.");
            var previous = existing.FirstOrDefault(other => other.TeamId == normalized.TeamId);
            var now = DateTimeOffset.UtcNow;
            var stored = normalized with
            {
                Revision = (previous?.Revision ?? 0) + 1,
                CreatedAt = previous?.CreatedAt is { } created && created != default ? created
                    : normalized.CreatedAt != default ? normalized.CreatedAt : now,
                UpdatedAt = now,
            };
            existing.RemoveAll(other => other.TeamId == stored.TeamId);
            existing.Add(stored);
            await WriteUnsafeAsync(existing, cancellationToken).ConfigureAwait(false);
            return stored;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> DeleteAsync(Guid teamId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = (await ReadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var removed = existing.RemoveAll(team => team.TeamId == teamId) > 0;
            if (removed)
                await WriteUnsafeAsync(existing, cancellationToken).ConfigureAwait(false);
            return removed;
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<AssistantTeam>> ReadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(TeamsPath)) return [];
        try
        {
            await using var stream = File.OpenRead(TeamsPath);
            var values = await JsonSerializer.DeserializeAsync<List<AssistantTeam>>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false) ?? [];
            AssistantTeam[] normalized;
            try
            {
                normalized = values.Select(team => team.Validate()).ToArray();
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException(
                    $"Saved assistant teams in '{TeamsPath}' are invalid: {exception.Message}", exception);
            }
            return normalized
                .GroupBy(team => team.TeamId)
                .Select(group => group.Last())
                .OrderBy(team => team.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(team => team.TeamId.ToString(), StringComparer.Ordinal)
                .ToArray();
        }
        catch (JsonException exception)
        {
            var quarantine = TeamsPath + ".corrupt." +
                DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + ".json";
            File.Move(TeamsPath, quarantine, true);
            throw new InvalidOperationException(
                $"Saved assistant teams were corrupt and moved to '{quarantine}'. Restore or re-create the teams.", exception);
        }
    }

    private async Task WriteUnsafeAsync(IReadOnlyList<AssistantTeam> teams, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        var temporary = TeamsPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 16_384, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, teams, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporary, TeamsPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}
