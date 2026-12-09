using System.Collections.Frozen;
using System.Security.Cryptography;
using Dulche.Runtime;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Actual Basalt pack/server producer mirroring the canonical Strata custody pattern
/// (<c>StrataNativeArtifactSource</c>): the SAME Task permission issuer supplies current model
/// use and a separate genuine verified-installation issuer supplies trusted pack/server
/// provenance. Neither paths/digests nor this observation create either grant, and there is
/// deliberately no filesystem-scanning fallback (a path is not permission). Constructor
/// performs no I/O; without a composed <see cref="IBasaltVerifiedInstallationSource"/> every
/// acquisition fails closed with a typed setup error, exactly like Strata.
///
/// Recorded simplifications vs. the Strata V2 closure (honest limitations, tested as such):
/// the donor shape is one pack file + one server file, so there is no engine/helper/native
/// closure; held files are digest-verified open streams on ordinary held paths rather than
/// fs-verity descriptor paths (the donor server loads the pack by path by design);
/// <c>DemandCurrent</c> re-checks admission, installation binding, held-stream liveness and
/// length, but does not re-hash a multi-GiB pack on every demand.</summary>
public sealed class BasaltNativeArtifactSource : IOriginalBasaltModelSource, IOriginalBasaltWorkerSource, IAsyncDisposable
{
    private readonly TaskExecutionCoordinator _tasks;
    private readonly TaskRunPermissionAuthority _authority;
    private readonly IBasaltVerifiedInstallationSource? _installations;
    private readonly object _gate = new();
    private readonly List<Work> _work = [];
    private readonly List<HeldLease> _leases = [];
    private readonly Dictionary<TaskRunAttemptAdmission, SharedPin> _pins = new(ReferenceEqualityComparer.Instance);
    private readonly AsyncLocal<Work?> _executing = new();
    private bool _sealed;
    private Task? _close;

    public BasaltNativeArtifactSource(TaskExecutionCoordinator tasks, TaskRunPermissionAuthority authority,
        IBasaltVerifiedInstallationSource? installations = null)
    { _tasks = tasks; _authority = authority; _installations = installations; }

    public Task<BasaltOriginalModelLease> AcquireOriginalAsync(ModelIdentity sameModel, TaskRunAttemptAdmission sameAdmission,
        IInferenceEngineOriginalSourceScope originalScope, CancellationToken token) =>
        Start(originalScope, work => AcquireAsync(work, sameModel, sameAdmission, worker: false, token))
            .ContinueBasaltModel();

    public Task<BasaltOriginalWorkerLease> AcquireOriginalAsync(TaskRunAttemptAdmission sameAdmission,
        IInferenceEngineOriginalSourceScope originalScope, CancellationToken token) =>
        Start(originalScope, work => AcquireAsync(work,
            new ModelIdentity(sameAdmission.Lease.Candidate.ProviderId, sameAdmission.Lease.Candidate.ModelId, sameAdmission.Lease.Candidate.ArtifactIdentity), sameAdmission, worker: true, token))
            .ContinueBasaltWorker();

    public bool IsIssuedOriginalModelLease(BasaltOriginalModelLease lease, ModelIdentity model, TaskRunAttemptAdmission admission)
    { lock (_gate) return lease is ModelLeaseBase actual && _leases.Contains(actual.Held) &&
        ReferenceEquals(actual.Held.Admission, admission) && actual.Held.Model == model && ReferenceEquals(actual.Held.Issuer, this); }
    public bool IsIssuedOriginalWorkerLease(BasaltOriginalWorkerLease lease, TaskRunAttemptAdmission admission)
    { lock (_gate) return lease is WorkerLease actual && _leases.Contains(actual.Held) &&
        ReferenceEquals(actual.Held.Admission, admission) && ReferenceEquals(actual.Held.Issuer, this); }

