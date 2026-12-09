using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Games;

namespace HavenOS.Home.Core;

// These owners are obtained only from the original exact context accepted by
// the configured Resources broker. Interfaces alone cannot mint a permit.
public interface IHomeOriginalGamesHudReview : IOriginalCanonicalWriteContext
{
    IHomeGamesHudNativeEffectOwner NativeEffectOwner { get; }
    Task<GamesHudRecoveryProgress> InspectOriginalProgressAsync(GamesHudRecoveryJournalCursor cursor, CancellationToken token);
}

public interface IHomeGamesHudNativeEffectOwner
{
    Task ValidateOriginalHudRuntimeAsync(HomeGamesHudAttachmentIntent intent, IReadOnlyList<string> exactTexts, CancellationToken token);
    GamesHudRecoveryProgress InspectOwnedPublicationProgress(IReadOnlyList<GamesHudRecoveryFileEffect> footprint,
        GamesHudRecoveryJournalCursor cursor);
    Task<HomeGamesHudEffectReceipt> PublishOriginalHudEffectAsync(HomeGamesHudEffectPermit permit, string reviewedText,
        CancellationToken token);
}

public sealed record HomeGamesHudEffectReceipt(int Index, string Path, string AfterSha256, string NativeIdentity,
    string? PreservedPreimageIdentity = null);

/// <summary>A single private finite native action under the actual claimed Home
/// lease. Only the exact native owner retained by the original Files review can
/// enter; an active grant never escapes this callback. No retries.</summary>
public sealed class HomeGamesHudEffectPermit
{
    internal HomeGamesHudEffectPermit(HomeResourceOperationBroker broker, FileHomeCoreStateStore store,
        HomeLocalProfileIdentity profiles, HomeClaimedResourceAttestation attestation, TimeProvider clock,
        IHomeGamesHudNativeEffectOwner owner, HomeGamesHudAttachmentIntent intent, int index, IHomeStateCommitActorGuard armedGuard)
    {
        _broker = broker; _store = store; _profiles = profiles; _attestation = attestation;
        _owner = owner; _clock = clock; _armedGuard = armedGuard; Intent = intent; Index = index;
    }

    private readonly HomeResourceOperationBroker _broker;
    private readonly FileHomeCoreStateStore _store;
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly HomeClaimedResourceAttestation _attestation;
    private readonly IHomeGamesHudNativeEffectOwner _owner;
    private readonly TimeProvider _clock;
    private readonly IHomeStateCommitActorGuard _armedGuard;
    private int _used;
    public HomeGamesHudAttachmentIntent Intent { get; }
    public int Index { get; }
    public GamesHudRecoveryFileEffect Effect => Intent.Effects[Index];

    public void DemandStaging(IHomeGamesHudNativeEffectOwner owner, string path, string digest)
    {
        if (!ReferenceEquals(owner, _owner) || path != Effect.Path || digest != Effect.AfterSha256
            || Volatile.Read(ref _used) != 0 || _clock.GetUtcNow() >= Intent.ExpiresAtUtc
            || !ReferenceEquals(_broker.CaptureClaimedAttestation(_attestation.Capability), _attestation))
            throw new UnauthorizedAccessException("This is not the exact current reviewed HUD effect.");
    }

    public async Task<HomeGamesHudEffectReceipt> CommitOnceAsync(IHomeGamesHudNativeEffectOwner owner, string path,
        string digest, Func<HomeGamesHudEffectReceipt> commit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(commit);
        DemandStaging(owner, path, digest);
        if (Interlocked.Exchange(ref _used, 1) != 0)
            throw new UnauthorizedAccessException("The exact HUD effect already entered its native boundary.");
        await using var entry = await _store.AcquireLocalOperationLeaseCoreAsync(_profiles, _attestation.Actor, _armedGuard, token)
            .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("The individual Home approval changed before this HUD effect.");
        token.ThrowIfCancellationRequested();
        if (_clock.GetUtcNow() >= Intent.ExpiresAtUtc || !await entry.IsCurrentAsync(token).ConfigureAwait(false)
            || _clock.GetUtcNow() >= Intent.ExpiresAtUtc)
            throw new UnauthorizedAccessException("The HUD review expired or changed before this native effect.");
        var result = commit(); // synchronous through native swap, identity readback and durable flush
        if (!ValidReceipt(result, Index, Effect))
            throw new IOException("The native HUD receipt does not match the reviewed effect; inspect rather than retry.");
        return result;
    }

