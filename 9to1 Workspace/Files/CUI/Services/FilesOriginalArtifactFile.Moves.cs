using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HavenOS.Files;

public sealed partial class FilesOriginalArtifactFile
{
    // An observation is never a permission. Only the native Files owner can bind
    // a plan to its actor, reviewed operation, parent revisions and commit fence.
    internal sealed record MoveIdentity(string Key, long Size, long WriteTime, long ChangeTime);
    internal sealed record DeviceMove(string From, string OldName, string To, string Name, bool Folder,
        string OriginalParent, string DestinationParent, MoveIdentity Original,
        string OldReference, string NewReference);

    internal static async Task<DeviceMove> ObserveDeviceMoveAsync(string from, string oldName, string to,
        string name, bool folder, string oldReference, string newReference, CancellationToken token)
    {
        DemandLeaf(oldName);
        DemandLeaf(name);
        await using var source = await RetainParent(from, token).ConfigureAwait(false);
        await using var destination = await RetainParent(to, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var item = OpenMoveEntry(source, oldName, folder, false);
        var identity = MoveStamp(item, folder);
        var parent = MoveStamp(source.RetainedHandle, true);
        var target = MoveStamp(destination.RetainedHandle, true);
        return new(source.DirectoryPath, oldName, destination.DirectoryPath, name, folder,
            parent.Key, target.Key, identity, oldReference, newReference);
    }

    private static void DemandLeaf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Path.IsPathRooted(name) ||
            name.IndexOfAny(['/', '\\', '\0']) >= 0 ||
            OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' ') || name.Contains(':')))
            throw new InvalidDataException("Choose one file or folder name.");
    }

    private static Task<FilesOriginalArtifactDirectory> RetainParent(string path, CancellationToken token)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.GetDirectoryName(full) ?? throw new UnauthorizedAccessException("A Files workspace folder is required.");
        return OpenDirectoryAsync(parent, Path.GetFileName(full), token);
    }

    private static SafeFileHandle OpenMoveEntry(FilesOriginalArtifactDirectory parent, string name, bool folder, bool move)
    {
        var path = Path.Combine(parent.DirectoryPath, name);
        var handle = OperatingSystem.IsLinux()
            ? LinuxOpenRelative(parent.RetainedHandle, name, LinuxPath | LinuxCloseOnExec)
            : Open(path, 0x80U | (move ? 0x10000U : 0U), 1U, 3U, 0x02000000U | 0x00200000U);
        try
        {
            if (OperatingSystem.IsLinux()) LinuxDemandPath(handle, path);
            else DemandPath(handle, path, folder);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static MoveIdentity MoveStamp(SafeFileHandle handle, bool folder)
    {
        if (OperatingSystem.IsLinux())
        {
            var stat = LinuxObserve(handle);
            if (folder && !stat.IsDirectory) throw new InvalidDataException("The selected folder changed.");
            if (!folder) DemandLinuxRegular(stat);
            return new($"{stat.DeviceMajor:x}-{stat.DeviceMinor:x}-{stat.Inode:x}", checked((long)stat.Size),
                unchecked(stat.ModifiedSeconds * 1_000_000_000L + stat.ModifiedNanos),
                unchecked(stat.ChangedSeconds * 1_000_000_000L + stat.ChangedNanos));
        }
        if (!GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The file identity is unavailable.");
        if (!folder && info.NumberOfLinks != 1) throw new UnauthorizedAccessException("Choose a file with one direct location.");
        return new($"{info.VolumeSerialNumber:x}-{info.FileIndexHigh:x}-{info.FileIndexLow:x}",
            ((long)info.FileSizeHigh << 32) | info.FileSizeLow,
            ((long)info.Write.dwHighDateTime << 32) | (uint)info.Write.dwLowDateTime,
            ((long)info.Creation.dwHighDateTime << 32) | (uint)info.Creation.dwLowDateTime);
    }

    // Keep both parents and the actual source handle until the Files journal is
    // published. Linux provides no namespace lock. Check before and after, never
    // retry a possibly completed rename, and never remove a path on cleanup.
    internal sealed class MoveLease(DeviceMove move, FilesOriginalArtifactDirectory source,
        FilesOriginalArtifactDirectory destination, SafeFileHandle item) : IAsyncDisposable
    {
        internal bool Moved { get; private set; }
        internal static async Task<MoveLease> AcquireAsync(DeviceMove move, CancellationToken token)
        {
            DemandLeaf(move.OldName);
            DemandLeaf(move.Name);
            var from = await RetainParent(move.From, token).ConfigureAwait(false);
            try
            {
                var to = await RetainParent(move.To, token).ConfigureAwait(false);
                try { return new(move, from, to, OpenMoveEntry(from, move.OldName, move.Folder, true)); }
                catch { await to.DisposeAsync().ConfigureAwait(false); throw; }
            }
            catch { await from.DisposeAsync().ConfigureAwait(false); throw; }
        }

        internal void DemandCurrent()
        {
            if (MoveStamp(source.RetainedHandle, true).Key != move.OriginalParent ||
                MoveStamp(destination.RetainedHandle, true).Key != move.DestinationParent)
                throw new IOException("The folder location changed during review.");
            var current = Moved ? destination : source;
            var name = Moved ? move.Name : move.OldName;
            var path = Path.Combine(current.DirectoryPath, name);
            var stamp = MoveStamp(item, move.Folder);
            if (Moved ? stamp.Key != move.Original.Key || !move.Folder &&
                (stamp.Size != move.Original.Size || stamp.WriteTime != move.Original.WriteTime) : stamp != move.Original)
                throw new IOException("The selected item changed during review.");
            if (OperatingSystem.IsLinux())
            {
                LinuxDemandPath(item, path);
                using var named = LinuxOpenRelative(current.RetainedHandle, name, LinuxPath | LinuxCloseOnExec);
                if (MoveStamp(named, move.Folder) != stamp)
                    throw new IOException("The selected item was replaced during review.");
            }
            else DemandPath(item, path, move.Folder);
        }

        internal ValueTask PublishAsync(CancellationToken token)
        {
            if (Moved) throw new InvalidOperationException("This move has already completed.");
            token.ThrowIfCancellationRequested();
            DemandCurrent();
            if (OperatingSystem.IsLinux())
            {
                // RENAME_NOREPLACE. An unsupported filesystem must refuse.
                if (RenameAt2(LinuxFd(source.RetainedHandle), move.OldName,
                    LinuxFd(destination.RetainedHandle), move.Name, 1) != 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == 17) throw new FilesDirectoryCollisionException();
                    throw new Win32Exception(error, "The file or folder could not be moved.");
                }
                Moved = true;
                if (LinuxFsync(LinuxFd(destination.RetainedHandle)) != 0 || LinuxFsync(LinuxFd(source.RetainedHandle)) != 0)
                    throw new IOException("The item moved, but the folder could not be flushed. Refresh to check its location.");
            }
            else
            {
                // FILE_RENAME_INFO with ReplaceIfExists = FALSE and a full destination.
                var name = Encoding.Unicode.GetBytes(Path.Combine(move.To, move.Name));
                var length = IntPtr.Size * 2;
                var payload = new byte[length + sizeof(uint) + name.Length];
                BitConverter.GetBytes((uint)name.Length).CopyTo(payload, length);
                name.CopyTo(payload, length + sizeof(uint));
                if (!SetFileInformationByHandle(item, 3, payload, (uint)payload.Length))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error is 80 or 183) throw new FilesDirectoryCollisionException();
                    throw new Win32Exception(error, "The file or folder could not be moved.");
                }
                Moved = true;
            }
            DemandCurrent();
            return ValueTask.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            try { item.Dispose(); } catch (Exception error) { Add(failures, error); }
            try { await destination.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { Add(failures, error); }
            try { await source.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { Add(failures, error); }
            Throw(failures);
        }
    }

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAt2(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldName,
        int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle item, int kind, byte[] payload, uint length);
}
