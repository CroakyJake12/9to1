using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeOwnershipTests
{
    private sealed class StubRecoveryLedger : IRuntimeRecoveryLedger
    {
        public HashSet<string> Quarantined { get; } = new(StringComparer.Ordinal);
        public List<RuntimeOperationToken> Begun { get; } = [];
        public List<RuntimeOperationToken> Completed { get; } = [];
        public List<string> ResetKeys { get; } = [];

        public Task<IReadOnlyList<QuarantinedOperationRecord>> BeginRunAsync(bool previousRunUnclean, CancellationToken cancellationToken = default) =>
            Task.FromResult(GetQuarantined());
        public Task<RuntimeOperationToken> BeginOperationAsync(string component, string targetKey, string label, CancellationToken cancellationToken = default)
        {
            var token = new RuntimeOperationToken(Guid.NewGuid().ToString("N"), component, targetKey, label);
            Begun.Add(token);
            return Task.FromResult(token);
        }
        public Task CompleteOperationAsync(RuntimeOperationToken token, CancellationToken cancellationToken = default)
        {
            Completed.Add(token);
            return Task.CompletedTask;
        }
        public Task<QuarantinedOperationRecord?> RecordFailureAsync(string component, string targetKey, string label, string reason, CancellationToken cancellationToken = default)
        {
            Quarantined.Add(targetKey);
            return Task.FromResult<QuarantinedOperationRecord?>(new(targetKey, component, label, 2, DateTimeOffset.UtcNow, reason));
        }
        public bool IsQuarantined(string targetKey) => Quarantined.Contains(targetKey);
        public bool ShouldAllowAutoResume(string targetKey) => !Quarantined.Contains(targetKey);
        public IReadOnlyList<QuarantinedOperationRecord> GetQuarantined() =>
            Quarantined.Select(k => new QuarantinedOperationRecord(k, "tab-restore", k, 2, DateTimeOffset.UtcNow, "Quarantined")).ToArray();
        public Task ResetQuarantineAsync(string targetKey, CancellationToken cancellationToken = default)
        {
            ResetKeys.Add(targetKey);
            Quarantined.Remove(targetKey);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Quarantined_tab_is_paused_without_blocking_healthy_tabs_or_losing_data()
    {
        var goodId = Guid.NewGuid();
        var badId = Guid.NewGuid();
        var badAddress = "9to1://write/document/ade19f52-8145-4759-b4ea-05911b90b725";
        var ledger = new StubRecoveryLedger();
        ledger.Quarantined.Add(badAddress);
        var session = new TabSessionFixture(new([
            new(goodId, "Healthy", "https://healthy.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "profile" },
            new(badId, "9to1 Bug List", badAddress, BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "profile" }
        ], badId));
        var apps = new AppFixtureFactory();

        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
            homeProfileId: "profile", tabSessionPersistence: session, recoveryLedger: ledger);

        // Quarantined tab was NOT eagerly created/initialized; healthy tab IS open and selected.
        Assert.DoesNotContain(apps.Requests, req => req.Address.Value == badAddress);
        Assert.Contains(chrome.State.Tabs, tab => tab.Id == goodId);
        Assert.DoesNotContain(chrome.State.Tabs, tab => tab.Id == badId);
        Assert.Equal(goodId, chrome.State.SelectedTabId);

        // Paused tab is preserved in Settings view and manually retryable.
        await chrome.OpenNativePageAsync(BrowserNativePage.Settings);
        var paused = Assert.Single(chrome.State.PausedTabs);
        Assert.Equal(badId, paused.Id);
        Assert.Equal("9to1 Bug List", paused.Title);

        await chrome.RetryPausedTabAsync(badId);
        Assert.Contains(badAddress, ledger.ResetKeys);
        Assert.Contains(chrome.State.Tabs, tab => tab.Id == badId);
    }

    [Fact]
    public async Task Safe_mode_pauses_non_home_restored_tabs_without_deleting_them()
    {
        var webId = Guid.NewGuid();
        var writeId = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(webId, "Web", "https://safe.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "profile" },
            new(writeId, "Doc", "9to1://write/document/11111111-1111-1111-1111-111111111111", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "profile" }
        ], writeId));

        RuntimeSafetyState.EnableSafeMode("Test safe mode");
        try
        {
            var apps = new AppFixtureFactory();
            await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
                homeProfileId: "profile", tabSessionPersistence: session);

            Assert.Empty(apps.Requests);
            Assert.DoesNotContain(chrome.State.Tabs, tab => tab.Id == writeId);
            await chrome.OpenNativePageAsync(BrowserNativePage.Settings);
            Assert.Equal(2, chrome.State.PausedTabs.Count);
        }
        finally
        {
            RuntimeSafetyState.DisableSafeMode();
        }
    }
}
