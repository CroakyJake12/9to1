using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Shell;

namespace Haven.Desktop.Services;

/// <summary>One actual registered host's scope owner, not a snapshot or tab label.
/// Its private lease must fence all originating mounts, starts, assignment and
/// retained page/task admissions for the exact Space. Unknown ingress refuses.
/// IsCurrent/issuer checks are pure and thread-safe (no dispatcher/owner I/O).</summary>
internal interface IOriginalSpaceDeletionHostParticipant
{
    IWorkspaceSessionSource Host { get; }
    bool IsCurrent { get; }
    Task<IOriginalSpaceDeletionHostLease?> TryAcquireAsync(Guid spaceId, CancellationToken token);
    bool IsIssuedOriginalLease(IOriginalSpaceDeletionHostLease lease);
}

internal interface IOriginalSpaceDeletionHostLease : IAsyncDisposable
{
    IWorkspaceSessionSource Host { get; }
    Guid SpaceId { get; }
    bool IsCurrent { get; }
    Task<bool> PrepareAsync(SpaceDefinition actualSpace, IReadOnlyList<Conversation> originalRows, CancellationToken token);
    void RetainOperation(SpaceDeletionOperation operation);
    void RetainCommittedDetach(SpaceConversationDetachReceipt receipt);
    Task<bool> ReconcileAsync(SpaceConversationDetachReceipt receipt, CancellationToken token);
}

public sealed partial class WorkspaceSessionCoordinator : ISpaceDeletionRetainedOwnerIssuer
{
    // The SAME authoritative registered/weak presentation roster is used. No
    // new window registry or invisible cohort is inferred from persisted IDs.
    private readonly Dictionary<IWorkspaceSessionSource, IOriginalSpaceDeletionHostParticipant> _spaceDeletionHosts =
        new(ReferenceEqualityComparer.Instance);
    private OriginalSpaceDeletionLease? _spaceDeletion;

    internal void RegisterOriginalSpaceDeletionHost(IOriginalSpaceDeletionHostParticipant actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        var host = actual.Host ?? throw new InvalidOperationException("The actual deletion host is required.");
        lock (_gate)
        {
            if (_finalSave is not null || _spaceDeletion is not null ||
                !CurrentDeletionHostRosterUnderGate().Any(value => ReferenceEquals(value, host)) ||
                _spaceDeletionHosts.ContainsKey(host))
                throw new InvalidOperationException("Register only the same live, uniquely owned workspace host before a Space deletion.");
            _spaceDeletionHosts.Add(host, actual);
        }
    }

    internal void UnregisterOriginalSpaceDeletionHost(IOriginalSpaceDeletionHostParticipant actual)
    {
        var host = actual.Host;
        lock (_gate)
        {
            if (_spaceDeletionHosts.TryGetValue(host, out var current) && ReferenceEquals(current, actual))
                _spaceDeletionHosts.Remove(host);
            // If an actual host retires during a deletion, currentness fails
            // rather than substituting another participant or waiving the
            // retained lease's original close/reconciliation.
        }
    }

    // Called at actual registration points under the existing session gate.
    // While a scope deletion is admitted no *new unknown* host or popup may
    // enter the roster between final guard and commit. Existing registered
    // hosts rely on their own exact scope-exclusive leases. Ordinary session
    // registration has no extra restrictions outside a deletion lease.
    private void DemandOriginalSpaceDeletionHostAdmissionUnderGate(IWorkspaceSessionSource candidate)
    {
        if (_spaceDeletion is { } deletion &&
            !deletion.Hosts.Any(host => ReferenceEquals(host, candidate)))
            throw new InvalidOperationException("Wait for the original Space deletion scope to settle before opening another workspace host.");
    }

    private void DemandOriginalSpaceDeletionPopupAdmissionUnderGate(Guid windowId)
    {
        if (_spaceDeletion is not null && !_popUps.ContainsKey(windowId))
            throw new InvalidOperationException("Wait for the original Space deletion scope to settle before opening another popup.");
    }

