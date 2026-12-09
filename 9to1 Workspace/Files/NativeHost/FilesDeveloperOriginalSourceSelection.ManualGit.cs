using System.Text.Json;
using Haven.Application;
using HavenOS.Apps.Dev;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection : IDeveloperProjectOriginalManualGitSource
{
    private sealed class ManualGit(Selection selection, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingSourceCapture? capture, RegisteredWitness witness, DeveloperProjectGitInspectionKind operation,
        DeveloperSourceControlBinding? repository, DeveloperGitCommand command)
        : ManualExecutionBase(selection, read, capture, witness, command.DefinitionSha256, "dev-manual-git"), IDeveloperProjectOriginalManualGitBinding
    {
        public DeveloperProjectGitInspectionKind Operation => operation;
        public string? RepositoryBindingId => repository?.BindingId;
        public string? CanonicalRepositoryId => repository?.CanonicalRepositoryId;
        public override string Command => command.Command;
        public override int TimeoutSeconds => DeveloperGitCommand.TimeoutSeconds;
    }
    private ManualGit RequireManualGit(IDeveloperProjectOriginalManualGitBinding binding)
    {
        lock (_gate) return binding is ManualGit actual && ReferenceEquals(RequireManualBase(actual), actual)
            ? actual : throw new UnauthorizedAccessException("SAME live Files Git inspection issuance required.");
    }
    public bool IsIssuedOriginalManualGit(IDeveloperProjectOriginalManualGitBinding binding)
    {
        lock (_gate) return !_retiring && binding is ManualGit actual && _manualExecutions.Contains(actual) &&
            IsIssuedManualSource(actual);
    }
    public Task<IDeveloperProjectOriginalManualGitBinding> CaptureOriginalManualGitAsync(IDeveloperProjectOriginalReadSelection value,
        IDeveloperProjectOriginalReadAdmission read, IDeveloperProjectOriginalExistingSourceCapture capture,
        DeveloperProjectGitInspectionKind operation, string definitionSha256, CancellationToken token)
        => Start<IDeveloperProjectOriginalManualGitBinding>(async sources =>
    {
        if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        var selection = Require(value);
        if (selection.Registered is not { } descriptor || !IsIssuedOriginal(capture))
            throw new UnauthorizedAccessException("Git inspection requires the genuine registered saved-project capture.");
        RegisteredWitness witness;
        lock (_gate)
            if (!_registeredCaptures.TryGetValue(capture, out witness!) || !ReferenceEquals(witness.Selection, selection))
                throw new UnauthorizedAccessException("Git capture belongs to another selected project.");
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
        await RevalidateRegisteredCaptureAsync(selection, capture, sources, token).ConfigureAwait(false);
        DemandRegisteredCaptureNative(selection, capture);
        if (operation is DeveloperProjectGitInspectionKind.WorktreeIdentity or DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity)
            throw new UnauthorizedAccessException("Use the native metadata-only worktree observation.");
        return IssueManualGit(selection, read, capture, witness, descriptor, operation, definitionSha256);
    });

    public Task<IDeveloperProjectOriginalManualGitBinding> CaptureOriginalMetadataOnlyGitAsync(
        IDeveloperProjectOriginalReadSelection value, IDeveloperProjectOriginalReadAdmission read,
        DeveloperProjectGitInspectionKind operation, string definitionSha256, CancellationToken token)
        => Start<IDeveloperProjectOriginalManualGitBinding>(async sources =>
        {
            var selection = Require(value);
            if (selection.Registered is not { } descriptor ||
                operation is not (DeveloperProjectGitInspectionKind.WorktreeIdentity or DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity))
                throw new UnauthorizedAccessException("An exact registered worktree observation is required.");
            await RevalidateBody(selection, descriptor.OriginalActor, sources, token).ConfigureAwait(false);
            await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
            var witness = await CaptureRegisteredWitnessAsync(selection, read, sources, token).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The genuine registered workspace metadata is unavailable.");
            try
            {
                witness.Read.DemandOriginalExecutionBinding();
                return IssueManualGit(selection, read, null, witness, descriptor, operation, definitionSha256);
            }
            catch (Exception error)
            {
                try { await CloseRegisteredDirectoryAsync(witness, null).ConfigureAwait(false); }
                catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
                throw;
            }
        });

    public ValueTask CloseOriginalMetadataOnlyGitAsync(IDeveloperProjectOriginalManualGitBinding binding)
        => new(Start(async _ =>
        {
            ManualGit original;
            lock (_gate)
            {
                original = binding as ManualGit ?? throw new UnauthorizedAccessException("Foreign original Git close.");
                if (!_manualExecutions.Contains(original) || original.CloseBegun || original.Capture is not null ||
                    original.LivePins.Count != 0 || _manualPinAcquisitions.Contains(original))
                    throw new InvalidOperationException("Settle the original process and pin before closing worktree metadata.");
                original.CloseBegun = true;
            }
            await CloseRegisteredDirectoryAsync(original.Witness, null).ConfigureAwait(false);
            lock (_gate) _manualExecutions.Remove(original);
            return true;
        }));

    private ManualGit IssueManualGit(Selection selection, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingSourceCapture? capture, RegisteredWitness witness, RegisteredDescriptor descriptor,
        DeveloperProjectGitInspectionKind operation, string definitionSha256)
    {
        using var document = JsonDocument.Parse(witness.Read.OriginalWorkspaceDocument);
        var workspace = document.RootElement.GetProperty("workspace").Deserialize<DeveloperWorkspace>(RegisteredJson)
            ?? throw new InvalidDataException("The native saved workspace is missing.");
        var reference = JsonSerializer.Deserialize<DeveloperProjectReference>(descriptor.ExactProjectReferenceJson, RegisteredJson)
            ?? throw new InvalidDataException("The exact saved project reference is missing.");
        var project = workspace.Projects.Single(row => row.ProjectId == descriptor.ProjectId);
        var root = workspace.Roots.Single(row => row.RootId == descriptor.RootId);
        var repository = descriptor.RepositoryBindingId is { } id ? workspace.SourceControlBindings.Single(row => row.BindingId == id) : null;
        if (workspace.WorkspaceId != descriptor.WorkspaceId || workspace.Revision != descriptor.WorkspaceRevision || root.EnvironmentId != "local" ||
            RegisteredSerialize(project) != descriptor.ExactSelectedProjectJson || RegisteredSerialize(root) != descriptor.ExactSelectedRootJson ||
            (repository is null ? null : RegisteredSerialize(repository)) != descriptor.ExactSelectedRepositoryJson)
            throw new UnauthorizedAccessException("The actual saved project/root/repository differs from this local Git request.");
        var prepared = DeveloperGitCommand.Prepare(new(reference, workspace, project, root, repository), operation);
        if (!prepared.Succeeded || prepared.Value is not { } command || command.DefinitionSha256 != definitionSha256)
            throw new UnauthorizedAccessException("The inspected Git operation differs from the actual saved repository metadata.");
        var original = new ManualGit(selection, read, capture, witness, operation, repository, command);
        lock (_gate)
        {
            if (_retiring || _manualExecutions.Count >= 128) throw new InvalidOperationException("Manual process source custody is closed or full.");
            _manualExecutions.Add(original);
        }
        return original;
    }
    public IReadOnlyList<ResourceScope> GetOriginalManualGitScopes(IDeveloperProjectOriginalManualGitBinding binding) => [RequireManualGit(binding).Scope];
    public Task RevalidateOriginalManualGitAsync(IDeveloperProjectOriginalManualGitBinding binding, AuthenticatedResourceActor actor, CancellationToken token)
        => Start(async sources =>
    {
        var original = RequireManualGit(binding);
        if (actor != original.OriginalActor) throw new UnauthorizedAccessException("The original Git actor changed.");
        await RevalidateBody(original.Selection, actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(original.Selection, original.Read, token)).ConfigureAwait(false);
        if (original.Capture is { } capture)
        {
            await RevalidateRegisteredCaptureAsync(original.Selection, capture, sources, token).ConfigureAwait(false);
            DemandRegisteredCaptureNative(original.Selection, capture);
        }
        else
        {
            var witness = original.Witness;
            await sources.ObserveVoid(() => witness.Native.ValidateRegisteredOriginalReadWithinSourceAsync(original.Selection,
                witness.ActualCapture, witness.Read, sources.OriginalSynchronousScope, sources.RetainOriginalTask, token))
                .ConfigureAwait(false);
            witness.Read.DemandOriginalExecutionBinding();
        }
        return true;
    });
    public Task<IDeveloperWorkspaceOriginalExecutionCommitPin> AcquireOriginalManualGitPinAsync(IDeveloperProjectOriginalManualGitBinding binding, CancellationToken token)
        => AcquireManualExecutionPinCoreAsync(binding, token);
    public void DemandOriginalManualGitPin(IDeveloperProjectOriginalManualGitBinding binding, IDeveloperWorkspaceOriginalExecutionCommitPin pin)
        => DemandManualExecutionPinCore(binding, pin);
    public Task CloseOriginalManualGitPinAsync(IDeveloperProjectOriginalManualGitBinding binding, IDeveloperWorkspaceOriginalExecutionCommitPin pin)
        => CloseManualExecutionPinCoreAsync(binding, pin);
}
