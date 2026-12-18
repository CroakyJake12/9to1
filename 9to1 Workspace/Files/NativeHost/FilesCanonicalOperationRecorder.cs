using HavenOS.Files;
using Haven.Application;

namespace HavenOS.Files.NativeHost;

/// <summary>
/// Port for the canonical V10 Files record. The real provider commit remains the Files authority;
/// this recorder mirrors the committed operation into the shared V10 Information/Trust services
/// and returns only after the canonical operation receipt is committed.
/// </summary>
public interface IFilesCanonicalOperationRecorder
{
    Task RecordCommittedAsync(FilesOperation operation, FilesNativeBrowserPage page,
        AuthenticatedResourceActor actor, string effectiveName, CancellationToken token = default);
}
