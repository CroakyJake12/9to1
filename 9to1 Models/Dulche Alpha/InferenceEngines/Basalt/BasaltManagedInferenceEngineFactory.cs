using System.Collections.Frozen;
using Haven.Application;
using Haven.Core;

namespace Dulche.Runtime;

/// <summary>Actual owned Basalt server -> SAME managed frame/context owner. Mirrors the Strata
/// factory custody (publication gate, original-scope ownership of every acquisition, issued-
/// lease cleanup checks, tools probe under the original admission) without introducing a
/// second router, tool protocol, context issuer or readiness grant. Selection itself stays in
/// the canonical dispatcher/compatibility registry; this factory only ever builds the one
/// session it was leased for, and fails closed when the candidate profile, held pack, bundled
/// server digest or configured target do not match their leased identities.</summary>
public sealed class BasaltManagedInferenceEngineFactory : IInferenceEngineAdapterFactory
{
    private readonly string _providerId;
    private readonly Uri _target;
    private readonly TaskRunAttemptAdmission _modelUseAdmission;
    private readonly IOriginalBasaltWorkerSource? _binaries;
    private readonly IOriginalBasaltModelSource? _models;
    private readonly IProviderConfigurationStore _configurations;
    private readonly TaskExecutionCoordinator _coordinator;
    private readonly ITaskRunOriginalFrameOwner _frames;
    private readonly IOriginalDulcheProviderToolSource? _tools;
    private readonly IOriginalDulcheProviderContextSource? _contexts;
    private readonly ITaskRunProviderContextAuthority? _contextAuthority;
    private readonly BasaltCandidateProfile _profile;
    private readonly object _custodyGate = new();
    private int _admissions;
    private readonly List<object> _originalProducts = [];
    private readonly List<Task> _originalAcquisitions = [];

    public BasaltManagedInferenceEngineFactory(string providerId, Uri originalConfiguredTarget,
        TaskRunAttemptAdmission sameModelUseAdmission, IOriginalBasaltWorkerSource? binaries,
        IOriginalBasaltModelSource? models, IProviderConfigurationStore configurations,
        TaskExecutionCoordinator coordinator, ITaskRunOriginalFrameOwner frames,
        IOriginalDulcheProviderToolSource? tools, IOriginalDulcheProviderContextSource? contexts,
        ITaskRunProviderContextAuthority? contextAuthority, BasaltCandidateProfile profile)
    {
        _providerId = providerId; _target = originalConfiguredTarget;
        _modelUseAdmission = sameModelUseAdmission; _binaries = binaries; _models = models;
        _configurations = configurations; _coordinator = coordinator; _frames = frames;
        _tools = tools; _contexts = contexts; _contextAuthority = contextAuthority;
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
    }

