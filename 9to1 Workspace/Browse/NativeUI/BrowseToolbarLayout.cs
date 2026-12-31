using System.Collections.Immutable;

namespace HavenOS.Apps.Browse;

public sealed record BrowseToolbarSection(string Name, ImmutableArray<string> Actions);
public sealed record BrowseToolbarGroup(string Key, string Name, string Icon, ImmutableArray<BrowseToolbarSection> Sections);

/// <summary>Only catalogue keys are executable. A group title and its section names
/// are plain text. Overflow is retained for reading layouts saved by older builds.</summary>
public sealed record BrowseToolbarLayout(ImmutableArray<string> Bar, ImmutableArray<string> Overflow)
{
    public ImmutableArray<BrowseToolbarGroup> Groups { get; init; } = [];
    public static ImmutableArray<string> GroupIcons { get; } =
        ["layout", "bookmark", "compass", "shield", "sliders", "history", "bell", "home", "search", "download"];
    public static ImmutableArray<BrowseToolbarEntry> SettingsLinks { get; } =
    [
        new("layout", "Customise Toolbar", "layout", "9to1.Browse.OpenLayout"),
        new("appearance", "Appearance & Theme", "sliders", "9to1.Browse.OpenAppearance"),
        new("models", "Models and Connectors", "model", "9to1.Browse.OpenModels"),
        new("security", "Security and Privacy", "shield", "9to1.Browse.OpenSecurity"),
        new("settings", "All Settings", "settings", "9to1.Browse.OpenAllSettings")
    ];
    public ImmutableArray<string> PinnedSettings { get; init; } = SettingsLinks.Select(item => item.Key).ToImmutableArray();
    public bool AllowSplitTabs { get; init; } = true;
    public bool DoubleClickClosesTab { get; init; }
    public string AddressMode { get; init; } = "Explore";
    public string TabHeight { get; init; } = "Normal";
    public int MonitorIntervalSeconds { get; init; } = 2;
    public bool ShowResourceMonitor { get; init; } = true;
    public bool ShowNavigationHistory { get; init; } = true;
    public bool ShowBookmarkButton { get; init; } = true;
    public bool SnapSplitDivider { get; init; } = true;
    public bool RememberSplitRatio { get; init; }
    public const string Address = "address";
    public static BrowseToolbarLayout Default { get; } =
        new(["back", "forward", "reload", "home", Address, "model", "notifications", "profile"], []);
    public static ImmutableArray<BrowseToolbarEntry> Catalogue { get; } =
    [
        new("back", "Back", "arrow-left", "9to1.Browse.Back"),
        new("forward", "Forward", "arrow-right", "9to1.Browse.Forward"),
        new("reload", "Reload", "refresh", "9to1.Browse.Reload"),
        new("home", "Home", "home", "9to1.Browse.Home"),
        new(Address, "Address bar", "compass", ""),
        new("model", "Model picker", "model", "9to1.Haven.OpenModel"),
        new("notifications", "Notifications", "bell", "9to1.Haven.OpenNotifications"),
        new("profile", "Profile", "profile", "9to1.Browse.ToggleProfileMenu"),
        new("bookmarks", "Bookmarks", "bookmark", "9to1.Browse.OpenBookmarksPage"),
        new("history", "History", "history", "9to1.Browse.OpenHistoryPage"),
        new("downloads", "Downloads", "download", "9to1.Browse.OpenDownloadsPage"),
        new("new", "New tab", "new-tab", "9to1.Browse.NewTab"),
        new("private", "Private tab", "shield", "9to1.Browse.NewPrivateTab"),
        new("restore", "Reopen tab", "undo", "9to1.Browse.ReopenClosedTab"),
        new("find", "Find on page", "search", "9to1.Browse.OpenFind"),
        new("zoom-out", "Zoom out", "zoom-out", "9to1.Browse.ZoomOut"),
        new("zoom-in", "Zoom in", "zoom-in", "9to1.Browse.ZoomIn"),
        new("split", "Split view", "layout-left", "9to1.Browse.ToggleSplitView"),
        new("appearance", "Appearance", "sliders", "9to1.Browse.OpenAppearance"),
        new("settings", "Settings", "settings", "9to1.Browse.OpenAllSettings"),
        new("layout", "Customise toolbar", "layout", "9to1.Browse.OpenLayout")
    ];

