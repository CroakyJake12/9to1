using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Work;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>
/// Thin Avalonia backend host for the Haven.UI Write scene and the recovered local document services.
/// </summary>
public sealed partial class WritePage : UserControl, IDisposable, IAsyncDisposable,
    IDesktopOriginalRetirementParticipant, IDesktopOriginalRetirementJoinGuard
{
    private readonly HavenEventBus _bus;
    private readonly INotesRepository _repository;
    private readonly INotesImportExportService _formats;
    private readonly IWriteNativeDocumentPackageStore? _nativePackageStore;
    private readonly WordWriteHavenScene _route;
    private readonly DispatcherTimer _autosaveTimer;
    private readonly Guid? _initialDocumentId;
    private readonly INotesAiService? _ai;
    private readonly IOllamaClient? _aiModels;
    private readonly NotesReadAloudController? _readAloud;
    private CancellationTokenSource _readAloudSessionCts = new();
    private CancellationTokenSource? _aiProposalCts;
    private IReadOnlyList<NotesDocumentSummary> _documents = [];
    private int _documentIndex;
    private int _saveRunning;
    private long _editGeneration;
    private (Guid Document, long Generation)? _invalidForSave;
    private bool _closePreparing;
    private static readonly JsonSerializerOptions DocumentJson = new(JsonSerializerDefaults.Web);
    private bool _initialized;
    private Exception? _originalInitializationFailure;
    private bool _busy;
    private bool _dirty;
    private bool _disposed;
    private readonly IWriteDraftJournal? _draftJournal;
    private readonly string? _templatesDirectory;
    private bool _hasCanonicalSave;
    private string? _canonicalFilePath;
    private long _journalledGeneration = -1;

    public WritePage(
        HavenEventBus bus,
        INotesRepository repository,
        INotesImportExportService formats,
        INotesAttachmentStore? attachments = null,
        Guid? initialDocumentId = null,
        INotesAiService? ai = null,
        IOllamaClient? aiModels = null,
        NotesReadAloudController? readAloud = null,
        IWriteNativeDocumentPackageStore? nativePackageStore = null,
        Action<WritePage>? captureOriginalOwner = null,
        IWriteDraftJournal? draftJournal = null,
        IWriteSpellChecker? spellChecker = null,
        string? templatesDirectory = null)
        : this(null, bus, repository, formats, attachments, initialDocumentId, ai, aiModels, readAloud, nativePackageStore, captureOriginalOwner, draftJournal, spellChecker, templatesDirectory) { }

    /// <summary>The existing live Home engine is borrowed; this page never creates a second registry.</summary>
    public WritePage(
        HavenOS.Home.Core.HomeProductivityEngine? sharedInkEngine,
        HavenEventBus bus,
        INotesRepository repository,
        INotesImportExportService formats,
        INotesAttachmentStore? attachments = null,
        Guid? initialDocumentId = null,
        INotesAiService? ai = null,
        IOllamaClient? aiModels = null,
        NotesReadAloudController? readAloud = null,
        IWriteNativeDocumentPackageStore? nativePackageStore = null,
        Action<WritePage>? captureOriginalOwner = null,
        IWriteDraftJournal? draftJournal = null,
        IWriteSpellChecker? spellChecker = null,
        string? templatesDirectory = null)
    {
        _templatesDirectory = templatesDirectory;
        _draftJournal = draftJournal;
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _formats = formats ?? throw new ArgumentNullException(nameof(formats));
        _nativePackageStore = nativePackageStore;
        _wordAttachments = attachments;
        _initialDocumentId = initialDocumentId;
        _ai = ai;
        _aiModels = aiModels;
        _readAloud = readAloud;
        _sharedInkEngine = sharedInkEngine;
        _work = new(StopOriginalPresentationAsync, CleanupOriginalPresentationAsync);

        var constructorSources = _physicalSources ??= [];
        constructorSources.Add(this);
        try
        {
        InvokePhysicalSource(() => { captureOriginalOwner?.Invoke(this); return true; });
        _work.DemandAdmission();
        _route = new WordWriteHavenScene(OwnOriginalSceneCallback, ScheduleOriginalStats);
        _route.SetSpellChecker(spellChecker);
        Scene = new HavenSceneControl(_images, _sharedInkControls) { Name = "Scene" };
        Content = Scene;
        InitializeSharedInkMount();
        Scene.Root = _route.Root;
        Scene.ContextRequested += OnDocumentContext;
        _route.FocusDocumentRequested += FocusDocument;
        _route.FocusRequested += FocusWriteElement;
        SizeChanged += OnWriteSizeChanged;
        _route.LibraryRequested += OnLibraryRequested;
        _route.DocumentOpenRequested += OnDocumentOpenRequested;
        _route.AiProposalRequested += OnAiProposalRequested;
        _route.AiApplyRequested += OnAiApplyRequested;
        _route.AiRejectRequested += OnAiRejectRequested;
        _route.NewRequested += OnNewRequested;
        _route.OpenRequested += OnOpenRequested;
        _route.ImportRequested += OnImportRequested;
        _route.ExportRequested += OnExportRequested;
        _route.SaveRequested += OnSaveRequested;
        _route.FirstSaveRequested += OnFirstSaveRequested;
        _route.SaveCopyRequested += OnSaveCopyRequested;
        _route.RenameDocumentRequested += OnRenameDocumentRequested;
        _route.DestinationFileRequested += OnDestinationFileRequested;
        _route.PrintRequested += OnPrintRequested;
        _route.VersionsRequested += OnVersionsRequested;
        _route.VersionRestoreRequested += OnVersionRestoreRequested;
        _route.ClipboardTextRequested += OnClipboardTextRequested;
        _route.DocumentSurface.ClipboardRequested += OnDocumentClipboard;
        _route.RecoverDraftRequested += OnRecoverDraftRequested;
        _route.DiscardDraftRequested += OnDiscardDraftRequested;
        _route.SaveTemplateRequested += OnSaveTemplateRequested;
        _route.TemplateRequested += OnTemplateRequested;
        _route.PreviousRequested += OnPreviousRequested;
        _route.NextRequested += OnNextRequested;
        _route.DocumentChanged += OnWordDocumentChanged;
        _route.ImageRequested += OnWordImageRequested;
        _route.ReadAloudRequested += OnReadAloudRequested;
        _route.ReadAloudStopRequested += OnReadAloudStopRequested;
        _route.ReadAloudSkipBackRequested += OnReadAloudSkipBackRequested;
        _route.ReadAloudSkipForwardRequested += OnReadAloudSkipForwardRequested;
        _route.ReadAloudPauseResumeRequested += OnReadAloudPauseResumeRequested;
        if (_readAloud is not null)
        {
            _readAloud.StatusChanged += OnReadAloudStatusChanged;
            _readAloud.ProgressChanged += OnReadAloudProgressChanged;
            _readAloud.IsReadingChanged += OnReadAloudIsReadingChanged;
        }

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _autosaveTimer.Tick += OnAutosaveTick;
        Loaded += OnLoaded;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        _work.DemandAdmission();
        }
        catch
        {
            _work.RequestRetirement();
            throw;
        }
        finally
        {
            _constructionSettled.TrySetResult();
            constructorSources.RemoveAt(constructorSources.Count - 1);
        }
    }

    private void OnWriteSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (_documentBar is not null || _disposed || args.NewSize.Width <= 0 || !args.WidthChanged || _work.IsRetiring) return;
        Scene.UpdateScene(() => _route.ApplyOmnibarWidth(args.NewSize.Width));
    }

    public NotesDocument? Document { get; private set; }
    public bool IsDirty => _dirty;
    /// <summary>True while the open document has never completed a canonical save (s8.B.b.i.2).</summary>
    internal bool IsUnsavedDraft => Document is not null && !_hasCanonicalSave;

    internal WordWriteHavenScene Route => _route;
    internal HavenSceneControl SceneHost => Scene;
    internal Haven.UI.Components.Page SceneRoot => _route.Root;

    // Anchored forms promise an Escape path identical to Cancel (document
    // unchanged). Focus sits in a form field, so the key reaches us on the
    // Avalonia bubble path; dismiss focus-independently like PresentPage.
    // Ctrl+F likewise reaches us here when focus is on toolbar chrome, where
    // the document-surface shortcut never fires.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _route.FormIsOpen)
        {
            _route.CancelForm();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !_route.FormIsOpen)
        {
            _route.RequestFindForm();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    internal event Action<Guid?, string?>? DocumentLocationChanged;

    private (Guid? Id, string? Title)? _publishedLocation;
    private void PublishDocumentLocation()
    {
        if (!CanPublishOriginal || DocumentLocationChanged is null) return;
        var document = Document;
        Guid? id = document is { Version: > 0 } && _hasCanonicalSave && _canonicalFilePath is null ? document.Id : null;
        var title = document is null ? null : string.IsNullOrWhiteSpace(document.Title) ? "Untitled document" : document.Title;
        if (_publishedLocation == (id, title)) return;
        Publish(() =>
        {
            DocumentLocationChanged?.Invoke(id, title);
            _publishedLocation = (id, title);
        });
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        InitializeWorkspaceAsync(null, cancellationToken);

    internal Task InitializeWorkspaceAsync(Guid? target, CancellationToken cancellationToken) =>
        RunOriginalAsync(() => InitializeCoreAsync(cancellationToken, target));

    private async Task InitializeCoreAsync(CancellationToken cancellationToken, Guid? target)
    {
        if (_initialized || _disposed || _closePreparing)
            return;

        _initialized = true;
        _originalInitializationFailure = null;
        SetBusy(true);
        try
        {
            await RefreshDocumentsAsync(cancellationToken);
            if (!CanPublishOriginal) return;
            RefreshTemplates();
            if (!CanPublishOriginal) return;
            // An embedded editor still requires its exact original document.
            // A missing saved tab opens the library with a visible explanation.
            if ((_initialDocumentId ?? target) is { } initialDocumentId)
            {
                if (!await OpenDocumentByIdAsync(initialDocumentId, cancellationToken, saveBeforeSwitch: false))
                {
                    ShowLibrary();
                    Publish(() => _route.SetStatus("This document isn’t in your library. Choose another document or open a file."));
                }
            }
            else
            {
                ShowLibrary();
            }

            await RefreshRecoverableDraftsAsync(cancellationToken);
            if (!CanPublishOriginal) return;
            Publish(_autosaveTimer.Start);
            Publish(() => _bus.Fire("Write.Opened"));
            if (AssistantStartupError is not null)
                Publish(() => _route.SetStatus("The assistant couldn't open. You can still edit and save your document."));

            // Refresh AI models on the UI owner with a bounded timeout so local Write opens immediately offline.
            RunOriginalEvent(async () =>
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                try { await RefreshAiModelsAsync(cts.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Publish(() => _route.SetAiModels([]));
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _initialized = false;
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            _initialized = false;
            _originalInitializationFailure = ex;
            _work.Executing!.Retain(ex);
            Publish(() => _route.SetStatus("Couldn\u2019t open local documents: " + ex.Message));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAiModelsAsync(CancellationToken cancellationToken)
    {
        if (_aiModels is null) { Publish(() => _route.SetAiModels([])); return; }
        try { var models = await _aiModels.GetModelsAsync(cancellationToken); Publish(() => _route.SetAiModels(models.Select(model => model.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray())); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { Publish(() => _route.SetAiModels([])); }
    }

    public Task<bool> SaveAsync(
        string reason = "Manual save",
        CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => SaveCoreAsync(reason, cancellationToken));

    private bool ReadyToSave(NotesDocument snapshot, long generation)
    {
        // A correctable validation issue belongs to the live editor. Do not submit
        // an invalid snapshot to persistent storage on every tick. Real write faults
        // still go through the original operation and shutdown recovery path.
        var result = new NotesDocumentValidator().Validate(snapshot);
        if (result.IsValid)
        {
            _invalidForSave = null;
            return true;
        }
        _invalidForSave = (snapshot.Id, generation);
        var path = result.Issues.FirstOrDefault(issue => issue.IsError)?.Path ?? "";
        var hint = path.Contains(".runs[", StringComparison.Ordinal)
            ? "Check text size and colours, or undo the latest formatting."
            : path.Contains(".table", StringComparison.Ordinal)
                ? "Check the merged cells and row sizes in the table."
                : "Check the latest edit or undo it and save again.";
        Publish(() => _route.SetStatus("Changes are still unsaved. " + hint));
        Publish(() => _route.SetSaveState("Unsaved changes. " + hint));
        return false;
    }

    private async Task<bool> SaveCoreAsync(string reason, CancellationToken cancellationToken)
    {
        if (_disposed) return false;
        if (Document is null) return false;
        if (!_hasCanonicalSave)
        {
            // First save has no destination yet (s8.B.b.i.2/i.4): ask for Name and
            // Destination. Cancelling retains the recoverable draft unchanged.
            Publish(() => _route.ShowFirstSaveForm());
            Publish(() => _route.SetStatus("Choose a name and destination to save this draft."));
            return false;
        }
        if (!_dirty && !Document.Recovery.HasUnsavedRecovery)
            return true;

        if (Interlocked.Exchange(ref _saveRunning, 1) != 0)
            return false;

        try
        {
            var document = Document;
            Publish(() => _route.SetSaveState("Saving…"));
            if (string.IsNullOrWhiteSpace(document.Title))
            {
                document.Title = "Untitled document";
                Publish(() => _route.SetTitleFromModel(document.Title));
            }

            Publish(() => _route.CaptureReadingAnchor());
            var generation = _editGeneration;
            if (_canonicalFilePath is { } filePath)
            {
                var fileSnapshot = JsonSerializer.Deserialize<NotesDocument>(
                    JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
                    ?? throw new InvalidDataException("The Write document could not be snapshotted.");
                if (_nativePackageStore is null)
                {
                    Publish(() => _route.SetStatus("Couldn't save this document: the native package service is not registered. Your draft is retained in recovery."));
                    return false;
                }
                if (!ReadyToSave(fileSnapshot, generation)) return false;
                var packageResult = await ObserveOriginalAsync(() => _nativePackageStore.SaveAsync(fileSnapshot, filePath, cancellationToken));
                if (!packageResult.IsSuccess)
                {
                    Publish(() => _route.SetStatus($"Couldn't save this document ({packageResult.Error?.Code}): {packageResult.Error?.Message} Your changes remain unsaved."));
                    return false;
                }
                if (Document is { } currentFile && currentFile.Id == document.Id)
                {
                    _dirty = generation != _editGeneration;
                    await ClearJournalAsync(document.Id, cancellationToken);
                }
                if (Document?.Id == document.Id)
                {
                    Publish(() => _route.SetStatus(_dirty ? "Newer changes remain unsaved. Save them before closing." : $"Saved to {filePath}"));
                    Publish(() => _route.SetSaveState(_dirty ? "Unsaved changes" : "Saved locally"));
                }
                PublishDocumentLocation();
                Publish(() => _bus.Fire("Write.Saved"));
                return Document is { } remainingFile && remainingFile.Id == document.Id && !_dirty;
            }

            // The repository owns this submitted snapshot. Later retained edits
            // keep their own content and remain dirty against the acknowledged revision.
            var snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The Write document could not be snapshotted.");
            if (!ReadyToSave(snapshot, generation)) return false;
            var result = await ObserveOriginalAsync(() => _repository.SaveAsync(snapshot, reason, cancellationToken));
            if (Document is { } current && current.Id == document.Id)
            {
                current.Version = result.Version;
                current.Recovery = snapshot.Recovery;
                if (generation == _editGeneration) current.UpdatedAt = snapshot.UpdatedAt;
                _dirty = generation != _editGeneration;
            }

            _hasCanonicalSave = true;
            if (Document is { } savedCurrent && savedCurrent.Id == document.Id && !_dirty)
                await ClearJournalAsync(document.Id, cancellationToken);
            if (CanPublishOriginal) await RefreshDocumentsAsync(cancellationToken);
            if (Document?.Id == document.Id)
            {
                _documentIndex = IndexOfDocument(document.Id);
                UpdatePosition();
                PublishDocumentLocation();
                Publish(() => _route.SetStatus(_dirty ? "Newer changes remain unsaved. Save them before closing."
                    : $"Saved locally at {result.SavedAt.LocalDateTime:t} · v{result.Version}"));
                Publish(() => _route.SetSaveState(_dirty ? "Unsaved changes" : $"Saved {result.SavedAt.LocalDateTime:t} · Version {result.Version}"));
            }
            Publish(() => _bus.Fire("Write.Saved"));
            return Document is { } remaining && remaining.Id == document.Id && !_dirty
                && !remaining.Recovery.HasUnsavedRecovery;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            var reasonText = ex switch
            {
                InvalidDataException when ex.Message.Contains(".table", StringComparison.Ordinal) =>
                    "Check the merged cells and row sizes in your table.",
                InvalidDataException => "Check the document contents and try again.",
                UnauthorizedAccessException => "Check your access to the save location.",
                IOException => "Check the save location and available space.",
                _ => "Try saving again or save a copy."
            };
            Publish(() => _route.SetStatus("Couldn’t save the document. " + reasonText));
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _saveRunning, 0);
            if (CanPublishOriginal && _route.SaveStateText.Content == "Saving…")
                Publish(() => _route.SetSaveState("Save failed"));
        }
    }

    /// <summary>
    /// Preserves the current document before a switch: canonical documents save
    /// to their destination; unsaved drafts are journalled to recovery and are
    /// never reported as saved (s8.B.b.i.2, s8.B.b.v.5).
    /// </summary>
    private Task<bool> PreserveCurrentAsync(string reason, CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => PreserveCurrentCoreAsync(reason, cancellationToken));

    private async Task<bool> PreserveCurrentCoreAsync(string reason, CancellationToken cancellationToken)
    {
        if (Document is null) return true;
        if (!_dirty && !Document.Recovery.HasUnsavedRecovery) return true;
        if (_hasCanonicalSave) return await SaveCoreAsync(reason, cancellationToken);
        return await JournalCurrentAsync(cancellationToken);
    }

    private async Task<bool> JournalCurrentAsync(CancellationToken cancellationToken)
    {
        if (Document is null) return true;
        if (_draftJournal is null)
        {
            Publish(() => _route.SetStatus("This draft can't be kept in recovery because no recovery journal is registered. Save it first."));
            return false;
        }
        try
        {
            var generation = _editGeneration;
            var snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(Document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The Write draft could not be snapshotted.");
            Publish(() => _route.CaptureReadingAnchor());
            // Capture writes into the live document; re-snapshot includes it.
            snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(Document, DocumentJson), DocumentJson) ?? snapshot;
            await ObserveOriginalAsync(() => _draftJournal.WriteAsync(snapshot, cancellationToken));
            if (Document?.Id == snapshot.Id && generation == _editGeneration)
            {
                _journalledGeneration = generation;
                Publish(() => _route.SetSaveState("Unsaved draft (recovery copy kept)"));
            }
            return Document?.Id == snapshot.Id;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't keep this draft in recovery: " + ex.Message));
            return false;
        }
    }

    private async Task ClearJournalAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (_draftJournal is null) return;
        try
        {
            await ObserveOriginalAsync(() => _draftJournal.ClearAsync(documentId, cancellationToken));
            _journalledGeneration = -1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Saved successfully; a stale recovery copy is retained rather than dropped.
        }
    }

    private void OnFirstSaveRequested(string name, string? filePath) => RunOriginalEvent(() => OnFirstSaveRequestedCoreAsync(name, filePath));

    private async Task OnFirstSaveRequestedCoreAsync(string name, string? filePath) =>
        await RunBusyAsync(() => ConfirmFirstSaveAsync(name, filePath, CancellationToken.None), "save this document");

    private async Task ConfirmFirstSaveAsync(string name, string? filePath, CancellationToken cancellationToken)
    {
        if (Document is null || _disposed) return;
        if (filePath is not null && _nativePackageStore is null)
        {
            Publish(() => _route.SetStatus("Saving to a .9to1w file is unavailable because the package service is not registered. Your draft is retained."));
            return;
        }
        Document.Title = name.Trim();
        Publish(() => _route.SetTitleFromModel(Document.Title));
        var previousPath = _canonicalFilePath;
        var wasCanonical = _hasCanonicalSave;
        _canonicalFilePath = filePath;
        _hasCanonicalSave = true;
        _dirty = true;
        var reason = wasCanonical ? "Save as" : "First canonical save";
        bool ok;
        try
        {
            ok = await SaveCoreAsync(reason, cancellationToken);
        }
        catch
        {
            ok = false;
        }
        if (!ok)
        {
            _hasCanonicalSave = wasCanonical;
            _canonicalFilePath = previousPath;
            if (Document is { } current && _invalidForSave == (current.Id, _editGeneration)) return;
            Publish(() => _route.SetSaveState("Save failed"));
            Publish(() => _route.SetStatus("Couldn’t save these changes. Try Save again."));
        }
    }

    private void OnSaveCopyRequested(string name, string? filePath) => RunOriginalEvent(() => OnSaveCopyRequestedCoreAsync(name, filePath));

    private async Task OnSaveCopyRequestedCoreAsync(string name, string? filePath) =>
        await RunBusyAsync(() => SaveCopyAsync(name, filePath, CancellationToken.None), "save a copy");

    private async Task SaveCopyAsync(string name, string? filePath, CancellationToken cancellationToken)
    {
        if (Document is null || _disposed) return;
        // A copy captures the current content even if the source is a dirty draft:
        // journal the source first so switching context cannot lose it.
        if (_dirty && !_hasCanonicalSave && !await JournalCurrentAsync(cancellationToken)) return;
        if (!CanPublishOriginal) return;
        var copy = WriteDocumentSession.CloneIndependentCopy(Document);
        copy.Title = name.Trim();
        copy.Recovery = new NotesRecoveryState();
        try
        {
            if (filePath is not null)
            {
                if (_nativePackageStore is null)
                {
                    Publish(() => _route.SetStatus("Save a copy to a .9to1w file is unavailable because the package service is not registered."));
                    return;
                }
                var result = await ObserveOriginalAsync(() => _nativePackageStore.SaveAsync(copy, filePath, cancellationToken));
                if (!result.IsSuccess)
                {
                    Publish(() => _route.SetStatus($"Couldn't save the copy ({result.Error?.Code}): {result.Error?.Message}"));
                    return;
                }
                Publish(() => _route.SetStatus($"Saved a copy as {Path.GetFileName(filePath)}"));
            }
            else
            {
                var result = await ObserveOriginalAsync(() => _repository.SaveAsync(copy, "Saved a copy of " + Document.Title, cancellationToken));
                copy.Version = result.Version;
                await RefreshDocumentsAsync(cancellationToken);
                Publish(() => _route.SetStatus($"Saved an independent copy '{copy.Title}' v{result.Version} to the library. This document is unchanged."));
            }
            Publish(() => _bus.Fire("Write.Document.CopySaved"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't save a copy: " + ex.Message));
        }
    }

    private void OnRenameDocumentRequested(string name) => RunOriginalEvent(() => { OnRenameDocumentRequestedCore(name); return Task.CompletedTask; });

    private void OnRenameDocumentRequestedCore(string name)
    {
        if (Document is null) return;
        // The scene already applied the rename through its editor (one undoable
        // edit); DocumentChanged marked the document dirty. Keep the model and
        // header in step for hosts reading Document directly.
        if (Document.Title != name) Document.Title = name;
        Publish(() => _route.SetTitleFromModel(name));
        Publish(() => _route.SetStatus($"Renamed document to '{name}'."));
    }

    private void OnDestinationFileRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnDestinationFileRequestedCoreAsync());

    private async Task OnDestinationFileRequestedCoreAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            Publish(() => _route.SetStatus("Choosing a file destination isn't available from this platform surface."));
            return;
        }
        var extension = WriteNativeDocumentPackageMetadata.Extension;
        var proposed = SanitizeFileName(_route.ProposedFileName ?? Document?.Title ?? "Untitled document");
        var suggested = proposed.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? proposed : proposed + extension;
        using var documents = await ObserveOriginalAsync(() => top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents));
        if (!CanPublishOriginal || !_route.FormIsOpen) return;
        using var file = await ObserveOriginalAsync(() => top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Write document",
            SuggestedStartLocation = documents,
            SuggestedFileName = suggested,
            FileTypeChoices = [new FilePickerFileType("Write document") { Patterns = ["*" + extension] }],
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true
        }));
        if (!CanPublishOriginal || !_route.FormIsOpen || file is null) return;
        var localPath = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath) || !Path.IsPathFullyQualified(localPath))
            Publish(() => _route.RejectDestinationPath("Choose a local Write file."));
        else if (!Path.GetExtension(localPath).Equals(extension, StringComparison.OrdinalIgnoreCase)
                 || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(localPath).Trim('.', ' '))
                 || Directory.Exists(localPath))
            Publish(() => _route.RejectDestinationPath("Enter a file name ending in .9to1w, such as Notes.9to1w."));
        else if (_canonicalFilePath is not null && Path.GetFullPath(_canonicalFilePath).Equals(Path.GetFullPath(localPath),
                     OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            Publish(() => _route.RejectDestinationPath("This file is already open. Choose a new name or use Save."));
        else
            Publish(() => _route.SetDestinationPath(localPath));
    }

    private void OnPrintRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnPrintRequestedCoreAsync());

    private async Task OnPrintRequestedCoreAsync() =>
        await RunBusyAsync(PrintCurrentAsync, "print this document");

    private async Task PrintCurrentAsync()
    {
        if (Document is null) return;
        if (_dirty && !await PreserveCurrentAsync("Save before printing")) return;
        if (!CanPublishOriginal) return;
        try
        {
            var snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(Document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The Write document could not be snapshotted for printing.");
            await ObserveOriginalAsync(() => _formats.PrintAsync(snapshot, CancellationToken.None));
            Publish(() => _route.SetStatus("Sent to print using the document's page setup."));
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Print failed; your document and settings are unchanged: " + ex.Message));
        }
    }

    private void OnVersionsRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnVersionsRequestedCoreAsync());

    private async Task OnVersionsRequestedCoreAsync() =>
        await RunBusyAsync(LoadVersionsAsync, "load version history");

    private async Task LoadVersionsAsync()
    {
        if (Document is null) return;
        if (!_hasCanonicalSave || _canonicalFilePath is not null)
        {
            Publish(() => _route.SetVersions([]));
            Publish(() => _route.SetStatus("Version history is kept for documents saved in the document library. Save this document to the library first."));
            return;
        }
        try
        {
            var versions = await ObserveOriginalAsync(() => _repository.GetVersionsAsync(Document.Id, CancellationToken.None));
            if (!CanPublishOriginal) return;
            Publish(() => _route.SetVersions(versions));
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't load version history: " + ex.Message));
        }
    }

    private void OnVersionRestoreRequested(string versionId) => RunOriginalEvent(() => OnVersionRestoreRequestedCoreAsync(versionId));

    private async Task OnVersionRestoreRequestedCoreAsync(string versionId) =>
        await RunBusyAsync(() => RestoreVersionAsync(versionId, CancellationToken.None), "restore this version");

    private async Task RestoreVersionAsync(string versionId, CancellationToken cancellationToken)
    {
        if (Document is null) return;
        var documentId = Document.Id;
        try
        {
            var snapshot = await ObserveOriginalAsync(() => _repository.LoadVersionAsync(documentId, versionId, cancellationToken));
            if (!CanPublishOriginal || Document?.Id != documentId) return;
            if (snapshot is null)
            {
                Publish(() => _route.SetStatus("That version no longer exists."));
                return;
            }
            bool restored = false;
            Publish(() => restored = _route.RestoreFromSnapshot(snapshot));
            if (!restored)
            {
                Publish(() => _route.SetStatus("Restore needs Edit mode. Switch to Edit and try again; nothing was changed."));
                return;
            }
            if (await SaveCoreAsync("Restored document revision", cancellationToken))
                Publish(() => _route.SetStatus("Restored version saved as a new revision; later history is retained."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't restore that version: " + ex.Message));
        }
    }

    private void OnClipboardTextRequested(string text) => RunOriginalEvent(() => OnClipboardTextRequestedCoreAsync(text));

    private async Task OnClipboardTextRequestedCoreAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            Publish(() => _route.SetStatus("Copying isn't available from this platform surface."));
            return;
        }
        await ObserveOriginalAsync(() => clipboard.SetTextAsync(text));
    }

    private void OnRecoverDraftRequested(Guid documentId) => RunOriginalEvent(() => OnRecoverDraftRequestedCoreAsync(documentId));

    private async Task OnRecoverDraftRequestedCoreAsync(Guid documentId) =>
        await RunBusyAsync(() => RecoverDraftAsync(documentId, CancellationToken.None), "recover this draft");

    private async Task RecoverDraftAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await StopReadAloudForContextChangeAsync();
        if (!CanPublishOriginal) return;
        if (Document is not null && _dirty && !await PreserveCurrentAsync("Autosave before recovering a draft", cancellationToken)) return;
        if (_draftJournal is null)
        {
            Publish(() => _route.SetStatus("Recovery is unavailable because no recovery journal is registered."));
            return;
        }
        var recovered = await ObserveOriginalAsync(() => _draftJournal.LoadAsync(documentId, cancellationToken));
        if (!CanPublishOriginal) return;
        if (recovered is null)
        {
            Publish(() => _route.SetStatus("That recovered draft no longer exists."));
            await RefreshRecoverableDraftsAsync(cancellationToken);
            return;
        }
        Document = recovered;
        _documentIndex = 0;
        _hasCanonicalSave = false;
        _canonicalFilePath = null;
        _dirty = true;
        _journalledGeneration = _editGeneration;
        Publish(() => PresentDocument(recovered, 0, 0));
        PublishDocumentLocation();
        Publish(() => _route.RestoreReadingAnchor());
        Publish(() => _route.SetSaveState("Unsaved draft (recovery copy kept)"));
        Publish(() => _route.SetStatus($"Recovered draft '{recovered.Title}'. Review it, then Save to choose its name and destination."));
        Publish(() => _bus.Fire("Write.Document.Recovered"));
        await RefreshRecoverableDraftsAsync(cancellationToken);
    }

    private void OnDiscardDraftRequested(Guid documentId) => RunOriginalEvent(() => OnDiscardDraftRequestedCoreAsync(documentId));

    private async Task OnDiscardDraftRequestedCoreAsync(Guid documentId) =>
        await RunBusyAsync(async () =>
        {
            if (_draftJournal is null) return;
            await ObserveOriginalAsync(() => _draftJournal.ClearAsync(documentId, CancellationToken.None));
            if (!CanPublishOriginal) return;
            Publish(() => _route.SetStatus("Discarded that recovered draft."));
            await RefreshRecoverableDraftsAsync(CancellationToken.None);
        }, "discard this draft");

    private void RefreshTemplates()
    {
        if (_templatesDirectory is null || !Directory.Exists(_templatesDirectory))
        {
            Publish(() => _route.SetTemplates([]));
            return;
        }
        try
        {
            var templates = Directory.EnumerateFiles(_templatesDirectory, "*" + WriteNativeDocumentPackageMetadata.Extension)
                .Select(path => (Name: Path.GetFileNameWithoutExtension(path), Path: path))
                .OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Publish(() => _route.SetTemplates(templates));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Publish(() => _route.SetTemplates([]));
        }
    }

    private void OnSaveTemplateRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnSaveTemplateRequestedCoreAsync());

    private async Task OnSaveTemplateRequestedCoreAsync() =>
        await RunBusyAsync(SaveAsTemplateAsync, "save this document as a template");

    private async Task SaveAsTemplateAsync()
    {
        if (Document is null || _disposed) return;
        if (_nativePackageStore is null || _templatesDirectory is null)
        {
            Publish(() => _route.SetStatus("Saving templates is unavailable because the template folder or package service is not registered."));
            return;
        }
        try
        {
            Directory.CreateDirectory(_templatesDirectory);
            var snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(Document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The Write document could not be snapshotted as a template.");
            var destination = Path.Combine(_templatesDirectory, SanitizeFileName(snapshot.Title) + WriteNativeDocumentPackageMetadata.Extension);
            var result = await ObserveOriginalAsync(() => _nativePackageStore.SaveAsync(snapshot, destination, CancellationToken.None));
            if (!result.IsSuccess)
            {
                Publish(() => _route.SetStatus($"Couldn't save the template ({result.Error?.Code}): {result.Error?.Message}"));
                return;
            }
            Publish(() => _route.SetStatus($"Saved template '{snapshot.Title}'. Start it from the Templates section in the library."));
            RefreshTemplates();
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't save the template: " + ex.Message));
        }
    }

    private void OnTemplateRequested(string path) => RunOriginalEvent(() => OnTemplateRequestedCoreAsync(path));

    private async Task OnTemplateRequestedCoreAsync(string path) =>
        await RunBusyAsync(() => OpenTemplateAsync(path, CancellationToken.None), "start a document from this template");

    private async Task OpenTemplateAsync(string path, CancellationToken cancellationToken)
    {
        await StopReadAloudForContextChangeAsync();
        if (!CanPublishOriginal) return;
        if (_nativePackageStore is null)
        {
            Publish(() => _route.SetStatus("Templates are unavailable because the package service is not registered."));
            return;
        }
        if (Document is not null && _dirty && !await PreserveCurrentAsync("Autosave before starting from template", cancellationToken)) return;
        if (!CanPublishOriginal) return;
        var package = await ObserveOriginalAsync(() => _nativePackageStore.OpenAsync(path, cancellationToken));
        if (!package.IsSuccess || package.Value is null)
        {
            Publish(() => _route.SetStatus($"Couldn't open that template ({package.Error?.Code}): {package.Error?.Message} The template file is unchanged."));
            return;
        }
        if (!CanPublishOriginal) return;
        // A template starts a NEW unsaved draft with fresh identities; the template file is never the canonical destination.
        var draft = WriteDocumentSession.CloneIndependentCopy(package.Value);
        Document = draft;
        _documentIndex = 0;
        _hasCanonicalSave = false;
        _canonicalFilePath = null;
        _dirty = false;
        _journalledGeneration = -1;
        Publish(() => PresentDocument(draft, 0, 0));
        PublishDocumentLocation();
        Publish(() => _route.SetSaveState("Unsaved draft"));
        Publish(() => _route.SetStatus($"Started new draft from template '{draft.Title}'. Choose Save to pick its name and destination."));
        Publish(() => _bus.Fire("Write.Document.Created"));
    }

    private async Task RefreshRecoverableDraftsAsync(CancellationToken cancellationToken)
    {
        if (_draftJournal is null || !CanPublishOriginal) return;
        try
        {
            var drafts = await ObserveOriginalAsync(() => _draftJournal.ListAsync(cancellationToken));
            if (!CanPublishOriginal) return;
            var libraryIds = _documents.Select(document => document.Id).ToHashSet();
            var offered = drafts
                .Where(draft => !libraryIds.Contains(draft.Id) && draft.Id != Document?.Id)
                .Select(draft => (draft.Id, draft.Title))
                .ToArray();
            Publish(() => _route.SetRecoverableDrafts(offered));
            RefreshTemplates();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
        }
    }

    /// <summary>Refuses close over active owner work or a draft not acknowledged by storage.</summary>
    public Task<bool> PrepareToCloseAsync(
        string reason = "Autosave before closing Write", CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => PrepareToCloseCoreAsync(reason, cancellationToken));

    private async Task<bool> PrepareToCloseCoreAsync(string reason, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return false;
        if (!_initialized || _originalInitializationFailure is not null || (_initialDocumentId is not null && Document is null))
        {
            Publish(() => _route.SetStatus("Finish opening this Write workspace before closing."));
            return false;
        }
        if (AssistantRunning)
        {
            Publish(() => _route.SetStatus("Wait for the assistant to finish or stop the request before closing."));
            return false;
        }
        if (_busy || _closePreparing || Volatile.Read(ref _saveRunning) != 0)
        {
            Publish(() => _route.SetStatus("Finish the current Write operation before closing."));
            return false;
        }

        _closePreparing = true;
        SetBusy(true);
        try
        {
            await StopReadAloudForContextChangeAsync();
            if (!CanPublishOriginal) return false;
            if (_readAloudStopUnacknowledged || _readAloud?.IsActive == true) return false;
            if (!await PreserveCurrentAsync(reason, cancellationToken)) return false;
            // A title/text edit also schedules an owned statistics update. Await its actual
            // completion before reporting that close is prepared; otherwise the caller's
            // immediate close fence still sees pending work after a successful save.
            var pendingStats = _pendingStatsAction;
            await ObserveOriginalAsync(() => pendingStats.WaitAsync(cancellationToken));
            if (!_hasCanonicalSave && Document is not null)
            {
                // An unsaved draft may close only when its current content is
                // acknowledged by the recovery journal (s8.B.b.v.5); it is
                // offered for recovery beside the last durable revision.
                if (_journalledGeneration != _editGeneration)
                {
                    Publish(() => _route.SetStatus("This draft has newer changes that are not yet in recovery. Save or wait for recovery autosave before closing."));
                    return false;
                }
                Publish(() => _route.SetStatus("Unsaved draft kept in recovery; it will be offered for recovery when Write reopens."));
                return true;
            }
            if (_dirty || Document?.Recovery.HasUnsavedRecovery == true)
            {
                Publish(() => _route.SetStatus("Newer changes remain unsaved. Save them before closing."));
                return false;
            }
            return true;
        }
        finally
        {
            _closePreparing = false;
            SetBusy(false);
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs e) => RunOriginalEvent(() => OnLoadedCoreAsync(sender, e));

    private async Task OnLoadedCoreAsync(object? sender, RoutedEventArgs e)
    {
        await InitializeAsync();
        Publish(_autosaveTimer.Start);
    }

    private void OnDetachedFromVisualTree(
        object? sender,
        Avalonia.VisualTreeAttachmentEventArgs e) => RunOriginalEvent(() => OnDetachedFromVisualTreeCoreAsync(sender, e));

    private async Task OnDetachedFromVisualTreeCoreAsync(
        object? sender,
        Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _autosaveTimer.Stop();
        if (_readAloud is not null && _readAloud.IsActive)
            await StopReadAloudForContextChangeAsync();
        if (_dirty && Document is not null)
            await PreserveCurrentAsync("Autosave on leaving Write");
    }

    private void OnAutosaveTick(object? sender, EventArgs e) => RunOriginalEvent(() => OnAutosaveTickCoreAsync(sender, e));

    private async Task OnAutosaveTickCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed || !_dirty || _busy || Document is null)
            return;

        if (!_hasCanonicalSave)
        {
            if (_journalledGeneration != _editGeneration)
                await JournalCurrentAsync(CancellationToken.None);
            return;
        }

        if (_invalidForSave != (Document.Id, _editGeneration)) await SaveAsync("Autosave");
    }

    private void OnLibraryRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnLibraryRequestedCoreAsync(sender, e));

    private async Task OnLibraryRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(
            () => ShowLibraryAsync(saveBeforeSwitch: true, CancellationToken.None),
            "open the document library");

    private void OnDocumentOpenRequested(Guid documentId) => RunOriginalEvent(() => OnDocumentOpenRequestedCoreAsync(documentId));

    private async Task OnDocumentOpenRequestedCoreAsync(Guid documentId) =>
        await RunBusyAsync(
            async () => { await OpenDocumentByIdAsync(documentId, CancellationToken.None, saveBeforeSwitch: true); },
            "open this document");

    private void OnAiProposalRequested(string instruction, bool allowDocumentContext, string modelName) => RunOriginalEvent(() => OnAiProposalRequestedCoreAsync(instruction, allowDocumentContext, modelName));

    private async Task OnAiProposalRequestedCoreAsync(string instruction, bool allowDocumentContext, string modelName) =>
        await RunBusyAsync(() => ProposeAiAsync(instruction, allowDocumentContext, modelName, CancellationToken.None), "create an AI proposal");

    private async Task ProposeAiAsync(string instruction, bool allowDocumentContext, string modelName, CancellationToken cancellationToken)
    {
        if (Document is null) return;
        if (_ai is null) { Publish(() => _route.SetStatus("AI proposals are unavailable because the Notes AI service is not registered.")); return; }
        if (_route.SharedInkEditor is not { AllowsDirectEdit: true } editor || editor.SelectedBlock is not { } block ||
            editor.TextBlocks().All(b => b.Id != block.Id) || _route.DocumentSurface.GetTarget() is not { Formatted: true } target)
        {
            Publish(() => _route.SetStatus("Select a text passage in Edit mode."));
            return;
        }
        if (editor.DocumentAnchor is { } anchor && anchor.BlockId != editor.DocumentCaret.BlockId)
        {
            Publish(() => _route.SetStatus("For a multi-paragraph change, use Ask AI and choose Edit."));
            return;
        }
        var selection = editor.CommentTarget();
        if (selection is not { } passage || (!editor.HasDocumentSelection && !allowDocumentContext))
        {
            Publish(() => _route.SetStatus("Select text first, or allow full document context to revise the current paragraph."));
            return;
        }
        var source = Document;
        var selectedText = passage.Passage;
        var context = allowDocumentContext ? string.Join("\n", NotesTextStatistics.EnumerateText(source)) : string.Empty;
        var digest = WriteDocumentEditor.PassageDigest(block);
        if (selectedText.Length > 12000 || context.Length > 30000)
        {
            Publish(() => _route.SetStatus("Select a shorter passage or turn off document context to avoid truncating the request."));
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _aiProposalCts, cts);
        if (previous is not null)
        {
            try { await previous.CancelAsync(); } catch (ObjectDisposedException) { }
        }
        try
        {
            var request = new NotesAiProposalRequest(source.Id, block.Id, instruction, selectedText, context, modelName,
                allowDocumentContext, allowDocumentContext ? source.Citations.ToArray() : []);
            var result = await ObserveOriginalAsync(() => _ai.ProposeAsync(request, cts.Token));
            if (!CanPublishOriginal || cts.IsCancellationRequested) return;
            if (!ReferenceEquals(Document, source) || _route.DocumentSurface.GetTarget() != target ||
                WriteDocumentEditor.PassageDigest(block) != digest)
            {
                Publish(() => _route.SetStatus("The document or selection changed. Request a new proposal."));
                return;
            }
            var change = new NotesAiChange
            {
                BlockId = block.Id, SelectionStart = passage.Start, SourceTextDigest = digest,
                Instruction = instruction.Trim(), OriginalContent = selectedText,
                ProposedContent = result.ProposedContent, Explanation = result.Explanation,
                CitationIds = result.CitationIds.ToList(), ProviderId = result.ProviderId, ModelName = result.ModelName,
                Status = NotesAiChangeStatus.Proposed, UserConsentRecorded = true, SentDocumentContext = allowDocumentContext
            };
            source.AiChanges.Add(change); MarkDirty(); Publish(() => _route.SetPendingAiChange(change)); Publish(() => _route.SetStatus("AI proposal ready for review. Nothing has been applied.")); Publish(() => _bus.Fire("Write.Ai.Proposed"));
        }
        catch (OperationCanceledException)
        {
            if (CanPublishOriginal) Publish(() => _route.SetStatus("AI proposal cancelled. Document content was unchanged."));
        }
        finally
        {
            Interlocked.CompareExchange(ref _aiProposalCts, null, cts);
        }
    }

    private void OnAiApplyRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnAiApplyRequestedCoreAsync(sender, e));

    private async Task OnAiApplyRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (await PreserveCurrentAsync("Applied reviewed AI proposal")) { Publish(() => _route.SetStatus(_hasCanonicalSave ? "Reviewed AI proposal applied and saved." : "Reviewed AI proposal applied. The draft is kept in recovery until first save.")); Publish(() => _bus.Fire("Write.Ai.Applied")); }
    }

    private void OnAiRejectRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnAiRejectRequestedCoreAsync(sender, e));

    private async Task OnAiRejectRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (await PreserveCurrentAsync("Rejected AI proposal")) { Publish(() => _route.SetStatus("AI proposal rejected. Document content was unchanged.")); Publish(() => _bus.Fire("Write.Ai.Rejected")); }
    }

    private void OnReadAloudRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnReadAloudRequestedCoreAsync(sender, e));

    private async Task OnReadAloudRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_readAloud is null)
        {
            Publish(() => _route.SetStatus("Read aloud is unavailable because the local speech service is not registered."));
            return;
        }

        if (Document is null)
        {
            Publish(() => _route.SetStatus("Open a document before reading it aloud."));
            return;
        }

        var plainText = string.Join("\n", NotesTextStatistics.EnumerateText(Document));
        if (string.IsNullOrWhiteSpace(plainText))
        {
            Publish(() => _route.SetStatus("This document has no readable text yet."));
            return;
        }

        try
        {
            if (_readAloud.IsActive)
                await StopReadAloudOriginalAsync();
            await ObserveOriginalAsync(() => _readAloudSessionCts.CancelAsync());
            if (!CanPublishOriginal) return;
            _readAloudSessionCts.Dispose();
            _readAloudSessionCts = new CancellationTokenSource();
            await ObserveOriginalAsync(() => _readAloud.SpeakOriginalLongFormAsync(plainText, language: null,
                _readAloudSessionCts.Token, ObserveOriginalAsync, QualifyOriginalSpeechSource));
        }
        catch (ArgumentException ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(ex.Message));
        }
        catch (OperationCanceledException)
        {
            // Page change cancelled this local reading session.
        }
    }

    private void OnReadAloudStopRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnReadAloudStopRequestedCoreAsync(sender, e));

    private async Task OnReadAloudStopRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed || _readAloud is null || !_readAloud.IsActive) return;
        try
        {
            await StopReadAloudOriginalAsync();
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't stop read aloud: " + ex.Message));
        }
    }

    private void OnReadAloudSkipBackRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnReadAloudSkipBackRequestedCoreAsync(sender, e));

    private async Task OnReadAloudSkipBackRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed || _readAloud is null || !_readAloud.IsReading) return;
        try
        {
            await ObserveOriginalAsync(() => _readAloud.SkipBackwardAsync(CancellationToken.None));
        }
        catch (InvalidOperationException ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(ex.Message));
        }
    }

    private void OnReadAloudSkipForwardRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnReadAloudSkipForwardRequestedCoreAsync(sender, e));

    private async Task OnReadAloudSkipForwardRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed || _readAloud is null || !_readAloud.IsReading) return;
        try
        {
            await ObserveOriginalAsync(() => _readAloud.SkipForwardAsync(CancellationToken.None));
        }
        catch (InvalidOperationException ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(ex.Message));
        }
    }

    private void OnReadAloudPauseResumeRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnReadAloudPauseResumeRequestedCoreAsync(sender, e));

    private async Task OnReadAloudPauseResumeRequestedCoreAsync(object? sender, EventArgs e)
    {
        if (_disposed || _readAloud is null || !_readAloud.IsReading) return;
        try
        {
            if (_readAloud.IsPaused)
                await ObserveOriginalAsync(() => _readAloud.ResumeAsync(CancellationToken.None));
            else
                await ObserveOriginalAsync(() => _readAloud.PauseAsync(CancellationToken.None));
        }
        catch (InvalidOperationException ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(ex.Message));
        }
    }

    private void OnReadAloudStatusChanged(object? sender, NotesReadAloudStatus status) =>
        QueueOriginalPublication(() =>
        {
            Publish(() => _route.SetStatus(status.Message));
            RefreshReadAloudRouteState();
        });

    private void OnReadAloudProgressChanged(double progress) =>
        QueueOriginalPublication(RefreshReadAloudRouteState);

    private void OnReadAloudIsReadingChanged(bool isReading) =>
        QueueOriginalPublication(RefreshReadAloudRouteState);

    private void RefreshReadAloudRouteState()
    {
        if (_readAloud is null) return;
        var count = Math.Max(_readAloud.ChunkCount, _readAloud.IsReading ? 1 : 0);
        var index = Math.Clamp(_readAloud.CurrentChunkIndex, 0, Math.Max(0, count - 1));
        var label = !_readAloud.IsReading
            ? string.Empty
            : _readAloud.IsPaused
                ? $"Paused · section {index + 1} of {count}"
                : $"Reading locally · section {index + 1} of {count}";
        Publish(() => _route.SetReadAloudState(_readAloud.IsReading, _readAloud.IsPaused, label));
    }

    private async Task StopReadAloudForContextChangeAsync()
    {
        if (_readAloud is null || !_readAloud.IsActive) return;
        try
        {
            await ObserveOriginalAsync(() => _readAloudSessionCts.CancelAsync());
            await StopReadAloudOriginalAsync();
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn't stop read aloud during the switch: " + ex.Message));
        }
    }

    private void OnNewRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnNewRequestedCoreAsync(sender, e));

    private async Task OnNewRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(
            () => CreateDocumentAsync(CancellationToken.None),
            "create a document");

    private void OnSaveRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnSaveRequestedCoreAsync(sender, e));

    private async Task OnSaveRequestedCoreAsync(object? sender, EventArgs e) => await SaveAsync();

    private void OnPreviousRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnPreviousRequestedCoreAsync(sender, e));

    private async Task OnPreviousRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(() => MoveAsync(-1), "open the previous document");

    private void OnNextRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnNextRequestedCoreAsync(sender, e));

    private async Task OnNextRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(() => MoveAsync(1), "open the next document");

    private void OnOpenRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnOpenRequestedCoreAsync(sender, e));

    private async Task OnOpenRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(PickOpenAsync, "open a Write document");

    private async Task PickOpenAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            Publish(() => _route.SetStatus("Open isn’t available from this platform surface."));
            return;
        }
        using var documents = await ObserveOriginalAsync(() => top.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents));
        if (!CanPublishOriginal) return;
        var files = await ObserveOriginalAsync(() => top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Write document",
            SuggestedStartLocation = documents,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Write documents") { Patterns = OfficeExchange.Available
                ? ["*" + WriteNativeDocumentPackageMetadata.Extension, "*.docx", "*.odt"]
                : ["*" + WriteNativeDocumentPackageMetadata.Extension] }]
        }));
        var file = files.FirstOrDefault();
        if (file is null || !CanPublishOriginal) return;
        var localPath = file.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await OpenFromPathAsync(localPath);
            return;
        }
        var extension = Path.GetExtension(file.Name);
        var temporaryPath = Path.Combine(Path.GetTempPath(), $"haven-write-open-{Guid.NewGuid():N}{extension}");
        try
        {
            {
                var source = await ObserveOriginalAsync(() => file.OpenReadAsync());
                await using var sourceDisposal = OwnOriginalStreamDisposal(source);
                var target = File.Create(temporaryPath);
                await using var targetDisposal = OwnOriginalStreamDisposal(target);
                await ObserveOriginalAsync(() => source.CopyToAsync(target));
            }
            if (OfficeExchange.Supported && OfficeExchange.FormatOf(temporaryPath) is "docx" or "odt")
                await ImportFromPathCoreAsync(temporaryPath, CancellationToken.None, file.Name);
            else await OpenFromPathAsync(temporaryPath);
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn’t open this document: " + ex.Message));
        }
        finally
        {
            if (File.Exists(temporaryPath)) DeleteTemporaryFile(temporaryPath);
        }
    }

    internal Task<bool> OpenFromPathAsync(
        string sourcePath,
        CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => OpenFromPathCoreAsync(sourcePath, cancellationToken));

    private async Task<bool> OpenFromPathCoreAsync(string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (OfficeExchange.Supported && OfficeExchange.FormatOf(sourcePath) is "docx" or "odt")
            return await ImportFromPathCoreAsync(sourcePath, cancellationToken);
        if (!Path.GetExtension(sourcePath).Equals(WriteNativeDocumentPackageMetadata.Extension, StringComparison.OrdinalIgnoreCase))
        {
            Publish(() => _route.SetStatus("Open supports Write .9to1w documents. Use Import for other file formats."));
            return false;
        }
        if (_nativePackageStore is null)
        {
            Publish(() => _route.SetStatus("Opening .9to1w documents is unavailable because the package service is not registered."));
            return false;
        }
        var document = Document;
        var documentId = document?.Id;
        var generation = _editGeneration;
        bool IsOriginalEditor() => ReferenceEquals(Document, document) && Document?.Id == documentId && _editGeneration == generation;
        if (document is not null && (_dirty || document.Recovery.HasUnsavedRecovery) &&
            !await PreserveCurrentAsync("Autosave before open", cancellationToken))
            return false;
        if (!CanPublishOriginal) return false;
        if (!IsOriginalEditor())
        {
            Publish(() => _route.SetStatus("The open document changed before opening another file. Its current content remains open."));
            return false;
        }
        var version = document?.Version;
        bool CanReplaceEditor() => IsOriginalEditor() && Document?.Version == version && !_dirty && Document?.Recovery.HasUnsavedRecovery != true;
        try
        {
            var package = await ObserveOriginalAsync(() => _nativePackageStore.OpenAsync(sourcePath, cancellationToken));
            if (!package.IsSuccess)
            {
                var error = package.Error;
                Publish(() => _route.SetStatus(error is null
                    ? "Couldn’t open this document because the package service returned no document."
                    : $"Couldn’t open this document ({error.Code}): {error.Message}"));
                return false;
            }
            var opened = package.Value ?? throw new InvalidDataException("The native package service returned no document.");
            if (!CanPublishOriginal) return false;
            if (!CanReplaceEditor())
            {
                Publish(() => _route.SetStatus("The open document changed while this file was loading. Its current content remains open; save your changes and retry."));
                return false;
            }
            if (_documents.Any(item => item.Id == opened.Id))
            {
                if (!await OpenDocumentByIdAsync(opened.Id, cancellationToken, saveBeforeSwitch: false)) return false;
                Publish(() => _route.SetStatus($"Opened '{opened.Title}' from the local library."));
                return true;
            }
            opened.Version = 0;
            opened.UpdatedAt = DateTimeOffset.UtcNow;
            opened.Recovery = new NotesRecoveryState();
            opened.Revisions.Add(new NotesRevision
            {
                Kind = NotesRevisionKind.Imported,
                Summary = "Opened " + Path.GetFileName(sourcePath),
                Author = Environment.UserName,
                CreatedAt = opened.UpdatedAt
            });
            var save = await ObserveOriginalAsync(() => _repository.SaveAsync(opened, "Opened " + Path.GetFileName(sourcePath), cancellationToken));
            opened.Version = save.Version;
            await RefreshDocumentsAsync(cancellationToken);
            if (!CanPublishOriginal) return false;
            if (!CanReplaceEditor())
            {
                Publish(() => _route.SetStatus("Opened the document in the library, but the current document changed before it could be shown."));
                return false;
            }
            Document = opened;
            _hasCanonicalSave = true;
            _canonicalFilePath = null;
            _documentIndex = IndexOfDocument(opened.Id);
            _dirty = false;
            Publish(() => PresentDocument(opened, _documentIndex, _documents.Count));
            Publish(() => _route.SetSaveState($"Saved locally · Version {save.Version}"));
            PublishDocumentLocation();
            Publish(() => _route.SetStatus($"Opened {Path.GetFileName(sourcePath)}"));
            Publish(() => _bus.Fire("Write.Document.Opened"));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn’t open this document: " + ex.Message));
            return false;
        }
    }

    private void OnImportRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnImportRequestedCoreAsync(sender, e));

    private async Task OnImportRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(PickImportAsync, "import a document");

    private void OnExportRequested(object? sender, EventArgs e) => RunOriginalEvent(() => OnExportRequestedCoreAsync(sender, e));

    private async Task OnExportRequestedCoreAsync(object? sender, EventArgs e) =>
        await RunBusyAsync(PickExportAsync, "export this document");

    internal Task<bool> ImportFromPathAsync(
        string sourcePath,
        CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => ImportFromPathCoreAsync(sourcePath, cancellationToken));

    private async Task<bool> ImportFromPathCoreAsync(string sourcePath, CancellationToken cancellationToken,
        string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        // Keep the original editor identity across the save preflight as well as
        // conversion. Saving may acknowledge this revision while another editor
        // has already become current.
        var document = Document;
        var documentId = document?.Id;
        var generation = _editGeneration;
        bool IsOriginalEditor() => ReferenceEquals(Document, document)
            && Document?.Id == documentId && _editGeneration == generation;
        if (document is not null && (_dirty || document.Recovery.HasUnsavedRecovery)
            && !await PreserveCurrentAsync("Autosave before import", cancellationToken))
        {
            return false;
        }
        if (!CanPublishOriginal) return false;
        if (!IsOriginalEditor())
        {
            Publish(() => _route.SetStatus("The open document changed before import. Its current content remains open; retry the import when ready."));
            return false;
        }

        var version = document?.Version;
        bool CanReplaceEditor() => IsOriginalEditor() && Document?.Version == version
            && !_dirty && Document?.Recovery.HasUnsavedRecovery != true;
        var nativeCopy = Path.GetExtension(sourcePath).Equals(
            WriteNativeDocumentPackageMetadata.Extension, StringComparison.OrdinalIgnoreCase);
        var fileName = Path.GetFileName(displayName ?? sourcePath);
        var importDescription = (nativeCopy ? "Created native copy from " : "Imported ") + fileName;
        var importedSaved = false;

        try
        {
            NotesDocument imported;
            if (nativeCopy)
            {
                if (_nativePackageStore is null)
                {
                    Publish(() => _route.SetStatus("Native .9to1w import is unavailable because its package service is not registered."));
                    return false;
                }
                var package = await ObserveOriginalAsync(() => _nativePackageStore.OpenAsync(sourcePath, cancellationToken));
                if (!package.IsSuccess)
                {
                    var error = package.Error;
                    if (error is null)
                    {
                        Publish(() => _route.SetStatus("Couldn’t import this document because the package service returned no document."));
                        return false;
                    }
                    Publish(() => _route.SetStatus($"Couldn’t import this document ({error.Code}): {error.Message}"));
                    return false;
                }
                imported = package.Value ?? throw new InvalidDataException("The native package service returned no document.");
                // Import creates a separate native artifact. The package codec and
                // ordinary Open retain the source identity; only this copy gets a
                // new repository identity and starts its own saved revision history.
                imported.Id = Guid.NewGuid();
                imported.Version = 0;
                imported.CreatedAt = DateTimeOffset.UtcNow;
                imported.UpdatedAt = imported.CreatedAt;
                imported.Recovery = new NotesRecoveryState();
                imported.Revisions.Add(new NotesRevision
                {
                    Kind = NotesRevisionKind.Imported,
                    Summary = importDescription,
                    Author = Environment.UserName,
                    CreatedAt = imported.CreatedAt
                });
            }
            else if (OfficeExchange.Supported && OfficeExchange.FormatOf(sourcePath) is "docx" or "odt")
            {
                var request = new OfficeReviewRequest("Write", fileName, OfficeExchange.FormatOf(sourcePath), true,
                    "New document in the Write library",
                    "Text, headings, lists and tables are editable. Page breaks, fonts and headers can change. " +
                    "Pictures, comments, drawings and revision history may be omitted. Keep the original for those details.",
                    ct => OfficeExchange.ReadAsync(sourcePath, ct));
                var choice = await ObserveOriginalAsync(() => OfficeReview.ShowAsync(this, request, cancellationToken));
                if (choice is null) { Publish(() => _route.SetStatus("Import cancelled.")); return false; }
                if (!CanPublishOriginal || !CanReplaceEditor()) return false;
                imported = await ObserveOriginalAsync(() => OfficeExchange.ImportAsync(choice,
                    request.ExchangeFormat, _formats.ImportAsync, cancellationToken));
                imported.Title = choice.Name;
                if (imported.Revisions.LastOrDefault() is { Kind: NotesRevisionKind.Imported } entry)
                    entry.Summary = importDescription;
            }
            else
            {
                imported = await ObserveOriginalAsync(() => _formats.ImportAsync(sourcePath, cancellationToken));
            }
            if (!CanPublishOriginal) return false;
            if (!CanReplaceEditor())
            {
                Publish(() => _route.SetStatus("The open document changed during import. Its current content remains open; save your changes and retry the import."));
                return false;
            }
            var save = await ObserveOriginalAsync(() => _repository.SaveAsync(
                imported,
                importDescription,
                cancellationToken));
            imported.Version = save.Version;
            importedSaved = true;
            if (!CanPublishOriginal) return false;
            await RefreshDocumentsAsync(cancellationToken);
            if (!CanPublishOriginal) return false;
            if (!CanReplaceEditor())
            {
                Publish(() => _route.SetStatus(importDescription
                    + ". Saved locally in the document library; the current document changed and remains open. Save its changes before opening the imported document."));
                return false;
            }
            Document = imported;
            _hasCanonicalSave = true;
            _canonicalFilePath = null;
            _documentIndex = IndexOfDocument(imported.Id);
            _dirty = false;
            Publish(() => PresentDocument(imported, _documentIndex, _documents.Count));
            Publish(() => _route.SetSaveState($"Saved locally · Version {save.Version}"));
            PublishDocumentLocation();
            Publish(() => _route.SetStatus(importDescription));
            Publish(() => _bus.Fire("Write.Document.Imported"));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(importedSaved
                ? "The imported document was saved locally, but could not be opened: " + ex.Message
                : "Couldn’t import this document: " + ex.Message));
            return false;
        }
    }

    internal Task<bool> ExportToPathAsync(
        string destinationPath,
        CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => ExportToPathCoreAsync(destinationPath, cancellationToken));

    private async Task<bool> ExportToPathCoreAsync(string destinationPath, CancellationToken cancellationToken,
        string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var document = Document;
        if (document is null)
            return false;

        var documentId = document.Id;
        var generation = _editGeneration;
        if ((_dirty || document.Recovery.HasUnsavedRecovery)
            && !await PreserveCurrentAsync("Save before export", cancellationToken))
            return false;
        if (!CanPublishOriginal) return false;
        if (!ReferenceEquals(Document, document) || Document?.Id != documentId || generation != _editGeneration)
        {
            Publish(() => _route.SetStatus("The open document changed before export. Retry the export from the document you want to save."));
            return false;
        }

        try
        {
            // Exporters may await fonts, media or their destination before reading
            // more content. Their content and metadata must describe one revision.
            var snapshot = JsonSerializer.Deserialize<NotesDocument>(
                JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The Write document could not be snapshotted for export.");
            if (Path.GetExtension(destinationPath).Equals(WriteNativeDocumentPackageMetadata.Extension, StringComparison.OrdinalIgnoreCase))
            {
                if (_nativePackageStore is null)
                {
                    Publish(() => _route.SetStatus("Native .9to1w export is unavailable because its package service is not registered."));
                    return false;
                }
                var package = await ObserveOriginalAsync(() => _nativePackageStore.SaveAsync(snapshot, destinationPath, cancellationToken));
                if (!package.IsSuccess)
                {
                    var error = package.Error;
                    if (error is null)
                    {
                        Publish(() => _route.SetStatus("Couldn’t export this document because the package service returned no saved path."));
                        return false;
                    }
                    Publish(() => _route.SetStatus($"Couldn’t export this document ({error.Code}): {error.Message}"));
                    return false;
                }
            }
            else if (OfficeExchange.Supported && OfficeExchange.FormatOf(destinationPath) is "docx" or "odt" or "pdf")
            {
                var target = HavenOS.Home.NativeUI.WorkExportDestination.Capture(destinationPath);
                var format = OfficeExchange.FormatOf(destinationPath);
                var request = new OfficeReviewRequest("Write", Path.GetFileName(displayName ?? destinationPath), format, false,
                    $"Whole document · {format.ToUpperInvariant()}", OfficeExchange.WriteDetails(snapshot, format),
                    ct => OfficeExchange.PrepareAsync("docx", (path, token) => _formats.ExportAsync(snapshot, path, token), ct));
                var choice = await ObserveOriginalAsync(() => OfficeReview.ShowAsync(this, request, cancellationToken));
                if (choice is null) { Publish(() => _route.SetStatus("Export cancelled.")); return false; }
                if (!CanPublishOriginal || !ReferenceEquals(Document, document) || generation != _editGeneration ||
                    document.Version != snapshot.Version)
                { Publish(() => _route.SetStatus("The document changed. Review the new version before exporting.")); return false; }
                await ObserveOriginalAsync(() => target.CommitAsync(choice.Content, cancellationToken));
            }
            else
            {
                await ObserveOriginalAsync(() => _formats.ExportAsync(snapshot, destinationPath, cancellationToken));
            }
            var changed = !ReferenceEquals(Document, document) || Document?.Id != documentId
                || generation != _editGeneration || document.Version != snapshot.Version;
            Publish(() => _route.SetStatus(BuildExportStatus(displayName ?? destinationPath)
                + $" · {snapshot.Title} v{snapshot.Version}"
                + (changed ? " · The current document has changed since this export started." : string.Empty)));
            Publish(() => _bus.Fire("Write.Document.Exported"));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus("Couldn\u2019t export this document: " + ex.Message));
            return false;
        }
    }

    private async Task PickImportAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            Publish(() => _route.SetStatus("Import isn\u2019t available from this platform surface."));
            return;
        }

        var files = await ObserveOriginalAsync(() => top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Create native copy",
            AllowMultiple = false,
            FileTypeFilter = BuildFileTypes(GetImportExtensions())
        }));
        var file = files.FirstOrDefault();
        if (file is null || !CanPublishOriginal)
            return;

        var localPath = file.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await ImportFromPathAsync(localPath);
            return;
        }

        var extension = Path.GetExtension(file.Name);
        var temporaryPath = Path.Combine(
            Path.GetTempPath(),
            $"haven-write-import-{Guid.NewGuid():N}{extension}");
        try
        {
            {
                var source = await ObserveOriginalAsync(() => file.OpenReadAsync());
                await using var sourceDisposal = OwnOriginalStreamDisposal(source);
                var destination = File.Create(temporaryPath);
                await using var destinationDisposal = OwnOriginalStreamDisposal(destination);
                await ObserveOriginalAsync(() => source.CopyToAsync(destination));
            }

            await ImportFromPathCoreAsync(temporaryPath, CancellationToken.None, file.Name);
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task PickExportAsync()
    {
        if (Document is null)
            return;

        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null)
        {
            Publish(() => _route.SetStatus("Export isn\u2019t available from this platform surface."));
            return;
        }

        var exportExtensions = GetExportExtensions();
        var defaultExtension = (_nativePackageStore is not null ? WriteNativeDocumentPackageMetadata.Extension : null)
            ?? exportExtensions
            .FirstOrDefault(extension => extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            ?? exportExtensions.FirstOrDefault()
            ?? ".haven-notes.json";
        var file = await ObserveOriginalAsync(() => top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Write document",
            SuggestedFileName = SanitizeFileName(Document.Title) + defaultExtension,
            DefaultExtension = defaultExtension.TrimStart('.'),
            FileTypeChoices = BuildFileTypes(exportExtensions),
            ShowOverwritePrompt = true
        }));
        if (file is null || !CanPublishOriginal)
            return;

        var localPath = file.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await ExportToPathAsync(localPath);
            return;
        }

        var selectedExtension = Path.GetExtension(file.Name);
        if (string.IsNullOrWhiteSpace(selectedExtension))
            selectedExtension = defaultExtension;
        var temporaryPath = Path.Combine(
            Path.GetTempPath(),
            $"haven-write-export-{Guid.NewGuid():N}{selectedExtension}");
        try
        {
            if (!await ExportToPathCoreAsync(temporaryPath, CancellationToken.None, file.Name))
                return;

            var source = File.OpenRead(temporaryPath);
            await using var sourceDisposal = OwnOriginalStreamDisposal(source);
            var destination = await ObserveOriginalAsync(() => file.OpenWriteAsync());
            await using var destinationDisposal = OwnOriginalStreamDisposal(destination);
            destination.SetLength(0);
            await ObserveOriginalAsync(() => source.CopyToAsync(destination));
            await ObserveOriginalAsync(() => destination.FlushAsync());
            Publish(() => _route.SetStatus(BuildExportStatus(file.Name)));
        }
        finally
        {
            DeleteTemporaryFile(temporaryPath);
        }
    }

    private static string BuildExportStatus(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(path);
        var native = extension.Equals(WriteNativeDocumentPackageMetadata.Extension, StringComparison.OrdinalIgnoreCase)
                     || extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
                     || path.EndsWith(".haven-notes.json", StringComparison.OrdinalIgnoreCase);
        return native
            ? "Exported " + name
            : "Exported " + name + " · Your original remains editable.";
    }

    private static IReadOnlyList<FilePickerFileType> BuildFileTypes(
        IReadOnlyCollection<string> extensions) =>
        extensions
            .Where(extension => !string.IsNullOrWhiteSpace(extension))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(extension => new FilePickerFileType(
                extension.TrimStart('.').ToUpperInvariant() + " document")
            {
                Patterns = ["*" + extension]
            })
            .ToArray();

    private IReadOnlyCollection<string> GetImportExtensions() =>
        _nativePackageStore is null
            ? _formats.ImportExtensions
            : _formats.ImportExtensions.Append(WriteNativeDocumentPackageMetadata.Extension)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private IReadOnlyCollection<string> GetExportExtensions() =>
        _nativePackageStore is null
            ? _formats.ExportExtensions
            : _formats.ExportExtensions.Append(WriteNativeDocumentPackageMetadata.Extension)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string SanitizeFileName(string title)
    {
        var value = string.IsNullOrWhiteSpace(title) ? "Untitled document" : title.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            value = value.Replace(invalid, '_');
        return value;
    }

    private void DeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus(_route.StatusText.Content + " Temporary-file cleanup failed: " + ex.Message));
        }
    }

    private void OnTitleChanged(string title)
    {
        if (Document is null || Document.Title == title)
            return;

        Document.Title = title;
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (!CanPublishOriginal || Document is null)
            return;

        Document.UpdatedAt = DateTimeOffset.UtcNow;
        ++_editGeneration;
        _dirty = true;
        if (_hasCanonicalSave)
        {
            Publish(() => _route.SetStatus("Unsaved changes · autosave is on"));
            Publish(() => _route.SetSaveState("Unsaved changes"));
        }
        else
        {
            Publish(() => _route.SetStatus("Unsaved draft · recovery autosave is on"));
            Publish(() => _route.SetSaveState("Unsaved draft"));
        }
    }


    private async Task<bool> OpenDocumentByIdAsync(Guid documentId, CancellationToken cancellationToken, bool saveBeforeSwitch)
    {
        var index = -1;
        for (var i = 0; i < _documents.Count; i++) if (_documents[i].Id == documentId) { index = i; break; }
        if (index < 0) { Publish(() => _route.SetStatus("That local document no longer exists.")); return false; }
        await OpenDocumentAtAsync(index, cancellationToken, saveBeforeSwitch);
        return Document?.Id == documentId;
    }

    private async Task ShowLibraryAsync(bool saveBeforeSwitch, CancellationToken cancellationToken)
    {
        await StopReadAloudForContextChangeAsync();
        if (!CanPublishOriginal) return;
        if (saveBeforeSwitch && Document is not null && _dirty && !await PreserveCurrentAsync("Autosave before opening document library", cancellationToken)) return;
        await RefreshDocumentsAsync(cancellationToken);
        ShowLibrary();
        await RefreshRecoverableDraftsAsync(cancellationToken);
    }

    private void ShowLibrary()
    {
        if (!CanPublishOriginal) return;
        Document = null; _dirty = false; _documentIndex = 0; _hasCanonicalSave = false; _canonicalFilePath = null;
        Publish(() => { _images.SetOwner(null); _route.SetLibrary(_documents); });
        Publish(() => _route.SetStatus(string.Empty));
        PublishDocumentLocation();
        Publish(() => _bus.Fire("Write.Library.Opened"));
    }

    private async Task MoveAsync(int offset)
    {
        if (_documents.Count <= 1)
            return;

        var next = (_documentIndex + offset + _documents.Count) % _documents.Count;
        await OpenDocumentAtAsync(next, CancellationToken.None, saveBeforeSwitch: true);
    }

    public Task<bool> OpenDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        RunOriginalAsync(() => OpenDocumentCoreAsync(documentId, cancellationToken));

    private async Task<bool> OpenDocumentCoreAsync(Guid documentId, CancellationToken cancellationToken)
    {
        if (_disposed || _closePreparing) return false;
        await InitializeAsync(cancellationToken);
        if (!CanPublishOriginal) return false;
        await RefreshDocumentsAsync(cancellationToken);
        if (!CanPublishOriginal) return false;
        var index = -1;
        for (var candidate = 0; candidate < _documents.Count; candidate++)
        {
            if (_documents[candidate].Id != documentId) continue;
            index = candidate;
            break;
        }

        if (index < 0)
        {
            Publish(() => _route.SetStatus("That local document no longer exists."));
            return false;
        }

        await OpenDocumentAtAsync(index, cancellationToken, saveBeforeSwitch: true);
        return Document?.Id == documentId;
    }

    private async Task CreateDocumentAsync(CancellationToken cancellationToken)
    {
        await StopReadAloudForContextChangeAsync();
        if (!CanPublishOriginal) return;
        if (Document is not null && _dirty
            && !await PreserveCurrentAsync("Autosave before creating document", cancellationToken))
        {
            return;
        }

        // Blank draft (s8.B.b.i.2): nothing is canonically saved at creation. The
        // document opens in Continuous view as an unsaved draft kept only in the
        // recovery journal until the first Save establishes a destination.
        var document = NotesDocument.Create("Untitled document");
        WriteDocumentViewMapping.Apply(document, WriteDocumentView.Continuous);
        Document = document;
        _documentIndex = 0;
        _hasCanonicalSave = false;
        _canonicalFilePath = null;
        _dirty = false;
        _journalledGeneration = -1;
        Publish(() => PresentDocument(document, 0, 0));
        PublishDocumentLocation();
        Publish(() => _route.SetSaveState("Unsaved draft"));
        Publish(() => _route.SetStatus("New draft · Save to choose a destination."));
        Publish(() => _bus.Fire("Write.Document.Created"));
    }

    private async Task OpenDocumentAtAsync(
        int index,
        CancellationToken cancellationToken,
        bool saveBeforeSwitch)
    {
        await StopReadAloudForContextChangeAsync();
        if (!CanPublishOriginal) return;
        if (_documents.Count == 0)
            return;

        if (saveBeforeSwitch
            && Document is not null
            && _dirty
            && !await PreserveCurrentAsync("Autosave before switching document", cancellationToken))
        {
            return;
        }

        index = Math.Clamp(index, 0, _documents.Count - 1);
        var loaded = await ObserveOriginalAsync(() => _repository.LoadAsync(_documents[index].Id, cancellationToken));
        if (!CanPublishOriginal) return;
        if (loaded is null)
        {
            await RefreshDocumentsAsync(cancellationToken);
            Publish(() => _route.SetStatus("That local document no longer exists."));
            return;
        }

        Document = loaded;
        _documentIndex = index;
        _dirty = false;
        _hasCanonicalSave = true;
        _canonicalFilePath = null;
        Publish(() => PresentDocument(loaded, index, _documents.Count));
        PublishDocumentLocation();
        Publish(() => _route.RestoreReadingAnchor());
        Publish(() => _route.SetSaveState(loaded.Recovery.HasUnsavedRecovery ? "Recovered draft" : $"Saved locally · Version {loaded.Version}"));
        Publish(() => _route.SetStatus(
            loaded.Recovery.HasUnsavedRecovery
                ? "Recovered the last valid local version. Review it, then save to confirm recovery."
                : "Saved locally · autosave is on"));
        Publish(() => _bus.Fire("Write.Document.Opened"));
    }

    private async Task RefreshDocumentsAsync(CancellationToken cancellationToken)
    {
        var documents = await ObserveOriginalAsync(() => _repository.ListAsync(cancellationToken));
        if (CanPublishOriginal) _documents = documents;
    }

    private int IndexOfDocument(Guid id)
    {
        for (var index = 0; index < _documents.Count; index++)
        {
            if (_documents[index].Id == id)
                return index;
        }

        return 0;
    }

    private void UpdatePosition()
    {
        if (Document is null)
            return;

        Publish(() => _route.DocumentPositionText.Content = _documents.Count == 0
            ? "Local document"
            : $"{_documentIndex + 1} of {_documents.Count} · v{Document.Version}");
    }

    private Task RunBusyAsync(Func<Task> action, string description) =>
        RunOriginalAsync(() => RunBusyCoreAsync(action, description));

    private async Task RunBusyCoreAsync(Func<Task> action, string description)
    {
        if (_busy || _disposed || _closePreparing)
            return;

        SetBusy(true);
        try
        {
            await ObserveOriginalAsync(action);
        }
        catch (Exception ex)
        {
            _work.Executing?.Retain(ex);
            Publish(() => _route.SetStatus($"Couldn\u2019t {description}: {ex.Message}"));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Publish(() => _route.SetBusy(busy));
    }

    private void DetachOriginalCallbacks()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_autosaveTimer is not null)
        {
            _autosaveTimer.Stop();
            _autosaveTimer.Tick -= OnAutosaveTick;
        }
        Loaded -= OnLoaded;
        SizeChanged -= OnWriteSizeChanged;
        DetachedFromVisualTree -= OnDetachedFromVisualTree;
        if (_route is null) return;
        _route.LibraryRequested -= OnLibraryRequested;
        _route.DocumentOpenRequested -= OnDocumentOpenRequested;
        _route.AiProposalRequested -= OnAiProposalRequested;
        _route.AiApplyRequested -= OnAiApplyRequested;
        _route.AiRejectRequested -= OnAiRejectRequested;
        _route.NewRequested -= OnNewRequested;
        _route.OpenRequested -= OnOpenRequested;
        _route.ImportRequested -= OnImportRequested;
        _route.ExportRequested -= OnExportRequested;
        _route.SaveRequested -= OnSaveRequested;
        _route.FirstSaveRequested -= OnFirstSaveRequested;
        _route.SaveCopyRequested -= OnSaveCopyRequested;
        _route.RenameDocumentRequested -= OnRenameDocumentRequested;
        _route.DestinationFileRequested -= OnDestinationFileRequested;
        _route.PrintRequested -= OnPrintRequested;
        _route.VersionsRequested -= OnVersionsRequested;
        _route.VersionRestoreRequested -= OnVersionRestoreRequested;
        _route.ClipboardTextRequested -= OnClipboardTextRequested;
        _route.DocumentSurface.ClipboardRequested -= OnDocumentClipboard;
        Scene.ContextRequested -= OnDocumentContext;
        _route.FocusDocumentRequested -= FocusDocument;
        _route.FocusRequested -= FocusWriteElement;
        _route.RecoverDraftRequested -= OnRecoverDraftRequested;
        _route.DiscardDraftRequested -= OnDiscardDraftRequested;
        _route.SaveTemplateRequested -= OnSaveTemplateRequested;
        _route.TemplateRequested -= OnTemplateRequested;
        _route.PreviousRequested -= OnPreviousRequested;
        _route.NextRequested -= OnNextRequested;
        _route.DocumentChanged -= OnWordDocumentChanged;
        _route.ImageRequested -= OnWordImageRequested;
        _route.ReadAloudRequested -= OnReadAloudRequested;
        _route.ReadAloudStopRequested -= OnReadAloudStopRequested;
        _route.ReadAloudSkipBackRequested -= OnReadAloudSkipBackRequested;
        _route.ReadAloudSkipForwardRequested -= OnReadAloudSkipForwardRequested;
        _route.ReadAloudPauseResumeRequested -= OnReadAloudPauseResumeRequested;
        if (_readAloud is not null)
        {
            _readAloud.StatusChanged -= OnReadAloudStatusChanged;
            _readAloud.ProgressChanged -= OnReadAloudProgressChanged;
            _readAloud.IsReadingChanged -= OnReadAloudIsReadingChanged;
        }
        _route.TitleChanged -= OnTitleChanged;
    }
}
