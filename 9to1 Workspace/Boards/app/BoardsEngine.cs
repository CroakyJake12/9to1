using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace CakeOS.Apps.Boards.App;

/// <summary>One local, short-lived process per operation. The executable is a packaged
/// dependency. Requests never select a program, directory, plugin, account or URL.</summary>
internal static partial class BoardsEngine
{
    private const int Limit = 4 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(2, 2);
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Tools", "Boards");
    internal static bool Supported => OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64;

    private static async Task<string> VerifyAsync(CancellationToken ct)
    {
        var binary = new FileInfo(Path.Combine(Folder, "nine-boards"));
        var receipt = new FileInfo(Path.Combine(Folder, "source-build.json"));
        if (!Supported || !binary.Exists || binary.LinkTarget is not null || !receipt.Exists ||
            receipt.LinkTarget is not null || receipt.Length is <= 0 or > 65536 ||
            new DirectoryInfo(Folder).LinkTarget is not null)
            throw new IOException();
        using var build = JsonDocument.Parse(await File.ReadAllBytesAsync(receipt.FullName, ct).ConfigureAwait(false));
        var expected = build.RootElement.GetProperty("outputs").GetProperty(binary.Name).GetString();
        await using var stream = binary.OpenRead();
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        if (expected != hash || build.RootElement.GetProperty("target").GetString() != "x86_64-unknown-linux-gnu")
            throw new IOException();
        return binary.FullName;
    }

    private static Task<JsonElement> SendAsync(object request, CancellationToken ct) => Task.Run(async () =>
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromSeconds(10));
        var token = lifetime.Token;
        var timer = Stopwatch.StartNew();
        var acquired = false;
        try
        {
            await Slots.WaitAsync(token);
            acquired = true;
            var input = JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web);
            if (input.Length > Limit) throw new BoardEngineException("Choose a smaller page or selection.");
            var options = new ProcessStartInfo(await VerifyAsync(token))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            options.Environment.Clear();
            options.Environment["LANG"] = "C.UTF-8";
            options.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
            options.Environment["NVIDIA_VISIBLE_DEVICES"] = "none";
            using var process = new Process { StartInfo = options };
            token.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException();
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input, token);
                process.StandardInput.Close();
                using var output = new MemoryStream();
                var buffer = new byte[16384];
                var reader = process.StandardOutput.BaseStream;
                int count;
                while ((count = await reader.ReadAsync(buffer, token)) > 0)
                {
                    if (output.Length + count > Limit) throw new IOException();
                    output.Write(buffer, 0, count);
                }
                await process.WaitForExitAsync(token);
                if (process.ExitCode != 0) throw new IOException();
                using var response = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length));
                if (!response.RootElement.GetProperty("ok").GetBoolean())
                    throw new BoardEngineException("Couldn’t apply this edit. Check the selection and try again.");
                var result = response.RootElement.GetProperty("result").Clone();
                if (Environment.GetEnvironmentVariable("BOARDS_DIAG") == "1")
                {
                    using var envelope = JsonDocument.Parse(input);
                    Console.Error.WriteLine("Boards engine {0} pid={1} exit=0 elapsed={2}ms",
                        envelope.RootElement.GetProperty("op").GetString(), process.Id, timer.ElapsedMilliseconds);
                }
                return result;
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                await errors;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        { throw new BoardEngineException("The edit took too long. Try a smaller selection."); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or JsonException or IOException or
            ArgumentException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException or
            NotSupportedException or TimeoutException or CryptographicException)
        { throw new BoardEngineException("Couldn’t start or finish this edit. Reopen the board and try again.", error); }
        finally { if (acquired) Slots.Release(); }
    }, ct);
}

internal sealed class BoardEngineException(string message, Exception? inner = null) : Exception(message, inner) { }
