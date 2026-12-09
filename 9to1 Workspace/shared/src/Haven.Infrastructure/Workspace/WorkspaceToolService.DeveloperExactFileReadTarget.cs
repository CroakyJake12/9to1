using Haven.Application;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IDeveloperProjectOriginalExactFileReadTargetAuthority, IDeveloperExactFileChunkSource
    {
        private sealed partial class ExactFileTarget(DeveloperCaptureSource owner, RootRead root, string relativePath,
            string full, SafeFileHandle metadata, LinuxIdentity version) : IDeveloperProjectOriginalExactFileReadTarget
        {
            public RootRead Root => root;
            private string OriginalFullPath => full;
            private LinuxIdentity OriginalReadVersion => version;
            public string RelativePath => relativePath;
            public long ObservedSizeBytes => (long)version.Size;
            public Task<bool> IsOriginalVersionCurrentAsync(CancellationToken cancellationToken) =>
                owner.RevalidateExactFileTargetAsync(this, cancellationToken);
            public bool HasOriginalVersion()
            {
                DemandLinuxDescriptorPath(metadata, full);
                var current = ReadLinuxIdentity(metadata);
                return ExactFileIsSupported(current) && version.SameReadVersion(current);
            }
            public byte[] ReadOriginalChunk(long offset, int length, CancellationToken token)
            {
                if (!HasOriginalVersion()) throw new IOException("The selected file changed before its content read.");
                using var handle = OpenLinuxAt(root.Physical.Project, relativePath, LinuxCloseOnExec | LinuxNonBlocking);
                DemandLinuxDescriptorPath(handle, full);
                if (!version.SameReadVersion(ReadLinuxIdentity(handle)))
                    throw new IOException("The selected file was replaced before its content read.");
                var output = new byte[(int)Math.Min(length, ObservedSizeBytes - offset)];
                var consumed = 0;
                while (consumed < output.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var read = RandomAccess.Read(handle, output.AsSpan(consumed), offset + consumed);
                    if (read == 0) throw new IOException("The selected file ended before its observed length.");
                    consumed += read;
                }
                DemandLinuxDescriptorPath(handle, full);
                if (!version.SameReadVersion(ReadLinuxIdentity(handle)) || !HasOriginalVersion())
                    throw new IOException("The selected file changed during its content read.");
                return output;
            }
            internal Stream OpenOriginalLargeSourceStream(DeveloperCaptureSource source, IDeveloperProjectOriginalReadAdmission content)
            {
                if (!HasOriginalVersion()) throw new IOException("The original selected file changed before review.");
                var opened = OpenLinuxAt(root.Physical.Project, relativePath, LinuxCloseOnExec | LinuxNonBlocking);
                try
                {
                    DemandLinuxDescriptorPath(opened, full);
                    if (!version.SameReadVersion(ReadLinuxIdentity(opened)))
                        throw new IOException("The descriptor no longer points to the same reviewed file version.");
                    return new ExactLargeContentStream(source, this, content, opened);
                }
                catch { opened.Dispose(); throw; }
            }
            public void Retire() => metadata.Dispose();
        }

        private sealed partial class RootRead
        {
            internal ExactFileTarget? ExactTarget;
            internal bool ExactTargetPreparing;

            public Task<DeveloperProjectExactFileReadTargetResult> PrepareExactFileReadTargetAsync(string relativePath,
                CancellationToken cancellationToken) => Owner.PrepareExactFileTargetAsync(this, relativePath, cancellationToken);

            public void RetireExactFileTarget()
            {
                var target = ExactTarget;
                ExactTarget = null;
                target?.Retire();
            }
        }

        private static bool ExactFileIsSupported(LinuxIdentity identity) =>
            identity.IsRegular && identity.Links == 1 && identity.Size <= long.MaxValue;

        private Task<DeveloperProjectExactFileReadTargetResult> PrepareExactFileTargetAsync(RootRead root,
            string relativePath, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(relativePath);
            if (relativePath.Length is 0 or > 2048 || Path.IsPathRooted(relativePath))
                throw new ArgumentException("Select one safe project-relative file.", nameof(relativePath));
            var parts = relativePath.Split('/');
            if (parts.Length > 16 || parts.Any(part => !SafeLeaf(part)))
                throw new ArgumentException("Select one safe project-relative file.", nameof(relativePath));
            var physical = Require(root.Physical);
            if (physical.WindowsRoot is not null)
                throw new NotSupportedException("Exact file target metadata is not available on this native provider.");

            return Start<DeveloperProjectExactFileReadTargetResult>(physical, async () =>
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(physical.RootReadWitness, root))
                        throw new UnauthorizedAccessException("The original root READ does not own this file selection.");
                    if (root.ExactTargetPreparing || root.ExactTarget is not null)
                        return new DeveloperProjectExactFileReadTargetResult.Refused(DeveloperProjectExactFileTargetRefusal.AnotherTargetHeld);
                    root.ExactTargetPreparing = true;
                }
                SafeFileHandle? metadata = null;
                try
                {
                    await CheckRootReadAsync(physical, root.Logical, root.Admission, token).ConfigureAwait(false);
                    var full = Path.Combine(physical.OriginalProjectRoot, relativePath);
                    var target = Invoke(() => root.Admission.RunOriginalRead<ExactFileTarget?>(() =>
                    {
                        DemandCurrent(physical);
                        try
                        {
                            // The rooted, no-symlink open is metadata-only. The descriptor
                            // cannot be read as a stream and is never returned to a caller.
                            metadata = OpenLinuxAt(physical.Project, relativePath, LinuxPath | LinuxCloseOnExec);
                        }
                        catch (Exception error) when (error is UnauthorizedAccessException or FileNotFoundException or
                            System.ComponentModel.Win32Exception { NativeErrorCode: 20 })
                        { return null; }
                        DemandLinuxDescriptorPath(metadata, full);
                        var identity = ReadLinuxIdentity(metadata);
                        return ExactFileIsSupported(identity) ? new ExactFileTarget(this, root, relativePath, full, metadata, identity) : null;
                    }, token));
                    await CheckRootReadAsync(physical, root.Logical, root.Admission, token).ConfigureAwait(false);
                    if (target is null)
                        return new DeveloperProjectExactFileReadTargetResult.Refused(DeveloperProjectExactFileTargetRefusal.UnavailableFile);
                    if (!Invoke(() => root.Admission.RunOriginalRead(target.HasOriginalVersion, token)))
                        return new DeveloperProjectExactFileReadTargetResult.Refused(DeveloperProjectExactFileTargetRefusal.ChangedFile);
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (physical.Sealed || !ReferenceEquals(physical.RootReadWitness, root))
                            throw new UnauthorizedAccessException("The original root READ retired before file target publication.");
                        root.ExactTarget = target;
                        metadata = null; // Only the exact original root drain now owns this descriptor.
                    }
                    return new DeveloperProjectExactFileReadTargetResult.Prepared(target);
                }
                finally
                {
                    try { metadata?.Dispose(); }
                    finally { lock (_gate) root.ExactTargetPreparing = false; }
                }
            });
        }

        public bool IsIssuedOriginalExactFileReadTarget(IDeveloperProjectOriginalExistingRootRead sameRootRead,
            IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameMetadataRead,
            IDeveloperProjectOriginalExactFileReadTarget sameTarget)
        {
            if (sameRootRead is not RootRead root || sameTarget is not ExactFileTarget target ||
                !ReferenceEquals(root.Logical, sameSelection) || !ReferenceEquals(root.Admission, sameMetadataRead) ||
                !ReferenceEquals(target.Root, root))
                return false;
            var physical = root.Physical;
            lock (_gate)
                return !_retiring && !physical.Sealed && _issued.Contains(physical) && ReferenceEquals(physical.Issuer, this) &&
                    ReferenceEquals(physical.RootReadWitness, root) && ReferenceEquals(root.ExactTarget, target);
        }

        public Task<bool> RevalidateOriginalExactFileReadTargetAsync(IDeveloperProjectOriginalExistingRootRead sameRootRead,
            IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameMetadataRead,
            IDeveloperProjectOriginalExactFileReadTarget sameTarget, CancellationToken token)
        {
            if (sameTarget is not ExactFileTarget target ||
                !IsIssuedOriginalExactFileReadTarget(sameRootRead, sameSelection, sameMetadataRead, sameTarget))
                throw new UnauthorizedAccessException("The configured native owner did not issue this exact file target, root and metadata READ.");
            // Never invoke a caller-provided witness's virtual self-validation.
            return RevalidateExactFileTargetAsync(target, token);
        }

        public Task<byte[]> ReadOriginalExactFileChunkAsync(DeveloperExactFileReadBinding binding,
            IDeveloperProjectOriginalReadAdmission contentAdmission, long offset, int length, CancellationToken token)
        {
            if (length is < 1 or > 65_536 || offset < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if (ReferenceEquals(binding.MetadataRead, contentAdmission) ||
                binding.Target is not ExactFileTarget exact ||
                !IsIssuedOriginalExactFileReadTarget(binding.Root, binding.Selection, binding.MetadataRead, exact) ||
                admissions is not IDeveloperExactFileContentAdmissionSource claims)
                throw new UnauthorizedAccessException("A separate exact selected-file content READ is required.");
            if (offset > exact.ObservedSizeBytes) throw new ArgumentOutOfRangeException(nameof(offset));
            var physical = exact.Root.Physical;
            return Start(physical, async () =>
            {
                await CheckRootReadAsync(physical, exact.Root.Logical, exact.Root.Admission, token).ConfigureAwait(false);
                await Observe(physical, () => claims.ValidateExactFileContentAdmissionAsync(binding, contentAdmission, token)).ConfigureAwait(false);
                var chunk = Invoke(() => contentAdmission.RunOriginalRead(() =>
                {
                    DemandCurrent(physical);
                    return exact.ReadOriginalChunk(offset, length, token);
                }, token));
                await Observe(physical, () => claims.ValidateExactFileContentAdmissionAsync(binding, contentAdmission, token)).ConfigureAwait(false);
                await CheckRootReadAsync(physical, exact.Root.Logical, exact.Root.Admission, token).ConfigureAwait(false);
                return chunk;
            });
        }

        private Task<bool> RevalidateExactFileTargetAsync(ExactFileTarget witness, CancellationToken token)
        {
            var root = witness.Root;
            var physical = Require(root.Physical);
            return Start(physical, async () =>
            {
                lock (_gate)
                    if (!ReferenceEquals(physical.RootReadWitness, root) || !ReferenceEquals(root.ExactTarget, witness))
                        throw new UnauthorizedAccessException("The original root READ does not own this exact file target.");
                await CheckRootReadAsync(physical, root.Logical, root.Admission, token).ConfigureAwait(false);
                var before = Invoke(() => root.Admission.RunOriginalRead(witness.HasOriginalVersion, token));
                await CheckRootReadAsync(physical, root.Logical, root.Admission, token).ConfigureAwait(false);
                var after = Invoke(() => root.Admission.RunOriginalRead(witness.HasOriginalVersion, token));
                return before && after;
            });
        }
    }
}
