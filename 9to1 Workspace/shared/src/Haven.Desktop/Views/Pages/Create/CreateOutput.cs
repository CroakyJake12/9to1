#if !ANDROID
namespace Haven.Desktop.Views.Pages.Create;

/// <summary>The picker grants one local destination. Move only a verified complete
/// file, never replace another writer's result, and only remove our own stage.</summary>
internal sealed class CreateOutput : IDisposable
{
    private readonly string _destination;
    private bool _owned;
    internal string Pending { get; }

    internal CreateOutput(string path, string extension)
    {
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), "." + extension,
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local ." + extension + " destination.");
        _destination = Path.GetFullPath(path);
        Validate();
        Pending = Path.Combine(Path.GetDirectoryName(_destination)!, $".9to1-{Guid.NewGuid():N}.{extension}");
    }

    private void Validate()
    {
        for (var dir = new FileInfo(_destination).Directory; dir is not null; dir = dir.Parent)
            if (!dir.Exists || dir.LinkTarget is not null || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a local folder without links.");
        if (File.Exists(_destination) || Directory.Exists(_destination) || new FileInfo(_destination).LinkTarget is not null)
            throw new InvalidOperationException("Choose a new name. The existing file was kept.");
    }

    internal static FileStream CreatePrivate(string path, FileOptions options = FileOptions.Asynchronous)
    {
        var settings = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            BufferSize = 65536, Options = options
        };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, settings);
    }

    internal FileStream Open()
    {
        var stream = CreatePrivate(Pending);
        _owned = true;
        return stream;
    }

    internal void AcceptRenderedFile()
    {
        if (new FileInfo(Pending) is not { Exists: true, Length: > 0, LinkTarget: null })
            throw new InvalidDataException("The render did not produce a file.");
        _owned = true;
    }

    internal void Publish(CancellationToken token)
    {
        Validate();
        if (!_owned || new FileInfo(Pending) is not { Exists: true, Length: > 0, LinkTarget: null })
            throw new InvalidDataException("The output file is missing.");
        token.ThrowIfCancellationRequested();
        File.Move(Pending, _destination, false);
        _owned = false;
    }

    public void Dispose()
    {
        if (_owned) File.Delete(Pending);
    }
}
#endif
