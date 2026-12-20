using NineToOne.V10.Information;
using HavenOS.Files;
using System.Security.Cryptography;
using Haven.Application;
using HavenOS.Files.NativeHost;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;
using NineToOne.V10.Support;

namespace Haven.Desktop.Services;

/// <summary>
/// V10.1 product composition service. It owns the local V10 runtime for the desktop profile and
/// mirrors committed Files operations into the canonical Information/Trust foundation services.
/// The desktop profile password is a local owner-only credential, never source or log content.
/// </summary>
internal sealed class V10FoundationService : IFilesCanonicalOperationRecorder, IFilesCanonicalSearch, IFilesCanonicalRetentionGate, IFilesCanonicalSharing
{
    private readonly IAppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private V10Runtime? _runtime;

    public V10FoundationService(IAppPaths paths)
    {
        _paths = paths;
    }

    public bool IsInitialized => _runtime is not null;

    public async Task<IReadOnlyList<FilesCanonicalSearchResult>> SearchAsync(string query, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var page = await runtime.Search.QueryAsync(
            new SearchQuery(query.Trim(), new SearchFilter(), runtime.OwnerScope, 20),
            runtime.OwnerContext, token).ConfigureAwait(false);
        var results = new List<FilesCanonicalSearchResult>();
        foreach (var result in page.Results)
        {
            token.ThrowIfCancellationRequested();
            var resolved = await runtime.Resources.ResolveAsync(result.Resource.WithoutRevision(), runtime.OwnerContext, token).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is not { Lifecycle: "active" } record)
                continue;
            var metadata = record.Metadata ?? new Dictionary<string, string>(StringComparer.Ordinal);
            if (!metadata.TryGetValue("files.itemId", out var itemText) || !Guid.TryParse(itemText, out var itemId))
                continue;
            Guid? parentId = metadata.TryGetValue("files.parentId", out var parentText) && Guid.TryParse(parentText, out var parsedParent)
                ? parsedParent : null;
            var storeId = metadata.TryGetValue("files.storeId", out var storeText) && Guid.TryParse(storeText, out var parsedStore)
                ? parsedStore : Guid.Empty;
            var updated = !string.Equals(result.Revision, record.Ref.Revision, StringComparison.Ordinal);
            var anchorId = result.MatchedAnchor ?? "anchor";
            var anchorLabel = updated
                ? "Updated since search · run Search to refresh this source"
                : LabelForType(record.Ref.Type) + " · " + record.Title +
                    (result.MatchedAnchor is null ? " · list result" : " · exact anchor");
            results.Add(new FilesCanonicalSearchResult(result.ResultId, record.Title, result.Snippet, anchorId,
                anchorLabel, parentId, itemId, storeId, true, updated, record.Ref.Revision));
        }

