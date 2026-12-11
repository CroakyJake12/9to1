using System;
using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace HavenOS.Files.Tests
{
    public class FilesClipboardCutPasteTests : IDisposable
    {
        private readonly string _tempRoot;

        public FilesClipboardCutPasteTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "Files7Cut_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }

        [Fact]
        public void CutPaste_MovesFileAcrossFolders_SourceAbsentDestinationIdentical()
        {
            // Arrange: source folder with a disposable file
            var srcDir = Path.Combine(_tempRoot, "src");
            var dstDir = Path.Combine(_tempRoot, "dst");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);

            var fileName = "movable.txt";
            var srcPath = Path.Combine(srcDir, fileName);
            var content = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
            File.WriteAllBytes(srcPath, content);

            // Act: cut via Files clipboard/session, paste into dstDir
            var session = FilesClipboardSession.Create();
            session.Cut(srcPath);
            session.Paste(dstDir);

            // Assert: source gone, destination exists with identical bytes
            var dstPath = Path.Combine(dstDir, fileName);
            Assert.False(File.Exists(srcPath), "Source file must be absent after cut+paste");
            Assert.True(File.Exists(dstPath), "Pasted file must exist in destination");

            var dstHash = SHA256.HashData(File.ReadAllBytes(dstPath));
            var expectedHash = SHA256.HashData(content);
            Assert.Equal(expectedHash, dstHash);
        }

        [Fact]
        public void CutPaste_FailedPaste_LeavesSourceIntact()
        {
            // Arrange: source folder with a disposable file
            var srcDir = Path.Combine(_tempRoot, "src2");
            Directory.CreateDirectory(srcDir);

            var fileName = "intact.txt";
            var srcPath = Path.Combine(srcDir, fileName);
            var content = new byte[] { 0x01, 0x02, 0x03 };
            File.WriteAllBytes(srcPath, content);

            // Act: cut, then attempt paste into invalid target (null dir triggers exception)
            var session = FilesClipboardSession.Create();
            session.Cut(srcPath);

            // Paste into a path that will fail — use a file as directory (invalid)
            var blockerPath = Path.Combine(_tempRoot, "blocker");
            File.WriteAllBytes(blockerPath, new byte[] { 0xFF });

            Assert.Throws<IOException>(() => session.Paste(blockerPath));

            // Assert: source still intact after failed paste
            Assert.True(File.Exists(srcPath), "Source file must remain intact after failed paste");
            var srcHash = SHA256.HashData(File.ReadAllBytes(srcPath));
            var expectedHash = SHA256.HashData(content);
            Assert.Equal(expectedHash, srcHash);
        }
    }
}
