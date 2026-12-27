using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using Container = Haven.UI.Components.Container;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Mesh;

internal sealed partial class MeshHavenScene
{
    internal event Action? CopyPairingOfferRequested;
    internal event Action? PastePairingOfferRequested;
    private Guid? _pendingRevokeDeviceId;

    private bool _pairing;
    private Guid? _details;

    private Container DeviceTile(Guid id, string name, MeshDeviceClass kind, string description, Container status)
    {
        var tile = Card("Mesh.Tile." + id.ToString("N"));
        Set(tile, HavenProperties.Width, HavenLength.Px(346));
        Set(tile, HavenProperties.MaxWidth, HavenLength.Percent(100));
        Set(tile, HavenProperties.Gap, HavenLength.Px(16));
        var icon = new Haven.UI.Components.Icon { Key = kind switch
        {
            MeshDeviceClass.Laptop => "mesh-laptop",
            MeshDeviceClass.Phone => "mesh-phone",
            MeshDeviceClass.Tablet => "mesh-tablet",
            MeshDeviceClass.Desktop or MeshDeviceClass.Tv => "monitor",
            _ => "devices-network"
        }};
        Set(icon, HavenProperties.Width, HavenLength.Px(44));
        Set(icon, HavenProperties.Height, HavenLength.Px(44));
        Set(icon, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        Set(icon, HavenProperties.Foreground, "TextSecondary");
        tile.Add(icon);
        var row = Row("1fr Auto");
        row.Add(Heading(name, TextLevel.H2));
        Set(status, HavenProperties.Column, 1);
        row.Add(status);
        tile.Add(row);
        tile.Add(Muted(description));
        var more = Button("Mesh.Details." + id.ToString("N"), _details == id ? "Hide details" : "Device details",
            ButtonVariant.Secondary, _details == id ? "close" : "arrow-right");
        more.Accessibility.AccessibleName = more.Content + " · " + name;
        more.Invoked += (_, _) => { _details = _details == id ? null : id; _pendingRevokeDeviceId = null; Render(); };
        tile.Add(ActionRow("Mesh.Actions." + id.ToString("N"), more));
        return tile;
    }

    private void BuildDevicesContent(Container parent)
    {
        if (_pendingRevokeDeviceId is { } pending && !_viewModel.Devices.Any(device => device.Peer.DeviceId == pending))
            _pendingRevokeDeviceId = null;
        if (_pairing) BuildPairing(parent);
        var tiles = new Container { Name = "Mesh.Devices", Layout = HavenLayout.Wrap };
        Set(tiles, HavenProperties.Width, HavenLength.Percent(100));
        Set(tiles, HavenProperties.Gap, HavenLength.Px(18));
        parent.Add(tiles);
        if (_viewModel.LocalDevice is { } local)
        {
            var linux = OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid();
            var platform = linux ? CapabilityPlatform.Linux : local.Platform;
            var kind = linux && local.DeviceClass == MeshDeviceClass.Phone ? MeshDeviceClass.Desktop : local.DeviceClass;
            tiles.Add(DeviceTile(local.DeviceId, local.DisplayName, kind,
                $"This device · {FormatDeviceClass(kind)} · {FormatPlatform(platform)}",
                Pill(_viewModel.TransportRunning ? "Listening" : "Offline",
                    _viewModel.TransportRunning ? "check-circle" : "warning",
                    _viewModel.TransportRunning ? "HavenSuccessBrush" : "TextSecondary")));
            if (_details == local.DeviceId || _pairing)
            {
                var localCard = Card("Mesh.LocalDevice");
                localCard.Add(Heading(local.DisplayName));
                localCard.Add(FingerprintLine("Your device fingerprint", local.PublicKeyFingerprint));
                localCard.Add(Caption("Check this fingerprint on the other device before pairing."));
                parent.Add(localCard);
            }
            if (!_viewModel.TransportRunning)
                parent.Add(Muted("Mesh is offline. Refresh before pairing or connecting."));
        }
        foreach (var device in _viewModel.Devices)
        {
            var peer = device.Peer;
            var connection = device.Presence.Connection;
            tiles.Add(DeviceTile(peer.DeviceId, peer.DisplayName, peer.DeviceClass,
                device.Presence.LastSeenAt is { } seen ? $"Last seen {seen.LocalDateTime:g}" : FormatPlatform(peer.Platform),
                Pill(FormatStatusLabel(device.Presence), StatusIcon(connection), StatusToken(connection))));
            if (_details == peer.DeviceId) parent.Add(BuildDeviceCard(device));
        }
        BuildSynchronizationContent(parent);
        BuildTransferHistory(parent);
    }

    private void BuildPairing(Container parent)
    {
        var pairing = Card("Mesh.Devices.Pairing");
        var pairingHead = Row();
        pairingHead.Add(IconTile("link", 30, "Surface", "AccentSecondary"));
        var pairingCopy = new Container { Layout = HavenLayout.Vertical };
        Set(pairingCopy, HavenProperties.Column, 1);
        Set(pairingCopy, HavenProperties.Gap, HavenLength.Px(2));
        pairingCopy.Add(Heading("Pair a device", TextLevel.H2));
        pairingCopy.Add(Muted("Use the same private network. Offers expire after five minutes."));
        pairingHead.Add(pairingCopy);
        pairing.Add(pairingHead);

        pairing.Add(Heading("Create an offer on this device", TextLevel.H4));
        var generate = Button("Mesh.Pairing.Generate", _viewModel.HasPairingOffer ? "Create new offer" : "Create offer", ButtonVariant.Primary, "plus");
        generate.Accessibility.AccessibleName = "Create a pairing offer for another device";
        generate.Invoked += async (_, _) => await RunAndRenderAsync(token => _viewModel.CreatePairingOfferAsync(token));
        var copyOffer = Button("Mesh.Pairing.CopyOffer", "Copy offer", ButtonVariant.Secondary, "copy");
        copyOffer.Accessibility.AccessibleName = "Copy this device's pairing offer";
        Set(copyOffer, HavenProperties.Enabled, _viewModel.HasPairingOffer);
        copyOffer.Invoked += (_, _) => { if (_viewModel.HasPairingOffer) CopyPairingOfferRequested?.Invoke(); };
        pairing.Add(ActionRow("Mesh.Pairing.GenerateActions", generate, copyOffer));

        if (_viewModel.ActivePairingOffer is { } offer && _viewModel.HasPairingOffer)
        {
            var active = new Container { Name = "Mesh.Pairing.ActiveOffer", Layout = HavenLayout.Grid, Columns = "Auto 1fr", Rows = "auto" };
            Set(active, HavenProperties.Width, HavenLength.Percent(100));
            Set(active, HavenProperties.Background, "Surface");
            Set(active, HavenProperties.BorderColor, "AccentSecondary");
            Set(active, HavenProperties.BorderWidth, HavenLength.Px(1));
            Set(active, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10)));
            Set(active, HavenProperties.Padding, HavenThickness.Parse("12px 14px"));
            Set(active, HavenProperties.Gap, HavenLength.Px(10));
            active.Add(IconTile("shield-check", 34, "AccentMuted", "AccentSecondary"));
            var codeStack = new Container { Layout = HavenLayout.Vertical };
            Set(codeStack, HavenProperties.Column, 1);
            Set(codeStack, HavenProperties.Gap, HavenLength.Px(2));
            codeStack.Add(Caption("VERIFICATION CODE — the other device must use this exact code."));
            var code = new HavenText(offer.VerificationCode) { Name = "Mesh.Pairing.Code", Level = TextLevel.H3 };
            Set(code, HavenProperties.FontSize, 22d);
            Set(code, HavenProperties.FontWeight, 750);
            Set(code, HavenProperties.Foreground, "AccentSecondary");
            codeStack.Add(code);
            codeStack.Add(Caption($"Endpoint {offer.Endpoint} · valid until {offer.ExpiresAt.LocalDateTime:g}. Create a new offer if it expires."));
            active.Add(codeStack);
            pairing.Add(active);
            var localOffer = InputField("Mesh.Pairing.LocalOffer", "Generated pairing offer JSON", multiline: true);
            localOffer.Text = _viewModel.PairingOffer;
            localOffer.Accessibility.AccessibleName = "Generated pairing offer";
            pairing.Add(localOffer);
        }
        else
        {
            pairing.Add(Caption("No active pairing offer on this device yet."));
        }

