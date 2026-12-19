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
    private readonly IUndoService _undo;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReferencePlacementService(string rootDirectory, IResourceRegistry resources,
        IPermissionAuthority permissions, IAuditService audit, IUndoService undo)
    {
        _state = new JsonState<ReferencePlacementStore>(rootDirectory, "info.reference-placements");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
        _undo = undo;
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
        var sourceApp = string.IsNullOrWhiteSpace(request.SourceApp)
            ? resolvedSource.Resource.FormatType
            : request.SourceApp.Trim();
        var originalName = string.IsNullOrWhiteSpace(request.OriginalName)
            ? resolvedSource.Resource.Title
            : request.OriginalName.Trim();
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
            DateTimeOffset.UtcNow,
            SourceApp: sourceApp,
            OriginalName: originalName);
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
            SourceApp = resolved.Resource.FormatType,
            OriginalName = resolved.Resource.Title,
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

    public async Task<PlacementSourceDetails> GetSourceDetailsAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        var originalName = string.IsNullOrWhiteSpace(placement.OriginalName)
            ? placement.Source.ResourceId
            : placement.OriginalName;
        return new PlacementSourceDetails(
            placement.PlacementId,
            placement.SourceApp,
            originalName,
            placement.Section,
            placement.UpdatePolicy,
            placement.UpdatePolicy == "pinned" ? "Pinned" : "Live",
            placement.HostObject,
            placement.Source,
            placement.PinnedRevision,
            SeparateOwnedContent: !string.Equals(placement.Source.IdentityKey, placement.Host.IdentityKey, StringComparison.Ordinal));
    }

    public async Task<ReferencePlacement> DuplicateAsync(string placementId, string newPlacementId, string hostObject,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        V10Guard.Required(newPlacementId, nameof(newPlacementId));
        V10Guard.Required(hostObject, nameof(hostObject));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot be duplicated.", ctx.TraceId);
        }

        var duplicate = placement with
        {
            PlacementId = newPlacementId,
            HostObject = hostObject.Trim(),
            State = "active",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Placements.ContainsKey(duplicate.PlacementId))
                {
                    throw V10Guard.Conflict("placement.exists", "F-INFO",
                        "A reference placement with this identity already exists.", ctx.TraceId);
                }

                state.Placements[duplicate.PlacementId] = duplicate;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("placement.duplicated", ctx, duplicate, "active", ct).ConfigureAwait(false);
        return duplicate;
    }

    public async Task<IndependentCopyResult> MakeIndependentCopyAsync(string placementId,
        IndependentCopyRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.NewOriginalId, nameof(request.NewOriginalId));
        if (string.IsNullOrWhiteSpace(request.DestinationHost.ResourceId))
        {
            throw V10Guard.Validation("placement.destination_required", "F-INFO",
                "Making an independent copy requires the destination to be chosen explicitly.");
        }

        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot make an independent copy.", ctx.TraceId);
        }

        var destination = await _resources.ResolveAsync(request.DestinationHost.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        if (destination.Availability != ResourceAvailability.Available || destination.Resource is null)
        {
            throw V10Guard.Validation("placement.destination_unavailable", "F-INFO",
                "The chosen copy destination is not an available host document.");
        }

        var sourceBefore = await _resources.ResolveAsync(placement.Source, ctx, ct).ConfigureAwait(false);
        if (sourceBefore.Availability != ResourceAvailability.Available || sourceBefore.Resource is null)
        {
            throw V10Guard.NotFound("placement.source_unavailable", "F-INFO", "The referenced source is not available for copying.");
        }

        var grantIdsBefore = (await _permissions.ListGrantsAsync(null, placement.Source, ctx, ct).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var source = sourceBefore.Resource;
        var newRef = new ResourceRef(request.NewOriginalId, ctx.Principal.PrincipalId, source.Ref.Type);
        var created = await _resources.RegisterAsync(
            new RegisterResourceRequest(newRef, source.Title + " copy", source.FormatType, source.FormatVersion,
                source.CodecId, source.Classification, source.Content ?? string.Empty, null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["copied-from"] = source.Ref.IdentityKey,
                    ["destination-host"] = destination.Resource.Ref.IdentityKey
                }), ctx, ct).ConfigureAwait(false);
        var sourceAfter = await _resources.ResolveAsync(placement.Source, ctx, ct).ConfigureAwait(false);
        var grantIdsAfter = (await _permissions.ListGrantsAsync(null, placement.Source, ctx, ct).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var unchanged = sourceAfter.Availability == ResourceAvailability.Available && sourceAfter.Resource is not null &&
                        sourceAfter.Resource.Content == source.Content &&
                        sourceAfter.Resource.Ref.Revision == source.Ref.Revision;
        var result = new IndependentCopyResult(
            "copied",
            placement.PlacementId,
            created.Ref,
            DistinctEditableOriginal: true,
            DestinationChosen: true,
            SourceContentUnchanged: unchanged,
            source.Ref.Revision ?? string.Empty,
            SourcePermissionsUnchanged: grantIdsBefore.SequenceEqual(grantIdsAfter, StringComparer.Ordinal),
            DateTimeOffset.UtcNow);
        await AuditAsync("placement.independent_copy", ctx, placement, "copied", ct).ConfigureAwait(false);
        return result;
    }

    public async Task<ReferencePlacement> UpdateLayoutAsync(string placementId, int width, int margin,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        if (width < 0 || margin < 0)
        {
            throw V10Guard.Validation("placement.layout_invalid", "F-INFO",
                "Host placement width and margins cannot be negative.");
        }

        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO", "A removed placement cannot change host layout.", ctx.TraceId);
        }

        var updated = placement with { Width = width, Margin = margin, At = DateTimeOffset.UtcNow };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        await AuditAsync("placement.layout_updated", ctx, updated, "layout", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<OwnedObjectRecord> CreateOwnedObjectAsync(OwnedObjectRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ObjectId, nameof(request.ObjectId));
        V10Guard.Required(request.App, nameof(request.App));
        V10Guard.Required(request.Name, nameof(request.Name));
        V10Guard.NotNull(request.Content, nameof(request.Content));
        V10Guard.Required(request.Host.ResourceId, nameof(request.Host.ResourceId));
        var host = request.Host.WithoutRevision();
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version, host,
                ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO",
                "The principal is not authorised to edit this host document.", ctx.TraceId);
        }

        var resolvedHost = await _resources.ResolveAsync(host, ctx, ct).ConfigureAwait(false);
        if (resolvedHost.Availability != ResourceAvailability.Available || resolvedHost.Resource is null)
        {
            throw V10Guard.NotFound("owned-object.host_unavailable", "F-INFO",
                "The host document for this owned object is not available.");
        }

        var record = new OwnedObjectRecord(
            request.ObjectId,
            ctx.Principal.PrincipalId,
            host,
            request.App.Trim(),
            request.Name.Trim(),
            request.Content,
            resolvedHost.Resource.Ref.Revision ?? string.Empty,
            IsPartOfHostDocument: true,
            SeparateOwner: false,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.OwnedObjects.ContainsKey(record.ObjectId))
                {
                    throw V10Guard.Conflict("owned-object.exists", "F-INFO",
                        "An owned object with this identity already exists.", ctx.TraceId);
                }

                state.OwnedObjects[record.ObjectId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("owned_object.created", ctx, new ReferencePlacement(
            record.ObjectId, record.PrincipalId, record.Host, record.ObjectId, record.Host, record.Name, "owned", null,
            0, 0, "owned", null, null, null, false, false, false, null, false, record.UpdatedAt,
            record.App, record.Name), "owned", ct).ConfigureAwait(false);
        return record;
    }

    public async Task<OwnedObjectRecord> UpdateOwnedObjectAsync(string objectId, string content,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(objectId, nameof(objectId));
        V10Guard.NotNull(content, nameof(content));
        var existing = await ReadOwnedObjectAsync(objectId, ctx, ct).ConfigureAwait(false);
        var resolvedHost = await _resources.ResolveAsync(existing.Host, ctx, ct).ConfigureAwait(false);
        if (resolvedHost.Availability != ResourceAvailability.Available || resolvedHost.Resource is null)
        {
            throw V10Guard.NotFound("owned-object.host_unavailable", "F-INFO",
                "The host document for this owned object is not available.");
        }

        var updated = existing with
        {
            Content = content,
            HostRevision = resolvedHost.Resource.Ref.Revision ?? existing.HostRevision,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.OwnedObjects[objectId] = updated;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return updated;
    }

    public async Task<OwnedObjectRecord> InspectOwnedObjectAsync(string objectId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(objectId, nameof(objectId));
        return await ReadOwnedObjectAsync(objectId, ctx, ct).ConfigureAwait(false);
    }

    private async Task<OwnedObjectRecord> ReadOwnedObjectAsync(string objectId, RequestContext ctx,
        CancellationToken ct)
    {
        var record = await _state.ReadAsync(state =>
            state.OwnedObjects.TryGetValue(objectId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("owned-object.not_found", "F-INFO", "The owned object does not exist.");
        }

        if (!string.Equals(record.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("owned-object.permission_denied", "F-INFO",
                "The owned object belongs to another principal.", ctx.TraceId);
        }

        return record;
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

    public async Task<ReferenceInspectorView> GetInspectorAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        var details = await GetSourceDetailsAsync(placementId, ctx, ct).ConfigureAwait(false);
        var accessDecision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.read", V10Contract.Version,
                placement.Source.WithoutRevision(), ctx.Scope, ["read"], EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        var access = accessDecision.Kind == PolicyDecisionKind.Allow ? "allowed" : "denied";
        var resolution = await ResolveAsync(placementId, ctx, ct).ConfigureAwait(false);
        var active = placement.State == "active";
        var actions = new[]
        {
            "open-original",
            "reveal-in-files",
            "change-section",
            "make-independent-copy",
            "remove-appearance"
        };
        return new ReferenceInspectorView(
            placement.PlacementId,
            "Source details: " + placement.HostObject,
            $"{details.OriginalName} ({placement.Source.ResourceId})",
            details.SelectedSection,
            details.PolicyLabel,
            access,
            placement.State == "removed" ? "removed" : resolution.Label,
            actions,
            CanOpenOriginal: active && access == "allowed",
            CanRevealInFiles: active,
            CanChangeSection: active,
            CanMakeIndependentCopy: active,
            CanRemoveAppearance: active,
            DateTimeOffset.UtcNow);
    }

    public async Task<ReferenceSectionPreview> PreviewSectionChangeAsync(ReferenceSectionChangeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.PreviewId, nameof(request.PreviewId));
        V10Guard.Required(request.PlacementId, nameof(request.PlacementId));
        if (string.IsNullOrWhiteSpace(request.NewSection))
        {
            throw V10Guard.Validation("inspector.section_required", "F-INFO",
                "A section change preview requires the new eligible section.");
        }

        var placement = await ReadOwnedAsync(request.PlacementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO",
                "A removed placement cannot preview a section change.", ctx.TraceId);
        }

        var chosen = request.NewOriginal?.WithoutRevision() ?? placement.Source.WithoutRevision();
        var sameOriginal = string.Equals(chosen.IdentityKey, placement.Source.IdentityKey, StringComparison.Ordinal);
        var resolved = await _resources.ResolveAsync(chosen, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.Validation("inspector.section_target_unavailable", "F-INFO",
                "The selected original or section target is not eligible for the reference placement.");
        }

        var hostWrite = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version,
                placement.Host.WithoutRevision(), ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (hostWrite.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("placement.host_write_denied", "F-INFO",
                "The principal is not authorised to change the host placement.", ctx.TraceId);
        }

        var preview = new StoredSectionPreview
        {
            PreviewId = request.PreviewId,
            PrincipalId = ctx.Principal.PrincipalId,
            PlacementId = placement.PlacementId,
            HostId = placement.Host.ResourceId,
            Original = chosen,
            SameOriginal = sameOriginal,
            DeliberatelyReselectedOriginal = !sameOriginal,
            NewSection = request.NewSection.Trim(),
            State = "preview",
            Applied = false,
            Message = "Preview of the new eligible section; not applied until Apply reference.",
            At = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Previews.ContainsKey(preview.PreviewId))
                {
                    throw V10Guard.Conflict("inspector.preview_exists", "F-INFO",
                        "A reference section preview with this identity already exists.", ctx.TraceId);
                }

                state.Previews[preview.PreviewId] = preview;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("placement.section_change_previewed", ctx, placement, preview.PreviewId, ct).ConfigureAwait(false);
        return ToPreview(preview);
    }

    public async Task<ReferenceSectionPreview> ApplySectionChangeAsync(string previewId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(previewId, nameof(previewId));
        var preview = await _state.ReadAsync(persisted =>
            persisted.Previews.TryGetValue(previewId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (preview is null)
        {
            throw V10Guard.NotFound("inspector.preview_not_found", "F-INFO",
                "The reference section preview does not exist.");
        }

        if (!string.Equals(preview.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("inspector.preview_permission_denied", "F-INFO",
                "The reference section preview belongs to another principal.", ctx.TraceId);
        }

        if (preview.Applied)
        {
            throw V10Guard.Conflict("inspector.preview_already_applied", "F-INFO",
                "The section preview was already applied.", ctx.TraceId);
        }

        _ = await LocateSourceAsync(preview.PlacementId,
            new ReferenceLocateRequest(preview.Original, preview.NewSection, ExplicitChoice: true, PreviewShown: true),
            ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Previews.TryGetValue(previewId, out var current))
                {
                    current.Applied = true;
                    current.State = "applied";
                    current.Message = "Section change applied after preview and Apply reference.";
                    current.At = DateTimeOffset.UtcNow;
                    return true;
                }

                return false;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        var applied = await _state.ReadAsync(persisted =>
            persisted.Previews.TryGetValue(previewId, out var found) ? found : preview, ct).ConfigureAwait(false);
        return ToPreview(applied);
    }

    public async Task<ReferencePlacement> RestoreAppearanceAsync(string placementId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State != "removed")
        {
            throw V10Guard.Conflict("placement.not_removed", "F-INFO",
                "Only a removed placement appearance can be restored from undo.", ctx.TraceId);
        }

        var updated = placement with { State = "active", At = DateTimeOffset.UtcNow };
        await StoreAsync(updated, ct).ConfigureAwait(false);
        await AuditAsync("placement.appearance_restored", ctx, updated, "active", ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<ReferenceInspectorRemoval> RemoveAppearanceUndoableAsync(string placementId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(placementId, nameof(placementId));
        var placement = await ReadOwnedAsync(placementId, ctx, ct).ConfigureAwait(false);
        if (placement.State == "removed")
        {
            throw V10Guard.Conflict("placement.removed", "F-INFO",
                "The placement appearance is already removed.", ctx.TraceId);
        }

        var hostWrite = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.write", V10Contract.Version,
                placement.Host.WithoutRevision(), ctx.Scope, ["write"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (hostWrite.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("placement.host_write_denied", "F-INFO",
                "The principal is not authorised to edit the host placement.", ctx.TraceId);
        }

        var hostResolved = await _resources.ResolveAsync(placement.Host, ctx, ct).ConfigureAwait(false);
        if (hostResolved.Availability != ResourceAvailability.Available || hostResolved.Resource is null)
        {
            throw V10Guard.NotFound("placement.host_unavailable", "F-INFO", "The host document is not available.");
        }

        var sourceBefore = await _resources.ResolveAsync(placement.Source, ctx, ct).ConfigureAwait(false);
        var grantsBefore = (await _permissions.ListGrantsAsync(null, placement.Source, ctx, ct).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var otherActiveBefore = await _state.ReadAsync(persisted => persisted.Placements.Values.Any(item =>
            !string.Equals(item.PlacementId, placementId, StringComparison.Ordinal) &&
            item.State == "active" &&
            string.Equals(item.Source.IdentityKey, placement.Source.IdentityKey, StringComparison.Ordinal)), ct).ConfigureAwait(false);
        var removed = await RemoveAppearanceAsync(placementId, ctx, ct).ConfigureAwait(false);
        var hostRevision = hostResolved.Resource.Ref.Revision ?? string.Empty;
        await _undo.RegisterOwnerAsync(new PlacementUndoOwner(placement.Host.Owner, this), ctx, ct).ConfigureAwait(false);
        var receipt = await _undo.RecordAsync(
            new UndoGroup("placement-removal-" + placementId, placement.Host, hostRevision, hostRevision, [],
                "placement.restore:" + placementId, "reference-inspector"), ctx, ct).ConfigureAwait(false);
        var sourceAfter = await _resources.ResolveAsync(placement.Source, ctx, ct).ConfigureAwait(false);
        var grantsAfter = (await _permissions.ListGrantsAsync(null, placement.Source, ctx, ct).ConfigureAwait(false))
            .Select(item => item.GrantId).OrderBy(item => item, StringComparer.Ordinal).ToArray();
        var sourceUnchanged = sourceBefore.Availability == ResourceAvailability.Available &&
                              sourceAfter.Availability == ResourceAvailability.Available &&
                              sourceBefore.Resource?.Content == sourceAfter.Resource?.Content &&
                              sourceBefore.Resource?.Ref.Revision == sourceAfter.Resource?.Ref.Revision;
        var otherActiveAfter = await _state.ReadAsync(persisted => persisted.Placements.Values.Any(item =>
            !string.Equals(item.PlacementId, placementId, StringComparison.Ordinal) &&
            item.State == "active" &&
            string.Equals(item.Source.IdentityKey, placement.Source.IdentityKey, StringComparison.Ordinal)), ct).ConfigureAwait(false);
        var result = new ReferenceInspectorRemoval(
            placementId,
            placement.Host.ResourceId,
            Removed: removed.State == "removed",
            UndoRecorded: true,
            receipt.ReceiptId,
            SourceDeleted: !sourceUnchanged,
            SourceAccessRevoked: !grantsBefore.SequenceEqual(grantsAfter, StringComparer.Ordinal),
            OtherAppearancesAccessRevoked: otherActiveBefore && !otherActiveAfter,
            removed.State,
            "The appearance was removed as an undoable host edit; the source and other appearances' access were not deleted or revoked.",
            DateTimeOffset.UtcNow);
        await AuditAsync("placement.appearance_removed_undoable", ctx, removed, result.State, ct).ConfigureAwait(false);
        return result;
    }

    private static ReferenceSectionPreview ToPreview(StoredSectionPreview preview) =>
        new(
            preview.PreviewId,
            preview.PlacementId,
            preview.HostId,
            preview.Original,
            preview.SameOriginal,
            preview.DeliberatelyReselectedOriginal,
            preview.NewSection,
            Eligible: true,
            preview.Applied,
            preview.State,
            preview.Message,
            preview.At);

    private sealed class PlacementUndoOwner : IUndoOwner
    {
        private readonly ReferencePlacementService _service;

        public PlacementUndoOwner(string ownerId, ReferencePlacementService service)
        {
            OwnerId = ownerId;
            _service = service;
        }

        public string OwnerId { get; }

        public async Task<string?> ApplyInverseAsync(UndoGroup group, string direction, RequestContext ctx,
            CancellationToken ct = default)
        {
            var inverseRef = group.InverseCommandRef ?? string.Empty;
            if (!inverseRef.StartsWith("placement.restore:", StringComparison.Ordinal))
            {
                throw V10Guard.Unsupported("placement.undo_reference_invalid", "F-INFO",
                    "The reference placement undo entry does not identify its appearance.");
            }

            var placementId = inverseRef["placement.restore:".Length..];
            if (direction == "undo")
            {
                _ = await _service.RestoreAppearanceAsync(placementId, ctx, ct).ConfigureAwait(false);
                return group.BeforeRevision;
            }

            _ = await _service.RemoveAppearanceAsync(placementId, ctx, ct).ConfigureAwait(false);
            return group.AfterRevision;
        }
    }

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
        public Dictionary<string, OwnedObjectRecord> OwnedObjects { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredSectionPreview> Previews { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredSectionPreview
    {
        public string PreviewId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string PlacementId { get; set; } = string.Empty;
        public string HostId { get; set; } = string.Empty;
        public ResourceRef Original { get; set; } = new("", "", "");
        public bool SameOriginal { get; set; }
        public bool DeliberatelyReselectedOriginal { get; set; }
        public string NewSection { get; set; } = string.Empty;
        public bool Applied { get; set; }
        public string State { get; set; } = "preview";
        public string? Message { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
