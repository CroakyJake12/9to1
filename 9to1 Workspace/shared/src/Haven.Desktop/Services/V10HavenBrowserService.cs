using System.Text.Json;
using Haven.Application;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical Haven browser address-row,
/// browser content, tools, inspector, New Tab sidebar and Explore/New Tab
/// foundation services. Canonical browser state is owned by the shared runtime;
/// this adapter persists only the small guarded Explore background/search-mode preference file.</summary>
internal sealed class V10HavenBrowserService
{
    private sealed record StoredHavenPreferences
    {
        public string Background { get; init; } = "Gradient: Ocean dawn";
        public string SearchMode { get; init; } = "Web Search";
        public bool DashboardSupplementaryStatisticsVisible { get; init; } = true;
        public bool DashboardGeneratedContentEnabled { get; init; } = true;
        public bool DashboardGeneratedLayoutEnabled { get; init; }
        public string AppsFilterMode { get; init; } = "All apps";
        public bool AppsCustomHubsEnabled { get; init; } = true;
    }

    private readonly V10FoundationService _foundation;
    private readonly string _preferencesPath;
    private readonly SemaphoreSlim _preferencesGate = new(1, 1);

    public V10HavenBrowserService(V10FoundationService foundation, IAppPaths paths)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
        ArgumentNullException.ThrowIfNull(paths);
        _preferencesPath = Path.Combine(paths.DataDirectory, "V10HavenBrowserPreferences.json");
    }

    public async Task<HavenAddressRowView> ApplyAddressRowAsync(
        HavenAddressRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenAddressRow.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserView> ApplyBrowserContentAsync(
        HavenBrowserRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserContent.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenBrowserToolsView> ApplyBrowserToolsAsync(
        HavenBrowserToolsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBrowserTools.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenInspectorView> ApplyInspectorAsync(
        HavenInspectorRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenInspector.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenNewTabSidebarView> ApplyNewTabSidebarAsync(
        HavenNewTabSidebarRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenNewTabSidebar.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenExploreNewTabView> ApplyExploreNewTabAsync(
        HavenExploreNewTabRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenExploreNewTab.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenDashboardView> ApplyDashboardAsync(
        HavenDashboardRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenDashboard.ApplyAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<HavenDashboardCustomisationView> ApplyDashboardCustomisationAsync(
        HavenDashboardCustomisationRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenDashboardCustomisation.ApplyAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<HavenBriefingView> ApplyBriefingAsync(
        HavenBriefingRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenBriefing.ApplyAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<HavenAppsHubsView> ApplyAppsHubsAsync(
        HavenAppsHubsRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.HavenAppsHubs.ApplyAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<(string Background, string SearchMode)> ReadExplorePreferencesAsync(
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!File.Exists(_preferencesPath)) return ("Gradient: Ocean dawn", "Web Search");
            await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var raw = await File.ReadAllTextAsync(_preferencesPath, token).ConfigureAwait(false);
                var stored = JsonSerializer.Deserialize<StoredHavenPreferences>(raw);
                if (stored is null) return ("Gradient: Ocean dawn", "Web Search");
                var background = NormaliseExploreBackground(stored.Background);
                var mode = stored.SearchMode is "Web Search" or "Ask AI" or "Search Your Content"
                    ? stored.SearchMode : "Web Search";
                return (background, mode);
            }
            finally { _preferencesGate.Release(); }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            return ("Gradient: Ocean dawn", "Web Search");
        }
    }

    public async Task SaveExplorePreferencesAsync(string background, string searchMode,
        CancellationToken token = default)
    {
        var normalisedBackground = NormaliseExploreBackground(background);
        var normalisedMode = searchMode is "Web Search" or "Ask AI" or "Search Your Content"
            ? searchMode : "Web Search";
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var existing = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            var stored = new StoredHavenPreferences
            {
                Background = normalisedBackground,
                SearchMode = normalisedMode,
                DashboardSupplementaryStatisticsVisible = existing.DashboardSupplementaryStatisticsVisible,
                DashboardGeneratedContentEnabled = existing.DashboardGeneratedContentEnabled,
                DashboardGeneratedLayoutEnabled = existing.DashboardGeneratedLayoutEnabled,
                AppsFilterMode = existing.AppsFilterMode,
                AppsCustomHubsEnabled = existing.AppsCustomHubsEnabled
            };
            await WriteStoredUnlockedAsync(stored, token).ConfigureAwait(false);
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task<bool> ReadDashboardStatisticsVisibleAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return (await ReadStoredUnlockedAsync(token).ConfigureAwait(false))
                .DashboardSupplementaryStatisticsVisible;
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task SaveDashboardStatisticsVisibleAsync(bool visible, CancellationToken token = default)
    {
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var existing = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            var stored = new StoredHavenPreferences
            {
                Background = existing.Background,
                SearchMode = existing.SearchMode,
                DashboardSupplementaryStatisticsVisible = visible,
                DashboardGeneratedContentEnabled = existing.DashboardGeneratedContentEnabled,
                DashboardGeneratedLayoutEnabled = existing.DashboardGeneratedLayoutEnabled,
                AppsFilterMode = existing.AppsFilterMode,
                AppsCustomHubsEnabled = existing.AppsCustomHubsEnabled
            };
            await WriteStoredUnlockedAsync(stored, token).ConfigureAwait(false);
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task<(bool GeneratedContent, bool GeneratedLayout)> ReadDashboardCustomisationAsync(
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var stored = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            return (stored.DashboardGeneratedContentEnabled, stored.DashboardGeneratedLayoutEnabled);
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task SaveDashboardCustomisationAsync(bool generatedContent, bool generatedLayout,
        CancellationToken token = default)
    {
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var existing = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            var stored = new StoredHavenPreferences
            {
                Background = existing.Background,
                SearchMode = existing.SearchMode,
                DashboardSupplementaryStatisticsVisible = existing.DashboardSupplementaryStatisticsVisible,
                DashboardGeneratedContentEnabled = generatedContent,
                DashboardGeneratedLayoutEnabled = generatedLayout,
                AppsFilterMode = existing.AppsFilterMode,
                AppsCustomHubsEnabled = existing.AppsCustomHubsEnabled
            };
            await WriteStoredUnlockedAsync(stored, token).ConfigureAwait(false);
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task<(string FilterMode, bool CustomHubsEnabled)> ReadAppsPreferencesAsync(
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var stored = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            var filter = stored.AppsFilterMode is "Installed" or "All apps" or "Pinned"
                ? stored.AppsFilterMode : "All apps";
            return (filter, stored.AppsCustomHubsEnabled);
        }
        finally { _preferencesGate.Release(); }
    }

    public async Task SaveAppsPreferencesAsync(string filterMode, bool customHubsEnabled,
        CancellationToken token = default)
    {
        var filter = filterMode is "Installed" or "All apps" or "Pinned" ? filterMode : "All apps";
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var existing = await ReadStoredUnlockedAsync(token).ConfigureAwait(false);
            var stored = new StoredHavenPreferences
            {
                Background = existing.Background,
                SearchMode = existing.SearchMode,
                DashboardSupplementaryStatisticsVisible = existing.DashboardSupplementaryStatisticsVisible,
                DashboardGeneratedContentEnabled = existing.DashboardGeneratedContentEnabled,
                DashboardGeneratedLayoutEnabled = existing.DashboardGeneratedLayoutEnabled,
                AppsFilterMode = filter,
                AppsCustomHubsEnabled = customHubsEnabled
            };
            await WriteStoredUnlockedAsync(stored, token).ConfigureAwait(false);
        }
        finally { _preferencesGate.Release(); }
    }

    private async Task<StoredHavenPreferences> ReadStoredUnlockedAsync(CancellationToken token)
    {
        try
        {
            if (!File.Exists(_preferencesPath)) return new StoredHavenPreferences();
            var raw = await File.ReadAllTextAsync(_preferencesPath, token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<StoredHavenPreferences>(raw) ?? new StoredHavenPreferences();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            return new StoredHavenPreferences();
        }
    }

    private async Task WriteStoredUnlockedAsync(StoredHavenPreferences stored, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(_preferencesPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(_preferencesPath + ".tmp",
            JsonSerializer.Serialize(stored), token).ConfigureAwait(false);
        File.Move(_preferencesPath + ".tmp", _preferencesPath, overwrite: true);
    }

    private static string NormaliseExploreBackground(string? background) =>
        background is "Gradient: Ocean dawn" or "Solid: Midnight" or "Abstract: Aurora"
            ? background : "Gradient: Ocean dawn";
}
