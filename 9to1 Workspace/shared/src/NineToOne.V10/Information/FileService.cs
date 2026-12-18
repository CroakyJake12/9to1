using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Shared file operations expressed as views over the one resource registry, never a second store.</summary>
public sealed class FileService : IFileService
{
    private readonly IResourceRegistry _registry;
    private readonly IProvenanceService _provenance;
    private const string FolderType = "folder";
    private const string ParentKey = "parent";

    public FileService(IResourceRegistry registry, IProvenanceService provenance)
    {
        _registry = registry;
        _provenance = provenance;
    }

    public async Task<IReadOnlyList<ResourceRecord>> ListAsync(ResourceRef container, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(container, nameof(container));
        var resolved = await _registry.ResolveAsync(container, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            return [];
        }

        var all = await _registry.ListAsync(ctx.Scope, ctx, ct).ConfigureAwait(false);
        return all
            .Where(record => string.Equals(record.Ref.Owner, container.Owner, StringComparison.Ordinal))
            .Where(record => record.Metadata is not null &&
                             record.Metadata.TryGetValue(ParentKey, out var parent) &&
                             string.Equals(parent, container.ResourceId, StringComparison.Ordinal))
            .OrderBy(record => record.Ref.Type, StringComparer.Ordinal)
            .ThenBy(record => record.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<ResourceRecord> CreateAsync(ResourceRef parent, string name, string kind, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(name, nameof(name));
        V10Guard.Required(kind, nameof(kind));
        if (kind == FolderType)
        {
            throw V10Guard.Validation("info.folder_kind_reserved", "F-INFO", "Create folders through the registered folder type, not the file create operation.");
        }

        await EnsureFolderAsync(parent, ctx, ct).ConfigureAwait(false);
        var resourceId = $"file-{Guid.NewGuid():N}";
        var newRef = new ResourceRef(resourceId, parent.Owner, kind);
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(newRef, "created", null, ctx.Principal, "F-INFO.files"),
            ctx,
            ct).ConfigureAwait(false);
        return await _registry.RegisterAsync(
            new RegisterResourceRequest(
                newRef,
                name,
                kind,
                "1.0.0",
                kind,
                Classification.Private,
                content,
                provenance.Record.RecordId,
                new Dictionary<string, string>(StringComparer.Ordinal) { [ParentKey] = parent.ResourceId }),
            ctx,
            ct).ConfigureAwait(false);
    }

    public async Task<ResolvedResource> MoveAsync(ResourceRef resource, ResourceRef targetContainer, string expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            return resolved;
        }

        await EnsureFolderAsync(targetContainer, ctx, ct).ConfigureAwait(false);
        var record = resolved.Resource!;
        var metadata = new Dictionary<string, string>(record.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal)
        {
            [ParentKey] = targetContainer.ResourceId
        };
        var receipt = await _registry.CommitAsync(
            resource,
            expectedRevision,
            new ChangeSet("Move to container", null, metadata),
            ctx,
            ct).ConfigureAwait(false);
        return await _registry.ResolveAsync(resource.WithRevision(receipt.Revision), ctx, ct).ConfigureAwait(false);
    }

    public async Task<CopyReceipt> CopyAsync(ResourceRef resource, ResourceRef targetContainer, bool fork, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The source resource is not available.");
        }

