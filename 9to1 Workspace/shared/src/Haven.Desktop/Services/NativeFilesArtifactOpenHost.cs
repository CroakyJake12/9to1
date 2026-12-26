using Haven.Application;
using Haven.Core;
using HavenOS.Files;
using HavenOS.Files.NativeUI;

namespace Haven.Desktop.Services;

/// <summary>A typed mapping from actual Files ownership to a presentation location.
/// Provider metadata is never a command, a path, a URI or an execution grant.</summary>
internal sealed class NativeFilesArtifactOpenHost(Func<AuthenticatedResourceActor, AppContentAddress, Task, bool> navigate)
    : IFilesNativeArtifactOpenHost
{
    private sealed record Handler(string Title, Func<Guid, Guid, AppContentAddress> Location);
    private static readonly IReadOnlyDictionary<(string Owner, string Kind), Handler> Handlers =
        new Dictionary<(string, string), Handler>
        {
            [("canvas", nameof(FilesArtifactType.Canvas))] = new("Canvas", CanvasBrowseAppContentAddress.ForFile)
        };

    public string? OwnerName(FilesArtifactReference artifact) =>
        Handlers.GetValueOrDefault((artifact.OwnerAppId, artifact.ArtifactType))?.Title;

    public bool Queue(AuthenticatedResourceActor actor, Guid storeId, FilesArtifactReference artifact, Task sourceSettlement) =>
        storeId != Guid.Empty && artifact.FileId.Value != Guid.Empty &&
        Handlers.TryGetValue((artifact.OwnerAppId, artifact.ArtifactType), out var app) &&
        navigate(actor, app.Location(storeId, artifact.FileId.Value), sourceSettlement);
}
