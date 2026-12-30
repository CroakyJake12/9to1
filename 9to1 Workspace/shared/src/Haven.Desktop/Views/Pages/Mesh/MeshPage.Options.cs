using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Home;

namespace Haven.Desktop.Views.Pages.Mesh;

public sealed partial class MeshPage : ICuiActionDispatcher
{
    private readonly CuiControlLoader _overlay = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _dialog = new();
    private readonly TextBox _name = new() { MaxLength = 64, IsUndoEnabled = false };
    private readonly TextBox _offer = new() { MaxLength = 8192, IsUndoEnabled = false, AcceptsReturn = true };
    private MeshDeviceClass _selectedIcon;
    private bool _showDetails, _choosingIcon;
    private IReadOnlyList<MeshSyncSelection> _syncChoices = [];
    private IReadOnlyList<MeshSyncAccess> _openingSync = [];
    private MeshPeerRecord? _reviewedPeer;
    private MeshDeviceLabel? _previous;
    private MeshDeviceLabel? _device;
    private bool _open, _busy, _joining, _confirm, _editing;
    private string? _reviewedOffer;

    private static readonly (string Field, string Title, string Key)[] Permissions =
    [
        ("AllowFiles", "Receive files", MeshCoordinator.RemoteFileCapability),
        ("AllowClipboard", "Receive clipboard items", MeshCoordinator.RemoteClipboardCapability),
        ("AllowAccept", "Receive changes", MeshCoordinator.SyncInboundCapability),
        ("AllowShare", "Send changes", MeshCoordinator.SyncOutboundCapability),
        ("AllowModels", "Use local models", MeshCoordinator.RemoteModelCapability),
        ("AllowAssistants", "Run assistants", MeshCoordinator.RemoteAgentCapability),
        ("AllowTasks", "Run tasks", MeshCoordinator.RemoteTaskCapability),
        ("AllowActions", "Use device controls", "computer-device-use"),
    ];

