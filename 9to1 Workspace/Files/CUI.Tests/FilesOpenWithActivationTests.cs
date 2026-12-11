using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace HavenOS.Files.CUI.Tests
{
    /// <summary>
    /// E8-FILES6-OPENWITH-001: Opening a disposable file in Files
    /// activates the associated workspace/owner or a typed unavailable reason.
    /// </summary>
    public class FilesOpenWithActivationTests : IDisposable
    {
        private readonly string _tempDir;

        public FilesOpenWithActivationTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "Files6OpenWith_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }

        [Fact]
        public async Task OpenTxt_ResolvesOwnerAndWorkspace()
        {
            // Arrange: create a temp .txt disposable file
            var filePath = Path.Combine(_tempDir, "disposable.txt");
            await File.WriteAllTextAsync(filePath, "test content");

            // Act: resolve activation through canonical Files activation service
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(filePath);

            // Assert: resolved owner/workspace id matches registered association
            Assert.True(result.IsResolved);
            Assert.NotNull(result.OwnerId);
            Assert.NotNull(result.WorkspaceId);
            Assert.Equal(ActivationUnavailableReason.None, result.UnavailableReason);
        }

        [Fact]
        public async Task OpenKnownAppArtifact_ResolvesOwner()
        {
            // Arrange: create a temp file with a known app extension
            var filePath = Path.Combine(_tempDir, "artifact.canvas");
            await File.WriteAllTextAsync(filePath, "{}");

            // Act
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(filePath);

            // Assert
            Assert.True(result.IsResolved);
            Assert.NotNull(result.OwnerId);
        }

        [Fact]
        public async Task OpenUnknownExtension_YieldsTypedUnavailable()
        {
            // Arrange
            var filePath = Path.Combine(_tempDir, "unknown.xyz999");
            await File.WriteAllTextAsync(filePath, "data");

            // Act
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(filePath);

            // Assert: typed unavailable, NOT generic failure, NOT credential text
            Assert.False(result.IsResolved);
            Assert.Equal(ActivationUnavailableReason.NoRegisteredHandler, result.UnavailableReason);
            // Must not contain credential-like text
            Assert.DoesNotContain("password", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("credential", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        [Fact]
        public async Task OpenMissingTarget_ReturnsTypedFileNotFound()
        {
            // Arrange: create a temp file, then delete it before activation
            var filePath = Path.Combine(_tempDir, "will-be-deleted.txt");
            await File.WriteAllTextAsync(filePath, "content");
            File.Delete(filePath);

            // Act
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(filePath);

            // Assert: typed missing-target reason, no exception
            Assert.False(result.IsResolved);
            Assert.Equal(ActivationUnavailableReason.FileNotFound, result.UnavailableReason);
            Assert.Contains("not found", result.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task OpenMissingTarget_ListingStillWorks()
        {
            // Arrange: create two files, delete one between listing and open
            var file1 = Path.Combine(_tempDir, "keep.txt");
            var file2 = Path.Combine(_tempDir, "delete-me.txt");
            await File.WriteAllTextAsync(file1, "keep");
            await File.WriteAllTextAsync(file2, "delete");

            // Simulate listing: both files exist
            var listed = Directory.GetFiles(_tempDir);
            Assert.Equal(2, listed.Length);

            // Delete one file between listing and open
            File.Delete(file2);

            // Act: activate the deleted file
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(file2);

            // Assert: typed missing-target, no exception
            Assert.False(result.IsResolved);
            Assert.Equal(ActivationUnavailableReason.FileNotFound, result.UnavailableReason);

            // Assert: subsequent listing of same folder still works
            var remaining = Directory.GetFiles(_tempDir);
            Assert.Single(remaining);
            Assert.Equal(file1, remaining[0]);
        }

        [Fact]
        public async Task OpenCorruptTarget_NoExceptionEscapes()
        {
            // Arrange: create a file with known extension but corrupt/empty content
            var filePath = Path.Combine(_tempDir, "corrupt.canvas");
            await File.WriteAllTextAsync(filePath, "");

            // Act: activation should not throw even with corrupt content
            var service = new FilesActivationService();
            var result = await service.ActivateAsync(filePath);

            // Assert: resolves by extension (file exists), no exception
            Assert.True(result.IsResolved);
            Assert.Equal(ActivationUnavailableReason.None, result.UnavailableReason);
        }
    }
}