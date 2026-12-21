using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical development review and
/// verification workspace. Changed files, diffs, open-file navigation, run/test
/// actual output, separate proposed/saved/commit/deployed states, conflict
/// review, result summaries and persistence are owned by the shared
/// IDevelopmentReviewService; this adapter owns no review state.</summary>
internal sealed class V10DevelopmentReviewService
{
    private readonly V10FoundationService _foundation;

    public V10DevelopmentReviewService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<DevelopmentWorkspaceView> OpenWorkspaceAsync(string contextId, string? selectedFileId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.OpenWorkspaceAsync(contextId, selectedFileId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> ProposeEditAsync(string contextId, DevelopmentChangeRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.ProposeEditAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> SelectFileAsync(string contextId, string fileId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.SelectFileAsync(contextId, fileId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentOpenFileResult> OpenFileAsync(string contextId, string fileId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.OpenFileAsync(contextId, fileId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> SaveChangeAsync(string contextId, string fileId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.SaveChangeAsync(contextId, fileId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> CommitChangeAsync(string contextId, string fileId, string commitId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.CommitChangeAsync(contextId, fileId, commitId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> DeployVersionAsync(string contextId, string fileId, string versionId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.DeployVersionAsync(contextId, fileId, versionId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentWorkspaceView> RecordControlAsync(string contextId, string controlId,
        string outputSurface, string? command, string actualOutput, int exitCode, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.RecordControlAsync(contextId, controlId, outputSurface, command,
            actualOutput, exitCode, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentConflictView> OpenConflictAsync(string contextId, DevelopmentConflictRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.OpenConflictAsync(contextId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<DevelopmentConflictView> ResolveConflictAsync(string contextId, string conflictId,
        string resolution, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.ResolveConflictAsync(contextId, conflictId, resolution,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentResultSummaryView> RecordCheckResultAsync(string contextId,
        DevelopmentCheckRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.RecordCheckResultAsync(contextId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<DevelopmentResultSummaryView> OpenResultSummaryAsync(string contextId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.DevelopmentReviews.OpenResultSummaryAsync(contextId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