    public static bool IsManual(string key) => key.StartsWith("manual-", StringComparison.Ordinal) &&
        Guid.TryParseExact(key[7..], "N", out var id) && id != Guid.Empty && key[7..] == id.ToString("N");

    public BrowseToolbarLayout UpgradeMenus()
    {
        if (Overflow.IsEmpty || !Groups.IsEmpty) return this;
        const string key = "menu-legacy";
        return this with
        {
            Bar = Bar.Add(key), Overflow = [],
            Groups = [new(key, "My tools", "layout", [new("Actions", Overflow)])]
        };
    }

    public bool IsValid()
    {
        if (Bar.IsDefaultOrEmpty || Overflow.IsDefault || Groups.IsDefault || Groups.Length > 12 ||
            !Bar.Contains(Address) || Bar.Length + Overflow.Length > 76 || !Groups.IsEmpty && !Overflow.IsEmpty) return false;
        if (AddressMode is not ("Explore" or "Web" or "Files" or "Ask") ||
            TabHeight is not ("Compact" or "Normal" or "Tall") || MonitorIntervalSeconds is not (2 or 5 or 10)) return false;
        if (PinnedSettings.IsDefault || PinnedSettings.Length > SettingsLinks.Length ||
            PinnedSettings.Distinct().Count() != PinnedSettings.Length ||
            PinnedSettings.Any(key => !SettingsLinks.Any(item => item.Key == key))) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var menus = new HashSet<string>(StringComparer.Ordinal);
        static bool Label(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 48 && !value.Any(char.IsControl);
        bool ActionKey(string key) => key is { Length: > 0 and <= 64 } && keys.Add(key) &&
            key != Address && (Catalogue.Any(item => item.Key == key) || IsManual(key));
        foreach (var group in Groups)
        {
            if (group == null || group.Key == null || !menus.Add(group.Key) || !Bar.Contains(group.Key) ||
                !(group.Key == "menu-legacy" || group.Key.StartsWith("menu-", StringComparison.Ordinal) &&
                    Guid.TryParseExact(group.Key[5..], "N", out _)) || !Label(group.Name) || !GroupIcons.Contains(group.Icon) ||
                group.Sections.IsDefaultOrEmpty || group.Sections.Length > 12) return false;
            foreach (var section in group.Sections)
                if (section == null || !Label(section.Name) || section.Actions.IsDefault || section.Actions.Length > 64 ||
                    !section.Actions.All(ActionKey)) return false;
        }
        return Bar.All(key => key == Address || menus.Contains(key) ? keys.Add(key) : ActionKey(key)) &&
            Overflow.All(ActionKey) && keys.Count - menus.Count <= 64;
    }

    public bool SameAs(BrowseToolbarLayout other)
    {
        var a = UpgradeMenus();
        var b = other.UpgradeMenus();
        return a.AddressMode == b.AddressMode && a.TabHeight == b.TabHeight &&
            a.AllowSplitTabs == b.AllowSplitTabs && a.DoubleClickClosesTab == b.DoubleClickClosesTab &&
            a.MonitorIntervalSeconds == b.MonitorIntervalSeconds &&
            a.PinnedSettings.SequenceEqual(b.PinnedSettings) && a.ShowResourceMonitor == b.ShowResourceMonitor && a.ShowNavigationHistory == b.ShowNavigationHistory &&
            a.ShowBookmarkButton == b.ShowBookmarkButton && a.SnapSplitDivider == b.SnapSplitDivider &&
            a.RememberSplitRatio == b.RememberSplitRatio && a.Bar.SequenceEqual(b.Bar) &&
            a.Groups.Length == b.Groups.Length && a.Groups.Zip(b.Groups).All(pair =>
                pair.First.Key == pair.Second.Key && pair.First.Name == pair.Second.Name && pair.First.Icon == pair.Second.Icon &&
                pair.First.Sections.Length == pair.Second.Sections.Length &&
                pair.First.Sections.Zip(pair.Second.Sections).All(parts => parts.First.Name == parts.Second.Name &&
                    parts.First.Actions.SequenceEqual(parts.Second.Actions)));
    }
}

public sealed record BrowseToolbarEntry(string Key, string Label, string Icon, string Command);
