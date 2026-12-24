using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.TaskInventory;

internal sealed record TaskFilterChip(string Key, string Label, bool Selected);
internal sealed record TaskSummaryCard(string TaskId, string Title, string ObjectiveSummary, string StateLabel, string MetaLine);
internal sealed record TaskPlanStepRow(string StepId, string Title, string StateLabel);
internal sealed record TaskOutputRow(string OutputId, string Title, string Meta);

/// <summary>Customer-facing Task Inventory &amp; Spaces Workbench drawer (R-0021 / V10-REQ-00525..00526).
/// Backed exclusively by canonical <see cref="ITaskInventoryService"/> via <see cref="V10TaskInventoryService"/>.</summary>
internal sealed class TaskInventoryCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10TaskInventoryService? _service;
    private readonly CuiSceneHost _host;
    private TaskSummaryCard[] _rows = [];
    private TaskInventoryWorkbenchView? _workbench;
    private string _search = string.Empty;
    private string _stateFilter = string.Empty;
    private string _status = "Active and scheduled tasks appear here.";
    private bool _busy;
    private bool _disposed;

    public TaskInventoryCuiView(V10TaskInventoryService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened() => _ = LoadAsync();
    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(TaskInventoryCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.TaskInventory.Manage.cui")
                ?? throw new InvalidDataException("The authored Task inventory CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "TaskInventory.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("manage.task-inventory", "Tasks", "Tasks",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[TaskInventory] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[TaskInventory] {exception}");
            _status = "Tasks could not start: " + exception.Message;
            Notify();
        }
    }

    private TaskFilterChip[] Filters =>
    [
        new(string.Empty, "All", _stateFilter.Length == 0),
        new("in_progress", "In progress", _stateFilter == "in_progress"),
        new("scheduled", "Scheduled", _stateFilter == "scheduled"),
        new("completed", "Completed", _stateFilter == "completed")
    ];

    private bool ShowList => _workbench is null;
    private bool ShowWorkbench => _workbench is not null;
    private bool ShowEmpty => _workbench is null && _rows.Length == 0;
    private string Subtitle => _workbench is null
        ? $"{_rows.Length} task(s)"
        : _workbench.WorkbenchSurface;

    private TaskPlanStepRow[] WbPlanSteps => _workbench?.PlanSteps
        .OrderBy(step => step.Order)
        .Select(step => new TaskPlanStepRow(step.StepId, $"{step.Order}. {step.Title}", FormatState(step.State)))
        .ToArray() ?? [];

    private TaskOutputRow[] WbOutputs => _workbench?.Outputs
        .Select(o => new TaskOutputRow(o.OutputId, o.Title, $"{o.Kind} · {FormatState(o.State)}" + (string.IsNullOrWhiteSpace(o.Version) ? string.Empty : $" · {o.Version}")))
        .ToArray() ?? [];

    private static string FormatState(string? state) =>
        string.IsNullOrWhiteSpace(state) ? "Open" : char.ToUpperInvariant(state[0]) + state[1..].Replace('_', ' ');

    public bool TrySetValue(string path, object? value)
    {
        if (path == "Tasks.Search")
        {
            _search = value?.ToString() ?? string.Empty;
            Notify();
            return true;
        }
        return false;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Tasks.Subtitle" => Subtitle,
            "Tasks.Status" => _status,
            "Tasks.Search" => _search,
            "Tasks.Filters" => Filters,
            "Tasks.Rows" => _rows,
            "Tasks.ShowList" => ShowList,
            "Tasks.ShowWorkbench" => ShowWorkbench,
            "Tasks.ShowEmpty" => ShowEmpty,
            "Tasks.CanList" => !_busy && _service is not null,
            "Tasks.WbTitle" => _workbench?.Title ?? string.Empty,
            "Tasks.WbMeta" => _workbench is null ? string.Empty
                : $"{_workbench.ResponsibleAgent} · {_workbench.ExecutionLocation} · {FormatState(_workbench.CurrentState)}"
                  + (string.IsNullOrWhiteSpace(_workbench.NextCheck) ? string.Empty : $" · Next check {_workbench.NextCheck}"),
            "Tasks.WbGoalObjective" => _workbench?.Goal.Objective ?? string.Empty,
            "Tasks.WbGoalConditions" => _workbench is null ? string.Empty
                : _workbench.Goal.CompletionConditions.Count == 0 ? $"State: {FormatState(_workbench.Goal.State)}"
                : "Done when: " + string.Join(", ", _workbench.Goal.CompletionConditions),
            "Tasks.WbPlanHeading" => $"PLAN ({_workbench?.PlanSteps.Count ?? 0})",
            "Tasks.WbPlanSteps" => WbPlanSteps,
            "Tasks.WbHasOutputs" => (_workbench?.Outputs.Count ?? 0) > 0,
            "Tasks.WbOutputs" => WbOutputs,
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is TaskFilterChip chip)
        {
            value = path switch
            {
                "Key" => chip.Key,
                "Label" => chip.Label,
                "Selected" => chip.Selected,
                _ => null
            };
            return value is not null;
        }
        if (item is TaskSummaryCard row)
        {
            value = path switch
            {
                "TaskId" => row.TaskId,
                "Title" => row.Title,
                "ObjectiveSummary" => row.ObjectiveSummary,
                "StateLabel" => row.StateLabel,
                "MetaLine" => row.MetaLine,
                _ => null
            };
            return value is not null;
        }
        if (item is TaskPlanStepRow step)
        {
            value = path switch
            {
                "StepId" => step.StepId,
                "Title" => step.Title,
                "StateLabel" => step.StateLabel,
                _ => null
            };
            return value is not null;
        }
        if (item is TaskOutputRow output)
        {
            value = path switch
            {
                "OutputId" => output.OutputId,
                "Title" => output.Title,
                "Meta" => output.Meta,
                _ => null
            };
            return value is not null;
        }
        value = null;
        return false;
    }

    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "tasks.close" or "tasks.back" or "tasks.filter" => true,
        "tasks.list" or "tasks.open" => !_busy && _service is not null,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "tasks.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (command == "tasks.back") { _workbench = null; Notify(); return; }
        if (command == "tasks.filter")
        {
            _stateFilter = parameter as string ?? string.Empty;
            await LoadAsync(token);
            return;
        }
        if (command == "tasks.list")
        {
            await LoadAsync(token);
            return;
        }
        if (command == "tasks.open" && parameter is string taskId && _service is not null)
        {
            _busy = true;
            Notify();
            try
            {
                _workbench = await _service.OpenAsync(taskId, token);
                _status = $"Opened “{_workbench.Title}”.";
            }
            catch (Exception exception)
            {
                _status = exception.Message;
            }
            finally
            {
                _busy = false;
                Notify();
            }
        }
    }

    private async Task LoadAsync(CancellationToken token = default)
    {
        if (_service is null || _disposed) return;
        _busy = true;
        Notify();
        try
        {
            var list = await _service.ListAsync(new TaskInventoryFilter(
                string.IsNullOrWhiteSpace(_search) ? null : _search.Trim(),
                string.IsNullOrWhiteSpace(_stateFilter) ? null : _stateFilter), token);
            _rows = list.Tasks.Select(row => new TaskSummaryCard(
                row.TaskId,
                row.Title,
                row.ObjectiveSummary,
                FormatState(row.CurrentState),
                $"{row.ResponsibleAgent} · {row.ExecutionLocation}" +
                (row.IsScheduledWork && !string.IsNullOrWhiteSpace(row.NextCheck) ? $" · Next {row.NextCheck}" : string.Empty) +
                (string.IsNullOrWhiteSpace(row.LatestActivity) ? string.Empty : $" · {row.LatestActivity}")))
                .ToArray();
            _status = list.Message;
        }
        catch (Exception exception)
        {
            _status = exception.Message;
        }
        finally
        {
            _busy = false;
            Notify();
        }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
