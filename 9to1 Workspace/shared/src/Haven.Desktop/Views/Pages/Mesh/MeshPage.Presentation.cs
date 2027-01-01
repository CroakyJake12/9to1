using Avalonia.Threading;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Mesh;

public sealed partial class MeshPage
{
    private const int SynchronizationRowLimit = 12;

    internal static string IconFor(MeshDeviceClass kind) => kind switch
    {
        MeshDeviceClass.Laptop => "mesh-laptop",
        MeshDeviceClass.Phone => "mesh-phone",
        MeshDeviceClass.Tablet => "mesh-tablet",
        MeshDeviceClass.Desktop => "monitor",
        MeshDeviceClass.Tv => "mesh-tv",
        MeshDeviceClass.Headset => "mesh-headset",
        _ => "devices-network"
    };

    internal static MeshDeviceClass LocalIcon(MeshLocalIdentity device) =>
        OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid() && device.DeviceClass == MeshDeviceClass.Phone
            ? MeshDeviceClass.Desktop : device.DeviceClass;

    internal static string FormatStatusLabel(MeshPresenceSnapshot presence)
    {
        var connection = presence.Connection;
        var state = presence.Presence;
        return connection switch
        {
            MeshConnectionState.Connected => state switch
            {
                MeshPresenceState.Busy => "Connected · Busy",
                MeshPresenceState.Stale => "Connected · Status may be stale",
                MeshPresenceState.Offline => "Connected · Offline reported",
                _ => "Connected"
            },
            MeshConnectionState.Connecting => "Connecting…",
            MeshConnectionState.Reconnecting => "Reconnecting…",
            MeshConnectionState.Pairing => "Pairing…",
            MeshConnectionState.Failed => "Connection failed",
            _ => state == MeshPresenceState.Offline ? "Disconnected" : $"Disconnected · {state}"
        };
    }

    internal static string StatusIcon(MeshConnectionState connection) => connection switch
    {
        MeshConnectionState.Failed => "info",
        MeshConnectionState.Connecting or MeshConnectionState.Reconnecting or MeshConnectionState.Pairing => "clock",
        MeshConnectionState.Connected => "check-circle",
        _ => "devices-network"
    };

    internal static string FormatFingerprint(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return "unavailable";
        var trimmed = fingerprint.Trim();
        if (trimmed.Length <= 16) return trimmed;
        return string.Join(" ", Enumerable.Range(0, (trimmed.Length + 3) / 4)
            .Select(index => trimmed.Substring(index * 4, Math.Min(4, trimmed.Length - index * 4))));
    }

