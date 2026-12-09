using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Home.Core;

/// <summary>Owns the real accepted metadata setup sequence for a single registered
/// root, without reading a source manifest. Stage-3 acknowledgement is still hidden
/// until a separately reviewed final activation commits Dev and Files consistently.</summary>
internal sealed class HomeDeveloperRootOnlyStageCoordinator
{
    private readonly HomeDeveloperRootOnlyPreparatoryOwner _preparation;
    private readonly HomeDeveloperRootOnlyFirstFolderDriver _folder;
    private readonly HomeDeveloperRootBindingReviewSource _binding;
    private readonly HomeDeveloperRootWorkspaceReviewSource _workspace;
    private readonly HomeResourceOperationBroker _broker;
    private readonly IDeveloperProjectOriginalWorkspaceMetadataStore _store;
    private readonly IOriginalRootWorkspaceStageOwner _writer;
    private readonly ConditionalWeakTable<HomeDeveloperRootOnlyPreparatoryOwner.Attempt, object> _started = new();
    private readonly ConditionalWeakTable<Staged, HomeDeveloperRootOnlyPreparatoryOwner.Attempt> _staged = new();

    internal HomeDeveloperRootOnlyStageCoordinator(HomeDeveloperRootOnlyPreparatoryOwner preparation,
        FileHomeCoreStateStore homeStore, HomeLocalProfileIdentity profile, HomeResourceOperationBroker broker,
        HomePermissionTrustService permissions, IDeveloperProjectOriginalWorkspaceMetadataStore store,
        IOriginalRootWorkspaceStageOwner writer)
    {
        if (!writer.IsConfiguredOriginalWorkspaceStore(store))
            throw new UnauthorizedAccessException("The same configured native Dev workspace store is required.");
        (_preparation, _broker, _store, _writer) = (preparation, broker, store, writer);
        _folder = new(preparation, homeStore, profile, broker, permissions);
        _binding = new(preparation, homeStore, profile, broker, permissions);
        _workspace = new(preparation, homeStore, profile, permissions, broker, () => store);
    }

    internal IOriginalCanonicalWriteResolver FolderReview => _folder.OriginalReviews;
    internal IOriginalCanonicalWriteResolver BindingReview => _binding;
    internal IOriginalCanonicalWriteResolver WorkspaceReview => _workspace;

    internal abstract record Result
    {
        internal sealed record Declined(Guid SetupId) : Result;
    }

    internal sealed record Staged(DeveloperProjectSetupCheckpoint Checkpoint) : Result;

    internal bool IsIssuedStagedResult(Staged staged, HomeDeveloperRootOnlyPreparatoryOwner.Attempt actual) =>
        _staged.TryGetValue(staged, out var issuer) && ReferenceEquals(issuer, actual);

    internal async Task<Result> StageOriginalAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt actual,
        Func<string, CancellationToken, Task> present, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(present);
        if (!ReferenceEquals(actual.Owner, _preparation) || !_started.TryAdd(actual, new object()))
            throw new UnauthorizedAccessException("This exact original project setup may only start once.");

        await _preparation.RecordOriginalAsync(actual, token).ConfigureAwait(false);
        var folder = await _folder.BeginOriginalAsync(actual, present, token).ConfigureAwait(false);
        await AwaitDecisionAsync(actual, folder.ActualRequestId ??
            throw new InvalidOperationException("The first Home review is missing."), token).ConfigureAwait(false);
        if (await _folder.FinishOriginalAsync(folder, token).ConfigureAwait(false)
            is not HomeDeveloperRootOnlyFirstFolderDriver.FirstFolderResult.FolderAcknowledged)
            return new Result.Declined(actual.SetupId);

        var binding = await _binding.PrepareOriginalAsync(actual, token).ConfigureAwait(false);
        var bindReview = await _binding.RequestOriginalReviewAsync(binding, token).ConfigureAwait(false);
        await PresentAndAwaitAsync(actual, bindReview.RequestId, present, token).ConfigureAwait(false);
        var approved = await _binding.ClaimApprovedReviewAsync(binding, token).ConfigureAwait(false);
        if (approved is null) return new Result.Declined(actual.SetupId);
        await using (approved.ConfigureAwait(false))
        {
            var bound = await _binding.RunApprovedOriginalBindingAsync(approved, token).ConfigureAwait(false);
            if (bound.Revision != 5 || bound.Intent.Digest() != actual.Preparation.Intent.Digest())
                throw new InvalidDataException("The original staged Files binding did not settle.");
        }

        var workspace = await _workspace.PrepareOriginalAsync(actual, _store, token).ConfigureAwait(false);
        var workspaceReview = await _workspace.RequestOriginalReviewAsync(workspace, token).ConfigureAwait(false);
        await PresentAndAwaitAsync(actual, workspaceReview.RequestId, present, token).ConfigureAwait(false);
        if (!await _workspace.RunApprovedOriginalWorkspaceStageAsync(workspace, () => _writer, token).ConfigureAwait(false))
            return new Result.Declined(actual.SetupId);

        var intent = actual.Preparation.Intent;
        var checkpoint = await actual.Original.Track(actual.Original.Invoke(() =>
            _preparation.Journal.ReadCheckpointAsync(intent.SetupId, intent.OriginalActor, token))).ConfigureAwait(false);
        if (checkpoint is null || checkpoint.Revision != 7 || checkpoint.Intent.Digest() != intent.Digest() ||
            checkpoint.Observations.Any(step => step.State != DeveloperProjectSetupStepState.Acknowledged))
            throw new InvalidDataException("The exact original hidden Build registration did not settle; inspect without replay.");
        var staged = new Staged(checkpoint);
        _staged.Add(staged, actual);
        return staged;
    }

    private async Task PresentAndAwaitAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        string requestId, Func<string, CancellationToken, Task> present, CancellationToken token)
    {
        await attempt.Original.Track(attempt.Original.Invoke(() => present(requestId, token))).ConfigureAwait(false);
        await AwaitDecisionAsync(attempt, requestId, token).ConfigureAwait(false);
    }

    private async Task AwaitDecisionAsync(HomeDeveloperRootOnlyPreparatoryOwner.Attempt attempt,
        string requestId, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var decision = await attempt.Original.Track(attempt.Original.Invoke(() =>
                _broker.GetAuthorizationAsync(requestId, token))).ConfigureAwait(false);
            if (decision.RequestId != requestId)
                throw new UnauthorizedAccessException("Home returned the wrong review for this original registration.");
            if (decision.State is HomePermissionRequestState.Approved or HomePermissionRequestState.Denied) return;
            if (decision.State != HomePermissionRequestState.PendingApproval || DateTimeOffset.UtcNow >= deadline)
                throw new UnauthorizedAccessException("The original Build registration review is no longer available.");
            await attempt.Original.Track(Task.Delay(TimeSpan.FromSeconds(1), token)).ConfigureAwait(false);
        }
    }
}
