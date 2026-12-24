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
    private OrganisationActionReviewView? _action;
    private string _actionId = string.Empty;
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

    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() { }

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

    public bool TrySetValue(string path, object? value)
    {
        if (path == "Actions.ActionId") { _actionId = value?.ToString() ?? string.Empty; Notify(); return true; }
        return false;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Actions.Status" => _status,
            "Actions.ActionId" => _actionId,
            "Actions.ShowEmpty" => _action is null,
            "Actions.HasAction" => _action is not null,
            "Actions.KindLabel" => _action?.KindLabel ?? string.Empty,
            "Actions.StateLabel" => _action is null ? string.Empty : char.ToUpperInvariant(_action.State[0]) + _action.State[1..].Replace('-', ' '),
            "Actions.TargetSummary" => _action is null ? string.Empty : $"{_action.OwningService} · {_action.Target}",
            "Actions.EffectSummary" => _action?.ProposedEffect ?? string.Empty,
            "Actions.PolicySummary" => _action is null ? string.Empty : _action.Message,
            "Actions.NeedsApproval" => _action?.State == "review-required",
            "Actions.IsAuthorised" => _action?.ExecutionAuthorised == true,
            "Actions.CanOpen" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_actionId),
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
        "actions.open-action" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_actionId),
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
            if (command == "actions.open-action")
            {
                _action = await _service.OpenActionAsync(_actionId.Trim(), token);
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
