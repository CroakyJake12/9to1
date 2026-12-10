/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/ModelGovernance/FallbackGroups.cs, in the Application layer.
 * What: Owns FallbackGroup and FallbackGroupCatalogue — the named failover groups of
 *       s13.C.20 (one permanent Default group, role-template groups, custom groups with a
 *       stable identity, one primary profile and an ordered eligible-fallback list).
 * How: Pure immutable catalogue. Eligibility (capability, role, permission, admission) is
 *       supplied by the caller as a predicate; resolution never invents a substitute, never
 *       silently switches groups, and reports unresolved references as null.
 * Why: ModelGovernance already owns the global ordered fallback preference; groups are the
 *       scoped, named form of that preference that procedure nodes and profile bindings
 *       resolve through (s13.C.19-20). Persistence lives in the same canonical governance
 *       settings store family as the fallback order (VersionedModelFallbackGroupStore in
 *       Infrastructure, key models.fallback-groups.v1); no parallel store is created.
 *       Runtime substitution/failback enforcement belongs to the Dulche execution
 *       supervisor; FallbackBinding here is the pure scoped record of that contract.
 */

namespace Haven.Application;

/// <summary>
/// One named fallback group (s13.C.20): a stable identity, one primary model/profile and an
/// ordered list of eligible fallback profiles. A profile may belong to many groups at
/// different positions. The permanent <see cref="FallbackGroupCatalogue.DefaultGroupId"/>
/// group can be edited but never removed.
/// </summary>
public sealed class FallbackGroup
{
    private FallbackGroup(string id, string name, string? primaryProfileKey, string[] fallbackProfileKeys,
        string[]? takeoverProfileKeys)
    {
        Id = id;
        Name = name;
        PrimaryProfileKey = primaryProfileKey;
        FallbackProfileKeys = fallbackProfileKeys;
        TakeoverProfileKeys = takeoverProfileKeys;
    }

    public string Id { get; }
    public string Name { get; }
    public string? PrimaryProfileKey { get; }
    public IReadOnlyList<string> FallbackProfileKeys { get; }
    /// <summary>Fallback members explicitly opted into takeover (s13.C.12), or null when the
    /// group was authored without a takeover restriction (every fallback member is opted in,
    /// preserving the pre-existing catalogue behaviour). The primary never needs this flag.</summary>
    public IReadOnlyList<string>? TakeoverProfileKeys { get; }

    /// <summary>Whether a fallback member may take over when a higher-priority candidate is unavailable.</summary>
    public bool IsTakeoverEnabled(string profileKey) =>
        TakeoverProfileKeys is null
        || TakeoverProfileKeys.Any(key => key.Equals(profileKey?.Trim(), StringComparison.OrdinalIgnoreCase));
    public bool IsDefault => Id.Equals(FallbackGroupCatalogue.DefaultGroupId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Primary first, then fallbacks in authored order, distinct case-insensitively.</summary>
    public IEnumerable<string> Chain
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(PrimaryProfileKey) && seen.Add(PrimaryProfileKey))
                yield return PrimaryProfileKey;
            foreach (var key in FallbackProfileKeys)
                if (seen.Add(key))
                    yield return key;
        }
    }

    public static FallbackGroup Create(
        string id,
        string name,
        string? primaryProfileKey = null,
        IEnumerable<string>? fallbackProfileKeys = null,
        IEnumerable<string>? takeoverProfileKeys = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var fallbacks = (fallbackProfileKeys ?? []).Select(NormalizeKey).ToArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(primaryProfileKey))
        {
            NormalizeKey(primaryProfileKey);
            seen.Add(primaryProfileKey.Trim());
        }
        foreach (var key in fallbacks)
        {
            if (!seen.Add(key))
                throw new ArgumentException(
                    $"Fallback group '{id}' lists profile '{key}' more than once (primary counts once).",
                    nameof(fallbackProfileKeys));
        }
        string[]? takeover = null;
        if (takeoverProfileKeys is not null)
        {
            takeover = takeoverProfileKeys.Select(NormalizeKey).ToArray();
            var takeoverSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in takeover)
            {
                if (!takeoverSeen.Add(key))
                    throw new ArgumentException(
                        $"Fallback group '{id}' lists takeover profile '{key}' more than once.",
                        nameof(takeoverProfileKeys));
                if (!fallbacks.Any(fallback => fallback.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException(
                        $"Fallback group '{id}' takeover profile '{key}' is not one of its fallback profiles.",
                        nameof(takeoverProfileKeys));
            }
        }
        return new(id.Trim(), name.Trim(), string.IsNullOrWhiteSpace(primaryProfileKey) ? null : primaryProfileKey.Trim(), fallbacks, takeover);
    }

    private static string NormalizeKey(string? key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key.Trim();
    }
}

