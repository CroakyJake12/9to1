using Haven.Application;

namespace Haven.Core.Tests;

// Play publishes through per-key compare/exchange. Exercise the real settings
// store, including a fresh reader after save, in a disposable private directory.
internal sealed class PlayTestLibrary : IAppPaths, IDisposable
{
    public string DataDirectory { get; } = Directory.CreateTempSubdirectory("play-library-").FullName;
    public string DatabasePath => Path.Combine(DataDirectory, "data.db");
    public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
    public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");

    public VersionedAtomicSettingsStore Open() => new(this);
    public void Dispose() => Directory.Delete(DataDirectory, recursive: true);
}
