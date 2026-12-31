using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Haven.Application;
using Haven.Desktop.Views.Pages.Work;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Services;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Present;

public sealed partial class PresentPage : UserControl, IDisposable
{
    private readonly HavenEventBus _bus;
    private readonly IPresentRepository _repository;
    private readonly IPresentExportService _exporter;
    private readonly PresentHavenScene _route;
    private readonly HavenSceneControl Scene;
    private readonly DispatcherTimer _autosaveTimer;
    private IReadOnlyList<PresentDocumentSummary> _documents = [];
    private int _deckIndex;
    private int _slideIndex;
    private int _saveRunning;
    private long _editGeneration;
    private bool _closePreparing;
    private static readonly JsonSerializerOptions DocumentJson = new(JsonSerializerDefaults.Web);
    private bool _initialized;
    private Exception? _originalInitializationFailure;
    private bool _busy;
    private bool _dirtyFlag;
    // s8.B.c.viii.1 export scope state (set by the Export panel; notes off default).
    private IReadOnlyList<Guid>? _exportSlideIds;
    private bool _exportIncludeNotes;
    private string _exportExtension = ".9to1p";

    /// <summary>
    /// Single dirty transition point. Every assignment routes the header save-state pill
    /// through <see cref="RefreshSaveIndicator"/> so the indicator always reflects the
    /// actual document state rather than a fixed label.
    /// </summary>
    private bool _dirty
    {
        get => _dirtyFlag;
        set
        {
            if (_dirtyFlag == value) return;
            _dirtyFlag = value;
            PublishOriginalPresentSource(() => RefreshSaveIndicator());
        }
    }
    private bool _disposed;

    // Preserve the original public constructor as well as its source-call defaults.
    public PresentPage(HavenEventBus bus, IPresentRepository repository, IPresentExportService exporter, IPresentImportService? importer = null,
        Action<PresentPage>? captureOriginalOwner = null) : this(bus, repository, exporter, importer, captureOriginalOwner, null) { }

    public PresentPage(HavenEventBus bus, IPresentRepository repository, IPresentExportService exporter, IPresentImportService? importer,
        Action<PresentPage>? captureOriginalOwner, HavenOS.Home.Core.HomeProductivityEngine? sharedInkEngine)
    {
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _exporter = exporter ?? throw new ArgumentNullException(nameof(exporter));
        _originalPresentWork = new DesktopOriginalWorkLifetime(StopOriginalPresentSourcesAsync, CleanupOriginalPresentAsync);
        (_actualPresentSources ??= []).Add(this);
        try
        {
            AcquireOriginalPresentSource(() => { captureOriginalOwner?.Invoke(this); return true; });
            _originalPresentWork.DemandAdmission();
            // s8.B.c.viii.2: responsive narrow layout driven by the actual
            // window size (outside render passes, so reparenting is safe).
            SizeChanged += (_, args) =>
            {
                if (_route is null || Scene is null || _disposed || args.NewSize.Width <= 0) return;
                Scene.UpdateScene(() =>
                {
                    // With both wide panels the stage loses 486px. Enter
                    // the existing drawers before the editor/notes become
                    // unusably narrow, including the 760px desktop minimum.
                    _route.ApplyNarrowLayout(args.NewSize.Width < 980);
                    _route.ApplyOmnibarWidth(args.NewSize.Width);
                });
            };
            _route = new PresentHavenScene();
            _sharedInkEngine = sharedInkEngine;
            Scene = new HavenSceneControl(_sharedInkResources, _sharedInkResources) { Name = "Scene" };
            Content = Scene;
            InitializeSharedInkMount();
            InitializeFreehandMount();
            Scene.Root = _route.Root;
            _route.NewDeckRequested += OnNewDeckRequested;
            _route.SaveRequested += OnSaveRequested;
            _route.AddSlideRequested += OnAddSlideRequested; _route.DeleteSlideRequested += OnDeleteSlideRequested;
            _route.DeckTitleChanged += OnDeckTitleChanged; _route.SlideTitleChanged += OnSlideTitleChanged; _route.BodyChanged += OnBodyChanged; _route.NotesChanged += OnNotesChanged;
            InitializePhase2(importer);
            InitializeWorkspace();
            _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _autosaveTimer.Tick += OnAutosaveTick;
            Loaded += OnLoaded; DetachedFromVisualTree += OnDetachedFromVisualTree;
        }
        finally
        {
            _originalPresentConstruction.TrySetResult();
            _actualPresentSources.RemoveAt(_actualPresentSources.Count - 1);
        }
    }

