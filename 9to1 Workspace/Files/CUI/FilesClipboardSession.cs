using System;
using System.IO;

namespace HavenOS.Files
{
    /// <summary>
    /// Minimal clipboard session for Files copy/paste/cut workflow.
    /// Tracks a single clipboard operation (copy or cut) and pastes into target dirs.
    /// </summary>
    public sealed class FilesClipboardSession
    {
        private string? _sourcePath;
        private bool _isCut;

        private FilesClipboardSession() { }

        public static FilesClipboardSession Create() => new();

        public void Copy(string sourcePath)
        {
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source file not found", sourcePath);
            _sourcePath = sourcePath;
            _isCut = false;
        }

        public void Cut(string sourcePath)
        {
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source file not found", sourcePath);
            _sourcePath = sourcePath;
            _isCut = true;
        }

        public void Paste(string targetDir)
        {
            if (_sourcePath is null)
                throw new InvalidOperationException("No clipboard content");
            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            var fileName = Path.GetFileName(_sourcePath);
            var destPath = Path.Combine(targetDir, fileName);

            // Collision handling: overwrite by default
            File.Copy(_sourcePath, destPath, overwrite: true);

            if (_isCut)
            {
                File.Delete(_sourcePath);
                _sourcePath = null;
                _isCut = false;
            }
        }
    }
}
