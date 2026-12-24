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

namespace Haven.Desktop.Views.Pages.Blitz;

/// <summary>Customer-facing Computer Use review &amp; receipt drawer backed by
/// canonical <see cref="V10FreefallBlitzService"/>.</summary>
internal sealed class BlitzWorkspaceCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability,
    ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10FreefallBlitzService? _service;
    private readonly CuiSceneHost _host;
    private string _command = string.Empty;
    private string _sessionId = string.Empty;
    private string _approvalRef = string.Empty;
    private string _revision = "rev-1";
    private string _sessionBadge = "Idle";
    private string _sessionSummary = "No active computer-use session. Preview a command below to inspect its required permission scope.";
    private string _previewHeading = string.Empty;
    private string _previewDetail = string.Empty;
    private string _ack = string.Empty;
    private string _status = "All computer-use actions require Guardian authorisation.";
    private bool _hasActiveSession;
    private bool _busy;
    private bool _disposed;

    public BlitzWorkspaceCuiView(V10FreefallBlitzService? service)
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
            using var stream = typeof(BlitzWorkspaceCuiView).Assembly
                .GetManifestResourceStream("Haven.Desktop.Blitz.Workspace.cui")
                ?? throw new InvalidDataException("The authored Computer use CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "BlitzWorkspace.cui");
            var availability = await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("blitz.workspace", "Computer use", "Computer use",
                    document, this, this, ChatComposerReadiness.Instance)));
            if (availability.State != CuiSceneAvailabilityState.Ready || _host.Diagnostics.Count > 0)
                Console.Error.WriteLine($"[BlitzWorkspace] state={availability.State} code={availability.Code} msg={availability.Message} diags={string.Join("; ", _host.Diagnostics.Select(d => d.ToString()))}");
            if (_service is not null)
            {
                await _service.DonorAsync();
                _status = "Computer use ready.";
                Notify();
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[BlitzWorkspace] {exception}");
            _status = "Computer use could not start: " + exception.Message;
            Notify();
        }
    }

    public bool TrySetValue(string path, object? value)
    {
        if (path == "Blitz.Command")
        {
            _command = value?.ToString() ?? string.Empty;
            Notify();
            return true;
        }
        return false;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Blitz.Subtitle" => "Guarded sessions & receipts",
            "Blitz.Status" => _status,
            "Blitz.Command" => _command,
            "Blitz.SessionBadge" => _sessionBadge,
            "Blitz.SessionSummary" => _sessionSummary,
            "Blitz.HasSession" => _hasActiveSession,
            "Blitz.CanObserve" => !_busy && _service is not null && _hasActiveSession,
            "Blitz.CanTakeover" => !_busy && _service is not null && _hasActiveSession,
            "Blitz.CanTranslate" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_command),
            "Blitz.CanExecute" => !_busy && _service is not null && _hasActiveSession && !string.IsNullOrWhiteSpace(_command) && !string.IsNullOrWhiteSpace(_approvalRef),
            "Blitz.HasPreview" => !string.IsNullOrEmpty(_previewHeading),
            "Blitz.PreviewHeading" => _previewHeading,
            "Blitz.PreviewDetail" => _previewDetail,
            "Blitz.HasReceipt" => !string.IsNullOrEmpty(_ack),
            "Blitz.AckMessage" => _ack,
            _ => null
        };
        return value is not null;
    }

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public bool? IsActionAvailable(string command) => command switch
    {
        "blitz.close" => true,
        "blitz.translate" => !_busy && _service is not null && !string.IsNullOrWhiteSpace(_command),
        "blitz.observe" or "blitz.takeover" or "blitz.close-session" => !_busy && _service is not null && _hasActiveSession,
        "blitz.execute" => !_busy && _service is not null && _hasActiveSession && !string.IsNullOrWhiteSpace(_command) && !string.IsNullOrWhiteSpace(_approvalRef),
        _ => false
    };

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (command == "blitz.close") { CloseRequested?.Invoke(this, EventArgs.Empty); return; }
        if (_service is null) { _status = "Computer use service is unavailable right now."; Notify(); return; }

        _busy = true;
        Notify();
        try
        {
            if (command == "blitz.translate")
            {
                var translation = await _service.TranslateAsync(_command.Trim(), _revision, token);
                _previewHeading = translation.RequiresReview
                    ? $"{translation.Kind} · Requires approval"
                    : $"{translation.Kind} · Observable action";
                _previewDetail = $"{translation.Capability} — {translation.Message}";
                _status = translation.RequiresReview
                    ? "Review required before this action can run."
                    : "Action preview ready.";
            }
            else if (command == "blitz.observe" && _hasActiveSession)
            {
                var frame = await _service.ObserveAsync(_sessionId, new NineToOne.V10.Contracts.ObservationRequest("screenshot", true, null), token);
                _sessionSummary = $"Latest observation #{frame.Sequence} ({frame.Representation})";
                _status = "Session observed.";
            }
            else if (command == "blitz.takeover" && _hasActiveSession)
            {
                var taken = await _service.TakeoverAsync(_sessionId, "user:local-owner", token);
                _sessionBadge = taken.State;
                _sessionSummary = "You now have control of this session.";
                _status = "Control handed over.";
            }
            else if (command == "blitz.close-session" && _hasActiveSession)
            {
                await _service.CloseSessionAsync(_sessionId, "user-closed", token);
                _hasActiveSession = false;
                _sessionBadge = "Closed";
                _sessionSummary = "Session ended. No further actions will run.";
                _status = "Computer-use session closed.";
            }
            else if (command == "blitz.execute" && _hasActiveSession)
            {
                var ack = await _service.ExecuteAsync(_sessionId, _command.Trim(), _approvalRef, token);
                _ack = $"{ack.AckState}" + (string.IsNullOrWhiteSpace(ack.ReceiptId) ? string.Empty : $" · Receipt {ack.ReceiptId}")
                    + (string.IsNullOrWhiteSpace(ack.Reason) ? string.Empty : $" — {ack.Reason}");
                _status = "Action processed.";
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

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
