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

namespace Haven.Desktop.Views.Pages.ActionsReview;

/// <summary>Customer-facing Action Review &amp; Approval drawer (R-0023 / V10-REQ-00532..00533).
/// Backed exclusively by canonical <see cref="V10OrganisationActionService"/>.</summary>
internal sealed class ActionsReviewCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10OrganisationActionService? _service;
    private readonly CuiSceneHost _host;
    private IReadOnlyList<OrganisationActionReviewView> _actions = [];
    private int _actionIndex = -1;
    private OrganisationActionReviewView? _action;
    private string _receiptSummary = string.Empty;
    private string _status = "Review guarded actions, exact approvals and receipts.";
    private bool _busy;
    private bool _disposed;

    public ActionsReviewCuiView(V10OrganisationActionService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    public void OnDrawerOpened()
    {
        Notify();
        _ = RefreshAsync();
    }

    public void OnActiveContextChanged() => _ = RefreshAsync();

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(ActionsReviewCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Actions.Review.cui")
                ?? throw new InvalidDataException("The authored Action review CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "ActionsReview.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("organise.composer-actions", "Action review", "Actions",
                    document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { _status = "Action review could not start: " + exception.Message; Notify(); }
    }

    private async Task RefreshAsync(CancellationToken token = default)
    {
        if (_service is null || _disposed) return;
        try
        {
            var previousId = _actionIndex >= 0 && _actionIndex < _actions.Count ? _actions[_actionIndex].ActionId : null;
            var actions = await _service.ListRecentActionsAsync(token);
            if (_disposed) return;
            _actions = actions;
            _actionIndex = 0;
            if (!string.IsNullOrEmpty(previousId))
            {
                for (var i = 0; i < actions.Count; i++)
                    if (string.Equals(actions[i].ActionId, previousId, StringComparison.Ordinal)) { _actionIndex = i; break; }
            }
            if (actions.Count == 0) _actionIndex = -1;
            _action = null;
            _receiptSummary = string.Empty;
            _status = actions.Count == 0
                ? "No actions are recorded yet."
                : $"Loaded {actions.Count} recent action(s).";
            Notify();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status = ex.Message; Notify(); }
    }

    private string[] ActionOptions()
    {
        var rows = new string[_actions.Count];
        for (var i = 0; i < _actions.Count; i++)
        {
            var action = _actions[i];
            rows[i] = $"{action.KindLabel} · {action.Target} ({action.State})";
        }
        return rows;
    }

    private bool ValidActionIndex(int index) => index >= 0 && index < _actions.Count;

    public bool TrySetValue(string path, object? value)
    {
        if (path != "Actions.ActionIndex") return false;
        var index = -1;
        if (value is int typed) index = typed;
        else if (value is string text && int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed)) index = parsed;
        if (index < 0 && value is not null) return false;
        _actionIndex = ValidActionIndex(index) ? index : -1;
        _action = null;
        _receiptSummary = string.Empty;
        Notify();
        return true;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Actions.Status" => _status,
            "Actions.ActionOptions" => ActionOptions(),
            "Actions.ActionIndex" => ValidActionIndex(_actionIndex) ? _actionIndex : -1,
            "Actions.NoRecords" => _actions.Count == 0,
            "Actions.ShowEmpty" => _action is null,
            "Actions.HasAction" => _action is not null,
            "Actions.KindLabel" => _action?.KindLabel ?? string.Empty,
            "Actions.StateLabel" => _action is null ? string.Empty : char.ToUpperInvariant(_action.State[0]) + _action.State[1..].Replace('-', ' '),
            "Actions.TargetSummary" => _action is null ? string.Empty : $"{_action.OwningService} · {_action.Target}",
            "Actions.EffectSummary" => _action?.ProposedEffect ?? string.Empty,
            "Actions.PolicySummary" => _action?.Message ?? string.Empty,
            "Actions.NeedsApproval" => _action?.State == "review-required",
            "Actions.IsAuthorised" => _action?.ExecutionAuthorised == true,
            "Actions.CanRefresh" => !_busy && _service is not null,
            "Actions.CanOpen" => !_busy && _service is not null && ValidActionIndex(_actionIndex),
            "Actions.CanReview" => !_busy && _service is not null && _action is not null,
            "Actions.CanApprove" => !_busy && _service is not null && _action?.State == "review-required",
            "Actions.CanExecute" => !_busy && _service is not null && _action?.ExecutionAuthorised == true,
            "Actions.HasReceipt" => !string.IsNullOrEmpty(_receiptSummary),
            "Actions.ReceiptSummary" => _receiptSummary,
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "actions.close" => true,
        "actions.refresh" => !_busy && _service is not null,
        "actions.open-action" => !_busy && _service is not null && ValidActionIndex(_actionIndex),
        "actions.review-action" => !_busy && _service is not null && _action is not null,
        "actions.approve-exact" => !_busy && _service is not null && _action?.State == "review-required",
        "actions.execute-action" => !_busy && _service is not null && _action?.ExecutionAuthorised == true,
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "actions.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Action review service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "actions.refresh")
            {
                _busy = false;
                await RefreshAsync(token);
                return;
            }
            if (command == "actions.open-action" && ValidActionIndex(_actionIndex))
            {
                _action = await _service.OpenActionAsync(_actions[_actionIndex].ActionId, token);
                _receiptSummary = string.IsNullOrWhiteSpace(_action.ExecutionReceiptId) ? string.Empty : $"Receipt {_action.ExecutionReceiptId}";
                _status = _action.Message;
            }
            else if (command == "actions.review-action" && _action is not null)
            {
                _action = await _service.ReviewActionAsync(_action.ActionId, token);
                _status = _action.Message;
            }
            else if (command == "actions.approve-exact" && _action is not null)
            {
                _action = await _service.ApproveExactActionAsync(_action.ActionId, token);
                _status = "Exact action approved.";
            }
            else if (command == "actions.execute-action" && _action is not null)
            {
                var dispatch = await _service.ExecuteActionAsync(_action.ActionId, token);
                _action = await _service.OpenActionAsync(_action.ActionId, token);
                _receiptSummary = $"Receipt {dispatch.Receipt.ReceiptId} · {dispatch.Receipt.State}" +
                    (dispatch.Receipt.Error is null ? string.Empty : $" — {dispatch.Receipt.Error.Message}");
                _status = dispatch.Receipt.IsSuccess ? "Action completed with receipt." : "Action failed; receipt recorded.";
            }
        }
        catch (Exception ex) { _status = ex.Message; }
        finally { _busy = false; Notify(); }
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