        pairing.Add(Heading("Use an offer from another device", TextLevel.H4));
        pairing.Add(Muted("Check the device and verification code before pairing."));
        var incoming = InputField("Mesh.Pairing.IncomingOffer", "Paste the complete offer", multiline: false);
        incoming.Text = _viewModel.IncomingPairingOffer;
        incoming.Invalidated += (_, _) => _viewModel.IncomingPairingOffer = incoming.Text;
        pairing.Add(incoming);
        var accept = Button("Mesh.Pairing.Accept", "Pair this device", ButtonVariant.Primary, "check");
        accept.Accessibility.AccessibleName = "Pair this device using the pasted pairing offer";
        accept.Invoked += async (_, _) =>
        {
            _viewModel.IncomingPairingOffer = incoming.Text;
            await RunAndRenderAsync(token => _viewModel.AcceptPairingOfferAsync(token));
        };
        var paste = Button("Mesh.Pairing.PasteIncoming", "Paste", ButtonVariant.Secondary, "paste");
        paste.Accessibility.AccessibleName = "Paste a pairing offer from the clipboard";
        paste.Invoked += (_, _) => PastePairingOfferRequested?.Invoke();
        var clearIncoming = Button("Mesh.Pairing.ClearIncoming", "Clear", ButtonVariant.Ghost, "close");
        clearIncoming.Accessibility.AccessibleName = "Clear the pasted pairing offer";
        clearIncoming.Invoked += (_, _) => { _viewModel.IncomingPairingOffer = string.Empty; Render(); };
        pairing.Add(ActionRow("Mesh.Pairing.AcceptActions", accept, paste, clearIncoming));
        pairing.Add(Caption("After pairing, connect the device and allow only the capabilities you intend to use on its card."));
        parent.Add(pairing);

