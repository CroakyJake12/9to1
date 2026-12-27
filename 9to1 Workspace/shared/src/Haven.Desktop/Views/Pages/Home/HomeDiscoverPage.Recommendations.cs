using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class HomeDiscoverPage
{
    private readonly HomeDashboardModelSource? _recommendations;
    private HomeDashboardModels? _shortlist;
    private HomeModelSuggestions.Row[] _modelOptions = [];
    private bool _allCompatible, _reviewingDownload;
    private int _recommendationGeneration;

    private async Task ReadRecommendationsAsync(CancellationToken token)
    {
        if (_recommendations is null || _reviewingDownload) return;
        var generation = ++_recommendationGeneration;
        bool Current() => !_disposed && _active && _view == "catalogue" &&
            generation == _recommendationGeneration && !token.IsCancellationRequested;
        _shortlist = null;
        _allCompatible = false;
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
        _bindings.Set("models.recommending", visible && !_reviewingDownload && _recommendations is not null);
        _bindings.Set("models.suggestions", _shortlist is null ? Array.Empty<HomeModelSuggestions.Row>() :
            _allCompatible ? _modelOptions : _modelOptions.Take(3).ToArray());
        _bindings.Set("models.hasMoreOptions", _modelOptions.Length > 3);
        _bindings.Set("models.moreOptions", _allCompatible ? "Show less" : $"See all {_modelOptions.Length}");
        _bindings.Set("models.noOptions", _modelOptions.Length == 0);
        _bindings.Set("models.suggestionStatus", _shortlist?.Status ?? "Checking device memory…");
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
