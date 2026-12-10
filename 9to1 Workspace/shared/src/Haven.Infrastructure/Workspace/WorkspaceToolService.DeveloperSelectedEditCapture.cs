using System.Collections.Immutable;
using System.Security.Cryptography;
using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IDeveloperProjectSelectedEditCaptureSource
    {
        public bool IsIssuedOriginalSelectedEditFile(IDeveloperProjectOriginalExistingSourceCapture capture,
            IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection selection) =>
            capture is Capture { SelectedEditOnly: true } original && IsIssuedNativeCapture(original, physical, selection);

        public Task<IDeveloperProjectOriginalExistingSourceCapture> CaptureOriginalSelectedEditFileAsync(
            IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalReadAdmission read, string relativePath, CancellationToken token)
        {
            DemandSafeProjectRelativePath(relativePath);
            if (relativePath.Split('/').Any(part => !SafeLeaf(part)))
                throw new ArgumentException("Select one safe project source file.", nameof(relativePath));
            var root = Require(physical);
            if (root.WindowsRoot is not null) throw new NotSupportedException("Selected-file saving requires the Linux native owner.");
            return Start<IDeveloperProjectOriginalExistingSourceCapture>(root, async () =>
            {
                await CheckRootReadAsync(root, selection, read, token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (root.CaptureAttempted) throw new UnauthorizedAccessException("This original selection already observed a source.");
                    root.CaptureAttempted = true;
                }
                SafeFileHandle? held = null;
                FileStream? stream = null;
                try
                {
                    var full = Path.Combine(root.OriginalProjectRoot, relativePath);
                    var identity = Invoke(() => read.RunOriginalRead(() =>
                    {
                        DemandCurrent(root);
                        using var metadata = OpenLinuxAt(root.Project, relativePath, LinuxPath | LinuxCloseOnExec);
                        DemandLinuxDescriptorPath(metadata, full);
                        var before = ReadLinuxIdentity(metadata);
                        if (!before.IsRegular || before.Links != 1 || before.Size > (ulong)DeveloperProjectSetupIntent.MaximumFileBytes)
                            throw new InvalidOperationException("This file cannot be edited as a complete source draft.");
                        held = OpenLinuxAt(root.Project, relativePath, LinuxCloseOnExec | LinuxNonBlocking);
                        DemandLinuxDescriptorPath(held, full);
                        if (!before.SameReadVersion(ReadLinuxIdentity(held)))
                            throw new IOException("The selected file changed before capture.");
                        return before;
                    }, token));
                    var originalStream = stream = Invoke(() => new FileStream(held!, FileAccess.Read, 4096, isAsync: false));
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[65_536];
                    long consumed = 0;
                    while (true)
                    {
                        await Observe(root, () => admissions.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
                        var count = await ObserveRead(root, read, () => originalStream.ReadAsync(buffer.AsMemory(), token).AsTask(), token).ConfigureAwait(false);
                        if (count == 0) break;
                        consumed += count;
                        if ((ulong)consumed > identity.Size) throw new IOException("The selected file changed length during capture.");
                        hash.AppendData(buffer, 0, count);
                    }
                    await CheckRootReadAsync(root, selection, read, token).ConfigureAwait(false);
                    Invoke(() => read.RunOriginalRead(() =>
                    {
                        DemandCurrent(root);
                        DemandLinuxDescriptorPath(held!, full);
                        if ((ulong)consumed != identity.Size || !identity.SameReadVersion(ReadLinuxIdentity(held!)))
                            throw new IOException("The selected file changed during capture.");
                        return true;
                    }, token));
                    var file = new DeveloperProjectCapturedSourceFile(relativePath, consumed,
                        Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), "dev-source-file:" + Guid.NewGuid().ToString("D"));
                    var capture = new Capture(this, root, selection, ImmutableArray<string>.Empty, [file],
                        [new HeldFile(relativePath, originalStream, held!, identity)], selectedEditOnly: true);
                    lock (_gate)
                    {
                        if (_retiring || root.Sealed) throw new UnauthorizedAccessException("The selected source retired before publication.");
                        _captures.Add(capture);
                    }
                    stream = null;
                    held = null;
                    return capture;
                }
                finally
                {
                    // A rejected or cancelled selected read owns only this exact descriptor.
                    if (stream is not null)
                        await Observe(root, () => stream.DisposeAsync().AsTask()).ConfigureAwait(false);
                    held?.Dispose();
                }
            });
        }
    }
}