    internal static bool ValidReceipt(HomeGamesHudEffectReceipt? result, int index, GamesHudRecoveryFileEffect effect)
        => result is not null && result.Index == index && result.Path == effect.Path
            && result.AfterSha256 == effect.AfterSha256 && ValidIdentity(result.NativeIdentity)
            && (effect.BeforeSha256 is null ? result.PreservedPreimageIdentity is null : ValidIdentity(result.PreservedPreimageIdentity));

    private static bool ValidIdentity(string? value) => value is { Length: 64 }
        && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}

public sealed class HomeGamesHudAttachmentActionPolicySource : IHomeActionPolicySource
{
    public HavenOS.Home.PermissionsTrustNotifications.HomePermissionActionPolicy? TryGet(string appId, string actionId)
        => appId == "games" && actionId == HomeGamesHudAttachmentIntent.HomeAction
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, false, false,
                RequiresPerActionApproval: true) : null;
}

/// <summary>In-process observation of the actual terminal Home journal. It is
/// not a path selection or engine launch grant; the original Files owner must
/// independently match its currently registered native root and exact inputs.</summary>
public sealed class HomeCompletedGamesHudReview
{
    internal HomeCompletedGamesHudReview(HomeGamesHudAttachmentCheckpoint checkpoint) => Checkpoint = checkpoint;
    public HomeGamesHudAttachmentCheckpoint Checkpoint { get; }
}

public sealed partial class HomeResourceOperationBroker
{
    /// <summary>Submit only an already individually claimed exact original
    /// review and its exact replacement bytes; this is not a grant or setup.
    /// Until complete, any ambiguous result preserves an armed journal for
    /// inspection. It never automatically repeats a native file effect.</summary>
    public Task<HomeGamesHudAttachmentCheckpoint> PublishReviewedGamesHudAsync(FileHomeCoreStateStore store,
        HomeLocalProfileIdentity profiles, HomeResourceExecutionCapability capability, AuthenticatedResourceActor actor,
        IOriginalCanonicalWriteContext context, HomeGamesHudAttachmentIntent intent, IReadOnlyList<string> exactTexts,
        CancellationToken token) => new HomeGamesHudAttachmentJournal(store, profiles, this, permissions, TimeProvider.System)
            .PublishOriginalOnceAsync(actor, capability, context, intent, exactTexts, token);

    public async Task<HomeCompletedGamesHudReview> ReadCompletedGamesHudForPlayAsync(FileHomeCoreStateStore store,
        HomeLocalProfileIdentity profiles, AuthenticatedResourceActor actor, Guid operationId, CancellationToken token)
    {
        var checkpoint = await new HomeGamesHudAttachmentJournal(store, profiles, this, permissions, TimeProvider.System)
            .ReadAsync(operationId, actor, token, requireExactCompletionAudit: true).ConfigureAwait(false);
        if (checkpoint is not { Cursor.Terminal: true, ArmedEffect: null } || checkpoint.Receipts.Length != 4
            || checkpoint.Intent.RootActionScript is null || checkpoint.Intent.RootActionScriptSha256 is null)
            throw new UnauthorizedAccessException("This HUD setup did not complete. Open its original review before Play.");
        return new(checkpoint);
    }

    public Task<HomeGamesHudAttachmentCheckpoint?> ReadReviewedGamesHudAsync(FileHomeCoreStateStore store,
        HomeLocalProfileIdentity profiles, AuthenticatedResourceActor actor, Guid operationId, CancellationToken token)
        => new HomeGamesHudAttachmentJournal(store, profiles, this, permissions, TimeProvider.System)
            .ReadAsync(operationId, actor, token);
}
