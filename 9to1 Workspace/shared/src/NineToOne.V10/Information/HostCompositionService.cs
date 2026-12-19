using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Hosted and standalone application composition over one shared resource and service
/// state. Hosted views omit duplicate browser tabs, address bar, profile controls and model
/// selector; standalone views provide them. Detaching, reattaching or opening another view
/// reconnects the same document/run instead of copying the document or resubmitting the run.</summary>
public sealed class HostCompositionService : IHostCompositionService
{
    private const string ModeHosted = "hosted";
    private const string ModeStandalone = "standalone";
    private static readonly string[] Modes = [ModeHosted, ModeStandalone];
    private static readonly string[] HavenChrome =
        ["browser-tabs", "address-bar", "profile-controls", "model-selector"];
    private static readonly string[] StandaloneControls =
        ["browser-tabs", "address-bar", "profile-controls", "model-selector", "window-controls"];

    private readonly JsonState<HostCompositionStore> _state;
    private readonly IPlatformHost _platformHost;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HostCompositionService(string rootDirectory, IPlatformHost platformHost, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<HostCompositionStore>(rootDirectory, "info.host-composition");
        _platformHost = platformHost;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<HostComposition> ResolveCompositionAsync(string appId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(appId, nameof(appId));
        ValidateMode(mode);
        var app = await _platformHost.FindApplicationAsync(appId, ctx, ct).ConfigureAwait(false);
        if (app is null)
        {
            throw V10Guard.NotFound("host.app_not_registered", "F-INFO", "The owning application is not registered.");
        }

        var hosted = mode == ModeHosted;
        return new HostComposition(
            $"composition:{app.AppId}:{mode}",
            app.AppId,
            mode,
            BrowserTabs: !hosted,
            AddressBar: !hosted,
            ProfileControls: !hosted,
            ModelSelector: !hosted,
            ProvidedControls: hosted ? [] : StandaloneControls,
            OmittedHavenChrome: hosted ? HavenChrome : []);
    }

    public async Task<HostView> OpenViewAsync(OpenHostViewRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        if (request.Resource is null && string.IsNullOrWhiteSpace(request.RunId))
        {
            throw V10Guard.Validation("host.view_target_required", "F-INFO", "Opening a host view requires a resource or an existing run.");
        }

        var composition = await ResolveCompositionAsync(request.AppId, request.Mode, ctx, ct).ConfigureAwait(false);
        if (request.Resource is not null)
        {
            var allowed = await IsAllowedAsync(request.Resource.WithoutRevision(), "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to open this resource in the host view.", ctx.TraceId);
            }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var view = await _state.MutateAsync(state =>
            {
                var resource = request.Resource?.WithoutRevision();
                HostDocument? document = null;
                if (resource is not null)
                {
                    document = state.Documents.Values.FirstOrDefault(item =>
                        string.Equals(item.Resource?.IdentityKey, resource.IdentityKey, StringComparison.Ordinal));
                    if (document is not null && !string.IsNullOrWhiteSpace(request.RunId) &&
                        !string.Equals(document.RunId, request.RunId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Conflict("host.run_mismatch", "F-INFO",
                            "The resource is already open with a different run; reconnect to the existing run instead of resubmitting it.", ctx.TraceId);
                    }
                }
                else
                {
                    document = state.Documents.Values.FirstOrDefault(item =>
                        string.Equals(item.RunId, request.RunId, StringComparison.Ordinal));
                }

                if (document is null)
                {
                    document = new HostDocument
                    {
                        DocumentId = $"document-{Guid.NewGuid():N}",
                        Resource = resource,
                        RunId = string.IsNullOrWhiteSpace(request.RunId) ? $"run-{Guid.NewGuid():N}" : request.RunId.Trim(),
                        ServiceStateId = $"service-{Guid.NewGuid():N}",
                        CreatedAt = DateTimeOffset.UtcNow
                    };
                    state.Documents[document.DocumentId] = document;
                }

                var opened = DateTimeOffset.UtcNow;
                var created = new HostView(
                    $"view-{Guid.NewGuid():N}",
                    composition.CompositionId,
                    composition.AppId,
                    composition.Mode,
                    document.DocumentId,
                    document.Resource,
                    document.RunId,
                    document.ServiceStateId,
                    "attached",
                    CopiedDocument: false,
                    ResubmittedRun: false,
                    opened,
                    opened);
                state.Views[created.ViewId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("host.view_opened", ctx, new ResourceRef(view.ViewId, "info", "host_view"), view.Mode, ct).ConfigureAwait(false);
            return view;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<HostView> DetachAsync(string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(viewId, nameof(viewId));
        return await UpdateViewAsync(viewId, view => view with
        {
            State = "detached",
            UpdatedAt = DateTimeOffset.UtcNow
        }, "host.view_detached", ctx, ct).ConfigureAwait(false);
    }

    public async Task<HostView> ReattachAsync(string viewId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(viewId, nameof(viewId));
        ValidateMode(mode);
        var existing = await InspectViewAsync(viewId, ctx, ct).ConfigureAwait(false);
        var composition = await ResolveCompositionAsync(existing.AppId, mode, ctx, ct).ConfigureAwait(false);
        var attached = await UpdateViewAsync(viewId, view =>
        {
            if (view.State == "attached" && string.Equals(view.CompositionId, composition.CompositionId, StringComparison.Ordinal))
            {
                return view;
            }

            return view with
            {
                CompositionId = composition.CompositionId,
                Mode = composition.Mode,
                State = "attached",
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }, "host.view_reattached", ctx, ct).ConfigureAwait(false);
        return attached;
    }

    public async Task<HostView> InspectViewAsync(string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(viewId, nameof(viewId));
        return await _state.ReadAsync(state => state.Views.TryGetValue(viewId, out var view)
            ? view
            : throw V10Guard.NotFound("host.view_not_found", "F-INFO", "The host view does not exist."), ct).ConfigureAwait(false);
    }

    private async Task<HostView> UpdateViewAsync(string viewId, Func<HostView, HostView> update, string action,
        RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (!state.Views.TryGetValue(viewId, out var found))
                {
                    throw V10Guard.NotFound("host.view_not_found", "F-INFO", "The host view does not exist.");
                }

                if (!state.Documents.ContainsKey(found.DocumentId))
                {
                    throw V10Guard.Conflict("host.document_missing", "F-INFO", "The shared document state is unavailable.", ctx.TraceId);
                }

                var next = update(found);
                if (next.DocumentId != found.DocumentId || next.RunId != found.RunId || next.ServiceStateId != found.ServiceStateId)
                {
                    throw V10Guard.Conflict("host.view_identity_changed", "F-INFO", "Reattaching must reconnect the same document and run.", ctx.TraceId);
                }

                state.Views[viewId] = next;
                return next;
            }, ct).ConfigureAwait(false);
            await AuditAsync(action, ctx, new ResourceRef(viewId, "info", "host_view"), updated.State, ct).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ValidateMode(string mode)
    {
        if (!Modes.Contains(mode, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("host.mode_invalid", "F-INFO", "The host composition mode must be hosted or standalone.");
        }
    }

    private async Task<bool> IsAllowedAsync(ResourceRef target, string capability, string scope, EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, [scope], effect),
            ctx,
            ct).ConfigureAwait(false);
        return decision.Kind == PolicyDecisionKind.Allow;
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class HostCompositionStore
    {
        public Dictionary<string, HostDocument> Documents { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, HostView> Views { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class HostDocument
    {
        public string DocumentId { get; set; } = string.Empty;
        public ResourceRef? Resource { get; set; }
        public string RunId { get; set; } = string.Empty;
        public string ServiceStateId { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
    }
}
