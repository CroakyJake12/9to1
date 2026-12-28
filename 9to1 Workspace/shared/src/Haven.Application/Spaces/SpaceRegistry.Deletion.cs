namespace Haven.Application;

public enum SpaceDeletionStage { AwaitingConversationDetach = 0, Complete = 1 }

/// <summary>Durable progress in the canonical Spaces registry, not a second Space or conversation store.</summary>
public sealed record SpaceDeletionOperation(Guid OperationId, Guid SpaceId, long ArchivedRevision,
    DateTimeOffset RequestedAt, SpaceDeletionStage Stage, DateTimeOffset? CompletedAt = null)
{
    /// <summary>Exact personal store/profile association for the scoped
    /// workflow. Optional for pre-existing registry-only operation records;
    /// such unbound records are never replayed by the new workflow.</summary>
    public SpaceDeletionAuthorityBinding? Authority { get; init; }
}

public sealed record SpaceDeletionAuthorityBinding(SettingsStoreIdentity RegistryStore,
    ResourceStoreIdentity ConversationStore, string ProfileId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => RegistryStore is { SchemaVersion: 1 } settings &&
        settings.StoreId != Guid.Empty && settings.CreatedAtUtc != default &&
        ConversationStore is { SchemaVersion: 1, NewlyCreated: false } sqlite &&
        sqlite.StoreId != Guid.Empty && sqlite.CreatedAtUtc != default &&
        !string.IsNullOrWhiteSpace(ProfileId);
}

public sealed partial class SpaceRegistry
{
    public async Task<SpaceDeletionOperation?> ReadDeletionAsync(Guid operationId, CancellationToken token = default)
    {
        var state = await _settings.GetAsync<SpaceRegistryState>(SettingsKey, token).ConfigureAwait(false);
        if (state is null) return null;
        if (state.Version is < 2 or > CurrentVersion) throw new InvalidDataException("The Space registry schema is unavailable.");
        ValidateDeletionState(state);
        return state.Deletions?.SingleOrDefault(item => item.OperationId == operationId);
    }

    public async Task<IReadOnlyList<SpaceDeletionOperation>> ReadPendingDeletionsAsync(CancellationToken token = default)
    {
        var state = await _settings.GetAsync<SpaceRegistryState>(SettingsKey, token).ConfigureAwait(false);
        if (state is null) return [];
        if (state.Version is < 2 or > CurrentVersion) throw new InvalidDataException("The Space registry schema is unavailable.");
        ValidateDeletionState(state);
        return state.Deletions?.Where(item => item.Stage == SpaceDeletionStage.AwaitingConversationDetach).ToArray() ?? [];
    }

    /// <summary>Atomically archives the exact current Space and records its resumable detach operation.
    /// SQL work follows separately; this method never claims the two stores committed atomically.</summary>
    public Task<SpaceDeletionOperation> BeginDeletionAsync(Guid spaceId, long expectedRevision, Guid operationId,
        CancellationToken token = default) =>
        BeginDeletionCoreAsync(spaceId, expectedRevision, operationId, null, null, null, token);

    /// <summary>One exact host-admitted deletion on the SAME singleton registry.
    /// This scoped guard does not replace an already configured store admission
    /// and does not authorize any other registry operation.</summary>
    internal Task<SpaceDeletionOperation> BeginDeletionAsync(SpaceDefinition expected, Guid operationId,
        SpaceDeletionAuthorityBinding binding, ISettingsCommitAdmission scopedAdmission, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(scopedAdmission);
        if (!binding.IsValid) throw new UnauthorizedAccessException("The scoped deletion requires exact existing store/profile identities.");
        return BeginDeletionCoreAsync(expected.Id, expected.Revision, operationId, expected, binding, scopedAdmission, token);
    }

