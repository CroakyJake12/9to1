using Haven.Browser;

namespace HavenOS.Apps.Browse;

internal static class BrowserOriginPermissions
{
    internal static string State(BrowserSitePermissionDecision decision) => decision switch
    {
        BrowserSitePermissionDecision.Allow => "granted",
        BrowserSitePermissionDecision.Deny => "denied",
        BrowserSitePermissionDecision.Ask => "prompt",
        _ => throw new ArgumentOutOfRangeException(nameof(decision))
    };

    internal static void Validate(string origin, string name, BrowserSitePermissionDecision decision)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var address) ||
            !BrowserNativeRequestPolicy.AssessTopLevel(address).IsAllowed ||
            address.Scheme != "https" && decision == BrowserSitePermissionDecision.Allow ||
            BrowserSitePermissionStore.CanonicalOrigin(address) != origin ||
            name is not ("camera" or "microphone" or "geolocation" or "notifications"))
            throw new InvalidOperationException("Select an exact, secure site origin and a supported permission.");
    }
}

internal sealed partial class ChromiumConnection : IBrowsePermissionEndpoint
{
    bool IBrowsePermissionEndpoint.Retiring { get { lock (_gate) return _closeTask != null; } }
    BrowseEngineKind IBrowsePermissionEndpoint.Engine => BrowseEngineKind.Chromium;

    async Task IBrowsePermissionEndpoint.SetOriginPermissionAsync(string origin, string descriptor,
        BrowserSitePermissionDecision decision, CancellationToken token)
    {
        BrowserOriginPermissions.Validate(origin, descriptor, decision);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await _client.SendAsync(null, "Browser.setPermission", new
        {
            permission = new { name = descriptor }, origin, embeddedOrigin = origin,
            setting = BrowserOriginPermissions.State(decision)
        }, timeout.Token).ConfigureAwait(false);
    }
}

internal sealed partial class GeckoConnection : IBrowsePermissionEndpoint
{
    bool IBrowsePermissionEndpoint.Retiring { get { lock (_gate) return _closeTask != null; } }
    BrowseEngineKind IBrowsePermissionEndpoint.Engine => BrowseEngineKind.Gecko;

    async Task IBrowsePermissionEndpoint.SetOriginPermissionAsync(string origin, string descriptor,
        BrowserSitePermissionDecision decision, CancellationToken token)
    {
        BrowserOriginPermissions.Validate(origin, descriptor, decision);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await _client.SendAsync("permissions.setPermission", new
        {
            descriptor = new { name = descriptor }, origin, state = BrowserOriginPermissions.State(decision)
        }, timeout.Token).ConfigureAwait(false);
    }
}