    internal static string FormatPlatform(CapabilityPlatform platform) => platform switch
    {
        CapabilityPlatform.Windows => "Windows",
        CapabilityPlatform.Android => "Android",
        CapabilityPlatform.Linux => "Linux",
        CapabilityPlatform.All => "Windows/Android",
        _ => "Unknown platform"
    };

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KiB";
        return $"{bytes / 1024d / 1024d:0.#} MiB";
    }

    private string PeerName(Guid deviceId) =>
        _viewModel.Devices.FirstOrDefault(device => device.Peer.DeviceId == deviceId)?.Peer.DisplayName
        ?? deviceId.ToString("N")[..8];

    private static string ShortHash(string hash) =>
        string.IsNullOrWhiteSpace(hash) ? "no content hash" : hash[..Math.Min(12, hash.Length)];

    private void OnViewModelPresentationChanged()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) PublishMeshSurface();
        else Dispatcher.UIThread.Post(() => { if (!_disposed) PublishMeshSurface(); });
    }

    private void PublishMeshSurface()
    {
        if (_disposed) return;
        var hasError = _viewModel.HasError;
        var showStatus = hasError || !_viewModel.ShowingSummary;
        _dialog.Set("SurfaceStatus", _viewModel.Status ?? string.Empty);
        _dialog.Set("ShowSurfaceStatus", showStatus && !string.IsNullOrWhiteSpace(_viewModel.Status));
        _dialog.Set("SurfaceHasError", hasError);
        _dialog.Set("SurfaceErrorMessage", string.IsNullOrWhiteSpace(_viewModel.ErrorMessage)
            ? "The last Mesh action did not complete." : _viewModel.ErrorMessage);
        _dialog.Set("SurfaceErrorDetail", _viewModel.HasLocalDevice
            ? "Existing device status remains available below. Retry to refresh the latest state."
            : "No Mesh state has loaded yet. Retry to start Mesh and load this device.");

        var unavailable = hasError && !_viewModel.HasLocalDevice;
        _dialog.Set("ShowUnavailableHint", unavailable);
        _dialog.Set("ShowDevicesSection", !unavailable);

        var tiles = new List<Dictionary<string, object?>>();
        if (!unavailable)
        {
            if (_viewModel.LocalDevice is { } local)
            {
                var linux = OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid();
                var platform = linux ? CapabilityPlatform.Linux : local.Platform;
                var kind = LocalIcon(local);
                var alias = _viewModel.DeviceLabels.FirstOrDefault(item =>
                    item.DeviceId == local.DeviceId && item.Fingerprint == local.PublicKeyFingerprint);
                var title = alias?.Name ?? local.DisplayName;
                var desc = $"This device · {FormatPlatform(platform)}";
                tiles.Add(new Dictionary<string, object?>
                {
                    ["id"] = local.DeviceId.ToString("D"),
                    ["icon"] = "icon:" + IconFor(alias?.Icon ?? kind),
                    ["title"] = title,
                    ["statusLabel"] = _viewModel.TransportRunning ? "Listening" : "Offline",
                    ["statusIcon"] = "icon:" + (_viewModel.TransportRunning ? "check-circle" : "info"),
                    ["description"] = $"{desc} · {local.DeviceId.ToString("N")[^6..]}",
                    ["accessibleName"] = $"Device options for {title} · {desc}"
                });
            }

            foreach (var device in _viewModel.Devices)
            {
                var peer = device.Peer;
                var alias = _viewModel.DeviceLabels.FirstOrDefault(item =>
                    item.DeviceId == peer.DeviceId && item.Fingerprint == peer.PublicKeyFingerprint);
                var title = alias?.Name ?? peer.DisplayName;
                var desc = FormatPlatform(peer.Platform) +
                    (device.Presence.LastSeenAt is { } seen ? $" · Last seen {seen.LocalDateTime:g}" : string.Empty);
                tiles.Add(new Dictionary<string, object?>
                {
                    ["id"] = peer.DeviceId.ToString("D"),
                    ["icon"] = "icon:" + IconFor(alias?.Icon ?? peer.DeviceClass),
                    ["title"] = title,
                    ["statusLabel"] = FormatStatusLabel(device.Presence),
                    ["statusIcon"] = "icon:" + StatusIcon(device.Presence.Connection),
                    ["description"] = $"{desc} · {peer.DeviceId.ToString("N")[^6..]}",
                    ["accessibleName"] = $"Device options for {title} · {desc}"
                });
            }
        }
        _dialog.Set("Devices", tiles.ToArray());
        _dialog.Set("ShowOfflineHint", !unavailable && _viewModel.LocalDevice is not null && !_viewModel.TransportRunning);

        var hasSync = _viewModel.SyncDeliveries.Count > 0 || _viewModel.PendingSyncs.Count > 0 || _viewModel.SyncConflicts.Count > 0;
        _dialog.Set("HasSyncActivity", !unavailable && hasSync);

        var conflictCount = _viewModel.SyncConflicts.Count;
        _dialog.Set("HasSyncConflicts", conflictCount > 0);
        _dialog.Set("SyncConflictsHeading", $"{conflictCount} unresolved conflict{(conflictCount == 1 ? string.Empty : "s")}");
        _dialog.Set("SyncConflicts", _viewModel.SyncConflicts.Take(SynchronizationRowLimit).Select((conflict, i) =>
            new Dictionary<string, object?>
            {
                ["key"] = $"conflict-{i}-{conflict.Incoming.Revision}",
                ["text"] = $"{_viewModel.SyncCategory(conflict.ResourceType)} · {PeerName(conflict.Incoming.OriginDeviceId)} · local revision {conflict.Current.Revision} ({ShortHash(conflict.Current.ContentHash)}) · incoming revision {conflict.Incoming.Revision} ({ShortHash(conflict.Incoming.ContentHash)}) · local copy unchanged"
            }).ToArray());
        _dialog.Set("HasSyncConflictsOverflow", conflictCount > SynchronizationRowLimit);
        _dialog.Set("SyncConflictsOverflow", $"Showing {SynchronizationRowLimit} of {conflictCount}. Resolve the rest through the owning app rather than from this list.");

        var pendingCount = _viewModel.PendingSyncs.Count;
        _dialog.Set("HasPendingSyncs", pendingCount > 0);
        _dialog.Set("PendingSyncsHeading", $"Waiting for {pendingCount} destination{(pendingCount == 1 ? string.Empty : "s")}");
        _dialog.Set("PendingSyncs", _viewModel.PendingSyncs.Take(SynchronizationRowLimit).Select((intent, i) =>
            new Dictionary<string, object?>
            {
                ["key"] = $"pending-{i}-{intent.PeerDeviceId:N}",
                ["text"] = $"{_viewModel.SyncCategory(intent.ResourceType)} · {PeerName(intent.PeerDeviceId)} · {intent.Detail}"
            }).ToArray());

        var deliveryCount = _viewModel.SyncDeliveries.Count;
        _dialog.Set("HasSyncDeliveries", deliveryCount > 0);
        _dialog.Set("SyncDeliveries", _viewModel.SyncDeliveries.Take(SynchronizationRowLimit).Select((delivery, i) =>
            new Dictionary<string, object?>
            {
                ["key"] = $"delivery-{i}-{delivery.PeerDeviceId:N}",
                ["text"] = $"{_viewModel.SyncCategory(delivery.ResourceType)} · {PeerName(delivery.PeerDeviceId)} · revision {delivery.Revision} · {delivery.State} · {delivery.UpdatedAt.LocalDateTime:t} · {delivery.Detail}"
            }).ToArray());
        _dialog.Set("HasSyncDeliveriesOverflow", deliveryCount > SynchronizationRowLimit);
        _dialog.Set("SyncDeliveriesOverflow", $"Showing the most recent {SynchronizationRowLimit} of {deliveryCount} results.");

        var hasTransfers = _viewModel.ReceivedClipboards.Count > 0 || _viewModel.ReceivedFiles.Count > 0;
        _dialog.Set("HasTransfers", !unavailable && hasTransfers);
        _dialog.Set("ClipboardTransfers", _viewModel.ReceivedClipboards.Take(5).Select(clipboard =>
        {
            var preview = clipboard.Text.ReplaceLineEndings(" ").Trim();
            if (preview.Length > 180) preview = preview[..180] + "…";
            return new Dictionary<string, object?>
            {
                ["id"] = clipboard.TransferId.ToString("D"),
                ["heading"] = "Clipboard from " + clipboard.SourceDeviceName,
                ["preview"] = string.IsNullOrWhiteSpace(preview) ? "Empty clipboard text" : preview,
                ["received"] = $"Received {clipboard.ReceivedAt.LocalDateTime:g} · not applied automatically"
            };
        }).ToArray());
        _dialog.Set("FileTransfers", _viewModel.ReceivedFiles.Take(5).Select(file =>
            new Dictionary<string, object?>
            {
                ["id"] = file.TransferId.ToString("D"),
                ["name"] = file.FileName,
                ["summary"] = $"From {file.SourceDeviceName} · {FormatBytes(file.Length)} · SHA-256 verified",
                ["savedPath"] = "Saved in 9to1's controlled Mesh inbox: " + file.SavedPath
            }).ToArray());
    }
}
