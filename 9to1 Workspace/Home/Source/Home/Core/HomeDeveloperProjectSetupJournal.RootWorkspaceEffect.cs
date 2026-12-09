using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    // A crash after this commit must not replay workspace creation. There is
    // intentionally no workspace ACK entry until an exact native issuer retains
    // the actual original outcome and proves a current independent readback.
    internal Task<DeveloperProjectSetupCheckpoint> AdmitOriginalRootWorkspaceStageAsync(
        HomeDeveloperRootWorkspaceReviewSource.Context context,
        HomeDeveloperRootWorkspaceReviewSource issuer, HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attested, CancellationToken token) => Run(async original =>
    {
        var preparation = context.Attempt.Preparation;
        DemandIssuedRootOnlyPreparation(preparation);
        var intent = preparation.Intent;
        var step = intent.Steps[3];
        if (!issuer.IsIssuedOriginalWrite(context, intent.OriginalActor,
                HomeDeveloperRootWorkspaceReviewSource.Action, context.OriginalScope) ||
            !ReferenceEquals(broker.CaptureClaimedAttestation(attested.Capability), attested) ||
            attested.Actor != intent.OriginalActor || attested.Capability.TargetAppId != "dev" ||
            attested.Capability.ActionId != HomeDeveloperRootWorkspaceReviewSource.Action ||
            attested.Capability.Scopes.Count != 1 || attested.Capability.Scopes[0] != context.OriginalScope ||
            intent.Mode != DeveloperProjectSetupMode.RegisterExistingRootOnly ||
            step.Kind != DeveloperProjectSetupStepKind.SaveRootOnlyDevWorkspace ||
            context.OriginalScope.Id != step.StepId.ToString("N") ||
            !ReferenceEquals(context.Staged.SameIntent, intent) ||
            context.Staged.NativeRootIdentity != intent.OriginalRootIdentity)
            throw new UnauthorizedAccessException("The exact separate workspace-stage Home claim and staged Files outcome are required.");

        await RequireActorAsync(original, intent.OriginalActor, token).ConfigureAwait(false);
        var read = await Await(original, () => store.ReadAsync(token)).ConfigureAwait(false);
        if (!read.IsSuccess) throw new StorageFailure(read.Failure!);
        var id = RecordId(intent.OriginalActor, intent.SetupId);
        var exact = read.State!.Records.SingleOrDefault(item => item.RecordId == id)
            ?? throw new UnauthorizedAccessException("The same original root-only attempt is missing.");
        var before = Decode(exact);
        if (before.Revision != 5 || before.Intent.Digest() != intent.Digest() ||
            before.Observations.Take(3).Any(row => row.State != DeveloperProjectSetupStepState.Acknowledged) ||
            before.Observations[2].OriginalReceiptReference != context.Staged.StagedBindOutcome.OriginalReceiptReference ||
            before.Observations[2].OriginalOutcomeDigest != context.Staged.StagedBindOutcome.OriginalOutcomeDigest ||
            before.Observations[3].State != DeveloperProjectSetupStepState.NotStarted)
            throw new UnauthorizedAccessException("The exact workspace-stage journal preimage diverged; do not retry.");

        var next = before with
        {
            Revision = 6,
            Observations = before.Observations.SetItem(3, new(step.StepId,
                DeveloperProjectSetupStepState.Admitted, null, null, null))
        };
        var payload = JsonSerializer.SerializeToElement(next);
        if (!DeveloperProjectSetupJournalPayloadSchema.ValidateRootOnlyIfPresent(payload))
            throw new InvalidDataException("The workspace stage admission does not use the supported root-only shape.");
        var written = await Await(original, () => store.WriteGuardedAsync(exact with
        {
            Revision = next.Revision,
            Payload = payload
        }, before.Revision, intent.OriginalActor,
            new RootFolderAdvanceGuard(this, preparation, broker, attested, exact), token)).ConfigureAwait(false);
        if (!written.IsSuccess) throw new StorageFailure(written.Failure!);
        var after = Decode(written.State!.Records.Single(item => item.RecordId == id));
        if (JsonSerializer.Serialize(after) != payload.GetRawText())
            throw new InvalidDataException("The original stored workspace stage admission differed from the exact proposed checkpoint.");
        return after;
    });
}
