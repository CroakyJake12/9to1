using Haven.Application;
using Haven.Browser;
using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

// Explicit deterministic engine fixture: these tests certify Browse custody,
// persistence and routing, not the platform renderer or installed authority.
public sealed partial class BrowseNativeOwnershipTests
{
    private static readonly List<BrowseChrome> RetainedFailedOwners = [];
    [Fact]
    public async Task Chromium_supplier_does_not_certify_default_Firefox_and_switch_keeps_original_tab()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        var original = chrome.State.SelectedTab;
        Assert.Equal(BrowseEngineKind.Gecko, original.Engine);
        Assert.Equal(BrowseEngineState.Unsupported, original.EngineState);
        Assert.Empty(factory.Requests);
        var switched = await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        Assert.Equal(original.Id, switched.SelectedTabId);
        Assert.Equal(BrowseEngineState.Ready, switched.SelectedTab.EngineState);
        var request = Assert.Single(factory.Requests);
        Assert.Equal(original.Id, request.TabId);
        Assert.Equal(Path.Combine(paths.BrowserProfileDirectory, "engines", "chromium"), request.ProfileDirectory);
        Assert.Same(factory.Hosts[0], chrome.ObserveOriginalEngine(original.Id));
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Gecko);
        Assert.Equal(original.Id, chrome.State.SelectedTabId);
        Assert.Equal(BrowseEngineState.Unsupported, chrome.State.SelectedTab.EngineState);
        Assert.Equal(1, factory.Hosts[0].CloseCalls);
    }

    [Fact]
    public async Task Exact_drained_chromium_startup_keeps_gecko_tab_and_allows_close()
    {
        var paths = new PreservedPaths();
        var failure = new ChromiumPreHandshakeUnavailable(new InvalidOperationException("No local endpoint."));
        var factory = new ChromiumFixtureFactory { StartupFailure = _ => failure };
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        var previous = chrome.State.SelectedTab;
        var result = await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        Assert.Equal(previous.Id, result.SelectedTab.Id);
        Assert.Equal(previous.Address, result.SelectedTab.Address);
        Assert.Equal(BrowseEngineKind.Gecko, result.SelectedTab.Engine);
        Assert.Equal(BrowseEngineState.Unsupported, result.SelectedTab.EngineState);
        Assert.Equal("Chromium could not start. This tab kept its previous engine and address.", result.SelectedTab.Status);
        var source = Assert.Single(chrome.DrainedEngineStartupFailures);
        Assert.Same(failure, Assert.Single(source.Exception!.InnerExceptions));
        Assert.DoesNotContain(source, chrome.OriginalContentTransitions);
        Assert.False((await new BrowseEnginePreferencesStore(paths).LoadAsync(CancellationToken.None))
            .TabOverrides?.ContainsKey(previous.Id) ?? false);
    }

    [Fact]
    public async Task Drained_chromium_start_from_native_page_retains_url_and_retry_succeeds()
    {
        // V8 s3.B.a.iii.6/.8: failed activation retains the requested URL with a
        // concise reason and a retry route, like an absent engine — it must not
        // discard the address behind a generic action failure.
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        await chrome.NavigateAsync("browse://bookmarks");
        var tabId = chrome.State.SelectedTabId;
        var failure = new ChromiumPreHandshakeUnavailable(new InvalidOperationException("No local endpoint."));
        factory.StartupFailure = _ => failure;
        var result = await chrome.NavigateAsync("https://destination.example/");
        Assert.Equal(tabId, result.SelectedTab.Id);
        Assert.Equal(BrowseEngineKind.Chromium, result.SelectedTab.Engine);
        Assert.Equal(BrowseEngineState.Unsupported, result.SelectedTab.EngineState);
        Assert.Equal(new Uri("https://destination.example/"), result.SelectedTab.Address.WebUri);
        Assert.Equal("Fixture has no Chromium", result.SelectedTab.Status);
        Assert.Same(failure, Assert.Single(Assert.Single(chrome.DrainedEngineStartupFailures).Exception!.InnerExceptions));
        factory.StartupFailure = null;
        var retried = await chrome.NavigateAsync("https://destination.example/");
        Assert.Equal(tabId, retried.SelectedTab.Id);
        Assert.Equal(BrowseEngineState.Ready, retried.SelectedTab.EngineState);
        Assert.Same(factory.Hosts.Last(), chrome.ObserveOriginalEngine(tabId));
    }

    [Fact]
    public async Task Drained_chromium_start_in_new_tab_retains_tab_and_url_for_retry()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetDefaultEngineAsync(BrowseEngineKind.Chromium);
        var failure = new ChromiumPreHandshakeUnavailable(new InvalidOperationException("No local endpoint."));
        factory.StartupFailure = _ => failure;
        var result = await chrome.OpenContentAsync(AppContentAddress.Parse("https://newtab.example/"), openInNewTab: true);
        Assert.Equal(2, result.Tabs.Count);
        Assert.Equal(BrowseEngineKind.Chromium, result.SelectedTab.Engine);
        Assert.Equal(BrowseEngineState.Unsupported, result.SelectedTab.EngineState);
        Assert.Equal(new Uri("https://newtab.example/"), result.SelectedTab.Address.WebUri);
        Assert.Equal("Fixture has no Chromium", result.SelectedTab.Status);
        Assert.Same(failure, Assert.Single(Assert.Single(chrome.DrainedEngineStartupFailures).Exception!.InnerExceptions));
        factory.StartupFailure = null;
        var retried = await chrome.NavigateAsync("https://newtab.example/");
        Assert.Equal(BrowseEngineState.Ready, retried.SelectedTab.EngineState);
        Assert.Same(factory.Hosts.Last(), chrome.ObserveOriginalEngine(retried.SelectedTab.Id));
    }

    [Fact]
    public async Task Startup_cleanup_sibling_is_not_mistaken_for_a_drained_switch()
    {
        var failure = new ChromiumPreHandshakeUnavailable(new InvalidOperationException("No local endpoint."));
        var cleanup = new IOException("The owned startup did not close.");
        var factory = new ChromiumFixtureFactory { StartupFailure = _ => new AggregateException(failure, cleanup) };
        var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), factory);
        RetainedFailedOwners.Add(chrome);
        await Assert.ThrowsAsync<AggregateException>(() => chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium));
        Assert.Empty(chrome.DrainedEngineStartupFailures);
        var close = await Assert.ThrowsAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
        Assert.Contains(cleanup, close.Flatten().InnerExceptions);
    }

    [Fact]
    public async Task Failed_rollback_blocks_close_even_after_a_drained_startup()
    {
        var startup = new ChromiumPreHandshakeUnavailable(new InvalidOperationException("No local endpoint."));
        var rollback = new IOException("Original engine could not be restored.");
        var factory = new ChromiumFixtureFactory(includeGecko: true);
        var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), factory);
        RetainedFailedOwners.Add(chrome);
        factory.StartupFailure = request => request.Engine == BrowseEngineKind.Chromium ? startup : rollback;
        var failure = await Assert.ThrowsAsync<AggregateException>(() => chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium));
        Assert.Contains(rollback, failure.InnerExceptions);
        Assert.Empty(chrome.DrainedEngineStartupFailures);
        var close = await Assert.ThrowsAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
        Assert.Contains(rollback, close.Flatten().InnerExceptions);
    }

    [Fact]
    public async Task Only_actual_committed_source_records_history_and_restores_same_tab()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        var chrome = await BrowseChrome.CreateAsync(paths, factory);
        var tabId = chrome.State.SelectedTabId;
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        await chrome.NavigateAsync("https://requested.example/path");
        Assert.Empty(chrome.State.History);
        factory.Hosts[0].CommitFixturePage(new Uri("https://committed.example/final"), "Committed title");
        var actualSources = chrome.OriginalNativeSources.ToArray();
        Assert.NotEmpty(actualSources); await Task.WhenAll(actualSources);
        var history = Assert.Single(chrome.State.History);
        Assert.Equal("https://committed.example/final", history.Address);
        Assert.Equal("Committed title", history.Title);
        Assert.Equal(new Uri(history.Address), chrome.State.SelectedTab.Address.WebUri);
        var close = chrome.DisposeAsync().AsTask(); await close;
        Assert.Same(close, chrome.OriginalClose);
        await using var restored = await BrowseChrome.CreateAsync(paths);
        Assert.Equal(tabId, restored.State.SelectedTabId);
        Assert.Equal(new Uri(history.Address), restored.State.SelectedTab.Address.WebUri);
        Assert.Equal(history, Assert.Single(restored.State.History));
    }

    [Fact]
    public async Task Page_commit_observers_can_read_original_sources_from_another_thread_before_returning()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        var tabId = chrome.State.SelectedTabId;
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        using var readerEntered = new ManualResetEventSlim();
        using var readerCompleted = new ManualResetEventSlim();
        Task<(Task? Close, IReadOnlyList<Task> Sources)>? readback = null;
        Task? originalCommit = null;
        var observed = 0; var readerStarted = false; var completedDuringNotification = false;
        void Observe(object? sender, BrowseChromeSnapshot snapshot)
        {
            var pending = chrome.OriginalNativeSources.FirstOrDefault(source => !source.IsCompleted);
            if (pending is null || Interlocked.CompareExchange(ref observed, 1, 0) != 0) return;
            originalCommit = pending;
            // A workspace observer may already own its own source gate while reading
            // these public lifetime observations. Use a dedicated reader so thread-pool
            // scheduling cannot impersonate the native lock inversion.
            readback = Task.Factory.StartNew(() =>
            {
                readerEntered.Set();
                var result = (chrome.OriginalClose, chrome.OriginalNativeSources);
                readerCompleted.Set();
                return result;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            readerStarted = readerEntered.Wait(TimeSpan.FromSeconds(5));
            completedDuringNotification = readerCompleted.Wait(TimeSpan.FromSeconds(5));
            // Return even on RED, releasing the publisher so the real commit and
            // reader can settle; this regression must not leave a deadlocked test host.
        }
        chrome.StateChanged += Observe;
        try
        {
            factory.Hosts[0].CommitFixturePage(new Uri("https://committed.example/observer"), "Observed commit");
            Assert.NotNull(readback); Assert.NotNull(originalCommit);
            var observation = await readback.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.WhenAll(chrome.OriginalNativeSources.ToArray()).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(readerStarted, "The cross-thread observer must enter before the notification returns.");
            Assert.True(completedDuringNotification, "Page-commit publication blocked cross-thread lifetime observation until its callback returned.");
            Assert.Null(observation.Close);
            Assert.Contains(originalCommit, observation.Sources);
        }
        finally { chrome.StateChanged -= Observe; }
        var history = Assert.Single(chrome.State.History);
        Assert.Equal("https://committed.example/observer", history.Address);
        Assert.Equal("Observed commit", history.Title);
        await chrome.DisposeAsync();
        await using var restored = await BrowseChrome.CreateAsync(paths);
        Assert.Equal(tabId, restored.State.SelectedTabId);
        Assert.Equal(new Uri(history.Address), restored.State.SelectedTab.Address.WebUri);
        Assert.Equal(history, Assert.Single(restored.State.History));
    }

    [Fact]
    public async Task Page_commit_notification_failure_stays_on_the_original_source_and_close()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        var chrome = await BrowseChrome.CreateAsync(paths, factory); RetainedFailedOwners.Add(chrome);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        var failure = new InvalidOperationException("Fixture page-commit observer failed.");
        Task? originalCommit = null;
        void Observe(object? sender, BrowseChromeSnapshot snapshot)
        {
            originalCommit = chrome.OriginalNativeSources.FirstOrDefault(source => !source.IsCompleted);
            if (originalCommit is not null) throw failure;
        }
        chrome.StateChanged += Observe;
        try
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                factory.Hosts[0].CommitFixturePage(new Uri("https://failure.example/observer"), "Observer failure")));
        }
        finally { chrome.StateChanged -= Observe; }
        Assert.NotNull(originalCommit);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => originalCommit));
        var close = chrome.DisposeAsync().AsTask();
        var closeFailure = await Assert.ThrowsAsync<AggregateException>(() => close);
        Assert.Contains(failure, closeFailure.Flatten().InnerExceptions);
        Assert.Same(close, chrome.OriginalClose);
        Assert.Contains(originalCommit, chrome.OriginalNativeSources);
        Assert.Empty(chrome.State.History);
    }

    [Fact]
    public async Task Private_commit_uses_private_profile_and_never_persists_visit_or_private_tab()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetDefaultEngineAsync(BrowseEngineKind.Chromium);
        var tab = (await chrome.NewTabAsync(true)).SelectedTab;
        var request = Assert.Single(factory.Requests);
        Assert.Equal(BrowserTabPrivacy.Private, request.Privacy);
        Assert.NotEqual(Path.Combine(paths.BrowserProfileDirectory, "engines", "chromium"), request.ProfileDirectory);
        factory.Hosts[0].CommitFixturePage(new Uri("https://private.example/secret"), "Private title");
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        Assert.Empty(chrome.State.History);
        await chrome.DisposeAsync();
        await using var restored = await BrowseChrome.CreateAsync(paths);
        Assert.Empty(restored.State.History);
        Assert.DoesNotContain(restored.State.Tabs, item => item.Id == tab.Id || item.Privacy == BrowserTabPrivacy.Private);
    }

    [Fact]
    public async Task Permission_observation_requires_same_current_engine_and_origin()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        var host = factory.Hosts[0];
        host.CommitFixturePage(new Uri("https://allowed.example/path"), "Allowed");
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        await chrome.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Allow);
        var id = chrome.State.SelectedTabId;
        Assert.Equal(BrowserSitePermissionDecision.Allow, chrome.ObserveOriginPermission(id, host, new Uri("https://allowed.example/other"), BrowserSitePermissionKind.Camera));
        Assert.Equal(BrowserSitePermissionDecision.Deny, chrome.ObserveOriginPermission(id, host, new Uri("https://foreign.example/"), BrowserSitePermissionKind.Camera));
        Assert.Equal(BrowserSitePermissionDecision.Deny, chrome.ObserveOriginPermission(id, new FixtureTab(factory.Requests[0]), new Uri("https://allowed.example/"), BrowserSitePermissionKind.Camera));
    }

    [Fact]
    public async Task Original_history_write_failure_is_retained_through_same_failed_close()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        var chrome = await BrowseChrome.CreateAsync(paths, factory); RetainedFailedOwners.Add(chrome);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        // A fixture-owned directory occupies the actual shared store target.
        // No source or stored data is removed to manufacture the failure.
        Directory.CreateDirectory(Path.Combine(paths.DataDirectory, "browser-data.json"));
        factory.Hosts[0].CommitFixturePage(new Uri("https://failure.example/"), "Failure");
        var originalSources = chrome.OriginalNativeSources; Assert.NotEmpty(originalSources);
        var original = originalSources[0];
        await Assert.ThrowsAnyAsync<Exception>(() => original);
        Assert.True(original.IsFaulted);
        var close = chrome.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<AggregateException>(() => close);
        Assert.Same(close, chrome.DisposeAsync().AsTask());
        Assert.Same(close, chrome.OriginalClose);
        Assert.Contains(original, chrome.OriginalNativeSources);
        Assert.Single(chrome.State.Tabs);
    }

    [Fact]
    public async Task Failed_original_engine_close_keeps_same_renderer_tab_and_close_task()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        var chrome = await BrowseChrome.CreateAsync(paths, factory); RetainedFailedOwners.Add(chrome);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        var host = factory.Hosts[0]; var failure = new IOException("Original fixture renderer close failed.");
        host.OriginalCloseSource.SetException(failure);
        var originalClose = chrome.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<AggregateException>(() => originalClose);
        Assert.Same(originalClose, chrome.DisposeAsync().AsTask());
        Assert.Same(host, chrome.ObserveOriginalEngine(chrome.State.SelectedTabId));
        Assert.Contains(host.OriginalCloseSource.Task, chrome.OriginalNativeSources);
        Assert.Equal(1, host.CloseCalls);
        Assert.Same(failure, host.OriginalCloseSource.Task.Exception!.InnerException);
    }

    [Fact]
    public async Task Site_preference_reset_removes_only_site_policy_and_returns_same_tab_to_default()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        var originalId = chrome.State.SelectedTabId;
        await chrome.SetSiteEngineAsync(BrowseEngineKind.Chromium);
        Assert.Equal(BrowseEngineKind.Chromium, chrome.State.SelectedTab.Engine);
        var configured = await new BrowseEnginePreferencesStore(paths).LoadAsync(CancellationToken.None);
        Assert.Single(configured.SiteOverrides); Assert.DoesNotContain(originalId, configured.TabOverrides!.Keys);
        await chrome.ResetSiteEngineAsync();
        Assert.Equal(originalId, chrome.State.SelectedTabId);
        Assert.Equal(BrowseEngineKind.Gecko, chrome.State.SelectedTab.Engine);
        Assert.Equal(BrowseEngineState.Unsupported, chrome.State.SelectedTab.EngineState);
        var reset = await new BrowseEnginePreferencesStore(paths).LoadAsync(CancellationToken.None);
        Assert.Empty(reset.SiteOverrides); Assert.DoesNotContain(originalId, reset.TabOverrides!.Keys);
    }

    [Fact]
    public async Task Site_reset_preserves_existing_explicit_tab_override_and_native_renderer()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
        var originalId = chrome.State.SelectedTabId; var originalRenderer = Assert.Single(factory.Hosts);
        await chrome.SetSiteEngineAsync(BrowseEngineKind.Gecko);
        await chrome.ResetSiteEngineAsync();
        Assert.Equal(BrowseEngineKind.Chromium, chrome.State.SelectedTab.Engine);
        Assert.Same(originalRenderer, chrome.ObserveOriginalEngine(originalId));
        var reset = await new BrowseEnginePreferencesStore(paths).LoadAsync(CancellationToken.None);
        Assert.Empty(reset.SiteOverrides); Assert.Equal(BrowseEngineKind.Chromium, reset.TabOverrides![originalId]);
    }

    [Theory]
    [InlineData("https://other.example/")]
    [InlineData("http://allowed.example/")]
    [InlineData("https://allowed.example:8443/")]
    public async Task Private_permission_grants_are_scoped_to_the_original_origin(string otherOrigin)
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetDefaultEngineAsync(BrowseEngineKind.Chromium);
        var tab = (await chrome.NewTabAsync(true)).SelectedTab;
        var host = Assert.Single(factory.Hosts);
        host.CommitFixturePage(new Uri("https://allowed.example/first"), "Private");
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        await chrome.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Allow);
        Assert.Equal(BrowserSitePermissionDecision.Allow,
            chrome.ObserveOriginPermission(tab.Id, host, new Uri("https://allowed.example/second"), BrowserSitePermissionKind.Camera));

        host.CommitFixturePage(new Uri(otherOrigin), "Other private origin");
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        Assert.Equal(BrowserSitePermissionDecision.Ask,
            chrome.ObserveOriginPermission(tab.Id, host, new Uri(otherOrigin), BrowserSitePermissionKind.Camera));
        await chrome.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Deny);

        host.CommitFixturePage(new Uri("https://allowed.example/return"), "Original private origin");
        await Task.WhenAll(chrome.OriginalNativeSources.ToArray());
        Assert.Equal(BrowserSitePermissionDecision.Allow,
            chrome.ObserveOriginPermission(tab.Id, host, new Uri("https://allowed.example/"), BrowserSitePermissionKind.Camera));
        Assert.Empty(chrome.State.Permissions);
        Assert.False(File.Exists(Path.Combine(paths.DataDirectory, "browser-site-permissions.json")));
    }

    [Fact]
    public async Task Cancelled_private_permission_does_not_grant_access()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, factory);
        await chrome.SetDefaultEngineAsync(BrowseEngineKind.Chromium);
        var tab = (await chrome.NewTabAsync(true)).SelectedTab;
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chrome.SetPermissionAsync(
            BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Allow, cancelled.Token));
        Assert.Equal(BrowserSitePermissionDecision.Ask, chrome.ObserveOriginPermission(tab.Id,
            factory.Hosts[0], tab.Address.WebUri!, BrowserSitePermissionKind.Camera));
    }

    private sealed class ChromiumFixtureFactory(bool includeGecko = false) : IBrowseEngineHostFactory, IBrowseEngineAvailability
    {
        public bool IsSupported => true;
        public string UnsupportedReason => "Fixture Chromium only";
        public List<BrowseEngineTabRequest> Requests { get; } = [];
        public List<FixtureTab> Hosts { get; } = [];
        public BrowseEngineKind? FailEngine { get; set; }
        public Func<BrowseEngineTabRequest, Exception?>? StartupFailure { get; set; }
        public bool IsEngineSupported(BrowseEngineKind engine) => includeGecko || engine == BrowseEngineKind.Chromium;
        public string UnsupportedReasonFor(BrowseEngineKind engine) => "Fixture has no " + engine;
        public Task<IBrowseEngineTab> CreateAsync(BrowseEngineTabRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Requests.Add(request);
            if (request.Engine == FailEngine) throw new IOException("Fixture engine startup failed.");
            if (StartupFailure?.Invoke(request) is { } failure) return Task.FromException<IBrowseEngineTab>(failure);
            var host = new FixtureTab(request); Hosts.Add(host);
            return Task.FromResult<IBrowseEngineTab>(host);
        }
    }
    private sealed class FixtureTab(BrowseEngineTabRequest request) : IBrowseEngineTab, IBrowseOriginalPageCommitSource
    {
        public BrowserSnapshot State { get; private set; } = new(request.InitialAddress, "Fixture page", false, false, false, "Fixture engine attached");
        public event EventHandler<BrowserSnapshot>? StateChanged;
        public event EventHandler<BrowserSnapshot>? PageCommitted;
        public event EventHandler<BrowsePopupRequest>? PopupRequested { add { } remove { } }
        public event EventHandler<BrowseEngineCrash>? Crashed { add { } remove { } }
        public int CloseCalls { get; private set; }
        public List<string> WebNavigationCalls { get; } = [];
        public TaskCompletionSource OriginalCloseSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void CommitFixturePage(Uri address, string title)
        {
            State = State with { Address = address, Title = title, IsLoading = false };
            StateChanged?.Invoke(this, State); PageCommitted?.Invoke(this, State);
        }
        public Task NavigateAsync(Uri address, CancellationToken token)
        { token.ThrowIfCancellationRequested(); State = State with { Address = address, IsLoading = true }; StateChanged?.Invoke(this, State); return Task.CompletedTask; }
        public Task GoBackAsync(CancellationToken token) { WebNavigationCalls.Add("back"); return Task.CompletedTask; }
        public Task GoForwardAsync(CancellationToken token) { WebNavigationCalls.Add("forward"); return Task.CompletedTask; }
        public Task ReloadAsync(CancellationToken token) { WebNavigationCalls.Add("reload"); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken token) { WebNavigationCalls.Add("stop"); return Task.CompletedTask; }
        public Exception? ScriptFailure { get; set; }
        public List<string> Scripts { get; } = [];
        public Task<string?> ExecuteScriptAsync(string script, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Scripts.Add(script);
            return ScriptFailure is { } failure ? Task.FromException<string?>(failure)
                : Task.FromResult<string?>(script.Contains("'zoomed'", StringComparison.Ordinal) ? "zoomed" : "found");
        }
        public Task OpenDeveloperToolsAsync(CancellationToken token) => Task.CompletedTask;
        public ValueTask DisposeAsync()
        { CloseCalls++; OriginalCloseSource.TrySetResult(); return new(OriginalCloseSource.Task); }
    }
    private sealed class PreservedPaths : IAppPaths
    {
        public PreservedPaths()
        { DataDirectory = Path.Combine(Path.GetTempPath(), "browse-native-source-fixture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(DataDirectory); }
        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "fixture.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
    }
}