    private PresentDocument? _document;
    // The exact departure/return boundary, not an edit generation. A clean
    // library → deck → library transition must invalidate a prior close fence.
    private long _documentLocationEpoch;

    /// <summary>
    /// Assigning a deck is also the boundary for per-document save evidence: the previous
    /// deck's saved timestamp or failure cannot carry over onto a newly opened document.
    /// </summary>
    public PresentDocument? Document
    {
        get => _document;
        private set
        {
            if (ReferenceEquals(_document, value)) return;
            _documentLocationEpoch = checked(_documentLocationEpoch + 1);
            _document = value;
            _lastSavedAt = null;
            _lastSaveFailure = null;
            LastCompatibilityReport = null;
            PublishOriginalPresentSource(() => RefreshSaveIndicator());
        }
    }
    public bool IsDirty => _dirty;

    private DateTimeOffset? _lastSavedAt;
    private string? _lastSaveFailure;

    /// <summary>
    /// Projects the real save state into the document header. Only a completed repository
    /// save produces "Saved"; failures and pending edits stay visible instead of being
    /// replaced by a reassuring label.
    /// </summary>
    private void RefreshSaveIndicator()
    {
        if (_disposed || _route is null) return;
        if (Document is not { } document) { _route.SetSaveState("none"); return; }
        if (Volatile.Read(ref _saveRunning) != 0) { _route.SetSaveState("saving"); return; }
        if (_lastSaveFailure is not null) { _route.SetSaveState("failed", "Try Save again or save a copy"); return; }
        if (document.Recovery.RecoveredFromBackup) { _route.SetSaveState("recovered"); return; }
        if (_cellDraft is not null) { _route.SetSaveState("unsaved", "Finish editing the cell to save"); return; }
        if (_dirty) { _route.SetSaveState("unsaved", "Autosave is on"); return; }
        if (document.Version < 1) { _route.SetSaveState("unsaved"); return; }
        var saved = _lastSavedAt ?? document.UpdatedAt;
        _route.SetSaveState("saved", $"{saved.LocalDateTime:HH:mm} · Version {document.Version}");
    }
    public PresentCompatibilityReport? LastCompatibilityReport { get; private set; }
    internal PresentHavenScene Route => _route;
    internal HavenSceneControl SceneHost => Scene;
    internal Haven.UI.Components.Page SceneRoot => _route.Root;

    internal event Action<Guid?, string?>? DocumentLocationChanged;

    public Task InitializeAsync(CancellationToken cancellationToken = default) => InitializeDocumentAsync(null, cancellationToken);