        if (_viewModel.NearbyDevices.Count > 0)
        {
            parent.Add(SectionHeader("search", "Nearby untrusted devices", $"{_viewModel.NearbyDevices.Count} seen"));
            foreach (var candidate in _viewModel.NearbyDevices)
            {
                var card = Card("Mesh.Nearby." + candidate.DeviceId.ToString("N"));
                var top = Row();
                top.Add(IconTile(DeviceIcon(candidate.Platform), 34, "Surface", "TextSecondary"));
                var copy = new Container { Layout = HavenLayout.Vertical };
                Set(copy, HavenProperties.Column, 1);
                Set(copy, HavenProperties.Gap, HavenLength.Px(2));
                copy.Add(Heading(candidate.DisplayName, TextLevel.H3));
                copy.Add(Muted($"{FormatDeviceClass(candidate.DeviceClass)} · {FormatPlatform(candidate.Platform)} · seen {candidate.ObservedAt.LocalDateTime:g}"));
                top.Add(copy);
                card.Add(top);
                card.Add(Caption($"Endpoint {candidate.Endpoint}"));
                card.Add(FingerprintLine("Discovered fingerprint", candidate.PublicKeyFingerprint));
                card.Add(Caption("Nearby discovery is informational and unauthenticated. Explicit pairing with code and fingerprint verification is still required before this device is trusted."));
                parent.Add(card);
            }
        }
    }

    private Container BuildDeviceCard(MeshPeerSnapshot snapshot)
    {
        var peer = snapshot.Peer;
        var id = peer.DeviceId.ToString("N");
        var card = Card("Mesh.Device." + id);
        var top = new Container { Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto", Rows = "auto" };
        Set(top, HavenProperties.Gap, HavenLength.Px(10));
        top.Add(IconTile(DeviceIcon(peer.Platform), 38, "AccentMuted", "AccentSecondary"));
        var heading = new Container { Layout = HavenLayout.Vertical };
        Set(heading, HavenProperties.Column, 1);
        Set(heading, HavenProperties.Gap, HavenLength.Px(2));
        heading.Add(Heading(peer.DisplayName, TextLevel.H3));
        heading.Add(Muted($"{FormatDeviceClass(peer.DeviceClass)} · {FormatPlatform(peer.Platform)}"));
        top.Add(heading);
        var status = Pill(FormatStatusLabel(snapshot.Presence), StatusIcon(snapshot.Presence.Connection), StatusToken(snapshot.Presence.Connection));
        status.Name = "Mesh.Device.Status." + id;
        Set(status, HavenProperties.Column, 2);
        top.Add(status);
        card.Add(top);

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot.Presence.Activity)) details.Add("Detail: " + snapshot.Presence.Activity);
        if (snapshot.Presence.LastSeenAt is { } seen) details.Add("Last seen " + seen.LocalDateTime.ToString("g"));
        else details.Add("No connection observed yet.");
        if (snapshot.Presence.ActiveRemoteTasks > 0)
            details.Add($"{snapshot.Presence.ActiveRemoteTasks} active remote task{(snapshot.Presence.ActiveRemoteTasks == 1 ? string.Empty : "s")}");
        card.Add(Caption(string.Join(" · ", details)));
        var endpointLine = peer.LastKnownEndpoint is { Length: > 0 } endpoint
            ? "Endpoint " + endpoint
            : "No verified endpoint remembered yet. Connect after both devices are paired, or let nearby discovery verify the trusted fingerprint.";
        card.Add(Caption(endpointLine));
        var trustLine = peer.TrustedAt is { } trustedAt ? "Trusted " + trustedAt.LocalDateTime.ToString("g") : "Trusted peer";
        card.Add(Caption(trustLine + " · " + FormatFingerprint(peer.PublicKeyFingerprint)));

        if (snapshot.Presence.Capabilities.Count > 0)
        {
            var capabilityRow = new Container { Layout = HavenLayout.Wrap };
            Set(capabilityRow, HavenProperties.Gap, HavenLength.Px(6));
            foreach (var capability in snapshot.Presence.Capabilities)
                capabilityRow.Add(Chip(CapabilityChipLabel(capability.Name)));
            card.Add(capabilityRow);
        }
        else
        {
            card.Add(Caption("No capabilities advertised yet. Connect the device to see what it offers."));
        }

        var permissionSection = new Container { Name = "Mesh.Permissions." + id, Layout = HavenLayout.Vertical };
        Set(permissionSection, HavenProperties.Gap, HavenLength.Px(6));
        permissionSection.Add(Heading("Allow this device to…", TextLevel.H4));
        permissionSection.Add(Caption("Trust alone does not grant remote execution. Choose each capability explicitly; blocked capabilities stay blocked."));
        var grants = (peer.AllowedRemoteCapabilities ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var permissions = new Container { Layout = HavenLayout.Wrap };
        Set(permissions, HavenProperties.Gap, HavenLength.Px(6));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.RemoteModelCapability, "Models", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.RemoteAgentCapability, "Assistants", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.RemoteTaskCapability, "Tasks", grants));
        permissions.Add(GrantButton(peer.DeviceId, "computer-device-use", "Device actions", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.RemoteClipboardCapability, "Clipboard", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.RemoteFileCapability, "Files", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.SyncInboundCapability, "Accept sync", grants));
        permissions.Add(GrantButton(peer.DeviceId, MeshCoordinator.SyncOutboundCapability, "Share changes", grants));
        permissionSection.Add(permissions);
        card.Add(permissionSection);

        var connected = snapshot.Presence.Connection == MeshConnectionState.Connected;
        var actions = new Container { Layout = HavenLayout.Wrap };
        Set(actions, HavenProperties.Gap, HavenLength.Px(6));
        var sendClipboard = Button("Mesh.Device.SendClipboard." + id, "Send clipboard", ButtonVariant.Secondary, "copy");
        sendClipboard.Accessibility.AccessibleName = $"Send clipboard to {peer.DisplayName}";
        Set(sendClipboard, HavenProperties.Enabled, connected);
        sendClipboard.Invoked += (_, _) => ClipboardSendRequested?.Invoke(peer.DeviceId);
        actions.Add(sendClipboard);
        var sendFile = Button("Mesh.Device.SendFile." + id, "Send file", ButtonVariant.Secondary, "upload");
        sendFile.Accessibility.AccessibleName = $"Send a file to {peer.DisplayName}";
        Set(sendFile, HavenProperties.Enabled, connected);
        sendFile.Invoked += (_, _) => FileSendRequested?.Invoke(peer.DeviceId);
        actions.Add(sendFile);
        var connectLabel = snapshot.Presence.Connection switch
        {
            MeshConnectionState.Connected => "Reconnect",
            MeshConnectionState.Failed => "Retry connection",
            MeshConnectionState.Disconnected => "Connect",
            _ => "Reconnect"
        };
        var connect = Button("Mesh.Device.Connect." + id, connectLabel, ButtonVariant.Secondary, "link");
        connect.Accessibility.AccessibleName = $"{connectLabel} {peer.DisplayName}";
        connect.Invoked += async (_, _) => await RunAndRenderAsync(token => _viewModel.ConnectAsync(peer.DeviceId, token));
        actions.Add(connect);
        var revoke = Button("Mesh.Device.Revoke." + id, "Revoke trust", ButtonVariant.Danger, "close");
        revoke.Accessibility.AccessibleName = $"Revoke trust for {peer.DisplayName}";
        revoke.Invoked += (_, _) => { _pendingRevokeDeviceId = peer.DeviceId; Render(); };
        actions.Add(revoke);
        card.Add(actions);

        if (!connected)
            card.Add(Caption("Connect this device to send clipboard or files. Connection failures keep the trusted identity and permissions unchanged."));

        if (_pendingRevokeDeviceId == peer.DeviceId)
        {
            var confirmation = new Container { Name = "Mesh.Device.RevokeConfirm." + id, Layout = HavenLayout.Vertical };
            Set(confirmation, HavenProperties.Width, HavenLength.Percent(100));
            Set(confirmation, HavenProperties.Background, "Surface");
            Set(confirmation, HavenProperties.BorderColor, "Danger");
            Set(confirmation, HavenProperties.BorderWidth, HavenLength.Px(1));
            Set(confirmation, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(10)));
            Set(confirmation, HavenProperties.Padding, HavenThickness.Parse("11px 13px"));
            Set(confirmation, HavenProperties.Gap, HavenLength.Px(6));
            confirmation.Add(Muted($"Revoke trust for {peer.DisplayName}? 9to1 disconnects it now and refuses future connections until it is paired again explicitly."));
            confirmation.Add(Caption("The trusted card is removed from this list. 9to1 keeps a revoked identity record so it will not silently replace the device."));
            var confirm = Button("Mesh.Device.ConfirmRevoke." + id, "Revoke trust", ButtonVariant.Danger, "close");
            confirm.Accessibility.AccessibleName = $"Confirm revoking trust for {peer.DisplayName}";
            confirm.Invoked += async (_, _) =>
            {
                _pendingRevokeDeviceId = null;
                await RunAndRenderAsync(token => _viewModel.RevokeAsync(peer.DeviceId, token));
            };
            var cancel = Button("Mesh.Device.CancelRevoke." + id, "Cancel", ButtonVariant.Ghost);
            cancel.Accessibility.AccessibleName = $"Cancel revoking trust for {peer.DisplayName}";
            cancel.Invoked += (_, _) => { _pendingRevokeDeviceId = null; Render(); };
            confirmation.Add(ActionRow("Mesh.Device.RevokeActions." + id, confirm, cancel));
            card.Add(confirmation);
        }
        return card;
    }

    private HavenButton GrantButton(Guid deviceId, string capability, string label, HashSet<string> grants)
    {
        var allowed = grants.Contains(capability);
        var button = Button($"Mesh.Grant.{deviceId:N}.{capability}", $"{label}: {(allowed ? "allowed" : "blocked")}",
            allowed ? ButtonVariant.Tertiary : ButtonVariant.Ghost, allowed ? "check" : "");
        button.Accessibility.AccessibleName = $"{label} permission: {(allowed ? "allowed" : "blocked")}";
        Set(button, HavenProperties.MinHeight, HavenLength.Px(28));
        Set(button, HavenProperties.FontSize, 11.5d);
        Set(button, HavenProperties.Padding, HavenThickness.Parse("10px 7px"));
        button.Invoked += async (_, _) => await RunAndRenderAsync(token => _viewModel.SetRemoteGrantAsync(deviceId, capability, !allowed, token));
        return button;
    }

    private static string FormatStatusLabel(MeshPresenceSnapshot presence)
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

    private static string FormatConnectionStatus(MeshPresenceSnapshot presence) => FormatStatusLabel(presence);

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

    private static string DeviceIcon(CapabilityPlatform platform) => platform switch
    {
        CapabilityPlatform.Windows => "monitor",
        CapabilityPlatform.Linux => "monitor",
        _ => "devices-network"
    };

    private static string CapabilityChipLabel(string capability)
    {
        var value = capability ?? string.Empty;
        if (value.Contains("agent", StringComparison.OrdinalIgnoreCase) || value.Contains("assistant", StringComparison.OrdinalIgnoreCase))
            return "Assistants";
        if (value.Contains("model", StringComparison.OrdinalIgnoreCase)) return "Models";
        if (value.Contains("clipboard", StringComparison.OrdinalIgnoreCase)) return "Clipboard";
        if (value.Contains("file", StringComparison.OrdinalIgnoreCase)) return "Files";
        if (value.Contains("task", StringComparison.OrdinalIgnoreCase)) return "Tasks";
        if (value.Contains("sync", StringComparison.OrdinalIgnoreCase)) return "Sync";
        if (value.Contains("device", StringComparison.OrdinalIgnoreCase)) return "Device actions";
        return string.IsNullOrWhiteSpace(value) ? "Capability" : value;
    }

    private static HavenText FingerprintLine(string label, string fingerprint)
    {
        var text = new HavenText($"{label}: {FormatFingerprint(fingerprint)}") { Level = TextLevel.Caption };
        Set(text, HavenProperties.FontSize, 11.5d);
        Set(text, HavenProperties.FontWeight, 500);
        Set(text, HavenProperties.Foreground, "TextSecondary");
        return text;
    }

    private static string FormatFingerprint(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return "unavailable";
        var trimmed = fingerprint.Trim();
        if (trimmed.Length <= 16) return trimmed;
        return string.Join(" ", Enumerable.Range(0, (trimmed.Length + 3) / 4)
            .Select(index => trimmed.Substring(index * 4, Math.Min(4, trimmed.Length - index * 4))));
    }

    private static string FormatPlatform(CapabilityPlatform platform) => platform switch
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

    private static string ShortFingerprint(string fingerprint) => fingerprint.Length <= 16 ? fingerprint : fingerprint[..8] + "…" + fingerprint[^8..];
}
