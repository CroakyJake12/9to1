using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HavenOS.Apps.Stacks;

public sealed partial class JsonFileStackProjectStore
{
    private readonly record struct BorrowedFenceIdentity(ulong Inode, uint DeviceMajor, uint DeviceMinor,
        ulong Mount, long ChangedSeconds, uint ChangedNanoseconds, uint UserId, ushort Mode);

    // Linux x64 statx and statfs UAPI; no fallback that would proceed without native identity.
    // S_IFREG + one link + empty bytes are the writer's current owned-fence format.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct BorrowedLinuxStat
    {
        [FieldOffset(0x00)] internal uint Mask;
        [FieldOffset(0x10)] internal uint Links;
        [FieldOffset(0x14)] internal uint UserId;
        [FieldOffset(0x1c)] internal ushort Mode;
        [FieldOffset(0x20)] internal ulong Inode;
        [FieldOffset(0x28)] internal ulong Size;
        [FieldOffset(0x60)] internal long ChangedSeconds;
        [FieldOffset(0x68)] internal uint ChangedNanoseconds;
        [FieldOffset(0x88)] internal uint DeviceMajor;
        [FieldOffset(0x8c)] internal uint DeviceMinor;
        [FieldOffset(0x90)] internal ulong Mount;
    }

    [StructLayout(LayoutKind.Explicit, Size = 120)]
    private struct BorrowedLinuxFileSystem
    {
        [FieldOffset(0)] internal long Type;
    }

    private sealed class BorrowedFenceHandle : SafeHandleMinusOneIsInvalid
    {
        internal BorrowedFenceHandle(int fd) : base(ownsHandle: true) => SetHandle(new IntPtr(fd));
        protected override bool ReleaseHandle() => CloseBorrowedFence(handle.ToInt32()) == 0;
    }

    private const int BorrowedCurrentDirectory = -100, BorrowedNoFollow = 0x100,
        BorrowedEmptyPath = 0x1000, BorrowedOpenFlags = 0x80000 | 0x20000 | 0x800,
        BorrowedExclusiveNonblocking = 2 | 4; // O_RDONLY (zero) | CLOEXEC | NOFOLLOW | NONBLOCK; LOCK_EX | LOCK_NB
    private const uint BorrowedStatMask = 0x11cf; // type, mode, nlink, uid, ctime, ino, size, mnt_id

    private async Task<T> WithinBorrowedFenceAsync<T>(BorrowedFenceIdentity? expected,
        Func<BorrowedFenceIdentity, Task<T>> observe, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            RuntimeFileLockingDisabled())
            throw BorrowedCapability("Existing writer exclusion is not verified on this runtime.");
        await _originalSourceGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_originalPhysicalRetirementUncertain)
                throw OriginalRecovery("An original writer fence did not retire. Retain this store and its source for recovery.");
            ValidateManagedLayout();
            var path = Path.Combine(ProjectDirectory, OriginalFenceRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var named = ReadBorrowedIdentity(BorrowedCurrentDirectory, path, BorrowedNoFollow);
            if (expected is { } previouslyObserved && previouslyObserved != named)
                throw OriginalConflict("The original writer fence changed since this observation.");
            var fd = OpenExistingBorrowedFence(path, BorrowedOpenFlags);
            if (fd < 0) throw OriginalConflict("The existing original writer fence could not be opened read-only.");
            using var handle = new BorrowedFenceHandle(fd);
            // Accept only the local ext-family lock/identity lane validated for this candidate.
            // Never trust a network filesystem's flock emulation or continue on an unsupported call.
            if (ReadBorrowedFileSystem(handle, out var fileSystem) != 0 || fileSystem.Type != 0xef53)
                throw BorrowedCapability("This filesystem cannot establish verified existing writer exclusion.");
            if (LockBorrowedFence(handle, BorrowedExclusiveNonblocking) != 0)
                throw OriginalConflict("The existing original writer fence could not be reserved without waiting.");
            void DemandSameFence()
            {
                if (named != ReadBorrowedIdentity(fd, string.Empty, BorrowedEmptyPath) ||
                    named != ReadBorrowedIdentity(BorrowedCurrentDirectory, path, BorrowedNoFollow))
                    throw OriginalConflict("The original writer fence changed during this observation.");
            }
            DemandSameFence();
            token.ThrowIfCancellationRequested();
            var result = await observe(named).ConfigureAwait(false);
            DemandSameFence();
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (EntryPointNotFoundException)
        {
            throw BorrowedCapability("This runtime cannot observe the original writer fence's exact native identity.");
        }
        finally { _originalSourceGate.Release(); }
    }

    private static bool RuntimeFileLockingDisabled()
    {
        if (AppContext.TryGetSwitch("System.IO.DisableFileLocking", out var disabled) && disabled) return true;
        var environment = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
        return environment == "1" || (bool.TryParse(environment, out var value) && value);
    }

    private static BorrowedFenceIdentity ReadBorrowedIdentity(int directory, string path, int flags)
    {
        if (StatBorrowedFence(directory, path, flags, BorrowedStatMask, out var stat) != 0 ||
            (stat.Mask & BorrowedStatMask) != BorrowedStatMask ||
            (stat.Mode & 0xf000) != 0x8000 || stat.Size != 0 || stat.Links != 1 || stat.Inode == 0)
            throw OriginalConflict("The original writer fence is missing or no longer an exact regular empty file.");
        return new(stat.Inode, stat.DeviceMajor, stat.DeviceMinor, stat.Mount, stat.ChangedSeconds,
            stat.ChangedNanoseconds, stat.UserId, stat.Mode);
    }

    private static StackFailureException BorrowedCapability(string message) =>
        new(StackFailureCode.CapabilityUnavailable, message, OriginalFenceRelativePath, recoverable: true);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenExistingBorrowedFence([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatBorrowedFence(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out BorrowedLinuxStat stat);
    [DllImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static extern int ReadBorrowedFileSystem(BorrowedFenceHandle fd, out BorrowedLinuxFileSystem stat);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int CloseBorrowedFence(int fd);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int LockBorrowedFence(BorrowedFenceHandle fd, int operation);
}
