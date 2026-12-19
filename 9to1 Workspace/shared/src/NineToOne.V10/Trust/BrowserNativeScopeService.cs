using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Site permission grants are keyed to the actual browser origin and profile.
/// Native app capabilities are keyed to the authenticated caller and resource scope
/// through Guardian. Page titles, imitated chrome, inspector views and internal-looking
/// address displays never turn a site grant into device or account authority.</summary>
public sealed class BrowserNativeScopeService : IBrowserNativeScopeService
{
    private readonly JsonState<BrowserNativeStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BrowserNativeScopeService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<BrowserNativeStore>(rootDirectory, "trust.browser-native-scope");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<BrowserSiteGrant> GrantAsync(BrowserPermissionGrantRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ProfileId, nameof(request.ProfileId));
        V10Guard.Required(request.Capability, nameof(request.Capability));
        var principal = request.PrincipalId ?? ctx.Principal.PrincipalId;
        if (!string.Equals(principal, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("browser.permission_denied", "F-TRUST", "A browser site grant belongs to the authenticated principal.", ctx.TraceId);
        }

        var origin = OriginOf(request.DocumentUrl);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var grant = await _state.MutateAsync(persisted =>
            {
                var key = Key(principal, origin, request.ProfileId, request.Capability);
                if (persisted.Grants.TryGetValue(key, out var existing) && existing.State == "active")
                {
                    return existing;
                }

                var created = new BrowserSiteGrant($"browser-grant-{Guid.NewGuid():N}", principal, origin,
                    request.ProfileId, request.Capability, "active", DateTimeOffset.UtcNow);
                persisted.Grants[key] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("browser.site_granted", ctx, new ResourceRef(request.Capability, origin, "browser.site"), "active", ct).ConfigureAwait(false);
            return grant;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BrowserPermissionDecision> EvaluateAsync(BrowserPermissionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ProfileId, nameof(request.ProfileId));
        V10Guard.Required(request.Capability, nameof(request.Capability));
        var origin = OriginOf(request.DocumentUrl);
        var grant = await _state.ReadAsync(persisted =>
        {
            var key = Key(ctx.Principal.PrincipalId, origin, request.ProfileId, request.Capability);
            return persisted.Grants.TryGetValue(key, out var found) && found.State == "active" ? found : null;
        }, ct).ConfigureAwait(false);
        if (grant is null)
        {
            await AuditAsync("browser.site_permission_denied", ctx, new ResourceRef(request.Capability, origin, "browser.site"), "denied", ct).ConfigureAwait(false);
            return new BrowserPermissionDecision(false, "no_site_grant", origin, request.ProfileId, request.Capability,
                "browser-site", ConvertedToDeviceOrAccountAuthority: false,
                Message: "The site permission does not apply to this origin and profile.");
        }

        return new BrowserPermissionDecision(true, "site_grant", origin, request.ProfileId, request.Capability,
            "browser-site", ConvertedToDeviceOrAccountAuthority: false, grant.GrantId);
    }

    public async Task<NativeCapabilityDecision> EvaluateNativeAsync(NativeCapabilityDecisionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.CallerPrincipalId, nameof(request.CallerPrincipalId));
        V10Guard.Required(request.Capability, nameof(request.Capability));
        var resource = request.Resource.WithoutRevision();
        if (!string.Equals(request.CallerPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) ||
            request.CallerKind != ctx.Principal.Kind)
        {
            await AuditAsync("native.capability_caller_mismatch", ctx, resource, "caller_mismatch", ct).ConfigureAwait(false);
            return new NativeCapabilityDecision(false, "caller_mismatch", request.CallerPrincipalId, resource,
                request.Capability, "native-app-capability", ConvertedFromBrowserSiteGrant: false,
                Message: "The native capability caller is not the authenticated principal.");
        }

        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, request.Capability, V10Contract.Version,
                resource, ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        var allowed = decision.Kind == PolicyDecisionKind.Allow;
        if (!allowed)
        {
            await AuditAsync("native.capability_denied", ctx, resource, decision.ReasonCode, ct).ConfigureAwait(false);
        }

        return new NativeCapabilityDecision(allowed, decision.ReasonCode, request.CallerPrincipalId, resource,
            request.Capability, "native-app-capability", ConvertedFromBrowserSiteGrant: false,
            allowed ? null : "The native capability is not available to this caller and resource scope.");
    }

    private static string OriginOf(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw V10Guard.Validation("browser.origin_invalid", "F-TRUST", "A browser site permission requires an absolute http or https origin without embedded credentials.");
        }

        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return uri.Scheme + "://" + uri.Host.ToLowerInvariant() + port;
    }

    private static string Key(string principalId, string origin, string profileId, string capability) =>
        string.Join("|", principalId, origin, profileId, capability);

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class BrowserNativeStore
    {
        public Dictionary<string, BrowserSiteGrant> Grants { get; set; } = new(StringComparer.Ordinal);
    }
}
