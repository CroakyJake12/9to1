using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using HavenOS.Home.Core;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    /// <summary>Root composes this SAME kernel owner with the actual Home read-admission issuer
    /// and Files selection source. No source content is read before their original validation.
    /// Physical selection requires the maintained Linux or Windows retained native boundary;
    /// missing native capability refuses before capture, while ordinary tools remain intact.</summary>
    public IDeveloperProjectOriginalPhysicalCaptureSource CreateOriginalDeveloperCaptureSource(
        IDeveloperProjectOriginalReadAdmissionSource originalReadAdmissionSource,
        Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> configuredOriginalSelections)
    {
        var source = new DeveloperCaptureSource(originalReadAdmissionSource, configuredOriginalSelections);
        return source;
    }

    /// <summary>Additive actual setup-issuer composition; the original read-only factory's
    /// CLR signature and behavior remain available. Missing setup composition refuses only
    /// the new existing-directory setup observation; it never enables mutations.</summary>
    public IDeveloperProjectOriginalPhysicalCaptureSource CreateOriginalDeveloperCaptureSource(
        IDeveloperProjectOriginalReadAdmissionSource originalReadAdmissionSource,
        Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> configuredOriginalSelections,
        Func<IDeveloperProjectOriginalSetupPermissionSource> configuredOriginalSetupPermissions)
    {
        var source = new DeveloperCaptureSource(originalReadAdmissionSource, configuredOriginalSelections, configuredOriginalSetupPermissions);
        source.BindOriginalService(this);
        return source;
    }

    /// <summary>The manual (no-AI) source-edit composition also supplies the SAME Home WRITE
    /// admission issuer, so the kernel can revalidate both the READ and EDIT admissions and apply
    /// the reviewed replacement through the shared atomic engine. Missing composition refuses edits;
    /// it never enables any mutation.</summary>
    public IDeveloperProjectOriginalPhysicalCaptureSource CreateOriginalDeveloperCaptureSource(
        IDeveloperProjectOriginalReadAdmissionSource originalReadAdmissionSource,
        Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> configuredOriginalSelections,
        Func<IDeveloperProjectOriginalSetupPermissionSource> configuredOriginalSetupPermissions,
        IDeveloperProjectOriginalEditAdmissionSource configuredOriginalEditAdmissions)
    {
        var source = new DeveloperCaptureSource(originalReadAdmissionSource, configuredOriginalSelections,
            configuredOriginalSetupPermissions, configuredOriginalEditAdmissions);
        source.BindOriginalService(this);
        return source;
    }

    private sealed partial class DeveloperCaptureSource(
        IDeveloperProjectOriginalReadAdmissionSource admissions,
        Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> selections,
        Func<IDeveloperProjectOriginalSetupPermissionSource>? setupPermissions) : IDeveloperProjectOriginalPhysicalCaptureSource
    {
        private readonly AsyncLocal<Original?> _executing = new();
        [ThreadStatic] private static Dictionary<DeveloperCaptureSource, int>? _physicalSources;
        private readonly object _gate = new();
        private readonly HashSet<PhysicalSelection> _issued = [];
        private readonly HashSet<Capture> _captures = [];
        private readonly HashSet<CapturedCreatePin> _createPins = [];
        private readonly HashSet<CapturedGamesHudPrelude> _hudPreludes = [];
        private bool _retiring;
        private Task? _close;
        private readonly IDeveloperProjectOriginalEditAdmissionSource? _edits;
        private WorkspaceToolService? _service;
        internal void BindOriginalService(WorkspaceToolService service) => _service = service ?? throw new ArgumentNullException(nameof(service));

        public IDeveloperOriginalRegisteredProjectNativeSource CreateOriginalRegisteredProjectNativeSource(
            Func<IDeveloperOriginalRegisteredProjectSelectionSource> sameSelections,
            IDeveloperProjectOriginalWorkspaceMetadataStore sameConfiguredStore)
        {
            // Bind the metadata supplier to this physical kernel's SAME configured Files issuer.
            // A foreign source must not pair a genuine project's READ with another descriptor/store.
            IDeveloperOriginalRegisteredProjectSelectionSource Configured()
            {
                var actual = selections() as IDeveloperOriginalRegisteredProjectSelectionSource
                    ?? throw new NotSupportedException("The SAME configured Files issuer has no registered saved-project capability.");
                if (!ReferenceEquals(sameSelections(), actual))
                    throw new UnauthorizedAccessException("The registered metadata source is not this kernel's SAME configured Files issuer.");
                return actual;
            }
            return (_service ?? throw new NotSupportedException("The SAME source kernel has no configured service owner."))
                .CreateOriginalRegisteredProjectNativeSource(Configured, admissions, sameConfiguredStore);
        }

        internal DeveloperCaptureSource(IDeveloperProjectOriginalReadAdmissionSource reads,
            Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> selections,
            Func<IDeveloperProjectOriginalSetupPermissionSource>? setupPermissions,
            IDeveloperProjectOriginalEditAdmissionSource? edits)
            : this(reads, selections, setupPermissions)
            => _edits = edits;
        private sealed class Original(PhysicalSelection owner, Original? parent)
        {
            public PhysicalSelection Owner => owner;
            public Original? Parent => parent;
            public Task Driver = null!;
            public readonly List<Task> Sources = [];
            public bool Live;
            public bool Healthy;
        }

        private sealed class PhysicalSelection(DeveloperCaptureSource issuer, string configuredRoot, string projectRoot)
            : IDeveloperProjectOriginalPhysicalSelection
        {
            public DeveloperCaptureSource Issuer => issuer;
            public string OriginalProjectRoot => projectRoot;
            public string? OriginalStableDirectoryIdentity { get; set; }
            public string ConfiguredRoot => configuredRoot;
            public OriginalLinuxPathLease Root = null!;
            public DeveloperWindowsRootLease? WindowsRoot;
            public SafeFileHandle Project = null!;
            public LinuxIdentity ProjectIdentity;
            public DeveloperWindowsIdentity? WindowsProjectIdentity;
            public readonly HashSet<Original> Originals = [];
            public readonly List<Task> OriginalCleanupTasks = [];
            public Task? Close;
            public bool Sealed;
            public bool CaptureAttempted;
            public RootRead? RootReadWitness;
            public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
            public Task CloseAndDrainAsync() => issuer.Close(this);
        }
        private sealed class Capture(DeveloperCaptureSource issuer, PhysicalSelection physical,
            IDeveloperProjectOriginalReadSelection logical, ImmutableArray<string> folders,
            ImmutableArray<DeveloperProjectCapturedSourceFile> files, IReadOnlyList<HeldFile> held, bool selectedEditOnly = false)
            : IDeveloperProjectOriginalExistingSourceCapture
        {
            public DeveloperCaptureSource Issuer => issuer;
            public PhysicalSelection Physical => physical;
            public IDeveloperProjectOriginalReadSelection Logical => logical;
            public IReadOnlyList<HeldFile> Held => held;
            public bool SelectedEditOnly => selectedEditOnly;
            public bool Closed;
            public string OriginalCaptureReference { get; } = (selectedEditOnly ? "dev-source-edit-file:" : "dev-source-capture:") + Guid.NewGuid().ToString("D");
            public string OriginalCaptureDigest { get; } = Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new { projectRoot = physical.OriginalProjectRoot, folders, files }))).ToLowerInvariant();
            public ImmutableArray<string> OriginalFolderPaths => folders;
            public ImmutableArray<DeveloperProjectCapturedSourceFile> OriginalFiles => files;
            public string OriginalExistingProjectRoot => physical.OriginalProjectRoot;
        }
        private static bool SafeLeaf(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255 &&
            value is not ("." or "..") && !value.Any(c => c is '/' or '\\' or ':' || char.IsControl(c));
        private sealed record HeldFile(string RelativePath, FileStream OriginalStream, SafeFileHandle OriginalHandle, LinuxIdentity Identity,
            DeveloperWindowsIdentity? WindowsIdentity = null);

        public void DemandExternalOriginalJoin()
        {
            if (_physicalSources?.ContainsKey(this) == true)
                throw new InvalidOperationException("An original source callback cannot join its kernel capture owner.");
            for (var actual = _executing.Value; actual is not null; actual = actual.Parent)
                if (Volatile.Read(ref actual.Live)) throw new InvalidOperationException("A live original capture cannot join its own retirement.");
            if (admissions is not IDeveloperProjectOriginalReadAdmissionJoinGuard homeGuard)
                throw new InvalidOperationException("The genuine Home read-owner join guard is unavailable.");
            Invoke(() => { homeGuard.DemandExternalOriginalReadAdmissionJoin(); selections().DemandExternalOriginalReadSelectionJoin(); return true; });
            DemandOriginalDirectoryDependencies();
            DemandOriginalWorkspaceMetadataDependencies();
            DemandOriginalSavedRootDependencies();
        }
        private T Invoke<T>(Func<T> source)
        {
            if (_savedRootParentSource.Value is { } parent) return parent.Invoke(source);
            var depths = _physicalSources ??= []; depths.TryGetValue(this, out var old); depths[this] = old + 1;
            try { return source(); }
            catch (OperationCanceledException cause) { throw new AggregateException("Synchronous kernel/source fault returned no canceled original Task.", cause); }
            finally { if (old == 0) depths.Remove(this); else depths[this] = old; }
        }
        private PhysicalSelection Require(IDeveloperProjectOriginalPhysicalSelection actual)
        {
            if (actual is not PhysicalSelection original || !ReferenceEquals(original.Issuer, this)) throw new UnauthorizedAccessException("Foreign physical selection.");
            lock (_gate) if (!_issued.Contains(original) || original.Sealed) throw new UnauthorizedAccessException("Original physical selection retired.");
            return original;
        }
        public bool IsIssuedOriginalSelection(IDeveloperProjectOriginalPhysicalSelection actual)
        { lock (_gate) return actual is PhysicalSelection original && ReferenceEquals(original.Issuer, this) && _issued.Contains(original) && !original.Sealed; }
        private void Retain(PhysicalSelection owner, Task actual)
        {
            var original = _executing.Value;
            if (original is null || !ReferenceEquals(original.Owner, owner)) throw new InvalidOperationException("No actual source original owns this returned Task.");
            lock (_gate) original.Sources.Add(actual);
            _savedRootParentSource.Value?.Retain(actual);
        }
        private Task<T> Start<T>(PhysicalSelection original, Func<Task<T>> body, Action<Original, Task<T>>? publishOriginalMetadata = null)
        {
            TaskCompletionSource start; Task<T> actual;
            lock (_gate)
            {
                if (_retiring || original.Sealed) throw new UnauthorizedAccessException("Original physical selection retired before admission.");
                original.Originals.RemoveWhere(value => value.Healthy && value.Driver.IsCompletedSuccessfully);
                if (original.Originals.Count >= 128) throw new InvalidOperationException("Unresolved kernel source originals are full.");
                var marker = new Original(original, _executing.Value);
                start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                actual = Run(start.Task, marker, body); marker.Driver = actual; original.Originals.Add(marker);
                // Private metadata-only assignment, before the start gate; no domain/source
                // callback executes here. Actual whole driver identity is visible to close.
                publishOriginalMetadata?.Invoke(marker, actual);
            }
            start.TrySetResult(); return actual;
        }
        private async Task<T> Run<T>(Task start, Original marker, Func<Task<T>> body)
        {
            await start.ConfigureAwait(false); var previous = _executing.Value;
            _executing.Value = marker; Volatile.Write(ref marker.Live, true);
            Task<T>? actual = null; var errors = new List<Exception>(); T value = default!;
            try
            {
                try { actual = Invoke(body); Retain(marker.Owner, actual); value = await actual.ConfigureAwait(false); }
                catch (Exception error) { AddOriginalErrors(errors, actual, error); }
                Task[] sources; lock (_gate) sources = marker.Sources.ToArray();
                foreach (var source in sources)
                    try { await source.ConfigureAwait(false); }
                    catch (Exception error) { AddOriginalErrors(errors, source, error); }
                if (actual?.IsCanceled == true && errors.Count != 0 && errors.All(error => error is OperationCanceledException))
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
                ThrowOriginalErrors(errors);
                marker.Healthy = true; return value;
            }
            finally { Volatile.Write(ref marker.Live, false); _executing.Value = previous; }
        }
        private async Task<T> Observe<T>(PhysicalSelection original, Func<Task<T>> source)
        {
            var actual = Invoke(source); Retain(original, actual);
            try { return await actual.ConfigureAwait(false); }
            catch (Exception) when (actual.IsFaulted) { throw actual.Exception!; }
        }
        private async Task Observe(PhysicalSelection original, Func<Task> source)
        {
            var actual = Invoke(source); Retain(original, actual);
            try { await actual.ConfigureAwait(false); }
            catch (Exception) when (actual.IsFaulted) { throw actual.Exception!; }
        }
        private async Task<T> ObserveRead<T>(PhysicalSelection original, IDeveloperProjectOriginalReadAdmission admission,
            Func<Task<T>> source, CancellationToken token)
        {
            Task<T>? actual = null; T value = default!; var errors = new List<Exception>();
            try { _ = Invoke(() => admission.RunOriginalRead(() =>
                { actual = source(); Retain(original, actual); return actual; }, token)); }
            catch (Exception error) { AddOriginalErrors(errors, null, error); }
            if (actual is not null)
                try { value = await actual.ConfigureAwait(false); }
                catch (Exception error) { AddOriginalErrors(errors, actual, error); }
            ThrowOriginalErrors(errors, actual?.IsCanceled == true && errors.Count == 1);
            return value;
        }
        public Task<IDeveloperProjectOriginalPhysicalSelection> OpenOriginalSelectionAsync(string configuredRoot, string selectedRoot, CancellationToken token)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Original developer source capture requires a supported retained native kernel boundary.");
            configuredRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot));
            selectedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedRoot));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(selectedRoot, configuredRoot, comparison) || !IsWithinRoot(configuredRoot, selectedRoot, comparison))
                throw new UnauthorizedAccessException("Select an existing project strictly beneath the genuine Files root.");
            PhysicalSelection original;
            lock (_gate)
            {
                if (_retiring) throw new InvalidOperationException("Original source capture owner is retiring.");
                if (_issued.Count >= 128) throw new InvalidOperationException("Original physical selection custody is full; no root was opened.");
                original = new(this, configuredRoot, selectedRoot); _issued.Add(original);
            }
            return Start<IDeveloperProjectOriginalPhysicalSelection>(original, () =>
            {
                token.ThrowIfCancellationRequested();
                if (OperatingSystem.IsWindows())
                {
                    original.WindowsRoot = Invoke(() => new DeveloperWindowsRootLease(configuredRoot));
                    original.Project = Invoke(() => original.WindowsRoot.OpenDirectory(selectedRoot));
                    original.WindowsProjectIdentity = Invoke(() => ReadDeveloperWindowsIdentity(original.Project));
                    DemandCurrent(original); return Task.FromResult<IDeveloperProjectOriginalPhysicalSelection>(original);
                }
                original.Root = Invoke(() => new OriginalLinuxPathLease(configuredRoot));
                original.Project = Invoke(() => original.Root.OpenDirectory(selectedRoot));
                original.ProjectIdentity = Invoke(() => ReadLinuxIdentity(original.Project));
                original.OriginalStableDirectoryIdentity = Invoke(() => TryReadLinuxDirectoryTrustIdentity(original.Project));
                DemandCurrent(original); return Task.FromResult<IDeveloperProjectOriginalPhysicalSelection>(original);
            });
        }
        private void DemandCurrent(PhysicalSelection original)
        {
            if (original.Sealed) throw new UnauthorizedAccessException("Original developer root retired.");
            if (original.WindowsRoot is { } windows)
            {
                windows.DemandCurrent(); DemandDeveloperWindowsPath(original.Project, original.OriginalProjectRoot, true);
                if (original.WindowsProjectIdentity is not { } identity || !ReadDeveloperWindowsIdentity(original.Project).SameFile(identity))
                    throw new UnauthorizedAccessException("Original Windows project directory changed.");
                return;
            }
            original.Root.DemandCurrent(); DemandLinuxDescriptorPath(original.Project, original.OriginalProjectRoot);
            if (!ReadLinuxIdentity(original.Project).SameFile(original.ProjectIdentity)) throw new UnauthorizedAccessException("Original project directory changed.");
        }
        public Task RevalidateOriginalSelectionAsync(IDeveloperProjectOriginalPhysicalSelection actual, CancellationToken token)
        { var original = Require(actual); return Start(original, () => { token.ThrowIfCancellationRequested(); Invoke(() => { DemandCurrent(original); return true; }); return Task.FromResult(true); }); }

        public Task<IDeveloperProjectOriginalExistingSourceCapture> CaptureOriginalAsync(IDeveloperProjectOriginalPhysicalSelection actual,
            IDeveloperProjectOriginalReadSelection logical, IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
        {
            var original = Require(actual);
            return Start<IDeveloperProjectOriginalExistingSourceCapture>(original, async () =>
            {
                var configured = Invoke(selections);
                if (!Invoke(() => configured.IsIssuedOriginalPhysicalBinding(logical, actual))) throw new UnauthorizedAccessException("Logical selection does not own this original kernel root.");
                await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
                lock (_gate)
                {
                    if (original.CaptureAttempted) throw new InvalidOperationException("This actual source selection already attempted a manifest; inspect its original outcome, never silently repeat it.");
                    original.CaptureAttempted = true;
                }
                var folders = new List<string>(); var files = new List<DeveloperProjectCapturedSourceFile>(); var held = new List<HeldFile>();
                long total = 0; var errors = new List<Exception>();
                try
                {
                    if (original.WindowsRoot is not null)
                        await Observe(original, () => VisitWindows(original, logical, admission, folders, files, held, token)).ConfigureAwait(false);
                    else await Observe(original, () => Visit(original.OriginalProjectRoot, "", 0)).ConfigureAwait(false);
                    // An exact empty manifest is a valid observation of an existing project
                    // directory. The Home setup model still restricts zero-file registration
                    // to RegisterExisting; this capture grants no setup or file-write authority.
                    await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
                    Invoke(() => { DemandCurrent(original); return true; });
                    var capture = new Capture(this, original, logical, folders.ToImmutableArray(), files.ToImmutableArray(), held.ToArray());
                    lock (_gate) _captures.Add(capture);
                    return capture;
                }
                catch (Exception error) { AddOriginalErrors(errors, null, error); }
                foreach (var file in held)
                {
                    Task? close = null;
                    try { close = Invoke(() => file.OriginalStream.DisposeAsync().AsTask()); Retain(original, close); await close.ConfigureAwait(false); }
                    catch (Exception error) { AddOriginalErrors(errors, close, error); }
                }
                ThrowOriginalErrors(errors); throw new InvalidOperationException("No original source capture was produced.");

                async Task Visit(string path, string relative, int depth)
                {
                    SafeFileHandle? directory = null; IEnumerator<string>? enumerator = null;
                    var originalCauses = new List<Exception>();
                    try
                    {
                        token.ThrowIfCancellationRequested(); if (depth > 10) throw new InvalidOperationException("Original source folder depth exceeds 10; incomplete capture refused.");
                        await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
                        directory = Invoke(() => admission.RunOriginalRead(() => original.Root.OpenDirectory(path), token));
                        var directoryIdentity = Invoke(() => ReadLinuxIdentity(directory));
                        // The directory enumeration is anchored to the SAME retained descriptor.
                        var anchored = $"/proc/{Environment.ProcessId}/fd/{LinuxDescriptor(directory)}";
                        enumerator = Invoke(() => admission.RunOriginalRead(() => Directory.EnumerateFileSystemEntries(anchored).GetEnumerator(), token));
                        var names = new List<string>();
                        while (Invoke(() => admission.RunOriginalRead(enumerator.MoveNext, token)))
                        {
                            var name = Invoke(() => admission.RunOriginalRead(() => Path.GetFileName(enumerator.Current), token));
                            if (!SafeLeaf(name)) throw new InvalidDataException("Unsupported original source entry name; no partial manifest was returned.");
                            if (names.Count >= 128) throw new InvalidOperationException("Original directory scan exceeds the bounded source limit; incomplete capture refused.");
                            names.Add(name);
                        }
                        foreach (var name in names.Order(StringComparer.Ordinal))
                        {
                            var child = Path.Combine(path, name); var childRelative = relative.Length == 0 ? name : relative + "/" + name;
                            SafeFileHandle? candidate = null; FileStream? stream = null;
                            try
                            {
                                // O_PATH never blocks on a FIFO. Kind is observed before opening content.
                                candidate = Invoke(() => admission.RunOriginalRead(() => OpenLinuxAt(directory, name, LinuxPath | LinuxCloseOnExec), token));
                                var identity = Invoke(() => ReadLinuxIdentity(candidate));
                                if (identity.IsDirectory)
                                {
                                    if (folders.Count >= DeveloperProjectSetupIntent.MaximumFolders) throw new InvalidOperationException("Original source folder count exceeded; incomplete capture refused.");
                                    folders.Add(childRelative); await Observe(original, () => Visit(child, childRelative, depth + 1)).ConfigureAwait(false); continue;
                                }
                                if (!identity.IsRegular || identity.Links != 1) throw new UnauthorizedAccessException("Original source entry is not an unaliased regular file.");
                                if (files.Count >= DeveloperProjectSetupIntent.MaximumFiles || identity.Size > (ulong)DeveloperProjectSetupIntent.MaximumFileBytes)
                                    throw new InvalidOperationException("Original source file limit exceeded; incomplete capture refused.");
                                var originalIdentity = identity;
                                candidate.Dispose(); candidate = Invoke(() => admission.RunOriginalRead(() => original.Root.OpenRead(child), token));
                                identity = Invoke(() => ReadLinuxIdentity(candidate));
                                if (!identity.SameReadVersion(originalIdentity)) throw new IOException("Original source changed before its content read.");
                                stream = Invoke(() => new FileStream(candidate, FileAccess.Read, 4096, isAsync: false));
                                held.Add(new(childRelative, stream, candidate, identity));
                                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[16384]; long bytes = 0;
                                while (true)
                                {
                                    await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
                                    var count = await ObserveRead(original, admission, () => stream.ReadAsync(buffer.AsMemory(), token).AsTask(), token).ConfigureAwait(false);
                                    if (count == 0) break; bytes += count; total += count;
                                    if (bytes > DeveloperProjectSetupIntent.MaximumFileBytes || total > DeveloperProjectSetupIntent.MaximumTotalBytes)
                                        throw new InvalidOperationException("Original source byte limit exceeded; incomplete capture refused.");
                                    hash.AppendData(buffer, 0, count);
                                }
                                var after = Invoke(() => ReadLinuxIdentity(candidate));
                                Invoke(() => { DemandCurrent(original); DemandLinuxDescriptorPath(candidate, child); return true; });
                                if (!identity.SameReadVersion(after) || (ulong)bytes != after.Size) throw new IOException("Original source file changed during capture.");
                                files.Add(new(childRelative, bytes, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), "dev-source-file:" + Guid.NewGuid().ToString("D")));
                                stream = null; candidate = null; // exact stream/handle retained by capture until independent close
                            }
                            finally { if (stream is not null && !held.Any(item => ReferenceEquals(item.OriginalStream, stream))) stream.Dispose(); if (candidate is not null && !held.Any(item => ReferenceEquals(item.OriginalHandle, candidate))) candidate.Dispose(); }
                        }
                        Invoke(() => { DemandCurrent(original); DemandLinuxDescriptorPath(directory, path); return true; });
                        if (!ReadLinuxIdentity(directory).SameReadVersion(directoryIdentity)) throw new IOException("Original source directory changed during enumeration.");
                    }
                    catch (Exception error) { AddOriginalErrors(originalCauses, null, error); }
                    finally
                    {
                        try { Invoke(() => { enumerator?.Dispose(); return true; }); } catch (Exception error) { AddOriginalErrors(originalCauses, null, error); }
                        try { Invoke(() => { directory?.Dispose(); return true; }); } catch (Exception error) { AddOriginalErrors(originalCauses, null, error); }
                    }
                    if (originalCauses.Count != 0 && originalCauses.All(error => error is OperationCanceledException))
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(originalCauses[0]).Throw();
                    ThrowOriginalErrors(originalCauses);
                }
            });
        }
        public bool IsIssuedOriginalCapture(IDeveloperProjectOriginalSourceCapture value, IDeveloperProjectOriginalPhysicalSelection physical, IDeveloperProjectOriginalReadSelection logical)
            => value is Capture { SelectedEditOnly: false } actual && IsIssuedNativeCapture(actual, physical, logical);

        private bool IsIssuedNativeCapture(Capture actual, IDeveloperProjectOriginalPhysicalSelection physical,
            IDeveloperProjectOriginalReadSelection logical)
        { lock (_gate) return ReferenceEquals(actual.Issuer, this) && _captures.Contains(actual) && !actual.Closed &&
            ReferenceEquals(actual.Physical, physical) && ReferenceEquals(actual.Logical, logical) && !actual.Physical.Sealed; }
        public Task RevalidateOriginalCaptureAsync(IDeveloperProjectOriginalSourceCapture value, CancellationToken token)
        {
            if (value is not Capture actual || !IsIssuedNativeCapture(actual, actual.Physical, actual.Logical)) throw new UnauthorizedAccessException("Foreign or retired original capture.");
            return Start(actual.Physical, () =>
            {
                token.ThrowIfCancellationRequested(); Invoke(() =>
                {
                    DemandCurrent(actual.Physical);
                    foreach (var file in actual.Held)
                    {
                        if (file.WindowsIdentity is { } windows)
                        {
                            DemandDeveloperWindowsPath(file.OriginalHandle, Path.Combine(actual.OriginalExistingProjectRoot, file.RelativePath), false);
                            if (!ReadDeveloperWindowsIdentity(file.OriginalHandle).SameReadVersion(windows)) throw new IOException("Captured original Windows source changed before setup.");
                            continue;
                        }
                        DemandLinuxDescriptorPath(file.OriginalHandle, Path.Combine(actual.OriginalExistingProjectRoot, file.RelativePath));
                        if (!ReadLinuxIdentity(file.OriginalHandle).SameReadVersion(file.Identity)) throw new IOException("Captured original source changed before setup.");
                    }
                    return true;
                }); return Task.FromResult(true);
            });
        }
        public Task CloseOriginalCaptureAsync(IDeveloperProjectOriginalSourceCapture value)
        { if (value is not Capture actual || !ReferenceEquals(actual.Issuer, this)) throw new UnauthorizedAccessException("Foreign original capture."); return Close(actual.Physical); }
        /// <summary>Synchronous, pure native-metadata probe on the retained captured file handle.
        /// It refuses when the SAME capture is not issued or the exact project-relative retained handle
        /// no longer matches the captured native identity. Never reenters async/public Home/Files/store
        /// APIs, so it is safe beneath a held Home entry.</summary>
        public bool IsOriginalCapturedFileCurrentNative(IDeveloperProjectOriginalExistingSourceCapture sameCapture, string projectRelativePath)
        {
            if (sameCapture is not Capture actual || !IsIssuedNativeCapture(actual, actual.Physical, actual.Logical))
                return false;
            DemandSafeProjectRelativePath(projectRelativePath);
            HeldFile? held;
            lock (_gate)
            {
                var matches = actual.Held.Where(value => StringComparer.Ordinal.Equals(value.RelativePath, projectRelativePath)).Take(2).ToArray();
                if (matches.Length != 1) return false;
                held = matches[0];
            }
            try
            {
                if (held.WindowsIdentity is { } windows)
                    return ReadDeveloperWindowsIdentity(held.OriginalHandle).SameReadVersion(windows);
                return ReadLinuxIdentity(held.OriginalHandle).SameReadVersion(held.Identity);
            }
            catch { return false; }
        }

        // Two fixed leaves, no path/handle escape and no byte effect. Files keeps the SAME
        // lease beneath its exact original review; capture retirement also closes it.
        public Task<IDeveloperProjectOriginalGamesHudPrelude> HoldOriginalGamesHudPreludeAsync(
            IDeveloperProjectOriginalExistingSourceCapture sameCapture, CancellationToken token)
        {
            if (sameCapture is not Capture actual || !IsIssuedOriginalCapture(actual, actual.Physical, actual.Logical)
                || !OperatingSystem.IsLinux() || actual.Physical.WindowsRoot is not null
                || !actual.OriginalFolderPaths.Contains("Hud", StringComparer.Ordinal))
                throw new UnauthorizedAccessException("A current original Linux capture of the exact Hud parent is required.");

            return Start<IDeveloperProjectOriginalGamesHudPrelude>(actual.Physical, async () =>
            {
                await Observe(actual.Physical, () => RevalidateOriginalCaptureAsync(actual, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var lease = new CapturedGamesHudPrelude(this, actual);
                lock (_gate)
                {
                    if (_retiring || actual.Physical.Sealed || _hudPreludes.Count >= 128
                        || _hudPreludes.Any(current => ReferenceEquals(current.Capture, actual)))
                        throw new UnauthorizedAccessException("The original HUD review is sealed or already holds its parent.");
                    _hudPreludes.Add(lease);
                }
                try
                {
                    Invoke(() => { lease.Open(); lease.DemandCurrentPrelude(); return true; });
                    token.ThrowIfCancellationRequested();
                    await Observe(actual.Physical, () => RevalidateOriginalCaptureAsync(actual, token)).ConfigureAwait(false);
                    Invoke(() => { lease.DemandCurrentPrelude(); return true; });
                    return lease;
                }
                catch
                {
                    await lease.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            });
        }

        private sealed class CapturedGamesHudPrelude(DeveloperCaptureSource owner, Capture capture)
            : IDeveloperProjectOriginalGamesHudPrelude, IHomeGamesHudNativeEffectOwner
        {
            private SafeFileHandle? _root;
            private SafeFileHandle? _hud;
            private LinuxIdentity _hudIdentity;
            private readonly Dictionary<int, LinuxIdentity> _publishedHud = [];
            internal Capture Capture => capture;

            internal void Open()
            {
                lock (owner._gate)
                {
                    owner.DemandCurrent(capture.Physical);
                    _root = capture.Physical.Root.OpenDirectory(capture.OriginalExistingProjectRoot);
                    if (!ReadLinuxIdentity(_root).SameFile(capture.Physical.ProjectIdentity))
                        throw new UnauthorizedAccessException("The original Games project root changed.");
                    _hud = OpenLinuxAt(_root, "Hud", LinuxPath | LinuxCloseOnExec | LinuxDirectory);
                    _hudIdentity = ReadLinuxIdentity(_hud);
                    if (!_hudIdentity.IsDirectory)
                        throw new UnauthorizedAccessException("The original native Hud parent is not a directory.");
                }
            }

            private sealed class ReviewPreconditionChanged(string message) : UnauthorizedAccessException(message)
            {
            }

            public bool IsOriginalPreludeCurrentForReview()
            {
                try { DemandCurrentPrelude(); return true; }
                catch (ReviewPreconditionChanged) { return false; }
            }

            private static void DemandHeldHudDescriptorPath(SafeFileHandle original, string expected)
            {
                if (!LinuxDescriptorPathMatches(original, expected))
                    throw new ReviewPreconditionChanged("The actual original Linux descriptor resolves to another or removed path.");
            }

            public void DemandCurrentPrelude()
            {
                lock (owner._gate)
                {
                    var project = DemandHeldParents();
                    DemandAbsent(_root!, "GameCuiHud.cs");
                    DemandAbsent(_hud!, "9to1-game-hud-runtime.sha256");
                    DemandHeldHudDescriptorPath(_hud!, Path.Combine(project, "Hud"));
                    owner.DemandCurrent(capture.Physical);
                }
            }

            private string DemandHeldParents()
            {
                if (owner._retiring || !owner._hudPreludes.Contains(this) || _root is null || _hud is null
                    || !owner.IsIssuedOriginalCapture(capture, capture.Physical, capture.Logical))
                    throw new UnauthorizedAccessException("The original registered HUD observation retired.");
                var project = capture.OriginalExistingProjectRoot;
                owner.DemandCurrent(capture.Physical);
                DemandHeldHudDescriptorPath(_root, project);
                DemandHeldHudDescriptorPath(_hud, Path.Combine(project, "Hud"));
                using var currentParent = OpenLinuxAt(_root, "Hud", LinuxPath | LinuxCloseOnExec | LinuxDirectory);
                if (!ReadLinuxIdentity(_root).SameFile(capture.Physical.ProjectIdentity)
                    || !ReadLinuxIdentity(_hud).SameFile(_hudIdentity)
                    || !ReadLinuxIdentity(currentParent).SameFile(_hudIdentity))
                    throw new UnauthorizedAccessException("The same held Games Hud parent is no longer selected.");
                return project;
            }

            public GamesHudRecoveryProgress InspectOwnedProgress(IReadOnlyList<GamesHudRecoveryFileEffect> exactFootprint,
                GamesHudRecoveryJournalCursor recorded)
            {
                lock (owner._gate)
                {
                    try
                    {
                        var project = DemandHeldParents();
                        var effects = exactFootprint?.ToArray();
                        if (effects is not [var companion, var manifest, var csproj, var scene]
                            || companion is null || manifest is null || csproj is null || scene is null
                            || companion.AfterSha256 != GamesSavedHudPlayDeclaration.CompanionSha256
                            || manifest.AfterSha256 != GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256
                            || !CapturedFile(csproj) || !CapturedFile(scene))
                            return GamesHudRecoveryProgress.Hold;
                        var before = effects.Select(effect => new GamesHudRecoveryObservedFile(effect.Path,
                            effect.BeforeSha256 is null ? GamesHudRecoveryObservedKind.Absent : GamesHudRecoveryObservedKind.Regular,
                            effect.BeforeSha256)).ToArray();
                        if (GamesHudAttachmentRecoveryShape.Inspect(effects, new(0, false), before)
                            != GamesHudRecoveryProgress.MatchesRecordedPrefix)
                            return GamesHudRecoveryProgress.Hold;
                        // Two exact stable observations. A missing original source
                        // is Unavailable, not permission to create/repair it.
                        var first = Observe();
                        var second = Observe();
                        if (!first.SequenceEqual(second)
                            || !PendingOriginal(first[2], csproj) || !PendingOriginal(first[3], scene))
                            return GamesHudRecoveryProgress.Hold;
                        DemandHeldParents();
                        return GamesHudAttachmentRecoveryShape.Inspect(effects, recorded,
                            first.Select(item => item.Observation).ToArray());

                        bool CapturedFile(GamesHudRecoveryFileEffect effect) => effect.BeforeSha256 is not null
                            && capture.OriginalFiles.Count(file => file.RelativePath == effect.Path
                                && file.ContentSha256 == effect.BeforeSha256) == 1;

                        bool PendingOriginal((GamesHudRecoveryObservedFile Observation, LinuxIdentity? Identity) found,
                            GamesHudRecoveryFileEffect effect)
                        {
                            if (found.Observation.Sha256 != effect.BeforeSha256) return true; // shape checks after/unknown
                            var original = capture.Held.SingleOrDefault(file => file.RelativePath == effect.Path);
                            return original is not null && found.Identity is { } actual
                                && original.Identity.SameReadVersion(actual)
                                && original.Identity.SameReadVersion(ReadLinuxIdentity(original.OriginalHandle));
                        }

                        (GamesHudRecoveryObservedFile Observation, LinuxIdentity? Identity)[] Observe() =>
                        [
                            Read(_root!, companion.Path, companion.Path, project, 65536, absentAllowed: true),
                            Read(_hud!, "9to1-game-hud-runtime.sha256", manifest.Path, project, 8192, absentAllowed: true),
                            Read(_root!, csproj.Path, csproj.Path, project, 66560, absentAllowed: false),
                            Read(_root!, scene.Path, scene.Path, project, GodotSceneDocument.MaximumSourceBytes + 3, absentAllowed: false)
                        ];
                    }
                    catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidDataException
                        or System.ComponentModel.Win32Exception or NotSupportedException)
                    { return GamesHudRecoveryProgress.Hold; }
                }
            }

            private static (GamesHudRecoveryObservedFile Observation, LinuxIdentity? Identity) Read(SafeFileHandle parent,
                string relativeToHeld, string effectPath, string project, int limit, bool absentAllowed)
            {
                SafeFileHandle file;
                try { file = OpenLinuxAt(parent, relativeToHeld, LinuxCloseOnExec | 0x800UL); }
                catch (FileNotFoundException)
                {
                    return (new(effectPath, absentAllowed ? GamesHudRecoveryObservedKind.Absent
                        : GamesHudRecoveryObservedKind.Unavailable, null), null);
                }
                using (file)
                {
                    var initial = ReadLinuxIdentity(file);
                    if (!initial.IsRegular || initial.Links != 1 || initial.Size == 0 || initial.Size > (ulong)limit)
                        return (new(effectPath, GamesHudRecoveryObservedKind.Unavailable, null), null);
                    using var stream = new FileStream(file, FileAccess.Read);
                    var body = new byte[checked((int)initial.Size)];
                    stream.ReadExactly(body);
                    if (stream.ReadByte() != -1 || !initial.SameReadVersion(ReadLinuxIdentity(file)))
                        throw new IOException("The saved HUD effect changed during native observation.");
                    DemandLinuxDescriptorPath(file, Path.Combine(project, effectPath));
                    return (new(effectPath, GamesHudRecoveryObservedKind.Regular,
                        Convert.ToHexStringLower(SHA256.HashData(body))), initial);
                }
            }

            public GamesHudRecoveryProgress InspectOwnedPublicationProgress(IReadOnlyList<GamesHudRecoveryFileEffect> footprint,
                GamesHudRecoveryJournalCursor cursor)
            {
                lock (owner._gate)
                {
                    var replay = InspectOwnedProgress(footprint, cursor);
                    if (replay == GamesHudRecoveryProgress.Hold) return replay;
                    try
                    {
                        var project = DemandHeldParents();
                        for (var index = 0; index < cursor.DurableRecordedEffects; index++)
                        {
                            var effect = footprint[index];
                            var current = Read(_root!, effect.Path, effect.Path, project,
                                GodotSceneDocument.MaximumSourceBytes + 3, absentAllowed: false);
                            if (!_publishedHud.TryGetValue(index, out var original) || current.Identity is not { } actual
                                || !original.SameReadVersion(actual) || current.Observation.Sha256 != effect.AfterSha256)
                                return GamesHudRecoveryProgress.Hold;
                        }
                        return replay;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    { return GamesHudRecoveryProgress.Hold; }
                }
            }

            public Task ValidateOriginalHudRuntimeAsync(HomeGamesHudAttachmentIntent intent, IReadOnlyList<string> exactTexts, CancellationToken token)
                => owner.Start(capture.Physical, () =>
                {
                    token.ThrowIfCancellationRequested();
                    lock (owner._gate)
                    {
                        DemandCurrentPrelude();
                        DemandCapturedHudInputs(intent);
                        var project = intent.Effects[2];
                        var scene = intent.Effects[3];
                        var currentProject = ReadOriginalBoundedText(capture.Held.Single(file => file.RelativePath == project.Path),
                            project.BeforeSha256!, 65536);
                        var currentScene = ReadOriginalBoundedText(capture.Held.Single(file => file.RelativePath == scene.Path),
                            scene.BeforeSha256!, GodotSceneDocument.MaximumSourceBytes + 3);
                        var document = GodotSceneDocument.Parse(capture.OriginalExistingProjectRoot, scene.Path, currentScene);
                        var proposed = GamesHudExistingProjectEdit.Prepare(document,
                            new GamesSavedHudPlayDeclaration(intent.HudAsset, intent.HudSha256, intent.CompiledRegistration,
                                GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256),
                            project.Path, currentProject, intent.RootActionScript!, GamesSavedHudPlayDeclaration.CompanionSha256,
                            GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, intent.OperationId);
                        if (!proposed.Effects.SequenceEqual(intent.Effects)
                            || proposed.ProjectText != exactTexts[2] || proposed.SceneText != exactTexts[3])
                            throw new UnauthorizedAccessException("The Home review is not the exact owned HUD project and scene transformation.");
                    }
                    GamesPrivateHudInstallFeed.DemandAllowedProjectRoot(capture.OriginalExistingProjectRoot);
                    using var verified = CaptureReviewedDistribution(intent);
                    verified.DemandCurrent();
                    return Task.FromResult(true);
                });

            private static GamesPrivateHudInstallFeed CaptureReviewedDistribution(HomeGamesHudAttachmentIntent intent)
            {
                var release = GamesPrivateHudInstallFeed.CaptureInstalled(); // private unsigned canary is ineligible
                var signed = release.ReleaseEvidence!;
                if (signed.PackageSha == intent.PackageSha256 && signed.SignerSha == intent.PackageSignerPublicKeySha256
                    && signed.SignatureSha == intent.PackageSignatureSha256
                    && intent.Effects[0].AfterSha256 == GamesSavedHudPlayDeclaration.CompanionSha256
                    && intent.Effects[1].AfterSha256 == GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256)
                    return release;
                release.Dispose();
                throw new UnauthorizedAccessException("The installed HUD runtime does not match the individually approved project setup.");
            }

            public Task<HomeGamesHudEffectReceipt> PublishOriginalHudEffectAsync(HomeGamesHudEffectPermit permit,
                string reviewedText, CancellationToken token)
            {
                ArgumentNullException.ThrowIfNull(permit);
                ArgumentNullException.ThrowIfNull(reviewedText);
                return owner.Start(capture.Physical, async () =>
                {
                    token.ThrowIfCancellationRequested();
                    var effect = permit.Effect;
                    var bytes = new UTF8Encoding(false, true).GetBytes(reviewedText);
                    var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    if (bytes.Length is 0 or > GodotSceneDocument.MaximumSourceBytes || reviewedText.Contains('\0'))
                        throw new InvalidDataException("The reviewed HUD effect is not a bounded UTF-8 source.");
                    permit.DemandStaging(this, effect.Path, digest);
                    if (permit.Index == 3)
                    {
                        var saved = GodotSceneDocument.Parse(capture.OriginalExistingProjectRoot, effect.Path, reviewedText)
                            .ReadCanonicalSavedHud();
                        if (saved.SetupOperationId != permit.Intent.OperationId || saved.AssetPath != permit.Intent.HudAsset
                            || saved.AssetSha256 != permit.Intent.HudSha256 || saved.CapabilityRegistration != permit.Intent.CompiledRegistration)
                            throw new UnauthorizedAccessException("The final HUD scene activation does not identify this exact reviewed Home operation.");
                    }
                    GamesPrivateHudInstallFeed.DemandAllowedProjectRoot(capture.OriginalExistingProjectRoot);
                    using var release = CaptureReviewedDistribution(permit.Intent);

                    var expected = new GamesHudRecoveryJournalCursor(permit.Index, false);
                    string project, parentPath, leaf; LinuxIdentity? beforeIdentity = null;
                    using var parent = owner.Invoke(() =>
                    {
                        lock (owner._gate)
                        {
                            project = DemandHeldParents();
                            DemandBefore();
                            parentPath = Path.GetDirectoryName(Path.Combine(project, effect.Path))!;
                            leaf = Path.GetFileName(effect.Path);
                            var parentRelative = Path.GetDirectoryName(effect.Path) ?? ".";
                            if (parentRelative.Length == 0) parentRelative = ".";
                            var opened = OpenLinuxAt(_root!, parentRelative, LinuxDirectory | LinuxCloseOnExec);
                            try
                            {
                                DemandLinuxDescriptorPath(opened, parentPath);
                                if (effect.BeforeSha256 is not null)
                                {
                                    var captured = capture.Held.Single(file => file.RelativePath == effect.Path);
                                    beforeIdentity = captured.Identity;
                                    if ((beforeIdentity.Value.Mode & 0xe00) != 0)
                                        throw new UnauthorizedAccessException("The original HUD target's privileged mode needs its own file owner.");
                                }
                                return opened;
                            }
                            catch { opened.Dispose(); throw; }
                        }
                    });
                    // Resolve a second time from the held selection, not a caller
                    // path or a different project. Anonymous bytes are private
                    // until the finite Home-guarded native publication below.
                    project = capture.OriginalExistingProjectRoot;
                    parentPath = Path.GetDirectoryName(Path.Combine(project, effect.Path))!;
                    leaf = Path.GetFileName(effect.Path);
                    var staging = ".9to1-games-hud-" + permit.Intent.OperationId.ToString("N") + "-" + permit.Index;
                    using var detached = OpenLinuxAt(parent, ".", LinuxAnonymousWrite, 0x180);
                    if (beforeIdentity is { } old && LinuxFchmod(LinuxDescriptor(detached), (uint)(old.Mode & 0x1ff)) != 0)
                        throw NativeFailure("Preserve original reviewed HUD target permissions");
                    var stageIdentity = ReadLinuxIdentity(detached);
                    if (!stageIdentity.IsRegular || stageIdentity.Links != 0)
                        throw new IOException("The original HUD stage is not an anonymous ordinary file.");
                    using var stream = new FileStream(detached, FileAccess.ReadWrite);
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                    stream.Position = 0;
                    var staged = new byte[bytes.Length];
                    await stream.ReadExactlyAsync(staged, token).ConfigureAwait(false);
                    if (stream.ReadByte() != -1 || !staged.AsSpan().SequenceEqual(bytes))
                        throw new IOException("The anonymous HUD stage changed before publication.");
                    release.DemandCurrent();
                    var receipt = await permit.CommitOnceAsync(this, effect.Path, digest, () =>
                    {
                        lock (owner._gate)
                        {
                            token.ThrowIfCancellationRequested();
                            DemandBefore();
                            DemandLinuxDescriptorPath(parent, parentPath);
                            if (LinuxLinkAt(LinuxDescriptor(detached), "", LinuxDescriptor(parent), staging, 0x1000) != 0)
                                throw NativeFailure("Link exact anonymous HUD stage without replacing an existing recovery file");
                            var linkedRelative = Path.GetRelativePath(project, Path.Combine(parentPath, staging));
                            var linked = Read(parent, staging, linkedRelative, project, bytes.Length, absentAllowed: false);
                            if (linked.Identity is not { } currentStage || !currentStage.SameFile(stageIdentity)
                                || linked.Observation.Sha256 != digest)
                                throw new IOException("The linked HUD stage changed; preserve it and refuse the visible swap.");
                            // Create refuses an occupied target. Replacement exchanges
                            // the old inode into the private operation-named residue,
                            // so even a same-UID external race cannot discard its bytes.
                            if (LinuxRenameAt2(LinuxDescriptor(parent), staging, LinuxDescriptor(parent), leaf,
                                beforeIdentity is null ? 1U : 2U) != 0)
                                throw NativeFailure("Publish exact HUD effect; preserve the operation stage for inspection");
                            if (LinuxFsync(LinuxDescriptor(parent)) != 0)
                                throw NativeFailure("Flush the original HUD parent; preserve the armed journal");
                            DemandLinuxDescriptorPath(parent, parentPath);
                            var published = Read(parent, leaf, effect.Path, project, bytes.Length, absentAllowed: false);
                            if (published.Identity is not { } actual || !actual.SameFile(stageIdentity) || published.Observation.Sha256 != digest)
                                throw new IOException("The published HUD file is not the flushed original stage; hold the journal.");
                            string? preserved = null;
                            if (beforeIdentity is { } replaced)
                            {
                                var backup = Read(parent, staging, Path.GetRelativePath(project, Path.Combine(parentPath, staging)),
                                    project, GodotSceneDocument.MaximumSourceBytes + 3, absentAllowed: false);
                                if (backup.Identity is not { } previous || !previous.SameFile(replaced)
                                    || backup.Observation.Sha256 != effect.BeforeSha256)
                                    throw new IOException("The displaced HUD file differs from the reviewed preimage; preserve both inodes and the armed journal.");
                                preserved = Fingerprint(previous);
                            }
                            if (!_publishedHud.TryAdd(permit.Index, actual))
                                throw new IOException("The native effect was already recorded in this exact owner. Preserve the armed journal.");
                            return new HomeGamesHudEffectReceipt(permit.Index, effect.Path, digest,
                                Fingerprint(actual), preserved);
                        }
                    }, token).ConfigureAwait(false);
                    // A compiled fixture resource and its newly created desktop
                    // profile are both mandatory for this actual native crash
                    // proof. A normal distribution cannot enter this branch.
                    if (GamesPrivateHudInstallFeed.IsPrivateGenericFixture && permit.Index is 2 or 3
                        && Environment.GetEnvironmentVariable("HAVEN_GAMES_PRIVATE_HUD_FAULT_AFTER_EFFECT")
                            == permit.Index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        Environment.Exit(75);
                    return receipt;

                    void DemandBefore()
                    {
                        if (InspectOwnedPublicationProgress(permit.Intent.Effects, expected) != GamesHudRecoveryProgress.MatchesRecordedPrefix)
                            throw new UnauthorizedAccessException("The original HUD transaction's exact durable prefix changed; no new effect was authorised.");
                        DemandCapturedHudInputs(permit.Intent);
                    }

                    static string Fingerprint(LinuxIdentity identity) => GamesHudNativeIdentityProof.Fingerprint(identity.Inode,
                        identity.DeviceMajor, identity.DeviceMinor, identity.MountId, identity.Mode, identity.Links,
                        identity.Size, identity.ModifiedSeconds, identity.ModifiedNanos, identity.ChangedSeconds, identity.ChangedNanos);

                    static Exception NativeFailure(string step) =>
                        new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError(), step);
                });
            }

            // Only called with the native capture owner's gate retained.
            private void DemandCapturedHudInputs(HomeGamesHudAttachmentIntent intent)
            {
                var originalAsset = capture.Held.SingleOrDefault(item => item.RelativePath == intent.HudAsset)
                    ?? throw new UnauthorizedAccessException("The original saved HUD layout is no longer retained.");
                var layout = Read(_hud!, Path.GetFileName(intent.HudAsset), intent.HudAsset,
                    capture.OriginalExistingProjectRoot, GamesSavedHudPlayDeclaration.MaximumAssetBytes, absentAllowed: false);
                if (layout.Identity is not { } current || !originalAsset.Identity.SameReadVersion(current)
                    || layout.Observation.Sha256 != intent.HudSha256)
                    throw new UnauthorizedAccessException("The original saved HUD layout changed during setup.");
                var scene = intent.Effects[3];
                var heldScene = capture.Held.Single(file => file.RelativePath == scene.Path);
                var originText = ReadOriginalBoundedText(heldScene, scene.BeforeSha256!,
                    GodotSceneDocument.MaximumSourceBytes + 3);
                var rootScript = GodotSceneDocument.Parse(capture.OriginalExistingProjectRoot, scene.Path, originText)
                    .ReadHudRootScript();
                var heldScript = capture.Held.SingleOrDefault(file => file.RelativePath == rootScript);
                var scriptDigest = capture.OriginalFiles.SingleOrDefault(file => file.RelativePath == rootScript)?.ContentSha256;
                if (heldScript is null || scriptDigest is null || rootScript != intent.RootActionScript
                    || scriptDigest != intent.RootActionScriptSha256)
                    throw new UnauthorizedAccessException("The actual same-root C# action source must be retained by the individual HUD review.");
                var currentScript = Read(_root!, rootScript, rootScript,
                    capture.OriginalExistingProjectRoot, 65536, absentAllowed: false);
                if (currentScript.Identity is not { } scriptIdentity || !heldScript.Identity.SameReadVersion(scriptIdentity)
                    || currentScript.Observation.Sha256 != scriptDigest)
                    throw new UnauthorizedAccessException("The reviewed root C# action script changed during HUD setup.");
            }

            private static string ReadOriginalBoundedText(HeldFile source, string digest, int limit)
            {
                var size = source.Identity.Size;
                if (size == 0 || size > (ulong)limit)
                    throw new InvalidDataException("The original HUD source is not bounded.");
                var bytes = new byte[checked((int)size)];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var count = RandomAccess.Read(source.OriginalHandle, bytes.AsSpan(offset), offset);
                    if (count <= 0) throw new EndOfStreamException("The original HUD source changed while held.");
                    offset += count;
                }
                if (!source.Identity.SameReadVersion(ReadLinuxIdentity(source.OriginalHandle))
                    || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
                    throw new IOException("The original HUD source changed while held.");
                return DecodeBoundedText(bytes);
            }

            private static void DemandAbsent(SafeFileHandle parent, string leaf)
            {
                try { using var actual = OpenLinuxAt(parent, leaf, LinuxPath | LinuxCloseOnExec); }
                catch (FileNotFoundException) { return; }
                // Links, denied access, missing parents and mount changes never become absence.
                throw new ReviewPreconditionChanged("The reviewed Games HUD target already exists; no replacement is authorized.");
            }

            public ValueTask DisposeAsync()
            {
                lock (owner._gate)
                {
                    owner._hudPreludes.Remove(this);
                    try { _hud?.Dispose(); }
                    finally { _root?.Dispose(); _hud = _root = null; }
                    return ValueTask.CompletedTask;
                }
            }
        }

        public async Task ValidateOriginalCreateTargetAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
            string projectRelativePath, CancellationToken token)
        {
            // This observation is not a commit pin and carries no fabricated reviewed payload.
            var pin = await AcquireCreatePinAsync(sameCapture, projectRelativePath, null, token).ConfigureAwait(false);
            await pin.DisposeAsync().ConfigureAwait(false);
        }

        public Task<IDeveloperProjectOriginalEditCurrentnessPin> AcquireOriginalCreateCurrentnessPinAsync(
            IDeveloperProjectOriginalExistingSourceCapture sameCapture, string projectRelativePath,
            string reviewedAfterSha256, CancellationToken token)
        {
            if (!IsHexDigest(reviewedAfterSha256)) throw new ArgumentException("The reviewed AFTER SHA-256 is required.", nameof(reviewedAfterSha256));
            return AcquireCreatePinAsync(sameCapture, projectRelativePath, reviewedAfterSha256, token);
        }

        private Task<IDeveloperProjectOriginalEditCurrentnessPin> AcquireCreatePinAsync(
            IDeveloperProjectOriginalExistingSourceCapture sameCapture, string projectRelativePath,
            string? reviewedAfterSha256, CancellationToken token)
        {
            if (sameCapture is not Capture actual || !IsIssuedOriginalCapture(actual, actual.Physical, actual.Logical))
                throw new UnauthorizedAccessException("The SAME original captured source is required for CREATE.");
            DemandCapturedCreateTarget(actual, projectRelativePath);
            return Start<IDeveloperProjectOriginalEditCurrentnessPin>(actual.Physical, async () =>
            {
                token.ThrowIfCancellationRequested();
                CapturedCreatePin pin;
                lock (_gate)
                {
                    if (_retiring || _createPins.Count >= 128) throw new InvalidOperationException("Original CREATE custody is sealed or full.");
                    pin = new(this, actual, projectRelativePath, reviewedAfterSha256);
                    _createPins.Add(pin); // Retain the partial owner BEFORE opening a native descriptor.
                }
                try
                {
                    Invoke(() => { pin.OpenOriginalParent(); pin.DemandOriginalEditCurrentness(); return true; });
                    return pin;
                }
                catch (Exception primary)
                {
                    var errors = new List<Exception>(); AddOriginalErrors(errors, null, primary);
                    Task? close = null;
                    try { close = pin.DisposeAsync().AsTask(); Retain(actual.Physical, close); await close.ConfigureAwait(false); }
                    catch (Exception cleanup) { AddOriginalErrors(errors, close, cleanup); }
                    ThrowOriginalErrors(errors); throw;
                }
            });
        }

        private static void DemandCapturedCreateTarget(Capture capture, string relativePath)
        {
            DemandSafeProjectRelativePath(relativePath);
            if (relativePath.Contains('/'))
                throw new NotSupportedException("CREATE currently supports direct project-root files only; nested directory custody is not implemented.");
            if (relativePath.Contains('\\') || relativePath.Split('/').Any(part => !SafeLeaf(part)))
                throw new ArgumentException("CREATE requires canonical bounded path components.", nameof(relativePath));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (capture.OriginalFiles.Any(file => string.Equals(file.RelativePath, relativePath, comparison)) ||
                capture.OriginalFolderPaths.Any(folder => string.Equals(folder, relativePath, comparison)))
                throw new DeveloperSourceCreateRefusalException(DeveloperSourceCreateRefusal.ExistingEntry,
                    "CREATE cannot replace an existing captured entry, including an empty file.");
            var slash = relativePath.LastIndexOf('/'); var parent = slash < 0 ? "" : relativePath[..slash];
            if (parent.Length != 0 && !capture.OriginalFolderPaths.Any(folder => string.Equals(folder, parent, comparison)))
                throw new UnauthorizedAccessException("CREATE requires an already captured parent directory.");
        }

        private sealed class CapturedCreatePin(DeveloperCaptureSource owner, Capture capture, string relativePath,
            string? afterSha256) : IDeveloperProjectOriginalEditCurrentnessPin
        {
            private readonly object _sync = new();
            private SafeFileHandle? _parent;
            private LinuxIdentity _linuxIdentity;
            private DeveloperWindowsIdentity? _windowsIdentity;
            private Task? _close;
            internal Capture Capture => capture;
            public bool RequiresAbsentTarget => true;
            public string ReviewedAfterSha256 => afterSha256
                ?? throw new UnauthorizedAccessException("An absence observation is not a reviewed publication pin.");
            private string ParentPath => Path.GetDirectoryName(Path.Combine(capture.OriginalExistingProjectRoot, relativePath))!;
            internal void OpenOriginalParent()
            {
                owner.DemandCurrent(capture.Physical);
                if (capture.Physical.WindowsRoot is { } windows)
                {
                    _parent = windows.OpenDirectory(ParentPath);
                    _windowsIdentity = ReadDeveloperWindowsIdentity(_parent);
                    if (capture.Physical.WindowsProjectIdentity is not { } project || !_windowsIdentity.Value.SameFile(project))
                        throw new IOException("The CREATE parent is not the retained original project directory.");
                }
                else
                {
                    _parent = capture.Physical.Root.OpenDirectory(ParentPath);
                    _linuxIdentity = ReadLinuxIdentity(_parent);
                    if (!_linuxIdentity.SameFile(capture.Physical.ProjectIdentity))
                        throw new IOException("The CREATE parent is not the retained original project directory.");
                }
            }
            public void DemandOriginalEditCurrentness()
            {
                lock (owner._gate) lock (_sync)
                {
                    if (owner._retiring || _close is not null || !owner._createPins.Contains(this) ||
                        _parent is null || !owner.IsIssuedOriginalCapture(capture, capture.Physical, capture.Logical))
                        throw new UnauthorizedAccessException("The original CREATE native parent/capture retired.");
                    DemandCapturedCreateTarget(capture, relativePath);
                    owner.DemandCurrent(capture.Physical);
                    if (_windowsIdentity is { } windows)
                    {
                        DemandDeveloperWindowsPath(_parent, ParentPath, true);
                        if (!ReadDeveloperWindowsIdentity(_parent).SameFile(windows))
                            throw new IOException("The original CREATE parent changed.");
                    }
                    else
                    {
                        DemandLinuxDescriptorPath(_parent, ParentPath);
                        if (!ReadLinuxIdentity(_parent).SameFile(_linuxIdentity))
                            throw new IOException("The original CREATE parent changed.");
                    }
                    SafeFileHandle? found = null;
                    try
                    {
                        // Probe through the SAME retained parent; reparse/symlink/access errors
                        // fail closed. Only actual native ENOENT/OBJECT_NAME_NOT_FOUND is absence.
                        found = _windowsIdentity is not null
                            ? OpenDeveloperWindowsAt(_parent, Path.GetFileName(relativePath), DeveloperWindowsAttributes, 7, 1, null)
                            : OpenLinuxAt(_parent, Path.GetFileName(relativePath), LinuxPath | LinuxCloseOnExec);
                    }
                    catch (FileNotFoundException) { return; }
                    finally { found?.Dispose(); }
                    throw new UnauthorizedAccessException("The reviewed CREATE target already exists; no replacement is authorized.");
                }
            }
            public ValueTask DisposeAsync()
            {
                lock (owner._gate) lock (_sync)
                {
                    if (_close is not null) return new(_close);
                    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _close = Close(start.Task);
                    capture.Physical.OriginalCleanupTasks.Add(_close);
                    start.SetResult(); return new(_close);
                }
            }
            private async Task Close(Task start)
            {
                await start.ConfigureAwait(false);
                _parent?.Dispose();
                lock (owner._gate) owner._createPins.Remove(this);
            }
        }
        /// <summary>Genuine confined re-read of one captured source file's complete text. It requires
        /// the SAME returned admission validated at capture and revalidates it before reading, then
        /// reads the retained captured handle under <see cref="IDeveloperProjectOriginalReadAdmission.RunOriginalRead"/>
        /// — never raw path IO. Returns null when the exact project-relative file is not part of this
        /// capture; a stale/mutated captured source is refused on its recorded size/hash, never truncated.</summary>
        public Task<string?> ReadOriginalCapturedFileTextAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
            IDeveloperProjectOriginalReadAdmission sameReadAdmission, string projectRelativePath, CancellationToken token)
        {
            if (sameCapture is not Capture actual || !IsIssuedNativeCapture(actual, actual.Physical, actual.Logical))
                throw new UnauthorizedAccessException("Foreign or retired original capture.");
            DemandSafeProjectRelativePath(projectRelativePath);
            DeveloperProjectCapturedSourceFile? entry = null;
            foreach (var candidate in actual.OriginalFiles)
            {
                if (StringComparer.Ordinal.Equals(candidate.RelativePath, projectRelativePath))
                {
                    if (entry is not null) throw new InvalidDataException("The captured source contains duplicate relative identities.");
                    entry = candidate;
                }
            }
            if (entry is null) return Task.FromResult<string?>(null);
            return Start(actual.Physical, async () =>
            {
                await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                HeldFile held;
                lock (_gate)
                {
                    var matches = actual.Held.Where(value => StringComparer.Ordinal.Equals(value.RelativePath, projectRelativePath)).Take(2).ToArray();
                    if (matches.Length != 1) throw new InvalidOperationException("The captured source handle is missing or duplicated.");
                    held = matches[0];
                }
                Invoke(() =>
                {
                    DemandCurrent(actual.Physical);
                    var full = Path.Combine(actual.OriginalExistingProjectRoot, held.RelativePath);
                    if (held.WindowsIdentity is { } windows)
                    {
                        DemandDeveloperWindowsPath(held.OriginalHandle, full, false);
                        if (!ReadDeveloperWindowsIdentity(held.OriginalHandle).SameReadVersion(windows)) throw new IOException("Captured original Windows source changed before its confined read.");
                    }
                    else DemandLinuxDescriptorPath(held.OriginalHandle, full);
                    return true;
                });
                await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                held.OriginalStream.Seek(0, SeekOrigin.Begin);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var body = new MemoryStream();
                var buffer = new byte[16384]; long bytes = 0;
                while (true)
                {
                    await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                    var count = await ObserveRead(actual.Physical, sameReadAdmission,
                        () => held.OriginalStream.ReadAsync(buffer.AsMemory(), token).AsTask(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    bytes += count; body.Write(buffer, 0, count);
                    if (bytes > DeveloperProjectSetupIntent.MaximumFileBytes)
                        throw new InvalidOperationException("The captured source file exceeds the bounded read size; it is not truncated.");
                    hash.AppendData(buffer, 0, count);
                }
                var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (bytes != entry.SizeBytes || !string.Equals(digest, entry.ContentSha256, StringComparison.Ordinal))
                    throw new IOException("Captured source changed after its original read; no stale text was disclosed.");
                return (string?)DecodeBoundedText(body.ToArray());
            });
        }
        /// <summary>Genuine confined reviewed WRITE of one captured source file under a SAME WRITE
        /// admission (never the READ admission alone). It revalidates the SAME read + edit admissions
        /// and capture, refuses unless the current captured text hash equals <paramref name="expectedSha256"/>,
        /// applies the exact replacement through the shared atomic engine under the edit admission, then
        /// re-reads the committed inode under the read admission and verifies the resulting hash equals the
        /// after hash. It returns the post-write SHA-256.</summary>
        public Task<string> ApplyOriginalCapturedFileEditAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
            IDeveloperProjectOriginalReadAdmission sameReadAdmission,
            IDeveloperProjectOriginalEditAdmission sameEditAdmission,
            string projectRelativePath, string expectedSha256, string newText, CancellationToken token)
            => ApplyOriginalCapturedFileWriteAsync(sameCapture, sameReadAdmission, sameEditAdmission,
                projectRelativePath, expectedSha256, newText, false, token);

        public Task<string> ApplyOriginalCapturedFileCreateAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
            IDeveloperProjectOriginalReadAdmission sameReadAdmission,
            IDeveloperProjectOriginalEditAdmission sameCreateAdmission,
            string projectRelativePath, string reviewedAfterText, CancellationToken token)
            => ApplyOriginalCapturedFileWriteAsync(sameCapture, sameReadAdmission, sameCreateAdmission,
                projectRelativePath, DeveloperProjectSourceWriteRevision.Absent, reviewedAfterText, true, token);

        private Task<string> ApplyOriginalCapturedFileWriteAsync(IDeveloperProjectOriginalExistingSourceCapture sameCapture,
            IDeveloperProjectOriginalReadAdmission sameReadAdmission,
            IDeveloperProjectOriginalEditAdmission sameEditAdmission,
            string projectRelativePath, string expectedSha256, string newText, bool requiresAbsentTarget, CancellationToken token)
        {
            if (sameCapture is not Capture actual || !IsIssuedNativeCapture(actual, actual.Physical, actual.Logical) || requiresAbsentTarget && actual.SelectedEditOnly)
                throw new UnauthorizedAccessException("Foreign or retired original capture.");
            DemandSafeProjectRelativePath(projectRelativePath);
            if (!requiresAbsentTarget && !IsHexDigest(expectedSha256)) throw new ArgumentException("The exact reviewed current SHA-256 revision is required.", nameof(expectedSha256));
            var newBytes = new UTF8Encoding(false, true).GetBytes(newText);
            if (!string.Equals(DecodeBoundedText(newBytes), newText, StringComparison.Ordinal))
                throw new InvalidOperationException("The replacement text must be canonical bounded UTF-8 without NUL bytes.");
            var afterHash = Convert.ToHexString(SHA256.HashData(newBytes)).ToLowerInvariant();
            DeveloperProjectCapturedSourceFile? entry = null;
            foreach (var candidate in actual.OriginalFiles)
            {
                if (StringComparer.Ordinal.Equals(candidate.RelativePath, projectRelativePath))
                {
                    if (entry is not null) throw new InvalidDataException("The captured source contains duplicate relative identities.");
                    entry = candidate;
                }
            }
            if (requiresAbsentTarget) DemandCapturedCreateTarget(actual, projectRelativePath);
            else if (entry is null) throw new UnauthorizedAccessException("The exact captured source file is not part of this selected project.");
            return Start(actual.Physical, async () =>
            {
                var errors = new List<Exception>(); Task? write = null;
                try
                {
                    // Fresh SAME read + edit admission validation before any disclosure/effect.
                    await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                    await Observe(actual.Physical, ValidateWrite).ConfigureAwait(false);
                    if (sameEditAdmission.RequiresAbsentTarget != requiresAbsentTarget)
                        throw new UnauthorizedAccessException("The original admission does not bind this CREATE or EDIT precondition.");
                    if (requiresAbsentTarget)
                        await Observe(actual.Physical, () => ValidateOriginalCreateTargetAsync(actual, projectRelativePath, token)).ConfigureAwait(false);
                    else
                    {
                        HeldFile held;
                        lock (_gate)
                        {
                            var matches = actual.Held.Where(value => StringComparer.Ordinal.Equals(value.RelativePath, projectRelativePath)).Take(2).ToArray();
                            if (matches.Length != 1) throw new InvalidOperationException("The captured source handle is missing or duplicated.");
                            held = matches[0];
                        }
                        Invoke(() =>
                        {
                            DemandCurrent(actual.Physical);
                            var full = Path.Combine(actual.OriginalExistingProjectRoot, held.RelativePath);
                            if (held.WindowsIdentity is { } windows)
                            {
                                DemandDeveloperWindowsPath(held.OriginalHandle, full, false);
                                if (!ReadDeveloperWindowsIdentity(held.OriginalHandle).SameReadVersion(windows))
                                    throw new IOException("Captured original Windows source changed before its confined edit.");
                            }
                            else DemandLinuxDescriptorPath(held.OriginalHandle, full);
                            return true;
                        });
                        // Read the exact current text under the READ admission; refuse any stale base.
                        string beforeText;
                        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                        using (var body = new MemoryStream())
                        {
                            held.OriginalStream.Seek(0, SeekOrigin.Begin);
                            var buffer = new byte[16384]; long bytes = 0;
                            while (true)
                            {
                                await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                                var count = await ObserveRead(actual.Physical, sameReadAdmission,
                                    () => held.OriginalStream.ReadAsync(buffer.AsMemory(), token).AsTask(), token).ConfigureAwait(false);
                                if (count == 0) break;
                                bytes += count; body.Write(buffer, 0, count);
                                if (bytes > DeveloperProjectSetupIntent.MaximumFileBytes)
                                    throw new InvalidOperationException("The captured source file exceeds the bounded read size; it is not truncated.");
                                hash.AppendData(buffer, 0, count);
                            }
                            var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                            if (bytes != entry!.SizeBytes || !string.Equals(digest, entry.ContentSha256, StringComparison.Ordinal))
                                throw new IOException("Captured source changed after its original read; no stale edit base was accepted.");
                            if (!string.Equals(digest, expectedSha256, StringComparison.Ordinal))
                                throw new UnauthorizedAccessException("The current captured source revision does not match the reviewed expected source hash; no write occurred.");
                            beforeText = DecodeBoundedText(body.ToArray());
                        }
                    }
                    // Revalidate both admissions between the read and the finite kernel write start.
                    await Observe(actual.Physical, () => admissions.ValidateOriginalAsync(actual.Logical, sameReadAdmission, token)).ConfigureAwait(false);
                    await Observe(actual.Physical, ValidateWrite).ConfigureAwait(false);
                    // Apply the exact reviewed replacement under the SAME EDIT admission, routed
                    // through a genuine original Invocation so the finite effect executes through the
                    // retained native write engine (WriteOriginalLinuxAsync/WriteOriginalWindowsAsync)
                    // under the privately issued home edit fence. No task-attempt admission or
                    // always-allow fence is fabricated.
                    // The genuine manual edit fence is vended ONLY by the configured Home EDIT issuer
                    // after its private recognition; a caller-supplied or AlwaysAllow admission cannot
                    // mint it. The returned fence holds real claimed Home authorization through the
                    // finite native write and binds the exact target + reviewed BEFORE/AFTER digests.
                    var fence = requiresAbsentTarget
                        ? Edits().MintOriginalCreateFence(sameEditAdmission, projectRelativePath, newText)
                        : Edits().MintOriginalEditFence(sameEditAdmission, projectRelativePath, expectedSha256, newText);
                    var writer = _service ?? throw new InvalidOperationException("The original workspace writer is unavailable.");
                    IWorkspaceOriginalInvocation? invocation = null;
                    try
                    {
                        invocation = writer.AcquireOriginalInvocation(fence);
                        // Capture the actual non-null service/write task into typed locals; retain and
                        // await the SAME original. The genuine native write still runs beneath the
                        // private Home edit fence and the SAME admitted edit admission.
                        var writeTask = Invoke(() => sameEditAdmission.RunOriginalEdit(() =>
                        {
                            var actualWrite = invocation.Tools.WriteTextAtomicAsync(actual.OriginalExistingProjectRoot,
                                projectRelativePath, newText, token);
                            Retain(actual.Physical, actualWrite);
                            return actualWrite;
                        }, token));
                        write = writeTask;
                        await Observe(actual.Physical, () => writeTask).ConfigureAwait(false);
                        await invocation.CloseAndDrainAsync().ConfigureAwait(false);
                        invocation = null; // closed and drained; nothing further to clean on success.
                    }
                    finally
                    {
                        if (invocation is not null)
                            try { await invocation.CloseAndDrainAsync().ConfigureAwait(false); }
                            catch (Exception cause) { AddOriginalErrors(errors, null, cause); }
                        if (fence is IAsyncDisposable disposable)
                            try { await disposable.DisposeAsync().ConfigureAwait(false); }
                            catch (Exception cause) { AddOriginalErrors(errors, null, cause); }
                    }
                    // Re-read the committed inode under the READ admission; verify exact after hash and text.
                    var committed = await ReadCommittedTextUnderReadAsync(actual.Physical, actual, projectRelativePath, sameReadAdmission, token).ConfigureAwait(false);
                    if (!string.Equals(committed.Sha256, afterHash, StringComparison.Ordinal))
                        throw new IOException("The applied source rewrite did not persist exactly; post-write revision mismatch.");
                    if (!string.Equals(committed.Text, newText, StringComparison.Ordinal))
                        throw new IOException("The persisted source text differs from the reviewed replacement; nothing partial was returned.");
                    return afterHash;
                }
                catch (Exception error) { AddOriginalErrors(errors, write, error); }
                ThrowOriginalErrors(errors);
                throw new InvalidOperationException("No original source edit was applied.");

                Task ValidateWrite() => requiresAbsentTarget
                    ? Edits().ValidateOriginalCreateAsync(actual.Logical, sameCapture, projectRelativePath, sameEditAdmission, token)
                    : Edits().ValidateOriginalEditAsync(actual.Logical, sameCapture, projectRelativePath, expectedSha256, sameEditAdmission, token);
            });
        }
        /// <summary>Opens the committed file fresh through the retained native root lease and reads its
        /// complete text under the SAME READ admission, returning the text and its SHA-256.</summary>
        private async Task<(string Text, string Sha256)> ReadCommittedTextUnderReadAsync(PhysicalSelection physical, Capture capture,
            string relativePath, IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
        {
            SafeFileHandle? handle = null; FileStream? stream = null; Task<int>? read = null;
            var errors = new List<Exception>();
            try
            {
                Invoke(() =>
                {
                    DemandCurrent(physical);
                    var full = Path.Combine(physical.OriginalProjectRoot, relativePath);
                    if (physical.WindowsRoot is not null)
                    {
                        handle = physical.WindowsRoot.OpenRead(full);
                        DemandDeveloperWindowsPath(handle, full, false);
                    }
                    else
                    {
                        handle = physical.Root.OpenRead(full);
                        DemandLinuxDescriptorPath(handle, full);
                    }
                    stream = new FileStream(handle, FileAccess.Read, 16 * 1024, isAsync: false);
                    return true;
                });
                var activeStream = stream ?? throw new InvalidOperationException("The committed source handle was not opened.");
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var body = new MemoryStream();
                var buffer = new byte[16384]; long bytes = 0;
                while (true)
                {
                    await Observe(physical, () => admissions.ValidateOriginalAsync(capture.Logical, admission, token)).ConfigureAwait(false);
                    var count = await ObserveRead(physical, admission,
                        () => activeStream.ReadAsync(buffer.AsMemory(), token).AsTask(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    bytes += count; body.Write(buffer, 0, count);
                    if (bytes > DeveloperProjectSetupIntent.MaximumFileBytes)
                        throw new InvalidOperationException("The committed source file exceeds the bounded read size; it is not truncated.");
                    hash.AppendData(buffer, 0, count);
                }
                var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                return (DecodeBoundedText(body.ToArray()), digest);
            }
            catch (Exception error) { AddOriginalErrors(errors, read, error); }
            finally
            {
                Task? close = null;
                try { if (stream is not null) { close = stream.DisposeAsync().AsTask(); Retain(physical, close); } }
                catch (Exception error) { AddOriginalErrors(errors, null, error); }
                if (close is not null) try { await close.ConfigureAwait(false); } catch (Exception error) { AddOriginalErrors(errors, close, error); }
                try { handle?.Dispose(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            }
            ThrowOriginalErrors(errors);
            throw new InvalidOperationException("No committed source readback was produced.");
        }
        private IDeveloperProjectOriginalEditAdmissionSource Edits()
            => _edits ?? throw new InvalidOperationException("No genuine SAME Home EDIT admission issuer is composed; edits are refused.");
        private static bool IsHexDigest(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
        private static void DemandSafeProjectRelativePath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (Path.IsPathRooted(path) || path.Length > 2048 || path.IndexOf('\0') >= 0 ||
                path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(value => value is "." or ".."))
                throw new ArgumentException("A safe project-relative source path is required.", nameof(path));
        }
        private static string DecodeBoundedText(byte[] utf8)
        {
            if (utf8.AsSpan().IndexOf((byte)0) >= 0)
                throw new InvalidOperationException("The source file is not a complete bounded text document.");
            try
            {
                var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(utf8);
                if (text.Length > DeveloperProjectSetupIntent.MaximumFileBytes)
                    throw new InvalidOperationException("The source text exceeds the bounded manual read size; it is not truncated.");
                return text;
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidOperationException("The source file is not valid UTF-8 text; no partial content was disclosed.", error);
            }
        }
        public void RequestOriginalCaptureRetirement() { lock (_gate) _retiring = true; }
        public Task CloseAndDrainOriginalCapturesAsync()
        {
            DemandExternalOriginalJoin(); TaskCompletionSource start; Task result; PhysicalSelection[] originals;
            lock (_gate)
            {
                if (_close is not null) return _close;
                _retiring = true; originals = _issued.ToArray(); start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                result = DrainAll(start.Task, originals); _close = result;
            }
            start.TrySetResult(); return result;
        }
        private async Task DrainAll(Task start, PhysicalSelection[] originals)
        {
            await start.ConfigureAwait(false); var errors = new List<Exception>(); var closes = new List<Task>();
            await DrainOriginalSavedRootAcquisitions(errors).ConfigureAwait(false);
            // Every actual acquired root, including failed acquisition, is retained privately.
            foreach (var original in originals) try { closes.Add(Close(original)); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            foreach (var close in closes) try { await close.ConfigureAwait(false); } catch (Exception error) { AddOriginalErrors(errors, close, error); }
            ThrowOriginalErrors(errors);
        }
        private Task Close(PhysicalSelection actual)
        {
            DemandExternalOriginalJoin(); TaskCompletionSource start; Task result;
            lock (_gate)
            {
                if (actual.Close is not null) return actual.Close;
                actual.Sealed = true; start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                result = Drain(start.Task, actual); actual.Close = result;
            }
            start.TrySetResult(); return result;
        }
        private async Task Drain(Task start, PhysicalSelection actual)
        {
            await start.ConfigureAwait(false); var errors = new List<Exception>(); Original[] originals;
            await DrainOriginalSavedRootAcquisitions(errors).ConfigureAwait(false);
            lock (_gate) originals = actual.Originals.Concat(OriginalDirectoryOwners(actual)).Concat(OriginalFileRegistrationOwners(actual)).Concat(OriginalWorkspaceMetadataOwners(actual)).Concat(OriginalSavedRootOwners(actual)).Distinct().ToArray();
            foreach (var original in originals) try { await original.Driver.ConfigureAwait(false); } catch (Exception error) { AddOriginalErrors(errors, original.Driver, error); }
            // Lease cleanup follows every admitted original before captured streams/root
            // descriptors retire. Request signals alone never prove cleanup completion.
            await DrainOriginalDirectoryPreparations(actual, errors).ConfigureAwait(false);
            await DrainOriginalFileRegistrations(actual, errors).ConfigureAwait(false);
            await DrainOriginalWorkspaceMetadata(actual, errors).ConfigureAwait(false);
            await DrainOriginalSavedRoots(actual, errors).ConfigureAwait(false);
            CapturedCreatePin[] createPins;
            lock (_gate) createPins = _createPins.Where(pin => ReferenceEquals(pin.Capture.Physical, actual)).ToArray();
            foreach (var pin in createPins)
                try { await pin.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) { AddOriginalErrors(errors, null, error); }
            CapturedGamesHudPrelude[] hudPreludes;
            lock (_gate) hudPreludes = _hudPreludes.Where(lease => ReferenceEquals(lease.Capture.Physical, actual)).ToArray();
            foreach (var lease in hudPreludes)
                try { await lease.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) { AddOriginalErrors(errors, null, error); }
            Capture[] captures; lock (_gate) captures = _captures.Where(value => ReferenceEquals(value.Physical, actual)).ToArray();
            foreach (var capture in captures)
            {
                foreach (var held in capture.Held)
                {
                    Task? close = null;
                    try
                    {
                        Invoke(() =>
                        {
                            close = held.OriginalStream.DisposeAsync().AsTask();
                            lock (_gate) actual.OriginalCleanupTasks.Add(close);
                            return true;
                        });
                    }
                    catch (Exception error) { AddOriginalErrors(errors, null, error); }
                    // Join the exact acquired cleanup even if enrollment/source exit failed.
                    if (close is not null)
                        try { await close.ConfigureAwait(false); }
                        catch (Exception error) { AddOriginalErrors(errors, close, error); }
                }
                capture.Closed = true;
            }
            try { actual.RootReadWitness?.RetireDirectoryPage(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            try { actual.RootReadWitness?.RetireExactFileTarget(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            try { actual.Project?.Dispose(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            try { actual.Root?.Dispose(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            try { actual.WindowsRoot?.Dispose(); } catch (Exception error) { AddOriginalErrors(errors, null, error); }
            // Parent drivers settle before collecting their complete admitted child inventory.
            Task[] finalSources; lock (_gate) finalSources = actual.Originals.Concat(OriginalDirectoryOwners(actual)).Concat(OriginalFileRegistrationOwners(actual)).Concat(OriginalWorkspaceMetadataOwners(actual)).Concat(OriginalSavedRootOwners(actual)).Distinct()
                .SelectMany(value => value.Sources).Concat(actual.OriginalCleanupTasks)
                .Concat(_fileRegistrations.Where(value => ReferenceEquals(value.Capture.Physical, actual)).SelectMany(value => value.OriginalCleanup)).ToArray();
            foreach (var source in finalSources) try { await source.ConfigureAwait(false); } catch (Exception error) { AddOriginalErrors(errors, source, error); }
            ThrowOriginalErrors(errors);
            lock (_gate) { _issued.Remove(actual); foreach (var capture in captures) _captures.Remove(capture); }
        }
    }
}
