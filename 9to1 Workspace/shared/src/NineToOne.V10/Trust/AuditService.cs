using System.Text;
using System.Text.Json;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Append-only, hash-chained, metadata-only audit log. It never stores secret values.</summary>
public sealed class AuditService : IAuditService
{
    private static readonly string[] ForbiddenMetadataKeys =
    [
        "secret", "password", "passwd", "token", "apikey", "api_key", "authorization",
        "credential", "privatekey", "private_key", "payload", "content"
    ];

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _sequence;
    private string _head = "genesis";

    public AuditService(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);
        _path = Path.Combine(rootDirectory, "audit.jsonl");
        LoadHead();
    }

    public string LogPath => _path;

    public async Task<AuditReceipt> AppendAsync(AuditEvent auditEvent, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.NotNull(auditEvent, nameof(auditEvent));
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sanitized = auditEvent with { EventId = string.IsNullOrWhiteSpace(auditEvent.EventId) ? $"aud-{Guid.NewGuid():N}" : auditEvent.EventId, Metadata = SanitizeMetadata(auditEvent.Metadata) };
            var sequence = ++_sequence;
            var previous = _head;
            var body = V10Json.Serialize(sanitized);
            var hash = V10Hashing.Sha256($"{previous}|{sequence}|{body}");
            var line = V10Json.Serialize(new StoredAudit(sequence, sanitized, previous, hash));
            await File.AppendAllTextAsync(_path, line + "\n", new UTF8Encoding(false), ct).ConfigureAwait(false);
            _head = hash;
            return new AuditReceipt($"audit-{sequence}", sanitized.EventId, sequence, DateTimeOffset.UtcNow, hash);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<AuditPage> QueryAsync(AuditQuery query, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(query, nameof(query));
        var admitted = ReadAll()
            .Where(item => IsVisible(item.Event, ctx))
            .Where(item => Matches(item.Event, query))
            .OrderBy(item => item.Sequence)
            .ToList();
        var skip = Math.Max(0, query.Skip);
        var take = Math.Clamp(query.Take, 1, 500);
        var page = admitted.Skip(skip).Take(take).Select(item => item.Event).ToList();
        var next = skip + take < admitted.Count ? (skip + take).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return Task.FromResult(new AuditPage(page, admitted.Count, next));
    }

    public Task<bool> VerifyIntegrityAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var items = ReadAll();
        var previous = "genesis";
        long expectedSequence = 1;
        foreach (var item in items)
        {
            if (item.Sequence != expectedSequence || !string.Equals(item.PreviousHash, previous, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            var body = V10Json.Serialize(item.Event);
            var hash = V10Hashing.Sha256($"{previous}|{item.Sequence}|{body}");
            if (!string.Equals(hash, item.Hash, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            previous = item.Hash;
            expectedSequence++;
        }

        var headMatches = previous == _head || items.Count == 0;
        return Task.FromResult(headMatches);
    }

    private static bool IsVisible(AuditEvent auditEvent, RequestContext ctx) =>
        string.Equals(auditEvent.Actor.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) ||
        ctx.Principal.Kind == PrincipalKind.Organisation ||
        auditEvent.TargetOwner == ctx.Principal.PrincipalId;

    private static bool Matches(AuditEvent auditEvent, AuditQuery query)
    {
        if (query.Action is not null && !string.Equals(auditEvent.Action, query.Action, StringComparison.Ordinal)) return false;
        if (query.TargetOwner is not null && !string.Equals(auditEvent.TargetOwner, query.TargetOwner, StringComparison.Ordinal)) return false;
        if (query.ResourceId is not null && !string.Equals(auditEvent.Target.ResourceId, query.ResourceId, StringComparison.Ordinal)) return false;
        if (query.ActorId is not null && !string.Equals(auditEvent.Actor.PrincipalId, query.ActorId, StringComparison.Ordinal)) return false;
        if (query.From is { } from && auditEvent.OccurredAt < from) return false;
        if (query.To is { } to && auditEvent.OccurredAt > to) return false;
        return true;
    }

    private static IReadOnlyDictionary<string, string> SanitizeMetadata(IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in metadata)
        {
            if (ForbiddenMetadataKeys.Any(key => pair.Key.Contains(key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            clean[pair.Key] = pair.Value;
        }

        return clean;
    }

    private List<StoredAudit> ReadAll()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        var items = new List<StoredAudit>();
        foreach (var line in File.ReadLines(_path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var item = V10Json.Deserialize<StoredAudit>(line);
                items.Add(item);
            }
            catch (JsonException)
            {
                return [];
            }
        }

        return items;
    }

    private void LoadHead()
    {
        var items = ReadAll();
        if (items.Count == 0)
        {
            _sequence = 0;
            _head = "genesis";
            return;
        }

        _sequence = items.Count;
        _head = items[^1].Hash;
    }

    private sealed record StoredAudit(long Sequence, AuditEvent Event, string PreviousHash, string Hash);
}
