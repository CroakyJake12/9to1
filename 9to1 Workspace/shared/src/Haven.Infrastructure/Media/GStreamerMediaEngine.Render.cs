using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Haven.Infrastructure.Media;

public sealed partial class GStreamerMediaEngine
{
    public bool CanExportFrames => _native?.CanExportFrames == true;

    /// <summary>Encode a frozen range of generated PNG frames. The native graph
    /// sees only an owned private staging directory and integer media settings.
    /// Only a successful end-of-stream may publish to the chosen destination.</summary>
    public Task ExportFramesAsync(IReadOnlyList<byte[]> source, int fps, string path,
        IProgress<string> progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        var frames = source.ToArray();
        if (frames.Length is < 1 or > 144 || fps is < 4 or > 30 ||
            !Path.IsPathFullyQualified(path) || !path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local MP4 destination and a supported sequence.");
        if (File.Exists(path)) throw new IOException("Choose a different file name. Your original is unchanged.");
        return Task.Run(async () =>
        {
            if (_native?.CanExportFrames != true) throw new NotSupportedException("MP4 export is unavailable on this device.");
            var root = Directory.CreateTempSubdirectory("9to1-motion-");
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".partial";
            var created = false;
            try
            {
                for (var i = 0; i < frames.Length; i++)
                {
                    if (frames[i].Length is < 40 or > 4000000) throw new InvalidDataException("Invalid video frame.");
                    token.ThrowIfCancellationRequested();
                    await File.WriteAllBytesAsync(Path.Combine(root.FullName, $"frame-{i:D4}.png"),
                        frames[i], token).ConfigureAwait(false);
                }
                progress.Report($"Encoding {frames.Length} frames · H.264");
                _native.Render(root.FullName, frames.Length, fps, token);
                token.ThrowIfCancellationRequested();
                var result = Path.Combine(root.FullName, "output.mp4");
                await using var input = new FileStream(result, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                var header = new byte[12];
                await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
                if (!header.AsSpan(4, 4).SequenceEqual("ftyp"u8) || input.Length < 256)
                    throw new InvalidDataException("The encoder did not produce a readable MP4.");
                input.Position = 0;
                await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    created = true;
                    await input.CopyToAsync(stream, token).ConfigureAwait(false);
                    stream.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(pending, path, false);
                created = false;
            }
            finally
            {
                if (created) File.Delete(pending);
                root.Delete(recursive: true);
            }
        }, token);
    }

    private sealed partial class GStreamerNative
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint ElementBus(nint element);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint TimedPop(nint bus, ulong nanoseconds, uint mask);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Structure(nint message);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void MessageUnref(nint message);

        private static readonly string[] FramePlugins =
            ["multifilesrc", "pngdec", "videoconvert", "videorate", "x264enc", "h264parse", "mp4mux", "filesink"];

        internal bool CanExportFrames => !_disposed && FramePlugins.All(HasFactory) &&
            NativeLibrary.TryGetExport(_library, "gst_element_get_bus", out _) &&
            NativeLibrary.TryGetExport(_library, "gst_bus_timed_pop_filtered", out _) &&
            NativeLibrary.TryGetExport(_library, "gst_message_get_structure", out _) &&
            NativeLibrary.TryGetExport(_library, "gst_message_unref", out _);

        internal void Render(string folder, int count, int rate, CancellationToken token)
        {
            if (folder.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '-' or '.' or ':' or '\\' or ' ')))
                throw new NotSupportedException("Choose a local temporary folder without special characters.");
            if (!CanExportFrames) throw new NotSupportedException("MP4 export is unavailable on this device.");
            var busOf = Load<ElementBus>("gst_element_get_bus");
            var wait = Load<TimedPop>("gst_bus_timed_pop_filtered");
            var structure = Load<Structure>("gst_message_get_structure");
            var release = Load<MessageUnref>("gst_message_unref");
            folder = folder.Replace('\\', '/');
            var graph = $"multifilesrc location=\"{folder}/frame-%04d.png\" start-index=0 stop-index={count - 1} " +
                $"caps=\"image/png,framerate=(fraction){rate}/1\" ! pngdec ! videoconvert ! videorate ! " +
                $"video/x-raw,format=I420,framerate={rate}/1 ! x264enc speed-preset=veryfast threads=4 " +
                $"pass=qual quantizer=17 key-int-max={rate * 2} ! h264parse ! mp4mux ! filesink location=\"{folder}/output.mp4\"";
            var pipeline = _parseLaunch(graph, out var error);
            if (error != 0 || pipeline == 0)
            {
                if (error != 0) _errorFree(error);
                if (pipeline != 0) _objectUnref(pipeline);
                throw new InvalidOperationException("The MP4 encoder could not prepare the video pipeline.");
            }
            nint bus = 0;
            try
            {
                bus = busOf(pipeline);
                if (bus == 0 || _setState(pipeline, 4) == 0)
                    throw new InvalidOperationException("The MP4 encoder could not start.");
                var started = Stopwatch.GetTimestamp();
                while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(3))
                {
                    token.ThrowIfCancellationRequested();
                    // GST_MESSAGE_EOS | GST_MESSAGE_ERROR. EOS carries no
                    // structure. A structured error must never commit a file.
                    var message = wait(bus, 100_000_000, 3);
                    if (message == 0) continue;
                    try
                    {
                        if (structure(message) != 0) throw new InvalidDataException("The encoder failed while writing the sequence.");
                        return;
                    }
                    finally { release(message); }
                }
                throw new InvalidOperationException("The encoder timed out without finishing the video.");
            }
            finally
            {
                try
                {
                    if (_setState(pipeline, 1) == 0 || _getState(pipeline, out var state, out _, 0) == 0 || state != 1)
                        throw new InvalidOperationException("Could not confirm that the encoder stopped.");
                }
                finally
                {
                    if (bus != 0) _objectUnref(bus);
                    _objectUnref(pipeline);
                }
            }
        }
    }
}
