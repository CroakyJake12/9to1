using System.Text.Json;
using Haven.Application;

namespace HavenOS.Home.Core;

public sealed partial class HomeDeveloperProjectSetupJournal
{
    // A crash after this commit must not replay workspace creation. There is
    // no workspace ACK until the actual configured native issuer verifies its own Task and immutable result.
    internal Task<DeveloperProjectSetupCheckpoint> AdvanceOriginalRootWorkspaceStageAsync(
        HomeDeveloperRootWorkspaceReviewSource.Context context,
        HomeDeveloperRootWorkspaceReviewSource issuer, HomeResourceOperationBroker broker,
        HomeClaimedResourceAttestation attested, CancellationToken token,
        HomeDeveloperRootWorkspaceReviewSource.VerifiedWorkspace? retainedWorkspace = null) => Run(async original =>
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
        if (retainedWorkspace is not null && !issuer.IsRetainedVerifiedWorkspace(context, retainedWorkspace))
            throw new UnauthorizedAccessException("The exact original Home workspace verification receipt is not retained.");
        var exactVerifiedWorkspace = retainedWorkspace?.Observation;
        var isAcknowledgement = exactVerifiedWorkspace is not null;
        if (exactVerifiedWorkspace is not null &&
            (exactVerifiedWorkspace.OriginalReceiptReference != "dev-original-root-workspace:" + step.StepId.ToString("N") ||
             exactVerifiedWorkspace.OriginalOutcomeDigest is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)))
            throw new UnauthorizedAccessException("The approved actual workspace writer did not produce an exact retained receipt.");
        if (before.Revision != (isAcknowledgement ? 6 : 5) || before.Intent.Digest() != intent.Digest() ||
            before.Observations.Take(3).Any(row => row.State != DeveloperProjectSetupStepState.Acknowledged) ||
            before.Observations[2].OriginalReceiptReference != context.Staged.StagedBindOutcome.OriginalReceiptReference ||
            before.Observations[2].OriginalOutcomeDigest != context.Staged.StagedBindOutcome.OriginalOutcomeDigest ||
            before.Observations[3].State != (isAcknowledgement
                ? DeveloperProjectSetupStepState.Admitted : DeveloperProjectSetupStepState.NotStarted))
            throw new UnauthorizedAccessException("The exact workspace-stage journal preimage diverged; do not retry.");

        var next = before with
        {
            Revision = before.Revision + 1,
            Observations = before.Observations.SetItem(3, new(step.StepId,
                isAcknowledgement ? DeveloperProjectSetupStepState.Acknowledged : DeveloperProjectSetupStepState.Admitted,
                exactVerifiedWorkspace?.OriginalReceiptReference, exactVerifiedWorkspace?.OriginalOutcomeDigest, null))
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
