using System.Collections.Immutable;

namespace HavenOS.Apps.Browse;

/// <summary>The bar and its overflow retain only known keys. Stored strings
/// are never interpreted as actions, labels, permissions or URLs.</summary>
public sealed record BrowseToolbarLayout(ImmutableArray<string> Bar, ImmutableArray<string> Overflow)
{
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

    public bool IsValid()
    {
        if (Bar.IsDefaultOrEmpty || Overflow.IsDefault || !Bar.Contains(Address) ||
            Bar.Length + Overflow.Length > 64) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Bar.Concat(Overflow).All(key => key is { Length: > 0 and <= 64 } && seen.Add(key) &&
            (Catalogue.Any(item => item.Key == key) || IsManual(key)));
    }

    public bool SameAs(BrowseToolbarLayout other) =>
        ShowNavigationHistory == other.ShowNavigationHistory && ShowBookmarkButton == other.ShowBookmarkButton &&
        SnapSplitDivider == other.SnapSplitDivider && RememberSplitRatio == other.RememberSplitRatio &&
        Bar.SequenceEqual(other.Bar) && Overflow.SequenceEqual(other.Overflow);
}

public sealed record BrowseToolbarEntry(string Key, string Label, string Icon, string Command);
