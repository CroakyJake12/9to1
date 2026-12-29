using Haven.Core;
using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseChrome
{
    // The canonical session projection preserves skipped tabs, including
    // navigation and extension state. They never enter the closed-tab ring.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, BrowserTabState> _pausedTabs = [];
    public sealed record PausedTab(Guid Id, string Title);

    private IReadOnlyList<PausedTab> CapturePausedTabs(TabRuntime tab) => tab.Privacy == BrowserTabPrivacy.Standard &&
        tab.ProfileId == _homeProfileId && tab.NativePage == BrowserNativePage.Settings
        ? _pausedTabs.Values.Select(item => new PausedTab(item.Id, item.TitleOverride ?? item.Title)).ToArray()
        : [];

    public Task<BrowseChromeSnapshot> RetryPausedTabAsync(Guid id, CancellationToken token = default) =>
        RetainContentTransition(async () =>
        {
            ThrowIfCannotAccept();
            token.ThrowIfCancellationRequested();
            var source = SelectedRuntime();
            if (source.NativePage != BrowserNativePage.Settings || source.Privacy != BrowserTabPrivacy.Standard ||
                source.ProfileId != _homeProfileId || !_pausedTabs.TryGetValue(id, out var item) ||
                item.ProfileId != _homeProfileId || item.Privacy != BrowserTabPrivacy.Standard ||
                !TryStoredAddress(item.Address, out var address) || !RecognizesLocation(address!) ||
                _tabs.Any(current => current.Id == id))
            {
                _status = "This saved location isn’t available. Reopen it from the original app.";
                return Publish();
            }
            // A retry is always a fresh admission through the original owner.
            var group = _tabGroups.Any(savedGroup => savedGroup.Id.ToString("D") == item.Group) ? item.Group : string.Empty;
            var opened = await AddRuntimeAsync(id, item.Title, address!, item.Privacy, group, token, item.ProfileId,
                restoring: true, isPinned: item.IsPinned == true, titleOverride: item.TitleOverride,
                boardPageRestoreHint: item.BoardPageRestoreHint).ConfigureAwait(false);
            if (_recoveryLedger is not null)
                await _recoveryLedger.ResetQuarantineAsync(address!.Value, token).ConfigureAwait(false);
            _pausedTabs.TryRemove(id, out _);
            NormalizeTabPlacement();
            if (source.Id == _selectedTabId) SelectTabPresentation(opened.Id);
            await SaveTabsAsync(token).ConfigureAwait(false);
            _status = opened.Status;
            return Publish();
        }, token, blocksRetirement: true);

    private const int MaximumClosedTabs = 25;
    private readonly List<ClosedTab> _closedTabs = [];
    private readonly object _closedTabsGate = new();
    private Guid? _reopeningClosedTabId;
    public bool CanReopenClosedTab
    { get { lock (_closedTabsGate) return !_nativeRetiring && !_disposed && _closedTabs.Count > 0; } }
    private bool HasClosedAppTab
    { get { lock (_closedTabsGate) return _closedTabs.Count > 0 && !_closedTabs[^1].Address.IsWeb; } }

    private sealed record ClosedTab(Guid Id, string Title, AppContentAddress Address, string ProfileId, string Group,
        int Index, BrowseEngineKind? EngineOverride, bool IsPinned, DateTimeOffset ClosedAt, string? TitleOverride = null,
        BoardPageRestoreHint? BoardPageRestoreHint = null);

    private void RememberClosedTab(TabRuntime tab, int index, BrowseEngineKind? engineOverride)
    {
        if (tab.Privacy != BrowserTabPrivacy.Standard) return;
        // The sole caller reaches this point only after the original close has
        // settled and the runtime was removed. NativeApp means the restored
        // owner actually published; a deferred/failed restore alone contributes
        // no new hint. Use its last exact cached observation, never a fresh read.
        var boardPage = _tabSessionPersistence is not null && tab.EngineState == BrowseEngineState.NativeApp &&
            tab.AppOwner is null && tab.AppOwners.Count == 0 && tab.Host is null && tab.PendingHosts.Count == 0 &&
            tab.BoardPageRestoreHint is { } hint && hint.Matches(tab.Id, tab.ProfileId, tab.Address) ? hint : null;
        lock (_closedTabsGate)
        {
            _closedTabs.Add(new(tab.Id, tab.Title, tab.Address, tab.ProfileId, tab.Group, index,
                engineOverride, tab.IsPinned, DateTimeOffset.UtcNow, tab.TitleOverride, boardPage));
            if (_closedTabs.Count > MaximumClosedTabs) _closedTabs.RemoveAt(0);
        }
    }

    private void RestoreClosedTabs(IReadOnlyList<BrowseClosedTabProjection> projection)
    {
        lock (_closedTabsGate) _closedTabs.Clear();
        var openIds = _tabs.Select(tab => tab.Id).ToHashSet();
        var seen = new HashSet<Guid>();
        var restored = new List<ClosedTab>();
        foreach (var item in projection.TakeLast(MaximumClosedTabs))
        {
            var saved = item.Tab;
            if (saved.Privacy != BrowserTabPrivacy.Standard || saved.Id == Guid.Empty ||
                openIds.Contains(saved.Id) || !seen.Add(saved.Id) || item.Index < 0 ||
                saved.ProfileId is { Length: > 0 } profile && string.IsNullOrWhiteSpace(profile) ||
                item.EngineOverride is { } engine && !Enum.IsDefined(engine) ||
                !TryStoredAddress(saved.Address, out var address)) continue;
            var profileId = string.IsNullOrEmpty(saved.ProfileId) ? _homeProfileId : saved.ProfileId!;
            var boardPage = _tabSessionPersistence is not null && saved.BoardPageRestoreHint is { } hint &&
                StringComparer.Ordinal.Equals(saved.Address, address!.Value) &&
                hint.Matches(saved.Id, profileId, address) ? hint : null;
            restored.Add(new(saved.Id, saved.Title, address!, profileId,
                saved.Group ?? string.Empty, item.Index, item.EngineOverride, saved.IsPinned == true, saved.UpdatedAt,
                saved.TitleOverride, boardPage));
        }
        lock (_closedTabsGate) _closedTabs.AddRange(restored);
    }

    private void RestoreStandaloneClosedTabs() => RestoreClosedTabs(_data.ClosedTabs.Select(item =>
    {
        var engine = Enum.TryParse<BrowseEngineKind>(item.EngineOverride, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed) ? parsed : (BrowseEngineKind?)null;
        return new BrowseClosedTabProjection(item.Tab, item.Index, engine);
    }).ToArray());

    private IReadOnlyList<BrowseClosedTabProjection> CaptureClosedTabs(IReadOnlySet<Guid>? openIds = null)
    {
        lock (_closedTabsGate)
            return _closedTabs.Where(closed => openIds is null || !openIds.Contains(closed.Id))
                .Select(closed => new BrowseClosedTabProjection(
                new BrowserTabState(closed.Id, closed.Title, closed.Address.Value, BrowserTabPrivacy.Standard,
                    closed.Group, closed.ClosedAt)
                {
                    ProfileId = closed.ProfileId, IsPinned = closed.IsPinned, TitleOverride = closed.TitleOverride,
                    BoardPageRestoreHint = _tabSessionPersistence is not null && closed.BoardPageRestoreHint is { } hint &&
                        hint.Matches(closed.Id, closed.ProfileId, closed.Address) ? hint : null
                }, closed.Index, closed.EngineOverride))
                .ToArray();
    }

    public Task<BrowseChromeSnapshot> ReopenClosedTabAsync(CancellationToken token = default) =>
        RetainContentTransition(() => ReopenClosedTabCoreAsync(token), token, HasClosedAppTab);

    private async Task<BrowseChromeSnapshot> ReopenClosedTabCoreAsync(CancellationToken token)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        ClosedTab? closed = null;
        lock (_closedTabsGate)
        {
            if (_closedTabs.Count > 0) closed = _closedTabs[^1];
            if (closed is not null && _reopeningClosedTabId is not null)
                throw new InvalidOperationException("A recently closed tab is already being restored.");
            if (closed is not null) _reopeningClosedTabId = closed.Id;
        }
        if (closed is null)
        { _status = "No closed standard tab is available to reopen."; return Publish(); }
        _enginePolicy.SetTabOverride(closed.Id, closed.EngineOverride);
        TabRuntime tab;
        try
        {
            tab = await AddRuntimeAsync(closed.Id, closed.Title, closed.Address,
                BrowserTabPrivacy.Standard, closed.Group, token, closed.ProfileId,
                isPinned: closed.IsPinned, titleOverride: closed.TitleOverride,
                boardPageRestoreHint: closed.BoardPageRestoreHint).ConfigureAwait(false);
        }
        catch
        {
            _enginePolicy.SetTabOverride(closed.Id, null);
            lock (_closedTabsGate) _reopeningClosedTabId = null;
            throw;
        }
        // Once the original tab exists, it must not be created again on retry,
        // including when a later durable write fails and is retained by its owner.
        lock (_closedTabsGate)
        {
            var closedIndex = _closedTabs.FindLastIndex(item => item.Id == closed.Id);
            if (closedIndex >= 0) _closedTabs.RemoveAt(closedIndex);
            _reopeningClosedTabId = null;
        }
        _tabs.Remove(tab); _tabs.Insert(Math.Clamp(closed.Index, 0, _tabs.Count), tab);
        NormalizeTabPlacement();
        SelectTabPresentation(tab.Id);
        await SaveEnginePreferencesAsync(token).ConfigureAwait(false);
        await SaveTabsAsync(token).ConfigureAwait(false);
        _status = tab.EngineState == BrowseEngineState.Ready ? "Closed tab reopened." : "Closed tab restored. " + tab.Status;
        return Publish();
    }
}
