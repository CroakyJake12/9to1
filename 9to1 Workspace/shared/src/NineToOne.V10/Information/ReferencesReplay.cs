using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>
/// One canonical source-of-truth policy per resource type and shared placements that point at the
/// original resource. Removing a placement never deletes or copies the target.
/// </summary>
public sealed class ReferenceService : IReferenceService
{
    private static readonly string[] AllowedRelations = ["reference", "embed", "collection", "link", "calendar", "projector", "appearance"];

    private readonly JsonState<ReferenceStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IProvenanceService _provenance;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReferenceService(
        string rootDirectory,
        IResourceRegistry resources,
        IPermissionAuthority permissions,
        IProvenanceService provenance,
        IAuditService audit)
    {
        _state = new JsonState<ReferenceStore>(rootDirectory, "info.references");
        _resources = resources;
        _permissions = permissions;
        _provenance = provenance;
        _audit = audit;
    }

    public async Task<SourceOfTruthPolicy> RegisterSourceOfTruthAsync(SourceOfTruthPolicy policy, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(policy, nameof(policy));
        V10Guard.Required(policy.ResourceType, nameof(policy.ResourceType));
        V10Guard.Required(policy.Owner, nameof(policy.Owner));
        V10Guard.Required(policy.ContractId, nameof(policy.ContractId));
        if (policy.PropagationModes.Count == 0)
        {
            throw V10Guard.Validation("info.source_of_truth_modes_required", "F-INFO", "A source-of-truth policy must declare its propagation contract.");
        }

        if (policy.SchemaVersion < 1)
        {
            throw V10Guard.Validation("info.source_of_truth_schema_invalid", "F-INFO", "A source-of-truth policy requires a positive schema version.");
        }

        var authorityTarget = new ResourceRef("policy", "guardian", "policy");
        var allowed = await IsAllowedAsync(authorityTarget, "guardian.policy", "use", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to register a source-of-truth policy.", ctx.TraceId);
        }

        var normalized = policy with
        {
            PropagationModes = policy.PropagationModes.Distinct(StringComparer.Ordinal).OrderBy(mode => mode, StringComparer.Ordinal).ToArray()
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await _state.MutateAsync(state =>
            {
                if (state.SourceOfTruth.TryGetValue(normalized.ResourceType, out var existing) &&
                    !string.Equals(existing.Owner, normalized.Owner, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("info.source_of_truth_conflict", "F-INFO", $"Resource type '{normalized.ResourceType}' already has a different source-of-truth owner.", ctx.TraceId);
                }

                state.SourceOfTruth[normalized.ResourceType] = normalized;
                return normalized;
            }, ct).ConfigureAwait(false);
            await AuditAsync("reference.source_of_truth_registered", ctx, new ResourceRef(normalized.ResourceType, normalized.Owner, "source_of_truth"), "allowed", ct).ConfigureAwait(false);
            return stored;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<SourceOfTruthPolicy?> ResolveSourceOfTruthAsync(string resourceType, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(resourceType, nameof(resourceType));
        return _state.ReadAsync(state => state.SourceOfTruth.TryGetValue(resourceType, out var policy) ? policy : null, ct);
    }

    public async Task<ReferenceRecord> CreateAsync(CreateReferenceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        ValidateResource(request.Source, nameof(request.Source));
        ValidateResource(request.Target, nameof(request.Target));
        V10Guard.Required(request.Relation, nameof(request.Relation));
        if (!AllowedRelations.Contains(request.Relation, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("info.reference_relation_invalid", "F-INFO", "The requested reference relation is not supported.");
        }

        if (request.Source.IdentityKey == request.Target.IdentityKey)
        {
            throw V10Guard.Validation("info.reference_self_invalid", "F-INFO", "A resource cannot reference itself as a distinct shared placement.");
        }

        var sourceWrite = await IsAllowedAsync(request.Source, "resource.write", "write", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (!sourceWrite)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to add a placement to the source.", ctx.TraceId);
        }

        var targetRead = await IsAllowedAsync(request.Target, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!targetRead)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to reference the target resource.", ctx.TraceId);
        }

        var policy = await _state.ReadAsync(state => state.SourceOfTruth.TryGetValue(request.Target.Type, out var found) ? found : null, ct).ConfigureAwait(false);
        if (policy is null)
        {
            throw V10Guard.Unsupported("info.source_of_truth_missing", "F-INFO", $"Resource type '{request.Target.Type}' does not have a registered source-of-truth owner and propagation contract.", ctx.TraceId);
        }

        var resolvedSource = await _resources.ResolveAsync(request.Source.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        if (resolvedSource.Availability != ResourceAvailability.Available || resolvedSource.Resource is null)
        {
            throw ReferenceUnavailable(resolvedSource.Availability, "The source resource is not available.", ctx);
        }

        var resolvedTarget = await _resources.ResolveAsync(request.Target.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        if (resolvedTarget.Availability != ResourceAvailability.Available || resolvedTarget.Resource is null)
        {
            throw ReferenceUnavailable(resolvedTarget.Availability, "The target resource is not available.", ctx);
        }

        var sourceRef = resolvedSource.Resource.Ref.WithoutRevision();
        var targetRef = resolvedTarget.Resource.Ref.WithoutRevision();
        var pinned = request.TargetRevision;
        var targetRevision = resolvedTarget.Resource.Ref.Revision;
        var stateName = string.Equals(pinned, targetRevision, StringComparison.Ordinal) || pinned is null ? "active" : "stale";
        var existing = await FindActiveAsync(sourceRef, targetRef, request.Relation, request.Anchor, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(targetRef.WithRevision(targetRevision), "referenced", sourceRef.ToString(), ctx.Principal, "F-INFO.references"),
            ctx,
            ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.SourceOfTruth.TryGetValue(targetRef.Type, out var currentPolicy) ||
                    !string.Equals(currentPolicy.Owner, policy.Owner, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("info.source_of_truth_conflict", "F-INFO", "The source-of-truth policy changed while creating the reference.", ctx.TraceId);
                }

                var duplicate = state.References.Values.FirstOrDefault(item =>
                    item.State != "removed" &&
                    item.Source.IdentityKey == sourceRef.IdentityKey &&
                    item.Target.IdentityKey == targetRef.IdentityKey &&
                    string.Equals(item.Relation, request.Relation, StringComparison.Ordinal) &&
                    string.Equals(item.Anchor ?? string.Empty, request.Anchor ?? string.Empty, StringComparison.Ordinal));
                if (duplicate is not null)
                {
                    return duplicate;
                }

                var created = new ReferenceRecord(
                    $"ref-{Guid.NewGuid():N}",
                    sourceRef,
                    targetRef,
                    request.Relation,
                    string.IsNullOrWhiteSpace(request.Anchor) ? null : request.Anchor.Trim(),
                    string.IsNullOrWhiteSpace(pinned) ? null : pinned,
                    resolvedTarget.Resource.Title,
                    LocationOf(resolvedTarget.Resource),
                    currentPolicy.Owner,
                    stateName,
                    DateTimeOffset.UtcNow,
                    ctx.Principal,
                    provenance.Record.RecordId);
                state.References[created.ReferenceId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("reference.created", ctx, record.Source, "allowed", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReferenceRemovalReceipt> RemoveAsync(string referenceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(referenceId, nameof(referenceId));
        var record = await _state.ReadAsync(state => state.References.TryGetValue(referenceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null || record.State == "removed")
        {
            throw V10Guard.NotFound("info.reference_not_found", "F-INFO", "The requested placement is not available.");
        }

        var allowed = await IsAllowedAsync(record.Source, "resource.write", "write", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised to remove this placement.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.References.TryGetValue(referenceId, out var current) || current.State == "removed")
                {
                    throw V10Guard.NotFound("info.reference_not_found", "F-INFO", "The requested placement is not available.");
                }

                state.References[referenceId] = current with { State = "removed" };
                return new ReferenceRemovalReceipt($"ref-remove-{Guid.NewGuid():N}", referenceId, DateTimeOffset.UtcNow, TargetUnchanged: true, CopiedPlacementRemoved: true);
            }, ct).ConfigureAwait(false);
            await AuditAsync("reference.removed", ctx, record.Source, "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ReferenceResolution>> ListForSourceAsync(ResourceRef source, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateResource(source, nameof(source));
        var allowed = await IsAllowedAsync(source.WithoutRevision(), "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            return [];
        }

        var records = await _state.ReadAsync(
            state => state.References.Values
                .Where(item => item.State != "removed" && item.Source.IdentityKey == source.IdentityKey)
                .OrderBy(item => item.CreatedAt)
                .ToArray(),
            ct).ConfigureAwait(false);
        var results = new List<ReferenceResolution>(records.Length);
        foreach (var record in records)
        {
            results.Add(await ResolveRecordAsync(record, ctx, ct).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<IReadOnlyList<ReferenceResolution>> ListBacklinksAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateResource(target, nameof(target));
        var targetAllowed = await IsAllowedAsync(target.WithoutRevision(), "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!targetAllowed)
        {
            return [];
        }

        var records = await _state.ReadAsync(
            state => state.References.Values
                .Where(item => item.State != "removed" && item.Target.IdentityKey == target.IdentityKey)
                .OrderBy(item => item.CreatedAt)
                .ToArray(),
            ct).ConfigureAwait(false);
        var visible = new List<ReferenceResolution>();
        foreach (var record in records)
        {
            var sourceAllowed = await IsAllowedAsync(record.Source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
            if (!sourceAllowed)
            {
                continue;
            }

            visible.Add(await ResolveRecordAsync(record, ctx, ct).ConfigureAwait(false));
        }

        return visible;
    }

    public async Task<ReferenceResolution> ResolveAsync(string referenceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(referenceId, nameof(referenceId));
        var record = await _state.ReadAsync(state => state.References.TryGetValue(referenceId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw V10Guard.NotFound("info.reference_not_found", "F-INFO", "The requested placement is not available.");
        }

        var sourceAllowed = await IsAllowedAsync(record.Source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!sourceAllowed)
        {
            throw V10Guard.NotFound("info.reference_not_found", "F-INFO", "The requested placement is not available.");
        }

        return await ResolveRecordAsync(record, ctx, ct).ConfigureAwait(false);
    }

    public async Task<int> ReconcileTargetAsync(ResourceRef target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        ValidateResource(target, nameof(target));
        var allowed = await IsAllowedAsync(target.WithoutRevision(), "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            return 0;
        }

        var resolved = await _resources.ResolveAsync(target.WithoutRevision(), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var count = await _state.MutateAsync(state =>
            {
                var changed = 0;
                foreach (var pair in state.References.ToArray())
                {
                    var record = pair.Value;
                    if (record.State == "removed" || record.Target.IdentityKey != target.IdentityKey)
                    {
                        continue;
                    }

                    var next = NextTargetState(record, resolved);
                    if (next != record.State)
                    {
                        state.References[pair.Key] = record with { State = next };
                        changed++;
                    }
                }

                return changed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("reference.target_reconciled", ctx, target.WithoutRevision(), resolved.Availability.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return count;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ReferenceRecord?> FindActiveAsync(ResourceRef source, ResourceRef target, string relation, string? anchor, CancellationToken ct)
    {
        var normalizedAnchor = string.IsNullOrWhiteSpace(anchor) ? null : anchor.Trim();
        return await _state.ReadAsync(state => state.References.Values.FirstOrDefault(item =>
            item.State != "removed" &&
            item.Source.IdentityKey == source.IdentityKey &&
            item.Target.IdentityKey == target.IdentityKey &&
            string.Equals(item.Relation, relation, StringComparison.Ordinal) &&
            string.Equals(item.Anchor, normalizedAnchor, StringComparison.Ordinal)), ct).ConfigureAwait(false);
    }

    private async Task<ReferenceResolution> ResolveRecordAsync(ReferenceRecord record, RequestContext ctx, CancellationToken ct)
    {
        if (record.State == "removed")
        {
            return new ReferenceResolution(record, ResourceAvailability.Available, Message: "This placement was removed; the original target is unchanged.");
        }

        var resolved = await _resources.ResolveAsync(record.Target, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            var state = resolved.Availability == ResourceAvailability.Denied ? "denied" : "target_missing";
            var unavailableMessage = resolved.Availability == ResourceAvailability.Denied
                ? "The target resource is not available to this principal."
                : resolved.Availability == ResourceAvailability.Stale
                    ? "The requested target revision is stale."
                    : "The original target is missing; the placement remains explicit and recoverable.";
            return new ReferenceResolution(
                record with { State = state, TargetTitleAtCreation = null, TargetLocationAtCreation = null },
                resolved.Availability,
                Message: unavailableMessage);
        }

        var current = resolved.Resource;
        var currentRevision = current.Ref.Revision;
        var stale = record.PinnedTargetRevision is not null &&
                    !string.Equals(record.PinnedTargetRevision, currentRevision, StringComparison.Ordinal);
        var movedOrRenamed =
            (record.TargetTitleAtCreation is not null && !string.IsNullOrWhiteSpace(current.Title) &&
             !string.Equals(record.TargetTitleAtCreation, current.Title, StringComparison.Ordinal)) ||
            (record.TargetLocationAtCreation is not null &&
             !string.Equals(record.TargetLocationAtCreation, LocationOf(current) ?? string.Empty, StringComparison.Ordinal));
        var currentState = stale ? "stale" : "active";
        var message = stale
            ? $"The placement pins revision '{record.PinnedTargetRevision}' but the original is at '{currentRevision}'."
            : movedOrRenamed
                ? "The original was renamed or moved; the placement follows its stable identity."
                : null;
        return new ReferenceResolution(
            record with { State = currentState },
            ResourceAvailability.Available,
            currentRevision,
            current.Title,
            movedOrRenamed,
            message);
    }

    private static string NextTargetState(ReferenceRecord record, ResolvedResource resolved)
    {
        if (resolved.Availability == ResourceAvailability.Denied)
        {
            return "denied";
        }

        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            return "target_missing";
        }

        return record.PinnedTargetRevision is not null &&
               !string.Equals(record.PinnedTargetRevision, resolved.Resource.Ref.Revision, StringComparison.Ordinal)
            ? "stale"
            : "active";
    }

    private static string? LocationOf(ResourceRecord record)
    {
        if (record.Metadata is null)
        {
            return null;
        }

        foreach (var key in new[] { "location", "path", "parent" })
        {
            if (record.Metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private async Task<bool> IsAllowedAsync(ResourceRef resource, string capability, string scope, EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, [scope], effect),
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

    private static V10Exception ReferenceUnavailable(ResourceAvailability availability, string message, RequestContext ctx) =>
        availability switch
        {
            ResourceAvailability.Denied => V10Guard.Denied("info.permission_denied", "F-INFO", message, ctx.TraceId),
            ResourceAvailability.Stale => V10Guard.Conflict("info.stale_revision", "F-INFO", message, ctx.TraceId),
            _ => V10Guard.NotFound("info.not_found", "F-INFO", message, ctx.TraceId)
        };

    private static void ValidateResource(ResourceRef resource, string name)
    {
        V10Guard.NotNull(resource, name);
        V10Guard.Required(resource.ResourceId, nameof(resource.ResourceId));
        V10Guard.Required(resource.Owner, nameof(resource.Owner));
        V10Guard.Required(resource.Type, nameof(resource.Type));
    }

    private sealed class ReferenceStore
    {
        public Dictionary<string, SourceOfTruthPolicy> SourceOfTruth { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ReferenceRecord> References { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>
/// Shared history capture and read-only reconstruction. Captures retain source identity, revision,
/// ordering, time, completeness and explicit limits. Reconstruction never executes historical commands
/// or repeats external effects, and replay-owned deletion never deletes original source artifacts.
/// </summary>
public sealed class ReplayService : IReplayService, IReplayResourceObserver
{
    private static readonly string[] OptionalMediaKinds = ["microphone", "camera", "screen"];

    private readonly JsonState<ReplayStore> _state;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReplayService(string rootDirectory, IResourceRegistry resources, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<ReplayStore>(rootDirectory, "info.replay");
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ReplayCapturePreview> PreviewCaptureAsync(
        IReadOnlyList<ResourceRef> sources,
        string destination,
        IReadOnlyList<string>? optionalMedia,
        RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(sources, nameof(sources));
        V10Guard.Required(destination, nameof(destination));
        if (sources.Count == 0)
        {
            throw V10Guard.Validation("replay.sources_required", "F-INFO", "Capture requires an explicit selection of source artifacts.");
        }

        var normalized = sources.Select(source => source.WithoutRevision()).DistinctBy(source => source.IdentityKey).ToArray();
        var media = NormalizeMedia(optionalMedia ?? OptionalMediaKinds, "optional media");
        var previewSources = new List<ReplayPreviewSource>();
        foreach (var source in normalized)
        {
            ValidateResource(source, nameof(sources));
            var allowed = await IsAllowedAsync(source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                throw V10Guard.Denied("replay.source_access_denied", "F-INFO", "One or more selected sources are not available for capture.", ctx.TraceId);
            }

            var resolved = await _resources.ResolveAsync(source, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
            {
                throw resolved.Availability == ResourceAvailability.Denied
                    ? V10Guard.Denied("replay.source_access_denied", "F-INFO", "One or more selected sources are not available for capture.", ctx.TraceId)
                    : V10Guard.Unavailable("replay.source_unavailable", "F-INFO", "One or more selected sources are unavailable for capture.", ctx.TraceId);
            }

            previewSources.Add(new ReplayPreviewSource
            {
                Source = resolved.Resource.Ref,
                Content = resolved.Resource.Content ?? string.Empty
            });
        }

        var now = DateTimeOffset.UtcNow;
        var preview = new ReplayPreviewState
        {
            PreviewId = $"replay-preview-{Guid.NewGuid():N}",
            Sources = previewSources,
            Destination = destination.Trim(),
            OptionalMedia = media.ToList(),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(10)
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Previews[preview.PreviewId] = preview;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.capture_previewed", ctx, preview.Sources[0].Source, "allowed", ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new ReplayCapturePreview(
            preview.PreviewId,
            preview.Sources.Select(item => item.Source).ToArray(),
            AvailableSemanticEvents(),
            preview.Destination,
            preview.OptionalMedia.ToArray(),
            OtherOpenTabsIncluded: false,
            preview.CreatedAt);
    }

    public async Task<ReplayCapture> BeginCaptureAsync(BeginReplayCaptureRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.PreviewId, nameof(request.PreviewId));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        V10Guard.NotNull(request.SelectedSources, nameof(request.SelectedSources));
        if (request.SelectedSources.Count == 0)
        {
            throw V10Guard.Validation("replay.sources_required", "F-INFO", "Capture requires an explicit selection of source artifacts.");
        }

        var preview = await _state.ReadAsync(state => state.Previews.TryGetValue(request.PreviewId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (preview is null)
        {
            throw V10Guard.NotFound("replay.preview_not_found", "F-INFO", "The capture review is not available.");
        }

        if (preview.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw V10Guard.Conflict("replay.preview_expired", "F-INFO", "The capture review expired; review the sources again before recording.", ctx.TraceId);
        }

        if (!string.Equals(preview.Destination, request.Destination.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("replay.destination_mismatch", "F-INFO", "The capture destination must match the reviewed destination.");
        }

        var selected = request.SelectedSources.Select(source => source.WithoutRevision()).DistinctBy(source => source.IdentityKey).ToArray();
        var expectedIds = preview.Sources.Select(item => item.Source.IdentityKey).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var actualIds = selected.Select(source => source.IdentityKey).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (!expectedIds.SequenceEqual(actualIds, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("replay.selected_sources_mismatch", "F-INFO", "Recording must use exactly the sources reviewed in the capture preview.");
        }

        foreach (var source in selected)
        {
            var allowed = await IsAllowedAsync(source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                throw V10Guard.Denied("replay.source_access_denied", "F-INFO", "Source access changed after review; capture did not start.", ctx.TraceId);
            }
        }

        var enabledMedia = request.EnabledMedia is null ? [] : NormalizeMedia(request.EnabledMedia, nameof(request.EnabledMedia));
        if (enabledMedia.Any(kind => !preview.OptionalMedia.Contains(kind, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("replay.media_not_offered", "F-INFO", "Enabled capture media must be offered in the reviewed capture preview.");
        }

        var now = DateTimeOffset.UtcNow;
        var capture = new ReplayCaptureState
        {
            CaptureId = $"replay-capture-{Guid.NewGuid():N}",
            PreviewId = preview.PreviewId,
            Destination = preview.Destination,
            State = "Recording",
            StartedAt = now,
            StartedByPrincipalId = ctx.Principal.PrincipalId,
            StartedByKind = ctx.Principal.Kind,
            Sources = preview.Sources.Select(item => item.Source).ToList(),
            Media = OptionalMediaKinds.Select(kind => new ReplayMediaTrack(
                kind,
                Enabled: preview.OptionalMedia.Contains(kind, StringComparer.Ordinal) && enabledMedia.Contains(kind, StringComparer.Ordinal),
                OptInRequired: true,
                Status: preview.OptionalMedia.Contains(kind, StringComparer.Ordinal)
                    ? enabledMedia.Contains(kind, StringComparer.Ordinal) ? "enabled-opt-in" : "off-no-media"
                    : "unavailable")).ToList()
        };
        foreach (var item in preview.Sources)
        {
            var track = new ReplaySourceTrackState
            {
                Source = item.Source,
                BaseRevision = item.Source.Revision,
                AttachedAt = now,
                Complete = true
            };
            capture.Tracks.Add(track);
            var sequence = ++capture.NextSequence;
            capture.Events.Add(new ReplayRecordingEvent(
                $"replay-event-{Guid.NewGuid():N}",
                capture.CaptureId,
                sequence,
                ReplayEventKind.CaptureStarted,
                item.Source,
                item.Source.Revision,
                null,
                V10Hash(item.Content),
                item.Content,
                "Capture started",
                false,
                Classification.Private,
                now,
                ctx.Principal,
                false,
                true));
            track.EventCount++;
            capture.Checkpoints.Add(new ReplayCheckpoint($"replay-checkpoint-{Guid.NewGuid():N}", capture.CaptureId, sequence, item.Source, item.Source.Revision, now, true));
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Captures[capture.CaptureId] = capture;
                state.Previews.Remove(preview.PreviewId);
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.capture_started", ctx, capture.Sources[0], "allowed", ct).ConfigureAwait(false);
            return ToContract(capture);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayCapture> AddSourceAsync(string captureId, ResourceRef source, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        ValidateResource(source, nameof(source));
        source = source.WithoutRevision();
        var allowed = await IsAllowedAsync(source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            throw V10Guard.Denied("replay.source_access_denied", "F-INFO", "The source is not available for capture.", ctx.TraceId);
        }

        var resolved = await _resources.ResolveAsync(source, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.Unavailable("replay.source_unavailable", "F-INFO", "The source is unavailable for capture.", ctx.TraceId);
        }

        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                if (capture.State != "Recording")
                {
                    throw V10Guard.Conflict("replay.capture_not_recording", "F-INFO", "Sources can be added only while capture is recording.", ctx.TraceId);
                }

                if (capture.Tracks.Any(track => track.DetachedAt is null && track.Source.IdentityKey == source.IdentityKey))
                {
                    throw V10Guard.Conflict("replay.source_already_attached", "F-INFO", "The source is already attached to this capture.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var currentRef = resolved.Resource.Ref;
                var track = new ReplaySourceTrackState
                {
                    Source = source,
                    BaseRevision = currentRef.Revision,
                    AttachedAt = now,
                    Complete = true
                };
                capture.Tracks.Add(track);
                capture.Sources.Add(source);
                var eventContent = resolved.Resource.Content ?? string.Empty;
                AppendEvent(capture, ReplayEventKind.SourceAttached, source, currentRef.Revision, null, eventContent, eventContent, "Source added to capture", false, Classification.Private, false, true, ctx.Principal, now);
                track.EventCount++;
                capture.Checkpoints.Add(new ReplayCheckpoint($"replay-checkpoint-{Guid.NewGuid():N}", capture.CaptureId, capture.NextSequence, source, currentRef.Revision, now, true));
                return capture;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.source_added", ctx, source, "allowed", ct).ConfigureAwait(false);
            return ToContract(result);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayCapture> RemoveSourceAsync(string captureId, string sourceIdentityKey, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(sourceIdentityKey, nameof(sourceIdentityKey));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                if (capture.State != "Recording")
                {
                    throw V10Guard.Conflict("replay.capture_not_recording", "F-INFO", "Sources can be removed only while capture is recording.", ctx.TraceId);
                }

                var track = capture.Tracks.FirstOrDefault(item => item.DetachedAt is null && item.Source.IdentityKey == sourceIdentityKey);
                if (track is null)
                {
                    throw V10Guard.NotFound("replay.source_track_not_found", "F-INFO", "The source track is not attached to this capture.");
                }

                var now = DateTimeOffset.UtcNow;
                track.DetachedAt = now;
                AppendEvent(capture, ReplayEventKind.SourceDetached, track.Source, track.BaseRevision, null, null, null, "Source removed from capture; time boundary recorded", false, Classification.Private, false, true, ctx.Principal, now);
                track.EventCount++;
                capture.Sources.RemoveAll(source => source.IdentityKey == sourceIdentityKey);
                return capture;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.source_removed", ctx, result.Sources.Count > 0 ? result.Sources[0] : new ResourceRef(captureId, "replay", "capture"), "allowed", ct).ConfigureAwait(false);
            return ToContract(result);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayCapture> ControlCaptureAsync(string captureId, ReplayControlAction action, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                var now = DateTimeOffset.UtcNow;
                switch (action)
                {
                    case ReplayControlAction.Pause:
                        if (capture.State != "Recording")
                        {
                            throw V10Guard.Conflict("replay.capture_not_recording", "F-INFO", "Only a recording capture can be paused.", ctx.TraceId);
                        }

                        capture.State = "Paused";
                        AppendStateEvent(capture, "Capture paused; retained checkpoints remain available.", ctx.Principal, now);
                        break;
                    case ReplayControlAction.Resume:
                        if (capture.State != "Paused")
                        {
                            throw V10Guard.Conflict("replay.capture_not_paused", "F-INFO", "Only a paused capture can be resumed.", ctx.TraceId);
                        }

                        capture.State = "Recording";
                        AppendStateEvent(capture, "Capture resumed", ctx.Principal, now);
                        break;
                    case ReplayControlAction.Finalise:
                        if (capture.State is not ("Recording" or "Paused"))
                        {
                            throw V10Guard.Conflict("replay.capture_not_finalisable", "F-INFO", "Only an active or paused capture can be finalised.", ctx.TraceId);
                        }

                        capture.State = "Finalising";
                        AppendStateEvent(capture, "Capture finalisation started", ctx.Principal, now);
                        var incomplete = capture.Tracks.Any(track => !track.Complete || track.Limit is not null);
                        capture.State = incomplete ? "Incomplete" : "Ready";
                        capture.FinalisedAt = now;
                        AppendStateEvent(capture, incomplete ? "Capture finalised as incomplete with retained checkpoints" : "Capture finalised as ready", ctx.Principal, now);
                        break;
                    case ReplayControlAction.Interrupt:
                        if (capture.State is "Ready" or "Incomplete")
                        {
                            throw V10Guard.Conflict("replay.capture_already_finalised", "F-INFO", "The capture already has a final state.", ctx.TraceId);
                        }

                        capture.State = "Incomplete";
                        capture.FinalisedAt = now;
                        foreach (var track in capture.Tracks.Where(track => track.DetachedAt is null || !track.Complete))
                        {
                            track.Complete = false;
                            track.Limit = "Interrupted finalisation retained recoverable events and checkpoints; the interval after the last checkpoint is unretained.";
                            AppendEvent(capture, ReplayEventKind.Gap, track.Source, track.BaseRevision, null, null, null, track.Limit, false, Classification.Private, false, true, ctx.Principal, now);
                            track.EventCount++;
                            capture.Checkpoints.Add(new ReplayCheckpoint($"replay-checkpoint-{Guid.NewGuid():N}", capture.CaptureId, capture.NextSequence, track.Source, track.BaseRevision, now, false, track.Limit));
                        }

                        AppendStateEvent(capture, "Capture interrupted; incomplete record retained with checkpoints and gaps", ctx.Principal, now);
                        break;
                    default:
                        throw V10Guard.Validation("replay.control_action_invalid", "F-INFO", "The requested capture control action is not supported.");
                }

                return capture;
            }, ct).ConfigureAwait(false);
            var auditTarget = result.Sources.Count > 0 ? result.Sources[0] : new ResourceRef(captureId, "replay", "capture");
            await AuditAsync($"replay.capture_{action.ToString().ToLowerInvariant()}", ctx, auditTarget, result.State.ToLowerInvariant(), ct).ConfigureAwait(false);
            return ToContract(result);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayRecordingEvent> RecordEventAsync(string captureId, ReplayEventInput input, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.NotNull(input, nameof(input));
        V10Guard.NotNull(input.Resource, nameof(input.Resource));
        V10Guard.Required(input.Summary, nameof(input.Summary));
        if (input.Kind is not (ReplayEventKind.Annotation or ReplayEventKind.ExternalEffect))
        {
            throw V10Guard.Validation("replay.manual_event_kind_invalid", "F-INFO", "Manual replay events may be annotations or recorded external effects only.");
        }

        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        var allowed = await IsAllowedAsync(input.Resource, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _state.MutateAsync(state =>
                {
                    var capture = RequireCapture(state, captureId, ctx);
                    var track = capture.Tracks.FirstOrDefault(item => item.DetachedAt is null && item.Source.IdentityKey == input.Resource.IdentityKey);
                    if (track is not null && capture.State is "Recording" or "Paused")
                    {
                        var now = DateTimeOffset.UtcNow;
                        track.Complete = false;
                        track.Limit = "Source permission changed; future protected capture stopped at this boundary.";
                        AppendEvent(capture, ReplayEventKind.Gap, track.Source, track.BaseRevision, null, null, null, track.Limit, false, Classification.Private, false, true, ctx.Principal, now);
                        track.EventCount++;
                        capture.Checkpoints.Add(new ReplayCheckpoint($"replay-checkpoint-{Guid.NewGuid():N}", capture.CaptureId, capture.NextSequence, track.Source, track.BaseRevision, now, false, track.Limit));
                    }

                    return true;
                }, ct).ConfigureAwait(false);
                await AuditAsync("replay.capture_protected_limit", ctx, input.Resource, "denied", ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }

            throw V10Guard.Denied("replay.capture_source_denied", "F-INFO", "Source permission is not available for protected capture.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var recorded = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                if (capture.State != "Recording")
                {
                    throw V10Guard.Conflict("replay.capture_not_recording", "F-INFO", "New events can be recorded only while capture is recording.", ctx.TraceId);
                }

                var track = capture.Tracks.FirstOrDefault(item => item.DetachedAt is null && item.Source.IdentityKey == input.Resource.IdentityKey);
                if (track is null)
                {
                    throw V10Guard.Validation("replay.source_not_selected", "F-INFO", "The event resource is not an attached source track in this capture.");
                }

                var now = DateTimeOffset.UtcNow;
                var redact = input.Classification == Classification.Secret;
                var content = redact ? null : input.Content;
                var summary = redact ? "Recorded event (secret payload redacted)" : input.Summary.Trim();
                var external = input.Kind == ReplayEventKind.ExternalEffect || input.ExternalEffect;
                var recorded = AppendEvent(
                    capture,
                    input.Kind == ReplayEventKind.ExternalEffect || input.ExternalEffect ? ReplayEventKind.ExternalEffect : ReplayEventKind.Annotation,
                    track.Source,
                    input.Revision ?? track.BaseRevision,
                    null,
                    content,
                    content is null ? null : V10Hash(content),
                    summary,
                    external,
                    input.Classification,
                    redact,
                    input.IncludedInShare,
                    ctx.Principal,
                    now);
                track.EventCount++;
                return recorded;
            }, ct).ConfigureAwait(false);
            await AuditAsync(recorded.IsExternalEffect ? "replay.external_effect_recorded" : "replay.annotation_recorded", ctx, recorded.Resource, "allowed", ct).ConfigureAwait(false);
            return recorded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayView> InspectAsync(string captureId, long? toSequence, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        var capture = await _state.ReadAsync(state => state.Captures.TryGetValue(captureId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (capture is null || capture.Deleted)
        {
            throw V10Guard.NotFound("replay.capture_not_found", "F-INFO", "The requested Replay record is not available.");
        }

        await RequireViewAsync(capture, ctx, ct).ConfigureAwait(false);
        return await BuildViewAsync(capture, toSequence, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ReplayView> ReconstructAsync(string captureId, long toSequence, RequestContext ctx, CancellationToken ct = default)
    {
        var view = await InspectAsync(captureId, toSequence, ctx, ct).ConfigureAwait(false);
        await AuditAsync("replay.reconstructed", ctx, new ResourceRef(captureId, "replay", "capture"), "read-only", ct).ConfigureAwait(false);
        return view;
    }

    public async Task<IReadOnlyList<ReplayCapture>> ListCapturesAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var captures = await _state.ReadAsync(state => state.Captures.Values.Where(item => !item.Deleted).OrderByDescending(item => item.StartedAt).ToArray(), ct).ConfigureAwait(false);
        var visible = new List<ReplayCapture>();
        foreach (var capture in captures)
        {
            if (await CanViewAsync(capture, ctx, ct).ConfigureAwait(false))
            {
                visible.Add(ToContract(capture));
            }
        }

        return visible;
    }

    public async Task<ReplayDeletionReceipt> DeleteCaptureAsync(string captureId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                var sources = capture.Tracks.Select(track => track.Source.IdentityKey).Distinct(StringComparer.Ordinal).ToArray();
                var deletedAssets = new List<string> { $"{capture.CaptureId}/events:{capture.Events.Count}", $"{capture.CaptureId}/checkpoints:{capture.Checkpoints.Count}" };
                capture.Deleted = true;
                capture.State = "Deleted";
                return new ReplayDeletionReceipt(
                    $"replay-delete-{Guid.NewGuid():N}",
                    captureId,
                    DateTimeOffset.UtcNow,
                    SourceArtifactsPreserved: true,
                    deletedAssets,
                    sources);
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.capture_deleted", ctx, new ResourceRef(captureId, "replay", "capture"), "source-artifacts-preserved", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayCapture> FailCaptureAsync(string captureId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(reason, nameof(reason));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var failed = await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                if (capture.State is "Ready" or "Incomplete" or "Error")
                {
                    throw V10Guard.Conflict("replay.capture_already_finalised", "F-INFO", "The capture already has a final or error state.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                capture.State = "Error";
                capture.FinalisedAt = now;
                AppendStateEvent(capture, "Capture error: " + reason.Trim(), ctx.Principal, now);
                return capture;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.capture_error", ctx, new ResourceRef(captureId, "replay", "capture"), "error", ct).ConfigureAwait(false);
            return ToContract(failed);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReplayIncludedMaterial> ReviewIncludedMaterialAsync(string captureId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        var capture = await ReadCaptureAsync(captureId, ct).ConfigureAwait(false);
        await RequireViewAsync(capture, ctx, ct).ConfigureAwait(false);
        return await BuildIncludedMaterialAsync(capture, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ReplayIncludedMaterial> SetEventIncludedAsync(string captureId, string eventId, bool included, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(eventId, nameof(eventId));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                var capture = RequireCapture(state, captureId, ctx);
                var index = capture.Events.FindIndex(item => string.Equals(item.EventId, eventId, StringComparison.Ordinal));
                if (index < 0)
                {
                    throw V10Guard.NotFound("replay.event_not_found", "F-INFO", "The recorded Replay event is not present in this capture.");
                }

                capture.Events[index] = capture.Events[index] with { IncludedInShare = included };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        var capture = await ReadCaptureAsync(captureId, ct).ConfigureAwait(false);
        await AuditAsync(included ? "replay.event_included" : "replay.event_excluded", ctx, new ResourceRef(captureId, "replay", "capture"), "allowed", ct).ConfigureAwait(false);
        return await BuildIncludedMaterialAsync(capture, ctx, ct).ConfigureAwait(false);
    }

    public async Task<ReplaySharePreview> PreviewShareAsync(string captureId, string deliveryMode, long? toSequence, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(deliveryMode, nameof(deliveryMode));
        var normalizedMode = deliveryMode.Trim().ToLowerInvariant().Replace('_', '-');
        if (normalizedMode is not ("snapshot" or "live-reference"))
        {
            throw V10Guard.Validation("replay.share_mode_invalid", "F-INFO", "Replay sharing must state whether recipients receive a snapshot or a live reference.");
        }

        var capture = await ReadCaptureAsync(captureId, ct).ConfigureAwait(false);
        await RequireViewAsync(capture, ctx, ct).ConfigureAwait(false);
        var view = await BuildViewAsync(capture, toSequence, ctx, ct).ConfigureAwait(false);
        var included = view.Events.Where(item => item.IncludedInShare).ToArray();
        var excluded = view.Events.Where(item => !item.IncludedInShare).ToArray();
        var redacted = view.Events.Where(item => item.Redacted).Select(item => item.EventId).ToArray();
        var permissions = normalizedMode == "snapshot"
            ? new[] { "captured-material.read" }
            : new[] { "captured-material.read", "resource.read" };
        var limitations = new List<string>();
        if (normalizedMode == "snapshot")
        {
            limitations.Add("Recipients receive retained captured content; live original sources are not opened by this share scope.");
        }
        else
        {
            limitations.Add("Recipients receive a live reference; current source permissions are rechecked separately from captured-material access.");
        }

        if (excluded.Length > 0)
        {
            limitations.Add("Excluded events are outside the shared Replay scope; the original source change remains intact.");
        }

        if (redacted.Length > 0)
        {
            limitations.Add("Redacted content and dependent previews, thumbnails, transcripts and searchable material are excluded from the shared scope.");
        }

        limitations.Add("Hiding or excluding a timeline event is not permanent removal from the original source.");
        var preview = new ReplaySharePreview(
            $"replay-share-{Guid.NewGuid():N}",
            captureId,
            view.Events.Select(item => item.Sequence).DefaultIfEmpty(0).Max(),
            normalizedMode,
            included,
            excluded,
            redacted,
            permissions,
            limitations,
            DateTimeOffset.UtcNow);
        await AuditAsync("replay.share_previewed", ctx, new ResourceRef(captureId, "replay", "capture"), normalizedMode, ct).ConfigureAwait(false);
        return preview;
    }

    public async Task<ReplayAgentContext> BuildAgentContextAsync(string captureId, long toSequence, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        var capture = await ReadCaptureAsync(captureId, ct).ConfigureAwait(false);
        await RequireViewAsync(capture, ctx, ct).ConfigureAwait(false);
        var view = await BuildViewAsync(capture, toSequence, ctx, ct).ConfigureAwait(false);
        var citations = view.Events.Where(item => item.IncludedInShare && item.Sequence <= toSequence &&
            item.Kind is ReplayEventKind.Annotation or ReplayEventKind.ExternalEffect or ReplayEventKind.ResourceCommitted or ReplayEventKind.ResourceRestored or ReplayEventKind.ResourceCreated).ToArray();
        var gaps = view.Events.Where(item => item.Kind == ReplayEventKind.Gap).Select(item => $"{item.Sequence}: {item.Summary}").ToList();
        gaps.AddRange(view.Reconstructed.Where(item => !item.Complete && item.Gap is not null).Select(item => $"{item.Resource.IdentityKey}: {item.Gap}"));
        var limitations = new List<string>
        {
            "The contextual Agent must cite this captured revision and associated included tracks; current original content is never substituted.",
            "No hidden current-file link bypasses captured or current source permissions.",
            "Agent answers are read-only with respect to the Replay recording."
        };
        if (view.State is "Incomplete" or "Error")
        {
            limitations.Add("Replay material is incomplete; named gaps are not inferred or filled from the current original.");
        }

        var context = new ReplayAgentContext(
            capture.CaptureId,
            Math.Min(toSequence, capture.NextSequence),
            view.State,
            view.Reconstructed,
            citations,
            gaps.Distinct(StringComparer.Ordinal).ToArray(),
            limitations,
            UsesCurrentOriginal: false,
            DateTimeOffset.UtcNow);
        await AuditAsync("replay.agent_context_built", ctx, new ResourceRef(captureId, "replay", "capture"), "read-only", ct).ConfigureAwait(false);
        return context;
    }

    public async Task<ReplayContinuationPreview> PreviewContinuationAsync(string captureId, long toSequence, string destination, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(captureId, nameof(captureId));
        V10Guard.Required(destination, nameof(destination));
        await RequireControlAsync(captureId, ctx, ct).ConfigureAwait(false);
        var capture = await ReadCaptureAsync(captureId, ct).ConfigureAwait(false);
        var view = await BuildViewAsync(capture, toSequence, ctx, ct).ConfigureAwait(false);
        var usable = view.Reconstructed.Where(item => item.Complete && item.Content is not null).ToArray();
        if (usable.Length == 0)
        {
            throw V10Guard.Conflict("replay.continuation_incomplete", "F-INFO", "No complete captured state is available at this checkpoint for an independent continuation.", ctx.TraceId);
        }

        var dependencies = usable.Select(item => item.Resource.WithoutRevision()).DistinctBy(item => item.IdentityKey).ToArray();
        var now = DateTimeOffset.UtcNow;
        var preview = new ReplayContinuationPreviewState
        {
            PreviewId = $"replay-continuation-{Guid.NewGuid():N}",
            CaptureId = captureId,
            Sequence = Math.Min(toSequence, capture.NextSequence),
            Destination = destination.Trim(),
            StartedByPrincipalId = ctx.Principal.PrincipalId,
            Dependencies = dependencies.ToList(),
            CapturedState = usable.ToList(),
            ExpiresAt = now.AddMinutes(10)
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Continuations[preview.PreviewId] = preview;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.continuation_previewed", ctx, new ResourceRef(captureId, "replay", "capture"), "allowed", ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new ReplayContinuationPreview(preview.PreviewId, preview.CaptureId, preview.Sequence, preview.Destination, dependencies, usable, preview.ExpiresAt);
    }

    public async Task<ReplayContinuationReceipt> ConfirmContinuationAsync(string previewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(previewId, nameof(previewId));
        var preview = await _state.ReadAsync(state => state.Continuations.TryGetValue(previewId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (preview is null || preview.StartedByPrincipalId != ctx.Principal.PrincipalId)
        {
            throw V10Guard.NotFound("replay.continuation_not_found", "F-INFO", "The requested continuation preview is not available.");
        }

        if (preview.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw V10Guard.Conflict("replay.continuation_expired", "F-INFO", "The continuation preview expired; preview the destination again.", ctx.TraceId);
        }

        var state = preview.CapturedState.FirstOrDefault(item => item.Complete && item.Content is not null)
            ?? throw V10Guard.Conflict("replay.continuation_incomplete", "F-INFO", "The continuation has no complete captured state to copy.", ctx.TraceId);
        var createdRef = new ResourceRef($"replay-copy-{Guid.NewGuid():N}", ctx.Principal.PrincipalId, "document");
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["replay.sourceCaptureId"] = preview.CaptureId,
            ["replay.sourceRevision"] = state.Revision ?? "",
            ["replay.destination"] = preview.Destination
        };
        var created = await _resources.RegisterAsync(
            new RegisterResourceRequest(createdRef, "Replay continuation — " + state.Resource.Type, "document", "1.0.0", "document", Classification.Private, state.Content, null, metadata),
            ctx,
            ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(stored =>
            {
                stored.Continuations.Remove(previewId);
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("replay.continuation_confirmed", ctx, created.Ref, "independent-copy", ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return new ReplayContinuationReceipt(
            $"replay-continuation-receipt-{Guid.NewGuid():N}",
            previewId,
            created.Ref,
            preview.Dependencies.ToArray(),
            OriginalsUnchanged: true,
            DateTimeOffset.UtcNow);
    }

    private async Task<ReplayIncludedMaterial> BuildIncludedMaterialAsync(ReplayCaptureState capture, RequestContext ctx, CancellationToken ct)
    {
        var view = await BuildViewAsync(capture, null, ctx, ct).ConfigureAwait(false);
        var excluded = view.Events.Where(item => !item.IncludedInShare).ToArray();
        var limitations = new List<string>();
        if (excluded.Length > 0)
        {
            limitations.Add("Excluded events change only the shared Replay scope; the original source and its change remain intact.");
        }

        if (view.Events.Any(item => item.Redacted))
        {
            limitations.Add("Redacted events keep their payload unavailable in the shared material.");
        }

        if (view.State is "Incomplete" or "Error")
        {
            limitations.Add("Replay material is incomplete; named source gaps remain explicit.");
        }

        return new ReplayIncludedMaterial(
            capture.CaptureId,
            view.State,
            view.SourceTracks,
            view.Events,
            excluded,
            view.Media,
            view.Checkpoints,
            excluded.Select(item => $"{item.Sequence}: {item.Summary}").ToArray(),
            limitations,
            DateTimeOffset.UtcNow);
    }

    private async Task<ReplayCaptureState> ReadCaptureAsync(string captureId, CancellationToken ct)
    {
        var capture = await _state.ReadAsync(state => state.Captures.TryGetValue(captureId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (capture is null || capture.Deleted)
        {
            throw V10Guard.NotFound("replay.capture_not_found", "F-INFO", "The requested Replay record is not available.");
        }

        return capture;
    }

    public async Task ObserveCommitAsync(ResourceCommitObservation observation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.NotNull(observation, nameof(observation));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                foreach (var capture in state.Captures.Values.Where(item => !item.Deleted && item.State == "Recording"))
                {
                    var track = capture.Tracks.FirstOrDefault(item => item.DetachedAt is null && item.Source.IdentityKey == observation.Resource.IdentityKey);
                    if (track is null)
                    {
                        continue;
                    }

                    var kind = observation.Created
                        ? ReplayEventKind.ResourceCreated
                        : observation.Message.StartsWith("Restore revision ", StringComparison.Ordinal)
                            ? ReplayEventKind.ResourceRestored
                            : ReplayEventKind.ResourceCommitted;
                    var redact = observation.Classification == Classification.Secret;
                    var content = redact ? null : observation.Content;
                    var summary = redact ? "Resource revision captured (content redacted by classification)" : observation.Message;
                    var parent = observation.ParentRevision;
                    AppendEvent(
                        capture,
                        kind,
                        observation.Resource,
                        observation.Revision,
                        parent,
                        content,
                        content is null ? null : observation.ContentHash,
                        summary,
                        false,
                        observation.Classification,
                        redact,
                        true,
                        observation.Actor,
                        observation.At);
                    track.EventCount++;
                    capture.Checkpoints.Add(new ReplayCheckpoint(
                        $"replay-checkpoint-{Guid.NewGuid():N}",
                        capture.CaptureId,
                        capture.NextSequence,
                        observation.Resource,
                        observation.Revision,
                        observation.At,
                        !redact && content is not null,
                        redact ? "Content redacted by classification." : content is null ? "No retained content at this checkpoint." : null));
                }

                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ObserveLifecycleAsync(ResourceLifecycleObservation observation, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.NotNull(observation, nameof(observation));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                foreach (var capture in state.Captures.Values.Where(item => !item.Deleted && item.State == "Recording"))
                {
                    var track = capture.Tracks.FirstOrDefault(item => item.DetachedAt is null && item.Source.IdentityKey == observation.Resource.IdentityKey);
                    if (track is null)
                    {
                        continue;
                    }

                    var summary = observation.Lifecycle == "deleted"
                        ? "Source lifecycle changed to deleted; retained captured material remains independent of the source"
                        : $"Source lifecycle changed to {observation.Lifecycle}";
                    AppendEvent(capture, ReplayEventKind.ResourceLifecycleChanged, observation.Resource, track.BaseRevision, null, null, null, summary, false, Classification.Private, false, true, observation.Actor, observation.At);
                    track.EventCount++;
                }

                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ReplayView> BuildViewAsync(ReplayCaptureState capture, long? toSequence, RequestContext ctx, CancellationToken ct)
    {
        var limit = toSequence is { } requested
            ? Math.Clamp(requested, 0, capture.NextSequence)
            : capture.NextSequence;
        var events = capture.Events.Where(item => item.Sequence <= limit).OrderBy(item => item.Sequence).ToArray();
        var checkpoints = capture.Checkpoints.Where(item => item.Sequence <= limit).OrderBy(item => item.Sequence).ToArray();
        var trackViews = new List<ReplaySourceTrack>();
        foreach (var track in capture.Tracks)
        {
            var sourceEvents = events.Where(item => item.Resource.IdentityKey == track.Source.IdentityKey).ToArray();
            DateTimeOffset? detached = track.DetachedAt;
            var detachEvent = sourceEvents.LastOrDefault(item => item.Kind == ReplayEventKind.SourceDetached);
            if (detachEvent is not null)
            {
                detached = detachEvent.CapturedAt;
            }
            else if (track.DetachedAt is not null && toSequence is not null)
            {
                detached = null;
            }

            trackViews.Add(track.ToContract() with
            {
                EventCount = sourceEvents.LongLength,
                DetachedAt = detached
            });
        }

        var reconstructed = new List<ReplayReconstructedSource>();
        foreach (var track in capture.Tracks)
        {
            var sourceEvents = events.Where(item => item.Resource.IdentityKey == track.Source.IdentityKey).ToArray();
            var gaps = sourceEvents.Where(item => item.Kind == ReplayEventKind.Gap).ToArray();
            var snapshots = sourceEvents.Where(item => item.Kind is ReplayEventKind.CaptureStarted or ReplayEventKind.ResourceCreated or ReplayEventKind.ResourceCommitted or ReplayEventKind.ResourceRestored or ReplayEventKind.SourceAttached).ToArray();
            var snapshot = snapshots.LastOrDefault();
            if (snapshot is null)
            {
                reconstructed.Add(new ReplayReconstructedSource(track.Source, null, null, false, "No retained content at this checkpoint."));
                continue;
            }

            var gap = gaps.LastOrDefault();
            var complete = snapshot.Content is not null && !snapshot.Redacted && gap is null;
            var gapMessage = snapshot.Redacted
                ? "Content redacted by classification."
                : snapshot.Content is null
                    ? "No retained content at this revision."
                    : gap?.Summary;
            reconstructed.Add(new ReplayReconstructedSource(track.Source, snapshot.Revision, snapshot.Content, complete, gapMessage));
        }

        var external = events.Where(item => item.IsExternalEffect).Select(item => $"{item.Sequence}:{item.Summary}").ToArray();
        var currentAccess = new List<ReplaySourceAccess>();
        var capturedAccess = await CanViewAsync(capture, ctx, ct).ConfigureAwait(false);
        foreach (var source in capture.Sources.DistinctBy(item => item.IdentityKey))
        {
            var current = await IsAllowedAsync(source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
            currentAccess.Add(new ReplaySourceAccess(
                source,
                capturedAccess,
                current,
                current
                    ? "Captured material and current source read access are both available; viewing history does not grant source edit rights."
                    : "Captured material remains available for this record; current source access is denied and is not bypassed."));
        }

        return new ReplayView(
            capture.CaptureId,
            capture.State,
            capture.Destination,
            capture.StartedAt,
            capture.FinalisedAt,
            trackViews,
            capture.Media.ToArray(),
            checkpoints,
            events,
            reconstructed,
            external,
            SideEffectsRepeated: false,
            currentAccess,
            DateTimeOffset.UtcNow);
    }

    private async Task RequireViewAsync(ReplayCaptureState capture, RequestContext ctx, CancellationToken ct)
    {
        if (await CanViewAsync(capture, ctx, ct).ConfigureAwait(false))
        {
            return;
        }

        throw V10Guard.NotFound("replay.capture_not_found", "F-INFO", "The requested Replay record is not available.");
    }

    private async Task<bool> CanViewAsync(ReplayCaptureState capture, RequestContext ctx, CancellationToken ct)
    {
        if (string.Equals(capture.StartedByPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var source in capture.Sources)
        {
            if (!await IsAllowedAsync(source, "resource.read", "read", EffectClass.LocalRead, ctx, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return capture.Sources.Count > 0;
    }

    private async Task RequireControlAsync(string captureId, RequestContext ctx, CancellationToken ct)
    {
        var capture = await _state.ReadAsync(state => state.Captures.TryGetValue(captureId, out var found) && !found.Deleted ? found : null, ct).ConfigureAwait(false);
        if (capture is null)
        {
            throw V10Guard.NotFound("replay.capture_not_found", "F-INFO", "The requested Replay record is not available.");
        }

        if (string.Equals(capture.StartedByPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return;
        }

        if (capture.Sources.Count == 0)
        {
            throw V10Guard.Denied("replay.capture_control_denied", "F-INFO", "The principal is not authorised to control this capture.", ctx.TraceId);
        }

        foreach (var source in capture.Sources)
        {
            if (!await IsAllowedAsync(source, "resource.write", "write", EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false))
            {
                throw V10Guard.Denied("replay.capture_control_denied", "F-INFO", "The principal is not authorised to control this capture.", ctx.TraceId);
            }
        }
    }

    private static ReplayCaptureState RequireCapture(ReplayStore state, string captureId, RequestContext ctx)
    {
        if (!state.Captures.TryGetValue(captureId, out var capture) || capture.Deleted)
        {
            throw V10Guard.NotFound("replay.capture_not_found", "F-INFO", "The requested Replay record is not available.");
        }

        return capture;
    }

    private static ReplayRecordingEvent AppendEvent(
        ReplayCaptureState capture,
        ReplayEventKind kind,
        ResourceRef resource,
        string? revision,
        string? parentRevision,
        string? content,
        string? contentHash,
        string? summary,
        bool externalEffect,
        Classification classification,
        bool redacted,
        bool includedInShare,
        PrincipalRef actor,
        DateTimeOffset at)
    {
        var sequence = ++capture.NextSequence;
        var recorded = new ReplayRecordingEvent(
            $"replay-event-{Guid.NewGuid():N}",
            capture.CaptureId,
            sequence,
            kind,
            resource,
            revision,
            parentRevision,
            contentHash,
            content,
            summary,
            externalEffect,
            classification,
            at,
            actor,
            redacted,
            includedInShare);
        capture.Events.Add(recorded);
        return recorded;
    }

    private static void AppendStateEvent(ReplayCaptureState capture, string summary, PrincipalRef actor, DateTimeOffset at)
    {
        var source = capture.Sources.FirstOrDefault() ?? capture.Tracks.FirstOrDefault()?.Source ?? new ResourceRef(capture.CaptureId, "replay", "capture");
        AppendEvent(capture, ReplayEventKind.CaptureStateChanged, source, null, null, null, null, summary, false, Classification.Private, false, true, actor, at);
    }

    private static ReplayCapture ToContract(ReplayCaptureState capture) =>
        new(
            capture.CaptureId,
            capture.PreviewId,
            capture.Sources.ToArray(),
            capture.Destination,
            capture.State,
            capture.StartedAt,
            capture.FinalisedAt,
            capture.Media.ToArray(),
            new PrincipalRef(capture.StartedByPrincipalId, capture.StartedByKind));

    private static IReadOnlyList<string> AvailableSemanticEvents() =>
    [
        "resource-created",
        "resource-committed",
        "resource-restored",
        "resource-lifecycle-changed",
        "annotation",
        "external-effect"
    ];

    private static string[] NormalizeMedia(IReadOnlyList<string> media, string name)
    {
        V10Guard.NotNull(media, name);
        var normalized = media.Select(item => V10Guard.Required(item, name).ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (normalized.Any(kind => !OptionalMediaKinds.Contains(kind, StringComparer.Ordinal)))
        {
            throw V10Guard.Validation("replay.media_invalid", "F-INFO", "Capture media must be microphone, camera or screen.");
        }

        return normalized;
    }

    private static void ValidateResource(ResourceRef resource, string name)
    {
        V10Guard.NotNull(resource, name);
        V10Guard.Required(resource.ResourceId, nameof(resource.ResourceId));
        V10Guard.Required(resource.Owner, nameof(resource.Owner));
        V10Guard.Required(resource.Type, nameof(resource.Type));
    }

    private async Task<bool> IsAllowedAsync(ResourceRef resource, string capability, string scope, EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, [scope], effect),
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

    private static string V10Hash(string content) => V10Hashing.Sha256(content);

    private sealed class ReplayStore
    {
        public Dictionary<string, ReplayPreviewState> Previews { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ReplayCaptureState> Captures { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ReplayContinuationPreviewState> Continuations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class ReplayContinuationPreviewState
    {
        public string PreviewId { get; set; } = "";
        public string CaptureId { get; set; } = "";
        public long Sequence { get; set; }
        public string Destination { get; set; } = "";
        public string StartedByPrincipalId { get; set; } = "";
        public List<ResourceRef> Dependencies { get; set; } = [];
        public List<ReplayReconstructedSource> CapturedState { get; set; } = [];
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class ReplayPreviewState
    {
        public string PreviewId { get; set; } = "";
        public List<ReplayPreviewSource> Sources { get; set; } = [];
        public string Destination { get; set; } = "";
        public List<string> OptionalMedia { get; set; } = [];
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class ReplayPreviewSource
    {
        public ResourceRef Source { get; set; } = new("", "", "");
        public string Content { get; set; } = "";
    }

    private sealed class ReplayCaptureState
    {
        public string CaptureId { get; set; } = "";
        public string PreviewId { get; set; } = "";
        public string Destination { get; set; } = "";
        public string State { get; set; } = "";
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? FinalisedAt { get; set; }
        public string StartedByPrincipalId { get; set; } = "";
        public PrincipalKind StartedByKind { get; set; }
        public List<ResourceRef> Sources { get; set; } = [];
        public List<ReplaySourceTrackState> Tracks { get; set; } = [];
        public List<ReplayMediaTrack> Media { get; set; } = [];
        public List<ReplayRecordingEvent> Events { get; set; } = [];
        public List<ReplayCheckpoint> Checkpoints { get; set; } = [];
        public long NextSequence { get; set; }
        public bool Deleted { get; set; }
    }

    private sealed class ReplaySourceTrackState
    {
        public ResourceRef Source { get; set; } = new("", "", "");
        public string? BaseRevision { get; set; }
        public long EventCount { get; set; }
        public DateTimeOffset AttachedAt { get; set; }
        public DateTimeOffset? DetachedAt { get; set; }
        public bool Complete { get; set; } = true;
        public string? Limit { get; set; }

        public ReplaySourceTrack ToContract() => new(Source, BaseRevision, EventCount, AttachedAt, DetachedAt, Complete, Limit);
    }
}
