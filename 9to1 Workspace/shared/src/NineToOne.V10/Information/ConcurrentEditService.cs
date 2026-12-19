using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Concurrent edit comparison over canonical resources. A stale expected revision
/// produces an inspectable conflict state holding current and incoming content without
/// overwriting independent work; both versions can be preserved; merges retain source
/// revisions and a recovery record that can restore the pre-merge current revision.</summary>
public sealed class ConcurrentEditService : IConcurrentEditService
{
    private readonly JsonState<ConcurrentEditStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IProvenanceService _provenance;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ConcurrentEditService(
        string rootDirectory,
        IResourceRegistry registry,
        IProvenanceService provenance,
        IPermissionAuthority permissions,
        IAuditService audit)
    {
        _state = new JsonState<ConcurrentEditStore>(rootDirectory, "info.concurrent-edits");
        _registry = registry;
        _provenance = provenance;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ConcurrentEditResult> EditAsync(ConcurrentEditRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ExpectedRevision, nameof(request.ExpectedRevision));
        V10Guard.NotNull(request.Content, nameof(request.Content));
        var resource = request.Resource.WithoutRevision();
        await RequireAsync("resource.write", resource, ["write"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        var current = resolved.Resource;
        if (!string.Equals(current.Ref.Revision, request.ExpectedRevision, StringComparison.Ordinal))
        {
            var conflict = await _state.MutateAsync(state =>
            {
                var created = new EditComparison(
                    $"edit-conflict-{Guid.NewGuid():N}",
                    resource,
                    request.ExpectedRevision,
                    current.Ref.Revision ?? string.Empty,
                    current.Content ?? string.Empty,
                    current.Title,
                    request.Content,
                    request.Title,
                    "conflict",
                    DateTimeOffset.UtcNow);
                state.Comparisons[created.ConflictId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("concurrent.edit_conflict", ctx, resource, "conflict", ct).ConfigureAwait(false);
            return new ConcurrentEditResult("conflict", Comparison: conflict,
                Message: "The edit expected an older revision; the current and incoming changes are preserved for comparison and the current resource was not overwritten.");
        }

        var receipt = await _registry.CommitAsync(
            resource,
            request.ExpectedRevision,
            new ChangeSet("Concurrent edit", request.Content, Title: request.Title),
            ctx,
            ct).ConfigureAwait(false);
        var committed = await _registry.ResolveAsync(receipt.Ref, ctx, ct).ConfigureAwait(false);
        await AuditAsync("concurrent.edit_committed", ctx, receipt.Ref, "committed", ct).ConfigureAwait(false);
        return new ConcurrentEditResult("committed",
            Committed: committed.Availability == ResourceAvailability.Available ? committed.Resource : null);
    }

    public async Task<EditComparison> InspectAsync(string conflictId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conflictId, nameof(conflictId));
        var comparison = await ReadAsync(conflictId, ct).ConfigureAwait(false);
        await RequireAsync("resource.read", comparison.Resource, ["read"], EffectClass.LocalRead, ctx, ct).ConfigureAwait(false);
        return comparison;
    }

    public async Task<ConcurrentEditResult> PreserveBothAsync(string conflictId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conflictId, nameof(conflictId));
        var comparison = await InspectAsync(conflictId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("resource.write", comparison.Resource, ["write"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (comparison.PreservedVersion is not null)
        {
            return new ConcurrentEditResult("preserved", comparison, PreservedVersion: comparison.PreservedVersion,
                Message: "Both versions were already preserved.");
        }

        var preservedRef = new ResourceRef($"concurrent-preserved-{Guid.NewGuid():N}", comparison.Resource.Owner, comparison.Resource.Type);
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(preservedRef, "conflict_preserved", comparison.Resource.WithRevision(comparison.BaseRevision).ToString(), ctx.Principal, "F-INFO.concurrent-edits"),
            ctx,
            ct).ConfigureAwait(false);
        var preserved = await _registry.RegisterAsync(
            new RegisterResourceRequest(
                preservedRef,
                comparison.IncomingTitle ?? $"{comparison.CurrentTitle} (incoming change)",
                comparison.Resource.Type,
                "1.0.0",
                comparison.Resource.Type,
                Classification.Private,
                comparison.IncomingContent,
                provenance.Record.RecordId,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["conflictId"] = comparison.ConflictId,
                    ["baseRevision"] = comparison.BaseRevision,
                    ["currentRevision"] = comparison.CurrentRevision,
                    ["preservedFrom"] = "incoming"
                }),
            ctx,
            ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            comparison = await _state.MutateAsync(state =>
            {
                var updated = comparison with { State = "preserved", PreservedVersion = preserved.Ref };
                state.Comparisons[conflictId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("concurrent.both_preserved", ctx, comparison.Resource, "preserved", ct).ConfigureAwait(false);
        return new ConcurrentEditResult("preserved", comparison, PreservedVersion: preserved.Ref,
            Message: "Both versions are preserved: the current resource is unchanged and the incoming change was saved as an independent resource.");
    }

    public async Task<ConcurrentEditResult> MergeAsync(string conflictId, string mergedContent, string? mergedTitle,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conflictId, nameof(conflictId));
        V10Guard.NotNull(mergedContent, nameof(mergedContent));
        var comparison = await InspectAsync(conflictId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("resource.write", comparison.Resource, ["write"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        if (comparison.State == "merged")
        {
            throw V10Guard.Conflict("concurrent.already_merged", "F-INFO", "The conflict comparison was already merged.", ctx.TraceId);
        }

        var resolved = await _registry.ResolveAsync(comparison.Resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.Conflict("concurrent.merge_stale", "F-INFO", "The resource is no longer available for merge.", ctx.TraceId);
        }

        if (!string.Equals(resolved.Resource.Ref.Revision, comparison.CurrentRevision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("concurrent.merge_stale", "F-INFO",
                "The resource changed since the conflict was captured; inspect the newer change before merging.", ctx.TraceId);
        }

        var receipt = await _registry.CommitAsync(
            comparison.Resource,
            comparison.CurrentRevision,
            new ChangeSet($"Merged concurrent changes from base {comparison.BaseRevision}", mergedContent, Title: mergedTitle),
            ctx,
            ct).ConfigureAwait(false);
        ConcurrentMergeRecord merge;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            merge = await _state.MutateAsync(state =>
            {
                var created = new ConcurrentMergeRecord(
                    $"concurrent-merge-{Guid.NewGuid():N}",
                    conflictId,
                    comparison.Resource,
                    comparison.BaseRevision,
                    comparison.CurrentRevision,
                    receipt.Revision,
                    null,
                    UndoAvailable: true,
                    DateTimeOffset.UtcNow);
                state.Merges[conflictId] = created;
                state.Comparisons[conflictId] = comparison with
                {
                    State = "merged",
                    MergedRevision = receipt.Revision,
                    UndoRecordId = created.MergeId
                };
                return created;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        var merged = await ReadAsync(conflictId, ct).ConfigureAwait(false);
        var committed = await _registry.ResolveAsync(receipt.Ref, ctx, ct).ConfigureAwait(false);
        await AuditAsync("concurrent.merged", ctx, receipt.Ref, "merged", ct).ConfigureAwait(false);
        return new ConcurrentEditResult("merged", merged,
            Committed: committed.Availability == ResourceAvailability.Available ? committed.Resource : null,
            Merge: merge);
    }

    public async Task<ConcurrentEditResult> UndoMergeAsync(string conflictId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conflictId, nameof(conflictId));
        var comparison = await InspectAsync(conflictId, ctx, ct).ConfigureAwait(false);
        await RequireAsync("resource.write", comparison.Resource, ["write"], EffectClass.LocalWrite, ctx, ct).ConfigureAwait(false);
        var merge = await _state.ReadAsync(state => state.Merges.TryGetValue(conflictId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (merge is null || !merge.UndoAvailable)
        {
            throw V10Guard.Conflict("concurrent.no_merge", "F-INFO", "There is no merge recovery record for this comparison.", ctx.TraceId);
        }

        var resolved = await _registry.ResolveAsync(comparison.Resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null ||
            !string.Equals(resolved.Resource.Ref.Revision, merge.MergedRevision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("concurrent.undo_stale", "F-INFO",
                "A newer commit exists after the merge; resolve it before restoring the pre-merge version.", ctx.TraceId);
        }

        var restored = await _registry.RestoreRevisionAsync(comparison.Resource, merge.CurrentRevision, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            merge = await _state.MutateAsync(state =>
            {
                var updated = merge with { RevertedRevision = restored.Revision, UndoAvailable = false };
                state.Merges[conflictId] = updated;
                state.Comparisons[conflictId] = comparison with { State = "reverted" };
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        var reverted = await _registry.ResolveAsync(restored.Ref, ctx, ct).ConfigureAwait(false);
        await AuditAsync("concurrent.merge_reverted", ctx, restored.Ref, "reverted", ct).ConfigureAwait(false);
        return new ConcurrentEditResult("reverted", comparison with { State = "reverted" },
            Committed: reverted.Availability == ResourceAvailability.Available ? reverted.Resource : null,
            Merge: merge,
            Message: "The merge was reverted to the pre-merge current content as a new revision; the source revisions remain in history.");
    }

    private async Task<EditComparison> ReadAsync(string conflictId, CancellationToken ct) =>
        await _state.ReadAsync(state => state.Comparisons.TryGetValue(conflictId, out var comparison)
            ? comparison
            : throw V10Guard.NotFound("concurrent.conflict_not_found", "F-INFO", "The concurrent edit comparison does not exist."), ct).ConfigureAwait(false);

    private async Task RequireAsync(string capability, ResourceRef resource, IReadOnlyList<string> scopes,
        EffectClass effect, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, scopes, effect),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this concurrent edit operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ConcurrentEditStore
    {
        public Dictionary<string, EditComparison> Comparisons { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ConcurrentMergeRecord> Merges { get; set; } = new(StringComparer.Ordinal);
    }
}