    private Task<SpaceDeletionOperation> BeginDeletionCoreAsync(Guid spaceId, long expectedRevision, Guid operationId,
        SpaceDefinition? exact, SpaceDeletionAuthorityBinding? binding, ISettingsCommitAdmission? scopedAdmission, CancellationToken token)
    {
        RequireGuardedDeletion(scopedAdmission);
        if (operationId == Guid.Empty || spaceId == Guid.Empty || expectedRevision < 1) throw new ArgumentException("Deletion requires exact canonical identities and revision.");
        return MutateAsync(state =>
        {
            var operations = state.Deletions ?? [];
            if (operations.SingleOrDefault(item => item.OperationId == operationId) is { } replay)
            {
                if (replay.SpaceId != spaceId) throw new InvalidOperationException("This deletion operation belongs to another Space.");
                if (exact is not null && replay.ArchivedRevision != checked(expectedRevision + 1))
                    throw new SpaceRevisionConflictException(spaceId, expectedRevision, replay.ArchivedRevision - 1);
                if (replay.Authority != binding)
                    throw new UnauthorizedAccessException("This deletion operation belongs to a different or unbound original store/profile.");
                return (state, replay);
            }
            if (operations.Any(item => item.SpaceId == spaceId && item.Stage == SpaceDeletionStage.AwaitingConversationDetach))
                throw new InvalidOperationException("Finish the existing Space deletion before starting another.");
            var existing = FindRequired(state.Spaces, spaceId);
            if (existing.IsBuiltIn) throw new InvalidOperationException("Built-in Spaces cannot be deleted.");
            if (existing.Revision != expectedRevision) throw new SpaceRevisionConflictException(spaceId, expectedRevision, existing.Revision);
            if (exact is not null)
            {
                // SaveDraft changes its own revision, not the active Space
                // revision. Never delete a newer authored draft unnoticed.
                if (existing.DraftConfigurationRevision != exact.DraftConfigurationRevision)
                    throw new SpaceDraftRevisionConflictException(spaceId, exact.DraftConfigurationRevision, existing.DraftConfigurationRevision);
                if (existing.ActiveConfigurationRevision != exact.ActiveConfigurationRevision ||
                    existing.DraftBaseActiveRevision != exact.DraftBaseActiveRevision ||
                    existing.IsArchived != exact.IsArchived || existing.Origin != exact.Origin ||
                    existing.Kind != exact.Kind || existing.ParentSpaceId != exact.ParentSpaceId ||
                    existing.UpdatedAt != exact.UpdatedAt)
                    throw new InvalidOperationException("The confirmed Space changed; refresh and review deletion again.");
                if (existing.Origin != SpaceOrigin.UserCreated || existing.Kind is not (SpaceKind.General or SpaceKind.Chat) ||
                    existing.Shares is { Count: > 0 })
                    throw new UnauthorizedAccessException("This scoped deletion supports personal user-created Chat Spaces only.");
                if (state.Spaces.Any(candidate => candidate.ParentSpaceId == spaceId && !candidate.IsArchived))
                    throw new InvalidOperationException("Move or archive child Spaces before deleting their parent.");
            }
            var observedNow = _clock();
            var now = existing.UpdatedAt > observedNow ? existing.UpdatedAt : observedNow;
            var archived = existing with { IsArchived = true, Revision = checked(existing.Revision + 1), UpdatedAt = now };
            var operation = new SpaceDeletionOperation(operationId, spaceId, archived.Revision, now, SpaceDeletionStage.AwaitingConversationDetach)
            { Authority = binding };
            return (state with { Spaces = state.Spaces.Select(item => item.Id == spaceId ? archived : item).ToArray(),
                Deletions = [.. operations, operation] }, operation);
        }, token, allowPendingDeletion: true, scopedDeletionAdmission: scopedAdmission);
    }

    /// <summary>Only the owning deletion workflow calls this after its canonical SQL detach has been
    /// acknowledged. A failed final settings admission leaves the operation pending and retryable.</summary>
    public Task<SpaceDeletionOperation> CompleteDeletionAsync(Guid operationId, long expectedArchivedRevision,
        CancellationToken token = default) =>
        CompleteDeletionCoreAsync(operationId, expectedArchivedRevision, null, null, token);

    /// <summary>For a scoped host deletion, require the actual SQLite receipt
    /// already acquired by the owning workflow and its independent current
    /// settings authority. The receipt remains in SQLite for crash recovery.</summary>
    internal Task<SpaceDeletionOperation> CompleteDeletionAsync(SpaceConversationDetachReceipt receipt,
        ISettingsCommitAdmission scopedAdmission, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(scopedAdmission);
        return CompleteDeletionCoreAsync(receipt.OperationId, receipt.ArchivedRevision, receipt, scopedAdmission, token);
    }

