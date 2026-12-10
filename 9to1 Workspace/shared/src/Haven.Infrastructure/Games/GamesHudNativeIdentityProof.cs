using System.Buffers.Binary;
using System.Security.Cryptography;
using Haven.Infrastructure.Native.Linux;

namespace Haven.Infrastructure.Games;

internal static class GamesHudNativeIdentityProof
{
    internal static string Fingerprint(LinuxOriginalDownloadIdentity observed)
        => Fingerprint(observed.Inode, observed.DeviceMajor, observed.DeviceMinor, observed.MountId, observed.Mode,
            observed.Links, observed.Size, observed.ModifiedSeconds, observed.ModifiedNanos,
            observed.ChangedSeconds, observed.ChangedNanos);

    internal static string Fingerprint(ulong inode, uint devMajor, uint devMinor, ulong mount, ushort mode, uint links,
        ulong size, long modifiedSec, uint modifiedNs, long changedSec, uint changedNs)
    {
        Span<byte> fields = stackalloc byte[62];
        BinaryPrimitives.WriteUInt64LittleEndian(fields, inode);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[8..], devMajor);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[12..], devMinor);
        BinaryPrimitives.WriteUInt64LittleEndian(fields[16..], mount);
        BinaryPrimitives.WriteUInt16LittleEndian(fields[24..], mode);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[26..], links);
        BinaryPrimitives.WriteUInt64LittleEndian(fields[30..], size);
        BinaryPrimitives.WriteInt64LittleEndian(fields[38..], modifiedSec);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[46..], modifiedNs);
        BinaryPrimitives.WriteInt64LittleEndian(fields[50..], changedSec);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[58..], changedNs);
        return Convert.ToHexStringLower(SHA256.HashData(fields));
    }
}
