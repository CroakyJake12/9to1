using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>One profile/project/file recovery journal, exclusively held by its open editor.
/// The journal is outside the project; restoring never writes project source.</summary>
internal sealed class GamesDraftStore : IDisposable
{
    internal sealed record Entry(int Schema, string Root, string ProjectId, GamesSourceSnapshot Base, string Text);
    private const int MaximumJournalBytes = 26 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly FileStream _lease;
    private readonly string _path, _root, _projectId, _relative;

    internal GamesDraftStore(string preferencesPath, string root, string projectId, string relative)
    {
        if (!Guid.TryParseExact(projectId, "N", out var id) || id == Guid.Empty || !GamesCanonicalFormat.IsProjectRelativePath(relative))
            throw new InvalidDataException("Choose a source from a saved game project.");
        _root = root; _projectId = projectId; _relative = relative;
        var directory = Path.GetDirectoryName(preferencesPath)!;
        DemandUnlinked(directory);
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var key = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(
            JsonSerializer.Serialize(new[] { Path.GetFileName(preferencesPath), root, projectId, relative })))).ToLowerInvariant();
        _path = Path.Combine(directory, "draft-" + key + ".json");
        var lockPath = _path + ".lock";
        DemandUnlinked(lockPath);
        _lease = new FileStream(lockPath, Options(FileMode.OpenOrCreate));
    }

    internal Entry? Read()
    {
        DemandUnlinked(_path);
        if (!File.Exists(_path)) return null;
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumJournalBytes) throw new InvalidDataException("The Games recovery copy is oversized; it was preserved.");
        var entry = JsonSerializer.Deserialize<Entry>(stream, new JsonSerializerOptions { AllowDuplicateProperties = false })
            ?? throw new InvalidDataException("The Games recovery copy is empty; it was preserved.");
        Validate(entry);
        return entry;
    }

    internal void Write(GamesSourceSnapshot source, string text)
    {
        var entry = new Entry(1, _root, _projectId, source, text);
        Validate(entry);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entry);
        if (bytes.Length > MaximumJournalBytes) throw new InvalidDataException("The Games recovery copy exceeds its size limit.");
        DemandUnlinked(_path);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, Options(FileMode.CreateNew)))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Clear()
    {
        DemandUnlinked(_path);
        File.Delete(_path);
    }

    private void Validate(Entry entry)
    {
        if (entry.Schema != 1 || entry.Root != _root || entry.ProjectId != _projectId || entry.Base is null ||
            entry.Base.RelativePath != _relative || entry.Base.Text is null || entry.Text is null ||
            entry.Base.Text.Contains('\0') || entry.Text.Contains('\0'))
            throw new InvalidDataException("The Games recovery copy does not belong to this source; it was preserved.");
        var bom = entry.Base.Utf8Bom ? 3 : 0;
        var limit = GamesCanonicalFormat.MaximumDocumentBytes - bom;
        if (entry.Base.Text.Length > limit || entry.Text.Length > limit ||
            Utf8.GetByteCount(entry.Base.Text) > limit || Utf8.GetByteCount(entry.Text) > limit)
            throw new InvalidDataException("The Games recovery copy exceeds the source editor limit.");
        var bytes = Utf8.GetBytes(entry.Base.Text);
        if (bom != 0) bytes = [0xef, 0xbb, 0xbf, .. bytes];
        if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != entry.Base.Sha256)
            throw new InvalidDataException("The Games recovery copy has an invalid original source hash; it was preserved.");
    }

    private static FileStreamOptions Options(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    private static void DemandUnlinked(string path)
    {
        try { GamesProjectPaths.DemandUnlinkedPath(path); }
        catch (GamesCanonicalException error) { throw new IOException("Games recovery cannot use a linked path.", error); }
    }

    public void Dispose() => _lease.Dispose();
}
