using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical Create workspace candidates. Briefs,
/// previews/playback, version labels, alternatives/refinements, comparisons,
/// inspect-vs-current, exact project-revision Save/Apply, flattened/native export,
/// export destination separation, retained failures and partial renders are owned by
/// ICreateCandidateService (rt.CreateWorkspace).</summary>
internal sealed class V10CreateCandidateService
{
    private readonly V10FoundationService _foundation;

    public V10CreateCandidateService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<IReadOnlyList<CreateBriefSummary>> ListBriefsAsync(string app, string targetId,
        string workspacePrefix, CancellationToken token)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.ListBriefsAsync(app, targetId, workspacePrefix,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> StartBriefAsync(CreateBriefStartRequest request,
        Func<CancellationToken, Task> admit, CancellationToken token)
    {
        var runtime = await _foundation.GetRuntimeAsync(token);
        // Home may have finished initialising after the project or profile changed.
        await admit(token);
        token.ThrowIfCancellationRequested();
        return await runtime.CreateWorkspace.StartBriefAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> OpenWorkspaceAsync(string workspaceId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.OpenWorkspaceAsync(workspaceId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateCandidateView> OpenCandidateAsync(string workspaceId, string candidateId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.OpenCandidateAsync(workspaceId, candidateId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<CreateCandidateView> GenerateCandidateAsync(string workspaceId,
        CreateCandidateGenerateRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.GenerateCandidateAsync(workspaceId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<CreateCandidateView> CreateAlternativeAsync(string workspaceId,
        CreateCandidateGenerateRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.CreateAlternativeAsync(workspaceId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<CreateCandidateComparisonView> CompareCandidatesAsync(string workspaceId,
        string leftCandidateId, string rightCandidateId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.CompareCandidatesAsync(workspaceId, leftCandidateId, rightCandidateId,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> SelectCandidateAsync(string workspaceId, string candidateId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.SelectCandidateAsync(workspaceId, candidateId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<CreateCandidateView> RefineCandidateAsync(string workspaceId, string baseCandidateId,
        CreateCandidateRefineRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.RefineCandidateAsync(workspaceId, baseCandidateId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> ApplyOrSaveCandidateAsync(string workspaceId, string candidateId,
        CreateCandidateCommitRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.ApplyOrSaveCandidateAsync(workspaceId, candidateId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateWorkspaceView> ReportGenerationFailureAsync(string workspaceId,
        CreateGenerationFailureRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.ReportGenerationFailureAsync(workspaceId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<CreateExportView> PlanExportAsync(string workspaceId, CreateExportPlanRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.PlanExportAsync(workspaceId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<CreateExportView> CompleteExportAsync(string workspaceId, string exportId,
        CreateExportCompletionRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.CreateWorkspace.CompleteExportAsync(workspaceId, exportId, request,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
