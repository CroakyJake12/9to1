using System.Text.Json;
using Haven.Application;
using HavenOS.Apps.Dev;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection : IDeveloperProjectOriginalManualExecutionSource
{
    private readonly HashSet<ManualExecutionBase> _manualExecutions = [];
    private readonly HashSet<ManualExecutionBase> _manualPinAcquisitions = [];
    private readonly Dictionary<Guid, ManualMetadataUpdate> _manualMetadataUpdates = [];
    private sealed class ManualMetadataUpdate(FilesDeveloperOriginalSourceSelection owner, Guid workspace) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
                if (owner._manualMetadataUpdates.TryGetValue(workspace, out var actual) && ReferenceEquals(actual, this))
                    owner._manualMetadataUpdates.Remove(workspace);
        }
    }
    public IDisposable AcquireOriginalManualMetadataUpdate(IDeveloperProjectOriginalReadSelection value,
        IDeveloperProjectOriginalExistingSourceCapture capture, AuthenticatedResourceActor actor)
    {
        var selection = Require(value);
        lock (_gate)
        {
            if (selection.Registered is not { } descriptor || descriptor.OriginalActor != actor || !IsIssuedOriginal(capture) ||
                !_captures.TryGetValue(capture, out var selected) || !ReferenceEquals(selected, selection))
                throw new UnauthorizedAccessException("The SAME current registered project READ/capture is required for metadata exclusion.");
            return ReserveOriginalManualMetadataUpdate(descriptor.WorkspaceId);
        }
    }
    private IDisposable ReserveOriginalManualMetadataUpdate(Guid workspace)
    {
        if (_retiring || _manualMetadataUpdates.ContainsKey(workspace) ||
            _manualPinAcquisitions.Any(run => run.Selection.Registered!.WorkspaceId == workspace) ||
            _manualExecutions.Any(run => run.Selection.Registered!.WorkspaceId == workspace && run.LivePins.Count != 0))
            throw new InvalidOperationException("This workspace has an in-flight process pin or another metadata update.");
        var reservation = new ManualMetadataUpdate(this, workspace); _manualMetadataUpdates.Add(workspace, reservation);
        return reservation;
    }

    /// <summary>Reserve the actual metadata writer through the same reciprocal process
    /// exclusions but with only the original registered-document witness. This does not
    /// walk source files or confer a source write permission.</summary>
    public Task<IDisposable> AcquireOriginalRegistrationMetadataUpdateAsync(IDeveloperProjectOriginalReadSelection value,
        IDeveloperProjectOriginalReadAdmission read, AuthenticatedResourceActor actor, CancellationToken token)
        => Start<IDisposable>(async sources =>
        {
            var selection = Require(value);
            if (selection.Registered is not { } descriptor || descriptor.OriginalActor != actor)
                throw new UnauthorizedAccessException("The original registered Files project changed.");
            await RevalidateBody(selection, actor, sources, token).ConfigureAwait(false);
            await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
            var witness = await CaptureRegisteredWitnessAsync(selection, read, sources, token).ConfigureAwait(false);
            if (witness is null) throw new UnauthorizedAccessException("The original registered Build document is unavailable.");
            IDisposable? reservation = null;
            Exception? originalError = null;
            try
            {
                witness.Read.DemandOriginalExecutionBinding();
                lock (_gate) reservation = ReserveOriginalManualMetadataUpdate(descriptor.WorkspaceId);
            }
            catch (Exception error) { originalError = error; }
            try { await CloseRegisteredDirectoryAsync(witness, null).ConfigureAwait(false); }
            catch (Exception close)
            {
                reservation?.Dispose();
                if (originalError is not null) throw new AggregateException(originalError, close);
                throw;
            }
            if (originalError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(originalError).Throw();
            return reservation ?? throw new InvalidOperationException("No original metadata reservation was retained.");
        });

    private abstract class ManualExecutionBase(Selection selection, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingSourceCapture? capture, RegisteredWitness witness, string definitionSha256, string purpose)
    {
        internal Selection Selection => selection;
        internal IDeveloperProjectOriginalReadAdmission Read => read;
        internal IDeveloperProjectOriginalExistingSourceCapture? Capture => capture;
        internal bool CloseBegun { get; set; }
        internal RegisteredWitness Witness => witness;
        internal ResourceScope Scope { get; } = new("dev.project.console", purpose + ":" + Guid.NewGuid().ToString("D"),
            witness.Read.OriginalWorkspaceDocumentSha256 + ":" + witness.Read.OriginalRegisteredRootFingerprint + ":" + definitionSha256, ResourceAccess.Execute);
        internal readonly Dictionary<IDeveloperWorkspaceOriginalExecutionCommitPin, Task> Pins = new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<IDeveloperWorkspaceOriginalExecutionCommitPin> LivePins = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<IDeveloperWorkspaceOriginalExecutionCommitPin, IDisposable> MetadataPins = new(ReferenceEqualityComparer.Instance);
        public string CanonicalRoot => selection.Root.OriginalProjectRoot;
        public AuthenticatedResourceActor OriginalActor => selection.Workspace.Actor;
        public string DefinitionSha256 => definitionSha256;
        public abstract string Command { get; }
        public abstract int TimeoutSeconds { get; }
    }
    private sealed class ManualExecution(Selection selection, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingSourceCapture capture, RegisteredWitness witness, DeveloperRunTargetChoice choice)
        : ManualExecutionBase(selection, read, capture, witness, choice.DefinitionSha256, "dev-manual-run"), IDeveloperProjectOriginalManualExecutionBinding
    {
        public string ConfigurationId => choice.Configuration.Id;
        public long ConfigurationRevision => choice.Configuration.Revision;
        public override string Command => choice.Configuration.Command!;
        public override int TimeoutSeconds => choice.Configuration.TimeoutSeconds ?? 120;
    }
    private bool IsIssuedManualSource(ManualExecutionBase binding) =>
        !binding.CloseBegun && IsIssuedOriginal(binding.Selection) && (binding.Capture is { } capture
            ? IsIssuedOriginal(capture)
            : binding is ManualGit && binding.Witness.Native.IsIssuedRegisteredOriginalRead(binding.Selection,
                binding.Witness.ActualCapture, binding.Witness.Read));

    private ManualExecutionBase RequireManualBase(ManualExecutionBase binding)
    {
        lock (_gate) return !_retiring && _manualExecutions.Contains(binding) && IsIssuedManualSource(binding)
            ? binding : throw new UnauthorizedAccessException("SAME live Files manual process issuance required.");
    }
    private ManualExecution RequireManual(IDeveloperProjectOriginalManualExecutionBinding binding)
    {
        lock (_gate) return !_retiring && binding is ManualExecution original && _manualExecutions.Contains(original) &&
            IsIssuedManualSource(original)
            ? original : throw new UnauthorizedAccessException("SAME live Files manual execution issuance required.");
    }
    public bool IsIssuedOriginalManualExecution(IDeveloperProjectOriginalManualExecutionBinding binding)
    {
        lock (_gate) return !_retiring && binding is ManualExecution original && _manualExecutions.Contains(original) &&
            IsIssuedManualSource(original);
    }
    public Task<IDeveloperProjectOriginalManualExecutionBinding> CaptureOriginalManualExecutionAsync(
        IDeveloperProjectOriginalReadSelection value, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingSourceCapture capture, string configurationId, long configurationRevision,
        string definitionSha256, CancellationToken token) => Start<IDeveloperProjectOriginalManualExecutionBinding>(async sources =>
    {
        var selection = Require(value);
        if (selection.Registered is not { } descriptor || !IsIssuedOriginal(capture))
            throw new UnauthorizedAccessException("Manual Run requires the genuine registered saved-project capture.");
        RegisteredWitness witness;
        lock (_gate)
            if (!_registeredCaptures.TryGetValue(capture, out witness!) || !ReferenceEquals(witness.Selection, selection))
                throw new UnauthorizedAccessException("Manual Run capture belongs to another selected project.");
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
        await RevalidateRegisteredCaptureAsync(selection, capture, sources, token).ConfigureAwait(false);
        // The declaration comes from the actual READ-authorized native document, never caller DTOs.
        using var document = JsonDocument.Parse(witness.Read.OriginalWorkspaceDocument);
        var workspace = document.RootElement.GetProperty("workspace").Deserialize<DeveloperWorkspace>(RegisteredJson)
            ?? throw new InvalidDataException("The saved workspace document has no workspace.");
        var reference = JsonSerializer.Deserialize<DeveloperProjectReference>(descriptor.ExactProjectReferenceJson, RegisteredJson)
            ?? throw new InvalidDataException("The saved selection reference is missing.");
        var project = workspace.Projects.Single(x => x.ProjectId == descriptor.ProjectId);
        var root = workspace.Roots.Single(x => x.RootId == descriptor.RootId);
        var repository = descriptor.RepositoryBindingId is { } id ? workspace.SourceControlBindings.Single(x => x.BindingId == id) : null;
        if (workspace.WorkspaceId != descriptor.WorkspaceId || workspace.Revision != descriptor.WorkspaceRevision ||
            RegisteredSerialize(project) != descriptor.ExactSelectedProjectJson || RegisteredSerialize(root) != descriptor.ExactSelectedRootJson ||
            (repository is null ? null : RegisteredSerialize(repository)) != descriptor.ExactSelectedRepositoryJson)
            throw new UnauthorizedAccessException("The native saved project no longer matches the exact selected records.");
        var observed = DeveloperRunConfigurationSelection.Observe(new(reference, workspace, project, root, repository));
        var choice = observed.Value?.SingleOrDefault(x => x.Configuration.Id == configurationId &&
            x.Configuration.Revision == configurationRevision && x.DefinitionSha256 == definitionSha256)
            ?? throw new UnauthorizedAccessException("The reviewed Run declaration differs from the actual saved metadata.");
        if (choice.UnavailableReason is { } reason) throw new NotSupportedException(reason);
        DemandRegisteredCaptureNative(selection, capture);
        var original = new ManualExecution(selection, read, capture, witness, choice);
        lock (_gate)
        {
            if (_retiring || _manualExecutions.Count >= 128) throw new InvalidOperationException("Manual Run source custody is closed or full.");
            _manualExecutions.Add(original);
        }
        return original;
    });
    public IReadOnlyList<ResourceScope> GetOriginalManualExecutionScopes(IDeveloperProjectOriginalManualExecutionBinding binding)
        => [RequireManual(binding).Scope];
    public Task RevalidateOriginalManualExecutionAsync(IDeveloperProjectOriginalManualExecutionBinding binding,
        AuthenticatedResourceActor actor, CancellationToken token) => Start(async sources =>
    {
        var original = RequireManual(binding);
        if (actor != original.OriginalActor) throw new UnauthorizedAccessException("The manual Run actor changed.");
        await RevalidateBody(original.Selection, actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(original.Selection, original.Read, token)).ConfigureAwait(false);
        await RevalidateRegisteredCaptureAsync(original.Selection, original.Capture!, sources, token).ConfigureAwait(false);
        DemandRegisteredCaptureNative(original.Selection, original.Capture!);
        return true;
    });
    public Task<IDeveloperWorkspaceOriginalExecutionCommitPin> AcquireOriginalManualExecutionPinAsync(
        IDeveloperProjectOriginalManualExecutionBinding binding, CancellationToken token)
        => AcquireManualExecutionPinCoreAsync(binding, token);
    private Task<IDeveloperWorkspaceOriginalExecutionCommitPin> AcquireManualExecutionPinCoreAsync(object binding, CancellationToken token)
        => Start<IDeveloperWorkspaceOriginalExecutionCommitPin>(async sources =>
    {
        var original = binding is ManualExecutionBase owned ? RequireManualBase(owned)
            : throw new UnauthorizedAccessException("Foreign manual process binding.");
        lock (_gate)
        {
            if (_manualMetadataUpdates.ContainsKey(original.Selection.Registered!.WorkspaceId) || original.Pins.Count != 0 ||
                !_manualPinAcquisitions.Add(original))
                throw new InvalidOperationException("The manual start pin is already retained or this workspace is changing target metadata.");
        }
        IDisposable? metadataPin = null;
        try
        {
            _ = sources.Invoke(() => metadataPin = (_registeredStore ?? throw new UnauthorizedAccessException("The actual saved store retired."))
                .AcquireOriginalRunMetadataReadPin(original.Selection.Registered!.WorkspaceId));
            await RevalidateBody(original.Selection, original.OriginalActor, sources, token).ConfigureAwait(false);
            await sources.ObserveVoid(() => reads.ValidateOriginalAsync(original.Selection, original.Read, token)).ConfigureAwait(false);
            var native = original.Witness.Native;
            Task<IDeveloperOriginalCurrentProjectNativeRead>? acquisition = null;
            IDeveloperOriginalCurrentProjectNativeRead? retained = null;
            try
            {
                var pin = await sources.ObserveProduct(() => acquisition = native.CaptureRegisteredOriginalWithinSourceAsync(original.Selection,
                    original.Read, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token), actual =>
                {
                    if (acquisition is null || !native.IsOwnedRegisteredOriginalRead(original.Selection, acquisition, actual))
                        throw new UnauthorizedAccessException("The original native execution pin has no private historical custody.");
                    retained = actual;
                    lock (_gate)
                    {
                        original.Pins.Add(actual, acquisition);
                        original.MetadataPins.Add(actual, metadataPin ?? throw new InvalidOperationException("No canonical metadata exclusion was acquired."));
                        metadataPin = null; // SAME private guard transfers before any later refusal.
                    }
                }).ConfigureAwait(false);
                if (acquisition is null || !native.IsIssuedRegisteredOriginalRead(original.Selection, acquisition, pin))
                    throw new UnauthorizedAccessException("The original native execution pin was not privately issued.");
                if (pin.OriginalWorkspaceDocumentSha256 != original.Witness.Read.OriginalWorkspaceDocumentSha256 ||
                    pin.OriginalRegisteredRootFingerprint != original.Witness.Read.OriginalRegisteredRootFingerprint)
                    throw new UnauthorizedAccessException("The saved declaration, registration or root changed during Run review.");
                DemandManualExecutionPinCore(original, pin);
                lock (_gate) original.LivePins.Add(pin);
                return pin;
            }
            catch (Exception error)
            {
                // A callback can refuse after the native acquisition actually succeeded. Close the
                // SAME late product before this operation settles; the global native issuer is borrowed.
                if (retained is not null)
                    try { await sources.ObserveVoid(() => CloseManualExecutionPinCoreAsync(original, retained)).ConfigureAwait(false); }
                    catch (Exception close) { throw new AggregateException("Manual native pin acquisition and independent late cleanup failed.", error, close); }
                throw;
            }
        }
        finally
        {
            try { if (metadataPin is not null) _ = sources.Invoke(() => { metadataPin.Dispose(); return true; }); }
            finally { lock (_gate) _manualPinAcquisitions.Remove(original); }
        }
    });
    public void DemandOriginalManualExecutionPin(IDeveloperProjectOriginalManualExecutionBinding binding,
        IDeveloperWorkspaceOriginalExecutionCommitPin pin)
        => DemandManualExecutionPinCore(binding, pin);
    private void DemandManualExecutionPinCore(object binding, IDeveloperWorkspaceOriginalExecutionCommitPin pin)
    {
        var original = binding is ManualExecutionBase owned ? RequireManualBase(owned)
            : throw new UnauthorizedAccessException("Foreign manual process binding."); Task acquisition;
        lock (_gate)
            if (!original.Pins.TryGetValue(pin, out acquisition!)) throw new UnauthorizedAccessException("Foreign manual execution pin.");
        if (pin is not IDeveloperOriginalCurrentProjectNativeRead read ||
            !original.Witness.Native.IsIssuedRegisteredOriginalRead(original.Selection, acquisition, read))
            throw new UnauthorizedAccessException("The original manual execution pin retired.");
        IDisposable metadataPin;
        lock (_gate)
            if (!original.MetadataPins.TryGetValue(pin, out metadataPin!)) throw new UnauthorizedAccessException("The canonical metadata exclusion retired.");
        (_registeredStore ?? throw new UnauthorizedAccessException("The SAME saved store retired."))
            .DemandOriginalRunMetadataReadPin(original.Selection.Registered!.WorkspaceId, metadataPin);
        read.DemandOriginalExecutionBinding();
    }
    public Task CloseOriginalManualExecutionPinAsync(IDeveloperProjectOriginalManualExecutionBinding binding,
        IDeveloperWorkspaceOriginalExecutionCommitPin pin) => CloseManualExecutionPinCoreAsync(binding, pin);
    private Task CloseManualExecutionPinCoreAsync(object binding, IDeveloperWorkspaceOriginalExecutionCommitPin pin) => Start(async sources =>
    {
        // Historical private ownership permits cleanup after issuer retirement; eligibility does not.
        ManualExecutionBase original; Task acquisition;
        lock (_gate)
        {
            original = binding is ManualExecutionBase owned && _manualExecutions.Contains(owned) ? owned
                : throw new UnauthorizedAccessException("Foreign manual execution binding close.");
            if (!original.Pins.TryGetValue(pin, out acquisition!)) throw new UnauthorizedAccessException("Foreign manual execution pin close.");
        }
        if (pin is not IDeveloperOriginalCurrentProjectNativeRead read ||
            !original.Witness.Native.IsOwnedRegisteredOriginalRead(original.Selection, acquisition, read))
            throw new UnauthorizedAccessException("No private native pin cleanup custody exists.");
        Task? close = null;
        await sources.ObserveVoid(() => close = read.DisposeAsync().AsTask()).ConfigureAwait(false);
        if (close is null || !original.Witness.Native.IsClosedRegisteredOriginalRead(original.Selection, acquisition, read, close))
            throw new InvalidOperationException("The genuine manual execution native pin close is unverified.");
        IDisposable? metadataPin;
        lock (_gate) original.MetadataPins.TryGetValue(pin, out metadataPin);
        if (metadataPin is not null) _ = sources.Invoke(() => { metadataPin.Dispose(); return true; });
        lock (_gate) { original.MetadataPins.Remove(pin); original.LivePins.Remove(pin); } // Verified actual close precedes exclusion release.
        return true;
    });
}
