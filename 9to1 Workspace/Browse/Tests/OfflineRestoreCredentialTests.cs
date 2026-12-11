using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

/// <summary>
/// Real BrowseChrome lifecycle (saved session -> restore -> close -> restore) for an
/// offline native app. No credential store exists in this host at all: a healthy local
/// app must restore and close without one, and a session that genuinely fails on
/// credential custody must surface that typed reason exactly once (never twice),
/// retain its route, and still append a genuinely different cleanup failure.
/// </summary>
public sealed class OfflineRestoreCredentialTests
{
    private const string NativeAddress = "9to1://write/offline-document";

    [Fact]
    public async Task HealthyOfflineNativeTab_RestoresAndClosesWithoutCredentialStorage()
    {
        using var paths = new TestPaths();
        await SaveNativeTabAsync(paths);
        var factory = new FixtureFactory();

        await using var chrome = await BrowseChrome.CreateAsync(paths, appContentFactory: factory);

        var tab = Assert.Single(chrome.State.Tabs, item => item.Address.Value == NativeAddress);
        Assert.Equal(BrowseEngineState.NativeApp, tab.EngineState);
        Assert.Equal("Offline document", tab.Status);
        Assert.DoesNotContain("could not start", tab.Status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("credential", tab.Status, StringComparison.OrdinalIgnoreCase);

        var closed = await chrome.CloseTabAsync(tab.Id);
        Assert.DoesNotContain(closed.Tabs, item => item.Address.Value == NativeAddress);
        Assert.True(Assert.Single(factory.Sessions).CloseReturned!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CredentialUnavailableRestore_ShowsReasonOnce_RetainsRoute_AndEndsUnsupported()
    {
        using var paths = new TestPaths();
        await SaveNativeTabAsync(paths);
        var credentialFailure = new UnauthorizedAccessException(
            "Protected credential storage is unavailable: test-root-reason");
        var factory = new FixtureFactory(initializationFailure: credentialFailure, closeFailure: credentialFailure);

        var chrome = await BrowseChrome.CreateAsync(paths, appContentFactory: factory);

        var tab = Assert.Single(chrome.State.Tabs, item => item.Address.Value == NativeAddress);
        Assert.Equal(BrowseEngineState.Unsupported, tab.EngineState);
        Assert.Equal(1, CountOccurrences(tab.Status, "Protected credential storage is unavailable: test-root-reason"));
        Assert.Contains("Its route is retained", tab.Status);
        // Disposal still preserves the genuine retained cleanup failure (never swallowed).
        await Assert.ThrowsAnyAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task GenuineDifferentCleanupFailure_IsAppendedOnce_NextToCredentialReason()
    {
        using var paths = new TestPaths();
        await SaveNativeTabAsync(paths);
        var credentialFailure = new UnauthorizedAccessException(
            "Protected credential storage is unavailable: test-root-reason");
        var factory = new FixtureFactory(initializationFailure: credentialFailure,
            closeFailure: new TimeoutException("genuine cleanup device busy"));

        var chrome = await BrowseChrome.CreateAsync(paths, appContentFactory: factory);

        var tab = Assert.Single(chrome.State.Tabs, item => item.Address.Value == NativeAddress);
        Assert.Equal(1, CountOccurrences(tab.Status, "Protected credential storage is unavailable: test-root-reason"));
        Assert.Equal(1, CountOccurrences(tab.Status, "genuine cleanup device busy"));
        Assert.Contains("Resource cleanup also failed", tab.Status);
        await Assert.ThrowsAnyAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task DeferredRestore_CredentialFailureOnSelection_ShowsReasonOnce_AndRetainsRoute()
    {
        using var paths = new TestPaths();
        await SaveNativeTabAsync(paths);
        var credentialFailure = new UnauthorizedAccessException(
            "Protected credential storage is unavailable: test-root-reason");
        var factory = new FixtureFactory(initializationFailure: credentialFailure, closeFailure: credentialFailure);

        var chrome = await BrowseChrome.CreateAsync(paths, appContentFactory: factory, deferBackgroundRestoration: true);
        try
        {
            var tab = Assert.Single(chrome.State.Tabs, item => item.Address.Value == NativeAddress);
            // Deferred: not initialized until selected, so no credential text yet.
            Assert.Equal("This saved tab opens when selected.", tab.Status);

            var selected = await chrome.SelectTabAsync(tab.Id);
            var restored = Assert.Single(selected.Tabs, item => item.Address.Value == NativeAddress);
            Assert.Equal(BrowseEngineState.Unsupported, restored.EngineState);
            Assert.Equal(1, CountOccurrences(restored.Status, "Protected credential storage is unavailable: test-root-reason"));
            Assert.Contains("Its route is retained", restored.Status);
        }
        finally
        {
            // Disposal preserves the retained genuine cleanup failure.
            await Assert.ThrowsAnyAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
        }
    }

    private static async Task SaveNativeTabAsync(TestPaths paths)
    {
        using var data = new BrowserDataService(paths);
        await data.SaveTabsAsync([
            new BrowserTabState(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new BrowserTabState(Guid.NewGuid(), "Offline document", NativeAddress, BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], CancellationToken.None);
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private sealed class FixtureFactory(Exception? initializationFailure = null, Exception? closeFailure = null)
        : IBrowseAppContentFactory
    {
        public List<FixtureSession> Sessions { get; } = [];

        public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
        {
            var session = new FixtureSession(request.Address, initializationFailure, closeFailure);
            Sessions.Add(session);
            return session;
        }
    }

    private sealed class FixtureSession(AppContentAddress address, Exception? initializationFailure, Exception? closeFailure)
        : IBrowseAppContentSession
    {
        private Task? _initialization, _close;

        public AppContentAddress Address => address;
        public string Title => "Offline document";
        public string IconKey => "document";
        public event EventHandler? StateChanged { add { } remove { } }
        public bool IsPublicationCurrent => _initialization is { IsCompletedSuccessfully: true } && _close is null;
        public bool CanRetireOriginalView => _close is { IsCompletedSuccessfully: true };
        public Task? OriginalInitialization => _initialization;
        public Task? OriginalClose => _close;
        public Task? CloseReturned => _close;

        public Task InitializeAsync(CancellationToken token = default) =>
            _initialization ??= initializationFailure is null
                ? Task.CompletedTask
                : Task.FromException(initializationFailure);

        public Task<bool> TryPrepareToCloseAsync(CancellationToken token = default) => Task.FromResult(true);

        public Task CloseAndDrainAsync() =>
            _close ??= closeFailure is null ? Task.CompletedTask : Task.FromException(closeFailure);
    }

    private sealed class TestPaths : IAppPaths, IDisposable
    {
        public TestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "havenos-browse-offline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
            DatabasePath = Path.Combine(DataDirectory, "test.db");
            BrowserProfileDirectory = Path.Combine(DataDirectory, "browser");
            AttachmentsDirectory = Path.Combine(DataDirectory, "attachments");
            LogsDirectory = Path.Combine(DataDirectory, "logs");
            LegacyStatePath = Path.Combine(DataDirectory, "missing.json");
        }

        public string DataDirectory { get; }
        public string DatabasePath { get; }
        public string BrowserProfileDirectory { get; }
        public string AttachmentsDirectory { get; }
        public string LogsDirectory { get; }
        public string LegacyStatePath { get; }

        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