        await EnsureFolderAsync(targetContainer, ctx, ct).ConfigureAwait(false);
        var source = resolved.Resource!;
        var newRef = new ResourceRef($"copy-{Guid.NewGuid():N}", targetContainer.Owner, source.Ref.Type);
        var provenance = await _provenance.RecordAsync(
            new ProvenanceInput(newRef, fork ? "derived" : "copied", source.Ref.ToString(), ctx.Principal, "F-INFO.files"),
            ctx,
            ct).ConfigureAwait(false);
        var target = await _registry.RegisterAsync(
            new RegisterResourceRequest(
                newRef,
                fork ? $"{source.Title} (fork)" : $"{source.Title} (copy)",
                source.FormatType,
                source.FormatVersion,
                source.CodecId,
                source.Classification,
                source.Content,
                provenance.Record.RecordId,
                new Dictionary<string, string>(source.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal)
                {
                    [ParentKey] = targetContainer.ResourceId,
                    ["copiedFrom"] = source.Ref.IdentityKey
                },
                source.Labels),
            ctx,
            ct).ConfigureAwait(false);
        return new CopyReceipt($"copy-{Guid.NewGuid():N}", source.Ref, target.Ref, fork ? "fork" : "copy", DateTimeOffset.UtcNow);
    }

    public async Task<LifecycleReceipt> TrashAsync(ResourceRef resource, string expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        var current = resolved.Resource!.Ref.Revision;
        if (!string.Equals(current, expectedRevision, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("info.stale_revision", "F-INFO", "The trash operation expected a different revision.", ctx.TraceId);
        }

        await _registry.SetLifecycleAsync(resource, "trashed", expectedRevision, ctx, ct).ConfigureAwait(false);
        return new LifecycleReceipt($"lifecycle-{Guid.NewGuid():N}", resource.WithRevision(current), "trashed", DateTimeOffset.UtcNow, true);
    }

    public async Task<LifecycleReceipt> RestoreFromTrashAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        if (resolved.Resource!.Lifecycle != "trashed")
        {
            throw V10Guard.Conflict("info.not_trashed", "F-INFO", "Only a trashed resource can be restored from trash.", ctx.TraceId);
        }

        await _registry.SetLifecycleAsync(resource, "active", resolved.Resource.Ref.Revision, ctx, ct).ConfigureAwait(false);
        return new LifecycleReceipt($"lifecycle-{Guid.NewGuid():N}", resource.WithRevision(resolved.Resource.Ref.Revision), "active", DateTimeOffset.UtcNow, true);
    }

    public async Task<LifecycleReceipt> DeleteAsync(ResourceRef resource, string expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The resource is not available.");
        }

        if (resolved.Resource!.Lifecycle != "trashed")
        {
            throw V10Guard.Conflict("info.not_trashed", "F-INFO", "A resource must be trashed before permanent deletion.", ctx.TraceId);
        }

        await _registry.SetLifecycleAsync(resource, "deleted", expectedRevision, ctx, ct).ConfigureAwait(false);
        return new LifecycleReceipt($"lifecycle-{Guid.NewGuid():N}", resource.WithRevision(expectedRevision), "deleted", DateTimeOffset.UtcNow, false);
    }

    public async Task<ResourceRecord> CreateFolderAsync(ResourceRef parent, string name, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(name, nameof(name));
        await EnsureFolderAsync(parent, ctx, ct).ConfigureAwait(false);
        var newRef = new ResourceRef($"folder-{Guid.NewGuid():N}", parent.Owner, FolderType);
        return await _registry.RegisterAsync(
            new RegisterResourceRequest(
                newRef,
                name,
                FolderType,
                "1.0.0",
                FolderType,
                Classification.Private,
                string.Empty,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal) { [ParentKey] = parent.ResourceId }),
            ctx,
            ct).ConfigureAwait(false);
    }

    private async Task EnsureFolderAsync(ResourceRef container, RequestContext ctx, CancellationToken ct)
    {
        var resolved = await _registry.ResolveAsync(container, ctx, ct).ConfigureAwait(false);
        if (!IsAvailable(resolved))
        {
            throw V10Guard.NotFound("info.not_found", "F-INFO", "The target container is not available.");
        }

        if (resolved.Resource!.Ref.Type != FolderType)
        {
            throw V10Guard.Validation("info.container_not_folder", "F-INFO", "The target container is not a registered folder.");
        }
    }

    private static bool IsAvailable(ResolvedResource resolved) =>
        resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null;
}
