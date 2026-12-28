using Avalonia;
using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

public sealed partial class NewDashboardPage
{
    private HomeDashboardModelSource? _modelSource;
    private HomeDashboardModels? _modelSnapshot;
    private HomeHuggingFaceBrowser? _modelBrowser;
    private CuiContainerControl? _modelBrowserHost;
    private CancellationTokenSource? _modelRefreshCancellation;
    private Task? _modelRefreshTask;
    private int _modelColumns = 1;

    public void EnableDeviceModelRecommendations(HomeDashboardModelSource source)
    {
        if (_modelSource is not null) throw new InvalidOperationException("The dashboard model owner is already configured.");
        _modelSource = source;
        _modelBrowser = new HomeHuggingFaceBrowser(source.Catalogue, source.Profile, RunHomeWorkAsync);
        _modelBrowser.TransferChanged += busy => _dashboardBindings.Set("CanChangeRecommendation", !busy);
        _modelBrowserHost!.AddChild(_modelBrowser);
        _dashboardBindings.Set("HasModelSource", true);
    }

    private void ConfigureModelBindings()
    {
        _dashboardBindings.Set("HasModelSource", false);
        _dashboardBindings.Set("ShowModelSuggestions", false);
        _dashboardBindings.Set("HasDeviceDetails", false);
        _dashboardBindings.Set("FindModelLabel", "Find suggestions");
        _dashboardBindings.Set("IsReviewingModel", false);
        _dashboardBindings.Set("BrowsingSuggestions", true);
        _dashboardBindings.Set("DeviceMemory", "Device details stay on this device.");
        _dashboardBindings.Set("ModelStatus", "Loading recommendations…");
        _dashboardBindings.Set("ModelColumns", "1fr");
        _dashboardBindings.Set("RecommendedModels", Array.Empty<Dictionary<string, object?>>());
    }

    private Task RefreshDeviceModelsAsync(CancellationToken token)
    {
        if (_modelSource is null || _disposed || !_dashboardActive) return Task.CompletedTask;
        if (_dashboardBindings.Get("IsReviewingModel") is true)
        {
            if (_modelBrowser?.IsInstalling == true) return Task.CompletedTask;
            _modelBrowser?.Deactivate();
            _dashboardBindings.Set("IsReviewingModel", false);
            _dashboardBindings.Set("BrowsingSuggestions", true);
        }
        if (_modelRefreshTask is { IsCompleted: false } previous)
            return _modelRefreshCancellation?.IsCancellationRequested == true
                ? RestartModelRefreshAsync(previous, token) : previous;
        return _modelRefreshTask = ReadDeviceModelsAsync(token);
    }

    private async Task RestartModelRefreshAsync(Task previous, CancellationToken token)
    {
        await previous;
        token.ThrowIfCancellationRequested();
        await RefreshDeviceModelsAsync(token);
    }

