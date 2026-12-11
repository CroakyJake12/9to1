using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// File-backed local recovery journal for Write drafts (Specification V8
/// s8.B.b.i.2, s8.B.b.v.5). Each draft is one integrity-wrapped JSON file
/// replaced atomically (write-through temp file, flush to disk, move), so an
/// interruption never leaves a torn journal entry and a tampered or truncated
/// entry is detected instead of being loaded as content. The journal is
/// recovery custody only: it holds no canonical destination and a journal
/// write never counts as a save.
/// </summary>
public sealed class FileWriteDraftJournal : IWriteDraftJournal
{
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _draftsDirectory;

    public FileWriteDraftJournal(string draftsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draftsDirectory);
        _draftsDirectory = Path.GetFullPath(draftsDirectory);
    }

    /// <summary>Creates a journal under a data root's Write drafts folder.</summary>
    public static FileWriteDraftJournal UnderDataDirectory(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return new FileWriteDraftJournal(Path.Combine(dataDirectory, "Write", "Drafts"));
    }

    public async Task WriteAsync(NotesDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Id == Guid.Empty)
            throw new InvalidDataException("A Write draft requires a document identity before it can be journalled.");
        var documentJson = JsonSerializer.Serialize(document, JsonOptions);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new JournalEntry(
            document.Id,
            DateTimeOffset.UtcNow,
            Sha256(documentJson),
            documentJson), JsonOptions);
        if (payload.LongLength > MaximumJournalBytes)
            throw new InvalidDataException("The Write draft exceeds the recovery journal size limit.");

        Directory.CreateDirectory(_draftsDirectory);
        var destination = DraftPath(document.Id);
        var temporary = Path.Combine(_draftsDirectory, $".{document.Id:N}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await file.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    public async Task<NotesDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        if (documentId == Guid.Empty) return null;
        var path = DraftPath(documentId);
        if (!File.Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (bytes.LongLength > MaximumJournalBytes)
            throw new InvalidDataException("The retained Write recovery draft exceeds its size limit and was preserved.");
        JournalEntry entry;
        try
        {
            entry = JsonSerializer.Deserialize<JournalEntry>(bytes, JsonOptions)
                ?? throw new InvalidDataException("The retained Write recovery draft is empty and was preserved.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The retained Write recovery draft is damaged and was preserved.", error);
        }
        if (entry.DocumentId != documentId
            || entry.DocumentJson is null
            || !HasSha256(entry.DocumentJson, entry.DocumentSha256))
            throw new InvalidDataException("The retained Write recovery draft failed its integrity check and was preserved.");
        var document = JsonSerializer.Deserialize<NotesDocument>(entry.DocumentJson, JsonOptions)
            ?? throw new InvalidDataException("The retained Write recovery draft contains no document and was preserved.");
        if (document.Id != documentId)
            throw new InvalidDataException("The retained Write recovery draft belongs to a different document and was preserved.");
        return document;
    }

    public async Task<IReadOnlyList<NotesDocument>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(_draftsDirectory)) return [];
        var documents = new List<NotesDocument>();
        foreach (var path in Directory.EnumerateFiles(_draftsDirectory, "*.draft.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
            if (!Guid.TryParse(fileName, out var documentId)) continue;
            try
            {
                var document = await LoadAsync(documentId, cancellationToken).ConfigureAwait(false);
                if (document is not null) documents.Add(document);
            }
            catch (InvalidDataException)
            {
                // A damaged entry is preserved on disk (never silently dropped)
                // but cannot be offered as a recoverable draft.
            }
        }
        return documents;
    }

    public Task ClearAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId != Guid.Empty) TryDelete(DraftPath(documentId));
        return Task.CompletedTask;
    }

    private string DraftPath(Guid documentId) => Path.Combine(_draftsDirectory, $"{documentId:N}.draft.json");

    private static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static bool HasSha256(string text, string? expected)
    {
        if (expected is null || expected.Length != 64) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(Sha256(text)),
                Convert.FromHexString(expected));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record JournalEntry(Guid DocumentId, DateTimeOffset SavedAtUtc, string DocumentSha256, string DocumentJson);
}
