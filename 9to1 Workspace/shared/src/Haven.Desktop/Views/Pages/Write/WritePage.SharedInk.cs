using System.Text.Json;
using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;

using Haven.UI;
using Haven.UI.Components;
using HavenOS.Apps.Canvas;
using HavenOS.Home.Core;

namespace Haven.Desktop.Views.Pages.Write;

public sealed partial class WritePage
{
    private readonly HomeProductivityEngine? _sharedInkEngine;
    private readonly HavenSceneControl Scene;
    private readonly WriteInkControls _sharedInkControls = new();
    private readonly Dictionary<Guid, WriteInkEntry> _sharedInkEntries = [];
    private readonly List<Task> _sharedInkRetirements = [];
    private readonly HashSet<Task> _sharedInkSubmissions = [];
    private WriteDocumentEditor? _sharedInkOwner;
    private long _sharedInkSelectionEpoch;
    private bool _refreshingSharedInk, _sharedInkMountInitialized;
    private CanvasRnoteInkStyle _sharedInkStyle = CanvasRnoteInkStyle.Default with { Color = "#FF246BCE" };
    private bool _sharedInkEraseMode;
    private CuiControlLoader? _sharedInkToolsLoader;
    private Control? _sharedInkToolsRoot;
    private WriteSharedInkBindings? _sharedInkToolBindings;
    internal Exception? LastSharedInkError { get; private set; }
    /// <summary>Current Home schema/handler compatibility only; native pen availability still
    /// requires the real input probe. The borrowed engine itself is never exposed or replaced.</summary>
    public HomeProductivityCompatibility? SharedDrawingCompatibility =>
        _sharedInkEngine?.GetCompatibility("write", "development", ["drawing.ink"]);


    private sealed record WriteInkEntry(WriteDocumentEditor Owner, HavenElement Host, CanvasSharedInkInput Input, bool Page);

    private void InitializeSharedInkMount()
    {
        _sharedInkMountInitialized = true;
        _route.ConfigureSharedInk(SharedDrawingCompatibility?.Compatible == true);
        _route.DrawingRequested += OnDrawingRequested;
        _route.PageDrawingRequested += OnPageDrawingRequested;
        _route.PresentationChanged += OnInkPresentationChanged;
        _route.DocumentSurface.SharedInkIsMounted = id => _sharedInkEntries.TryGetValue(id, out var entry)
            && (entry.Input.CanDraw || entry.Input.PendingSubmission is { IsCompleted: false });
        Scene.LayoutUpdated += UpdateSharedInkGeometry;
        InitializeSharedInkTools();
    }

    private void OnPageDrawingRequested(object? sender, EventArgs args) => OwnOriginalSceneCallback(() =>
    {
        if (_route.PageDrawingId != null) { StopInk(); return; }
        if (_sharedInkEngine == null || !CanEditSharedInk || _route.SharedInkEditor is not { } editor) return;
        var pages = editor.Document.Sections.SelectMany(section => section.Pages)
            .Where(p => editor.PageScopeId == null || p.Id == editor.PageScopeId).ToArray();
        var page = pages.FirstOrDefault(p => p.Blocks.Any(b => b.Id == editor.SelectedBlockId)) ?? pages.FirstOrDefault();
        if (page == null) return;
        _sharedInkEraseMode = false;
        _sharedInkStyle = _sharedInkStyle with { Kind = CanvasRnoteInkKind.Solid, Opacity = 1 };
        _route.SetPageDrawing(page.Id);
        PublishSharedInkStyle();
        if (!_sharedInkEntries.TryGetValue(page.Id, out var entry) || !entry.Page || !entry.Input.CanDraw)
        {
            var reason = entry is null ? "This page is unavailable for drawing." : DrawingStatus(entry.Input);
            StopInk();
            _route.SetStatus(reason);
            return;
        }
        _route.SetStatus("Draw directly on the page. Choose Done to type.");
    });

    private void StopInk()
    {
        if (_route.PageDrawingId is { } id && _sharedInkEntries.TryGetValue(id, out var entry))
            entry.Input.IsHitTestVisible = false;
        _route.SetPageDrawing(null);
        Scene.FocusElement(_route.DocumentSurface);
    }

    private CanvasSharedInkOwnerSnapshot? CapturePageOwner(WriteDocumentEditor editor, Guid id)
    {
        if (!CanPublishOriginal || _closePreparing || !ReferenceEquals(editor, _route.SharedInkEditor)
            || !ReferenceEquals(editor.Document, Document) || editor.CapturePageSharedInk(id) is not { } page) return null;
        return new(InkContext(editor), page.LayerId,
            $"page:{id:N}:{_editGeneration}:{page.Epoch}:{page.MetadataEpoch}:{_sharedInkSelectionEpoch}:{page.Selection}", page.Bundles)
        {
            LogicalWidth = page.Width, LogicalHeight = page.Height
        };
    }

