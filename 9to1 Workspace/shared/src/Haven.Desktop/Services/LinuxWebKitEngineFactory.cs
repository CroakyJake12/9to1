using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

/// <summary>Compatibility-only Linux WebKit refusal contract. The real Linux Browse owner
/// selects verified Chromium or Firefox; WebKit is not an admissible substitute.</summary>
public sealed class LinuxWebKitEngineFactory : IBrowseEngineHostFactory, IBrowseEngineAvailability
{
    // Retain the established refusal signature for existing callers and historical
    // availability checks, not the former unreachable native renderer. Its concrete
    // tab type is intentionally retired; unknown external direct binary callers
    // have not been verified as compatible.
    public bool IsSupported => false;
    public string UnsupportedReason => "Firefox (Gecko) and Chromium are not installed as Haven browser engines on Linux. The available WebKit adapter cannot substitute for either engine.";
    public bool IsEngineSupported(BrowseEngineKind engine) => false;
    public string UnsupportedReasonFor(BrowseEngineKind engine) => engine switch
    {
        BrowseEngineKind.Gecko => "The Firefox (Gecko) engine is unavailable on Linux. WebKit cannot substitute for Firefox. Your tab and engine preference are retained.",
        BrowseEngineKind.Chromium => "The Chromium engine is unavailable on Linux. WebKit cannot substitute for Chromium. Your tab and engine preference are retained.",
        _ => "The requested browser engine has no Linux supplier. Your tab and engine preference are retained."
    };
    public Task<IBrowseEngineTab> CreateAsync(BrowseEngineTabRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        throw new PlatformNotSupportedException(UnsupportedReasonFor(request.Engine));
    }
}
