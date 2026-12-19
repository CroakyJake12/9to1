using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Shared people and agents. Assistants persist identity/configuration/
/// conversations; Specialists persist reusable definitions and scoped sources;
/// temporary delegated agents join their parent task as narrowed participants.
/// Opening any entry point returns the same resources and grants without cloning.</summary>
public sealed class SharedAgentIdentityService : ISharedAgentIdentityService
{
    private static readonly string[] EntryPoints = ["Home", "Spaces", "Editor", "AI Studio"];

    private readonly JsonState<SharedAgentStore> _state;
    private readonly IIdentityService _identity;
    private readonly IPermissionAuthority _permissions;
    private readonly IThreadService _threads;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SharedAgentIdentityService(
        string rootDirectory,
        IIdentityService identity,
        IPermissionAuthority permissions,
        IThreadService threads,
        IAuditService audit)
    {
        _state = new JsonState<SharedAgentStore>(rootDirectory, "intel.shared-agents");
        _identity = identity;
        _permissions = permissions;
        _threads = threads;
        _audit = audit;
    }

    public async Task<AgentEntryView> RegisterAssistantAsync(AssistantRegistrationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.AssistantId, nameof(request.AssistantId));
        V10Guard.Required(request.DisplayName, nameof(request.DisplayName));
        V10Guard.NotNull(request.Configuration, nameof(request.Configuration));
        RequireSources(request.Sources);
        await RegisterAgentPrincipalAsync(request.AssistantId, request.DisplayName, ctx, ct).ConfigureAwait(false);
        var grants = await IssueReadGrantsAsync(request.AssistantId, request.Sources, ctx, ct).ConfigureAwait(false);
        var entity = new AgentEntity
        {
            EntityId = request.AssistantId,
            Kind = "assistant",
            OwnerPrincipalId = ctx.Principal.PrincipalId,
            DisplayName = request.DisplayName,
            Configuration = request.Configuration,
            Definition = null,
            Sources = request.Sources.Select(source => source.WithoutRevision()).ToArray(),
            Conversations = request.Conversations.Distinct(StringComparer.Ordinal).ToArray(),
            GrantIds = grants,
            ParentThreadId = null,
            ParentTaskParticipant = false
        };
        await SaveNewAsync(entity, "Registration", ctx, ct).ConfigureAwait(false);
        await AuditAsync("agent.assistant_registered", ctx, entity.EntityId, "registered", ct).ConfigureAwait(false);
        return View(entity, "Registration");
    }

    public async Task<AgentEntryView> OpenAssistantAsync(string assistantId, string entryPoint, RequestContext ctx, CancellationToken ct = default)
    {
        ValidateEntryPoint(entryPoint);
        var entity = await ReadOwnedAsync(assistantId, "assistant", ctx, ct).ConfigureAwait(false);
        return View(entity, entryPoint);
    }

    public async Task<AgentEntryView> ConfigureAssistantAsync(string assistantId, string configuration, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assistantId, nameof(assistantId));
        V10Guard.NotNull(configuration, nameof(configuration));
        var updated = await UpdateAsync(assistantId, "assistant", entity => entity with { Configuration = configuration }, ctx, ct).ConfigureAwait(false);
        await AuditAsync("agent.assistant_configured", ctx, assistantId, "configured", ct).ConfigureAwait(false);
        return View(updated, "Configuration");
    }

    public async Task<AgentEntryView> AttachConversationAsync(string assistantId, string conversationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(assistantId, nameof(assistantId));
        V10Guard.Required(conversationId, nameof(conversationId));
        var updated = await UpdateAsync(assistantId, "assistant", entity => entity with
        {
            Conversations = entity.Conversations.Append(conversationId).Distinct(StringComparer.Ordinal).ToArray()
        }, ctx, ct).ConfigureAwait(false);
        await AuditAsync("agent.assistant_conversation_attached", ctx, assistantId, "attached", ct).ConfigureAwait(false);
        return View(updated, "Conversation");
    }

    public async Task<AgentEntryView> RegisterSpecialistAsync(SpecialistRegistrationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.SpecialistId, nameof(request.SpecialistId));
        V10Guard.Required(request.DisplayName, nameof(request.DisplayName));
        V10Guard.Required(request.Definition, nameof(request.Definition));
        RequireSources(request.Sources);
        await RegisterAgentPrincipalAsync(request.SpecialistId, request.DisplayName, ctx, ct).ConfigureAwait(false);
        var grants = await IssueReadGrantsAsync(request.SpecialistId, request.Sources, ctx, ct).ConfigureAwait(false);
        var entity = new AgentEntity
        {
            EntityId = request.SpecialistId,
            Kind = "specialist",
            OwnerPrincipalId = ctx.Principal.PrincipalId,
            DisplayName = request.DisplayName,
            Configuration = string.Empty,
            Definition = request.Definition,
            Sources = request.Sources.Select(source => source.WithoutRevision()).ToArray(),
            Conversations = [],
            GrantIds = grants,
            ParentThreadId = null,
            ParentTaskParticipant = false
        };
        await SaveNewAsync(entity, "Registration", ctx, ct).ConfigureAwait(false);
        await AuditAsync("agent.specialist_registered", ctx, entity.EntityId, "registered", ct).ConfigureAwait(false);
        return View(entity, "Registration");
    }

    public async Task<AgentEntryView> OpenSpecialistAsync(string specialistId, string entryPoint, RequestContext ctx, CancellationToken ct = default)
    {
        ValidateEntryPoint(entryPoint);
        var entity = await ReadOwnedAsync(specialistId, "specialist", ctx, ct).ConfigureAwait(false);
        return View(entity, entryPoint);
    }

    public async Task<AgentEntryView> DelegateAgentAsync(DelegatedAgentRegistrationRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.DelegatedAgentId, nameof(request.DelegatedAgentId));
        V10Guard.Required(request.ParentThreadId, nameof(request.ParentThreadId));
        V10Guard.Required(request.DisplayName, nameof(request.DisplayName));
        RequireSources(request.Sources);
        _ = await _threads.GetThreadAsync(request.ParentThreadId, ctx, ct).ConfigureAwait(false);
        await RegisterAgentPrincipalAsync(request.DelegatedAgentId, request.DisplayName, ctx, ct).ConfigureAwait(false);
        var grants = await IssueReadGrantsAsync(request.DelegatedAgentId, request.Sources, ctx, ct).ConfigureAwait(false);
        var entity = new AgentEntity
        {
            EntityId = request.DelegatedAgentId,
            Kind = "delegated-agent",
            OwnerPrincipalId = ctx.Principal.PrincipalId,
            DisplayName = request.DisplayName,
            Configuration = string.Empty,
            Definition = null,
            Sources = request.Sources.Select(source => source.WithoutRevision()).ToArray(),
            Conversations = [],
            GrantIds = grants,
            ParentThreadId = request.ParentThreadId,
            ParentTaskParticipant = true
        };
        var participant = new ThreadParticipant(request.DelegatedAgentId, "delegated_agent",
            new PrincipalRef(request.DelegatedAgentId, PrincipalKind.Agent), "delegated-v1",
            new Scope(ctx.Scope.TenantId, ctx.Scope.WorkspaceId, request.DelegatedAgentId), request.ParentThreadId);
        var thread = await _threads.UpdateParticipantAsync(request.ParentThreadId, new ParticipantUpdate(Participant: participant), ctx, ct).ConfigureAwait(false);
        if (!thread.Participants.Any(item => item.ParticipantId == request.DelegatedAgentId && item.Kind == "delegated_agent"))
        {
            throw V10Guard.Conflict("agent.parent_participant_missing", "F-INTEL", "The delegated agent did not become a participant in its parent task.", ctx.TraceId);
        }

        await SaveNewAsync(entity, "ParentTask", ctx, ct).ConfigureAwait(false);
        await AuditAsync("agent.delegated_registered", ctx, entity.EntityId, "participant", ct).ConfigureAwait(false);
        return View(entity, "ParentTask");
    }

    public async Task<AgentEntryView> OpenDelegatedAgentAsync(string delegatedAgentId, string entryPoint, RequestContext ctx, CancellationToken ct = default)
    {
        ValidateEntryPoint(entryPoint);
        var entity = await ReadOwnedAsync(delegatedAgentId, "delegated-agent", ctx, ct).ConfigureAwait(false);
        return View(entity, entryPoint);
    }

    private async Task RegisterAgentPrincipalAsync(string entityId, string displayName, RequestContext ctx, CancellationToken ct)
    {
        try
        {
            await _identity.RegisterPrincipalAsync(new PrincipalRegistration(entityId, PrincipalKind.Agent,
                displayName, "agent-" + Guid.NewGuid().ToString("N")), ctx, ct).ConfigureAwait(false);
        }
        catch (V10Exception error) when (error.Error.Code == "trust.principal_exists")
        {
        }
    }

    private async Task<string[]> IssueReadGrantsAsync(string entityId, IReadOnlyList<ResourceRef> sources,
        RequestContext ctx, CancellationToken ct)
    {
        var grants = new List<string>();
        foreach (var source in sources.Select(item => item.WithoutRevision()).DistinctBy(item => item.IdentityKey))
        {
            var grant = await _permissions.IssueGrantAsync(
                new GrantInput(entityId, "resource.read", $"{source.Owner}/{source.Type}/{source.ResourceId}", ["read"]),
                ctx,
                ct).ConfigureAwait(false);
            grants.Add(grant.GrantId);
        }

        return grants.ToArray();
    }

    private async Task SaveNewAsync(AgentEntity entity, string entryPoint, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Entities.ContainsKey(entity.EntityId))
                {
                    throw V10Guard.Conflict("agent.entity_exists", "F-INTEL", "An agent entity with this identity already exists.", ctx.TraceId);
                }

                persisted.Entities[entity.EntityId] = entity;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AgentEntity> ReadOwnedAsync(string entityId, string expectedKind, RequestContext ctx, CancellationToken ct)
    {
        var entity = await _state.ReadAsync(persisted => persisted.Entities.TryGetValue(entityId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (entity is null || !string.Equals(entity.Kind, expectedKind, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("agent.entity_not_found", "F-INTEL", "The shared agent entity does not exist.");
        }

        if (string.Equals(entity.OwnerPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal) ||
            string.Equals(entity.EntityId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            return entity;
        }

        throw V10Guard.Denied("agent.permission_denied", "F-INTEL", "The shared agent entity belongs to another principal.", ctx.TraceId);
    }

    private async Task<AgentEntity> UpdateAsync(string entityId, string expectedKind, Func<AgentEntity, AgentEntity> update,
        RequestContext ctx, CancellationToken ct)
    {
        var existing = await ReadOwnedAsync(entityId, expectedKind, ctx, ct).ConfigureAwait(false);
        if (!string.Equals(existing.OwnerPrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("agent.permission_denied", "F-INTEL", "Only the owning principal can change the shared agent entity.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                var updated = update(persisted.Entities[entityId]);
                persisted.Entities[entityId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static AgentEntryView View(AgentEntity entity, string entryPoint) => new(
        entity.EntityId,
        entity.Kind,
        entity.OwnerPrincipalId,
        entryPoint,
        entity.DisplayName,
        entity.Configuration,
        entity.Definition,
        entity.Sources,
        entity.Conversations,
        entity.GrantIds,
        entity.ParentThreadId,
        entity.ParentTaskParticipant,
        Cloned: false,
        DateTimeOffset.UtcNow);

    private static void ValidateEntryPoint(string entryPoint)
    {
        if (!EntryPoints.Contains(entryPoint, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("agent.entry_point_invalid", "F-INTEL", "An agent entry point must be Home, Spaces, Editor or AI Studio.");
        }
    }

    private static void RequireSources(IReadOnlyList<ResourceRef> sources)
    {
        if (sources.Count == 0)
        {
            throw V10Guard.Validation("agent.sources_required", "F-INTEL", "A shared agent entity must declare its scoped sources.");
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string entityId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(entityId, ctx.Principal.PrincipalId, "agent.entity"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class SharedAgentStore
    {
        public Dictionary<string, AgentEntity> Entities { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed record AgentEntity
    {
        public string EntityId { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;
        public string OwnerPrincipalId { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Configuration { get; init; } = string.Empty;
        public string? Definition { get; init; }
        public ResourceRef[] Sources { get; init; } = [];
        public string[] Conversations { get; init; } = [];
        public string[] GrantIds { get; init; } = [];
        public string? ParentThreadId { get; init; }
        public bool ParentTaskParticipant { get; init; }
    }
}