    private async Task<CanvasSharedInkCommitResult> CommitPageInkAsync(WriteDocumentEditor editor, Guid id,
        CanvasSharedInkStrokeRequest request, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        bool Current() => CanEditSharedInk && _route.PageDrawingId == id &&
            CapturePageOwner(editor, id) is { } live && CanvasSharedInkStrokeFactory.SameOwner(live, request.Expected);
        if (_sharedInkEngine is not { } engine || !Current() || editor.CapturePageSharedInk(id) is not { } expected)
            return new(false, "StalePage", "The page changed. No ink was added.");

        var original = request.Expected;
        var proposed = request.ReplacementBundles ?? [.. original.Bundles, request.Bundle];
        IReadOnlyList<JsonElement> Validate(IReadOnlyList<JsonElement> source)
        {
            var captured = source.Select(bundle => CanvasSharedInkStrokeFactory.CaptureBundle(engine, original.Context, bundle)).ToArray();
            if (request.Erasure is { } erase)
            {
                var verified = CanvasSharedInkStrokeFactory.CaptureWholeErase(engine, original, erase.Samples, erase.Width).ReplacementBundles!;
                if (request.Bundle.ValueKind != JsonValueKind.Undefined || verified.Count != captured.Length ||
                    !verified.Zip(captured).All(pair => JsonElement.DeepEquals(pair.First, pair.Second)))
                    throw new InvalidDataException("The erasure changed before the page was updated.");
            }
            else if (request.ReplacementBundles != null || captured.Length != original.Bundles.Count + 1 ||
                !original.Bundles.Zip(captured).All(pair => JsonElement.DeepEquals(pair.First, pair.Second)))
                throw new InvalidDataException("A stroke may only be appended to the original page layer.");

            var pages = editor.Document.Sections.SelectMany(section => section.Pages).ToArray();
            var others = pages.SelectMany(page => page.Blocks).SelectMany(block => block.SharedProductivityBundles ?? [])
                .Concat(NotesSharedInkLayer.ReadAll(editor.Document).Where(layer => layer.PageId != id).SelectMany(layer => layer.Bundles));
            var reserved = pages.Select(page => page.Id).Concat(pages.SelectMany(page => page.Blocks).Select(block => block.Id))
                .Concat(pages.SelectMany(page => page.CanvasObjects).Select(item => item.Id))
                .Concat(editor.Document.Sections.Select(section => section.Id)).Append(original.LayerId).Append(editor.Document.Id).ToHashSet();
            var strokes = captured.SelectMany(bundle => engine.ParseBundle(bundle.GetRawText()).Objects).ToArray();
            if (strokes.Any(value => ReadCapturedStroke(value).LayerId != original.LayerId) ||
                others.SelectMany(bundle => engine.ParseBundle(bundle.GetRawText()).Objects).Concat(strokes).Any(value => !reserved.Add(value.ObjectId)))
                throw new InvalidDataException("The drawing contains an ambiguous stroke or belongs to a different layer.");
            // The shared input already prepared the donor raster. Validate the
            // final bundle limits and exact document owner before committing.
            _ = CanvasSharedInkStrokeFactory.Snapshot(engine, original with { Bundles = captured });
            token.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException("The drawing changed during preparation.");
            return captured;
        }
        if (!editor.ReplacePageSharedInk(expected, proposed, Validate))
            return new(false, "StaleDrawing", "The original page changed. No strokes were changed.");
        // Unsaved documents already use Write's recovery journal. Do not open
        // a naming dialog on the first stroke or call a draft a saved file.
        if (!_hasCanonicalSave)
            return new(true, "Draft", "Drawing added to this draft. Save to choose a destination.");
        var saved = await SaveAsync("Page drawing", CancellationToken.None);
        return saved ? new(true, "Saved", "Drawing saved.")
            : new(false, "UnsavedDrawing", "The drawing remains in this draft. Save it before closing.");
    }

    private void OnDrawingRequested(object? sender, EventArgs args) => RunOriginalEvent(async () =>
    {
        if (_sharedInkEngine is null || !CanEditSharedInk || _route.SharedInkEditor is not { } editor) return;
        var generation = _editGeneration;
        var epoch = _sharedInkSelectionEpoch;
        var context = InkContext(editor);
        // A real donor/raster/materializer probe is required before a blank drawing is inserted.
        // This transient layer never becomes canonical data and contains no saved sample stroke.
        var snapshot = new CanvasSharedInkOwnerSnapshot(context, Guid.NewGuid(), "insertion-probe", []);
        using (var probe = new CanvasSharedInkInput(_sharedInkEngine, () => snapshot,
            (_, _) => ValueTask.FromResult(new CanvasSharedInkCommitResult(false, "ProbeOnly", "No document mutation is allowed."))))
        {
            if (!probe.Refresh())
            {
                LastSharedInkError = probe.LastError; _route.SetStatus(DrawingStatus(probe)); return;
            }
        }
        if (!CanEditSharedInk || !ReferenceEquals(editor, _route.SharedInkEditor)
            || generation != _editGeneration || epoch != _sharedInkSelectionEpoch) return;
        if (!_route.InsertSharedInkDrawing()) return;
        await SaveAsync("Inserted shared drawing");
    });

