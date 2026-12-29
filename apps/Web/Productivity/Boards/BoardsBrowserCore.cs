using System.ComponentModel;
using System.Text.Json;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;

namespace NineToOne.Web.Productivity.Boards;

/// <summary>Host/storage capability metadata only. CUI chooses its own setup/workspace
/// composition; this does not assert artifact ownership, content consent or readiness.</summary>
public sealed record BoardsHostStorageCapabilities(bool RequiresOriginalStoreSetup)
{
    public bool UsesProvidedWorkspace => !RequiresOriginalStoreSetup;
}

/// <summary>
/// Browser lifecycle over the maintained BoardsWorkspaceService and injected real
/// canonical Notes repository. It owns no replacement document or persistence model.
/// The CUI workspace borrows this owner's page-scoped retained editor.
/// </summary>
public sealed partial class BoardsBrowserCore : ICuiWritableBindingContext, ICuiResultReportingDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly INotesRepository _repository;
    private readonly ObservedNotesRepository _writes;
    private readonly BoardsWorkspaceService _boards;
    private readonly Func<Exception, bool> _unknown;
    private readonly string? _storageDetail;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private NotesDocument? _document;
    private IReadOnlyList<NotesDocumentSummary> _notebooks = [];
    private PendingCommit? _pending;
    private CurrentBoardPinIntent? _issuedPinIntent;
    private readonly string _pinIntentScopeKey = Guid.NewGuid().ToString("N");
    private long _pinIntentSequence;
    private bool _presentationPending, _disposed;
    private long _generation;
    public Guid? DocumentId => _document?.Id;
    public long DurableRevision { get; private set; }
    public bool IsDirty { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsReadOnly { get; private set; }
    public bool HasUnknownCommitOutcome => _pending is not null;
    public bool IsPresentationAdmitted => !_presentationPending;
    internal long EditGeneration => _generation;
    public string Status { get; private set; } = "Choose a board or create a new one";
    public string TransferText { get; private set; } = string.Empty;
    public string? ErrorCode { get; private set; }
    public NotesSaveResult? LastAcknowledgedSave { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public async ValueTask<CuiCommandOutcome> DispatchWithOutcomeAsync(string command, object? parameter,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_disposed, this);
        if (command == "boards.host.observe")
            return new(true, false, "BoardsHostStorageCapabilities", null, new BoardsHostStorageCapabilities(false));
        await DispatchAsync(command, parameter, cancellationToken);
        return new(ErrorCode is null, false, ErrorCode ?? "Succeeded", Status, null);
    }

    public BoardsBrowserCore(INotesRepository authorisedRepository, INotesAttachmentStore? attachments = null,
        Func<Exception, bool>? unknownOutcome = null, IBoardsNotebookSummarySource? summarySource = null,
        string? storageDetail = null)
    {
        _repository = authorisedRepository ?? throw new ArgumentNullException(nameof(authorisedRepository));
        _writes = new(authorisedRepository); _boards = new(_writes, attachments, summarySource);
        _unknown = unknownOutcome ?? (_ => false);
        _storageDetail = storageDetail;
    }
    public NotesDocument? GetDocumentSnapshot() => _document is null ? null : Clone(_document);
    public async Task<IReadOnlyList<NotesDocumentSummary>> ListAsync(CancellationToken token = default)
    { _notebooks = await _boards.ListNotebooksAsync(token); return _notebooks; }
    internal void PrepareUnadmittedPresentation()
    {
        if (_document is not null || IsBusy || _disposed) throw new InvalidOperationException("Only a fresh core can prepare a view.");
        _presentationPending = true;
        _issuedPinIntent = null;
    }
    internal void AdmitPresentation()
    {
        if (!_presentationPending || IsBusy || _disposed) throw new InvalidOperationException("This view cannot be admitted.");
        _presentationPending = false;
        try { Notify(); } catch { _presentationPending = true; _issuedPinIntent = null; throw; }
    }
    internal void WithdrawUntransferredPresentation(Guid? id, long revision, long generation)
    {
        if (IsBusy || _disposed || DocumentId != id || DurableRevision != revision || _generation != generation)
            throw new InvalidOperationException("A changed core cannot be rolled back as an untransferred view.");
        _presentationPending = true;
        _issuedPinIntent = null;
    }
    /// <summary>Freeze the exact clean owner snapshot after actual close preparation. No
    /// save, ownership or discard is implied. The native preparation keeps this same core
    /// and restores it with AdmitPresentation if external retirement is aborted.</summary>
    internal bool TrySuspendPreparedPresentation(Guid? id, long revision, long generation)
    {
        if (_disposed || _presentationPending || IsBusy || IsDirty || _pending is not null ||
            _operations.CurrentCount != 1 || DocumentId != id || DurableRevision != revision || _generation != generation) return false;
        _presentationPending = true;
        _issuedPinIntent = null;
        try { Notify(); } catch { _presentationPending = false; throw; }
        return true;
    }
    internal void AbandonUnadmittedPresentation()
    {
        if (!_presentationPending || IsBusy || _operations.CurrentCount != 1) throw new InvalidOperationException("An active core cannot be abandoned.");
        InvalidateBoardFind(); InvalidateBoardHistory();
        _issuedPinIntent = null;
        UnbindRichEditor(); _document = null; _disposed = true;
    }
    public Task<HomeCoreOperationResult<Guid>> OpenAsync(Guid id, bool readOnly = false, CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending && _document is not null) return Failure<Guid>("PresentationNotAdmitted", "This prepared view is not active.");
        if (id == Guid.Empty) return Failure<Guid>("InvalidArgument", "Choose a saved notebook.");
        if (!await SaveBeforeLeaving(ct)) return Failed<Guid>();
        var document = await _boards.OpenNotebookAsync(id, ct); ct.ThrowIfCancellationRequested();
        if (document is null) return Failure<Guid>("NotFound", "This Boards notebook could not be found.");
        if (document.Id != id) return Failure<Guid>("DocumentIdMismatch", "The stored identity differs from this notebook link.");
        Attach(document, readOnly);
        IsDirty = !readOnly && (IsDirty || document.Recovery.HasUnsavedRecovery);
        if (IsDirty) ++_generation;
        Status = readOnly ? "Read-only" : IsDirty ? "Recovered notebook; review and save" : "Saved locally";
        return Success(id);
    }, token);
    public Task<HomeCoreOperationResult<Guid>> CreateAsync(string title = "Untitled board", CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending) return Failure<Guid>("PresentationNotAdmitted", "This prepared view is not active.");
        if (!await SaveBeforeLeaving(ct)) return Failed<Guid>();
        _writes.Reset();
        try
        {
            var document = await _boards.CreateNotebookAsync(title, ct);
            var receipt = _writes.Receipt ?? throw new InvalidDataException("The owner returned without a canonical save receipt.");
            Attach(document, false); Acknowledge(receipt); return Success(document.Id);
        }
        catch (Exception error) when (_unknown(error) && _writes.Snapshot is { } snapshot)
        {
            _pending = new(snapshot, snapshot.Version, _generation);
            Attach(snapshot, false); IsDirty = true; throw;
        }
    }, token);
    /// <summary>s8.B.a.i.2 templates: creates a real board pre-populated through
    /// the same owner section/page/block operations as manual authoring.</summary>
    public async Task<HomeCoreOperationResult<Guid>> CreateFromTemplateAsync(string templateId, CancellationToken token = default)
    {
        var (title, sections) = templateId switch
        {
            "lesson" => ("Lesson notes", new[]
            {
                ("Lesson", new[]
                {
                    ("Overview", new[] { "What will be learned in this lesson?" }),
                    ("Content", new[] { "Key ideas and examples." }),
                    ("Questions", new[] { "Check understanding here." })
                })
            }),
            "project" => ("Project plan", new[]
            {
                ("Plan", new[]
                {
                    ("Goals", new[] { "Describe the outcome." }),
                    ("Timeline", new[] { "Milestones and dates." }),
                    ("Tasks", new[] { "Next actions." })
                })
            }),
            "meeting" => ("Meeting notes", new[]
            {
                ("Meeting", new[]
                {
                    ("Agenda", new[] { "Topics to cover." }),
                    ("Notes", new[] { "Discussion notes." }),
                    ("Decisions", new[] { "Decisions and owners." })
                })
            }),
            _ => ((string?)null, Array.Empty<(string, (string, string[])[])>())
        };
        if (title is null) return Failure<Guid>("InvalidArgument", "Choose a known board template.");
        var created = await CreateAsync(title, token);
        if (!created.Succeeded) return created;
        foreach (var (sectionTitle, pages) in sections)
        {
            var section = await AddSectionAsync(sectionTitle, token);
            if (!section.Succeeded) return Failure<Guid>(section.Code, section.Message);
            var firstPage = true;
            foreach (var (pageTitle, paragraphs) in pages)
            {
                // AddSection auto-creates one "New page"; the template's first
                // page reuses it (renamed) instead of leaving a stray page.
                Guid pageId;
                if (firstPage)
                {
                    firstPage = false;
                    var initial = GetDocumentSnapshot()!.Sections
                        .Single(candidate => candidate.Id == section.Value).Pages[0];
                    var renamed = await RenamePageAsync(initial.Id, pageTitle, token);
                    if (!renamed.Succeeded) return Failure<Guid>(renamed.Code, renamed.Message);
                    pageId = initial.Id;
                }
                else
                {
                    var page = await AddPageAsync(section.Value, pageTitle, token);
                    if (!page.Succeeded) return Failure<Guid>(page.Code, page.Message);
                    pageId = page.Value;
                }
                foreach (var text in paragraphs)
                {
                    var added = await AddParagraphAsync(pageId, text, token);
                    if (!added.Succeeded) return Failure<Guid>(added.Code, added.Message);
                }
            }
        }
        var saved = await SaveAsync(token);
        return saved.Succeeded ? created : Failure<Guid>(saved.Code, saved.Message);
    }

    public Task<HomeCoreOperationResult<Guid>> AddSectionAsync(string? title = null, CancellationToken token = default) =>
        Edit((owner, document) => owner.AddSection(document, title).Id, token);
    public Task<HomeCoreOperationResult<Guid>> AddPageAsync(Guid sectionId, string? title = null, CancellationToken token = default) =>
        Edit((owner, document) => owner.AddPage(document, sectionId, title).Id, token);
    public Task<HomeCoreOperationResult<Guid>> AddParagraphAsync(Guid pageId, string text, CancellationToken token = default) =>
        Edit((owner, document) => owner.AddBlock(document, pageId, NotesBlockKind.Paragraph, text).Id, token);
    public Task<HomeCoreOperationResult<bool>> SetEditModeAsync(Guid pageId, BoardsPageEditMode mode, CancellationToken token = default) =>
        Edit((owner, document) => { owner.SetEditMode(document, pageId, mode); return true; }, token);
    public Task<HomeCoreOperationResult<bool>> SetLayoutModeAsync(Guid pageId, BoardsPageLayoutMode mode, CancellationToken token = default) =>
        Edit((owner, document) => { owner.SetLayoutMode(document, pageId, mode); return true; }, token);
    public Task<HomeCoreOperationResult<Guid>> AddCanvasTextAsync(Guid pageId, string text, double x, double y, CancellationToken token = default) =>
        Edit((owner, document) => owner.AddCanvasObject(document, pageId, NotesCanvasObjectKind.Text, text, x, y).Id, token);
    public Task<HomeCoreOperationResult<bool>> MoveCanvasObjectAsync(Guid pageId, Guid objectId, double x, double y, CancellationToken token = default) =>
        Edit((owner, document) => owner.MoveCanvasObject(document, pageId, objectId, x, y), token);
    public Task<HomeCoreOperationResult<bool>> UpdateCanvasTextAsync(Guid pageId, Guid objectId, string text, CancellationToken token = default) =>
        Edit((owner, document) => owner.UpdateCanvasObjectText(document, pageId, objectId, text), token);
    private Task<HomeCoreOperationResult<T>> Edit<T>(Func<IBoardsWorkspaceService, NotesDocument, T> action, CancellationToken token) => Operate(ct =>
    {
        ct.ThrowIfCancellationRequested();
        if (_presentationPending) return Task.FromResult(Failure<T>("PresentationNotAdmitted", "This prepared view is not active."));
        if (_document is null) return Task.FromResult(Failure<T>("NotFound", "Open a notebook first."));
        if (IsHistoryPreview) return Task.FromResult(Failure<T>("HistoryPreview", "Return to the current board before editing."));
        if (IsReadOnly) return Task.FromResult(Failure<T>("PermissionDenied", "This notebook is read-only."));
        if (_pending is not null) return Task.FromResult(Failure<T>("CommitOutcomeUnknown", "Inspect saved state before changing this preserved draft."));
        var candidate = Clone(_document);
        T result;
        try { result = action(_boards, candidate); } // The maintained owner enforces page/layout rules.
        catch (InvalidOperationException) { return Task.FromResult(Failure<T>("OperationDenied", "The owner denied this notebook operation. The draft is preserved.")); }
        if (JsonSerializer.Serialize(candidate, Json) != JsonSerializer.Serialize(_document, Json))
        { Attach(candidate, IsReadOnly); ++_generation; IsDirty = true; Status = "Unsaved changes"; }
        return Task.FromResult(Success(result));
    }, token);
    public Task<HomeCoreOperationResult<bool>> SaveAsync(CancellationToken token = default) => Operate(SaveCore, token);
    /// <summary>s8.B.a.i.5 Save a copy: an independent new board at a new
    /// identity carrying the current (saved-first) content; the current
    /// board, its dirty state and selection are preserved.</summary>
    public Task<HomeCoreOperationResult<Guid>> SaveAsCopyAsync(CancellationToken token = default) =>
        Operate(SaveAsCopyCore, token);

    private async Task<HomeCoreOperationResult<Guid>> SaveAsCopyCore(CancellationToken ct)
    {
        if (_presentationPending) return Failure<Guid>("PresentationNotAdmitted", "This prepared view is not active.");
        if (_pending is not null) return Failure<Guid>("CommitOutcomeUnknown", "Save may already be committed; inspect saved state before copying.");
        if (_document is null) return Failure<Guid>("NotFound", "Open a notebook first.");
        if (IsHistoryPreview) return Failure<Guid>("HistoryPreview", "Return to the current board before saving a copy.");
        if (IsDirty && !(await SaveCore(ct)).Succeeded) return Failed<Guid>();
        var copy = Clone(_document);
        copy.Id = Guid.NewGuid();
        copy.Title = string.IsNullOrWhiteSpace(copy.Title) ? "Untitled board copy" : copy.Title.Trim() + " copy";
        copy.Version = 0;
        _writes.Reset();
        await _boards.SaveAsync(copy, "Saved Boards copy", ct);
        var receipt = _writes.Receipt ?? throw new InvalidDataException("The owner returned without a canonical save receipt.");
        copy.Version = receipt.Version;
        Status = $"Saved a copy · {copy.Title} · the current board is unchanged";
        return Success(copy.Id);
    }
    /// <summary>Native JSON export of the current board (lossless editable
    /// transfer text; the host owns file download/upload).</summary>
    public string? ExportBoardJson()
    {
        if (_document is null) return null;
        try { return JsonSerializer.Serialize(_document, Json); }
        catch (Exception) { return null; }
    }

    /// <summary>Printable HTML export of the current board (host owns
    /// opening/printing the returned document text).</summary>
    public string? ExportBoardHtml()
    {
        if (_document is null) return null;
        static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        var builder = new System.Text.StringBuilder();
        builder.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
            .Append(Escape(_document.Title)).Append("</title></head><body><h1>")
            .Append(Escape(_document.Title)).Append("</h1>");
        foreach (var section in _document.Sections)
        {
            builder.Append("<h2>").Append(Escape(section.Title)).Append("</h2>");
            foreach (var page in section.Pages)
            {
                if (BoardsWorkspaceService.IsPageDeleted(_document, page.Id)) continue;
                builder.Append("<h3>").Append(Escape(page.Title)).Append("</h3>");
                foreach (var block in page.Blocks)
                    if (!string.IsNullOrWhiteSpace(block.PlainText))
                        builder.Append("<p>").Append(Escape(block.PlainText)).Append("</p>");
            }
        }
        return builder.Append("</body></html>").ToString();
    }

    /// <summary>Native JSON import: strict-deserializes a board payload,
    /// remints its notebook identity, saves it through the canonical
    /// owner and switches to it. Invalid payloads write nothing.</summary>
    public Task<HomeCoreOperationResult<Guid>> ImportBoardJsonAsync(string json, CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending) return Failure<Guid>("PresentationNotAdmitted", "This prepared view is not active.");
        NotesDocument imported;
        try
        {
            imported = JsonSerializer.Deserialize<NotesDocument>(json ?? string.Empty, Json)
                ?? throw new InvalidDataException("empty payload");
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return Failure<Guid>("InvalidArgument", "Import needs a native Boards JSON payload.");
        }
        if (imported.Sections is null || imported.Sections.Count == 0)
            return Failure<Guid>("InvalidArgument", "Import needs a board with at least one section.");
        if (!await SaveBeforeLeaving(ct)) return Failed<Guid>();
        imported.Id = Guid.NewGuid();
        imported.Version = 0;
        imported.Recovery = new();
        _writes.Reset();
        await _boards.SaveAsync(imported, "Imported Boards notebook", ct);
        var receipt = _writes.Receipt ?? throw new InvalidDataException("The owner returned without a canonical save receipt.");
        imported.Version = receipt.Version;
        Attach(imported, false);
        Status = $"Imported \u00b7 {imported.Title}";
        return Success(imported.Id);
    }, token);

    /// <summary>s8.B.a.i.5 Save as: writes an independent copy at a new
    /// identity and switches the working board to it (the former board
    /// remains saved under its own identity).</summary>
    public Task<HomeCoreOperationResult<Guid>> SaveAsAsync(CancellationToken token = default) => Operate(async ct =>
    {
        var copy = await SaveAsCopyCore(token).ConfigureAwait(false);
        if (!copy.Succeeded) return copy;
        var loaded = await _boards.OpenNotebookAsync(copy.Value, ct);
        if (loaded is null || loaded.Id != copy.Value)
            return Failure<Guid>("NotFound", "The saved-as board could not be reopened.");
        Attach(loaded, IsReadOnly);
        Status = $"Saved as \u00b7 {loaded.Title}";
        return Success(loaded.Id);
    }, token);

    /// <summary>Host-timer seam: flushes pending edits when dirty. A clean
    /// or unavailable board is a no-op success; an uncertain commit is
    /// never retried automatically (Inspect first).</summary>
    public Task<HomeCoreOperationResult<bool>> AutosaveAsync(CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending || _document is null || IsHistoryPreview) return Success(true);
        if (_pending is not null) return Failure<bool>("CommitOutcomeUnknown", "Autosave skipped: inspect saved state before retrying.");
        if (IsReadOnly || !IsDirty) return Success(true);
        return await SaveCore(ct).ConfigureAwait(false);
    }, token);

    // Board-library metadata is an explicit mutation of this exact already-open
    // Notes notebook. The current page must still be editable; another notebook,
    // prior presentation, read-only page, or unsaved draft is not a pin target.
    private bool CanChangeCurrentBoardPin => _showBoardSettings && !_showPicker && RichEditingPermitted && !IsDirty &&
        _document is { } document && document.Id != Guid.Empty && DurableRevision > 0 &&
        document.Version == DurableRevision && !document.Recovery.HasUnsavedRecovery;

    private bool IsCurrentPinIntent(CurrentBoardPinIntent intent) => CanChangeCurrentBoardPin &&
        ReferenceEquals(_issuedPinIntent, intent) && ReferenceEquals(_document, intent.Document) &&
        DocumentId == intent.DocumentId && ActivePageId == intent.PageId &&
        DurableRevision == intent.Revision && _generation == intent.Generation &&
        _boards.IsPinned(intent.Document) == intent.ObservedPinned;

    private void InvalidateChangedPinIntent()
    {
        if (_issuedPinIntent is { } intent && !IsCurrentPinIntent(intent)) _issuedPinIntent = null;
    }

    private CurrentBoardPinIntent[] ObserveCurrentBoardPinOptions()
    {
        InvalidateChangedPinIntent();
        if (IsBusy || !CanChangeCurrentBoardPin) return [];
        // Keep the same immutable item and key for this exact observation. A
        // replacement/reopening gets a new key, never a retargeted old action.
        var intent = _issuedPinIntent ??= new(_document!, ActivePageId!.Value, DurableRevision, _generation,
            _boards.IsPinned(_document!), _pinIntentScopeKey, checked(++_pinIntentSequence));
        return [intent];
    }

    private string CurrentBoardPinStatus => _document is null ? string.Empty :
        _pending is not null ? "Inspect the saved state before changing the board pin." :
        IsHistoryPreview ? "Return to the current board before changing its pin." :
        IsDirty || _document.Recovery.HasUnsavedRecovery ? "Save the current board before changing its pin." :
        IsBusy ? "Wait for the current board operation to finish." :
        !CanChangeCurrentBoardPin ? "Pin changes require the current saved board in Edit mode." :
        _boards.IsPinned(_document) ? "Pinned board" : "Board not pinned";

    private Task<HomeCoreOperationResult<bool>> ApplyCurrentBoardPinAsync(object? parameter, CancellationToken token) => Operate(async ct =>
    {
        ct.ThrowIfCancellationRequested();
        if (parameter is not CurrentBoardPinIntent intent || !IsCurrentPinIntent(intent))
            return Failure<bool>("StaleBoardPin", "The displayed board pin target changed. Open the current board settings again.");
        // Consume before the one intended edit. SaveCore already owns the exact
        // revision CAS and unknown-outcome disposition; no implicit prior draft
        // save, extra content read, or retry on a different revision.
        _issuedPinIntent = null;
        _boards.SetPinned(intent.Document, intent.DesiredPinned);
        MarkWorkspaceDirty();
        return await SaveCore(ct);
    }, token);

    private sealed class CurrentBoardPinIntent(NotesDocument document, Guid pageId, long revision,
        long generation, bool observedPinned, string scopeKey, long sequence) : ICuiBindingContext
    {
        internal NotesDocument Document { get; } = document;
        internal Guid DocumentId { get; } = document.Id;
        internal Guid PageId { get; } = pageId;
        internal long Revision { get; } = revision;
        internal long Generation { get; } = generation;
        internal bool ObservedPinned { get; } = observedPinned;
        internal bool DesiredPinned => !ObservedPinned;
        private string Key { get; } = scopeKey + "-" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
        private string Label => DesiredPinned ? "Pin board" : "Unpin board";
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch { "Key" => Key, "Label" => Label, _ => null };
            return path is "Key" or "Label";
        }
    }

    private async Task<HomeCoreOperationResult<bool>> SaveCore(CancellationToken ct)
    {
        if (_presentationPending) return Failure<bool>("PresentationNotAdmitted", "This prepared view is not active.");
        if (_pending is not null) return Failure<bool>("CommitOutcomeUnknown", "Save may already be committed; inspect saved state before retrying.");
        if (_document is null) return Failure<bool>("NotFound", "Open a notebook first.");
        if (IsHistoryPreview) return Failure<bool>("HistoryPreview", "Return to the current board before saving.");
        if (IsReadOnly) return Failure<bool>("PermissionDenied", "This notebook is read-only.");
        if (!IsDirty) return Success(true);
        var candidate = Clone(_document); candidate.Version = DurableRevision;
        var intended = Clone(candidate); var generation = _generation;
        _writes.Reset();
        Status = "Saving…";
        Notify();
        try { await _boards.SaveAsync(candidate, "Saved Boards notebook", ct); }
        catch (Exception error) when (_unknown(error)) { _pending = new(intended, DurableRevision, generation); throw; }
        var receipt = _writes.Receipt ?? throw new InvalidDataException("The owner returned without a canonical save receipt.");
        _document.Version = receipt.Version; _document.UpdatedAt = candidate.UpdatedAt; _document.Recovery = candidate.Recovery;
        IsDirty = generation != _generation; Acknowledge(receipt); return Success(true);
    }
    public Task<HomeCoreOperationResult<bool>> InspectDurableStateAsync(CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending) return Failure<bool>("PresentationNotAdmitted", "This prepared view is not active.");
        var pending = _pending; if (pending is null) return Success(true);
        var saved = await _repository.LoadAsync(pending.Snapshot.Id, ct);
        if (saved is not null && saved.Id != pending.Snapshot.Id) return Failure<bool>("DocumentIdMismatch", "The saved identity differs from this draft.");
        if (saved?.Recovery.HasUnsavedRecovery == true) return Failure<bool>("CommitOutcomeUnknown", "A recovery copy cannot confirm the uncertain current commit.");
        if (saved is not null && saved.Version == checked(pending.BaseRevision + 1) && SameContent(saved, pending.Snapshot))
        {
            _document!.Version = saved.Version; _document.UpdatedAt = saved.UpdatedAt; _document.Recovery = saved.Recovery;
            DurableRevision = saved.Version; IsDirty = pending.Generation != _generation; _pending = null;
            Status = IsDirty ? "Saved copy verified; newer edits remain unsaved" : "Saved copy verified"; return Success(true);
        }
        if (saved is null && pending.BaseRevision == 0 || saved?.Version == pending.BaseRevision)
        { _pending = null; Status = "Saved state inspected; draft remains unsaved. Save explicitly to retry."; return Success(true); }
        return Failure<bool>("RevisionConflict", "Stored content differs from the preserved draft; resolve the conflict before saving.");
    }, token);
    public Task<HomeCoreOperationResult<bool>> PrepareToCloseAsync(CancellationToken token = default) => Operate(async ct =>
        await SaveBeforeLeaving(ct) ? Success(true) : Failed<bool>(), token);
    public Task<HomeCoreOperationResult<bool>> CloseAsync(CancellationToken token = default) => Operate(async ct =>
    {
        if (_presentationPending) return Failure<bool>("PresentationNotAdmitted", "This prepared view is not active.");
        if (!await SaveBeforeLeaving(ct)) return Failed<bool>();
        InvalidateBoardFind(); InvalidateBoardHistory();
        UnbindRichEditor(); _document = null; ActivePageId = null; DurableRevision = 0; IsDirty = false; IsReadOnly = false; Status = "Choose a board or create a new one"; return Success(true);
    }, token);
    private async Task<bool> SaveBeforeLeaving(CancellationToken ct)
    {
        if (_pending is not null) { Failure<bool>("CommitOutcomeUnknown", "Inspect saved state before leaving this preserved draft."); return false; }
        if (!IsDirty) return true;
        if (!(await SaveCore(ct)).Succeeded) return false;
        if (!IsDirty) return true;
        Failure<bool>("UnsavedChanges", "Newer changes remain unsaved; save before leaving."); return false;
    }
    private void Attach(NotesDocument document, bool readOnly, bool initializeWithoutNormalization = false)
    {
        InvalidateBoardFind(); InvalidateBoardHistory();
        _issuedPinIntent = null;
        var sameBoard = _document?.Id == document.Id;
        UnbindRichEditor(); _document = document; DurableRevision = document.Version; IsReadOnly = readOnly; IsDirty = false;
        if (!sameBoard || !VisiblePages.Any(page => page.Id == ActivePageId)) ActivePageId = VisiblePages.FirstOrDefault()?.Id;
        BindRichEditor(initializeWithoutNormalization);
    }
    private void Acknowledge(NotesSaveResult receipt)
    {
        if (_document?.Id != receipt.DocumentId) throw new InvalidDataException("The canonical receipt identity differs from this notebook.");
        LastAcknowledgedSave = receipt; DurableRevision = receipt.Version;
        RememberBoard();
        // s8.B.a.viii.1 save-state taxonomy: local canonical acknowledgement.
        Status = IsDirty ? "Saved locally; newer changes remain unsaved" : "Saved locally";
        if (!receipt.VersionHistoryComplete) Status += "; version history needs attention";
        if (!string.IsNullOrWhiteSpace(receipt.PostCommitWarning)) Status += "; " + receipt.PostCommitWarning;
    }
    private async Task<HomeCoreOperationResult<T>> Operate<T>(Func<CancellationToken, Task<HomeCoreOperationResult<T>>> action, CancellationToken token)
    {
        await _operations.WaitAsync(token);
        try { if (_disposed) return Failure<T>("Disposed", "This notebook is closed."); IsBusy = true; ErrorCode = null; Notify(); return await action(token); }
        catch (NotesRevisionConflictException) { return Failure<T>("RevisionConflict", "A newer stored revision exists. The draft is preserved."); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (_pending is not null && _unknown(error)) { return Failure<T>("CommitOutcomeUnknown", "Save may already be committed; inspect saved state before retrying."); }
        catch (UnauthorizedAccessException) { return Failure<T>("PermissionDenied", "The operation is not permitted. The draft is preserved."); }
        catch (ArgumentException) { return Failure<T>("InvalidArgument", "The notebook operation is invalid."); }
        catch (KeyNotFoundException) { return Failure<T>("NotFound", "The requested notebook object is unavailable."); }
        catch (Exception error) when (error is IOException or JsonException) { return Failure<T>("ProviderUnavailable", "The notebook operation could not complete. The draft is preserved."); }
        finally { IsBusy = false; try { Notify(); } finally { _operations.Release(); } }
    }
    public bool TryGetValue(string path, out object? value)
    {
        // Host wording describes the actual same repository location, never a storage guarantee.
        // Browser callers retain their existing browser-data notice; native composition supplies
        // its genuine device-store description without forking the shared CUI workspace.
        if (path == "StorageDetail" && _storageDetail is not null) { value = _storageDetail; return true; }
        if (TryGetHistoryValue(path, out value)) return true;
        if (TryGetFindValue(path, out value)) return true;
        if (TryGetWorkspaceValue(path, out value)) return true;
        value = path switch
        {
            "Title" => _document?.Title ?? "Boards", "Status" => Status, "TransferText" => TransferText,
            "Notebooks" => _notebooks.Where(summary => string.IsNullOrWhiteSpace(_boardSearch) || summary.Title.Contains(_boardSearch, StringComparison.OrdinalIgnoreCase)).Select(summary => new BoardsNotebookRow(summary)).ToArray(),
            "HasUnknownCommitOutcome" => HasUnknownCommitOutcome,
            "CanCreate" => IsActionAvailable("Create") == true, "CanOpen" => IsActionAvailable("Open") == true,
            "CanSave" => IsActionAvailable("Save") == true, "CanSaveAsCopy" => IsActionAvailable("SaveAsCopy") == true, "CanSaveAs" => IsActionAvailable("SaveAs") == true, "CanClose" => IsActionAvailable("Close") == true,
            "CanInspect" => IsActionAvailable("Inspect") == true,
            "CanBold" => IsActionAvailable("Bold") == true, "CanUndo" => IsActionAvailable("Undo") == true,
            "CanRedo" => IsActionAvailable("Redo") == true,
            _ => null
        };
        return path is "Title" or "Status" or "TransferText" or "Notebooks" or "HasUnknownCommitOutcome" or "CanCreate" or "CanOpen" or "CanSave" or "CanSaveAsCopy" or "CanSaveAs" or "CanClose" or "CanInspect" or "CanBold" or "CanUndo" or "CanRedo";
    }
    public bool? IsActionAvailable(string command) => !_disposed && !_presentationPending && !IsBusy &&
        (_pending is null || command is "Inspect" or "Refresh") &&
        (!IsHistoryPreview || IsHistoryPreviewAction(command)) && (command switch
        {
            "Create" or "Open" or "Refresh" => true, "Save" => _document is not null && !IsReadOnly,
            "CreateLessonTemplate" or "CreateProjectTemplate" or "CreateMeetingTemplate" => true,
            "SaveAsCopy" => _document is not null && !IsHistoryPreview,
            "SaveAs" => _document is not null && !IsHistoryPreview,
            "ExportBoardJson" => _document is not null,
            "ExportBoardHtml" => _document is not null,
            "PrintBoard" => _document is not null,
            "ImportBoardJson" => !string.IsNullOrWhiteSpace(TransferText),
            "Close" => _document is not null, "Inspect" => _pending is not null,
            "Bold" => RichEditingPermitted, "Undo" => RichEditingPermitted && _richEditor?.CanUndo == true,
            "Redo" => RichEditingPermitted && _richEditor?.CanRedo == true,
            "ToggleFind" or "FindBoard" or "OpenFindMatch" => _document is not null,
            "ToggleHistory" or "LoadHistory" => _document is not null,
            "PreviewHistory" => _historyRows.Length > 0,
            "SelectHistoryPage" or "CloseHistoryPreview" => IsHistoryPreview,
            "RestoreHistory" => CanRestoreHistoryPreview,
            _ => IsWorkspaceActionAvailable(command)
        });
    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (IsActionAvailable(command) != true) { Failure<bool>("OperationDenied", "This notebook action is unavailable."); Notify(); return; }
        if (await DispatchHistoryAsync(command, parameter, cancellationToken)) return;
        if (await DispatchFindAsync(command, parameter, cancellationToken)) return;
        if (await DispatchWorkspaceAsync(command, parameter, cancellationToken)) return;
        switch (command)
        {
            case "Create": await CreateAsync(token: cancellationToken); break;
            case "CreateLessonTemplate": await CreateFromTemplateAsync("lesson", cancellationToken); Notify(); break;
            case "CreateProjectTemplate": await CreateFromTemplateAsync("project", cancellationToken); Notify(); break;
            case "CreateMeetingTemplate": await CreateFromTemplateAsync("meeting", cancellationToken); Notify(); break;
            case "Open" when parameter is BoardsNotebookRow row && _notebooks.Any(item => item.Id == row.Summary.Id):
                if ((await OpenAsync(row.Summary.Id, token: cancellationToken)).Succeeded) { _showPicker = false; Notify(); } break;
            case "Save": await SaveAsync(cancellationToken); break;
            case "SaveAsCopy": await SaveAsCopyAsync(cancellationToken); Notify(); break;
            case "SaveAs": await SaveAsAsync(cancellationToken); Notify(); break;
            case "ExportBoardJson":
                TransferText = ExportBoardJson() ?? string.Empty;
                Status = TransferText.Length == 0 ? "Nothing to export: open a board first." : "Native JSON export ready in the transfer box.";
                Notify(); break;
            case "ExportBoardHtml":
                TransferText = ExportBoardHtml() ?? string.Empty;
                Status = TransferText.Length == 0 ? "Nothing to export: open a board first." : "Printable HTML ready in the transfer box.";
                Notify(); break;
            case "PrintBoard":
                // i.5 Print: the host owns the actual print surface; Boards
                // supplies the printable HTML document in the transfer box.
                TransferText = ExportBoardHtml() ?? string.Empty;
                Status = TransferText.Length == 0 ? "Nothing to print: open a board first." : "Printable HTML ready in the transfer box; use Print in your browser or host to print it.";
                Notify(); break;
            case "ImportBoardJson":
                await ImportBoardJsonAsync(TransferText, cancellationToken); Notify(); break;
            case "Bold": await BoldRichSelectionAsync(cancellationToken); break;
            case "Undo": await UndoRichTextAsync(cancellationToken); break;
            case "Redo": await RedoRichTextAsync(cancellationToken); break;
            case "Close": await CloseAsync(cancellationToken); break;
            case "Inspect": await InspectDurableStateAsync(cancellationToken); break;
            case "Refresh": await ListAsync(cancellationToken); Notify(); break;
            default: Failure<bool>("InvalidArgument", "Choose a currently listed notebook."); Notify(); break;
        }
    }
    private void Notify()
    {
        InvalidateChangedBoardFind();
        InvalidateChangedBoardHistory();
        InvalidateChangedPinIntent();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    private HomeCoreOperationResult<T> Success<T>(T value) => new(true, "Succeeded", Status, value, Revision: DurableRevision);
    private HomeCoreOperationResult<T> Failed<T>() => new(false, ErrorCode ?? "ProviderUnavailable", Status);
    private HomeCoreOperationResult<T> Failure<T>(string code, string message) { ErrorCode = code; Status = message; return new(false, code, message); }
    private static NotesDocument Clone(NotesDocument document) => JsonSerializer.Deserialize<NotesDocument>(JsonSerializer.Serialize(document, Json), Json)
        ?? throw new InvalidDataException("The canonical notebook snapshot could not be read.");
    private static bool SameContent(NotesDocument first, NotesDocument second)
    {
        static string Content(NotesDocument document) { var copy = Clone(document); copy.Version = 0; copy.UpdatedAt = default; copy.Recovery = new(); return JsonSerializer.Serialize(copy, Json); }
        return Content(first) == Content(second);
    }
    public async ValueTask DisposeAsync()
    {
        await _operations.WaitAsync();
        try { if (_disposed) return; if (IsDirty || _pending is not null) throw new InvalidOperationException("Save or resolve this notebook before disposal."); InvalidateBoardFind(); InvalidateBoardHistory(); _issuedPinIntent = null; UnbindRichEditor(); _document = null; _disposed = true; }
        finally { _operations.Release(); }
    }
    private sealed record PendingCommit(NotesDocument Snapshot, long BaseRevision, long Generation);
    // Transparent observation of the maintained owner's canonical create/save
    // payload and receipt. All eight methods delegate to the injected real backend;
    // this decorator contains no storage, ID generation, schema or CAS substitute.
    private sealed class ObservedNotesRepository(INotesRepository owner) : INotesRepository
    {
        public NotesDocument? Snapshot { get; private set; }
        public NotesSaveResult? Receipt { get; private set; }
        public void Reset() { Snapshot = null; Receipt = null; }
        public async Task<NotesSaveResult> SaveAsync(NotesDocument document, string reason, CancellationToken token)
        { Snapshot = Clone(document); Receipt = await owner.SaveAsync(document, reason, token); return Receipt; }
        public Task<IReadOnlyList<NotesDocumentSummary>> ListAsync(CancellationToken token) => owner.ListAsync(token);
        public Task<NotesDocument?> LoadAsync(Guid id, CancellationToken token) => owner.LoadAsync(id, token);
        public Task DeleteAsync(Guid id, CancellationToken token) => owner.DeleteAsync(id, token);
        public Task<IReadOnlyList<NotesVersionInfo>> GetVersionsAsync(Guid id, CancellationToken token) => owner.GetVersionsAsync(id, token);
        public Task<NotesDocument?> LoadVersionAsync(Guid id, string version, CancellationToken token) => owner.LoadVersionAsync(id, version, token);
        public Task<NotesDocument?> RecoverLatestAsync(Guid id, CancellationToken token) => owner.RecoverLatestAsync(id, token);
        public Task<IReadOnlyList<NotesSearchHit>> SearchAsync(string query, CancellationToken token) => owner.SearchAsync(query, token);
    }
}

public sealed record BoardsNotebookRow(NotesDocumentSummary Summary) : ICuiBindingContext
{
    public bool TryGetValue(string path, out object? value)
    {
        value = path switch { "Id" => Summary.Id, "Title" => Summary.Title, "Version" => Summary.Version,
            "Detail" => $"{Summary.BlockCount} blocks · {Summary.UpdatedAt.ToLocalTime():d MMM, HH:mm}", _ => null };
        return path is "Id" or "Title" or "Version" or "Detail";
    }
}
