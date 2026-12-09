using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Application.Games;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Exact reviewed metadata. Signed package and compiled capability identities
/// are bound to the claim; they do not attest that their physical owner verified them.</summary>
public sealed record HomeGamesHudAttachmentIntent(Guid OperationId, Guid FilesStoreId, Guid ProjectId,
    string RegisteredProjectRevision, string PhysicalRootBindingSha256, string HudAsset, string HudSha256,
    string CompiledRegistration, string ManagedAssemblySha256, string ManagedBuildReceiptSha256,
    string PackageSha256, string PackageSignerPublicKeySha256, string PackageSignatureSha256,
    DateTimeOffset ExpiresAtUtc, ImmutableArray<GamesHudRecoveryFileEffect> Effects,
    string? RootActionScript = null, string? RootActionScriptSha256 = null)
{
    public const string HomeAction = "games.hud.attach";
    public const string CompletedOutcomeCode = "GAMES_HUD_SETUP_COMPLETED";
    public const string RequiredResourceKind = "games.hud-attachment";
    public JsonElement DescribeHomeArguments() => JsonSerializer.SerializeToElement(this);
    public ResourceScope DescribeHomeScope() =>
        new(RequiredResourceKind, OperationId.ToString("D"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DescribeHomeArguments().GetRawText()))),
            ResourceAccess.Write);
}

public sealed record HomeGamesHudAttachmentCheckpoint(HomeGamesHudAttachmentIntent Intent,
    AuthenticatedResourceActor OriginalActor, string OriginalRequestId, string IntentSha256,
    long Revision, GamesHudRecoveryJournalCursor Cursor,
    int? ArmedEffect = null, ImmutableArray<HomeGamesHudEffectReceipt> Receipts = default);

