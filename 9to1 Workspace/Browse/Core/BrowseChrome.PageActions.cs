using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed record BrowseHistoryStep(int EntryId, string Title, string Address)
{
    internal Guid Source { get; init; }
}

internal interface IBrowseHistorySource
{
    Task<IReadOnlyList<BrowseHistoryStep>> ReadStepsAsync(bool forward, CancellationToken token);
    Task JumpAsync(BrowseHistoryStep step, Func<Uri, bool> admit, CancellationToken token);
}

internal interface IBrowseHardReload
{
    Task ReloadIgnoringCacheAsync(CancellationToken token);
}

public sealed partial class BrowseChrome
{
    public BrowserSitePermissionDecision SelectedPermission(BrowserSitePermissionKind kind) =>
        GetPermission(SelectedRuntime(), kind);

    public async Task<BrowseChromeSnapshot> SaveBookmarkAsync(Guid tabId, string expectedAddress,
        string title, string folder, CancellationToken token = default)
    {
        ThrowIfCannotAccept();
        token.ThrowIfCancellationRequested();
        var tab = RequireTab(tabId);
        if (tab.Address.Value != expectedAddress || !tab.Address.IsWeb && !CanBookmarkApp(tab))
            throw new InvalidOperationException("The location changed. Open the bookmark editor again.");
        if (string.IsNullOrWhiteSpace(title) || title.Any(char.IsControl) || folder.Any(char.IsControl))
            throw new ArgumentException("Enter a name and use a single line for each field.");
        if (tab.Address.IsWeb)
            await _data.AddBookmarkAsync(title, expectedAddress, folder, token).ConfigureAwait(false);
        else
            await _data.SaveAppBookmarkAsync(title, tab.Address, tab.ProfileId, folder, token).ConfigureAwait(false);
        _status = "Bookmark saved.";
        return Publish();
    }

    public bool CanHardReload(Guid tabId) =>
        RequireTab(tabId) is { Address.IsWeb: true, Host: IBrowseHardReload, EngineState: BrowseEngineState.Ready };

    public Task<BrowseChromeSnapshot> HardReloadAsync(Guid tabId, CancellationToken token = default)
    {
        ThrowIfCannotAccept();
        return RunNavigationAsync(RequireTab(tabId), async (tab, cancellation) =>
        {
            EnsureWebAddress(tab.Address);
            if (tab.Host is not IBrowseHardReload engine)
                throw new InvalidOperationException("This page cannot reload without cache.");
            await engine.ReloadIgnoringCacheAsync(cancellation).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
        }, token);
    }

    public async Task<IReadOnlyList<BrowseHistoryStep>> GetHistoryStepsAsync(Guid tabId, bool forward,
        CancellationToken token = default)
    {
        ThrowIfCannotAccept();
        var tab = RequireTab(tabId);
        if (_selectedTabId != tabId || !tab.Address.IsWeb || tab.Host is not IBrowseHistorySource engine) return [];
        var steps = await engine.ReadStepsAsync(forward, token).ConfigureAwait(false);
        return _selectedTabId == tabId && ReferenceEquals(tab.Host, engine) ? steps : [];
    }

    public Task<BrowseChromeSnapshot> JumpToHistoryAsync(Guid tabId, BrowseHistoryStep step,
        CancellationToken token = default)
    {
        ThrowIfCannotAccept();
        return RunNavigationAsync(RequireTab(tabId), async (tab, cancellation) =>
        {
            EnsureWebAddress(tab.Address);
            if (tab.Host is not IBrowseHistorySource engine)
                throw new InvalidOperationException("This tab no longer has that navigation history.");
            // Resolve again after the engine has checked its own history. A menu
            // opened before a tab switch or site override is no longer authority.
            bool Admit(Uri uri) => _selectedTabId == tab.Id && ReferenceEquals(tab.Host, engine) &&
                tab.EngineState == BrowseEngineState.Ready && tab.Address.IsWeb &&
                BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed && !NeedsEngineChoice(uri, tab.Id) &&
                _enginePolicy.Resolve(uri, tab.Id) == tab.Engine;
            await engine.JumpAsync(step, Admit, cancellation).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
        }, token);
    }
}