    private Task<SpaceDeletionOperation> CompleteDeletionCoreAsync(Guid operationId, long expectedArchivedRevision,
        SpaceConversationDetachReceipt? receipt, ISettingsCommitAdmission? scopedAdmission, CancellationToken token)
    {
        RequireGuardedDeletion(scopedAdmission);
        return MutateAsync(state =>
        {
            var operation = (state.Deletions ?? []).SingleOrDefault(item => item.OperationId == operationId)
                ?? throw new KeyNotFoundException("The Space deletion operation is unavailable.");
            if (operation.ArchivedRevision != expectedArchivedRevision)
                throw new SpaceRevisionConflictException(operation.SpaceId, expectedArchivedRevision, operation.ArchivedRevision);
            if (operation.Authority is not null && receipt is null)
                throw new UnauthorizedAccessException("A scoped deletion requires its actual bound conversation detach receipt.");
            if (receipt is not null && (operation.Authority is not { IsValid: true } binding ||
                receipt.RegistryStoreIdentity != binding.RegistryStore ||
                receipt.StoreIdentity != binding.ConversationStore || receipt.ProfileId != binding.ProfileId ||
                receipt.SchemaVersion != 1 || receipt.OperationId != operation.OperationId ||
                receipt.SpaceId != operation.SpaceId || receipt.RequestedAt != operation.RequestedAt ||
                receipt.CommittedAt < operation.RequestedAt || receipt.StoreIdentity is not { SchemaVersion: 1 } identity ||
                identity.StoreId == Guid.Empty || identity.NewlyCreated || string.IsNullOrWhiteSpace(receipt.ProfileId) ||
                receipt.ConversationIds is null || receipt.ConversationIds.Count > 1000 ||
                receipt.ConversationIds.Any(id => id == Guid.Empty) ||
                receipt.ConversationIds.Count != receipt.ConversationIds.Distinct().Count()))
                throw new InvalidDataException("The actual conversation detach receipt does not match this pending operation.");
            if (operation.Stage == SpaceDeletionStage.Complete) return (state, operation);
            var space = FindRequired(state.Spaces, operation.SpaceId);
            if (!space.IsArchived || space.Revision != expectedArchivedRevision)
                throw new SpaceRevisionConflictException(space.Id, expectedArchivedRevision, space.Revision);
            var now = _clock();
            var earliest = receipt is null ? operation.RequestedAt : receipt.CommittedAt;
            var complete = operation with { Stage = SpaceDeletionStage.Complete, CompletedAt = now < earliest ? earliest : now };
            return (state with { Deletions = state.Deletions!.Select(item => item.OperationId == operationId ? complete : item).ToArray() }, complete);
        }, token, allowPendingDeletion: true, scopedDeletionAdmission: scopedAdmission);
    }

    public Task<bool> ClearDeletedSelectionAsync(Guid operationId, CancellationToken token = default) =>
        ClearDeletedSelectionCoreAsync(operationId, null, null, token);

    internal Task<bool> ClearDeletedSelectionAsync(Guid operationId, SpaceDeletionAuthorityBinding binding,
        ISettingsCommitAdmission scopedAdmission, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(scopedAdmission);
        return ClearDeletedSelectionCoreAsync(operationId, binding, scopedAdmission, token);
    }

