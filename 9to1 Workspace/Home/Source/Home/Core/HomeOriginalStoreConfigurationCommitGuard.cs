using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

/// <summary>A narrowing final check for one existing configuration record and its actual
/// same-Home store ownership. Capture performs original scoped reads before a write begins.
/// The guard uses the supplied writer-locked state; it never reads or reacquires Home.
/// This is neither a setup approval nor an owner mutation grant. The owning caller still
/// supplies its reviewed candidate, exact record CAS and physical/provider checks.</summary>
public sealed class HomeOriginalStoreConfigurationCommitGuard : IHomeOriginalScopedStateCommitActorGuard
{
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly AuthenticatedResourceActor _actor;
    private readonly VerifiedResourceStoreOwnership _ownership;
    private readonly string _configurationId;
    private readonly byte[] _configurationFingerprint;
    private readonly Func<bool> _lifetime;
    private readonly Action<Action> _source;
    private readonly Action<Task> _retain;

    private HomeOriginalStoreConfigurationCommitGuard(HomeLocalProfileIdentity profiles,
        AuthenticatedResourceActor actor, VerifiedResourceStoreOwnership ownership,
        string configurationId, byte[] configurationFingerprint, Func<bool> lifetime,
        Action<Action> source, Action<Task> retain)
    {
        _profiles = profiles; _actor = actor; _ownership = ownership;
        _configurationId = configurationId; _configurationFingerprint = configurationFingerprint;
        _lifetime = lifetime; _source = source; _retain = retain;
    }

    public static async Task<HomeOriginalStoreConfigurationCommitGuard> CaptureAsync(
        FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
        HomeResourceStoreOwnershipAuthority ownership, string resourceKind, string storeId,
        AuthenticatedResourceActor actor, HomeCoreStateRecord originalConfiguration,
        Func<bool> lifetime, Action<Action> originalSource, Action<Task> retainOriginalTask,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(ownership); ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(originalConfiguration); ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(originalSource); ArgumentNullException.ThrowIfNull(retainOriginalTask);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKind); ArgumentException.ThrowIfNullOrWhiteSpace(storeId);
        token.ThrowIfCancellationRequested();
        if (!profiles.IsBoundToStore(store) || !ownership.IsBoundTo(store, profiles) || !lifetime())
            throw new UnauthorizedAccessException("Retain the same original Home store, profiles, ownership and setup lifetime.");
        if (string.IsNullOrWhiteSpace(originalConfiguration.RecordId) || originalConfiguration.Revision < 1)
            throw new ArgumentException("Capture an existing original Home configuration record.", nameof(originalConfiguration));

        // Capture caller-owned JSON before the first await. No caller-provided receipt or
        // reconstructed ownership record ID can become the canonical ownership proof.
        var configurationId = originalConfiguration.RecordId;
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(originalConfiguration));
        var observed = await HomeOriginalScopedSourceCallbacks.AwaitAsync(() =>
            ownership.GetVerifiedWithinOriginalSourceAsync(resourceKind, storeId,
                originalSource, retainOriginalTask, token).AsTask(), originalSource, retainOriginalTask).ConfigureAwait(false);
        if (observed?.Receipt is null || observed.ResourceKind != resourceKind || observed.StoreId != storeId ||
            observed.ProfileId != actor.ProfileId)
            throw new UnauthorizedAccessException("The actual original Home store ownership receipt is unavailable.");
        var read = await HomeOriginalScopedSourceCallbacks.AwaitAsync(() => store.ReadAsync(token),
            originalSource, retainOriginalTask).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidDataException("Original Home configuration state is unavailable; preserve setup for recovery.");
        var guard = new HomeOriginalStoreConfigurationCommitGuard(profiles, actor, observed,
            configurationId, fingerprint, lifetime, originalSource, retainOriginalTask);
        // This is only capture-time observation. The actual WriteGuarded invocation below
        // checks its own latest locked state at both admission and final publication.
        if (!await guard.CheckAsync(read.State!, actor, HomeStateCommitPhase.Admission, token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original configuration, ownership, actor or setup lifetime changed during capture.");
        token.ThrowIfCancellationRequested();
        return guard;
    }

    public ValueTask<bool> CheckAsync(HomeCoreStoredState lockedState, AuthenticatedResourceActor expectedActor,
        HomeStateCommitPhase phase, CancellationToken cancellationToken) =>
        new(HomeOriginalScopedSourceCallbacks.AwaitAsync(() => CheckCoreAsync(lockedState, expectedActor,
            phase, _source, _retain, cancellationToken), _source, _retain));

    public ValueTask<bool> CheckAsync(HomeCoreStoredState lockedState, AuthenticatedResourceActor expectedActor,
        HomeStateCommitPhase phase, Action<Action> originalSynchronousScope, Action<Task> retainOriginalTask,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(originalSynchronousScope); ArgumentNullException.ThrowIfNull(retainOriginalTask);
        void Scope(Action body) => _source(() => originalSynchronousScope(body));
        void Retain(Task actual) { _retain(actual); retainOriginalTask(actual); }
        return new(HomeOriginalScopedSourceCallbacks.AwaitAsync(() => CheckCoreAsync(lockedState,
            expectedActor, phase, Scope, Retain, cancellationToken), Scope, Retain));
    }

    private async Task<bool> CheckCoreAsync(HomeCoreStoredState lockedState, AuthenticatedResourceActor expectedActor,
        HomeStateCommitPhase phase, Action<Action> source, Action<Task> retain, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(lockedState); ArgumentNullException.ThrowIfNull(expectedActor);
        token.ThrowIfCancellationRequested();
        if (!Matches(lockedState, expectedActor)) return false;
        var current = await HomeOriginalScopedSourceCallbacks.AwaitAsync(() =>
            _profiles.CheckAsync(lockedState, _actor, phase, source, retain, token).AsTask(),
            source, retain).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        // The original profile check awaits actual OS principal reads. Retirement during
        // that await must still deny the publication; the same locked records remain required.
        return current && Matches(lockedState, expectedActor);
    }

    private bool Matches(HomeCoreStoredState state, AuthenticatedResourceActor actor)
    {
        if (actor != _actor || !_lifetime() || !HomeLocalStoreOwnership.IsReceiptCurrentInState(state, _ownership)) return false;
        var records = state.Records.Where(item => item.RecordId == _configurationId).Take(2).ToArray();
        return records.Length == 1 && CryptographicOperations.FixedTimeEquals(_configurationFingerprint,
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(records[0])));
    }
}
