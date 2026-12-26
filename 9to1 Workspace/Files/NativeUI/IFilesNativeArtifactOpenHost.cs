using Haven.Application;

namespace HavenOS.Files.NativeUI;

/// <summary>Opens registered Files locations only. The receiving application
/// performs its own read and write checks under the original profile.</summary>
public interface IFilesNativeArtifactOpenHost
{
    string? OwnerName(FilesArtifactReference artifact);
    bool Queue(AuthenticatedResourceActor actor, Guid storeId, FilesArtifactReference artifact, Task sourceSettlement);
}
