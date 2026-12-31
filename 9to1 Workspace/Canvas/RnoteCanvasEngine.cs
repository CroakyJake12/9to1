using System.Runtime.InteropServices;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace HavenOS.Apps.Canvas;

public sealed record CanvasPaintFrame(double X, double Y, double Width, double Height, CanvasRasterFrame Raster);

public sealed record CanvasPdfPages(int First = 0, int Last = 0, bool ShowBorders = true, uint BorderRgba = 0x63778EFF);

public sealed record RnoteRenderFrame(double X, double Y, double Width, double Height, byte[] Svg);

/// <summary>The native donor completed an external-import attempt without publishing an
/// engine. Its Result error does not distinguish malformed, unsupported and other donor refusals.</summary>
public sealed class CanvasExternalImportRefusedException : Exception
{
    internal CanvasExternalImportRefusedException(string sourceFormat, int nativeStatus)
        : base("The drawing engine declined this import; no Canvas document was created.")
    { SourceFormat = sourceFormat; NativeStatus = nativeStatus; }
    public string SourceFormat { get; }
    public int NativeStatus { get; }
}

/// <summary>Managed ownership boundary for the controlled Rnote drawing engine.</summary>
public sealed class RnoteCanvasEngine : IDisposable
{
    private const string Library = "cakeos_canvas_rnote_poc";
    private const int MaximumPayloadBytes = 256 * 1024 * 1024;
    public const int MaximumStrokeSamples = 1_000_000;
    private readonly object _gate = new();
    private readonly EngineHandle _handle;

    private RnoteCanvasEngine(IntPtr handle)
    {
        if (handle == IntPtr.Zero) throw new InvalidOperationException("Rnote failed to create the drawing engine.");
        _handle = new EngineHandle(handle);
    }

    public static RnoteCanvasEngine Create()
    {
        VerifyAbi();
        return new RnoteCanvasEngine(Native.New());
    }

    public static RnoteCanvasEngine Open(byte[] bytes)
    {
        var captured = CaptureCompressedPayload(bytes);
        VerifyAbi();
        Check(Native.Open(captured, (nuint)captured.Length, out var handle), "open Rnote document");
        return new RnoteCanvasEngine(handle);
    }

    public static RnoteCanvasEngine ImportXopp(byte[] bytes, double dpi = 96)
    {
        var captured = CaptureCompressedPayload(bytes);
        if (!double.IsFinite(dpi) || dpi is < 1 or > 2400) throw new ArgumentOutOfRangeException(nameof(dpi));
        VerifyAbi();
        Check(Native.ImportXopp(captured, (nuint)captured.Length, dpi, out var handle), "import Xournal++ document");
        return new RnoteCanvasEngine(handle);
    }

