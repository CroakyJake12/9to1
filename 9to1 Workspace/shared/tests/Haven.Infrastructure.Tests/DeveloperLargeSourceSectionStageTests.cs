using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class DeveloperLargeSourceSectionStageTests
{
    [Fact]
    public async Task Stages_one_unicode_edit_with_bounded_reads_and_exact_digests()
    {
        const string before = "unchanged μ line\r\n";
        const string after = "updated 🎮 line\nsecond line\n";
        string prefix = new string('p', 65_535) + "é";
        string suffix = new string('s', 4_500_000) + "\nlast untouched line\n";
        byte[] originalBytes = Encoding.UTF8.GetBytes(prefix + before + suffix);
        byte[] desired = Encoding.UTF8.GetBytes(prefix + after + suffix);
        using var source = new BoundedSource(originalBytes);
        using var stage = new MemoryStream();
        var receipt = await DeveloperLargeSourceSectionStage.StageAsync(source, stage, originalBytes.Length,
            Encoding.UTF8.GetByteCount(prefix), before, after, CancellationToken.None);
        Assert.Equal(originalBytes.LongLength, receipt.OriginalBytes);
        Assert.Equal(desired.LongLength, receipt.StagedBytes);
        Assert.Equal(Hash(originalBytes), receipt.BeforeSha256);
        Assert.Equal(Hash(desired), receipt.AfterSha256);
        Assert.True(stage.ToArray().AsSpan().SequenceEqual(desired));
        Assert.True(source.MaxRead <= 65_536);
        using var preview = new BoundedSource(originalBytes);
        Assert.Equal(receipt, await DeveloperLargeSourceSectionStage.PreviewAsync(preview, originalBytes.Length,
            Encoding.UTF8.GetByteCount(prefix), before, after, CancellationToken.None));
        Assert.Equal(Hash(originalBytes), Hash(Encoding.UTF8.GetBytes(prefix + before + suffix)));
        Assert.True(preview.MaxRead <= 65_536);

    }

    [Fact]
    public async Task Rejects_same_length_changed_section_without_changing_original()
    {
        byte[] originalBytes = Encoding.UTF8.GetBytes("before\nreal\nafter\n");
        using var source = new BoundedSource(originalBytes);
        using var privateStage = new MemoryStream();
        await Assert.ThrowsAsync<IOException>(() => DeveloperLargeSourceSectionStage.StageAsync(source, privateStage,
            originalBytes.Length, 7, "lost", "new", CancellationToken.None));
        Assert.Equal("before\nreal\nafter\n", Encoding.UTF8.GetString(originalBytes));
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)0xC2)]
    public async Task Rejects_binary_or_invalid_trailing_utf8(byte trailer)
    {
        byte[] sourceBytes = [(byte)'a', (byte)'b', trailer];
        using var source = new BoundedSource(sourceBytes);
        using var privateStage = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => DeveloperLargeSourceSectionStage.StageAsync(source,
            privateStage, sourceBytes.Length, 1, "b", "z", CancellationToken.None));
        Assert.Equal((byte)'b', sourceBytes[1]);
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private sealed class BoundedSource(byte[] bytes) : MemoryStream(bytes, false)
    {
        public int MaxRead { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length > 65_536) throw new InvalidOperationException("Unbounded source read.");
            MaxRead = Math.Max(MaxRead, buffer.Length);
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
