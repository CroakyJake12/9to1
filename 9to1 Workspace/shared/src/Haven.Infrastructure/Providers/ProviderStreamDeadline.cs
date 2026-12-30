namespace Haven.Infrastructure;

/// <summary>Reset only on a completed frame. Cancel the actual read and join it
/// before releasing the socket so Stop cannot leave a live reader behind.</summary>
public static class ProviderStreamDeadline
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan Response = TimeSpan.FromMinutes(3);

    public static ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken token) =>
        ReadAsync(reader, token, sse: false);

    public static ValueTask<string?> ReadDataLineAsync(StreamReader reader, CancellationToken token) =>
        ReadAsync(reader, token, sse: true);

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

    private static async ValueTask<string?> ReadAsync(StreamReader reader, CancellationToken token, bool sse)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(Idle);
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
            throw new TimeoutException("The model stopped sending data for 90 seconds.", error);
        }
    }

    public static Task<string> ReadErrorAsync(HttpContent content, CancellationToken token) =>
        ReadBoundedBodyAsync(content, token);

    internal static async Task<string> ReadBoundedBodyAsync(HttpContent content, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(Idle);
        try
        {
            var stream = await content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
            var bytes = new byte[16 * 1024];
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(length), timer.Token).ConfigureAwait(false);
                if (read == 0) break;
                length += read;
            }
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
