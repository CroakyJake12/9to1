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
        // The configured app-data folder may not yet exist for the very first
        // larger project. Create only these bounded app-owned components under
        // the already-approved stage entry; never create inside the source root.
        var components = Path.GetRelativePath(ancestor, directory).Split(Path.DirectorySeparatorChar);
        if (components.Length is < 1 or > 4 || components.Any(component =>
            string.IsNullOrWhiteSpace(component) || component.Length > 255 || component is "." or ".." ||
            component.Contains('\\') || component.Contains('\0')))
            throw new UnauthorizedAccessException("The configured Dev metadata path is outside its bounded native store.");
        var progress = ancestor;
        foreach (var component in components)
        {
            token.ThrowIfCancellationRequested();
            using var currentParent = root.OpenDirectory(progress, flushable: true);
            var expected = Path.Combine(progress, component);
            try { using var existing = root.OpenDirectory(expected); }
            catch (FileNotFoundException)
            {
                await demandExactOwner(token).ConfigureAwait(false);
                root.DemandCurrent();
                DemandLinuxDescriptorPath(currentParent, progress);
                using var current = root.OpenDirectory(progress);
                if (!ReadLinuxIdentity(current).SameFile(ReadLinuxIdentity(currentParent)))
                    throw new IOException("The exact Dev metadata parent changed before creation.");
                if (LinuxMetadataMkdirAt(LinuxDescriptor(currentParent), component, 0x1c0) != 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "The approved Dev metadata directory could not be created.");
                if (LinuxFsync(LinuxDescriptor(currentParent)) != 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "The approved Dev metadata directory cannot be confirmed.");
                using var createdDirectory = root.OpenDirectory(expected);
            }
            progress = expected;
        }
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
        return new(workspaceId, Convert.ToHexString(SHA256.HashData(readback)).ToLowerInvariant(), VerifyFreshAsync, HoldFreshAsync);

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

        async Task<OriginalRootWorkspaceActivationHold> HoldFreshAsync(CancellationToken ct)
        {
            OriginalLinuxPathLease? pinnedRoot = null;
            SafeFileHandle? pinnedParent = null, pinnedLock = null, pinnedFile = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                pinnedRoot = new OriginalLinuxPathLease(ancestor);
                pinnedParent = pinnedRoot.OpenDirectory(directory, flushable: true);
                if (!ReadLinuxIdentity(pinnedParent).SameFile(parentIdentity))
                    throw new IOException("The original Build metadata directory changed.");
                pinnedLock = OpenLinuxAt(pinnedParent, id + ".lock", 2UL | LinuxCloseOnExec | LinuxNonBlocking);
                if (!ReadLinuxIdentity(pinnedLock).SameFile(mutexIdentity) || LinuxMetadataFlock(LinuxDescriptor(pinnedLock), 2 | 4) != 0)
                    throw new IOException("The same original Dev workspace lock is not available.");
                pinnedFile = OpenLinuxAt(pinnedParent, leaf, LinuxCloseOnExec | LinuxNonBlocking);
                CheckCommitted(ReadLinuxIdentity(pinnedFile));
                using (var borrow = new SafeFileHandle(pinnedFile.DangerousGetHandle(), ownsHandle: false))
                using (var stream = new FileStream(borrow, FileAccess.Read, 16 * 1024, isAsync: false))
                {
                    var actual = new byte[bytes.Length];
                    await stream.ReadExactlyAsync(actual.AsMemory(), ct).ConfigureAwait(false);
                    if (stream.Length != bytes.Length || !actual.AsSpan().SequenceEqual(bytes))
                        throw new IOException("The original hidden Build metadata changed before publication.");
                }
                var retainedRoot = pinnedRoot;
                var retainedParent = pinnedParent;
                var retainedLock = pinnedLock;
                var retainedFile = pinnedFile;
                var result = new OriginalRootWorkspaceActivationHold(bytes.AsMemory(), Current, Close);
                if (!result.HoldsCurrent())
                    throw new IOException("The original hidden Build metadata and saved path are no longer exact.");
                pinnedRoot = null; pinnedParent = null; pinnedLock = null; pinnedFile = null;
                return result;

                bool Current()
                {
                    retainedRoot.DemandCurrent();
                    DemandLinuxDescriptorPath(retainedParent, directory);
                    using var currentParent = retainedRoot.OpenDirectory(directory);
                    if (!ReadLinuxIdentity(currentParent).SameFile(parentIdentity)) return false;
                    using var currentLock = OpenLinuxAt(retainedParent, id + ".lock", LinuxPath | LinuxCloseOnExec);
                    if (!ReadLinuxIdentity(currentLock).SameFile(mutexIdentity)) return false;
                    using var currentFile = OpenLinuxAt(retainedParent, leaf, LinuxPath | LinuxCloseOnExec);
                    DemandLinuxDescriptorPath(currentFile, path);
                    CheckCommitted(ReadLinuxIdentity(currentFile));
                    CheckCommitted(ReadLinuxIdentity(retainedFile));
                    try
                    {
                        using var active = OpenLinuxAt(retainedParent, id + ".json", LinuxPath | LinuxCloseOnExec);
                        return false;
                    }
                    catch (FileNotFoundException) { return true; }
                }

                void Close()
                {
                    retainedFile.Dispose();
                    retainedLock.Dispose();
                    retainedParent.Dispose();
                    retainedRoot.Dispose();
                }
            }
            finally
            {
                pinnedFile?.Dispose(); pinnedLock?.Dispose(); pinnedParent?.Dispose(); pinnedRoot?.Dispose();
            }
        }

        void CheckCommitted(LinuxIdentity value)
        {
            if (!value.IsRegular || value.Links != 1 || value.Size != (ulong)bytes.Length ||
                !value.SameFile(staged) || !value.SameReadVersion(committed))
                throw new IOException("The exact hidden workspace inode changed; preserve the staged record.");
        }
    }

    internal sealed record OriginalRootWorkspaceNativeStage(Guid WorkspaceId, string DocumentSha256,
        Func<CancellationToken, Task> VerifyFreshAsync, Func<CancellationToken, Task<OriginalRootWorkspaceActivationHold>> HoldFreshAsync);

    internal sealed class OriginalRootWorkspaceActivationHold(ReadOnlyMemory<byte> document, Func<bool> current, Action close) : IAsyncDisposable
    {
        private int _closed;
        internal ReadOnlyMemory<byte> ExactDocument => Volatile.Read(ref _closed) == 0 ? document :
            throw new ObjectDisposedException(nameof(OriginalRootWorkspaceActivationHold));

        internal bool HoldsCurrent()
        {
            if (Volatile.Read(ref _closed) != 0) return false;
            try { return current(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ObjectDisposedException)
            { return false; }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) close();
            return ValueTask.CompletedTask;
        }
    }
}