    internal Task InitializeDocumentAsync(Guid? target, CancellationToken cancellationToken) => RunOriginalPresentAsync(async () =>
    {
        if (_initialized || _disposed || _closePreparing) return;
        _originalInitializationFailure = null;
        _initialized = true; SetBusy(true);
        try
        {
            await RefreshDocumentsAsync(cancellationToken);
            if (target is { } documentId)
            {
                // Never use IndexOfDocument's first-item fallback for a saved location.
                var index = _documents.ToList().FindIndex(document => document.Id == documentId);
                if (index < 0) throw new FileNotFoundException("This presentation is no longer in your library.");
                await OpenDeckAtAsync(index, cancellationToken, false);
                if (Document?.Id != documentId)
                    throw new FileNotFoundException("The saved presentation is no longer available.");
            }
            else if (_documents.Count == 0) await CreateDeckAsync(cancellationToken);
            else await OpenDeckAtAsync(0, cancellationToken, false);
            StartOriginalPresentAutosave(); PublishOriginalPresentSource(() => _bus.Fire("Present.Opened"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { _initialized = false; throw; }
        catch (Exception ex) { RetainHandledOriginalPresentCause(ex); _originalInitializationFailure = ex; _initialized = false; PublishOriginalPresentSource(() => _route.SetStatus("Couldn’t open local presentations: " + ex.Message)); }
        finally { SetBusy(false); }
    });

    public Task<bool> SaveAsync(string reason = "Manual save", CancellationToken cancellationToken = default) => RunOriginalPresentAsync(async () =>
    {
        if (_disposed) return false;
        // Timer saves defer while a table edit can still be cancelled. Explicit
        // Save, close and navigation settle the live editor before taking a snapshot.
        if (_route.SlideCanvas.IsCellEditing) _route.SlideCanvas.CommitTextEdit();
        if (Document is not { } document || (!_dirty && !document.Recovery.RecoveredFromBackup)) return true;
        if (Interlocked.Exchange(ref _saveRunning, 1) != 0) return false;
        PublishOriginalPresentSource(() => RefreshSaveIndicator());
        try
        {
            if (string.IsNullOrWhiteSpace(document.Title)) document.Title = "Untitled presentation";
            var generation = _editGeneration;
            var snapshot = JsonSerializer.Deserialize<PresentDocument>(
                JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
                ?? throw new InvalidDataException("The presentation could not be snapshotted.");
            var result = await AwaitOriginalPresentSource(() => _repository.SaveAsync(snapshot, reason, cancellationToken));
            if (Document is { } current && current.Id == document.Id)
            {
                current.Version = result.Version;
                current.Recovery = snapshot.Recovery;
                if (snapshot.Metadata.TryGetValue("lastSaveReason", out var savedReason))
                    current.Metadata["lastSaveReason"] = savedReason;
                if (generation == _editGeneration) current.UpdatedAt = snapshot.UpdatedAt;
                _dirty = generation != _editGeneration;
            }
            if (Document?.Id == document.Id) { _lastSavedAt = result.SavedAt; _lastSaveFailure = null; }
            await RefreshDocumentsAsync(cancellationToken);
            if (Document?.Id == document.Id)
            {
                _deckIndex = IndexOfDocument(document.Id);
                // Do not rebuild the editor/thumbnail tree while the user is
                // typing or when newer changes arrived during the save.
                if (_editor?.IsLiveTextEditActive != true && generation == _editGeneration)
                    RenderCurrent();
                PublishOriginalPresentSource(() =>
                {
                    if (_route.StatusText.Content?.StartsWith("Couldn’t save this presentation", StringComparison.Ordinal) == true)
                        _route.SetStatus(string.Empty);
                });
            }
            PublishOriginalPresentSource(() => { RefreshSaveIndicator(); _bus.Fire("Present.Saved"); }); return Document?.Id == document.Id && !_dirty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { RetainHandledOriginalPresentCause(ex); _lastSaveFailure = ex.Message; PublishOriginalPresentSource(() => { _route.SetStatus("Couldn’t save this presentation: " + ex.Message); RefreshSaveIndicator(); }); return false; }
        finally
        {
            Interlocked.Exchange(ref _saveRunning, 0);
            PublishOriginalPresentSource(() => RefreshSaveIndicator());
            RefreshFreehandMount();
        }
    });

    /// <summary>Refuses close over active owner work or edits newer than the saved snapshot.</summary>
    public Task<bool> PrepareToCloseAsync(
        string reason = "Autosave before closing Present", CancellationToken cancellationToken = default) => RunOriginalPresentAsync(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return false;
        if (!_initialized || _originalInitializationFailure is not null)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Finish opening the original Present workspace before closing."));
            return false;
        }
        if (_busy || _closePreparing || Volatile.Read(ref _saveRunning) != 0 || Volatile.Read(ref _activeOriginalPresentBodies) > 1 ||
            _freehandInput?.PendingSubmission is { IsCompleted: false })
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Finish the current Present operation before closing."));
            return false;
        }
        _closePreparing = true; SetBusy(true);
        try
        {
            if (!await SaveAsync(reason, cancellationToken)) return false;
            if (_dirty || Document?.Recovery.RecoveredFromBackup == true)
            {
                PublishOriginalPresentSource(() => _route.SetStatus("Newer changes remain unsaved. Save them before closing."));
                return false;
            }
            return true;
        }
        finally { _closePreparing = false; SetBusy(false); }
    });

    private void OnLoaded(object? sender, RoutedEventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await InitializeAsync(); if (!_disposed) StartOriginalPresentAutosave();
    });
    private void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        PublishOriginalPresentSource(() => _autosaveTimer.Stop()); if (_dirty && Document is not null) await SaveAsync("Autosave on leaving Present");
    });
    private void OnAutosaveTick(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        if (!_disposed && _dirty && !_busy && Document is not null &&
            !_route.SlideCanvas.IsCellEditing) await SaveAsync("Autosave");
    });
    private void OnNewDeckRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(() => CreateDeckAsync(CancellationToken.None), "create a presentation");
    });
    private void OnSaveRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await SaveAsync();
    });
    private void OnAddSlideRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        AddSlide();
    });
    private void OnDeleteSlideRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        DeleteSlide();
    });

    private PresentSlide? CurrentSlide => Document is null || Document.Slides.Count == 0 ? null : Document.Slides[Math.Clamp(_slideIndex, 0, Document.Slides.Count - 1)];
    private void OnDeckTitleChanged(string value) => RunOriginalPresentEvent(() =>
    {
        EditField(() => EditDeckTitle(value));
    });
    private void OnSlideTitleChanged(string value) => RunOriginalPresentEvent(() =>
    {
        EditField(() => EditSlideTitle(value));
    });
    private void OnBodyChanged(string value) => RunOriginalPresentEvent(() =>
    {
        EditField(() => EditBody(value));
    });
    private void OnNotesChanged(string value) => RunOriginalPresentEvent(() =>
    {
        EditField(() => EditNotes(value));
    });

    private void MarkDirty()
    {
        if (Document is null) return; Document.UpdatedAt = DateTimeOffset.UtcNow; ++_editGeneration; _dirty = true;
    }

    private void AddSlide()
    {
        AddSlideWithEditor();
    }

    private void DeleteSlide()
    {
        DeleteSlideWithEditor();
    }

    // s8.B.c.i.4 Save a copy: a new independent presentation at a new identity;
    // the current original (and its dirty state) is preserved.
    private void OnSaveCopyRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(() => SaveCopyAsync(CancellationToken.None), "save a copy of this presentation");
    });

    private async Task SaveCopyAsync(CancellationToken cancellationToken)
    {
        if (Document is not { } document) return;
        var copy = JsonSerializer.Deserialize<PresentDocument>(JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
            ?? throw new InvalidDataException("The presentation could not be copied.");
        copy.Id = Guid.NewGuid();
        copy.Title = string.IsNullOrWhiteSpace(copy.Title) ? "Untitled presentation copy" : copy.Title.Trim() + " copy";
        copy.Version = 0;
        var result = await AwaitOriginalPresentSource(() => _repository.SaveAsync(copy, "Saved a copy", cancellationToken));
        copy.Version = result.Version;
        await RefreshDocumentsAsync(cancellationToken);
        PublishOriginalPresentSource(() => _route.SetStatus($"Saved a copy · {copy.Title} · the original presentation is unchanged."));
        PublishOriginalPresentSource(() => _bus.Fire("Present.Document.CopySaved"));
    }

    // s8.B.c.i.4 Version history inspects the active presentation's saved
    // versions through the version repository the filesystem store provides.
    private void OnVersionHistoryRequested(object? sender, EventArgs e) => ObserveOriginalPresentEvent(async () =>
    {
        await RunBusyAsync(() => ShowVersionHistoryAsync(CancellationToken.None), "show version history");
    });

    private async Task ShowVersionHistoryAsync(CancellationToken cancellationToken)
    {
        if (Document is not { } document) return;
        if (_repository is not IPresentVersionRepository versions)
        {
            PublishOriginalPresentSource(() => _route.SetVersionHistoryLines(["Version history is unavailable: this presentation store does not retain versions."]));
            return;
        }
        var retained = await AwaitOriginalPresentSource(() => versions.ReadVersionsAsync(document.Id, cancellationToken));
        var lines = retained.OrderByDescending(version => version.Version)
            .Select(version => $"Version {version.Version} · {version.Slides.Count} slide(s) · updated {version.UpdatedAt:yyyy-MM-dd HH:mm}")
            .ToArray();
        PublishOriginalPresentSource(() => _route.SetVersionHistoryLines(lines));
    }

    private async Task CreateDeckAsync(CancellationToken cancellationToken)
    {
        if (Document is not null && _dirty && !await SaveAsync("Autosave before creating presentation", cancellationToken)) return;
        var document = PresentDocument.Create("Untitled presentation");
        var result = await AwaitOriginalPresentSource(() => _repository.SaveAsync(document, "Presentation created", cancellationToken)); document.Version = result.Version;
        await RefreshDocumentsAsync(cancellationToken); Document = document; _deckIndex = IndexOfDocument(document.Id); _slideIndex = 0; _dirty = false;
        RenderCurrent(); PublishOriginalPresentSource(() => _route.SetStatus("Created a new local presentation.")); PublishOriginalPresentSource(() => _bus.Fire("Present.Document.Created"));
    }

    private async Task OpenDeckAtAsync(int index, CancellationToken cancellationToken, bool saveBeforeSwitch)
    {
        if (_documents.Count == 0) return;
        if (saveBeforeSwitch && Document is not null && _dirty && !await SaveAsync("Autosave before switching presentation", cancellationToken)) return;
        index = Math.Clamp(index, 0, _documents.Count - 1);
        var loaded = await AwaitOriginalPresentSource(() => _repository.LoadAsync(_documents[index].Id, cancellationToken));
        if (loaded is null) { await RefreshDocumentsAsync(cancellationToken); PublishOriginalPresentSource(() => _route.SetStatus("That local presentation no longer exists.")); return; }
        loaded.Normalize(); Document = loaded; _deckIndex = index; _slideIndex = 0; _dirty = false; RenderCurrent();
        PublishOriginalPresentSource(() => _route.SetStatus(loaded.Recovery.RecoveredFromBackup ? loaded.Recovery.Message : string.Empty)); PublishOriginalPresentSource(() => _bus.Fire("Present.Document.Opened"));
    }

    // viii.1 scope/notes apply to a detached snapshot only; the native
    // document and its notes are never modified by exporting or previewing.
    internal PresentDocument BuildExportSnapshot(PresentDocument document,
        IReadOnlyCollection<Guid>? slideIds, bool includeNotes)
    {
        var snapshot = JsonSerializer.Deserialize<PresentDocument>(
            JsonSerializer.Serialize(document, DocumentJson), DocumentJson)
            ?? throw new InvalidDataException("The presentation could not be snapshotted for export.");
        if (slideIds is not null)
        {
            snapshot.Slides.RemoveAll(slide => !slideIds.Contains(slide.Id));
            snapshot.Normalize();
        }
        if (!includeNotes)
            foreach (var slide in snapshot.Slides) slide.SpeakerNotes = string.Empty;
        return snapshot;
    }

    internal Task<bool> ExportToPathAsync(string destinationPath, CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? slideIds = null, bool includeNotes = true, string? displayName = null) => RunOriginalPresentAsync(async () =>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (Document is not { } document) return false;
        var documentId = document.Id;
        var generation = _editGeneration;
        bool IsOriginalEditor() => ReferenceEquals(Document, document) && document.Id == documentId;
        if ((_dirty || document.Recovery.RecoveredFromBackup) &&
            !await SaveAsync("Save before export", cancellationToken)) return false;
        if (!IsOriginalEditor() || generation != _editGeneration)
        {
            if (IsOriginalEditor()) PublishOriginalPresentSource(() =>
                _route.SetStatus("The presentation changed while preparing the export. Export the current draft again."));
            return false;
        }
        try
        {
            // Preview and format conversion share one detached revision. A later
            // editor change cannot alter either the report or the exported file.
            var snapshot = BuildExportSnapshot(document, slideIds, includeNotes);
            if (slideIds is not null && snapshot.Slides.Count == 0)
            {
                if (IsOriginalEditor()) PublishOriginalPresentSource(() =>
                    _route.SetStatus("Export scope contains no slides; nothing was exported."));
                return false;
            }
            string path;
            PresentCompatibilityReport? report = null;
            var format = OfficeExchange.FormatOf(destinationPath);
            if (OfficeExchange.Supported && format is "pptx" or "odp" or "pdf" or "png")
            {
                var destination = HavenOS.Home.NativeUI.WorkExportDestination.Capture(destinationPath);
                if (_exporter is IPresentReportExportService checker)
                {
                    report = AcquireOriginalPresentSource(() => checker.PreviewExport(snapshot, "export.pptx"))
                        with { Format = "." + format };
                    LastCompatibilityReport = report;
                    if (report.HasBlockingIssues)
                    {
                        PublishOriginalPresentSource(() => _route.SetStatus("Resolve the compatibility issues before exporting."));
                        return false;
                    }
                }
                var first = document.Slides.FindIndex(item => item.Id == snapshot.Slides[0].Id) + 1;
                var last = document.Slides.FindIndex(item => item.Id == snapshot.Slides[^1].Id) + 1;
                var range = slideIds is null ? "All slides" : first == last ? $"Slide {first}" : $"Slides {first}–{last}";
                var scope = $"{range} · {format.ToUpperInvariant()}" + (includeNotes ? " · With speaker notes" : "");
                var request = new OfficeReviewRequest("Present", Path.GetFileName(displayName ?? destinationPath),
                    format, false, scope, PresentExportDetails(report, "." + format),
                    ct => OfficeExchange.PrepareAsync("pptx", (file, token) => _exporter.ExportAsync(snapshot, file, token), ct));
                var decision = await AwaitOriginalPresentSource(() => OfficeReview.ShowAsync(this, request, cancellationToken));
                if (decision is null) { PublishOriginalPresentSource(() => _route.SetStatus("Export cancelled.")); return false; }
                if (!CanAdmitOriginalPresentation || !IsOriginalEditor() || _originalPresentWork.IsRetiring ||
                    generation != _editGeneration || snapshot.Version != document.Version)
                {
                    if (CanAdmitOriginalPresentation) PublishOriginalPresentSource(() =>
                        _route.SetStatus("The presentation changed. Review the new version before exporting."));
                    return false;
                }
                await AwaitOriginalPresentSource(() => destination.CommitAsync(decision.Content, cancellationToken));
                path = displayName ?? destinationPath;
            }
            else if (_exporter is IPresentReportExportService reportExporter)
            {
                report = AcquireOriginalPresentSource(() => reportExporter.PreviewExport(snapshot, destinationPath));
                if (IsOriginalEditor()) LastCompatibilityReport = report;
                if (report.HasBlockingIssues)
                {
                    if (IsOriginalEditor()) PublishOriginalPresentSource(() => _route.SetStatus(
                        "Export blocked by compatibility errors. Remove the unsupported content or select another format."));
                    return false;
                }
                var result = await AwaitOriginalPresentSource(() => reportExporter.ExportWithReportAsync(snapshot, destinationPath, cancellationToken));
                path = result.Path;
                report = result.CompatibilityReport;
            }
            else
            {
                if (IsOriginalEditor()) LastCompatibilityReport = null;
                path = await AwaitOriginalPresentSource(() => _exporter.ExportAsync(snapshot, destinationPath, cancellationToken));
            }
            PublishOriginalPresentSource(() =>
            {
                if (!IsOriginalEditor()) return;
                LastCompatibilityReport = report;
                var status = $"Exported {Path.GetFileName(path)} · {snapshot.Title} v{snapshot.Version}";
                if (report?.Issues.Count > 0)
                    status += $" · {report.Issues.Count} compatibility issue(s): {report.Issues[0].Description}";
                if (generation != _editGeneration || document.Version != snapshot.Version)
                    status += " · The current draft has changed since this export started.";
                _route.SetStatus(status);
            });
            PublishOriginalPresentSource(() => _bus.Fire("Present.Document.Exported"));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            RetainHandledOriginalPresentCause(ex);
            if (IsOriginalEditor()) PublishOriginalPresentSource(() => _route.SetStatus("Couldn’t export this presentation: " + ex.Message));
            return false;
        }
    });

    private async Task PickExportAsync()
    {
        if (Document is not { } document) return;
        var documentId = document.Id;
        bool IsOriginalEditor() => ReferenceEquals(Document, document) && document.Id == documentId;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            { PublishOriginalPresentSource(() => _route.SetStatus("Export isn’t available from this platform surface.")); return; }
            var file = await AwaitOriginalPresentSource(() => top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export presentation",
                SuggestedFileName = SanitizeFileName(document.Title) + _exportExtension,
                DefaultExtension = _exportExtension[1..],
                FileTypeChoices = [new FilePickerFileType(_route.ExportFormatSelect.SelectedItem ?? "Presentation")
                    { Patterns = ["*" + _exportExtension] }],
                ShowOverwritePrompt = true
            }));
            if (file is null) return;
            try
            {
                if (IsOriginalEditor()) await ExportToStorageFileAsync(document, file);
            }
            finally
            {
                try { AcquireOriginalPresentSource(() => { file.Dispose(); return true; }); }
                catch (Exception cause)
                {
                    RetainHandledOriginalPresentCause(cause);
                    if (IsOriginalEditor()) PublishOriginalPresentSource(() =>
                        _route.SetStatus(_route.StatusText.Content + " Selected-file cleanup failed: " + cause.Message));
                }
            }
        }
        catch (Exception cause)
        {
            // Keep the original picker failure in the owner, but do not pass a
            // handled failure to RunBusyAsync's document-agnostic status path.
            RetainHandledOriginalPresentCause(cause);
            if (IsOriginalEditor()) PublishOriginalPresentSource(() =>
                _route.SetStatus("Couldn’t export this presentation: " + cause.Message));
        }
    }

    internal Task<bool> ExportToStorageFileAsync(PresentDocument originalDocument, IStorageFile file) => RunOriginalPresentAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(originalDocument);
        ArgumentNullException.ThrowIfNull(file);
        var documentId = originalDocument.Id;
        bool IsOriginalEditor() => ReferenceEquals(Document, originalDocument) && originalDocument.Id == documentId;
        if (!IsOriginalEditor()) return false;
        string? temporary = null;
        var generation = _editGeneration;
        try
        {
            if (!Path.GetExtension(file.Name).Equals(_exportExtension, StringComparison.OrdinalIgnoreCase))
            {
                PublishOriginalPresentSource(() => _route.SetStatus($"Use a filename ending in {_exportExtension} or choose a different format."));
                return false;
            }
            var localPath = AcquireOriginalPresentSource(file.TryGetLocalPath);
            if (!string.IsNullOrWhiteSpace(localPath)) return await ExportToPathAsync(localPath, default, _exportSlideIds, _exportIncludeNotes);
            var temporaryExtension = _exportExtension;
            temporary = Path.Combine(Path.GetTempPath(), $"haven-present-export-{Guid.NewGuid():N}{temporaryExtension}");
            if (!await ExportToPathAsync(temporary, default, _exportSlideIds, _exportIncludeNotes, file.Name)) return false;
            await UseOriginalPresentStreamAsync(() => File.OpenRead(temporary), source =>
                UseOriginalPresentStreamAsync(() => file.OpenWriteAsync(), async destination =>
                {
                    AcquireOriginalPresentSource(() => { destination.SetLength(0); return true; });
                    await AwaitOriginalPresentSource(() => source.CopyToAsync(destination));
                    await AwaitOriginalPresentSource(() => destination.FlushAsync());
                }));
            if (IsOriginalEditor()) PublishOriginalPresentSource(() => _route.SetStatus("Exported " + file.Name +
                (generation != _editGeneration ? " · The current draft has changed since this export started." : "")));
            return true;
        }
        catch (Exception cause)
        {
            RetainHandledOriginalPresentCause(cause);
            if (IsOriginalEditor()) PublishOriginalPresentSource(() =>
                _route.SetStatus("Couldn’t export this presentation: " + cause.Message));
            return false;
        }
        finally
        {
            if (temporary is not null)
                AcquireOriginalPresentSource(() => { TryDeleteTemporary(temporary, IsOriginalEditor); return true; });
        }
    });

    private void RenderCurrent() => Scene.UpdateScene(RenderCurrentScene);

    private void RenderCurrentScene()
    {
        if (Document is null) return; Document.Normalize(); _slideIndex = Math.Clamp(_slideIndex, 0, Document.Slides.Count - 1);
        if (_editor is null || !ReferenceEquals(_editor.Document, Document)) AttachEditor(Document);
        RefreshSharedInkMount();
        PublishOriginalPresentSource(() => _route.SetDocument(Document, _deckIndex, _documents.Count, _slideIndex)); RenderPhase2();
        PublishOriginalPresentSource(() => _route.SetWorkspaceDocument(Document, _slideIndex));
        PublishOriginalPresentSource(() => _route.SetWorkspaceSelection(Document, _slideIndex, _editor!.Selection.ElementIds));
        PublishSharedInkState(); RefreshFreehandMount();
        PublishOriginalPresentSource(() =>
        {
            RefreshSaveIndicator();
            DocumentLocationChanged?.Invoke(Document.Id, Document.Title);
        });
    }
    private async Task RefreshDocumentsAsync(CancellationToken cancellationToken) => _documents = await AwaitOriginalPresentSource(() => _repository.ListAsync(cancellationToken));
    private int IndexOfDocument(Guid id) { for (var index = 0; index < _documents.Count; index++) if (_documents[index].Id == id) return index; return 0; }
    private Task RunBusyAsync(Func<Task> action, string description) => RunOriginalPresentAsync(async () =>
    {
        if (_busy || _disposed || _closePreparing) return; SetBusy(true);
        try { await action(); } catch (Exception ex) { RetainHandledOriginalPresentCause(ex); PublishOriginalPresentSource(() => _route.SetStatus($"Couldn’t {description}: {ex.Message}")); } finally { SetBusy(false); }
    });
    private void SetBusy(bool busy) { _busy = busy; PublishOriginalPresentSource(() => _route.SetBusy(busy)); PublishOriginalPresentSource(() => _route.SetPhase2Busy(busy)); RefreshFreehandMount(); }
    private static string SanitizeFileName(string title)
    {
        var value = string.IsNullOrWhiteSpace(title) ? "Untitled presentation" : title.Trim(); foreach (var invalid in Path.GetInvalidFileNameChars()) value = value.Replace(invalid, '_'); return value;
    }
    private void TryDeleteTemporary(string path, Func<bool>? mayPublishStatus = null)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RetainHandledOriginalPresentCause(ex);
            if (mayPublishStatus?.Invoke() != false)
                PublishOriginalPresentSource(() => _route.SetStatus(_route.StatusText.Content + " Temporary-file cleanup failed: " + ex.Message));
        }
    }

    public void Dispose() => RequestRetirement();

    private void DisposeOriginalPresentControls()
    {
        if (_route is null) return;
        _route.NewDeckRequested -= OnNewDeckRequested; _route.SaveRequested -= OnSaveRequested;
        _route.AddSlideRequested -= OnAddSlideRequested; _route.DeleteSlideRequested -= OnDeleteSlideRequested;
        _route.DeckTitleChanged -= OnDeckTitleChanged; _route.SlideTitleChanged -= OnSlideTitleChanged; _route.BodyChanged -= OnBodyChanged; _route.NotesChanged -= OnNotesChanged;
        DisposeFreehandMount(); DisposeSharedInkMount(); DisposeWorkspace(); DisposePhase2(); _route.Dispose();
        if (Scene is not null) Scene.Root = null;
    }
}
