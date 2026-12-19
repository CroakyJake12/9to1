using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Editable draft and owner-save lifecycle over canonical resources. Editing first
/// updates a recoverable draft; saving commits through the owning resource registry with the
/// draft's base revision. A local save never claims a remote upload, failed saves retain the
/// editable draft with retry/save-copy offers, and reopening surfaces recoverable work without
/// overwriting a newer committed version.</summary>
public sealed class DraftSaveService : IDraftSaveService
{
    private readonly JsonState<DraftStore> _state;
    private readonly IResourceRegistry _registry;
    private readonly IProvenanceService _provenance;
    private readonly IPlatformHost _platformHost;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly ISyncOperationService? _syncOperations;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DraftSaveService(
        string rootDirectory,
        IResourceRegistry registry,
        IProvenanceService provenance,
        IPlatformHost platformHost,
        IPermissionAuthority permissions,
        IAuditService audit,
        ISyncOperationService? syncOperations = null)
    {
        _state = new JsonState<DraftStore>(rootDirectory, "info.drafts");
        _registry = registry;
        _provenance = provenance;
        _platformHost = platformHost;
        _permissions = permissions;
        _audit = audit;
        _syncOperations = syncOperations;
    }

    public async Task<ResourceDraft> EditAsync(EditResourceDraftRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var resource = request.Resource.WithoutRevision();
        await RequireAsync("resource.write", resource, ["write"], ctx, ct).ConfigureAwait(false);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        var currentRevision = resolved.Resource.Ref.Revision;
        var existing = await FindRecoverableAsync(ctx.Principal.PrincipalId, resource.IdentityKey, ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var draft = await _state.MutateAsync(state =>
        {
            ResourceDraft updated;
            if (existing is not null && state.Drafts.TryGetValue(existing.DraftId, out var found) && found.State == "recoverable")
            {
                updated = found with
                {
                    BaseRevision = request.BaseRevision ?? found.BaseRevision,
                    Content = request.Content,
                    Title = request.Title ?? found.Title,
                    SaveState = "pending_changes",
                    SyncState = "not_applicable",
                    LastError = null,
                    UpdatedAt = now
                };
            }
            else
            {
                updated = new ResourceDraft(
                    $"draft-{Guid.NewGuid():N}",
                    ctx.Principal.PrincipalId,
                    resource,
                    request.BaseRevision ?? currentRevision,
                    request.Content,
                    request.Title,
                    "recoverable",
                    "pending_changes",
                    "not_applicable",
                    null,
                    null,
                    now);
            }

            state.Drafts[updated.DraftId] = updated;
            return updated;
        }, ct).ConfigureAwait(false);
        await AuditAsync("draft.edited", ctx, draft.Resource, draft.SaveState, ct).ConfigureAwait(false);
        return draft;
    }

    public async Task<ResourceDraftOpen> ReopenAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        var canonical = resource.WithoutRevision();
        var draft = await _state.ReadAsync(state => state.Drafts.Values
            .Where(item => item.PrincipalId == ctx.Principal.PrincipalId &&
                           item.Resource.IdentityKey == canonical.IdentityKey &&
                           item.State != "discarded")
            .OrderByDescending(item => item.UpdatedAt)
            .FirstOrDefault(), ct).ConfigureAwait(false);
        string? currentRevision = null;
        var resolved = await _registry.ResolveAsync(canonical, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
        {
            currentRevision = resolved.Resource.Ref.Revision;
        }

        if (draft is null)
        {
            return new ResourceDraftOpen(null, false, currentRevision, null, false, false);
        }

        var recoverable = draft.State == "recoverable";
        var requiresReconciliation = recoverable && currentRevision is not null &&
            !string.Equals(currentRevision, draft.BaseRevision, StringComparison.Ordinal);
        return new ResourceDraftOpen(draft, recoverable, currentRevision, draft.BaseRevision,
            requiresReconciliation, OverwroteNewerCommittedVersion: false);
    }

    public async Task<DraftSaveResult> SaveAsync(string draftId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        var draft = await LoadOwnedAsync(draftId, ctx, ct).ConfigureAwait(false);
        if (draft.State == "committed" && draft.SaveState is "saved_local" or "sync_pending" or "synced")
        {
            return new DraftSaveResult("saved_local", draft, draft.SaveState, draft.SyncState,
                Message: "The draft was already saved locally.");
        }

        draft = await UpdateAsync(draftId, item => item with { SaveState = "saving_local", UpdatedAt = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
        try
        {
            var receipt = await _registry.CommitAsync(
                draft.Resource,
                draft.BaseRevision,
                new ChangeSet("Draft save", draft.Content, Title: draft.Title),
                ctx,
                ct).ConfigureAwait(false);
            var saved = await UpdateAsync(draftId, item => item with
            {
                State = "committed",
                SaveState = "saved_local",
                SyncState = "sync_pending",
                CommittedRevision = receipt.Revision,
                LastError = null,
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("draft.saved_local", ctx, saved.Resource.WithRevision(receipt.Revision), "saved_local", ct).ConfigureAwait(false);
            var committed = await _registry.ResolveAsync(receipt.Ref, ctx, ct).ConfigureAwait(false);
            return new DraftSaveResult("saved_local", saved, saved.SaveState, saved.SyncState,
                Message: "Saved locally through the owning resource; remote sync has not been claimed.",
                Committed: committed.Availability == ResourceAvailability.Available ? committed.Resource : null);
        }
        catch (V10Exception error) when (error.Error.Code == "info.stale_revision")
        {
            var incoming = await _registry.ResolveAsync(draft.Resource.WithoutRevision(), ctx, ct).ConfigureAwait(false);
            var incomingRecord = incoming.Availability == ResourceAvailability.Available ? incoming.Resource : null;
            var conflict = await UpdateAsync(draftId, item => item with
            {
                SaveState = "conflict",
                State = "recoverable",
                LastError = error.Error.Message,
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            var offers = new List<DraftSaveOffer>
            {
                new("reload-incoming", "rebase-draft", "Review the incoming revision before saving the draft again.")
            };
            offers.AddRange(await CopyOffersAsync(conflict.Resource.Type, ctx, ct).ConfigureAwait(false));
            await AuditAsync("draft.save_conflict", ctx, conflict.Resource, "conflict", ct).ConfigureAwait(false);
            return new DraftSaveResult(
                "conflict",
                conflict,
                conflict.SaveState,
                conflict.SyncState,
                Conflict: new DraftConflict(draft.BaseRevision, draft.Content, incomingRecord?.Ref.Revision, incomingRecord?.Content),
                RetryAvailable: false,
                DraftRetained: true,
                Offers: offers,
                Message: "Saving conflicted with a newer revision; the local draft was retained and was not written over the incoming version.");
        }
        catch (V10Exception error) when (error.Error.Category == ErrorCategory.Permission)
        {
            var offers = await CopyOffersAsync(draft.Resource.Type, ctx, ct).ConfigureAwait(false);
            var readOnly = await UpdateAsync(draftId, item => item with
            {
                SaveState = "read_only",
                State = "recoverable",
                LastError = error.Error.Message,
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("draft.save_read_only", ctx, readOnly.Resource, "read_only", ct).ConfigureAwait(false);
            return new DraftSaveResult(
                "read_only",
                readOnly,
                readOnly.SaveState,
                readOnly.SyncState,
                RetryAvailable: false,
                DraftRetained: true,
                Offers: offers,
                Message: "The draft is read-only because saving is not permitted; save a copy to a permitted destination or restore save access.");
        }
        catch (V10Exception error)
        {
            var offers = new List<DraftSaveOffer>
            {
                new("retry", "retry-save", "Retry saving this editable draft.")
            };
            offers.AddRange(await CopyOffersAsync(draft.Resource.Type, ctx, ct).ConfigureAwait(false));
            var failed = await UpdateAsync(draftId, item => item with
            {
                SaveState = "failed",
                State = "recoverable",
                LastError = error.Error.Message,
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            await AuditAsync("draft.save_failed", ctx, failed.Resource, "failed", ct).ConfigureAwait(false);
            return new DraftSaveResult(
                "failed",
                failed,
                failed.SaveState,
                failed.SyncState,
                RetryAvailable: true,
                DraftRetained: true,
                Offers: offers,
                Message: "Saving failed; the editable draft and chosen content were retained.");
        }
    }

    public async Task<DraftSaveResult> SaveCopyAsync(string draftId, string destinationOwner, string? title, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        V10Guard.Required(destinationOwner, nameof(destinationOwner));
        var draft = await LoadOwnedAsync(draftId, ctx, ct).ConfigureAwait(false);
        if (draft.State == "discarded")
        {
            throw V10Guard.Conflict("draft.discarded", "F-INFO", "A discarded draft cannot be saved as a copy.", ctx.TraceId);
        }

        var destination = await _platformHost.FindApplicationAsync(destinationOwner, ctx, ct).ConfigureAwait(false);
        if (destination is null || !destination.ResourceTypes.Contains(draft.Resource.Type, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("draft.copy_destination_invalid", "F-INFO", "The save-copy destination does not own this resource type.");
        }

        var newRef = new ResourceRef($"draft-copy-{Guid.NewGuid():N}", destinationOwner, draft.Resource.Type);
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(newRef, "save_copy", draft.Resource.IdentityKey, ctx.Principal, "F-INFO.drafts"),
            ctx,
            ct).ConfigureAwait(false);
        ResourceRecord copied;
        try
        {
            copied = await _registry.RegisterAsync(
                new RegisterResourceRequest(
                    newRef,
                    title ?? draft.Title ?? "Draft copy",
                    draft.Resource.Type,
                    "1.0.0",
                    draft.Resource.Type,
                    Classification.Private,
                    draft.Content,
                    provenance.Record.RecordId,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["copiedFrom"] = draft.Resource.IdentityKey,
                        ["draftId"] = draft.DraftId
                    }),
                ctx,
                ct).ConfigureAwait(false);
        }
        catch (V10Exception error) when (error.Error.Category == ErrorCategory.Permission)
        {
            var retained = await UpdateAsync(draftId, item => item with
            {
                SaveState = "read_only",
                LastError = error.Error.Message,
                UpdatedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
            return new DraftSaveResult(
                "read_only",
                retained,
                retained.SaveState,
                retained.SyncState,
                RetryAvailable: false,
                DraftRetained: true,
                Offers: [new("retry", "restore-save-access", "Restore permission to save this draft.")],
                Message: "Save copy is not permitted; the editable draft was retained.");
        }

        var updated = await UpdateAsync(draftId, item => item with
        {
            SaveState = "read_only",
            LastError = null,
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("draft.saved_copy", ctx, copied.Ref, "saved_copy", ct).ConfigureAwait(false);
        return new DraftSaveResult(
            "saved_copy",
            updated,
            updated.SaveState,
            updated.SyncState,
            RetryAvailable: false,
            DraftRetained: true,
            Offers: [new("retry", "retry-save", "Save the original draft if its own save access is restored.")],
            Message: "Saved an independent copy to the permitted destination; the original draft was retained.",
            Committed: copied);
    }

    public async Task<DraftSaveResult> MarkSyncedAsync(string draftId, string syncOperationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        V10Guard.Required(syncOperationId, nameof(syncOperationId));
        var draft = await LoadOwnedAsync(draftId, ctx, ct).ConfigureAwait(false);
        if (draft.State != "committed" || draft.SaveState != "saved_local")
        {
            throw V10Guard.Conflict("draft.sync_not_saved", "F-INFO",
                "A draft must be saved locally before synchronisation can be confirmed.", ctx.TraceId);
        }

        if (draft.SyncState == "synced")
        {
            return new DraftSaveResult("synced", draft, draft.SaveState, draft.SyncState,
                Message: "The draft was already synchronised.");
        }

        if (_syncOperations is null)
        {
            throw V10Guard.Unsupported("draft.sync_unavailable", "F-INFO", "The sync operation runtime is unavailable.");
        }

        var operation = await _syncOperations.InspectAsync(syncOperationId, ctx).ConfigureAwait(false);
        if (operation.State != "confirmed" || operation.ConfirmedRevision is null)
        {
            throw V10Guard.Conflict("draft.sync_not_confirmed", "F-INFO",
                "Synchronisation is only recorded as synced after the sync operation is confirmed.", ctx.TraceId);
        }

        if (!string.Equals(operation.Resource.IdentityKey, draft.Resource.IdentityKey, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("draft.sync_operation_mismatch", "F-INFO",
                "The confirmed sync operation does not belong to the draft's resource.", ctx.TraceId);
        }

        var synced = await UpdateAsync(draftId, item => item with
        {
            SyncState = "synced",
            LastError = null,
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("draft.sync_confirmed", ctx, synced.Resource, "synced", ct).ConfigureAwait(false);
        return new DraftSaveResult("synced", synced, synced.SaveState, synced.SyncState,
            Message: "Synchronisation is confirmed by the owning sync operation; the earlier local save was never treated as an upload claim.");
    }

    public async Task<ResourceDraft> DiscardAsync(string draftId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(draftId, nameof(draftId));
        _ = await LoadOwnedAsync(draftId, ctx, ct).ConfigureAwait(false);
        var discarded = await UpdateAsync(draftId, item => item with
        {
            State = "discarded",
            SaveState = "pending_changes",
            LastError = null,
            UpdatedAt = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await AuditAsync("draft.discarded", ctx, discarded.Resource, "discarded", ct).ConfigureAwait(false);
        return discarded;
    }

    private async Task<ResourceDraft> LoadOwnedAsync(string draftId, RequestContext ctx, CancellationToken ct)
    {
        var draft = await _state.ReadAsync(state => state.Drafts.TryGetValue(draftId, out var found)
            ? found
            : throw V10Guard.NotFound("draft.not_found", "F-INFO", "The requested draft does not exist."), ct).ConfigureAwait(false);
        if (draft.PrincipalId != ctx.Principal.PrincipalId)
        {
            throw V10Guard.Denied("draft.permission_denied", "F-INFO", "The draft belongs to another principal.", ctx.TraceId);
        }

        return draft;
    }

    private async Task<ResourceDraft?> FindRecoverableAsync(string principalId, string resourceKey, CancellationToken ct)
    {
        var found = await _state.ReadAsync(state => state.Drafts.Values
            .Where(item => item.PrincipalId == principalId && item.Resource.IdentityKey == resourceKey && item.State == "recoverable")
            .OrderByDescending(item => item.UpdatedAt)
            .FirstOrDefault(), ct).ConfigureAwait(false);
        return found;
    }

    private async Task<ResourceDraft> UpdateAsync(string draftId, Func<ResourceDraft, ResourceDraft> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Drafts.TryGetValue(draftId, out var found))
                {
                    throw V10Guard.NotFound("draft.not_found", "F-INFO", "The requested draft does not exist.");
                }

                var updated = update(found);
                state.Drafts[draftId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<DraftSaveOffer>> CopyOffersAsync(string resourceType, RequestContext ctx, CancellationToken ct)
    {
        var offers = new List<DraftSaveOffer>();
        foreach (var application in await _platformHost.ListApplicationsAsync(ctx, ct).ConfigureAwait(false))
        {
            if (!application.ResourceTypes.Contains(resourceType, StringComparer.Ordinal))
            {
                continue;
            }

            var probe = new ResourceRef("draft-copy-probe", application.AppId, resourceType);
            var decision = await _permissions.EvaluateAsync(
                new AuthorizationRequest(ctx.Principal, ctx.SessionId, "resource.create", V10Contract.Version, probe,
                    ctx.Scope, ["create", "write"], EffectClass.LocalWrite),
                ctx,
                ct).ConfigureAwait(false);
            if (decision.Kind == PolicyDecisionKind.Allow)
            {
                offers.Add(new DraftSaveOffer("save-copy", "save-copy",
                    $"Save an independent copy to {application.DisplayName} ({application.AppId}).", application.AppId));
            }
        }

        return offers;
    }

    private async Task RequireAsync(string capability, ResourceRef resource, IReadOnlyList<string> scopes, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource,
                ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this draft operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class DraftStore
    {
        public Dictionary<string, ResourceDraft> Drafts { get; set; } = new(StringComparer.Ordinal);
    }
}
