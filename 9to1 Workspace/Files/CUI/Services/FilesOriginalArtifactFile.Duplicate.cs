using System.Security.Cryptography;

namespace HavenOS.Files;

internal sealed class FilesDeviceChangedException()
    : IOException("The selected item has changed on disk. Refresh its folder before continuing.");

public sealed partial class FilesOriginalArtifactFile
{
    /// <summary>Copies only the approved, bounded device file beside its original.
    /// Creation is exclusive and both the source and destination are retained.</summary>
    internal static async Task<FilesOriginalArtifactFile> DuplicateAsync(DeviceMove copy,
        HostedItemMetadata row, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DemandLeaf(copy.Name);
        DemandLeaf(copy.OldName);
        if (copy.From != copy.To || copy.OldName != row.Name || copy.Folder || row.Kind != HostedItemKind.File ||
            row.SizeBytes is not { } size || size is < 0 or > 16 * 1024 * 1024 || size != copy.Original.Size ||
            row.ContentHash is not { } hash) throw new FilesDeviceChangedException();
        FilesOriginalArtifactFile? target = null;
        byte[]? bytes = null;
        try
        {
            await using var parent = await RetainParent(copy.From, token).ConfigureAwait(false);
            if (MoveStamp(parent.RetainedHandle, true).Key != copy.OriginalParent)
                throw new FilesDeviceChangedException();
            await using var source = OpenRead(copy.From, copy.OldName);
            if (MoveStamp(source._leaf!, false) != copy.Original) throw new FilesDeviceChangedException();
            bytes = size == 0 ? [] : await source.ReadAsync(size, token).ConfigureAwait(false);
            if (hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) hash = hash[7..];
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new FilesDeviceChangedException();
            source.DemandUnchanged(size);
            parent.DemandUnchanged();
            token.ThrowIfCancellationRequested();
            target = Acquire(copy.To, copy.Name, true);
            target.PrepareLinuxWrite(bytes);
            await target._stream!.WriteAsync(bytes, token).ConfigureAwait(false);
            await target._stream.FlushAsync(token).ConfigureAwait(false);
            target._stream.Flush(flushToDisk: true);
            target.SealLinuxWrite(bytes.Length, token);
            target.DemandUnchanged(size);
            source.DemandUnchanged(size);
            parent.DemandUnchanged();
            return target;
        }
        catch (Exception error)
        {
            await ThrowAfterCloseAsync(target, null, error).ConfigureAwait(false);
            throw;
        }
        finally { if (bytes is not null) CryptographicOperations.ZeroMemory(bytes); }
    }
}
