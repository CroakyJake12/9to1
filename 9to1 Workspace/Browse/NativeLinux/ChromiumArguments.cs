namespace HavenOS.Apps.Browse;

/// <summary>
/// Builds the installed-Chromium command line for one owned process. The process
/// binds a DevTools endpoint on a random loopback-only port (port 0) so nothing
/// is exposed beyond the machine. The Chromium sandbox is deliberately preserved:
/// no --no-sandbox, --disable-web-security or remote-port flags are ever added.
/// </summary>
public static class ChromiumArguments
{
    public const string LoopbackAddress = "127.0.0.1";
    private const string RemoteDebuggingPort = "0";
    internal const int InitialWidth = 1280;
    internal const int InitialHeight = 800;

    /// <summary>Keep the engine's actual user agent and automation disclosures.
    /// Never change identity to circumvent an identity provider's sign-in policy.</summary>
    public static IReadOnlyList<string> Build(string profileDirectory, string? binaryPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        if (!Path.IsPathFullyQualified(profileDirectory)) throw new ArgumentException("The profile directory must be absolute.", nameof(profileDirectory));
        var arguments = new List<string>
        {
            // Headless stays: Haven composites the renderer into its own surface instead of letting
            // Chromium own a top-level window. Removing it would replace the embedded tab with a
            // separate browser window and break the shared Browse surface.
            "--headless=new",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-component-update",
            "--remote-debugging-address=" + LoopbackAddress,
            "--remote-debugging-port=" + RemoteDebuggingPort,
            // Give the engine the same starting geometry the app already treats as its logical default
            // (ChromiumEngineSurface.RenderWidth/RenderHeight, ChromiumViewport.Default). Without it
            // headless starts at Chromium's own default window, so the frames that arrive before the
            // real viewport override lands are a different shape from the tab and get letterboxed -
            // the black bars the owner saw around the page on 29 October. The override still decides
            // every real frame; this only removes the wrong-shaped first frames.
            "--window-size=" + InitialWidth + "," + InitialHeight,
            "--user-data-dir=" + profileDirectory,
        };
        arguments.Add("about:blank");
        return arguments;
    }

    // Retain source compatibility with existing launch diagnostics.
    public static string? UserAgentFor(string? binaryPath) => null;
}
