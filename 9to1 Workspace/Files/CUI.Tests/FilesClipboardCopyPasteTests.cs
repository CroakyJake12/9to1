using System;
using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace HavenOS.Files.Tests
{
    public class FilesClipboardCopyPasteTests : IDisposable
    {
        private readonly string _tempRoot;

        public FilesClipboardCopyPasteTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "Files7Copy_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }

        [Fact]
        public void CopyPaste_DuplicatesFileWithIdenticalBytes()
        {
            // Arrange: source folder with a disposable file
            var srcDir = Path.Combine(_tempRoot, "src");
            var dstDir = Path.Combine(_tempRoot, "dst");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);

            var fileName = "disposable.txt";
            var srcPath = Path.Combine(srcDir, fileName);
            var content = new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F }; // "Hello"
            File.WriteAllBytes(srcPath, content);

            // Act: copy via Files clipboard/session, paste into dstDir
            var session = FilesClipboardSession.Create();
            session.Copy(srcPath);
            session.Paste(dstDir);

            // Assert: both exist with identical bytes
            var dstPath = Path.Combine(dstDir, fileName);
            Assert.True(File.Exists(srcPath), "Source file must still exist after copy");
            Assert.True(File.Exists(dstPath), "Pasted file must exist in destination");

            var srcHash = SHA256.HashData(File.ReadAllBytes(srcPath));
            var dstHash = SHA256.HashData(File.ReadAllBytes(dstPath));
            Assert.Equal(srcHash, dstHash);
        }

        [Fact]
        public void CopyPaste_SameNameCollision_HandledPerContract()
        {
            // Arrange: destination already has a file with the same name
            var srcDir = Path.Combine(_tempRoot, "src2");
            var dstDir = Path.Combine(_tempRoot, "dst2");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);

            var fileName = "collision.txt";
            File.WriteAllBytes(Path.Combine(srcDir, fileName), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(dstDir, fileName), new byte[] { 9, 9, 9 });

            // Act
            var session = FilesClipboardSession.Create();
            session.Copy(Path.Combine(srcDir, fileName));
            session.Paste(dstDir);

            // Assert: collision handled — overwrite contract means dst bytes match src
            var dstPath = Path.Combine(dstDir, fileName);
            Assert.True(File.Exists(dstPath), "A file must exist at destination after collision paste");
            var srcHash = SHA256.HashData(File.ReadAllBytes(Path.Combine(srcDir, fileName)));
            var dstHash = SHA256.HashData(File.ReadAllBytes(dstPath));
            Assert.Equal(srcHash, dstHash);
        }
    }
}
