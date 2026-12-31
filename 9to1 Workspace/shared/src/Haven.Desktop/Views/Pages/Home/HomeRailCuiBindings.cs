using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Projects Home's current destination and available space into the authored rail.</summary>
internal sealed class HomeRailCuiBindings : ICuiWritableBindingContext, INotifyPropertyChanged
{
    private readonly Func<string> _section;
    private readonly CuiViewModel _values = new();
    private bool _narrow;
    private bool _drawer, _editing;
    private readonly bool _assistantsAvailable, _filesAvailable, _eventsAvailable, _libraryAvailable, _specialistsAvailable;
    private readonly Func<HomeSidebarItem, bool>? _showEntry;
    private HomeSidebarLayout _layout = HomeSidebarLayout.Default;

    internal HomeSidebarItem? Find(string key) => _layout.Items.FirstOrDefault(item => item.Key == key);

    internal void Apply(HomeSidebarLayout layout)
    {
        _layout = layout;
        Refresh();
    }

    public HomeRailCuiBindings(Func<string> section, bool settingsAvailable, bool filesAvailable, bool assistantsAvailable,
        bool exploreAvailable = false, bool specialistsAvailable = false, bool libraryAvailable = false,
        bool eventsAvailable = false, bool canEdit = false, Func<HomeSidebarItem, bool>? showEntry = null)
    {
        _section = section ?? throw new ArgumentNullException(nameof(section));
        _assistantsAvailable = assistantsAvailable;
        _filesAvailable = filesAvailable;
        _showEntry = showEntry;
        _eventsAvailable = eventsAvailable;
        _libraryAvailable = libraryAvailable;
        _specialistsAvailable = specialistsAvailable;
        _values.Set("rail.canEdit", canEdit && settingsAvailable);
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
        _values.Set("rail.columns", inline ? "276 1fr" : "0 1fr");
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
        _values.Set("rail.items", _layout.Items.Where(entry => _showEntry?.Invoke(entry) != false).Select((entry, index) =>
        {
            var enabled = entry.Key switch
            {
                "assistants" => _assistantsAvailable,
                "specialists" => _specialistsAvailable,
                "files" => _filesAvailable,
                "events" => _eventsAvailable,
                "library" => _libraryAvailable,
                _ => true
            };
            return new Dictionary<string, object?>
            {
                ["Key"] = entry.Key, ["Label"] = entry.Label, ["Icon"] = "icon:" + entry.Icon,
                ["Selected"] = selected == entry.Key, ["Available"] = enabled,
                ["Weight"] = selected == entry.Key ? 700 : 600, ["Separator"] = index > 0 && entry.Divider,
                ["AutomationId"] = "home-" + entry.Key,
                ["Hint"] = !enabled ? entry.Label + " is unavailable in this profile." :
                    entry.Target is not null && entry.AppId is null ? entry.Target : entry.Label
            };
        }).ToArray());
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void SetViewportWidth(double width)
    {
        _narrow = width is > 0 and < 820;
        if (!_narrow) _drawer = false;
        _values.Set("rail.sidebarWidth", _narrow ? Math.Clamp(width - 24, 180, 276) : 270d);
        _values.Set("newTab.contentPadding", _narrow ? "20 8 24 20" : "34 14 40 36");
        UpdateRail();
    }

    public bool TryGetValue(string path, out object? value)
    {
        var section = _section();
        value = path switch
        {
            // Settings has its own navigation and authored content columns.
            "rail.pageWidth" => section is "settings" or "briefing" or "dashboard" or "newtab" or "library" or "events" or "models"
                ? double.PositiveInfinity : 1360d,
            "rail.pageGap" => section == "dashboard" ? 8d : 0d,
            "rail.pagePadding" => "0",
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
