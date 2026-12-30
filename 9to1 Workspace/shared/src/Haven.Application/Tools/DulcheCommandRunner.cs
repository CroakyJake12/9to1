using System.Diagnostics;
using System.Text;
using Haven.Core;

namespace Haven.Application;

/// <summary>Drain both pipes concurrently. Keep bounded memory even for one very long line.
/// Artifacts belong to the profile and branch and contain redacted public output only.</summary>
public sealed class ToolOutputArchive(IAppPaths paths)
{
    public const int Excerpt = 4096;

    internal string PathFor(Guid conversation, Guid branch)
    {
        var directory = Path.Combine(paths.DataDirectory, "Artifacts", "ToolRuns", conversation.ToString("N"), branch.ToString("N"));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}.log");
    }

    public async Task<string> LimitAsync(string output, Guid conversation, Guid branch, CancellationToken token)
    {
        var text = SensitiveTextRedactor.Redact(output, int.MaxValue);
        if (text.Length <= Excerpt) return text;
        var path = PathFor(conversation, branch);
        await File.WriteAllTextAsync(path, text, token).ConfigureAwait(false);
        return ExcerptFor(text[..(Excerpt / 2)], text[^(Excerpt / 2)..], path);
    }

    internal static string ExcerptFor(string head, string tail, string path) =>
        $"{head.TrimEnd()}\n\n[Middle omitted. Full session log: {path}]\n\n{tail.TrimStart()}";
}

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
        token.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        var path = archive.PathFor(invocation.ConversationId, invocation.BranchId);
        using var output = new Output(path, invocation.Progress);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        using var process = Process.Start(info) ?? throw new IOException("The command did not start.");
        process.StandardInput.Close();
        using var stop = lifetime.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        async Task DrainAsync(StreamReader pipe, string prefix)
        {
            var buffer = new char[4096];
            var pending = new StringBuilder();
            try
            {
                while (await pipe.ReadAsync(buffer.AsMemory(), lifetime.Token).ConfigureAwait(false) is var count && count > 0)
                {
                    pending.Append(buffer, 0, count);
                    var text = pending.ToString();
                    var end = text.LastIndexOf('\n') + 1;
                    if (end == 0 && text.Length < 32768) continue;
                    if (end == 0) end = text.Length;
                    output.Append(prefix, text[..end]);
                    pending.Remove(0, end);
                }
                if (pending.Length != 0) output.Append(prefix, pending.ToString());
            }
            catch
            {
                lifetime.Cancel();
                throw;
            }
        }
        var stdout = DrainAsync(process.StandardOutput, "");
        var stderr = DrainAsync(process.StandardError, "[stderr] ");
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(lifetime.Token)).ConfigureAwait(false);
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
        var result = cancelled ? "Stopped" : expired ? $"Timed out after {seconds} seconds" : $"Exit code {code}";
        var text = output.Finish();
        return new WorkspaceToolResult(new ToolActivity(Guid.NewGuid(), name.Replace('_', ' '), result,
            !cancelled && !expired && code == 0, Stopwatch.GetElapsedTime(start), DateTimeOffset.UtcNow)
            { ExitCode = code, OutputExcerpt = text, ArtifactPath = output.Artifact }, result + "\n" + text);
    }

    private sealed class Output(string path, Action<string>? progress) : IDisposable
    {
        private readonly object _gate = new();
        private readonly StringBuilder _first = new(), _last = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private StreamWriter? _writer;
        private long _total;
        private bool _published;
        public string? Artifact => _writer is null ? null : path;

        public void Append(string prefix, string text)
        {
            var safe = prefix + SensitiveTextRedactor.Redact(text, int.MaxValue);
            lock (_gate)
            {
                _total += safe.Length;
                if (_total > 64 * 1024 * 1024)
                    throw new IOException("Command stopped at the 64 MiB session log limit.");
                if (_writer is null && _total > ToolOutputArchive.Excerpt)
                {
                    _writer = new(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                    _writer.Write(_first.ToString());
                    _last.Append(_first.ToString());
                    _first.Length = Math.Min(_first.Length, ToolOutputArchive.Excerpt / 2);
                }
                if (_writer is null) _first.Append(safe);
                else
                {
                    _writer.Write(safe);
                    if (_first.Length < ToolOutputArchive.Excerpt / 2)
                        _first.Append(safe.AsSpan(0, Math.Min(safe.Length, ToolOutputArchive.Excerpt / 2 - _first.Length)));
                    _last.Append(safe);
                    if (_last.Length > ToolOutputArchive.Excerpt / 2) _last.Remove(0, _last.Length - ToolOutputArchive.Excerpt / 2);
                }
                if (progress is not null && (!_published || _clock.ElapsedMilliseconds >= 200))
                {
                    _published = true;
                    _clock.Restart();
                    var displayed = (_writer is null ? _first : _last).ToString();
                    progress(displayed.Length > 1200 ? displayed[^1200..] : displayed);
                }
            }
        }

        public string Finish()
        {
            if (_writer is null) return _first.ToString();
            _writer.Flush();
            return ToolOutputArchive.ExcerptFor(_first.ToString(), _last.ToString(), path);
        }

        public void Dispose() => _writer?.Dispose();
    }
}