    // Keep the actual native exception in LastSharedInkError; the status bar is
    // a short user-facing message, not a place for a full loader search trace.
    private static string DrawingStatus(CanvasSharedInkInput input) => input.LastError is DllNotFoundException
        ? "Drawing is unavailable: the native drawing library could not be loaded."
        : input.Status;

    private bool CanEditSharedInk => CanPublishOriginal && _route.CanDraw && !_busy && !_closePreparing && Document is not null
        && Volatile.Read(ref _saveRunning) == 0;

    private static HomeProductivityContext InkContext(WriteDocumentEditor editor) =>
        new("write", editor.Document.Id.ToString("D"), editor.Document.Version, [],
            new HashSet<string>(StringComparer.Ordinal) { "drawing.ink" });

    private CanvasSharedInkOwnerSnapshot? CaptureInkOwner(WriteDocumentEditor editor, Guid blockId)
    {
        if (!CanPublishOriginal || _closePreparing || !ReferenceEquals(editor, _route.SharedInkEditor)
            || !ReferenceEquals(editor.Document, Document) || editor.CaptureSharedInk(blockId) is not { } captured) return null;
        return new(InkContext(editor), blockId,
            $"{_editGeneration}:{captured.Epoch}:{_sharedInkSelectionEpoch}:{captured.Selection}",
            captured.Bundles);
    }

    private void OnInkPresentationChanged(object? sender, EventArgs args)
    {
        checked { ++_sharedInkSelectionEpoch; }
        RefreshSharedInkMount(); _sharedInkToolBindings?.Notify();
    }

