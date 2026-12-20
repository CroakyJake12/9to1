using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>
/// Platform host owns applications, runtime instances, windows, surfaces, workspaces and navigation.
/// Closing a window ends only the view; it never deletes canonical resources or cancels durable work.
/// </summary>
public sealed class PlatformHost : IPlatformHost, IContextualAgentService
{
    private readonly JsonState<PlatformState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly IResourceLeaseService? _leases;
    private readonly IDurableJobService? _jobs;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PlatformHost(string rootDirectory, IPermissionAuthority permissions, IAuditService audit,
        IResourceLeaseService? leases = null, IDurableJobService? jobs = null)
    {
        _state = new JsonState<PlatformState>(rootDirectory, "platform.host");
        _permissions = permissions;
        _audit = audit;
        _leases = leases;
        _jobs = jobs;
    }

    public async Task<ContextualAgentRuntimeView> RegisterAsync(ContextualAgentRegistration registration,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(registration, nameof(registration));
        V10Guard.Required(registration.AgentId, nameof(registration.AgentId));
        V10Guard.Required(registration.DisplayName, nameof(registration.DisplayName));
        V10Guard.Required(registration.Version, nameof(registration.Version));
        V10Guard.Required(registration.WorkspaceId, nameof(registration.WorkspaceId));
        if (!registration.AgentId.StartsWith("agent.", StringComparison.Ordinal) || registration.AgentId.Length <= 6)
        {
            throw V10Guard.Validation("contextual-agent.agent_id_invalid", "F-PLAT",
                "A contextual-agent identifier must use the stable 'agent.<name>' form.");
        }

        if (!SemVer.TryParse(registration.Version, out _))
        {
            throw V10Guard.Validation("contextual-agent.version_invalid", "F-PLAT",
                "A contextual-agent version must be semantic.");
        }

        if (!string.Equals(registration.Visibility, "shared", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(registration.Visibility, "private", StringComparison.OrdinalIgnoreCase))
            {
                throw V10Guard.Denied("contextual-agent.private_runtime_forbidden", "F-PLAT",
                    "Private contextual-agent runtimes cannot be registered; shared runtime visibility is required.", ctx.TraceId);
            }

            throw V10Guard.Validation("contextual-agent.visibility_invalid", "F-PLAT",
                "A contextual-agent runtime must use shared visibility.");
        }

        if (registration.EntryPoints.Count == 0 || registration.EntryPoints.Any(string.IsNullOrWhiteSpace) ||
            registration.EntryPoints.Distinct(StringComparer.Ordinal).Count() != registration.EntryPoints.Count)
        {
            throw V10Guard.Validation("contextual-agent.entrypoints_invalid", "F-PLAT",
                "A contextual agent needs distinct non-empty entry points.");
        }

        if (registration.RequiredCapabilities.Count == 0 ||
            registration.RequiredCapabilities.Any(string.IsNullOrWhiteSpace) ||
            registration.RequiredCapabilities.Distinct(StringComparer.Ordinal).Count() != registration.RequiredCapabilities.Count)
        {
            throw V10Guard.Validation("contextual-agent.capabilities_invalid", "F-PLAT",
                "A contextual agent needs distinct declared required capabilities.");
        }

        var durableWork = (registration.DurableWorkRefs ?? []).Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal).ToArray();
        await RequireAsync("platform.contextual-agent.register",
            new ResourceRef(registration.AgentId, "platform", "contextual-agent"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updated = await _state.MutateAsync(state =>
            {
                if (state.ContextualAgents.TryGetValue(registration.AgentId, out var existing))
                {
                    var previousVersion = existing.ActiveVersion ?? existing.InstalledVersion;
                    var previousWorkspace = existing.ActiveWorkspaceId ?? existing.InstalledWorkspaceId;
                    if (!string.IsNullOrWhiteSpace(existing.ActiveVersion))
                    {
                        existing.PreservedVersion = existing.ActiveVersion;
                        existing.PreservedWorkspaceId = existing.ActiveWorkspaceId;
                    }

                    existing.DisplayName = registration.DisplayName;
                    existing.InstalledVersion = registration.Version;
                    existing.InstalledWorkspaceId = registration.WorkspaceId;
                    existing.PreviousVersion = previousVersion;
                    existing.PreviousWorkspaceId = previousWorkspace;
                    existing.RequiredCapabilities = registration.RequiredCapabilities.ToArray();
                    existing.DeclaredEntryPoints = registration.EntryPoints.ToArray();
                    existing.DurableWorkRefs = durableWork.Length > 0
                        ? existing.DurableWorkRefs.Concat(durableWork).Distinct(StringComparer.Ordinal).ToArray()
                        : existing.DurableWorkRefs;
                    if (string.IsNullOrWhiteSpace(existing.EntryPoint))
                    {
                        existing.EntryPoint = registration.EntryPoints[0];
                    }

                    if (!string.Equals(existing.State, "running", StringComparison.Ordinal))
                    {
                        existing.State = "installed";
                        existing.Ready = false;
                        existing.RegistrationReady = true;
                        existing.ActiveVersion = null;
                        existing.ActiveWorkspaceId = null;
                    }

                    existing.UpdatedAt = DateTimeOffset.UtcNow;
                    AddAgentReceipt(existing, "registered", existing.State, registration.Version,
                        registration.WorkspaceId, existing.GrantedCapabilities, existing.State != "failed",
                        releasedResources: false, previousVersion, previousWorkspace, durableWork,
                        message: $"Contextual agent {registration.AgentId} registered at version {registration.Version} in workspace {registration.WorkspaceId}.");
                    return existing;
                }

                var created = new StoredContextualAgent
                {
                    AgentId = registration.AgentId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    DisplayName = registration.DisplayName,
                    RuntimeId = $"runtime-{registration.AgentId}-{state.ContextualAgentSequence + 1}",
                    State = "installed",
                    InstalledVersion = registration.Version,
                    InstalledWorkspaceId = registration.WorkspaceId,
                    EntryPoint = registration.EntryPoints[0],
                    DeclaredEntryPoints = registration.EntryPoints.ToArray(),
                    RequiredCapabilities = registration.RequiredCapabilities.ToArray(),
                    DurableWorkRefs = durableWork,
                    RegistrationReady = true,
                    Ready = false,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    Message = $"Contextual agent {registration.AgentId} registered as installed; activation uses granted capabilities, not app registration."
                };
                state.ContextualAgentSequence++;
                AddAgentReceipt(created, "registered", "installed", registration.Version,
                    registration.WorkspaceId, [], readyRegistration: true, releasedResources: false,
                    previousVersion: null, previousWorkspace: null, durableWork,
                    message: created.Message);
                state.ContextualAgents[registration.AgentId] = created;
                state.Apps[registration.AgentId] = new ApplicationRegistration(
                    registration.AgentId, registration.DisplayName, registration.Version,
                    registration.EntryPoints.ToArray(), registration.RequiredCapabilities.ToArray(), [],
                    ["linux-x64", "windows-x64", "macos-arm64"]);
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("contextual_agent.registered", ctx,
                new ResourceRef(registration.AgentId, "platform", "contextual-agent"), "installed", ct).ConfigureAwait(false);
            return ToContextualAgentView(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextualAgentRuntimeView> InspectAsync(string agentId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(agentId, nameof(agentId));
        var current = await ReadContextualAgentAsync(agentId, ctx, ct).ConfigureAwait(false);
        return ToContextualAgentView(current);
    }

    public async Task<IReadOnlyList<ContextualAgentRuntimeView>> ListAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var agents = await _state.ReadAsync(state => state.ContextualAgents.Values
                .Where(agent => string.Equals(agent.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                .OrderBy(agent => agent.AgentId, StringComparer.Ordinal)
                .Select(ToContextualAgentView).ToArray(), ct).ConfigureAwait(false);
            return agents;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextualAgentRuntimeView> ActivateAsync(string agentId, ContextualAgentStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(agentId, nameof(agentId));
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.EntryPoint, nameof(request.EntryPoint));
        var failedComponent = request.FailedComponent?.Trim() ?? string.Empty;
        var failedRemedy = request.FailedRemedy?.Trim() ?? string.Empty;
        if ((failedComponent.Length == 0) != (failedRemedy.Length == 0))
        {
            throw V10Guard.Validation("contextual-agent.failure_detail_required", "F-PLAT",
                "A forced startup failure must name both the component and the remedy.");
        }

        await RequireAsync("platform.contextual-agent.activate",
            new ResourceRef(agentId, "platform", "contextual-agent"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _state.ReadAsync(state =>
                state.ContextualAgents.TryGetValue(agentId, out var found) ? found : null, ct).ConfigureAwait(false);
            if (current is null)
            {
                throw V10Guard.NotFound("contextual-agent.not_found", "F-PLAT",
                    "The contextual agent is not registered.");
            }

            if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.NotFound("contextual-agent.not_found", "F-PLAT",
                    "The contextual agent is not registered for this principal.");
            }

            if (!current.DeclaredEntryPoints.Contains(request.EntryPoint, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("contextual-agent.entry_point_unknown", "F-PLAT",
                    "The contextual agent does not declare this entry point.");
            }

            var granted = new List<string>();
            foreach (var capability in current.RequiredCapabilities)
            {
                var decision = await _permissions.EvaluateAsync(
                    new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version,
                        new ResourceRef(agentId, "platform", "contextual-agent"), ctx.Scope, ["use"],
                        EffectClass.LocalWrite),
                    ctx, ct).ConfigureAwait(false);
                if (decision.Kind != PolicyDecisionKind.Allow)
                {
                    throw V10Guard.Denied("contextual-agent.capability_not_granted", "F-PLAT",
                        $"Activation requires granted capability '{capability}'; app registration alone does not grant activation.",
                        ctx.TraceId);
                }

                granted.Add(capability);
            }

            var oldLeaseId = current.LeaseId;
            if (failedComponent.Length > 0)
            {
                if (!string.IsNullOrWhiteSpace(oldLeaseId) && _leases is not null)
                {
                    await ReleaseLeaseIfPresentAsync(oldLeaseId, ctx, ct).ConfigureAwait(false);
                }

                var failed = await _state.MutateAsync(state =>
                {
                    var target = state.ContextualAgents[agentId];
                    var previousVersion = target.ActiveVersion ?? target.PreviousVersion;
                    var previousWorkspace = target.ActiveWorkspaceId ?? target.PreviousWorkspaceId;
                    if (!string.IsNullOrWhiteSpace(target.ActiveVersion))
                    {
                        target.PreservedVersion = target.ActiveVersion;
                        target.PreservedWorkspaceId = target.ActiveWorkspaceId;
                        target.PreviousVersion = target.ActiveVersion;
                        target.PreviousWorkspaceId = target.ActiveWorkspaceId;
                    }

                    target.LeaseId = null;
                    target.AllocatedResources = [];
                    target.State = "failed";
                    target.Ready = false;
                    target.RegistrationReady = false;
                    target.ActiveVersion = target.PreservedVersion;
                    target.ActiveWorkspaceId = target.PreservedWorkspaceId;
                    target.FailureComponent = failedComponent;
                    target.FailureRemedy = failedRemedy;
                    target.EntryPoint = request.EntryPoint;
                    target.UpdatedAt = DateTimeOffset.UtcNow;
                    target.Message =
                        $"Startup failed at component '{failedComponent}'; remedy: {failedRemedy}. The failed start is not a ready registration; the previous version/workspace is preserved.";
                    AddAgentReceipt(target, "activation-failed", "failed", target.InstalledVersion,
                        request.WorkspaceId ?? target.InstalledWorkspaceId, granted, readyRegistration: false,
                        releasedResources: !string.IsNullOrWhiteSpace(oldLeaseId), previousVersion,
                        previousWorkspace, target.DurableWorkRefs, message: target.Message,
                        failureComponent: failedComponent, failureRemedy: failedRemedy);
                    return target;
                }, ct).ConfigureAwait(false);
                await AuditAsync("contextual_agent.start_failed", ctx,
                    new ResourceRef(agentId, "platform", "contextual-agent"), "failed", ct).ConfigureAwait(false);
                return ToContextualAgentView(failed);
            }

            ResourceLease? newLease = null;
            if (_leases is not null)
            {
                newLease = await _leases.AcquireAsync(
                    new ResourceLeaseRequest(agentId, "thread", 1, "thread", 3600), ctx, ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(oldLeaseId) && !string.Equals(oldLeaseId, newLease?.LeaseId, StringComparison.Ordinal) &&
                _leases is not null)
            {
                await ReleaseLeaseIfPresentAsync(oldLeaseId, ctx, ct).ConfigureAwait(false);
            }

            var updated = await _state.MutateAsync(state =>
            {
                var target = state.ContextualAgents[agentId];
                var previousVersion = target.ActiveVersion ?? target.PreviousVersion;
                var previousWorkspace = target.ActiveWorkspaceId ?? target.PreviousWorkspaceId;
                if (!string.IsNullOrWhiteSpace(target.ActiveVersion))
                {
                    target.PreservedVersion = target.ActiveVersion;
                    target.PreservedWorkspaceId = target.ActiveWorkspaceId;
                    target.PreviousVersion = target.ActiveVersion;
                    target.PreviousWorkspaceId = target.ActiveWorkspaceId;
                }

                target.EntryPoint = request.EntryPoint;
                target.InstalledWorkspaceId = request.WorkspaceId ?? target.InstalledWorkspaceId;
                target.ActiveVersion = target.InstalledVersion;
                target.ActiveWorkspaceId = request.WorkspaceId ?? target.InstalledWorkspaceId;
                target.State = "running";
                target.Ready = true;
                target.RegistrationReady = true;
                target.GrantedCapabilities = granted.ToArray();
                target.LeaseId = newLease?.LeaseId;
                target.AllocatedResources = newLease is null ? [] : [newLease.LeaseId];
                target.FailureComponent = null;
                target.FailureRemedy = null;
                target.UpdatedAt = DateTimeOffset.UtcNow;
                target.Message =
                    $"Contextual agent {agentId} is running version {target.ActiveVersion} in workspace {target.ActiveWorkspaceId} with granted capabilities.";
                AddAgentReceipt(target, "activated", "running", target.ActiveVersion!, target.ActiveWorkspaceId!,
                    granted, readyRegistration: true, releasedResources: !string.IsNullOrWhiteSpace(oldLeaseId),
                    previousVersion, previousWorkspace, target.DurableWorkRefs, message: target.Message);
                return target;
            }, ct).ConfigureAwait(false);
            await AuditAsync("contextual_agent.activated", ctx,
                new ResourceRef(agentId, "platform", "contextual-agent"), "running", ct).ConfigureAwait(false);
            return ToContextualAgentView(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextualAgentRuntimeView> StopAsync(string agentId, string reason, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(agentId, nameof(agentId));
        V10Guard.Required(reason, nameof(reason));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _state.ReadAsync(state =>
                state.ContextualAgents.TryGetValue(agentId, out var found) ? found : null, ct).ConfigureAwait(false);
            if (current is null ||
                !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.NotFound("contextual-agent.not_found", "F-PLAT",
                    "The contextual agent is not registered for this principal.");
            }

            if (!string.Equals(current.State, "running", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("contextual-agent.not_running", "F-PLAT",
                    "Only a running contextual agent can be stopped.", ctx.TraceId);
            }

            var leaseId = current.LeaseId;
            var released = !string.IsNullOrWhiteSpace(leaseId) && _leases is not null;
            if (released)
            {
                await ReleaseLeaseIfPresentAsync(leaseId!, ctx, ct).ConfigureAwait(false);
            }

            var updated = await _state.MutateAsync(state =>
            {
                var target = state.ContextualAgents[agentId];
                target.PreservedVersion = target.ActiveVersion ?? target.PreservedVersion;
                target.PreservedWorkspaceId = target.ActiveWorkspaceId ?? target.PreservedWorkspaceId;
                target.PreviousVersion = target.ActiveVersion ?? target.PreviousVersion;
                target.PreviousWorkspaceId = target.ActiveWorkspaceId ?? target.PreviousWorkspaceId;
                target.State = "stopped";
                target.Ready = false;
                target.RegistrationReady = true;
                target.ActiveVersion = null;
                target.ActiveWorkspaceId = null;
                target.LeaseId = null;
                target.AllocatedResources = [];
                target.UpdatedAt = DateTimeOffset.UtcNow;
                target.Message = $"Contextual agent {agentId} stopped ({reason.Trim()}); runtime resources were released.";
                AddAgentReceipt(target, "stopped", "stopped", target.InstalledVersion,
                    target.InstalledWorkspaceId, target.GrantedCapabilities, readyRegistration: true,
                    releasedResources: released, target.PreviousVersion, target.PreviousWorkspaceId,
                    target.DurableWorkRefs, message: target.Message);
                return target;
            }, ct).ConfigureAwait(false);
            await AuditAsync("contextual_agent.stopped", ctx,
                new ResourceRef(agentId, "platform", "contextual-agent"), "stopped", ct).ConfigureAwait(false);
            return ToContextualAgentView(updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ContextualAgentHostCloseReceipt> CloseHostAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await RequireAsync("platform.contextual-agent.activate",
            new ResourceRef("host", "platform", "contextual-agent-host"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var toRelease = new List<string>();
            var agentIds = new List<string>();
            var durableRefs = new HashSet<string>(StringComparer.Ordinal);
            var stopped = await _state.MutateAsync(state =>
            {
                var count = 0;
                foreach (var target in state.ContextualAgents.Values
                    .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                    .OrderBy(item => item.AgentId, StringComparer.Ordinal))
                {
                    agentIds.Add(target.AgentId);
                    foreach (var reference in target.DurableWorkRefs) durableRefs.Add(reference);
                    var wasRunning = string.Equals(target.State, "running", StringComparison.Ordinal);
                    if (wasRunning)
                    {
                        count++;
                        if (!string.IsNullOrWhiteSpace(target.LeaseId)) toRelease.Add(target.LeaseId!);
                        target.PreservedVersion = target.ActiveVersion ?? target.PreservedVersion;
                        target.PreservedWorkspaceId = target.ActiveWorkspaceId ?? target.PreservedWorkspaceId;
                        target.PreviousVersion = target.ActiveVersion ?? target.PreviousVersion;
                        target.PreviousWorkspaceId = target.ActiveWorkspaceId ?? target.PreviousWorkspaceId;
                        target.State = "stopped";
                        target.Ready = false;
                        target.RegistrationReady = true;
                        target.ActiveVersion = null;
                        target.ActiveWorkspaceId = null;
                        target.LeaseId = null;
                        target.AllocatedResources = [];
                    }

                    target.UpdatedAt = DateTimeOffset.UtcNow;
                    target.Message = wasRunning
                        ? "The runtime host closed; the contextual agent stopped and released resources while durable work references remain preserved."
                        : "The runtime host closed; the contextual agent state and durable work references remain preserved.";
                    AddAgentReceipt(target, "host-closed", target.State, target.InstalledVersion,
                        target.InstalledWorkspaceId, target.GrantedCapabilities, target.RegistrationReady,
                        releasedResources: wasRunning,
                        target.PreviousVersion, target.PreviousWorkspaceId, target.DurableWorkRefs,
                        message: target.Message);
                }

                return count;
            }, ct).ConfigureAwait(false);

            foreach (var leaseId in toRelease)
            {
                await ReleaseLeaseIfPresentAsync(leaseId, ctx, ct).ConfigureAwait(false);
            }

            if (_jobs is not null)
            {
                var jobs = await _jobs.ListAsync(ctx.Principal.PrincipalId, ctx, ct).ConfigureAwait(false);
                foreach (var job in jobs) durableRefs.Add(job.JobId);
            }

            var receipt = new ContextualAgentHostCloseReceipt(
                $"agent-host-close-{Guid.NewGuid():N}",
                stopped,
                ReleasedResources: toRelease.Count > 0,
                DurableWorkPreserved: true,
                DurableWorkRefs: durableRefs.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                AgentIds: agentIds,
                DateTimeOffset.UtcNow);
            await AuditAsync("contextual_agent.host_closed", ctx,
                new ResourceRef("host", "platform", "contextual-agent-host"), "stopped", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredContextualAgent> ReadContextualAgentAsync(string agentId, RequestContext ctx,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await _state.ReadAsync(state =>
                state.ContextualAgents.TryGetValue(agentId, out var found) ? found : null, ct).ConfigureAwait(false);
            if (current is null ||
                !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            {
                throw V10Guard.NotFound("contextual-agent.not_found", "F-PLAT",
                    "The contextual agent is not registered for this principal.");
            }

            return current;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReleaseLeaseIfPresentAsync(string leaseId, RequestContext ctx, CancellationToken ct)
    {
        if (_leases is null) return;
        try
        {
            await _leases.ReleaseAsync(leaseId, ctx, ct).ConfigureAwait(false);
        }
        catch (V10Exception exception) when (exception.Error.Category == ErrorCategory.NotFound)
        {
            // Already released by an earlier host/stop path.
        }
    }

    private static void AddAgentReceipt(StoredContextualAgent target, string eventName, string state, string version,
        string? workspaceId, IReadOnlyList<string> grantedCapabilities, bool readyRegistration,
        bool releasedResources, string? previousVersion, string? previousWorkspace,
        IReadOnlyList<string> durableWorkRefs, string? message = null,
        string? failureComponent = null, string? failureRemedy = null)
    {
        target.Receipts.Add(new ContextualAgentLifecycleReceipt(
            $"agent-receipt-{Guid.NewGuid():N}",
            target.AgentId,
            target.RuntimeId,
            eventName,
            state,
            version,
            workspaceId,
            grantedCapabilities.ToArray(),
            readyRegistration,
            releasedResources,
            DurableWorkPreserved: true,
            failureComponent ?? target.FailureComponent,
            failureRemedy ?? target.FailureRemedy,
            previousVersion,
            previousWorkspace,
            durableWorkRefs.ToArray(),
            DateTimeOffset.UtcNow));
    }

    private static ContextualAgentRuntimeView ToContextualAgentView(StoredContextualAgent current) =>
        new(
            current.AgentId,
            current.DisplayName,
            current.RuntimeId,
            current.State,
            current.InstalledVersion,
            current.ActiveVersion,
            current.PreviousVersion,
            current.InstalledWorkspaceId,
            current.ActiveWorkspaceId,
            current.PreviousWorkspaceId,
            current.PreservedVersion,
            current.PreservedWorkspaceId,
            current.EntryPoint,
            current.RequiredCapabilities,
            current.GrantedCapabilities,
            current.Ready,
            current.RegistrationReady,
            current.LeaseId,
            current.AllocatedResources,
            current.DurableWorkRefs,
            current.FailureComponent,
            current.FailureRemedy,
            current.Receipts.ToArray(),
            current.Message,
            current.UpdatedAt);

    public async Task<ApplicationRegistration> RegisterApplicationAsync(ApplicationRegistration registration, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(registration, nameof(registration));
        V10Guard.Required(registration.AppId, nameof(registration.AppId));
        V10Guard.Required(registration.DisplayName, nameof(registration.DisplayName));
        if (!registration.AppId.StartsWith("app.", StringComparison.Ordinal) || registration.AppId.Length <= 4)
        {
            throw V10Guard.Validation("platform.app_id_invalid", "F-PLAT", "An application identifier must use the stable 'app.<name>' form.");
        }

        if (!SemVer.TryParse(registration.Version, out _))
        {
            throw V10Guard.Validation("platform.version_invalid", "F-PLAT", "The application version must be a semantic version.");
        }

        if (registration.ResourceTypes.Any(string.IsNullOrWhiteSpace) || registration.ResourceTypes.Count != registration.ResourceTypes.Distinct(StringComparer.Ordinal).Count())
        {
            throw V10Guard.Validation("platform.resource_types_invalid", "F-PLAT", "Application resource types must be distinct non-empty identities.");
        }

        if (registration.Routes is not null)
        {
            var routes = registration.Routes;
            if (routes.Any(route => string.IsNullOrWhiteSpace(route.RouteId) || string.IsNullOrWhiteSpace(route.Kind) ||
                                    string.IsNullOrWhiteSpace(route.ResourceType) || string.IsNullOrWhiteSpace(route.Target)) ||
                routes.Select(route => route.RouteId).Distinct(StringComparer.Ordinal).Count() != routes.Count)
            {
                throw V10Guard.Validation("platform.route_invalid", "F-PLAT", "Every application route needs a unique identity, kind, resource type and target.");
            }

            if (routes.Any(route => route.Kind is not ("open" or "create")))
            {
                throw V10Guard.Validation("platform.route_invalid", "F-PLAT", "An application route kind must be open or create.");
            }

            if (routes.Any(route => !registration.ResourceTypes.Contains(route.ResourceType, StringComparer.Ordinal)))
            {
                throw V10Guard.Validation("platform.route_type_unknown", "F-PLAT", "An application route targets a resource type the app does not declare.");
            }

            foreach (var type in registration.ResourceTypes)
            {
                if (!routes.Any(route => route.Kind == "open" && route.ResourceType == type) ||
                    !routes.Any(route => route.Kind == "create" && route.ResourceType == type))
                {
                    throw V10Guard.Validation("platform.routes_required", "F-PLAT", $"The application must declare open and create routes for resource type '{type}'.");
                }
            }
        }

        if (registration.Actions is not null)
        {
            var actions = registration.Actions;
            if (actions.Any(action => string.IsNullOrWhiteSpace(action.ActionId) || string.IsNullOrWhiteSpace(action.DisplayName) ||
                                      string.IsNullOrWhiteSpace(action.ResourceType) || action.RequiredCapabilities.Count == 0) ||
                actions.Select(action => action.ActionId).Distinct(StringComparer.Ordinal).Count() != actions.Count)
            {
                throw V10Guard.Validation("platform.action_invalid", "F-PLAT", "Every application action needs a unique identity, display name, resource type and required capabilities.");
            }

            if (actions.Any(action => !registration.ResourceTypes.Contains(action.ResourceType, StringComparer.Ordinal)))
            {
                throw V10Guard.Validation("platform.action_type_unknown", "F-PLAT", "An application action targets a resource type the app does not declare.");
            }

            if (actions.Any(action => action.RequiredCapabilities.Any(capability => !registration.RequiredCapabilities.Contains(capability, StringComparer.Ordinal))))
            {
                throw V10Guard.Validation("platform.action_capability_unknown", "F-PLAT", "An application action requires a capability the app registration does not declare.");
            }
        }

        await RequireAsync("platform.app.register", new ResourceRef(registration.AppId, "platform", "application"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Apps[registration.AppId] = registration;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync("app.registration_changed", ctx, new ResourceRef(registration.AppId, "platform", "application"), "allowed", ct).ConfigureAwait(false);
            return registration;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ApplicationRegistration?> FindApplicationAsync(string appId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(appId, nameof(appId));
        return await _state.ReadAsync(
            state => state.Apps.TryGetValue(appId, out var registration) ? registration : null, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ApplicationRegistration>> ListApplicationsAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(
            state => state.Apps.Values.OrderBy(app => app.AppId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
    }

    public async Task<ApplicationResourceResolution> ResolveResourceAsync(string appId, string resourceType, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(appId, nameof(appId));
        V10Guard.Required(resourceType, nameof(resourceType));
        var now = DateTimeOffset.UtcNow;
        var app = await FindApplicationAsync(appId, ctx, ct).ConfigureAwait(false);
        if (app is null)
        {
            return new ApplicationResourceResolution(false, appId, resourceType, "not_registered", At: now);
        }

        if (!app.ResourceTypes.Contains(resourceType, StringComparer.Ordinal))
        {
            return new ApplicationResourceResolution(false, appId, resourceType, "unsupported_type",
                RequiredCapabilities: app.RequiredCapabilities, At: now);
        }

        var routes = app.Routes ?? [];
        var open = routes.FirstOrDefault(route => route.Kind == "open" && route.ResourceType == resourceType);
        var create = routes.FirstOrDefault(route => route.Kind == "create" && route.ResourceType == resourceType);
        var actions = (app.Actions ?? [])
            .Where(action => action.ResourceType == resourceType)
            .Select(action => action.ActionId)
            .ToArray();
        var resolved = open is not null && create is not null;
        return new ApplicationResourceResolution(
            resolved,
            appId,
            resourceType,
            resolved ? "resolved" : "routes_missing",
            open?.RouteId,
            create?.RouteId,
            actions,
            app.RequiredCapabilities,
            now);
    }

    public async Task<IReadOnlyList<RuntimeInstance>> ListInstancesAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(
            state => state.Instances.Values.OrderBy(instance => instance.InstanceId, StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
    }

    public async Task<RuntimeInstance> ActivateAsync(string appId, string entryPoint, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(appId, nameof(appId));
        V10Guard.Required(entryPoint, nameof(entryPoint));
        await RequireAsync("platform.app.activate", new ResourceRef(appId, "platform", "application"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var instance = await _state.MutateAsync(state =>
            {
                if (!state.Apps.TryGetValue(appId, out var registration))
                {
                    throw V10Guard.NotFound("platform.app_not_found", "F-PLAT", "The application is not registered.");
                }

                if (!registration.EntryPoints.Contains(entryPoint, StringComparer.Ordinal))
                {
                    throw V10Guard.Validation("platform.entry_point_unknown", "F-PLAT", "The application does not declare this entry point.");
                }

                var created = new RuntimeInstance(
                    $"runtime-{Guid.NewGuid():N}",
                    appId,
                    "ready",
                    DateTimeOffset.UtcNow,
                    "healthy",
                    registration.RequiredCapabilities);
                state.Instances[created.InstanceId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("app.lifecycle_changed", ctx, new ResourceRef(appId, "platform", "application"), "ready", ct).ConfigureAwait(false);
            return instance;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RuntimeInstance> DeactivateAsync(string instanceId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(instanceId, nameof(instanceId));
        if (mode is not ("graceful" or "stop" or "detach_views"))
        {
            throw V10Guard.Validation("platform.lifecycle_mode_invalid", "F-PLAT", "The deactivation mode must be graceful, stop or detach_views.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Instances.TryGetValue(instanceId, out var instance))
                {
                    throw V10Guard.NotFound("platform.runtime_not_found", "F-PLAT", "The runtime instance is not active.");
                }

                var stopped = instance with { State = "stopped", Health = "stopped" };
                state.Instances.Remove(instanceId);
                if (mode == "detach_views")
                {
                    foreach (var pair in state.Windows.ToList())
                    {
                        if (pair.Value.OwnerApp == instance.AppId && pair.Value.State != WindowState.Closed)
                        {
                            state.Windows[pair.Key] = pair.Value with { State = WindowState.Closed };
                        }
                    }
                }

                return stopped;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Window> OpenWindowAsync(WindowRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.AppId, nameof(request.AppId));
        V10Guard.Required(request.WorkspaceId, nameof(request.WorkspaceId));
        await RequireAsync("platform.window.open", new ResourceRef(request.WorkspaceId, "platform", "workspace"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Apps.ContainsKey(request.AppId))
                {
                    throw V10Guard.NotFound("platform.app_not_found", "F-PLAT", "The application is not registered.");
                }

                if (request.RecoveryKey is not null)
                {
                    var existing = state.Windows.Values.FirstOrDefault(window => window.RecoveryKey == request.RecoveryKey);
                    if (existing is not null)
                    {
                        var restored = existing with { State = WindowState.Visible };
                        state.Windows[restored.WindowId] = restored;
                        return restored;
                    }
                }

                var windowId = $"window-{Guid.NewGuid():N}";
                var kinds = request.Surfaces is { Count: > 0 } ? request.Surfaces : [SurfaceKind.Content];
                var surfaceIds = new List<string>();
                foreach (var kind in kinds)
                {
                    var surface = new Surface(
                        $"surface-{Guid.NewGuid():N}",
                        windowId,
                        kind,
                        "0,0,1280,720",
                        1.0,
                        96.0,
                        $"a11y-{windowId}",
                        "full",
                        kind == SurfaceKind.Content);
                    state.Surfaces[surface.SurfaceId] = surface;
                    surfaceIds.Add(surface.SurfaceId);
                }

                var window = new Window(
                    windowId,
                    request.AppId,
                    surfaceIds,
                    request.WorkspaceId,
                    request.Placement,
                    WindowState.Visible,
                    request.RecoveryKey ?? $"recovery-{Guid.NewGuid():N}");
                state.Windows[windowId] = window;
                return window;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Window> CloseWindowViewAsync(string windowId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(windowId, nameof(windowId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var closed = await _state.MutateAsync(state =>
            {
                if (!state.Windows.TryGetValue(windowId, out var window))
                {
                    throw V10Guard.NotFound("platform.window_not_found", "F-PLAT", "The window does not exist.");
                }

                var result = window with { State = WindowState.Closed };
                state.Windows[windowId] = result;
                return result;
            }, ct).ConfigureAwait(false);
            await AuditAsync("window.closed", ctx, new ResourceRef(windowId, "platform", "window"), "closed", ct).ConfigureAwait(false);
            return closed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Surface> MoveSurfaceAsync(string surfaceId, string targetWindowId, string placement, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        V10Guard.Required(targetWindowId, nameof(targetWindowId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Surfaces.TryGetValue(surfaceId, out var surface))
                {
                    throw V10Guard.NotFound("platform.surface_not_found", "F-PLAT", "The surface does not exist.");
                }

                if (!state.Windows.TryGetValue(targetWindowId, out var target) || target.State == WindowState.Closed)
                {
                    throw V10Guard.NotFound("platform.window_not_found", "F-PLAT", "The target window is not open.");
                }

                if (surface.WindowId != targetWindowId && state.Windows.TryGetValue(surface.WindowId, out var source))
                {
                    state.Windows[source.WindowId] = source with { SurfaceIds = source.SurfaceIds.Where(id => id != surfaceId).ToArray() };
                }

                var moved = surface with { WindowId = targetWindowId };
                state.Surfaces[surfaceId] = moved;
                if (!target.SurfaceIds.Contains(surfaceId, StringComparer.Ordinal))
                {
                    state.Windows[targetWindowId] = target with { SurfaceIds = [.. target.SurfaceIds, surfaceId], Placement = placement };
                }
                else
                {
                    state.Windows[targetWindowId] = target with { Placement = placement };
                }

                return moved;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WorkspaceState> RestoreWorkspaceAsync(string workspaceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workspaceId, nameof(workspaceId));
        await RequireAsync("platform.workspace.read", new ResourceRef(workspaceId, "platform", "workspace"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state =>
            {
                if (state.Workspaces.TryGetValue(workspaceId, out var workspace))
                {
                    return workspace;
                }

                throw V10Guard.NotFound("platform.workspace_not_found", "F-PLAT", "No saved workspace exists for this identity.");
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WorkspaceSaveReceipt> SaveWorkspaceAsync(WorkspaceSaveRequest request, string? expectedRevision, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.WorkspaceId, nameof(request.WorkspaceId));
        await RequireAsync("platform.workspace.write", new ResourceRef(request.WorkspaceId, "platform", "workspace"), ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                var existingRevision = state.Workspaces.TryGetValue(request.WorkspaceId, out var existing) ? existing.Revision : null;
                if (existing is not null && !string.Equals(existingRevision, expectedRevision, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("platform.conflict", "F-PLAT", "The workspace changed since the editor loaded it; compare or reload before saving.", ctx.TraceId);
                }

                var next = existing is null ? "1" : (long.Parse(existing.Revision, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var saved = new WorkspaceState(
                    request.WorkspaceId,
                    request.OwnerApp,
                    request.LayoutRef,
                    request.OpenTabs.ToArray(),
                    request.ActiveTab,
                    request.SelectionRefs.ToArray(),
                    request.RestorePolicy,
                    next);
                state.Workspaces[request.WorkspaceId] = saved;
                return new WorkspaceSaveReceipt(request.WorkspaceId, next, DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            await AuditAsync("workspace.saved", ctx, new ResourceRef(request.WorkspaceId, "platform", "workspace"), "allowed", ct).ConfigureAwait(false);
            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NavigationReceipt> NavigateAsync(NavigationRoute route, bool replace, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(route, nameof(route));
        V10Guard.Required(route.RouteId, nameof(route.RouteId));
        V10Guard.Required(route.ExperienceId, nameof(route.ExperienceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var receipt = await _state.MutateAsync(state =>
            {
                if (!state.Apps.ContainsKey(route.ExperienceId))
                {
                    return new NavigationReceipt(
                        route.RouteId,
                        false,
                        "failed",
                        DateTimeOffset.UtcNow,
                        new ErrorEnvelope("platform.adapter_unsupported", ErrorCategory.Unsupported, "The owning experience is not registered for navigation.", false, "F-PLAT", [new Remedy("repair", "Register or enable the owning experience.")], ctx.TraceId ?? "local"));
                }

                state.NavigationHistory.Add(new NavigationEntry(route.RouteId, route.ExperienceId, route.Resource?.ToString(), route.TabId, route.HistoryEntryId, replace, DateTimeOffset.UtcNow));
                return new NavigationReceipt(route.RouteId, true, "committed", DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
            if (receipt.Committed)
            {
                await AuditAsync("navigation.committed", ctx, new ResourceRef(route.RouteId, route.ExperienceId, "route"), "allowed", ct).ConfigureAwait(false);
            }

            return receipt;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<Window>> ListWindowsAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Windows.Values.Where(window => window.State != WindowState.Closed).ToArray(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Surface> InspectSurfaceAsync(string surfaceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Surfaces.TryGetValue(surfaceId, out var surface) ? surface : throw V10Guard.NotFound("platform.surface_not_found", "F-PLAT", "The surface does not exist."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RequireAsync(string capability, ResourceRef target, RequestContext ctx, CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version, target, ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT", "The principal is not authorised for this platform operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, ResourceRef target, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, target, target.Owner, ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class PlatformState
    {
        public Dictionary<string, ApplicationRegistration> Apps { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, RuntimeInstance> Instances { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Window> Windows { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Surface> Surfaces { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, WorkspaceState> Workspaces { get; set; } = new(StringComparer.Ordinal);
        public List<NavigationEntry> NavigationHistory { get; set; } = [];
        public Dictionary<string, StoredContextualAgent> ContextualAgents { get; set; } = new(StringComparer.Ordinal);
        public int ContextualAgentSequence { get; set; }
    }

    private sealed class StoredContextualAgent
    {
        public string AgentId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string RuntimeId { get; set; } = string.Empty;
        public string State { get; set; } = "installed";
        public string InstalledVersion { get; set; } = string.Empty;
        public string? ActiveVersion { get; set; }
        public string? PreviousVersion { get; set; }
        public string InstalledWorkspaceId { get; set; } = string.Empty;
        public string? ActiveWorkspaceId { get; set; }
        public string? PreviousWorkspaceId { get; set; }
        public string? PreservedVersion { get; set; }
        public string? PreservedWorkspaceId { get; set; }
        public string EntryPoint { get; set; } = string.Empty;
        public IReadOnlyList<string> DeclaredEntryPoints { get; set; } = [];
        public IReadOnlyList<string> RequiredCapabilities { get; set; } = [];
        public IReadOnlyList<string> GrantedCapabilities { get; set; } = [];
        public bool Ready { get; set; }
        public bool RegistrationReady { get; set; }
        public string? LeaseId { get; set; }
        public IReadOnlyList<string> AllocatedResources { get; set; } = [];
        public IReadOnlyList<string> DurableWorkRefs { get; set; } = [];
        public string? FailureComponent { get; set; }
        public string? FailureRemedy { get; set; }
        public List<ContextualAgentLifecycleReceipt> Receipts { get; set; } = [];
        public string? Message { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed record NavigationEntry(string RouteId, string ExperienceId, string? Resource, string TabId, string HistoryEntryId, bool Replace, DateTimeOffset At);
}
