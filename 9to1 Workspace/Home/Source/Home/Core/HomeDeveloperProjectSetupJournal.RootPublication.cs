using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal : IDeveloperRootPublicationReader
{
    internal const string RootPublicationRecordType = "home.dev-root-publication";
    internal const string RootPublicationAction = "dev.project.existing-root.activate";
    private const string RootPublicationScopeKind = "dev.project.existing-root.publication";

    internal static ResourceScope OriginalRootPublicationScope(DeveloperRootPublication publication) => new(
        RootPublicationScopeKind, publication.SetupId.ToString("N"),
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(publication))).ToLowerInvariant(),
        ResourceAccess.Write);

    // The final visibility switch is one atomic Home state mutation. Neither stage alone
    // can be published or replayed. The caller is the final Home approval owner and must
    // supply the configured original staged Files/Dev witnesses, never UI/native text.
    internal Task<DeveloperRootPublication> PublishStagedRootAsync(
        HomeDeveloperRootOnlyStageCoordinator stageOwner, HomeDeveloperRootOnlyStageCoordinator.Staged issuedStage,
        HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt, DeveloperRootPublication publication,
        HomeResourceOperationBroker broker, HomeClaimedResourceAttestation attested,
        Func<CancellationToken, Task> demandExactStages, Func<bool> exactNativeStageHoldsCurrent, CancellationToken token) => Run(async original =>
    {
        var preparation = attempt.Preparation;
        DemandIssuedRootOnlyPreparation(preparation);
        var actor = preparation.Intent.OriginalActor;
        var scope = OriginalRootPublicationScope(publication);
        if (!stageOwner.IsIssuedStagedResult(issuedStage, attempt) ||
            !MatchesPublication(issuedStage.Checkpoint, publication, actor) ||
            !ReferenceEquals(broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            attested.Actor != actor || attested.Capability.TargetAppId != "dev" ||
            attested.Capability.ActionId != RootPublicationAction ||
            attested.Capability.Scopes.Count != 1 || attested.Capability.Scopes[0] != scope)
            throw new UnauthorizedAccessException("The same staged registration and final Home review are required.");
        await RequireActorAsync(original, actor, token).ConfigureAwait(false);
        await Await(original, () => demandExactStages(token)).ConfigureAwait(false);
        var observed = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!observed.IsSuccess) throw new StorageFailure(observed.Failure!);
        var exactSetup = observed.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(actor, publication.SetupId));
        if (exactSetup is null || !MatchesPublication(Decode(exactSetup), publication, actor))
            throw new UnauthorizedAccessException("The exact staged Home record is no longer current.");
        await Await(original, () => demandExactStages(token)).ConfigureAwait(false);

        var id = PublicationRecordId(publication.ProfileId, publication.WorkspaceId);
        var record = new HomeCoreStateRecord(id, RootPublicationRecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, 1, JsonSerializer.SerializeToElement(publication));
        var written = await Await(original, () => store.WriteGuardedAsync(record, 0, actor,
            new OriginalRootPublicationGuard(this, preparation, broker, attested, exactSetup, publication, exactNativeStageHoldsCurrent), token)).ConfigureAwait(false);
        if (!written.IsSuccess) throw new StorageFailure(written.Failure!);
        var durable = DecodeRootPublication(written.State!.Records.Single(value => value.RecordId == id));
        if (durable != publication) throw new InvalidDataException("The Home publication outcome differs; preserve it without retry.");
        return durable;
    });

    public Task<DeveloperRootPublication?> ReadWorkspacePublicationAsync(Guid workspaceId, CancellationToken token) =>
        ReadRootPublicationAsync(known => known.WorkspaceId == workspaceId, token);

    public Task<DeveloperRootPublication?> ReadProjectPublicationAsync(Guid projectId, CancellationToken token) =>
        ReadRootPublicationAsync(known => known.ProjectId == projectId, token);

    private Task<DeveloperRootPublication?> ReadRootPublicationAsync(Func<DeveloperRootPublication, bool> select,
        CancellationToken token) => Run<DeveloperRootPublication?>(async original =>
    {
        var actor = await Await(original, () => _profileAuthority.GetCurrentAsync(token).AsTask()).ConfigureAwait(false);
        if (actor is null || !Guid.TryParse(actor.ProfileId, out var profile)) return null;
        var observed = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!observed.IsSuccess) throw new StorageFailure(observed.Failure!);
        DeveloperRootPublication? matched = null;
        foreach (var record in observed.State!.Records.Where(record => record.RecordType == RootPublicationRecordType &&
            record.RecordId.StartsWith(PublicationRecordPrefix(profile), StringComparison.Ordinal)))
        {
            var publication = DecodeRootPublication(record);
            if (!select(publication)) continue;
            if (matched is not null) throw new InvalidDataException("Conflicting Home root publications were retained.");
            var staged = observed.State.Records.SingleOrDefault(value => value.RecordId == RecordId(actor, publication.SetupId));
            var checkpoint = staged is null ? null : Decode(staged);
            var originalActor = checkpoint?.Intent.OriginalActor;
            // Authentication session revisions are intentionally process-local;
            // cold recovery must still retain the exact durable local profile.
            if (checkpoint is null || originalActor is null || originalActor.ProfileId != actor.ProfileId ||
                originalActor.ActorId != actor.ActorId || originalActor.AccountId is not null || originalActor.OrganisationId is not null ||
                !MatchesPublication(checkpoint, publication, originalActor))
                throw new InvalidDataException("The published registration no longer has its exact original stages.");
            matched = publication;
        }
        await RequireActorAsync(original, actor, token).ConfigureAwait(false);
        return matched;
    });

    private static bool MatchesPublication(DeveloperProjectSetupCheckpoint checkpoint, DeveloperRootPublication marker,
        AuthenticatedResourceActor actor)
    {
        var intent = checkpoint.Intent;
        return marker.IsWellFormed() && intent.Validate() is null && intent.OriginalActor == actor &&
            Guid.TryParse(actor.ProfileId, out var profile) && marker.ProfileId == profile &&
            intent.Mode == DeveloperProjectSetupMode.RegisterExistingRootOnly && checkpoint.Revision == 7 &&
            marker.SetupId == intent.SetupId && marker.WorkspaceId == intent.WorkspaceId && marker.ProjectId == intent.ProjectId &&
            marker.RootId == intent.RootId && marker.FilesStoreId == intent.OriginalFilesStoreId &&
            marker.FilesFolderId == intent.ProjectFolderId && marker.CanonicalRoot == intent.OriginalExistingProjectRoot &&
            marker.NativeRootSha256 == intent.OriginalRootIdentity?.Sha256 && marker.IntentSha256 == intent.Digest() &&
            checkpoint.Observations.Length == 4 && checkpoint.Observations.All(value => value.State == DeveloperProjectSetupStepState.Acknowledged) &&
            checkpoint.Observations[2].OriginalOutcomeDigest == marker.BindingStageSha256 &&
            checkpoint.Observations[3].OriginalOutcomeDigest == marker.WorkspaceStageSha256;
    }

    private static string PublicationRecordPrefix(Guid profileId) => "dev-root-publication:" + profileId.ToString("N") + ":";
    private static string PublicationRecordId(Guid profileId, Guid workspaceId) => PublicationRecordPrefix(profileId) + workspaceId.ToString("N");

    private static DeveloperRootPublication DecodeRootPublication(HomeCoreStateRecord record)
    {
        var value = record.Payload.Deserialize<DeveloperRootPublication>();
        if (value is null || !value.IsWellFormed() || record.RecordType != RootPublicationRecordType ||
            record.SchemaVersion != 1 || record.Revision != 1 || record.Scope != HomeDataScope.DeviceLocal ||
            record.Authority != HomeRecordAuthority.LocalCanonical || record.RecordId != PublicationRecordId(value.ProfileId, value.WorkspaceId))
            throw new InvalidDataException("The original Home root publication record is invalid.");
        return value;
    }

    internal sealed class OriginalRootPublicationGuard(HomeDeveloperProjectSetupJournal owner, RootOnlyReviewPreparation preparation,
        HomeResourceOperationBroker broker, HomeClaimedResourceAttestation attested, HomeCoreStateRecord exactSetup,
        DeveloperRootPublication marker, Func<bool> exactNativeStageHoldsCurrent) : IHomeStateCommitActorGuard
    {
        public ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor actor,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            owner.DemandIssuedRootOnlyPreparation(preparation);
            var before = state.Records.SingleOrDefault(value => value.RecordId == exactSetup.RecordId);
            return ValueTask.FromResult(exactNativeStageHoldsCurrent() && before is not null && before.Revision == exactSetup.Revision &&
                before.Payload.GetRawText() == exactSetup.Payload.GetRawText() && MatchesPublication(Decode(before), marker, actor) &&
                !state.Records.Where(value => value.RecordType == RootPublicationRecordType &&
                    value.RecordId.StartsWith(PublicationRecordPrefix(marker.ProfileId), StringComparison.Ordinal))
                    .Select(DecodeRootPublication).Any(value => value.ProjectId == marker.ProjectId || value.RootId == marker.RootId ||
                        value.FilesStoreId == marker.FilesStoreId && value.FilesFolderId == marker.FilesFolderId ||
                        value.CanonicalRoot == marker.CanonicalRoot) &&
                broker.IsClaimedAttestationCurrentInState(attested, actor, state));
        }
    }
}
