namespace HavenOS.Home.NativeUI;

/// <summary>Write to a new sibling of the user-selected file. Observe cancellation,
/// the current document and the original destination just before publication.</summary>
public sealed record WorkExportDestination
{
    private string Path { get; }
    private long? Size { get; }
    private DateTime? LastWrite { get; }

    private WorkExportDestination(string path, long? size, DateTime? lastWrite)
        => (Path, Size, LastWrite) = (path, size, lastWrite);

    public static WorkExportDestination Capture(string fileName)
    {
        var info = new FileInfo(fileName);
        if (info.LinkTarget is not null || Directory.Exists(info.FullName))
            throw new IOException("Choose a regular file for this export.");
        return new(info.FullName, info.Exists ? info.Length : null, info.Exists ? info.LastWriteTimeUtc : null);
    }

    public async Task CommitAsync(byte[] data, CancellationToken ct, Func<bool>? current = null,
        int maximumBytes = 128 * 1024 * 1024)
    {
        if (data.Length <= 0 || data.Length > maximumBytes || maximumBytes > 512 * 1024 * 1024) throw new InvalidDataException("The export could not be written.");
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        var temporary = System.IO.Path.Combine(directory, $".9to1-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var owned = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                owned = true;
                await stream.WriteAsync(data, ct);
                await stream.FlushAsync(ct);
            }
            if (this != Capture(Path)) throw new IOException("The destination changed. Choose the file again.");
            ct.ThrowIfCancellationRequested();
            if (current is not null && !current()) throw new IOException("The drawing changed. Choose Export again.");
            File.Move(temporary, Path, overwrite: Size.HasValue);
            owned = false;
        }
        finally { if (owned) File.Delete(temporary); }
    }
}
