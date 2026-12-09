using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    // An internal journal transition never issues a grant. Recheck the private claim
    // against the SAME durable Home state during compare-and-write, not just a pre-read.
    internal Task<DeveloperProjectSetupCheckpoint> AdvanceOriginalRootFolderAsync(
        RootOnlyReviewPreparation preparation, HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attested, DeveloperProjectOriginalStepOutcomeObservation? verified,
        CancellationToken token) => Run(async original =>
    {
        var intent = preparation.Intent;
        var step = intent.Steps[0];
        var id = RecordId(intent.OriginalActor, intent.SetupId);
        var scope = new ResourceScope(HomeDeveloperRootFolderReviewSource.Kind, step.StepId.ToString("N"), intent.Digest(), ResourceAccess.Write);
        DemandIssuedRootOnlyPreparation(preparation);
        if (intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly || step.Kind != DeveloperProjectSetupStepKind.RecordRootOnlyProjectFolder ||
            !ReferenceEquals(broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            attested.Actor != intent.OriginalActor || attested.Capability.TargetAppId != "dev" ||
            attested.Capability.ActionId != HomeDeveloperRootFolderReviewSource.Action ||
            attested.Capability.Scopes.Count != 1 || attested.Capability.Scopes[0] != scope)
            throw new UnauthorizedAccessException("This exact original folder step has no matching individual Home claim.");
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        var read = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!read.IsSuccess) throw new StorageFailure(read.Failure!);
        var beforeRecord = read.State!.Records.SingleOrDefault(record => record.RecordId == id)
            ?? throw new UnauthorizedAccessException("The exact root-only setup attempt is missing.");
        var before = Decode(beforeRecord);
        if (before.Intent.Digest() != intent.Digest() || before.Revision != (verified is null ? 1 : 2) ||
            before.Observations[0].State != (verified is null ? DeveloperProjectSetupStepState.NotStarted : DeveloperProjectSetupStepState.Admitted) ||
            before.Observations.Skip(1).Any(row => row.State != DeveloperProjectSetupStepState.NotStarted))
            throw new UnauthorizedAccessException("The original first-step state changed or was already attempted.");
        var next = before with { Revision = before.Revision + 1, Observations = before.Observations.SetItem(0,
            new(step.StepId, verified is null ? DeveloperProjectSetupStepState.Admitted : DeveloperProjectSetupStepState.Acknowledged,
                verified?.OriginalReceiptReference, verified?.OriginalOutcomeDigest, null)) };
        var payload = JsonSerializer.SerializeToElement(next);
        if (!DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(payload))
            throw new InvalidDataException("An exact root-only journal acknowledgement is required.");
        var write = await Await(original, () => store.WriteGuardedAsync(beforeRecord with
        {
            Revision = next.Revision,
            Payload = payload
        }, before.Revision, intent.OriginalActor,
            new RootFolderAdvanceGuard(this, preparation, broker, attested, beforeRecord), token)).ConfigureAwait(false);
        if (!write.IsSuccess) throw new StorageFailure(write.Failure!);
        var acknowledged = Decode(write.State!.Records.Single(record => record.RecordId == id));
        if (JsonSerializer.Serialize(acknowledged) != payload.GetRawText())
            throw new InvalidDataException("The acknowledged state differs from the exact root-folder step transition.");
        return acknowledged;
    });

    private sealed class RootFolderAdvanceGuard(HomeDeveloperProjectSetupJournal owner, RootOnlyReviewPreparation preparation,
        HomeResourceOperationBroker broker, HomeClaimedResourceAttestation attested, HomeCoreStateRecord exactBefore) : IHomeStateCommitActorGuard
    {
        public ValueTask<bool> CheckAsync(HomeCoreStoredState state, AuthenticatedResourceActor actor,
            HomeStateCommitPhase phase, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            owner.DemandIssuedRootOnlyPreparation(preparation);
            var before = state.Records.SingleOrDefault(value => value.RecordId == exactBefore.RecordId);
            return ValueTask.FromResult(actor == preparation.Intent.OriginalActor && before is not null &&
                before.RecordType == exactBefore.RecordType && before.Revision == exactBefore.Revision &&
                before.Payload.GetRawText() == exactBefore.Payload.GetRawText() &&
                broker.IsClaimedAttestationCurrentInState(attested, actor, state));
        }
    }
}
