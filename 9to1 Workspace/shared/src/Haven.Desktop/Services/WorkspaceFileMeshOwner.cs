#if !ANDROID
using System.Security.Cryptography;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>Only a platform picker can issue a file choice. No paths or bookmarks cross
/// the link. Losing the selection requires choosing the file again, including on restart.</summary>
internal sealed class WorkspaceFileMeshOwner(WorkspaceMeshAccess authority, IMeshFileTransferStore inbox)
    : WorkspaceMeshOwner(authority, MeshSyncScope.Files, "files.picked-copy.v1"), IMeshSelectedFileOwner
{
    private const int MaximumBytes = 512 * 1024;
    private sealed record FileCopy(string Name, byte[] Bytes);
    private sealed record Selection(WorkspaceMeshAccess.Session Session, Guid Peer, MeshSyncChoice Choice,
        MeshSyncMutation Capture, long Expires);
    private volatile Selection? _selection;

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 120 && name is not "." and not ".." &&
        !name.Any(c => c is '/' or '\\' || char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    public async Task<MeshSyncChoice> SelectAsync(Guid peerDeviceId, IStorageFile file, CancellationToken cancellationToken)
    {
        _selection = null;
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        var name = file.Name;
        if (peerDeviceId == Guid.Empty || !ValidName(name)) throw new InvalidDataException("Choose a file with a short, plain name.");
        await using var stream = await file.OpenReadAsync().ConfigureAwait(false);
        var bytes = new byte[MaximumBytes + 1];
        var used = 0;
        while (used < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(used), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            used += count;
        }
        if (used > MaximumBytes) throw new InvalidDataException("For files over 512 KiB, use Send file.");
        var capture = Describe(Guid.NewGuid(), 1, new FileCopy(name, bytes[..used]));
        var choice = new MeshSyncChoice(capture.ResourceId, $"{name} · {used:N0} bytes", 1, capture.ContentHash);
        await Access.CheckActorAsync(session, cancellationToken).ConfigureAwait(false);
        _selection = new(session, peerDeviceId, choice, capture, Environment.TickCount64 + 300_000);
        return choice;
    }

    private Selection? Current(WorkspaceMeshAccess.Session session) =>
        _selection is { } item && ReferenceEquals(item.Session, session) &&
        Environment.TickCount64 < item.Expires ? item : null;

    public override async Task<IReadOnlyList<MeshSyncChoice>> ListChoicesAsync(Guid peerDeviceId, CancellationToken cancellationToken)
    {
        var item = Current(await Access.OpenAsync(cancellationToken).ConfigureAwait(false));
        return item != null && item.Peer == peerDeviceId ? [item.Choice] : [];
    }

    public override async ValueTask<bool> IsAllowedAsync(Guid peerDeviceId, Guid resourceId, bool outbound,
        CancellationToken cancellationToken)
    {
        if (peerDeviceId == Guid.Empty || resourceId == Guid.Empty) return false;
        var item = Current(await Access.OpenAsync(cancellationToken).ConfigureAwait(false));
        return outbound ? item?.Peer == peerDeviceId && item.Choice.ResourceId == resourceId
            : item?.Choice.ResourceId != resourceId;
    }

    public override async Task<MeshSyncMutation?> CaptureAsync(Guid resourceId, CancellationToken cancellationToken)
    {
        var item = Current(await Access.OpenAsync(cancellationToken).ConfigureAwait(false));
        return item?.Choice.ResourceId == resourceId ? item.Capture : null;
    }

    // File receipts must go through the coordinator's scoped file dispatch.
    public override Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public async Task<MeshReceivedFile?> TryReceiveFileAsync(MeshSyncMutation mutation, CancellationToken cancellationToken)
    {
        var session = await Access.OpenAsync(cancellationToken).ConfigureAwait(false);
        var copy = Read<FileCopy>(mutation);
        if (mutation.Revision != 1 || !ValidName(copy.Name) || copy.Bytes is not { Length: <= MaximumBytes }) return null;
        var source = mutation.OriginDeviceId;
        var id = mutation.OperationId;
        await inbox.BeginAsync(source, id, copy.Name, copy.Bytes.Length, cancellationToken).ConfigureAwait(false);
        try
        {
            var count = 0;
            for (var pos = 0; pos < copy.Bytes.Length; pos += MeshCoordinator.FileChunkBytes)
            {
                var chunk = copy.Bytes.AsMemory(pos, Math.Min(MeshCoordinator.FileChunkBytes, copy.Bytes.Length - pos));
                await inbox.AppendAsync(source, id, count++, chunk, cancellationToken).ConfigureAwait(false);
            }
            await Access.CheckActorAsync(session, cancellationToken).ConfigureAwait(false);
            var path = await inbox.CompleteAsync(source, id, count, Convert.ToHexString(SHA256.HashData(copy.Bytes)),
                cancellationToken).ConfigureAwait(false);
            return new(id, source, string.Empty, copy.Name, copy.Bytes.Length, path, DateTimeOffset.UtcNow);
        }
        catch
        {
            await inbox.AbortAsync(source, id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }
}
#endif
