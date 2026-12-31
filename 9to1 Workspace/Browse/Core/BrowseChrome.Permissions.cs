using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

internal interface IBrowsePermissionEndpoint
{
    bool Retiring { get; }
    BrowseEngineKind Engine { get; }
    Task SetOriginPermissionAsync(string origin, string descriptor, BrowserSitePermissionDecision decision,
        CancellationToken token);
}

public sealed partial record BrowseEngineTabRequest
{
    internal Func<IBrowsePermissionEndpoint, CancellationToken, Task>? BindPermissions { get; init; }
}

public sealed partial class BrowseChrome
{
    // One native endpoint per engine/profile. A private process has one tab
    // identity and never receives any persisted permission from another tab.
    private sealed record PermissionEndpoint(string Profile, Guid? PrivateTab,
        WeakReference<IBrowsePermissionEndpoint> Owner);

    private readonly List<PermissionEndpoint> _permissionEndpoints = [];
    private readonly SemaphoreSlim _permissionChanges = new(1, 1);

    private static string? Descriptor(BrowserSitePermissionKind kind, BrowseEngineKind engine) => kind switch
    {
        BrowserSitePermissionKind.Camera => "camera",
        BrowserSitePermissionKind.Microphone => "microphone",
        BrowserSitePermissionKind.Geolocation => "geolocation",
        BrowserSitePermissionKind.Notifications when engine == BrowseEngineKind.Chromium => "notifications",
        _ => null
    };

    public bool CanSetSitePermission(BrowserSitePermissionKind kind, BrowseEngineKind? engine = null)
    {
        if (!Enum.IsDefined(kind)) return false;
        if (kind == BrowserSitePermissionKind.WindowManagement || OperatingSystem.IsWindows()) return true;
        if (!OperatingSystem.IsLinux()) return false;
        return engine is { } current ? Descriptor(kind, current) != null :
            Enum.GetValues<BrowseEngineKind>().Any(candidate => Descriptor(kind, candidate) != null &&
                QueryEngineCapability(candidate));
    }

