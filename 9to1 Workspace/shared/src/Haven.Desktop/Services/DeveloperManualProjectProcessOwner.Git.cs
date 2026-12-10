using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Services;

/// <summary>Actual Git inspection observation. No launch configuration or Task ID is invented.</summary>
public sealed record DeveloperManualGitObservation(DeveloperProjectReference Project, DeveloperProjectGitInspectionKind Operation,
    string? RepositoryBindingId, string? CanonicalRepositoryId, string DefinitionSha256, Guid? OperationId,
    ProcessResult? Process, WorkspaceToolPhysicalOutcome? PhysicalOutcome, bool CleanupCompleted, IReadOnlyList<Exception> OriginalErrors)
{
    public bool ProcessSucceeded => CleanupCompleted && OriginalErrors.Count == 0 && Process is { ExitCode: 0, TimedOut: false } &&
        PhysicalOutcome is { OutcomeUnknown: false, OriginalErrors.Count: 0, Effects.Count: 1 } outcome &&
        outcome.Effects[0] is { Kind: WorkspaceToolEffectKind.ProcessStart, Admitted: true, EffectKnown: true, TerminalOutcomeKnown: true, ExitCode: 0 };
}

public sealed partial class DeveloperManualProjectProcessOwner
{
    public bool SupportsGitInspection => executions is IDeveloperProjectOriginalManualGitAdmissionSource;
    public Task<DeveloperManualGitObservation> InspectGitAsync(DeveloperResolvedProject project, DeveloperProjectGitInspectionKind kind,
        string definitionSha256, Action<Action> originalCallerCallback, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(originalCallerCallback); DemandExternalOriginalJoin();
        var prepared = DeveloperGitCommand.Prepare(project, kind);
        if (!SupportsGitInspection || !prepared.Succeeded || prepared.Value?.DefinitionSha256 != definitionSha256)
            throw new UnauthorizedAccessException("A current supported Git inspection and original process admission are required.");
        lock (_gate)
        {
            if (_sealed || _operations.Count >= 128) throw new InvalidOperationException("Manual process owner is closed or retained custody is full.");
            var operation = new Operation(); operation.Sources.BindOriginalOwner(operation); operation.Sources.BindOriginalCallerCallback(originalCallerCallback);
            var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Driver = RunPublishedAsync(begin.Task, operation, project, new GitRequest(kind, definitionSha256), token);
            var projection = ProjectGitAsync(operation.Driver, project, kind, definitionSha256);
            operation.Projection = projection; _operations.Add(operation); begin.SetResult(); return projection;
        }
    }
    /// <summary>Observe the actual registered worktree through the existing separately
    /// approved Git owner, preserving genuine process and cleanup evidence. No tracked file
    /// list or portable path is returned in the extracted identity.</summary>
    public async Task<(DeveloperManualGitObservation Observation, DeveloperGitWorktreeIdentity? Identity)>
        InspectOriginalGitWorktreeIdentityAsync(DeveloperResolvedProject project, Guid originalFilesStoreId,
            Action<Action> originalCallerCallback, CancellationToken token)
    {
        var kind = project.Repository is null ? DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity
            : DeveloperProjectGitInspectionKind.WorktreeIdentity;
        var prepared = DeveloperGitCommand.Prepare(project, kind);
        var pinned = prepared.Value ?? throw new UnauthorizedAccessException(prepared.Error?.Message);
        // The actual process source uses the same configured Files owner, not a caller
        // supplied project directory or unregistered working directory.
        var configured = await files.GetConfigurationAsync(token).ConfigureAwait(false);
        if (configured?.StoreId != originalFilesStoreId || originalFilesStoreId == Guid.Empty)
            throw new UnauthorizedAccessException("The original configured Files store changed.");
        var actual = await InspectGitAsync(project, kind, pinned.DefinitionSha256, originalCallerCallback, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var still = await files.GetConfigurationAsync(token).ConfigureAwait(false);
        var identity = actual.ProcessSucceeded && actual.OperationId is not null && actual.Project == project.Reference &&
            still?.StoreId == configured.StoreId && actual.Operation == kind && actual.DefinitionSha256 == pinned.DefinitionSha256 &&
            actual.RepositoryBindingId == project.Repository?.BindingId &&
            actual.CanonicalRepositoryId == project.Repository?.CanonicalRepositoryId
            ? OperatingSystem.IsLinux() ? DeveloperGitWorktreeIdentity.FromCompletedNativeProbe(actual.Process,
                project.Root.Location, originalFilesStoreId)
                : DeveloperGitWorktreeIdentity.FromCompletedPorcelain(actual.Process, project.Root.Location)
            : null;
        return (actual, identity);
    }

    private sealed record OriginalGitEnrollment(DeveloperResolvedProject Project, Guid StoreId, AuthenticatedResourceActor Actor);
    private readonly ConditionalWeakTable<DeveloperGitEnrollmentReview, OriginalGitEnrollment> _gitEnrollments = new();

    internal async Task<DeveloperGitEnrollmentReview?> PrepareOriginalGitEnrollmentAsync(DeveloperResolvedProject project,
        Guid selectedFilesStoreId, Action<Action> originalCallerCallback, CancellationToken token)
    {
        if (project.Repository is not null || project.Reference.RepositoryBindingId is not null)
            throw new UnauthorizedAccessException("Select an unbound registered Build project to link Git.");
        var actor = await selections.ObserveOriginalRegisteredActorAsync(selectedFilesStoreId, project, token).ConfigureAwait(false);
        if (actor is null) return null;
        var inspected = await InspectOriginalGitWorktreeIdentityAsync(project, selectedFilesStoreId,
            originalCallerCallback, token).ConfigureAwait(false);
        if (inspected.Identity is not { NativeRepositoryId: { } nativeRepository } worktree ||
            inspected.Observation is not { Operation: DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity, OperationId: { } operation })
            return null;
        var review = new DeveloperGitEnrollmentReview(project.Reference, selectedFilesStoreId, operation, nativeRepository,
            worktree.FullReference, worktree.CommitObjectId);
        if (!review.Matches(project) ||
            await selections.ObserveOriginalRegisteredActorAsync(selectedFilesStoreId, project, token).ConfigureAwait(false) != actor)
            return null;
        lock (_gate)
        {
            if (_sealed || _retirement.IsCancellationRequested)
                throw new UnauthorizedAccessException("The original Git worktree owner retired.");
            _gitEnrollments.Add(review, new(project, selectedFilesStoreId, actor));
        }
        return review;
    }

    internal void DemandOriginalGitEnrollment(DeveloperGitEnrollmentReview review, DeveloperResolvedProject project, Guid storeId)
    {
        lock (_gate)
            if (_sealed || _retirement.IsCancellationRequested || !_gitEnrollments.TryGetValue(review, out var original) ||
                original.Project != project || original.StoreId != storeId || !review.Matches(project))
                throw new UnauthorizedAccessException("The exact original registered Git enrollment review is no longer current.");
    }

    internal async Task<bool> ValidateOriginalGitEnrollmentEvidenceAsync(IDeveloperOriginalGitEnrollmentEvidence candidate,
        IDeveloperProjectOriginalReadSelection selected, AuthenticatedResourceActor actor, CancellationToken token)
    {
        if (candidate is not DeveloperGitEnrollmentReview review) return false;
        OriginalGitEnrollment issued;
        lock (_gate)
            if (_sealed || _retirement.IsCancellationRequested || !_gitEnrollments.TryGetValue(review, out issued!) ||
                actor != issued.Actor) return false;
        var configured = await files.GetConfigurationAsync(token).ConfigureAwait(false);
        if (configured?.StoreId != issued.StoreId || !selections.IsIssuedOriginal(selected)) return false;
        var registered = selections.GetOriginalRegisteredDescriptor(selected);
        if (!selections.IsIssuedOriginalRegisteredDescriptor(selected, registered) || registered.OriginalActor != actor ||
            registered.WorkspaceId != review.WorkspaceId || registered.WorkspaceRevision != review.WorkspaceRevision ||
            registered.ProjectId != review.ProjectId || registered.ProjectRevision != review.ProjectRevision ||
            registered.RootId != review.RootId || registered.RepositoryBindingId is not null)
            return false;
        await selections.RevalidateOriginalAsync(selected, actor, token).ConfigureAwait(false);
        DemandOriginalGitEnrollment(review, issued.Project, issued.StoreId);
        return true;
    }

    private static async Task<DeveloperManualGitObservation> ProjectGitAsync(Task<ManualProcessOutcome> original,
        DeveloperResolvedProject project, DeveloperProjectGitInspectionKind kind, string digest)
    {
        var result = await original.ConfigureAwait(false);
        return new(project.Reference, kind, project.Repository?.BindingId, project.Repository?.CanonicalRepositoryId, digest,
            result.OperationId, result.Process, result.PhysicalOutcome, result.CleanupCompleted, result.OriginalErrors);
    }
    private static async Task<DeveloperManualProcessObservation> ProjectConsoleAsync(Task<ManualProcessOutcome> original,
        DeveloperResolvedProject project, DeveloperRunTargetChoice selected)
    {
        var result = await original.ConfigureAwait(false);
        return new(project.Reference, selected.Configuration.Id, selected.DefinitionSha256, result.OperationId,
            result.Process, result.PhysicalOutcome, result.CleanupCompleted, result.OriginalErrors);
    }
    private sealed record ManualProcessOutcome(Guid? OperationId, ProcessResult? Process, WorkspaceToolPhysicalOutcome? PhysicalOutcome,
        bool CleanupCompleted, IReadOnlyList<Exception> OriginalErrors, bool ReviewDeclined);
    private abstract class ManualRequest
    {
        internal virtual async Task<ProcessBinding> AcquireBindingAsync(FilesDeveloperOriginalSourceSelection selections,
            IDeveloperProjectOriginalReadSelection selection, IDeveloperProjectOriginalReadAdmission read,
            CloudflareOriginalTaskLedger sources, CancellationToken token)
        {
            var capture = await sources.AwaitAsync(sources.Invoke(() => selections.CaptureOriginalAsync(selection, read, token))).ConfigureAwait(false);
            return await CaptureAsync(selections, selection, read, capture, sources, token).ConfigureAwait(false);
        }
        internal abstract Task<ProcessBinding> CaptureAsync(FilesDeveloperOriginalSourceSelection selections, IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalReadAdmission read, IDeveloperProjectOriginalExistingSourceCapture capture, CloudflareOriginalTaskLedger sources, CancellationToken token);
    }
    private sealed class ConsoleRequest(DeveloperRunTargetChoice selected) : ManualRequest
    {
        internal override async Task<ProcessBinding> CaptureAsync(FilesDeveloperOriginalSourceSelection selections, IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalReadAdmission read, IDeveloperProjectOriginalExistingSourceCapture capture, CloudflareOriginalTaskLedger sources, CancellationToken token)
        {
            var binding = await sources.AwaitAsync(sources.Invoke(() => selections.CaptureOriginalManualExecutionAsync(selection, read, capture,
                selected.Configuration.Id, selected.Configuration.Revision, selected.DefinitionSha256, token))).ConfigureAwait(false);
            return new ConsoleProcessBinding(binding);
        }
    }
    private sealed class GitRequest(DeveloperProjectGitInspectionKind kind, string digest) : ManualRequest
    {
        internal override async Task<ProcessBinding> AcquireBindingAsync(FilesDeveloperOriginalSourceSelection selections,
            IDeveloperProjectOriginalReadSelection selection, IDeveloperProjectOriginalReadAdmission read,
            CloudflareOriginalTaskLedger sources, CancellationToken token)
        {
            if (kind is not (DeveloperProjectGitInspectionKind.WorktreeIdentity or DeveloperProjectGitInspectionKind.EnrollWorktreeIdentity))
                return await base.AcquireBindingAsync(selections, selection, read, sources, token).ConfigureAwait(false);
            var binding = await sources.AwaitAsync(sources.Invoke(() => selections.CaptureOriginalMetadataOnlyGitAsync(
                selection, read, kind, digest, token))).ConfigureAwait(false);
            return new GitProcessBinding(binding, () => selections.CloseOriginalMetadataOnlyGitAsync(binding));
        }
        internal override async Task<ProcessBinding> CaptureAsync(FilesDeveloperOriginalSourceSelection selections, IDeveloperProjectOriginalReadSelection selection,
            IDeveloperProjectOriginalReadAdmission read, IDeveloperProjectOriginalExistingSourceCapture capture, CloudflareOriginalTaskLedger sources, CancellationToken token)
        {
            var binding = await sources.AwaitAsync(sources.Invoke(() => selections.CaptureOriginalManualGitAsync(selection, read, capture, kind, digest, token))).ConfigureAwait(false);
            return new GitProcessBinding(binding);
        }
    }
    private abstract class ProcessBinding
    {
        internal abstract string CanonicalRoot { get; }
        internal abstract string Command { get; }
        internal abstract int TimeoutSeconds { get; }
        internal virtual ValueTask CloseAsync() => ValueTask.CompletedTask;
        internal virtual Task<IDeveloperProjectOriginalManualExecutionAdmission> AcquireAsync(IDeveloperProjectOriginalManualExecutionAdmissionSource source, CancellationToken token)
            => throw new InvalidOperationException("This process binding requires a saved-stage admission.");
    }
    private sealed class ConsoleProcessBinding(IDeveloperProjectOriginalManualExecutionBinding value) : ProcessBinding
    {
        internal override string CanonicalRoot => value.CanonicalRoot;
        internal override string Command => value.Command;
        internal override int TimeoutSeconds => value.TimeoutSeconds;
        internal override Task<IDeveloperProjectOriginalManualExecutionAdmission> AcquireAsync(IDeveloperProjectOriginalManualExecutionAdmissionSource source, CancellationToken token)
            => source.AcquireOriginalManualExecutionAsync(value, token);
    }
    private sealed class GitProcessBinding(IDeveloperProjectOriginalManualGitBinding value, Func<ValueTask>? close = null) : ProcessBinding
    {
        internal override string CanonicalRoot => value.CanonicalRoot;
        internal override string Command => value.Command;
        internal override int TimeoutSeconds => value.TimeoutSeconds;
        internal override ValueTask CloseAsync() => close?.Invoke() ?? ValueTask.CompletedTask;
        internal override Task<IDeveloperProjectOriginalManualExecutionAdmission> AcquireAsync(IDeveloperProjectOriginalManualExecutionAdmissionSource source, CancellationToken token)
            => source is IDeveloperProjectOriginalManualGitAdmissionSource git ? git.AcquireOriginalManualGitAsync(value, token)
                : throw new NotSupportedException("The configured Home owner cannot admit Git inspection.");
    }
}
