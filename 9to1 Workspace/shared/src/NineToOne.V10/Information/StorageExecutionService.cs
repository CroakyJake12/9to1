using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Storage and execution locations are separate concerns. Changing either names
/// the destination, affected records and permission requirement; remote model processing
/// of selected context never reclassifies a locally stored conversation as cloud-stored.</summary>
public sealed class StorageExecutionService : IStorageExecutionService
{
    private const string LocalStorage = "local-device";
    private const string LocalExecution = "local-device";

    private readonly JsonState<StorageExecutionStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StorageExecutionService(string rootDirectory, IPermissionAuthority permissions, IAuditService audit)
    {
        _state = new JsonState<StorageExecutionStore>(rootDirectory, "info.storage-execution");
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<ResourceLocations> InspectAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        var canonical = resource.WithoutRevision();
        await RequireAsync("resource.read", canonical, ["read"], ctx, ct).ConfigureAwait(false);
        var location = await ReadLocationAsync(canonical, ct).ConfigureAwait(false);
        return Describe(location);
    }

    public async Task<LocationChangeReceipt> ChangeStorageAsync(LocationChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        V10Guard.Required(request.Reason, nameof(request.Reason));
        var canonical = request.Resource.WithoutRevision();
        await RequireAsync("resource.write", canonical, ["write"], ctx, ct).ConfigureAwait(false);
        var before = await ReadLocationAsync(canonical, ct).ConfigureAwait(false);
        var updated = before with
        {
            StorageLocation = request.Destination,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var receipt = await SaveAsync(updated, "storage", before.StorageLocation, request.Destination,
            ["resource.write"], ctx, ct).ConfigureAwait(false);
        return receipt;
    }

    public async Task<LocationChangeReceipt> ChangeExecutionAsync(LocationChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        V10Guard.Required(request.Reason, nameof(request.Reason));
        var canonical = request.Resource.WithoutRevision();
        await RequireAsync("model.execute", canonical, ["use"], ctx, ct).ConfigureAwait(false);
        var before = await ReadLocationAsync(canonical, ct).ConfigureAwait(false);
        var updated = before with
        {
            ExecutionLocation = request.Destination,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        return await SaveAsync(updated, "execution", before.ExecutionLocation, request.Destination,
            ["model.execute"], ctx, ct).ConfigureAwait(false);
    }

    public async Task<ConversationProcessingResult> RecordProcessingAsync(ConversationProcessingRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.ExecutionLocation, nameof(request.ExecutionLocation));
        V10Guard.Required(request.ModelId, nameof(request.ModelId));
        V10Guard.Required(request.ContextScope, nameof(request.ContextScope));
        var conversation = request.Conversation.WithoutRevision();
        await RequireAsync("model.execute", conversation, ["use"], ctx, ct).ConfigureAwait(false);
        var location = await ReadLocationAsync(conversation, ct).ConfigureAwait(false);
        var described = Describe(location);
        var executionRemotely = !string.Equals(request.ExecutionLocation, LocalExecution, StringComparison.Ordinal);
        var record = new ConversationProcessingRecord(
            $"conversation-processing-{Guid.NewGuid():N}",
            conversation,
            request.ExecutionLocation,
            request.ModelId,
            request.ContextScope,
            location.StorageLocation,
            described.StoredRemotely,
            executionRemotely,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Processings[record.RecordId] = record;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        var executionLabel = executionRemotely
            ? $"Processed by remote model provider {request.ExecutionLocation} (model {request.ModelId})"
            : "Processed locally";
        await AuditAsync("conversation.processed", ctx, conversation, executionRemotely ? "remote-execution" : "local-execution", ct).ConfigureAwait(false);
        return new ConversationProcessingResult(record, described.StorageLabel, executionLabel,
            described.StoredRemotely, executionRemotely,
            described.StoredRemotely
                ? "The conversation is stored at its declared storage location."
                : "The conversation remains stored locally; remote model processing did not change its storage location.");
    }

    private async Task<ResourceLocations> ReadLocationAsync(ResourceRef resource, CancellationToken ct)
    {
        var stored = await _state.ReadAsync(state => state.Locations.TryGetValue(resource.IdentityKey, out var found) ? found : null, ct).ConfigureAwait(false);
        return stored ?? new ResourceLocations(resource, LocalStorage, LocalExecution,
            "Stored locally", "Executed locally", false, false, DateTimeOffset.UtcNow);
    }

    private static ResourceLocations Describe(ResourceLocations location)
    {
        var storedRemotely = !string.Equals(location.StorageLocation, LocalStorage, StringComparison.Ordinal);
        var executionRemotely = !string.Equals(location.ExecutionLocation, LocalExecution, StringComparison.Ordinal);
        return location with
        {
            StorageLabel = storedRemotely ? $"Stored remotely at {location.StorageLocation}" : "Stored locally",
            ExecutionLabel = executionRemotely ? $"Executed by remote provider at {location.ExecutionLocation}" : "Executed locally",
            StoredRemotely = storedRemotely,
            ExecutionRemotely = executionRemotely
        };
    }

    private async Task<LocationChangeReceipt> SaveAsync(ResourceLocations updated, string kind, string from, string to,
        IReadOnlyList<string> requirements, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Locations[updated.Resource.IdentityKey] = updated;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync(kind == "storage" ? "location.storage_changed" : "location.execution_changed", ctx, updated.Resource, to, ct).ConfigureAwait(false);
        return new LocationChangeReceipt(
            $"location-change-{Guid.NewGuid():N}",
            updated.Resource,
            kind,
            from,
            to,
            [updated.Resource],
            requirements,
            updated.StorageLocation,
            updated.ExecutionLocation,
            updated.UpdatedAt);
    }

    private async Task RequireAsync(string capability, ResourceRef resource, IReadOnlyList<string> scopes,
        RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, resource, ctx.Scope, scopes, EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("info.permission_denied", "F-INFO", "The principal is not authorised for this location operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class StorageExecutionStore
    {
        public Dictionary<string, ResourceLocations> Locations { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ConversationProcessingRecord> Processings { get; set; } = new(StringComparer.Ordinal);
    }
}