    private async Task<bool> ClearDeletedSelectionCoreAsync(Guid operationId, SpaceDeletionAuthorityBinding? binding,
        ISettingsCommitAdmission? scopedAdmission, CancellationToken token)
    {
        RequireGuardedDeletion(scopedAdmission);
        var admission = await CaptureDeletionAdmissionAsync(scopedAdmission, token).ConfigureAwait(false);
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var snapshot = await _settings.ExportAsync(token).ConfigureAwait(false);
            snapshot.Settings.TryGetValue(SettingsKey, out var registryJson);
            if (registryJson is null) throw new KeyNotFoundException("The Space deletion operation is unavailable.");
            var state = System.Text.Json.JsonSerializer.Deserialize<SpaceRegistryState>(registryJson)
                ?? throw new InvalidDataException("The Space registry is invalid.");
            if (state.Version != CurrentVersion) throw new InvalidDataException("Deletion requires the current registry schema.");
            ValidateDeletionState(state);
            var operation = (state.Deletions ?? []).SingleOrDefault(item => item.OperationId == operationId)
                ?? throw new KeyNotFoundException("The Space deletion operation is unavailable.");
            if (operation.Authority is not null && scopedAdmission is null)
                throw new UnauthorizedAccessException("A scoped deletion requires its actual bound selection authority.");
            if (scopedAdmission is not null)
            {
                if (binding is not { IsValid: true } || operation.Authority != binding ||
                    operation.Stage != SpaceDeletionStage.Complete)
                    throw new InvalidOperationException("Do not clear the selected Space before the same original detach is acknowledged.");
                var archived = state.Spaces.SingleOrDefault(space => space.Id == operation.SpaceId);
                if (archived is null || !archived.IsArchived || archived.Revision != operation.ArchivedRevision)
                    return false; // A restored/replacement Space selection is not the original deletion.
            }
            snapshot.Settings.TryGetValue(CurrentSpaceSettingsKey, out var selectedJson);
            if (selectedJson is null || !Guid.TryParse(System.Text.Json.JsonSerializer.Deserialize<string>(selectedJson), out var selected) ||
                selected != operation.SpaceId) return false;
            if (await TryCommitAsync(CurrentSpaceSettingsKey, selectedJson, null,
                new Dictionary<string, string?> { [SettingsKey] = registryJson }, admission, token).ConfigureAwait(false)) return true;
        }
        throw new InvalidOperationException("The current Space selection kept changing; retry deletion recovery.");
    }

    private void RequireGuardedDeletion(ISettingsCommitAdmission? scopedAdmission)
    {
        if ((_captureAdmission is null && scopedAdmission is null) || _settings is not IVersionedSettingsGuardedCompareExchange)
            throw new UnauthorizedAccessException("Resumable deletion requires the actual guarded Spaces owner.");
    }

    private async ValueTask<ISettingsCommitAdmission?> CaptureDeletionAdmissionAsync(
        ISettingsCommitAdmission? scopedAdmission, CancellationToken token)
    {
        var original = await CaptureAdmissionAsync(token).ConfigureAwait(false);
        if (scopedAdmission is null) return original;
        if (original is null) return scopedAdmission;
        if (ReferenceEquals(original, scopedAdmission)) return original;
        return new CombinedDeletionAdmission(original, scopedAdmission);
    }

    private sealed class CombinedDeletionAdmission(ISettingsCommitAdmission original,
        ISettingsCommitAdmission scoped) : ISettingsCommitAdmission
    {
        public async ValueTask<bool> CheckAsync(SettingsCommitContext context, CancellationToken token) =>
            await original.CheckAsync(context, token).ConfigureAwait(false) &&
            await scoped.CheckAsync(context, token).ConfigureAwait(false);
    }

    private static void ValidateDeletionState(SpaceRegistryState state)
    {
        var operations = state.Deletions ?? [];
        if (state.Spaces is null || operations.Count > 10000) throw new InvalidDataException("Space deletion progress exceeds the supported registry bounds.");
        if (state.Version < 3 && operations.Count != 0)
            throw new InvalidDataException("Deletion progress requires Spaces registry schema 3.");
        var ids = new HashSet<Guid>(); var pending = new HashSet<Guid>();
        foreach (var operation in operations)
        {
            if (operation is null || operation.OperationId == Guid.Empty || operation.SpaceId == Guid.Empty || operation.ArchivedRevision < 1 ||
                !ids.Add(operation.OperationId) || !Enum.IsDefined(operation.Stage))
                throw new InvalidDataException("Space deletion progress has invalid or duplicate identities.");
            var space = state.Spaces.SingleOrDefault(item => item.Id == operation.SpaceId);
            if (space is null || space.IsBuiltIn) throw new InvalidDataException("Space deletion progress has no canonical user Space.");
            if (operation.Authority is { IsValid: false })
                throw new InvalidDataException("Preserve the invalid scoped Space deletion store/profile association for recovery.");
            if (operation.Stage == SpaceDeletionStage.AwaitingConversationDetach &&
                (!pending.Add(operation.SpaceId) || !space.IsArchived || space.Revision != operation.ArchivedRevision || operation.CompletedAt is not null))
                throw new InvalidDataException("Pending Space deletion no longer matches its archived revision.");
            if (operation.Stage == SpaceDeletionStage.Complete && operation.CompletedAt is null)
                throw new InvalidDataException("Completed Space deletion is missing its acknowledgement.");
        }
    }

    private static void EnsurePendingDeletionsUnchanged(SpaceRegistryState before, SpaceRegistryState after)
    {
        foreach (var operation in before.Deletions ?? [])
        {
            if (operation.Stage != SpaceDeletionStage.AwaitingConversationDetach) continue;
            if (!ReferenceEquals(before.Spaces.Single(item => item.Id == operation.SpaceId),
                after.Spaces.SingleOrDefault(item => item.Id == operation.SpaceId)))
                throw new InvalidOperationException("Finish the pending conversation detach before editing or restoring this Space.");
        }
    }
}
