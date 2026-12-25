using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical V10 Study overview, subject
/// catalogue, topic import and topic management contracts.</summary>
internal sealed class V10StudyService
{
    private readonly V10FoundationService _foundation;
    public V10StudyService(V10FoundationService foundation) => _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    public async Task<SpacesStudyView> ApplyAsync(SpacesStudyRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.SpacesStudy.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<SpacesStudyAssessmentView> ApplyAssessmentAsync(SpacesStudyAssessmentRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.SpacesStudyAssessment.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
