using System.Runtime.InteropServices;
using System.Text;
using Haven.Application;
using Haven.Infrastructure.Native.Linux;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class ProviderConfigurationStore
{
    // No ordinary metadata/secret operation takes these locks yet. This capability is not a
    // permission, credential, active binding or assertion that existing provider work drained.
    private const int ConnectionLockShared = 1, ConnectionLockExclusive = 2, ConnectionLockNonBlocking = 4;
    private const int ConnectionWouldBlock = 11, ConnectionInterrupted = 4;
    private const ulong ConnectionCloseOnExec = 0x80000, ConnectionNonBlocking = 0x800;
    private const int ConnectionWitnessLimit = 4096;
    private const string ConnectionWitnessFormat = "Haven.ProviderConnectionReservation.v1";

    public async Task<ProviderConnectionInFlightLeaseResult> TryAcquireObservedInFlightAsync(
        ProviderConfigurationSnapshot expected, TimeSpan maximumWait, CancellationToken cancellationToken)
    {
        var physical = await AcquireObservedConnectionPairAsync(expected, maximumWait, drain: false, cancellationToken)
            .ConfigureAwait(false);
        if (physical is null) return new(ProviderConnectionPhysicalLeaseDisposition.Busy, null);
        try
        {
            return new(ProviderConnectionPhysicalLeaseDisposition.Acquired,
                new RetainedInFlightLease(expected.ProviderId, expected.Revision, physical));
        }
        catch { physical.Dispose(); throw; }
    }

    public async Task<ProviderConnectionDrainLeaseResult> TryAcquireObservedDrainAsync(
        ProviderConfigurationSnapshot expected, TimeSpan maximumWait, CancellationToken cancellationToken)
    {
        var physical = await AcquireObservedConnectionPairAsync(expected, maximumWait, drain: true, cancellationToken)
            .ConfigureAwait(false);
        if (physical is null) return new(ProviderConnectionPhysicalLeaseDisposition.Busy, null);
        try
        {
            return new(ProviderConnectionPhysicalLeaseDisposition.Acquired,
                new RetainedDrainLease(expected.ProviderId, expected.Revision, physical));
        }
        catch { physical.Dispose(); throw; }
    }

    private async Task<ConnectionPhysicalPair?> AcquireObservedConnectionPairAsync(
        ProviderConfigurationSnapshot expected, TimeSpan maximumWait, bool drain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ValidateIdentifier(expected.ProviderId, nameof(expected.ProviderId));
        if (expected.ProviderId != expected.ProviderId.ToLowerInvariant() ||
            expected.Revision is null || expected.Revision.LocationBinding != _locationBinding)
            throw new ProviderConfigurationConflictException();
        if (maximumWait < TimeSpan.FromMilliseconds(50) || maximumWait > TimeSpan.FromSeconds(8))
            throw new ArgumentOutOfRangeException(nameof(maximumWait), "A physical reservation wait must be between 50 milliseconds and 8 seconds.");
        DemandConnectionReservationRow(expected, drain);
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        LinuxOriginalDownloadPaths.RequireCapabilities();

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(maximumWait);
        SafeFileHandle? root = null;
        ConnectionPhysicalPair? pair = null;
        try
        {
            var uid = LinuxOriginalDownloadPaths.CurrentUid();
            // Do not create, adopt, chmod or redirect a root for this optional new capability.
            root = LinuxOriginalDownloadPaths.OpenAbsoluteDirectory(_directory, mutable: true);
            DemandConnectionRoot(root, _directory, uid);
            var providerDigest = Digest(Encoding.UTF8.GetBytes(expected.ProviderId)).ToLowerInvariant();
            // The existing short metadata transaction may prepare immutable descriptor names.
            // It NEVER waits on a physical admission or in-flight flock.
            await InStoreAsync((held, state) =>
            {
                DemandConnectionReservationObservation(expected, state, drain);
                budget.Token.ThrowIfCancellationRequested();
                var metadata = held.Stream.SafeFileHandle;
                pair = OpenOrPrepareConnectionPair(root!, metadata, uid, providerDigest, state.Revision.StoreId);
                root = null; // the pair now owns the SAME actual root descriptor
                return Task.FromResult(true);
            }, budget.Token).ConfigureAwait(false);

            var actual = pair ?? throw Recovery("The observed provider reservation descriptors were not acquired.");
            // Always latch -> flight. Retention never holds the metadata transaction while
            // waiting for another participant to release a reservation.
            await actual.AcquireAsync(drain, budget.Token).ConfigureAwait(false);
            await InStoreAsync((held, state) =>
            {
                DemandConnectionReservationObservation(expected, state, drain);
                actual.DemandCurrent(held.Stream.SafeFileHandle);
                budget.Token.ThrowIfCancellationRequested();
                return Task.FromResult(true);
            }, budget.Token).ConfigureAwait(false);

            ThrowIfDisposed();
            budget.Token.ThrowIfCancellationRequested();
            if (!drain) actual.ReleaseAdmission();
            budget.Token.ThrowIfCancellationRequested();
            pair = null; // a returned reservation is not disposed by store/token lifetime
            return actual;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            return null; // Busy. Never publish a partially acquired reservation.
        }
        finally
        {
            try { pair?.Dispose(); }
            finally { root?.Dispose(); }
        }
    }

    private static void DemandConnectionReservationRow(ProviderConfigurationSnapshot snapshot, bool drain)
    {
        var row = snapshot.Configuration;
        if (row is null || row.Id != snapshot.ProviderId || row.IsLocal || row.PendingCredential is not null ||
            (!drain && !row.IsEnabled))
            throw new InvalidOperationException("Only an exact existing unversioned remote provider is eligible for physical reservation (enabled for in-flight).");
    }

    private static void DemandConnectionReservationObservation(ProviderConfigurationSnapshot expected, State state, bool drain)
    {
        var actual = state.Snapshot(expected.ProviderId);
        if (actual.Revision != expected.Revision || !SameRow(actual.Configuration, expected.Configuration))
            throw new ProviderConfigurationConflictException();
        DemandConnectionReservationRow(actual, drain);
        // Synthesized defaults were never an existing persisted connection to drain.
        if (!state.Stored.Any(row => row.Id == actual.ProviderId))
            throw new InvalidOperationException("A physical reservation requires an existing persisted remote provider connection.");
    }

    private ConnectionPhysicalPair OpenOrPrepareConnectionPair(SafeFileHandle root, SafeFileHandle metadata,
        uint uid, string providerDigest, Guid storeId)
    {
        DemandConnectionRoot(root, _directory, uid);
        DemandConnectionFile(metadata, _lockPath, uid);
        var names = new ConnectionPairNames(providerDigest);
        SafeFileHandle? admission = null, flight = null, witness = null;
        try
        {
            admission = OpenConnectionFileOrAbsent(root, names.Admission);
            flight = OpenConnectionFileOrAbsent(root, names.Flight);
            witness = OpenConnectionFileOrAbsent(root, names.Witness, readOnly: true);
            // A known or interrupted original is never silently reset, including a partial
            // preparation that did not publish its witness. An external hostile same-UID
            // removal of ALL evidence cannot be prevented by these cooperative locks.
            if (Directory.EnumerateFileSystemEntries("/proc/self/fd/" + ConnectionFd(root), names.StagePrefix + "*").Any())
                throw Recovery("An interrupted provider reservation preparation must be preserved.");
            if (admission is null && flight is null && witness is null)
            {
                PrepareConnectionPair(root, metadata, uid, names, providerDigest, storeId);
                admission = OpenConnectionFileOrAbsent(root, names.Admission);
                flight = OpenConnectionFileOrAbsent(root, names.Flight);
                witness = OpenConnectionFileOrAbsent(root, names.Witness, readOnly: true);
            }
            if (admission is null || flight is null || witness is null)
                throw Recovery("The original provider reservation witness or either lock is missing.");

            var witnessBytes = ReadConnectionFile(witness, Path.Combine(_directory, names.Witness), uid);
            var fields = Encoding.ASCII.GetString(witnessBytes).Split('\n');
            if (fields.Length != 9 || !Guid.TryParseExact(fields[3], "N", out var pairId) || pairId == Guid.Empty)
                throw Recovery("The original provider reservation witness is invalid.");
            var rootIdentity = LinuxOriginalDownloadPaths.ReadIdentity(root);
            var metadataIdentity = LinuxOriginalDownloadPaths.ReadIdentity(metadata);
            var admissionIdentity = LinuxOriginalDownloadPaths.ReadIdentity(admission);
            var flightIdentity = LinuxOriginalDownloadPaths.ReadIdentity(flight);
            var witnessIdentity = LinuxOriginalDownloadPaths.ReadIdentity(witness);
            if (admissionIdentity.SameFile(flightIdentity) || admissionIdentity.SameFile(witnessIdentity)
                || flightIdentity.SameFile(witnessIdentity) || metadataIdentity.SameFile(admissionIdentity)
                || metadataIdentity.SameFile(flightIdentity) || metadataIdentity.SameFile(witnessIdentity))
                throw Recovery("The provider reservation requires distinct original lock and witness inodes.");
            var expectedWitness = ConnectionBindingBytes(storeId, providerDigest, pairId, rootIdentity,
                metadataIdentity, admissionIdentity, flightIdentity);
            if (!witnessBytes.AsSpan().SequenceEqual(expectedWitness))
                throw Recovery("The original provider reservation root, metadata owner or lock identity changed.");

            var pair = new ConnectionPhysicalPair(_directory, _lockPath, uid, root, rootIdentity, metadataIdentity,
                new ConnectionReservationFile(names.Admission, admission, admissionIdentity,
                    ConnectionHeaderBytes(storeId, providerDigest, pairId, "admission")),
                new ConnectionReservationFile(names.Flight, flight, flightIdentity,
                    ConnectionHeaderBytes(storeId, providerDigest, pairId, "in-flight")),
                new ConnectionReservationFile(names.Witness, witness, witnessIdentity, expectedWitness));
            pair.DemandCurrent(metadata);
            admission = flight = witness = null; // transfer descriptors on successful validation only
            return pair;
        }
        finally
        {
            try { admission?.Dispose(); }
            finally { try { flight?.Dispose(); } finally { witness?.Dispose(); } }
        }
    }

    private void PrepareConnectionPair(SafeFileHandle root, SafeFileHandle metadata, uint uid,
        ConnectionPairNames names, string providerDigest, Guid storeId)
    {
        // Already under the original metadata transaction. No flock or external callback here.
        // Once preparation starts, settle the finite durable publication rather than abandon an
        // intermediate state on cancellation. Failed/uncertain names are retained for recovery.
        var rootIdentity = LinuxOriginalDownloadPaths.ReadIdentity(root);
        var metadataIdentity = LinuxOriginalDownloadPaths.ReadIdentity(metadata);
        void DemandOriginalPublicationRoot()
        {
            DemandConnectionRoot(root, _directory, uid);
            DemandConnectionFile(metadata, _lockPath, uid);
            if (!rootIdentity.SamePermissions(LinuxOriginalDownloadPaths.ReadIdentity(root))
                || !metadataIdentity.SamePermissions(LinuxOriginalDownloadPaths.ReadIdentity(metadata)))
                throw Recovery("The original provider reservation publication root or metadata owner changed.");
        }
        DemandOriginalPublicationRoot();
        var pairId = Guid.NewGuid();
        var admissionStage = names.StagePrefix + pairId.ToString("N") + "-admission";
        var flightStage = names.StagePrefix + pairId.ToString("N") + "-in-flight";
        var witnessStage = names.StagePrefix + pairId.ToString("N") + "-witness";
        using var admission = LinuxOriginalDownloadPaths.CreateStage(root, admissionStage);
        using var flight = LinuxOriginalDownloadPaths.CreateStage(root, flightStage);
        using var witness = LinuxOriginalDownloadPaths.CreateStage(root, witnessStage);
        WriteConnectionStage(admission, uid, ConnectionHeaderBytes(storeId, providerDigest, pairId, "admission"));
        WriteConnectionStage(flight, uid, ConnectionHeaderBytes(storeId, providerDigest, pairId, "in-flight"));
        var admissionIdentity = LinuxOriginalDownloadPaths.ReadIdentity(admission);
        var flightIdentity = LinuxOriginalDownloadPaths.ReadIdentity(flight);
        WriteConnectionStage(witness, uid, ConnectionBindingBytes(storeId, providerDigest, pairId,
            rootIdentity, metadataIdentity, admissionIdentity, flightIdentity));
        // Persist the private stage names themselves, so an interrupted known preparation is
        // preserved even before its witness is published; never adopt or clean an unknown stage.
        LinuxOriginalDownloadPaths.Flush(root);

        // Publish the immutable witness first: if interrupted afterward, missing or mismatched
        // lock files can never be treated as an unobserved new pair. No replace or unlink.
        DemandOriginalPublicationRoot();
        LinuxOriginalDownloadPaths.PublishCreateOnly(witness, root, _directory, witnessStage, names.Witness,
            LinuxOriginalDownloadPaths.ReadIdentity(witness));
        LinuxOriginalDownloadPaths.Flush(root);
        DemandOriginalPublicationRoot();
        LinuxOriginalDownloadPaths.PublishCreateOnly(admission, root, _directory, admissionStage, names.Admission, admissionIdentity);
        DemandOriginalPublicationRoot();
        LinuxOriginalDownloadPaths.PublishCreateOnly(flight, root, _directory, flightStage, names.Flight, flightIdentity);
        LinuxOriginalDownloadPaths.Flush(root);
        DemandOriginalPublicationRoot();
    }

    private sealed record ConnectionPairNames(string ProviderDigest)
    {
        private string Prefix => "model-provider-reservation-v1-" + ProviderDigest;
        internal string Admission => Prefix + ".admission";
        internal string Flight => Prefix + ".in-flight";
        internal string Witness => Prefix + ".witness";
        internal string StagePrefix => Prefix + ".stage-";
    }

    private static byte[] ConnectionHeaderBytes(Guid storeId, string providerDigest, Guid pairId, string role) =>
        Encoding.ASCII.GetBytes($"{ConnectionWitnessFormat}\n{storeId:N}\n{providerDigest}\n{pairId:N}\n{role}\n");

    private static byte[] ConnectionBindingBytes(Guid storeId, string providerDigest, Guid pairId,
        LinuxOriginalDownloadIdentity root, LinuxOriginalDownloadIdentity metadata,
        LinuxOriginalDownloadIdentity admission, LinuxOriginalDownloadIdentity flight) =>
        Encoding.ASCII.GetBytes(string.Join("\n", new[] { ConnectionWitnessFormat, storeId.ToString("N"),
            providerDigest, pairId.ToString("N"), ConnectionInodeToken(root), ConnectionInodeToken(metadata),
            ConnectionInodeToken(admission), ConnectionInodeToken(flight), "" }));

    private static string ConnectionInodeToken(LinuxOriginalDownloadIdentity identity) =>
        FormattableString.Invariant($"{identity.DeviceMajor:x8}:{identity.DeviceMinor:x8}:{identity.MountId:x16}:{identity.Inode:x16}:{identity.Uid:x8}:{identity.Gid:x8}:{identity.Mode:x4}");

    private static SafeFileHandle? OpenConnectionFileOrAbsent(SafeFileHandle root, string leaf, bool readOnly = false)
    {
        try
        {
            return readOnly ? LinuxOriginalDownloadPaths.OpenRead(root, leaf)
                : LinuxOriginalDownloadPaths.OpenAt(root, leaf, 2UL | ConnectionCloseOnExec | ConnectionNonBlocking);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static void DemandConnectionRoot(SafeFileHandle root, string path, uint uid)
    {
        LinuxOriginalDownloadPaths.DemandPath(root, path, directory: true);
        LinuxOriginalDownloadPaths.DemandOwner(root, uid, privateDirectory: true);
    }

    private static void DemandConnectionFile(SafeFileHandle actual, string path, uint uid)
    {
        LinuxOriginalDownloadPaths.DemandPath(actual, path, directory: false);
        LinuxOriginalDownloadPaths.DemandPrivateStage(actual, uid); // actual regular single-link mode0600/euid
    }

    private static void WriteConnectionStage(SafeFileHandle actual, uint uid, byte[] bytes)
    {
        LinuxOriginalDownloadPaths.DemandPrivateStage(actual, uid);
        RandomAccess.Write(actual, bytes, 0);
        LinuxOriginalDownloadPaths.Flush(actual);
    }

    private static byte[] ReadConnectionFile(SafeFileHandle actual, string path, uint uid)
    {
        DemandConnectionFile(actual, path, uid);
        var before = LinuxOriginalDownloadPaths.ReadIdentity(actual);
        if (before.Size is 0 or > ConnectionWitnessLimit)
            throw Recovery("A provider reservation witness has an invalid size.");
        var bytes = new byte[checked((int)before.Size)];
        var position = 0;
        while (position < bytes.Length)
        {
            var received = RandomAccess.Read(actual, bytes.AsSpan(position), position);
            if (received <= 0) throw Recovery("A provider reservation witness changed during observation.");
            position += received;
        }
        DemandConnectionFile(actual, path, uid);
        if (!before.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(actual)))
            throw Recovery("A provider reservation witness changed during observation.");
        return bytes;
    }

    private sealed record ConnectionReservationFile(string Leaf, SafeFileHandle Handle,
        LinuxOriginalDownloadIdentity Original, byte[] ExpectedBytes);

    private sealed class ConnectionPhysicalPair(string directory, string metadataPath, uint uid,
        SafeFileHandle root, LinuxOriginalDownloadIdentity rootIdentity, LinuxOriginalDownloadIdentity metadataIdentity,
        ConnectionReservationFile admission, ConnectionReservationFile flight, ConnectionReservationFile witness) : IDisposable
    {
        private ConnectionReservationFile? _admission = admission;

        internal void DemandCurrent(SafeFileHandle? heldMetadata = null)
        {
            DemandConnectionRoot(root, directory, uid);
            if (!rootIdentity.SamePermissions(LinuxOriginalDownloadPaths.ReadIdentity(root)))
                throw Recovery("The original provider reservation directory identity changed.");
            // Outside the short metadata transaction, observe ONLY the original metadata lock
            // inode; a distinct native read descriptor never claims its exclusive store lock.
            using var observation = heldMetadata is null
                ? LinuxOriginalDownloadPaths.OpenRead(root, Path.GetFileName(metadataPath)) : null;
            var metadata = heldMetadata ?? observation!;
            DemandConnectionFile(metadata, metadataPath, uid);
            if (!metadataIdentity.SamePermissions(LinuxOriginalDownloadPaths.ReadIdentity(metadata)))
                throw Recovery("The original provider metadata owner inode changed.");
            if (_admission is { } currentAdmission) DemandOriginal(currentAdmission);
            DemandOriginal(flight);
            DemandOriginal(witness);
        }

        private void DemandOriginal(ConnectionReservationFile file)
        {
            var bytes = ReadConnectionFile(file.Handle, Path.Combine(directory, file.Leaf), uid);
            if (!file.Original.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(file.Handle)) ||
                !bytes.AsSpan().SequenceEqual(file.ExpectedBytes))
                throw Recovery("An original provider reservation inode or witness changed.");
        }

        internal async Task AcquireAsync(bool drain, CancellationToken token)
        {
            await AcquireLockAsync(_admission ?? throw new ObjectDisposedException(nameof(ConnectionPhysicalPair)),
                ConnectionLockExclusive, token).ConfigureAwait(false);
            await AcquireLockAsync(flight, drain ? ConnectionLockExclusive : ConnectionLockShared, token)
                .ConfigureAwait(false);
        }

        private async Task AcquireLockAsync(ConnectionReservationFile original, int mode, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                DemandCurrent();
                if (FlockConnectionFile(ConnectionFd(original.Handle), mode | ConnectionLockNonBlocking) == 0)
                {
                    DemandCurrent();
                    // A separately opened OFD must attest the actual incompatible flock; never
                    // infer a lock from a local boolean or assume unsupported FS enforcement.
                    using var probe = OpenConnectionFileOrAbsent(root, original.Leaf)
                        ?? throw Recovery("An original provider reservation lock disappeared.");
                    DemandConnectionFile(probe, Path.Combine(directory, original.Leaf), uid);
                    if (!original.Original.SameReadVersion(LinuxOriginalDownloadPaths.ReadIdentity(probe)))
                        throw Recovery("The observed provider reservation probe identified another inode.");
                    var opposite = mode == ConnectionLockShared ? ConnectionLockExclusive : ConnectionLockShared;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (FlockConnectionFile(ConnectionFd(probe), opposite | ConnectionLockNonBlocking) == 0)
                            throw Recovery("The provider reservation filesystem did not enforce its original flock.");
                        var probeError = Marshal.GetLastPInvokeError();
                        if (probeError == ConnectionWouldBlock) break;
                        if (probeError == ConnectionInterrupted) continue;
                        throw ConnectionLockFailure(probeError);
                    }
                    token.ThrowIfCancellationRequested();
                    return;
                }
                var error = Marshal.GetLastPInvokeError();
                if (error is not (ConnectionWouldBlock or ConnectionInterrupted)) throw ConnectionLockFailure(error);
                await Task.Delay(25, token).ConfigureAwait(false);
            }
        }

        internal void ReleaseAdmission() => Interlocked.Exchange(ref _admission, null)?.Handle.Dispose();

        public void Dispose()
        {
            // Closing the actual OFD releases its flock. Drain keeps admission exclusive until
            // after flight closes; a reader already released admission when returned.
            try { flight.Handle.Dispose(); }
            finally
            {
                try { ReleaseAdmission(); }
                finally { try { witness.Handle.Dispose(); } finally { root.Dispose(); } }
            }
        }
    }

    private static int ConnectionFd(SafeFileHandle handle)
    {
        if (handle.IsClosed || handle.IsInvalid) throw new ObjectDisposedException("Original provider reservation descriptor");
        return handle.DangerousGetHandle().ToInt32();
    }

    private static Exception ConnectionLockFailure(int error) => error is 38 or 22 or 95
        ? new PlatformNotSupportedException("The provider reservation kernel/filesystem does not support required native flock.")
        : new IOException("The original provider reservation flock failed.");

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int FlockConnectionFile(int fd, int operation);

    private sealed class RetainedInFlightLease(string providerId, ProviderConfigurationRevision revision,
        ConnectionPhysicalPair physical) : IProviderConnectionInFlightLease
    {
        private ConnectionPhysicalPair? _physical = physical;
        public string ProviderId { get; } = providerId;
        public ProviderConfigurationRevision ObservedRevision { get; } = revision;
        public void Dispose() => Interlocked.Exchange(ref _physical, null)?.Dispose();
    }

    private sealed class RetainedDrainLease(string providerId, ProviderConfigurationRevision revision,
        ConnectionPhysicalPair physical) : IProviderConnectionDrainLease
    {
        private ConnectionPhysicalPair? _physical = physical;
        public string ProviderId { get; } = providerId;
        public ProviderConfigurationRevision ObservedRevision { get; } = revision;
        public void Dispose() => Interlocked.Exchange(ref _physical, null)?.Dispose();
    }
}