    private async Task BindPermissionsAsync(string profile, Guid? privateTab, IBrowsePermissionEndpoint owner,
        CancellationToken token)
    {
        await _permissionChanges.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _permissionEndpoints.RemoveAll(item => !item.Owner.TryGetTarget(out var endpoint) || endpoint.Retiring);
            foreach (var existing in _permissionEndpoints)
            {
                if (!existing.Owner.TryGetTarget(out var endpoint) || !ReferenceEquals(endpoint, owner)) continue;
                if (existing.Profile != profile || existing.PrivateTab != privateTab)
                    throw new InvalidOperationException("This browser session belongs to a different profile.");
                return;
            }
            if (privateTab == null)
            {
                foreach (var rule in PermissionStoreFor(profile).Permissions)
                {
                    if (Descriptor(rule.Kind, owner.Engine) is not { } name) continue;
                    if (!Uri.TryCreate(rule.Origin, UriKind.Absolute, out var uri) ||
                        uri.Scheme != "https" && rule.Decision == BrowserSitePermissionDecision.Allow ||
                        !BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed) continue;
                    var origin = BrowserSitePermissionStore.CanonicalOrigin(uri);
                    await owner.SetOriginPermissionAsync(origin, name, rule.Decision, token).ConfigureAwait(false);
                }
            }
            _permissionEndpoints.Add(new(profile, privateTab, new(owner)));
        }
        finally { _permissionChanges.Release(); }
    }

    private Task<BrowseChromeSnapshot> SetCurrentOriginPermissionAsync(BrowserSitePermissionKind kind,
        BrowserSitePermissionDecision decision, CancellationToken token)
    {
        ThrowIfCannotAccept();
        token.ThrowIfCancellationRequested();
        var tab = SelectedRuntime();
        EnsureWebAddress(tab.Address);
        var address = tab.Address.WebUri!;
        return RetainContentTransition(async () =>
        {
            await CommitPermissionAsync(tab.ProfileId, tab, address, kind, decision, token).ConfigureAwait(false);
            _status = tab.Privacy == BrowserTabPrivacy.Private ? "Permission updated for this private tab only." :
                "Site permission updated.";
            return Publish();
        }, token);
    }

    private async Task CommitPermissionAsync(string profile, TabRuntime? tab, Uri address,
        BrowserSitePermissionKind kind, BrowserSitePermissionDecision decision, CancellationToken token)
    {
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(decision)) throw new ArgumentException("Choose a site permission.");
        if (decision != BrowserSitePermissionDecision.Ask && !CanSetSitePermission(kind, tab?.Engine))
            throw new InvalidOperationException("This permission is not supported by the current browser.");
        var origin = BrowserSitePermissionStore.CanonicalOrigin(address);
        if (address.Scheme != "https" && kind != BrowserSitePermissionKind.WindowManagement &&
            decision == BrowserSitePermissionDecision.Allow)
            throw new InvalidOperationException("Open the site over HTTPS to grant this permission.");

        await _permissionChanges.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfCannotAccept();
            if (tab == null) DemandBrowserSettings();
            if (tab != null && (!ReferenceEquals(SelectedRuntime(), tab) ||
                tab.Address.WebUri?.AbsoluteUri != address.AbsoluteUri))
                throw new InvalidOperationException("The selected page changed. Open site settings again.");
            if (tab != null && decision == BrowserSitePermissionDecision.Allow &&
                (tab.IsLoading || tab.EngineState != BrowseEngineState.Ready ||
                 tab.Host is IBrowseOriginalPageCommitSource committed && committed.CompletedMainFrame?.GetLeftPart(UriPartial.Authority) != origin))
                throw new InvalidOperationException("Wait for this site to finish loading before granting access.");
            var privateTab = tab?.Privacy == BrowserTabPrivacy.Private ? tab : null;
            var store = privateTab == null ? PermissionStoreFor(profile) : null;
            var prior = store?.GetDecision(address, kind) ?? ReadPrivatePermission(privateTab!, address, kind);
            if (store != null && prior == BrowserSitePermissionDecision.Ask &&
                decision != BrowserSitePermissionDecision.Ask && store.Permissions.Count >= BrowserSitePermissionStore.MaximumPermissions)
                throw new InvalidOperationException("Remove an existing site permission before adding another.");
            async Task StoreAsync(BrowserSitePermissionDecision value)
            {
                if (store != null)
                {
                    await store.SetDecisionAsync(address, kind, value, CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                var permissions = privateTab?.PrivatePermissions ??
                    throw new InvalidOperationException("The private tab is no longer available.");
                var key = PrivatePermissionKey(address, kind);
                lock (permissions)
                {
                    if (value == BrowserSitePermissionDecision.Ask) permissions.Remove(key);
                    else permissions[key] = value;
                }
            }
            token.ThrowIfCancellationRequested();
            await StoreAsync(decision).ConfigureAwait(false);
            var failed = false;
            var changed = new List<(IBrowsePermissionEndpoint Endpoint, string Descriptor)>();
            foreach (var item in _permissionEndpoints)
            {
                if (item.Profile != profile || item.PrivateTab != privateTab?.Id ||
                    !item.Owner.TryGetTarget(out var endpoint) || endpoint.Retiring ||
                    Descriptor(kind, endpoint.Engine) is not { } name) continue;
                changed.Add((endpoint, name));
                try { await endpoint.SetOriginPermissionAsync(origin, name, decision, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception error) when (error is not OutOfMemoryException) { failed = true; }
            }
            if (!failed) return;
            // Never undo a revocation to hide a native failure. If an explicit
            // grant failed, withdraw that grant from any successful sibling too.
            if (decision == BrowserSitePermissionDecision.Allow)
            {
                var restore = prior == BrowserSitePermissionDecision.Allow ? BrowserSitePermissionDecision.Ask : prior;
                foreach (var (endpoint, name) in changed)
                {
                    if (endpoint.Retiring) continue;
                    try { await endpoint.SetOriginPermissionAsync(origin, name, restore, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception error) when (error is not OutOfMemoryException) { failed = true; }
                }
                await StoreAsync(restore).ConfigureAwait(false);
            }
            throw new InvalidOperationException("A running browser could not apply this permission. Close its tabs and check site settings.");
        }
        finally { _permissionChanges.Release(); }
    }
}
