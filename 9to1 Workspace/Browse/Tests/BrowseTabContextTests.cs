using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeOwnershipTests
{
    [Fact]
    public async Task Tab_context_rename_duplicate_and_reopen_keep_profile_and_custom_label()
    {
        var paths = new PreservedPaths(); var id = Guid.NewGuid();
        var persistence = new TabSessionFixture(new([
            new(id, "Original", "browse://newtab", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
                { ProfileId = "profile-context" }
        ], id));
        Guid duplicateId;
        await using (var chrome = await BrowseChrome.CreateAsync(paths, tabSessionPersistence: persistence))
        {
            await chrome.RenameTabAsync(id, "Project notes");
            Assert.Equal("Project notes", chrome.State.SelectedTab.Title);
            Assert.Equal("Project notes", persistence.Saves[^1].Tabs.Single().TitleOverride);
            await chrome.DuplicateTabAsync(id);
            duplicateId = chrome.State.SelectedTabId;
            Assert.NotEqual(id, duplicateId);
            Assert.Equal("profile-context", chrome.State.SelectedTab.ProfileId);
            Assert.Equal("Project notes", chrome.State.SelectedTab.Title);
            await chrome.CloseTabAsync(id);
            Assert.Equal("Project notes", persistence.Saves[^1].ClosedTabs.Single().Tab.TitleOverride);
            await chrome.ReopenClosedTabAsync();
            Assert.Equal(id, chrome.State.SelectedTabId);
            Assert.Equal("Project notes", chrome.State.SelectedTab.Title);
        }
        await using var restored = await BrowseChrome.CreateAsync(paths, tabSessionPersistence: persistence);
        Assert.Equal(2, restored.State.Tabs.Count);
        Assert.All(restored.State.Tabs, tab => Assert.Equal("Project notes", tab.Title));
        Assert.Contains(restored.State.Tabs, tab => tab.Id == duplicateId);
    }

    [Fact]
    public async Task Tab_context_close_other_respects_pins_and_stops_at_original_editor_refusal()
    {
        var apps = new PreparedFactory();
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), appContentFactory: apps);
        await chrome.NavigateAsync("9to1://write/pending-context");
        var document = chrome.State.SelectedTabId; var owner = Assert.Single(apps.Sessions);
        var pinned = (await chrome.NewTabAsync(false)).SelectedTabId;
        await chrome.SetTabPinnedAsync(pinned, true);
        var anchor = (await chrome.NewTabAsync(false)).SelectedTabId;
        var trailing = (await chrome.NewTabAsync(false)).SelectedTabId;
        await chrome.SelectTabAsync(anchor);
        owner.Preparing = () => false;
        try
        {
            await chrome.CloseOtherTabsAsync(anchor);
            Assert.Equal(4, chrome.State.Tabs.Count);
            Assert.Same(owner, chrome.ObserveOriginalAppContent(document));
            Assert.Null(owner.OriginalClose); Assert.True(owner.Edit());
            Assert.Contains(chrome.State.Tabs, tab => tab.Id == pinned && tab.IsPinned);
            Assert.Contains(chrome.State.Tabs, tab => tab.Id == trailing);
        }
        finally { owner.Preparing = null; }
        await chrome.CloseOtherTabsAsync(anchor);
        Assert.Equal(new[] { pinned, anchor }, chrome.State.Tabs.Select(tab => tab.Id));
    }

    [Fact]
    public async Task Tab_context_group_and_separate_split_target_background_tab_without_reselecting()
    {
        var persistence = new TabSessionFixture(null);
        await using var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: persistence);
        var first = chrome.State.SelectedTabId; var second = (await chrome.NewTabAsync(false)).SelectedTabId;
        var outside = (await chrome.NewTabAsync(false)).SelectedTabId;
        await chrome.CreateTabGroupForTabAsync(first, "Reference");
        Assert.Equal(outside, chrome.State.SelectedTabId);
        Assert.NotNull(chrome.State.Tabs.Single(tab => tab.Id == first).GroupId);
        Assert.Null(chrome.State.SelectedTab.GroupId);
        var groupId = chrome.State.Tabs.Single(tab => tab.Id == first).GroupId!.Value;
        Assert.True(chrome.CanMoveTabToGroup(second, groupId));
        await chrome.MoveTabToGroupAsync(second, groupId);
        Assert.Equal(outside, chrome.State.SelectedTabId);
        Assert.Equal(groupId, chrome.State.Tabs.Single(tab => tab.Id == second).GroupId);
        await chrome.UngroupTabAsync(first);
        await chrome.OpenSplitViewForTabsAsync(first, second);
        await chrome.SelectTabAsync(outside);
        await chrome.CloseSplitViewForTabAsync(second);
        Assert.Equal(outside, chrome.State.SelectedTabId);
        Assert.Empty(chrome.State.SplitViews);
        Assert.Equal(3, chrome.State.Tabs.Count);
        Assert.Empty(persistence.Saves[^1].SplitViews!);
    }
}
