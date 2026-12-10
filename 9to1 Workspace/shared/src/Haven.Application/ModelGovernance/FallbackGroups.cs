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
 *       resolve through (s13.C.19-20). Persistence/store wiring remains with the governance
 *       stores; the authoritative store (Home routes vs Dulche profiles) is still open in
 *       the V7 draft, so this pass deliberately adds no parallel persisted store.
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
    private FallbackGroup(string id, string name, string? primaryProfileKey, string[] fallbackProfileKeys)
    {
        Id = id;
        Name = name;
        PrimaryProfileKey = primaryProfileKey;
        FallbackProfileKeys = fallbackProfileKeys;
    }

    public string Id { get; }
    public string Name { get; }
    public string? PrimaryProfileKey { get; }
    public IReadOnlyList<string> FallbackProfileKeys { get; }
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
        IEnumerable<string>? fallbackProfileKeys = null)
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
        return new(id.Trim(), name.Trim(), string.IsNullOrWhiteSpace(primaryProfileKey) ? null : primaryProfileKey.Trim(), fallbacks);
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
    /// A null <paramref name="groupId"/> means the profile's inherited binding: Default.</summary>
    public string? ResolveGroup(string? groupId, Func<string, bool> isEligible)
    {
        ArgumentNullException.ThrowIfNull(isEligible);
        var group = Find(groupId) ?? (string.IsNullOrWhiteSpace(groupId) ? Find(DefaultGroupId) : null);
        return group?.Chain.FirstOrDefault(isEligible);
    }

    /// <summary>Explicit model reference: the authored model when eligible; otherwise, when
    /// failover is enabled, the first eligible member of its group's chain. An unknown group
    /// or disabled failover resolves to null rather than substituting an unrelated group.</summary>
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
            !key.Equals(authored, StringComparison.OrdinalIgnoreCase) && isEligible(key));
    }
}
