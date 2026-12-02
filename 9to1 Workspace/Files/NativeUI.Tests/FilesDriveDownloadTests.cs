using System.Text;

namespace HavenOS.Files.NativeUI.Tests;

public sealed class FilesDriveDownloadTests
{
    [Fact]
    public async Task RepeatedDownloadsKeepBothCompletedCopiesAndTheirOriginalBytes()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        using var firstSource = new MemoryStream([1, 2, 3]);
        var first = await FilesDriveDownload.SaveAsync(firstSource, "Report.txt", fixture.Cache, 3, token);
        using var nextSource = new MemoryStream([4, 5, 6, 7]);

        var next = await FilesDriveDownload.SaveAsync(nextSource, "Report.txt", fixture.Cache, 4, token);

        Assert.NotEqual(first, next);
        Assert.Equal("Report.txt", Path.GetFileName(first));
        Assert.Equal("Report.txt", Path.GetFileName(next));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(first, token));
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, await File.ReadAllBytesAsync(next, token));
        Assert.Equal(2, fixture.CompletedFiles().Length);
        Assert.Empty(Directory.EnumerateFiles(fixture.Cache, ".download-partial", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedReplacementKeepsEarlierDownloadAndRemovesOnlyItsOwnPartial(bool cancel)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        using var original = new MemoryStream([1, 2, 3]);
        var completed = await FilesDriveDownload.SaveAsync(original, "Report.txt", fixture.Cache, 3, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var interrupted = new InterruptedReadStream(cancel ? cancellation.Cancel : null);

        var attempt = () => FilesDriveDownload.SaveAsync(interrupted, "Report.txt", fixture.Cache, null, cancellation.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(attempt);
        else await Assert.ThrowsAsync<IOException>(attempt);

        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(completed, token));
        Assert.Equal(completed, Assert.Single(fixture.CompletedFiles()));
        Assert.Single(Directory.EnumerateDirectories(fixture.Cache));
        Assert.True(interrupted.DeliveredPartialBytes);
    }

    [Fact]
    public async Task IncompleteDeclaredResponseNeverPublishesAUsableFilename()
    {
        using var fixture = new Fixture();
        using var source = new MemoryStream([1, 2, 3]);

        await Assert.ThrowsAsync<InvalidDataException>(() => FilesDriveDownload.SaveAsync(
            source, "Report.txt", fixture.Cache, 10, TestContext.Current.CancellationToken));

        Assert.Empty(fixture.CompletedFiles());
        Assert.Empty(Directory.EnumerateDirectories(fixture.Cache));
    }

    [Fact]
    public async Task AlreadyCancelledAttemptDoesNotCreateOutput()
    {
        using var fixture = new Fixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        using var source = new MemoryStream([1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FilesDriveDownload.SaveAsync(
            source, "Report.txt", fixture.Cache, 1, cancellation.Token));

        Assert.False(Directory.Exists(fixture.Cache));
    }

    [Fact]
    public async Task ConcurrentAttemptsForTheSameNamePublishIndependentCompletedFiles()
    {
        using var fixture = new Fixture();
        using var first = new MemoryStream([1, 2]);
        using var second = new MemoryStream([3, 4]);
        var token = TestContext.Current.CancellationToken;

        var paths = await Task.WhenAll(
            FilesDriveDownload.SaveAsync(first, "Report.txt", fixture.Cache, 2, token),
            FilesDriveDownload.SaveAsync(second, "Report.txt", fixture.Cache, 2, token));

        Assert.NotEqual(paths[0], paths[1]);
        Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(paths[0], token));
        Assert.Equal(new byte[] { 3, 4 }, await File.ReadAllBytesAsync(paths[1], token));
        Assert.Equal(2, fixture.CompletedFiles().Length);
    }

    [Theory]
    [InlineData("../report.txt")]
    [InlineData("..\\report.txt")]
    [InlineData("..")]
    [InlineData(".download-partial")]
    [InlineData("Report \"final draft\".txt")]
    public async Task DownloadNamesStayInsideTheirAttemptAndOpenAsOneLiteralArgument(string name)
    {
        using var fixture = new Fixture();
        using var source = new MemoryStream([1, 2, 3]);
        var token = TestContext.Current.CancellationToken;

        var path = await FilesDriveDownload.SaveAsync(source, name, fixture.Cache, 3, token);
        var request = FilesDriveDownload.CreateOpenRequest(path);

        Assert.Equal(Path.GetFullPath(fixture.Cache), Path.GetDirectoryName(Path.GetDirectoryName(path)));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path, token));
        Assert.NotEqual(".download-partial", Path.GetFileName(path));
        Assert.Equal("xdg-open", request.FileName);
        Assert.Equal(path, Assert.Single(request.ArgumentList));
        Assert.Empty(request.Arguments);
        Assert.False(request.UseShellExecute);
    }

    [Fact]
    public async Task LongUnicodeNameKeepsItsExtensionWithoutExceedingAFileNameComponent()
    {
        using var fixture = new Fixture();
        using var source = new MemoryStream([1]);
        var name = string.Concat(Enumerable.Repeat("\U0001F4C4", 100)) + ".txt";

        var path = await FilesDriveDownload.SaveAsync(source, name, fixture.Cache, 1, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(path));
        Assert.EndsWith(".txt", path, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(Path.GetFileName(path)), 1, 240);
        Assert.DoesNotContain('\uFFFD', Path.GetFileName(path));
    }

    [Fact]
    public async Task RedirectedCacheIsRejectedWithoutWritingToItsTarget()
    {
        if (OperatingSystem.IsWindows()) return; // Symlink creation can require Windows host privileges.
        using var fixture = new Fixture();
        var target = Path.Combine(fixture.Root, "redirect-target");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(fixture.Cache, target);
        using var source = new MemoryStream([1, 2, 3]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FilesDriveDownload.SaveAsync(
            source, "Report.txt", fixture.Cache, 3, TestContext.Current.CancellationToken));

        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        Assert.NotNull(new DirectoryInfo(fixture.Cache).LinkTarget);
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "files-drive-download-tests-" + Guid.NewGuid().ToString("N"));
        internal string Cache => Path.Combine(Root, "cache");
        internal Fixture() => Directory.CreateDirectory(Root);
        internal string[] CompletedFiles() => Directory.Exists(Cache)
            ? Directory.GetFiles(Cache, "*", SearchOption.AllDirectories) : [];
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class InterruptedReadStream(Action? cancel) : Stream
    {
        internal bool DeliveredPartialBytes { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DeliveredPartialBytes)
            {
                cancel?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("Controlled transfer interruption.");
            }
            buffer.Span[0] = 9;
            DeliveredPartialBytes = true;
            return ValueTask.FromResult(1);
        }
    }
}
