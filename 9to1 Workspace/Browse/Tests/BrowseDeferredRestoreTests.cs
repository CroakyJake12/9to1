using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeOwnershipTests
{
    [Fact]
    public async Task Deferred_restore_starts_only_visible_owners_and_closes_untouched_tabs_without_admission()
    {
        var selected = Guid.NewGuid(); var dormant = Guid.NewGuid(); var untouched = Guid.NewGuid();
        var apps = new PreparedFactory();
        var session = new TabSessionFixture(new([
            new(selected, "Visible", "9to1://write/visible", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "owner-a" },
            new(dormant, "Saved draft", "9to1://write/dormant", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "owner-b", TitleOverride = "Saved draft" },
            new(untouched, "Untouched", "9to1://write/untouched", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow) { ProfileId = "owner-b" }
        ], selected));
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
            tabSessionPersistence: session, deferBackgroundRestoration: true);
        Assert.Single(apps.Sessions); Assert.Equal(selected, chrome.State.SelectedTabId);
        Assert.NotNull(chrome.ObserveOriginalAppContent(selected));
        Assert.Null(chrome.ObserveOriginalAppContent(dormant));
        Assert.Equal("Saved draft", chrome.State.Tabs.Single(tab => tab.Id == dormant).Title);
        Assert.Equal("owner-b", session.Saves[^1].Tabs.Single(tab => tab.Id == dormant).ProfileId);
        await chrome.CloseTabAsync(untouched);
        Assert.Single(apps.Sessions);
        Assert.DoesNotContain(chrome.State.Tabs, tab => tab.Id == untouched);
        Assert.Equal("9to1://write/untouched", session.Saves[^1].ClosedTabs.Single().Tab.Address);
        await chrome.SelectTabAsync(dormant);
        Assert.Equal(2, apps.Sessions.Count);
        Assert.NotNull(chrome.ObserveOriginalAppContent(dormant));
        Assert.Equal(dormant, chrome.State.SelectedTabId);
        Assert.Equal("Saved draft", chrome.State.SelectedTab.Title);
    }

    [Fact]
    public async Task Opening_the_same_route_focuses_a_deferred_saved_tab_and_initializes_it()
    {
        var selected = Guid.NewGuid(); var dormant = Guid.NewGuid();
        var address = AppContentAddress.Parse("9to1://write/dormant");
        var apps = new PreparedFactory();
        var session = new TabSessionFixture(new([
            new(selected, "Visible", "9to1://write/visible", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(dormant, "Saved draft", "9to1://write/dormant", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], selected));
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
            tabSessionPersistence: session, deferBackgroundRestoration: true);
        Assert.Single(apps.Sessions);
        Assert.Null(chrome.ObserveOriginalAppContent(dormant));
        await chrome.OpenContentAsync(address, openInNewTab: true, sourceTabId: selected);
        // Focusing the saved document must actually open it, not leave its
        // placeholder showing as though its editor were already available.
        Assert.Equal(2, apps.Sessions.Count);
        Assert.Equal(dormant, chrome.State.SelectedTabId);
        Assert.NotNull(chrome.ObserveOriginalAppContent(dormant));
    }

    [Fact]
    public async Task Deferred_restore_late_initialization_does_not_steal_a_newer_tab_selection()
    {
        var first = Guid.NewGuid(); var slow = Guid.NewGuid(); var later = Guid.NewGuid();
        var apps = new PreparedFactory();
        var session = new TabSessionFixture(new([
            new(first, "First", "9to1://write/first", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(slow, "Slow", "9to1://write/slow", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(later, "Later", "9to1://write/later", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
            tabSessionPersistence: session, deferBackgroundRestoration: true);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        apps.NextInitialization = gate.Task;
        var firstSelection = chrome.SelectTabAsync(slow);
        try
        {
            var originalOwner = await apps.NextCreated.Task;
            await originalOwner.InitializationEntered.Task;
            Assert.False(firstSelection.IsCompleted); Assert.Equal(first, chrome.State.SelectedTabId);
            await chrome.SelectTabAsync(later);
            Assert.Equal(later, chrome.State.SelectedTabId);
            gate.SetResult(); await firstSelection;
            Assert.Equal(later, chrome.State.SelectedTabId);
            Assert.Same(originalOwner, chrome.ObserveOriginalAppContent(slow));
            Assert.Same(gate.Task, originalOwner.OriginalInitialization);
            await chrome.SelectTabAsync(slow);
            Assert.Equal(slow, chrome.State.SelectedTabId);
            Assert.Equal(3, apps.Sessions.Count);
            Assert.Same(originalOwner, chrome.ObserveOriginalAppContent(slow));
        }
        finally { gate.TrySetResult(); await firstSelection; }
    }

    [Fact]
    public async Task Deferred_restore_initializes_both_saved_split_panes_and_retains_other_routes()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var background = Guid.NewGuid();
        var apps = new PreparedFactory(); var splitId = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "Left", "9to1://write/left", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Right", "9to1://write/right", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(background, "Background", "9to1://write/background", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], second)
        {
            SplitViews = [new(splitId, [first, second], second, SplitOrientation.Vertical, .6)]
        });
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps,
            tabSessionPersistence: session, deferBackgroundRestoration: true);
        Assert.Equal(2, apps.Sessions.Count);
        Assert.NotNull(chrome.ObserveOriginalAppContent(first)); Assert.NotNull(chrome.ObserveOriginalAppContent(second));
        Assert.Null(chrome.ObserveOriginalAppContent(background));
        Assert.Equal(new[] { first, second }, chrome.State.PaneTabIds);
        Assert.Equal(splitId, chrome.State.ActiveSplitViewId);
        Assert.Equal(3, session.Saves[^1].Tabs.Count);
    }
}
