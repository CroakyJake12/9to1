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
    }
}