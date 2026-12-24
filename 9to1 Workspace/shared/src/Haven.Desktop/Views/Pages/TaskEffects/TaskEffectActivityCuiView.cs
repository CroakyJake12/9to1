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

namespace Haven.Desktop.Views.Pages.TaskEffects;

internal sealed record ActivityFilterChip(string Key, string Label, bool Selected);

internal sealed record ActivityEntryRow(
    string EffectId,
    string Description,
    string StateKey,
    string StateLabel,
    string PathSummary,
    string ReceiptLine,
    bool HasReceipt,
    string NoteLine,
    bool HasNote,
    bool CanRetry);

/// <summary>Customer-facing Task Activity &amp; Receipts drawer (R-0013 / V10-REQ-00514).
/// Backed exclusively by canonical <see cref="ITaskEffectActivityService"/> via
/// <see cref="V10TaskEffectActivityService"/>.</summary>
internal sealed class TaskEffectActivityCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10TaskEffectActivityService? _service;
    private readonly CuiSceneHost _host;
    private TaskEffectActivityView? _activity;
    private ActivityEntryRow[] _allEntries = [];
    private string _taskId = string.Empty;
    private string _filter = "all";
    private bool _lookupOpen;
    private bool _busy;
    private bool _disposed;
    private string _status = "Actions, receipts and reconciliation status appear here.";

    public TaskEffectActivityCuiView(V10TaskEffectActivityService? service)
    {
        _service = service;
        if (service is null) _status = "Task activity service is unavailable right now.";
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened()
    {
        if (!string.IsNullOrWhiteSpace(_taskId) && _service is not null)
            _ = LoadTaskAsync(_taskId.Trim());
        else
            Notify();
    }

    public void OnActiveContextChanged() { }

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(TaskEffectActivityCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.TaskEffects.Activity.cui")
                ?? throw new InvalidDataException("The authored Task activity CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "TaskEffectActivity.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("task.effect.activity", "Task activity", "Activity",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[TaskEffectActivity] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[TaskEffectActivity] {exception}");
            _status = "Task activity could not start: " + exception.Message;
            Notify();
        }
    }

    private ActivityFilterChip[] Filters =>
    [
        new("all", $"All ({_allEntries.Length})", _filter == "all"),
        new("awaiting", $"Awaiting ({_activity?.AwaitingAction.Count ?? 0})", _filter == "awaiting"),
        new("completed", $"Completed ({_activity?.Completed.Count ?? 0})", _filter == "completed"),
        new("reconciling", $"Reconciling ({_activity?.Reconciling.Count ?? 0})", _filter == "reconciling"),
        new("failed", $"Failed ({_activity?.Failed.Count ?? 0})", _filter == "failed")
    ];

    private ActivityEntryRow[] VisibleEntries => _filter switch
    {
        "awaiting" => _allEntries.Where(e => e.StateKey.Contains("await", StringComparison.OrdinalIgnoreCase)).ToArray(),
        "completed" => _allEntries.Where(e => e.StateKey.Contains("complet", StringComparison.OrdinalIgnoreCase) || e.StateKey.Contains("confirm", StringComparison.OrdinalIgnoreCase)).ToArray(),
        "reconciling" => _allEntries.Where(e => e.StateKey.Contains("reconcil", StringComparison.OrdinalIgnoreCase) || e.StateKey.Contains("uncertain", StringComparison.OrdinalIgnoreCase)).ToArray(),
        "failed" => _allEntries.Where(e => e.StateKey.Contains("fail", StringComparison.OrdinalIgnoreCase)).ToArray(),
        _ => _allEntries
    };

    private bool ShowEmpty => VisibleEntries.Length == 0;
    private string EmptyTitle => _activity is null ? "No task activity loaded" : "No matching entries";
    private string EmptyDetail => _activity is null
        ? "When tasks move files, send messages or update records, their confirmation state, receipts and undo options appear here."
        : "Try another filter chip or refresh to check for updated receipts.";
    private string Subtitle => _activity is null
        ? "Receipts, confirmation & undo"
        : $"{_activity.TaskId} · {_activity.Items.Count} recorded action(s)";

    public bool TrySetValue(string path, object? value)
    {
        if (path == "Effects.TaskId")
        {
            _taskId = value?.ToString() ?? string.Empty;
            Notify();
            return true;
        }
        return false;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Effects.Subtitle" => Subtitle,
            "Effects.Status" => _status,
            "Effects.TaskId" => _taskId,
            "Effects.LookupOpen" => _lookupOpen,
            "Effects.Filters" => Filters,
            "Effects.Entries" => VisibleEntries,
            "Effects.ShowEmpty" => ShowEmpty,
            "Effects.EmptyTitle" => EmptyTitle,
            "Effects.EmptyDetail" => EmptyDetail,
            "Effects.CanOpenTask" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_taskId),
            "Effects.CanRefresh" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_taskId),
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        if (item is ActivityFilterChip chip)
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
        if (item is ActivityEntryRow row)
        {
            value = path switch
            {
                "EffectId" => row.EffectId,
                "Description" => row.Description,
                "StateLabel" => row.StateLabel,
                "PathSummary" => row.PathSummary,
                "ReceiptLine" => row.ReceiptLine,
                "HasReceipt" => row.HasReceipt,
                "NoteLine" => row.NoteLine,
                "HasNote" => row.HasNote,
                "CanRetry" => row.CanRetry,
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
        "effects.close" or "effects.toggle-lookup" or "effects.filter" => true,
        "effects.open-task" or "effects.refresh" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_taskId),
        "effects.open-entry" or "effects.retry" => !_busy && _service is not null && _activity is not null,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "effects.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (command == "effects.toggle-lookup") { _lookupOpen = !_lookupOpen; Notify(); return; }
        if (command == "effects.filter" && parameter is string key) { _filter = key; Notify(); return; }
        if (_service is null) { _status = "Task activity service is unavailable right now."; Notify(); return; }

        if (command is "effects.open-task" or "effects.refresh")
        {
            await LoadTaskAsync(_taskId.Trim(), token);
            return;
        }
        if (parameter is not string effectId || _activity is null) return;

        _busy = true;
        Notify();
        try
        {
            if (command == "effects.open-entry")
            {
                var opened = await _service.OpenEntryAsync(_activity.TaskId, effectId, token);
                _status = opened.Message;
                Apply(await _service.OpenTaskAsync(_activity.TaskId, token));
            }
            else if (command == "effects.retry")
            {
                var retried = await _service.RetryAsync(_activity.TaskId, effectId, token);
                _status = retried.Message;
                Apply(await _service.OpenTaskAsync(_activity.TaskId, token));
            }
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

    private async Task LoadTaskAsync(string taskId, CancellationToken token = default)
    {
        if (_service is null || string.IsNullOrWhiteSpace(taskId)) return;
        _busy = true;
        Notify();
        try
        {
            var activity = await _service.OpenTaskAsync(taskId, token);
            Apply(activity);
            _status = activity.Message;
            _lookupOpen = false;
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

    private void Apply(TaskEffectActivityView activity)
    {
        _activity = activity;
        _taskId = activity.TaskId;
        _allEntries = activity.Items.Select(entry =>
        {
            var path = string.IsNullOrWhiteSpace(entry.CurrentItem) ? entry.Kind : entry.CurrentItem;
            var receipt = string.IsNullOrWhiteSpace(entry.ReceiptId)
                ? string.Empty
                : $"Receipt {entry.ReceiptId}" + (entry.CanUndo ? $" · Undo: {entry.UndoAction}" : " · Final");
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.ReconciliationState)) notes.Add($"Reconciliation: {entry.ReconciliationState}");
            if (!string.IsNullOrWhiteSpace(entry.CorrectionNote)) notes.Add(entry.CorrectionNote);
            if (notes.Count == 0 && !string.IsNullOrWhiteSpace(entry.Message)) notes.Add(entry.Message);
            var noteLine = string.Join(" · ", notes);
            var stateLabel = string.IsNullOrWhiteSpace(entry.State) ? "Pending" : char.ToUpperInvariant(entry.State[0]) + entry.State[1..].Replace('_', ' ');
            var canRetry = entry.State.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                entry.ReconciliationState?.Contains("retry", StringComparison.OrdinalIgnoreCase) == true;
            return new ActivityEntryRow(entry.EffectId, entry.Kind, entry.State, stateLabel, path, receipt,
                receipt.Length > 0, noteLine, noteLine.Length > 0, canRetry);
        }).ToArray();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
