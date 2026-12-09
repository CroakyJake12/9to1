namespace HavenOS.Apps.Dev;

public sealed record DeveloperGitEnrollmentEditResult(DeveloperResolvedProject Project,
    DeveloperDraftRecoveryScope Scope, long RecoveryGeneration, long? CleanSessionGeneration, bool MigratedRecovery);

public sealed partial class FileDeveloperWorkspaceStore
{
    /// <summary>Persist only the reviewed Build repository binding with the original
    /// metadata/recovery owner. The host callback must retain scoped custody of the
    /// reviewed Files root and Git observation until atomic publication.</summary>
    public async Task<DeveloperOperationResult<DeveloperGitEnrollmentEditResult>> SaveReviewedGitEnrollmentAsync(
        DeveloperResolvedProject project, DeveloperGitEnrollmentReview reviewed,
        DeveloperDraftRecoveryScope actualManualScope, long expectedRecoveryGeneration,
        Func<CancellationToken, Task<byte[]>> readRequiredOriginalProtectedKey,
        Func<DeveloperGitEnrollmentReview, CancellationToken, Task> revalidateOriginalEnrollment,
        Func<Action, CancellationToken, Task> finalOriginalPublication, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(revalidateOriginalEnrollment);
        ArgumentNullException.ThrowIfNull(finalOriginalPublication);
        var original = await SaveReviewedProjectMetadataAsync(project, new ReviewedGitEnrollment(reviewed),
            actualManualScope, expectedRecoveryGeneration, readRequiredOriginalProtectedKey,
            ct => revalidateOriginalEnrollment(reviewed, ct), token, finalOriginalPublication).ConfigureAwait(false);
        return new(original.RequestId, original.Value is { } saved
            ? new(saved.Project, saved.Scope, saved.RecoveryGeneration, saved.CleanSessionGeneration, saved.MigratedRecovery)
            : null, original.Error);
    }

    private sealed class ReviewedGitEnrollment(DeveloperGitEnrollmentReview review) : ReviewedProjectMetadata
    {
        internal override bool IsCurrent(DeveloperResolvedProject project) => review.Matches(project);
        internal Guid OriginalFilesStoreId => review.OriginalFilesStoreId;

        internal override DeveloperResolvedProject Apply(DeveloperResolvedProject canonical)
        {
            var repository = new DeveloperSourceControlBinding(review.BindingId, canonical.Root.RootId,
                "git", review.NativeRepositoryId);
            var next = AdvanceReviewedMetadata(canonical, canonical.Project, canonical.Workspace with
            {
                SourceControlBindings = Array.AsReadOnly(canonical.Workspace.SourceControlBindings.Append(repository).ToArray())
            });
            return next with { Reference = next.Reference with { RepositoryBindingId = repository.BindingId }, Repository = repository };
        }
    }
}
