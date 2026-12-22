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
    private string _command = "say Synthetic Blitz ready", _revision = "rev-1", _sessionId = "blitz-session-1", _approvalRef = "approval-1", _threadId = "thread-synthetic-1", _targetId = "target-synthetic-1", _sessionMessage = "No Blitz session opened yet.", _threadTitle = "Synthetic Blitz fixture thread", _sessionStateMessage = "No observation, action receipt or takeover yet.", _approvalMessage = "No synthetic approval created yet.", _policyMessage = "Synthetic permission layer: none (Guardian grant wildcard still applies).";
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
    public string ThreadId { get => _threadId; set { _threadId = value; Notify(); } }
    public string TargetId { get => _targetId; set { _targetId = value; Notify(); } }
    public string SessionMessage { get => _sessionMessage; private set { _sessionMessage = value; Notify(); } }
    public string ThreadTitle { get => _threadTitle; set { _threadTitle = value; Notify(); } }
    public string SessionStateMessage { get => _sessionStateMessage; private set { _sessionStateMessage = value; Notify(); } }
    public string ApprovalMessage { get => _approvalMessage; private set { _approvalMessage = value; Notify(); } }
    public string PolicyMessage { get => _policyMessage; private set { _policyMessage = value; Notify(); } }
    public bool CanRecord => _service is not null && SessionId.Trim().Length > 0 && SessionMessage.StartsWith("active", StringComparison.Ordinal);
    public bool CanSetPolicy => _service is not null;
    public bool CanCreateApproval => _service is not null && Command.Trim().Length > 0 && ExpectedRevision.Trim().Length > 0;
    public bool CanCreateThread => _service is not null && _threadTitle.Trim().Length > 0;
    public bool CanObserve => _service is not null && SessionId.Trim().Length > 0 && SessionMessage.StartsWith("active", StringComparison.Ordinal);
    public bool CanTakeover => _service is not null && SessionId.Trim().Length > 0;
    public bool CanOpenSession => _service is not null && _threadId.Trim().Length > 0 && _targetId.Trim().Length > 0;
    public bool CanOpenNoRecordingSession => CanOpenSession;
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
            case "Blitz.ThreadId": _threadId = text; return true;
            case "Blitz.TargetId": _targetId = text; return true;
            case "Blitz.ThreadTitle": _threadTitle = text; return true;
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
            "Blitz.ThreadId" => ThreadId,
            "Blitz.TargetId" => TargetId,
            "Blitz.SessionMessage" => SessionMessage,
            "Blitz.CanOpenSession" => CanOpenSession,
            "Blitz.CanOpenNoRecordingSession" => CanOpenNoRecordingSession,
            "Blitz.ApprovalMessage" => ApprovalMessage,
            "Blitz.CanCreateApproval" => CanCreateApproval,
            "Blitz.PolicyMessage" => PolicyMessage,
            "Blitz.CanRecord" => CanRecord,
            "Blitz.CanSetPolicy" => CanSetPolicy,
            "Blitz.ThreadTitle" => ThreadTitle,
            "Blitz.SessionStateMessage" => SessionStateMessage,
            "Blitz.CanCreateThread" => CanCreateThread,
            "Blitz.CanObserve" => CanObserve,
            "Blitz.CanTakeover" => CanTakeover,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "blitz.toggle" or "blitz.close" => true,
        "blitz.translate" => CanTranslate,
        "blitz.execute" => CanExecute,
        "blitz.open-session" => CanOpenSession,
        "blitz.open-no-recording-session" => CanOpenNoRecordingSession,
        "blitz.create-approval" => CanCreateApproval,
        "blitz.set-recording" => CanRecord,
        "blitz.deny-policy" or "blitz.clear-policy" => CanSetPolicy,
        "blitz.create-thread" => CanCreateThread,
        "blitz.observe" => CanObserve,
        "blitz.takeover" or "blitz.close-session" => CanTakeover,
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
            else if (command == "blitz.open-session")
            {
                var opened = await _service.OpenAsync(ThreadId.Trim(), "user:local-owner",
                    new ComputerTarget(TargetId.Trim(), "desktop", "device-synthetic-1", "acct-synthetic-1", null, "rev-1"),
                    new SessionPolicy("policy-1", ["observe", "act"], true, false), "synthetic-model",
                    ["screenshot"], ["screenshot"], "native", null, token);
                SessionId = opened.SessionId;
                SessionMessage = $"{opened.State} · effective model {opened.EffectiveModelId} · {opened.NegotiatedRepresentations.Count} representation(s) · sequence {opened.ObservationSequence} · recording: {opened.RecordingEnabled} · fallback: {opened.FallbackStatus} · revision {opened.Revision}";
                Status = "Opened synthetic Blitz session; Guardian permission checked at dispatch, no OS action was performed by opening.";
            }
            else if (command == "blitz.create-thread")
            {
                var (threadId, title) = await _service.CreateSyntheticThreadAsync(ThreadTitle.Trim(), token);
                ThreadId = threadId;
                SessionMessage = $"Synthetic fixture thread {title} created as {threadId}; no real thread or OS target was touched.";
                Status = "Created synthetic fixture thread.";
                Notify();
                return;
            }
            else if (command == "blitz.open-no-recording-session")
            {
                var opened = await _service.OpenNoRecordingSessionAsync(ThreadId.Trim(), TargetId.Trim(), token);
                SessionId = opened.SessionId;
                SessionMessage = $"{opened.State} · effective model {opened.EffectiveModelId} · {opened.NegotiatedRepresentations.Count} representation(s) · sequence {opened.ObservationSequence} · recording: {opened.RecordingEnabled} · policy: no recording · fallback: {opened.FallbackStatus}";
                Status = "Opened synthetic no-recording Blitz session; the session policy does not admit opt-in recording.";
            }
            else if (command == "blitz.observe")
            {
                var frame = await _service.ObserveAsync(SessionId.Trim(), new ObservationRequest("screenshot", true, null), token);
                SessionStateMessage = $"Observation {frame.FrameId} · sequence {frame.Sequence} · {frame.Representation} · digest {frame.PayloadDigest} · changed {frame.Changed} · fallback {(frame.FallbackStatus ?? "none")}";
                Status = "Observed the synthetic Blitz session through canonical observation sequence.";
            }
            else if (command == "blitz.takeover")
            {
                var taken = await _service.TakeoverAsync(SessionId.Trim(), "participant-synthetic-takeover", token);
                SessionStateMessage = $"Takeover participant {taken.ParticipantId} · state {taken.State} · revision {taken.Revision}";
                Status = "Took over the synthetic Blitz session; no OS control was exercised.";
            }
            else if (command == "blitz.close-session")
            {
                var closed = await _service.CloseSessionAsync(SessionId.Trim(), "user-closed", token);
                SessionStateMessage = $"Closed · state {closed.State} · sequence {closed.ObservationSequence} · revision {closed.Revision}";
                Status = "Closed the synthetic Blitz session.";
            }
            else if (command == "blitz.create-approval")
            {
                var (approvalId, hash, state) = await _service.CreateSyntheticApprovalAsync(Command.Trim(), ExpectedRevision.Trim(), token);
                ApprovalRef = approvalId;
                ApprovalMessage = $"{approvalId} · state {state} · exact parameters hash {hash[..16]}… for target-synthetic-1@{ExpectedRevision.Trim()}";
                Status = "Created and decided a synthetic canonical approval for target-synthetic-1; no real target or OS action was approved.";
            }
            else if (command == "blitz.set-recording")
            {
                var recording = await _service.SetRecordingAsync(SessionId.Trim(), true, "synthetic-session", token);
                PolicyMessage = $"Recording: enabled {recording.RecordingEnabled} · classification {recording.RecordingClassification} · state {recording.State} · revision {recording.Revision}";
                Status = "Opted the synthetic Blitz session into recording; no OS capture was started by this product panel.";
            }
            else if (command is "blitz.deny-policy" or "blitz.clear-policy")
            {
                var deny = command == "blitz.deny-policy";
                await _service.SetDenyLayerAsync(deny, token);
                PolicyMessage = deny ? "Canonical Guardian deny policy layer set for synthetic verification." : "Canonical Guardian deny policy layer cleared; wildcard grant applies again.";
                Status = deny ? "Set deny layer: next Blitz open/action should be denied by Guardian without OS action." : "Cleared the synthetic deny policy layer.";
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
