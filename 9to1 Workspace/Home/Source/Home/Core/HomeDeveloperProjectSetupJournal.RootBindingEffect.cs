using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    // The real directory read in slot 1 carries only the already-observed native
    // information. The separately claimed bind in slot 2 crosses its own durable
    // Admitted boundary before Files. Neither transition reaches workspace slot 3.
    internal Task<DeveloperProjectSetupCheckpoint> AdvanceOriginalRootBindingAsync(
        HomeDeveloperRootBindingReviewSource.Context context, HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attested, DeveloperProjectOriginalStepOutcomeObservation? actualBinding,
        CancellationToken token) => Run(async original =>
    {
        var preparation = context.Attempt.Preparation;
        DemandIssuedRootOnlyPreparation(preparation);
        var intent = preparation.Intent;
        var native = context.Observation.NativeRootObservation;
        if (!ReferenceEquals(broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            attested.Actor != intent.OriginalActor || attested.Capability.TargetAppId != "dev" ||
            attested.Capability.ActionId != HomeDeveloperRootBindingReviewSource.Action ||
            attested.Capability.Scopes.Count != 1 || attested.Capability.Scopes[0] != context.OriginalScope ||
            intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            intent.Steps[1].Kind != DeveloperProjectSetupStepKind.ObserveRootOnlyExistingDirectory ||
            intent.Steps[2].Kind != DeveloperProjectSetupStepKind.BindRootOnlyProjectFolder ||
            context.OriginalScope.Id != intent.Steps[2].StepId.ToString("N") ||
            native.OriginalReceiptReference != preparation.Binding.Observation.RootReadReference ||
            native.OriginalOutcomeDigest != preparation.Binding.Observation.RootReadDigest ||
            context.Observation.CurrentRootIdentity != intent.OriginalRootIdentity)
            throw new UnauthorizedAccessException("The exact held native directory observation and separate Home bind claim are required.");
        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        var read = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!read.IsSuccess) throw new StorageFailure(read.Failure!);
        var id = RecordId(intent.OriginalActor, intent.SetupId);
        var exact = read.State!.Records.SingleOrDefault(item => item.RecordId == id)
            ?? throw new UnauthorizedAccessException("The original root-only setup is missing.");
        var before = Decode(exact);
        var first = context.Observation.FirstFolderOutcome;
        if (before.Intent.Digest() != intent.Digest() ||
            before.Observations[0].State != DeveloperProjectSetupStepState.Acknowledged ||
            before.Observations[0].OriginalReceiptReference != first.OriginalReceiptReference ||
            before.Observations[0].OriginalOutcomeDigest != first.OriginalOutcomeDigest ||
            before.Observations[3].State != DeveloperProjectSetupStepState.NotStarted ||
            (actualBinding is null
                ? before.Revision != 3 || before.Observations[1].State != DeveloperProjectSetupStepState.NotStarted ||
                    before.Observations[2].State != DeveloperProjectSetupStepState.NotStarted
                : before.Revision != 4 || before.Observations[1].State != DeveloperProjectSetupStepState.Acknowledged ||
                    before.Observations[1].OriginalReceiptReference != native.OriginalReceiptReference ||
                    before.Observations[1].OriginalOutcomeDigest != native.OriginalOutcomeDigest ||
                    before.Observations[2].State != DeveloperProjectSetupStepState.Admitted))
            throw new UnauthorizedAccessException("The exact root-only bind journal preimage diverged; inspect without retry.");
        var next = before with
        {
            Revision = before.Revision + 1,
            Observations = before.Observations.SetItem(1, new(intent.Steps[1].StepId, DeveloperProjectSetupStepState.Acknowledged,
                native.OriginalReceiptReference, native.OriginalOutcomeDigest, null))
                .SetItem(2, new(intent.Steps[2].StepId,
                    actualBinding is null ? DeveloperProjectSetupStepState.Admitted : DeveloperProjectSetupStepState.Acknowledged,
                    actualBinding?.OriginalReceiptReference, actualBinding?.OriginalOutcomeDigest, null))
        };
        var payload = JsonSerializer.SerializeToElement(next);
        if (!DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(payload))
            throw new InvalidDataException("The audited root-only bind state must use the exact supported journal format.");
        var write = await Await(original, () => store.WriteGuardedAsync(exact with { Revision = next.Revision, Payload = payload },
            before.Revision, intent.OriginalActor,
            new RootFolderAdvanceGuard(this, preparation, broker, attested, exact), token)).ConfigureAwait(false);
        if (!write.IsSuccess) throw new StorageFailure(write.Failure!);
        var after = Decode(write.State!.Records.Single(item => item.RecordId == id));
        if (JsonSerializer.Serialize(after) != payload.GetRawText())
            throw new InvalidDataException("The stored binding advancement differs from the exact proposed checkpoint.");
        return after;
    });
}
