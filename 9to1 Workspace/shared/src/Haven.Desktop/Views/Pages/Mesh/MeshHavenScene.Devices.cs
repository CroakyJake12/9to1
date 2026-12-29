using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using Container = Haven.UI.Components.Container;

namespace Haven.Desktop.Views.Pages.Mesh;

internal sealed partial class MeshHavenScene
{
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

    private Container DeviceTile(Guid id, string fingerprint, string name, MeshDeviceClass kind, string description, Container status)
    {
        var tile = Card("Mesh.Tile." + id.ToString("N"));
        Set(tile, HavenProperties.Width, HavenLength.Px(346));
        Set(tile, HavenProperties.MaxWidth, HavenLength.Percent(100));
        Set(tile, HavenProperties.Gap, HavenLength.Px(16));
        var alias = _viewModel.DeviceLabels.FirstOrDefault(item => item.DeviceId == id && item.Fingerprint == fingerprint);
        var title = alias?.Name ?? name;
        var icon = new Haven.UI.Components.Icon { Key = IconFor(alias?.Icon ?? kind) };
        Set(icon, HavenProperties.Width, HavenLength.Px(44));
        Set(icon, HavenProperties.Height, HavenLength.Px(44));
        Set(icon, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        Set(icon, HavenProperties.Foreground, "TextSecondary");
        tile.Add(icon);
        var row = Row("1fr Auto");
        row.Add(Heading(title, TextLevel.H2));
        Set(status, HavenProperties.Column, 1);
        row.Add(status);
        tile.Add(row);
        tile.Add(Muted($"{description} · {id.ToString("N")[^6..]}"));
        Set(tile, HavenProperties.Cursor, HavenCursor.Pointer);
        tile.Accessibility.Role = HavenAccessibleRole.Button;
        tile.Accessibility.Focusable = true;
        tile.Accessibility.AccessibleName = $"Device options for {title} · {description}";
        tile.Invoked += (_, _) => OpenOptions?.Invoke(id);
        var more = Row("1fr Auto");
        more.Add(Heading("Device options", TextLevel.H4));
        var arrow = new Haven.UI.Components.Icon { Key = "arrow-right" };
        Set(arrow, HavenProperties.Column, 1);
        Set(arrow, HavenProperties.Width, HavenLength.Px(16));
        Set(arrow, HavenProperties.Height, HavenLength.Px(16));
        more.Add(arrow);
        tile.Add(more);
        return tile;
    }

    private void BuildDevicesContent(Container parent)
    {
        var tiles = new Container { Name = "Mesh.Devices", Layout = HavenLayout.Wrap };
        Set(tiles, HavenProperties.Width, HavenLength.Percent(100));
        Set(tiles, HavenProperties.Gap, HavenLength.Px(18));
        parent.Add(tiles);
        if (_viewModel.LocalDevice is { } local)
        {
            var linux = OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid();
            var platform = linux ? CapabilityPlatform.Linux : local.Platform;
            var kind = LocalIcon(local);
            tiles.Add(DeviceTile(local.DeviceId, local.PublicKeyFingerprint, local.DisplayName, kind,
                $"This device · {FormatDeviceClass(kind)} · {FormatPlatform(platform)}",
                Pill(_viewModel.TransportRunning ? "Listening" : "Offline",
                    _viewModel.TransportRunning ? "check-circle" : "warning",
                    _viewModel.TransportRunning ? "HavenSuccessBrush" : "TextSecondary")));
            if (!_viewModel.TransportRunning)
                parent.Add(Muted("Mesh is offline. Refresh before pairing or connecting."));
        }
        foreach (var device in _viewModel.Devices)
        {
            var peer = device.Peer;
            var connection = device.Presence.Connection;
            tiles.Add(DeviceTile(peer.DeviceId, peer.PublicKeyFingerprint, peer.DisplayName, peer.DeviceClass,
                FormatPlatform(peer.Platform) + (device.Presence.LastSeenAt is { } seen ? $" · Last seen {seen.LocalDateTime:g}" : ""),
                Pill(FormatStatusLabel(device.Presence), StatusIcon(connection), StatusToken(connection))));
        }
        BuildSynchronizationContent(parent);
        BuildTransferHistory(parent);
    }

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

    private static string StatusToken(MeshConnectionState connection) => connection switch
    {
        MeshConnectionState.Failed => "Danger",
        MeshConnectionState.Connecting or MeshConnectionState.Reconnecting or MeshConnectionState.Pairing => "Warning",
        MeshConnectionState.Connected => "HavenSuccessBrush",
        _ => "TextSecondary"
    };

    private static string StatusIcon(MeshConnectionState connection) => connection switch
    {
        MeshConnectionState.Failed => "warning",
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

    private static string FormatDeviceClass(MeshDeviceClass deviceClass) => deviceClass switch
    {
        MeshDeviceClass.Tv => "TV",
        _ => deviceClass.ToString()
    };

}
