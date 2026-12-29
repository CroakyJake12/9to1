using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Haven.Application;
using Haven.Core;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

/// <summary>Explicit Linux local credential custody behind the maintained secret interface.
/// This grants no OAuth/account/Home permission. The existing private application directory
/// must already be owned by the actual euid; existing insecure directories/files are refused.
/// Files use descriptor-relative no-follow access and AES-GCM with a private per-store key.
/// There are no asynchronous internal factories or external callbacks in finite operations.</summary>
public sealed class LinuxProviderSecretStore : IProviderSecretStore, IProviderCredentialSlotCustody, IDisposable
{
    private const ulong CloseOnExec = 0x80000, NonBlocking = 0x800;
    // Linux arm64 overrides O_DIRECTORY to 0x4000, while x86_64
    // uses 0x10000. O_TMPFILE is __O_TMPFILE (0x400000) | O_DIRECTORY.
    // Using the x86_64 values on arm64 requests O_DIRECT on a directory (EINVAL).
    private static readonly ulong DirectoryFlag = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000UL : 0x10000UL;
    private static readonly ulong AnonymousWrite = 0x400000 | DirectoryFlag | 2 | CloseOnExec;
    private const int MaximumSecretBytes = 65536;
    private const string ReservedSlotPrefix = "api-key.v1.";
    private const byte StagedSlotFormat = 2, RetiredSlotFormat = 3;
    private const int LockShared = 1, LockExclusive = 2, LockNonBlocking = 4, LockUnlock = 8;
    private const int WouldBlock = 11, AlreadyExists = 17;
    private const uint RenameNoReplace = 1;
    private readonly object _gate = new();
    private readonly IAppPaths _paths;
    private readonly uint _uid;
    private readonly string _root;
    private readonly SafeFileHandle _directory = null!, _keyHandle = null!;
    private readonly Identity _directoryIdentity, _keyIdentity;
    private readonly byte[] _key = [];
    private bool _closed;
    public LinuxProviderSecretStore(IAppPaths originalPaths)
    {
        ArgumentNullException.ThrowIfNull(originalPaths);
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("The local credential owner requires supported 64-bit Linux openat2/statx.");
        _paths = originalPaths; _uid = EffectiveUid();
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(originalPaths.DataDirectory));
        if (data == "/") throw new UnauthorizedAccessException("A bounded private application data directory is required.");
        _root = Path.Combine(data, "Credentials");
        SafeFileHandle? volume = null, parent = null, directory = null, key = null;
        var errors = new List<Exception>();
        try
        {
            volume = Wrap(Open("/", DirectoryFlag | CloseOnExec, 0));
            parent = OpenAt(volume, data.TrimStart('/'), DirectoryFlag | CloseOnExec, beneath: true);
            DemandPrivate(parent, directory: true); DemandPath(parent, data);
            if (MkdirAt(Fd(parent), "Credentials", 0x1c0) != 0 && Marshal.GetLastPInvokeError() != 17) NativeFailure();
            directory = OpenAt(parent, "Credentials", DirectoryFlag | CloseOnExec);
            DemandPrivate(directory, directory: true); DemandPath(directory, _root);
            _directoryIdentity = ReadIdentity(directory);
            key = OpenOrCreateKey(directory);
            DemandPrivate(key, directory: false); _keyIdentity = ReadIdentity(key);
            if (_keyIdentity.Size != 32) throw new InvalidDataException("The protected local credential key requires recovery; it is not reset.");
            _key = ReadBounded(key, 32);
            if (_key.Length != 32 || ReadIdentity(key) != _keyIdentity) throw new IOException("The local credential key changed during acquisition.");
            _directory = directory; directory = null; _keyHandle = key; key = null;
        }
        catch (Exception cause) { errors.Add(cause); }
        finally
        {
            foreach (var actual in new[] { key, directory, parent, volume })
                try { actual?.Dispose(); } catch (Exception cause) { errors.Add(cause); }
        }
        if (errors.Count != 0)
        {
            foreach (var actual in new[] { _keyHandle, _directory })
                try { actual?.Dispose(); } catch (Exception cause) { errors.Add(cause); }
            CryptographicOperations.ZeroMemory(_key);
            throw new AggregateException("Protected Linux credential acquisition or cleanup failed.", errors);
        }
    }
    public bool HasOriginalComposition(IAppPaths samePaths) => ReferenceEquals(_paths, samePaths);
    public Task<string?> GetAsync(string providerId, string secretName, CancellationToken cancellationToken) =>
        Run<string?>(cancellationToken, () =>
        {
            DemandOrdinarySecretName(secretName);
            var context = Context(providerId, secretName); var name = Name(context);
            SafeFileHandle? actual = null; byte[] bytes = [], plain = [];
            var errors = new List<Exception>(); string? result = null;
            try
            {
                try { actual = OpenAt(_directory, name, NonBlocking | CloseOnExec); }
                catch (FileNotFoundException) { DemandCurrent(); return null; }
                DemandPrivate(actual, directory: false); var before = ReadIdentity(actual);
                bytes = ReadBounded(actual, MaximumSecretBytes + 29);
                if (before != ReadIdentity(actual) || bytes.Length < 29 || bytes[0] != 1)
                    throw new InvalidDataException("The protected credential record is unavailable or changed.");
                plain = new byte[bytes.Length - 29];
                using var cipher = new AesGcm(_key, 16);
                cipher.Decrypt(bytes.AsSpan(1, 12), bytes.AsSpan(13, plain.Length), bytes.AsSpan(bytes.Length - 16), plain, context);
                result = new UTF8Encoding(false, true).GetString(plain); DemandCurrent();
            }
            catch (Exception cause) { errors.Add(cause); }
            finally
            {
                try { actual?.Dispose(); } catch (Exception cause) { errors.Add(cause); }
                CryptographicOperations.ZeroMemory(bytes); CryptographicOperations.ZeroMemory(plain);
            }
            if (errors.Count != 0) throw new AggregateException("Original local credential read and cleanup failed.", errors);
            return result;
        });
    public Task SetAsync(string providerId, string secretName, string secret, CancellationToken cancellationToken) =>
        Run(cancellationToken, () =>
        {
            DemandOrdinarySecretName(secretName);
            ArgumentNullException.ThrowIfNull(secret);
            if (secret.Length > MaximumSecretBytes) throw new ArgumentException("The local credential exceeds its bounded storage size.");
            var context = Context(providerId, secretName);
            var plain = new UTF8Encoding(false, true).GetBytes(secret); byte[] record = [];
            SafeFileHandle? actual = null; string? temporary = null; var errors = new List<Exception>();
            try
            {
                if (plain.Length > MaximumSecretBytes) throw new ArgumentException("The local credential exceeds its bounded storage size.");
                record = new byte[plain.Length + 29]; record[0] = 1; RandomNumberGenerator.Fill(record.AsSpan(1, 12));
                using (var cipher = new AesGcm(_key, 16))
                    cipher.Encrypt(record.AsSpan(1, 12), plain, record.AsSpan(13, plain.Length), record.AsSpan(record.Length - 16), context);
                var name = Name(context);
                // An existing record is inspected without following a symlink, not adopted.
                try { using var old = OpenAt(_directory, name, NonBlocking | CloseOnExec); DemandPrivate(old, directory: false); }
                catch (FileNotFoundException) { }
                actual = OpenAt(_directory, ".", AnonymousWrite, 0x180); DemandPrivate(actual, directory: false, anonymous: true);
                RandomAccess.Write(actual, record, 0); Flush(actual);
                temporary = ".pending-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                if (LinkAt(Fd(actual), "", Fd(_directory), temporary, 0x1000) != 0) NativeFailure();
                DemandCurrent();
                if (RenameAt(Fd(_directory), temporary, Fd(_directory), name, 0) != 0) NativeFailure();
                temporary = null; Flush(_directory); DemandCurrent();
            }
            catch (Exception cause) { errors.Add(cause); }
            finally
            {
                try { actual?.Dispose(); } catch (Exception cause) { errors.Add(cause); }
                if (temporary is not null)
                    try { if (UnlinkAt(Fd(_directory), temporary, 0) != 0 && Marshal.GetLastPInvokeError() != 2) NativeFailure(); }
                    catch (Exception cause) { errors.Add(cause); }
                CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(record);
            }
            if (errors.Count != 0) throw new AggregateException("Original local credential write and cleanup failed.", errors);
            return true;
        });
    public Task DeleteAsync(string providerId, string secretName, CancellationToken cancellationToken) =>
        Run(cancellationToken, () =>
        {
            DemandOrdinarySecretName(secretName);
            var name = Name(Context(providerId, secretName));
            try { using var actual = OpenAt(_directory, name, NonBlocking | CloseOnExec); DemandPrivate(actual, directory: false); }
            catch (FileNotFoundException) { DemandCurrent(); return true; }
            DemandCurrent(); if (UnlinkAt(Fd(_directory), name, 0) != 0) NativeFailure(); Flush(_directory); DemandCurrent(); return true;
        });
    private static void DemandOrdinarySecretName(string secretName)
    {
        if (secretName?.StartsWith(ReservedSlotPrefix, StringComparison.OrdinalIgnoreCase) == true)
            throw new UnauthorizedAccessException("The protected versioned slot namespace is reserved for its immutable custody owner.");
    }

    private static byte[] SlotContext(ProviderCredentialSlotId slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (!slot.IsCanonical()) throw new ArgumentException("An exact canonical provider slot identity and nonempty version are required.");
        return Context(slot.ProviderId, ReservedSlotPrefix + slot.Version.ToString("N"));
    }

    // The format discriminator is authenticated too. A staged record is not a legacy record,
    // and neither flipping the format nor truncating it can produce a valid retirement marker.
    private static byte[] SlotAssociatedData(byte[] context, byte format)
    {
        var associated = new byte[context.Length + 1];
        context.CopyTo(associated, 0);
        associated[^1] = format;
        return associated;
    }

    public Task<ProviderCredentialSlotCreation> CreateStagedSlotAsync(ProviderCredentialSlotId slot,
        string suppliedValue, CancellationToken cancellationToken) =>
        Run(cancellationToken, () =>
        {
            var context = SlotContext(slot);
            var name = Name(context);
            ArgumentNullException.ThrowIfNull(suppliedValue);
            if (string.IsNullOrWhiteSpace(suppliedValue) || suppliedValue.Length > MaximumSecretBytes)
                throw new ArgumentException("A nonempty bounded protected slot value is required.");
            // Existing slots are never overwritten, even if the caller supplies the same value.
            // The atomic no-replace rename below is the enforcement, not this observation.
            var prior = ObserveSlot(name, context);
            if (prior is { } format)
                return format == RetiredSlotFormat ? ProviderCredentialSlotCreation.Retired : ProviderCredentialSlotCreation.AlreadyExists;
            byte[] plain = [], record = [];
            try
            {
                try { plain = new UTF8Encoding(false, true).GetBytes(suppliedValue); }
                catch (EncoderFallbackException)
                { throw new ArgumentException("The protected slot value contains invalid text encoding."); }
                if (plain.Length == 0 || plain.Length > MaximumSecretBytes)
                    throw new ArgumentException("The protected slot value exceeds its bounded storage size.");
                record = EncodeSlot(context, StagedSlotFormat, plain);
                if (!PublishSlotRecord(name, context, record, null))
                {
                    var winner = ObserveSlot(name, context);
                    if (winner is null) throw new IOException("The original protected slot changed during creation.");
                    return winner == RetiredSlotFormat ? ProviderCredentialSlotCreation.Retired : ProviderCredentialSlotCreation.AlreadyExists;
                }
                return ProviderCredentialSlotCreation.Created;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(record);
            }
        }, onBusy: static () => ProviderCredentialSlotCreation.Busy);

    public Task<ProviderCredentialSlotLeaseResult> AcquireStagedSlotLeaseAsync(ProviderCredentialSlotId slot,
        CancellationToken cancellationToken) =>
        Run(cancellationToken, () =>
        {
            var context = SlotContext(slot);
            var name = Name(context);
            SafeFileHandle? actual = OpenSlotOrAbsent(name);
            if (actual is null) return new ProviderCredentialSlotLeaseResult(ProviderCredentialSlotAcquisition.Missing, null);
            try
            {
                if (!TrySlotLock(actual, LockShared))
                    return new ProviderCredentialSlotLeaseResult(ProviderCredentialSlotAcquisition.Busy, null);
                DemandEnforcedSlotLock(actual, name, LockExclusive);
                var before = ReadIdentity(actual);
                if (AuthenticateSlot(actual, name, context, before) == RetiredSlotFormat)
                    return new ProviderCredentialSlotLeaseResult(ProviderCredentialSlotAcquisition.Retired, null);
                var lease = new RetainedSlotLease(slot, actual);
                actual = null; // The actual shared-locked file descriptor is retained, not a boolean.
                return new ProviderCredentialSlotLeaseResult(ProviderCredentialSlotAcquisition.Acquired, lease);
            }
            finally { actual?.Dispose(); }
        }, onBusy: static () => new ProviderCredentialSlotLeaseResult(ProviderCredentialSlotAcquisition.Busy, null),
        discardUnpublished: static result => result.Lease?.Dispose());

    public Task<ProviderCredentialSlotRetirement> RetireStagedSlotAsync(ProviderCredentialSlotId slot,
        CancellationToken cancellationToken) =>
        Run(cancellationToken, () =>
        {
            var context = SlotContext(slot);
            var name = Name(context);
            using var actual = OpenSlotOrAbsent(name);
            if (actual is null) return ProviderCredentialSlotRetirement.Missing;
            // Do not block, revoke another holder, or unlink from under an admitted lease.
            if (!TrySlotLock(actual, LockExclusive)) return ProviderCredentialSlotRetirement.Busy;
            DemandEnforcedSlotLock(actual, name, LockShared);
            var before = ReadIdentity(actual);
            if (AuthenticateSlot(actual, name, context, before) == RetiredSlotFormat)
                return ProviderCredentialSlotRetirement.AlreadyRetired;
            byte[] tombstone = [];
            try
            {
                // Authenticated empty plaintext at the same exact slot path. The earlier record
                // is no longer usable, and no-repeat creation cannot reuse its version (ABA).
                // Do not claim physical erasure of all filesystem remnants.
                tombstone = EncodeSlot(context, RetiredSlotFormat, []);
                if (!PublishSlotRecord(name, context, tombstone, new SlotReplacement(actual, before)))
                    throw new IOException("The protected slot retirement did not publish.");
                return ProviderCredentialSlotRetirement.Retired;
            }
            finally { CryptographicOperations.ZeroMemory(tombstone); }
        }, onBusy: static () => ProviderCredentialSlotRetirement.Busy);

    private sealed record SlotReplacement(SafeFileHandle Original, Identity OriginalIdentity);

    private SafeFileHandle? OpenSlotOrAbsent(string name)
    {
        SafeFileHandle? actual;
        try { actual = OpenAt(_directory, name, NonBlocking | CloseOnExec); }
        catch (FileNotFoundException) { DemandCurrent(); return null; }
        try
        {
            DemandPrivate(actual, directory: false);
            DemandPath(actual, Path.Combine(_root, name));
            DemandCurrent();
            return actual;
        }
        catch { actual.Dispose(); throw; }
    }

    private byte? ObserveSlot(string name, byte[] context)
    {
        using var actual = OpenSlotOrAbsent(name);
        return actual is null ? null : AuthenticateSlot(actual, name, context, ReadIdentity(actual));
    }

    private static bool TrySlotLock(SafeFileHandle actual, int kind)
    {
        if (Flock(Fd(actual), kind | LockNonBlocking) == 0) return true;
        if (Marshal.GetLastPInvokeError() == WouldBlock) return false;
        NativeFailure();
        return false;
    }

    private void DemandEnforcedSlotLock(SafeFileHandle held, string name, int refusedKind)
    {
        // Independently open the SAME actual node and verify the opposite lock is blocked.
        // On a filesystem that does not enforce this lock the prerequisite is unavailable.
        using var probe = OpenSlotOrAbsent(name) ?? throw new IOException("The original protected slot is missing.");
        if (!ReadIdentity(held).SameFile(ReadIdentity(probe)))
            throw new IOException("The original protected slot changed during lease acquisition.");
        if (TrySlotLock(probe, refusedKind))
        {
            if (Flock(Fd(probe), LockUnlock) != 0) NativeFailure();
            throw new PlatformNotSupportedException("The filesystem did not enforce the original protected slot lease.");
        }
        DemandCurrent();
    }

    private void DemandSlotCurrent(SafeFileHandle actual, string name, Identity expected)
    {
        DemandCurrent();
        DemandPrivate(actual, directory: false);
        DemandPath(actual, Path.Combine(_root, name));
        if (ReadIdentity(actual) != expected)
            throw new IOException("The original protected slot changed during custody.");
        // Prove the pathname still names this exact descriptor, not a replaced record of the
        // same textual ID. This independent descriptor does not take or release a slot lease.
        using var current = OpenSlotOrAbsent(name) ?? throw new IOException("The original protected slot is missing.");
        if (ReadIdentity(current) != expected)
            throw new IOException("The original protected slot path no longer names the retained record.");
    }

    private byte AuthenticateSlot(SafeFileHandle actual, string name, byte[] context, Identity expected)
    {
        DemandSlotCurrent(actual, name, expected);
        byte[] bytes = [], plain = [];
        try
        {
            bytes = ReadBounded(actual, MaximumSecretBytes + 29);
            if (bytes.Length < 29 || bytes[0] is not (StagedSlotFormat or RetiredSlotFormat)
                || bytes[0] == StagedSlotFormat && bytes.Length <= 29
                || bytes[0] == RetiredSlotFormat && bytes.Length != 29)
                throw new InvalidDataException("The protected versioned slot format is unavailable or invalid.");
            var format = bytes[0];
            plain = new byte[bytes.Length - 29];
            using var cipher = new AesGcm(_key, 16);
            cipher.Decrypt(bytes.AsSpan(1, 12), bytes.AsSpan(13, plain.Length),
                bytes.AsSpan(bytes.Length - 16), plain, SlotAssociatedData(context, format));
            DemandSlotCurrent(actual, name, expected);
            // No credential value leaves this authentication operation.
            return format;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private byte[] EncodeSlot(byte[] context, byte format, byte[] plain)
    {
        var record = new byte[checked(plain.Length + 29)];
        try
        {
            record[0] = format;
            RandomNumberGenerator.Fill(record.AsSpan(1, 12));
            using var cipher = new AesGcm(_key, 16);
            cipher.Encrypt(record.AsSpan(1, 12), plain, record.AsSpan(13, plain.Length),
                record.AsSpan(record.Length - 16), SlotAssociatedData(context, format));
            return record;
        }
        catch { CryptographicOperations.ZeroMemory(record); throw; }
    }

    // Only a retained exclusively leased original can be replaced, and only by an authenticated
    // no-secret retirement marker. All other publication is native RENAME_NOREPLACE.
    private bool PublishSlotRecord(string name, byte[] context, byte[] record, SlotReplacement? replacement)
    {
        SafeFileHandle? anonymous = null;
        string? temporary = null;
        var errors = new List<Exception>();
        var published = false;
        try
        {
            if (replacement is not null && record[0] != RetiredSlotFormat
                || replacement is null && record[0] != StagedSlotFormat)
                throw new InvalidOperationException("A protected slot is immutable except for exact retirement.");
            anonymous = OpenAt(_directory, ".", AnonymousWrite, 0x180);
            DemandPrivate(anonymous, directory: false, anonymous: true);
            RandomAccess.Write(anonymous, record, 0);
            Flush(anonymous);
            var candidate = ".pending-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            if (LinkAt(Fd(anonymous), "", Fd(_directory), candidate, 0x1000) != 0) NativeFailure();
            temporary = candidate; // Only clean up a link that this exact operation created.
            DemandCurrent();
            using (var linked = OpenAt(_directory, temporary, NonBlocking | CloseOnExec))
            {
                DemandPrivate(linked, directory: false);
                DemandPath(linked, Path.Combine(_root, temporary));
                if (!ReadIdentity(linked).SameFile(ReadIdentity(anonymous)))
                    throw new IOException("The original protected slot staging link changed.");
            }
            if (replacement is not null)
                DemandSlotCurrent(replacement.Original, name, replacement.OriginalIdentity);
            if (RenameAt(Fd(_directory), temporary, Fd(_directory), name, replacement is null ? RenameNoReplace : 0) != 0)
            {
                if (replacement is not null || Marshal.GetLastPInvokeError() != AlreadyExists) NativeFailure();
            }
            else
            {
                temporary = null;
                Flush(_directory);
                using var observed = OpenSlotOrAbsent(name) ?? throw new IOException("The published protected slot is missing.");
                var identity = ReadIdentity(observed);
                if (!identity.SameFile(ReadIdentity(anonymous))
                    || AuthenticateSlot(observed, name, context, identity) != record[0])
                    throw new IOException("The exact published protected slot could not be acknowledged.");
                DemandCurrent();
                published = true;
            }
        }
        catch (Exception cause) { errors.Add(cause); }
        finally
        {
            if (temporary is not null)
                try
                {
                    DemandCurrent();
                    using var linked = OpenAt(_directory, temporary, NonBlocking | CloseOnExec);
                    DemandPrivate(linked, directory: false);
                    DemandPath(linked, Path.Combine(_root, temporary));
                    if (anonymous is null || !ReadIdentity(linked).SameFile(ReadIdentity(anonymous)))
                        throw new IOException("The original protected slot staging link changed before cleanup.");
                    if (UnlinkAt(Fd(_directory), temporary, 0) != 0) NativeFailure();
                    Flush(_directory);
                }
                catch (FileNotFoundException) { } // No existing link to remove.
                catch (Exception cause) { errors.Add(cause); }
            try { anonymous?.Dispose(); } catch (Exception cause) { errors.Add(cause); }
        }
        if (errors.Count != 0) throw new AggregateException("Protected versioned slot publication or cleanup failed.", errors);
        return published;
    }

    private sealed class RetainedSlotLease(ProviderCredentialSlotId slot, SafeFileHandle descriptor) : IProviderCredentialSlotLease
    {
        private SafeFileHandle? _descriptor = descriptor;
        public ProviderCredentialSlotId Slot { get; } = slot;
        public void Dispose()
        {
            var actual = Interlocked.Exchange(ref _descriptor, null);
            if (actual is null) return;
            try { if (Flock(Fd(actual), LockUnlock) != 0) NativeFailure(); }
            finally { actual.Dispose(); }
        }
    }

    private Task<T> Run<T>(CancellationToken token, Func<T> finite, Func<T>? onBusy = null,
        Action<T>? discardUnpublished = null)
    {
        lock (_gate)
        {
            if (token.IsCancellationRequested) return Task.FromCanceled<T>(token);
            var errors = new List<Exception>();
            var locked = false; var produced = false; T result = default!;
            try
            {
                DemandCurrent();
                if (Flock(Fd(_keyHandle), LockExclusive | LockNonBlocking) != 0)
                {
                    if (onBusy is null || Marshal.GetLastPInvokeError() != WouldBlock) NativeFailure();
                    result = onBusy!();
                }
                else
                {
                    locked = true;
                    DemandCurrent();
                    result = finite();
                }
                produced = true;
            }
            catch (Exception cause) { errors.Add(cause); }
            finally
            {
                if (locked) try { if (Flock(Fd(_keyHandle), LockUnlock) != 0) NativeFailure(); } catch (Exception cause) { errors.Add(cause); }
            }
            // Especially for a newly acquired retained descriptor: publication happens only
            // after successful finite global-lock settlement; failed settlement must release it.
            if (errors.Count != 0 && produced && discardUnpublished is not null)
                try { discardUnpublished(result); } catch (Exception cause) { errors.Add(cause); }
            return errors.Count == 0 ? Task.FromResult(result) : Task.FromException<T>(new AggregateException("Protected local credential operation failed.", errors));
        }
    }
    private void DemandCurrent()
    {
        if (_closed) throw new ObjectDisposedException(nameof(LinuxProviderSecretStore));
        if (EffectiveUid() != _uid) throw new UnauthorizedAccessException("The local credential operating-system principal changed.");
        DemandPrivate(_directory, directory: true); DemandPath(_directory, _root);
        if (!ReadIdentity(_directory).SameFile(_directoryIdentity)) throw new IOException("The protected local credential root changed.");
        DemandPrivate(_keyHandle, directory: false); DemandPath(_keyHandle, Path.Combine(_root, ".key"));
        if (ReadIdentity(_keyHandle) != _keyIdentity) throw new IOException("The protected local credential key changed.");
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return; _closed = true; var errors = new List<Exception>();
            foreach (var actual in new[] { _keyHandle, _directory })
                try { actual.Dispose(); } catch (Exception cause) { errors.Add(cause); }
            CryptographicOperations.ZeroMemory(_key);
            if (errors.Count != 0) throw new AggregateException("Original Linux credential owner cleanup failed.", errors);
        }
    }
    private SafeFileHandle OpenOrCreateKey(SafeFileHandle directory)
    {
        try { return OpenAt(directory, ".key", CloseOnExec | NonBlocking); }
        catch (FileNotFoundException) { }
        if (Directory.EnumerateFileSystemEntries("/proc/self/fd/" + Fd(directory)).Take(1).Any())
            throw new InvalidDataException("A missing private credential key with existing state requires explicit recovery; no new key is minted.");
        using var candidate = OpenAt(directory, ".", AnonymousWrite, 0x180);
        DemandPrivate(candidate, directory: false, anonymous: true); var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            RandomAccess.Write(candidate, key, 0); Flush(candidate);
            if (LinkAt(Fd(candidate), "", Fd(directory), ".key", 0x1000) != 0 && Marshal.GetLastPInvokeError() != 17) NativeFailure();
            Flush(directory); return OpenAt(directory, ".key", CloseOnExec | NonBlocking);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static byte[] Context(string provider, string name)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(name) || provider.Length > 512 || name.Length > 512 || provider.Contains('\0') || name.Contains('\0'))
            throw new ArgumentException("Bounded provider and credential names are required.");
        return new UTF8Encoding(false, true).GetBytes(provider + "\0" + name);
    }
    private static string Name(byte[] context) => Convert.ToHexString(SHA256.HashData(context)).ToLowerInvariant() + ".credential";
    private static byte[] ReadBounded(SafeFileHandle file, int limit)
    {
        var size = ReadIdentity(file).Size;
        if (size > (ulong)limit) throw new InvalidDataException("The private credential file exceeds its bounded size.");
        var bytes = new byte[(int)size]; var at = 0;
        while (at < bytes.Length) { var count = RandomAccess.Read(file, bytes.AsSpan(at), at); if (count == 0) throw new EndOfStreamException("The private credential read was incomplete."); at += count; }
        return bytes;
    }
    private void DemandPrivate(SafeFileHandle actual, bool directory, bool anonymous = false)
    {
        var value = ReadIdentity(actual);
        if (value.Uid != _uid || (value.Mode & 0x3f) != 0 || (value.Mode & 0xe00) != 0 ||
            (value.Mode & 0xf000) != (directory ? 0x4000 : 0x8000) || (!directory && value.Links != (anonymous ? 0U : 1U)))
            throw new UnauthorizedAccessException("Actual euid-owned private directory/regular-file custody is required; insecure existing state is not adopted.");
    }
    private readonly record struct Identity(ulong Inode, uint DeviceMajor, uint DeviceMinor, ulong Mount, uint Uid, ushort Mode, uint Links, ulong Size, long Modified, uint ModifiedNanos, long Changed, uint ChangedNanos)
    {
        internal bool SameFile(Identity other) => Inode == other.Inode && DeviceMajor == other.DeviceMajor && DeviceMinor == other.DeviceMinor && Mount == other.Mount;
    }
    private static Identity ReadIdentity(SafeFileHandle actual)
    {
        var bytes = new byte[256]; if (Statx(Fd(actual), "", 0x1000, 0x7ff | 0x1000, bytes) != 0) NativeFailure();
        if ((BitConverter.ToUInt32(bytes, 0) & 0x3cf) != 0x3cf) throw new PlatformNotSupportedException("The kernel omitted required private file observations.");
        return new(BitConverter.ToUInt64(bytes, 32), BitConverter.ToUInt32(bytes, 136), BitConverter.ToUInt32(bytes, 140), BitConverter.ToUInt64(bytes, 144),
            BitConverter.ToUInt32(bytes, 20), BitConverter.ToUInt16(bytes, 28), BitConverter.ToUInt32(bytes, 16), BitConverter.ToUInt64(bytes, 40),
            BitConverter.ToInt64(bytes, 112), BitConverter.ToUInt32(bytes, 120), BitConverter.ToInt64(bytes, 96), BitConverter.ToUInt32(bytes, 104));
    }
    [StructLayout(LayoutKind.Sequential)] private struct OpenHow { public ulong Flags, Mode, Resolve; }
    private static SafeFileHandle OpenAt(SafeFileHandle parent, string relative, ulong flags, ulong mode = 0, bool beneath = true)
    {
        var how = new OpenHow { Flags = flags, Mode = mode, Resolve = 0x6UL | (beneath ? 8UL : 0) };
        var fd = OpenAt2(437, Fd(parent), relative, ref how, 24);
        if (fd >= 0) return new((IntPtr)fd, true);
        var error = Marshal.GetLastPInvokeError(); if (error == 2) throw new FileNotFoundException("The private credential component is absent.");
        if (error is 38 or 22 or 95) throw new PlatformNotSupportedException("The kernel/filesystem lacks the required private credential operation.");
        if (error is 18 or 40) throw new UnauthorizedAccessException("A private credential component is a symlink or escapes the original root.");
        throw new Win32Exception(error, "The private credential descriptor could not be opened.");
    }
    private static SafeFileHandle Wrap(int fd) { if (fd < 0) NativeFailure(); return new((IntPtr)fd, true); }
    private static int Fd(SafeFileHandle file) { if (file.IsClosed || file.IsInvalid) throw new ObjectDisposedException("private credential descriptor"); return file.DangerousGetHandle().ToInt32(); }
    private static void Flush(SafeFileHandle file) { if (Fsync(Fd(file)) != 0) NativeFailure(); }
    private static void NativeFailure() => throw new Win32Exception(Marshal.GetLastPInvokeError(), "The original private credential filesystem operation failed.");
    private static void DemandPath(SafeFileHandle file, string expected)
    {
        var buffer = new byte[32769]; var length = ReadLink("/proc/self/fd/" + Fd(file), buffer, (ulong)buffer.Length);
        if (length < 0) NativeFailure();
        if (length >= buffer.Length || Encoding.UTF8.GetString(buffer, 0, checked((int)length)) != expected)
            throw new UnauthorizedAccessException("The original private credential path was replaced or removed.");
    }
    [DllImport("libc", EntryPoint = "geteuid")] private static extern uint EffectiveUid();
    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ulong flags, uint mode);
    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)] private static extern long OpenAt2(long number, int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref OpenHow how, ulong size);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)] private static extern int Statx(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] bytes);
    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)] private static extern int MkdirAt(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", EntryPoint = "readlink", SetLastError = true)] private static extern long ReadLink([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] bytes, ulong size);
    [DllImport("libc", EntryPoint = "linkat", SetLastError = true)] private static extern int LinkAt(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, int flags);
    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)] private static extern int RenameAt(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);
    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)] private static extern int UnlinkAt(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)] private static extern int Fsync(int fd);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)] private static extern int Flock(int fd, int operation);
}