    internal static RnoteCanvasEngine ImportPdf(byte[] source, CanvasPdfPages pages)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pages);
        if (source.Length is 0 or > MaximumPayloadBytes)
            throw new InvalidDataException("Choose a PDF between 1 byte and 256 MB.");
        if (pages.First < 0 || pages.Last < pages.First || pages.First == 0 && pages.Last != 0)
            throw new InvalidDataException("Choose all pages or a range starting at page 1 or later.");
        VerifyAbi();
        var data = source.ToArray();
        var status = Native.ImportPdf(data, (nuint)data.Length, (uint)pages.First, (uint)pages.Last,
            pages.ShowBorders ? 1u : 0u, pages.BorderRgba, out var handle);
        if (status == 0 && handle != IntPtr.Zero) return new RnoteCanvasEngine(handle);
        if (status == -4 && handle == IntPtr.Zero)
            throw new InvalidDataException("These PDF pages could not be opened. Check that the file is unlocked and try a shorter range.");
        throw new InvalidOperationException($"Canvas could not load these pages. Import status {status}.");
    }

    private static RnoteCanvasEngine ImportPicture(byte[] bytes, string format)
    {
        if (bytes.Length is 0 or > 24 * 1024 * 1024) throw new InvalidDataException("Choose a picture up to 24 MB.");
        var data = bytes.ToArray();
        if (format == "svg")
        {
            try { CanvasSvgRasterizer.ValidateVectorDocument(data); }
            catch (NotSupportedException ex)
            {
                throw new InvalidDataException("Choose a self-contained SVG without scripts, stylesheets or linked images.", ex);
            }
        }
        VerifyAbi();
        var kind = format switch { "png" => 1u, "svg" => 3u, _ => 2u };
        var status = Native.ImportPicture(data, (nuint)data.Length, kind, out var handle);
        if (status == 0 && handle != IntPtr.Zero) return new RnoteCanvasEngine(handle);
        if (status == -4 && handle == IntPtr.Zero)
            throw new InvalidDataException("The picture could not be read. Check its format and dimensions.");
        throw new InvalidOperationException($"The picture could not be opened. Import status {status}.");
    }

    // Only external import uses a recoverable donor-refusal result. Saved-document Open,
    // direct engine callers and every unrelated native operation keep their existing faults.
    internal static RnoteCanvasEngine ImportDrawingSource(byte[] bytes, string format, double dpi)
    {
        if (format is "png" or "jpg" or "jpeg" or "svg")
            return ImportPicture(bytes, format);
        if (format is not ("rnote" or "xopp"))
            throw new NotSupportedException($"Rnote import does not support '{format}'.");
        var captured = CaptureCompressedPayload(bytes);
        if (format == "xopp" && (!double.IsFinite(dpi) || dpi is < 1 or > 2400))
            throw new ArgumentOutOfRangeException(nameof(dpi));
        VerifyAbi();
        IntPtr handle;
        var status = format == "rnote"
            ? Native.Open(captured, (nuint)captured.Length, out handle)
            : Native.ImportXopp(captured, (nuint)captured.Length, dpi, out handle);
        if (status == 0 && handle != IntPtr.Zero) return new RnoteCanvasEngine(handle);
        // The maintained FFI clears out_handle before donor conversion and publishes it
        // only on Ok. EngineError(-4) + null is a completed refusal with no native owner;
        // panic(-5), ABI/load failures and every other status/handle pair remain unexpected.
        if (status == -4 && handle == IntPtr.Zero)
            throw new CanvasExternalImportRefusedException(format, status);
        throw new InvalidOperationException($"Canvas received an unexpected native import outcome; Rnote status {status}, published handle {handle != IntPtr.Zero}.");
    }

    public void DrawStroke(IReadOnlyList<RnotePointerSample> samples, CanvasRnoteInkStyle? style = null)
        => DrawCapturedStroke(CaptureSamples(samples), style ?? CanvasRnoteInkStyle.Default);

    internal static ImmutableArray<RnotePointerSample> CaptureSamples(IReadOnlyList<RnotePointerSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var captured = ImmutableArray.CreateBuilder<RnotePointerSample>();
        // Count/indexers and a second enumeration may observe different values
        // on caller-owned lists. Bound the actual enumeration before allocation
        // can grow indefinitely; validation and native input use only this copy.
        foreach (var sample in samples)
        {
            if (captured.Count == MaximumStrokeSamples)
                throw new ArgumentException("The stroke exceeds the supported sample limit.", nameof(samples));
            captured.Add(sample);
        }
        if (captured.Count < 2 || captured.Any(sample => !sample.IsValid))
            throw new ArgumentException("A stroke requires at least two finite pointer samples with pressure in 0..1.", nameof(samples));
        return captured.ToImmutable();
    }

    internal void DrawCapturedStroke(ImmutableArray<RnotePointerSample> samples, CanvasRnoteInkStyle? style = null)
    {
        style ??= CanvasRnoteInkStyle.Default;
        var resolved = style.ValidateAndResolve();
        lock (_gate)
        {
            EnsureOpen();
            // Match the canonical resolved brush properties retained alongside
            // the donor snapshot. Existing imported strokes keep their own style.
            Check(Native.SetTool(_handle, resolved.Tool), "select ink instrument");
            Check(Native.SetPenStyle(_handle, resolved.Tool, resolved.Red, resolved.Green, resolved.Blue, resolved.Alpha,
                style.BaseWidth), "configure ink style");
            if (style.TextureSeed is { } seed)
                Check(Native.SetTexture(_handle, seed), "set pencil texture");
            if (style.IsShape)
            {
                if (samples.Length != 2) throw new InvalidDataException("A shape needs two endpoints.");
                var builder = style.Kind switch
                {
                    CanvasRnoteInkKind.Rectangle => 0u, CanvasRnoteInkKind.Ellipse => 1u,
                    CanvasRnoteInkKind.Line => 2u, CanvasRnoteInkKind.Arrow => 3u,
                    _ => throw new InvalidDataException("This shape is unavailable.")
                };
                Check(Native.SetShape(_handle, builder), "select shape");
                var start = samples[0];
                var end = samples[1];
                if (style.Kind is CanvasRnoteInkKind.Rectangle or CanvasRnoteInkKind.Ellipse)
                {
                    // The editor retains opposite corners. Rnote's ellipse builder
                    // starts at the centre and its rectangle needs positive extents.
                    start = style.Kind == CanvasRnoteInkKind.Ellipse
                        ? new((start.X + end.X) * .5, (start.Y + end.Y) * .5, .5)
                        : new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), .5);
                    end = new(Math.Max(samples[0].X, end.X), Math.Max(samples[0].Y, end.Y), .5);
                }
                Check(Native.Begin(_handle, start), "begin shape");
                // The builder reads its last Down event to finalise the geometry.
                Check(Native.Append(_handle, end), "size shape");
                Check(Native.End(_handle, end), "finish shape");
                return;
            }
            Check(Native.Begin(_handle, samples[0]), "begin stroke");
            for (var index = 1; index < samples.Length - 1; index++) Check(Native.Append(_handle, samples[index]), "append stroke");
            Check(Native.End(_handle, samples[^1]), "end stroke");
        }
    }

    public void EraseWholeStrokes(IReadOnlyList<RnotePointerSample> samples, double width)
    {
        var captured = CaptureSamples(samples);
        if (!double.IsFinite(width) || width is < 1 or > 500)
            throw new ArgumentException("Native eraser width must be finite and in 1..500.", nameof(width));
        lock (_gate)
        {
            EnsureOpen();
            Check(Native.SetEraser(_handle, width, 0), "configure native trash-colliding eraser");
            Check(Native.SetTool(_handle, 2), "select genuine eraser");
            Check(Native.Begin(_handle, captured[0]), "begin eraser stroke");
            for (var index = 1; index < captured.Length - 1; index++) Check(Native.Append(_handle, captured[index]), "append eraser stroke");
            Check(Native.End(_handle, captured[^1]), "end eraser stroke");
        }
    }

    public bool Undo() { lock (_gate) { EnsureOpen(); return Changed(Native.Undo(_handle), "undo"); } }
    public bool Redo() { lock (_gate) { EnsureOpen(); return Changed(Native.Redo(_handle), "redo"); } }

    public bool SupportsStructuredStrokeMutation
    {
        get
        {
            lock (_gate)
            {
                EnsureOpen();
                try { return Native.StrokeMutationApiVersion() == 1; }
                catch (EntryPointNotFoundException) { return false; }
            }
        }
    }

    public bool SupportsSplitEraseCandidate
    {
        get { lock (_gate) { EnsureOpen(); try { return Native.SplitEraseApiVersion() == 1; }
            catch (EntryPointNotFoundException) { return false; } } }
    }

    /// <summary>Genuine SplitColliding on a detached donor. This instance never mutates.</summary>
    public RnoteSplitCandidate CreateSplitEraseCandidate(IReadOnlyList<RnotePointerSample> samples, double width)
    {
        var captured = CaptureSamples(samples);
        if (!double.IsFinite(width) || width is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(width));
        lock (_gate)
        {
            EnsureOpen();
            if (!SupportsSplitEraseCandidate) throw new NotSupportedException("The donor does not expose exact split materialization.");
            var native = new NativeBuffer(); var receipt = new NativeBuffer();
            try
            {
                Check(Native.SplitEraseCandidate(_handle, captured.ToArray(), (nuint)captured.Length, width, out native, out receipt),
                    "prepare genuine detached split eraser candidate");
                if (receipt.Length > 64 * 1024 * 1024) throw new InvalidDataException("Split receipt exceeds supported materialization size.");
                return new(CopyDrawingPayload(native.Data, native.Length), Copy(receipt.Data, receipt.Length));
            }
            finally { Native.ReleaseBuffer(ref native); Native.ReleaseBuffer(ref receipt); }
        }
    }

    public bool SupportsQuickEraseTarget
    {
        get { lock (_gate) { EnsureOpen(); try { return Native.QuickEraseApiVersion() == 1; }
            catch (EntryPointNotFoundException) { return false; } } }
    }

    /// <summary>Read-only actual donor hitboxes/render order. Null is a miss.</summary>
    public ulong? FindQuickEraseTarget(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentException("Quick erase coordinates must be finite.");
        lock (_gate)
        {
            EnsureOpen();
            if (!SupportsQuickEraseTarget) throw new NotSupportedException("The donor does not expose genuine Quick erase targeting.");
            Check(Native.QuickEraseTarget(_handle, x, y, out var key), "resolve native Quick erase target");
            return key == 0 ? null : key;
        }
    }

    public void DeleteStroke(ulong key)
    {
        lock (_gate)
        {
            EnsureOpen();
            if (!SupportsStructuredStrokeMutation) throw new NotSupportedException("The donor does not expose keyed stroke edits.");
            Check(Native.DeleteStroke(_handle, key), "delete native stroke");
        }
    }

    public void TranslateStroke(ulong key, double deltaX, double deltaY)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
            throw new ArgumentException("Native stroke translation must be finite.");
        lock (_gate)
        {
            EnsureOpen();
            if (!SupportsStructuredStrokeMutation) throw new NotSupportedException("The donor does not expose keyed stroke edits.");
            Check(Native.TranslateStroke(_handle, key, deltaX, deltaY), "translate native stroke");
        }
    }

    public bool SupportsStructuredSelectionExport
    {
        get
        {
            lock (_gate)
            {
                EnsureOpen();
                try { return Native.SelectionApiVersion() == 1; }
                catch (EntryPointNotFoundException) { return false; }
            }
        }
    }

    public ImmutableArray<ulong> ReadStrokeKeys()
    {
        lock (_gate)
        {
            EnsureOpen();
            RequireSelectionExport();
            var buffer = new NativeBuffer();
            try
            {
                Check(Native.StrokeKeys(_handle, out buffer), "read native stroke keys");
                if (buffer.Length == 0) return [];
                if (buffer.Length % 8 != 0 || buffer.Length > MaximumStrokeSamples * 8)
                    throw new InvalidDataException("Native stroke key buffer exceeds its packed u64 contract.");
                var bytes = Copy(buffer.Data, buffer.Length);
                var keys = ImmutableArray.CreateBuilder<ulong>(bytes.Length / 8);
                for (var offset = 0; offset < bytes.Length; offset += 8)
                    keys.Add(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset, 8)));
                if (keys.Distinct().Count() != keys.Count) throw new InvalidDataException("The native snapshot contains duplicate stroke keys.");
                return keys.MoveToImmutable();
            }
            finally { Native.ReleaseBuffer(ref buffer); }
        }
    }

    public ImmutableArray<ulong> ReadRenderedStrokeKeys()
    {
        lock (_gate)
        {
            EnsureOpen();
            if (!SupportsQuickEraseTarget) throw new NotSupportedException("The donor does not expose retained render ordering.");
            var buffer = new NativeBuffer();
            try
            {
                Check(Native.RenderedStrokeKeys(_handle, out buffer), "read native render-order keys");
                if (buffer.Length == 0) return [];
                if (buffer.Length % 8 != 0 || buffer.Length > MaximumStrokeSamples * 8)
                    throw new InvalidDataException("Native stroke key buffer exceeds its packed u64 contract.");
                var bytes = Copy(buffer.Data, buffer.Length);
                var keys = ImmutableArray.CreateBuilder<ulong>(bytes.Length / 8);
                for (var offset = 0; offset < bytes.Length; offset += 8)
                    keys.Add(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset, 8)));
                if (keys.Distinct().Count() != keys.Count) throw new InvalidDataException("The native snapshot contains duplicate stroke keys.");
                return keys.MoveToImmutable();
            }
            finally { Native.ReleaseBuffer(ref buffer); }
        }
    }

    public byte[] ExportSelectedStrokes(IEnumerable<ulong> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var captured = new List<ulong>();
        foreach (var key in keys)
        {
            if (captured.Count == MaximumStrokeSamples) throw new ArgumentException("Native selection exceeds its key limit.", nameof(keys));
            captured.Add(key);
        }
        if (captured.Count == 0 || captured.Distinct().Count() != captured.Count)
            throw new ArgumentException("Native selection requires unique nonempty stroke keys.", nameof(keys));
        var owned = captured.ToArray();
        lock (_gate)
        {
            EnsureOpen();
            RequireSelectionExport();
            var buffer = new NativeBuffer();
            try { Check(Native.ExportSelected(_handle, owned, (nuint)owned.Length, out buffer), "export selected native strokes"); return CopyDrawingPayload(buffer.Data, buffer.Length); }
            finally { Native.ReleaseBuffer(ref buffer); }
        }
    }

    private void RequireSelectionExport()
    {
        if (!SupportsStructuredSelectionExport)
            throw new NotSupportedException("The installed Rnote bridge has no structured-selection API v1.");
    }

    public byte[] Save()
    {
        lock (_gate)
        {
            EnsureOpen();
            var buffer = new NativeBuffer();
            try { Check(Native.Save(_handle, out buffer), "save drawing state"); return CopyDrawingPayload(buffer.Data, buffer.Length); }
            finally { Native.ReleaseBuffer(ref buffer); }
        }
    }

    /// <summary>Use only on an isolated export instance.</summary>
    public void AddExportBlock(byte[] png, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (png.Length is <= 0 or > 24 * 1024 * 1024) throw new InvalidDataException("The block image is too large.");
        var owned = png.ToArray();
        lock (_gate)
        {
            EnsureOpen();
            Check(Native.AddExportBlock(_handle, owned, (nuint)owned.Length, x, y, width, height), "include this block in the export");
        }
    }

    public byte[] ExportPdf()
    {
        lock (_gate)
        {
            EnsureOpen();
            var buffer = new NativeBuffer();
            try
            {
                Check(Native.ExportPdf(_handle, out buffer), "export PDF");
                var pdf = Copy(buffer.Data, buffer.Length);
                if (!pdf.AsSpan().StartsWith("%PDF-"u8))
                    throw new InvalidDataException("The drawing engine returned an invalid PDF.");
                return pdf;
            }
            finally { Native.ReleaseBuffer(ref buffer); }
        }
    }

    public CanvasPaintFrame Paint(int edge, bool inkOnly = false)
    {
        if (edge is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(edge));
        lock (_gate)
        {
            EnsureOpen();
            var frame = new NativeFrame();
            try
            {
                Check(Native.RenderPixels(_handle, (uint)edge, inkOnly ? 1u : 0u, out frame, out var w, out var h), "paint the drawing");
                if (frame.Format != 2 || frame.CoordinateSpace != 1 || !double.IsFinite(frame.X) || !double.IsFinite(frame.Y)
                    || !double.IsFinite(frame.Width) || !double.IsFinite(frame.Height) || frame.Width <= 0 || frame.Height <= 0
                    || w == 0 || h == 0 || w > edge || h > edge || frame.Length != w * h * 4)
                    throw new InvalidDataException("The drawing engine returned an invalid image.");
                return new(frame.X, frame.Y, frame.Width, frame.Height,
                    new((int)w, (int)h, (int)w * 4, Copy(frame.Data, frame.Length)));
            }
            finally { Native.ReleaseFrame(ref frame); }
        }
    }

    public RnoteRenderFrame Render() => RenderCore(inkOnly: false);
    internal RnoteRenderFrame RenderInk() => RenderCore(inkOnly: true);

    private RnoteRenderFrame RenderCore(bool inkOnly)
    {
        lock (_gate)
        {
            EnsureOpen();
            var frame = new NativeFrame();
            try
            {
                Check(inkOnly ? Native.RenderInk(_handle, out frame) : Native.Render(_handle, out frame), "render drawing");
                if (frame.Format != 1 || frame.CoordinateSpace != 1 || !double.IsFinite(frame.X) || !double.IsFinite(frame.Y)
                    || !double.IsFinite(frame.Width) || !double.IsFinite(frame.Height) || frame.Width <= 0 || frame.Height <= 0)
                    throw new InvalidDataException("The Rnote engine returned an unsupported render frame.");
                return new RnoteRenderFrame(frame.X, frame.Y, frame.Width, frame.Height, Copy(frame.Data, frame.Length));
            }
            finally { Native.ReleaseFrame(ref frame); }
        }
    }

    public void Dispose() { lock (_gate) _handle.Dispose(); }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
    private static void VerifyAbi()
    {
        if (Native.AbiVersion() != 3) throw new NotSupportedException("Canvas requires Rnote bridge ABI 3.");
    }
    private static byte[] CaptureCompressedPayload(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is 0 or > MaximumPayloadBytes) throw new InvalidDataException("Drawing payload size is outside the supported limit.");
        var captured = bytes.ToArray();
        ValidateOwnedCompressedPayload(captured);
        return captured;
    }
    private static byte[] CopyDrawingPayload(IntPtr data, nuint length)
    {
        var bytes = Copy(data, length);
        // A native edited state must satisfy the same bounded representation
        // accepted by Open. Highly compressible output cannot evade the limit
        // or produce an artifact that its own importer refuses to reopen.
        ValidateOwnedCompressedPayload(bytes);
        return bytes;
    }
    private static void ValidateOwnedCompressedPayload(byte[] captured)
    {
        // Both maintained Rnote and Xournal++ readers consume gzip. Bound the
        // actual expansion before entering native parsers, using this same
        // owned copy throughout validation and the native call.
        using var source = new MemoryStream(captured, writable: false);
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        Span<byte> buffer = stackalloc byte[8192];
        long expanded = 0;
        int read;
        while ((read = gzip.Read(buffer)) != 0)
        {
            expanded += read;
            if (expanded > MaximumPayloadBytes) throw new InvalidDataException("The expanded drawing payload exceeds the supported native parser limit.");
        }
        if (expanded == 0) throw new InvalidDataException("The expanded drawing payload is empty.");
    }
    private static byte[] Copy(IntPtr data, nuint length)
    {
        if (data == IntPtr.Zero || length is 0 or > MaximumPayloadBytes) throw new InvalidDataException("The Rnote engine returned an invalid payload.");
        var bytes = new byte[checked((int)length)];
        Marshal.Copy(data, bytes, 0, bytes.Length);
        return bytes;
    }
    private static bool Changed(int status, string action) { Check(status, action); return status == 0; }
    private static void Check(int status, string action)
    {
        if (status is 0 or 1) return;
        throw new InvalidOperationException($"Canvas could not {action}; Rnote status {status}.");
    }

    private sealed class EngineHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public EngineHandle(IntPtr value) : base(true) => SetHandle(value);
        protected override bool ReleaseHandle() { Native.Free(handle); return true; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeBuffer { public IntPtr Data; public nuint Length; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeFrame
    {
        public uint Format; public uint CoordinateSpace;
        public double X; public double Y; public double Width; public double Height;
        public IntPtr Data; public nuint Length;
    }
    private static class Native
    {
        [DllImport(Library, EntryPoint = "cake_canvas_abi_version", CallingConvention = CallingConvention.Cdecl)] internal static extern uint AbiVersion();
        [DllImport(Library, EntryPoint = "cake_canvas_selection_api_version", CallingConvention = CallingConvention.Cdecl)] internal static extern uint SelectionApiVersion();
        [DllImport(Library, EntryPoint = "cake_canvas_stroke_keys", CallingConvention = CallingConvention.Cdecl)] internal static extern int StrokeKeys(EngineHandle handle, out NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_export_selected_strokes", CallingConvention = CallingConvention.Cdecl)] internal static extern int ExportSelected(EngineHandle handle, ulong[] keys, nuint count, out NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_engine_new", CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr New();
        [DllImport(Library, EntryPoint = "cake_canvas_engine_free", CallingConvention = CallingConvention.Cdecl)] internal static extern void Free(IntPtr handle);
        [DllImport(Library, EntryPoint = "cake_canvas_engine_from_rnote", CallingConvention = CallingConvention.Cdecl)] internal static extern int Open(byte[] bytes, nuint length, out IntPtr handle);
        [DllImport(Library, EntryPoint = "cake_canvas_engine_from_picture", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ImportPicture(byte[] bytes, nuint length, uint kind, out IntPtr handle);
        [DllImport(Library, EntryPoint = "cake_canvas_add_export_block", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int AddExportBlock(EngineHandle handle, byte[] bytes, nuint length,
            double x, double y, double width, double height);
        [DllImport(Library, EntryPoint = "cake_canvas_export_pdf", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ExportPdf(EngineHandle handle, out NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_engine_from_pdf", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ImportPdf(byte[] bytes, nuint length, uint first, uint last, uint borders, uint color, out IntPtr handle);
        [DllImport(Library, EntryPoint = "cake_canvas_engine_from_xopp", CallingConvention = CallingConvention.Cdecl)] internal static extern int ImportXopp(byte[] bytes, nuint length, double dpi, out IntPtr handle);
        [DllImport(Library, EntryPoint = "cake_canvas_begin_stroke", CallingConvention = CallingConvention.Cdecl)] internal static extern int Begin(EngineHandle handle, RnotePointerSample sample);
        [DllImport(Library, EntryPoint = "cake_canvas_update_stroke", CallingConvention = CallingConvention.Cdecl)] internal static extern int Append(EngineHandle handle, RnotePointerSample sample);
        [DllImport(Library, EntryPoint = "cake_canvas_end_stroke", CallingConvention = CallingConvention.Cdecl)] internal static extern int End(EngineHandle handle, RnotePointerSample sample);
        [DllImport(Library, EntryPoint = "cake_canvas_set_pen_style", CallingConvention = CallingConvention.Cdecl)] internal static extern int SetPenStyle(EngineHandle handle, uint tool, double red, double green, double blue, double alpha, double width);
        [DllImport(Library, EntryPoint = "cake_canvas_set_stroke_tool", CallingConvention = CallingConvention.Cdecl)] internal static extern int SetTool(EngineHandle handle, uint tool);
        [DllImport(Library, EntryPoint = "cake_canvas_set_texture", CallingConvention = CallingConvention.Cdecl)] internal static extern int SetTexture(EngineHandle handle, uint seed);
        [DllImport(Library, EntryPoint = "cake_canvas_set_shape", CallingConvention = CallingConvention.Cdecl)] internal static extern int SetShape(EngineHandle handle, uint shape);
        [DllImport(Library, EntryPoint = "cake_canvas_set_eraser", CallingConvention = CallingConvention.Cdecl)] internal static extern int SetEraser(EngineHandle handle, double width, uint style);
        [DllImport(Library, EntryPoint = "cake_canvas_stroke_mutation_api_version", CallingConvention = CallingConvention.Cdecl)] internal static extern uint StrokeMutationApiVersion();
        [DllImport(Library, EntryPoint = "cake_canvas_split_erase_api_version", CallingConvention = CallingConvention.Cdecl)] internal static extern uint SplitEraseApiVersion();
        [DllImport(Library, EntryPoint = "cake_canvas_split_erase_candidate", CallingConvention = CallingConvention.Cdecl)] internal static extern int SplitEraseCandidate(EngineHandle handle, RnotePointerSample[] samples, nuint count, double width, out NativeBuffer native, out NativeBuffer receipt);
        [DllImport(Library, EntryPoint = "cake_canvas_quick_erase_api_version", CallingConvention = CallingConvention.Cdecl)] internal static extern uint QuickEraseApiVersion();
        [DllImport(Library, EntryPoint = "cake_canvas_rendered_stroke_keys", CallingConvention = CallingConvention.Cdecl)] internal static extern int RenderedStrokeKeys(EngineHandle handle, out NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_quick_erase_target", CallingConvention = CallingConvention.Cdecl)] internal static extern int QuickEraseTarget(EngineHandle handle, double x, double y, out ulong key);
        [DllImport(Library, EntryPoint = "cake_canvas_delete_stroke", CallingConvention = CallingConvention.Cdecl)] internal static extern int DeleteStroke(EngineHandle handle, ulong key);
        [DllImport(Library, EntryPoint = "cake_canvas_translate_stroke", CallingConvention = CallingConvention.Cdecl)] internal static extern int TranslateStroke(EngineHandle handle, ulong key, double deltaX, double deltaY);
        [DllImport(Library, EntryPoint = "cake_canvas_undo", CallingConvention = CallingConvention.Cdecl)] internal static extern int Undo(EngineHandle handle);
        [DllImport(Library, EntryPoint = "cake_canvas_redo", CallingConvention = CallingConvention.Cdecl)] internal static extern int Redo(EngineHandle handle);
        [DllImport(Library, EntryPoint = "cake_canvas_save_rnote", CallingConvention = CallingConvention.Cdecl)] internal static extern int Save(EngineHandle handle, out NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_buffer_release", CallingConvention = CallingConvention.Cdecl)] internal static extern void ReleaseBuffer(ref NativeBuffer buffer);
        [DllImport(Library, EntryPoint = "cake_canvas_render_frame", CallingConvention = CallingConvention.Cdecl)] internal static extern int Render(EngineHandle handle, out NativeFrame frame);
        [DllImport(Library, EntryPoint = "cake_canvas_render_ink", CallingConvention = CallingConvention.Cdecl)] internal static extern int RenderInk(EngineHandle handle, out NativeFrame frame);
        [DllImport(Library, EntryPoint = "cake_canvas_render_pixels", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int RenderPixels(EngineHandle handle, uint edge, uint selection, out NativeFrame frame, out uint width, out uint height);
        [DllImport(Library, EntryPoint = "cake_canvas_render_frame_release", CallingConvention = CallingConvention.Cdecl)] internal static extern void ReleaseFrame(ref NativeFrame frame);
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct RnotePointerSample(double X, double Y, double Pressure, double TiltX = 0, double TiltY = 0)
{
    public bool IsValid => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Pressure)
        && double.IsFinite(TiltX) && double.IsFinite(TiltY) && Pressure is >= 0 and <= 1;
}
