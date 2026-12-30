using System.Diagnostics;
using System.Text.Json;

namespace Haven.Infrastructure;

/// <summary>Reset generation waits on actual progress. Cancel the original read and join it
/// before releasing the socket so Stop cannot leave a live reader behind.</summary>
public static class ProviderStreamDeadline
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan Response = TimeSpan.FromMinutes(3);
    public const int MaximumBufferedBytes = 16 * 1024 * 1024;

    // ResponseContentRead (including PostAsJsonAsync) buffers before any
    // adapter can inspect the body. Never override a smaller transport limit.
    internal static void LimitModelBuffer(HttpClient client) =>
        client.MaxResponseContentBufferSize = Math.Min(client.MaxResponseContentBufferSize, MaximumBufferedBytes);

    public static ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken token) =>
        ReadAsync(reader, token, sse: false);

    public static ValueTask<string?> ReadDataLineAsync(StreamReader reader, CancellationToken token) =>
        ReadAsync(reader, token, sse: true);

    public static ValueTask<string?> ReadDataLineAsync(StreamReader reader, CancellationToken token, Progress progress) =>
        ReadAsync(reader, token, sse: true, progress);

    internal static ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken token, Progress progress) =>
        ReadAsync(reader, token, sse: false, progress);

    // One clock per HTTP response. Successful transport reads are not evidence
    // of generation. Heartbeats, metadata, role headers and zero-length deltas
    // all consume the same idle window. No private text is retained or emitted.
    public sealed class Progress
    {
        private long? _since;
        private long _tokens;
        private bool _generated, _pinned;

        // A private first token still pins the provider attempt. Adapters
        // can convey that fact once through the existing empty-delta signal.
        public bool TakeFirstGeneration()
        {
            if (!_generated || _pinned) return false;
            _pinned = true;
            return true;
        }

        private void Advance()
        {
            _generated = true;
            _since = null;
        }

        internal TimeSpan Remaining
        {
            get
            {
                _since ??= Stopwatch.GetTimestamp();
                var left = Idle - Stopwatch.GetElapsedTime(_since.Value);
                if (left <= TimeSpan.Zero) throw Stalled();
                return left;
            }
        }

        internal void ObserveTokens(long? count)
        {
            if (count is > 0 and <= int.MaxValue && count > _tokens)
            {
                _tokens = count.Value;
                Advance();
            }
        }

        private static bool Text(JsonElement row, string key) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var text) &&
            text.ValueKind == JsonValueKind.String && !text.ValueEquals(string.Empty);

        internal void ObserveDelta(JsonElement delta)
        {
            if (delta.ValueKind != JsonValueKind.Object) return;
            if (Text(delta, "content") || Text(delta, "text") || Text(delta, "thinking") ||
                Text(delta, "reasoning_content") || Text(delta, "reasoning") || Text(delta, "partial_json") ||
                delta.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array &&
                    parts.EnumerateArray().Any(part => Text(part, "text")))
            {
                Advance();
                return;
            }
            if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array &&
                calls.EnumerateArray().Any(call => call.ValueKind == JsonValueKind.Object &&
                    call.TryGetProperty("function", out var function) &&
                    (Text(function, "name") || Text(function, "arguments"))))
                Advance();
        }

        public void ObserveOpenAi(JsonElement frame)
        {
            if (frame.ValueKind != JsonValueKind.Object) return;
            if (frame.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                usage.TryGetProperty("completion_tokens", out var count) && count.ValueKind == JsonValueKind.Number &&
                count.TryGetInt64(out var total)) ObserveTokens(total);
            if (frame.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() == 1 && choices[0].ValueKind == JsonValueKind.Object &&
                choices[0].TryGetProperty("delta", out var delta)) ObserveDelta(delta);
        }
    }

    private static TimeoutException Stalled(Exception? cause = null) =>
        new("The model made no generation progress for 90 seconds.", cause);

    // A post-read length check is too late for a peer sending one endless
    // line. Keep unread characters with the exact stream, never the provider.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StreamReader, FrameBuffer> Buffers = new();

    private sealed class FrameBuffer
    {
        private const int MaxCharacters = 4 * 1024 * 1024;
        private readonly char[] _block = new char[4096];
        private int _position, _count;

        internal async ValueTask<string?> NextAsync(StreamReader reader, CancellationToken token)
        {
            System.Text.StringBuilder? partial = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_position == _count)
                {
                    _count = await reader.ReadAsync(_block.AsMemory(), token).ConfigureAwait(false);
                    _position = 0;
                    if (_count == 0) return partial?.ToString();
                }
                // The empty line between CR and LF is ignored by both protocols.
                var offset = _block.AsSpan(_position, _count - _position).IndexOfAny('\n', '\r');
                var length = offset < 0 ? _count - _position : offset;
                if ((partial?.Length ?? 0) + length > MaxCharacters)
                    throw new InvalidDataException("The model response frame was too large.");
                var start = _position;
                _position += length + (offset < 0 ? 0 : 1);
                if (partial is null && offset >= 0) return new string(_block, start, length);
                (partial ??= new System.Text.StringBuilder()).Append(_block, start, length);
                if (offset >= 0) return partial.ToString();
            }
        }
    }

    private static async ValueTask<string?> ReadAsync(StreamReader reader, CancellationToken token, bool sse,
        Progress? progress = null)
    {
        token.ThrowIfCancellationRequested();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(progress?.Remaining ?? Idle);
        try
        {
            var buffer = Buffers.GetValue(reader, static _ => new FrameBuffer());
            while (true)
            {
                var line = await buffer.NextAsync(reader, timer.Token).ConfigureAwait(false);
                if (line is null) return null;
                // Empty frames and SSE keepalives must not keep an abandoned turn alive.
                if (string.IsNullOrWhiteSpace(line) || sse && (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    || line.AsSpan(5).Trim().IsEmpty)) continue;
                return line;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException error) when (timer.IsCancellationRequested)
        {
            throw progress is null ? new TimeoutException("The server stopped sending data for 90 seconds.", error)
                : Stalled(error);
        }
    }

    public static Task<string> ReadErrorAsync(HttpContent content, CancellationToken token) =>
        ReadBoundedBodyAsync(content, token, allowExcerpt: true);

    internal static async Task<string> ReadBoundedBodyAsync(HttpContent content, CancellationToken token, bool allowExcerpt = false)
    {
        const int limit = 16 * 1024;
        if (!allowExcerpt && content.Headers.ContentLength is > limit)
            throw new InvalidDataException("The capability response exceeded its size limit.");
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(Idle);
        try
        {
            var stream = await content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
            // An error excerpt is fine. A probe needs the actual complete
            // response, even if the first 16 KiB happens to be valid JSON.
            var bytes = new byte[allowExcerpt ? limit : limit + 1];
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(length), timer.Token).ConfigureAwait(false);
                if (read == 0) break;
                length += read;
            }
            if (length > limit) throw new InvalidDataException("The capability response exceeded its size limit.");
            return System.Text.Encoding.UTF8.GetString(bytes, 0, length);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested)
        {
            // The HTTP status was received and remains authoritative for retry.
            return "The provider did not finish its error response.";
        }
    }
}