/// <summary>
/// Home-owned durable bind/read only. There is no Files publication, CUI
/// entry point, progress insertion, automatic replay, or revival of a prior claim.
/// </summary>
internal sealed class HomeGamesHudAttachmentJournal(FileHomeCoreStateStore store, HomeLocalProfileIdentity profiles,
    HomeResourceOperationBroker broker, HomePermissionTrustService permissions, TimeProvider clock)
{
    internal const string Action = HomeGamesHudAttachmentIntent.HomeAction;
    internal const string RecordType = "home.games-hud-attachment";
    private readonly object _gate = new();
    private readonly HashSet<Guid> _reserved = [];
    private static readonly JsonSerializerOptions StrictJson = new()
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    internal static JsonElement Arguments(HomeGamesHudAttachmentIntent intent) => intent.DescribeHomeArguments();

    internal static ResourceScope Scope(HomeGamesHudAttachmentIntent intent) => intent.DescribeHomeScope();

    internal async Task<HomeGamesHudAttachmentCheckpoint> BindOriginalOnceAsync(
        AuthenticatedResourceActor actor, HomeResourceExecutionCapability capability,
        IOriginalCanonicalWriteContext originalFilesObservation, HomeGamesHudAttachmentIntent intent, CancellationToken token)
    {
        DemandSameHost();
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(originalFilesObservation);
        ValidateIntent(intent);
        var now = clock.GetUtcNow();
        if (intent.ExpiresAtUtc <= now || intent.ExpiresAtUtc - now > TimeSpan.FromMinutes(15))
            throw new UnauthorizedAccessException("The exact HUD attachment review expired or has no bounded lifetime.");
        await DemandActorAsync(actor, token).ConfigureAwait(false);
        var original = broker.CaptureClaimedAttestation(capability);
        var scope = Scope(intent);
        if (original is null || original.Actor != actor
            || !ReferenceEquals(original.OriginalWriteContext, originalFilesObservation)
            || originalFilesObservation.OriginalScope != scope
            || original.Submission.Scope.TargetAppId != "games" || original.Submission.Scope.ActionName != Action
            || original.Submission.Impact.ArgumentsDigest != scope.Revision
            || original.Submission.Impact.ResourceBinding is not { SchemaVersion: 1 } binding
            || binding.OriginalActor != actor || !binding.Scopes.SequenceEqual([scope]))
            throw new UnauthorizedAccessException("The original individual Home approval must name this exact HUD attachment.");

        if (!await broker.RevalidateClaimedOriginalWriteObservationAsync(original, originalFilesObservation, token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The original Files HUD review observation changed before binding.");

        // Reserve before starting the actual write. A lost acknowledgement cannot
        // issue another operation ID, resend the write, or revive this exact claim.
        lock (_gate)
        {
            if (_reserved.Count >= 128 || !_reserved.Add(intent.OperationId))
                throw new InvalidOperationException("Inspect the original HUD journal; do not repeat its binding.");
        }

        var recordId = RecordId(actor.ProfileId, intent.OperationId);
        var checkpoint = new HomeGamesHudAttachmentCheckpoint(intent, actor, capability.RequestId,
            scope.Revision, 1, new(0, false), null, []);
        var record = new HomeCoreStateRecord(recordId, RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, 1, JsonSerializer.SerializeToElement(checkpoint));
        var result = await store.WriteGuardedAsync(record, 0, actor,
            new OriginalGuard(this, actor, original, recordId, intent.ExpiresAtUtc), token).ConfigureAwait(false);
        if (!result.IsSuccess) throw new IOException("The reviewed HUD journal was not acknowledged. Inspect the existing operation; do not retry publication.");
        var acknowledged = Decode(result.State!.Records.Single(row => row.RecordId == recordId));
        if (!JsonSerializer.SerializeToUtf8Bytes(checkpoint).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(acknowledged)))
            throw new InvalidDataException("The acknowledged HUD journal differs from the original review.");
        await DemandActorAsync(actor, token).ConfigureAwait(false);
        return acknowledged;
    }

    internal async Task<HomeGamesHudAttachmentCheckpoint> PublishOriginalOnceAsync(
        AuthenticatedResourceActor actor, HomeResourceExecutionCapability capability,
        IOriginalCanonicalWriteContext context, HomeGamesHudAttachmentIntent intent, IReadOnlyList<string> exactTexts,
        CancellationToken token)
    {
        DemandSameHost();
        ValidateIntent(intent);
        if (context is not IHomeOriginalGamesHudReview review || exactTexts is null || exactTexts.Count != 4)
            throw new UnauthorizedAccessException("The configured Files HUD publication owner is unavailable.");
        var payload = exactTexts.ToArray();
        for (var index = 0; index < payload.Length; index++)
        {
            var text = payload[index];
            if (text is null || text.Length is 0 or > GodotSceneDocument.MaximumSourceBytes || text.Contains('\0')
                || Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(text)))
                    != intent.Effects[index].AfterSha256)
                throw new InvalidDataException("The supplied HUD replacement bytes differ from the individual review.");
        }
        var preflight = broker.CaptureClaimedAttestation(capability);
        if (preflight is null || preflight.Actor != actor || !ReferenceEquals(preflight.OriginalWriteContext, review)
            || !await broker.RevalidateClaimedOriginalWriteObservationAsync(preflight, review, token).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The exact original Home review is not current.");
        var native = review.NativeEffectOwner
            ?? throw new UnauthorizedAccessException("The held native HUD effect owner is unavailable.");
        await native.ValidateOriginalHudRuntimeAsync(intent, payload, token).ConfigureAwait(false);
        // A missing signed installed dependency is a clean refusal before any
        // journal, file, staging or activation effect.
        var actual = await BindOriginalOnceAsync(actor, capability, context, intent, token).ConfigureAwait(false);
        var attested = broker.CaptureClaimedAttestation(capability)
            ?? throw new UnauthorizedAccessException("The original Home claim changed after HUD journal binding.");
        for (var index = 0; index < payload.Length; index++)
        {
            var originalCursor = new GamesHudRecoveryJournalCursor(index, false);
            if (await review.InspectOriginalProgressAsync(originalCursor, token).ConfigureAwait(false)
                != GamesHudRecoveryProgress.MatchesRecordedPrefix)
                throw new IOException("The exact HUD file preimage diverged. Preserve the operation for inspection.");
            // Persist intent before a native side effect. If anything fails
            // after this point, never guess whether the effect happened.
            var armed = actual with { ArmedEffect = index, Revision = actual.Revision + 1 };
            await AdvanceOriginalAsync(attested, actual, armed, token).ConfigureAwait(false);
            var armedGuard = new ProgressGuard(this, actor, attested, RecordId(actor.ProfileId, intent.OperationId),
                intent.ExpiresAtUtc, JsonSerializer.SerializeToUtf8Bytes(armed));
            var permit = new HomeGamesHudEffectPermit(broker, store, profiles, attested, clock, native, intent, index, armedGuard);
            var receipt = await native.PublishOriginalHudEffectAsync(permit, payload[index], token).ConfigureAwait(false);
            if (!HomeGamesHudEffectPermit.ValidReceipt(receipt, index, intent.Effects[index]))
                throw new IOException("The native effect could not be confirmed. Preserve the armed HUD operation.");
            var nextCursor = new GamesHudRecoveryJournalCursor(index + 1, index + 1 == payload.Length);
            var observed = await review.InspectOriginalProgressAsync(nextCursor, token).ConfigureAwait(false);
            if (observed != (nextCursor.Terminal ? GamesHudRecoveryProgress.MatchesTerminalRecord
                : GamesHudRecoveryProgress.MatchesRecordedPrefix))
                throw new IOException("The retained HUD file receipt diverged. Preserve the armed operation for inspection.");
            var next = armed with
            {
                ArmedEffect = null, Revision = armed.Revision + 1, Cursor = nextCursor,
                Receipts = armed.Receipts.Add(receipt)
            };
            await AdvanceOriginalAsync(attested, armed, next, token).ConfigureAwait(false);
            actual = next;
        }
        return actual;
    }

    private async Task AdvanceOriginalAsync(HomeClaimedResourceAttestation original, HomeGamesHudAttachmentCheckpoint before,
        HomeGamesHudAttachmentCheckpoint after, CancellationToken token)
    {
        var actor = original.Actor;
        var id = RecordId(actor.ProfileId, before.Intent.OperationId);
        var expected = JsonSerializer.SerializeToUtf8Bytes(before);
        var record = new HomeCoreStateRecord(id, RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, after.Revision, JsonSerializer.SerializeToElement(after));
        var outcome = await store.WriteGuardedAsync(record, before.Revision, actor,
            new ProgressGuard(this, actor, original, id, before.Intent.ExpiresAtUtc, expected), token).ConfigureAwait(false);
        if (!outcome.IsSuccess || !JsonSerializer.SerializeToUtf8Bytes(after).AsSpan().SequenceEqual(
            JsonSerializer.SerializeToUtf8Bytes(Decode(outcome.State!.Records.Single(row => row.RecordId == id)))))
            throw new IOException("The HUD journal acknowledgment is uncertain. Inspect the same operation; do not replay.");
    }

    private sealed class ProgressGuard(HomeGamesHudAttachmentJournal owner, AuthenticatedResourceActor actor,
        HomeClaimedResourceAttestation original, string id, DateTimeOffset expires, byte[] expected) : IHomeStateCommitActorGuard
    {
        public async ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor actual,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            if (actual != actor || owner.CurrentTime() >= expires) return false;
            var prior = state.Records.SingleOrDefault(row => row.RecordId == id);
            if (prior is null || !JsonSerializer.SerializeToUtf8Bytes(Decode(prior)).AsSpan().SequenceEqual(expected))
                return false;
            return await owner.CheckActorInStateAsync(state, actor, phase, token).ConfigureAwait(false)
                && owner.CurrentTime() < expires && owner.CheckOriginalInState(original, actor, state);
        }
    }

    /// <summary>Same local profile can inspect after restart; returns metadata only.
    /// The original authentication session is evidence, not a recovery authorization.</summary>
    internal async Task<HomeGamesHudAttachmentCheckpoint?> ReadAsync(Guid operationId,
        AuthenticatedResourceActor actor, CancellationToken token, bool requireExactCompletionAudit = false)
    {
        DemandSameHost();
        ArgumentNullException.ThrowIfNull(actor);
        if (operationId == Guid.Empty) throw new ArgumentException("The original HUD operation ID is required.");
        await DemandActorAsync(actor, token).ConfigureAwait(false);
        var result = await store.ReadAsync(token).ConfigureAwait(false);
        if (!result.IsSuccess) throw new IOException("The Home journal cannot be read. Keep the original operation for recovery.");
        var record = result.State!.Records.SingleOrDefault(row => row.RecordId == RecordId(actor.ProfileId, operationId));
        if (record is null) return null;
        var saved = Decode(record);
        if (saved.Intent.OperationId != operationId || saved.OriginalActor.ProfileId != actor.ProfileId
            || saved.OriginalActor.ActorId != actor.ActorId)
            throw new UnauthorizedAccessException("The retained HUD journal belongs to another project operation or profile.");
        if (requireExactCompletionAudit && !HomePermissionTrustService.HasExactCompletedGamesHudAudit(result.State!, saved))
            throw new UnauthorizedAccessException("This HUD setup did not finish its original review. Reopen that review before Play.");
        await DemandActorAsync(actor, token).ConfigureAwait(false);
        return saved;
    }

    private sealed class OriginalGuard(HomeGamesHudAttachmentJournal owner, AuthenticatedResourceActor actor,
        HomeClaimedResourceAttestation original, string id, DateTimeOffset expiry) : IHomeStateCommitActorGuard
    {
        public async ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor expected,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            if (actor != expected || owner.CurrentTime() >= expiry || state.Records.Any(row => row.RecordId == id))
                return false;
            // Use only the supplied genuine locked Home state. Never recursively
            // read Home or claim another capability while FileHome holds its mutex.
            return await owner.CheckActorInStateAsync(state, actor, phase, token).ConfigureAwait(false)
                && owner.CurrentTime() < expiry && owner.CheckOriginalInState(original, actor, state);
        }
    }

    private DateTimeOffset CurrentTime() => clock.GetUtcNow();
    private ValueTask<bool> CheckActorInStateAsync(HomeCoreStoredState state, AuthenticatedResourceActor actor,
        HomeStateCommitPhase phase, CancellationToken token) => profiles.CheckAsync(state, actor, phase, token);
    private bool CheckOriginalInState(HomeClaimedResourceAttestation original, AuthenticatedResourceActor actor,
        HomeCoreStoredState state) => broker.IsClaimedAttestationCurrentInState(original, actor, state);

    private void DemandSameHost()
    {
        if (!profiles.IsBoundToStore(store) || !permissions.IsBoundToStore(store) || !broker.IsBoundToPermissions(permissions))
            throw new UnauthorizedAccessException("The original Home journal and approval composition is unavailable.");
    }
    private async Task DemandActorAsync(AuthenticatedResourceActor actor, CancellationToken token)
    {
        if (await profiles.GetCurrentAsync(token).ConfigureAwait(false) != actor
            || !Guid.TryParseExact(actor.ProfileId, "D", out var profile) || profile == Guid.Empty)
            throw new UnauthorizedAccessException("The current local profile cannot inspect the original HUD operation.");
    }

    private static void ValidateIntent(HomeGamesHudAttachmentIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.OperationId == Guid.Empty || intent.FilesStoreId == Guid.Empty || intent.ProjectId == Guid.Empty
            || intent.RegisteredProjectRevision is not { Length: > 0 and <= 128 } || intent.RegisteredProjectRevision.Any(char.IsControl)
            || intent.CompiledRegistration is not { Length: > 0 and <= 64 }
            || !intent.CompiledRegistration.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            || intent.ExpiresAtUtc == default || !AssetPath(intent.HudAsset)
            || (intent.RootActionScript is null) != (intent.RootActionScriptSha256 is null)
            || intent.RootActionScript is { } script && (script.Length > 200 || !script.EndsWith(".cs", StringComparison.Ordinal)
                || GodotDiagnostics.SafeProjectRelativePath(script) != script || !IsSha(intent.RootActionScriptSha256))
            || !new[] { intent.PhysicalRootBindingSha256, intent.HudSha256, intent.ManagedAssemblySha256,
                intent.ManagedBuildReceiptSha256, intent.PackageSha256, intent.PackageSignerPublicKeySha256,
                intent.PackageSignatureSha256 }.All(IsSha) || intent.Effects.IsDefault || intent.Effects.Length != 4)
            throw new InvalidDataException("The HUD attachment must identify the original registered project, exact CUI, compiled capability and signed package.");
        var before = intent.Effects.Select(effect => effect is null ? null!
            : new GamesHudRecoveryObservedFile(effect.Path, effect.BeforeSha256 is null
                ? GamesHudRecoveryObservedKind.Absent : GamesHudRecoveryObservedKind.Regular, effect.BeforeSha256)).ToArray();
        if (GamesHudAttachmentRecoveryShape.Inspect(intent.Effects, new(0, false), before)
                != GamesHudRecoveryProgress.MatchesRecordedPrefix)
            throw new InvalidDataException("The attachment review needs the exact original four-file footprint, scene last.");
    }

    private static HomeGamesHudAttachmentCheckpoint Decode(HomeCoreStateRecord record)
    {
        if (record.RecordType != RecordType || record.SchemaVersion != 1 || record.Scope != HomeDataScope.DeviceLocal
            || record.Authority != HomeRecordAuthority.LocalCanonical || record.Revision is < 1 or > 9)
            throw new InvalidDataException("Unknown or damaged HUD journal record. Preserve it for recovery.");
        var checkpoint = record.Payload.Deserialize<HomeGamesHudAttachmentCheckpoint>(StrictJson);
        if (checkpoint is null || checkpoint.OriginalActor is null || checkpoint.Cursor is null
            || checkpoint.Revision != record.Revision || checkpoint.OriginalRequestId is not { Length: 32 }
            || !Guid.TryParseExact(checkpoint.OriginalRequestId, "N", out _) || checkpoint.Intent is null)
            throw new InvalidDataException("The HUD journal does not have a valid original bind.");
        ValidateIntent(checkpoint.Intent);
        var count = checkpoint.Cursor.DurableRecordedEffects;
        if (checkpoint.Receipts.IsDefault) checkpoint = checkpoint with { Receipts = [] };
        if (count is < 0 or > 4 || checkpoint.Receipts.Length != count
            || checkpoint.Cursor.Terminal != (count == 4) || checkpoint.ArmedEffect is { } armed && (armed != count || count == 4)
            || checkpoint.Revision != 1 + count * 2 + (checkpoint.ArmedEffect.HasValue ? 1 : 0)
            || checkpoint.Receipts.Where((receipt, index) =>
                !HomeGamesHudEffectPermit.ValidReceipt(receipt, index, checkpoint.Intent.Effects[index])).Any())
            throw new InvalidDataException("The HUD effect journal has an invalid durable prefix. Preserve it for recovery.");
        if (checkpoint.IntentSha256 != Hash(Arguments(checkpoint.Intent))
            || record.RecordId != RecordId(checkpoint.OriginalActor.ProfileId, checkpoint.Intent.OperationId))
            throw new InvalidDataException("The HUD journal changed. Preserve it and consult the original review.");
        return checkpoint;
    }

    private static string RecordId(string profile, Guid operation) => RecordType + ":" + profile + ":" + operation.ToString("N");
    private static string Hash(JsonElement arguments) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(arguments.GetRawText())));
    private static bool IsSha(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
    private static bool AssetPath(string? path) => path?.Split('/') is ["Hud", var leaf] && leaf.Length is > 4 and <= 56
        && leaf.EndsWith(".cui", StringComparison.Ordinal) && leaf[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