    private void MountOptions()
    {
        _overlay.SetSurface("Mesh");
        _overlay.SetAppearance(CuiThemeScopeApplier.DetectAppearance());
        _overlay.SetBindingContext(_dialog);
        _overlay.SetActionDispatcher(this);
        _overlay.BindAuthoredControl("mesh-name", _ => _name);
        SetIcon(MeshDeviceClass.Desktop);
        _dialog.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "SyncIndex") _dialog.Set("SyncChosen", SelectedSyncItem() != null);
        };
        ClearSyncChoice();
        _overlay.BindAuthoredControl("mesh-offer", _ => _offer);
        foreach (var grant in Permissions) _dialog.Set(grant.Field, false);
        foreach (var scope in Enum.GetValues<MeshSyncScope>()) _dialog.Set("Sync" + scope, false);
        _dialog.Set("Open", false);
        _dialog.Set("Idle", true);
        _dialog.Set("SurfaceEnabled", true);
        using var resource = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.Mesh.Options.cui")
            ?? throw new InvalidDataException("The Mesh document is missing.");
        using var reader = new StreamReader(resource);
        var parser = new CuiRichParser();
        var view = _overlay.TryLoad(parser.Parse(reader.ReadToEnd(), "DeviceOptions.cui"));
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(d => d.Severity == CuiDiagnosticSeverity.Error).Select(d => d.Code + " " + d.Message).Take(3).ToArray();
        if (view.Root == null || errors.Length > 0)
            throw new InvalidDataException("The Mesh options document could not open.", new InvalidDataException(string.Join(" ", errors)));
        _overlay.WireBindings(view.Root);
        Content = view.Root;
        _offer.TextChanged += (_, _) =>
        {
            if (!_open || !_joining || _device != null || _reviewedOffer == _offer.Text) return;
            _reviewedOffer = null;
            _dialog.Set("ShowOffer", false);
            _dialog.Set("Primary", "Review offer");
        };
    }

    private void SetIcon(MeshDeviceClass selected)
    {
        _selectedIcon = selected;
        _choosingIcon = false;
        static string Name(MeshDeviceClass kind) => kind == MeshDeviceClass.Tv ? "TV" : kind.ToString();
        _dialog.Set("PreviewIcon", "icon:" + IconFor(selected));
        _dialog.Set("IconLabel", $"Change icon · {Name(selected)}");
        _dialog.Set("IconChoices", Enum.GetValues<MeshDeviceClass>().Select(kind =>
            new Dictionary<string, object?>
            {
                ["key"] = kind.ToString(),
                ["label"] = Name(kind),
                ["source"] = "icon:" + IconFor(kind),
                ["selected"] = kind == selected
            }).ToArray());
    }

    private void OpenOptions(Guid? deviceId)
    {
        if (!CanAdmit || _open || _busy || _viewModel.LocalDevice is not { } local) return;
        _reviewedPeer = null;
        _openingSync = [];
        ClearSyncChoice();
        _device = _previous = null;
        _confirm = _editing = _joining = _showDetails = _choosingIcon = false;
        _reviewedOffer = null;
        Feedback("");
        if (deviceId is { } id)
        {
            var remote = _viewModel.Devices.FirstOrDefault(item => item.Peer.DeviceId == id);
            if (remote == null && id != local.DeviceId) return;
            _reviewedPeer = remote?.Peer;
            var fingerprint = _reviewedPeer?.PublicKeyFingerprint ?? local.PublicKeyFingerprint;
            _previous = _viewModel.DeviceLabels.FirstOrDefault(item => item.DeviceId == id && item.Fingerprint == fingerprint);
            var original = _reviewedPeer?.DisplayName ?? local.DisplayName;
            _device = _previous ?? new(id, fingerprint, original, _reviewedPeer?.DeviceClass ?? LocalIcon(local));
            _name.Text = _device.Name;
            SetIcon(_device.Icon);
            var platform = _reviewedPeer?.Platform ?? (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid()
                ? CapabilityPlatform.Linux : local.Platform);
            var who = remote == null ? "This device" : original;
            _dialog.Set("Tabs", remote == null ? "1fr 1fr" : "1fr 1fr 1fr");
            _dialog.Set("DetailsColumn", remote == null ? 1 : 2);
            _dialog.Set("Summary", $"This device · {FormatPlatform(platform)}");
            _dialog.Set("Identity", $"{who} · {FormatPlatform(platform)} · {id.ToString("N")[^6..]}");
            _dialog.Set("Fingerprint", FormatFingerprint(fingerprint));
            _dialog.Set("Peer", remote != null);
            if (remote != null)
            {
                var grants = remote.Peer.AllowedRemoteCapabilities ?? [];
                foreach (var grant in Permissions)
                    _dialog.Set(grant.Field, grants.Contains(grant.Key, StringComparer.OrdinalIgnoreCase));
                _dialog.Set("Warning", $"Revoke trust for {original} ({id.ToString("N")[^6..]})? This disconnects the device and blocks access until you pair again. Files already received stay on both devices.");
                _openingSync = _viewModel.SyncAccess(remote.Peer);
                foreach (var item in _openingSync)
                {
                    _dialog.Set("Sync" + item.Scope, item.Enabled);
                    _dialog.Set("CanEdit" + item.Scope, item.Available || item.Enabled);
                    _dialog.Set("Choose" + item.Scope, item.Available && item.CanSend);
                }
                _dialog.Set("CanEditDirections", _openingSync.Any(item => item.Available || item.Enabled) ||
                    _dialog.Get("AllowShare") is true || _dialog.Get("AllowAccept") is true);
                var unavailable = _openingSync.Where(item => !item.Available).Select(item => item.Scope).ToArray();
                _dialog.Set("MissingSync", unavailable.Length != 0);
                _dialog.Set("MissingSyncText", "Unavailable for this profile · " + string.Join(", ", unavailable));
                var allowed = Permissions.Where(p => grants.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).Select(p => p.Title)
                    .Concat(_openingSync.Where(item => item.Enabled && item.Available).Select(item => item.Scope + " sync")).ToArray();
                _dialog.Set("Allowed", allowed.Length == 0 ? "No remote access granted." : "Allowed · " + string.Join(", ", allowed));
                ShowPresence(remote);
            }
        }
        else
        {
            _offer.Text = _viewModel.IncomingPairingOffer;
            _dialog.Set("Nearby", string.Join("\n", _viewModel.NearbyDevices.Select(candidate =>
                $"Nearby · {candidate.DisplayName} · {FormatPlatform(candidate.Platform)} (unverified)\n{candidate.Endpoint}\n{FormatFingerprint(candidate.PublicKeyFingerprint)}")));
            _dialog.Set("Discovered", _viewModel.NearbyDevices.Count > 0);
        }
        _open = true;
        _dialog.Set("SurfaceEnabled", false);
        UpdateDialog();
        _dialog.Set("Open", true);
        var overlay = this.GetVisualDescendants().OfType<CuiContainerControl>().Single(c => c.Name == "mesh-panel");
        KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
        if (_device != null) _name.Focus();
        else overlay.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "mesh-primary")?.Focus();
    }

    private void ShowPresence(MeshPeerSnapshot remote)
    {
        var connected = remote.Presence.Connection == MeshConnectionState.Connected;
        _dialog.Set("Connected", connected);
        _dialog.Set("Disconnected", !connected);
        _dialog.Set("Summary", $"{FormatStatusLabel(remote.Presence)} · {FormatPlatform(remote.Peer.Platform)} · {remote.Peer.DeviceId.ToString("N")[^6..]}");
        _dialog.Set("ConnectLabel", connected ? "Reconnect" : "Connect");
        var details = new List<string> { FormatStatusLabel(remote.Presence) };
        if (remote.Presence.LastSeenAt is { } at) details.Add($"Last seen {at.LocalDateTime:g}");
        if (remote.Peer.TrustedAt is { } since) details.Add($"Trusted {since.LocalDateTime:g}");
        if (remote.Peer.LastKnownEndpoint is { Length: > 0 } endpoint) details.Add("Address · " + endpoint);
        if (remote.Presence.Activity is { Length: > 0 } activity) details.Add(activity);
        if (connected && remote.Presence.ActiveRemoteTasks > 0) details.Add($"{remote.Presence.ActiveRemoteTasks} active tasks");
        var pending = _viewModel.PendingSyncs.Count(item => item.PeerDeviceId == remote.Peer.DeviceId);
        if (pending > 0) details.Add($"{pending} pending changes");
        if (remote.Presence.Capabilities.Count > 0)
            details.Add("Advertised · " + string.Join(", ", remote.Presence.Capabilities.Select(c => c.Name)));
        _dialog.Set("Presence", string.Join("\n", details));
    }

    private void UpdateDialog()
    {
        _dialog.Set("Title", _confirm ? "Revoke trust?" : _device == null ? "Pair a device" : "Device options");
        _dialog.Set("Device", _device != null && !_confirm);
        _dialog.Set("Pairing", _device == null);
        _dialog.Set("Normal", !_confirm);
        _dialog.Set("Confirm", _confirm);
        _dialog.Set("Overview", !_editing && !_showDetails);
        _dialog.Set("Details", _showDetails);
        _dialog.Set("IconPicker", _choosingIcon);
        _dialog.Set("Editing", _editing);
        _dialog.Set("ShowSyncPicker", !_editing && _openingSync.Any(item => _dialog.Get("Choose" + item.Scope) is true));
        if (_device != null)
        {
            _dialog.Set("Primary", "Save");
            return;
        }
        _dialog.Set("Joining", _joining);
        _dialog.Set("Creating", !_joining);
        _dialog.Set("PairHint", _joining ? "Paste the offer from the other device, then check its code and fingerprint."
            : "Connect both devices to the same private network. Share an offer that expires in five minutes.");
        var offer = _joining ? ReviewedOffer() : _viewModel.ActivePairingOffer;
        var valid = offer != null && offer.ExpiresAt > DateTimeOffset.UtcNow;
        _dialog.Set("ShowOffer", valid);
        _dialog.Set("CanRenew", !_joining && valid);
        _dialog.Set("Primary", _joining ? valid ? "Pair device" : "Review offer" : valid ? "Copy offer" : "Create offer");
        if (valid && offer != null)
        {
            _dialog.Set("Code", offer.VerificationCode);
            _dialog.Set("Evidence", $"{offer.Endpoint} · Expires {offer.ExpiresAt.LocalDateTime:t}\n{FormatFingerprint(offer.DeviceFingerprint)}");
        }
    }

    private MeshPairingOffer? ReviewedOffer()
    {
        if (_reviewedOffer == null || _offer.Text != _reviewedOffer) return null;
        try { return JsonSerializer.Deserialize<MeshPairingOffer>(_reviewedOffer, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private void Feedback(string message)
    {
        _dialog.Set("Feedback", message);
        _dialog.Set("HasFeedback", !string.IsNullOrEmpty(message));
    }

    private void CloseOptions()
    {
        _open = false;
        ClearSyncChoice();
        _dialog.Set("Open", false);
        _reviewedOffer = null;
        _viewModel.IncomingPairingOffer = _offer.Text = "";
        _dialog.Set("Code", "");
        _dialog.Set("Evidence", "");
        _dialog.Set("SurfaceEnabled", true);
        Focus();
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!CanAdmit || _busy || cancellationToken.IsCancellationRequested) return;
        if (!_open)
        {
            switch (command)
            {
                case "mesh.refresh":
                    _busy = true;
                    try
                    {
                        await RunOriginalAsync(async token =>
                        {
                            try { await _viewModel.RetryAsync(token); }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception ex) { if (CanAdmit) _viewModel.SetStatus("Mesh action failed: " + ex.Message, isError: true); }
                            finally { if (CanAdmit) PublishMeshSurface(); }
                        });
                    }
                    catch (OperationCanceledException) { }
                    finally { _busy = false; }
                    return;
                case "mesh.pair":
                    OpenOptions(null);
                    return;
                case "mesh.open-device":
                    if (parameter is string rawId && Guid.TryParse(rawId, out var deviceId))
                        OpenOptions(deviceId);
                    return;
                case "mesh.copy-clipboard":
                    if (parameter is string clipId && Guid.TryParse(clipId, out var clipGuid) &&
                        _viewModel.ReceivedClipboards.FirstOrDefault(c => c.TransferId == clipGuid) is { } clip)
                        OnClipboardApplyRequested(clip.Text);
                    return;
                case "mesh.copy-path":
                    if (parameter is string fileId && Guid.TryParse(fileId, out var fileGuid) &&
                        _viewModel.ReceivedFiles.FirstOrDefault(f => f.TransferId == fileGuid) is { } file)
                        OnClipboardApplyRequested(file.SavedPath);
                    return;
                default:
                    return;
            }
        }
        _busy = true;
        _dialog.Set("Idle", false);
        Feedback("");
        try
        {
            await RunOriginalAsync(token => ApplyOptionAsync(command, parameter, token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (CanAdmit) Feedback(ex.Message);
        }
        finally
        {
            _busy = false;
            if (CanAdmit)
            {
                _dialog.Set("Idle", true);
                if (_open) UpdateDialog();
            }
        }
    }

    private async Task ApplyOptionAsync(string command, object? parameter, CancellationToken token)
    {
        switch (command)
        {
            case "mesh.cancel":
                if (_confirm) _confirm = false;
                else if (_choosingIcon) _choosingIcon = false;
                else CloseOptions();
                return;
            case "mesh.overview" or "mesh.access" or "mesh.details" when _device != null && !_confirm:
                if (command == "mesh.access" && _reviewedPeer == null) return;
                _showDetails = command == "mesh.details";
                _editing = command == "mesh.access";
                _choosingIcon = false;
                ClearSyncChoice();
                return;
            case "mesh.icons" when _device != null && !_confirm && !_editing && !_showDetails:
                _choosingIcon = !_choosingIcon;
                return;
            case "mesh.set-icon" when _choosingIcon && _device != null:
                if (parameter is string key && Enum.TryParse<MeshDeviceClass>(key, out var kind) &&
                    Enum.IsDefined(kind) && kind.ToString() == key)
                    SetIcon(kind);
                return;
            case "mesh.create": _joining = false; return;
            case "mesh.use": _joining = true; _reviewedOffer = null; return;
            case "mesh.paste":
                await PastePairingOfferAsync(token);
                if (_viewModel.HasError) Feedback(_viewModel.Status);
                else if (string.IsNullOrWhiteSpace(_offer.Text)) Feedback("Copy an offer on the other device first.");
                return;
            case "mesh.renew": await _viewModel.CreatePairingOfferAsync(token); break;
            case "mesh.primary" when _device == null && !_joining:
                if (_viewModel.ActivePairingOffer is { } offer && offer.ExpiresAt > DateTimeOffset.UtcNow)
                    await CopyPairingOfferAsync(token);
                else await _viewModel.CreatePairingOfferAsync(token);
                break;
            case "mesh.primary" when _device == null:
                if (_reviewedOffer == null || _offer.Text != _reviewedOffer)
                {
                    _reviewedOffer = _offer.Text;
                    if (ReviewedOffer() is not { ChallengeId: var id, DeviceFingerprint.Length: 64,
                            VerificationCode.Length: 6, Endpoint.Length: > 0 } parsed ||
                        id == Guid.Empty || parsed.ExpiresAt <= DateTimeOffset.UtcNow ||
                        !parsed.VerificationCode.All(char.IsAsciiDigit) || !parsed.DeviceFingerprint.All(Uri.IsHexDigit))
                    {
                        _reviewedOffer = null;
                        Feedback("Paste a complete, unexpired offer from the other device.");
                    }
                    return;
                }
                _viewModel.IncomingPairingOffer = _reviewedOffer;
                await _viewModel.AcceptPairingOfferAsync(token);
                if (!_viewModel.HasError) CloseOptions();
                break;
            case "mesh.primary" when _device != null && !_confirm:
                var changes = Permissions.Where(p => _reviewedPeer != null &&
                    (_reviewedPeer.AllowedRemoteCapabilities ?? []).Contains(p.Key, StringComparer.OrdinalIgnoreCase) != (_dialog.Get(p.Field) is true))
                    .ToDictionary(p => p.Key, p => _dialog.Get(p.Field) is true);
                await _viewModel.SaveOptionsAsync(_device with { Name = _name.Text ?? "", Icon = _selectedIcon },
                    _previous, _reviewedPeer, changes, SyncChanges(), token);
                if (!_viewModel.HasError) CloseOptions();
                break;
            default:
                var peer = _reviewedPeer;
                if (peer == null || !_viewModel.Devices.Any(item => ReferenceEquals(item.Peer, peer)))
                {
                    Feedback("The device changed. Close and reopen its options.");
                    return;
                }
                switch (command)
                {
                    case "mesh.connect": await _viewModel.ConnectAsync(peer.DeviceId, token); break;
                    case "mesh.file": await FileSendAsync(peer.DeviceId, token); break;
                    case "mesh.clipboard": await ClipboardSendAsync(peer.DeviceId, token); break;
                    case "mesh.revoke": ClearSyncChoice(); _confirm = true; return;
                    case "mesh.sync-chat": await ChooseSyncAsync(peer, MeshSyncScope.Chat, token); return;
                    case "mesh.sync-files": await ChooseSyncAsync(peer, MeshSyncScope.Files, token); return;
                    case "mesh.sync-settings": await ChooseSyncAsync(peer, MeshSyncScope.Settings, token); return;
                    case "mesh.sync-now" when !_editing && !_showDetails && !_confirm && SelectedSyncItem() is { } selected:
                        ClearSyncChoice();
                        Feedback("Syncing…");
                        var status = await _viewModel.SyncNowAsync(peer, selected, token);
                        if (CanAdmit) Feedback(status);
                        return;
                    case "mesh.confirm" when _confirm:
                        await _viewModel.RevokeAsync(peer.DeviceId, token);
                        if (!_viewModel.HasError) CloseOptions();
                        break;
                    default: return;
                }
                if (_viewModel.Devices.FirstOrDefault(item => item.Peer.DeviceId == peer.DeviceId) is { } live)
                    ShowPresence(live);
                break;
        }
        if (_open && !_viewModel.ShowingSummary) Feedback(_viewModel.Status);
    }
}
