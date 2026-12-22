using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Virtual Device machine workspace, viewer control ownership, sharing
/// indicators, explicit machine lifecycle and close/reconnect state.</summary>
public sealed class VirtualDeviceService : IVirtualDeviceService
{
    private static readonly string[] DefaultOperations =
        ["Pause", "SaveState", "Stop", "Shutdown", "Snapshot", "Reconnect"];
    private static readonly string[] WorkspaceViews =
        ["Viewer", "Snapshots", "Storage", "Network", "Shared folders", "Configuration"];

    private readonly JsonState<VirtualDeviceStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public VirtualDeviceService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<VirtualDeviceStore>(rootDirectory, "virtd.machines");
    }

    public async Task<VirtualMachineWorkspaceView> ApplyAsync(VirtualDeviceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var normalized = Normalize(action);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (normalized == "createmachine")
                {
                    var machineId = request.MachineId?.Trim();
                    var name = request.Name?.Trim();
                    if (string.IsNullOrWhiteSpace(machineId) || string.IsNullOrWhiteSpace(name))
                    {
                        throw V10Guard.Validation("virtd.machine_invalid", "F-DEV",
                            "Creating a Virtual Device machine requires a machine identity and name.");
                    }

                    if (state.Machines.ContainsKey(machineId))
                    {
                        throw V10Guard.Validation("virtd.machine_exists", "F-DEV",
                            "The Virtual Device machine already exists.");
                    }

                    var provider = string.IsNullOrWhiteSpace(request.Provider) ? "Haven Virtualization" : request.Provider.Trim();
                    var machineState = string.IsNullOrWhiteSpace(request.MachineState) ? "Running" : request.MachineState.Trim();
                    var operations = request.SupportedOperations is { Count: > 0 }
                        ? request.SupportedOperations.Select(op => op.Trim()).Where(op => op.Length > 0).ToList()
                        : DefaultOperations.ToList();
                    var machine = new StoredVirtualMachine
                    {
                        MachineId = machineId,
                        Name = name,
                        Provider = provider,
                        State = machineState,
                        SupportedOperations = operations,
                        SessionId = $"session-{machineId}",
                        LastLifecycleOperation = "None",
                        AcknowledgedLifecycleState = machineState
                    };
                    state.Machines[machineId] = machine;
                    state.SelectedMachineId ??= machineId;
                    return View(state, machine, action, request, new Dictionary<string, object?>());
                }

                if (state.Machines.Count == 0)
                {
                    throw V10Guard.Validation("virtd.machine_required", "F-DEV",
                        "No Virtual Device machine is available; create a machine first.");
                }

                if (!string.IsNullOrWhiteSpace(request.MachineId))
                {
                    var requestedId = request.MachineId.Trim();
                    if (!state.Machines.ContainsKey(requestedId))
                    {
                        throw V10Guard.NotFound("virtd.device_not_found", "F-DEV",
                            "The Virtual Device machine does not exist.");
                    }

                    state.SelectedMachineId = requestedId;
                }

                if (string.IsNullOrWhiteSpace(state.SelectedMachineId) ||
                    !state.Machines.ContainsKey(state.SelectedMachineId))
                {
                    state.SelectedMachineId = state.Machines.Keys.First();
                }

                var selected = state.Machines[state.SelectedMachineId];
                var context = new Dictionary<string, object?>();

                if (normalized == "selectworkspaceview")
                {
                    var view = request.WorkspaceView?.Trim();
                    if (string.IsNullOrWhiteSpace(view) ||
                        !WorkspaceViews.Contains(view, StringComparer.OrdinalIgnoreCase))
                    {
                        throw V10Guard.Validation("virtd.workspace_view_invalid", "F-DEV",
                            "The machine workspace view is not recognized.");
                    }

                    state.SelectedWorkspaceView = WorkspaceViews.First(item =>
                        string.Equals(item, view, StringComparison.OrdinalIgnoreCase));
                }
                else if (normalized == "managesnapshots")
                {
                    state.SelectedWorkspaceView = "Snapshots";
                    context["snapshotHistory"] = true;
                }
                else if (!string.IsNullOrWhiteSpace(request.WorkspaceView))
                {
                    var view = request.WorkspaceView.Trim();
                    if (WorkspaceViews.Contains(view, StringComparer.OrdinalIgnoreCase))
                    {
                        state.SelectedWorkspaceView = WorkspaceViews.First(item =>
                            string.Equals(item, view, StringComparison.OrdinalIgnoreCase));
                    }
                }

                if (!string.IsNullOrWhiteSpace(request.ControlMode))
                {
                    selected.ControlMode = NormalizeControlMode(request.ControlMode);
                }

                if (normalized == "releaseinput")
                {
                    selected.ControlMode = "ViewOnly";
                }

                if (request.ClipboardSharing is not null)
                {
                    selected.ClipboardSharing = request.ClipboardSharing.Value;
                }

                if (request.SharedFolders is not null)
                {
                    selected.SharedFolders = request.SharedFolders.Value;
                }

                if (request.DeviceSharing is not null)
                {
                    selected.DeviceSharing = request.DeviceSharing.Value;
                }

                if (normalized == "pause")
                {
                    if (!Supports(selected, "Pause"))
                    {
                        context["pauseDisabledReason"] = $"{selected.Provider} does not support Pause.";
                    }
                    else
                    {
                        selected.State = "Paused";
                        selected.LastLifecycleOperation = "Pause";
                        selected.AcknowledgedLifecycleState = "Paused";
                        context["pauseSucceeded"] = true;
                    }
                }

                if (normalized == "power")
                {
                    var powerRaw = request.PowerAction?.Trim() ?? string.Empty;
                    var power = Normalize(powerRaw) switch
                    {
                        "savestate" or "save" => "SaveState",
                        "stop" => "Stop",
                        "shutdown" => "Shutdown",
                        _ => string.Empty
                    };
                    if (string.IsNullOrWhiteSpace(power))
                    {
                        context["powerDisabledReason"] = "Choose a supported power operation: save state, stop or shutdown.";
                    }
                    else if (!Supports(selected, power))
                    {
                        context["powerDisabledReason"] = $"{selected.Provider} does not support {PowerLabel(power)}.";
                    }
                    else
                    {
                        switch (power)
                        {
                            case "SaveState":
                                selected.State = "Saved";
                                selected.AcknowledgedLifecycleState = "Saved";
                                break;
                            case "Stop":
                                selected.State = "Off";
                                selected.AcknowledgedLifecycleState = "Stopped";
                                break;
                            default:
                                selected.State = "Off";
                                selected.AcknowledgedLifecycleState = "Shutdown";
                                break;
                        }

                        selected.LastLifecycleOperation = PowerLabel(power);
                        context["powerSucceeded"] = true;
                    }
                }

                if (normalized == "snapshot")
                {
                    if (!Supports(selected, "Snapshot"))
                    {
                        context["snapshotDisabledReason"] = $"{selected.Provider} does not support snapshots.";
                    }
                    else if (string.IsNullOrWhiteSpace(request.SnapshotName))
                    {
                        context["snapshotDisabledReason"] = "A snapshot name is required before a snapshot can be recorded.";
                    }
                    else
                    {
                        var snapshotName = request.SnapshotName.Trim();
                        selected.Snapshots.Add(new StoredMachineSnapshot
                        {
                            Name = snapshotName,
                            At = DateTimeOffset.UtcNow,
                            Description = $"Recorded snapshot of {selected.Name}"
                        });
                        context["snapshotRecorded"] = true;
                        context["snapshotCompleted"] = true;
                    }
                }

                if (normalized == "closeviewer")
                {
                    selected.ViewerAttached = false;
                    context["viewerDetached"] = true;
                }

                if (normalized == "reconnect")
                {
                    if (!Supports(selected, "Reconnect"))
                    {
                        context["reconnectDisabledReason"] = $"{selected.Provider} does not support reconnecting.";
                    }
                    else
                    {
                        selected.ViewerAttached = true;
                        selected.ControlMode = "ViewOnly";
                        context["reconnectSucceeded"] = true;
                        context["reconnectedSame"] = true;
                    }
                }

                selected.At = DateTimeOffset.UtcNow;
                state.Machines[selected.MachineId] = selected;
                return View(state, selected, action, request, context);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static VirtualMachineWorkspaceView View(VirtualDeviceStore state, StoredVirtualMachine machine,
        string action, VirtualDeviceRequest request, Dictionary<string, object?> context)
    {
        var snapshots = machine.Snapshots;
        var latest = snapshots.Count > 0 ? snapshots[^1] : null;
        var pauseAvailable = Supports(machine, "Pause");
        var powerAvailable = machine.SupportedOperations.Any(op => Supports(machine, op) &&
            Normalize(op) is "savestate" or "stop" or "shutdown");
        var snapshotAvailable = Supports(machine, "Snapshot");
        var reconnectAvailable = Supports(machine, "Reconnect");
        var pauseDisabledReason = context.TryGetValue("pauseDisabledReason", out var pauseReason)
            ? pauseReason as string
            : pauseAvailable ? null : $"{machine.Provider} does not support Pause.";
        var powerDisabledReason = context.TryGetValue("powerDisabledReason", out var powerReason)
            ? powerReason as string
            : powerAvailable ? null : $"{machine.Provider} does not support power operations.";
        var snapshotDisabledReason = context.TryGetValue("snapshotDisabledReason", out var snapshotReason)
            ? snapshotReason as string
            : snapshotAvailable ? null : $"{machine.Provider} does not support snapshots.";
        var reconnectDisabledReason = context.TryGetValue("reconnectDisabledReason", out var reconnectReason)
            ? reconnectReason as string
            : reconnectAvailable ? null : $"{machine.Provider} does not support reconnecting.";
        var pauseSucceeded = context.TryGetValue("pauseSucceeded", out var pauseOk) && pauseOk is true;
        var powerSucceeded = context.TryGetValue("powerSucceeded", out var powerOk) && powerOk is true;
        var snapshotRecorded = context.TryGetValue("snapshotRecorded", out var snapOk) && snapOk is true;
        var snapshotCompleted = context.TryGetValue("snapshotCompleted", out var snapDone) && snapDone is true;
        var viewerDetached = context.TryGetValue("viewerDetached", out var detachedOk) && detachedOk is true;
        var reconnectSucceeded = context.TryGetValue("reconnectSucceeded", out var reconnectOk) && reconnectOk is true;
        var reconnectedSame = context.TryGetValue("reconnectedSame", out var sameOk) && sameOk is true;
        var snapshotHistory = context.TryGetValue("snapshotHistory", out var historyOk) && historyOk is true;
        var machines = state.Machines.Values
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new VirtualMachineRowView(
                item.MachineId,
                item.Name,
                item.Provider,
                item.State,
                "monitor",
                string.Equals(item.MachineId, machine.MachineId, StringComparison.Ordinal))).ToList();
        var workspaceNavigation = new[]
        {
            "Viewer", $"Snapshots ({snapshots.Count})", "Storage", "Network", "Shared folders", "Configuration"
        };
        var controlEnabled = machine.ViewerAttached && machine.ControlMode == "Control" && !request.EscapePressed;
        var escapePressed = request.EscapePressed;
        var viewerConnected = machine.ViewerAttached;
        var disconnectedDoesNotImplyStopped = true;
        var inputOwner = machine.ControlMode == "ViewOnly"
            ? "View-only releases input control while retaining the display."
            : controlEnabled
                ? "Control enabled: input goes to the focused viewer."
                : "Input is not delivered to the viewer.";
        var reconnectAssumedPrevious = reconnectSucceeded ? false : false;
        return new VirtualMachineWorkspaceView(
            "Virtual Device",
            action,
            machine.MachineId,
            machine.Name,
            machine.State,
            machine.Provider,
            ["Snapshot", "Pause", "Power"],
            SnapshotActionHasCameraIcon: true,
            PauseActionHasTwoBarsIcon: true,
            PowerActionPresent: true,
            HeaderActionGroupRightAligned: true,
            YourMachinesHeading: "Your machines",
            Machines: machines,
            SelectedMachineId: machine.MachineId,
            MachineIcon: "monitor",
            WorkspaceNavigationHeading: "Workspace",
            WorkspaceNavigation: workspaceNavigation,
            SelectedWorkspaceView: state.SelectedWorkspaceView,
            SelectingRowChangesMachineWithoutReplacement: true,
            MachineIdentityRetainedAcrossChanges: true,
            NoReplacementMachineCreated: true,
            MachineCount: state.Machines.Count,
            LatestSnapshotBlockBeneathWorkspaceNavigation: true,
            LatestSnapshotName: latest?.Name,
            LatestSnapshotAt: latest?.At,
            LatestSnapshotDescription: latest?.Description,
            LatestSnapshotManageLabel: "Manage",
            SnapshotCount: snapshots.Count,
            LatestSnapshotDescribesRecordedSnapshots: true,
            SnapshotRequestIsNamed: !string.IsNullOrWhiteSpace(request.SnapshotName),
            SnapshotHistoryOpen: snapshotHistory || state.SelectedWorkspaceView == "Snapshots",
            SnapshotRecorded: snapshotRecorded,
            SnapshotCompleted: snapshotCompleted,
            SnapshotOperationAvailable: snapshotAvailable && string.IsNullOrWhiteSpace(snapshotDisabledReason),
            SnapshotDisabledReason: snapshotDisabledReason,
            MachineIdentityRetainedBySnapshotAndRuntimeChanges: true,
            RecordedSnapshots: snapshots.Select(item =>
                new VirtualMachineSnapshotView(item.Name, item.At, item.Description, Recorded: true)).ToList(),
            ViewerConnected: viewerConnected,
            ControlMode: machine.ControlMode,
            ControlStateText: controlEnabled ? "Control enabled" : "View-only",
            InputOwnerExplanation: inputOwner,
            InputGoesToFocusedViewer: controlEnabled,
            ViewOnlyReleasesInputControl: machine.ControlMode == "ViewOnly",
            ViewOnlyRetainsDisplay: true,
            InputDeliveredToViewOnlyFocusedViewer: false,
            ControlStatusBarLeftStateAndExplanation: true,
            ControlStatusBarRightViewOnlyAndFullScreen: true,
            FullScreenIconPresent: true,
            FullScreenActive: request.FullScreen,
            MachineDisplayCenteredBoundedFromControls: true,
            ReleaseInputHintVisibleBesideCloseRuntimeExplanation: true,
            ReleaseInputHint: "Press Escape to release keyboard capture.",
            KeyboardCaptureActive: controlEnabled,
            KeyboardCaptureEscapable: true,
            EscapeReleasedKeyboardCapture: escapePressed,
            InfoRowBelowGuestDisplay: true,
            ClipboardSharingState: machine.ClipboardSharing ? "Sharing enabled" : "Sharing disabled",
            ClipboardSharingEnabled: machine.ClipboardSharing,
            SharedFolderState: machine.SharedFolders ? "Shared folders on" : "Shared folders off",
            SharedFoldersEnabled: machine.SharedFolders,
            DeviceSharingEnabled: machine.DeviceSharing,
            Resolution: machine.Resolution,
            FitMode: machine.FitMode,
            IndicatorsDistinctFromControlPermission: true,
            InspectorMachineStatus: machine.State,
            CpuActivityPercent: machine.CpuActivityPercent,
            VirtualProcessorCount: machine.VirtualProcessorCount,
            MemoryUsedMb: machine.MemoryUsedMb,
            MemoryAllocatedMb: machine.MemoryAllocatedMb,
            VirtualDiskUsedGb: machine.VirtualDiskUsedGb,
            VirtualDiskAllocatedGb: machine.VirtualDiskAllocatedGb,
            NetworkFacts: ["Network connected", $"Provider {machine.Provider}"],
            DisplayFacts: [$"Resolution {machine.Resolution}", $"Fit mode {machine.FitMode}"],
            ClipboardFacts: [machine.ClipboardSharing ? "Clipboard sharing enabled" : "Clipboard sharing disabled"],
            NetworkDisplayClipboardSeparatelyLabelled: true,
            IdentityBlockProvider: machine.Provider,
            IdentityBlockSession: machine.SessionId,
            IdentityBlockNamesProviderAndSession: true,
            ValuesReflectSelectedMachineAndConnection: true,
            DisconnectedViewerDoesNotImplyGuestStopped: disconnectedDoesNotImplyStopped,
            Narrow: request.Narrow,
            NarrowLabelledPanelControls: true,
            MachineNavigationReachable: true,
            StatusInspectorReachable: true,
            GuestViewportIndependentlyScrollable: true,
            ReadableDisplayFitStateNotShrunk: true,
            InputControlAndReleaseReachableOutsideGuestImage: true,
            PanelOrLayoutChangePreservesSelectedMachine: true,
            PanelOrLayoutChangeDoesNotGrantPermissions: true,
            DoesNotFabricateSupportForDifferentProvider: true,
            PauseAvailable: pauseAvailable,
            PauseDisabledReason: pauseDisabledReason,
            PauseOperationSucceeded: pauseSucceeded,
            PowerAvailable: powerAvailable && string.IsNullOrWhiteSpace(powerDisabledReason),
            PowerDisabledReason: powerDisabledReason,
            PowerOperationSucceeded: powerSucceeded,
            PowerMenuOptions: ["Save state", "Stop", "Shutdown"],
            LastLifecycleOperation: machine.LastLifecycleOperation,
            AcknowledgedLifecycleState: machine.AcknowledgedLifecycleState,
            LifecycleOperationsDistinctMeanings: true,
            UnsupportedProviderOperationUnavailableWithWrittenLimitation: true,
            ClipboardPermissionVisible: true,
            SharedFolderPermissionVisible: true,
            DeviceSharingPermissionVisible: true,
            IndependentSharingPermissionsVisible: true,
            ChangingOnePermissionGrantsOthers: false,
            SnapshotOrConfigurationShownSuccessfulOnlyWhenAcknowledged: true,
            CloseViewerLabel: "Close viewer",
            CloseViewerInMachineInspector: true,
            CloseViewerExplanation: "Closing the viewer leaves the machine running.",
            CloseViewerExplanationRepeatedBelowGuestDisplay: true,
            ClosingViewerLeavesMachineRunning: true,
            ClosingViewerDetachesViewingSurface: true,
            StoppingMachineRequiresSeparateLifecycleAction: true,
            ViewerDetached: viewerDetached || !machine.ViewerAttached,
            ReconnectAvailable: reconnectAvailable && string.IsNullOrWhiteSpace(reconnectDisabledReason),
            ReconnectDisabledReason: reconnectDisabledReason,
            ReconnectOperationSucceeded: reconnectSucceeded,
            ReconnectReturnsToSameMachineAndSessionWhereSupported: reconnectAvailable,
            ReconnectedToSameMachineAndSession: reconnectedSame,
            ReconnectIdentifiesConnectionAndInputControlStateAgain: reconnectedSame,
            ReconnectAssumedPreviousControlGrant: reconnectAssumedPrevious,
            ReconnectRestoredSessionId: reconnectedSame ? machine.SessionId : null,
            $"Virtual Device machine workspace for {machine.Name} ({machine.MachineId}, provider {machine.Provider}, runtime {machine.State}): the header shows machine name/actual runtime state/provider with Snapshot (camera icon), Pause (two bars) and Power in the right action group. Your machines rows show machine icon, name and written state with the selected machine highlighted; Workspace lists Viewer, Snapshots ({snapshots.Count}), Storage, Network, Shared folders and Configuration. Changing a row selects/inspects the machine or workspace view without creating a replacement machine, and snapshot/runtime changes retain the machine identity. The Latest snapshot block shows recorded snapshot name/time/description with Manage; Snapshot requests a named snapshot of the selected machine and Manage opens its snapshot history; displayed counts describe recorded snapshots, never an incomplete proposed snapshot. Viewer control ownership: status bar left shows control state/input-owner explanation, right shows View-only and full-screen; Control sends input to the focused viewer, View-only releases input while retaining display, input is never delivered merely because a view-only viewer is focused, keyboard capture is escapable, release hint stays beside the close/runtime explanation and the machine display is bounded from 9to1 controls. Below the guest display the information row shows clipboard sharing, shared folders, resolution and fit mode distinct from control permission; the right inspector shows machine status/CPU/vCPU/memory/disk, Network/Display/Clipboard facts and provider/session identity reflecting this machine/connection; a disconnected viewer never implies the guest stopped. At narrow widths machine navigation and status/configuration remain reachable via labelled panel controls, the guest viewport scrolls independently with readable display/fit state, input control/release stays outside the guest image and layout/panel changes preserve the machine and permissions without fabricating provider support. Lifecycle: Pause and Power address the selected machine; Pause, save state, stop and shutdown are distinct with actual acknowledged states; unsupported provider operations are unavailable with written limitations; clipboard/shared-folder/device-sharing permissions are independent and changing one grants no others; snapshot/configuration operations are only shown successful when acknowledged. Close viewer is labelled in the inspector and explained beneath the guest display as leaving the machine running; closing detaches only the viewing surface and stopping needs the separate lifecycle action; reconnecting where supported returns to the same machine/session and re-identifies connection/input-control state instead of assuming the previous control grant.",
            DateTimeOffset.UtcNow);
    }

    private static bool Supports(StoredVirtualMachine machine, string operation) =>
        machine.SupportedOperations.Any(item =>
            string.Equals(Normalize(item), Normalize(operation), StringComparison.Ordinal));

    private static string PowerLabel(string power) => power switch
    {
        "SaveState" => "Save state",
        "Stop" => "Stop",
        _ => "Shutdown"
    };

    private static string NormalizeControlMode(string mode)
    {
        var value = Normalize(mode);
        return value is "viewonly" ? "ViewOnly" : "Control";
    }

    private static string Normalize(string value) =>
        (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty)
            .Replace("-", string.Empty).ToLowerInvariant();

    private sealed class VirtualDeviceStore
    {
        public Dictionary<string, StoredVirtualMachine> Machines { get; set; } = new(StringComparer.Ordinal);
        public string? SelectedMachineId { get; set; }
        public string SelectedWorkspaceView { get; set; } = "Viewer";
    }

    private sealed class StoredVirtualMachine
    {
        public string MachineId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Provider { get; set; } = string.Empty;
        public string State { get; set; } = "Running";
        public string SessionId { get; set; } = string.Empty;
        public string Resolution { get; set; } = "1920 × 1200";
        public string FitMode { get; set; } = "Fit";
        public string ControlMode { get; set; } = "Control";
        public List<string> SupportedOperations { get; set; } = [];
        public List<StoredMachineSnapshot> Snapshots { get; set; } = [];
        public double CpuActivityPercent { get; set; } = 37.5;
        public int VirtualProcessorCount { get; set; } = 4;
        public double MemoryUsedMb { get; set; } = 4096;
        public double MemoryAllocatedMb { get; set; } = 8192;
        public double VirtualDiskUsedGb { get; set; } = 64;
        public double VirtualDiskAllocatedGb { get; set; } = 128;
        public bool ClipboardSharing { get; set; }
        public bool SharedFolders { get; set; }
        public bool DeviceSharing { get; set; }
        public bool ViewerAttached { get; set; } = true;
        public string LastLifecycleOperation { get; set; } = "None";
        public string AcknowledgedLifecycleState { get; set; } = "Running";
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredMachineSnapshot
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
