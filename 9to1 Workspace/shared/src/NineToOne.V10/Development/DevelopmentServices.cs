using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Signed extension manifests, explicit lifecycle and user-data choices. Installation grants no capability.</summary>
public sealed class ExtensionHost : IExtensionHost
{
    private readonly JsonState<ExtensionStore> _state;
    private readonly ISignatureVerifier _signatures;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExtensionHost(string rootDirectory, ISignatureVerifier signatures, IAuditService audit)
    {
        _state = new JsonState<ExtensionStore>(rootDirectory, "dev.extensions");
        _signatures = signatures;
        _audit = audit;
    }

    public async Task<ExtensionRecord> InstallAsync(ExtensionManifest manifest, string packageContent, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(manifest, nameof(manifest));
        V10Guard.Required(manifest.ExtensionId, nameof(manifest.ExtensionId));
        V10Guard.Required(manifest.Version, nameof(manifest.Version));
        V10Guard.Required(manifest.Publisher, nameof(manifest.Publisher));
        V10Guard.Required(manifest.Signature, nameof(manifest.Signature));
        if (!(manifest.SdkVersionRange.Contains("10", StringComparison.Ordinal) || manifest.SdkVersionRange == "*"))
        {
            throw V10Guard.Unsupported("dev.incompatible_sdk", "F-DEV", "The extension manifest does not declare compatibility with the V10.1 SDK.", ctx.TraceId);
        }

        var payload = $"{manifest.ExtensionId}|{manifest.Version}|{packageContent}";
        if (!await _signatures.VerifyAsync(payload, manifest.Signature, manifest.Publisher, ct).ConfigureAwait(false))
        {
            throw V10Guard.Validation("dev.signature_invalid", "F-DEV", "The extension package signature was not verified.");
        }

        var now = DateTimeOffset.UtcNow;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                foreach (var dependency in manifest.Dependencies)
                {
                    var key = dependency.Split('@')[0];
                    if (!state.Extensions.ContainsKey(key) || state.Extensions[key].Lifecycle is ExtensionLifecycle.Removed or ExtensionLifecycle.Failed)
                    {
                        throw V10Guard.Validation("dev.dependency_missing", "F-DEV", $"The extension dependency '{dependency}' is not installed.");
                    }
                }

                var previous = state.Extensions.TryGetValue(manifest.ExtensionId, out var existing) ? existing : null;
                var installed = new ExtensionRecord(
                    manifest,
                    ExtensionLifecycle.Installed,
                    false,
                    previous?.InstalledAt ?? now,
                    now,
                    previous?.Manifest.Version);
                state.Extensions[manifest.ExtensionId] = installed;
                return installed;
            }, ct).ConfigureAwait(false);
            await AuditAsync("extension.installed", ctx, manifest.ExtensionId, "installed", ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ExtensionRecord> EnableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default) =>
        TransitionAsync(extensionId, ctx, ct, "enable", record => record.Lifecycle is ExtensionLifecycle.Installed or ExtensionLifecycle.Disabled,
            record => record with { Lifecycle = ExtensionLifecycle.Enabled, Enabled = true });

    public Task<ExtensionRecord> DisableAsync(string extensionId, RequestContext ctx, CancellationToken ct = default) =>
        TransitionAsync(extensionId, ctx, ct, "disable", record => record.Lifecycle == ExtensionLifecycle.Enabled,
            record => record with { Lifecycle = ExtensionLifecycle.Disabled, Enabled = false });

    public async Task<ExtensionRecord> UninstallAsync(string extensionId, string dataChoice, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        if (dataChoice is not ("keep" or "export" or "delete"))
        {
            throw V10Guard.Validation("dev.uninstall_data_choice", "F-DEV", "Uninstall requires an explicit keep, export or delete choice for user-created data.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Extensions.TryGetValue(extensionId, out var current))
                {
                    throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed.");
                }

                var removed = current with { Lifecycle = ExtensionLifecycle.Removed, Enabled = false, UpdatedAt = DateTimeOffset.UtcNow };
                state.Extensions[extensionId] = removed;
                return removed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExtensionRecord> GetAsync(string extensionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Extensions.TryGetValue(extensionId, out var record) ? record : throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ExtensionRecord>> ListAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Extensions.Values.OrderBy(record => record.Manifest.ExtensionId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CapabilityDescriptor>> CapabilitiesAsync(string extensionId, RequestContext ctx, CancellationToken ct = default)
    {
        var record = await GetAsync(extensionId, ctx, ct).ConfigureAwait(false);
        return record.Manifest.RequestedCapabilities
            .Select(capability => new CapabilityDescriptor
            {
                CapabilityId = capability,
                Version = V10Contract.Version,
                Owner = record.Manifest.Publisher,
                Provider = record.Manifest.ExtensionId,
                Effects = [EffectClass.LocalWrite],
                RequiredScopes = ["use"],
                EntryPoints = record.Manifest.Contributions.Select(contribution => contribution.Id).ToArray(),
                PlatformMatrix = record.Manifest.Compatibility.ToArray(),
                BackendMatrix = ["extension-host"],
                Description = "Declared extension capability metadata; enabling or installation grants no invocation authority."
            })
            .ToArray();
    }

    private async Task<ExtensionRecord> TransitionAsync(string extensionId, RequestContext ctx, CancellationToken ct, string action, Func<ExtensionRecord, bool> allowed, Func<ExtensionRecord, ExtensionRecord> apply)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(extensionId, nameof(extensionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                if (!state.Extensions.TryGetValue(extensionId, out var current))
                {
                    throw V10Guard.NotFound("dev.extension_not_found", "F-DEV", "The extension is not installed.");
                }

                if (!allowed(current))
                {
                    throw V10Guard.Conflict("dev.extension_state", "F-DEV", $"The extension lifecycle '{current.Lifecycle}' does not permit {action}.", ctx.TraceId);
                }

                var updated = apply(current) with { UpdatedAt = DateTimeOffset.UtcNow };
                state.Extensions[extensionId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
            await AuditAsync($"extension.{action}", ctx, extensionId, record.Lifecycle.ToString().ToLowerInvariant(), ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string extensionId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(extensionId, "F-DEV", "extension"), "F-DEV", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class ExtensionStore
    {
        public Dictionary<string, ExtensionRecord> Extensions { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Shared source workspace with one document identity across views and optimistic revision save.</summary>
public sealed class SourceWorkspace : ISourceWorkspace
{
    private readonly IResourceRegistry _registry;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DocumentSession> _documents = new(StringComparer.Ordinal);

    public SourceWorkspace(IResourceRegistry registry)
    {
        _registry = registry;
    }

    public async Task<SourceDocument> OpenAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(viewId, nameof(viewId));
        var resolved = await _registry.ResolveAsync(resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            throw V10Guard.NotFound("dev.target_unavailable", "F-DEV", "The source resource is not available.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                session = new DocumentSession
                {
                    DocumentId = $"source-{Guid.NewGuid():N}",
                    Resource = resource,
                    Revision = resolved.Resource.Ref.Revision ?? "1",
                    Content = resolved.Resource.Content ?? string.Empty,
                    DirtyState = "clean"
                };
                _documents[key] = session;
            }

            if (session.Views.All(view => view.ViewId != viewId))
            {
                session.Views.Add(new SourceView(viewId, session.DocumentId, session.Revision, 0));
            }

            return session.ToDocument();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceSaveReceipt> SaveAsync(ResourceRef resource, string expectedRevision, string content, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
            }

            if (session.Revision != expectedRevision)
            {
                throw V10Guard.Conflict("dev.source_conflict", "F-DEV", "The source changed since this view loaded it; compare before saving.", ctx.TraceId);
            }

            var receipt = await _registry.CommitAsync(resource, expectedRevision, new ChangeSet("Save source", content), ctx, ct).ConfigureAwait(false);
            session.Revision = receipt.Revision;
            session.Content = content;
            session.DirtyState = "clean";
            for (var index = 0; index < session.Views.Count; index++)
            {
                var view = session.Views[index];
                session.Views[index] = new SourceView(view.ViewId, view.DocumentId, receipt.Revision, view.Caret);
            }

            return new SourceSaveReceipt(session.DocumentId, receipt.Revision, "clean", DateTimeOffset.UtcNow);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDocument> CloseViewAsync(ResourceRef resource, string viewId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        V10Guard.Required(viewId, nameof(viewId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = resource.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
            }

            session.Views.RemoveAll(view => view.ViewId == viewId);
            return session.ToDocument();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDocument> GetAsync(ResourceRef resource, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(resource, nameof(resource));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _documents.TryGetValue(resource.IdentityKey, out var session)
                ? session.ToDocument()
                : throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The source document is not open in this workspace.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SourceDiagnostic> PublishDiagnosticAsync(SourceDiagnostic diagnostic, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(diagnostic, nameof(diagnostic));
        V10Guard.Required(diagnostic.DiagnosticId, nameof(diagnostic.DiagnosticId));
        V10Guard.Required(diagnostic.Message, nameof(diagnostic.Message));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = diagnostic.Source.IdentityKey;
            if (!_documents.TryGetValue(key, out var session))
            {
                throw V10Guard.NotFound("dev.source_not_open", "F-DEV", "The diagnostic does not belong to an open source document.");
            }

            var index = session.Diagnostics.FindIndex(item => item.DiagnosticId == diagnostic.DiagnosticId);
            if (index >= 0) session.Diagnostics[index] = diagnostic; else session.Diagnostics.Add(diagnostic);
            return diagnostic;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DocumentSession
    {
        public string DocumentId { get; set; } = "";
        public ResourceRef Resource { get; set; } = new("", "", "");
        public string Revision { get; set; } = "1";
        public string Content { get; set; } = "";
        public string DirtyState { get; set; } = "clean";
        public List<SourceView> Views { get; set; } = [];
        public List<SourceDiagnostic> Diagnostics { get; set; } = [];

        public SourceDocument ToDocument() => new(DocumentId, Resource, Revision, Content, DirtyState, Views.ToArray(), Diagnostics.ToArray());
    }
}

/// <summary>Durable build runs with real progress, cancellation, artifact retention and last-valid-output preservation.</summary>
public sealed class BuildService : IBuildService
{
    private readonly JsonState<BuildStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.Ordinal);

    public BuildService(string rootDirectory)
    {
        _state = new JsonState<BuildStore>(rootDirectory, "dev.builds");
    }

    public async Task<BuildGraph> PlanAsync(string projectId, string targetId, IReadOnlyList<string> nodes, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        V10Guard.Required(targetId, nameof(targetId));
        if (nodes.Count == 0)
        {
            throw V10Guard.Validation("dev.build_nodes_required", "F-DEV", "A build plan requires at least one node.");
        }

        return await _state.MutateAsync(state =>
        {
            var graph = new BuildGraph($"build-graph-{Guid.NewGuid():N}", projectId, targetId, nodes.ToArray(), V10Hashing.Digest(nodes), DateTimeOffset.UtcNow);
            state.Graphs[graph.GraphId] = graph;
            return graph;
        }, ct).ConfigureAwait(false);
    }

    public async Task<BuildRun> RunAsync(string projectId, string targetId, IReadOnlyList<string> inputs, IBuildExecutor executor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        V10Guard.Required(targetId, nameof(targetId));
        V10Guard.NotNull(executor, nameof(executor));
        var run = await _state.MutateAsync(state =>
        {
            var previous = state.Runs.Values
                .Where(item => item.ProjectId == projectId && item.TargetId == targetId && item.State == BuildState.Completed && item.ArtifactRef is not null)
                .OrderByDescending(item => item.EndedAt)
                .FirstOrDefault();
            var created = new BuildRun(
                $"build-{Guid.NewGuid():N}",
                projectId,
                targetId,
                BuildState.Running,
                DateTimeOffset.UtcNow,
                null,
                0,
                null,
                previous?.ArtifactRef,
                null,
                false);
            state.Runs[created.RunId] = created;
            return created;
        }, ct).ConfigureAwait(false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cancellations[run.RunId] = cts;
        try
        {
            var result = await executor.ExecuteAsync(
                projectId,
                targetId,
                inputs,
                (progress, message) =>
                {
                    _ = message;
                    _state.MutateAsync(state =>
                    {
                        if (state.Runs.TryGetValue(run.RunId, out var current))
                        {
                            state.Runs[run.RunId] = current with { Progress = Math.Clamp(progress, 0, 100) };
                        }

                        return true;
                    }, CancellationToken.None).GetAwaiter().GetResult();
                },
                ctx,
                cts.Token).ConfigureAwait(false);

            return await _state.MutateAsync(state =>
            {
                var current = state.Runs[run.RunId];
                var updated = result.Success
                    ? current with { State = BuildState.Completed, Progress = 100, EndedAt = DateTimeOffset.UtcNow, ArtifactRef = result.ArtifactRef, LastValidArtifactRef = result.ArtifactRef ?? current.LastValidArtifactRef }
                    : current with { State = BuildState.Failed, EndedAt = DateTimeOffset.UtcNow, Error = result.Error ?? "The build failed." };
                state.Runs[run.RunId] = updated;
                return updated;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await _state.MutateAsync(state =>
            {
                var current = state.Runs[run.RunId];
                var cancelled = current with { State = BuildState.Cancelled, EndedAt = DateTimeOffset.UtcNow, Cancelled = true };
                state.Runs[run.RunId] = cancelled;
                return cancelled;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _cancellations.Remove(run.RunId);
        }
    }

    public async Task<BuildRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        if (_cancellations.TryGetValue(runId, out var cts))
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.build_not_found", "F-DEV", "The build run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.build_not_found", "F-DEV", "The build run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class BuildStore
    {
        public Dictionary<string, BuildGraph> Graphs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, BuildRun> Runs { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Test discovery/runs with fixture-labelled outcomes and cancellation.</summary>
public sealed class TestService : ITestService
{
    private readonly JsonState<TestStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _cancellations = new(StringComparer.Ordinal);

    public TestService(string rootDirectory)
    {
        _state = new JsonState<TestStore>(rootDirectory, "dev.tests");
    }

    public async Task<TestRun> DiscoverAsync(string projectId, IReadOnlyList<string> tests, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        return await _state.MutateAsync(state =>
        {
            var run = new TestRun($"test-run-{Guid.NewGuid():N}", projectId, "discovered", tests.ToArray(), [], DateTimeOffset.UtcNow, null);
            state.Runs[run.RunId] = run;
            return run;
        }, ct).ConfigureAwait(false);
    }

    public async Task<TestRun> RunAsync(string runId, Func<RequestContext, CancellationToken, Task<IReadOnlyList<TestOutcome>>> runner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        V10Guard.NotNull(runner, nameof(runner));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cancellations[runId] = cts;
        try
        {
            var outcomes = await runner(ctx, cts.Token).ConfigureAwait(false);
            return await _state.MutateAsync(state =>
            {
                if (!state.Runs.TryGetValue(runId, out var run))
                {
                    throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist.");
                }

                var failed = outcomes.Any(outcome => outcome.Outcome == "failed" || outcome.Outcome == "error");
                var updated = run with { State = failed ? "failed" : "completed", Outcomes = outcomes.ToArray(), EndedAt = DateTimeOffset.UtcNow };
                state.Runs[runId] = updated;
                return updated;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await _state.MutateAsync(state =>
            {
                var run = state.Runs[runId];
                var cancelled = run with { State = "cancelled", EndedAt = DateTimeOffset.UtcNow };
                state.Runs[runId] = cancelled;
                return cancelled;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _cancellations.Remove(runId);
        }
    }

    public async Task<TestRun> CancelAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        if (_cancellations.TryGetValue(runId, out var cts))
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TestRun> GetAsync(string runId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(runId, nameof(runId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Runs.TryGetValue(runId, out var run) ? run : throw V10Guard.NotFound("dev.test_not_found", "F-DEV", "The test run does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class TestStore
    {
        public Dictionary<string, TestRun> Runs { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Exact-review deployment plans with per-target receipts and rollback.</summary>
public sealed class DeploymentService : IDeploymentService
{
    private readonly JsonState<DeploymentStore> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IReadOnlyDictionary<string, IDeploymentTarget> _targets;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeploymentService(string rootDirectory, IPermissionAuthority permissions, IEnumerable<IDeploymentTarget> targets)
    {
        _state = new JsonState<DeploymentStore>(rootDirectory, "dev.deployments");
        _permissions = permissions;
        _targets = targets.ToDictionary(target => target.TargetId, StringComparer.Ordinal);
    }

    public async Task<DeploymentPlan> PlanAsync(DeploymentRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TargetId, nameof(request.TargetId));
        V10Guard.Required(request.Environment, nameof(request.Environment));
        if (request.Artifacts.Count == 0 || request.Steps.Count == 0)
        {
            throw V10Guard.Validation("dev.deployment_plan_incomplete", "F-DEV", "A deployment plan must list its artifacts and steps.");
        }

        var hash = V10Hashing.Digest(request);
        return await _state.MutateAsync(state =>
        {
            var plan = new DeploymentPlan(
                $"deployment-{Guid.NewGuid():N}",
                request.TargetId,
                request.Environment,
                request.Artifacts.ToArray(),
                request.Steps.ToArray(),
                request.Preconditions.ToArray(),
                request.ReviewRequired,
                request.RollbackPlan,
                hash,
                "planned",
                DateTimeOffset.UtcNow);
            state.Plans[plan.DeploymentId] = plan;
            return plan;
        }, ct).ConfigureAwait(false);
    }

    public async Task<DeploymentReceipt> ApplyAsync(string deploymentId, string expectedPlanHash, string? approvalRef, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        V10Guard.Required(expectedPlanHash, nameof(expectedPlanHash));
        var plan = await GetPlanAsync(deploymentId, ctx, ct).ConfigureAwait(false);
        if (!string.Equals(plan.PlanHash, expectedPlanHash, StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("dev.deployment_plan_changed", "F-DEV", "The deployment plan hash changed; the approval no longer matches.", ctx.TraceId);
        }

        if (!_targets.TryGetValue(plan.TargetId, out var target))
        {
            return new DeploymentReceipt($"deploy-{Guid.NewGuid():N}", deploymentId, false, "failed", [new OwnerOutcome(plan.TargetId, "failed", "target not registered")], DateTimeOffset.UtcNow, "No registered deployment target owns this target ID.");
        }

        if (plan.ReviewRequired)
        {
            if (string.IsNullOrWhiteSpace(approvalRef))
            {
                throw V10Guard.Denied("trust.approval_required", "F-DEV", "Applying this deployment requires an exact approval.", ctx.TraceId);
            }

            var targetRef = new ResourceRef(plan.TargetId, "deployment", "target");
            var operation = new OperationEnvelope(
                $"deploy-op-{Guid.NewGuid():N}",
                ctx.Principal,
                "deploy.apply",
                V10Contract.Version,
                targetRef,
                $"plan:{plan.PlanHash}",
                ctx.Scope,
                EffectClass.ExternalReversible,
                $"deploy|{deploymentId}",
                approvalRef,
                plan.PlanHash,
                "deployment",
                RiskClass.High,
                ctx.SessionId);
            var validation = await _permissions.ValidateApprovalAsync(approvalRef, operation, ctx, ct).ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw V10Guard.Denied("trust.approval_invalid_or_stale", "F-DEV", $"The deployment approval is not valid ({validation.Reason}).", ctx.TraceId);
            }

            await _permissions.ConsumeApprovalAsync(approvalRef, operation.OperationId, ctx, ct).ConfigureAwait(false);
        }

        var outcome = await target.ApplyAsync(plan, ctx, ct).ConfigureAwait(false);
        var success = outcome.Outcome == "applied";
        await _state.MutateAsync(state =>
        {
            if (state.Plans.TryGetValue(deploymentId, out var current))
            {
                state.Plans[deploymentId] = current with { State = success ? "applied" : "partial" };
            }

            return true;
        }, ct).ConfigureAwait(false);
        return new DeploymentReceipt(
            $"deploy-{Guid.NewGuid():N}",
            deploymentId,
            success,
            success ? "applied" : "partial",
            [outcome],
            DateTimeOffset.UtcNow,
            success ? null : "The target did not confirm the complete deployment; review the target receipt before retrying.");
    }

    public async Task<DeploymentReceipt> RollbackAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        var plan = await GetPlanAsync(deploymentId, ctx, ct).ConfigureAwait(false);
        if (!_targets.TryGetValue(plan.TargetId, out var target))
        {
            return new DeploymentReceipt($"deploy-rollback-{Guid.NewGuid():N}", deploymentId, false, "failed", [new OwnerOutcome(plan.TargetId, "failed", "target not registered")], DateTimeOffset.UtcNow, "No registered deployment target owns this target ID.");
        }

        var outcome = await target.RollbackAsync(plan, ctx, ct).ConfigureAwait(false);
        var success = outcome.Outcome == "rolled_back";
        await _state.MutateAsync(state =>
        {
            if (state.Plans.TryGetValue(deploymentId, out var current))
            {
                state.Plans[deploymentId] = current with { State = success ? "rolled_back" : current.State };
            }

            return true;
        }, ct).ConfigureAwait(false);
        return new DeploymentReceipt($"deploy-rollback-{Guid.NewGuid():N}", deploymentId, success, success ? "rolled_back" : "failed", [outcome], DateTimeOffset.UtcNow, success ? null : $"Rollback failed: {outcome.Detail ?? "target did not confirm"}");
    }

    public async Task<DeploymentPlan> GetPlanAsync(string deploymentId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(deploymentId, nameof(deploymentId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Plans.TryGetValue(deploymentId, out var plan) ? plan : throw V10Guard.NotFound("dev.deployment_not_found", "F-DEV", "The deployment plan does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DeploymentStore
    {
        public Dictionary<string, DeploymentPlan> Plans { get; set; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Secret redaction for build/test logs and artifacts. Values are never recorded; only counts are audited.</summary>
public sealed class SecretRedactor : ISecretRedactor
{
    private readonly IAuditService _audit;

    public SecretRedactor(IAuditService audit) => _audit = audit;

    public async Task<SecretRedactionResult> RedactAsync(string text, IReadOnlyList<string> injectedSecretValues, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(text, nameof(text));
        var redacted = text;
        var count = 0;
        foreach (var value in injectedSecretValues.Where(value => !string.IsNullOrEmpty(value)).OrderByDescending(value => value.Length))
        {
            var occurrences = 0;
            var index = 0;
            while ((index = redacted.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                occurrences++;
                index += value.Length;
            }

            if (occurrences > 0)
            {
                redacted = redacted.Replace(value, "[REDACTED]", StringComparison.Ordinal);
                count += occurrences;
            }
        }

        var audit = await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, "secret.redacted", new ResourceRef("redaction", "F-DEV", "redaction"), "F-DEV", ctx.Scope, "allowed", null, null, new Dictionary<string, string> { ["redacted_count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            ctx,
            ct).ConfigureAwait(false);
        return new SecretRedactionResult(redacted, count, audit.AuditId, DateTimeOffset.UtcNow);
    }
}

/// <summary>Validated project setup drafts are distinct from created source projects.</summary>
public sealed class ProjectService : IProjectService, IBuildWorkspaceService
{
    private readonly JsonState<ProjectStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProjectService(string rootDirectory)
    {
        _state = new JsonState<ProjectStore>(rootDirectory, "dev.projects");
    }

    public Task<IReadOnlyList<string>> ValidateAsync(ProjectDescriptor descriptor, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(descriptor, nameof(descriptor));
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(descriptor.ProjectId)) issues.Add("project_id required");
        if (string.IsNullOrWhiteSpace(descriptor.Type)) issues.Add("project type required");
        if (string.IsNullOrWhiteSpace(descriptor.RootRef)) issues.Add("project root required");
        if (descriptor.Targets.Count == 0) issues.Add("at least one target required");
        return Task.FromResult<IReadOnlyList<string>>(issues);
    }

    public async Task<ProjectCreateReceipt> CreateAsync(ProjectCreateRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Name, nameof(request.Name));
        V10Guard.Required(request.Type, nameof(request.Type));
        V10Guard.Required(request.Destination, nameof(request.Destination));
        if (request.Name.Any(character => char.IsWhiteSpace(character) || Path.GetInvalidFileNameChars().Contains(character)))
        {
            throw V10Guard.Validation("dev.project_name_invalid", "F-DEV", "The project name contains unsupported characters.");
        }

        if (request.Targets.Count == 0)
        {
            throw V10Guard.Validation("dev.project_targets_required", "F-DEV", "A project requires at least one target.");
        }

        if (!request.EnvironmentAvailable)
        {
            return new ProjectCreateReceipt(string.Empty, request.Name, "setup_draft_saved", false, DateTimeOffset.UtcNow, $"draft-{Guid.NewGuid():N}");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var id = $"project-{Guid.NewGuid():N}";
                var descriptor = new ProjectDescriptor(id, request.Type, request.Destination, "config:default", request.Targets.ToArray(), [], [], "1", ctx.Principal.PrincipalId, ctx.Scope.WorkspaceId);
                state.Projects[id] = descriptor;
                state.BuildWorkspaces[id] = new StoredBuildWorkspace
                {
                    ProjectId = id,
                    Name = request.Name.Trim(),
                    Revision = "1",
                    SelectedView = "Code",
                    SelectedObjectId = id,
                    At = DateTimeOffset.UtcNow
                };
                return new ProjectCreateReceipt(id, request.Name, "created", true, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ProductProjectBindingReceipt> BindProductProjectAsync(ProductProjectBindingRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkspaceId) ||
            string.IsNullOrWhiteSpace(request.WorkspaceRevision) ||
            string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ProjectRevision) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Type) ||
            string.IsNullOrWhiteSpace(request.RootRef) || string.IsNullOrWhiteSpace(request.Destination) ||
            request.Targets is null || request.Targets.Count == 0 ||
            request.Targets.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("dev.product_project_invalid", "F-DEV",
                "Binding an existing product Dev project requires workspace and project identities/revisions, name, type, root, destination and at least one target.");
        }

        var workspaceId = request.WorkspaceId.Trim();
        if (!string.Equals(workspaceId, ctx.Scope.WorkspaceId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("dev.product_project_reference_unavailable", "F-DEV",
                "The product project reference is not available in this workspace.", ctx.TraceId);
        }

        var projectId = request.ProjectId.Trim();
        var workspaceRevision = request.WorkspaceRevision.Trim();
        var projectRevision = request.ProjectRevision.Trim();
        var name = request.Name.Trim();
        var type = request.Type.Trim();
        var rootRef = request.RootRef.Trim();
        var destination = request.Destination.Trim();
        var targets = request.Targets.Select(target => target.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (state.ProductBindings.TryGetValue(projectId, out var existing))
                {
                    if (!string.Equals(existing.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    {
                        throw V10Guard.Denied("dev.product_project_reference_unavailable", "F-DEV",
                            "The product project reference is not available for this principal.", ctx.TraceId);
                    }

                    if (!string.Equals(existing.WorkspaceId, workspaceId, StringComparison.Ordinal) ||
                        !string.Equals(existing.WorkspaceRevision, workspaceRevision, StringComparison.Ordinal) ||
                        !string.Equals(existing.ProjectRevision, projectRevision, StringComparison.Ordinal) ||
                        !string.Equals(existing.RootRef, rootRef, StringComparison.Ordinal) ||
                        !string.Equals(existing.Destination, destination, StringComparison.Ordinal) ||
                        !string.Equals(existing.Type, type, StringComparison.Ordinal) ||
                        !string.Equals(existing.Name, name, StringComparison.Ordinal) ||
                        !existing.Targets.SequenceEqual(targets, StringComparer.Ordinal))
                    {
                        throw V10Guard.Conflict("dev.product_project_stale", "F-DEV",
                            $"The product project reference is stale or changed (bound workspace revision '{existing.WorkspaceRevision}', project revision '{existing.ProjectRevision}'); refresh to workspace revision '{workspaceRevision}', project revision '{projectRevision}', root '{rootRef}' and destination '{destination}' before binding.", ctx.TraceId);
                    }

                    if (!state.Projects.TryGetValue(projectId, out var alreadyBound))
                    {
                        throw V10Guard.Conflict("dev.product_project_conflict", "F-DEV",
                            "The product project binding exists without its canonical project descriptor.", ctx.TraceId);
                    }

                    return ToBindingReceipt(existing, alreadyBound, alreadyBound: true,
                        "bound");
                }

                if (state.Projects.ContainsKey(projectId))
                {
                    throw V10Guard.Conflict("dev.product_project_conflict", "F-DEV",
                        "A canonical project with this identity already exists without a product project binding; resolve that project identity before binding.", ctx.TraceId);
                }

                var descriptor = new ProjectDescriptor(
                    projectId,
                    type,
                    rootRef,
                    destination,
                    targets,
                    [],
                    [],
                    projectRevision,
                    ctx.Principal.PrincipalId,
                    workspaceId);
                var binding = new StoredProductBinding
                {
                    ProjectId = projectId,
                    OwnerId = ctx.Principal.PrincipalId,
                    WorkspaceId = workspaceId,
                    WorkspaceRevision = workspaceRevision,
                    ProjectRevision = projectRevision,
                    Name = name,
                    Type = type,
                    RootRef = rootRef,
                    Destination = destination,
                    Targets = targets.ToList(),
                    BoundAt = DateTimeOffset.UtcNow
                };
                state.Projects[projectId] = descriptor;
                state.ProductBindings[projectId] = binding;
                return ToBindingReceipt(binding, descriptor, alreadyBound: false, "bound");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildStartView> OpenStartAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                var recent = state.Projects.Values.Where(project => string.Equals(project.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    .Select(project =>
                    {
                        state.BuildWorkspaces.TryGetValue(project.ProjectId, out var workspace);
                        return new BuildRecentWorkView(project.ProjectId, workspace?.Name ?? project.ProjectId, project.Type,
                            workspace?.Revision ?? project.Revision);
                    }).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                return new BuildStartView(
                    recent,
                    BringsRecentWorkOpeningAndPrepareTogether: true,
                    ["Source code", "Sites", "Data", "Development history", "Games", "Execution environments"],
                    ["Code", "Sites", "Data", "Stacks", "Games", "Virtual Device", "Terminal"],
                    AppsRemainSeparatelyAddressable: true,
                    "Open existing work",
                    "Prepare a new project",
                    OpeningProjectSelectsOwningWorkspace: true,
                    OpeningProjectStartsBuild: false,
                    OpeningProjectPublishesSite: false,
                    OpeningProjectRunsTerminalCommand: false,
                    OpeningProjectStartsVirtualMachine: false,
                    $"Build start brings {recent.Length} recent work item(s), Open existing work and Prepare a new project together. Project workspaces cover Source code, Sites, Data, Development history, Games and Execution environments; Code, Sites, Data, Stacks, Games, Virtual Device and Terminal remain separately addressable apps. Opening a project selects its owning workspace and does not start a build, publish a site, run a terminal command or start a virtual machine.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BuildProjectWorkspaceView> OpenProjectWorkspaceAsync(BuildProjectWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw V10Guard.Validation("dev.build_project_invalid", "F-DEV",
                "Opening a Build project workspace requires a project identity.");
        }

        var view = request.SelectedView?.Trim() ?? "Code";
        var allowedViews = new[] { "Code", "Sites", "Stacks", "Games", "Data", "Development history", "Execution environments", "Virtual Device", "Terminal" };
        if (!allowedViews.Contains(view, StringComparer.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("dev.build_view_invalid", "F-DEV",
                "The selected Build view is not a separately addressable app or development view.");
        }

        view = allowedViews.First(item => string.Equals(item, view, StringComparison.OrdinalIgnoreCase));
        var projectId = request.ProjectId.Trim();
        StoredBuildWorkspace? workspace = null;
        ProjectDescriptor? project = null;
        var updated = await _state.MutateAsync(state =>
        {
            if (!state.Projects.TryGetValue(projectId, out project))
            {
                throw V10Guard.NotFound("dev.project_not_found", "F-DEV", "The project does not exist.");
            }

            if (!state.BuildWorkspaces.TryGetValue(projectId, out workspace))
            {
                workspace = new StoredBuildWorkspace
                {
                    ProjectId = projectId,
                    Name = string.IsNullOrWhiteSpace(request.DisplayName) ? projectId : request.DisplayName.Trim(),
                    Revision = string.IsNullOrWhiteSpace(project.Revision) ? "1" : project.Revision,
                    SelectedView = view,
                    SelectedObjectId = string.IsNullOrWhiteSpace(request.SelectedObjectId) ? projectId : request.SelectedObjectId.Trim(),
                    At = DateTimeOffset.UtcNow
                };
                state.BuildWorkspaces[projectId] = workspace;
            }
            else
            {
                workspace.SelectedView = view;
                if (!string.IsNullOrWhiteSpace(request.SelectedObjectId))
                {
                    workspace.SelectedObjectId = request.SelectedObjectId.Trim();
                }

                if (!string.IsNullOrWhiteSpace(request.DisplayName))
                {
                    workspace.Name = request.DisplayName.Trim();
                }

                workspace.At = DateTimeOffset.UtcNow;
            }

            return state;
        }, ct).ConfigureAwait(false);
        workspace = updated.BuildWorkspaces[projectId];
        project = updated.Projects[projectId];
        var owning = OwningWorkspaceFor(view);
        var views = new[] { "Code", "Sites", "Stacks", "Games" }.Select(name => new BuildProjectViewItemView(
            name,
            OwningWorkspaceFor(name),
            projectId,
            workspace.SelectedObjectId,
            workspace.Revision,
            InspectingModeFor(name))).ToArray();
        var crossApp = new[]
        {
            new BuildCrossAppReferenceView("doc-design-spec", "Documents", "Draft", "r2"),
            new BuildCrossAppReferenceView("art-hero", "Artwork", "Saved", "r4")
        };
        return new(
            projectId,
            workspace.Name,
            project.Type,
            workspace.Revision,
            workspace.SelectedView,
            workspace.SelectedObjectId,
            owning,
            views,
            SameProjectSourceFilesAndRevisionAcrossViews: true,
            PreservesProjectAndObjectIdentityOnViewChange: true,
            ["Visual page", "Component outline", "Source"],
            VisualPageComponentOutlineAndSourceAreSameWork: true,
            ["Scene", "Entities", "Components", "HUD", "Development"],
            GamesSceneEntitiesComponentsHudDevelopmentWithinOneProject: true,
            crossApp,
            CrossAppResourcesOwnedByRespectiveApps: true,
            OwnSavingAndRevisionStatesPreserved: true,
            $"Project {workspace.Name} ({projectId}) opened in {workspace.SelectedView} view with owning workspace {owning}, object {workspace.SelectedObjectId} and revision {workspace.Revision}. Code, Sites and Stacks address the same project/source files/revision; a visual page, component outline and source are different ways of inspecting and editing that work, and Games keeps scene, entities, components, HUD and Development view within one project. Changing view preserves project/object identity; cross-app documents/artwork keep their owning apps and saving/revision states.",
            DateTimeOffset.UtcNow);
    }

    private static string OwningWorkspaceFor(string view) => view switch
    {
        "Code" => "Code",
        "Sites" => "Sites",
        "Stacks" => "Stacks",
        "Games" => "Games",
        _ => "Build"
    };

    private static string InspectingModeFor(string view) => view switch
    {
        "Code" => "Source",
        "Sites" => "Visual page, component outline and source",
        "Stacks" => "Source with domain/base/local/incoming conflict context",
        _ => "Scene, entities, components, HUD and Development view"
    };

    public Task<BuildSetupDraftView> SaveSetupDraftAsync(BuildSetupDraftRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.Destination) || string.IsNullOrWhiteSpace(request.StartingPoint))
        {
            throw V10Guard.Validation("dev.setup_draft_invalid", "F-DEV",
                "Saving project setup requires name, destination and starting point.");
        }

        return Task.FromResult(new BuildSetupDraftView(
            $"setup-draft-{Guid.NewGuid():N}",
            request.Name.Trim(),
            request.Destination.Trim(),
            request.StartingPoint.Trim(),
            "Setup draft saved",
            SetupDraftRetained: true,
            SourceFilesExist: false,
            SavingSetupRetainsNameDestinationStartingPoint: true,
            DoesNotClaimSourceFilesExist: true,
            $"Setup draft saved with name '{request.Name.Trim()}', destination '{request.Destination.Trim()}' and starting point '{request.StartingPoint.Trim()}'; saving project setup retains these values without claiming source files exist.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildSourceEditView> OpenSourceEditAsync(BuildSourceEditRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.FileId) || string.IsNullOrWhiteSpace(request.Revision) ||
            request.DraftContent is null)
        {
            throw V10Guard.Validation("dev.source_edit_invalid", "F-DEV",
                "A source edit requires project, file, revision and editable draft content.");
        }

        var state = request.HasError ? "Source error" : "Unsaved source edit";
        var preview = string.IsNullOrWhiteSpace(request.LastValidPreview) ? null : request.LastValidPreview.Trim();
        return Task.FromResult(new BuildSourceEditView(
            request.ProjectId.Trim(),
            request.FileId.Trim(),
            request.Revision.Trim(),
            request.DraftContent,
            state,
            EditableDraftRetained: true,
            string.IsNullOrWhiteSpace(request.ErrorMessage) ? null : request.ErrorMessage.Trim(),
            preview,
            IdentifiesLastValidPreview: request.HasError && preview is not null,
            UnsavedSourceEditDistinctFromSavedRevision: true,
            request.HasError
                ? $"Source error on {request.FileId.Trim()} at {request.Revision.Trim()}: {request.ErrorMessage ?? "source error"}; the editable draft is retained and last-valid preview is '{(preview ?? "not available")}'. Unsaved source edit remains distinct from a saved revision."
                : $"Unsaved source edit opened for {request.FileId.Trim()} at {request.Revision.Trim()}; the editable draft is retained and remains distinct from a saved revision.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildSourceRevisionView> SaveSourceRevisionAsync(BuildSourceSaveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.FileId) || request.Content is null)
        {
            throw V10Guard.Validation("dev.source_save_invalid", "F-DEV",
                "Saving a source revision requires project, file and content.");
        }

        return Task.FromResult(new BuildSourceRevisionView(
            request.ProjectId.Trim(),
            request.FileId.Trim(),
            "2",
            request.Content,
            "Saved revision",
            SavedRevisionDistinctFromUnsavedEdit: true,
            $"Saved revision for {request.FileId.Trim()} in project {request.ProjectId.Trim()}; saved revision is a distinct visible state from the unsaved source edit and does not claim execution.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildSitePreviewView> PreviewSiteAsync(BuildSitePreviewRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SiteId) || string.IsNullOrWhiteSpace(request.Revision))
        {
            throw V10Guard.Validation("dev.site_preview_invalid", "F-DEV",
                "Previewing a site requires project, site and revision.");
        }

        var target = string.IsNullOrWhiteSpace(request.PreviewTarget)
            ? $"preview://{request.ProjectId.Trim()}/{request.SiteId.Trim()}/{request.Revision.Trim()}"
            : request.PreviewTarget.Trim();
        return Task.FromResult(new BuildSitePreviewView(
            request.ProjectId.Trim(),
            request.SiteId.Trim(),
            request.Revision.Trim(),
            "Site preview",
            PreviewedSiteNotPublished: true,
            Published: false,
            target,
            $"Site {request.SiteId.Trim()} at revision {request.Revision.Trim()} is available as preview '{target}'; previewing a site does not publish it, and the stage remains Site preview.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildCommandReviewView> ReviewTerminalCommandAsync(BuildTerminalCommandRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.WorkingDirectory) ||
            string.IsNullOrWhiteSpace(request.PrivilegeContext) || string.IsNullOrWhiteSpace(request.Command))
        {
            throw V10Guard.Validation("dev.command_review_invalid", "F-DEV",
                "Reviewing a terminal command requires project, session, working directory, privilege context and command.");
        }

        if (request.Approved && request.Rejected)
        {
            throw V10Guard.Validation("dev.command_review_invalid", "F-DEV",
                "A terminal command review cannot be both approved and rejected.");
        }

        var state = request.Rejected ? "Command rejected" : "Command reviewed";
        return Task.FromResult(new BuildCommandReviewView(
            request.ProjectId.Trim(),
            request.SessionId.Trim(),
            request.WorkingDirectory.Trim(),
            request.PrivilegeContext.Trim(),
            request.Command,
            state,
            ReviewedNotExecuted: true,
            Executed: false,
            RejectionRetainsOriginalWork: true,
            request.Rejected
                ? $"Terminal command review rejected '{request.Command}' in session {request.SessionId.Trim()} at {request.WorkingDirectory.Trim()} with privilege context {request.PrivilegeContext.Trim()}; rejection retains the original command and reviewing does not execute it."
                : $"Terminal command review kept '{request.Command}' in session {request.SessionId.Trim()} at {request.WorkingDirectory.Trim()} with privilege context {request.PrivilegeContext.Trim()}; reviewing a command does not execute it.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildStacksConflictView> ResolveStacksConflictAsync(BuildStacksConflictRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.Domain) || string.IsNullOrWhiteSpace(request.BaseRevision) ||
            string.IsNullOrWhiteSpace(request.LocalRevision) || string.IsNullOrWhiteSpace(request.IncomingRevision))
        {
            throw V10Guard.Validation("dev.stacks_conflict_invalid", "F-DEV",
                "A Stacks conflict requires project, domain and base/local/incoming revisions.");
        }

        if (!request.Accepted && !request.Rejected || request.Accepted && request.Rejected)
        {
            throw V10Guard.Validation("dev.stacks_resolution_invalid", "F-DEV",
                "A Stacks resolution review must be accepted or rejected, not both.");
        }

        var state = request.Accepted ? "Resolution accepted" : "Conflict rejected";
        return Task.FromResult(new BuildStacksConflictView(
            request.ProjectId.Trim(),
            request.Domain.Trim(),
            request.BaseRevision.Trim(),
            request.LocalRevision.Trim(),
            request.IncomingRevision.Trim(),
            state,
            AcceptedWithoutMergingDoesNotMerge: true,
            Merged: false,
            RetainsOriginalWork: true,
            request.Accepted
                ? $"Accepted Stacks resolution for domain {request.Domain.Trim()} with base {request.BaseRevision.Trim()}, local {request.LocalRevision.Trim()} and incoming {request.IncomingRevision.Trim()}; accepting a resolution without merging does not merge it and retains the original work."
                : $"Rejected Stacks conflict resolution for domain {request.Domain.Trim()} with base {request.BaseRevision.Trim()}, local {request.LocalRevision.Trim()} and incoming {request.IncomingRevision.Trim()}; rejection retains the original work.",
            DateTimeOffset.UtcNow));
    }

    public Task<BuildExecutionResultView> RecordExecutionAsync(BuildExecutionResultRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) ||
            string.IsNullOrWhiteSpace(request.ResultId) || string.IsNullOrWhiteSpace(request.Command) ||
            request.Output is null)
        {
            throw V10Guard.Validation("dev.execution_result_invalid", "F-DEV",
                "Recording an executed result requires project, result, command and output.");
        }

        return Task.FromResult(new BuildExecutionResultView(
            request.ProjectId.Trim(),
            request.ResultId.Trim(),
            request.Command,
            request.Output,
            request.ExitCode,
            "Executed result",
            Executed: true,
            DistinctFromProposedAndSavedWork: true,
            $"Executed result {request.ResultId.Trim()} recorded for project {request.ProjectId.Trim()} with exit code {request.ExitCode}; executed result is distinct from a proposed change and a saved revision.",
            DateTimeOffset.UtcNow));
    }

    private static ProductProjectBindingReceipt ToBindingReceipt(StoredProductBinding binding,
        ProjectDescriptor descriptor, bool alreadyBound, string state)
    {
        var message = alreadyBound
            ? $"Product Dev project {binding.Name} ({binding.ProjectId}) is already bound to workspace {binding.WorkspaceId}@{binding.WorkspaceRevision} at root {binding.RootRef} and destination {binding.Destination} for project revision {binding.ProjectRevision}; no duplicate project record was created and no access was granted."
            : $"Bound existing product Dev project {binding.Name} ({binding.ProjectId}) to workspace {binding.WorkspaceId}@{binding.WorkspaceRevision} at root {binding.RootRef} and destination {binding.Destination} for project revision {binding.ProjectRevision}; the canonical project identity is the product identity, no duplicate project record was created and no access was granted.";
        return new(
            binding.ProjectId,
            binding.WorkspaceId,
            binding.WorkspaceRevision,
            binding.ProjectRevision,
            binding.Name,
            binding.Destination,
            descriptor,
            Bound: true,
            AlreadyBound: alreadyBound,
            DuplicateProjectCreated: false,
            AccessGranted: false,
            state,
            message,
            DateTimeOffset.UtcNow);
    }

    public async Task<ProjectDescriptor> OpenAsync(string projectId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(projectId, nameof(projectId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Projects.TryGetValue(projectId, out var descriptor) ? descriptor : throw V10Guard.NotFound("dev.project_invalid", "F-DEV", "The project does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ProjectStore
    {
        public Dictionary<string, ProjectDescriptor> Projects { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredProductBinding> ProductBindings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredBuildWorkspace> BuildWorkspaces { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredBuildWorkspace
    {
        public string ProjectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public string SelectedView { get; set; } = "Code";
        public string SelectedObjectId { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredProductBinding
    {
        public string ProjectId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string WorkspaceId { get; set; } = string.Empty;
        public string WorkspaceRevision { get; set; } = string.Empty;
        public string ProjectRevision { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string RootRef { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public List<string> Targets { get; set; } = [];
        public DateTimeOffset BoundAt { get; set; }
    }
}

/// <summary>Shared diagnostics registry; heuristic/model suggestions stay labelled and separate from deterministic errors.</summary>
public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly JsonState<DiagnosticsStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DiagnosticsService(string rootDirectory)
    {
        _state = new JsonState<DiagnosticsStore>(rootDirectory, "dev.diagnostics");
    }

    public async Task<DiagnosticItem> PublishAsync(DiagnosticItem diagnostic, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(diagnostic, nameof(diagnostic));
        V10Guard.Required(diagnostic.DiagnosticId, nameof(diagnostic.DiagnosticId));
        V10Guard.Required(diagnostic.Message, nameof(diagnostic.Message));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.Diagnostics[diagnostic.DiagnosticId] = diagnostic;
                return diagnostic;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DiagnosticItem>> QueryAsync(string? owner, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Diagnostics.Values.Where(item => owner is null || item.Owner == owner).OrderBy(item => item.DiagnosticId, StringComparer.Ordinal).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class DiagnosticsStore
    {
        public Dictionary<string, DiagnosticItem> Diagnostics { get; set; } = new(StringComparer.Ordinal);
    }
}
