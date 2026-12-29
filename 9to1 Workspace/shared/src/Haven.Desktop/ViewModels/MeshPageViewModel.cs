using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.ViewModels;

/// <summary>Presentation model for trusted Mesh devices, pairing, sharing and remote assistants.</summary>
public sealed class MeshPageViewModel : ObservableObject, IDisposable
{
    // A single line survives clipboard transfer through ordinary single-line fields.
    private static readonly JsonSerializerOptions PairingJson = new(JsonSerializerDefaults.Web);
    private readonly MeshCoordinator _mesh;
    private readonly string? _profileId;
    private readonly IMeshSelectedFileOwner? _files;
    private string _status = "Mesh is ready.";
    private string _pairingOffer = string.Empty;
    private string _incomingPairingOffer = string.Empty;
    private string _workerName = string.Empty;
    private string _workerRole = string.Empty;
    private string _workerSpecialties = string.Empty;
    private int _selectedRuntimeIndex = -1;
    private bool _newWorkerIsCoordinator;
    private Guid? _directWorkerId;
    private string _directMessage = string.Empty;
    private string _teamMessage = string.Empty;
    private string _coordinatorCommand = string.Empty;
    private string _output = string.Empty;
    private MeshLocalIdentity? _localDevice;
    private bool _transportRunning;
    private MeshPairingOffer? _activePairingOffer;
    private string _errorMessage = string.Empty;
    private bool _hasError;
    private long _refreshSequence, _appliedRefreshSequence;
    private bool _disposed;

    public MeshPageViewModel(MeshCoordinator mesh)
    {
        _mesh = mesh ?? throw new ArgumentNullException(nameof(mesh));
        _mesh.StateChanged += OnMeshStateChanged;
    }

    internal MeshPageViewModel(MeshCoordinator mesh, string profileId, IMeshSelectedFileOwner? files) : this(mesh)
    {
        _profileId = profileId;
        _files = files;
    }

    internal event Action? PresentationChanged;

    public ObservableCollection<MeshPeerSnapshot> Devices { get; } = [];
    public ObservableCollection<MeshDiscoveryCandidate> NearbyDevices { get; } = [];
    public ObservableCollection<MeshWorkMemberStatus> Workers { get; } = [];
    public ObservableCollection<MeshWorkMessage> TeamMessages { get; } = [];
    public ObservableCollection<MeshWorkItem> WorkItems { get; } = [];
    public ObservableCollection<MeshRuntimeChoiceViewModel> RuntimeChoices { get; } = [];
    public ObservableCollection<MeshIncomingClipboard> ReceivedClipboards { get; } = [];
    public ObservableCollection<MeshReceivedFile> ReceivedFiles { get; } = [];
    public ObservableCollection<MeshSyncDelivery> SyncDeliveries { get; } = [];
    public ObservableCollection<MeshSyncIntent> PendingSyncs { get; } = [];
    public ObservableCollection<MeshConflict> SyncConflicts { get; } = [];

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public bool HasError { get => _hasError; private set => SetProperty(ref _hasError, value); }
    public MeshLocalIdentity? LocalDevice => _localDevice;
    internal IReadOnlyList<MeshDeviceLabel> DeviceLabels { get; private set; } = [];
    public bool HasLocalDevice => _localDevice is not null;
    public bool TransportRunning => _transportRunning;
    public MeshPairingOffer? ActivePairingOffer => _activePairingOffer;
    public bool HasPairingOffer => _activePairingOffer is { } offer && offer.ExpiresAt > DateTimeOffset.UtcNow && !string.IsNullOrWhiteSpace(PairingOffer);
    public string PairingOffer { get => _pairingOffer; private set => SetProperty(ref _pairingOffer, value); }
    public string IncomingPairingOffer { get => _incomingPairingOffer; set => SetProperty(ref _incomingPairingOffer, value); }
    public string WorkerName { get => _workerName; set => SetProperty(ref _workerName, value); }
    public string WorkerRole { get => _workerRole; set => SetProperty(ref _workerRole, value); }
    public string WorkerSpecialties { get => _workerSpecialties; set => SetProperty(ref _workerSpecialties, value); }
    public int SelectedRuntimeIndex { get => _selectedRuntimeIndex; set => SetProperty(ref _selectedRuntimeIndex, value); }
    public bool NewWorkerIsCoordinator { get => _newWorkerIsCoordinator; set => SetProperty(ref _newWorkerIsCoordinator, value); }
    public Guid? DirectWorkerId { get => _directWorkerId; private set { if (SetProperty(ref _directWorkerId, value)) RaisePropertyChanged(nameof(DirectWorkerName)); } }
    public string DirectWorkerName => DirectWorkerId is { } id ? Workers.FirstOrDefault(worker => worker.Member.WorkerId == id)?.Member.Name ?? "worker" : "Select a worker";
    public string DirectMessage { get => _directMessage; set => SetProperty(ref _directMessage, value); }
    public string TeamMessage { get => _teamMessage; set => SetProperty(ref _teamMessage, value); }
    public string CoordinatorCommand { get => _coordinatorCommand; set => SetProperty(ref _coordinatorCommand, value); }
    public string Output { get => _output; private set => SetProperty(ref _output, value); }

