using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Reference placements distinct from the original resource. Failures
/// (missing source, deleted section, denied access, offline cached content and
/// failed refresh) stay separately labelled; cached content requires retention
/// and current access; revocation removes content from search, agent context
/// and rendered references while permitted metadata remains on the placement.</summary>
public sealed class ReferencePlacementService : IReferencePlacementService
{
    private static readonly string[] Policies = ["live", "pinned"];

    private readonly JsonState<ReferencePlacementStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReferencePlacementService(string rootDirectory, IResourceRegistry resources,
        IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<ReferencePlacementStore>(rootDirectory, "info.reference-placements");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ReferencePlacement> CreateAsync(ReferencePlacementRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.PlacementId, nameof(request.PlacementId));
        V10Guard.Required(request.HostObject, nameof(request.HostObject));
        V10Guard.Required(request.Section, nameof(request.Section));
        V10Guard.Required(request.UpdatePolicy, nameof(request.UpdatePolicy));
        if (!Policies.Contains(request.UpdatePolicy, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("placement.policy_invalid", "F-INFO", "A placement update policy must be live or pinned.");
        }

        if (request.Host.WithoutRevision().IdentityKey == request.Source.WithoutRevision().IdentityKey)
        {
            throw V10Guard.Validation("placement.self_invalid", "F-INFO", "A reference placement cannot reference its own host as its source.");
        }

        var hostWrite = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version,
                request.Host.WithoutRevision(), ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (hostWrite.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO",
                "The principal is not authorised to edit the host placement.", ctx.TraceId);
        }

        var source = request.Source.WithoutRevision();
        var resolvedSource = await _resources.ResolveAsync(source, ctx, ct).ConfigureAwait(false);
        if (resolvedSource.Availability != ResourceAvailability.Available || resolvedSource.Resource is null)
        {
            throw V10Guard.NotFound("placement.source_unavailable", "F-INFO", "The referenced source is not available.");
        }

        var sourceRef = resolvedSource.Resource.Ref.WithoutRevision();
        var pinned = request.UpdatePolicy == "pinned" ? (request.PinnedRevision ?? resolvedSource.Resource.Ref.Revision) : null;
        var placement = new ReferencePlacement(
            request.PlacementId,
            ctx.Principal.PrincipalId,
            request.Host.WithoutRevision(),
            request.HostObject,
            sourceRef,
            request.Section,
            request.UpdatePolicy,
            pinned,
            request.Width,
            request.Margin,
            "active",
            request.RetainCache ? request.CachedContent : null,
            request.RetainCache ? request.CachedRevision : null,
            request.RetainCache ? request.LastSuccessfulUpdate : null,
            request.RetainCache,
            Offline: false,
            RefreshFailed: false,
            null,
            SectionDeleted: false,
            DateTimeOffset.UtcNow);
        if (request.UpdatePolicy == "pinned" && !string.IsNullOrWhiteSpace(request.PinnedRevision) &&
            !string.Equals(request.PinnedRevision, resolvedSource.Resource.Ref.Revision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("placement.pinned_revision_stale", "F-INFO",
                "The pinned revision is not the current source revision and cannot be silently substituted.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Placements.ContainsKey(placement.PlacementId))
                {
                    throw V10Guard.Conflict("placement.exists", "F-INFO",
                        "A reference placement with this identity already exists.", ctx.TraceId);
                }

                state.Placements[placement.PlacementId] = placement;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("placement.created", ctx, placement, "active", ct).ConfigureAwait(false);
        return placement;
    }

    public async Task<ReferencePlacement> InspectAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        return await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ReferencePlacementResolution> ResolveAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        var at = DateTimeOffset.UtcNow;
        var metadata = PermittedMetadata(placement, "active");

        if (placement.State == "removed")
        {
            return Unavailable(placement, "missing-source", metadata, "The placement appearance was removed; the original source is unchanged.", at);
        }

        var access = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                placement.Source, ctx.Scope, ["read"], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        if (access.Kind != PolicyDecisionKind.Allow)
        {
            return Unavailable(placement, "denied-access",
                PermittedMetadata(placement, "denied-access"),
                "Current access to the referenced source is denied; the placement remains with permitted metadata only.", at);
        }

        if (placement.SectionDeleted)
        {
            return Unavailable(placement, "deleted-section",
                PermittedMetadata(placement, "deleted-section"),
                "The referenced section was deleted from the source; the remaining placement explains the unavailable region.", at);
        }

        if (placement.Offline)
        {
            if (placement.RetainCache && !string.IsNullOrWhiteSpace(placement.CachedContent) &&
                !string.IsNullOrWhiteSpace(placement.CachedRevision) && placement.LastSuccessfulUpdate is not null)
            {
                return new ReferencePlacementResolution(
                    placement.PlacementId,
                    "offline-cached",
                    Available: true,
                    ContentVisible: true,
                    placement.CachedRevision,
                    placement.CachedContent,
                    placement.LastSuccessfulUpdate,
                    PermittedMetadata(placement, "offline-cached"),
                    "Offline cached content is shown with its revision and last successful update under retention and current access.",
                    SearchVisible: true,
                    AgentContextVisible: true,
                    at);
            }

            return Unavailable(placement, "offline-unavailable",
                PermittedMetadata(placement, "offline-unavailable"),
                "The original is offline and cached content is not retained or not permitted.", at);
        }

        if (placement.RefreshFailed)
        {
            return Unavailable(placement, "failed-refresh",
                PermittedMetadata(placement, "failed-refresh"),
                "The last refresh failed; retry re-resolves the same target.", at);
        }

        var resolved = await _resources.ResolveAsync(placement.Source, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            if (resolved.Availability == ResourceAvailability.Denied)
            {
                return Unavailable(placement, "denied-access",
                    PermittedMetadata(placement, "denied-access"),
                    "Current access to the referenced source is denied; the placement remains with permitted metadata only.", at);
            }

            return Unavailable(placement, "missing-source",
                PermittedMetadata(placement, "missing-source"),
                "The referenced original source is missing; the placement remains with permitted metadata only.", at);
        }

        var current = resolved.Resource;
        var pinnedContent = placement.UpdatePolicy == "pinned" && placement.PinnedRevision is not null &&
                            string.Equals(placement.PinnedRevision, current.Ref.Revision, StringComparison.Ordinal);
        var content = placement.UpdatePolicy == "pinned" && placement.PinnedRevision is not null && !pinnedContent
            ? placement.CachedContent
            : current.Content ?? string.Empty;
        var revision = placement.UpdatePolicy == "pinned" && placement.PinnedRevision is not null && !pinnedContent
            ? placement.PinnedRevision
            : current.Ref.Revision;
        var updated = placement with
        {
            CachedContent = placement.RetainCache ? content : null,
            CachedRevision = placement.RetainCache ? revision : null,
            LastSuccessfulUpdate = placement.RetainCache ? at : null,
            At = at
        };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        return new ReferencePlacementResolution(
            updated.PlacementId,
            "available",
            Available: true,
            ContentVisible: true,
            revision,
            content,
            updated.LastSuccessfulUpdate,
            PermittedMetadata(updated, "available"),
            null,
            SearchVisible: true,
            AgentContextVisible: true,
            at);
    }

    public async Task<ReferencePlacementResolution> RetryAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        await StoreAsync(placement with { RefreshFailed = false, RefreshFailureReason = null, At = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
        var resolution = await ResolveAsync(placementId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("placement.retried", ctx, placement, resolution.Label, ct).ConfigureAwait(false);
        return resolution;
    }

    public async Task<ReferencePlacementResolution> LocateSourceAsync(string placementId, ReferenceLocateRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Section, nameof(request.Section));
        if (!request.ExplicitChoice || !request.PreviewShown)
        {
            throw V10Guard.Validation("reference.locate_requires_choice", "F-INFO",
                "Locating a source requires an explicit source choice and a preview before applying.");
        }

        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot locate a source.", ctx.TraceId);
        }

        var newSource = request.NewSource.WithoutRevision();
        var resolved = await _resources.ResolveAsync(newSource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("placement.source_unavailable", "F-INFO", "The selected source is not available.");
        }

        var updated = placement with
        {
            Source = resolved.Resource.Ref.WithoutRevision(),
            Section = request.Section,
            SectionDeleted = false,
            RefreshFailed = false,
            RefreshFailureReason = null,
            CachedContent = placement.RetainCache ? resolved.Resource.Content : null,
            CachedRevision = placement.RetainCache ? resolved.Resource.Ref.Revision : null,
            LastSuccessfulUpdate = placement.RetainCache ? DateTimeOffset.UtcNow : null,
            At = DateTimeOffset.UtcNow
        };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        var resolution = await ResolveAsync(placementId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("placement.source_located", ctx, updated, resolution.Label, ct).ConfigureAwait(false);
        return resolution;
    }

    public async Task<ReferencePlacementResolution> SetOfflineAsync(string placementId, bool offline, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot change offline state.", ctx.TraceId);
        }

        var updated = placement with { Offline = offline, RefreshFailed = false, RefreshFailureReason = null, At = DateTimeOffset.UtcNow };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        return await ResolveAsync(placementId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ReferencePlacementResolution> ReportRefreshFailureAsync(string placementId, string reason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        V10Guard.Required(reason, nameof(reason));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot report a refresh failure.", ctx.TraceId);
        }

        var updated = placement with { RefreshFailed = true, RefreshFailureReason = reason, At = DateTimeOffset.UtcNow };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        var resolution = await ResolveAsync(placementId, ctx, ct).ConfigureAwait(false);
        await AuditAsync("placement.refresh_failed", ctx, updated, "failed-refresh", ct).ConfigureAwait(false);
        return resolution;
    }

    public async Task<ReferencePlacement> MarkSectionDeletedAsync(string placementId, string section,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        V10Guard.Required(section, nameof(section));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (!string.Equals(section, placement.Section, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("placement.section_not_found", "F-INFO", "The referenced section does not exist on this placement.");
        }

        var updated = placement with { SectionDeleted = true, At = DateTimeOffset.UtcNow };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        await AuditAsync("placement.section_deleted", ctx, updated, "deleted-section", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<ReferencePlacement> RemoveAppearanceAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        var removed = placement with { State = "removed", At = DateTimeOffset.UtcNow };
        await StoreAsync(removed, ct).ConfigureAwait(false);
        await AuditAsync("placement.appearance_removed", ctx, removed, "removed", ct).ConfigureAwait(false);
        return removed;
    }

    private static ReferencePlacementResolution Unavailable(ReferencePlacement placement, string label,
        IReadOnlyList<string> metadata, string message, DateTimeOffset at) =>
        new(placement.PlacementId, label, Available: false, ContentVisible: false, Revision: null, Content: null,
            LastSuccessfulUpdate: null, metadata, message, SearchVisible: false, AgentContextVisible: false, at);

    private static IReadOnlyList<string> PermittedMetadata(ReferencePlacement placement, string reason) =>
    [
        "placement:" + placement.PlacementId,
        "host-object:" + placement.HostObject,
        "section:" + placement.Section,
        "policy:" + placement.UpdatePolicy,
        "source-type:" + placement.Source.Type,
        "reason:" + reason
    ];

    private async Task<ReferencePlacement> ReadOwnedAsync(string placementId, RequestContext ctx, CancellationToken ct)
    {
        var placement = await _state.ReadAsync(state =>
            state.Placements.TryGetValue(placementId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (placement is null)
        {
            throw V10Guard.NotFound("placement.not_found", "F-INFO", "The reference placement does not exist.");
        }

        if (!string.Equals(placement.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("placement.permission_denied", "F-INFO",
                "The reference placement belongs to another principal.", ctx.TraceId);
        }

        return placement;
    }

    private async Task StoreAsync(ReferencePlacement placement, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Placements[placement.PlacementId] = placement;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ReferencePlacement placement, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(placement.PlacementId, placement.PrincipalId, "reference.placement"),
                placement.PrincipalId, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ReferencePlacementStore
    {
        public Dictionary<string, ReferencePlacement> Placements { get; set; } = new(StringComparer.Ordinal);
    }
}
