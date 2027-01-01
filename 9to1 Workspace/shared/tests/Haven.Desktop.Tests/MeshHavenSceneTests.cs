using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Mesh;

namespace Haven.Desktop.Tests;

public sealed class MeshHavenSceneTests
{
    [AvaloniaFact]
    public async Task Actual_Mesh_page_starts_explicitly_and_closes_its_view_without_stopping_the_shared_coordinator()
    {
        var store = new EmptyStateStore(); var transport = new EmptyTransport();
        var coordinator = new MeshCoordinator(store, new SessionSecrets(), transport, new EmptyCapabilities(), new EmptyMerge());
        var viewModel = new MeshPageViewModel(coordinator);
        var page = new MeshPage(viewModel);
        Assert.Equal(0, store.ReadCalls);
        await page.InitializeAsync();
        page.DemandOriginalInitializedDocument();
        Assert.Equal(1, store.ReadCalls);
        Assert.NotNull(page.Content);
        // Starting the shared transport can publish one follow-up refresh.
        // Its original dispatcher work must settle before taking the close fence.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await page.PrepareToCloseAsync("Finish Mesh", deadline.Token))
        {
            if (page.LatestOriginalAction is { } action) await action.WaitAsync(deadline.Token);
            await Task.Delay(10, deadline.Token);
        }
        var fence = page.CaptureOriginalBrowseCloseFence(); Assert.NotNull(fence);
        await page.BeginOriginalPreparedBrowseClose(fence!);
        Assert.Null(page.Content);
        Assert.Equal(0, transport.StopCalls);
        await coordinator.DisposeAsync();
        Assert.Equal(1, transport.StopCalls);
    }

    [AvaloniaFact]
    public async Task Pairing_requires_an_explicit_offer_and_never_starts_a_connection_on_open()
    {
        await using var rig = await MeshRig.OpenAsync();
        Assert.True(rig.Named<Button>("Pair device").IsEffectivelyEnabled);
        await rig.Command("mesh.pair");
        Assert.Contains("Pair a device", rig.Text);
        Assert.Contains("Create offer", rig.Text);
        Assert.Contains("Use offer", rig.Text);
        await rig.Command("mesh.use");
        Assert.True(rig.Named<TextBox>("Pairing offer").IsEffectivelyVisible);
        Assert.Null(rig.Model.ActivePairingOffer);
        Assert.Empty(rig.Model.Devices);
        await rig.Command("mesh.cancel");
        Assert.DoesNotContain("Pair a device", rig.Text);
    }

    [AvaloniaFact]
    public async Task Device_card_exposes_explicit_transfer_actions_and_receive_grants()
    {
        await using var rig = await MeshRig.OpenAsync();
        await rig.OpenPeerAsync([]);
        Assert.True(rig.Named<Button>("Send clipboard").IsEffectivelyVisible);
        Assert.True(rig.Named<Button>("Send file").IsEffectivelyVisible);
        await rig.Command("mesh.access");
        Assert.False(rig.Named<ToggleSwitch>("Receive clipboard items").IsChecked);
        Assert.False(rig.Named<ToggleSwitch>("Receive direct file transfers").IsChecked);
    }

