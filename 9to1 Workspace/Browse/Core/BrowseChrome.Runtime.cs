using System.Runtime.InteropServices;

namespace HavenOS.Apps.Browse;

public sealed record BrowseRuntimeInfo(BrowseEngineKind Engine, string Name);

internal interface IBrowseRuntimeHost
{
    Task<string> VerifyRuntimeAsync(BrowseEngineKind engine, string source, string profileDirectory, CancellationToken token);
}

public sealed partial record BrowseEngineTabRequest
{
    internal string? RuntimeManifest { get; init; }
}

public sealed partial class BrowseChrome
{
    private bool _changingRuntime;
    public bool CanAttachBrowserRuntime => OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64 && _engineFactory is IBrowseRuntimeHost;

    private string? RuntimeManifest(BrowseEngineKind engine, string profile) =>
        CanAttachBrowserRuntime && Enum.IsDefined(engine) ? _data.BrowserRuntimeFor(profile, engine == BrowseEngineKind.Gecko) : null;

    public bool HasAttachedBrowserRuntime => HasRuntimeFor(BrowseEngineKind.Chromium) || HasRuntimeFor(BrowseEngineKind.Gecko);

    private bool HasRuntimeFor(BrowseEngineKind engine) =>
        RuntimeManifest(engine, _homeProfileId) is { } manifest && File.Exists(manifest);

    public IReadOnlyList<BrowseRuntimeInfo> AttachedBrowserRuntimes =>
        Enum.GetValues<BrowseEngineKind>().Where(engine => RuntimeManifest(engine, _homeProfileId) != null)
            .Select(engine => new BrowseRuntimeInfo(engine,
                (engine == BrowseEngineKind.Gecko ? "Firefox" : "Chromium") +
                (HasRuntimeFor(engine) ? " · attached package" : " · package missing"))).ToArray();

    public Task<BrowseChromeSnapshot> AttachBrowserRuntimeAsync(BrowseEngineKind engine, string path,
        CancellationToken token = default, bool confirmed = false)
    {
        if (!confirmed) throw new InvalidOperationException("Confirm the browser package before attaching it.");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ChangeRuntimeAsync(engine, path, token);
    }

    public Task<BrowseChromeSnapshot> DetachBrowserRuntimeAsync(BrowseEngineKind engine, CancellationToken token = default) =>
        ChangeRuntimeAsync(engine, null, token);

    private Task<BrowseChromeSnapshot> ChangeRuntimeAsync(BrowseEngineKind engine, string? source, CancellationToken token) =>
        RetainContentTransition(async () =>
        {
            DemandBrowserSettings();
            if (!Enum.IsDefined(engine) || !CanAttachBrowserRuntime || _engineFactory is not IBrowseRuntimeHost host)
                throw new InvalidOperationException("This device cannot attach that browser package.");
            lock (_nativeSourceGate)
            {
                if (_changingRuntime || _changingExtension || _tabs.Any(tab => tab.ProfileId == _homeProfileId &&
                    tab.Engine == engine && (tab.Host != null || tab.PendingHosts.Count != 0 || tab.Address.IsWeb)))
                    throw new InvalidOperationException("Close this engine’s web tabs before changing its package.");
                _changingRuntime = true;
            }
            try
            {
                var manifest = source == null ? null : await host.VerifyRuntimeAsync(engine, source,
                    StandardProfileDirectoryFor(_homeProfileId), token).ConfigureAwait(false);
                DemandBrowserSettings();
                await _data.SetBrowserRuntimeAsync(_homeProfileId, engine == BrowseEngineKind.Gecko,
                    manifest, token).ConfigureAwait(false);
            }
            finally { lock (_nativeSourceGate) _changingRuntime = false; }
            _status = source == null ? "Browser package detached." : "Browser package verified and attached.";
            return Publish();
        }, token, blocksRetirement: true);
}