    private IWorkspaceSessionSource[] CurrentDeletionHostRosterUnderGate()
    {
        _originalConversationHosts.RemoveAll(item => !item.TryGetTarget(out _));
        // Conservatively keep every still-retained weak host. Never call a
        // shell's original lifetime while holding the session gate or infer
        // its retirement from a window flag. The actual participant must
        // provide a healthy owner proof; an unknown/closed retained owner
        // refuses rather than disappearing from the deletion cohort.
        return _shells.Keys.Concat(_originalConversationHosts
                .Select(item => item.TryGetTarget(out var host) ? host : null).OfType<IWorkspaceSessionSource>())
            .Distinct<IWorkspaceSessionSource>(ReferenceEqualityComparer.Instance).ToArray();
    }

    private bool OwnsDeletionRosterUnderGate(OriginalSpaceDeletionLease actual)
    {
        if (!ReferenceEquals(_spaceDeletion, actual) || _finalSave is not null || _popUps.Count != 0) return false;
        var current = CurrentDeletionHostRosterUnderGate();
        return current.Length == actual.Hosts.Count &&
            current.All(host => actual.Hosts.Any(expected => ReferenceEquals(expected, host))) &&
            Enumerable.Range(0, actual.Hosts.Count).All(index =>
                _spaceDeletionHosts.TryGetValue(actual.Hosts[index], out var registered) &&
                ReferenceEquals(registered, actual.Participants[index]));
    }

