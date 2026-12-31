using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Shared transport for Writer and Impress. A session gets a private input
/// snapshot, a fresh in-memory profile and a writable directory for its outputs only.</summary>
public sealed class OfficeLayoutSession : IOfficeLayoutSession
{
    private const string Sandbox = "/usr/bin/bwrap";
    private const int Limit = 128 * 1024 * 1024;
    private static readonly string Tools = Path.Combine(AppContext.BaseDirectory, "Tools");
    private static readonly string Package = Path.Combine(Tools, "Office");
    private static readonly LibreOfficeWriteEngineOptions Options = new()
    {
        Enabled = true,
        HelperExecutablePath = Path.Combine(Package, "nine-office"),
        LibreOfficeProgramPath = Path.Combine(Package, "engine", "program"),
        StartupTimeout = TimeSpan.FromSeconds(45)
    };

    private readonly DirectoryInfo _scratch;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly Process _process = new();
    private Task _stderr = Task.CompletedTask;
    private readonly HashSet<string> _converted = new(StringComparer.Ordinal);
    private uint _sequence;
    private bool _started, _fault;
    private int _disposed;

    public static bool Supported => OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    public static bool Available => Supported && File.Exists(Sandbox) &&
        Directory.Exists(Path.Combine(Tools, "OfficeFonts")) &&
        LibreOfficeWriteEngineAvailability.Inspect(Options).Ready &&
        File.Exists(Path.Combine(Package, "source-build.json"));
    public string SourceFormat { get; }
    public IReadOnlyList<OfficePage> Pages { get; private set; } = [];
    private string Snapshot => Path.Combine(_scratch.FullName, "source." + SourceFormat);
    private string Output => Path.Combine(_scratch.FullName, "output");

    private OfficeLayoutSession(string format)
    {
        SourceFormat = format;
        _scratch = Directory.CreateTempSubdirectory("9to1-office-");
    }

