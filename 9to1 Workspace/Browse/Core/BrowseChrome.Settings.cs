using Haven.Browser;

namespace HavenOS.Apps.Browse;

public sealed partial record BrowseEngineTabRequest
{
    internal BrowserRenderingPreferences Rendering { get; init; } = new();
    internal Func<BrowserDeveloperToolsPreferences>? InspectorPreferences { get; init; }
}

public sealed partial class BrowseChrome
{
    public BrowserRenderingPreferences BrowserRendering => _data.RenderingFor(_homeProfileId);

    public Task<BrowseChromeSnapshot> SaveBrowserRenderingAsync(BrowserRenderingPreferences preferences,
        CancellationToken token = default) => RetainContentTransition(async () =>
    {
        DemandBrowserSettings();
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This engine cannot use these rendering settings.");
        await _data.SaveRenderingAsync(_homeProfileId, preferences, token).ConfigureAwait(false);
        _status = "Updated browser settings will apply to new web tabs.";
        return Publish();
    }, token);

    public BrowserDeveloperToolsPreferences DeveloperToolsPreferences => _data.DeveloperToolsFor(_homeProfileId);

    public Task<BrowseChromeSnapshot> SaveDeveloperToolsPreferencesAsync(BrowserDeveloperToolsPreferences preferences,
        CancellationToken token = default) => RetainContentTransition(async () =>
    {
        DemandBrowserSettings();
        await _data.SaveDeveloperToolsAsync(_homeProfileId, preferences, token).ConfigureAwait(false);
        _status = "Developer tools preferences updated for the next time you open them.";
        return Publish();
    }, token);

    /// <summary>Reads the canonical durable setting, including a failed save's rollback.</summary>
    public bool HistoryRecordingEnabled { get { ThrowIfDisposed(); return _data.Settings.SaveHistory; } }
    public bool TabRestoreEnabled { get { ThrowIfDisposed(); return _data.Settings.RestoreTabs; } }

    public async Task<BrowseChromeSnapshot> SetHistoryRecordingAsync(bool enabled, CancellationToken token = default)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        await _data.SetHistoryRecordingAsync(enabled, token).ConfigureAwait(false);
        _status = enabled ? "Browsing history recording is on." : "Browsing history recording is off. Existing history is kept.";
        return Publish();
    }

    public async Task<BrowseChromeSnapshot> SetTabRestoreAsync(bool enabled, CancellationToken token = default)
    {
        ThrowIfCannotAccept(); token.ThrowIfCancellationRequested();
        await _data.SetTabRestoreAsync(enabled, token).ConfigureAwait(false);
        _status = enabled ? "Tabs will be restored on the next startup." : "Tab restoration is off for the next startup. Current tabs stay open.";
        return Publish();
    }
}
