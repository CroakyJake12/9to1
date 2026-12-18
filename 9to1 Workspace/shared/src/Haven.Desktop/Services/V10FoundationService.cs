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
internal sealed class V10FoundationService : IFilesCanonicalOperationRecorder
{
    private readonly IAppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private V10Runtime? _runtime;

    public V10FoundationService(IAppPaths paths)
    {
        _paths = paths;
    }

    public bool IsInitialized => _runtime is not null;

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
                    await registry.RegisterAsync(new RegisterResourceRequest(
                        reference, _name, _kind, "1.0.0", _kind, Classification.Private, string.Empty,
                        provenance.Record.RecordId, metadata), ctx, ct).ConfigureAwait(false);
                }
                catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.Conflict)
                {
                    // A retried commit keeps the same canonical identity and updates only its metadata.
                    var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                    if (existing is null) throw;
                    await registry.CommitAsync(existing.Ref, existing.Ref.Revision,
                        new ChangeSet("Files commit metadata", null, metadata), ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation is "Rename" or "Move")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["files.name"] = _name,
                        ["files.operation"] = _operation.Operation,
                        ["files.parentId"] = (_operation.DestinationParentId ?? _operation.SourceParentId)?.Value.ToString("D") ?? string.Empty
                    };
                    await registry.CommitAsync(existing.Ref, existing.Ref.Revision,
                        new ChangeSet($"Files {_operation.Operation}", null, metadata, Title: _name), ctx, ct).ConfigureAwait(false);
                }
            }
            else if (_operation.Operation == "Delete")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null && existing.Lifecycle != "trashed")
                    await registry.SetLifecycleAsync(existing.Ref, "trashed", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
            }
            else if (_operation.Operation == "Restore")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                    await registry.SetLifecycleAsync(existing.Ref, "active", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
            }
            else if (_operation.Operation == "Purge")
            {
                var existing = await ExistingAsync(registry, resourceId, _runtime.Owner.PrincipalId, ctx, ct).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (existing.Lifecycle != "trashed")
                        await registry.SetLifecycleAsync(existing.Ref, "trashed", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
                    await registry.SetLifecycleAsync(existing.Ref, "deleted", existing.Ref.Revision, ctx, ct).ConfigureAwait(false);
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
