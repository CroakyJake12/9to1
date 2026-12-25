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
    private sealed record StoredExplorePreferences
    {
        public string Background { get; init; } = "Gradient: Ocean dawn";
        public string SearchMode { get; init; } = "Web Search";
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
                var stored = JsonSerializer.Deserialize<StoredExplorePreferences>(raw);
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
        var stored = new StoredExplorePreferences
        {
            Background = normalisedBackground,
            SearchMode = normalisedMode
        };
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(_preferencesPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(_preferencesPath + ".tmp",
                JsonSerializer.Serialize(stored), token).ConfigureAwait(false);
            File.Move(_preferencesPath + ".tmp", _preferencesPath, overwrite: true);
        }
        finally { _preferencesGate.Release(); }
    }

    private static string NormaliseExploreBackground(string? background) =>
        background is "Gradient: Ocean dawn" or "Solid: Midnight" or "Abstract: Aurora"
            ? background : "Gradient: Ocean dawn";
}
