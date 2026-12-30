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
        var directory = Path.Combine(paths.DataDirectory, "Artifacts", "ToolRuns", conversation.ToString("N"),
            branch == Guid.Empty ? "workspace" : branch.ToString("N"));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}.log");
    }

    internal ToolOutputCapture Capture(Guid conversation, Guid branch, Action<string>? progress = null) =>
        new(() => PathFor(conversation, branch), progress);

    internal static FileStream OpenLog(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static string ExcerptFor(string head, string tail, string path, bool capped, bool interrupted)
    {
        var label = capped ? "Partial session log, 64 MiB limit reached" : interrupted ? "Partial session log" : "Full session log";
        return JoinEnds(head, tail, $"[Middle omitted. {label}: {path}]");
    }

    // The recovery row is independently redacted, which can change the length.
    // Fit the actual reference inside the limit before assigning either end.
    internal static string JournalExcerpt(string text, string? artifact)
    {
        var safe = SensitiveTextRedactor.Redact(text, int.MaxValue);
        if (safe.Length <= Excerpt) return safe;
        var note = string.IsNullOrWhiteSpace(artifact) ? "[Middle omitted]" :
            $"[Middle omitted. Session log: {SensitiveTextRedactor.Redact(artifact, int.MaxValue)}]";
        return JoinEnds(safe, safe, note);
    }

    private static string JoinEnds(string head, string tail, string note)
    {
        // A pathological path can exceed the excerpt on its own. The separate
        // ArtifactPath field still identifies that file without a broken URL.
        if (note.Length > Excerpt - 8) note = "[Middle omitted. See the session log in the tool receipt.]";
        var room = Excerpt - note.Length - 4;
        var left = Math.Min(head.Length, room / 2);
        var right = Math.Min(tail.Length, room - left);
        if (left > 0 && char.IsHighSurrogate(head[left - 1])) left--;
        if (right > 0 && char.IsLowSurrogate(tail[^right])) right--;
        return $"{head[..left].TrimEnd()}\n\n{note}\n\n{tail[^right..].TrimStart()}";
    }
}

internal sealed class ToolLogLimitException() : IOException("The session log reached its 64 MiB safety limit.");

/// <summary>Shared incremental capture for Workspace, Ritz and Sandbox.
/// Chunks are redacted on line boundaries before they can reach disk or UI.
/// A large result keeps only two bounded ends in memory.</summary>
public sealed class ToolOutputCapture : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<string> _path;
    private readonly Action<string>? _progress;
    private readonly StringBuilder _stdout = new(), _stderr = new();
    private readonly StringBuilder _head = new(), _tail = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private StreamWriter? _writer;
    private long _totalBytes, _sourceBytes;
    private bool _suppressStdout, _suppressStderr;
    private bool _published, _finished;
    private const int MaximumBytes = 64 * 1024 * 1024;
    private const int Half = ToolOutputArchive.Excerpt / 2;

    internal ToolOutputCapture(Func<string> path, Action<string>? progress)
    {
        _path = path;
        _progress = progress;
    }

    internal string? Artifact { get; private set; }
    internal bool Observed { get; private set; }
    internal bool Capped { get; private set; }

    public void Append(bool error, ReadOnlySpan<char> chunk)
    {
        lock (_gate)
        {
            if (_finished) return;
            Observed = true;
            _sourceBytes += Encoding.UTF8.GetByteCount(chunk);
            if (_sourceBytes > MaximumBytes) StopCapture();

            ref var suppressed = ref (error ? ref _suppressStderr : ref _suppressStdout);
            if (suppressed)
            {
                var newline = chunk.IndexOfAny('\n', '\r');
                if (newline < 0) return;
                suppressed = false;
                chunk = chunk[newline..];
            }
            var lines = error ? _stderr : _stdout;
            lines.Append(chunk);
            var end = chunk.LastIndexOfAny('\n', '\r');
            if (end >= 0)
            {
                var count = lines.Length - chunk.Length + end + 1;
                Write(error, lines.ToString(0, count));
                lines.Remove(0, count);
            }
            if (lines.Length < 32768) return;

            // A pipe read may end in the middle of an assignment, URL or
            // UTF-16 character. Retain more than the longest possible marker.
            // If the line contains a sensitive field, withhold the rest of
            // this line only, independently for stdout and stderr.
            var pending = lines.ToString();
            var marker = SensitiveTextRedactor.SensitivePrefix(pending);
            if (marker >= 0)
            {
                suppressed = true;
                Write(error, pending[..marker] + "[sensitive long line redacted]");
                lines.Clear();
                return;
            }
            var flush = pending.Length - 128;
            if (char.IsHighSurrogate(pending[flush - 1])) flush--;
            Write(error, pending[..flush]);
            lines.Remove(0, flush);
        }
    }

    public void CompletePipe(bool error)
    {
        lock (_gate)
        {
            if (_finished) return;
            Observed = true;
            var lines = error ? _stderr : _stdout;
            if (lines.Length == 0) return;
            Write(error, lines.ToString());
            lines.Clear();
        }
    }

    private void StopCapture()
    {
        _finished = Capped = true;
        _stdout.Clear();
        _stderr.Clear();
        throw new ToolLogLimitException();
    }

    private void Write(bool error, string text)
    {
        var safe = (error ? "[stderr] " : "") + SensitiveTextRedactor.Redact(text, int.MaxValue);
        _totalBytes += Encoding.UTF8.GetByteCount(safe);
        if (_totalBytes > MaximumBytes) StopCapture();
        if (_writer is null && _head.Length + safe.Length > ToolOutputArchive.Excerpt)
        {
            var path = _path();
            _writer = new(ToolOutputArchive.OpenLog(path), new UTF8Encoding(false));
            Artifact = path;
            _writer.Write(_head.ToString());
            _tail.Append(_head.ToString());
            _head.Length = Math.Min(_head.Length, Half);
        }
        if (_writer is null) _head.Append(safe);
        else
        {
            _writer.Write(safe);
            if (_head.Length < Half) _head.Append(safe.AsSpan(0, Math.Min(safe.Length, Half - _head.Length)));
            _tail.Append(safe);
            if (_tail.Length > Half) _tail.Remove(0, _tail.Length - Half);
        }
        if (_progress is null || _published && _clock.ElapsedMilliseconds < 200) return;
        _published = true;
        _clock.Restart();
        var displayed = (_writer is null ? _head : _tail).ToString();
        _progress(displayed.Length > 1200 ? displayed[^1200..] : displayed);
    }

    internal string Finish(bool interrupted = false)
    {
        lock (_gate)
        {
            CompletePipe(false);
            CompletePipe(true);
            _finished = true;
            if (_writer is null) return _head.ToString();
            _writer.Flush();
            return ToolOutputArchive.ExcerptFor(_head.ToString(), _tail.ToString(), Artifact!, Capped, interrupted);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _finished = true;
            _writer?.Dispose();
            _writer = null;
        }
    }
}
