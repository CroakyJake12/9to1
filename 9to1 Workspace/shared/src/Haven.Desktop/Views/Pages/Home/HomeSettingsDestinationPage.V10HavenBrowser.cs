using Haven.Browser;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    // Settings delegates to the current profile's real browser and Home pages.
    // These links go through the same admission and navigation as the directory.
    private static IEnumerable<HomeSettingsCatalog.Link> BrowserDestinations(string category)
    {
        static HomeSettingsCatalog.Link Utility(BrowserNativePage page, string label, string detail) =>
            new(label, detail, "Open", Address: AppContentAddress.Parse(BrowserNativePages.Address(page).AbsoluteUri));

        if (category is "browser-engines" or "haven-tabs-address")
            yield return Utility(BrowserNativePage.Settings, "Browser settings", "Choose a browser engine, record history and restore tabs on startup.");
        if (category is "haven-bookmarks" or "haven-tabs-address")
            yield return Utility(BrowserNativePage.Bookmarks, "Open bookmarks", "Find a page or return to a saved app location.");
        if (category is "haven-history" or "haven-bookmarks" or "haven-tabs-address")
            yield return Utility(BrowserNativePage.History, "Open history", "Search or remove visits on this device.");
        if (category is "haven-general" or "haven-tabs-address" or "haven-storage-cache")
            yield return Utility(BrowserNativePage.Downloads, "Downloads", "Review download requests and find completed files.");
    }

    private static string LinkIcon(HomeSettingsCatalog.Link link) => link.Owner switch
    {
        HomeSettingsOwner.ModelPicker => "cpu",
        HomeSettingsOwner.Profile => "user",
        HomeSettingsOwner.Notifications => "bell",
        _ when link.App is not null => "apps",
        _ => link.Address?.Authority switch
        {
            "settings" => "settings",
            "bookmarks" => "bookmark",
            "history" => "history",
            "downloads" => "download",
            "newtab" => link.Address.ResourceSegments.Count == 0 ? "compass" : "sliders",
            "home" => link.Address.ResourceSegments.FirstOrDefault() switch
            {
                "dashboard" => "layout-dashboard",
                "library" => "library",
                "events" => "calendar",
                "models" => "cpu",
                _ => "home"
            },
            _ => "link"
        }
    };
}