    private Task<object> Start(IInferenceEngineOriginalSourceScope scope, Func<Work, Task<object>> body)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Work work;
        lock (_gate)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(BasaltNativeArtifactSource));
            if (_work.Count >= 128) throw new InvalidOperationException("Original Basalt artifact custody is full.");
            work = new Work(scope); _work.Add(work); work.Driver = RunAsync(work, start.Task, body);
        }
        try { scope.RetainOriginalTask(work.Driver); } catch (Exception error) { work.Add(null, error); }
        finally { start.SetResult(); }
        return work.Driver;
    }

    private async Task<object> RunAsync(Work work, Task start, Func<Work, Task<object>> body)
    {
        await start.ConfigureAwait(false);
        var previous = _executing.Value; _executing.Value = work;
        object? result = null;
        try { work.Throw(); result = await body(work).ConfigureAwait(false); }
        catch (Exception error) { work.Add(null, error); }
        finally { work.Live = false; _executing.Value = previous; }
        work.Throw();
        return result ?? throw new InvalidDataException("No original Basalt artifact product was acquired.");
    }

    private async Task<object> AcquireAsync(Work work, ModelIdentity requested, TaskRunAttemptAdmission admission, bool worker, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (_installations is null) throw Setup(requested, "BASALT_VERIFIED_INSTALLATION_SOURCE_REQUIRED");
        if (_tasks is not ITaskRunOriginalInferenceAttemptSource attempts)
            throw Setup(requested, "BASALT_ORIGINAL_COORDINATOR_SOURCE_SCOPE_REQUIRED");
        if (_authority is not ITaskRunOriginalInferenceAdmissionSource permissions)
            throw Setup(requested, "BASALT_ORIGINAL_PERMISSION_SOURCE_SCOPE_REQUIRED");
        BasaltVerifiedInstallationLease? installation = null;
        IAsyncDisposable? pin = null;
        FileStream? heldFile = null;
        HeldLease? held = null;
        try
        {
            var current = await work.ReadAsync(() => attempts.GetIssuedAttemptWithinOriginalSourceAsync(admission,
                work.Run, work.Retain, token)).ConfigureAwait(false);
            if (!ReferenceEquals(current, admission) || admission.Lease.Candidate.UsesCloud ||
                admission.Lease.Candidate.ProviderId != requested.ProviderId || admission.Lease.Candidate.ModelId != requested.ModelId)
                throw new UnauthorizedAccessException("The SAME current original local model admission is required.");
            await work.ReadAsync(() => permissions.ValidateOriginalInferenceAdmissionAsync(admission,
                work.Run, work.Retain, token)).ConfigureAwait(false);
            await work.AcquireAsync(() => _installations.AcquireOriginalAsync(requested, admission, work, token),
                value => installation = value).ConfigureAwait(false);
            var capture = work.Invoke(() =>
            {
                if (installation is null || !_installations.IsIssuedOriginalInstallation(installation, requested, admission) ||
                    !ReferenceEquals(installation.OriginalAdmission, admission) || installation.OriginalModel != requested)
                    throw new UnauthorizedAccessException("SAME private verified Basalt installation/model provenance is required.");
                installation.DemandCurrentOriginalInstallation();
                BasaltArtifactTupleValidator.DemandValid(installation, requested);
                return Capture(installation);
            });
            await work.AcquireAsync(() => AcquireSharedPinAsync(work, admission, token), value => pin = value).ConfigureAwait(false);
            if (pin is null) throw new UnauthorizedAccessException("Original model-use lifetime pin was refused.");
            work.Invoke(() => { permissions.DemandOriginalInferenceAdmission(admission); return 0; });
            // Digest-verify the exact held bytes before any use: size first, then streaming
            // SHA-256 over the opened held stream (never a fresh ordinary-path pick).
            var expected = worker ? capture.ServerFile : capture.PackFile;
            var fullPath = Path.Combine(worker ? capture.ServerRoot : capture.PackRoot, expected.RelativeName);
            heldFile = work.Invoke(() =>
            {
                var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
                if (stream.Length != expected.Length)
                { stream.Dispose(); throw new InvalidDataException("Actual Basalt artifact length differs from its genuine issuer observation."); }
                return stream;
            });
            var hash = await work.ReadAsync(() => SHA256.HashDataAsync(heldFile!, token).AsTask()).ConfigureAwait(false);
            heldFile!.Seek(0, SeekOrigin.Begin);
            if (!Convert.ToHexString(hash).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
            { heldFile.Dispose(); heldFile = null; throw new InvalidDataException("Actual Basalt artifact digest does not match its genuine issuer observation."); }
            // Fresh policy/actor and current private row after ALL artifact reads.
            await work.ReadAsync(() => permissions.ValidateOriginalInferenceAdmissionAsync(admission, work.Run, work.Retain, token)).ConfigureAwait(false);
            current = await work.ReadAsync(() => attempts.GetIssuedAttemptWithinOriginalSourceAsync(admission, work.Run, work.Retain, token)).ConfigureAwait(false);
            if (!ReferenceEquals(current, admission)) throw new UnauthorizedAccessException("The original model admission changed during artifact reads.");
            work.Invoke(() => { installation!.DemandCurrentOriginalInstallation(); permissions.DemandOriginalInferenceAdmission(admission); return 0; });
            held = new HeldLease(this, work, requested, admission, installation!, pin, heldFile, fullPath, expected, capture);
            lock (_gate)
            {
                if (_sealed) throw new ObjectDisposedException(nameof(BasaltNativeArtifactSource));
                _leases.Add(held);
            }
            installation = null; pin = null; heldFile = null;
            work.Published = true;
            return worker ? new WorkerLease(held) : ModelLeaseBase.Create(held);
        }
        catch (Exception cause) { work.Add(null, cause); }
        finally
        {
            await work.JoinRawAsync().ConfigureAwait(false);
            if (held is not null && work.Errors.Count != 0)
            {
                try { await held.CloseOriginalAsync(sourceOwned: true).ConfigureAwait(false); }
                catch (Exception cleanup) { work.Add(null, cleanup); }
            }
            if (heldFile is not null) work.Cleanup(heldFile.Dispose);
            if (pin is not null) await work.CloseAsync(pin).ConfigureAwait(false);
            if (installation is not null) await work.CloseAsync(installation).ConfigureAwait(false);
        }
        work.Throw();
        throw new InvalidDataException("No original Basalt artifact lease was published.");
    }

    private static InferenceEngineException Setup(ModelIdentity model, string missing) =>
        new(new(DulcheErrorCode.ProviderUnavailable, missing, model.StableKey, false));

    private sealed record InstallationCapture(ModelIdentity Model, string ServerRoot, StrataInstalledFile ServerFile,
        string PackRoot, StrataInstalledFile PackFile, InferenceModelRequirements Requirements,
        Uri LoopbackBaseAddress, InferenceEngineSupport? BuildSupport, long? KvBytesPerToken, int[] Devices,
        string? ServePythonPath);

    private static InstallationCapture Capture(BasaltVerifiedInstallationLease installation)
    {
        var requirements = installation.OriginalRequirements;
        return new(installation.OriginalModel, installation.OriginalServerRoot, installation.OriginalServerFile with { },
            installation.OriginalPackRoot, installation.OriginalPackFile with { },
            requirements with
            {
                RequiredFeatures = requirements.RequiredFeatures.ToFrozenSet(StringComparer.Ordinal),
                PreferredEngines = requirements.PreferredEngines is null ? null : Array.AsReadOnly(requirements.PreferredEngines.ToArray())
            },
            installation.OriginalLoopbackBaseAddress,
            installation.OriginalBuildSupport is not { } support ? null : support with
            {
                Architectures = support.Architectures.ToFrozenSet(StringComparer.Ordinal),
                Families = support.Families.ToFrozenSet(StringComparer.Ordinal),
                WeightFormats = support.WeightFormats.ToFrozenSet(StringComparer.Ordinal),
                Quantizations = support.Quantizations.ToFrozenSet(StringComparer.Ordinal),
                Features = support.Features.ToFrozenSet(StringComparer.Ordinal),
                OperatingSystems = support.OperatingSystems.ToFrozenSet(StringComparer.Ordinal),
                CpuArchitectures = support.CpuArchitectures.ToFrozenSet(StringComparer.Ordinal),
                RequiredCpuFeatures = support.RequiredCpuFeatures.ToFrozenSet(StringComparer.Ordinal),
                NativeRegistrations = support.NativeRegistrations?.ToFrozenSet(StringComparer.Ordinal)
            },
            installation.OriginalKvBytesPerToken,
            installation.OriginalCudaDeviceIndices.ToArray(),
            installation.OriginalServePythonPath);
    }

    // Worker + model for one attempt share ONE original attempt pin (the pin lease is
    // non-reentrant; acquiring it twice would block model init behind its own held worker).
    private async Task<IAsyncDisposable?> AcquireSharedPinAsync(Work work, TaskRunAttemptAdmission admission, CancellationToken token)
    {
        SharedPin state; TaskCompletionSource? start = null;
        lock (_gate)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(BasaltNativeArtifactSource));
            if (!_pins.TryGetValue(admission, out state!) || state.Closing)
            {
                if (admission.Lease is not ITaskRunAdmissionCommitLease commit)
                    throw new InvalidOperationException("The genuine original inference commit lease is unavailable.");
                state = new SharedPin(this, work); start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                state.Driver = AcquirePinPublishedAsync(start.Task, state, commit, token); _pins[admission] = state;
            }
            state.Borrows++;
        }
        try { work.Retain(state.Driver); }
        catch (Exception error) { work.Add(state.Driver, error); }
        finally { start?.SetResult(); }
        try
        {
            await state.Driver.ConfigureAwait(false);
            work.Throw();
            if (state.Original is null) throw new UnauthorizedAccessException("The original inference attempt pin was refused.");
            return new PinBorrow(state);
        }
        catch (Exception cause)
        {
            work.Add(state.Driver, cause);
            try { await state.ReleaseAsync().ConfigureAwait(false); } catch (Exception error) { work.Add(null, error); }
            work.Throw(); throw;
        }
    }

    private static async Task AcquirePinPublishedAsync(Task start, SharedPin state, ITaskRunAdmissionCommitLease commit, CancellationToken token)
    {
        await start.ConfigureAwait(false);
        await state.Work.AcquireAsync(() => commit.AcquireOriginalCommitPinAsync(token).AsTask(), value => state.Original = value).ConfigureAwait(false);
        if (state.Original is null) throw new UnauthorizedAccessException("The genuine model-use pin was refused.");
    }

    private sealed class SharedPin(BasaltNativeArtifactSource owner, Work work)
    {
        public Work Work { get; } = work;
        public Task Driver = null!;
        public IAsyncDisposable? Original;
        public int Borrows;
        public bool Closing;
        private Task? _close;
        public Task ReleaseAsync()
        {
            TaskCompletionSource? start = null; Task actual;
            lock (owner._gate)
            {
                if (--Borrows < 0) throw new InvalidOperationException("An original model-use pin borrow was released twice.");
                if (Borrows != 0) return Task.CompletedTask;
                Closing = true; start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _close = ClosePublishedAsync(start.Task); actual = _close;
            }
            start.SetResult(); return actual;
        }
        private async Task ClosePublishedAsync(Task start)
        {
            await start.ConfigureAwait(false);
            try { await Driver.ConfigureAwait(false); } catch (Exception cause) { Work.Add(Driver, cause); }
            if (Original is not null) await Work.CloseAsync(Original).ConfigureAwait(false);
            Work.Throw();
        }
    }

    private sealed class PinBorrow(SharedPin state) : IAsyncDisposable
    {
        private readonly object _gate = new();
        private Task? _close;
        public ValueTask DisposeAsync()
        { lock (_gate) { _close ??= state.ReleaseAsync(); return new(_close); } }
    }

    public void DemandExternalOriginalJoin()
    {
        if (_executing.Value is { Live: true })
            throw new InvalidOperationException("A protected Basalt artifact original cannot join its encompassing source.");
    }

    public ValueTask DisposeAsync()
    {
        DemandExternalOriginalJoin();
        TaskCompletionSource? start = null; Task actual;
        lock (_gate)
        {
            _sealed = true;
            if (_close is null) { start = new(TaskCreationOptions.RunContinuationsAsynchronously); _close = CloseAsync(start.Task); }
            actual = _close;
        }
        start?.SetResult(); return new(actual);
    }

    private async Task CloseAsync(Task start)
    {
        await start.ConfigureAwait(false);
        var errors = new List<Exception>();
        Work[] work; lock (_gate) work = _work.ToArray();
        foreach (var original in work) await Work.JoinAsync(original.Driver, errors).ConfigureAwait(false);
        HeldLease[] leases; lock (_gate) leases = _leases.ToArray();
        foreach (var lease in leases) await Work.JoinAsync(lease.CloseOriginalAsync(sourceOwned: true), errors).ConfigureAwait(false);
        foreach (var original in work)
        {
            await original.JoinRawAsync().ConfigureAwait(false);
            foreach (var cause in original.Errors) Work.AddCause(errors, cause);
        }
        if (errors.Count != 0) throw new AggregateException("Actual Basalt artifact source close failed.", errors);
    }

    private sealed class HeldLease
    {
        private readonly BasaltNativeArtifactSource _issuer;
        private readonly Work _work;
        private readonly BasaltVerifiedInstallationLease _installation;
        private readonly IAsyncDisposable _pin;
        private readonly FileStream _file;
        private Task? _close;
        public HeldLease(BasaltNativeArtifactSource issuer, Work work, ModelIdentity model,
            TaskRunAttemptAdmission admission, BasaltVerifiedInstallationLease installation,
            IAsyncDisposable pin, FileStream file, string fullPath, StrataInstalledFile expected,
            InstallationCapture capture)
        {
            _issuer = issuer; _work = work; Model = model; Admission = admission;
            _installation = installation; _pin = pin; _file = file;
            FullPath = fullPath; Expected = expected; Capture = capture;
            Issuer = issuer;
        }
        public BasaltNativeArtifactSource Issuer { get; }
        public ModelIdentity Model { get; }
        public TaskRunAttemptAdmission Admission { get; }
        public string FullPath { get; }
        public StrataInstalledFile Expected { get; }
        public InstallationCapture Capture { get; }
        public bool Closing;
        public void Demand()
        {
            lock (_issuer._gate) if (Closing || _issuer._sealed) throw new ObjectDisposedException("Original Basalt artifact lease");
            _work.Invoke(() =>
            {
                ((ITaskRunOriginalInferenceAdmissionSource)_issuer._authority).DemandOriginalInferenceAdmission(Admission);
                _installation.DemandCurrentOriginalInstallation();
                if (!_file.CanRead || _file.Length != Expected.Length)
                    throw new IOException("The original held Basalt artifact changed.");
                return 0;
            });
        }
        public Task CloseOriginalAsync(bool sourceOwned = false)
        {
            if (!sourceOwned) _issuer.DemandExternalOriginalJoin();
            TaskCompletionSource? start = null; Task actual;
            lock (_issuer._gate)
            {
                Closing = true;
                if (_close is null) { start = new(TaskCreationOptions.RunContinuationsAsynchronously); _close = ClosePublishedAsync(start.Task); }
                actual = _close;
            }
            start?.SetResult(); return actual;
        }
        private async Task ClosePublishedAsync(Task start)
        {
            await start.ConfigureAwait(false);
            await _work.JoinRawAsync().ConfigureAwait(false);
            _work.Cleanup(_file.Dispose);
            await _work.CloseAsync(_pin).ConfigureAwait(false);
            await _work.CloseAsync(_installation).ConfigureAwait(false);
            _work.Throw();
        }
    }

    private sealed class WorkerLease : BasaltOriginalWorkerLease
    {
        private readonly HeldLease _held;
        public WorkerLease(HeldLease held) { _held = held; Held = held; }
        public HeldLease Held { get; }
        public override BasaltBundledServer OriginalServer => new(
            _held.FullPath, _held.Expected.Sha256, _held.Capture.LoopbackBaseAddress,
            InterpreterPath: null,
            EnvironmentPassthrough: ["PATH", "LD_LIBRARY_PATH"],
            ExplicitEnvironment: _held.Capture.ServePythonPath is { } pythonPath && !string.IsNullOrWhiteSpace(pythonPath)
                ? new Dictionary<string, string> { ["PYTHONPATH"] = pythonPath }
                : null);
        public override void DemandCurrentOriginalBinding() => _held.Demand();
        public override ValueTask DisposeAsync() => new(_held.CloseOriginalAsync());
    }

    private abstract class ModelLeaseBase : BasaltOriginalModelLease
    {
        protected ModelLeaseBase(HeldLease held) { Held = held; }
        public HeldLease Held { get; }
        public static BasaltOriginalModelLease Create(HeldLease held) =>
            held.Capture.KvBytesPerToken is { } kv
                ? new ModelLeaseWithKv(held, kv) : new ModelLease(held);
        public override InferenceModelRequirements Requirements => Held.Capture.Requirements;
        public override string OriginalPackFilePath { get { Held.Demand(); return Held.FullPath; } }
        public override IReadOnlyList<int> ActualCudaDeviceIndices => Array.AsReadOnly(Held.Capture.Devices);
        public override InferenceEngineSupport? OriginalBuildSupport => Held.Capture.BuildSupport;
        public override long OriginalPackSizeBytes { get { Held.Demand(); return Held.Expected.Length; } }
        public override void DemandCurrentOriginalBinding() => Held.Demand();
        public override ValueTask DisposeAsync() => new(Held.CloseOriginalAsync());
    }

    private sealed class ModelLease(HeldLease held) : ModelLeaseBase(held);
    private sealed class ModelLeaseWithKv(HeldLease held, long kv) : ModelLeaseBase(held), IBasaltOriginalKvEstimateSource
    { public long OriginalKvBytesPerToken => kv; }

    private sealed class Work(IInferenceEngineOriginalSourceScope scope) : IInferenceEngineOriginalSourceScope
    {
        public Task<object> Driver = null!;
        public volatile bool Live = true;
        public volatile bool Published;
        private readonly object _gate = new();
        public readonly List<Task> Raw = [];
        public readonly List<Exception> Errors = [];
        public IReadOnlyList<Exception> ErrorList { get { lock (_gate) return Errors.ToArray(); } }

        public T Invoke<T>(Func<T> factory, bool cleanup = false)
        {
            var active = 1; var used = 0; var thread = Environment.CurrentManagedThreadId; T result = default!;
            T InvokeOnce()
            {
                if (Volatile.Read(ref active) != 1 || Environment.CurrentManagedThreadId != thread || Interlocked.Exchange(ref used, 1) != 0)
                    throw new InvalidOperationException("The actual Basalt artifact callback is inactive, foreign-thread or consumed.");
                result = factory(); return result;
            }
            try
            {
                result = Published ? InvokeOnce() : cleanup ? scope.InvokeOriginalCleanup(InvokeOnce) : scope.InvokeOriginalFactory(InvokeOnce);
                if (Volatile.Read(ref used) == 0) throw new InvalidOperationException("The actual Basalt artifact callback was not invoked.");
                return result;
            }
            catch (OperationCanceledException error) { throw new AggregateException("Actual Basalt synchronous artifact factory fault.", error); }
            finally { Interlocked.Exchange(ref active, 0); }
        }
        public void Run(Action body) => Invoke(() => { body(); return 0; });
        public void Retain(Task raw)
        {
            lock (_gate) if (!Raw.Any(item => ReferenceEquals(item, raw))) Raw.Add(raw);
            if (!Published) scope.RetainOriginalTask(raw);
        }
        public void RetainOriginalTask(Task task) => Retain(task);
        public T InvokeOriginalFactory<T>(Func<T> factory) => Invoke(factory);
        public T InvokeOriginalCleanup<T>(Func<T> cleanup) => Invoke(cleanup, cleanup: true);
        public void Add(Task? raw, Exception error)
        {
            lock (_gate)
            {
                AddCause(Errors, error);
                if (raw?.Exception is { } group) { AddCause(Errors, group); foreach (var cause in group.InnerExceptions) AddCause(Errors, cause); }
            }
        }
        public static void AddCause(List<Exception> errors, Exception error)
        { if (!errors.Any(item => ReferenceEquals(item, error))) errors.Add(error); }
        public void Throw()
        {
            lock (_gate)
            {
                if (Errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(Errors[0]).Throw();
                if (Errors.Count != 0) throw new AggregateException("Actual Basalt protected artifact originals failed.", Errors.ToArray());
            }
        }
        public async Task<T> ReadAsync<T>(Func<Task<T>> factory)
        { T result = default!; await AcquireAsync(factory, value => result = value).ConfigureAwait(false); return result; }
        public async Task AcquireAsync<T>(Func<Task<T>> factory, Action<T> retainProduct)
        {
            Task<T>? raw = null;
            try { _ = Invoke(() => { raw = factory(); Retain(raw); return raw; }); } catch (Exception error) { Add(raw, error); }
            if (raw is not null)
            { try { var product = await raw.ConfigureAwait(false); retainProduct(product); } catch (Exception error) { Add(raw, error); } }
            Throw(); if (raw is null) throw new InvalidOperationException("No original Basalt artifact Task was acquired.");
        }
        public async Task ReadAsync(Func<Task> factory)
        {
            Task? raw = null;
            try { _ = Invoke(() => { raw = factory(); Retain(raw); return raw; }); } catch (Exception error) { Add(raw, error); }
            if (raw is not null) { try { await raw.ConfigureAwait(false); } catch (Exception error) { Add(raw, error); } }
            Throw(); if (raw is null) throw new InvalidOperationException("No original Basalt artifact Task was acquired.");
        }
        public void Cleanup(Action close)
        { try { _ = Invoke(() => { close(); return 0; }, cleanup: true); } catch (Exception error) { Add(null, error); } }
        public async Task CloseAsync(IAsyncDisposable resource)
        {
            Task? raw = null;
            try { _ = Invoke(() => { raw = resource.DisposeAsync().AsTask(); Retain(raw); return raw; }, cleanup: true); }
            catch (Exception error) { Add(raw, error); }
            if (raw is not null) { try { await raw.ConfigureAwait(false); } catch (Exception error) { Add(raw, error); } }
        }
        public async Task JoinRawAsync()
        { Task[] raw; lock (_gate) raw = Raw.ToArray(); foreach (var actual in raw) { try { await actual.ConfigureAwait(false); } catch (Exception error) { Add(actual, error); } } }
        public static async Task JoinAsync(Task actual, List<Exception> errors)
        {
            try { await actual.ConfigureAwait(false); }
            catch (Exception error) { AddCause(errors, error); if (actual.Exception is { } group) { AddCause(errors, group); foreach (var cause in group.InnerExceptions) AddCause(errors, cause); } }
        }
    }
}

public static class BasaltOriginalLeaseTaskExtensions
{
    public static async Task<BasaltOriginalModelLease> ContinueBasaltModel(this Task<object> original)
        => (BasaltOriginalModelLease)await original.ConfigureAwait(false);
    public static async Task<BasaltOriginalWorkerLease> ContinueBasaltWorker(this Task<object> original)
        => (BasaltOriginalWorkerLease)await original.ConfigureAwait(false);
}
