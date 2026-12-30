using System.Diagnostics;
using Haven.Core;

namespace Haven.Application;

internal sealed class DulcheCommandRunner(ToolOutputArchive archive)
{
    internal static ProcessStartInfo StartInfo(string program, string directory)
    {
        var info = new ProcessStartInfo
        {
            FileName = program, WorkingDirectory = directory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        info.Environment.Clear();
        info.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        info.Environment["LANG"] = "C.UTF-8";
        info.Environment["HOME"] = directory;
        info.Environment["TMPDIR"] = Path.GetTempPath();
        return info;
    }

    public async Task<WorkspaceToolResult> RunAsync(string name, ProcessStartInfo info, int seconds,
        PlatformToolInvocation invocation, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        if (token.IsCancellationRequested) return PlatformToolRuntime.StoppedBeforeStart(name, start);
        using var output = archive.Capture(invocation.ConversationId, invocation.BranchId, invocation.Progress);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        using var process = Process.Start(info) ?? throw new IOException("The command did not start.");
        using var stop = lifetime.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        async Task DrainAsync(StreamReader pipe, bool error)
        {
            var buffer = new char[4096];
            try
            {
                while (await pipe.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false) is var count && count > 0)
                    output.Append(error, buffer.AsSpan(0, count));
                output.CompletePipe(error);
            }
            catch
            {
                lifetime.Cancel();
                throw;
            }
        }
        try
        {
            process.StandardInput.Close();
            var stdout = DrainAsync(process.StandardOutput, false);
            var stderr = DrainAsync(process.StandardError, true);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(lifetime.Token)).ConfigureAwait(false);
        }
        catch (ToolLogLimitException) when (output.Capped)
        {
            // The failed drain requested a stop for this process tree. Wait for the
            // actual exit below before publishing the partial artifact.
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested || token.IsCancellationRequested)
        {
            // The owner still needs a receipt for this started process. Settle
            // the actual child below, even if the consumer has stopped reading.
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        var cancelled = token.IsCancellationRequested;
        var expired = timeout.IsCancellationRequested;
        var code = process.ExitCode;
        var result = output.Capped ? "The command log reached the 64 MiB safety limit. Output is incomplete." :
            cancelled ? "Stopped" : expired ? $"Timed out after {seconds} seconds" : $"Exit code {code}";
        var text = output.Finish(interrupted: cancelled || expired);
        return new WorkspaceToolResult(new ToolActivity(Guid.NewGuid(), name.Replace('_', ' '), result,
            !output.Capped && !cancelled && !expired && code == 0, Stopwatch.GetElapsedTime(start), DateTimeOffset.UtcNow)
            { ExitCode = code, OutputExcerpt = text, ArtifactPath = output.Artifact, WasStopped = cancelled && !output.Capped },
            result + "\n" + text);
    }
}
