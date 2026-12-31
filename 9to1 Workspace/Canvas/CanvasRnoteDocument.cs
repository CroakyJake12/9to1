using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Canvas;

namespace HavenOS.Apps.Canvas;

public enum CanvasCompatibilityDisposition { Translated, Degraded, Omitted, Blocked }
public sealed record CanvasCompatibilityIssue(string EntityId, string Feature, CanvasCompatibilityDisposition Disposition, string Reason);
public sealed record CanvasImportCompatibilityReport(string SourceFormat, IReadOnlyList<CanvasCompatibilityIssue> Issues);

/// <summary>
/// Editable donor state inside the versioned Canvas artifact. Native payloads
/// remain structured Rnote snapshots; renderer output is never the source of truth.
/// Storage and permission ownership stay with the authenticated Files host.
/// </summary>
public sealed class CanvasRnoteDocument : IDisposable
{
    private const string StateKey = "9to1.Canvas.RnoteState";
    // Schema 1 readers use this historical value for compatibility only.
    // The renderer actually used to create each payload is recorded separately.
    public const string DonorRevision = "1a728d6a85db3528f9c79dc0990700e91b22696f";
    private sealed record RendererSource(string UpstreamRevision, string SourceManifestSha256);

    private static readonly Lazy<RendererSource> Producer = new(() =>
    {
        using var source = typeof(CanvasRnoteDocument).Assembly.GetManifestResourceStream("9to1.Canvas.RendererSource")
            ?? throw new InvalidDataException("The drawing engine source record is missing.");
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        var manifest = bytes.ToArray();
        using var record = JsonDocument.Parse(manifest);
        return new(record.RootElement.GetProperty("upstream_revision").GetString() ??
            throw new InvalidDataException("The drawing engine revision is missing."),
            Convert.ToHexString(SHA256.HashData(manifest)));
    });

    private readonly object _gate = new();
    private RnoteCanvasEngine _engine;
    private readonly CanvasArtifactSession _session;
    private bool _disposed;
    private Guid _renderedRevision;
    private RnoteRenderFrame? _renderedFrame;

    private CanvasRnoteDocument(CanvasArtifact artifact, RnoteCanvasEngine engine, CanvasImportCompatibilityReport report)
    {
        _engine = engine;
        CompatibilityReport = report;
        // Embedded PDFs, pictures and imported donor layouts retain their own
        // page limits. Only the native freeform sheet has unbounded input.
        ExpandsWithContent = artifact.CanvasMode == CanvasDocumentMode.Infinite && report.SourceFormat == "9to1c";
        try
        {
            ValidateNativeStrokeBindings(artifact, engine);
            // Opening an older document must not rewrite its bytes, checksum
            // or producer. A subsequent engine edit will create a new snapshot.
            if (!artifact.DocumentSettings.Properties.ContainsKey(StateKey))
                artifact.DocumentSettings = SettingsWithEngineState(artifact.DocumentSettings, engine, report);
            _session = new CanvasArtifactSession(artifact);
        }
        catch { engine.Dispose(); throw; }
    }

    public CanvasImportCompatibilityReport CompatibilityReport { get; }
    public bool ExpandsWithContent { get; }
    public CanvasArtifact Snapshot { get { lock (_gate) { EnsureOpen(); return _session.GetArtifactSnapshot(); } } }
    /// <summary>Exact current identity/revision without copying retained donor bytes. Not a resource grant.</summary>
    public (Guid ArtifactId, Guid RevisionId) Identity
    { get { lock (_gate) { EnsureOpen(); return (_session.ArtifactId, _session.CurrentRevisionId); } } }

    public static CanvasRnoteDocument Create(string? name = null)
    {
        var engine = RnoteCanvasEngine.Create();
        var artifact = CanvasArtifact.Create(name);
        return new CanvasRnoteDocument(artifact, engine, new("9to1c", [PrecisionIssue(artifact.ArtifactId)]));
    }

    public static CanvasRnoteDocument ImportPdf(byte[] source, CanvasPdfPages pages, string? name = null)
    {
        var artifact = CanvasArtifact.Create(name);
        var report = new CanvasImportCompatibilityReport("pdf", [
            new(artifact.ArtifactId.ToString(), "PDF pages", CanvasCompatibilityDisposition.Translated,
                "Pages become background images. Draw over them in Canvas. Text, links and forms stay in the original PDF.")
        ]);
        return new CanvasRnoteDocument(artifact, RnoteCanvasEngine.ImportPdf(source, pages), report);
    }

