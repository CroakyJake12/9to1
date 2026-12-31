using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial record BrowseEngineTabRequest
{
    internal IReadOnlyList<BrowserContentPackage> ContentPackages { get; init; } = [];
}

public sealed record BrowseExtensionInfo(Guid Id, string Name, string Version, BrowseEngineKind Engine,
    IReadOnlyList<string> Matches, bool Enabled);

public sealed partial class BrowseChrome
{
    private bool _changingExtension;

    public bool BrowserExtensionsEnabled => _data.Settings.EnableExtensions;

    public bool CanManageBrowserExtensions => OperatingSystem.IsLinux() &&
        SelectedRuntime() is { Privacy: BrowserTabPrivacy.Standard } tab && tab.ProfileId == _homeProfileId;

    public IReadOnlyList<BrowseExtensionInfo> BrowserExtensions => !CanManageBrowserExtensions ? [] :
        _data.ContentPackagesFor(_homeProfileId).Select(p => new BrowseExtensionInfo(p.Id, p.Name, p.Version,
            p.Firefox ? BrowseEngineKind.Gecko : BrowseEngineKind.Chromium,
            p.Rules.SelectMany(r => r.Matches).Distinct(StringComparer.Ordinal).ToArray(), p.Enabled))
        .OrderBy(p => p.Name).ToArray();

    private BrowseEngineTabRequest PrepareEngineRequest(BrowseEngineTabRequest request, string profile)
    {
        lock (_nativeSourceGate)
        {
            if (_changingRuntime) throw new InvalidOperationException("Finish changing the browser package first.");
            request = request with { RuntimeManifest = RuntimeManifest(request.Engine, profile) };
        }
        var id = request.TabId;
        Guid? privateId = request.Privacy == BrowserTabPrivacy.Private ? id : null;
        bool IsSelected()
        {
            lock (_nativeSourceGate) return !_disposed && !_nativeRetiring && _selectedTabId == id;
        }
        request = request with
        {
            Rendering = _data.RenderingFor(profile),
            InspectorPreferences = () => _data.DeveloperToolsFor(profile),
            BindPermissions = (owner, token) => BindPermissionsAsync(profile, privateId, owner, token),
            WebsitePolicy = new BrowseWebsitePolicy(_data, profile, request.Privacy == BrowserTabPrivacy.Private, IsSelected)
        };
        if (request.Privacy != BrowserTabPrivacy.Standard || !OperatingSystem.IsLinux() ||
            profile != _homeProfileId || !_data.Settings.EnableExtensions) return request;
        lock (_nativeSourceGate)
        {
            if (_changingExtension)
                throw new InvalidOperationException("Finish changing extensions before opening a new web tab.");
            return request with
            {
                ContentPackages = _data.ContentPackagesFor(profile).Where(p =>
                    p.Enabled && p.Firefox == (request.Engine == BrowseEngineKind.Gecko)).ToArray()
            };
        }
    }

    public Task<BrowseChromeSnapshot> ImportBrowserExtensionAsync(string path, BrowseEngineKind engine,
        CancellationToken token = default) => RetainContentTransition(async () =>
    {
        DemandBrowserSettings();
        if (!CanManageBrowserExtensions || !Enum.IsDefined(engine) || !QueryEngineCapability(engine))
            throw new InvalidOperationException("The selected browser engine is unavailable.");
        await _data.ImportContentPackageAsync(_homeProfileId, path, engine == BrowseEngineKind.Gecko, token).ConfigureAwait(false);
        _status = "Extension imported and turned off. Review its site access before enabling it.";
        return Publish();
    }, token);

    public Task<BrowseChromeSnapshot> SetBrowserExtensionEnabledAsync(Guid id, bool enabled,
        CancellationToken token = default) => ChangeExtensionAsync(id, enabled, token);

    public Task<BrowseChromeSnapshot> RemoveBrowserExtensionAsync(Guid id, CancellationToken token = default) =>
        ChangeExtensionAsync(id, null, token);

    private Task<BrowseChromeSnapshot> ChangeExtensionAsync(Guid id, bool? enabled, CancellationToken token) =>
        RetainContentTransition(async () =>
        {
            DemandBrowserSettings();
            var package = BrowserExtensions.SingleOrDefault(item => item.Id == id)
                ?? throw new InvalidOperationException("This extension is no longer installed.");
            if (enabled == true && !QueryEngineCapability(package.Engine))
                throw new InvalidOperationException("The selected browser engine is unavailable.");
            lock (_nativeSourceGate)
            {
                if (_changingExtension || _changingRuntime || _tabs.Any(tab => tab.ProfileId == _homeProfileId &&
                    tab.Privacy == BrowserTabPrivacy.Standard && tab.Engine == package.Engine &&
                    (tab.Host != null || tab.PendingHosts.Count > 0 || tab.Address.IsWeb)))
                    throw new InvalidOperationException("Close this engine’s standard web tabs before changing extensions.");
                _changingExtension = true;
            }
            try { await _data.ChangeContentPackageAsync(_homeProfileId, id, enabled, token).ConfigureAwait(false); }
            finally { lock (_nativeSourceGate) _changingExtension = false; }
            _status = enabled == null ? "Extension removed." :
                enabled.Value ? "Extension enabled for the next browser session." : "Extension turned off.";
            return Publish();
        }, token);
}