/// <summary>
/// Immutable catalogue of fallback groups with the permanent Default group always present.
/// Resolution follows s13.C.19-20 scoping: a direct group reference resolves the
/// highest-priority eligible member of that group; an explicit model reference keeps the
/// authored model and uses its group's ordered fallbacks; a missing binding uses Default.
/// An exhausted or unknown group resolves to null (unresolved) — never to another group.
/// </summary>
public sealed class FallbackGroupCatalogue
{
    public const string DefaultGroupId = "default";

    /// <summary>Pre-built role-based group templates named by s13.C.20.</summary>
    public static IReadOnlyList<string> RoleTemplateNames { get; } =
        ["Coordinator", "Swarm Worker", "Mentor", "Worker", "Review", "Safety"];

    private readonly Dictionary<string, FallbackGroup> _byId;

    private FallbackGroupCatalogue(Dictionary<string, FallbackGroup> byId) => _byId = byId;

    public IReadOnlyList<FallbackGroup> Groups => _byId.Values.ToArray();

    /// <summary>A catalogue holding only the permanent Default group (primary unset).</summary>
    public static FallbackGroupCatalogue WithDefaultOnly() =>
        new(new Dictionary<string, FallbackGroup>(StringComparer.OrdinalIgnoreCase)
        {
            [DefaultGroupId] = FallbackGroup.Create(DefaultGroupId, "Default")
        });

