namespace HavenOS.Apps.Browse;

/// <summary>
/// Composes the installed-locator and the bundled-stage locator into a single
/// effective runtime resolution used both for availability reporting and actual
/// process launch. The bundled private-engine bundle wins when verified; otherwise
/// it falls back to the installed native candidate. This is the single wiring point
/// so the packaged browser is actually usable, while preserving the separate
/// installed-default candidates and their unchanged test-injection semantics.
/// </summary>
public class ChromiumRuntimeResolver
{
    public static readonly ChromiumRuntimeResolver Instance = new();

    private readonly ChromiumLocator _installed;
    private readonly BundledChromiumLocator _bundled;
    private readonly bool _useExplicitRuntime;

    protected ChromiumRuntimeResolver(ChromiumLocator? installed = null,
                                      BundledChromiumLocator? bundled = null)
    {
        _useExplicitRuntime = installed is null && bundled is null;
        _installed = installed ?? ChromiumLocator.Instance;
        _bundled = bundled ?? BundledChromiumLocator.Instance;
    }

    /// <summary>An explicit "no bundled" locator so an injected installed-only
    /// resolver never consults the global bundled default.</summary>
    private sealed class NoBundled : BundledChromiumLocator
    {
        public override string CandidateLauncher => "/nonexistent/bundle/launcher";
        public override string? Find() => null;
    }

    private static readonly BundledChromiumLocator NoBundledInstance = new NoBundled();

    /// <summary>Build a resolver whose installed part is a specific locator and
    /// whose bundled part is explicitly disabled — this preserves the existing
    /// test-injection semantics where only the injected installed locator is
    /// consulted. Production uses <see cref="Instance"/> (bundle + installed).</summary>
    public static ChromiumRuntimeResolver FromInstalled(ChromiumLocator installed)
        => new(installed, NoBundledInstance);

    /// <summary>Effective runtime path, in order: verified installed x64 runtime, scoped explicit developer override,
    /// verified x64 bundle packaged beside the application binary
    /// (<c>engines/chromium/</c>), verified ARM stage, then installed native candidate.</summary>
    public virtual string? Find()
    {
        if (!OperatingSystem.IsLinux()) return null;
        if (!_useExplicitRuntime) return _bundled.Find() ?? _installed.Find();
        // Only the installed, pinned binary has the exact Ubuntu sandbox
        // rule. In particular an unpacked preview of the same build must not
        // shadow it simply because it also has a copy of the engine.
        return ExplicitChromiumRuntime.FindInstalled()
            ?? ExplicitChromiumRuntime.FindConfigured()
            ?? ExplicitChromiumRuntime.FindBundled()
            ?? _bundled.Find() ?? _installed.Find();
    }
}
