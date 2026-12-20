using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Section ownership governance for product/experience/capability/
/// authority declarations. Every named item must resolve to an existing
/// registered owner; competing capabilities and authorities must already be
/// registered and may not introduce unregistered authority.</summary>
public sealed class SectionOwnershipService : ISectionOwnershipService
{
    private static readonly string[] Kinds = ["product", "experience", "capability", "authority"];

    private readonly IRuntimeOwnershipRegistry _ownership;
    private readonly IPermissionAuthority _permissions;
    private readonly JsonState<SectionOwnershipStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SectionOwnershipService(IRuntimeOwnershipRegistry ownership, string rootDirectory,
        IAuditService audit, IPermissionAuthority permissions)
    {
        _ownership = ownership;
        _state = new JsonState<SectionOwnershipStore>(rootDirectory, "platform.section-ownership");
        _audit = audit;
        _permissions = permissions;
    }

    public async Task<SectionOwnerRegistrationReceipt> RegisterOwnerAsync(SectionOwnedItem item,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(item, nameof(item));
        var kind = NormalizeKind(item.Kind);
        V10Guard.Required(item.Id, nameof(item.Id));
        V10Guard.Required(item.Owner, nameof(item.Owner));
        var id = item.Id.Trim();
        var owner = item.Owner.Trim();
        await RequireAsync("platform.app.register", id, ctx, ct).ConfigureAwait(false);
        if (owner.StartsWith("CAP-", StringComparison.Ordinal))
        {
            throw V10Guard.Validation("section-ownership.capability_as_owner", "F-PLAT",
                "A capability identifier cannot be used as an owner; register the owning product, foundation or authority.");
        }

        if (kind == "capability")
        {
            var descriptor = await _ownership.GetAsync(id, ctx, ct).ConfigureAwait(false);
            if (descriptor is null)
            {
                throw V10Guard.NotFound("section-ownership.capability_not_registered", "F-PLAT",
                    "A capability owner claim must reference an existing registered capability owner.");
            }

            if (!string.Equals(descriptor.Owner, owner, StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("section-ownership.owner_conflict", "F-PLAT",
                    $"Capability '{id}' already declares owner '{descriptor.Owner}'.", ctx.TraceId);
            }

            return new SectionOwnerRegistrationReceipt(kind, id, owner, DateTimeOffset.UtcNow);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                var key = Key(kind, id);
                if (persisted.Owners.TryGetValue(key, out var existing) &&
                    !string.Equals(existing.Owner, owner, StringComparison.Ordinal))
                {
                    throw V10Guard.Conflict("section-ownership.owner_conflict", "F-PLAT",
                        $"Section item '{id}' already declares owner '{existing.Owner}'.", ctx.TraceId);
                }

                persisted.Owners[key] = new StoredOwner { Kind = kind, Id = id, Owner = owner };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("section_ownership.owner_registered", ctx, kind, id, owner, ct).ConfigureAwait(false);
        return new SectionOwnerRegistrationReceipt(kind, id, owner, DateTimeOffset.UtcNow);
    }

    public async Task<SectionAuthorityAuditResult> AuditSectionAsync(SectionAuthorityDeclaration declaration,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(declaration, nameof(declaration));
        V10Guard.Required(declaration.SectionId, nameof(declaration.SectionId));
        V10Guard.Required(declaration.SectionName, nameof(declaration.SectionName));
        V10Guard.NotNull(declaration.NamedItems, nameof(declaration.NamedItems));
        if (declaration.NamedItems.Count == 0)
        {
            throw V10Guard.Validation("section-ownership.items_required", "F-PLAT",
                "A section ownership declaration must name at least one product, experience, capability or authority.");
        }

        await RequireAsync("platform.monitor", declaration.SectionId, ctx, ct).ConfigureAwait(false);
        var issues = new List<SectionAuthorityIssue>();
        var registered = new List<SectionOwnedItem>();
        var unregistered = new List<string>();
        var competing = (declaration.CompetingCapabilities ?? []).Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var unregisteredCompeting = new List<string>();
        foreach (var item in declaration.NamedItems)
        {
            V10Guard.NotNull(item, nameof(item));
            var kind = NormalizeKind(item.Kind);
            V10Guard.Required(item.Id, nameof(item.Id));
            var id = item.Id.Trim();
            var declaredOwner = item.Owner?.Trim() ?? string.Empty;
            string? existingOwner;
            if (kind == "capability")
            {
                var descriptor = await _ownership.GetAsync(id, ctx, ct).ConfigureAwait(false);
                existingOwner = descriptor?.Owner;
                if (descriptor is null)
                {
                    issues.Add(new SectionAuthorityIssue(id, kind, "unregistered_capability",
                        $"Capability '{id}' has no existing registered owner."));
                    unregistered.Add(kind + ":" + id);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(descriptor.Owner) ||
                    descriptor.Owner.StartsWith("CAP-", StringComparison.Ordinal))
                {
                    issues.Add(new SectionAuthorityIssue(id, kind, "invalid_owner",
                        $"Capability '{id}' has an invalid registered owner."));
                    unregistered.Add(kind + ":" + id);
                    continue;
                }
            }
            else
            {
                existingOwner = await ResolveOwnerAsync(kind, id, ctx, ct).ConfigureAwait(false);
                if (existingOwner is null)
                {
                    issues.Add(new SectionAuthorityIssue(id, kind, $"unregistered_{kind}",
                        $"{TitleCase(kind)} '{id}' has no existing registered owner."));
                    unregistered.Add(kind + ":" + id);
                    continue;
                }

                if (existingOwner.StartsWith("CAP-", StringComparison.Ordinal))
                {
                    issues.Add(new SectionAuthorityIssue(id, kind, "invalid_owner",
                        $"{TitleCase(kind)} '{id}' has an invalid registered owner."));
                    unregistered.Add(kind + ":" + id);
                    continue;
                }
            }

            if (declaredOwner.StartsWith("CAP-", StringComparison.Ordinal))
            {
                issues.Add(new SectionAuthorityIssue(id, kind, "capability_as_owner",
                    $"Item '{id}' cannot use a capability identifier as its owner."));
                continue;
            }

            if (declaredOwner.Length > 0 &&
                !string.Equals(declaredOwner, existingOwner, StringComparison.Ordinal))
            {
                issues.Add(new SectionAuthorityIssue(id, kind, "owner_mismatch",
                    $"Item '{id}' declares owner '{declaredOwner}' but its existing registered owner is '{existingOwner}'."));
                continue;
            }

            registered.Add(new SectionOwnedItem(kind, id, existingOwner!));
        }

        foreach (var capability in competing)
        {
            var descriptor = await _ownership.GetAsync(capability, ctx, ct).ConfigureAwait(false);
            if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.Owner) ||
                descriptor.Owner.StartsWith("CAP-", StringComparison.Ordinal))
            {
                unregisteredCompeting.Add(capability);
                issues.Add(new SectionAuthorityIssue(capability, "competing-capability",
                    "unregistered_competing_capability",
                    $"Competing capability '{capability}' has no existing registered owner."));
            }
            else if (declaration.NamedItems.Any(item =>
                string.Equals(item.Kind, "capability", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Id, capability, StringComparison.Ordinal)))
            {
                issues.Add(new SectionAuthorityIssue(capability, "competing-capability",
                    "competing_capability_not_distinct",
                    $"Competing capability '{capability}' is also the section's named capability and must stay a distinct registered capability."));
            }
        }

        var unregisteredAuthority = unregistered.Any(entry =>
            entry.StartsWith("authority:", StringComparison.Ordinal) ||
            entry.StartsWith("capability:", StringComparison.Ordinal)) ||
            unregisteredCompeting.Count > 0;
        var result = new SectionAuthorityAuditResult(
            declaration.SectionId,
            declaration.SectionName,
            Valid: issues.Count == 0,
            Issues: issues,
            RegisteredItems: registered,
            UnregisteredItems: unregistered,
            CompetingCapabilities: competing,
            UnregisteredCompetingCapabilities: unregisteredCompeting,
            IntroducesUnregisteredCompetingCapability: unregisteredCompeting.Count > 0,
            IntroducesUnregisteredAuthority: unregisteredAuthority,
            Message: issues.Count == 0
                ? $"Section '{declaration.SectionName}' names only registered owners and introduces no unregistered competing capability or authority."
                : $"Section '{declaration.SectionName}' has {issues.Count} ownership issue(s); every product, experience, capability and authority must have an existing registered owner.",
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                persisted.Audits[declaration.SectionId] = new StoredAudit
                {
                    SectionId = result.SectionId,
                    SectionName = result.SectionName,
                    Valid = result.Valid,
                    Issues = issues.ToArray(),
                    RegisteredItems = registered.ToArray(),
                    UnregisteredItems = unregistered.ToArray(),
                    CompetingCapabilities = competing.ToArray(),
                    UnregisteredCompetingCapabilities = unregisteredCompeting.ToArray(),
                    Message = result.Message,
                    At = result.At
                };
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("section_ownership.section_audited", ctx, declaration.SectionId,
            declaration.SectionName, result.Valid ? "valid" : "invalid", ct).ConfigureAwait(false);
        return result;
    }

    public async Task<SectionAuthorityAuditResult> InspectSectionAsync(string sectionId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sectionId, nameof(sectionId));
        var stored = await _state.ReadAsync(persisted =>
            persisted.Audits.TryGetValue(sectionId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (stored is null)
        {
            throw V10Guard.NotFound("section-ownership.section_not_found", "F-PLAT",
                "The section ownership audit does not exist.");
        }

        return new SectionAuthorityAuditResult(
            stored.SectionId,
            stored.SectionName,
            stored.Valid,
            stored.Issues,
            stored.RegisteredItems,
            stored.UnregisteredItems,
            stored.CompetingCapabilities,
            stored.UnregisteredCompetingCapabilities,
            IntroducesUnregisteredCompetingCapability: stored.UnregisteredCompetingCapabilities.Count > 0,
            IntroducesUnregisteredAuthority: stored.UnregisteredItems.Any(entry =>
                entry.StartsWith("authority:", StringComparison.Ordinal) ||
                entry.StartsWith("capability:", StringComparison.Ordinal)) ||
                stored.UnregisteredCompetingCapabilities.Count > 0,
            stored.Message,
            stored.At);
    }

    private async Task<string?> ResolveOwnerAsync(string kind, string id, RequestContext ctx,
        CancellationToken ct)
    {
        var key = Key(kind, id);
        return await _state.ReadAsync(persisted =>
            persisted.Owners.TryGetValue(key, out var found) ? found.Owner : null, ct).ConfigureAwait(false);
    }

    private static string NormalizeKind(string? kind)
    {
        var match = Kinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("section-ownership.kind_invalid", "F-PLAT",
                "A section-owned item must be a product, experience, capability or authority.");
        }

        return match;
    }

    private static string TitleCase(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static string Key(string kind, string id) => kind + ":" + id;

    private async Task RequireAsync(string capability, string resourceId, RequestContext ctx,
        CancellationToken ct)
    {
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, capability, V10Contract.Version,
                new ResourceRef(resourceId, "platform", "section.ownership"), ctx.Scope, ["use"],
                EffectClass.LocalWrite), ctx, ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("platform.permission_denied", "F-PLAT",
                "The principal is not authorised for this section ownership operation.", ctx.TraceId);
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string kind, string id, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(id, kind, "section.ownership"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class SectionOwnershipStore
    {
        public Dictionary<string, StoredOwner> Owners { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredAudit> Audits { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredOwner
    {
        public string Kind { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
    }

    private sealed class StoredAudit
    {
        public string SectionId { get; set; } = string.Empty;
        public string SectionName { get; set; } = string.Empty;
        public bool Valid { get; set; }
        public IReadOnlyList<SectionAuthorityIssue> Issues { get; set; } = [];
        public IReadOnlyList<SectionOwnedItem> RegisteredItems { get; set; } = [];
        public IReadOnlyList<string> UnregisteredItems { get; set; } = [];
        public IReadOnlyList<string> CompetingCapabilities { get; set; } = [];
        public IReadOnlyList<string> UnregisteredCompetingCapabilities { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
