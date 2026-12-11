using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Haven.Application;
using Haven.Browser;
using Haven.Core;
using HavenOS.Apps.Browse;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public class RestoreTabsDedupTests
{
    [Fact]
    public async Task RestoreTabs_SkipsDuplicateHomeTab_SameAddressAndOwner()
    {
        using var paths = new TestPaths();
        var tabs = new List<BrowserTabState>
        {
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "" },
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "" }
        };

        using (var data = new BrowserDataService(paths))
        {
            await data.SaveTabsAsync(tabs, CancellationToken.None);
        }

        await using var restored = await BrowseChrome.CreateAsync(paths);
        var homeTabs = restored.State.Tabs.Where(t => t.IsHome).ToList();
        Assert.Single(homeTabs);
    }

    [Fact]
    public async Task RestoreTabs_KeepsHomeTabs_WithDifferentOwners()
    {
        using var paths = new TestPaths();
        var tabs = new List<BrowserTabState>
        {
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "profile-a" },
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "profile-b" }
        };

        using (var data = new BrowserDataService(paths))
        {
            await data.SaveTabsAsync(tabs, CancellationToken.None);
        }

        await using var restored = await BrowseChrome.CreateAsync(paths);
        var homeTabs = restored.State.Tabs.Where(t => t.IsHome).ToList();
        Assert.Equal(2, homeTabs.Count);
    }

    [Fact]
    public async Task RestoreTabs_SkipsDuplicateHomeTab_EmptyProfileIdMatchesHomeProfile()
    {
        using var paths = new TestPaths();
        var tabs = new List<BrowserTabState>
        {
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "home-owner" },
            new(Guid.NewGuid(), "Home", "browse://home", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
            { ProfileId = "" }
        };

        using (var data = new BrowserDataService(paths))
        {
            await data.SaveTabsAsync(tabs, CancellationToken.None);
        }

        await using var restored = await BrowseChrome.CreateAsync(paths, homeProfileId: "home-owner");
        var homeTabs = restored.State.Tabs.Where(t => t.IsHome).ToList();
        Assert.Single(homeTabs);
    }

    private sealed class TestPaths : IAppPaths, IDisposable
    {
        public TestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "havenos-browse-dedup-" + Guid.NewGuid().ToString("N"));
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
