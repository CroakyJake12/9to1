using System.Text.Json;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;
namespace HavenOS.Home.Core;

/// <summary>Actual initial READ admission over a SAME privately issued Files selection. This
/// does not authorize the later manifest setup effects. Physical root/capture settlement remains
/// owned by Files/kernel; no held Home store lease is carried across those source validations.</summary>
public sealed class HomeDeveloperProjectReadAdmissionSource : IDeveloperProjectOriginalReadAdmissionSource,
    IDeveloperProjectOriginalReadRetirementSource, ICanonicalResourceAccessResolver, IDeveloperExactFileContentAdmissionSource, IAsyncDisposable
{
    public const string ReadAction = "dev.project.source.read";
    public const string ExactFileReadAction = "dev.project.selected-file.read";
    public const string RegisteredReadAction = "dev.project.registered.source.read";
    public const string RegisteredReadObjectKind = "dev.project.registered.source";

    internal static bool IsRegisteredSelectionScope(ResourceScope scope) =>
        scope.Kind == "dev.project.source" && scope.Access == ResourceAccess.Read &&
        scope.Id.StartsWith("dev-project-source:", StringComparison.Ordinal) &&
        scope.Revision is { Length: 64 } revision && revision.All(Uri.IsHexDigit);
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly HomeResourceOperationBroker _broker;
    private readonly HomePermissionTrustService _permissions;
    private readonly Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> _selections;
    private readonly Func<string, CancellationToken, Task>? _presentReview;
    private readonly object _sync = new();
    private readonly Dictionary<IDeveloperProjectOriginalReadSelection, Read> _reads = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DeveloperExactFileReadBinding, Read> _fileReads = new(ReferenceEqualityComparer.Instance);
    private Read[] AllReadDrivers() => _reads.Values.Concat(_fileReads.Values).ToArray();
    private volatile bool _sealed; private Task? _close; private readonly CloudflareOriginalTaskLedger _closeStages = new();
    public HomeDeveloperProjectReadAdmissionSource(FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
        HomeResourceOperationBroker broker, HomePermissionTrustService permissions,
        Func<IDeveloperProjectOriginalPhysicalReadSelectionSource> selections,
        Func<string, CancellationToken, Task>? presentReview = null)
    {
        if (!profiles.IsBoundToStore(store) || !permissions.IsBoundToStore(store) || !broker.IsBoundToPermissions(permissions))
            throw new InvalidOperationException("SAME actual Home store/profile/broker/policy required.");
        _profiles = profiles; _broker = broker; _permissions = permissions; _selections = selections; _presentReview = presentReview;
    }
    public string ResourceKind => "dev.project.source";
    public void DemandExternalOriginalReadAdmissionJoin()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        Read[] originals; lock (_sync) originals = AllReadDrivers();
        foreach (var original in originals) original.DemandExternalJoin();
    }
    public void RequestOriginalReadRetirement()
    {
        Read[] originals; lock (_sync) { _sealed = true; originals = AllReadDrivers(); }
        foreach (var original in originals) original.RequestRetirement();
    }
    public Task CloseAndDrainOriginalReadsAsync()
    {
        DemandExternalOriginalReadAdmissionJoin();
        lock (_sync)
        {
            if (_close is not null) return _close; _sealed = true; var originals = AllReadDrivers();
            var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _closeStages.BindOriginalOwner(this);
            _close = ClosePublishedAsync(begin.Task, originals); begin.SetResult(); return _close;
        }
    }
    private async Task ClosePublishedAsync(Task begin, Read[] originals)
    {
        await begin.ConfigureAwait(false); using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
        var errors = new List<Exception>(); foreach (var original in originals) original.RequestRetirement();
        foreach (var original in originals)
            try { await _closeStages.AwaitAsync(_closeStages.Invoke(() => original.DisposeAsync())).ConfigureAwait(false); }
            catch (Exception cause) { errors.Add(cause); }
        if (errors.Count != 0) throw new AggregateException("Actual Home project READ originals failed to drain.", errors);
    }
    public ValueTask DisposeAsync() => new(CloseAndDrainOriginalReadsAsync());
    public Task<IDeveloperProjectOriginalReadAdmission> AcquireOriginalAsync(IDeveloperProjectOriginalReadSelection selection, CancellationToken token)
        => AcquireOriginalAsync(selection, token, presentReview: null);

    public Task<IDeveloperProjectOriginalReadAdmission> AcquireOriginalAsync(IDeveloperProjectOriginalReadSelection selection,
        CancellationToken token, Func<string, CancellationToken, Task>? presentReview) =>
        AcquireCore(selection, null, token, presentReview, allowDeclinedOutcome: false).RequiredOriginalAcquisition;

    /// <summary>Only an exact Home request explicitly declined by the owner settles with no admission.
    /// This opt-in is for an interactive, optional registration gesture; it cannot return a capability on decline.</summary>
    public Task<IDeveloperProjectOriginalReadAdmission?> TryAcquireOriginalSelectedProjectReadAsync(
        IDeveloperProjectOriginalReadSelection selection, CancellationToken token,
        Func<string, CancellationToken, Task> presentReview)
    {
        ArgumentNullException.ThrowIfNull(presentReview);
        return AcquireCore(selection, null, token, presentReview, allowDeclinedOutcome: true).OriginalAcquisition;
    }

    /// <summary>Explicit opt-in for the owner's native Build workbench. Passing a project path,
    /// copied descriptor, or task identity does not qualify for this separate READ action.</summary>
    public Task<IDeveloperProjectOriginalReadAdmission> AcquireOriginalRegisteredProjectReadAsync(
        IDeveloperProjectOriginalReadSelection selection, IDeveloperOriginalRegisteredProjectDescriptor actualDescriptor,
        CancellationToken token, Func<string, CancellationToken, Task> presentReview)
    {
        ArgumentNullException.ThrowIfNull(actualDescriptor);
        ArgumentNullException.ThrowIfNull(presentReview);
        return AcquireCore(selection, actualDescriptor, token, presentReview, allowDeclinedOutcome: false).RequiredOriginalAcquisition;
    }

    /// <summary>Optional restored Explorer READ, with the same exact registered admission.
    /// Only the matching explicit Home denial may settle without a read capability.</summary>
    public Task<IDeveloperProjectOriginalReadAdmission?> TryAcquireRestoredExplorerReadAsync(
        IDeveloperProjectOriginalReadSelection selection, IDeveloperOriginalRegisteredProjectDescriptor actualDescriptor,
        CancellationToken token, Func<string, CancellationToken, Task> presentReview)
    {
        ArgumentNullException.ThrowIfNull(actualDescriptor);
        ArgumentNullException.ThrowIfNull(presentReview);
        return AcquireCore(selection, actualDescriptor, token, presentReview, allowDeclinedOutcome: true).OriginalAcquisition;
    }

    public Task<IDeveloperProjectOriginalReadAdmission> AcquireExactRegisteredFileContentAsync(
        DeveloperExactFileReadBinding binding, CancellationToken token, Func<string, CancellationToken, Task> presentReview) =>
        AcquireSelectedFile(binding, token, presentReview, false).RequiredOriginalAcquisition;

    // Only an explicit, observed decline of this exact request yields a null result.
    public Task<IDeveloperProjectOriginalReadAdmission?> TryAcquireSelectedFileAsync(
        DeveloperExactFileReadBinding binding, CancellationToken token, Func<string, CancellationToken, Task> presentReview) =>
        AcquireSelectedFile(binding, token, presentReview, true).OriginalAcquisition;

    private Read AcquireSelectedFile(DeveloperExactFileReadBinding binding, CancellationToken token,
        Func<string, CancellationToken, Task> presentReview, bool optional)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(presentReview);
        DemandExternalOriginalReadAdmissionJoin();
        lock (_sync)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(HomeDeveloperProjectReadAdmissionSource));
            if (!_reads.TryGetValue(binding.Selection, out var metadata) || !ReferenceEquals(metadata, binding.MetadataRead) ||
                metadata.Action != RegisteredReadAction)
                throw new UnauthorizedAccessException("Selected-file content requires the exact original registered project READ.");
            if (_fileReads.TryGetValue(binding, out var original))
                return original.HasExactDescriptor(null, optional) ? original :
                    throw new UnauthorizedAccessException("The selected file has an outstanding read with a different lifetime.");
            if (_fileReads.Count >= 128) throw new InvalidOperationException("Selected-file READ custody is full.");
            var read = new Read(this, binding.Selection, null, presentReview, optional, binding);
            _fileReads.Add(binding, read);
            read.Start(token);
            return read;
        }
    }

    public Task ValidateExactFileContentAdmissionAsync(DeveloperExactFileReadBinding binding,
        IDeveloperProjectOriginalReadAdmission contentAdmission, CancellationToken token)
    {
        Read read;
        lock (_sync)
            read = _fileReads.TryGetValue(binding, out var issued) && ReferenceEquals(issued, contentAdmission)
                ? issued : throw new UnauthorizedAccessException("The same selected-file Home content claim is required.");
        return read.RevalidateOriginalAsync(token);
    }

    private Read AcquireCore(IDeveloperProjectOriginalReadSelection selection,
        IDeveloperOriginalRegisteredProjectDescriptor? descriptor, CancellationToken token,
        Func<string, CancellationToken, Task>? presentReview, bool allowDeclinedOutcome)
    {
        DemandExternalOriginalReadAdmissionJoin();
        lock (_sync)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(HomeDeveloperProjectReadAdmissionSource));
            if (_reads.TryGetValue(selection, out var original))
                return original.HasExactDescriptor(descriptor, allowDeclinedOutcome) ? original
                    : throw new UnauthorizedAccessException("The original READ selection is already bound to a different action.");
            if (_reads.Count >= 128) throw new InvalidOperationException("Unresolved original READ custody is full.");
            var read = new Read(this, selection, descriptor, presentReview ?? _presentReview, allowDeclinedOutcome);
            _reads.Add(selection, read); read.Start(token); return read;
        }
    }
    public Task ValidateOriginalAsync(IDeveloperProjectOriginalReadSelection selection, IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
    {
        Read original;
        lock (_sync)
            original = admission is Read actual && _reads.TryGetValue(selection, out var issued) && ReferenceEquals(actual, issued)
                ? actual : throw new UnauthorizedAccessException("SAME original Home READ issuer/selection required.");
        return original.RevalidateOriginalAsync(token);
    }
    public Task ValidateOriginalRegisteredPurposeAsync(IDeveloperProjectOriginalReadSelection selection,
        IDeveloperOriginalRegisteredProjectDescriptor descriptor, IDeveloperProjectOriginalReadAdmission admission,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Read original;
        lock (_sync)
            original = admission is Read actual && _reads.TryGetValue(selection, out var issued) &&
                ReferenceEquals(actual, issued) && actual.HasExactRegisteredPurpose(descriptor)
                ? actual : throw new UnauthorizedAccessException("SAME original registered human READ and descriptor required.");
        return original.RevalidateOriginalAsync(token);
    }
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
    {
        lock (_sync)
        {
            var original = !_sealed && (action is ReadAction or RegisteredReadAction or ExactFileReadAction)
                ? AllReadDrivers().SingleOrDefault(x => x.Action == action && x.HasOriginalScope(actor, scope)) : null;
            return original is null
                ? ValueTask.FromResult(new ResourceAccessDecision(false, "DEV_ORIGINAL_READ_SCOPE_REQUIRED", actor.ActorId, scope.Revision, actor.OrganisationId))
                : new(original.StartOriginalEvaluation(actor, scope, token));
        }
    }
    private sealed class Read(HomeDeveloperProjectReadAdmissionSource owner,
        IDeveloperProjectOriginalReadSelection selection, IDeveloperOriginalRegisteredProjectDescriptor? registeredDescriptor,
        Func<string, CancellationToken, Task>? presentReview, bool allowDeclinedOutcome,
        DeveloperExactFileReadBinding? exactFile = null)
        : IDeveloperProjectOriginalReadAdmission
    {
        private readonly object _gate = new(); private readonly CloudflareOriginalTaskLedger _stages = new();
        private readonly CloudflareOriginalTaskLedger _closingStages = new();
        private Task<IDeveloperProjectOriginalReadAdmission?> _acquisition = null!;
        private Task<IDeveloperProjectOriginalReadAdmission>? _requiredAcquisition;
        private readonly List<Task> _validations = []; private readonly List<Task> _evaluations = []; private CancellationTokenSource? _stop;
        private CancellationToken _callerToken, _stopToken; private bool _sealed;
        private AuthenticatedResourceActor? _actor; private ResourceScope[] _scopes = [];
        private HomeResourcePreparedReview? _review; private HomeResourceExecutionCapability? _capability;
        private HomeClaimedResourceAttestation? _attestation; private Task? _close;
        private bool _exactRegisteredReadClaimed;
        internal string Action => exactFile is not null ? ExactFileReadAction : registeredDescriptor is null ? ReadAction : RegisteredReadAction;
        private readonly string _exactFileScopeId = "dev-project-file:" + Guid.NewGuid().ToString("N");
        internal bool HasExactRegisteredPurpose(IDeveloperOriginalRegisteredProjectDescriptor descriptor) =>
            registeredDescriptor is not null && ReferenceEquals(registeredDescriptor, descriptor);
        internal bool HasExactDescriptor(IDeveloperOriginalRegisteredProjectDescriptor? descriptor, bool allowDecline) =>
            ReferenceEquals(registeredDescriptor, descriptor) && allowDecline == allowDeclinedOutcome;
        private int _finiteCalls; private readonly List<Task> _finiteAdmissions = [];
        private IDeveloperProjectOriginalPhysicalReadSelectionSource _source = null!;
        internal Task<IDeveloperProjectOriginalReadAdmission?> OriginalAcquisition => _acquisition;
        internal Task<IDeveloperProjectOriginalReadAdmission> RequiredOriginalAcquisition => _requiredAcquisition
            ?? throw new InvalidOperationException("An optional READ does not expose a required acquisition.");
        internal void DemandExternalJoin() => CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        internal void RequestRetirement() { lock (_gate) _sealed = true; }
        private void DemandLive()
        {
            lock (owner._sync) lock (_gate) if (owner._sealed || _sealed) throw new ObjectDisposedException("Original project READ admission");
        }
        internal bool HasOriginalScope(AuthenticatedResourceActor actor, ResourceScope scope)
        { lock (_gate) return !_sealed && _actor == actor && _scopes.Any(actual => actual == scope); }
        internal Task<ResourceAccessDecision> StartOriginalEvaluation(AuthenticatedResourceActor actor, ResourceScope scope, CancellationToken token)
        {
            // Owner gate is held by the public resolver during this callback-free publication.
            lock (_gate)
            {
                if (_sealed || owner._sealed) return Task.FromResult(new ResourceAccessDecision(false, "DEV_ORIGINAL_READ_RETIRED", actor.ActorId, scope.Revision, actor.OrganisationId));
                var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var original = EvaluatePublishedAsync(begin.Task, actor, scope, token); _evaluations.Add(original); begin.SetResult(); return original;
            }
        }
        private async Task<ResourceAccessDecision> EvaluatePublishedAsync(Task begin, AuthenticatedResourceActor actor, ResourceScope scope, CancellationToken token)
        {
            await begin.ConfigureAwait(false); using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            await ValidateSourceAsync(actor, token).ConfigureAwait(false);
            var current = await ActorAsync(token).ConfigureAwait(false);
            return new(!owner._sealed && current == actor && HasOriginalScope(actor, scope), "DEV_ORIGINAL_SOURCE_READ", actor.ActorId, scope.Revision, actor.OrganisationId);
        }
        internal void Start(CancellationToken token)
        {
            _stages.BindOriginalOwner(this);
            _callerToken = token;
            var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _acquisition = AcquirePublishedAsync(begin.Task, token);
            if (!allowDeclinedOutcome) _requiredAcquisition = RequireAdmissionAsync(_acquisition);
            begin.SetResult();
        }
        private static async Task<IDeveloperProjectOriginalReadAdmission> RequireAdmissionAsync(
            Task<IDeveloperProjectOriginalReadAdmission?> original) =>
            await original.ConfigureAwait(false) ?? throw new InvalidOperationException("A required original READ must be admitted.");
        internal async Task<AuthenticatedResourceActor> ActorAsync(CancellationToken token) =>
            await _stages.AwaitAsync(_stages.Invoke(() => owner._profiles.GetCurrentAsync(token))).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Open the genuine installed DeviceLocal Home profile before reading project source.");
        internal async Task ValidateSourceAsync(AuthenticatedResourceActor actor, CancellationToken token)
        {
            DemandLive();
            if (!_stages.Invoke(() => ReferenceEquals(owner._selections(), _source) && _source.IsIssuedOriginal(selection))) throw new UnauthorizedAccessException("The original configured selection issuer retired.");
            await _stages.AwaitAsync(_stages.Invoke(() => _source.RevalidateOriginalAsync(selection, actor, token))).ConfigureAwait(false);
            if (!_stages.Invoke(() => _source.IsIssuedOriginal(selection))) throw new UnauthorizedAccessException("The actual selected root retired during source validation.");
            if (registeredDescriptor is not null && !_stages.Invoke(() =>
                _source is IDeveloperOriginalRegisteredProjectSelectionSource registered &&
                registeredDescriptor.OriginalActor == actor &&
                registered.HasOriginalRegisteredReadTrustIdentity(selection, registeredDescriptor)))
                throw new UnauthorizedAccessException("The exact saved-project registration and actor are required for the registered READ.");
            if (exactFile is not null &&
                (_source is not IDeveloperExactFileContentSelectionSource exact ||
                !_stages.Invoke(() => exact.IsIssuedOriginalExactFileBinding(exactFile)) ||
                !await _stages.AwaitAsync(_stages.Invoke(() =>
                    exact.RevalidateOriginalExactFileBindingAsync(exactFile, token))).ConfigureAwait(false)))
                throw new UnauthorizedAccessException("The exact selected file changed or is no longer held.");
            DemandLive();
        }
        private async Task<IDeveloperProjectOriginalReadAdmission?> AcquirePublishedAsync(Task begin, CancellationToken token)
        {
            await begin.ConfigureAwait(false); using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            try
            {
                return await AcquirePublishedCoreAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested &&
                !error.CancellationToken.Equals(token))
            {
                // Preserve the caller's exact cancellation token through the internal linked
                // stop source so the owning route can recognize its cooperative close.
                throw new OperationCanceledException(error.Message, error, token);
            }
        }
        private async Task<IDeveloperProjectOriginalReadAdmission?> AcquirePublishedCoreAsync(CancellationToken token)
        {
            return await _stages.RunToOriginalSettlementAsync<IDeveloperProjectOriginalReadAdmission?>(async () =>
            {
                DemandLive();
                _source = _stages.Invoke(() => owner._selections()) ?? throw new InvalidOperationException("Configured original Files selection issuer is unavailable.");
                if (!_stages.Invoke(() => _source.IsIssuedOriginal(selection))) throw new UnauthorizedAccessException("A path/descriptor cannot replace the SAME configured original Files selection.");
                var stop = _stages.Invoke(() => CancellationTokenSource.CreateLinkedTokenSource(token));
                lock (_gate) { _stop = stop; _stopToken = stop.Token; if (_sealed || owner._sealed) throw new ObjectDisposedException("Original project READ admission"); }
                _actor = await ActorAsync(_stop.Token).ConfigureAwait(false); await ValidateSourceAsync(_actor, _stop.Token).ConfigureAwait(false);
                var scopes = _stages.Invoke(() => _source.GetOriginalReadScopes(selection)).ToArray();
                if (scopes.Length != 1 || scopes[0].Kind != owner.ResourceKind || scopes[0].Access != ResourceAccess.Read ||
                    string.IsNullOrWhiteSpace(scopes[0].Id) || string.IsNullOrWhiteSpace(scopes[0].Revision)) throw new UnauthorizedAccessException("The configured selection must issue one distinct exact original source READ scope.");
                if (exactFile is not null)
                    scopes = [scopes[0] with { Id = _exactFileScopeId }];
                lock (_gate) _scopes = scopes;
                var arguments = exactFile is null
                    ? JsonSerializer.SerializeToElement(new { sourceSelection = scopes[0].Id, sourceRevision = scopes[0].Revision,
                        limits = "64 files/64 folders; 4 MiB per file; 16 MiB total; no copy or mutation" })
                    : JsonSerializer.SerializeToElement(new { exactFile = exactFile.Target.RelativePath,
                        exactFile.Target.ObservedSizeBytes, operation = "read selected file in bounded chunks" });
                var projectPath = _stages.Invoke(() => _source.GetOriginalProjectPathForReview(selection));
                var preview = projectPath is null
                    ? "Read the explicitly selected original project beneath your verified Files root."
                    : $"Read the existing Build project at {projectPath}.";
                _review = _stages.Invoke(() => exactFile is not null
                    ? owner._broker.PrepareReviewForActor(_actor, "dev", ExactFileReadAction, scopes, arguments,
                        $"Read only {exactFile.Target.RelativePath} in this Build project. This cannot change the file.", null,
                        "dev:selected-file:" + _exactFileScopeId)
                    : registeredDescriptor is null
                        ? owner._broker.PrepareReviewForActor(_actor, "dev", ReadAction, scopes, arguments,
                            preview + " This reads files only. Project registration requires a separate approval.", null,
                            "dev:source:" + _actor.AuthenticationRevision)
                        : owner._broker.PrepareRegisteredProjectReadReview(_actor, scopes[0], arguments,
                            projectPath ?? throw new UnauthorizedAccessException("The actual registered project path is unavailable."),
                            "dev:registered-source:" + _actor.AuthenticationRevision));
                // Only the registered manual reader can present both original handles.
                // The file still needs its own target, claim, validation and terminal audit.
                var folder = exactFile is { MetadataRead: Read original, Target.ObservedSizeBytes: >= 0 and <= 4194304 }
                    && original.Action == RegisteredReadAction && original._exactRegisteredReadClaimed &&
                    original._capability is { } capability && original._actor == _actor
                        ? owner._broker.CaptureClaimedAttestation(capability) : null;
                var observed = await _stages.AwaitAsync(_stages.Invoke(() => folder == null
                    ? owner._broker.AuthorizeStarterStepAsync(_review, exactFile is null ? projectPath : null, _stop.Token)
                    : owner._broker.AuthorizeSelectedProjectFileAsync(_review, folder, _stop.Token))).ConfigureAwait(false);
                // Optional manual Explorer admissions have a live, issuer-checked
                // registration. An exact file is bounded and held by that same
                // directory admission. General READs (including agent reads) are separate.
                if (allowDeclinedOutcome && presentReview is not null && (registeredDescriptor is not null ||
                    exactFile is not null && folder is not null) &&
                    observed is { State: HomePreparedReviewState.RequestObserved,
                        Request.State: HomePermissionRequestState.PendingApproval })
                    observed = await _stages.AwaitAsync(_stages.Invoke(() =>
                        owner._broker.ConfirmManualExplorerReadAsync(_review, _stop.Token))).ConfigureAwait(false);
                var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
                if (observed.State == HomePreparedReviewState.RequestObserved
                    && observed.Request?.State == HomePermissionRequestState.PendingApproval && presentReview is not null)
                    await _stages.AwaitAsync(_stages.Invoke(() => presentReview(_review.RequestId, _stop.Token))).ConfigureAwait(false);
                while (observed.State == HomePreparedReviewState.RequestObserved && observed.Request?.State == HomePermissionRequestState.PendingApproval)
                {
                    if (DateTimeOffset.UtcNow >= deadline) throw new UnauthorizedAccessException("DEV_SOURCE_READ_APPROVAL_REQUIRED: Accept the exact selected project READ in Home; no manifest was read.");
                    await _stages.AwaitAsync(Task.Delay(TimeSpan.FromSeconds(1), _stop.Token)).ConfigureAwait(false);
                    await ValidateSourceAsync(_actor, _stop.Token).ConfigureAwait(false);
                    observed = await _stages.AwaitAsync(_stages.Invoke(() => owner._broker.ObservePreparedReviewAsync(_review, _stop.Token))).ConfigureAwait(false);
                }
                if (allowDeclinedOutcome &&
                    observed is { State: HomePreparedReviewState.RequestObserved,
                        Request: { State: HomePermissionRequestState.Denied, ResultCode: "HOME_PERMISSION_DENIED" } denied }
                    && string.Equals(denied.RequestId, _review.RequestId, StringComparison.Ordinal))
                {
                    // This exact durable decision is a terminal permission outcome, not a
                    // failed driver. Join its successful null result on close, with no grant.
                    _stop.Token.ThrowIfCancellationRequested();
                    DemandLive();
                    lock (_gate) _scopes = [];
                    return null;
                }
                if (observed.Request?.State != HomePermissionRequestState.Approved) throw new UnauthorizedAccessException("The original selected-project READ was not accepted.");
                await ValidateSourceAsync(_actor, _stop.Token).ConfigureAwait(false);
                if (await ActorAsync(_stop.Token).ConfigureAwait(false) != _actor) throw new UnauthorizedAccessException("The original Home actor changed before READ admission.");
                _capability = await _stages.AwaitAsync(_stages.Invoke(() => owner._broker.BeginExecutionCapabilityAsync(_review.RequestId, arguments, _stop.Token))).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("Original Home READ capability unavailable.");
                var claim = await _stages.AwaitAsync(_stages.Invoke(() => owner._broker.ClaimExecutionObservedAsync(_capability, "dev", Action, scopes, arguments, _stop.Token))).ConfigureAwait(false);
                if (claim.Disposition != HomeResourceClaimDisposition.Claimed || claim.Actor != _actor) throw new UnauthorizedAccessException("Original Home READ claim rejected.");
                if (registeredDescriptor is null)
                    _attestation = owner._broker.CaptureClaimedAttestation(_capability) ??
                        throw new UnauthorizedAccessException("Individual original Home READ Accept is required.");
                else
                {
                    // ClaimExecutionObserved validates the complete original durable request. Keep
                    // registered READ success private; grant-backed READ never becomes mutation attestation.
                    _exactRegisteredReadClaimed = observed.Request is
                        { AppliedTrustLevel: HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.Session, AppliedGrantId: null }
                        or { AppliedTrustLevel: HavenOS.Home.PermissionsTrustNotifications.HomeTrustLevel.AlwaysTrust, AppliedGrantId: not null };
                    if (!_exactRegisteredReadClaimed)
                        throw new UnauthorizedAccessException("An individual or exact persistent registered-project READ approval is required.");
                }
                DemandLive(); return this;
            }).ConfigureAwait(false);
        }
        public Task RevalidateOriginalAsync(CancellationToken token)
        {
            DemandLive(); lock (_gate)
            {
                if (_sealed || owner._sealed || _acquisition.IsCompletedSuccessfully != true || _capability is null ||
                    (_attestation is null && !_exactRegisteredReadClaimed)) throw new UnauthorizedAccessException("The original READ claim is not admitted.");
                var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var task = RevalidatePublishedAsync(begin.Task, token);
                _validations.Add(task); begin.SetResult(); return task;
            }
        }
        private async Task RevalidatePublishedAsync(Task begin, CancellationToken token)
        {
            await begin.ConfigureAwait(false); using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            await ValidateSourceAsync(_actor!, token).ConfigureAwait(false);
            if (await ActorAsync(token).ConfigureAwait(false) != _actor) throw new UnauthorizedAccessException("The actual project READ actor changed.");
            var current = await _stages.AwaitAsync(_stages.Invoke(() => owner._permissions.IsExecutionCurrentAsync(_capability!.RequestId, token))).ConfigureAwait(false);
            if (!current || await ActorAsync(token).ConfigureAwait(false) != _actor) throw new UnauthorizedAccessException("The original project READ was revoked or its actor changed.");
            DemandLive();
        }
        public T RunOriginalRead<T>(Func<T> body, CancellationToken token)
        {
            DemandLive(); TaskCompletionSource admission;
            lock (_gate)
            {
                token.ThrowIfCancellationRequested(); _stop!.Token.ThrowIfCancellationRequested();
                if (_sealed || owner._sealed || _acquisition.IsCompletedSuccessfully != true || _validations.Count == 0 || _validations.Any(x => !x.IsCompletedSuccessfully) ||
                    _capability is null || !_capability.IsUncompletedClaim(owner._broker)) throw new UnauthorizedAccessException("Fresh SAME original READ validation is required before the finite kernel source start.");
                if (++_finiteCalls > 20_000) throw new InvalidOperationException("The bounded original source READ call cohort is full.");
                admission = new(TaskCreationOptions.RunContinuationsAsynchronously); _finiteAdmissions.Add(admission.Task);
            }
            try { return _stages.Invoke(body); } // Callback outside locks; exact raw child enrolled before scope exit.
            finally { admission.TrySetResult(); } // Source close first joins every admitted finite callback, then its actual raw children.
        }
        public ValueTask DisposeAsync()
        {
            DemandExternalJoin(); lock (_gate)
            {
                if (_close is not null) return new(_close); _sealed = true;
                var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _closingStages.BindOriginalOwner(this);
                _close = ClosePublishedAsync(begin.Task); begin.SetResult(); return new(_close);
            }
        }
        private bool IsExpectedCallerCancellation(Exception error)
        {
            // Only a still-unadmitted READ whose exact caller token canceled owns no
            // capability/effect. Its cancellation is the route's expected close, not a
            // failed read; genuine faults and other token sources still fail the drain.
            if (_capability is not null || !_callerToken.CanBeCanceled || !_callerToken.IsCancellationRequested) return false;
            if (error is OperationCanceledException oce)
                return oce.CancellationToken.Equals(_callerToken) ||
                    (_stopToken.CanBeCanceled && oce.CancellationToken.Equals(_stopToken)) ||
                    (oce.CancellationToken.CanBeCanceled && oce.CancellationToken.IsCancellationRequested);
            if (error is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                return aggregate.InnerExceptions.All(IsExpectedCallerCancellation);
            return false;
        }
        private async Task ClosePublishedAsync(Task begin)
        {
            await begin.ConfigureAwait(false); using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this); var errors = new List<Exception>();
            try { _closingStages.Invoke(() => { _stop?.Cancel(); return true; }); } catch (Exception cause) { errors.Add(cause); }
            Task[] drivers; lock (_gate) drivers = new Task[] { (Task?)_requiredAcquisition ?? _acquisition }.Concat(_validations).Concat(_evaluations).Concat(_finiteAdmissions).ToArray();
            // The acquisition settles its own raw ledger. Enroll encompassing drivers in this
            // separate close ledger, so acquisition never observes/joins its own parent Task.
            foreach (var original in drivers)
                try { await _closingStages.AwaitAsync(original).ConfigureAwait(false); }
                catch (Exception cause)
                {
                    if ((ReferenceEquals(original, _requiredAcquisition) || ReferenceEquals(original, _acquisition)) &&
                        IsExpectedCallerCancellation(cause)) continue;
                    errors.Add(cause);
                }
            await _stages.ObserveAllOriginalTasksAsync().ConfigureAwait(false);
            foreach (var cause in _stages.OriginalErrors)
                if (!IsExpectedCallerCancellation(cause) && !errors.Any(x => ReferenceEquals(x, cause))) errors.Add(cause);
            if (_capability is not null)
            {
                try
                {
                    var audit = await _closingStages.AwaitAsync(_closingStages.Invoke(() => owner._broker.CompleteExecutionAsync(_capability,
                        new(errors.Count == 0 ? HomePermissionRequestState.Succeeded : HomePermissionRequestState.Failed,
                            errors.Count == 0 ? "DEV_ORIGINAL_SOURCE_READ_CLOSED" : "DEV_ORIGINAL_SOURCE_READ_UNFINISHED",
                            "The actual admitted local READ task cohort was joined; project setup and physical capture remain separate originals.", []), CancellationToken.None))).ConfigureAwait(false);
                    if (!audit.Succeeded) throw new InvalidOperationException("Original project READ audit unfinished: " + audit.Code);
                }
                catch (Exception cause) { errors.Add(cause); }
            }
            try { _closingStages.Invoke(() => { _stop?.Dispose(); return true; }); } catch (Exception cause) { errors.Add(cause); }
            await _closingStages.ObserveAllOriginalTasksAsync().ConfigureAwait(false);
            foreach (var cause in _closingStages.OriginalErrors)
                if (!IsExpectedCallerCancellation(cause) && !errors.Any(x => ReferenceEquals(x, cause))) errors.Add(cause);
            if (errors.Count != 0) throw new AggregateException("Original Home READ drivers/tasks/audit/cleanup failed.", errors);
        }
    }
}

