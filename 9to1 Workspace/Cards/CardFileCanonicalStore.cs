using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HavenOS.Apps.Cards;

/// <summary>
/// Host-owned file-backed canonical store for Decks sets (s8.B.f.i.1):
/// one JSON document per SetID plus per-principal operation receipts.
/// The directory is private host storage; this store grants no access by
/// itself — the gateway admission + trusted caller seams remain the
/// authority, and commits recheck admission inside the write lock before
/// any byte is persisted. Writes are atomic (temp file + rename) and a
/// single host writer must serialize callers (same trust boundary as the
/// other file-backed repositories).
/// </summary>
public sealed class CardFileCanonicalStore(string directory) : ICardCanonicalMutationStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _directory = string.IsNullOrWhiteSpace(directory)
        ? throw new ArgumentException("A host storage directory is required.", nameof(directory))
        : directory;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _setLocks = new();

    private string SetsDirectory => Path.Combine(_directory, "sets");
    private string SetPath(Guid setId) => Path.Combine(SetsDirectory, $"{setId:N}.json");
    private string ReceiptPath(CardTrustedCaller caller, Guid setId, string operationId) =>
        Path.Combine(_directory, "receipts", PrincipalKey(caller.PrincipalId), $"{setId:N}",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cards-op:" + operationId))).ToLowerInvariant() + ".json");

    public static string PrincipalKey(string principalId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cards-principal:" + principalId))).ToLowerInvariant();

    /// <summary>Creates a new canonical set file. Refuses to overwrite an
    /// existing SetID so creation can never silently replace shared content.</summary>
    public async Task<CardSet> CreateSetAsync(CardSet set, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        CardSetOperations.Validate(set);
        var gate = _setLocks.GetOrAdd(set.SetId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = SetPath(set.SetId);
            if (File.Exists(path))
                throw new CardOperationException(CardFailureCode.DuplicateCard,
                    "A set with this identity already exists in the canonical store.");
            await WriteAtomicAsync(path, set, cancellationToken).ConfigureAwait(false);
            return set;
        }
        finally { gate.Release(); }
    }

    public async Task<CardSet?> ReadForPrincipalAsync(CardTrustedCaller caller, Guid setId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        RequireCaller(caller);
        cancellationToken.ThrowIfCancellationRequested();
        var path = SetPath(setId);
        if (!File.Exists(path)) return null;
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<CardSet>(json, Json);
    }

    public async Task<CardCommitReceipt?> FindReceiptAsync(CardTrustedCaller caller, Guid setId,
        string operationId, string requestFingerprint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        RequireCaller(caller);
        cancellationToken.ThrowIfCancellationRequested();
        var path = ReceiptPath(caller, setId, operationId);
        if (!File.Exists(path)) return null;
        var stored = JsonSerializer.Deserialize<StoredReceipt>(
            await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Json)
            ?? throw new CardOperationException(CardFailureCode.InvalidState,
                "The retained operation receipt could not be read.");
        if (!StringComparer.Ordinal.Equals(stored.Fingerprint, requestFingerprint))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "This operation ID was already used for a different Cards request; failing closed.");
        // A lookup hit is by contract an already-acknowledged prior commit.
        return stored.Receipt with { Status = CardCommitStatus.AlreadyCommitted };
    }

    public async Task<CardCommitReceipt> CommitAsync(CardTrustedCaller caller, CardMutation request,
        string requestFingerprint, CardSet successor,
        Func<CancellationToken, ValueTask<CardAdmissionDecision>> recheckAdmission,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(successor);
        ArgumentNullException.ThrowIfNull(recheckAdmission);
        RequireCaller(caller);
        if (successor.SetId != request.SetId)
            throw new CardOperationException(CardFailureCode.InvalidState,
                "The successor belongs to a different set than the request.");
        var gate = _setLocks.GetOrAdd(request.SetId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await ReadForPrincipalAsync(caller, request.SetId, cancellationToken).ConfigureAwait(false);
            if (current is null)
                return new CardCommitReceipt(CardCommitStatus.Unavailable, request.SetId,
                    request.OperationId, null, "SetNotFound");
            if (current.Revision != request.ExpectedSetRevision)
                return new CardCommitReceipt(CardCommitStatus.RevisionConflict, request.SetId,
                    request.OperationId, null, "RevisionConflict");
            var decision = await recheckAdmission(cancellationToken).ConfigureAwait(false);
            if (!decision.Allowed)
                return new CardCommitReceipt(CardCommitStatus.AdmissionRevoked, request.SetId,
                    request.OperationId, null, decision.Code);
            if (successor.Revision != checked(current.Revision + 1))
                throw new CardOperationException(CardFailureCode.InvalidState,
                    "The successor revision must be exactly one step from the current revision.");
            CardSetOperations.Validate(successor);
            await WriteAtomicAsync(SetPath(request.SetId), successor, cancellationToken).ConfigureAwait(false);
            var receipt = new CardCommitReceipt(CardCommitStatus.Committed, request.SetId,
                request.OperationId, successor.Revision, "Committed");
            await WriteAtomicAsync(ReceiptPath(caller, request.SetId, request.OperationId),
                new StoredReceipt(requestFingerprint, receipt), cancellationToken).ConfigureAwait(false);
            return receipt;
        }
        finally { gate.Release(); }
    }

    internal async Task WriteAtomicAsync(string path, object value, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value, Json), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void RequireCaller(CardTrustedCaller caller)
    {
        if (string.IsNullOrWhiteSpace(caller.PrincipalId) || string.IsNullOrWhiteSpace(caller.SessionEvidenceId))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "An authenticated current caller is required.");
    }

    private sealed record StoredReceipt(string Fingerprint, CardCommitReceipt Receipt);
}