    private void RefreshSharedInkMount()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!CanPublishOriginal || _refreshingSharedInk) return;
        _refreshingSharedInk = true;
        try
        {
            var editor = _route.SharedInkEditor;
            if (!ReferenceEquals(editor, _sharedInkOwner))
            {
                foreach (var entry in _sharedInkEntries.Values) RetireInkEntry(entry);
                _sharedInkEntries.Clear(); _sharedInkOwner = editor;
            }
            var wanted = editor?.Blocks().Where(block => block.SharedProductivityBundles is not null)
                .OrderBy(block => block.Id == editor.SelectedBlockId ? 0 : 1).Take(32).Select(block => block.Id).ToHashSet() ?? [];
            var pages = new HashSet<Guid>();
            if (editor != null)
            {
                foreach (var page in editor.Document.Sections.SelectMany(section => section.Pages))
                {
                    if (editor.PageScopeId is { } scope && page.Id != scope ||
                        page.Id != _route.PageDrawingId && !page.CanvasObjects.Any(item =>
                            WriteDocumentEditor.IsPageInkLayer(editor.Document, page, item))) continue;
                    if (page.Id == Guid.Empty || !pages.Add(page.Id) || !wanted.Add(page.Id))
                    {
                        _route.SetStatus("Two drawing targets share an identity. The original ink was preserved.");
                        pages.Remove(page.Id); wanted.Remove(page.Id);
                    }
                }
            }
            foreach (var id in _sharedInkEntries.Keys.Where(id => !wanted.Contains(id) || _sharedInkEntries[id].Page != pages.Contains(id)).ToArray())
            { RetireInkEntry(_sharedInkEntries[id]); _sharedInkEntries.Remove(id); }
            if (_sharedInkEngine is null || editor is null) return;
            // The editor has one immutable page observation cache. Prepare
            // the active page last so only it can admit pointer gestures.
            foreach (var id in wanted.OrderBy(id => id == _route.PageDrawingId))
            {
                if (!_sharedInkEntries.TryGetValue(id, out var entry))
                {
                    var host = new global::Haven.UI.Components.NativeHost { Name = "Write.Drawing." + id.ToString("N") };
                    host.Accessibility.AccessibleName = "Shared drawing";
                    host.SetValue(HavenProperties.Clip, true);
                    var pageLayer = pages.Contains(id);
                    // The native control handles pen input. Its retained host
                    // must never intercept text selection after Done.
                    if (pageLayer) host.SetValue(HavenProperties.PointerEvents, HavenPointerEvents.None);
                    var input = new CanvasSharedInkInput(_sharedInkEngine,
                        () => pageLayer ? CapturePageOwner(editor, id) : CaptureInkOwner(editor, id),
                        (request, token) => new ValueTask<CanvasSharedInkCommitResult>(RunOriginalAsync<CanvasSharedInkCommitResult>(
                            () => pageLayer ? CommitPageInkAsync(editor, id, request, token) : CommitInkAsync(editor, id, request, token))))
                        { EraserEnabled = true, EraseMode = _sharedInkEraseMode, LivePreview = true, TransparentPage = pageLayer, IsHitTestVisible = false };
                    AutomationProperties.SetName(input, "Shared drawing. Pen, highlighter or eraser with mouse, pen or touch. Undo restores the previous drawing.");
                    if (!pageLayer) input.AddHandler(PointerPressedEvent, (_, press) => OwnOriginalSceneCallback(() =>
                    {
                        if (!CanEditSharedInk || !ReferenceEquals(editor, _route.SharedInkEditor) ||
                            !press.GetCurrentPoint(input).Properties.IsLeftButtonPressed) return;
                        if (_route.IsEditingInk(id)) return;
                        _route.SelectSharedInk(id);
                        if (press.Pointer.Type == PointerType.Mouse) input.SelectOnThisPress();
                    }), RoutingStrategies.Tunnel);
                    input.PointerWheelChanged += Scene.ForwardArtworkWheel;
                    input.Changed += (_, _) => OwnOriginalSceneCallback(() =>
                    {
                        // The native source exists before this publication. Qualify its exact
                        // task even if donor preparation fails before the owner callback runs;
                        // a later successful stroke must not erase that original failure.
                        if (input.PendingSubmission is { } actual && _sharedInkSubmissions.Add(actual))
                            RunOriginalEvent(() => actual);
                        if (input.LastError is { } originalError) LastSharedInkError = originalError;
                        if (ReferenceEquals(editor, _route.SharedInkEditor) && (pageLayer ? _route.PageDrawingId == id : editor.SelectedBlockId == id))
                            _route.SetStatus(DrawingStatus(input));
                        _sharedInkToolBindings?.Notify();
                    });
                    entry = new(editor, host, input, pageLayer);
                    _sharedInkEntries.Add(id, entry);
                    _sharedInkControls.Register(host, input);
                    _route.DrawingHost.Add(host);
                    input.Style = _sharedInkStyle;
                }
                entry.Input.Refresh();
                if (entry.Input.LastError is { } error) LastSharedInkError = error;
            }
            _route.DocumentSurface.InvalidateDocument();
        }
        finally { _refreshingSharedInk = false; _sharedInkToolBindings?.Notify(); }
    }

    private async Task<CanvasSharedInkCommitResult> CommitInkAsync(WriteDocumentEditor editor, Guid id,
        CanvasSharedInkStrokeRequest request, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (_sharedInkEngine is null || !CanEditSharedInk || editor.SelectedBlockId != id
            || CaptureInkOwner(editor, id) is not { } current
            || !CanvasSharedInkStrokeFactory.SameOwner(current, request.Expected)
            || editor.CaptureSharedInk(id) is not { } expected)
            return new(false, "StaleDrawing", "The drawing or selection changed; the stroke was not added.");
        if (request.Erasure is not null)
            return await CommitInkErasureAsync(editor, id, request, current, expected, cancellationToken);
        if (request.ReplacementBundles is not null)
            return new(false, "InvalidStroke", "A pen stroke cannot replace the drawing.");
        JsonElement CaptureCanonical(JsonElement proposed)
        {
            var captured = CanvasSharedInkStrokeFactory.CaptureBundle(_sharedInkEngine, current.Context, proposed);
            var incoming = _sharedInkEngine.ParseBundle(captured.GetRawText()).Objects;
            if (incoming.Any(value => ReadCapturedStroke(value).LayerId != id))
                throw new InvalidDataException("The stroke belongs to a different drawing layer.");
            var all = editor.Document.Sections.SelectMany(section => section.Pages).SelectMany(page => page.Blocks)
                .Where(block => block.SharedProductivityBundles is not null)
                .SelectMany(block => block.SharedProductivityBundles!)
                .SelectMany(bundle => _sharedInkEngine.ParseBundle(bundle.GetRawText()).Objects)
                .Concat(incoming).ToArray();
            if (all.Select(value => value.ObjectId).Distinct().Count() != all.Length)
                throw new InvalidDataException("The shared object identity already exists in this document.");
            var scene = expected.Bundles.SelectMany(bundle => _sharedInkEngine.ParseBundle(bundle.GetRawText()).Objects)
                .Concat(incoming).ToArray();
            if (scene.Any(value => ReadCapturedStroke(value).LayerId != id))
                throw new InvalidDataException("The current drawing contains objects from a different layer; its original data is retained.");
            if (scene.Length > CanvasSharedInkStrokeFactory.MaximumObjects
                || scene.Sum(value => (long)ReadCapturedStroke(value).Samples.Count) > CanvasSharedInkStrokeFactory.MaximumSamples)
                throw new InvalidDataException("The drawing exceeds the shared engine's object or sample bound.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanEditSharedInk || CaptureInkOwner(editor, id) is not { } final
                || !CanvasSharedInkStrokeFactory.SameOwner(final, request.Expected))
                throw new InvalidOperationException("The original drawing changed before insertion.");
            return captured;
        }
        if (!editor.AppendSharedInk(expected, request.Bundle, CaptureCanonical))
            return new(false, "StaleDrawing", "The drawing changed; the stroke was not added.");
        // The accepted document mutation is retained even when storage refuses. Normal dirty/recovery
        // guards prevent close or a false saved claim; no native callback is allowed to roll it back.
        var saved = await SaveAsync("Added shared drawing stroke", CancellationToken.None);
        return saved ? new(true, "Saved", "Drawing stroke saved.")
            : new(false, "UnsavedDrawing", "The stroke remains in this draft. Save it before closing.");
    }

    private static CanvasInkStroke ReadCapturedStroke(HomeProductivityObject value) =>
        value.Content.Deserialize<CanvasInkStroke>() ?? throw new InvalidDataException("The canonical drawing stroke is absent.");

    private async Task<CanvasSharedInkCommitResult> CommitInkErasureAsync(WriteDocumentEditor editor, Guid id,
        CanvasSharedInkStrokeRequest request, CanvasSharedInkOwnerSnapshot current,
        WriteSharedInkSnapshot expected, CancellationToken cancellationToken)
    {
        if (_sharedInkEngine is not { } engine || request.Erasure is not { } gesture ||
            request.ReplacementBundles is not { } proposed || request.Bundle.ValueKind != JsonValueKind.Undefined)
            return new(false, "InvalidErasure", "The eraser needs its original gesture and drawing.");
        IReadOnlyList<JsonElement> CaptureCanonical(IReadOnlyList<JsonElement> source)
        {
            var verified = CanvasSharedInkStrokeFactory.CaptureWholeErase(engine, current, gesture.Samples, gesture.Width).ReplacementBundles!;
            if (verified.Count != source.Count || !verified.Zip(source).All(pair => JsonElement.DeepEquals(pair.First, pair.Second)))
                throw new InvalidDataException("The eraser result does not match the original shared drawing gesture.");
            var scene = verified.SelectMany(bundle => engine.ParseBundle(bundle.GetRawText()).Objects).ToArray();
            var other = editor.Blocks().Where(block => block.Id != id && block.SharedProductivityBundles is not null)
                .SelectMany(block => block.SharedProductivityBundles!).SelectMany(bundle => engine.ParseBundle(bundle.GetRawText()).Objects);
            var all = other.Concat(scene).ToArray();
            if (all.Select(value => value.ObjectId).Distinct().Count() != all.Length || scene.Any(value => ReadCapturedStroke(value).LayerId != id))
                throw new InvalidDataException("The current drawing has an ambiguous identity or another layer; original data is retained.");
            _ = CanvasSharedInkStrokeFactory.RenderScene(engine, current.Context, id, verified);
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanEditSharedInk || editor.SelectedBlockId != id || CaptureInkOwner(editor, id) is not { } final ||
                !CanvasSharedInkStrokeFactory.SameOwner(final, request.Expected))
                throw new InvalidOperationException("The drawing or selection changed before erasing.");
            return verified;
        }
        if (!editor.ReplaceSharedInk(expected, proposed, CaptureCanonical))
            return new(false, "StaleDrawing", "The drawing changed; nothing was erased.");
        if (expected.Bundles.Count == proposed.Count && expected.Bundles.Zip(proposed).All(pair => JsonElement.DeepEquals(pair.First, pair.Second)))
            return new(true, "NoChange", "No strokes were erased.");
        var saved = await SaveAsync("Erased shared drawing strokes", CancellationToken.None);
        return saved ? new(true, "Saved", "Drawing strokes erased and saved. Undo restores them.")
            : new(false, "UnsavedDrawing", "The erased drawing remains in this draft. Save it before closing.");
    }

    private void InitializeSharedInkTools()
    {
        _sharedInkToolBindings = new(this);
        using var stream = typeof(WritePage).Assembly.GetManifestResourceStream("Haven.Desktop.Write.SharedInk.cui")
            ?? throw new InvalidDataException("The Write drawing CUI resource is unavailable.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser(); var document = parser.Parse(reader.ReadToEnd(), "WriteSharedInk.cui");
        if (parser.Diagnostics.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Write drawing CUI resource is invalid.");
        var controls = new CuiControlRegistry();
        NineToOne.Web.BrowserCanonicalIcons.Register(controls);
        _sharedInkToolsLoader = new(controls);
        _sharedInkToolsLoader.SetSurface("SharedInk", "write");
        _sharedInkToolsLoader.SetBindingContext(_sharedInkToolBindings); _sharedInkToolsLoader.SetActionDispatcher(_sharedInkToolBindings);
        var loaded = _sharedInkToolsLoader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
        {
            var issues = loaded.Diagnostics.Where(d => d.Severity == CuiDiagnosticSeverity.Error)
                .Take(3).Select(d => $"{d.Code} at line {d.Span.Start.Line}");
            throw new InvalidDataException("Write drawing controls could not open. " + string.Join(", ", issues));
        }
        _sharedInkToolsLoader.WireBindings(loaded.Root); _sharedInkToolsRoot = loaded.Root;
        _sharedInkControls.Register(_route.DrawingToolsHost, loaded.Root);
    }

    private void PublishSharedInkStyle()
    {
        foreach (var entry in _sharedInkEntries.Values)
        { entry.Input.Style = _sharedInkStyle; entry.Input.EraseMode = _sharedInkEraseMode; }
        _sharedInkToolBindings?.Notify();
    }

    private sealed class WriteSharedInkBindings(WritePage owner) : ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Notify() => PropertyChanged?.Invoke(this, new(null));
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "CanDraw" => IsActionAvailable("write.ink.pen") == true,
                "HasInk" => IsActionAvailable("write.ink.copy") == true,
                "CanUndo" => IsActionAvailable("write.ink.undo") == true,
                "CanRedo" => IsActionAvailable("write.ink.redo") == true,
                "DrawingColour" => owner._sharedInkStyle.Color,
                "PenSelected" => !owner._sharedInkEraseMode && owner._sharedInkStyle.Kind == CanvasRnoteInkKind.Solid,
                "MarkerSelected" => !owner._sharedInkEraseMode && owner._sharedInkStyle.Kind == CanvasRnoteInkKind.Marker,
                "EraserSelected" => owner._sharedInkEraseMode,
                "DrawingTool" => owner._sharedInkEraseMode ? "Whole strokes" :
                    owner._sharedInkStyle.BaseWidth.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " pt",
                _ => null
            };
            return path is "CanDraw" or "HasInk" or "CanUndo" or "CanRedo" or "DrawingTool" or "DrawingColour"
                or "PenSelected" or "MarkerSelected" or "EraserSelected";
        }
        public bool? IsActionAvailable(string command)
        {
            var editor = owner._route.SharedInkEditor;
            if (command == "write.ink.done") return owner.CanPublishOriginal && editor != null;
            if (!owner.CanEditSharedInk || editor == null || (owner._route.PageDrawingId ?? editor.SelectedBlockId) is not { } id ||
                !owner._sharedInkEntries.TryGetValue(id, out var entry) || !ReferenceEquals(entry.Owner, editor) || !entry.Input.CanDraw) return false;
            return command switch
            {
                "write.ink.copy" => entry.Input.TryBorrowScene(out _, out _),
                "write.ink.undo" => editor.CanUndo,
                "write.ink.redo" => editor.CanRedo,
                "write.ink.pen" or "write.ink.marker" or "write.ink.erase" or
                "write.ink.colour" or "write.ink.colour.black" or "write.ink.colour.blue" or "write.ink.colour.red" or "write.ink.colour.green" or
                "write.ink.width.thin" or "write.ink.width.medium" or "write.ink.width.thick" => true,
                _ => false
            };
        }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            Dispatcher.UIThread.VerifyAccess(); cancellationToken.ThrowIfCancellationRequested();
            if (parameter is not null) throw new ArgumentException("Use the current Write drawing tool without an external target.");
            if (IsActionAvailable(command) != true) return ValueTask.CompletedTask;
            var editor = owner._route.SharedInkEditor!; var selected = editor.SelectedBlockId;
            return new(owner.RunOriginalAsync(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsActionAvailable(command) != true || !ReferenceEquals(editor, owner._route.SharedInkEditor) || editor.SelectedBlockId != selected) return;
                switch (command)
                {
                    case "write.ink.done": owner.StopInk(); return;
                    case "write.ink.copy":
                        owner._route.DocumentSurface.RequestClipboard(owner._route.PageDrawingId.HasValue
                            ? WriteClipboardCommand.CopyPageDrawing : WriteClipboardCommand.CopyBlock);
                        return;
                    case "write.ink.pen": owner._sharedInkEraseMode = false; owner._sharedInkStyle = owner._sharedInkStyle with { Kind = CanvasRnoteInkKind.Solid, Opacity = 1 }; break;
                    case "write.ink.marker": owner._sharedInkEraseMode = false; owner._sharedInkStyle = owner._sharedInkStyle with { Kind = CanvasRnoteInkKind.Marker, Opacity = .45 }; break;
                    case "write.ink.erase": owner._sharedInkEraseMode = true; break;
                    case "write.ink.colour":
                        owner._route.OpenDrawingColour(owner._sharedInkStyle.Color, colour =>
                        {
                            if (IsActionAvailable(command) != true || !ReferenceEquals(editor, owner._route.SharedInkEditor)
                                || editor.SelectedBlockId != selected) return;
                            owner._sharedInkStyle = owner._sharedInkStyle with { Color = colour };
                            owner._sharedInkEraseMode = false;
                            owner.PublishSharedInkStyle();
                        });
                        return;
                    case "write.ink.colour.black": owner._sharedInkStyle = owner._sharedInkStyle with { Color = "#FF000000" }; break;
                    case "write.ink.colour.blue": owner._sharedInkStyle = owner._sharedInkStyle with { Color = "#FF246BCE" }; break;
                    case "write.ink.colour.red": owner._sharedInkStyle = owner._sharedInkStyle with { Color = "#FFD64545" }; break;
                    case "write.ink.colour.green": owner._sharedInkStyle = owner._sharedInkStyle with { Color = "#FF238B57" }; break;
                    case "write.ink.width.thin": owner._sharedInkStyle = owner._sharedInkStyle with { BaseWidth = 1 }; break;
                    case "write.ink.width.medium": owner._sharedInkStyle = owner._sharedInkStyle with { BaseWidth = 2.5 }; break;
                    case "write.ink.width.thick": owner._sharedInkStyle = owner._sharedInkStyle with { BaseWidth = 6 }; break;
                    case "write.ink.undo": if (editor.Undo() && owner._hasCanonicalSave) await owner.SaveAsync("Undid drawing edit", CancellationToken.None); owner.RefreshSharedInkMount(); Notify(); return;
                    case "write.ink.redo": if (editor.Redo() && owner._hasCanonicalSave) await owner.SaveAsync("Redid drawing edit", CancellationToken.None); owner.RefreshSharedInkMount(); Notify(); return;
                }
                owner.PublishSharedInkStyle();
            }));
        }
    }

    private void UpdateSharedInkGeometry(object? sender, EventArgs args) =>
        OwnOriginalSceneCallback(UpdateSharedInkGeometryCore);

    private void UpdateSharedInkGeometryCore()
    {
        if (!CanPublishOriginal) return;
        var covering = _sharedInkEntries.Count > 0 ? _route.InkOccluder : null;
        UpdateSharedInkToolsGeometry(covering);
        foreach (var (id, entry) in _sharedInkEntries)
        {
            var surface = _route.DocumentSurface;
            HavenRect local;
            if (!(entry.Page ? surface.PageLayerBounds(id, out local) : surface.TryGetBlockBounds(id, out local)))
            {
                entry.Input.IsHitTestVisible = false;
                entry.Host.SetValue(HavenProperties.Width, HavenLength.Px(0));
                continue;
            }
            entry.Host.SetValue(HavenProperties.Left, HavenLength.Px(local.X));
            entry.Host.SetValue(HavenProperties.Top, HavenLength.Px(local.Y));
            entry.Host.SetValue(HavenProperties.Width, HavenLength.Px(local.Width));
            entry.Host.SetValue(HavenProperties.Height, HavenLength.Px(local.Height));
            var active = entry.Page ? id == _route.PageDrawingId : _route.PageDrawingId == null;
            entry.Input.IsEnabled = CanEditSharedInk && active;
            var bounds = entry.Host.Bounds;
            var clip = new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height));
            for (var parent = entry.Host.Parent; parent is not null; parent = parent.Parent)
            {
                if (!parent.IsIncluded || parent.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible)
                { clip = default; break; }
                if (parent.GetValue(HavenProperties.Clip) || parent.GetValue(HavenProperties.Overflow) is HavenOverflow.Clip or HavenOverflow.Scroll)
                    clip = clip.Intersect(new Rect(parent.Bounds.X, parent.Bounds.Y, Math.Max(0, parent.Bounds.Width), Math.Max(0, parent.Bounds.Height)));
            }
            clip = clip.Intersect(new Rect(0, 0, Math.Max(0, Scene.Bounds.Width), Math.Max(0, Scene.Bounds.Height)));
            ClipInkControl(entry.Input, bounds, clip, covering, active && CanEditSharedInk && clip.Width > 0 && clip.Height > 0);
        }
    }

    private static void ClipInkControl(Control control, HavenRect bounds, Rect clip, HavenRect? covering, bool active = true)
    {
        control.IsHitTestVisible = active && covering is null;
        var local = clip.Width <= 0 || clip.Height <= 0 ? default :
            new Rect(clip.X - bounds.X, clip.Y - bounds.Y, clip.Width, clip.Height);
        if (covering is { Width: > 0, Height: > 0 } overlay)
        {
            var mask = new Rect(overlay.X - bounds.X, overlay.Y - bounds.Y, overlay.Width, overlay.Height);
            if (local.Intersects(mask))
            {
                if (control.Clip is CombinedGeometry { Geometry1: RectangleGeometry first, Geometry2: RectangleGeometry second }
                    && first.Rect == local && second.Rect == mask) return;
                control.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(local), new RectangleGeometry(mask));
                return;
            }
        }
        if (control.Clip is not RectangleGeometry prior || prior.Rect != local)
            control.Clip = new RectangleGeometry(local);
    }

    private void UpdateSharedInkToolsGeometry(HavenRect? covering)
    {
        if (_sharedInkToolsRoot is not { } tools) return;
        var host = _route.DrawingToolsHost; var bounds = host.Bounds;
        var clip = host.Parent is null ? default : new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height));
        for (var parent = host.Parent; parent is not null; parent = parent.Parent)
        {
            if (!parent.IsIncluded || parent.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible) { clip = default; break; }
            if (parent.GetValue(HavenProperties.Clip) || parent.GetValue(HavenProperties.Overflow) is HavenOverflow.Clip or HavenOverflow.Scroll)
                clip = clip.Intersect(new Rect(parent.Bounds.X, parent.Bounds.Y, Math.Max(0, parent.Bounds.Width), Math.Max(0, parent.Bounds.Height)));
        }
        clip = clip.Intersect(new Rect(0, 0, Math.Max(0, Scene.Bounds.Width), Math.Max(0, Scene.Bounds.Height)));
        ClipInkControl(tools, bounds, clip, covering);
    }

    private void RetireInkEntry(WriteInkEntry entry)
    {
        entry.Input.PointerWheelChanged -= Scene.ForwardArtworkWheel;
        _sharedInkControls.Unregister(entry.Host, entry.Input);
        entry.Host.Parent?.Remove(entry.Host);
        // Keep the actual returned source and original error. Close retires pointer ingress first,
        // joins its accepted owner callback, then disposes the raster on the UI thread.
        var actual = entry.Input.CloseAndDrainAsync();
        _sharedInkRetirements.Add(actual);
        if (!_work.IsRetiring) RunOriginalEvent(() => actual);
    }

    private void BeginSharedInkRetirement()
    {
        if (!_sharedInkMountInitialized) return;
        _sharedInkMountInitialized = false;
        _route.DrawingRequested -= OnDrawingRequested;
        _route.PageDrawingRequested -= OnPageDrawingRequested;
        _route.PresentationChanged -= OnInkPresentationChanged;
        Scene.LayoutUpdated -= UpdateSharedInkGeometry;
        if (_sharedInkToolsRoot is not null) _sharedInkToolsRoot.IsEnabled = false;
        foreach (var entry in _sharedInkEntries.Values) RetireInkEntry(entry);
        _sharedInkEntries.Clear();
    }

    private async Task JoinSharedInkRetirementsAsync()
    {
        var errors = new List<Exception>();
        foreach (var actual in _sharedInkRetirements)
            try { await actual.ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
        if (errors.Count != 0) throw new AggregateException("Original Write drawing retirement failed.", errors);
    }

    private void DemandSharedInkRetired()
    {
        if (_sharedInkEntries.Count != 0 || _sharedInkRetirements.Any(actual => !actual.IsCompletedSuccessfully))
            throw new InvalidOperationException("Original drawing callbacks have not retired; retain the document and scene.");
        if (_sharedInkToolsRoot is { } tools) _sharedInkControls.Unregister(_route.DrawingToolsHost, tools);
        _sharedInkToolsLoader?.Dispose(); _sharedInkToolsLoader = null;
        _sharedInkToolsRoot = null; _sharedInkToolBindings = null;
    }

    private sealed class WriteInkControls : IHavenNativeControlRegistrar
    {
        private readonly Dictionary<HavenElement, Control> _controls = [];
        public void Register(HavenElement element, Control control) => _controls.Add(element, control);
        public void Unregister(HavenElement element, Control control)
        { if (_controls.TryGetValue(element, out var original) && ReferenceEquals(original, control)) _controls.Remove(element); }
        public bool TryCreate(HavenElement element, out Control? control) => _controls.TryGetValue(element, out control);
    }
}

