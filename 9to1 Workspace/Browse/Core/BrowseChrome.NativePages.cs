using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseChrome
{
    /// <summary>Opens an actual built-in CUI page in a canonical tab, retaining
    /// existing page renderers and their original download sources in other tabs.</summary>
    public Task<BrowseChromeSnapshot> OpenNativePageAsync(BrowserNativePage page, CancellationToken token = default) =>
        RetainContentTransition(() => OpenNativePageCoreAsync(page, token), token);

    private async Task<BrowseChromeSnapshot> OpenNativePageCoreAsync(BrowserNativePage page, CancellationToken token)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        var address = AppContentAddress.Parse(BrowserNativePages.Address(page).AbsoluteUri);
        var privacy = SelectedRuntime().Privacy;
        var existing = _tabs.FirstOrDefault(tab => tab.NativePage == page && tab.Privacy == privacy);
        var tab = existing ?? await AddRuntimeAsync(Guid.NewGuid(), BrowserNativePages.Title(page), address,
            privacy, string.Empty, token).ConfigureAwait(false);
        SelectTabPresentation(tab.Id);
        await SaveTabsAsync(token).ConfigureAwait(false);
        _status = tab.Status;
        return Publish();
    }

    private Task<BrowseChromeSnapshot> NavigateNativePageAsync(BrowserNativePage page, CancellationToken token) =>
        RetainContentTransition(async () =>
        {
            var tab = SelectedRuntime();
            tab.NavigationCancellation?.Cancel(); ++tab.NavigationGeneration;
            await ReplaceAppContentAsync(tab, AppContentAddress.Parse(BrowserNativePages.Address(page).AbsoluteUri), token).ConfigureAwait(false);
            _status = tab.Status; return Publish();
        }, token);

    private static void ApplyNativePage(TabRuntime tab, BrowserNativePage page)
    {
        tab.NativePage = page;
        tab.Address = AppContentAddress.Parse(BrowserNativePages.Address(page).AbsoluteUri);
        tab.BoardPageRestoreHint = null;
        tab.Title = BrowserNativePages.Title(page);
        tab.IconKey = "browse";
        tab.EngineState = BrowseEngineState.NativePage;
        tab.CanGoBack = false; tab.CanGoForward = false; tab.IsLoading = false;
        tab.FindQuery = string.Empty; tab.ZoomPercent = 100; tab.HasOriginalCommittedPage = false;
        tab.Status = tab.Title;
    }
}
