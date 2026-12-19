using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Live links and snapshots over canonical resources. Follow-latest links show
/// target changes under their declared rule; snapshots remain bound to the captured revision.
/// Copying embedded content either keeps a source link or creates an independent object;
/// missing target access never reveals a cached preview.</summary>
public sealed class LiveReferenceService : ILiveReferenceService
{
    private const string FollowLatest = "follow-latest";
    private const string Snapshot = "snapshot";
    private static readonly string[] UpdateRules = [FollowLatest, Snapshot];

    private readonly JsonState<LiveReferenceStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LiveReferenceService(string rootDirectory, IResourceRegistry resources, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<LiveReferenceStore>(rootDirectory, "info.live-references");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<LiveReference> CreateAsync(LiveReferenceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var source = request.Source.WithoutRevision();
        var target = request.Target.WithoutRevision();
        if (source.IdentityKey == target.IdentityKey)
        {
            throw V10Guard.Validation("live-link.self_invalid", "F-INFO", "An embedded link cannot reference itself as its own source.");
        }

        if (!UpdateRules.Contains(request.UpdateRule, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("live-link.update_rule_invalid", "F-INFO", "A live link update rule must be follow-latest or snapshot.");
        }

        if (request.Relation != "embed")
        {
            throw V10Guard.Validation("live-link.relation_invalid", "F-INFO", "An embedded live link must use the embed relation.");
        }

        if (request.UpdateRule == Snapshot && string.IsNullOrWhiteSpace(request.CapturedRevision))
        {
            throw V10Guard.Validation("live-link.captured_revision_required", "F-INFO", "A snapshot link requires its captured revision.");
        }

        var sourceWrite = await IsAllowedAsync(source, "resource.write", ["write"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (!sourceWrite)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to add the embedded link to the source.", ctx.TraceId);
        }

        var resolved = await _resources.ResolveAsync(target, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("live-link.target_unavailable", "F-INFO", "The embedded target is not available.");
        }

        var current = resolved.Resource;
        var captured = request.UpdateRule == Snapshot ? request.CapturedRevision!.Trim() : null;
        if (captured is not null && !string.Equals(captured, current.Ref.Revision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("live-link.captured_revision_stale", "F-INFO",
                $"The snapshot captured revision '{captured}' is not current (current '{current.Ref.Revision}').", ctx.TraceId);
        }

        var link = new LiveReference(
            $"live-link-{Guid.NewGuid():N}",
            source,
            target,
            request.Relation,
            string.IsNullOrWhiteSpace(request.Anchor) ? null : request.Anchor.Trim(),
            request.UpdateRule,
            request.UpdateRule == Snapshot ? Snapshot : "live",
            captured,
            "active",
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Links[link.LinkId] = link;
                state.Cache[link.LinkId] = new PreviewCache
                {
                    Title = current.Title,
                    Content = current.Content ?? string.Empty,
                    Revision = current.Ref.Revision ?? string.Empty
                };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("live_link.created", ctx, target, link.UpdateRule, ct).ConfigureAwait(false);
        return link;
    }

    public async Task<LiveReferenceResolution> ResolveAsync(string linkId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(linkId, nameof(linkId));
        var record = await ReadLinkAsync(linkId, ct).ConfigureAwait(false);
        var snapshotBound = record.UpdateRule == Snapshot;
        var followsLatest = record.UpdateRule == FollowLatest;
        var resolved = await _resources.ResolveAsync(record.Target, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            var state = resolved.Availability == ResourceAvailability.Denied ? "denied"
                : resolved.Availability == ResourceAvailability.Stale ? "stale" : "target_missing";
            return new LiveReferenceResolution(false, state, record.UpdateRule, null, null, null,
                snapshotBound, followsLatest, "The embedded object is not available to this principal.");
        }

        if (snapshotBound)
        {
            var cache = await _state.ReadAsync(state => state.Cache.TryGetValue(linkId, out var found) ? found : null, ct).ConfigureAwait(false);
            if (cache is null)
            {
                return new LiveReferenceResolution(false, "target_missing", record.UpdateRule, null, null, null,
                    true, false, "The captured snapshot preview is unavailable.");
            }

            return new LiveReferenceResolution(true, "snapshot", record.UpdateRule, cache.Revision, cache.Title,
                cache.Content, SnapshotBound: true, FollowsLatest: false);
        }

        var current = resolved.Resource;
        return new LiveReferenceResolution(true, "active", record.UpdateRule, current.Ref.Revision, current.Title,
            current.Content, SnapshotBound: false, FollowsLatest: true);
    }

    public async Task<LiveReferenceCopyResult> CopyAsync(string linkId, bool keepSourceLink,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(linkId, nameof(linkId));
        var record = await ReadLinkAsync(linkId, ct).ConfigureAwait(false);
        var resolution = await ResolveAsync(linkId, ctx, ct).ConfigureAwait(false);
        if (!resolution.Available)
        {
            return new LiveReferenceCopyResult("unavailable", keepSourceLink, null, null, resolution,
                "The embedded object is not available to this principal.");
        }

        if (keepSourceLink)
        {
            var copy = record with
            {
                LinkId = $"live-link-{Guid.NewGuid():N}",
                At = DateTimeOffset.UtcNow
            };
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _state.MutateAsync(state =>
                {
                    state.Links[copy.LinkId] = copy;
                    state.Cache[copy.LinkId] = new PreviewCache
                    {
                        Title = resolution.Title ?? string.Empty,
                        Content = resolution.Content ?? string.Empty,
                        Revision = resolution.Revision ?? string.Empty
                    };
                    return true;
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            await AuditAsync("live_link.copied_with_link", ctx, copy.Target, "linked", ct).ConfigureAwait(false);
            return new LiveReferenceCopyResult("linked", true, copy.LinkId, null, resolution,
                "The copied embedded content keeps a source link to the same canonical target.");
        }

        var newRef = new ResourceRef($"embedded-copy-{Guid.NewGuid():N}", record.Target.Owner, record.Target.Type);
        var copied = await _resources.RegisterAsync(
            new RegisterResourceRequest(
                newRef,
                resolution.Title ?? "Embedded copy",
                record.Target.Type,
                "1.0.0",
                record.Target.Type,
                Classification.Private,
                resolution.Content,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["copiedFrom"] = record.Target.IdentityKey,
                    ["fromLinkId"] = record.LinkId,
                    ["sourceRevision"] = resolution.Revision ?? string.Empty
                }),
            ctx,
            ct).ConfigureAwait(false);
        await AuditAsync("live_link.copied_independent", ctx, copied.Ref, "independent", ct).ConfigureAwait(false);
        return new LiveReferenceCopyResult("independent", false, null, copied.Ref, resolution,
            "The copied embedded content is an independent object and does not keep a source link.");
    }

    private async Task<LiveReference> ReadLinkAsync(string linkId, CancellationToken ct) =>
        await _state.ReadAsync(state => state.Links.TryGetValue(linkId, out var link)
            ? link
            : throw V10Guard.NotFound("live-link.not_found", "F-INFO", "The embedded link does not exist."), ct).ConfigureAwait(false);

    private async Task<bool> IsAllowedAsync(ResourceRef resource, string capability, IReadOnlyList<string> scopes,
        EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, scopes, effect),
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

    private sealed class LiveReferenceStore
    {
        public Dictionary<string, LiveReference> Links { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, PreviewCache> Cache { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PreviewCache
    {
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
    }
}
