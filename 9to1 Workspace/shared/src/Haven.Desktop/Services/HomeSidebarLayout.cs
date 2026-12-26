using System.Collections.Immutable;
using System.Globalization;
using Haven.Browser;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>Sidebar links store a placement and a destination, never an
/// executable command. App identity is checked again on each activation.</summary>
internal sealed record HomeSidebarItem(string Key, string Label, string Icon, bool Divider = false,
    string? Target = null, Guid? AppId = null)
{
    internal bool BuiltIn => HomeSidebarLayout.Destinations.Any(item => item.Key == Key);

    internal static bool IsLabel(string? value) => value is { Length: > 0 and <= 80 } &&
        value.Trim() == value && !value.Any(c => char.IsControl(c) ||
            char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ||
            c is '\u202a' or '\u202b' or '\u202c' or '\u202d' or '\u202e' or '\u2066' or '\u2067' or '\u2068' or '\u2069');

    internal static bool WebAddress(string? input, out AppContentAddress? address) =>
        AppContentAddress.TryParse(input, out address) && address?.WebUri is { } uri &&
        BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed;

    internal bool IsValid()
    {
        if (!IsLabel(Label) || !HomeSidebarLayout.Icons.Any(choice => choice.Key == Icon)) return false;
        if (BuiltIn) return Target is null && AppId is null;
        if (!Guid.TryParseExact(Key, "N", out var id) || id == Guid.Empty || Key != id.ToString("N")) return false;
        if (AppId is { } app)
            return app != Guid.Empty && AppContentAddress.TryParse(Target, out var route) &&
                route is { Namespace: AppContentNamespace.NativeApp } && route.Value == Target;
        return WebAddress(Target, out var address) && address!.Value == Target;
    }
}

internal sealed record HomeSidebarLayout(ImmutableArray<HomeSidebarItem> Items)
{
    internal static ImmutableArray<HomeSidebarItem> Destinations { get; } =
    [
        new("explore", "Explore", "compass"),
        new("briefing", "Briefing", "mail"),
        new("dashboard", "Dashboard", "layout-dashboard"),
        new("apps", "Apps", "apps", Divider: true),
        new("models", "Models", "cpu"),
        new("assistants", "Assistants", "assistant-bot"),
        new("mesh", "Your Devices", "devices-network"),
        new("library", "Library", "library-shelves"),
        new("files", "Files", "folder"),
        new("events", "Events", "calendar"),
        new("specialists", "Specialists", "user-check")
    ];

    internal static HomeSidebarLayout Default { get; } = new(Destinations[..7]);
    internal const int Limit = 48;

    internal static ImmutableArray<(string Key, string Name)> Icons { get; } =
    [
        ("compass", "Explore"), ("mail", "Mail"), ("layout-dashboard", "Dashboard"), ("apps", "Apps"),
        ("cpu", "Models"), ("assistant-bot", "Assistant"), ("devices-network", "Devices"),
        ("library-shelves", "Library"), ("folder", "Folder"), ("calendar", "Calendar"), ("user-check", "Specialist"),
        ("globe", "Website"), ("bookmark", "Bookmark"), ("link", "Link"), ("star", "Star"), ("chat", "Chat"),
        ("file", "Document"), ("boards", "Boards"), ("pen", "Writing"), ("present", "Slides"),
        ("table", "Table"), ("image", "Picture"), ("gamepad", "Games"), ("code", "Code"), ("bolt", "Action"),
        ("html", "HTML"), ("sparkles", "Sparkles"), ("book", "Book")
    ];

    internal static string AppIcon(string app) => app switch
    {
        "files" => "folder", "spaces" or "chat" => "chat", "boards" => "boards",
        "write" or "canvas" => "pen", "present" => "present", "data" => "table",
        "picture" => "image", "games" or "play" => "gamepad", "dev" => "code",
        "automations" => "bolt", "plan" => "calendar", "mesh" => "devices-network", _ => "apps"
    };

    internal bool IsValid()
    {
        if (Items.IsDefaultOrEmpty || Items.Length > Limit) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var links = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Items)
        {
            if (item is null || !item.IsValid() || !keys.Add(item.Key) ||
                item.Target is not null && !links.Add(item.Target)) return false;
        }
        return keys.Contains("explore");
    }

    internal bool SameAs(HomeSidebarLayout other) => Items.SequenceEqual(other.Items);
}