    /// <summary>Creates an empty group from a named role template (stable template-scoped id).</summary>
    public static FallbackGroup NewRoleTemplate(
        string roleTemplateName,
        string? primaryProfileKey = null,
        IEnumerable<string>? fallbackProfileKeys = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roleTemplateName);
        var canonical = RoleTemplateNames.FirstOrDefault(
            name => name.Equals(roleTemplateName.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown role template '{roleTemplateName}'.", nameof(roleTemplateName));
        return FallbackGroup.Create($"role:{canonical}", canonical, primaryProfileKey, fallbackProfileKeys);
    }

    public FallbackGroup? Find(string? groupId) =>
        string.IsNullOrWhiteSpace(groupId) || !_byId.TryGetValue(groupId.Trim(), out var group) ? null : group;

    /// <summary>Adds or replaces a group by stable id. The Default group's id and presence are
    /// permanent; its membership may be edited like any other group's.</summary>
    public FallbackGroupCatalogue WithGroup(FallbackGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var copy = new Dictionary<string, FallbackGroup>(_byId, StringComparer.OrdinalIgnoreCase)
        {
            [group.Id] = group
        };
        return new(copy);
    }

    /// <summary>Removes a non-Default group. Membership edits never delete models or task evidence;
    /// they only stop future resolution through this group.</summary>
    public FallbackGroupCatalogue WithoutGroup(string groupId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        if (groupId.Trim().Equals(DefaultGroupId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The permanent Default fallback group cannot be removed (s13.C.20).");
        if (!_byId.ContainsKey(groupId.Trim()))
            throw new ArgumentException($"Unknown fallback group '{groupId}'.", nameof(groupId));
        var copy = new Dictionary<string, FallbackGroup>(_byId, StringComparer.OrdinalIgnoreCase);
        copy.Remove(groupId.Trim());
        return new(copy);
    }

    /// <summary>Direct group reference: the highest-priority eligible member (primary, then
    /// fallbacks in order), or null when the group is unknown/exhausted (unresolved).
    /// A null <paramref name="groupId"/> means the profile's inherited binding: Default.
    /// Fallback members additionally require takeover opt-in (s13.C.12); the primary does not.</summary>
    public string? ResolveGroup(string? groupId, Func<string, bool> isEligible)
    {
        ArgumentNullException.ThrowIfNull(isEligible);
        var group = Find(groupId) ?? (string.IsNullOrWhiteSpace(groupId) ? Find(DefaultGroupId) : null);
        if (group is null) return null;
        foreach (var key in group.Chain)
        {
            var isPrimary = group.PrimaryProfileKey is not null
                && key.Equals(group.PrimaryProfileKey, StringComparison.OrdinalIgnoreCase);
            if (isEligible(key) && (isPrimary || group.IsTakeoverEnabled(key))) return key;
        }
        return null;
    }

    /// <summary>Explicit model reference: the authored model when eligible; otherwise, when
    /// failover is enabled, the first eligible member of its group's chain. An unknown group
    /// or disabled failover resolves to null rather than substituting an unrelated group.
    /// Fallback members additionally require takeover opt-in; the authored model does not.</summary>
    public string? ResolveExplicitModel(
        string authoredProfileKey,
        string? groupId,
        Func<string, bool> isEligible,
        bool failoverEnabled = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authoredProfileKey);
        ArgumentNullException.ThrowIfNull(isEligible);
        var authored = authoredProfileKey.Trim();
        if (isEligible(authored)) return authored;
        if (!failoverEnabled) return null;
        var group = Find(groupId) ?? (string.IsNullOrWhiteSpace(groupId) ? Find(DefaultGroupId) : null);
        if (group is null) return null;
        return group.Chain.FirstOrDefault(key =>
            !key.Equals(authored, StringComparison.OrdinalIgnoreCase)
            && group.IsTakeoverEnabled(key)
            && isEligible(key));
    }

    /// <summary>The scoped candidate chain for one authored reference (s13.C.19-20): the
    /// authored model (or, for a direct group reference, the primary) first, then the group's
    /// takeover-enabled fallbacks in authored order. Empty when failover is disabled and there
    /// is no authored/primary candidate to try.</summary>
    internal IReadOnlyList<string> ScopedChain(string? authoredProfileKey, string? groupId, bool failoverEnabled)
    {
        var group = Find(groupId) ?? (string.IsNullOrWhiteSpace(groupId) ? Find(DefaultGroupId) : null);
        if (group is null) return [];
        var chain = new List<string>();
        var authored = authoredProfileKey?.Trim();
        if (!string.IsNullOrWhiteSpace(authored)) chain.Add(authored);
        else if (group.PrimaryProfileKey is not null) chain.Add(group.PrimaryProfileKey);
        if (failoverEnabled)
        {
            foreach (var key in group.FallbackProfileKeys)
            {
                if (group.IsTakeoverEnabled(key)
                    && !chain.Any(existing => existing.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    chain.Add(key);
            }
            // A direct group reference whose primary was added above may not
            // repeat it through fallbacks (Create already forbids that).
        }
        return chain;
    }
}

/// <summary>One recorded change of a task-scoped effective fallback binding (s13.C.19):
/// initial resolution, substitution after unavailability/failure, or failback after a
/// bounded readiness probe finds a higher-priority candidate usable again.</summary>
public sealed record FallbackSubstitutionEvent(string Kind, string? FromProfileKey, string? ToProfileKey, string Reason);

/// <summary>
/// Task-scoped persistent effective binding (s13.C.19-20). The authored graph and its
/// revision are never rewritten by substitution: this binding only records which
/// profile currently serves one authored reference in one fallback group. Probes are
/// caller-supplied lightweight readiness checks; admission/loading confirmation stays
/// with the runtime (in Dulche, the Scheduler). Bindings are scoped to
/// (binding key, authored reference, group), so a substitution in one group never
/// silently replaces the same profile in another.
/// </summary>
public sealed class FallbackBinding
{
    private FallbackBinding(string bindingKey, string? authoredProfileKey, string groupId,
        string effectiveProfileKey, IReadOnlyList<FallbackSubstitutionEvent> history)
    {
        BindingKey = bindingKey;
        AuthoredProfileKey = authoredProfileKey;
        GroupId = groupId;
        EffectiveProfileKey = effectiveProfileKey;
        History = history;
    }

    public string BindingKey { get; }
    public string? AuthoredProfileKey { get; }
    public string GroupId { get; }
    public string EffectiveProfileKey { get; }
    public IReadOnlyList<FallbackSubstitutionEvent> History { get; }

    /// <summary>Resolves the first eligible candidate of the scoped chain, or null when the
    /// chain is exhausted (unresolved; never another group).</summary>
    public static FallbackBinding? Resolve(
        string bindingKey,
        string? authoredProfileKey,
        string? groupId,
        FallbackGroupCatalogue catalogue,
        Func<string, bool> isEligible,
        bool failoverEnabled = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingKey);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(isEligible);
        var resolvedGroupId = string.IsNullOrWhiteSpace(groupId)
            ? FallbackGroupCatalogue.DefaultGroupId
            : groupId.Trim();
        var chain = catalogue.ScopedChain(authoredProfileKey, groupId, failoverEnabled);
        foreach (var candidate in chain)
        {
            if (!isEligible(candidate)) continue;
            var kind = authoredProfileKey is null && candidate == chain[0] ? "resolved" : "resolved";
            return new(bindingKey.Trim(), authoredProfileKey?.Trim(), resolvedGroupId, candidate,
                [new(kind, null, candidate,
                    candidate.Equals(authoredProfileKey?.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? "Authored profile is eligible."
                        : "Highest-priority eligible candidate in the scoped fallback chain.")]);
        }
        return null;
    }

    /// <summary>Bounded failback probe before the next load/delegation (s13.C.19): promotes the
    /// highest-priority candidate ahead of the current effective profile only when the probe
    /// reports it eligible; otherwise the effective profile is retained unchanged.</summary>
    public FallbackBinding ProbeForFailback(
        FallbackGroupCatalogue catalogue,
        Func<string, bool> isEligibleProbe,
        bool failoverEnabled = true)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(isEligibleProbe);
        var chain = catalogue.ScopedChain(AuthoredProfileKey, GroupId, failoverEnabled);
        var index = -1;
        for (var i = 0; i < chain.Count; i++)
            if (chain[i].Equals(EffectiveProfileKey, StringComparison.OrdinalIgnoreCase)) index = i;
        if (index <= 0) return this;
        for (var i = 0; i < index; i++)
        {
            if (!isEligibleProbe(chain[i])) continue;
            return new(BindingKey, AuthoredProfileKey, GroupId, chain[i],
                [.. History, new("failback", EffectiveProfileKey, chain[i],
                    "Higher-priority candidate recovered and passed the bounded readiness probe.")]);
        }
        return this;
    }

    /// <summary>Advances past the current effective profile after it failed, resolving the next
    /// eligible candidate in the same scoped chain, or null when exhausted.</summary>
    public FallbackBinding? AdvanceAfterFailure(
        FallbackGroupCatalogue catalogue,
        Func<string, bool> isEligible,
        bool failoverEnabled = true)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(isEligible);
        var chain = catalogue.ScopedChain(AuthoredProfileKey, GroupId, failoverEnabled);
        var index = -1;
        for (var i = 0; i < chain.Count; i++)
            if (chain[i].Equals(EffectiveProfileKey, StringComparison.OrdinalIgnoreCase)) index = i;
        for (var i = index + 1; i < chain.Count; i++)
        {
            if (!isEligible(chain[i])) continue;
            return new(BindingKey, AuthoredProfileKey, GroupId, chain[i],
                [.. History, new("substitution", EffectiveProfileKey, chain[i],
                    "Current effective profile failed; advanced within the same fallback group.")]);
        }
        return null;
    }
}
