using System.Collections.Concurrent;
using System.Text.Json;

namespace HavenOS.Apps.Cards;

/// <summary>
/// File-backed private review owner (s8.B.f.i.2): personal ratings live in a
/// per-principal store separate from the shared deck file, so editing or
/// exporting shared content can never overwrite another learner's evidence.
/// Operation IDs are bound to their exact request fingerprint; reuse with a
/// different payload fails closed. Permission/membership rechecks happen in
/// the coordinator + host admission before RecordAsync is called.
/// </summary>
public sealed class CardFilePrivateReviewStore(string directory) : ICardPrivateReviewOwner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _directory = string.IsNullOrWhiteSpace(directory)
        ? throw new ArgumentException("A host storage directory is required.", nameof(directory))
        : directory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    private string StorePath(CardTrustedCaller caller, Guid setId) =>
        Path.Combine(_directory, "reviews", CardFileCanonicalStore.PrincipalKey(caller.PrincipalId), $"{setId:N}.json");

    public async Task<CardPrivateReviewReceipt?> FindReceiptAsync(
        CardTrustedCaller caller, CardReviewRequest request, string fingerprint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var stored = await ReadAsync(caller, request.SetId, cancellationToken).ConfigureAwait(false);
        var found = stored.FirstOrDefault(item =>
            StringComparer.Ordinal.Equals(item.Receipt.OperationId, request.OperationId));
        if (found is null) return null;
        if (!StringComparer.Ordinal.Equals(found.Fingerprint, fingerprint))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "This review operation ID was already used for a different rating; failing closed.");
        return found.Receipt;
    }

    public async Task<CardPrivateReviewReceipt> RecordAsync(
        CardTrustedCaller caller, CardReviewRequest request, string fingerprint,
        CardReviewRecord proposedReview, long observedSetRevision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(proposedReview);
        if (proposedReview.PrincipalId != caller.PrincipalId || proposedReview.SetId != request.SetId
            || proposedReview.CardId != request.CardId || proposedReview.Rating != request.Rating)
            throw new CardOperationException(CardFailureCode.InvalidState,
                "The proposed review does not belong to the captured caller, set, card and rating.");
        var gate = _locks.GetOrAdd(CardFileCanonicalStore.PrincipalKey(caller.PrincipalId) + ":" + request.SetId,
            static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stored = await ReadAsync(caller, request.SetId, cancellationToken).ConfigureAwait(false);
            var existing = stored.FirstOrDefault(item =>
                StringComparer.Ordinal.Equals(item.Receipt.OperationId, request.OperationId));
            if (existing is not null)
            {
                if (!StringComparer.Ordinal.Equals(existing.Fingerprint, fingerprint))
                    throw new CardOperationException(CardFailureCode.InvalidState,
                        "This review operation ID was already used for a different rating; failing closed.");
                return existing.Receipt with { Status = CardPrivateReviewStatus.AlreadyCommitted };
            }
            var receipt = new CardPrivateReviewReceipt(
                CardPrivateReviewStatus.Committed, caller.PrincipalId, request.SetId, request.CardId,
                request.OperationId, fingerprint, proposedReview.ReviewedAt, "Committed", proposedReview);
            stored.Add(new StoredReview(request.OperationId, fingerprint, receipt, proposedReview));
            await WriteAtomicAsync(StorePath(caller, request.SetId),
                new StoredReviews(stored), cancellationToken).ConfigureAwait(false);
            return receipt;
        }
        finally { gate.Release(); }
    }

    /// <summary>Reads only the captured principal's retained reviews for one
    /// set (history/correction surfaces). Never returns another learner's.</summary>
    public async Task<IReadOnlyList<CardReviewRecord>> ReadReviewsAsync(
        CardTrustedCaller caller, Guid setId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var stored = await ReadAsync(caller, setId, cancellationToken).ConfigureAwait(false);
        return stored.Select(item => item.Review).ToArray();
    }

    private async Task<List<StoredReview>> ReadAsync(CardTrustedCaller caller, Guid setId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = StorePath(caller, setId);
        if (!File.Exists(path)) return [];
        var stored = JsonSerializer.Deserialize<StoredReviews>(
            await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Json);
        return stored?.Reviews.ToList() ?? [];
    }

    private async Task WriteAtomicAsync(string path, object value, CancellationToken cancellationToken)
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

    private sealed record StoredReview(string OperationId, string Fingerprint,
        CardPrivateReviewReceipt Receipt, CardReviewRecord Review);
    private sealed record StoredReviews(IReadOnlyList<StoredReview> Reviews);
}