    /// <summary>Acquire the complete actual presentation roster. Missing,
    /// unknown, unsupported or contended hosts refuse before any deletion intent.
    /// No caller can supply a substitute list or an empty 'all settled' cohort.</summary>
    internal async Task<ISpaceDeletionRetainedOwnerLease?> TryAcquireOriginalSpaceDeletionAsync(
        IWorkspaceSessionSource requesting, Guid spaceId, Action<Task> retain, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(requesting);
        ArgumentNullException.ThrowIfNull(retain);
        if (spaceId == Guid.Empty) return null;
        OriginalSpaceDeletionLease admitted;
        lock (_gate)
        {
            if (_spaceDeletion is not null || _finalSave is not null || _popUps.Count != 0) return null;
            var hosts = CurrentDeletionHostRosterUnderGate();
            if (hosts.Length == 0 || hosts.Length > 32 || !hosts.Any(host => ReferenceEquals(host, requesting))) return null;
            var participants = new List<IOriginalSpaceDeletionHostParticipant>();
            foreach (var host in hosts)
            {
                if (!_spaceDeletionHosts.TryGetValue(host, out var actual) || !ReferenceEquals(actual.Host, host))
                    return null; // No actual participant, no scope authority.
                participants.Add(actual);
            }
            admitted = new(this, spaceId, hosts, participants.ToArray(), retain);
            _spaceDeletion = admitted; // Atomic roster reservation before any callback.
        }

        bool ready = false;
        Exception? failure = null;
        try { ready = await admitted.AcquireAsync(token).ConfigureAwait(false); }
        catch (Exception cause) { failure = cause; }
        if (ready && failure is null) return admitted;
        try { await admitted.DisposeAsync().ConfigureAwait(false); }
        catch (Exception cleanup)
        {
            if (failure is not null) throw new AggregateException("Actual deletion scope acquisition and cleanup failed.", failure, cleanup);
            throw;
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return null;
    }

    public bool IsIssuedOriginalDeletionLease(ISpaceDeletionRetainedOwnerLease lease)
    {
        if (lease is not OriginalSpaceDeletionLease actual || !ReferenceEquals(actual.Owner, this)) return false;
        lock (_gate) if (!OwnsDeletionRosterUnderGate(actual)) return false;
        if (!actual.ParticipantsCurrent) return false;
        lock (_gate) return OwnsDeletionRosterUnderGate(actual);
    }

    private void ReleaseDeletionRoster(OriginalSpaceDeletionLease actual)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_spaceDeletion, actual))
                throw new InvalidOperationException("The original Space deletion roster reservation changed.");
            _spaceDeletion = null;
        }
    }

    private sealed class OriginalSpaceDeletionLease(WorkspaceSessionCoordinator owner, Guid spaceId,
        IWorkspaceSessionSource[] hosts, IOriginalSpaceDeletionHostParticipant[] participants,
        Action<Task> retain) : ISpaceDeletionRetainedOwnerLease
    {
        private readonly object _gate = new();
        private readonly List<(IOriginalSpaceDeletionHostParticipant Participant, IOriginalSpaceDeletionHostLease Lease)> _leases = [];
        private readonly List<Task> _actualChildren = [];
        private bool _ready;
        private Task? _close;
        private SpaceDeletionOperation? _operation;
        private SpaceConversationDetachReceipt? _receipt;
        internal WorkspaceSessionCoordinator Owner => owner;
        public Guid SpaceId => spaceId;
        internal IReadOnlyList<IWorkspaceSessionSource> Hosts { get; } = Array.AsReadOnly(hosts);
        internal IReadOnlyList<IOriginalSpaceDeletionHostParticipant> Participants { get; } = Array.AsReadOnly(participants);
        public bool IsCurrent => owner.IsIssuedOriginalDeletionLease(this);

        internal bool ParticipantsCurrent
        {
            get
            {
                (IOriginalSpaceDeletionHostParticipant Participant, IOriginalSpaceDeletionHostLease Lease)[] exact;
                lock (_gate)
                {
                    if (!_ready || _close is not null || _leases.Count != Participants.Count) return false;
                    exact = _leases.ToArray();
                }
                return exact.All(entry => entry.Participant.IsCurrent &&
                    entry.Participant.IsIssuedOriginalLease(entry.Lease) && entry.Lease.IsCurrent &&
                    entry.Lease.SpaceId == SpaceId && ReferenceEquals(entry.Lease.Host, entry.Participant.Host));
            }
        }

        internal async Task<bool> AcquireAsync(CancellationToken token)
        {
            foreach (var participant in Participants)
            {
                token.ThrowIfCancellationRequested();
                lock (owner._gate) if (!owner.OwnsDeletionRosterUnderGate(this)) return false;
                if (!participant.IsCurrent) return false;
                // Capture the actual late successful owner even if external
                // task retention failed. Independent close must still join it.
                var acquired = await ObserveAsync(() => participant.TryAcquireAsync(SpaceId, token),
                    lease =>
                    {
                        if (lease is not null)
                            lock (_gate) _leases.Add((participant, lease));
                    }).ConfigureAwait(false);
                if (acquired is null || !participant.IsIssuedOriginalLease(acquired) ||
                    acquired.SpaceId != SpaceId || !ReferenceEquals(acquired.Host, participant.Host) ||
                    !acquired.IsCurrent) return false;
            }
            lock (_gate) _ready = true;
            return IsCurrent;
        }

        public async Task<bool> PrepareAsync(SpaceDefinition actualSpace, IReadOnlyList<Conversation> rows, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(actualSpace);
            ArgumentNullException.ThrowIfNull(rows);
            if (actualSpace.Id != SpaceId || rows.Any(row => row.SpaceId != SpaceId) ||
                rows.Select(row => row.Id).Distinct().Count() != rows.Count || !IsCurrent)
                return false;
            var prepared = true;
            foreach (var entry in SnapshotLeases())
            {
                if (!IsCurrent) return false;
                if (!await ObserveAsync(() => entry.Lease.PrepareAsync(actualSpace, rows, token)).ConfigureAwait(false))
                    prepared = false;
            }
            return prepared && IsCurrent;
        }

        public void RetainOperation(SpaceDeletionOperation operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (operation.SpaceId != SpaceId || operation.Authority is not { IsValid: true })
                throw new UnauthorizedAccessException("The durable Space operation belongs to another or unbound scope.");
            lock (_gate)
            {
                if (_operation is not null && _operation != operation)
                    throw new InvalidOperationException("This retained scope already owns another durable operation.");
                _operation = operation; // Actual private custody before callbacks.
            }
            Broadcast(entry => entry.Lease.RetainOperation(operation));
        }

        public void RetainCommittedDetach(SpaceConversationDetachReceipt receipt)
        {
            ArgumentNullException.ThrowIfNull(receipt);
            lock (_gate)
            {
                if (_operation is not { } operation || operation.SpaceId != receipt.SpaceId ||
                    operation.OperationId != receipt.OperationId || operation.ArchivedRevision != receipt.ArchivedRevision ||
                    operation.Authority?.RegistryStore != receipt.RegistryStoreIdentity ||
                    operation.Authority?.ConversationStore != receipt.StoreIdentity ||
                    operation.Authority?.ProfileId != receipt.ProfileId ||
                    operation.RequestedAt != receipt.RequestedAt ||
                    (_receipt is not null && !ReferenceEquals(_receipt, receipt)))
                    throw new UnauthorizedAccessException("This detach receipt does not belong to the same privately retained original operation.");
                _receipt = receipt;
            }
            Broadcast(entry => entry.Lease.RetainCommittedDetach(receipt));
        }

        public async Task<bool> ReconcileAsync(SpaceConversationDetachReceipt receipt, CancellationToken token)
        {
            lock (_gate) if (!ReferenceEquals(_receipt, receipt)) return false;
            if (!IsCurrent) return false;
            var all = true; var failures = new List<Exception>();
            // The acknowledged effect is already durable. Every retained
            // original must independently reconcile or safely remain refused;
            // a failing sibling cannot skip the others.
            foreach (var entry in SnapshotLeases())
                try { if (!await ObserveAsync(() => entry.Lease.ReconcileAsync(receipt, token)).ConfigureAwait(false)) all = false; }
                catch (Exception cause) { failures.Add(cause); }
            if (failures.Count != 0) throw new AggregateException("Actual retained Space owner reconciliation remains unresolved.", failures);
            return all && IsCurrent;
        }

        public ValueTask DisposeAsync()
        {
            Task actual; TaskCompletionSource? start = null;
            lock (_gate)
            {
                if (_close is null)
                {
                    start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _close = CloseAsync(start.Task);
                }
                actual = _close;
            }
            start?.SetResult();
            return new(actual);
        }

        private async Task CloseAsync(Task start)
        {
            await start.ConfigureAwait(false);
            var failures = new List<Exception>();
            Task[] prior;
            lock (_gate) prior = _actualChildren.ToArray();
            // Join every actual operation independently before releasing any
            // participant's retained scope. No failed child skips its sibling.
            foreach (var raw in prior)
                try { await raw.ConfigureAwait(false); } catch (Exception cause) { failures.Add(raw.Exception ?? cause); }
            var closes = new List<Task>();
            foreach (var entry in SnapshotLeases())
            {
                try
                {
                    // Each actual participant's contract prohibits reopening
                    // unreconciled pages after a retained durable operation.
                    var task = entry.Lease.DisposeAsync().AsTask();
                    lock (_gate) _actualChildren.Add(task);
                    closes.Add(task);
                    try { retain(task); } catch (Exception cause) { failures.Add(cause); }
                }
                catch (Exception cause) { failures.Add(cause); }
            }
            foreach (var close in closes)
                try { await close.ConfigureAwait(false); } catch (Exception cause) { failures.Add(close.Exception ?? cause); }
            if (failures.Count != 0)
                throw new AggregateException("Actual Space scope lease releases remain unresolved; retain the original roster reservation.", failures);
            owner.ReleaseDeletionRoster(this);
        }

        private (IOriginalSpaceDeletionHostParticipant Participant, IOriginalSpaceDeletionHostLease Lease)[] SnapshotLeases()
        {
            lock (_gate) return _leases.ToArray();
        }

        private void Broadcast(Action<(IOriginalSpaceDeletionHostParticipant Participant, IOriginalSpaceDeletionHostLease Lease)> action)
        {
            var failures = new List<Exception>();
            foreach (var entry in SnapshotLeases())
                try { action(entry); } catch (Exception cause) { failures.Add(cause); }
            if (failures.Count != 0) throw new AggregateException("Original Space deletion receipt custody remains unresolved.", failures);
        }

        private async Task<T> ObserveAsync<T>(Func<Task<T>> factory, Action<T>? capture = null)
        {
            var actual = factory() ?? throw new InvalidOperationException("No actual retained Space host Task was returned.");
            lock (_gate) _actualChildren.Add(actual);
            Exception? callback = null, terminal = null; T result = default!;
            try { retain(actual); } catch (Exception cause) { callback = cause; }
            try { result = await actual.ConfigureAwait(false); capture?.Invoke(result); }
            catch (Exception cause) { terminal = actual.Exception ?? cause; }
            if (callback is not null && terminal is not null) throw new AggregateException("Actual Space host retention and work failed.", callback, terminal);
            if (callback is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(callback).Throw();
            if (terminal is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(terminal).Throw();
            return result;
        }
    }
}
