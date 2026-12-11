/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/Updates/SafeArchiveExtractor.cs, in the Infrastructure layer.
 * What: This file owns SafeArchiveLimits and SafeArchiveExtractor: bounded, traversal/symlink-safe zip extraction for rolling packages.
 * How: Every entry is validated before a byte is written — relative path only, no parent segments, no backslashes, no absolute/drive paths, no duplicates (case-insensitive), Unix file-type must be regular file or directory when present, and entry/total size caps are enforced both from headers and from bytes actually written. Executable bits from Unix mode are preserved on Unix hosts.
 * Why: A rolling zip is downloaded content and must never be able to write outside its staging directory, plant symlinks, exhaust disk, or smuggle device files into the install.
 * Maintenance: Keep caps bounded by default; raise them only through explicit options. On any violation the caller discards the whole staging directory.
 */

using System.IO.Compression;

namespace Haven.Infrastructure;

/// <summary>Hard bounds for rolling-package extraction. Defaults are generous for a desktop app yet finite.</summary>
/// <param name="MaxEntries">Maximum number of archive entries.</param>
/// <param name="MaxEntryBytes">Maximum uncompressed bytes for one entry.</param>
/// <param name="MaxTotalBytes">Maximum total uncompressed bytes across the archive.</param>
public sealed record SafeArchiveLimits(
    int MaxEntries = 20_000,
    long MaxEntryBytes = 2L * 1024 * 1024 * 1024,
    long MaxTotalBytes = 8L * 1024 * 1024 * 1024);

/// <summary>Result of a successful safe extraction.</summary>
/// <param name="FileCount">Number of regular files written.</param>
/// <param name="TotalBytes">Total uncompressed bytes written.</param>
/// <param name="RelativeFiles">Archive-relative file paths written (forward slashes).</param>
public sealed record SafeExtractionResult(int FileCount, long TotalBytes, IReadOnlyList<string> RelativeFiles);