    [AvaloniaFact]
    public async Task Received_transfers_remain_explicit_and_user_visible()
    {
        await using var rig = await MeshRig.OpenAsync();
        rig.Model.ReceivedClipboards.Add(new(Guid.NewGuid(), Guid.NewGuid(), "Phone", "hello from phone", DateTimeOffset.UtcNow));
        rig.Model.ReceivedFiles.Add(new(Guid.NewGuid(), Guid.NewGuid(), "Laptop", "notes.txt", 42,
            Path.Combine(Path.GetTempPath(), "mesh-inbox", "notes.txt"), DateTimeOffset.UtcNow));
        await rig.RefreshAsync();
        Assert.Contains("Copy to this device", rig.Text);
        Assert.Contains("Copy inbox path", rig.Text);
        Assert.Contains("notes.txt", rig.Text);
        Assert.Contains("hello from phone", rig.Text);
        Assert.Contains(rig.Text, text => text.Contains("not applied automatically", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rig.Text, text => text.Contains("SHA-256 verified", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task Device_card_offers_both_synchronization_directions_as_explicit_switches()
    {
        await using var rig = await MeshRig.OpenAsync();
        await rig.OpenPeerAsync([MeshCoordinator.SyncInboundCapability]);
        await rig.Command("mesh.access");
        Assert.True(rig.Named<ToggleSwitch>("Receive changes").IsChecked);
        Assert.False(rig.Named<ToggleSwitch>("Send changes").IsChecked);
    }

    [AvaloniaFact]
    public async Task Synchronization_surface_reports_real_per_destination_state_and_never_implies_success()
    {
        await using var rig = await MeshRig.OpenAsync();
        const string boardType = "9to1.board";
        var resource = Guid.NewGuid();
        var reached = Guid.NewGuid();
        var away = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        rig.Model.SyncDeliveries.Add(new(Guid.NewGuid(), resource, boardType, 4, reached,
            MeshSyncDeliveryState.Acknowledged, "peer accepted the whole state", now));
        rig.Model.PendingSyncs.Add(new(resource, boardType, away, MeshSyncDeliveryState.QueuedOffline,
            "The device is offline. The operation stays queued until acknowledged.", now));
        rig.Model.SyncConflicts.Add(new(Guid.NewGuid(), resource, boardType,
            new MeshResourceSnapshot(resource, boardType, 5, "localhash0000", Guid.Empty, now, null),
            new MeshSyncMutation(Guid.NewGuid(), resource, boardType, MeshSyncOperationKind.Replace, 3, 6, "remotehash0000", away, now, null),
            now, "both devices changed this resource"));
        await rig.RefreshAsync();
        Assert.Contains("Waiting for 1 destination", rig.Text);
        Assert.Contains(rig.Text, text => text.Contains("revision 4") && text.Contains("Acknowledged") && text.Contains(reached.ToString("N")[..8]));
        Assert.Contains(rig.Text, text => text.Contains("offline") && text.Contains(away.ToString("N")[..8]));
        Assert.Contains(rig.Text, text => text.Contains("local copy unchanged") &&
            text.Contains("local revision 5") && text.Contains("incoming revision 6"));
        Assert.DoesNotContain(rig.Text, text => text.Contains("both copies kept"));
        Assert.DoesNotContain(rig.Text, text => text.Contains("up to date", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class MeshRig : IAsyncDisposable
    {
        private readonly MeshCoordinator _coordinator = new(new EmptyStateStore(), new SessionSecrets(),
            new EmptyTransport(), new EmptyCapabilities(), new EmptyMerge());
        private readonly MeshPage _page;
        private readonly Window _window;
        internal MeshPageViewModel Model { get; }
        private MeshRig()
        {
            Model = new(_coordinator);
            _page = new(Model);
            _window = new() { Width = 1220, Height = 860, Content = _page };
        }

        internal static async Task<MeshRig> OpenAsync()
        {
            var rig = new MeshRig();
            try
            {
                await rig._page.InitializeAsync(TestContext.Current.CancellationToken);
                rig._window.Show();
                await rig.SettleAsync();
                return rig;
            }
            catch { await rig.DisposeAsync(); throw; }
        }

        internal async Task OpenPeerAsync(IReadOnlyList<string> grants)
        {
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var peer = new MeshPeerRecord(id, "Peer", MeshDeviceClass.Laptop, CapabilityPlatform.Linux,
                new string('a', 64), MeshPeerTrustState.Trusted, now, now, null, null, grants);
            Model.Devices.Add(new(peer, new(id, MeshPresenceState.Available, MeshConnectionState.Connected, now, now, [])));
            await RefreshAsync();
            var tile = Assert.Single(_page.GetVisualDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b)?.StartsWith("Device options for Peer") == true);
            TranscriptControls.Press(tile);
            await SettleAsync();
            Assert.Contains("Device options", Text);
        }

        internal IEnumerable<string> Text => TranscriptControls.Text(_page)
            .Concat(_page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string)
                .Select(b => (string)b.Content!));
        internal T Named<T>(string label) where T : Control => Assert.Single(_page.GetVisualDescendants().OfType<T>(),
            control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == label);
        internal async Task Command(string command)
        {
            await _page.DispatchAsync(command, null, TestContext.Current.CancellationToken);
            await SettleAsync();
        }
        internal Task RefreshAsync() { Model.SetStatus("Reviewing local changes"); return SettleAsync(); }
        private Task SettleAsync() => ChatConversationPresentationTests.PumpAsync(_window);
        public async ValueTask DisposeAsync()
        {
            try { await _page.CloseAndDrainAsync(); }
            finally { _window.Close(); await _coordinator.DisposeAsync(); }
        }
    }

    private sealed class EmptyStateStore : IMeshStateStore
    {
        public int ReadCalls;
        public Task<MeshPersistentState> LoadAsync(CancellationToken cancellationToken) { ReadCalls++; return Task.FromResult(MeshPersistentState.Empty); }
        public Task SaveAsync(MeshPersistentState state, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class SessionSecrets : IMeshIdentitySecretStore
    {
        private readonly Dictionary<Guid, string> _values = [];
        public Task<string?> GetPrivateKeyAsync(Guid deviceId, CancellationToken cancellationToken) =>
            Task.FromResult(_values.GetValueOrDefault(deviceId));
        public Task SetPrivateKeyAsync(Guid deviceId, string privateKey, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _values[deviceId] = privateKey;
            return Task.CompletedTask;
        }
        public Task DeletePrivateKeyAsync(Guid deviceId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _values.Remove(deviceId);
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyTransport : IMeshTransport
    {
        public event Action<MeshTransportPeer>? PeerObserved { add { } remove { } }
        public event Action<MeshTransportPeer>? PairingCompleted { add { } remove { } }
        public event Action<Guid, MeshConnectionState>? ConnectionChanged { add { } remove { } }
        public event Action<MeshTransportMessage>? MessageReceived { add { } remove { } }
        public bool IsRunning { get; private set; }
        public string? LocalEndpoint => null;
        public Task StartAsync(MeshLocalIdentity localIdentity, string privateKey, CancellationToken cancellationToken) { IsRunning = true; return Task.CompletedTask; }
        public int StopCalls;
        public Task StopAsync(CancellationToken cancellationToken) { StopCalls++; IsRunning = false; return Task.CompletedTask; }
        public Task SetPairingChallengeAsync(MeshPairingChallenge? challenge, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetTrustedPeersAsync(IReadOnlyList<MeshPeerRecord> peers, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<MeshTransportPeer> PairAsync(string endpoint, Guid challengeId, string verificationCode, string expectedRemoteFingerprint, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ConnectAsync(MeshPeerRecord peer, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DisconnectAsync(Guid peerDeviceId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendAsync(Guid peerDeviceId, string kind, string payload, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EmptyCapabilities : IMeshCapabilitySource
    {
        public Task<IReadOnlyList<MeshCapabilityDescriptor>> GetLocalCapabilitiesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MeshCapabilityDescriptor>>([]);
    }

    private sealed class EmptyMerge : IMeshResourceMergeService
    {
        public Task<MeshResourceSnapshot?> GetCurrentAsync(string resourceType, Guid resourceId, CancellationToken cancellationToken) => Task.FromResult<MeshResourceSnapshot?>(null);
        public Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
