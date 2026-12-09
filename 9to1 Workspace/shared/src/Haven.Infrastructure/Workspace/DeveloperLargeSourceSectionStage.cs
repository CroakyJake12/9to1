using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Haven.Infrastructure;

/// <summary>Transforms one reviewed section into a caller-held private stage. This never opens
/// or replaces a destination path. A future native publisher must authenticate both digests,
/// the owner-issued file witness and the actual staged handle before its authorized swap.</summary>
internal static class DeveloperLargeSourceSectionStage
{
    private const int BufferBytes = 65_536;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal sealed record Receipt(long OriginalBytes, long StagedBytes, string BeforeSha256, string AfterSha256);


    // Review computes exact before/after digests without allocating a temp file
    // under READ. Bounded scratch is reused by StageAsync; this sink retains no bytes.
    internal static async Task<Receipt> PreviewAsync(Stream original, long observedOriginalLength,
        long sectionFirstByte, string exactOriginalSection, string editedSection, CancellationToken token)
    {
        using var rejected = new CountingSink();
        return await StageAsync(original, rejected, observedOriginalLength, sectionFirstByte,
            exactOriginalSection, editedSection, token).ConfigureAwait(false);
    }

    private sealed class CountingSink : Stream
    {
        private long _length;
        public override bool CanRead => false;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _length = checked(_length + count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _length = checked(_length + buffer.Length);
            return ValueTask.CompletedTask;
        }
    }
    internal static async Task<Receipt> StageAsync(Stream original, Stream privateStage,
        long observedOriginalLength, long sectionFirstByte, string exactOriginalSection,
        string editedSection, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(privateStage);
        ArgumentNullException.ThrowIfNull(exactOriginalSection);
        ArgumentNullException.ThrowIfNull(editedSection);
        if (ReferenceEquals(original, privateStage) || !original.CanRead || !privateStage.CanWrite ||
            !original.CanSeek || !privateStage.CanSeek || original.Position != 0 || privateStage.Position != 0 ||
            privateStage.Length != 0 || original.Length != observedOriginalLength ||
            observedOriginalLength < 0 || sectionFirstByte < 0 || sectionFirstByte > observedOriginalLength)
            throw new ArgumentException("Stage one exact original file into a distinct empty private file.");

        // The document may be arbitrarily long. Only the single active editor
        // section is materialized here, like an existing versioned bounded draft.
        var beforeLength = StrictUtf8.GetByteCount(exactOriginalSection);
        var afterLength = StrictUtf8.GetByteCount(editedSection);
        if (beforeLength is 0 or > BufferBytes || afterLength > BufferBytes ||
            sectionFirstByte > observedOriginalLength - beforeLength ||
            exactOriginalSection.Contains('\0') || editedSection.Contains('\0'))
            throw new ArgumentException("The selected source section does not match a supported bounded text draft.");
        var before = StrictUtf8.GetBytes(exactOriginalSection);
        var after = StrictUtf8.GetBytes(editedSection);

        using var originalHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stagedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var input = ArrayPool<byte>.Shared.Rent(BufferBytes);
        var validatedChars = ArrayPool<char>.Shared.Rent(StrictUtf8.GetMaxCharCount(BufferBytes));
        try
        {
            var decoder = StrictUtf8.GetDecoder();
            await CopyCurrentAsync(sectionFirstByte).ConfigureAwait(false);
            await original.ReadExactlyAsync(input.AsMemory(0, before.Length), token).ConfigureAwait(false);
            if (!input.AsSpan(0, before.Length).SequenceEqual(before))
                throw new IOException("The exact reviewed source section changed; its original file was not written.");
            ObserveOriginal(before.Length);
            await privateStage.WriteAsync(after, token).ConfigureAwait(false);
            stagedHash.AppendData(after);
            await CopyCurrentAsync(observedOriginalLength - sectionFirstByte - before.Length).ConfigureAwait(false);
            // Reject a shifted length or invalid trailing UTF-8 instead of
            // publishing a partial file or accepting a binary as text.
            if (original.Length != observedOriginalLength ||
                await original.ReadAsync(input.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
                throw new IOException("The selected source changed length during staging.");
            _ = decoder.GetChars(ReadOnlySpan<byte>.Empty, validatedChars.AsSpan(), true);
            token.ThrowIfCancellationRequested();
            return new(observedOriginalLength, checked(observedOriginalLength - before.Length + after.Length),
                Convert.ToHexString(originalHash.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(stagedHash.GetHashAndReset()).ToLowerInvariant());

            async Task CopyCurrentAsync(long remaining)
            {
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(BufferBytes, remaining);
                    await original.ReadExactlyAsync(input.AsMemory(0, count), token).ConfigureAwait(false);
                    ObserveOriginal(count);
                    await privateStage.WriteAsync(input.AsMemory(0, count), token).ConfigureAwait(false);
                    stagedHash.AppendData(input, 0, count);
                    remaining -= count;
                }
            }

            void ObserveOriginal(int count)
            {
                token.ThrowIfCancellationRequested();
                var bytes = input.AsSpan(0, count);
                if (bytes.Contains((byte)0)) throw new InvalidDataException("The selected original is not a text file.");
                _ = decoder.GetChars(bytes, validatedChars.AsSpan(), false);
                originalHash.AppendData(bytes);
            }
        }
        catch (DecoderFallbackException error)
        { throw new InvalidDataException("The selected original is not valid UTF-8 text.", error); }
        finally
        {
            ArrayPool<byte>.Shared.Return(input, clearArray: true);
            ArrayPool<char>.Shared.Return(validatedChars, clearArray: true);
        }
    }
}
