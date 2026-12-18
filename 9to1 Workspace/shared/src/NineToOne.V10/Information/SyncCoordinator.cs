using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Sync transport and revision reconciliation; the domain owner decides merge semantics.</summary>
public sealed class SyncCoordinator : ISyncCoordinator
{
    private readonly JsonState<SyncStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SyncCoordinator(string rootDirectory)
    {
        _state = new JsonState<SyncStore>(rootDirectory, "info.sync");
    }

    public async Task RegisterParticipantAsync(string participantId, Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(participantId, nameof(participantId));
        V10Guard.NotNull(scope, nameof(scope));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Participants[participantId] = new SyncParticipant(participantId, scope.WorkspaceId, scope.PrincipalId, DateTimeOffset.UtcNow);
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncPullPage> PullAsync(string participantId, string? cursor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(participantId, nameof(participantId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (!state.Participants.ContainsKey(participantId))
                {
                    throw V10Guard.NotFound("info.sync_offline", "F-INFO", "The sync participant is not registered.");
                }

                var since = cursor is not null && long.TryParse(cursor, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                var changes = state.Changes.Where(change => change.Sequence > since).OrderBy(change => change.Sequence).ToArray();
                var next = changes.Length == 0 ? since.ToString(System.Globalization.CultureInfo.InvariantCulture) : changes[^1].Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return new SyncPullPage(changes.Select(change => change.Change).ToArray(), next);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncReceipt> PushAsync(string participantId, IReadOnlyList<SyncChange> changes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(participantId, nameof(participantId));
        V10Guard.NotNull(changes, nameof(changes));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Participants.TryGetValue(participantId, out var participant))
                {
                    throw V10Guard.NotFound("info.sync_offline", "F-INFO", "The sync participant is not registered.");
                }

                if (participant.PrincipalId != ctx.Principal.PrincipalId && ctx.Principal.Kind != PrincipalKind.Organisation)
                {
                    throw V10Guard.Denied("info.permission_denied", "F-INFO", "The sync participant is bound to another principal.", ctx.TraceId);
                }

                var conflicts = new List<string>();
                var pushed = 0;
                foreach (var change in changes)
                {
                    if (change.ExpectedRevision is null)
                    {
                        conflicts.Add(change.Resource.IdentityKey);
                        continue;
                    }

                    state.Sequence++;
                    state.Changes.Add(new StoredSyncChange(state.Sequence, participantId, change));
                    pushed++;
                    if (state.LastChange.TryGetValue(change.Resource.IdentityKey, out var last) &&
                        !string.Equals(last.ExpectedRevision, change.ExpectedRevision, StringComparison.Ordinal))
                    {
                        conflicts.Add(change.Resource.IdentityKey);
                    }

                    state.LastChange[change.Resource.IdentityKey] = change;
                }

                return new SyncReceipt($"sync-{Guid.NewGuid():N}", participantId, pushed, DateTimeOffset.UtcNow, conflicts);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ReconciliationResult> ReconcileAsync(string participantId, IReadOnlyList<SyncChange> local, IReadOnlyList<SyncChange> remote, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(participantId, nameof(participantId));
        V10Guard.NotNull(local, nameof(local));
        V10Guard.NotNull(remote, nameof(remote));
        var localById = local.GroupBy(change => change.Resource.IdentityKey).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var remoteById = remote.GroupBy(change => change.Resource.IdentityKey).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var applied = new List<ResourceRef>();
        var conflicts = new List<SyncConflict>();
        var pending = new List<SyncChange>();
        foreach (var identity in localById.Keys.Union(remoteById.Keys, StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            var hasLocal = localById.TryGetValue(identity, out var localChange);
            var hasRemote = remoteById.TryGetValue(identity, out var remoteChange);
            if (hasLocal && hasRemote)
            {
                var localRevision = localChange!.ExpectedRevision ?? "local-draft";
                var remoteRevision = remoteChange!.ExpectedRevision ?? "remote-draft";
                if (localRevision == remoteRevision)
                {
                    applied.Add(localChange.Resource);
                }
                else
                {
                    conflicts.Add(new SyncConflict(localChange.Resource, localRevision, remoteRevision, "domain-merge-decision-required"));
                    pending.Add(localChange);
                }
            }
            else if (hasRemote)
            {
                applied.Add(remoteChange!.Resource);
            }
            else if (hasLocal)
            {
                pending.Add(localChange!);
            }
        }

        var outcome = conflicts.Count > 0 ? "conflict" : pending.Count > 0 ? "pending_local" : "in_sync";
        return Task.FromResult(new ReconciliationResult(outcome, applied, conflicts, pending));
    }

    private sealed class SyncStore
    {
        public Dictionary<string, SyncParticipant> Participants { get; set; } = new(StringComparer.Ordinal);
        public List<StoredSyncChange> Changes { get; set; } = [];
        public Dictionary<string, SyncChange> LastChange { get; set; } = new(StringComparer.Ordinal);
        public long Sequence { get; set; }
    }

    private sealed record SyncParticipant(string ParticipantId, string WorkspaceId, string PrincipalId, DateTimeOffset RegisteredAt);
    private sealed record StoredSyncChange(long Sequence, string ParticipantId, SyncChange Change);
}
