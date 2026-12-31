using Avalonia.Input.Platform;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    internal Avalonia.Input.Platform.IClipboard? TabClipboard { get; set; }

    private Avalonia.CornerRadius TabCorners(TabRow row)
    {
        foreach (var pair in _tabStripGroups)
        {
            if (!pair.IsSplit) continue;
            if (ReferenceEquals(pair.Tabs[0], row)) return new(9, 0, 0, 9);
            if (ReferenceEquals(pair.Tabs[1], row)) return new(0, 9, 9, 0);
        }
        return new(9);
    }

    private sealed record TabNameEdit(Guid TabId, Guid? GroupId, string Operation);
    private TabNameEdit? _tabNameEdit;
    private Guid? _tabGroupMoveTabId;
    internal bool TabGroupMoveOpen => _tabGroupMoveTabId is not null;
    private string _tabNameText = string.Empty;
    internal bool TabNameOpen => _tabNameEdit is not null;

    private static bool IsTabContextCommand(string command) => command is
        "9to1.Browse.TabContextCopy" or "9to1.Browse.TabContextBookmark" or
        "9to1.Browse.TabContextRename" or "9to1.Browse.TabContextDuplicate" or "9to1.Browse.TabContextReload" or
        "9to1.Browse.TabContextPin" or "9to1.Browse.TabContextMoveLeft" or "9to1.Browse.TabContextMoveRight" or
        "9to1.Browse.TabContextSplit" or "9to1.Browse.TabContextUnsplit" or
        "9to1.Browse.TabContextCreateGroup" or "9to1.Browse.TabContextMoveGroup" or "9to1.Browse.TabContextRenameGroup" or
        "9to1.Browse.TabContextUngroup" or "9to1.Browse.TabContextToggleGroup" or "9to1.Browse.TabContextDissolveGroup" or
        "9to1.Browse.TabContextCloseOthers" or "9to1.Browse.TabContextCloseLeft" or "9to1.Browse.TabContextCloseRight";

    private bool CanRunTabContext(string command, object? parameter)
    {
        if (!IsCurrentTabTarget(parameter) || parameter is not TabSelection target) return false;
        var tab = _chrome.State.Tabs.SingleOrDefault(item => item.Id == target.TabId);
        if (tab is null) return false;
        var hasGroup = tab.GroupId is { } groupId && _chrome.State.Groups.Any(group => group.Id == groupId);
        return command switch
        {
            "9to1.Browse.TabContextRename" or "9to1.Browse.TabContextDuplicate" or "9to1.Browse.TabContextPin" => !tab.IsHome,
            "9to1.Browse.TabContextBookmark" => CanShareLocation(tab),
            "9to1.Browse.TabContextCopy" => TabClipboard != null && CanShareLocation(tab),
            "9to1.Browse.TabContextReload" => !tab.IsHome && (!tab.Address.IsWeb ||
                tab.EngineState == BrowseEngineState.Ready && _chrome.ObserveOriginalEngine(tab.Id) is not null),
            "9to1.Browse.TabContextMoveLeft" => _chrome.CanMoveTab(tab.Id, -1),
            "9to1.Browse.TabContextMoveRight" => _chrome.CanMoveTab(tab.Id, 1),
            "9to1.Browse.TabContextSplit" => SplitCompanion(tab.Id) is not null,
            "9to1.Browse.TabContextUnsplit" => _chrome.State.SplitViews.Any(split => split.PaneTabIds.Contains(tab.Id)),
            "9to1.Browse.TabContextCreateGroup" => _chrome.CanManageTabGroups && !tab.IsHome && tab.Privacy == BrowserTabPrivacy.Standard,
            "9to1.Browse.TabContextMoveGroup" => _chrome.State.Groups.Any(group => _chrome.CanMoveTabToGroup(tab.Id, group.Id)),
            "9to1.Browse.TabContextRenameGroup" or "9to1.Browse.TabContextUngroup" or
                "9to1.Browse.TabContextToggleGroup" or "9to1.Browse.TabContextDissolveGroup" => _chrome.CanManageTabGroups && hasGroup,
            "9to1.Browse.TabContextCloseOthers" => HasClosableBeside(tab.Id, 0),
            "9to1.Browse.TabContextCloseLeft" => HasClosableBeside(tab.Id, -1),
            "9to1.Browse.TabContextCloseRight" => HasClosableBeside(tab.Id, 1),
            _ => false
        };
    }

    private Guid? SplitCompanion(Guid tabId)
    {
        if (!_toolbarLayout.AllowSplitTabs) return null;
        var actual = _chrome.State;
        if (actual.SelectedTabId != tabId && _chrome.CanOpenSplitViewForTabs(tabId, actual.SelectedTabId))
            return actual.SelectedTabId;
        return actual.Tabs.FirstOrDefault(tab => _chrome.CanOpenSplitViewForTabs(tabId, tab.Id))?.Id;
    }

    private bool HasClosableBeside(Guid id, int side)
    {
        var tabs = _chrome.State.Tabs.ToArray(); var anchor = Array.FindIndex(tabs, tab => tab.Id == id);
        return anchor >= 0 && tabs.Where((tab, index) => tab.Id != id && tab.IsCloseable && !tab.IsPinned &&
            (side == 0 || side < 0 && index < anchor || side > 0 && index > anchor)).Any();
    }

    private object? TabContextValue(TabRow row, string path)
    {
        if (path.StartsWith("CanContext", StringComparison.Ordinal))
            return IsReady && !_busy && CanRunTabContext("9to1.Browse.TabContext" + path["CanContext".Length..], row.Target);
        var tab = _snapshot.Tabs.FirstOrDefault(item => item.Id.ToString("D") == row.Key);
        return path switch
        {
            "Corners" => TabCorners(row),
            "ContextMove" => tab != null && (_chrome.CanMoveTab(tab.Id, -1) || _chrome.CanMoveTab(tab.Id, 1)),
            "ContextPinLabel" => tab?.IsPinned == true ? "Unpin tab" : "Pin tab",
            "ContextGroupLabel" => tab?.IsGroupCollapsed == true ? "Expand group" : "Collapse group",
            "ContextCanClose" => IsReady && !_busy && tab?.IsCloseable == true,
            _ => null
        };
    }

    private void OpenTabNameEditor(string command, TabSelection target)
    {
        var tab = _chrome.State.Tabs.Single(item => item.Id == target.TabId);
        var groupId = tab.GroupId;
        DismissTransientMenus();
        _tabNameEdit = new(target.TabId, groupId, command);
        _tabNameText = command switch
        {
            "9to1.Browse.TabContextRename" => tab.Title,
            "9to1.Browse.TabContextRenameGroup" => tab.GroupName,
            _ => string.Empty
        };
        Changed();
    }

    private bool CanJoinContextGroup(object? parameter) =>
        _tabGroupMoveTabId is { } tabId && IsCurrentGroupTarget(parameter) &&
        parameter is TabGroupSelection target && _chrome.CanMoveTabToGroup(tabId, target.GroupId);

    private bool CanApplyTabName()
    {
        if (_tabNameEdit is not { } edit || !_chrome.State.Tabs.Any(tab => tab.Id == edit.TabId)) return false;
        var name = _tabNameText.Trim();
        if (name.Length is < 1 or > 120 || name.Any(char.IsControl)) return false;
        if (edit.Operation != "9to1.Browse.TabContextRename" && name.Length > 64) return false;
        return edit.Operation != "9to1.Browse.TabContextRenameGroup" ||
            _chrome.State.Groups.Any(group => group.Id == edit.GroupId);
    }

    private async Task RunTabContextAsync(string command, object? parameter, CancellationToken token)
    {
        if (command == "9to1.Browse.JoinContextGroup")
        {
            if (!CanJoinContextGroup(parameter) || _tabGroupMoveTabId is not { } tabId) return;
            var destinationGroupId = ((TabGroupSelection)parameter!).GroupId; _tabGroupMoveTabId = null;
            await Operation(() => _chrome.MoveTabToGroupAsync(tabId, destinationGroupId, token));
            return;
        }
        if (command == "9to1.Browse.ApplyTabName")
        {
            if (!CanApplyTabName() || _tabNameEdit is not { } edit) return;
            var name = _tabNameText.Trim(); _tabNameEdit = null;
            await Operation(() => edit.Operation switch
            {
                "9to1.Browse.TabContextRename" => _chrome.RenameTabAsync(edit.TabId, name, token),
                "9to1.Browse.TabContextCreateGroup" => _chrome.CreateTabGroupForTabAsync(edit.TabId, name, token),
                _ => _chrome.RenameTabGroupAsync(edit.GroupId!.Value, name, token)
            });
            return;
        }
        if (!CanRunTabContext(command, parameter) || parameter is not TabSelection target) return;
        var tab = _chrome.State.Tabs.Single(item => item.Id == target.TabId);
        if (command == "9to1.Browse.TabContextCopy")
        {
            if (TabClipboard is { } clipboard && CanShareLocation(tab)) await clipboard.SetTextAsync(tab.Address.Value);
            return;
        }
        var groupId = tab.GroupId ?? Guid.Empty;
        var selectedBefore = _chrome.State.SelectedTabId;
        var result = await Operation(() => command switch
        {
            "9to1.Browse.TabContextDuplicate" => _chrome.DuplicateTabAsync(target.TabId, token),
            "9to1.Browse.TabContextReload" => _chrome.ReloadTabAsync(target.TabId, token),
            "9to1.Browse.TabContextPin" => _chrome.SetTabPinnedAsync(target.TabId, !tab.IsPinned, token),
            "9to1.Browse.TabContextMoveLeft" => _chrome.MoveTabAsync(target.TabId, -1, token),
            "9to1.Browse.TabContextMoveRight" => _chrome.MoveTabAsync(target.TabId, 1, token),
            "9to1.Browse.TabContextSplit" => _chrome.OpenSplitViewForTabsAsync(target.TabId, SplitCompanion(target.TabId)!.Value, token),
            "9to1.Browse.TabContextUnsplit" => _chrome.CloseSplitViewForTabAsync(target.TabId, token),
            "9to1.Browse.TabContextUngroup" => _chrome.UngroupTabAsync(target.TabId, token),
            "9to1.Browse.TabContextToggleGroup" => _chrome.SetTabGroupCollapsedAsync(groupId, !tab.IsGroupCollapsed, token),
            "9to1.Browse.TabContextDissolveGroup" => _chrome.DissolveTabGroupAsync(groupId, token),
            "9to1.Browse.TabContextCloseOthers" => _chrome.CloseOtherTabsAsync(target.TabId, 0, token),
            "9to1.Browse.TabContextCloseLeft" => _chrome.CloseOtherTabsAsync(target.TabId, -1, token),
            "9to1.Browse.TabContextCloseRight" => _chrome.CloseOtherTabsAsync(target.TabId, 1, token),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        });
        if (result.SelectedTabId != selectedBefore) _addressDraft = false;
    }
}
