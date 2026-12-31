namespace HavenOS.Files.NativeHost;

/// <summary>Stage a local export beside a destination granted by the native picker.
/// New-file exports never overwrite. A confirmed replacement also checks the
/// selected file's metadata again immediately before publication.</summary>
public sealed class SelectedLocalOutput : IDisposable
{
    private readonly string _destination;
    private bool _owned;
    private readonly FileStamp? _replacement;
    private readonly record struct FileStamp(long Length, DateTime Created, DateTime Written);

    public string Pending { get; }

    /// <summary>A short leaf suggestion only. The user still picks the destination.</summary>
    public static string SuggestedStem(string title)
    {
        var stem = new System.Text.StringBuilder();
        foreach (var c in title.Trim())
        {
            if (stem.Length == 60) break;
            if (char.IsControl(c) || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
                stem.Append('_');
            else stem.Append(c);
        }
        if (stem.Length > 0 && char.IsHighSurrogate(stem[^1])) stem.Length--;
        var name = stem.ToString().Trim(' ', '.');
        if (name.Length == 0) return "Untitled";
        var first = name.Split('.')[0].ToUpperInvariant();
        return first is "CON" or "PRN" or "AUX" or "NUL" ||
            first.Length == 4 && (first[..3] is "COM" or "LPT") && char.IsAsciiDigit(first[3])
            ? "_" + name : name;
    }

    public SelectedLocalOutput(string path, string? extension = null, bool replaceConfirmed = false)
    {
        if (!Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(Path.GetFileName(path)))
            throw new ArgumentException("Choose a local file.");
        if (extension is not null && (extension.Length is < 1 or > 16 || !extension.All(char.IsAsciiLetterOrDigit) ||
            !string.Equals(Path.GetExtension(path), "." + extension, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a local ." + extension + " destination.");
        _destination = Path.GetFullPath(path);
        _replacement = InspectDestination();
        if (_replacement.HasValue && !replaceConfirmed)
            throw new InvalidOperationException("Choose a new name. The existing file was kept.");
        Pending = Path.Combine(Path.GetDirectoryName(_destination)!, $".9to1-{Guid.NewGuid():N}.{extension ?? "tmp"}");
    }

    private FileStamp? InspectDestination()
    {
        var file = new FileInfo(_destination);
        for (var dir = file.Directory; dir is not null; dir = dir.Parent)
            if (!dir.Exists || dir.LinkTarget is not null || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a local folder without links.");
        if (Directory.Exists(_destination) || file.LinkTarget is not null ||
            file.Exists && (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new IOException("Choose a writable local file without links.");
        return file.Exists ? new FileStamp(file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc) : null;
    }

    public static FileStream CreatePrivate(string path, FileOptions options = FileOptions.Asynchronous)
    {
        var settings = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            BufferSize = 65536, Options = options
        };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, settings);
    }

    public FileStream Open()
    {
        var stream = CreatePrivate(Pending);
        _owned = true;
        return stream;
    }

    public void AcceptRenderedFile()
    {
        if (new FileInfo(Pending) is not { Exists: true, Length: > 0, LinkTarget: null })
            throw new InvalidDataException("The render did not produce a file.");
        _owned = true;
    }

    public void Publish(CancellationToken token, long? expectedLength = null)
    {
        if (InspectDestination() != _replacement)
            throw new IOException("The destination changed. Choose the file again.");
        var staged = new FileInfo(Pending);
        if (!_owned || !staged.Exists || staged.LinkTarget is not null ||
            (expectedLength.HasValue ? staged.Length != expectedLength.Value : staged.Length == 0))
            throw new InvalidDataException("The output file is missing or incomplete.");
        token.ThrowIfCancellationRequested();
        File.Move(Pending, _destination, _replacement.HasValue);
        _owned = false;
    }

    public void Dispose()
    {
        if (_owned) File.Delete(Pending);
    }
}