internal sealed partial class WriteDocumentSurface
{
    // Read the same laid-out page as the text, including Book spreads. Never
    // resize a stored layer on scroll, zoom, switching views or ending Pen.
    internal bool PageLayerBounds(Guid id, out HavenRect bounds)
    {
        bounds = default;
        if (_editor == null || Bounds.Width <= 0 || Bounds.Height <= 0) return false;
        var pages = _editor.Document.Sections.SelectMany(section => section.Pages)
            .Where(page => _editor.PageScopeId == null || _editor.PageScopeId == page.Id).ToArray();
        var index = Array.FindIndex(pages, page => page.Id == id);
        if (index < 0) return false;
        HavenRect? First(int n) => n >= pages.Length ? null :
            _layouts.FirstOrDefault(layout => pages[n].Blocks.Contains(layout.Block))?.Rect;
        var anchor = First(index);
        if (_editor.View != WriteDocumentView.Continuous)
        {
            if (anchor is not { } first) return false;
            bounds = _pages.FirstOrDefault(page => page.Contains(new(first.X, first.Y)));
        }
        else
        {
            var top = index == 0 ? 0 : anchor?.Y;
            var bottom = First(index + 1)?.Y ?? Bounds.Height;
            if (top == null || bottom <= top.Value) return false;
            var width = Math.Max(1, Math.Min(Bounds.Width - 20, 828 * _zoom));
            bounds = new((Bounds.Width - width) / 2, top.Value, width, bottom - top.Value);
        }
        return bounds.Width > 0 && bounds.Height > 0;
    }
}