    private async Task ReadDeviceModelsAsync(CancellationToken token)
    {
        _modelRefreshCancellation?.Dispose();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _modelRefreshCancellation = cancellation;
        var generation = _activationGeneration;
        _modelSnapshot = null;
        PublishRecommendedModelRows();
        _dashboardBindings.Set("ShowModelSuggestions", true);
        _dashboardBindings.Set("HasDeviceDetails", false);
        _dashboardBindings.Set("FindModelLabel", "Checking…");
        _dashboardBindings.Set("ModelStatus", "Checking which models fit…");
        try
        {
            var snapshot = await AwaitHomeSourceAsync(_modelSource!.ReadAsync(cancellation.Token));
            if (cancellation.IsCancellationRequested || _disposed || !_dashboardActive || generation != _activationGeneration) return;
            _modelSnapshot = snapshot;
            var hardware = snapshot.Hardware;
            var memory = hardware.AvailableRamBytes is { } ram
                ? $"{LocalModelMemoryEstimator.FormatBytes(ram)} RAM free" : "Available memory unknown";
            var largest = hardware.Gpus.MaxBy(item => item.AvailableBytes ?? -1)?.AvailableBytes;
            if (largest is > 0) memory += $"  ·  {LocalModelMemoryEstimator.FormatBytes(largest.Value)} GPU memory free";
            _dashboardBindings.Set("DeviceMemory", $"{memory}  ·  {hardware.ObservedAt.ToLocalTime():t}");
            _dashboardBindings.Set("HasDeviceDetails", true);
            _dashboardBindings.Set("ModelStatus", snapshot.Status);
            PublishRecommendedModelRows();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_disposed && _dashboardActive && generation == _activationGeneration)
                _dashboardBindings.Set("ModelStatus", "Couldn’t load suggestions. Try again or browse Model Hub.");
        }
        finally
        {
            if (ReferenceEquals(_modelRefreshCancellation, cancellation))
            {
                _modelRefreshCancellation = null;
                if (_dashboardActive && !_disposed && generation == _activationGeneration)
                    _dashboardBindings.Set("FindModelLabel", "Refresh");
            }
        }
    }

    private void PublishRecommendedModelRows()
    {
        var models = _modelSnapshot?.Models ?? [];
        var effectiveColumns = Math.Max(1, Math.Min(_modelColumns, models.Count == 0 ? 1 : models.Count));
        _dashboardBindings.Set("ModelColumns", string.Join(" ", Enumerable.Repeat("1fr", effectiveColumns)));
        _dashboardBindings.Set("HasRecommendations", models.Count > 0);
        _dashboardBindings.Set("ModelRows", string.Join(" ", Enumerable.Repeat("Auto",
            Math.Max(1, (models.Count + effectiveColumns - 1) / effectiveColumns))));
        _dashboardBindings.Set("RecommendedModels", models.Select((model, index) =>
            new Dictionary<string, object?>
            {
                ["Key"] = model.Key, ["Name"] = model.Name, ["Publisher"] = model.Publisher,
                ["Format"] = model.Format, ["DownloadSize"] = model.DownloadSize,
                ["FitLabel"] = model.Fit.Kind == LocalModelMemoryFit.Gpu ? "GPU estimate" : "RAM estimate",
                ["Explanation"] = $"{model.Format} · {model.Fit.Explanation}",
                ["Row"] = index / effectiveColumns, ["Column"] = index % effectiveColumns
            }).ToArray());
    }

    private async Task ReviewModelAsync(string key, CancellationToken token)
    {
        if (_modelSnapshot is not { } snapshot || _modelBrowser is null || _modelSource is null) return;
        var model = snapshot.Models.SingleOrDefault(item => StringComparer.Ordinal.Equals(item.Key, key));
        if (model is null) return;
        if (!Equals(snapshot.Actor, await _modelSource.Profile(token)))
        {
            _modelSnapshot = null; PublishRecommendedModelRows();
            _dashboardBindings.Set("ModelStatus", "The active profile changed. Refresh recommendations to continue.");
            return;
        }
        token.ThrowIfCancellationRequested();
        if (_disposed || !_dashboardActive) return;
        _dashboardBindings.Set("BrowsingSuggestions", false);
        _dashboardBindings.Set("IsReviewingModel", true);
        await AwaitHomeSourceAsync(_modelBrowser.ReviewAsync(model, snapshot.Actor, token));
        if (!_disposed && _dashboardActive) _modelBrowser.BringIntoView();
    }

    private sealed class DashboardActions(NewDashboardPage owner) : ICuiActionDispatcher
    {
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (owner._disposed || owner._homeWork.IsRetiring) return ValueTask.CompletedTask;
            return command switch
            {
                "RefreshRecommendations" => new(owner.RunHomeWorkAsync(owner.RefreshDeviceModelsAsync, cancellationToken)),
                "ReviewRecommendedModel" when parameter is string key => new(owner.RunHomeWorkAsync(token => owner.ReviewModelAsync(key, token), cancellationToken)),
                "CloseModelReview" => CloseReview(),
                "OpenBriefingLibrary" => owner.OpenBriefingDestination(DashboardBriefingDestination.Library),
                "OpenBriefingTasks" => owner.OpenBriefingDestination(DashboardBriefingDestination.Tasks),
                "OpenBriefingPlannerTask" when parameter is PlannerTaskTarget target =>
                    new(owner.RunHomeWorkAsync(token => owner.OpenBriefingPlannerTaskAsync(target, token), cancellationToken)),
                "OpenBriefingStudy" => owner.OpenBriefingDestination(DashboardBriefingDestination.Study),
                "ReviewDashboardAttention" when parameter is string requestKey => owner.ReviewDashboardAttentionAsync(requestKey, cancellationToken),
                "RefreshDashboardAttention" => new(owner.RunHomeWorkAsync(owner.RefreshDashboardAttentionAsync, cancellationToken)),
                _ => ValueTask.FromException(new InvalidOperationException("Unknown dashboard action."))
            };
        }
        private ValueTask CloseReview()
        {
            if (owner._modelBrowser?.IsInstalling == true) return ValueTask.CompletedTask;
            owner._modelBrowser?.Deactivate();
            owner._dashboardBindings.Set("IsReviewingModel", false);
            owner._dashboardBindings.Set("BrowsingSuggestions", true);
            return ValueTask.CompletedTask;
        }
    }
}
