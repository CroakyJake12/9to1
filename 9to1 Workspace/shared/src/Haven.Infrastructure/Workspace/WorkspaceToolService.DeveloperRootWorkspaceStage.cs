using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    // Physical primitive only. Internal so a caller cannot submit paths or bytes as
    // an authority. The eventual original owner must bind the configured Dev store,
    // canonical document and separately claimed Home step before calling it.
    internal static async Task<OriginalRootWorkspaceNativeStage> StageOriginalRootWorkspaceLinuxAsync(
        string configuredAncestor, string configuredDirectory, Guid workspaceId, ReadOnlyMemory<byte> document,
        Func<CancellationToken, Task> demandExactOwner, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(demandExactOwner);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Original hidden workspace staging requires Linux.");
        if (workspaceId == Guid.Empty || document.Length is < 1 or > 1024 * 1024)
            throw new InvalidDataException("Exact bounded workspace metadata is required.");
        var bytes = document.ToArray();
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredDirectory));
        var ancestor = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredAncestor));
        if (directory == ancestor || !IsWithinRoot(ancestor, directory, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The configured workspace store is not strictly within its original ancestor.");
        RequireWorkspaceMetadataExports();

        await demandExactOwner(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var root = new OriginalLinuxPathLease(ancestor);
        using var parent = root.OpenDirectory(directory, flushable: true);
        var parentIdentity = ReadLinuxIdentity(parent);
        var id = workspaceId.ToString("N");
        var leaf = "." + id + ".root-pending";
        var path = Path.Combine(directory, leaf);

        void DemandParent()
        {
            token.ThrowIfCancellationRequested();
            root.DemandCurrent();
            DemandLinuxDescriptorPath(parent, directory);
            using var current = root.OpenDirectory(directory);
            if (!ReadLinuxIdentity(current).SameFile(parentIdentity))
                throw new IOException("The configured workspace metadata parent changed.");
        }

        DemandParent();
        // Use the same lock leaf as strict and ordinary Dev writers; current-name checks detect observed replacement.
        // A lock sidecar is never removed here, including on uncertain outcomes.
        using var mutex = OpenLinuxAt(parent, id + ".lock", 2UL | 0x40UL | LinuxCloseOnExec | LinuxNonBlocking, 0x180);
        var mutexIdentity = ReadLinuxIdentity(mutex);
        if (!mutexIdentity.IsRegular || mutexIdentity.Links != 1 ||
            LinuxMetadataFlock(LinuxDescriptor(mutex), 2 | 4) != 0)
            throw new IOException("The exact participating Dev workspace lock is unavailable.");

        void DemandLockedParent()
        {
            DemandParent();
            using var currentLock = OpenLinuxAt(parent, id + ".lock", LinuxPath | LinuxCloseOnExec);
            var current = ReadLinuxIdentity(currentLock);
            if (!current.IsRegular || current.Links != 1 || !current.SameFile(mutexIdentity))
                throw new IOException("The exact Dev workspace lock changed.");
        }
        void DemandAbsent(string candidate)
        {
            try
            {
                using var occupied = OpenLinuxAt(parent, candidate, LinuxPath | LinuxCloseOnExec);
            }
            catch (FileNotFoundException) { return; }
            throw new IOException("An active or staged workspace already exists; no replay or overwrite is allowed.");
        }

        DemandLockedParent();
        DemandAbsent(id + ".json");
        DemandAbsent(leaf);
        using var stage = OpenLinuxAt(parent, ".", LinuxAnonymousWrite, 0x180);
        var initial = ReadLinuxIdentity(stage);
        if (!initial.IsRegular || initial.Links != 0)
            throw new IOException("No actual anonymous workspace staging inode exists.");
        using (var borrowed = new SafeFileHandle(stage.DangerousGetHandle(), ownsHandle: false))
        using (var output = new FileStream(borrowed, FileAccess.Write, 16 * 1024, isAsync: false))
        {
            await output.WriteAsync(bytes.AsMemory(), token).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }
        await demandExactOwner(token).ConfigureAwait(false);
        DemandLockedParent();
        DemandAbsent(id + ".json");
        DemandAbsent(leaf);
        var staged = ReadLinuxIdentity(stage);
        if (!staged.IsRegular || staged.Links != 0 || !staged.SameFile(initial) || staged.Size != (ulong)bytes.Length)
            throw new IOException("The anonymous exact workspace stage changed.");
        if (LinuxLinkAt(LinuxDescriptor(stage), "", LinuxDescriptor(parent), leaf, 0x1000) != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The exact hidden workspace was not linked or the outcome is unknown.");
        if (LinuxFsync(LinuxDescriptor(parent)) != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Hidden workspace was linked but parent sync failed; preserve it.");

        using var inputHandle = OpenLinuxAt(parent, leaf, LinuxCloseOnExec | LinuxNonBlocking);
        var committed = ReadLinuxIdentity(inputHandle);
        CheckCommitted(committed);
        using var input = new FileStream(inputHandle, FileAccess.Read, 16 * 1024, isAsync: false);
        var readback = new byte[bytes.Length];
        await input.ReadExactlyAsync(readback.AsMemory(), token).ConfigureAwait(false);
        await demandExactOwner(token).ConfigureAwait(false);
        DemandLockedParent();
        DemandAbsent(id + ".json");
        using var named = OpenLinuxAt(parent, leaf, LinuxPath | LinuxCloseOnExec);
        CheckCommitted(ReadLinuxIdentity(named));
        CheckCommitted(ReadLinuxIdentity(inputHandle));
        DemandLinuxDescriptorPath(named, path);
        if (!bytes.AsSpan().SequenceEqual(readback))
            throw new IOException("Complete exact workspace readback differs; preserve the staged record.");
        return new(workspaceId, Convert.ToHexString(SHA256.HashData(readback)).ToLowerInvariant(), VerifyFreshAsync);

        async Task VerifyFreshAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var reopenedRoot = new OriginalLinuxPathLease(ancestor);
            using var reopenedParent = reopenedRoot.OpenDirectory(directory);
            if (!ReadLinuxIdentity(reopenedParent).SameFile(parentIdentity))
                throw new IOException("The actual hidden workspace parent was replaced before readback.");
            using var reopenedHandle = OpenLinuxAt(reopenedParent, leaf, LinuxCloseOnExec | LinuxNonBlocking);
            CheckCommitted(ReadLinuxIdentity(reopenedHandle));
            using var reopened = new FileStream(reopenedHandle, FileAccess.Read, 16 * 1024, isAsync: false);
            var observed = new byte[bytes.Length];
            await reopened.ReadExactlyAsync(observed.AsMemory(), ct).ConfigureAwait(false);
            using var currentName = OpenLinuxAt(reopenedParent, leaf, LinuxPath | LinuxCloseOnExec);
            reopenedRoot.DemandCurrent();
            DemandLinuxDescriptorPath(reopenedParent, directory);
            DemandLinuxDescriptorPath(currentName, path);
            CheckCommitted(ReadLinuxIdentity(currentName));
            CheckCommitted(ReadLinuxIdentity(reopenedHandle));
            if (!observed.AsSpan().SequenceEqual(bytes))
                throw new IOException("The exact current hidden workspace bytes changed.");
        }

        void CheckCommitted(LinuxIdentity value)
        {
            if (!value.IsRegular || value.Links != 1 || value.Size != (ulong)bytes.Length ||
                !value.SameFile(staged) || !value.SameReadVersion(committed))
                throw new IOException("The exact hidden workspace inode changed; preserve the staged record.");
        }
    }

    internal sealed record OriginalRootWorkspaceNativeStage(Guid WorkspaceId, string DocumentSha256, Func<CancellationToken, Task> VerifyFreshAsync);
}
