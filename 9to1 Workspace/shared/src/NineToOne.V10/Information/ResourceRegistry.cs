using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>
/// One authoritative resource identity, revision, lifecycle and index-state registry.
/// Every resolve and commit is permission-checked before disclosure; denied resources never leak their title.
/// </summary>
public sealed class ResourceRegistry : IResourceRegistry
{
    private readonly JsonState<RegistryState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IRetentionGuard _retention;
    private readonly IProvenanceService _provenance;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReplayResourceObserver? _replayObserver;

    public ResourceRegistry(
        string rootDirectory,
        IPermissionAuthority permissions,
        IRetentionGuard retention,
        IProvenanceService provenance,
        IAuditService audit,
        IReplayResourceObserver? replayObserver = null)
    {
        _state = new JsonState<RegistryState>(rootDirectory, "info.resources");
        _permissions = permissions;
        _retention = retention;
        _provenance = provenance;
        _audit = audit;
        _replayObserver = replayObserver;
    }

    public void AttachReplayObserver(IReplayResourceObserver observer)
    {
        V10Guard.NotNull(observer, nameof(observer));
        _replayObserver = observer;
    }

    public async Task<ResourceTypeDescriptor> RegisterTypeAsync(ResourceTypeDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        V10Guard.Required(descriptor.Type, nameof(descriptor.Type));
        V10Guard.Required(descriptor.Owner, nameof(descriptor.Owner));
        V10Guard.Required(descriptor.CodecId, nameof(descriptor.CodecId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stored = await _state.MutateAsync(state =>
            {
                var key = $"{descriptor.Owner}/{descriptor.Type}";
                if (state.Types.TryGetValue(key, out var existing) && existing.SchemaVersion != descriptor.SchemaVersion)
                {
                    throw V10Guard.Conflict("info.codec_conflict", "F-INFO", "A resource type schema change requires a new codec version and migration.", ctx.TraceId);
                }

                state.Types[key] = descriptor;
                return descriptor;
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.type_registered", ctx, new ResourceRef(descriptor.Type, descriptor.Owner, "resource.type"), "allowed", ct).ConfigureAwait(false);
            return stored;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ResourceRecord> RegisterAsync(RegisterResourceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.NotNull(request.Ref, nameof(request.Ref));
        V10Guard.Required(request.Ref.ResourceId, nameof(request.Ref.ResourceId));
        V10Guard.Required(request.Ref.Owner, nameof(request.Ref.Owner));
        V10Guard.Required(request.Ref.Type, nameof(request.Ref.Type));
        V10Guard.Required(request.Title, nameof(request.Title));
        V10Guard.Required(request.CodecId, nameof(request.CodecId));
        if (request.Ref.Revision is not null)
        {
            throw V10Guard.Validation("info.revision_not_allowed", "F-INFO", "A new resource cannot declare an existing revision token.");
        }

        await RequireAsync("resource.create", request.Ref, ["create", "write"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                var key = request.Ref.IdentityKey;
                if (state.Entities.ContainsKey(key))
                {
                    throw V10Guard.Conflict("info.already_exists", "F-INFO", "A resource with this identity already exists.", ctx.TraceId);
                }

                var typeKey = $"{request.Ref.Owner}/{request.Ref.Type}";
                if (!state.Types.TryGetValue(typeKey, out var type) ||
                    !string.Equals(type.CodecId, request.CodecId, StringComparison.Ordinal) ||
                    !string.Equals(type.SchemaVersion, request.FormatVersion, StringComparison.Ordinal))
                {
                    throw V10Guard.Unsupported("info.unsupported_format", "F-INFO", "The resource type, codec or format version is not registered for the owning type.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var content = request.Content ?? string.Empty;
                var hash = V10Hash(content);
                var revision = "1";
                var revisionRef = request.Ref.WithRevision(revision);
                var created = new ResourceRecord(
                    revisionRef,
                    request.Title,
                    request.FormatType,
                    request.FormatVersion,
                    request.CodecId,
                    now,
                    now,
                    ctx.Principal,
                    ctx.Principal,
                    request.Classification,
                    "active",
                    "not_indexed",
                    request.ProvenanceRecordId,
                    content,
                    hash,
                    request.Metadata is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(request.Metadata, StringComparer.Ordinal),
                    request.Labels ?? [],
                    []);
                var entity = new ResourceEntity { Current = created, RevisionCounter = 1 };
                entity.History.Add(new RevisionRecord(revision, null, now, ctx.Principal, "Created", hash, request.ProvenanceRecordId));
                entity.Contents[revision] = content;
                state.Entities[key] = entity;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.created", ctx, record.Ref, "allowed", ct).ConfigureAwait(false);
            await ObserveCommitAsync(
                new ResourceCommitObservation(record.Ref, record.Ref.Revision!, null, true, record.Title, record.Content, record.ContentHash, "Created", record.CreatedAt, record.Classification, ctx.Principal),
                ctx,
                ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ResolvedResource> ResolveAsync(ResourceRef reference, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(reference, nameof(reference));
        V10Guard.Required(reference.ResourceId, nameof(reference.ResourceId));
        V10Guard.Required(reference.Owner, nameof(reference.Owner));
        V10Guard.Required(reference.Type, nameof(reference.Type));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entity = await _state.ReadAsync(state => state.Entities.TryGetValue(reference.IdentityKey, out var found) ? found : null, ct).ConfigureAwait(false);
            if (entity is null || entity.Current.Lifecycle == "deleted")
            {
                return new ResolvedResource(ResourceAvailability.Missing, Message: "The resource is not available.");
            }

            var currentRef = reference.WithRevision(entity.Current.Ref.Revision);
            var allowed = await IsAllowedAsync("resource.read", currentRef, "read", ctx, ct).ConfigureAwait(false);
            if (!allowed)
            {
                return new ResolvedResource(ResourceAvailability.Denied, Message: "The resource is not available.");
            }

            if (reference.Revision is not null && !entity.History.Any(item => item.Revision == reference.Revision))
            {
                return new ResolvedResource(ResourceAvailability.Stale, Message: "The requested revision is not present for this resource.");
            }

            if (reference.Revision is not null && reference.Revision != entity.Current.Ref.Revision)
            {
                return new ResolvedResource(ResourceAvailability.Stale, null, new ResourceRevision(entity.Current.Ref.Revision!, entity.Current.Ref.Revision), "The requested revision is stale; the current revision is available.");
            }

            var record = entity.Current with { Content = entity.Contents.TryGetValue(entity.Current.Ref.Revision ?? string.Empty, out var content) ? content : null };
            return new ResolvedResource(ResourceAvailability.Available, record, new ResourceRevision(entity.Current.Ref.Revision!, entity.History.Count > 0 ? entity.History[^1].ParentRevision : null));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommitReceipt> CommitAsync(ResourceRef reference, string? expectedRevision, ChangeSet change, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(reference, nameof(reference));
        V10Guard.NotNull(change, nameof(change));
        await RequireAsync("resource.write", reference, ["write"], ctx, ct).ConfigureAwait(false);
        string? committedContent = null;
        string? committedTitle = null;
        Classification committedClassification = Classification.Private;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                var key = reference.IdentityKey;
                if (!state.Entities.TryGetValue(key, out var entity) || entity.Current.Lifecycle == "deleted")
                {
                    throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
                }

                var current = entity.Current;
                if (current.Lifecycle is "frozen" or "archived" or "trashed")
                {
                    throw V10Guard.Conflict("info.lifecycle_locked", "F-INFO", $"The resource is {current.Lifecycle} and cannot be modified.", ctx.TraceId);
                }

                if (!string.Equals(current.Ref.Revision, expectedRevision, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("info.stale_revision", "F-INFO", $"The commit expected revision '{expectedRevision ?? "<null>"}' but the current revision is '{current.Ref.Revision}'.", ctx.TraceId);
                }

                var now = DateTimeOffset.UtcNow;
                var content = change.Content ?? entity.Contents[current.Ref.Revision!];
                committedContent = content;
                committedClassification = current.Classification;
                var hash = change.ContentHash ?? V10Hash(content);
                var next = (++entity.RevisionCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var metadata = new Dictionary<string, string>(current.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                if (change.Metadata is not null)
                {
                    foreach (var pair in change.Metadata)
                    {
                        metadata[pair.Key] = pair.Value;
                    }
                }

                var updated = current with
                {
                    Ref = current.Ref.WithRevision(next),
                    Title = change.Title ?? current.Title,
                    ModifiedAt = now,
                    ModifiedBy = ctx.Principal,
                    IndexState = "stale",
                    ProvenanceRecordId = change.ProvenanceRecordId ?? current.ProvenanceRecordId,
                    Content = null,
                    ContentHash = hash,
                    Metadata = metadata
                };
                entity.Current = updated;
                entity.History.Add(new RevisionRecord(next, current.Ref.Revision, now, ctx.Principal, change.Message, hash, updated.ProvenanceRecordId));
                entity.Contents[next] = content;
                committedTitle = updated.Title;
                return new CommitReceipt(reference.WithRevision(next), next, current.Ref.Revision, now, false, hash);
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.committed", ctx, receipt.Ref, "allowed", ct).ConfigureAwait(false);
            await ObserveCommitAsync(
                new ResourceCommitObservation(receipt.Ref, receipt.Revision, receipt.ParentRevision, false, committedTitle ?? receipt.Ref.IdentityKey, committedContent, receipt.ContentHash, change.Message, receipt.At, committedClassification, ctx.Principal),
                ctx,
                ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<RevisionRecord>> HistoryAsync(ResourceRef reference, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await RequireAsync("resource.read", reference, ["read"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
                state.Entities.TryGetValue(reference.IdentityKey, out var entity)
                    ? entity.History.ToArray()
                    : throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommitReceipt> RestoreRevisionAsync(ResourceRef reference, string toRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(toRevision, nameof(toRevision));
        await RequireAsync("resource.write", reference, ["write"], ctx, ct).ConfigureAwait(false);
        string? restoredContent = null;
        string? restoredTitle = null;
        Classification restoredClassification = Classification.Private;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Entities.TryGetValue(reference.IdentityKey, out var entity) || entity.Current.Lifecycle == "deleted")
                {
                    throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
                }

                if (!entity.Contents.TryGetValue(toRevision, out var content))
                {
                    throw V10Guard.NotFound("info.revision_not_found", "F-INFO", "The requested revision is not present for this resource.");
                }

                var current = entity.Current;
                restoredContent = content;
                restoredClassification = current.Classification;
                var now = DateTimeOffset.UtcNow;
                var next = (++entity.RevisionCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var hash = V10Hash(content);
                var updated = current with
                {
                    Ref = current.Ref.WithRevision(next),
                    ModifiedAt = now,
                    ModifiedBy = ctx.Principal,
                    IndexState = "stale",
                    Content = null,
                    ContentHash = hash
                };
                entity.Current = updated;
                restoredTitle = updated.Title;
                entity.History.Add(new RevisionRecord(next, current.Ref.Revision, now, ctx.Principal, $"Restore revision {toRevision}", hash, updated.ProvenanceRecordId));
                entity.Contents[next] = content;
                return new CommitReceipt(reference.WithRevision(next), next, current.Ref.Revision, now, false, hash);
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.restored_revision", ctx, receipt.Ref, "allowed", ct).ConfigureAwait(false);
            await ObserveCommitAsync(
                new ResourceCommitObservation(receipt.Ref, receipt.Revision, receipt.ParentRevision, false, restoredTitle ?? receipt.Ref.IdentityKey, restoredContent, receipt.ContentHash, $"Restore revision {toRevision}", receipt.At, restoredClassification, ctx.Principal),
                ctx,
                ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetIndexStateAsync(ResourceRef reference, string indexState, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(indexState, nameof(indexState));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (!state.Entities.TryGetValue(reference.IdentityKey, out var entity))
                {
                    throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
                }

                entity.Current = entity.Current with { IndexState = indexState };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetLifecycleAsync(ResourceRef reference, string lifecycle, string? expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(lifecycle, nameof(lifecycle));
        if (lifecycle is not ("active" or "trashed" or "frozen" or "archived" or "deleted"))
        {
            throw V10Guard.Validation("info.lifecycle_invalid", "F-INFO", "The requested lifecycle state is not supported.");
        }

        var capability = lifecycle == "deleted" ? "resource.delete" : "resource.write";
        var scope = lifecycle == "deleted" ? "delete" : "write";
        await RequireAsync(capability, reference, [scope], ctx, ct).ConfigureAwait(false);
        if (lifecycle == "deleted")
        {
            var retention = await _retention.CheckDeleteAsync(reference, ctx, ct).ConfigureAwait(false);
            if (!retention.Allowed)
            {
                throw V10Guard.Denied("info.retention_blocked", "F-INFO", $"Deletion is blocked by {retention.Reason ?? "retention policy"}.", ctx.TraceId);
            }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (!state.Entities.TryGetValue(reference.IdentityKey, out var entity))
                {
                    throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
                }

                if (expectedRevision is not null && entity.Current.Ref.Revision != expectedRevision)
                {
                    throw V10Guard.Conflict("info.stale_revision", "F-INFO", "The lifecycle change expected a different revision.", ctx.TraceId);
                }

                if (lifecycle == "deleted" && entity.Current.Lifecycle != "trashed")
                {
                    throw V10Guard.Conflict("info.trash_required", "F-INFO", "A resource must be trashed before permanent deletion.", ctx.TraceId);
                }

                entity.Current = entity.Current with { Lifecycle = lifecycle };
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("resource.lifecycle_changed", ctx, reference, lifecycle, ct).ConfigureAwait(false);
            await ObserveLifecycleAsync(
                new ResourceLifecycleObservation(reference.WithoutRevision(), lifecycle, DateTimeOffset.UtcNow, ctx.Principal),
                ctx,
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ResourceRecord>> ListAsync(Scope scope, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await _state.ReadAsync(
                state => state.Entities.Values
                    .Where(entity => entity.Current.Lifecycle != "deleted")
                    .Select(entity => entity.Current)
                    .OrderBy(record => record.CreatedAt)
                    .ToArray(),
                ct).ConfigureAwait(false);
            var visible = new List<ResourceRecord>();
            foreach (var record in all)
            {
                if (await IsAllowedAsync("resource.read", record.Ref, "read", ctx, ct).ConfigureAwait(false))
                {
                    visible.Add(record);
                }
            }

            return visible;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetContentAsync(ResourceRef reference, string revision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await RequireAsync("resource.read", reference, ["read"], ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
                state.Entities.TryGetValue(reference.IdentityKey, out var entity) && entity.Contents.TryGetValue(revision, out var content)
                    ? content
                    : null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string V10Hash(string content) => V10Hashing.Sha256(content);

    private async Task RequireAsync(string capability, ResourceRef target, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                capability,
                V10Contract.Version,
                target,
                ctx.Scope,
                scopes,
                EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            var code = string.Equals(capability, "resource.read", StringComparison.Ordinal) ? "info.permission_denied" : "info.permission_denied";
            throw V10Guard.Denied(code, "F-INFO", "The principal is not authorised for the requested resource operation.", ctx.TraceId);
        }
    }

    private async Task<bool> IsAllowedAsync(string capability, ResourceRef target, string scope, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(
                ctx.Principal,
                ctx.SessionId,
                capability,
                V10Contract.Version,
                target,
                ctx.Scope,
                [scope],
                EffectClass.LocalRead),
            ctx,
            ct).ConfigureAwait(false);
        return decision.Kind == PolicyDecisionKind.Allow;
    }

    private async Task ObserveCommitAsync(ResourceCommitObservation observation, RequestContext ctx, CancellationToken ct)
    {
        if (_replayObserver is not null)
        {
            await _replayObserver.ObserveCommitAsync(observation, ctx, ct).ConfigureAwait(false);
        }
    }

    private async Task ObserveLifecycleAsync(ResourceLifecycleObservation observation, RequestContext ctx, CancellationToken ct)
    {
        if (_replayObserver is not null)
        {
            await _replayObserver.ObserveLifecycleAsync(observation, ctx, ct).ConfigureAwait(false);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class RegistryState
    {
        public Dictionary<string, ResourceTypeDescriptor> Types { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ResourceEntity> Entities { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class ResourceEntity
    {
        public ResourceRecord Current { get; set; } = new(new ResourceRef("", "", ""), "", "", "", "", DateTimeOffset.MinValue, DateTimeOffset.MinValue, new PrincipalRef("", PrincipalKind.User), new PrincipalRef("", PrincipalKind.User), Classification.Private, "active", "not_indexed");
        public int RevisionCounter { get; set; }
        public List<RevisionRecord> History { get; set; } = [];
        public Dictionary<string, string> Contents { get; set; } = new(StringComparer.Ordinal);
    }
}
