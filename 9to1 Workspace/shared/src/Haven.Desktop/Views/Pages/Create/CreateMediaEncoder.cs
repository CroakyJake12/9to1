#if !ANDROID
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Haven.Application;

namespace Haven.Desktop.Views.Pages.Create;

/// <summary>Only the application reads sources or publishes a chosen path. Encoders
/// receive a bounded PCM mix or verified PNG frames, never project paths or URLs.</summary>
internal sealed class CreateMediaEncoder(ILocalMediaToolLocator tools)
{
    private static string? Tool(ILocalMediaToolLocator locator, string name)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "tools");
        var directory = OperatingSystem.IsLinux() ? Path.Combine(root, "create") : root;
        var path = locator.FindExecutable(OperatingSystem.IsLinux() ? Path.Combine("create", name) : name);
        var expected = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        if (path is null || !Path.IsPathFullyQualified(path) || path != expected ||
            new DirectoryInfo(root) is not { Exists: true, LinkTarget: null } ||
            new DirectoryInfo(directory) is not { Exists: true, LinkTarget: null } ||
            new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 0 }) return null;
        return path;
    }

    private readonly string? _encoder = Tool(tools, "ffmpeg");
    private readonly string? _probe = Tool(tools, "ffprobe");
    private readonly HashSet<string> _codecs = new(StringComparer.Ordinal);

    internal async Task DiscoverAsync(CancellationToken token)
    {
        _codecs.Clear();
        if (_encoder is null || _probe is null) return;
        try
        {
            using var report = new MemoryStream();
            await RunAsync(_encoder, ["-hide_banner", "-encoders"], null, report, 524288, token);
            var names = System.Text.Encoding.UTF8.GetString(report.ToArray()).Split('\n')
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Where(columns => columns.Length > 1 && columns[0].Length == 6)
                .Select(columns => columns[1]).ToArray();
            report.SetLength(0);
            await RunAsync(_probe, ["-version"], null, report, 65536, token);
            if (report.Length > 0) _codecs.UnionWith(names);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidDataException or TimeoutException)
        {
            Trace.TraceWarning("Media format discovery failed: {0}", error.GetType().Name);
        }
    }

    internal bool Supports(string extension) => extension switch
    {
        "mp3" => _codecs.Contains("libmp3lame"),
        "flac" => _codecs.Contains("flac"),
        "webm" or "mkv" => _codecs.Contains("libvpx-vp9"),
        _ => false
    };

    internal Task AudioAsync(Stream wave, string extension, int rate, Stream output, CancellationToken token)
    {
        if (extension is not ("mp3" or "flac") || !Supports(extension) || wave.Length is < 46 or > 90000000 ||
            rate is not (24000 or 44100 or 48000)) throw new InvalidDataException("Choose a supported audio format.");
        return RunAsync(_encoder!, ["-hide_banner", "-v", "error", "-nostdin", "-xerror", "-threads", "1",
            "-protocol_whitelist", "pipe", "-f", "wav", "-i", "pipe:0", "-map", "0:a:0", "-map_metadata", "-1",
            "-ac", "1", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-c:a", extension == "mp3" ? "libmp3lame" : "flac",
            "-threads", "1", "-f", extension, "pipe:1"], (input, ct) => wave.CopyToAsync(input, ct),
            output, 256_000_000, token);
    }

    internal Task VideoAsync(byte[][] frames, string extension, int fps, Stream output, CancellationToken token)
    {
        if (extension is not ("mkv" or "webm") || !Supports(extension) || fps is < 4 or > 30 ||
            frames.Length is < 1 or > 144 || frames.Sum(f => (long)f.Length) > 201326592)
            throw new InvalidDataException("Choose a supported video range and format.");
        return RunAsync(_encoder!, ["-hide_banner", "-v", "error", "-nostdin", "-xerror", "-threads", "1",
            "-hwaccel", "none", "-protocol_whitelist", "pipe", "-f", "image2pipe", "-framerate",
            fps.ToString(CultureInfo.InvariantCulture), "-c:v", "png", "-i", "pipe:0", "-map", "0:v:0",
            "-map_metadata", "-1", "-an", "-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p", "-threads", "2",
            "-crf", "24", "-b:v", "0", "-f", extension == "mkv" ? "matroska" : "webm", "pipe:1"],
            async (input, ct) =>
            {
                foreach (var frame in frames) await input.WriteAsync(frame.AsMemory(), ct);
            }, output, 256_000_000, token);
    }

    internal async Task VerifyAsync(Stream encoded, string extension, int rate, int width, int height,
        int frameCount, CancellationToken token)
    {
        if (!Supports(extension) || encoded.Length is < 64 or > 256_000_000)
            throw new InvalidDataException("No usable output was produced.");
        encoded.Position = 0;
        var video = extension is "webm" or "mkv";
        using var report = new MemoryStream();
        await RunAsync(_probe!, ["-v", "error", "-protocol_whitelist", "pipe", "-f", video ? "matroska" : extension,
            "-threads", "1", "-count_frames", "-show_entries",
            "stream=codec_name,channels,sample_rate,width,height,r_frame_rate,nb_read_frames",
            "-of", "json", "-i", "pipe:0"], (input, ct) => encoded.CopyToAsync(input, ct), report, 65536, token);
        using var json = JsonDocument.Parse(report.ToArray());
        var streams = json.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() != 1) throw new InvalidDataException("The output stream could not be verified.");
        var stream = streams[0];
        if (!int.TryParse(stream.GetProperty("nb_read_frames").GetString(), out var count) || count <= 0 ||
            stream.GetProperty("codec_name").GetString() != (video ? "vp9" : extension) ||
            (video ? count != frameCount || stream.GetProperty("width").GetInt32() != width ||
                stream.GetProperty("height").GetInt32() != height ||
                stream.GetProperty("r_frame_rate").GetString() != $"{rate}/1" :
                stream.GetProperty("channels").GetInt32() != 1 ||
                stream.GetProperty("sample_rate").GetString() != rate.ToString(CultureInfo.InvariantCulture)))
            throw new InvalidDataException("The rendered file did not match the reviewed settings.");
    }

    private static async Task RunAsync(string tool, string[] args, Func<Stream, CancellationToken, Task>? write,
        Stream output, long limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tool)
        {
            CreateNoWindow = true, UseShellExecute = false,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("FFREPORT");
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(write is null ? TimeSpan.FromSeconds(6) : TimeSpan.FromMinutes(4));
        using var process = Process.Start(start) ?? throw new IOException("The media service could not start.");
        using var cancel = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { Trace.TraceWarning("Could not interrupt media operation: {0}", ex.GetType().Name); }
        });
        async Task SupplyAsync()
        {
            using var input = process.StandardInput;
            try { if (write is not null) await write(input.BaseStream, timeout.Token); }
            catch { timeout.Cancel(); throw; }
        }
        async Task ReceiveAsync()
        {
            var buffer = new byte[65536];
            try
            {
                int count;
                while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
                {
                    if ((limit -= count) < 0) throw new InvalidDataException("The output exceeded the supported size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                }
            }
            catch { timeout.Cancel(); throw; }
        }
        try
        {
            await Task.WhenAll(SupplyAsync(), ReceiveAsync(),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.WaitForExitAsync(timeout.Token));
            if (process.ExitCode != 0) throw new InvalidDataException("The selected format could not be processed.");
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new TimeoutException("Media processing took too long."); }
    }
}
#endif
