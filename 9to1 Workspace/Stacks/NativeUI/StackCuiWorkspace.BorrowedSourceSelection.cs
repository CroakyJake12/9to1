using System.Collections.Immutable;
using Avalonia.Threading;

namespace HavenOS.Apps.Stacks.NativeUI;

/// <summary>Identity only; neither these fields nor a selection ID are a Build read grant.
/// RevisionSequence includes the observed source generation, while the original paired
/// manifest/Roots receipt remains private and is rechecked even when the head ID is unchanged.</summary>
public sealed record StackBorrowedSourceIdentity(Guid SelectionId, Guid ProjectId, Guid DomainId,
    Guid RevisionId, long RevisionSequence, string Path);

public sealed record StackBorrowedSourceBytes(StackBorrowedSourceIdentity Identity,
    ImmutableArray<byte> Content, StackVisibility Visibility, bool IsBinary);

/// <summary>Issued by the same Stacks workbench for its exact selected effective source.
/// The consuming owner must admit its own read before invoking this operation.</summary>
public sealed class StackBorrowedSourceSelection
{
    private readonly Func<CancellationToken, Task> _validate;
    private readonly Func<bool> _selectionCurrent;
    private readonly Func<CancellationToken, Task<StackBorrowedSourceBytes>> _read;

    internal StackBorrowedSourceSelection(StackBorrowedSourceIdentity identity, string projectName, string domainName, StackDomainKind domainKind, bool hasOwnedWorkingEditCandidate, CancellationToken originalRevocation,
        Func<CancellationToken, Task> validate, Func<CancellationToken, Task<StackBorrowedSourceBytes>> read, Func<bool> selectionCurrent)
    { Identity = identity; ProjectName = projectName; DomainName = domainName; DomainKind = domainKind; HasOwnedWorkingEditCandidate = hasOwnedWorkingEditCandidate; OriginalRevocation = originalRevocation; _validate = validate; _read = read; _selectionCurrent = selectionCurrent; }

    public StackBorrowedSourceIdentity Identity { get; }
    public string ProjectName { get; }
    public string DomainName { get; }
    public StackDomainKind DomainKind { get; }
    /// <summary>Presentation hint from the exact displayed Stacks branch; not write permission.</summary>
    public bool HasOwnedWorkingEditCandidate { get; }
    public CancellationToken OriginalRevocation { get; }

    /// <summary>Fresh original-source observation before presenting or admitting an independent
    /// consuming-app read. It does not copy source bytes or approve that app.</summary>
    public Task ValidateOriginalAsync(CancellationToken token = default) => _validate(token);
    public Task<StackBorrowedSourceBytes> ReadOriginalAsync(CancellationToken token = default) => _read(token);

    /// <summary>Only the original in-flight handoff uses this UI check. Once the
    /// checked snapshot has been shown, its own original authority lifetime applies.</summary>
    public bool IsStillSelectedForInitialPublication()
    {
        Dispatcher.UIThread.VerifyAccess();
        return !OriginalRevocation.IsCancellationRequested && _selectionCurrent();
    }
}

