using Haven.Browser;
using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeOwnershipTests
{
    [Fact]
    public async Task Canonical_session_projection_replaces_tab_storage_and_preserves_original_browser_data()
    {
        var paths = new PreservedPaths(); var legacyId = Guid.NewGuid(); var webId = Guid.NewGuid(); var appId = Guid.NewGuid();
        using (var data = new BrowserDataService(paths))
        {
            await data.SaveTabsAsync([new(legacyId, "Legacy", "https://legacy.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)], default);
            await data.AddBookmarkAsync("Original bookmark", "https://bookmark.example/", "", default);
            await data.RecordVisitAsync("Original history", "https://history.example/", false, default);
        }
        var session = new TabSessionFixture(new([
            new(webId, "Web", "https://projected.example/", BrowserTabPrivacy.Standard, "original-group", DateTimeOffset.UtcNow) { ProfileId = "profile" },
            new(appId, "Assistant", "9to1://assistants/library/id", BrowserTabPrivacy.Standard, "original-group", DateTimeOffset.UtcNow) { ProfileId = "profile" },
            new(Guid.NewGuid(), "Private", "https://private.example/", BrowserTabPrivacy.Private, "", DateTimeOffset.UtcNow)
        ], appId));
        var apps = new AppFixtureFactory();
        await using var chrome = await BrowseChrome.CreateAsync(paths, appContentFactory: apps, homeProfileId: "profile", tabSessionPersistence: session);
        Assert.Equal(appId, chrome.State.SelectedTabId); Assert.Equal(2, chrome.State.Tabs.Count);
        Assert.Equal("9to1://spaces/assistants/library/id", Assert.Single(apps.Requests).Address.Value);
        Assert.Single(chrome.State.Bookmarks); Assert.Single(chrome.State.History);
        Assert.Equal(appId, session.Saves[^1].SelectedTabId);
        await chrome.SelectTabAsync(webId);
        Assert.Equal(webId, session.Saves[^1].SelectedTabId);
        Assert.All(session.Saves[^1].Tabs, tab => Assert.Equal("original-group", tab.Group));
        await chrome.NewTabAsync(true);
        Assert.Null(session.Saves[^1].SelectedTabId);
        Assert.DoesNotContain(session.Saves[^1].Tabs, tab => tab.Privacy == BrowserTabPrivacy.Private);
        using var originalStore = new BrowserDataService(paths);
        Assert.Equal(legacyId, Assert.Single(originalStore.Tabs).Id);
        Assert.Single(originalStore.Bookmarks); Assert.Single(originalStore.History);
    }

    [Fact]
    public async Task Canonical_session_selection_save_retains_the_actual_pending_owner_task()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "First", "https://first.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Second", "https://second.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);
        var actualSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); session.NextSave = actualSave.Task;
        var observations = new List<Guid>();
        chrome.StateChanged += (_, snapshot) => observations.Add(snapshot.SelectedTabId);
        var selection = chrome.SelectTabAsync(second);
        try
        {
            Assert.False(selection.IsCompleted); Assert.Contains(actualSave.Task, chrome.OriginalNativeSources);
            Assert.Equal(second, session.Saves[^1].SelectedTabId);
            // The actual selection is observable before the storage owner replies,
            // without treating that observation as a successful save.
            Assert.Equal(second, Assert.Single(observations));
            Assert.False(actualSave.Task.IsCompleted);
        }
        finally { actualSave.TrySetResult(); await selection; }
        Assert.Equal(new[] { second, second }, observations);
        Assert.Equal(second, chrome.State.SelectedTabId);
    }

    [Fact]
    public async Task Canonical_pending_selection_joins_save_even_if_early_observer_fails()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "First", "https://first.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Second", "https://second.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);
        var actualSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.NextSave = actualSave.Task;
        var originalFailure = new IOException("Selection observer failed");
        EventHandler<BrowseChromeSnapshot> observer = (_, _) => throw originalFailure;
        chrome.StateChanged += observer;
        var selection = chrome.SelectTabAsync(second);
        try
        {
            Assert.False(selection.IsCompleted);
            Assert.Contains(actualSave.Task, chrome.OriginalNativeSources);
            Assert.Equal(second, session.Saves[^1].SelectedTabId);
            actualSave.SetResult();
            Assert.Same(originalFailure, await Assert.ThrowsAsync<IOException>(() => selection));
        }
        finally
        {
            chrome.StateChanged -= observer;
            actualSave.TrySetResult();
        }
        Assert.Equal(second, chrome.State.SelectedTabId);
    }

    [Fact]
    public async Task Canonical_pending_selection_retains_both_observer_and_save_failures()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "First", "https://first.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Second", "https://second.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);
        RetainedFailedOwners.Add(chrome);
        var actualSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.NextSave = actualSave.Task;
        var observerFailure = new IOException("Selection observer failed");
        var saveFailure = new IOException("Selection save failed");
        EventHandler<BrowseChromeSnapshot> observer = (_, _) => throw observerFailure;
        chrome.StateChanged += observer;
        var selection = chrome.SelectTabAsync(second);
        try
        {
            Assert.False(selection.IsCompleted);
            Assert.Contains(actualSave.Task, chrome.OriginalNativeSources);
            actualSave.SetException(saveFailure);
            var failure = await Assert.ThrowsAsync<AggregateException>(() => selection);
            Assert.Contains(observerFailure, failure.InnerExceptions);
            Assert.Contains(saveFailure, failure.InnerExceptions);
        }
        finally
        {
            chrome.StateChanged -= observer;
            actualSave.TrySetException(saveFailure);
        }
        var retirement = await Assert.ThrowsAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
        Assert.Contains(saveFailure, retirement.Flatten().InnerExceptions);
    }

    [Fact]
    public async Task Canonical_session_save_failure_remains_in_original_retirement_evidence()
    {
        // Selecting the already-selected tab is a deliberate no-op (nothing to persist);
        // the save-failure evidence is therefore exercised through a real selection change.
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "First", "https://first.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Second", "https://second.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);
        RetainedFailedOwners.Add(chrome);
        var failure = new IOException("Canonical session write failed"); var actual = Task.FromException(failure); session.NextSave = actual;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => chrome.SelectTabAsync(second)));
        Assert.Contains(actual, chrome.OriginalNativeSources);
        var close = await Assert.ThrowsAsync<AggregateException>(() => chrome.DisposeAsync().AsTask());
        Assert.Contains(failure, close.Flatten().InnerExceptions);
    }

    [Fact]
    public async Task Standard_engine_storage_isolated_by_profile_and_stable_across_restart()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        const string currentProfile = "profile-current";
        const string otherProfile = "profile-other";
        await new BrowseEnginePreferencesStore(paths).SaveAsync(new(BrowseEngineKind.Chromium,
            new Dictionary<string, BrowseEngineKind>()));
        var currentFirst = Guid.NewGuid(); var other = Guid.NewGuid(); var currentSecond = Guid.NewGuid();
        var projection = new BrowseTabSessionProjection([
            new(currentFirst, "Current profile", "https://one.example/", BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = currentProfile },
            new(other, "Other profile", "https://two.example/", BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = otherProfile },
            new(currentSecond, "Current profile again", "https://three.example/", BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = currentProfile }
        ], currentFirst);
        Directory.CreateDirectory(paths.BrowserProfileDirectory);
        var legacyData = Path.Combine(paths.BrowserProfileDirectory, "legacy-profile-data.fixture");
        await File.WriteAllTextAsync(legacyData, "keep existing default-profile data");
        var currentProfileRoot = BrowserProfileStorage.ResolveProfileDirectory(paths, currentProfile);
        Assert.NotEqual(paths.BrowserProfileDirectory, currentProfileRoot);
        var currentDirectory = Path.Combine(currentProfileRoot, "engines", "chromium");
        string otherDirectory;

        await using (var firstRun = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: new TabSessionFixture(projection)))
        {
            Assert.Equal(currentDirectory, factory.Requests[0].ProfileDirectory);
            otherDirectory = factory.Requests[1].ProfileDirectory;
            Assert.Equal(currentDirectory, factory.Requests[2].ProfileDirectory);
            Assert.NotEqual(currentDirectory, otherDirectory);
            Assert.StartsWith(
                Path.Combine(paths.BrowserProfileDirectory, "profiles") + Path.DirectorySeparatorChar,
                otherDirectory,
                StringComparison.Ordinal);
            Assert.Equal("keep existing default-profile data", await File.ReadAllTextAsync(legacyData));
        }

        await using var restarted = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: new TabSessionFixture(projection));
        Assert.Equal(currentDirectory, factory.Requests[3].ProfileDirectory);
        Assert.Equal(otherDirectory, factory.Requests[4].ProfileDirectory);
        Assert.Equal(currentDirectory, factory.Requests[5].ProfileDirectory);
        Assert.Equal("keep existing default-profile data", await File.ReadAllTextAsync(legacyData));
    }

    [Fact]
    public async Task Site_permissions_are_profile_scoped_and_legacy_decisions_stay_with_current_profile()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        const string currentProfile = "permission-profile-current";
        const string otherProfile = "permission-profile-other";
        var legacyOrigin = new Uri("https://legacy.example/");
        var currentOrigin = new Uri("https://one.example/");
        var otherOrigin = new Uri("https://one.example/");
        using (var legacy = new BrowserSitePermissionStore(paths, currentProfile, currentProfile))
            await legacy.SetDecisionAsync(legacyOrigin, BrowserSitePermissionKind.Camera,
                BrowserSitePermissionDecision.Deny, default);
        await new BrowseEnginePreferencesStore(paths).SaveAsync(new(BrowseEngineKind.Chromium,
            new Dictionary<string, BrowseEngineKind>()));
        var currentId = Guid.NewGuid(); var otherId = Guid.NewGuid();
        var projection = new BrowseTabSessionProjection([
            new(currentId, "Current profile", currentOrigin.AbsoluteUri, BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = currentProfile },
            new(otherId, "Other profile", otherOrigin.AbsoluteUri, BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = otherProfile }
        ], currentId);

        await using (var chrome = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: new TabSessionFixture(projection)))
        {
            await chrome.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Allow);
            Assert.Equal(BrowserSitePermissionDecision.Allow, chrome.ObserveOriginPermission(currentId,
                chrome.ObserveOriginalEngine(currentId)!, currentOrigin, BrowserSitePermissionKind.Camera));
            Assert.Contains(chrome.State.Permissions, permission => permission.Origin == "https://legacy.example");

            await chrome.SelectTabAsync(otherId);
            Assert.Equal(BrowserSitePermissionDecision.Ask, chrome.ObserveOriginPermission(otherId,
                chrome.ObserveOriginalEngine(otherId)!, otherOrigin, BrowserSitePermissionKind.Camera));
            Assert.Empty(chrome.State.Permissions);
            await chrome.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Deny);
            await chrome.SelectTabAsync(currentId);
            Assert.Equal(BrowserSitePermissionDecision.Allow, chrome.ObserveOriginPermission(currentId,
                chrome.ObserveOriginalEngine(currentId)!, currentOrigin, BrowserSitePermissionKind.Camera));
            Assert.Contains(chrome.State.Permissions, permission => permission.Origin == "https://legacy.example" &&
                permission.Decision == BrowserSitePermissionDecision.Deny);
        }

        await using var restarted = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: new TabSessionFixture(projection));
        Assert.Equal(BrowserSitePermissionDecision.Allow, restarted.ObserveOriginPermission(currentId,
            restarted.ObserveOriginalEngine(currentId)!, currentOrigin, BrowserSitePermissionKind.Camera));
        Assert.Contains(restarted.State.Permissions, permission => permission.Origin == "https://legacy.example" &&
            permission.Decision == BrowserSitePermissionDecision.Deny);
        await restarted.SelectTabAsync(otherId);
        Assert.Equal(BrowserSitePermissionDecision.Deny, restarted.ObserveOriginPermission(otherId,
            restarted.ObserveOriginalEngine(otherId)!, otherOrigin, BrowserSitePermissionKind.Camera));
        Assert.DoesNotContain(restarted.State.Permissions, permission => permission.Origin == "https://legacy.example");
    }

    [Fact]
    public async Task Legacy_browser_storage_stays_with_its_recorded_profile_when_home_profile_changes()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        const string profileA = "legacy-owner-a"; const string profileB = "new-home-profile-b";
        await new BrowseEnginePreferencesStore(paths).SaveAsync(new(BrowseEngineKind.Chromium,
            new Dictionary<string, BrowseEngineKind>()));
        var origin = new Uri("https://shared-origin.example/"); var tabA = Guid.NewGuid(); var tabB = Guid.NewGuid();
        var onlyA = new BrowseTabSessionProjection([
            new(tabA, "A", origin.AbsoluteUri, BrowserTabPrivacy.Standard, string.Empty, DateTimeOffset.UtcNow)
            { ProfileId = profileA }
        ], tabA);
        string legacyBytes; string legacyEngineDirectory;
        await using (var firstA = await BrowseChrome.CreateAsync(paths, factory, homeProfileId: profileA,
            tabSessionPersistence: new TabSessionFixture(onlyA)))
        {
            legacyEngineDirectory = factory.Requests[0].ProfileDirectory;
            Assert.Equal(Path.Combine(paths.BrowserProfileDirectory, "engines", "chromium"), legacyEngineDirectory);
            await firstA.SetPermissionAsync(BrowserSitePermissionKind.Camera, BrowserSitePermissionDecision.Allow);
            Assert.Equal(BrowserSitePermissionDecision.Allow, firstA.ObserveOriginPermission(tabA,
                firstA.ObserveOriginalEngine(tabA)!, origin, BrowserSitePermissionKind.Camera));
        }
        var permissionFile = Path.Combine(paths.DataDirectory, "browser-site-permissions.json");
        legacyBytes = Convert.ToBase64String(await File.ReadAllBytesAsync(permissionFile));

        var bothProfiles = new BrowseTabSessionProjection([
            new(tabA, "A", origin.AbsoluteUri, BrowserTabPrivacy.Standard, string.Empty, DateTimeOffset.UtcNow)
            { ProfileId = profileA },
            new(tabB, "B", origin.AbsoluteUri, BrowserTabPrivacy.Standard, string.Empty, DateTimeOffset.UtcNow)
            { ProfileId = profileB }
        ], tabB);
        await using (var homeB = await BrowseChrome.CreateAsync(paths, factory, homeProfileId: profileB,
            tabSessionPersistence: new TabSessionFixture(bothProfiles)))
        {
            Assert.Equal(BrowserSitePermissionDecision.Ask, homeB.ObserveOriginPermission(tabB,
                homeB.ObserveOriginalEngine(tabB)!, origin, BrowserSitePermissionKind.Camera));
            Assert.Empty(homeB.State.Permissions);
            Assert.NotEqual(legacyEngineDirectory, factory.Requests[^1].ProfileDirectory);
            Assert.StartsWith(Path.Combine(paths.BrowserProfileDirectory, "profiles") + Path.DirectorySeparatorChar,
                factory.Requests[^1].ProfileDirectory, StringComparison.Ordinal);
            await homeB.SelectTabAsync(tabA);
            Assert.Equal(BrowserSitePermissionDecision.Allow, homeB.ObserveOriginPermission(tabA,
                homeB.ObserveOriginalEngine(tabA)!, origin, BrowserSitePermissionKind.Camera));
            Assert.Contains(homeB.State.Permissions, item => item.Decision == BrowserSitePermissionDecision.Allow);
        }

        Assert.Equal(legacyBytes, Convert.ToBase64String(await File.ReadAllBytesAsync(permissionFile)));
        await using var homeAAgain = await BrowseChrome.CreateAsync(paths, factory, homeProfileId: profileA,
            tabSessionPersistence: new TabSessionFixture(onlyA));
        Assert.Equal(legacyEngineDirectory, factory.Requests[^1].ProfileDirectory);
        Assert.Equal(BrowserSitePermissionDecision.Allow, homeAAgain.ObserveOriginPermission(tabA,
            homeAAgain.ObserveOriginalEngine(tabA)!, origin, BrowserSitePermissionKind.Camera));
    }

    [Fact]
    public async Task Unattributed_legacy_data_is_reported_and_never_autoassigned_to_a_profile()
    {
        var paths = new PreservedPaths();
        using (var legacy = new BrowserSitePermissionStore(paths))
            await legacy.SetDecisionAsync(new Uri("https://legacy.example/"), BrowserSitePermissionKind.Camera,
                BrowserSitePermissionDecision.Allow, default);
        var original = File.ReadAllBytes(Path.Combine(paths.DataDirectory, "browser-site-permissions.json"));
        Assert.True(BrowserProfileStorage.HasUnassignedLegacyData(paths));
        var profileDirectory = BrowserProfileStorage.ResolveProfileDirectory(paths, "unverified-profile");
        Assert.NotEqual(paths.BrowserProfileDirectory, profileDirectory);
        Assert.True(BrowserProfileStorage.HasUnassignedLegacyData(paths));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(paths.DataDirectory, "browser-site-permissions.json")));
    }

    [Fact]
    public async Task Concurrent_first_profiles_claim_at_most_one_legacy_root()
    {
        var paths = new PreservedPaths();
        var first = Task.Run(() => BrowserProfileStorage.ResolveProfileDirectory(paths, "concurrent-a"));
        var second = Task.Run(() => BrowserProfileStorage.ResolveProfileDirectory(paths, "concurrent-b"));
        var roots = await Task.WhenAll(first, second);
        Assert.Single(roots, path => StringComparer.Ordinal.Equals(path, paths.BrowserProfileDirectory));
        Assert.NotEqual(roots[0], roots[1]);
    }

    [Fact]
    public void Browser_profile_root_symbolic_link_is_refused()
    {
        var paths = new PreservedPaths();
        var target = Path.Combine(Path.GetTempPath(), "browse-profile-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        var link = paths.BrowserProfileDirectory;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            Directory.CreateSymbolicLink(link, target);
            Assert.Throws<InvalidDataException>(() => BrowserProfileStorage.ResolveProfileDirectory(paths, "profile"));
        }
        finally { Directory.Delete(target, recursive: true); }
    }

    [Fact]
    public async Task Recently_closed_native_tab_survives_restart_without_starting_until_explicit_reopen()
    {
        var paths = new PreservedPaths(); const string profile = "profile-closed-route";
        var tabId = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(tabId, "Saved document", "9to1://write/document-42", BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = profile }
        ], tabId));
        var originalApps = new AppFixtureFactory();

        await using (var firstRun = await BrowseChrome.CreateAsync(paths, appContentFactory: originalApps,
            homeProfileId: profile, tabSessionPersistence: session))
        {
            Assert.Equal("9to1://write/document-42", Assert.Single(originalApps.Requests).Address.Value);
            await firstRun.CloseTabAsync(tabId);
            var saved = Assert.Single(session.Saves[^1].ClosedTabs);
            Assert.Equal(tabId, saved.Tab.Id); Assert.Equal(profile, saved.Tab.ProfileId);
            Assert.Equal("9to1://write/document-42", saved.Tab.Address);
        }

        var restoredApps = new AppFixtureFactory();
        await using var restarted = await BrowseChrome.CreateAsync(paths, appContentFactory: restoredApps,
            homeProfileId: profile, tabSessionPersistence: session);
        Assert.True(restarted.CanReopenClosedTab);
        Assert.Empty(restoredApps.Requests); // Loading recovery metadata alone never opens or runs the app.
        Assert.DoesNotContain(restarted.State.Tabs, tab => tab.Id == tabId);

        await restarted.ReopenClosedTabAsync();
        var reopened = Assert.Single(restoredApps.Requests);
        Assert.Equal(tabId, reopened.TabId); Assert.Equal(profile, reopened.ProfileId);
        Assert.Equal("9to1://write/document-42", reopened.Address.Value);
        Assert.Empty(session.Saves[^1].ClosedTabs);
    }

    [Fact]
    public async Task Recently_closed_web_tab_restores_original_profile_and_engine_override_after_restart()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        const string currentProfile = "profile-default";
        const string tabProfile = "profile-research";
        var tabId = Guid.NewGuid();
        await new BrowseEnginePreferencesStore(paths).SaveAsync(new(BrowseEngineKind.Chromium,
            new Dictionary<string, BrowseEngineKind>()));
        var initial = new BrowseTabSessionProjection([
            new(tabId, "Research", "https://research.example/", BrowserTabPrivacy.Standard,
                string.Empty, DateTimeOffset.UtcNow) { ProfileId = tabProfile }
        ], tabId);
        var session = new TabSessionFixture(initial);
        string profileDirectory;

        await using (var chrome = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: session))
        {
            await chrome.SetSelectedTabEngineAsync(BrowseEngineKind.Chromium);
            profileDirectory = factory.Requests[0].ProfileDirectory;
            await chrome.CloseTabAsync(tabId);
            var closed = Assert.Single(session.Saves[^1].ClosedTabs);
            Assert.Equal(tabId, closed.Tab.Id); Assert.Equal(tabProfile, closed.Tab.ProfileId);
            Assert.Equal(BrowseEngineKind.Chromium, closed.EngineOverride);
        }

        await using var restarted = await BrowseChrome.CreateAsync(paths, factory,
            homeProfileId: currentProfile, tabSessionPersistence: session);
        Assert.True(restarted.CanReopenClosedTab);
        await restarted.ReopenClosedTabAsync();
        var reopened = restarted.State.SelectedTab;
        Assert.Equal(tabId, reopened.Id); Assert.Equal(tabProfile, reopened.ProfileId);
        Assert.Equal(BrowseEngineKind.Chromium, reopened.Engine);
        Assert.Equal(profileDirectory, factory.Requests.Last().ProfileDirectory);
    }

    [Fact]
    public async Task Closed_private_tab_never_enters_the_canonical_recently_closed_stack()
    {
        var session = new TabSessionFixture(null);
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);
        var privateId = (await chrome.NewTabAsync(true)).SelectedTabId;
        await chrome.CloseTabAsync(privateId);
        Assert.Empty(session.Saves[^1].ClosedTabs);
        Assert.DoesNotContain(session.Saves[^1].Tabs, tab => tab.Id == privateId || tab.Privacy == BrowserTabPrivacy.Private);
    }

    [Fact]
    public async Task Standalone_recently_closed_tab_restores_from_existing_browser_data_store()
    {
        var paths = new PreservedPaths(); var factory = new ChromiumFixtureFactory();
        const string currentProfile = "standalone-current";
        const string tabProfile = "standalone-research";
        var tabId = Guid.NewGuid();
        await new BrowseEnginePreferencesStore(paths).SaveAsync(new(BrowseEngineKind.Chromium,
            new Dictionary<string, BrowseEngineKind>()));
        using (var data = new BrowserDataService(paths))
            await data.SaveTabsAsync([
                new(tabId, "Research", "https://research.example/", BrowserTabPrivacy.Standard,
                    string.Empty, DateTimeOffset.UtcNow) { ProfileId = tabProfile }
            ], CancellationToken.None);
        string originalProfileDirectory;

        await using (var chrome = await BrowseChrome.CreateAsync(paths, factory, homeProfileId: currentProfile))
        {
            originalProfileDirectory = factory.Requests[0].ProfileDirectory;
            await chrome.CloseTabAsync(tabId);
        }

        using (var data = new BrowserDataService(paths))
        {
            var closed = Assert.Single(data.ClosedTabs);
            Assert.Equal(tabId, closed.Tab.Id); Assert.Equal(tabProfile, closed.Tab.ProfileId);
        }

        await using var restarted = await BrowseChrome.CreateAsync(paths, factory, homeProfileId: currentProfile);
        Assert.True(restarted.CanReopenClosedTab);
        await restarted.ReopenClosedTabAsync();
        Assert.Equal(tabId, restarted.State.SelectedTabId);
        Assert.Equal(tabProfile, restarted.State.SelectedTab.ProfileId);
        Assert.Equal(originalProfileDirectory, factory.Requests.Last().ProfileDirectory);
        using var final = new BrowserDataService(paths);
        Assert.Empty(final.ClosedTabs);
        Assert.Contains(final.Tabs, tab => tab.Id == tabId);
    }

    [Fact]
    public async Task Fresh_original_Stacks_read_rebinds_expired_cold_tab_but_preserves_current_unsaved_owner()
    {
        const string profile = "private-stacks-fixture";
        var origin = AppContentAddress.Parse("9to1://dev/stacks/store/folder/project/intent");
        var file = AppContentAddress.Parse("9to1://dev/stacks-source/project/branch/revision/1/path");
        var fileId = Guid.NewGuid();
        var persistence = new TabSessionFixture(new([
            new(fileId, "Build", file.Value, BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = profile }
        ], fileId));
        var factory = new StacksRestoreFixtureFactory(file);
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: factory,
            homeProfileId: profile, tabSessionPersistence: persistence);
        Assert.Equal("Reopen this file from Stacks.", chrome.State.SelectedTab.Status);
        Assert.Null(chrome.ObserveOriginalAppContent(fileId));
        var source = (await chrome.OpenContentAsync(origin)).SelectedTabId;
        Assert.NotEqual(fileId, source);

        // A previously stored address, by itself, still cannot claim the owner.
        await chrome.OpenContentAsync(file, sourceTabId: source);
        Assert.Equal(1, factory.FileRequests);
        Assert.Null(chrome.ObserveOriginalAppContent(fileId));
        await chrome.SelectTabAsync(source);

        bool fresh = true;
        factory.AuthorizeNext = () => { if (!fresh) return false; fresh = false; return true; };
        var intent = new BrowseNavigationIntent(source, file, OpenInNewTab: true) { HasPendingOriginalStacksRead = () => fresh };
        var rebound = await chrome.OpenOriginalContentAsync(intent);
        Assert.Equal(fileId, rebound.SelectedTabId);
        Assert.Equal(2, factory.FileRequests);
        var actual = Assert.IsType<AppFixtureSession>(chrome.ObserveOriginalAppContent(fileId));
        Assert.False(fresh);
        actual.Unsaved = true;

        await chrome.SelectTabAsync(source);
        fresh = true;
        await chrome.OpenOriginalContentAsync(intent);
        Assert.Same(actual, chrome.ObserveOriginalAppContent(fileId));
        Assert.Equal(2, factory.FileRequests);
        Assert.True(fresh);
        Assert.Equal(0, actual.CloseCalls);
        actual.Unsaved = false;
    }

    private sealed class StacksRestoreFixtureFactory(AppContentAddress file) : IBrowseAppContentFactory
    {
        public Func<bool>? AuthorizeNext;
        public int FileRequests;
        public IBrowseAppContentSession CreateSession(BrowseAppContentRequest request)
        {
            if (!request.Address.Equals(file)) return new AppFixtureSession(request.Address, null);
            FileRequests++;
            if (AuthorizeNext?.Invoke() != true) throw new BrowseStacksRouteReopenRequired(isSourceFile: true);
            AuthorizeNext = null;
            return new AppFixtureSession(request.Address, null);
        }
    }

    private sealed class TabSessionFixture(BrowseTabSessionProjection? projection) : IBrowseTabSessionPersistence
    {
        private BrowseTabSessionProjection? _stored = projection;
        public List<BrowseTabSessionProjection> Saves { get; } = [];
        public Task? NextSave;
        public Task<BrowseTabSessionProjection?> LoadAsync(CancellationToken token) => Task.FromResult(_stored);
        public Task SaveAsync(BrowseTabSessionProjection value, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Saves.Add(value); _stored = value; var original = NextSave ?? Task.CompletedTask; NextSave = null; return original; }
    }
}
