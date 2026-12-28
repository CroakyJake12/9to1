using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Data;

namespace Haven.Desktop.Views.Pages.Work;

internal sealed partial class WorkDocumentContextCuiView
{
    private readonly WorkChartReferences? _charts;
    private readonly Action<Task>? _retainChartTask;
    private readonly HavenSceneControl _plot = new();
    private ChartPanel _chartPanel = new("");
    private CancellationTokenSource? _chartLifetime;
    private bool _chartBusy;

    private string? ChartKey(WorkDocumentSnapshot? item) => _charts == null || item == null ? null :
        item switch
        {
            { App: "write", HasLiveContent: true } => $"write:{item.DocumentId}",
            { App: "boards", SelectionKind: "page" } => $"boards:{item.DocumentId}:{item.SelectionId}",
            { App: "present", SelectionKind: "slide" } => $"present:{item.DocumentId}:{item.SelectionId}",
            { App: "data", SelectionKind: "chart" } => $"data:{item.DocumentId}:{item.SelectionId}:{item.DocumentRevision}",
            _ => null
        };

    private Task StartChartAction(string action)
    {
        _chartLifetime?.Cancel();
        _chartLifetime = null;
        var selected = action == "load" ? null : _chartPanel.Selected;
        _plot.Root = null;
        _chartPanel = new("Checking saved chart…");
        _chartBusy = false;
        if (_disposed || _snapshot is not { } doc || ChartKey(doc) is not { } key) return Task.CompletedTask;
        if (doc.App == "data" && doc.SelectionId.Length == 0)
        {
            _chartPanel = new("Insert a chart in Data and save your workbook first.");
            return Task.CompletedTask;
        }
        _chartBusy = true;
        var lifetime = _chartLifetime = new CancellationTokenSource();
        var task = RefreshChartAsync(doc, key, action, selected, lifetime);
        _retainChartTask?.Invoke(task);
        Notify();
        return task;
    }

    private async Task RefreshChartAsync(WorkDocumentSnapshot document, string key, string action, string? selected,
        CancellationTokenSource lifetime)
    {
        bool Current() => !_disposed && _chartLifetime == lifetime && !lifetime.IsCancellationRequested &&
            key == ChartKey(_captureActiveDocument?.Invoke());
        try
        {
            ChartSource? source = document.App == "data"
                ? new(Guid.Parse(document.DocumentId), Guid.Parse(document.SelectionId)) : null;
            var result = await _charts!.RunAsync(key, source, action, selected, Current, lifetime.Token);
            if (!Current()) return;
            _chartPanel = result;
            if (result.Image is { } image) _plot.Root = new DataChartSurface(image.Sheet, image.Chart);
        }
        catch (Exception error)
        {
            if (_disposed || _chartLifetime != lifetime) return;
            _plot.Root = null;
            _chartPanel = new(error switch
            {
                UnauthorizedAccessException => "This reference is unavailable.",
                InvalidDataException => "Check the saved chart range and revision in Data.",
                _ => "The chart could not be refreshed. Check your document and refresh before retrying."
            });
        }
        finally
        {
            if (!_disposed && _chartLifetime == lifetime)
            {
                _chartLifetime = null;
                _chartBusy = false;
                Notify();
            }
            lifetime.Dispose();
        }
    }
}