public sealed partial class StackCuiWorkspace
{
    internal Task<StackBorrowedSourceSelection> CaptureSelectedBorrowedSourceAsync(CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        // Capture the actual clicked-file context before any asynchronous revalidation.
        if (_busy || _tab is not { Observation: { } observed, SelectedPath: { } path } tab)
            throw new InvalidOperationException("Select an effective Stacks source file.");
        var snapshot = _snapshot;
        var projectName = tab.Summary?.Name ?? throw new UnauthorizedAccessException("The project is unavailable.");
        var domain = tab.Domain ?? throw new UnauthorizedAccessException("The branch is unavailable.");
        bool SameSelection() => !IsRetiring && ReferenceEquals(_tab, tab) &&
            ReferenceEquals(_snapshot, snapshot) && ReferenceEquals(tab.Observation, observed) &&
            StringComparer.Ordinal.Equals(tab.SelectedPath, path) && observed.ContainsEffectiveFile(path);
        var identity = new StackBorrowedSourceIdentity(Guid.NewGuid(), observed.ProjectId, observed.DomainId,
            observed.RevisionId, observed.RevisionSequence, path);
        // The editor affordance must not imply a writable inherited, deleted or
        // pending-renamed path. The independently opened writer rechecks this and
        // all locks/conflicts against the original pair before offering Home WRITE.
        var ownsTextPath = domain.Kind != StackDomainKind.Main && domain.ParentId.HasValue && !domain.IsDeleted &&
            !domain.WorkingChanges.Any(change => change.Kind is StackMutationKind.Rename or StackMutationKind.Delete &&
                (StringComparer.OrdinalIgnoreCase.Equals(path, change.Path) || StringComparer.OrdinalIgnoreCase.Equals(path, change.RenameTo))) &&
            domain.LocalChanges.Concat(domain.WorkingChanges).Any(change => StringComparer.OrdinalIgnoreCase.Equals(path, change.Path) ||
                change.Kind == StackMutationKind.Rename && StringComparer.OrdinalIgnoreCase.Equals(path, change.RenameTo));
        return AdmitBorrowedSource(async (effective, demand) =>
        {
            await ValidateAsync(tab.Source, observed, demand, effective);
            if (!SameSelection())
                throw new UnauthorizedAccessException("The selected Stacks file is absent or changed.");
            effective.ThrowIfCancellationRequested();
            return new StackBorrowedSourceSelection(identity, projectName, domain.Name, domain.Kind, ownsTextPath, _borrowedAuthority,
                checkToken => ValidateBorrowedSelectionAsync(tab.Source, observed, identity, checkToken),
                readToken => ReadBorrowedSourceAsync(tab.Source, observed, identity, readToken), SameSelection);
        }, token);
    }

    private Task ValidateBorrowedSelectionAsync(StackNativeProject project, StackPersistedSourceObservation observed,
        StackBorrowedSourceIdentity identity, CancellationToken token)
        => AdmitBorrowedSource(async (effective, demand) =>
        {
            await ValidateAsync(project, observed, demand, effective);
            if (!observed.ContainsEffectiveFile(identity.Path))
                throw new UnauthorizedAccessException("The exact selected Stacks file is absent.");
            return true;
        }, token);

    private Task<StackBorrowedSourceBytes> ReadBorrowedSourceAsync(StackNativeProject project,
        StackPersistedSourceObservation observed, StackBorrowedSourceIdentity identity, CancellationToken token)
        => AdmitBorrowedSource(async (effective, demand) =>
        {
            await ValidateAsync(project, observed, demand, effective);
            var resource = observed.CopyEffectiveFile(identity.Path)
                ?? throw new UnauthorizedAccessException("The exact selected Stacks file is absent.");
            var bytes = ImmutableArray.CreateRange(resource.Content);
            await ValidateAsync(project, observed, demand, effective);
            effective.ThrowIfCancellationRequested();
            return new StackBorrowedSourceBytes(identity, bytes, resource.Visibility, resource.IsBinary);
        }, token);

    private Task<T> AdmitBorrowedSource<T>(Func<CancellationToken, Func<CancellationToken, Task>, Task<T>> action,
        CancellationToken token)
    {
        lock (_originalGate)
        {
            if (IsRetiring || !_initialized || _failed || !_registeredProjectId.HasValue ||
                _demandBorrowedAuthority is not { } demand)
                return Task.FromException<T>(new UnauthorizedAccessException("The original Stacks read lease is unavailable."));
            token.ThrowIfCancellationRequested();
            CheckSourceCapacity();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var original = RunAsync(start.Task, demand);
            RetainOriginal(original);
            start.SetResult();
            return original;
        }

        async Task<T> RunAsync(Task start, Func<CancellationToken, Task> demand)
        {
            using var invocation = EnterDriver();
            await start;
            using var effective = CancellationTokenSource.CreateLinkedTokenSource(token, _borrowedAuthority);
            effective.Token.ThrowIfCancellationRequested();
            return await action(effective.Token, demand);
        }
    }

    private async Task ValidateAsync(StackNativeProject project, StackPersistedSourceObservation observation,
        Func<CancellationToken, Task> demand, CancellationToken token)
    {
        if (IsRetiring || observation.ProjectId != _registeredProjectId || !project.Actor.Can(StackCapability.ViewSource))
            throw new UnauthorizedAccessException("The original Stacks source authority retired.");
        await SourceAsync(() => demand(token));
        await SourceAsync(() => project.Engine.RevalidatePersistedSourceAsync(observation, project.Actor, token));
        await SourceAsync(() => demand(token));
        if (IsRetiring)
            throw new UnauthorizedAccessException("The original Stacks source authority retired.");
        token.ThrowIfCancellationRequested();
    }
}