/// <summary>Reading the already-selected local project is a read-only, reversible read
/// with no external side effect: it returns bytes from the exact Files-issued root and
/// never copies or mutates source. Home still prepares the review, authorizes the
/// actor-scoped READ claim and revalidates the same Files selection; this policy only
/// stops describing that read as an elevated action and lets a user choose trust for
/// repeated reads of the same exact scope.</summary>
public sealed class HomeDeveloperProjectReadActionPolicySource : IHomeActionPolicySource
{
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == "dev" && (actionId is HomeDeveloperProjectReadAdmissionSource.ReadAction or HomeDeveloperProjectReadAdmissionSource.RegisteredReadAction or HomeDeveloperProjectReadAdmissionSource.ExactFileReadAction)
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.Routine, IsReversible: true,
                HasExternalSideEffects: false, RequiresPerActionApproval: true) : null;
}

/// <summary>The actual Home composition receives this SAME lazy resolver before it builds
/// its resource service. Resolving the READ owner later avoids a Home/Files constructor cycle.</summary>
public sealed class HomeDeveloperProjectReadResourceResolver(Func<HomeDeveloperProjectReadAdmissionSource> source)
    : ICanonicalResourceAccessResolver
{
    public string ResourceKind => "dev.project.source";
    public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
        => source().EvaluateAsync(actor, action, scope, token);
}
