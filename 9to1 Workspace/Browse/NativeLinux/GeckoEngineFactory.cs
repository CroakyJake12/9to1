using Avalonia.Threading;
using Haven.Application;
using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>
/// Linux Firefox (Gecko) engine producer. Only explicit Gecko requests are admitted
/// and availability is truthful: if no verified Firefox supplier is resolved, no
/// process or view is created and Chromium remains a separate backend. The native
/// view (frame surface) is constructed on the Avalonia UI thread.
/// </summary>
public sealed class GeckoEngineFactory : IBrowseEngineHostFactory, IBrowseEngineAvailability
{
    private readonly FirefoxRuntimeResolver _resolver;
    private readonly GeckoProfilePool _pool;
    private readonly Func<Func<GeckoEngineTab>, Task<GeckoEngineTab>> _uiMarshal;

    public GeckoEngineFactory() : this(FirefoxRuntimeResolver.Instance) { }

    internal GeckoEngineFactory(FirefoxRuntimeResolver resolver)
        : this(resolver, new GeckoProfilePool(resolver)) { }

    internal GeckoEngineFactory(FirefoxRuntimeResolver resolver, GeckoProfilePool pool)
        : this(resolver, pool, DefaultUiMarshal) { }

    internal GeckoEngineFactory(FirefoxRuntimeResolver resolver, GeckoProfilePool pool,
        Func<Func<GeckoEngineTab>, Task<GeckoEngineTab>> uiMarshal)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _pool = pool;
        _uiMarshal = uiMarshal ?? throw new ArgumentNullException(nameof(uiMarshal));
    }

    private static Task<GeckoEngineTab> DefaultUiMarshal(Func<GeckoEngineTab> create)
    {
        if (Dispatcher.UIThread.CheckAccess()) return Task.FromResult(create());
        return Dispatcher.UIThread.InvokeAsync(create).GetTask();
    }

    public bool IsSupported => _resolver.Find() is not null;
    public string UnsupportedReason => IsSupported
        ? "Firefox is installed but could not be started for this tab."
        : "No verified Firefox runtime is available in this 9to1 installation. Chromium is available as a separate engine; install or repair the verified Firefox runtime to use Firefox.";

    public bool IsEngineSupported(BrowseEngineKind engine) => IsSupported && engine == BrowseEngineKind.Gecko;

    public string UnsupportedReasonFor(BrowseEngineKind engine) => engine switch
    {
        BrowseEngineKind.Gecko => IsSupported
            ? "Firefox is installed but could not be started for this tab. Its tab identity, preference and profile are retained."
            : "No verified Firefox runtime is available in this 9to1 installation. Its tab identity, preference and profile are retained; choose Chromium explicitly, or use an installation that provides the verified Firefox runtime.",
        BrowseEngineKind.Chromium => "This is the Firefox (Gecko) Linux engine. Chromium is supplied as a separate explicit backend.",
        _ => "The requested browser engine has no Linux Firefox supplier."
    };

    public async Task<IBrowseEngineTab> CreateAsync(BrowseEngineTabRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The Firefox (Gecko) engine is Linux-only.");
        if (request.Engine != BrowseEngineKind.Gecko || request.RuntimeManifest == null && !IsEngineSupported(request.Engine)) throw new PlatformNotSupportedException(UnsupportedReasonFor(request.Engine));
        if (request.TabId == Guid.Empty) throw new ArgumentException("A canonical tab id is required.", nameof(request));
        if (!Path.IsPathFullyQualified(request.ProfileDirectory)) throw new ArgumentException("The tab must supply an absolute engine-isolated profile.", nameof(request));

        var lease = await _pool.AcquireAsync(request.ProfileDirectory, cancellationToken,
            privateProfile: request.Privacy == BrowserTabPrivacy.Private, packages: request.ContentPackages,
            runtimeManifest: request.RuntimeManifest).ConfigureAwait(false);
        GeckoEngineTab? tab = null;
        try
        {
            if (request.BindPermissions is { } bind && lease.Connection is IBrowsePermissionEndpoint endpoint)
                await bind(endpoint, cancellationToken).ConfigureAwait(false);
            tab = await _uiMarshal(() => new GeckoEngineTab(request, lease)).ConfigureAwait(false);
            await tab.InitializeAsync(cancellationToken).ConfigureAwait(false);
            return tab;
        }
        catch (Exception startup)
        {
            try
            {
                if (tab is not null) await tab.DisposeAsync().ConfigureAwait(false);
                else await lease.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception retirement)
            {
                throw new AggregateException("Firefox startup and cleanup failed.", startup, retirement);
            }
            throw;
        }
    }
}

/// <summary>
/// Minimal Linux dual-engine adapter seam. It preserves BrowseChrome's existing
/// engine selection/availability contract while routing Gecko to the real Firefox
/// engine and Chromium to the existing verified Chromium engine. The desktop host
/// wires this single factory in place of ChromiumEngineFactory; no DevTools or
/// shared UI contracts are changed here.
/// </summary>
public sealed class LinuxBrowseEngineFactory : IBrowseEngineHostFactory, IBrowseEngineAvailability, IBrowseRuntimeHost
{
    Task<string> IBrowseRuntimeHost.VerifyRuntimeAsync(BrowseEngineKind engine, string source, string profileDirectory,
        CancellationToken token) => Task.Run(() => VerifiedBrowserRuntime.VerifyAsync(engine, source, profileDirectory, token), token);

    private readonly ChromiumEngineFactory _chromium;
    private readonly GeckoEngineFactory _gecko;

    public LinuxBrowseEngineFactory() : this(new ChromiumEngineFactory(), new GeckoEngineFactory()) { }

    public LinuxBrowseEngineFactory(BrowserDownloadTransport downloadTransport, IBrowserNativeDownloadService nativeDownloads)
        : this(new ChromiumEngineFactory(downloadTransport, nativeDownloads), new GeckoEngineFactory()) { }

    internal LinuxBrowseEngineFactory(ChromiumEngineFactory chromium, GeckoEngineFactory gecko)
    {
        _chromium = chromium ?? throw new ArgumentNullException(nameof(chromium));
        _gecko = gecko ?? throw new ArgumentNullException(nameof(gecko));
    }

    public bool IsSupported => _chromium.IsSupported || _gecko.IsSupported;
    public string UnsupportedReason => IsSupported
        ? "The selected browser engine could not be started for this tab."
        : "Neither Firefox (Gecko) nor Chromium is available on this Linux system. Your tab identity and address are retained.";

    public bool IsEngineSupported(BrowseEngineKind engine) => engine switch
    {
        BrowseEngineKind.Gecko => _gecko.IsEngineSupported(engine),
        BrowseEngineKind.Chromium => _chromium.IsEngineSupported(engine),
        _ => false
    };

    public string UnsupportedReasonFor(BrowseEngineKind engine) => engine switch
    {
        BrowseEngineKind.Gecko => _gecko.UnsupportedReasonFor(engine),
        BrowseEngineKind.Chromium => _chromium.UnsupportedReasonFor(engine),
        _ => "The requested browser engine has no Linux supplier."
    };

    public Task<IBrowseEngineTab> CreateAsync(BrowseEngineTabRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Engine switch
        {
            BrowseEngineKind.Gecko => _gecko.CreateAsync(request, cancellationToken),
            BrowseEngineKind.Chromium => _chromium.CreateAsync(request, cancellationToken),
            _ => throw new PlatformNotSupportedException(UnsupportedReasonFor(request.Engine))
        };
    }
}