    public async Task InitialiseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _mesh.InitialiseAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ErrorMessage = "Mesh could not start: " + exception.Message;
            HasError = true;
            Status = ErrorMessage;
            NotifyPresentationChanged();
            return;
        }
        await RefreshAsync(cancellationToken);
    }

    public Task RetryAsync(CancellationToken cancellationToken) => InitialiseAsync(cancellationToken);

    public Task RefreshAsync(CancellationToken cancellationToken) =>
        RefreshCoreAsync(cancellationToken, completionStatus: null, keepFailure: false);

    private async Task RefreshCoreAsync(CancellationToken cancellationToken, string? completionStatus, bool keepFailure)
    {
        var sequence = Interlocked.Increment(ref _refreshSequence);
        var applied = false;
        try
        {
            var dashboard = await _mesh.GetDashboardAsync(_profileId, cancellationToken);
            var transfers = await _mesh.GetTransferSnapshotAsync(_profileId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (sequence < Interlocked.Read(ref _appliedRefreshSequence)) return;
            Interlocked.Exchange(ref _appliedRefreshSequence, sequence);
            _localDevice = dashboard.LocalDevice;
            DeviceLabels = dashboard.DeviceLabels;
            _transportRunning = dashboard.TransportRunning;
            Replace(Devices, dashboard.TrustedPeers);
            Replace(NearbyDevices, dashboard.NearbyDevices ?? []);
            Replace(ReceivedClipboards, transfers.RecentClipboards);
            Replace(ReceivedFiles, transfers.RecentFiles);
            Replace(SyncDeliveries, _mesh.GetSyncDeliveries(_profileId));
            Replace(PendingSyncs, _mesh.GetPendingSyncIntents(_profileId));
            Replace(SyncConflicts, dashboard.Conflicts);
            var summary = BuildSummary();
            if (keepFailure && !string.IsNullOrWhiteSpace(completionStatus))
            {
                ErrorMessage = completionStatus;
                HasError = true;
                Status = completionStatus;
            }
            else
            {
                ErrorMessage = string.Empty;
                HasError = false;
                Status = completionStatus ?? (_mesh.DiscoveryUnavailable
                    ? "Nearby discovery is unavailable. Use Pair device to share an offer or refresh to try again."
                    : summary);
            }
            applied = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (sequence >= Interlocked.Read(ref _appliedRefreshSequence))
            {
                var message = (keepFailure && !string.IsNullOrWhiteSpace(completionStatus)
                    ? completionStatus + " Mesh status could not be refreshed: "
                    : "Could not refresh Mesh state: ") + exception.Message;
                ErrorMessage = message;
                HasError = true;
                Status = message;
                applied = true;
            }
        }
        finally
        {
            if (applied) NotifyPresentationChanged();
        }
    }

    internal bool ShowingSummary => Status == BuildSummary();

    private string BuildSummary()
    {
        var synchronization = $"{SyncDeliveries.Count} synchronization result{(SyncDeliveries.Count == 1 ? string.Empty : "s")}";
        if (PendingSyncs.Count > 0) synchronization += $" · {PendingSyncs.Count} still waiting";
        if (SyncConflicts.Count > 0) synchronization += $" · {SyncConflicts.Count} unresolved conflict{(SyncConflicts.Count == 1 ? string.Empty : "s")}";
        return $"{Devices.Count} trusted device{(Devices.Count == 1 ? string.Empty : "s")} · {ReceivedFiles.Count} recent file{(ReceivedFiles.Count == 1 ? string.Empty : "s")} · {synchronization}";
    }

    public async Task RefreshRuntimeChoicesAsync(CancellationToken cancellationToken)
    {
        Status = "Checking remote models and agents…";
        var choices = new List<MeshRuntimeChoiceViewModel>();
        foreach (var model in await _mesh.GetRemoteModelsAsync(cancellationToken))
        {
            MeshModelRoute route;
            try { route = MeshRemoteModelProvider.DecodeRoute(model.Name); } catch (ArgumentException) { continue; }
            var deviceName = Devices.FirstOrDefault(device => device.Peer.DeviceId == route.DeviceId)?.Peer.DisplayName ?? route.DeviceId.ToString("N")[..8];
            choices.Add(new(MeshWorkRuntimeKind.Model, route.DeviceId, deviceName, route.ProviderId, route.ModelName, null, model.DisplayName ?? model.Name));
        }
        foreach (var agent in await _mesh.GetRemoteAgentsAsync(cancellationToken))
            choices.Add(new(MeshWorkRuntimeKind.Agent, agent.DeviceId, agent.DeviceName, null, null, agent.AgentId, agent.Name));
        Replace(RuntimeChoices, choices.OrderBy(choice => choice.DeviceName).ThenBy(choice => choice.DisplayName));
        SelectedRuntimeIndex = RuntimeChoices.Count > 0 ? Math.Clamp(SelectedRuntimeIndex, 0, RuntimeChoices.Count - 1) : -1;
        Status = RuntimeChoices.Count == 0 ? "No permitted remote models or agents are currently available." : $"Found {RuntimeChoices.Count} remote runtime choice{(RuntimeChoices.Count == 1 ? string.Empty : "s")}.";
    }

    public async Task CreatePairingOfferAsync(CancellationToken cancellationToken)
    {
        MeshPairingOffer? offer = null;
        string? failure = null;
        try { offer = await _mesh.CreatePairingOfferAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = "Could not create a pairing offer: " + ex.Message; }
        if (offer is not null)
        {
            _activePairingOffer = offer;
            PairingOffer = JsonSerializer.Serialize(offer, PairingJson);
        }
        if (failure is not null)
        {
            ErrorMessage = failure;
            HasError = true;
            Status = failure;
        }
        else if (offer is not null)
        {
            ErrorMessage = string.Empty;
            HasError = false;
            Status = $"Offer ready until {offer.ExpiresAt.LocalDateTime:t}.";
        }
        NotifyPresentationChanged();
    }

    public async Task AcceptPairingOfferAsync(CancellationToken cancellationToken)
    {
        var raw = IncomingPairingOffer?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            ReportFailure("Paste a complete Mesh pairing offer first.");
            return;
        }
        MeshPairingOffer? offer;
        try { offer = JsonSerializer.Deserialize<MeshPairingOffer>(raw, PairingJson); }
        catch (JsonException ex) { ReportFailure("That pairing offer is not valid JSON. Check the copied text and try again: " + ex.Message); return; }
        catch (NotSupportedException ex) { ReportFailure("That pairing offer could not be read: " + ex.Message); return; }
        if (offer is null) { ReportFailure("Paste a complete Mesh pairing offer first."); return; }
        MeshPairingResult result;
        try { result = await _mesh.PairAsync(offer, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { ReportFailure("Pairing could not complete: " + ex.Message); return; }
        if (!result.Succeeded)
        {
            ReportFailure(result.Message);
            return;
        }
        IncomingPairingOffer = string.Empty;
        await RefreshCoreAsync(cancellationToken, completionStatus: result.Message, keepFailure: false);
    }

    public async Task ConnectAsync(Guid deviceId, CancellationToken cancellationToken)
    {
        var name = DeviceName(deviceId);
        string? failure = null;
        try { await _mesh.ConnectAsync(deviceId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = $"Could not connect to {name}: " + ex.Message; }
        var completion = failure ?? $"Connection request completed for {name}. Check the status shown below.";
        await RefreshCoreAsync(cancellationToken, completion, keepFailure: failure is not null);
    }

    public async Task RevokeAsync(Guid deviceId, CancellationToken cancellationToken)
    {
        var name = DeviceName(deviceId);
        string? failure = null;
        try { await _mesh.RevokeAsync(deviceId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = $"Could not revoke trust for {name}: " + ex.Message; }
        var completion = failure ?? $"Trust revoked and {name} disconnected. The revoked identity remains recorded so 9to1 will not silently replace it.";
        await RefreshCoreAsync(cancellationToken, completion, keepFailure: failure is not null);
    }

    public async Task SendClipboardAsync(Guid deviceId, string text, CancellationToken cancellationToken)
    {
        MeshTransferReceipt? receipt = null;
        string? failure = null;
        try { receipt = await _mesh.SendClipboardTextAsync(deviceId, text, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = "Could not send clipboard: " + ex.Message; }
        if (receipt is not null && !receipt.Succeeded) failure = receipt.Message;
        var completion = failure ?? receipt?.Message ?? "Clipboard transfer completed.";
        await RefreshCoreAsync(cancellationToken, completion, keepFailure: failure is not null);
    }

    public async Task SendFileAsync(Guid deviceId, string fileName, Stream content, CancellationToken cancellationToken)
    {
        MeshTransferReceipt? receipt = null;
        string? failure = null;
        try { receipt = await _mesh.SendFileAsync(deviceId, fileName, content, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = "Could not send file: " + ex.Message; }
        if (receipt is not null && !receipt.Succeeded) failure = receipt.Message;
        var completion = failure ?? receipt?.Message ?? "File transfer completed.";
        await RefreshCoreAsync(cancellationToken, completion, keepFailure: failure is not null);
    }

    public void SetStatus(string status, bool isError = false)
    {
        Status = status;
        ErrorMessage = isError ? status : string.Empty;
        HasError = isError;
        NotifyPresentationChanged();
    }

    private void ReportFailure(string message)
    {
        ErrorMessage = message;
        HasError = true;
        Status = message;
        NotifyPresentationChanged();
    }

    private string DeviceName(Guid deviceId) =>
        Devices.FirstOrDefault(device => device.Peer.DeviceId == deviceId)?.Peer.DisplayName ?? "the device";

    private static string CapabilityLabel(string capability) => capability switch
    {
        MeshCoordinator.RemoteModelCapability => "Models",
        MeshCoordinator.RemoteAgentCapability => "Assistants",
        MeshCoordinator.RemoteTaskCapability => "Tasks",
        "computer-device-use" => "Device actions",
        MeshCoordinator.RemoteClipboardCapability => "Clipboard receive",
        MeshCoordinator.RemoteFileCapability => "File receive",
        MeshCoordinator.SyncInboundCapability => "Accept sync from this device",
        MeshCoordinator.SyncOutboundCapability => "Share my changes with this device",
        _ => capability
    };

    internal async Task SaveOptionsAsync(MeshDeviceLabel label, MeshDeviceLabel? previous,
        MeshPeerRecord? peer, IReadOnlyDictionary<string, bool> access,
        IReadOnlyDictionary<MeshSyncScope, bool> sync, CancellationToken token)
    {
        await _mesh.SaveDeviceOptionsAsync(label, previous, peer, access, _profileId, sync, token);
        await RefreshCoreAsync(token, "Device options saved.", false);
    }

    internal IReadOnlyList<MeshSyncAccess> SyncAccess(MeshPeerRecord peer) => _mesh.GetSyncAccess(peer, _profileId)
        .Select(item => item.Scope == MeshSyncScope.Files && _files == null ? item with { Available = false } : item).ToArray();

    internal string SyncCategory(string resourceType) => _mesh.GetSyncScope(resourceType)?.ToString() ?? "Shared item";

    internal async Task<IReadOnlyList<MeshSyncSelection>> SyncChoicesAsync(MeshPeerRecord peer, MeshSyncScope scope,
        Avalonia.Platform.Storage.IStorageFile? file, CancellationToken token)
    {
        if (_profileId == null || !SyncAccess(peer).Any(item => item.Scope == scope && item.CanSend && item.Available))
            throw new UnauthorizedAccessException("Reopen Device options to review sync permissions.");
        MeshSyncChoice? selected = null;
        if (scope == MeshSyncScope.Files)
        {
            if (_files == null || file == null || _files.ActiveProfileId != _profileId) return [];
            selected = await _files.SelectAsync(peer.DeviceId, file, token);
        }
        var choices = await _mesh.ListSyncChoicesAsync(peer, _profileId, scope, token);
        return selected == null ? choices : choices.Where(c => c.Choice == selected).ToArray();
    }

    internal async Task<string> SyncNowAsync(MeshPeerRecord peer, MeshSyncSelection selection, CancellationToken token)
    {
        if (_profileId == null) return "Reopen Mesh with the current profile.";
        var result = await _mesh.PublishSelectionAsync(peer, _profileId, selection, token);
        return result.Reason;
    }

    public async Task SetRemoteGrantAsync(Guid deviceId, string capability, bool allowed, CancellationToken cancellationToken)
    {
        var label = CapabilityLabel(capability);
        string? failure = null;
        try { await _mesh.SetPeerCapabilityPermissionAsync(deviceId, capability, allowed, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { failure = $"Could not change '{label}' permission: " + ex.Message; }
        var completion = failure ?? $"{label} is now {(allowed ? "allowed" : "blocked")} for {DeviceName(deviceId)}.";
        await RefreshCoreAsync(cancellationToken, completion, keepFailure: failure is not null);
    }

    public async Task CreateWorkerAsync(CancellationToken cancellationToken)
    {
        if (SelectedRuntimeIndex < 0 || SelectedRuntimeIndex >= RuntimeChoices.Count) { Status = "Choose a permitted remote model or agent first."; return; }
        if (string.IsNullOrWhiteSpace(WorkerName)) { Status = "Give this team member a friendly name first."; return; }
        var choice = RuntimeChoices[SelectedRuntimeIndex];
        var specialties = WorkerSpecialties.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (choice.Kind == MeshWorkRuntimeKind.Model)
            await _mesh.ConfigureModelWorkerAsync(WorkerName, choice.DeviceId, choice.ProviderId!, choice.ModelName!, choice.DisplayName, WorkerRole, specialties, NewWorkerIsCoordinator, cancellationToken);
        else
            await _mesh.ConfigureAgentWorkerAsync(WorkerName, choice.DeviceId, choice.AgentId!.Value, choice.DisplayName, WorkerRole, specialties, NewWorkerIsCoordinator, cancellationToken);
        Status = $"{WorkerName.Trim()} joined the Mesh Work Mode team.";
        WorkerName = string.Empty; WorkerRole = string.Empty; WorkerSpecialties = string.Empty; NewWorkerIsCoordinator = false;
        await RefreshAsync(cancellationToken);
    }

    public async Task RemoveWorkerAsync(Guid workerId, CancellationToken cancellationToken)
    {
        await _mesh.RemoveWorkMemberAsync(workerId, cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    public async Task MakeCoordinatorAsync(Guid workerId, CancellationToken cancellationToken)
    {
        await _mesh.SetWorkCoordinatorAsync(workerId, cancellationToken);
        Status = "Coordinator updated.";
        await RefreshAsync(cancellationToken);
    }

    public void SelectDirectWorker(Guid workerId) { DirectWorkerId = workerId; Status = $"Direct chat with {DirectWorkerName}."; }

    public async Task SendDirectAsync(CancellationToken cancellationToken)
    {
        if (DirectWorkerId is not { } workerId || string.IsNullOrWhiteSpace(DirectMessage)) { Status = "Choose a worker and write a message first."; return; }
        var reply = await _mesh.SendWorkMessageAsync(workerId, DirectMessage, cancellationToken);
        Output = reply.Content; DirectMessage = string.Empty; Status = reply.Status == MeshWorkMessageStatus.Succeeded ? $"{DirectWorkerName} replied." : reply.Content;
        await RefreshAsync(cancellationToken);
    }

    public async Task SendTeamMessageAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(TeamMessage)) { Status = "Write a Team Room message first."; return; }
        var replies = await _mesh.PostSharedPoolAsync(TeamMessage, null, cancellationToken);
        Output = string.Join(Environment.NewLine + Environment.NewLine, replies.Select(reply => reply.Content));
        TeamMessage = string.Empty; Status = $"Team Room received {replies.Count} repl{(replies.Count == 1 ? "y" : "ies")}.";
        await RefreshAsync(cancellationToken);
    }

    public async Task RunCoordinatorCommandAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(CoordinatorCommand)) { Status = "Give the coordinator a command first."; return; }
        var result = await _mesh.ExecuteWorkCommandAsync(CoordinatorCommand, cancellationToken);
        Output = result.Message; CoordinatorCommand = string.Empty; Status = "Work Mode command completed.";
        await RefreshAsync(cancellationToken);
    }

    private Func<Func<CancellationToken, Task>, Task>? _runOriginal;
    private Func<bool>? _canAdmitOriginal;
    internal void BindOriginalPresentation(Func<Func<CancellationToken, Task>, Task> runOriginal, Func<bool> canAdmit)
    {
        ArgumentNullException.ThrowIfNull(runOriginal);
        if (_runOriginal is not null || _disposed) throw new InvalidOperationException("The Mesh view already has an original owner.");
        _runOriginal = runOriginal; _canAdmitOriginal = canAdmit;
    }
    private void OnMeshStateChanged()
    {
        if (_disposed || _runOriginal is null || _canAdmitOriginal?.Invoke() == false) return;
        // Admission and the dispatcher source belong to the real page before refresh starts.
        try { Observe(_runOriginal(RefreshAsync)); }
        catch (ObjectDisposedException) when (_disposed || _canAdmitOriginal?.Invoke() == false) { }
        static async void Observe(Task actual)
        { try { await actual; } catch { /* The page retains the original task. */ } }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source) target.Add(item);
    }

    private void NotifyPresentationChanged() => PresentationChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mesh.StateChanged -= OnMeshStateChanged;
        PresentationChanged = null;
    }
}

public sealed record MeshRuntimeChoiceViewModel(
    MeshWorkRuntimeKind Kind, Guid DeviceId, string DeviceName, string? ProviderId, string? ModelName, Guid? AgentId, string DisplayName)
{
    public string Label => $"{DeviceName} · {DisplayName} · {Kind}";
}
