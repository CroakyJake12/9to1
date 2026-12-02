using System.Diagnostics;
using System.Text;

namespace HavenOS.Files.NativeUI;

/// <summary>Materialises one completed Drive download for the native system-open
/// action. A later attempt never replaces a prior completed local copy.</summary>
internal static class FilesDriveDownload
{
    private const string PartialName = ".download-partial";

    internal static async Task<string> SaveAsync(Stream source, string displayName,
        string cacheDirectory, long? expectedLength, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        if (expectedLength is < 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        cancellationToken.ThrowIfCancellationRequested();

        var root = Path.GetFullPath(cacheDirectory);
        RequireDirectPath(root);
        Directory.CreateDirectory(root);
        RequireDirectPath(root);
        var attempt = Path.Combine(root, "download-" + Guid.NewGuid().ToString("N"));
        var partial = Path.Combine(attempt, PartialName);
        var completed = Path.Combine(attempt, SafeFileName(displayName));
        var ownsPartial = false;
        var published = false;
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(attempt);
            else Directory.CreateDirectory(attempt, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RequireDirectPath(attempt);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                ownsPartial = true;
                await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                if (expectedLength is { } length && output.Length != length)
                    throw new InvalidDataException("The Drive download did not match its response length.");
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, completed, overwrite: false);
            published = true;
            return completed;
        }
        finally
        {
            if (!published)
            {
                // Delete only this attempt's own partial. A failed cleanup must
                // not hide the actual transfer failure or touch completed copies.
                try { if (ownsPartial) File.Delete(partial); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try { if (Directory.Exists(attempt)) Directory.Delete(attempt, recursive: false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static ProcessStartInfo CreateOpenRequest(string completedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(completedPath);
        if (!Path.IsPathFullyQualified(completedPath))
            throw new ArgumentException("Open requires the completed download's absolute path.", nameof(completedPath));
        var request = new ProcessStartInfo("xdg-open") { UseShellExecute = false, CreateNoWindow = true };
        request.ArgumentList.Add(completedPath);
        return request;
    }

    private static string SafeFileName(string displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(displayName.Select(character => character is '/' or '\\'
            || char.IsControl(character) || invalid.Contains(character) ? '_' : character).ToArray()).Trim().TrimEnd('.');
        if (name.Length == 0) name = "drive-item";
        if (StringComparer.OrdinalIgnoreCase.Equals(name, PartialName)) name = "download-" + name;
        if (Encoding.UTF8.GetByteCount(name) <= 240) return name;

        var extension = Path.GetExtension(name);
        if (Encoding.UTF8.GetByteCount(extension) > 32) extension = string.Empty;
        var stem = extension.Length == 0 ? name : name[..^extension.Length];
        var budget = 240 - Encoding.UTF8.GetByteCount(extension);
        var truncated = new StringBuilder();
        foreach (var rune in stem.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > budget) break;
            truncated.Append(rune.ToString());
            budget -= rune.Utf8SequenceLength;
        }
        return truncated.Append(extension).ToString();
    }

    // Like the existing Files directory boundary, this is a point-in-time
    // redirect check, not handle-based confinement against concurrent writers.
    private static void RequireDirectPath(string path)
    {
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException("The Drive download cache redirects to another location.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