/// <summary>Extracts rolling zips without ever writing outside the destination directory.</summary>
public static class SafeArchiveExtractor
{
    /// <summary>
    /// Extracts <paramref name="zipPath"/> into <paramref name="destinationDirectory"/> after validating every entry.
    /// The destination is created if missing and should be a disposable staging directory owned by the caller.
    /// </summary>
    /// <param name="zipPath">Full path to the verified zip.</param>
    /// <param name="destinationDirectory">Staging directory to populate.</param>
    /// <param name="limits">Extraction bounds.</param>
    /// <param name="cancellationToken">Propagates cancellation; partial staging is the caller's to discard.</param>
    /// <returns>Extraction summary.</returns>
    /// <exception cref="InvalidDataException">On traversal, symlink, duplicate, non-regular-file, oversized or otherwise unsafe entries.</exception>
    public static async Task<SafeExtractionResult> ExtractAsync(string zipPath, string destinationDirectory, SafeArchiveLimits limits, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentNullException.ThrowIfNull(limits);

        var destinationFull = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(destinationFull);
        var prefix = destinationFull.EndsWith(Path.DirectorySeparatorChar) ? destinationFull : destinationFull + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException($"Rolling archive has {archive.Entries.Count} entries, exceeding the limit of {limits.MaxEntries}.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        long total = 0;
        var buffer = new byte[81920];

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = ValidateEntryName(entry);
            if (!seen.Add(relative))
            {
                throw new InvalidDataException($"Rolling archive contains a duplicate entry '{relative}'.");
            }

            var unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            var fileType = unixMode & 0xF000;
            var isDirectory = relative.EndsWith('/') || fileType == 0x4000;
            if (fileType == 0xA000)
            {
                throw new InvalidDataException($"Rolling archive entry '{relative}' is a symbolic link; links are refused.");
            }
            if (fileType is not (0 or 0x4000 or 0x8000))
            {
                throw new InvalidDataException($"Rolling archive entry '{relative}' is not a regular file or directory; refusing special files.");
            }

            var target = Path.GetFullPath(Path.Combine(destinationFull, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Rolling archive entry '{relative}' escapes the staging directory.");
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.Length > limits.MaxEntryBytes)
            {
                throw new InvalidDataException($"Rolling archive entry '{relative}' ({entry.Length} bytes) exceeds the per-entry limit.");
            }
            if (total + entry.Length > limits.MaxTotalBytes)
            {
                throw new InvalidDataException("Rolling archive exceeds the total uncompressed size limit.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var source = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: buffer.Length, useAsync: true);
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                written += read;
                total += read;
                if (written > limits.MaxEntryBytes || total > limits.MaxTotalBytes)
                {
                    throw new InvalidDataException($"Rolling archive entry '{relative}' exceeds the size limit while writing.");
                }
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (written != entry.Length && entry.Length >= 0)
            {
                // ZipArchive reports the true uncompressed length; a mismatch means a corrupt/forged archive.
                throw new InvalidDataException($"Rolling archive entry '{relative}' length mismatch (declared {entry.Length}, wrote {written}).");
            }

            ApplyUnixMode(target, unixMode);
            files.Add(relative);
        }

        return new SafeExtractionResult(files.Count, total, files);
    }

    /// <summary>Validates one entry name and returns its normalized forward-slash relative form (directories keep a trailing <c>/</c>).</summary>
    /// <param name="entry">Archive entry to validate.</param>
    /// <exception cref="InvalidDataException">On absolute, traversal, backslash, empty-segment or control-character names.</exception>
    public static string ValidateEntryName(ZipArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ValidateEntryName(entry.FullName);
    }

    /// <summary>Validates a would-be archive-relative name; shared with descriptor/main-executable checks.</summary>
    /// <param name="fullName">Raw entry name.</param>
    /// <exception cref="InvalidDataException">On any unsafe name.</exception>
    public static string ValidateEntryName(string? fullName)
    {
        if (string.IsNullOrEmpty(fullName))
        {
            throw new InvalidDataException("Rolling archive contains an entry with an empty name.");
        }
        if (fullName.Contains('\\', StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Rolling archive entry '{fullName}' uses backslashes; refusing ambiguous paths.");
        }
        if (fullName.StartsWith('/') || fullName.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Rolling archive entry '{fullName}' is absolute; refusing.");
        }
        if (fullName.Length >= 2 && fullName[1] == ':' && char.IsLetter(fullName[0]))
        {
            throw new InvalidDataException($"Rolling archive entry '{fullName}' has a drive prefix; refusing.");
        }
        foreach (var c in fullName)
        {
            if (char.IsControl(c))
            {
                throw new InvalidDataException("Rolling archive contains an entry name with control characters.");
            }
        }
        var isDirectory = fullName.EndsWith('/');
        var trimmed = isDirectory ? fullName[..^1] : fullName;
        if (trimmed.Length == 0)
        {
            throw new InvalidDataException($"Rolling archive entry '{fullName}' is empty.");
        }
        foreach (var segment in trimmed.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw new InvalidDataException($"Rolling archive entry '{fullName}' contains an unsafe path segment.");
            }
        }
        return isDirectory ? trimmed + "/" : trimmed;
    }

    private static void ApplyUnixMode(string path, int unixMode)
    {
        if (unixMode == 0) return;
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())) return;
        var permissions = unixMode & 0x1FF;
        var mode = UnixFileMode.None;
        if ((permissions & 0x100) != 0) mode |= UnixFileMode.UserRead;
        if ((permissions & 0x080) != 0) mode |= UnixFileMode.UserWrite;
        if ((permissions & 0x040) != 0) mode |= UnixFileMode.UserExecute;
        if ((permissions & 0x020) != 0) mode |= UnixFileMode.GroupRead;
        if ((permissions & 0x010) != 0) mode |= UnixFileMode.GroupWrite;
        if ((permissions & 0x008) != 0) mode |= UnixFileMode.GroupExecute;
        if ((permissions & 0x004) != 0) mode |= UnixFileMode.OtherRead;
        if ((permissions & 0x002) != 0) mode |= UnixFileMode.OtherWrite;
        if ((permissions & 0x001) != 0) mode |= UnixFileMode.OtherExecute;
        if (mode == UnixFileMode.None) return;
        try { File.SetUnixFileMode(path, mode); }
        catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException) { _ = ex; }
    }
}
