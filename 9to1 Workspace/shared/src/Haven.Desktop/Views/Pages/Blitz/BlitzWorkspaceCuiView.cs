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

namespace Haven.Desktop.Views.Pages.Blitz;

/// <summary>Renders authored BlitzWorkspace.cui through the real CUI scene host over
/// V10FreefallBlitzService. Donor translation/refusal, typed dispatch, approvals,
/// Guardian authorization and receipts remain canonical.</summary>
internal sealed class BlitzWorkspaceCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10FreefallBlitzService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _command = "say Synthetic Blitz ready", _revision = "rev-1", _sessionId = "blitz-session-1", _approvalRef = "approval-1";
    private string _donorInfo = "Loading pinned donor identity...", _translation = "No donor command translated yet.", _ack = "No typed command dispatched; no receipt yet.", _status = "Synthetic-only Blitz computer-use bridge. No click, type, launch or OS action is sent by this panel.";

    public BlitzWorkspaceCuiView(V10FreefallBlitzService? service)
    {
        _service = service;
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
            using var stream = typeof(BlitzWorkspaceCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Blitz.Workspace.cui")
                ?? throw new InvalidDataException("The authored Blitz workspace CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "BlitzWorkspace.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("blitz.workspace", "Blitz workspace", "Blitz", document, this, this, ChatComposerReadiness.Instance)));
            if (_service is not null)
            {
                var donor = await _service.DonorAsync();
                DonorInfo = $"{donor.Repository} · {donor.License} · commit {donor.Commit} · {donor.FileCount} files · digest {donor.ContentDigest}";
            }
        }
        catch (Exception exception)
        {
            Status = "Blitz bridge unavailable: " + exception.Message;
            Notify();
        }
    }

    public string Title => "Blitz / Freefall computer-use";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string DonorInfo { get => _donorInfo; private set { _donorInfo = value; Notify(); } }
    public string Command { get => _command; set { _command = value; Notify(); } }
    public string ExpectedRevision { get => _revision; set { _revision = value; Notify(); } }
    public string SessionId { get => _sessionId; set { _sessionId = value; Notify(); } }
    public string ApprovalRef { get => _approvalRef; set { _approvalRef = value; Notify(); } }
    public string TranslationMessage { get => _translation; private set { _translation = value; Notify(); } }
    public string AckMessage { get => _ack; private set { _ack = value; Notify(); } }
    public bool CanTranslate => _service is not null && Command.Trim().Length > 0 && ExpectedRevision.Trim().Length > 0;
    public bool CanExecute => _service is not null && SessionId.Trim().Length > 0 && Command.Trim().Length > 0;

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Blitz.Command": _command = text; return true;
            case "Blitz.ExpectedRevision": _revision = text; return true;
            case "Blitz.SessionId": _sessionId = text; return true;
            case "Blitz.ApprovalRef": _approvalRef = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Blitz.PanelOpen" => PanelOpen,
            "Blitz.Title" => Title,
            "Blitz.Status" => Status,
            "Blitz.DonorInfo" => DonorInfo,
            "Blitz.Command" => Command,
            "Blitz.ExpectedRevision" => ExpectedRevision,
            "Blitz.SessionId" => SessionId,
            "Blitz.ApprovalRef" => ApprovalRef,
            "Blitz.TranslationMessage" => TranslationMessage,
            "Blitz.AckMessage" => AckMessage,
            "Blitz.CanTranslate" => CanTranslate,
            "Blitz.CanExecute" => CanExecute,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "blitz.toggle" or "blitz.close" => true,
        "blitz.translate" => CanTranslate,
        "blitz.execute" => CanExecute,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical Blitz service is not bound."; return; }
        try
        {
            if (command == "blitz.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "blitz.close") { PanelOpen = false; return; }
            if (command == "blitz.translate")
            {
                var translation = await _service.TranslateAsync(Command.Trim(), ExpectedRevision.Trim(), token);
                TranslationMessage = $"{translation.Kind} · requires review: {translation.RequiresReview} · {translation.Capability} · complete: {translation.IsComplete}\n{translation.Message}";
                Status = translation.RequiresReview ? "Donor command translated; canonical typed action requires exact review/approval before dispatch." : "Donor command translated into a canonical observable typed action.";
                AckMessage = translation.RequiresReview ? "Not dispatched: review/approval required." : AckMessage;
            }
            else if (command == "blitz.execute")
            {
                var ack = await _service.ExecuteAsync(SessionId.Trim(), Command.Trim(), ApprovalRef.Trim(), token);
                AckMessage = $"{ack.ActionId} · ack: {ack.AckState} · sequence: {ack.ObservationSequence} · receipt: {(string.IsNullOrWhiteSpace(ack.ReceiptId) ? "none" : ack.ReceiptId)} · reason: {(string.IsNullOrWhiteSpace(ack.Reason) ? "none" : ack.Reason)}";
                Status = "Typed Blitz dispatch completed through canonical action acknowledgment.";
            }
        }
        catch (Exception exception)
        {
            Status = command + " could not complete: " + exception.Message;
            AckMessage = "No canonical receipt: " + exception.Message;
        }
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
