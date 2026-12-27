using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>Exact-tab operations used by the native tab context menu. The tab id is captured
/// before admission; a menu on a background tab never silently acts on the selected tab.</summary>
public sealed partial class BrowseChrome
{
    public Task<BrowseChromeSnapshot> RenameTabAsync(Guid tabId, string? name, CancellationToken token = default) =>
        RetainContentTransition(async () =>
        {
            ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
            var tab = RequireTab(tabId);
            if (tab.IsHome) throw new InvalidOperationException("Home keeps its permanent name.");
            tab.TitleOverride = NormalizeTabTitleOverride(name);
            await SaveTabsAsync(token).ConfigureAwait(false);
            _status = "Tab renamed.";
            return Publish();
        }, token);

    private static string FormatAuthorityTitle(string? authority)
    {
        if (string.IsNullOrWhiteSpace(authority)) return "App";
        return char.ToUpperInvariant(authority[0]) + authority[1..];
    }

    private static string? NormalizeTabTitleOverride(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var normalized = name.Trim();
        if (normalized.Length > 120 || normalized.Any(char.IsControl))
            throw new ArgumentException("Tab names must contain at most 120 characters without control characters.", nameof(name));
        return normalized;
    }

    public Task<BrowseChromeSnapshot> DuplicateTabAsync(Guid tabId, CancellationToken token = default) =>
        RetainContentTransition(async () =>
        {
            ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
            var source = RequireTab(tabId);
            if (source.IsHome) throw new InvalidOperationException("Home already stays available in this window.");
            var duplicate = await AddRuntimeAsync(Guid.NewGuid(), source.Title, source.Address, source.Privacy,
                string.Empty, token, source.ProfileId, titleOverride: source.TitleOverride).ConfigureAwait(false);
            lock (_nativeSourceGate) { _tabs.Remove(duplicate); _tabs.Insert(_tabs.IndexOf(source) + 1, duplicate); }
            NormalizeTabPlacement();
            SelectTabPresentation(duplicate.Id);
            await SaveTabsAsync(token).ConfigureAwait(false);
            _status = "Tab duplicated.";
            return Publish();
        }, token, blocksRetirement: true);

    public Task<BrowseChromeSnapshot> ReloadTabAsync(Guid tabId, CancellationToken token = default)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        var target = RequireTab(tabId);
        if (!target.Address.IsWeb)
            return OpenContentAsync(target.Address, openInNewTab: false, sourceTabId: target.Id, cancellationToken: token);
        return RunNavigationAsync(target, async (tab, cancellation) =>
        {
            if (tab.Host is null) throw new PlatformNotSupportedException(EngineUnavailableReason(tab.Engine));
            await tab.Session.ReloadAsync(cancellation).ConfigureAwait(false);
            ApplyHostState(tab, tab.Session.State);
            tab.Status = "Page reloaded.";
        }, token);
    }

    /// <param name="side">Zero closes other tabs; -1 closes tabs to the left; 1 closes tabs to the right.</param>
    public Task<BrowseChromeSnapshot> CloseOtherTabsAsync(Guid anchorTabId, int side = 0, CancellationToken token = default)
    {
        if (side is < -1 or > 1) throw new ArgumentOutOfRangeException(nameof(side));
        return RetainContentTransition(async () =>
        {
            ThrowIfCannotAccept(); token.ThrowIfCancellationRequested(); RequireTab(anchorTabId);
            var anchorIndex = _tabs.FindIndex(tab => tab.Id == anchorTabId);
            var candidates = _tabs.Where((tab, index) => tab.Id != anchorTabId && !tab.IsHome && !tab.IsPinned &&
                (side == 0 || side < 0 && index < anchorIndex || side > 0 && index > anchorIndex))
                .Select(tab => tab.Id).ToArray();
            foreach (var id in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (_tabs.All(tab => tab.Id != id)) continue;
                await CloseTabCoreAsync(id, token).ConfigureAwait(false);
                // A genuine pending-edit refusal keeps this tab and stops the batch. Never
                // convert a refusal into a destructive "close all" or clear another owner.
                if (_tabs.Any(tab => tab.Id == id)) return State;
            }
            return State;
        }, token);
    }

    public Task<BrowseChromeSnapshot> CloseSplitViewForTabAsync(Guid tabId, CancellationToken token = default) =>
        RetainContentTransition(async () =>
        {
            ThrowIfCannotAccept(); token.ThrowIfCancellationRequested(); RequireTab(tabId);
            var split = _splitViews.SingleOrDefault(item => item.PaneTabIds.Contains(tabId));
            if (split is null) return State;
            _splitViews.Remove(split);
            if (_activeSplitViewId == split.Id) { _activeSplitViewId = null; _paneTabIds.Clear(); }
            return await SavePaneLayoutCoreAsync("Split separated. Both tabs remain open.", token).ConfigureAwait(false);
        }, token);
}
