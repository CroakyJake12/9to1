using Avalonia;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseNativeWorkspace
{
    internal Func<string, Point?>? ToolbarAnchor { get; set; }
    private sealed record BookmarkEdit(Guid TabId, string Address, BrowserBookmark? Saved);
    private BookmarkEdit? _bookmarkEdit;
    private string _bookmarkName = "", _bookmarkFolder = "", _bookmarkProblem = "";
    private sealed record NavigationMenu(Guid TabId, string Address, bool Forward);
    private NavigationMenu? _navigationMenu;
    private IReadOnlyList<BrowseHistoryStep> _navigationSteps = [];
    private string _navigationMessage = "";
    private Thickness _pageMenuMargin;
    private double PageMenuWidth => Math.Clamp(_searchViewportWidth - 24, 0, 344);

    private void AnchorMenu(string button)
    {
        var anchor = ToolbarAnchor?.Invoke(button) ?? new Point(_searchViewportWidth / 2, 84);
        var left = Math.Clamp(anchor.X - PageMenuWidth / 2, 12, Math.Max(12, _searchViewportWidth - PageMenuWidth - 12));
        _pageMenuMargin = new Thickness(left, anchor.Y + 5, 12, 12);
    }

    private static bool CanShareLocation(BrowseTabSnapshot tab) =>
        tab.CanSaveLocation && (tab.Address.WebUri is not { } web ||
            !BrowserNativeRequestPolicy.RequiresEphemeralAddress(web));

    private static BrowserBookmark? SavedBookmark(BrowseTabSnapshot tab, BrowseChromeSnapshot snapshot) =>
        snapshot.Bookmarks.FirstOrDefault(bookmark => tab.Address.WebUri is { } address
            ? bookmark.AppProfileId is null && string.Equals(bookmark.Address, address.ToString(), StringComparison.OrdinalIgnoreCase)
            : bookmark.AppProfileId == tab.ProfileId && bookmark.Address == tab.Address.Value);

    private bool CurrentBookmark(BookmarkEdit editor)
    {
        var current = _chrome.State;
        return current.Tabs.FirstOrDefault(item => item.Id == editor.TabId) is { } tab &&
            CanShareLocation(tab) && tab.Address.Value == editor.Address && SavedBookmark(tab, current) == editor.Saved;
    }

    private void EditBookmark(BrowseTabSnapshot tab)
    {
        if (!CanShareLocation(tab)) return;
        DismissTransientMenus();
        var saved = SavedBookmark(tab, _snapshot);
        _bookmarkEdit = new(tab.Id, tab.Address.Value, saved);
        _bookmarkName = saved?.Title ?? tab.Title;
        _bookmarkFolder = saved?.Group ?? "Bookmarks";
        _bookmarkProblem = "";
        AnchorMenu("BrowseBookmarkButton");
        Changed();
    }

    private async Task CommitBookmarkAsync(bool remove, CancellationToken token)
    {
        if (_bookmarkEdit is not { } edit) return;
        if (!CurrentBookmark(edit))
        {
            _bookmarkProblem = "The page or bookmark changed. Reopen the editor to review it.";
            return;
        }
        try
        {
            if (remove && edit.Saved is { } existing)
                await Operation(() => _chrome.RemoveBookmarkAsync(existing.Id, token));
            else if (!remove)
                await Operation(() => _chrome.SaveBookmarkAsync(edit.TabId, edit.Address,
                    _bookmarkName.Trim(), _bookmarkFolder.Trim(), token));
            if (ReferenceEquals(_bookmarkEdit, edit)) _bookmarkEdit = null;
        }
        catch
        {
            if (ReferenceEquals(_bookmarkEdit, edit)) _bookmarkProblem = "Could not update this bookmark. Check access and try again.";
            throw;
        }
    }

    private async Task ShowNavigationMenuAsync(bool forward, CancellationToken token)
    {
        var tab = _snapshot.SelectedTab;
        DismissTransientMenus();
        var menu = new NavigationMenu(tab.Id, tab.Address.Value, forward);
        _navigationMenu = menu;
        _navigationSteps = [];
        _navigationMessage = "Loading history…";
        AnchorMenu(forward ? "BrowseForwardButton" : "BrowseBackButton");
        Changed();
        lock (_sourceGate) CheckAdmission(_originalOperations);
        var task = _chrome.GetHistoryStepsAsync(tab.Id, forward, token);
        lock (_sourceGate) Retain(_originalOperations, task);
        try
        {
            var steps = await task;
            if (!ReferenceEquals(_navigationMenu, menu) || !IsOriginalPublicationCurrent) return;
            _navigationSteps = steps;
            _navigationMessage = steps.Count == 0 ? "No more pages in this direction." : "";
        }
        catch
        {
            if (ReferenceEquals(_navigationMenu, menu)) _navigationMessage = "Could not load this tab’s history.";
            throw;
        }
    }

    private sealed record SiteRule(Guid Tab, string Address, BrowserSitePermissionKind Kind,
        string Name, BrowserSitePermissionDecision Decision);

    private SiteRule[] SiteRules()
    {
        var tab = _snapshot.SelectedTab;
        if (!IsReady || !_profileMenuOpen || !_toolsOpen || !_engineOptionsOpen || !tab.Address.IsWeb ||
            _chrome.State.SelectedTabId != tab.Id || _chrome.State.SelectedTab.Address != tab.Address) return [];
        return Enum.GetValues<BrowserSitePermissionKind>()
            .Where(kind => _chrome.CanSetSitePermission(kind, tab.Engine))
            .Select(kind => new SiteRule(tab.Id, tab.Address.Value,
            kind, kind switch
            {
                BrowserSitePermissionKind.Geolocation => "Location",
                BrowserSitePermissionKind.WindowManagement => "Pop-ups",
                BrowserSitePermissionKind.ClipboardRead => "Read clipboard",
                BrowserSitePermissionKind.MultipleAutomaticDownloads => "Automatic downloads",
                BrowserSitePermissionKind.FileReadWrite => "File access",
                BrowserSitePermissionKind.LocalFonts => "Local fonts",
                BrowserSitePermissionKind.MidiSystemExclusiveMessages => "MIDI device messages",
                _ => kind.ToString()
            }, _chrome.SelectedPermission(kind))).ToArray();
    }

    private bool PageMenuValue(string path, out object? value)
    {
        value = path switch
        {
            "PageMenuMargin" => _pageMenuMargin,
            "PageMenuWidth" => PageMenuWidth,
            "PageMenuHeight" => Math.Clamp(_searchViewportHeight - _pageMenuMargin.Top - 18, 0, 435),
            "BookmarkEditorOpen" => _bookmarkEdit != null,
            "BookmarkHeading" => _bookmarkEdit?.Saved == null ? "Add bookmark" : "Edit bookmark",
            "BookmarkLocation" => _bookmarkEdit?.Address ?? "",
            "BookmarkName" => _bookmarkName,
            "BookmarkFolder" => _bookmarkFolder,
            "BookmarkExists" => _bookmarkEdit?.Saved != null,
            "BookmarkProblem" => _bookmarkProblem,
            "HasBookmarkProblem" => _bookmarkProblem.Length > 0,
            "NavigationMenuOpen" => _navigationMenu != null,
            "NavigationHeading" => _navigationMenu?.Forward == true ? "Forward" : "Back",
            "NavigationSteps" => _navigationSteps,
            "NavigationMessage" => _navigationMessage,
            "HasNavigationMessage" => _navigationMessage.Length > 0,
            "HardReloadHint" => WithShortcut("Hard Reload (Bypass Cache)", "9to1.Browse.HardReload", "Ctrl+Shift+R"),
            _ => null
        };
        return value != null;
    }
}
