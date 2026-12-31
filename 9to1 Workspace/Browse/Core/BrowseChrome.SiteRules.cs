using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

public sealed partial class BrowseChrome
{
    public IReadOnlyDictionary<string, BrowseEngineKind> SiteEngineRules => _enginePolicy.SiteOverrides;

    public IReadOnlyList<BrowserSitePermission> SitePermissions =>
        PermissionStoreFor(_homeProfileId).Permissions;

    private void DemandBrowserSettings()
    {
        ThrowIfCannotAccept();
        var selected = SelectedRuntime();
        if (selected.Privacy != BrowserTabPrivacy.Standard || selected.ProfileId != _homeProfileId)
            throw new InvalidOperationException("Open browser settings in your standard profile.");
    }

    private static Uri SiteOrigin(string input, bool domainOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var text = input.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (text.Any(char.IsControl) || text.Contains('\\') || text.Contains('@') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            uri.Scheme is not ("http" or "https") || uri.AbsolutePath != "/" ||
            uri.Query.Length > 0 || uri.Fragment.Length > 0 || domainOnly && !uri.IsDefaultPort ||
            !BrowserNativeRequestPolicy.AssessTopLevel(uri).IsAllowed)
            throw new ArgumentException(domainOnly ? "Enter a domain without a path or port." : "Enter an HTTP or HTTPS site without a path.");
        return uri;
    }

    public Task<BrowseChromeSnapshot> SaveSiteEngineRuleAsync(string domain, BrowseEngineKind? engine,
        CancellationToken token = default) => RetainContentTransition(async () =>
    {
        DemandBrowserSettings();
        token.ThrowIfCancellationRequested();
        if (engine is { } value && (!Enum.IsDefined(value) || !QueryEngineCapability(value)))
            throw new InvalidOperationException("This engine is unavailable.");
        var uri = SiteOrigin(domain, true);
        var previous = _enginePolicy.ExplicitSiteEngine(uri);
        _enginePolicy.SetSiteOverride(uri, engine);
        try { await SaveEnginePreferencesAsync(token).ConfigureAwait(false); }
        catch
        {
            if (_enginePolicy.ExplicitSiteEngine(uri) == engine) _enginePolicy.SetSiteOverride(uri, previous);
            throw;
        }
        _status = "Site engine preference updated for future navigation.";
        return Publish();
    }, token);

    public Task<BrowseChromeSnapshot> SaveSitePermissionAsync(string origin, BrowserSitePermissionKind kind,
        BrowserSitePermissionDecision decision, CancellationToken token = default) => RetainContentTransition(async () =>
    {
        DemandBrowserSettings();
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(decision))
            throw new ArgumentException("Select a supported site permission and decision.");
        var uri = SiteOrigin(origin, false);
        await PermissionStoreFor(_homeProfileId).SetDecisionAsync(uri, kind, decision, token).ConfigureAwait(false);
        _status = "Site permission updated.";
        return Publish();
    }, token);
}