    public static CanvasRnoteDocument Import(byte[] source, string format, string? name = null, double xoppDpi = 96)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        var normalized = format.TrimStart('.').ToLowerInvariant();
        var engine = RnoteCanvasEngine.ImportDrawingSource(source, normalized, xoppDpi);
        var artifact = CanvasArtifact.Create(name);
        if (normalized is "png" or "jpg" or "jpeg" or "svg")
        {
            var picture = new CanvasImportCompatibilityReport(normalized, [
                new(artifact.ArtifactId.ToString(), "Picture", CanvasCompatibilityDisposition.Translated,
                    normalized == "svg"
                        ? "The drawing stays vector-based. Fonts may change. You can draw over it as a single picture."
                        : "Your picture becomes a background image. You can draw over it in Canvas.")
            ]);
            return new CanvasRnoteDocument(artifact, engine, picture);
        }
        // Imported donor entities remain fully editable by Rnote. Per-entity
        // mapping into shared Canvas IDs is an explicit integration gate.
        var report = new CanvasImportCompatibilityReport(normalized, [
            new(artifact.ArtifactId.ToString(), "Donor entity identity", CanvasCompatibilityDisposition.Blocked,
                "Structured donor content is retained and rendered by Rnote; imported per-entity Canvas API identity mapping is not available yet."),
            new(artifact.ArtifactId.ToString(), "Native page layout", CanvasCompatibilityDisposition.Translated,
                "Donor page geometry is preserved inside the engine snapshot. Native page conversion is blocked until page identity mapping is available."),
            PrecisionIssue(artifact.ArtifactId)
        ]);
        return new CanvasRnoteDocument(artifact, engine, report);
    }

    /// <summary>The imported copy starts an independent Files identity and
    /// history. Strokes, layers, page objects and exact engine bindings stay together.</summary>
    public static CanvasRnoteDocument ImportCopy(byte[] bytes)
    {
        var copy = CanvasArtifactCodec.Deserialize(bytes);
        copy.ArtifactId = Guid.NewGuid();
        copy.RevisionId = Guid.NewGuid();
        copy.SemanticHistory = null;
        copy.CollaborationMetadata = new CanvasCollaborationMetadata();
        return Open(CanvasArtifactCodec.Serialize(copy));
    }

    public static CanvasRnoteDocument Open(byte[] nativeArtifact)
    {
        var artifact = CanvasArtifactCodec.Deserialize(nativeArtifact);
        if (!artifact.DocumentSettings.Properties.TryGetValue(StateKey, out var state))
            throw new NotSupportedException("The artifact has no Rnote engine state; open it using the registered native Canvas renderer.");
        var payload = state.Deserialize<RnotePersistedState>() ?? throw new InvalidDataException("Canvas Rnote state is empty.");
        if (payload.SchemaVersion != 1 || payload.DonorRevision != DonorRevision)
            throw new NotSupportedException("Canvas Rnote state requires an explicit donor/schema migration.");
        if (payload.CompatibilityReport is null || payload.CompatibilityReport.Issues is null)
            throw new InvalidDataException("Canvas Rnote state has no compatibility report.");
        if (string.IsNullOrWhiteSpace(payload.PayloadBase64) || payload.PayloadBase64.Length > 358 * 1024 * 1024)
            throw new InvalidDataException("Canvas Rnote state exceeds the supported payload limit.");
        var bytes = Convert.FromBase64String(payload.PayloadBase64);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), payload.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("Canvas Rnote state checksum does not match its payload.");
        return new CanvasRnoteDocument(artifact, RnoteCanvasEngine.Open(bytes), payload.CompatibilityReport);
    }

    public Guid DrawStroke(IReadOnlyList<RnotePointerSample> samples, Guid expectedRevision)
        => DrawStroke(samples, new CanvasMutationRequest(expectedRevision, Guid.NewGuid(), new("canvas.input", "Canvas native input")));

    /// <summary>The host supplies the permission-filtered actor after Home authorization.</summary>
    public Guid DrawStroke(IReadOnlyList<RnotePointerSample> samples, CanvasMutationRequest request, CanvasRnoteInkStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(request);
        var capturedSamples = RnoteCanvasEngine.CaptureSamples(samples);
        var inkStyle = style ?? CanvasRnoteInkStyle.Default;
        var resolvedBrush = inkStyle.BrushSnapshot();
        lock (_gate)
        {
            EnsureOpen();
            var artifact = _session.GetArtifactSnapshot();
            var page = artifact.Pages[0];
            var stroke = new CanvasInkStroke
            {
                StrokeId = request.OperationId,
                RevisionId = request.OperationId,
                LayerId = page.LayerOrder[0],
                ToolDefinitionId = inkStyle.ToolId,
                Samples = capturedSamples.Select(sample => new CanvasStrokeSample(sample.X, sample.Y, sample.Pressure, sample.TiltX, sample.TiltY)).ToList(),
                ResolvedBrushProperties = resolvedBrush
            };
            RnoteCanvasEngine? candidate = null;
            try
            {
                var result = _session.AddStructuredStroke(request, page.PageId, stroke, () =>
                {
                    candidate = RnoteCanvasEngine.Open(_engine.Save());
                    var bindings = new Dictionary<Guid, ulong>(ReadPersistedState(artifact).NativeStrokeKeys ?? new Dictionary<Guid, ulong>());
                    var priorKeys = candidate.SupportsStructuredSelectionExport ? candidate.ReadStrokeKeys().ToHashSet() : null;
                    candidate.DrawCapturedStroke(capturedSamples, inkStyle);
                    if (priorKeys is not null)
                    {
                        var currentKeys = candidate.ReadStrokeKeys().ToHashSet();
                        var added = currentKeys.Except(priorKeys).ToArray();
                        if (!priorKeys.IsSubsetOf(currentKeys) || added.Length != 1)
                            throw new InvalidDataException("The donor stroke did not produce exactly one stable native entity.");
                        bindings.Add(stroke.StrokeId, added[0]);
                    }
                    return SettingsWithEngineState(artifact.DocumentSettings, candidate, CompatibilityReport, bindings);
                });
                RequireSuccess(result);
                // Idempotent replays do not invoke the donor and do not replace
                // engine state. Rejected candidates never affect the live engine.
                if (candidate is not null)
                {
                    var prior = _engine;
                    _engine = candidate;
                    candidate = null;
                    prior.Dispose();
                }
                return stroke.StrokeId;
            }
            finally { candidate?.Dispose(); }
        }
    }

    /// <summary>Materialize a genuine split against exact retained canonical donor state.
    /// Original document/native state and history remain unchanged.</summary>
    public CanvasSplitErasePreview PreviewSplitErase(IReadOnlyList<RnotePointerSample> samples, double width, Guid expectedRevision,
        IReadOnlyDictionary<ulong, Guid>? retainedFragmentIdentities = null)
    {
        var captured = RnoteCanvasEngine.CaptureSamples(samples);
        if (!double.IsFinite(width) || width is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(width));
        lock (_gate)
        {
            EnsureOpen(); var artifact = _session.GetArtifactSnapshot();
            if (expectedRevision == Guid.Empty || artifact.RevisionId != expectedRevision)
                throw new InvalidOperationException("Canvas changed before genuine split preview.");
            var state = ReadPersistedState(artifact);
            var bindings = state.NativeStrokeKeys ?? throw new NotSupportedException("Split needs original canonical/native stroke identity bindings.");
            // View-only camera movement is not a new owning snapshot. Resolve
            // geometry against exact canonical native bytes, not a live view grant.
            using var canonicalNative = RnoteCanvasEngine.Open(Convert.FromBase64String(state.PayloadBase64));
            var candidate = canonicalNative.CreateSplitEraseCandidate(captured, width);
            var materialization = CanvasRnoteSplitMaterializer.Materialize(artifact, bindings, candidate.CopyReceipt(), retainedFragmentIdentities);
            return new(artifact.ArtifactId, artifact.RevisionId, artifact.Pages[0].PageId, captured, width, candidate, materialization);
        }
    }

    /// <summary>One atomic canonical replace/create/delete, one shared history frame.
    /// Exact replay/stale/locked refusals never invoke or adopt the donor callback.</summary>
    public void ApplySplitErase(CanvasSplitErasePreview preview, CanvasMutationRequest request)
    {
        ArgumentNullException.ThrowIfNull(preview); ArgumentNullException.ThrowIfNull(request);
        if (request.BaseRevisionId != preview.BaseRevisionId) throw new ArgumentException("Split preview does not bind this mutation revision.");
        lock (_gate)
        {
            EnsureOpen();
            if (_session.ArtifactId != preview.ArtifactId) throw new InvalidOperationException("Split preview belongs to another artifact.");
            var artifact = _session.GetArtifactSnapshot();
            RnoteCanvasEngine? candidate = null;
            try
            {
                CanvasDocumentSettings Capture()
                {
                    candidate = RnoteCanvasEngine.Open(preview.Candidate.CopyNative());
                    if (!candidate.ReadStrokeKeys().ToHashSet().SetEquals(preview.NativeBindings.Values))
                        throw new InvalidDataException("Split candidate identities disagree with the exact canonical materialization.");
                    return SettingsWithEngineState(artifact.DocumentSettings, candidate, CompatibilityReport, preview.NativeBindings);
                }
                var result = _session.ReplaceStructuredStrokes(request, preview.PageId, preview.CopyReplacements(),
                    preview.RemovedStrokeIds, preview.StrokeOrder, Capture);
                RequireSuccess(result);
                if (candidate is not null)
                {
                    var prior = _engine; _engine = candidate; candidate = null; prior.Dispose();
                }
            }
            finally { candidate?.Dispose(); }
        }
    }

    /// <summary>Read-only semantic selection metadata for the exact displayed revision.
    /// Canonical/native ordering must agree; unknown or hidden mappings cannot select a lower
    /// neighbour. Captured metadata is not a Files grant and never changes history.</summary>
    public CanvasStrokeSelectionSnapshot CaptureStrokeSelection(Guid expectedRevision)
    {
        lock (_gate)
        {
            EnsureOpen(); var artifact = CaptureSelectionArtifact(expectedRevision); var page = artifact.Pages[0];
            var byId = page.Strokes.ToDictionary(value => value.StrokeId);
            var mutable = _engine.SupportsStructuredStrokeMutation;
            return new(artifact.ArtifactId, artifact.RevisionId, Array.AsReadOnly(page.StrokeOrder.Select((id, index) =>
            {
                var stroke = byId[id]; var layer = page.Layers.Single(value => value.LayerId == stroke.LayerId);
                var colour = stroke.ResolvedBrushProperties.Color.ToUpperInvariant() switch
                { "#FF000000" => "black", "#FFFF0000" => "red", "#FF0000FF" => "blue", var other => other };
                return new CanvasStrokeSelectionEntry(id, index + 1, page.StrokeOrder.Count, colour,
                    stroke.ResolvedBrushProperties.BaseWidth, layer.Name, layer.IsLocked,
                    mutable && !layer.IsLocked, mutable && !layer.IsLocked && stroke.PathGeometry is null)
                    { Kind = CanvasShapeOutline.Label(stroke.ToolDefinitionId) };
            }).ToArray()));
        }
    }

    /// <summary>Read the exact committed donor penpath for selection feedback. Opening an
    /// already retained snapshot uses the SAME Rnote adapter as Render; it creates neither a
    /// Canvas artifact nor a second runtime. Input samples are provenance, never a guessed curve.</summary>
    public CanvasSelectionPath CaptureSelectionPath(Guid strokeId, Guid expectedRevision)
    {
        lock (_gate)
        {
            EnsureOpen(); var artifact = CaptureSelectionArtifact(expectedRevision);
            if (strokeId == Guid.Empty || artifact.Pages[0].Strokes.All(value => value.StrokeId != strokeId))
                throw new ArgumentException("Choose a retained mapped stroke in this exact revision.", nameof(strokeId));
            var state = ReadPersistedState(artifact);
            if (state.NativeStrokeKeys is null || !state.NativeStrokeKeys.TryGetValue(strokeId, out var key))
                throw new NotSupportedException("This stroke has no original donor path identity.");
            // Match the persisted, rounded representation painted by Render, not a live
            // higher-precision working engine which could otherwise shift the selection line.
            using var committed = RnoteCanvasEngine.Open(Convert.FromBase64String(state.PayloadBase64));
            var selected = committed.ExportSelectedStrokes([key]);
            using var compressed = new MemoryStream(selected, writable: false);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var expanded = new MemoryStream();
            var buffer = new byte[81920]; int read;
            while ((read = gzip.Read(buffer)) != 0)
            {
                if (expanded.Length + read > 8 * 1024 * 1024)
                    throw new NotSupportedException("Selection path feedback exceeds its bounded geometry payload; the original ink is retained.");
                expanded.Write(buffer, 0, read);
            }
            expanded.Position = 0;
            using var json = JsonDocument.Parse(expanded);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("engine_snapshot", out var snapshot) ||
                snapshot.ValueKind != JsonValueKind.Object || !snapshot.TryGetProperty("stroke_components", out var components) ||
                components.ValueKind != JsonValueKind.Array)
                throw new NotSupportedException("The selected native payload has no supported retained path schema.");
            var values = new List<JsonElement>();
            foreach (var slot in components.EnumerateArray())
            {
                if (slot.ValueKind != JsonValueKind.Object || !slot.TryGetProperty("value", out var value))
                    throw new InvalidDataException("The selected native entity slot is invalid.");
                if (value.ValueKind != JsonValueKind.Null) values.Add(value);
                if (values.Count > 1) throw new InvalidDataException("The native selection unexpectedly contains other entities.");
            }
            var entities = values.ToArray();
            if (entities.Length == 1 && entities[0].ValueKind == JsonValueKind.Object &&
                entities[0].TryGetProperty("shapestroke", out var nativeShape))
            {
                var stroke = artifact.Pages[0].Strokes.Single(item => item.StrokeId == strokeId);
                var outline = CanvasShapeOutline.Read(nativeShape, CanvasInkObjectHandler.ResolveStyle(stroke));
                return new(artifact.ArtifactId, artifact.RevisionId, strokeId, outline);
            }
            if (entities.Length != 1 || entities[0].ValueKind != JsonValueKind.Object ||
                !entities[0].TryGetProperty("brushstroke", out var brush) || !brush.TryGetProperty("path", out var path))
                throw new NotSupportedException("The selected donor entity has no single authoritative brush penpath for this renderer.");
            long budget = CanvasStructuredStrokeTransactionLimits.MaximumSegmentsPerPath;
            var geometry = CanvasRnoteSplitMaterializer.DecodePath(path, ref budget);
            return new(artifact.ArtifactId, artifact.RevisionId, strokeId, geometry);
        }
    }

    /// <summary>Resolve the genuine topmost mapped stroke for selection. Locked strokes may
    /// be inspected; mutation remains subject to the original Home edit owner and layer lock.</summary>
    public Guid? PreviewSelectionTarget(double x, double y, Guid expectedRevision)
    {
        lock (_gate) { EnsureOpen(); return ResolveMappedStrokeTarget(x, y, CaptureSelectionArtifact(expectedRevision)); }
    }

    /// <summary>Quick erase uses the SAME deterministic donor hit/identity mapping as selection;
    /// its locked top target refuses rather than falling through to a lower neighbour.</summary>
    public Guid? PreviewQuickErase(double x, double y, Guid expectedRevision)
    {
        lock (_gate)
        {
            EnsureOpen(); var artifact = CaptureSelectionArtifact(expectedRevision);
            var id = ResolveMappedStrokeTarget(x, y, artifact);
            if (id is null) return null;
            var page = artifact.Pages[0]; var stroke = page.Strokes.Single(value => value.StrokeId == id);
            if (page.Layers.Single(value => value.LayerId == stroke.LayerId).IsLocked)
                throw new InvalidOperationException("The topmost Quick erase target is locked.");
            return id;
        }
    }
    private CanvasArtifact CaptureSelectionArtifact(Guid expectedRevision)
    {
        var artifact = _session.GetArtifactSnapshot();
        if (expectedRevision == Guid.Empty || artifact.RevisionId != expectedRevision)
            throw new InvalidOperationException("Canvas changed before stroke targeting.");
        if (artifact.Pages.Count != 1 || artifact.Pages[0].Layers.Count != 1 ||
            artifact.SharedResources.Count != 0 || artifact.Pages[0].Objects.Count != 0)
            throw new NotSupportedException("Stroke targeting requires one mapped ink layer; object and multi-layer selection remain unavailable.");
        var page = artifact.Pages[0];
        if (!page.Layers[0].IsVisible) throw new NotSupportedException("Show the ink layer before selecting its strokes.");
        if (!_engine.SupportsQuickEraseTarget) throw new NotSupportedException("This drawing engine has no genuine stroke hit-target API.");
        if (page.Strokes.Any(value => value.Transform != new CanvasTransform()))
            throw new NotSupportedException("Transformed canonical ink needs an exact native transform mapping before selection.");
        var bindings = ReadPersistedState(artifact).NativeStrokeKeys;
        var rendered = _engine.ReadRenderedStrokeKeys();
        // A genuinely empty native/canonical view has no target to map. It still
        // supports Select; imported/unmapped visible ink must never take this path.
        if (bindings is null && page.Strokes.Count == 0 && rendered.IsEmpty) return artifact;
        if (bindings is null || bindings.Count != page.Strokes.Count || page.StrokeOrder.Any(id => !bindings.ContainsKey(id)) ||
            !rendered.SequenceEqual(page.StrokeOrder.Select(id => bindings[id])))
            throw new NotSupportedException("Canonical stroke order and retained donor identities need recovery before targeting.");
        return artifact;
    }
    private Guid? ResolveMappedStrokeTarget(double x, double y, CanvasArtifact artifact)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentException("Selection coordinates must be finite.");
        var key = _engine.FindQuickEraseTarget(x, y); if (key is null) return null;
        var bindings = ReadPersistedState(artifact).NativeStrokeKeys!;
        var matches = bindings.Where(pair => pair.Value == key.Value).Select(pair => pair.Key).ToArray();
        if (matches.Length != 1 || artifact.Pages[0].Strokes.All(value => value.StrokeId != matches[0]))
            throw new NotSupportedException("The topmost donor entity has no unique canonical stroke identity.");
        return matches[0];
    }

    /// <summary>Read-only preview on a detached genuine donor candidate. No document/history mutation.</summary>
    public IReadOnlyList<Guid> PreviewWholeStrokeErase(IReadOnlyList<RnotePointerSample> samples, double width, Guid expectedRevision)
    {
        var captured = RnoteCanvasEngine.CaptureSamples(samples);
        lock (_gate)
        {
            EnsureOpen();
            var artifact = _session.GetArtifactSnapshot();
            if (artifact.RevisionId != expectedRevision) throw new InvalidOperationException("The Canvas changed before eraser preview.");
            using var candidate = RnoteCanvasEngine.Open(_engine.Save());
            candidate.EraseWholeStrokes(captured, width);
            return Array.AsReadOnly(IdentifyWholeStrokeErasure(artifact,candidate));
        }
    }

    /// <summary>Apply exactly the previewed canonical IDs as one owning revision/history boundary.</summary>
    public void EraseWholeStrokes(IReadOnlyList<RnotePointerSample> samples, double width,
        IReadOnlyList<Guid> expectedStrokeIds, CanvasMutationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(expectedStrokeIds);
        var captured = RnoteCanvasEngine.CaptureSamples(samples);
        var keys = new List<Guid>();
        foreach (var id in expectedStrokeIds) { keys.Add(id); if(keys.Count==1025) break; }
        if(keys.Count is < 1 or > 1024 || keys.Any(id=>id==Guid.Empty) || keys.Distinct().Count()!=keys.Count)
            throw new ArgumentException("Erasure requires a bounded exact set of previewed canonical stroke IDs.",nameof(expectedStrokeIds));
        keys.Sort();
        lock (_gate)
        {
            EnsureOpen();
            var artifact = _session.GetArtifactSnapshot(); var page = artifact.Pages[0];
            RnoteCanvasEngine? candidate = null;
            try
            {
                CanvasDocumentSettings Capture()
                {
                    candidate = RnoteCanvasEngine.Open(_engine.Save());
                    candidate.EraseWholeStrokes(captured,width);
                    var removed = IdentifyWholeStrokeErasure(artifact,candidate);
                    if(!keys.SequenceEqual(removed)) throw new InvalidDataException("The donor erasure differs from its exact canonical preview.");
                    var bindings = new Dictionary<Guid,ulong>(ReadPersistedState(artifact).NativeStrokeKeys!);
                    foreach(var id in keys) bindings.Remove(id);
                    return SettingsWithEngineState(artifact.DocumentSettings,candidate,CompatibilityReport,bindings);
                }
                var result = _session.DeleteStructuredStrokes(request,page.PageId,keys,Capture);
                RequireSuccess(result);
                if(candidate is not null)
                {
                    var prior = _engine; _engine = candidate; candidate = null; prior.Dispose();
                }
            }
            finally { candidate?.Dispose(); }
        }
    }

    private Guid[] IdentifyWholeStrokeErasure(CanvasArtifact artifact,RnoteCanvasEngine candidate)
    {
        var before = _engine.ReadStrokeKeys().ToHashSet(); var after = candidate.ReadStrokeKeys().ToHashSet();
        if(after.Except(before).Any()) throw new NotSupportedException("Split erasure requires canonical reconstruction of genuine new donor paths.");
        var removed = before.Except(after).ToHashSet();
        var bindings = ReadPersistedState(artifact).NativeStrokeKeys ?? new Dictionary<Guid,ulong>();
        var reverse = bindings.ToDictionary(binding=>binding.Value,binding=>binding.Key);
        if(removed.Any(key=>!reverse.ContainsKey(key))) throw new NotSupportedException("Erased imported donor entities require explicit canonical migration.");
        var ids = removed.Select(key=>reverse[key]).Order().ToArray();
        var page = artifact.Pages[0];
        if(ids.Length>1024 || ids.Any(id=>!page.Strokes.Any(stroke=>stroke.StrokeId==id)))
            throw new NotSupportedException("This eraser operation requires bounded same-page canonical ink.");
        if(page.Strokes.Where(stroke=>ids.Contains(stroke.StrokeId)).Any(stroke=>page.Layers.First(layer=>layer.LayerId==stroke.LayerId).IsLocked))
            throw new UnauthorizedAccessException("The eraser cannot modify locked-layer ink.");
        return ids;
    }

    public void DeleteStroke(Guid strokeId, CanvasMutationRequest request) =>
        EditStroke(strokeId, request, delete: true, 0, 0);

    public void TranslateStroke(Guid strokeId, double deltaX, double deltaY, CanvasMutationRequest request) =>
        EditStroke(strokeId, request, delete: false, deltaX, deltaY);

    private void EditStroke(Guid strokeId, CanvasMutationRequest request, bool delete, double deltaX, double deltaY)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            EnsureOpen();
            var artifact = _session.GetArtifactSnapshot();
            var page = artifact.Pages[0];
            if (!delete && page.Strokes.Any(stroke => stroke.StrokeId == strokeId && stroke.PathGeometry is not null))
                throw new NotSupportedException("Exact donor path translation requires an authoritative path replacement transaction.");
            RnoteCanvasEngine? candidate = null;
            try
            {
                CanvasDocumentSettings Capture()
                {
                    var bindings = new Dictionary<Guid, ulong>(ReadPersistedState(artifact).NativeStrokeKeys ?? new Dictionary<Guid, ulong>());
                    if (!bindings.TryGetValue(strokeId, out var key))
                        throw new NotSupportedException("The canonical stroke has no retained native identity; an explicit migration is required.");
                    candidate = RnoteCanvasEngine.Open(_engine.Save());
                    var priorKeys = candidate.ReadStrokeKeys().ToHashSet();
                    if (delete)
                    {
                        candidate.DeleteStroke(key);
                        bindings.Remove(strokeId);
                        priorKeys.Remove(key);
                    }
                    else candidate.TranslateStroke(key, deltaX, deltaY);
                    if (!priorKeys.SetEquals(candidate.ReadStrokeKeys()))
                        throw new InvalidDataException("The donor edit changed unrelated native entity identities.");
                    return SettingsWithEngineState(artifact.DocumentSettings, candidate, CompatibilityReport, bindings);
                }
                var result = delete
                    ? _session.DeleteStructuredStroke(request, page.PageId, strokeId, Capture)
                    : _session.TranslateStructuredStroke(request, page.PageId, strokeId, deltaX, deltaY, Capture);
                RequireSuccess(result);
                if (candidate is not null)
                {
                    var prior = _engine;
                    _engine = candidate;
                    candidate = null;
                    prior.Dispose();
                }
            }
            finally { candidate?.Dispose(); }
        }
    }

    public void Rename(string name, Guid expectedRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Rename(name, new CanvasMutationRequest(expectedRevision, Guid.NewGuid(), new("canvas.input", "Canvas native input")));
    }

    // Called only on the private candidate for an exact, frozen Files request.
    // A rejection leaves the owner's document, draft and undo stack untouched.
    internal void ApplyWorkChanges(CanvasDrawingBatch changes, CanvasActorContext actor, CancellationToken token)
    {
        if (changes.Removed.Count + changes.Updated.Count + changes.Added.Count == 0) return;
        lock (_gate)
        {
            EnsureOpen();
            var page = _session.GetArtifactSnapshot().Pages.SingleOrDefault(p => p.PageId == changes.PageId)
                ?? throw new InvalidDataException("The page changed before saving.");
            var byId = page.Objects.ToDictionary(item => item.ObjectId);
            foreach (var id in changes.Removed.Concat(changes.Updated.Select(item => item.ObjectId)))
                if (!byId.TryGetValue(id, out var original) || !CanvasWorkContent.IsBlock(original))
                    throw new InvalidDataException("An object changed before saving.");
            CanvasMutationRequest Request()
            {
                token.ThrowIfCancellationRequested();
                return new(_session.CurrentRevisionId, Guid.NewGuid(), actor);
            }
            if (changes.Removed.Count > 0) RequireSuccess(_session.RemoveSharedObjects(Request(), page.PageId, changes.Removed));
            foreach (var updated in changes.Updated) RequireSuccess(_session.UpdateSharedObject(Request(), page.PageId, updated));
            if (changes.Added.Count > 0) RequireSuccess(_session.InsertSharedObjects(Request(), page.PageId, changes.Added));
        }
    }

    public void Rename(string name, CanvasMutationRequest request)
    {
        lock (_gate) { EnsureOpen(); RequireSuccess(_session.RenameArtifact(request, name)); }
    }

    public void Undo(CanvasMutationRequest request) => RestoreHistory(request, undo: true);
    public void Redo(CanvasMutationRequest request) => RestoreHistory(request, undo: false);

    private void RestoreHistory(CanvasMutationRequest request, bool undo)
    {
        lock (_gate)
        {
            EnsureOpen();
            RnoteCanvasEngine? candidate = null;
            try
            {
                void Prepare(CanvasArtifact proposed)
                {
                    // Validate donor version, checksum and canonical native-key bindings
                    // before the session changes either current content or its stacks.
                    using var validated = Open(CanvasArtifactCodec.Serialize(proposed));
                    var state = ReadPersistedState(proposed);
                    candidate = RnoteCanvasEngine.Open(Convert.FromBase64String(state.PayloadBase64));
                }
                var result = undo ? _session.Undo(request, Prepare) : _session.Redo(request, Prepare);
                RequireSuccess(result);
                if (candidate is not null)
                {
                    var prior = _engine;
                    _engine = candidate;
                    candidate = null;
                    prior.Dispose();
                }
            }
            finally { candidate?.Dispose(); }
        }
    }

    /// <summary>Match the precision of saved ink and include embedded PDF pages.
    /// Take the immutable snapshot under the lock, then paint away from input.</summary>
    public CanvasPaintFrame Paint(int edge)
    {
        string payload;
        lock (_gate)
        {
            EnsureOpen();
            payload = ReadPersistedState(_session.GetArtifactSnapshot()).PayloadBase64;
        }
        using var durable = RnoteCanvasEngine.Open(Convert.FromBase64String(payload));
        return durable.Paint(edge);
    }

    public RnoteRenderFrame Render()
    {
        lock (_gate)
        {
            EnsureOpen();
            var revision = _session.CurrentRevisionId;
            if (_renderedFrame is null || _renderedRevision != revision)
            {
                var artifact = _session.GetArtifactSnapshot();
                // Render the committed donor representation. Rnote rounds its
                // generated pen paths during serialization; showing the live
                // higher-precision path would visibly change after reopen.
                // Keep the active engine/history intact and cache by revision.
                var state = ReadPersistedState(artifact);
                using var durable = RnoteCanvasEngine.Open(Convert.FromBase64String(state.PayloadBase64));
                _renderedFrame = durable.Render();
                _renderedRevision = artifact.RevisionId;
            }
            return _renderedFrame with { Svg = (byte[])_renderedFrame.Svg.Clone() };
        }
    }
    public byte[] Serialize() { lock (_gate) { EnsureOpen(); return CanvasArtifactCodec.Serialize(_session.GetArtifactSnapshot()); } }
    public byte[] ExportRnote() { lock (_gate) { EnsureOpen(); return _engine.Save(); } }

    /// <summary>
    /// Read-only domain export for an already authorized host. Exact canonical
    /// IDs and current artifact revision select native entities; missing legacy
    /// or imported bindings fail explicitly rather than exporting the document.
    /// This method does not grant Files/Home read authority.
    /// </summary>
    public byte[] ExportCanonicalStrokeSelection(IEnumerable<Guid> strokeIds, Guid expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(strokeIds);
        var captured = new List<Guid>();
        foreach (var id in strokeIds)
        {
            if (captured.Count == 1_000_000) throw new ArgumentException("Canvas selection exceeds its entity limit.", nameof(strokeIds));
            captured.Add(id);
        }
        if (captured.Count == 0 || captured.Any(id => id == Guid.Empty) || captured.Distinct().Count() != captured.Count)
            throw new ArgumentException("Canvas selection requires unique nonempty stroke IDs.", nameof(strokeIds));
        lock (_gate)
        {
            EnsureOpen();
            var artifact = _session.GetArtifactSnapshot();
            if (expectedRevision == Guid.Empty || artifact.RevisionId != expectedRevision)
                throw new InvalidOperationException("Canvas selection targets a stale artifact revision.");
            var existing = artifact.Pages.SelectMany(page => page.Strokes).Select(stroke => stroke.StrokeId).ToHashSet();
            if (captured.Any(id => !existing.Contains(id)))
                throw new InvalidOperationException("Canvas selection contains a stroke outside the current canonical artifact.");
            var bindings = ReadPersistedState(artifact).NativeStrokeKeys;
            if (bindings is null || captured.Any(id => !bindings.ContainsKey(id)))
                throw new NotSupportedException("This Canvas selection has no retained canonical-to-native entity binding.");
            return _engine.ExportSelectedStrokes(captured.Select(id => bindings[id]));
        }
    }
    public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; _engine.Dispose(); } }

    private static void RequireSuccess(CanvasApiResult<CanvasMutationResult> result)
    {
        if (!result.IsSuccess) throw new InvalidOperationException($"{result.Error!.Code}: {result.Error.Message}");
    }
    private void EnsureOpen() => ObjectDisposedException.ThrowIf(_disposed, this);
    private static CanvasCompatibilityIssue PrecisionIssue(Guid id) => new(id.ToString(), "Donor numeric precision", CanvasCompatibilityDisposition.Degraded,
        "Rnote serializes applicable generated path geometry and pressure fields to three decimal places. Previews use durable donor precision; canonical native stroke samples retain their original precision and tilt.");
    private static RnotePersistedState ReadPersistedState(CanvasArtifact artifact) =>
        artifact.DocumentSettings.Properties[StateKey].Deserialize<RnotePersistedState>() ?? throw new InvalidDataException("Canvas Rnote state is empty.");

    private static CanvasDocumentSettings SettingsWithEngineState(CanvasDocumentSettings settings, RnoteCanvasEngine engine, CanvasImportCompatibilityReport report,
        IReadOnlyDictionary<Guid, ulong>? nativeStrokeKeys = null)
    {
        var bytes = engine.Save();
        var retained = nativeStrokeKeys ?? (settings.Properties.TryGetValue(StateKey, out var prior)
            ? prior.Deserialize<RnotePersistedState>()?.NativeStrokeKeys : null);
        var payload = new RnotePersistedState(1, DonorRevision, Convert.ToBase64String(bytes), Convert.ToHexString(SHA256.HashData(bytes)), report,
            retained is null ? null : new Dictionary<Guid, ulong>(retained), Producer.Value);
        var properties = new Dictionary<string, JsonElement>(settings.Properties, StringComparer.Ordinal) { [StateKey] = JsonSerializer.SerializeToElement(payload) };
        return settings with { Properties = properties };
    }

    private static void ValidateNativeStrokeBindings(CanvasArtifact artifact, RnoteCanvasEngine engine)
    {
        if (!artifact.DocumentSettings.Properties.TryGetValue(StateKey, out var state)) return;
        var bindings = state.Deserialize<RnotePersistedState>()?.NativeStrokeKeys;
        if (bindings is null || bindings.Count == 0)
        {
            if (artifact.Pages.SelectMany(page => page.Strokes).Any(stroke => stroke.PathGeometry is not null))
                throw new InvalidDataException("Authoritative paths require retained native identity.");
            return;
        }
        if (bindings.Count > 1_000_000 || bindings.Keys.Any(id => id == Guid.Empty) || bindings.Values.Distinct().Count() != bindings.Count)
            throw new InvalidDataException("Canvas native stroke bindings have invalid or duplicate identity.");
        var canonical = artifact.Pages.SelectMany(page => page.Strokes).Select(stroke => stroke.StrokeId).ToHashSet();
        if (bindings.Keys.Any(id => !canonical.Contains(id)))
            throw new InvalidDataException("Canvas native stroke binding targets an absent canonical stroke.");
        var native = engine.ReadStrokeKeys().ToHashSet();
        if (bindings.Values.Any(key => !native.Contains(key)))
            throw new InvalidDataException("Canvas native stroke binding targets an absent persisted native entity.");
        foreach (var stroke in artifact.Pages.SelectMany(page => page.Strokes).Where(stroke => stroke.PathGeometry is not null))
        {
            if (!bindings.TryGetValue(stroke.StrokeId, out var key))
                throw new InvalidDataException("Authoritative path has no retained native identity.");
            var exported = engine.ExportSelectedStrokes([key]);
            using var compressed = new MemoryStream(exported, writable: false);
            using var zip = new GZipStream(compressed, CompressionMode.Decompress);
            using var expanded = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = zip.Read(buffer)) != 0)
            {
                if (expanded.Length + count > 256L * 1024 * 1024)
                    throw new InvalidDataException("Authoritative path native expansion exceeds its bound.");
                expanded.Write(buffer, 0, count);
            }
            expanded.Position = 0;
            using var document = JsonDocument.Parse(expanded);
            var brushes = document.RootElement.GetProperty("data").GetProperty("engine_snapshot")
                .GetProperty("stroke_components").EnumerateArray()
                .Select(slot => slot.GetProperty("value"))
                .Where(value => value.ValueKind == JsonValueKind.Object && value.TryGetProperty("brushstroke", out _)).ToArray();
            if (brushes.Length != 1)
                throw new InvalidDataException("Authoritative path export must contain exactly its owning brush stroke.");
            long segmentBudget = 8192;
            var genuine = CanvasRnoteSplitMaterializer.DecodePath(brushes[0].GetProperty("brushstroke").GetProperty("path"), ref segmentBudget);
            if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(genuine), JsonSerializer.SerializeToElement(stroke.PathGeometry)))
                throw new InvalidDataException("Canonical authoritative path disagrees with its retained donor geometry.");
        }
    }

    private sealed record RnotePersistedState(int SchemaVersion, string DonorRevision, string PayloadBase64, string Sha256,
        CanvasImportCompatibilityReport CompatibilityReport, IReadOnlyDictionary<Guid, ulong>? NativeStrokeKeys = null,
        RendererSource? Renderer = null);
}
