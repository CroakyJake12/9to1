using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.TaskEffects;

/// <summary>Renders authored TaskEffectActivity.cui through the real CUI scene host.
/// All task-effect awaiting/completed/failed/reconciling state, receipts,
/// owning-service confirmation, undo availability and correction remain owned by
/// canonical ITaskEffectActivityService.</summary>
internal sealed class TaskEffectActivityCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10TaskEffectActivityService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _taskId = "task-synthetic-1", _effectId = "effect-1", _currentItem = "Archive/Synthetic item", _receiptId = "receipt-1", _undoLabel = "Undo move";
    private string _description = "Move synthetic item", _owningService = "files", _item = "Inbox/Synthetic item", _destination = "Archive/Synthetic item", _scheduledFor = "2026-12-23T10:00:00Z", _recipients = "synthetic@example.invalid";
    private string _uncertaintyReason = "Owning service response uncertain", _outcome = "confirmed", _correctionNote = "Retry with the corrected destination", _failureReason = "Destination unavailable", _status = "Synthetic-only task effect activity. Nothing is sent, moved or written.";
    private string _activitySummary = "Start a task, then queue an effect. Awaiting, completed, failed and reconciling entries appear here; nothing is sent or moved.", _entriesText = "No task-effect entries yet.";

    public TaskEffectActivityCuiView(V10TaskEffectActivityService? service)
    {
        _service = service;
        if (service is null) _status = "Canonical task-effect activity service is not bound; synthetic flows are unavailable.";
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(TaskEffectActivityCuiView).Assembly.GetManifestResourceStream(
                "Haven.Desktop.TaskEffects.Activity.cui")
                ?? throw new InvalidDataException("The authored task-effect activity CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "TaskEffectActivity.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("task.effect.activity", "Task effect activity", "Task effects",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception)
        {
            _status = "Could not open task-effect activity: " + exception.Message;
            Notify();
        }
    }

    public string Title => "Task effect activity list";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string TaskId { get => _taskId; set { _taskId = value; Notify(); } }
    public string EffectId { get => _effectId; set { _effectId = value; Notify(); } }
    public string Kind { get => "move"; set { _description = value; Notify(); } }
    public string Description { get => _description; set { _description = value; Notify(); } }
    public string OwningService { get => _owningService; set { _owningService = value; Notify(); } }
    public string Item { get => _item; set { _item = value; Notify(); } }
    public string Destination { get => _destination; set { _destination = value; Notify(); } }
    public string ScheduledFor { get => _scheduledFor; set { _scheduledFor = value; Notify(); } }
    public string CurrentItem { get => _currentItem; set { _currentItem = value; Notify(); } }
    public string ReceiptId { get => _receiptId; set { _receiptId = value; Notify(); } }
    public string UndoLabel { get => _undoLabel; set { _undoLabel = value; Notify(); } }
    public string UncertaintyReason { get => _uncertaintyReason; set { _uncertaintyReason = value; Notify(); } }
    public string ReconciliationOutcome { get => _outcome; set { _outcome = value; Notify(); } }
    public string CorrectionNote { get => _correctionNote; set { _correctionNote = value; Notify(); } }
    public string FailureReason { get => _failureReason; set { _failureReason = value; Notify(); } }
    public string ActivitySummary { get => _activitySummary; private set { _activitySummary = value; Notify(); } }
    public string EntriesText { get => _entriesText; private set { _entriesText = value; Notify(); } }
    public bool CanStart => _service is not null && _taskId.Trim().Length > 0;
    public bool CanQueue => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanConfirm => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanUncertain => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanResolve => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanRetry => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanFail => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;
    public bool CanCorrect => _service is not null && _taskId.Trim().Length > 0 && _effectId.Trim().Length > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Effects.TaskId": _taskId = text; return true;
            case "Effects.EffectId": _effectId = text; return true;
            case "Effects.Description": _description = text; return true;
            case "Effects.OwningService": _owningService = text; return true;
            case "Effects.Item": _item = text; return true;
            case "Effects.Destination": _destination = text; return true;
            case "Effects.ScheduledFor": _scheduledFor = text; return true;
            case "Effects.CurrentItem": _currentItem = text; return true;
            case "Effects.ReceiptId": _receiptId = text; return true;
            case "Effects.UndoLabel": _undoLabel = text; return true;
            case "Effects.UncertaintyReason": _uncertaintyReason = text; return true;
            case "Effects.ReconciliationOutcome": _outcome = text; return true;
            case "Effects.CorrectionNote": _correctionNote = text; return true;
            case "Effects.FailureReason": _failureReason = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Effects.PanelOpen" => PanelOpen,
            "Effects.Title" => Title,
            "Effects.Status" => Status,
            "Effects.TaskId" => TaskId,
            "Effects.EffectId" => EffectId,
            "Effects.Kind" => Kind,
            "Effects.Description" => Description,
            "Effects.OwningService" => OwningService,
            "Effects.Item" => Item,
            "Effects.Destination" => Destination,
            "Effects.ScheduledFor" => ScheduledFor,
            "Effects.CurrentItem" => CurrentItem,
            "Effects.ReceiptId" => ReceiptId,
            "Effects.UndoLabel" => UndoLabel,
            "Effects.UncertaintyReason" => UncertaintyReason,
            "Effects.ReconciliationOutcome" => ReconciliationOutcome,
            "Effects.CorrectionNote" => CorrectionNote,
            "Effects.FailureReason" => FailureReason,
            "Effects.ActivitySummary" => ActivitySummary,
            "Effects.EntriesText" => EntriesText,
            "Effects.CanStart" => CanStart,
            "Effects.CanQueue" => CanQueue,
            "Effects.CanConfirm" => CanConfirm,
            "Effects.CanUncertain" => CanUncertain,
            "Effects.CanResolve" => CanResolve,
            "Effects.CanRetry" => CanRetry,
            "Effects.CanFail" => CanFail,
            "Effects.CanCorrect" => CanCorrect,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "effects.toggle" or "effects.close" => true,
        "effects.start" => CanStart,
        "effects.queue" => CanQueue,
        "effects.open-entry" or "effects.confirm" or "effects.uncertain" => CanConfirm,
        "effects.resolve" => CanResolve,
        "effects.retry" => CanRetry,
        "effects.fail" => CanFail,
        "effects.correct" => CanCorrect,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical task-effect activity service is not bound."; return; }
        try
        {
            if (command == "effects.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "effects.close") { PanelOpen = false; return; }
            var taskId = TaskId.Trim();
            if (command == "effects.start")
            {
                var started = await _service.StartTaskAsync(new TaskEffectTaskStartRequest(taskId), token);
                Apply(started);
                Status = "Started task " + taskId + " with an empty effect activity list.";
            }
            else if (command == "effects.queue")
            {
                var item = Item.Trim();
                var destination = Destination.Trim();
                var recipients = Recipients();
                var queued = await _service.QueueAsync(taskId, new TaskEffectRequest(EffectId.Trim(), "move",
                    Description.Trim(), OwningService.Trim(), item,
                    destination.Length == 0 ? null : destination, ScheduledFor.Trim(),
                    recipients.Count == 0 ? null : recipients), token);
                await Apply(queued.TaskId);
                Status = "Queued move effect " + EffectId.Trim() + " for " + item + " → " + destination + "; owning-service confirmation and receipt are required before completion.";
            }
            else if (command == "effects.open-entry")
            {
                var opened = await _service.OpenEntryAsync(taskId, EffectId.Trim(), token);
                await Apply(opened.TaskId);
                Status = "Opened current task-effect entry.";
            }
            else if (command == "effects.confirm")
            {
                var supportsUndo = UndoLabel.Trim().Length > 0;
                var entry = await _service.ConfirmAsync(taskId, EffectId.Trim(), new TaskEffectConfirmation(
                    OwningService.Trim(), CurrentItem.Trim(), ReceiptId.Trim(), supportsUndo,
                    supportsUndo ? UndoLabel.Trim() : null), token);
                await Apply(entry.TaskId);
                Status = "Confirmed effect " + entry.EffectId + ": " + entry.State + " · receipt " + entry.ReceiptId + (entry.CanUndo ? " · undo: " + entry.UndoAction : " · no undo");
            }
            else if (command == "effects.uncertain")
            {
                var entry = await _service.ReportUncertainAsync(taskId, EffectId.Trim(),
                    new TaskEffectUncertaintyReport(OwningService.Trim(), UncertaintyReason.Trim()), token);
                await Apply(entry.TaskId);
                Status = "Reported uncertain owning-service response; reconciliation is in progress before retry.";
            }
            else if (command == "effects.resolve")
            {
                var entry = await _service.ResolveReconciliationAsync(taskId, EffectId.Trim(),
                    new TaskEffectReconciliationResolution(ReconciliationOutcome.Trim().ToLowerInvariant(), CurrentItem.Trim(),
                        ReceiptId.Trim(), UndoLabel.Trim().Length > 0, UndoLabel.Trim()), token);
                await Apply(entry.TaskId);
                Status = "Resolved reconciliation: " + entry.Message;
            }
            else if (command == "effects.retry")
            {
                var entry = await _service.RetryAsync(taskId, EffectId.Trim(), token);
                await Apply(entry.TaskId);
                Status = "Retried " + entry.EffectId + ": " + entry.Message;
            }
            else if (command == "effects.fail")
            {
                var entry = await _service.ReportFailedAsync(taskId, EffectId.Trim(),
                    new TaskEffectFailureReport(OwningService.Trim(), FailureReason.Trim()), token);
                await Apply(entry.TaskId);
                Status = "Reported failure for " + entry.EffectId + "; it remains available for correction.";
            }
            else if (command == "effects.correct")
            {
                var item = Item.Trim();
                var entry = await _service.CorrectFailedAsync(taskId, EffectId.Trim(),
                    new TaskEffectCorrectionRequest(CorrectionNote.Trim(), item,
                        Destination.Trim().Length == 0 ? null : Destination.Trim(),
                        ScheduledFor.Trim(), Recipients() is { Count: > 0 } r ? r : null), token);
                await Apply(entry.TaskId);
                Status = "Corrected failed entry " + entry.EffectId + "; no completed items were repeated.";
            }
        }
        catch (Exception exception)
        {
            Status = command + " could not complete: " + exception.Message;
        }
    }

    private async Task Apply(string taskId)
    {
        if (_service is null || taskId.Length == 0) return;
        Apply(await _service.OpenTaskAsync(taskId));
    }

    private void Apply(TaskEffectActivityView activity)
    {
        ActivitySummary = $"{activity.Items.Count} entr{(activity.Items.Count == 1 ? "y" : "ies")} · awaiting action: " +
            (activity.AwaitingAction.Count == 0 ? "none" : string.Join(", ", activity.AwaitingAction)) +
            " · completed: " + (activity.Completed.Count == 0 ? "none" : string.Join(", ", activity.Completed)) +
            " · failed: " + (activity.Failed.Count == 0 ? "none" : string.Join(", ", activity.Failed)) +
            " · reconciling: " + (activity.Reconciling.Count == 0 ? "none" : string.Join(", ", activity.Reconciling)) +
            "\n" + activity.Message;
        EntriesText = activity.Items.Count == 0 ? "No task-effect entries yet." : string.Join("\n", activity.Items.Select(entry =>
            $"{entry.EffectId} · {entry.Kind} · {entry.State} · item: {entry.CurrentItem}" +
            (string.IsNullOrWhiteSpace(entry.ReceiptId) ? string.Empty : " · receipt: " + entry.ReceiptId) +
            $" · attempts: {entry.Attempt} · undo: {(entry.CanUndo ? entry.UndoAction : "not supported")}" +
            (string.IsNullOrWhiteSpace(entry.ReconciliationState) ? string.Empty : " · reconciliation: " + entry.ReconciliationState) +
            (string.IsNullOrWhiteSpace(entry.CorrectionNote) ? string.Empty : " · correction: " + entry.CorrectionNote) +
            " · " + entry.Message));
        Notify();
    }

    private List<string> Recipients() => _recipients.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
