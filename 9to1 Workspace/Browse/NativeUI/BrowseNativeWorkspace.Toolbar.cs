using Avalonia.Threading;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    private sealed record ToolbarTarget(BrowseToolbarEntry Item, int Column, Guid Tab, bool Overflow);
    private BrowseToolbarLayout _toolbarLayout = BrowseToolbarLayout.Default;
    private readonly Dictionary<string, int> _toolbarColumns = new(StringComparer.Ordinal);
    private ToolbarTarget[] _toolbarExtras = [], _toolbarOverflow = [];
    private string _toolbarSizes = "1fr";
    private bool _toolbarOpen;
    private (double Width, bool Page, Guid Tab, bool Embedded, bool Loading)? _toolbarInputs;

    public void ApplyToolbar(BrowseToolbarLayout layout)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _retiring || !layout.IsValid()) return;
        _toolbarLayout = layout;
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
        else _toolbarOpen = false;
        _toolbarSizes = string.Join(' ', sizes);
        _toolbarExtras = extra.ToArray();
        _toolbarOverflow = overflow.ToArray();
    }

    private BrowseToolbarEntry? EntryFor(string key)
    {
        var entry = BrowseToolbarLayout.Catalogue.FirstOrDefault(item => item.Key == key);
        return key == "reload" && _snapshot.SelectedTab.IsLoading
            ? new("reload", "Stop loading", "stop", "9to1.Browse.Stop") : entry;
    }

    private bool TryGetToolbarValue(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("Toolbar.", StringComparison.Ordinal)) return false;
        ArrangeToolbar();
        value = path switch
        {
            "Toolbar.Columns" => _toolbarSizes,
            "Toolbar.MenuOpen" => _toolbarOpen,
            // The tab-strip account action is only a fallback when the
            // canonical toolbar profile control is not currently available.
            "Toolbar.ProfileFallbackVisible" => !_toolbarColumns.ContainsKey("profile"),
            "Toolbar.Extras" => _toolbarExtras,
            "Toolbar.Overflow" => _toolbarOverflow,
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
            "Column" => row.Column,
            _ => null
        };
        return value is not null;
    }

    private ValueTask RunToolbarItem(object? parameter, CancellationToken token)
    {
        ArrangeToolbar();
        if (parameter is not ToolbarTarget row || row.Tab != _snapshot.SelectedTabId ||
            !(row.Overflow ? _toolbarOpen && _toolbarOverflow.Any(item => ReferenceEquals(row, item)) :
                _toolbarExtras.Any(item => ReferenceEquals(row, item)))) return ValueTask.CompletedTask;
        if (_toolbarOpen) { _toolbarOpen = false; Changed(); }
        return DispatchAsync(row.Item.Command, null, token);
    }
}
