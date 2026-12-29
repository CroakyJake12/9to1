using Avalonia.Platform.Storage;
using Haven.Application;

namespace Haven.Desktop.Services;

internal interface IMeshSelectedFileOwner : IMeshFileSyncOwner
{
    // The page owns the platform handle for the lifetime of this call.
    Task<MeshSyncChoice> SelectAsync(Guid peerDeviceId, IStorageFile file, CancellationToken cancellationToken);
}