    public static async Task<OfficeLayoutSession> OpenAsync(string format, ReadOnlyMemory<byte> source,
        CancellationToken ct)
    {
        if (!Available) throw new NotSupportedException("Document preview is unavailable in this installation.");
        if (format is not ("docx" or "odt" or "pptx" or "odp") || source.Length is <= 0 or > Limit)
            throw new InvalidDataException("Choose a supported document up to 128 MB.");
        ct.ThrowIfCancellationRequested();
        var session = new OfficeLayoutSession(format);
        try
        {
            await session.StartAsync(source, ct).ConfigureAwait(false);
            return session;
        }
        catch
        {
            session._fault = true;
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task StartAsync(ReadOnlyMemory<byte> source, CancellationToken ct)
    {
        Directory.CreateDirectory(Output);
        await using (var copy = new FileStream(Snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous))
            await copy.WriteAsync(source, ct).ConfigureAwait(false);
        using (var archive = ZipFile.OpenRead(Snapshot))
        {
            if (archive.Entries.Count is 0 or > 20000 || archive.Entries.Sum(entry => entry.Length) > 4L * Limit ||
                archive.Entries.Any(entry => entry.Length > Limit || entry.FullName.StartsWith('/') ||
                    entry.FullName.Contains('\\') || entry.FullName.Split('/').Contains("..")))
                throw new InvalidDataException("This document is too large or has unsupported contents.");
            var main = SourceFormat switch
            {
                "docx" => "word/document.xml", "pptx" => "ppt/presentation.xml", _ => "content.xml"
            };
            if (archive.GetEntry(main) is null)
                throw new InvalidDataException("This file doesn’t match the selected document format.");
        }
        await CheckWorkerAsync(ct).ConfigureAwait(false);
        _process.StartInfo = Launch();
        ct.ThrowIfCancellationRequested();
        if (!_process.Start()) throw new IOException("Document preview couldn’t start.");
        _started = true;
        _stderr = _process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var reply = await ExchangeAsync("open", new { format = SourceFormat }, ct).ConfigureAwait(false);
        var geometry = reply.Result.GetProperty("pages");
        if (geometry.GetArrayLength() is 0 or > 10000 || reply.Pixels.Length != 0) throw BadReply();
        var pages = geometry.EnumerateArray().Select(item =>
            new OfficePage(item.GetProperty("width").GetInt32(), item.GetProperty("height").GetInt32())).ToArray();
        if (pages.Any(page => page.WidthTwips is <= 0 or > 10_000_000 || page.HeightTwips is <= 0 or > 10_000_000))
            throw BadReply();
        Pages = Array.AsReadOnly(pages);
    }

    private static async Task CheckWorkerAsync(CancellationToken ct)
    {
        var record = new FileInfo(Path.Combine(Package, "source-build.json"));
        var worker = new FileInfo(Options.HelperExecutablePath);
        if (record.Length is 0 or > 4_194_304 || record.LinkTarget is not null || worker.LinkTarget is not null ||
            new DirectoryInfo(Package).LinkTarget is not null)
            throw new InvalidDataException("The document engine requires repair.");
        using var build = JsonDocument.Parse(await File.ReadAllBytesAsync(record.FullName, ct).ConfigureAwait(false));
        var expected = build.RootElement.GetProperty("outputs").GetProperty(worker.Name)[0].GetString();
        await using var file = worker.OpenRead();
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        if (expected != digest) throw new InvalidDataException("The document engine has changed. Reinstall this release.");
    }

    private ProcessStartInfo Launch()
    {
        var info = new ProcessStartInfo(Sandbox)
        {
            WorkingDirectory = _scratch.FullName,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment.Clear();
        void Add(params string[] args) { foreach (var arg in args) info.ArgumentList.Add(arg); }
        Add("--die-with-parent", "--unshare-all", "--new-session", "--clearenv", "--cap-drop", "ALL",
            "--ro-bind", "/usr/lib", "/usr/lib", "--ro-bind", "/usr/lib64", "/usr/lib64",
            "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
            "--proc", "/proc", "--dev", "/dev", "--size", "536870912", "--tmpfs", "/tmp",
            "--dir", "/tmp/home", "--dir", "/tmp/profile", "--chdir", "/tmp");
        foreach (var path in new[] { "/etc/ld.so.cache", "/etc/fonts", "/usr/share/fontconfig",
            "/usr/share/fonts", "/usr/share/icu", "/usr/share/locale", "/usr/share/liblangtag" })
            Add("--ro-bind-try", path, path);
        Add("--ro-bind", Path.Combine(Tools, "OfficeFonts"), "/usr/local/share/fonts",
            "--ro-bind", Path.Combine(Package, "engine"), "/engine",
            "--ro-bind", Options.HelperExecutablePath, "/worker",
            "--ro-bind", Snapshot, "/input/source." + SourceFormat, "--bind", Output, "/output",
            "--setenv", "HOME", "/tmp/home", "--setenv", "LANG", "C.UTF-8",
            "--setenv", "SAL_USE_VCLPLUGIN", "svp", "--setenv", "SAL_DISABLESKIA", "1",
            "--setenv", "CUDA_VISIBLE_DEVICES", "-1", "--setenv", "NVIDIA_VISIBLE_DEVICES", "none",
            "--setenv", "LIBGL_ALWAYS_SOFTWARE", "1", "--", "/worker", "--work");
        return info;
    }

    public async Task<WriteEngineTile> RenderPageAsync(int index, int longestEdge, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= Pages.Count || longestEdge is < 64 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(index));
        var reply = await ExchangeAsync("render", new { index, edge = longestEdge }, cancellationToken)
            .ConfigureAwait(false);
        var width = reply.Result.GetProperty("width").GetInt32();
        var height = reply.Result.GetProperty("height").GetInt32();
        if (width < 1 || height < 1 || Math.Max(width, height) != longestEdge || reply.Pixels.Length != width * height * 4)
            throw BadReply();
        var format = reply.Result.GetProperty("format").GetString() switch
        {
            "RGBA" => WriteEnginePixelFormat.Rgba8888,
            "BGRA" => WriteEnginePixelFormat.Bgra8888,
            _ => throw BadReply()
        };
        return new(width, height, format, reply.Pixels);
    }

    public async Task<byte[]> ConvertAsync(string format, CancellationToken cancellationToken)
    {
        if (format != "pdf" && !(SourceFormat is "docx" or "odt"
            ? format is "docx" or "odt" : format is "pptx" or "odp"))
            throw new NotSupportedException("Choose a format for this document type.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0 || _fault, this);
            var output = new FileInfo(Path.Combine(Output, "result." + format));
            if (!_converted.Contains(format))
            {
                if (output.Exists || output.LinkTarget is not null) throw BadReply();
                await SendAsync("convert", new { format }, cancellationToken).ConfigureAwait(false);
                _converted.Add(format);
                output.Refresh();
            }
            if (!output.Exists || output.LinkTarget is not null || output.Length is <= 0 or > Limit)
                throw new InvalidDataException("The exported document is empty or larger than 128 MB.");
            var bytes = new byte[(int)output.Length];
            await using var file = output.OpenRead();
            await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (format == "pdf" ? !bytes.AsSpan().StartsWith("%PDF-"u8) : !bytes.AsSpan().StartsWith("PK"u8))
                throw BadReply();
            return bytes;
        }
        finally { _gate.Release(); }
    }

    private static InvalidDataException BadReply() =>
        new("The document preview was incomplete. Try reopening the file.");

    private async Task<(JsonElement Result, byte[] Pixels)> ExchangeAsync(string op, object args, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0 || _fault, this);
            return await SendAsync(op, args, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<(JsonElement Result, byte[] Pixels)> SendAsync(string op, object args, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct,
            op == "quit" ? CancellationToken.None : _closing.Token);
        time.CancelAfter(op == "quit" ? TimeSpan.FromSeconds(4) : Options.StartupTimeout);
        var token = time.Token;
        var timer = Stopwatch.StartNew();
        try
        {
            var request = JsonSerializer.SerializeToNode(args)!.AsObject();
            var id = checked(++_sequence);
            request["op"] = op;
            request["id"] = id;
            var data = JsonSerializer.SerializeToUtf8Bytes(request);
            var header = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
            var input = _process.StandardInput.BaseStream;
            var output = _process.StandardOutput.BaseStream;
            await input.WriteAsync(header, token).ConfigureAwait(false);
            await input.WriteAsync(data, token).ConfigureAwait(false);
            await input.FlushAsync(token).ConfigureAwait(false);
            await output.ReadExactlyAsync(header, token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            var count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is <= 0 or > 1_048_576 || count < 0 || count > Options.MaximumTileBytes ||
                (op != "render" && count != 0)) throw BadReply();
            var metadata = new byte[length];
            await output.ReadExactlyAsync(metadata, token).ConfigureAwait(false);
            using var response = JsonDocument.Parse(metadata);
            var envelope = response.RootElement;
            if (envelope.GetProperty("protocolVersion").GetInt32() != 1 || envelope.GetProperty("id").GetUInt32() != id)
                throw BadReply();
            if (!envelope.GetProperty("ok").GetBoolean())
                throw new InvalidDataException("Couldn’t read this file. Check that it opens without a password.");
            var pixels = count > 0 ? new byte[count] : Array.Empty<byte>();
            if (count > 0) await output.ReadExactlyAsync(pixels, token).ConfigureAwait(false);
            if (Environment.GetEnvironmentVariable("NINE_OFFICE_DIAGNOSTICS") == "1")
                Console.Error.WriteLine($"Office {op} format={SourceFormat} pid={_process.Id} id={id} bytes={count} elapsed={timer.ElapsedMilliseconds}ms");
            return (envelope.GetProperty("result").Clone(), pixels);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !_closing.IsCancellationRequested)
        {
            _fault = true;
            throw new TimeoutException("This document took too long to process. Try a smaller file.");
        }
        catch
        {
            _fault = true;
            throw;
        }
    }

    private Task? _closed;

    public ValueTask DisposeAsync()
    {
        lock (_closing) return new(_closed ??= CloseAsync());
    }

    private async Task CloseAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _closing.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_started) return;
            try
            {
                if (!_fault && !_process.HasExited)
                {
                    await SendAsync("quit", new { }, CancellationToken.None).ConfigureAwait(false);
                    _process.StandardInput.Close();
                    await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    if (_process.ExitCode != 0) throw new IOException("The document engine failed to close.");
                }
            }
            finally
            {
                try { if (!_process.HasExited) _process.Kill(); }
                catch (InvalidOperationException) when (_process.HasExited) { }
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                await _stderr.ConfigureAwait(false);
                if (Environment.GetEnvironmentVariable("NINE_OFFICE_DIAGNOSTICS") == "1")
                    Console.Error.WriteLine($"Office closed pid={_process.Id} exit={_process.ExitCode}");
            }
        }
        finally
        {
            _gate.Release();
            _process.Dispose();
            _closing.Dispose();
            _scratch.Delete(recursive: true);
        }
    }
}