    public async Task<OriginalInferenceEngineLease> CreateOriginalAsync(ModelIdentity sameModel,
        IInferenceEngineOriginalSourceScope originalScope, CancellationToken cancellationToken)
    {
        if (sameModel.ProviderId != _providerId)
            throw new UnauthorizedAccessException("The model belongs to another configured provider.");
        // Inactive by default: no acquisition happens until an explicit pinned profile exists.
        if (_profile.Refusal(sameModel) is { } refusal) throw refusal;
        var models = _models; var binaries = _binaries;
        if (models is null || binaries is null || _modelUseAdmission is null)
            throw new InferenceEngineException(new(DulcheErrorCode.ProviderUnavailable,
                "Basalt setup requires actual protected installed-server and Basalt pack owners.", sameModel.StableKey, false));
        lock (_custodyGate) { if (_admissions >= 128) throw new InvalidOperationException("Original Basalt factory custody is full."); _admissions++; }

        Task<BasaltOriginalModelLease>? acquisition = null;
        Task<BasaltServerWorker>? creation = null;
        Task<ProviderConfiguration?>? currentConfiguration = null;
        Task<BasaltOriginalWorkerLease>? binaryAcquisition = null;
        BasaltOriginalWorkerLease? originalBinary = null;
        bool modelOwned = false, binaryOwned = false, toolsObserved = false;
        Task<bool>? toolProbe = null;
        Task<TaskRunAttemptAdmission?>? toolAdmissionLookup = null;
        BasaltOriginalModelLease? originalModel = null;
        IBasaltNativeWorker? worker = null;
        ManagedProviderDulcheAdapter? adapter = null;
        try
        {
            binaryAcquisition = ManagedEngineLease.Own(originalScope, () => binaries.AcquireOriginalAsync(_modelUseAdmission, originalScope, cancellationToken));
            lock (_custodyGate) _originalAcquisitions.Add(binaryAcquisition);
            originalBinary = await binaryAcquisition.ConfigureAwait(false);
            if (originalBinary is not null) lock (_custodyGate) _originalProducts.Add(originalBinary);
            originalScope.InvokeOriginalCleanup(() =>
            {
                if (originalBinary is null || !binaries.IsIssuedOriginalWorkerLease(originalBinary, _modelUseAdmission))
                    throw new UnauthorizedAccessException("Returned Basalt server release ownership remains unknown; its source must retain and drain it.");
                binaryOwned = true; return true;
            });
            var heldBinary = originalBinary ?? throw new InvalidOperationException("No actual issued Basalt server lease was returned.");
            originalScope.InvokeOriginalFactory(() => { heldBinary.DemandCurrentOriginalBinding(); return true; });
            var bundled = originalScope.InvokeOriginalFactory(() =>
            {
                var server = heldBinary.OriginalServer;
                if (server is null || !server.BaseAddress.IsLoopback || server.BaseAddress != _target)
                    throw new UnauthorizedAccessException("The actual bundled Basalt server does not publish the SAME configured loopback target.");
                return server;
            });

            acquisition = ManagedEngineLease.Own(originalScope, () => models.AcquireOriginalAsync(sameModel, _modelUseAdmission, originalScope, cancellationToken));
            lock (_custodyGate) _originalAcquisitions.Add(acquisition);
            originalModel = await acquisition.ConfigureAwait(false);
            if (originalModel is not null) lock (_custodyGate) _originalProducts.Add(originalModel);
            originalScope.InvokeOriginalCleanup(() =>
            {
                if (originalModel is null || !models.IsIssuedOriginalModelLease(originalModel, sameModel, _modelUseAdmission))
                    throw new UnauthorizedAccessException("Returned Basalt pack release ownership remains unknown; its source must retain and drain it.");
                modelOwned = true; return true;
            });
            var heldModel = originalModel ?? throw new InvalidOperationException("No actual issued Basalt pack lease was returned.");
            var requirements = originalScope.InvokeOriginalFactory(() =>
            {
                heldModel.DemandCurrentOriginalBinding(); heldBinary.DemandCurrentOriginalBinding();
                if (heldModel.Requirements.Model != sameModel) throw new InvalidDataException("The authentic Basalt pack lease names another model.");
                if (heldModel.Requirements.WeightFormat != "Basalt" || heldModel.Requirements.Topology != "centralized")
                    throw new NotSupportedException("This factory preserves version-2 Basalt packs and centralized topology only.");
                return heldModel.Requirements;
            });
            var packSizeBytes = originalScope.InvokeOriginalFactory(() =>
            {
                heldModel.DemandCurrentOriginalBinding();
                var sized = heldModel.OriginalPackSizeBytes;
                if (sized <= 0 && File.Exists(heldModel.OriginalPackFilePath))
                    sized = new FileInfo(heldModel.OriginalPackFilePath).Length;
                heldModel.DemandCurrentOriginalBinding();
                return sized;
            });
            var plan = originalScope.InvokeOriginalFactory(() =>
            {
                InferenceHardware? hardware = heldModel is IBasaltOriginalHardwareBinding basaltHardware
                    ? basaltHardware.OriginalHardwareObservation
                    : heldModel is IStrataOriginalHardwareBinding strataHardware
                        ? strataHardware.OriginalHardwareObservation : null;
                var kv = _profile.KvBytesPerToken
                    ?? (heldModel is IBasaltOriginalKvEstimateSource kvSource ? kvSource.OriginalKvBytesPerToken : null);
                var planned = BasaltConcurrencyPolicy.Compute(requirements, hardware, kv, _profile.MaxRunningCap,
                    policy: _profile.ConcurrencyPolicy, requestsPerEndpointCap: _profile.RequestsPerEndpointCap);
                // Fail closed: a refused guaranteed plan never launches a server claiming
                // slots the measured budget cannot support. The dispatcher may still try the
                // next compatible engine in Automatic mode; manual Basalt never substitutes.
                if (!planned.Admitted || planned.Slots < 1)
                    throw new InferenceEngineException(new(DulcheErrorCode.OutOfMemory,
                        "Basalt agent concurrency admission refused: " + planned.Reason, sameModel.StableKey, false));
                return planned;
            });

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            creation = ManagedEngineLease.Own(originalScope, () =>
            {
                heldBinary.DemandCurrentOriginalBinding();
                return BasaltServerWorker.CreateOwnedAfterPublicationAsync(start.Task, bundled, heldModel, plan, _profile, cancellationToken);
            });
            lock (_custodyGate) _originalAcquisitions.Add(creation);
            start.SetResult();
            worker = await creation.ConfigureAwait(false);
            lock (_custodyGate) _originalProducts.Add(worker);

            if (_modelUseAdmission.Lease.Candidate.RequiredCapabilities.Contains("Tools", StringComparer.Ordinal))
            {
                toolAdmissionLookup = ManagedEngineLease.Own(originalScope, () => _coordinator.GetIssuedAttemptWithinOriginalSourceAsync(
                    _modelUseAdmission, callback => originalScope.InvokeOriginalFactory(() => { callback(); return true; }), originalScope.RetainOriginalTask, cancellationToken));
                lock (_custodyGate) _originalAcquisitions.Add(toolAdmissionLookup);
                if (!ReferenceEquals(await toolAdmissionLookup.ConfigureAwait(false), _modelUseAdmission))
                    throw new UnauthorizedAccessException("The original Task attempt changed before its Basalt tool probe.");
                toolProbe = ManagedEngineLease.Own(originalScope, () => worker.ProbeOriginalStructuredToolsAsync(cancellationToken));
                lock (_custodyGate) _originalAcquisitions.Add(toolProbe);
                if (!await toolProbe.ConfigureAwait(false))
                    throw new NotSupportedException("No actual Basalt structured-tool probe succeeded.");
                toolAdmissionLookup = ManagedEngineLease.Own(originalScope, () => _coordinator.GetIssuedAttemptWithinOriginalSourceAsync(
                    _modelUseAdmission, callback => originalScope.InvokeOriginalFactory(() => { callback(); return true; }), originalScope.RetainOriginalTask, cancellationToken));
                lock (_custodyGate) _originalAcquisitions.Add(toolAdmissionLookup);
                if (!ReferenceEquals(await toolAdmissionLookup.ConfigureAwait(false), _modelUseAdmission))
                    throw new UnauthorizedAccessException("The original Task attempt changed during its Basalt tool probe.");
                toolsObserved = originalScope.InvokeOriginalFactory(() => worker.OriginalStructuredToolsAvailable);
                if (!toolsObserved) throw new NotSupportedException("The actual Basalt Tools proof is no longer current.");
            }

            currentConfiguration = ManagedEngineLease.Own(originalScope, () => _configurations.GetAsync(_providerId, cancellationToken));
            lock (_custodyGate) _originalAcquisitions.Add(currentConfiguration);
            var configuration = await currentConfiguration.ConfigureAwait(false);
            adapter = originalScope.InvokeOriginalFactory(() =>
            {
                if (configuration is null || !configuration.IsEnabled || configuration.Id != _providerId
                    || configuration.Kind != ModelProviderKind.OpenAICompatible || !configuration.IsLocal
                    || !Uri.TryCreate(configuration.Endpoint, UriKind.Absolute, out var target) || target != _target)
                    throw new UnauthorizedAccessException("The original configured local Basalt target changed during initialization.");
                var capabilities = new HashSet<ToolCapability> { ToolCapability.Text, ToolCapability.Streaming };
                if (toolsObserved) capabilities.Add(ToolCapability.Tools);
                if (worker.SupportsVision) capabilities.Add(ToolCapability.Vision);
                var descriptor = new ProviderModelDescriptor(_providerId, true,
                    new ModelDescriptor(sameModel.ModelId, packSizeBytes, "Basalt", "", requirements.Quantization,
                        capabilities.ToFrozenSet(), DateTimeOffset.UtcNow),
                    requirements.ContextTokens, sameModel.ModelId);
                var raw = new BasaltRawModelProvider(_providerId, worker, descriptor);
                return ManagedProviderDulcheAdapter.CreateOriginalBasaltProvider(raw, _target, _coordinator, _frames,
                    _tools, _contexts, _contextAuthority);
            });
            var lease = originalScope.InvokeOriginalFactory(() =>
            {
                // Success transfers exactly-one custody of the held pack + server leases to
                // the returned engine lease (closed after the worker). The worker itself
                // never disposes the pack lease, so failure paths below close it once.
                var custody = new CustodyLease(heldModel, heldBinary);
                return new ManagedEngineLease(adapter, worker, custody,
                    new ManagedInferenceEngineRequestSource(adapter.ObserveOriginalRawModelProvider(), sameModel, _coordinator,
                        worker.Model.ContextTokens) { BasaltNative = true });
            });
            return lease;
        }
        catch (Exception cause)
        {
            var errors = new List<Exception>();
            ManagedEngineLease.AddTask(errors, cause, (Task?)currentConfiguration ?? (Task?)toolAdmissionLookup ?? (Task?)toolProbe ?? (Task?)creation ?? (Task?)acquisition ?? binaryAcquisition);
            // The worker never disposes the held pack lease (see CustodyLease), so every
            // failure path closes model+binary exactly once below, after adapter/worker.
            try { await ManagedEngineLease.CloseFailedAsync(adapter, worker, originalScope, errors).ConfigureAwait(false); }
            catch (Exception error) { ManagedEngineLease.Add(errors, error); }
            Task? modelClose = null;
            if (modelOwned && originalModel is not null)
                try { modelClose = ManagedEngineLease.OwnCleanup(originalScope, () => originalModel.DisposeAsync().AsTask()); }
                catch (Exception error) { ManagedEngineLease.Add(errors, error); }
            if (modelClose is not null) await ManagedEngineLease.Join(modelClose, errors).ConfigureAwait(false);
            Task? binaryClose = null;
            if (binaryOwned && originalBinary is not null)
                try { binaryClose = ManagedEngineLease.OwnCleanup(originalScope, () => originalBinary.DisposeAsync().AsTask()); }
                catch (Exception error) { ManagedEngineLease.Add(errors, error); }
            if (binaryClose is not null) await ManagedEngineLease.Join(binaryClose, errors).ConfigureAwait(false);
            ManagedEngineLease.Throw(errors);
            throw;
        }
    }

    /// <summary>Exactly-once close of the held pack and server leases, in that order, after
    /// the worker's own close (ManagedEngineLease closes adapter, then worker, then this
    /// custody). A repeated dispose returns the same close task and never re-closes.</summary>
    private sealed class CustodyLease(IAsyncDisposable model, IAsyncDisposable binary) : IAsyncDisposable
    {
        private readonly object _gate = new();
        private Task? _close;
        public ValueTask DisposeAsync()
        {
            lock (_gate) _close ??= Close();
            return new(_close);
        }
        private async Task Close()
        {
            var errors = new List<Exception>();
            try { await model.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { ManagedEngineLease.Add(errors, error); }
            try { await binary.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { ManagedEngineLease.Add(errors, error); }
            ManagedEngineLease.Throw(errors);
        }
    }
}
