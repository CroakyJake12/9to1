using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>Projects Home's current destination and available space into the authored rail.</summary>
internal sealed class HomeRailCuiBindings : ICuiWritableBindingContext, INotifyPropertyChanged
{
    private readonly Func<string> _section;
    private readonly CuiViewModel _values = new();
    private long _revision;
    private bool _compact, _navigationOpen;
    internal bool Compact => _compact;
    internal bool NavigationOpen => _navigationOpen;

    public HomeRailCuiBindings(Func<string> section, bool settingsAvailable, bool libraryAvailable, bool assistantsAvailable,
        bool exploreAvailable = false, bool specialistsAvailable = false)
    {
        _section = section ?? throw new ArgumentNullException(nameof(section));
        _values.Set("rail.settingsAvailable", settingsAvailable);
        _values.Set("rail.libraryAvailable", libraryAvailable);
        _values.Set("rail.assistantsAvailable", assistantsAvailable);
        _values.Set("rail.exploreAvailable", exploreAvailable);
        _values.Set("rail.specialistsAvailable", specialistsAvailable);
        _values.Set("rail.specialistsTooltip", specialistsAvailable ? "Specialists" : "The Specialists owner is unavailable in this host.");
        _values.PropertyChanged += (_, args) => PropertyChanged?.Invoke(this, args);
        SetViewportWidth(0);
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh()
    {
        UpdateRailDimensions();
        _values.Set("Revision", _revision++);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void SetViewportWidth(double width)
    {
        var compact = width is > 0 and <= 750;
        var changed = compact != _compact;
        _compact = compact;
        if (!_compact) _navigationOpen = false;
        _values.Set("rail.navigationOpen", _navigationOpen);
        UpdateRailDimensions();
        _values.Set("newTab.contentPadding", _compact ? "18 22 18 32" : "30 26 30 38");
        _values.Set("newTab.showActionLabels", width >= 470);
        // These paths are computed, not stored in the backing view model.
        // Notify their bindings when the measured breakpoint changes.
        if (changed) Refresh();
    }

    internal void SetNavigationOpen(bool open)
    {
        _navigationOpen = _compact && open;
        _values.Set("rail.navigationOpen", _navigationOpen);
        Refresh();
    }

    private void UpdateRailDimensions()
    {
        _values.Set("rail.showLabels", true);
        _values.Set("rail.sidebarWidth", _compact ? double.NaN : 234d);
        _values.Set("rail.sidebarSpan", _compact ? 2 : 1);
        _values.Set("rail.itemWidth", _compact ? double.PositiveInfinity : 210d);
        _values.Set("rail.brandWidth", 124d);
        _values.Set("rail.sidebarPadding", _compact ? "12 8 12 12" : "12 24 12 12");
        _values.Set("rail.itemPadding", "14 9");
        _values.Set("rail.itemContentAlignment", "Left");
        _values.Set("rail.brandPadding", "10 5 14 5");
    }

    public bool TryGetValue(string path, out object? value)
    {
        var section = _section();
        var selectedSection = section switch { "hubs" or "hubs-customise" => "apps", "explore" => "newtab", _ => section };
        // Atlas v5.2 owner density: a rail row is navigation (700) and the
        // current row is selected navigation (800).
        if (path.StartsWith("rail.", StringComparison.Ordinal) && path.EndsWith("FontRole", StringComparison.Ordinal))
        {
            value = path.AsSpan(5, path.Length - 5 - "FontRole".Length).SequenceEqual(selectedSection)
                ? "SelectedNavigation" : "Navigation";
            return true;
        }
        value = path switch
        {
            "rail.appsSelected" => selectedSection == "apps",
            "rail.specialistsSelected" => section == "specialists",
            "rail.assistantsSelected" => section == "assistants",
            "rail.dashboardSelected" => section == "dashboard",
            "rail.modelsSelected" => section == "models",
            "rail.settingsSelected" => section == "settings",
            "rail.homeVisible" => section != "settings" && (!_compact || _navigationOpen),
            "rail.menuVisible" => section != "settings" && _compact,
            "rail.mainVisible" => !_navigationOpen,
            "rail.menuLabel" => _navigationOpen ? "Close navigation" : "Home navigation",
            "rail.pageGap" => section is "settings" or "newtab" or "apps" or "hubs" or "hubs-customise" or "explore" or "specialists" ? 0d : 8d,
            "rail.customCanvas" => section == "newtab",
            "rail.pagePadding" => section is "settings" or "newtab" or "apps" or "hubs" or "hubs-customise" or "explore" or "specialists" ? "0" : "16",
            "rail.eventsSelected" => section == "events",
            "rail.librarySelected" => section == "library",
            "rail.newtabSelected" => selectedSection == "newtab",
            _ => Unresolved
        };
        return !ReferenceEquals(value, Unresolved) || _values.TryGetValue(path, out value);
    }

    public bool TrySetValue(string path, object? value) => false;

    internal void SetNewTabShortcut(string key, object? value) => _values.Set("newTab.shortcut." + key, value);

    internal void SetSidebar(string key, object? value) => _values.Set("rail.sidebar." + key, value);

    internal void SetExploreSearch(string key, object? value) => _values.Set("newTab.search." + key, value);

    private static readonly object Unresolved = new();
}
