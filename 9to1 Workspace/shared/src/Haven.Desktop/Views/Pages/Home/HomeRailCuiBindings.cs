using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Projects Home's current destination and available space into the authored rail.</summary>
internal sealed class HomeRailCuiBindings : ICuiWritableBindingContext, INotifyPropertyChanged
{
    private readonly Func<string> _section;
    private readonly CuiViewModel _values = new();
    private bool _narrow;
    private bool _drawer, _editing;
    private readonly bool _assistantsAvailable;

    public HomeRailCuiBindings(Func<string> section, bool settingsAvailable, bool filesAvailable, bool assistantsAvailable,
        bool exploreAvailable = false, bool specialistsAvailable = false)
    {
        _section = section ?? throw new ArgumentNullException(nameof(section));
        _assistantsAvailable = assistantsAvailable;
        _values.Set("rail.settingsAvailable", settingsAvailable);
        _values.Set("rail.filesAvailable", filesAvailable);
        _values.Set("rail.assistantsAvailable", assistantsAvailable);
        _values.Set("rail.exploreAvailable", exploreAvailable);
        _values.Set("rail.specialistsAvailable", specialistsAvailable);
        _values.PropertyChanged += (_, args) => PropertyChanged?.Invoke(this, args);
        SetViewportWidth(1024);
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal bool DrawerOpen => _drawer;
    internal bool IsCompact => _narrow && _section() != "settings";

    internal void SetDrawer(bool open)
    {
        _drawer = open && IsCompact;
        UpdateRail();
    }

    internal void ShowEditor(bool editing)
    {
        _editing = editing;
        if (editing) _drawer = false;
        UpdateRail();
    }

    private void UpdateRail()
    {
        var visible = _section() != "settings" && !_editing;
        _values.Set("rail.showPageActions", visible && (_narrow || _section() == "newtab"));
        _values.Set("newTab.editing", _editing);
        var inline = visible && !_narrow;
        _values.Set("rail.compact", visible && _narrow);
        _values.Set("rail.drawer", visible && _narrow && _drawer);
        _values.Set("rail.homeVisible", inline || (visible && _drawer));
        _values.Set("rail.span", inline ? 1 : 2);
        _values.Set("rail.columns", inline ? "246 1fr" : "0 1fr");
    }

    public void Refresh()
    {
        _drawer = false;
        UpdateRail();
        var selected = _section() switch
        {
            "hubs" or "hubs-customise" => "apps",
            "newtab" or "explore" => "explore",
            var section => section
        };
        var links = new (string Key, string Label, string Icon, bool Enabled, bool Separator)[]
        {
            ("explore", "Explore", "compass", true, false),
            ("briefing", "Briefing", "mail", true, false),
            ("dashboard", "Dashboard", "layout-dashboard", true, false),
            ("apps", "Apps", "apps", true, true),
            ("models", "Models", "cpu", true, false),
            ("assistants", "Assistants", "assistant-bot", _assistantsAvailable, false),
            ("mesh", "Your Devices", "devices-network", true, false)
        };
        _values.Set("rail.items", links.Select(entry => new Dictionary<string, object?>
        {
            ["Key"] = entry.Key, ["Label"] = entry.Label, ["Icon"] = "icon:" + entry.Icon,
            ["Selected"] = selected == entry.Key, ["Available"] = entry.Enabled,
            ["Weight"] = selected == entry.Key ? 700 : 600, ["Separator"] = entry.Separator,
            ["AutomationId"] = "home-" + entry.Key,
            ["Hint"] = entry.Enabled ? entry.Label : entry.Label + " is unavailable in this profile."
        }).ToArray());
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void SetViewportWidth(double width)
    {
        _narrow = width is > 0 and < 820;
        if (!_narrow) _drawer = false;
        _values.Set("rail.sidebarWidth", _narrow ? Math.Clamp(width - 24, 180, 276) : 246d);
        _values.Set("newTab.contentPadding", _narrow ? "20 8 24 20" : "34 14 40 36");
        UpdateRail();
    }

    public bool TryGetValue(string path, out object? value)
    {
        var section = _section();
        value = path switch
        {
            "rail.pageGap" => section == "dashboard" ? 8d : 0d,
            "rail.pagePadding" => section == "dashboard" ? "16" : "0",
            "rail.briefing" => section == "briefing",
            _ => Unresolved
        };
        return !ReferenceEquals(value, Unresolved) || _values.TryGetValue(path, out value);
    }

    public bool TrySetValue(string path, object? value) => false;

    internal void Set(string key, object? value) => _values.Set(key, value);
    internal void SetExplore(string key, object? value) => _values.Set("newTab.search." + key, value);
    internal void SetNewTabShortcut(string key, object? value) => _values.Set("newTab.shortcut." + key, value);

    private static readonly object Unresolved = new();
}