        return results;
    }

    public async Task<FilesCanonicalAnchorResolution> ResolveAnchorAsync(string resultId, string anchorId, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(resultId) || string.IsNullOrWhiteSpace(anchorId))
            return new(false, "unavailable", null, "Canonical search is unavailable; refresh the search.");
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var at = resultId.LastIndexOf('@');
        if (at > 0)
        {
            var identity = resultId[..at];
            var revision = resultId[(at + 1)..];
            var parts = identity.Split('/', 3);
            if (parts.Length == 3)
            {
                var current = await runtime.Resources.ResolveAsync(
                    new ResourceRef(parts[2], parts[0], parts[1]), runtime.OwnerContext, token).ConfigureAwait(false);
                if (current.Availability == ResourceAvailability.Denied)
                    return new(false, "denied", null, "The canonical search result is not available to this principal.");
                if (current.Availability != ResourceAvailability.Available || current.Resource is null)
                    return new(false, "missing", null, "The canonical source is no longer available; run Search again.");
                if (!string.Equals(current.Resource.Ref.Revision, revision, StringComparison.Ordinal))
                    return new(false, "stale", null, "The source changed since the search; run Search again to refresh the anchor.");
            }
        }
        var resolution = await runtime.Search.ResolveAnchorAsync(resultId, anchorId, runtime.OwnerContext, token).ConfigureAwait(false);
        return resolution.Availability switch
        {
            ResourceAvailability.Available => new(true, "available", resolution.Anchor ?? anchorId, null),
            ResourceAvailability.Denied => new(false, "denied", null, "The canonical search result is not available to this principal."),
            ResourceAvailability.Stale => new(false, "stale", null, resolution.Message ?? "The canonical anchor is stale; search again."),
            _ => new(false, "missing", null, resolution.Message ?? "The canonical anchor is not available; search again.")
        };
    }

    public async Task<string?> CheckPurgeAsync(Guid itemId, CancellationToken token = default)
    {
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var existing = await FindExistingAsync(runtime, $"files:{itemId:D}", token).ConfigureAwait(false);
        if (existing is null) return null;
        var check = await runtime.Privacy.CheckDeleteAsync(existing.Ref, runtime.OwnerContext, token).ConfigureAwait(false);
        if (check.Allowed) return null;
        var reason = check.LegalHold ? "legal hold" : check.Reason ?? "retention policy";
        return $"Delete permanently is blocked by {reason}. The item remains in Trash; release the hold or retention policy before permanent deletion.";
    }

    public async Task EnsureItemAsync(Guid itemId, string name, Guid? parentId, Guid storeId, string kind,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        token.ThrowIfCancellationRequested();
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var ctx = runtime.OwnerContext;
        var type = string.Equals(kind, "Folder", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase) ? "folder" : "document";
        var resourceId = $"files:{itemId:D}";
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["files.storeId"] = storeId.ToString("D"),
            ["files.itemId"] = itemId.ToString("D"),
            ["files.parentId"] = parentId?.ToString("D") ?? string.Empty,
            ["files.name"] = name,
            ["files.operation"] = "Ensure"
        };
        var existing = await FindExistingAsync(runtime, resourceId, token).ConfigureAwait(false);
        if (existing is null)
        {
            var reference = new ResourceRef(resourceId, runtime.Owner.PrincipalId, type);
            var provenance = await runtime.Provenance.RecordAsync(
                new ProvenanceInput(reference, "created", null, ctx.Principal, "Haven.Files"),
                ctx, token).ConfigureAwait(false);
            try
            {
                var registered = await runtime.Resources.RegisterAsync(new RegisterResourceRequest(
                    reference, name, type, "1.0.0", type, Classification.Private, string.Empty,
                    provenance.Record.RecordId, metadata), ctx, token).ConfigureAwait(false);
                await runtime.Search.UpsertAsync(SearchDocumentFor(registered), ctx, token).ConfigureAwait(false);
                return;
            }
            catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
            {
                existing = await FindExistingAsync(runtime, resourceId, token).ConfigureAwait(false);
                if (existing is null) throw;
            }
        }

        var currentMetadata = existing.Metadata is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(existing.Metadata, StringComparer.Ordinal);
        var changed = !string.Equals(existing.Title, name, StringComparison.Ordinal);
        foreach (var pair in metadata)
        {
            if (!currentMetadata.TryGetValue(pair.Key, out var currentValue) ||
                !string.Equals(currentValue, pair.Value, StringComparison.Ordinal))
            {
                currentMetadata[pair.Key] = pair.Value;
                changed = true;
            }
        }

        if (changed)
        {
            await runtime.Resources.CommitAsync(existing.Ref, existing.Ref.Revision,
                new ChangeSet("Files item metadata", null, currentMetadata, Title: name),
                ctx, token).ConfigureAwait(false);
        }

        var resolved = await runtime.Resources.ResolveAsync(
            new ResourceRef(resourceId, runtime.Owner.PrincipalId, existing.Ref.Type), ctx, token).ConfigureAwait(false);
        if (resolved.Availability == ResourceAvailability.Available &&
            resolved.Resource is { Lifecycle: "active" } current)
        {
            await runtime.Search.UpsertAsync(SearchDocumentFor(current), ctx, token).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<FilesCanonicalGrant>> ListGrantsAsync(Guid itemId, CancellationToken token = default)
    {
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var existing = await FindExistingAsync(runtime, $"files:{itemId:D}", token).ConfigureAwait(false);
        if (existing is null) return [];
        var grants = await runtime.Permissions.ListGrantsAsync(null, existing.Ref, runtime.OwnerContext, token).ConfigureAwait(false);
        return grants.Where(grant => grant.State != GrantState.Revoked &&
            !string.Equals(grant.PrincipalId, runtime.Owner.PrincipalId, StringComparison.Ordinal))
            .Select(grant => new FilesCanonicalGrant(
                grant.GrantId, grant.PrincipalId, grant.Scopes.Contains("write", StringComparer.Ordinal) ? "Editor" : "Viewer",
                grant.Scopes.ToArray(), grant.IssuedAt, grant.State.ToString())).ToArray();
    }

    public async Task<FilesCanonicalGrant> GrantAsync(Guid itemId, string recipient, string role, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        V10Guard.Required(role, nameof(role));
        if (role is not ("Viewer" or "Editor")) throw new ArgumentException("Choose Viewer or Editor for the direct grant.");
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var existing = await FindExistingAsync(runtime, $"files:{itemId:D}", token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The selected Files item has no canonical V10 resource to share.");
        var scopes = role == "Editor" ? new[] { "read", "search", "write", "use" } : new[] { "read", "search", "use" };
        var capability = role == "Editor" ? "resource.*" : "resource.read";
        var grant = await runtime.Permissions.IssueGrantAsync(
            new GrantInput(recipient.Trim(), capability, existing.Ref.IdentityKey, scopes), runtime.OwnerContext, token).ConfigureAwait(false);
        return new FilesCanonicalGrant(grant.GrantId, grant.PrincipalId, role, grant.Scopes, grant.IssuedAt, grant.State.ToString());
    }

    public async Task<bool> RevokeAsync(Guid itemId, string grantId, CancellationToken token = default)
    {
        V10Guard.Required(grantId, nameof(grantId));
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var existing = await FindExistingAsync(runtime, $"files:{itemId:D}", token).ConfigureAwait(false);
        if (existing is null) return false;
        var grants = await runtime.Permissions.ListGrantsAsync(null, existing.Ref, runtime.OwnerContext, token).ConfigureAwait(false);
        var grant = grants.FirstOrDefault(item => item.GrantId == grantId);
        if (grant is null) return false;
        var receipt = await runtime.Permissions.RevokeGrantAsync(grantId, "Files direct access revoked", runtime.OwnerContext, token).ConfigureAwait(false);
        return receipt.Fenced;
    }

    private static async Task<ResourceRecord?> FindExistingAsync(V10Runtime runtime, string resourceId, CancellationToken token)
    {
        foreach (var type in new[] { "folder", "document", "file", "note" })
        {
            var resolved = await runtime.Resources.ResolveAsync(
                new ResourceRef(resourceId, runtime.Owner.PrincipalId, type), runtime.OwnerContext, token).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
                return resolved.Resource;
        }

        return null;
    }

    private static string LabelForType(string type) => type switch
    {
        "folder" => "Folder",
        "document" => "Document",
        "file" => "File",
        "note" => "Note",
        _ => "Files item"
    };

    private static SearchDocument SearchDocumentFor(ResourceRecord record)
    {
        var metadata = record.Metadata ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var title = record.Title;
        var content = title + " " + string.Join(' ', metadata.Values);
        var label = LabelForType(record.Ref.Type);
        return new SearchDocument(
            record.Ref,
            record.Ref.Revision ?? "1",
            record.Classification,
            record.Ref.Owner,
            title,
            content,
            metadata,
            [new SearchAnchor("anchor", label + " · " + title, 0, Math.Max(1, title.Length))]);
    }

    public async Task<V10Runtime> GetRuntimeAsync(CancellationToken token = default)
    {
        if (_runtime is { } existing) return existing;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_runtime is { } ready) return ready;
            var root = Path.Combine(_paths.DataDirectory, "V10");
            Directory.CreateDirectory(root);
            var keyPath = Path.Combine(root, "owner.key");
            string password;
            if (File.Exists(keyPath))
            {
                password = File.ReadAllText(keyPath).Trim();
                if (password.Length < 16)
                    throw new InvalidOperationException("The V10 local owner key is invalid; preserve the profile and repair it explicitly.");
            }
            else
            {
                password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                File.WriteAllText(keyPath, password);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var runtime = await V10Runtime.CreateAsync(root, password, "user:local-owner").ConfigureAwait(false);
            await runtime.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
            {
                CapabilityId = "files.commit",
                Version = V10Runtime.RuntimeVersion,
                Owner = "F-INFO",
                Provider = "haven.files",
                Consumers = ["F-INFO", "F-TRUST"],
                EntryPoints = ["files.commit"],
                Effects = [EffectClass.LocalWrite],
                RequiredScopes = ["use"],
                PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
                BackendMatrix = ["haven-desktop"],
                Description = "Canonical V10 record of a committed Files provider operation."
            }, runtime.OwnerContext).ConfigureAwait(false);
            await BuildSectionOwnershipService.EnsureOnRuntimeAsync(runtime, token).ConfigureAwait(false);
            await OrganiseSectionOwnershipService.EnsureOnRuntimeAsync(runtime, token).ConfigureAwait(false);
            await CreateWorkSectionOwnershipService.EnsureOnRuntimeAsync(runtime, token).ConfigureAwait(false);
            _runtime = runtime;
            return runtime;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecordCommittedAsync(FilesOperation operation, FilesNativeBrowserPage page,
        AuthenticatedResourceActor actor, string effectiveName, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(effectiveName);
        var runtime = await GetRuntimeAsync(token).ConfigureAwait(false);
        var kind = operation.Operation is "CreateFolder" or "CreateProject" or "CreateTree" or "CreateCatalogue"
            or "CreateSheet" or "CreateStash" or "CreateMatrix" or "CreateSmart" or "CreateTimeline"
            or "CreatePipeline" ? "folder" : "document";
        var resource = new ResourceRef($"files:{operation.ItemId.Value:D}", runtime.Owner.PrincipalId, kind);
        var args = V10Json.Serialize(new
        {
            operation = operation.Operation,
            storeId = page.StoreID,
            actorId = actor.ActorId,
            itemId = operation.ItemId.Value,
            parentId = (operation.DestinationParentId ?? operation.SourceParentId)?.Value,
            name = effectiveName
        });
        var envelope = new OperationEnvelope(
            $"files-{operation.Id.Value:D}",
            runtime.Owner,
            "files.commit",
            V10Runtime.RuntimeVersion,
            resource,
            null,
            runtime.OwnerScope,
            EffectClass.LocalWrite,
            $"files-commit|{operation.Id.Value:D}",
            null,
            args,
            operation.Operation,
            RiskClass.Low,
            runtime.OwnerSession.SessionId);
        var dispatch = await runtime.Operations.ExecuteAsync(
            envelope,
            args,
            new FilesCommitHandler(runtime, operation, page, actor, effectiveName, kind),
            runtime.OwnerContext,
            token).ConfigureAwait(false);
        if (!dispatch.Receipt.IsSuccess && !dispatch.Replayed)
            throw new InvalidOperationException(dispatch.Receipt.Error?.Message ?? "The V10 canonical Files operation was not committed.");
    }

    private sealed class FilesCommitHandler : IOperationHandler
    {
        private readonly V10Runtime _runtime;
        private readonly FilesOperation _operation;
        private readonly FilesNativeBrowserPage _page;
        private readonly AuthenticatedResourceActor _actor;
        private readonly string _name;
        private readonly string _kind;

        public FilesCommitHandler(V10Runtime runtime, FilesOperation operation, FilesNativeBrowserPage page,
            AuthenticatedResourceActor actor, string name, string kind)
        {
            _runtime = runtime;
            _operation = operation;
            _page = page;
            _actor = actor;
            _name = name;
            _kind = kind;
        }

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope envelope, string? input,
            RequestContext ctx, CancellationToken ct)
        {
            var registry = _runtime.Resources;
            var resourceId = $"files:{_operation.ItemId.Value:D}";
            var reference = new ResourceRef(resourceId, _runtime.Owner.PrincipalId, _kind);
            if (_operation.Operation.StartsWith("Create", StringComparison.Ordinal))
            {
                var provenance = await _runtime.Provenance.RecordAsync(
                    new ProvenanceInput(reference, "created", null, ctx.Principal, "Haven.Files"),
                    ctx, ct).ConfigureAwait(false);
                var metadata = Metadata();
                try
                {
                    var registered = await registry.RegisterAsync(new RegisterResourceRequest(
                        reference, _name, _kind, "1.0.0", _kind, Classification.Private, string.Empty,
                        provenance.Record.RecordId, metadata), ctx, ct).ConfigureAwait(false);
                    await _runtime.Search.UpsertAsync(SearchDocumentFor(registered), ctx, ct).ConfigureAwait(false);
                }
                catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
                {
                    // A retried commit keeps the same canonical identity and updates only its metadata.
                    var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                    if (existing is null) throw;
                    await registry.CommitAsync(existing.Ref, existing.Ref.Revision,
                        new ChangeSet("Files commit metadata", null, metadata), ctx, ct).ConfigureAwait(false);
                    await ReindexAsync(registry, existing.Ref, ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation is "Rename" or "Move")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    var metadata = existing.Metadata is null
                        ? new Dictionary<string, string>(StringComparer.Ordinal)
                        : new Dictionary<string, string>(existing.Metadata, StringComparer.Ordinal);
                    metadata["files.name"] = _name;
                    metadata["files.operation"] = _operation.Operation;
                    metadata["files.parentId"] =
                        (_operation.DestinationParentId ?? _operation.SourceParentId)?.Value.ToString("D") ?? string.Empty;
                    await registry.CommitAsync(existing.Ref, existing.Ref.Revision,
                        new ChangeSet($"Files {_operation.Operation}", null, metadata, Title: _name), ctx, ct).ConfigureAwait(false);
                    await ReindexAsync(registry, existing.Ref, ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation == "Delete")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null && existing.Lifecycle != "trashed")
                {
                    await registry.SetLifecycleAsync(existing.Ref, "trashed", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
                    await _runtime.Search.RemoveAsync(existing.Ref, ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation == "Restore")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    await registry.SetLifecycleAsync(existing.Ref, "active", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
                    await ReindexAsync(registry, existing.Ref, ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation == "Purge")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (existing.Lifecycle != "trashed")
                        await registry.SetLifecycleAsync(existing.Ref, "trashed", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
                    await registry.SetLifecycleAsync(existing.Ref, "deleted", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
                    await _runtime.Search.RemoveAsync(existing.Ref, ctx, ct).ConfigureAwait(false);
                }
            }

            var receipt = new OperationReceipt("pending", envelope.OperationId, OperationState.Committed,
                envelope.Target.Owner, envelope.EffectClass, envelope.IdempotencyKey, DateTimeOffset.UtcNow);
            return new OperationDispatchResult(receipt, false, reference.IdentityKey, _name);
        }

        private Dictionary<string, string> Metadata() => new(StringComparer.Ordinal)
        {
            ["files.storeId"] = _page.StoreID.ToString("D"),
            ["files.itemId"] = _operation.ItemId.Value.ToString("D"),
            ["files.parentId"] = (_operation.DestinationParentId ?? _operation.SourceParentId)?.Value.ToString("D") ?? string.Empty,
            ["files.actorId"] = _actor.ActorId,
            ["files.operation"] = _operation.Operation,
            ["files.name"] = _name
        };

        private async Task ReindexAsync(ResourceRegistry registry, ResourceRef reference, RequestContext ctx, CancellationToken ct)
        {
            var resolved = await registry.ResolveAsync(reference, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is { Lifecycle: "active" } record)
                await _runtime.Search.UpsertAsync(SearchDocumentFor(record), ctx, ct).ConfigureAwait(false);
        }

        /// <summary>Resolve an existing Files canonical resource without assuming its type; the
        /// item identity is stable and only the Files provider knows whether it is a folder.</summary>
        private static async Task<ResourceRecord?> ExistingAsync(ResourceRegistry registry, string resourceId,
            string ownerPrincipalId, RequestContext ctx, CancellationToken ct)
        {
            foreach (var type in new[] { "folder", "document", "file", "note" })
            {
                var check = await registry.ResolveAsync(new ResourceRef(resourceId, ownerPrincipalId, type), ctx, ct).ConfigureAwait(false);
                if (check.Availability == ResourceAvailability.Available && check.Resource is not null)
                    return check.Resource;
            }

            return null;
        }
    }
}
