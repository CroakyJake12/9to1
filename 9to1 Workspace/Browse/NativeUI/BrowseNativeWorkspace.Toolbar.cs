using Avalonia.Threading;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private sealed record ToolbarTarget(BrowseToolbarEntry Item, int Column, Guid Tab, bool Overflow, string? Heading = null);
    private BrowseToolbarLayout _toolbarLayout = BrowseToolbarLayout.Default;
    private readonly Dictionary<string, int> _toolbarColumns = new(StringComparer.Ordinal);
    private ToolbarTarget[] _toolbarExtras = [], _toolbarOverflow = [];
    private string _toolbarSizes = "1fr";
    private bool _toolbarOpen;
    private string? _activeMenu;
    private Avalonia.Thickness _dropdownOffset;
    internal Func<string, Avalonia.Point?>? GroupAnchor { get; set; }
    private ToolbarTarget[] _groupActions = [], _settingsLinks = [];
    private ToolbarTarget[] OpenMenuItems => _activeMenu == null ? _toolbarOverflow : _groupActions;
    private (double Width, bool Page, Guid Tab, bool Embedded, bool Loading)? _toolbarInputs;

    public void ApplyToolbar(BrowseToolbarLayout layout)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _retiring || !layout.IsValid()) return;
        var changedMode = _toolbarLayout.AddressMode != layout.AddressMode;
        _toolbarLayout = layout.UpgradeMenus();
        if (changedMode && AtNewTab && !_addressEditing && !_addressDraft)
        {
            _omniboxMode = DefaultAddressMode;
            if (IsAsking) BeginAsk();
        }
        _activeMenu = null;
        _groupActions = [];
        if (!layout.ShowResourceMonitor) CloseResourceMonitor();
        _chrome.RememberSplitRatio = layout.RememberSplitRatio;
        _toolbarInputs = null;
        _toolbarOpen = false;
        Changed();
    }

    private void ArrangeToolbar()
    {
        var commandFits = _pageCommand is not null && _pageCommandFits;
        var state = (_searchViewportWidth, commandFits, _snapshot.SelectedTabId, IsEmbeddedHost, _snapshot.SelectedTab.IsLoading);
        if (_toolbarInputs == state) return;
        _toolbarInputs = state;
        _toolbarColumns.Clear();
        var sizes = new List<string>();
        var extra = new List<ToolbarTarget>();
        var overflow = new List<ToolbarTarget>();
        var layout = IsEmbeddedHost ? _toolbarLayout : BrowseToolbarLayout.Default;
        _settingsLinks = layout.PinnedSettings.Select(key => new ToolbarTarget(
            BrowseToolbarLayout.SettingsLinks.Single(item => item.Key == key), 0, _snapshot.SelectedTabId, false)).ToArray();
        bool Show(string key) => IsEmbeddedHost || key is "back" or "forward" or "reload" or BrowseToolbarLayout.Address;
        var keys = layout.Bar.Where(Show).ToList();
        var menu = layout.Overflow.Where(Show).ToList();
        // Reserve one continuous editing area. On narrow windows rightmost
        // optional actions move to overflow without changing the saved order.
        var addressRoom = Math.Clamp(_searchViewportWidth * .45, 178, 450);
        var modelRoom = keys.Contains("model") && _searchViewportWidth >= 940 ? 230 : 0;
        var remaining = _searchViewportWidth - 24 - addressRoom - modelRoom - (commandFits ? 178 : 0);
        var capacity = Math.Max(0, (int)(remaining / 40));
        var needsOverflow = menu.Count != 0 || keys.Count - 1 > capacity;
        var barLimit = Math.Max(0, capacity - (needsOverflow ? 1 : 0));
        var extraItems = keys.Where(key => key != BrowseToolbarLayout.Address).Skip(barLimit).ToArray();
        keys.RemoveAll(key => extraItems.Contains(key));
        menu.InsertRange(0, extraItems);
        foreach (var key in keys)
        {
            if (key == BrowseToolbarLayout.Address)
            {
                _toolbarColumns[key] = sizes.Count; sizes.Add("1fr");
                if (commandFits) { _toolbarColumns["page"] = sizes.Count; sizes.Add("Auto"); }
                continue;
            }
            var entry = EntryFor(key);
            if (entry is null) continue;
            _toolbarColumns[key] = sizes.Count;
            if (!BrowseToolbarLayout.Default.Bar.Contains(key))
                extra.Add(new(entry, sizes.Count, _snapshot.SelectedTabId, false));
            sizes.Add("Auto");
        }
        foreach (var key in menu)
            if (EntryFor(key) is { } entry) overflow.Add(new(entry, 0, _snapshot.SelectedTabId, true));
        if (overflow.Count != 0) { _toolbarColumns["menu"] = sizes.Count; sizes.Add("Auto"); }
        if (_toolbarOpen && (_activeMenu == null && overflow.Count == 0 ||
            _groupActions.Any(item => item.Tab != _snapshot.SelectedTabId))) _toolbarOpen = false;
        if (_toolbarOpen && _activeMenu != null) FillGroup(_activeMenu);
        _toolbarSizes = string.Join(' ', sizes);
        _toolbarExtras = extra.ToArray();
        _toolbarOverflow = overflow.ToArray();
    }

    private BrowseToolbarEntry? EntryFor(string key)
    {
        if (_toolbarLayout.Groups.FirstOrDefault(group => group.Key == key) is { } menu)
            return new(key, menu.Name, menu.Icon, "9to1.Browse.ToolbarItem");
        var entry = BrowseToolbarLayout.Catalogue.FirstOrDefault(item => item.Key == key);
        return key == "reload" && _snapshot.SelectedTab.IsLoading
            ? new("reload", "Stop loading", "stop", "9to1.Browse.Stop") : entry;
    }

    private void FillGroup(string key)
    {
        var menu = _toolbarLayout.Groups.FirstOrDefault(group => group.Key == key);
        var rows = new List<ToolbarTarget>();
        if (menu != null)
            foreach (var section in menu.Sections)
            {
                var first = true;
                foreach (var action in section.Actions)
                {
                    if (EntryFor(action) is not { } entry) continue;
                    rows.Add(new(entry, 0, _snapshot.SelectedTabId, true, first ? section.Name : null));
                    first = false;
                }
            }
        _groupActions = rows.ToArray();
    }

    private bool TryGetToolbarValue(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("Toolbar.", StringComparison.Ordinal)) return false;
        ArrangeToolbar();
        value = path switch
        {
            "Toolbar.ShowSettings" => CanSearchLocal && _settingsLinks.Length > 0,
            "Toolbar.Settings" => _settingsLinks,
            "Toolbar.Columns" => _toolbarSizes,
            "Toolbar.MenuOpen" => _toolbarOpen,
            "Toolbar.MenuMargin" => _activeMenu == null ? new Avalonia.Thickness(0, 92, 10, 0) : _dropdownOffset,
            // The tab-strip account action is only a fallback when the
            // canonical toolbar profile control is not currently available.
            "Toolbar.ProfileFallbackVisible" => !_toolbarColumns.ContainsKey("profile"),
            "Toolbar.Extras" => _toolbarExtras,
            "Toolbar.Overflow" => OpenMenuItems,
            "Toolbar.MenuTitle" => _toolbarLayout.Groups.FirstOrDefault(menu => menu.Key == _activeMenu)?.Name ?? "Toolbar actions",
            "Toolbar.MenuHeight" => Math.Max(120, _searchViewportHeight - 134),
            _ when path.StartsWith("Toolbar.Column.", StringComparison.Ordinal) => _toolbarColumns.GetValueOrDefault(path[15..]),
            _ when path.StartsWith("Toolbar.Visible.", StringComparison.Ordinal) => _toolbarColumns.ContainsKey(path[16..]),
            _ => null
        };
        return value is not null;
    }

    private bool TryGetToolbarItem(object item, string path, out object? value)
    {
        value = null;
        if (item is not ToolbarTarget row) return false;
        value = path switch
        {
            "Key" => row.Item.Key,
            "Target" => row,
            "Label" => row.Item.Label,
            "Icon" => "icon:" + row.Item.Icon,
            "Enabled" => IsActionAvailable(row.Item.Command) == true,
            "Heading" => row.Heading ?? "",
            "ShowHeading" => row.Heading != null,
            "Open" => _toolbarOpen && _activeMenu == row.Item.Key,
            "Column" => row.Column,
            _ => null
        };
        return value is not null;
    }

    private ValueTask RunToolbarItem(object? parameter, CancellationToken token)
    {
        ArrangeToolbar();
        if (parameter is not ToolbarTarget row || row.Tab != _snapshot.SelectedTabId ||
            !(row.Overflow ? _toolbarOpen && OpenMenuItems.Any(item => ReferenceEquals(row, item)) :
                _toolbarExtras.Any(item => ReferenceEquals(row, item)) ||
                _profileMenuOpen && CanSearchLocal && _settingsLinks.Any(item => ReferenceEquals(row, item)))) return ValueTask.CompletedTask;
        if (_toolbarLayout.Groups.Any(menu => menu.Key == row.Item.Key))
        {
            var open = !_toolbarOpen || _activeMenu != row.Item.Key;
            DismissTransientMenus();
            if (open)
            {
                var point = row.Overflow ? null : GroupAnchor?.Invoke(row.Item.Key);
                var right = Math.Clamp(_searchViewportWidth - (point?.X ?? _searchViewportWidth) - 125,
                    10, Math.Max(10, _searchViewportWidth - 260));
                _dropdownOffset = new Avalonia.Thickness(0, (point?.Y ?? 87) + 5, right, 0);
                _activeMenu = row.Item.Key;
                FillGroup(row.Item.Key);
                _toolbarOpen = true;
                Changed();
            }
            return ValueTask.CompletedTask;
        }
        if (_toolbarOpen) { _toolbarOpen = false; _activeMenu = null; Changed(); }
        return DispatchAsync(row.Item.Command, null, token);
    }
}
