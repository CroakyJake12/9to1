using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NineToOne.PersonalAccount;

internal sealed record CloudItem(Guid Id, string Name, long Bytes, DateTimeOffset SavedAt);

// Store the protected catalogue on the private system disk. The removable
// drive only gets opaque, independently authenticated objects and one marker.
// Every open is pinned to the directory descriptor of the validated mount.
internal sealed class PrivateVault
{
    internal const int Limit = 64 * 1024 * 1024;
    private const int Chunk = 256 * 1024;
    private readonly AccountStore _store;
    private readonly string _index;
    private string Meta(Guid id) => Path.Combine(_index, id.ToString("N") + ".sealed");

    internal PrivateVault(AccountStore store)
    {
        _store = store;
        _index = Path.Combine(store.Root, "index");
        Directory.CreateDirectory(_index, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private sealed class DirectoryLease : IDisposable
    {
        private readonly SafeFileHandle _descriptor;
        internal readonly string Path;
        internal readonly string MountId;

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string directory, int flags);

        internal DirectoryLease(string directory)
        {
            const int pathOnly = 0x200000, closeOnExec = 0x80000;
            var fd = Open(directory, pathOnly | closeOnExec);
            if (fd < 0) throw new IOException("Cloud volume is unavailable.");
            _descriptor = new SafeFileHandle((IntPtr)fd, true);
            try
            {
                Path = "/proc/self/fd/" + fd;
                if (!Directory.Exists(Path) || new FileInfo(Path).LinkTarget != directory)
                    throw new IOException("Cloud directory was changed.");
                MountId = File.ReadLines("/proc/self/fdinfo/" + fd)
                    .First(line => line.StartsWith("mnt_id:", StringComparison.Ordinal))[7..].Trim();
            }
            catch { _descriptor.Dispose(); throw; }
        }

        public void Dispose() => _descriptor.Dispose();
    }

    private static DirectoryLease OpenVolume(Volume spec, bool local)
    {
        var mount = new DirectoryLease(spec.Mount);
        if (local) return mount;
        try
        {
            if (spec.DeviceId.Length is < 4 or > 64 || spec.DeviceId.Any(c => !char.IsAsciiHexDigit(c) && c != '-'))
                throw new IOException("Cloud drive identity unavailable.");
            var device = File.ResolveLinkTarget("/dev/disk/by-uuid/" + spec.DeviceId, true)?.FullName;
            var line = File.ReadLines("/proc/self/mountinfo").FirstOrDefault(s =>
                s.StartsWith(mount.MountId + " ", StringComparison.Ordinal))?.Split(' ');
            var separator = line == null ? -1 : Array.IndexOf(line, "-");
            if (device == null || line == null || separator < 6 || line.Length < separator + 3 ||
                line[3] != "/" || line[4] != spec.Mount || line[separator + 2] != device ||
                !line[5].Split(',').Contains("rw")) throw new IOException("Expected cloud drive is unavailable.");
            return mount;
        }
        catch { mount.Dispose(); throw; }
    }

    internal static Volume Prepare(AccountStore store, string directory, string device, bool local)
    {
        var volume = new Volume(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), device,
            "9to1-Cloud-" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        using var mount = OpenVolume(volume, local);
        var folder = Path.Combine(mount.Path, volume.Folder);
        if (Directory.Exists(folder)) throw new IOException("Cloud folder already exists.");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var child = new DirectoryLease(Path.Combine(volume.Mount, volume.Folder));
        if (child.MountId != mount.MountId) throw new IOException("Cloud drive changed.");
        using var marker = new FileStream(Path.Combine(child.Path, ".volume"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        marker.Write(store.Purpose("volume").Protect(Encoding.ASCII.GetBytes(volume.Marker)));
        marker.Flush(true);
        return volume;
    }

    private DirectoryLease OpenVault()
    {
        var spec = _store.Data.Storage;
        using var mount = OpenVolume(spec, _store.Data.LocalOnly);
        var child = new DirectoryLease(Path.Combine(spec.Mount, spec.Folder));
        try
        {
            if (child.MountId != mount.MountId) throw new IOException("Unexpected cloud volume.");
            var marker = new FileInfo(Path.Combine(child.Path, ".volume"));
            if (marker.LinkTarget != null || marker.Length is <= 0 or > 4096 ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(spec.Marker),
                    _store.Purpose("volume").Unprotect(File.ReadAllBytes(marker.FullName))))
                throw new IOException("Cloud volume could not be verified.");
            return child;
        }
        catch { child.Dispose(); throw; }
    }

    internal IReadOnlyList<CloudItem> List()
    {
        using var vault = OpenVault();
        var result = new List<CloudItem>();
        foreach (var file in Directory.EnumerateFiles(_index, "*.sealed"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id))
                throw new InvalidDataException("Unexpected index file.");
            result.Add(ReadItem(id));
        }
        return result.OrderByDescending(x => x.SavedAt).ToArray();
    }

    private CloudItem ReadItem(Guid id)
    {
        if (!File.Exists(Meta(id))) throw new Rejection(404);
        var item = _store.Read<CloudItem>(Meta(id), "meta/" + id.ToString("N"));
        if (item.Id != id || item.Bytes is < 0 or > Limit) throw new InvalidDataException("Invalid cloud file.");
        return item;
    }

    private string Purpose(CloudItem item, int index) =>
        $"object/{_store.User.Profile.AccountID:N}/{item.Id:N}/{item.Bytes}/{index}";

    internal async Task<CloudItem> UploadAsync(Stream input, string name, long length, Action confirmSession, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 180 || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(c => char.IsControl(c) ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new Rejection(400);
        if (length is < 0 or > Limit) throw new Rejection(413);
        using var vault = OpenVault();
        if (new DriveInfo(_store.Data.Storage.Mount).AvailableFreeSpace < length + 2L * 1024 * 1024 * 1024)
            throw new Rejection(507);
        var item = new CloudItem(Guid.NewGuid(), name, length, DateTimeOffset.UtcNow);
        var blob = Path.Combine(vault.Path, item.Id.ToString("N") + ".blob");
        var created = false;
        try
        {
            await using (var output = new FileStream(blob, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                long remaining = length;
                var size = new byte[4];
                var index = 0;
                do
                {
                    var bytes = new byte[(int)Math.Min(Chunk, remaining)];
                    await input.ReadExactlyAsync(bytes, token);
                    var encrypted = _store.Purpose(Purpose(item, index++)).Protect(bytes);
                    CryptographicOperations.ZeroMemory(bytes);
                    BinaryPrimitives.WriteInt32LittleEndian(size, encrypted.Length);
                    await output.WriteAsync(size, token);
                    await output.WriteAsync(encrypted, token);
                    remaining -= bytes.Length;
                } while (remaining > 0);
                if (await input.ReadAsync(size.AsMemory(0, 1), token) != 0) throw new Rejection(400);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            confirmSession();
            _store.Write(Meta(item.Id), "meta/" + item.Id.ToString("N"), item, false);
            return item;
        }
        catch
        {
            if (created && !File.Exists(Meta(item.Id))) File.Delete(blob);
            throw;
        }
    }

    internal async Task DownloadAsync(HttpResponse response, Guid id, CancellationToken token)
    {
        var item = ReadItem(id);
        using var vault = OpenVault();
        var blob = new FileInfo(Path.Combine(vault.Path, id.ToString("N") + ".blob"));
        if (blob.LinkTarget != null || blob.Length is < 4 or > Limit + 1024 * 1024) throw new IOException();
        await using var input = new FileStream(blob.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        response.ContentType = "application/octet-stream";
        response.Headers.ContentDisposition = "attachment";
        response.ContentLength = item.Bytes;
        var size = new byte[4];
        var index = 0;
        long remaining = item.Bytes;
        do
        {
            await input.ReadExactlyAsync(size, token);
            var count = BinaryPrimitives.ReadInt32LittleEndian(size);
            if (count is < 1 or > Chunk + 4096) throw new InvalidDataException();
            var payload = new byte[count];
            await input.ReadExactlyAsync(payload, token);
            var bytes = _store.Purpose(Purpose(item, index++)).Unprotect(payload);
            try
            {
                if (bytes.Length != Math.Min(Chunk, remaining)) throw new InvalidDataException();
                remaining -= bytes.Length;
                if (remaining == 0 && input.Position != input.Length) throw new InvalidDataException();
                await response.Body.WriteAsync(bytes, token);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        } while (remaining > 0);
    }
}
