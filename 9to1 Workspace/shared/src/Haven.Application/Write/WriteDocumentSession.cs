using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Local recovery journal for Write drafts (Specification V8 s8.B.b.i.2,
/// s8.B.b.v.5). The journal retains an untitled draft's contents before any
/// canonical destination exists. A journal write is always recoverable
/// content, never a canonical save, and must never be reported as saved.
/// </summary>
public interface IWriteDraftJournal
{
    Task WriteAsync(NotesDocument document, CancellationToken cancellationToken = default);
    Task<NotesDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken = default);
    Task ClearAsync(Guid documentId, CancellationToken cancellationToken = default);
    /// <summary>Lists every retained recoverable draft (Specification V8 s8.B.b.v.5: after interruption the recoverable draft is offered beside the last durable revision).</summary>
    Task<IReadOnlyList<NotesDocument>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>Outcome of a canonical save attempt through <see cref="WriteDocumentSession"/>.</summary>
public enum WriteSaveOutcome
{
    /// <summary>The native document was committed to its canonical destination.</summary>
    Saved = 0,
    /// <summary>No destination is established and none was supplied; the host must ask for one.</summary>
    NeedsDestination = 1,
    /// <summary>The save was attempted and failed; the draft and its state are unchanged.</summary>
    Failed = 2
}

/// <summary>
/// Result of <see cref="WriteDocumentSession.SaveAsync"/>. A journal write is
/// not represented here at all: only a successful canonical package commit
/// reports <see cref="WriteSaveOutcome.Saved"/>.
/// </summary>
public sealed record WriteDocumentSaveResult(
    WriteSaveOutcome Outcome,
    string? DestinationPath,
    WriteNativeDocumentPackageError? Error,
    bool IsFirstCanonicalSave);

/// <summary>
/// Persisted reading position (Specification V8 s8.B.b.i.2, s8.B.b.ii.4):
/// the caret block/offset and the selection anchor when a range is active.
/// Stored in document metadata so reopening a saved document restores the
/// previous view and reading anchor; a block that no longer exists falls
/// back to the start of the first text block.
/// </summary>
public sealed record WriteReadingAnchor(
    Guid BlockId,
    int Offset,
    Guid? SelectionAnchorBlockId = null,
    int? SelectionAnchorOffset = null);

/// <summary>
/// Owns the save lifecycle of one Write document: untitled local draft,
/// recoverable journal, canonical first save, and later saves to the
/// established destination (Specification V8 s8.B.b.i.2, s8.B.b.i.4,
/// s8.B.b.v.5). The canonical destination is the native .9to1w package path;
/// the document-library repository used by existing hosts is unaffected, and
/// hosts adopt this session for first-save semantics without changing their
/// document identity or route registration.
/// </summary>
public sealed class WriteDocumentSession
{
    public const string ReadingAnchorMetadataKey = "write.reading-anchor.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IWriteNativeDocumentPackageStore? _packageStore;
    private readonly IWriteDraftJournal? _journal;
    private bool _hasCanonicalSave;

    private WriteDocumentSession(
        NotesDocument document,
        IWriteNativeDocumentPackageStore? packageStore,
        IWriteDraftJournal? journal,
        string? canonicalDestinationPath,
        bool hasCanonicalSave)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _packageStore = packageStore;
        _journal = journal;
        CanonicalDestinationPath = canonicalDestinationPath;
        _hasCanonicalSave = hasCanonicalSave;
        Editor = new WriteDocumentEditor(document);
        Editor.Changed += OnEditorChanged;
    }

    /// <summary>The document being edited. Identity never changes for this session.</summary>
    public NotesDocument Document { get; }

    /// <summary>The editor over <see cref="Document"/>; its mode and view ride along with the session.</summary>
    public WriteDocumentEditor Editor { get; }

    /// <summary>Established canonical .9to1w destination, or null before the first save.</summary>
    public string? CanonicalDestinationPath { get; private set; }

    /// <summary>True until the first canonical save succeeds (s8.B.b.i.2: header shows "Unsaved draft").</summary>
    public bool IsUnsavedDraft => !_hasCanonicalSave;

    /// <summary>True when content changed since the last canonical save. Journal writes do not clear this.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>True when a recoverable journal copy is currently retained.</summary>
    public bool HasRecoverableDraft { get; private set; }

    /// <summary>Truthful header state for hosts: draft wording until the first canonical save succeeds.</summary>
    public string SaveStateText => IsUnsavedDraft
        ? (HasRecoverableDraft ? "Unsaved draft (recovery copy kept)" : "Unsaved draft")
        : IsDirty ? "Unsaved changes" : "Saved locally";

    /// <summary>
    /// Creates an untitled local draft in Continuous view with the caret in
    /// the first body paragraph (s8.B.b.i.2). Nothing is canonically saved by
    /// creation; use <see cref="JournalAsync"/> to retain a recovery copy and
    /// <see cref="SaveAsync"/> for the canonical first save.
    /// </summary>
    public static WriteDocumentSession CreateDraft(
        IWriteNativeDocumentPackageStore? packageStore,
        IWriteDraftJournal? journal,
        string? title = null)
    {
        var document = NotesDocument.Create(string.IsNullOrWhiteSpace(title) ? "Untitled document" : title.Trim());
        WriteDocumentViewMapping.Apply(document, WriteDocumentView.Continuous);
        return new WriteDocumentSession(document, packageStore, journal, canonicalDestinationPath: null, hasCanonicalSave: false);
    }

    /// <summary>
    /// Attaches a session to a document already held at a canonical
    /// destination (for example a reopened .9to1w file): it is not an unsaved
    /// draft, and Save reuses the established destination.
    /// </summary>
    public static WriteDocumentSession Attach(
        NotesDocument document,
        string canonicalDestinationPath,
        IWriteNativeDocumentPackageStore? packageStore,
        IWriteDraftJournal? journal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalDestinationPath);
        return new WriteDocumentSession(document, packageStore, journal, canonicalDestinationPath, hasCanonicalSave: true);
    }

    /// <summary>
    /// Writes the recovery journal copy. This deliberately leaves
    /// <see cref="IsUnsavedDraft"/>, <see cref="IsDirty"/> and
    /// <see cref="SaveStateText"/> unchanged apart from
    /// <see cref="HasRecoverableDraft"/>: a journal write is never reported
    /// as saved (s8.B.b.i.2).
    /// </summary>
    public async Task<bool> JournalAsync(CancellationToken cancellationToken = default)
    {
        if (_journal is null) return false;
        await _journal.WriteAsync(Document, cancellationToken).ConfigureAwait(false);
        HasRecoverableDraft = true;
        return true;
    }

    /// <summary>
    /// Captures the current caret/anchor into persisted document metadata.
    /// Session custody, not a content edit: no undo entry and no dirty flag.
    /// Canonical saves capture automatically so a reopened file restores it.
    /// </summary>
    public WriteReadingAnchor CaptureReadingAnchor() => CaptureReadingAnchor(Editor, Document);

    /// <summary>
    /// Captures an editor's caret/selection into the document metadata. Shared
    /// with the hosted Write surface, whose editor is its own instance over the
    /// same document, so saved documents restore their reading anchor on open
    /// (s8.B.b.i.2) through the repository as well as through packages.
    /// </summary>
    public static WriteReadingAnchor CaptureReadingAnchor(WriteDocumentEditor editor, NotesDocument document)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(document);
        var caret = editor.DocumentCaret;
        var anchor = editor.DocumentAnchor;
        var record = new WriteReadingAnchor(
            caret.BlockId, caret.Offset,
            anchor is { } value ? value.BlockId : null,
            anchor is { } offset ? offset.Offset : null);
        document.Metadata ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        document.Metadata[ReadingAnchorMetadataKey] = JsonSerializer.Serialize(record, JsonOptions);
        return record;
    }

    /// <summary>The stored reading anchor, when one was captured before save.</summary>
    public WriteReadingAnchor? StoredReadingAnchor
    {
        get
        {
            if (Document.Metadata is null
                || !Document.Metadata.TryGetValue(ReadingAnchorMetadataKey, out var json)
                || string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonSerializer.Deserialize<WriteReadingAnchor>(json, JsonOptions); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>
    /// Restores the stored caret/range when its blocks survive. Returns false
    /// (leaving the editor's initial caret) when nothing was stored or the
    /// anchored block no longer exists. A stale selection anchor degrades to
    /// a plain caret at the surviving caret block.
    /// </summary>
    public bool RestoreReadingAnchor() => RestoreReadingAnchor(Editor, Document);

    /// <summary>Restores the stored caret/range into the given editor when its blocks survive; see <see cref="RestoreReadingAnchor()"/>.</summary>
    public static bool RestoreReadingAnchor(WriteDocumentEditor editor, NotesDocument document)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(document);
        WriteReadingAnchor? stored = null;
        if (document.Metadata is not null
            && document.Metadata.TryGetValue(ReadingAnchorMetadataKey, out var json)
            && !string.IsNullOrWhiteSpace(json))
        {
            try { stored = JsonSerializer.Deserialize<WriteReadingAnchor>(json, JsonOptions); }
            catch (JsonException) { stored = null; }
        }
        if (stored is null || stored.BlockId == Guid.Empty) return false;
        var textBlocks = editor.TextBlocks();
        if (!textBlocks.Any(block => block.Id == stored.BlockId)) return false;
        if (stored.SelectionAnchorBlockId is { } anchorBlockId && anchorBlockId != stored.BlockId
            && stored.SelectionAnchorOffset is { } anchorOffset
            && textBlocks.Any(block => block.Id == anchorBlockId))
        {
            editor.SetDocumentCaret(anchorBlockId, anchorOffset);
            editor.SetDocumentCaret(stored.BlockId, stored.Offset, extendSelection: true);
        }
        else
        {
            editor.SetDocumentCaret(stored.BlockId, stored.Offset);
        }
        return true;
    }

    /// <summary>Loads the journal copy for a document, when one is retained.</summary>
    public async Task<NotesDocument?> LoadJournalAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        _journal is null ? null : await _journal.LoadAsync(documentId, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Commits the native document to its canonical destination. Without an
    /// established destination and without an explicit
    /// <paramref name="destinationPath"/>, returns
    /// <see cref="WriteSaveOutcome.NeedsDestination"/> and changes nothing,
    /// modelling the host opening the Name and Destination form and the user
    /// cancelling it: the recoverable draft and its Unsaved draft state are
    /// retained (s8.B.b.i.4). Supplying a destination establishes it and
    /// completes the first canonical save. A failed save leaves state,
    /// destination and journal untouched.
    /// </summary>
    public async Task<WriteDocumentSaveResult> SaveAsync(
        string? destinationPath = null,
        CancellationToken cancellationToken = default)
    {
        var effective = string.IsNullOrWhiteSpace(destinationPath) ? CanonicalDestinationPath : destinationPath;
        if (string.IsNullOrWhiteSpace(effective))
            return new WriteDocumentSaveResult(WriteSaveOutcome.NeedsDestination, null, null, IsFirstCanonicalSave: false);
        if (_packageStore is null)
        {
            return new WriteDocumentSaveResult(
                WriteSaveOutcome.Failed, effective,
                new WriteNativeDocumentPackageError(
                    WriteNativeDocumentPackageErrorCode.ProviderUnavailable,
                    "No native Write package store is available for the canonical save.",
                    "9to1.Write.Save", Recoverable: true, Retryable: false),
                IsFirstCanonicalSave: false);
        }

        var wasFirst = !_hasCanonicalSave;
        CaptureReadingAnchor();
        var result = await _packageStore.SaveAsync(Document, effective, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Value is null)
        {
            return new WriteDocumentSaveResult(
                WriteSaveOutcome.Failed, effective, result.Error, IsFirstCanonicalSave: false);
        }

        CanonicalDestinationPath = result.Value;
        _hasCanonicalSave = true;
        IsDirty = false;
        if (_journal is not null && HasRecoverableDraft)
        {
            try
            {
                await _journal.ClearAsync(Document.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Saving succeeded; a stale journal copy is safe to retain and
                // will be offered as recovery rather than silently dropped.
                return new WriteDocumentSaveResult(WriteSaveOutcome.Saved, result.Value, null, wasFirst);
            }
            HasRecoverableDraft = false;
        }
        return new WriteDocumentSaveResult(WriteSaveOutcome.Saved, result.Value, null, wasFirst);
    }

    /// <summary>
    /// Creates a new independent document at <paramref name="destinationPath"/>
    /// (s8.B.b.i.4, Save a copy): fresh document, section, page and block
    /// identities, with comments, bookmarks, AI changes and suggestions
    /// remapped to the copy's anchors. This session's document, destination
    /// and dirty state are unchanged.
    /// </summary>
    public async Task<WriteDocumentSession> SaveCopyAsync(
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (_packageStore is null)
            throw new InvalidOperationException("No native Write package store is available to save a copy.");
        var copy = CloneIndependent(Document);
        var result = await _packageStore.SaveAsync(copy, destinationPath, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Value is null)
            throw new InvalidDataException(result.Error?.Message ?? "Write could not save the copy.");
        return new WriteDocumentSession(copy, _packageStore, _journal, result.Value, hasCanonicalSave: true);
    }

    /// <summary>
    /// Deep-clones a document with fresh document/section/page/block/run/cell
    /// identities and remapped comment, bookmark, AI-change and suggestion
    /// anchors (s8.B.b.i.4, Save a copy). Shared with the hosted Write surface
    /// so its Save a copy produces the same independent document.
    /// </summary>
    public static NotesDocument CloneIndependentCopy(NotesDocument source) => CloneIndependent(source);

    private static NotesDocument CloneIndependent(NotesDocument source)
    {
        var copy = JsonSerializer.Deserialize<NotesDocument>(
            JsonSerializer.Serialize(source, JsonOptions), JsonOptions)
            ?? throw new InvalidDataException("Write document could not be cloned.");
        copy.Id = Guid.NewGuid();
        copy.Version = 0;
        var blockIdMap = new Dictionary<Guid, Guid>();
        var sectionIdMap = new Dictionary<Guid, Guid>();
        foreach (var section in copy.Sections)
        {
            var oldSectionId = section.Id;
            section.Id = Guid.NewGuid();
            sectionIdMap[oldSectionId] = section.Id;
        }
        foreach (var section in copy.Sections)
        {
            if (section.ParentId is { } parentId && sectionIdMap.TryGetValue(parentId, out var mappedParent))
                section.ParentId = mappedParent;
        }
        foreach (var section in copy.Sections)
        {
            foreach (var page in section.Pages)
            {
                page.Id = Guid.NewGuid();
                foreach (var block in page.Blocks)
                {
                    var oldBlockId = block.Id;
                    block.Id = Guid.NewGuid();
                    blockIdMap[oldBlockId] = block.Id;
                    foreach (var run in block.Runs) run.Id = Guid.NewGuid();
                    if (block.Table is not null)
                        foreach (var cell in block.Table.Rows.SelectMany(row => row.Cells)) cell.Id = Guid.NewGuid();
                    if (block.List is not null)
                        foreach (var item in block.List.Items) item.Id = Guid.NewGuid();
                }
                foreach (var canvasObject in page.CanvasObjects) canvasObject.Id = Guid.NewGuid();
            }
        }
        foreach (var comment in copy.Comments)
            if (blockIdMap.TryGetValue(comment.BlockId, out var mappedComment)) comment.BlockId = mappedComment;
        foreach (var bookmark in copy.Bookmarks)
            if (blockIdMap.TryGetValue(bookmark.BlockId, out var mappedBookmark)) bookmark.BlockId = mappedBookmark;
        foreach (var change in copy.AiChanges)
            if (change.BlockId is { } blockId && blockIdMap.TryGetValue(blockId, out var mappedChange)) change.BlockId = mappedChange;
        foreach (var footnote in copy.Footnotes)
            if (blockIdMap.TryGetValue(footnote.BlockId, out var mappedFootnote)) footnote.BlockId = mappedFootnote;
        foreach (var suggestion in copy.Suggestions)
        {
            if (blockIdMap.TryGetValue(suggestion.BlockId, out var mappedSuggestion)) suggestion.BlockId = mappedSuggestion;
            if (suggestion.EndBlockId is { } endBlockId && blockIdMap.TryGetValue(endBlockId, out var mappedEnd))
                suggestion.EndBlockId = mappedEnd;
        }
        return copy;
    }

    private void OnEditorChanged(object? sender, EventArgs eventArgs) => IsDirty = true;
}
