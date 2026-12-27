using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class HomeDiscoverPage
{
    private readonly HomeDashboardModelSource? _recommendations;
    private HomeDashboardModels? _shortlist;
    private HomeModelSuggestions.Row[] _modelOptions = [];
    private bool _reviewingDownload;
    private int _recommendationGeneration;

    private async Task ReadRecommendationsAsync(CancellationToken token)
    {
        if (_recommendations is null || _reviewingDownload) return;
        var generation = ++_recommendationGeneration;
        bool Current() => !_disposed && _active && _view == "catalogue" &&
            generation == _recommendationGeneration && !token.IsCancellationRequested;
        _shortlist = null;
        _modelOptions = [];
        PublishRecommendations();
        try
        {
            var result = await AwaitDiscoverSourceAsync(_recommendations.ReadAsync(token, 12));
            if (!Current()) return;
            _shortlist = result;
            _modelOptions = result.Models.Select(model => new HomeModelSuggestions.Row(model)).ToArray();
            PublishRecommendations();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Current()) _bindings.Set("models.suggestionStatus", "Couldn’t check device memory. Reopen Add model to retry.");
        }
    }

    private void PublishRecommendations()
    {
        var visible = _active && _view == "catalogue";
        _bindings.Set("models.reviewing", visible && _reviewingDownload);
        _bindings.Set("models.recommending", visible && _catalogueSource != "cloud" && !_reviewingDownload && _recommendations is not null);
        var text = _catalogueSource == "local" ? _dulche?.CatalogueText : _huggingFace.Query;
        var search = new ModelCatalogueSearch(text ?? "");
        HomeModelSuggestions.Row[] rows = _shortlist is null ? [] : search.Filter(_modelOptions);
        _bindings.Set("models.suggestions", rows);
        _bindings.Set("models.noOptions", rows.Length == 0);
        _bindings.Set("models.suggestionHeading", string.IsNullOrWhiteSpace(text)
            ? "Recommended for this device" : "Matching recommendations");
        _bindings.Set("models.suggestionStatus", _shortlist is null || _modelOptions.Length == 0
            ? _shortlist?.Status ?? "Checking device memory…" : "No matching recommendations. Try a different request.");
    }

    private async Task ReviewDownloadAsync(HomeModelSuggestions.Row row, CancellationToken token)
    {
        if (_view != "catalogue" || _reviewingDownload || _recommendations is null ||
            _shortlist is not { } snapshot || !_modelOptions.Contains(row) || _huggingFace.IsInstalling) return;
        var actor = await AwaitDiscoverSourceAsync(_recommendations.Profile(token).AsTask());
        if (_view != "catalogue" || _reviewingDownload || !_active || _disposed || !ReferenceEquals(_shortlist, snapshot)) return;
        if (actor != snapshot.Actor)
        {
            _shortlist = null;
            _modelOptions = [];
            PublishRecommendations();
            _bindings.Set("models.suggestionStatus", "Reopen Add model after checking your profile and network settings.");
            return;
        }
        _reviewingDownload = true;
        RefreshPresentation();
        await _huggingFace.ReviewAsync(row.Model, snapshot.Actor, token);
    }

    private void EndReview()
    {
        _huggingFace.Deactivate();
        _huggingFaceActivated = _reviewingDownload = false;
    }
}
