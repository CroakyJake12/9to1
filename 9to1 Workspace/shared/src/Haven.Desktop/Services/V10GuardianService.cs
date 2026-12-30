using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>One typed V10 Guardian grant projected for the Settings grants and trust page.
/// The view never invents a caller, expiry or context: unknown values stay explicit.</summary>
internal sealed record V10GuardianGrantView(
    string GrantId,
    string PrincipalId,
    string Caller,
    string CallerKind,
    string CallerDetail,
    string CapabilityPattern,
    string ResourcePattern,
    string AccessSummary,
    string AccessDetail,
    IReadOnlyList<string> Scopes,
    string State,
    string TrustSummary,
    string ConditionSummary,
    string IssuedSummary,
    string RevokedSummary,
    string DetailTimes,
    string Exclusions,
    bool IsOwnerGrant,
    bool CanAct)
{
    internal bool HasExclusions { get; init; }
}

/// <summary>One recorded Guardian review/approval or grant decision from the audit chain.
/// It is the receipt as recorded at the time; opening it never revives a consumed approval.</summary>
internal sealed record V10GuardianReviewView(
    string EventId,
    string Action,
    string RequestSummary,
    string Caller,
    string Target,
    string Decision,
    string DecisionMaker,
    string Outcome,
    string Scope,
    DateTimeOffset OccurredAt,
    string OccurredSummary,
    string ReceiptDetail,
    bool IsApproval);

/// <summary>Point-in-time projection of the real V10 Guardian authority and audit chain for the
/// current local owner. Inspecting grants and the audit chain grants no new access.</summary>
internal sealed record V10GuardianSnapshot(
    IReadOnlyList<V10GuardianGrantView> Grants,
    IReadOnlyList<V10GuardianGrantView> BlockedCallers,
    IReadOnlyList<V10GuardianReviewView> ReviewHistory,
    int AuditTotal,
    bool AuditChainValid,
    string Status,
    DateTimeOffset At);

internal sealed record V10GuardianNarrowRequest(
    string GrantId,
    string ResourcePattern,
    string CapabilityPattern,
    IReadOnlyList<string> Scopes);

internal enum V10GuardianOutcomeKind
{
    Ok,
    NotFound,
    NotAllowed,
    Invalid,
    Failed
}

internal sealed record V10GuardianOutcome(
    bool Succeeded,
    V10GuardianOutcomeKind Kind,
    string Message,
    V10GuardianSnapshot? Snapshot);

/// <summary>
/// Product consumer of the canonical V10 Guardian authority. It owns no permission state of its
/// own: grants, revocations, block-caller fences, review history and audit integrity all come from
/// the shared V10 runtime's F-TRUST services. The service only shapes stable view records and
/// validates narrowing before asking Guardian to issue the narrower grant and revoke the old one.
/// </summary>
internal sealed class V10GuardianService
{
    private static readonly string[] ScopeOrder = ["read", "search", "use", "create", "write", "delete", "export", "import", "index", "observe", "act", "secret", "list", "admin"];
    private readonly V10FoundationService _foundation;

    public V10GuardianService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<V10GuardianSnapshot> InspectAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await ReadAsync(runtime, token).ConfigureAwait(false);
    }

    public async Task<V10GuardianOutcome> RevokeGrantAsync(string grantId, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(grantId))
            return new(false, V10GuardianOutcomeKind.Invalid, "Choose a grant to revoke.", null);
        try
        {
            var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
            var grants = await runtime.Permissions.ListGrantsAsync(null, null, runtime.OwnerContext, token).ConfigureAwait(false);
            var grant = grants.FirstOrDefault(item => string.Equals(item.GrantId, grantId, StringComparison.Ordinal));
            if (grant is null)
                return new(false, V10GuardianOutcomeKind.NotFound, "That grant is no longer present. Refresh the grants list.", null);
            if (IsOwnerGrant(runtime, grant))
                return new(false, V10GuardianOutcomeKind.NotAllowed, "The device owner's own access cannot be revoked from Settings.", null);
            if (grant.State == GrantState.Revoked)
                return new(false, V10GuardianOutcomeKind.Invalid, "That grant is already revoked.", await ReadAsync(runtime, token).ConfigureAwait(false));
            await runtime.Permissions.RevokeGrantAsync(grantId, "Revoked from Settings permissions and trust", runtime.OwnerContext, token).ConfigureAwait(false);
            var snapshot = await ReadAsync(runtime, token).ConfigureAwait(false);
            return new(true, V10GuardianOutcomeKind.Ok,
                $"Revoked {CallerName(runtime, grant.PrincipalId)}'s {grant.CapabilityPattern} access. New applicable actions are blocked; historical completed effects retain their records.", snapshot);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return Failure("The grant could not be revoked", failure);
        }
    }

    public async Task<V10GuardianOutcome> BlockCallerAsync(string grantId, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(grantId))
            return new(false, V10GuardianOutcomeKind.Invalid, "Choose a caller to block.", null);
        try
        {
            var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
            var grants = await runtime.Permissions.ListGrantsAsync(null, null, runtime.OwnerContext, token).ConfigureAwait(false);
            var grant = grants.FirstOrDefault(item => string.Equals(item.GrantId, grantId, StringComparison.Ordinal));
            if (grant is null)
                return new(false, V10GuardianOutcomeKind.NotFound, "That caller's grant is no longer present. Refresh the grants list.", null);
            if (IsOwnerGrant(runtime, grant))
                return new(false, V10GuardianOutcomeKind.NotAllowed, "The device owner cannot be blocked from Settings.", null);
            var callerGrants = grants.Where(item => string.Equals(item.PrincipalId, grant.PrincipalId, StringComparison.Ordinal) &&
                item.State is GrantState.Effective or GrantState.Constrained or GrantState.Issued).ToArray();
            foreach (var active in callerGrants)
                await runtime.Permissions.RevokeGrantAsync(active.GrantId, "Caller blocked from Settings permissions and trust", runtime.OwnerContext, token).ConfigureAwait(false);
            await runtime.Permissions.RevokeAccessAsync(grant.PrincipalId, new ResourceRef("*", "*", "*"),
                "Caller blocked from Settings permissions and trust", runtime.OwnerContext, token).ConfigureAwait(false);
            var snapshot = await ReadAsync(runtime, token).ConfigureAwait(false);
            return new(true, V10GuardianOutcomeKind.Ok,
                $"Blocked {CallerName(runtime, grant.PrincipalId)} from fresh requests. {callerGrants.Length} active grant{(callerGrants.Length == 1 ? string.Empty : "s")} revoked; historical completed effects retain their records.", snapshot);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return Failure("The caller could not be blocked", failure);
        }
    }

    public async Task<V10GuardianOutcome> NarrowGrantAsync(V10GuardianNarrowRequest request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resourcePattern = (request.ResourcePattern ?? string.Empty).Trim();
        var capabilityPattern = (request.CapabilityPattern ?? string.Empty).Trim();
        var scopes = request.Scopes.Distinct(StringComparer.Ordinal).ToArray();
        if (resourcePattern.Length == 0 || capabilityPattern.Length == 0)
            return new(false, V10GuardianOutcomeKind.Invalid, "Keep a resource pattern and an action pattern for the narrowed grant.", null);
        if (scopes.Length == 0)
            return new(false, V10GuardianOutcomeKind.Invalid, "Keep at least one allowed scope; use Revoke to remove all access.", null);
        try
        {
            var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
            var grants = await runtime.Permissions.ListGrantsAsync(null, null, runtime.OwnerContext, token).ConfigureAwait(false);
            var grant = grants.FirstOrDefault(item => string.Equals(item.GrantId, request.GrantId, StringComparison.Ordinal));
            if (grant is null)
                return new(false, V10GuardianOutcomeKind.NotFound, "That grant is no longer present. Refresh the grants list.", null);
            if (IsOwnerGrant(runtime, grant))
                return new(false, V10GuardianOutcomeKind.NotAllowed, "The device owner's own access cannot be narrowed from Settings.", null);
            if (grant.State is not (GrantState.Effective or GrantState.Constrained or GrantState.Issued))
                return new(false, V10GuardianOutcomeKind.Invalid, "Only an active grant can be narrowed. Refresh the grants list.", null);
            if (scopes.Any(scope => !grant.Scopes.Contains(scope, StringComparer.Ordinal)))
                return new(false, V10GuardianOutcomeKind.Invalid, "Narrowing can only keep scopes that the current grant already allows.", null);
            if (!IsNarrowerPattern(grant.ResourcePattern, resourcePattern))
                return new(false, V10GuardianOutcomeKind.Invalid, "The resource pattern must stay within the current grant's resources.", null);
            if (!IsNarrowerPattern(grant.CapabilityPattern, capabilityPattern))
                return new(false, V10GuardianOutcomeKind.Invalid, "The action pattern must stay within the current grant's actions.", null);
            if (resourcePattern == grant.ResourcePattern && capabilityPattern == grant.CapabilityPattern &&
                scopes.Length == grant.Scopes.Count && scopes.All(grant.Scopes.Contains))
                return new(false, V10GuardianOutcomeKind.Invalid, "Nothing changed. Remove a scope or narrow the resource or action pattern before saving.", null);

            // Issue the narrower grant first, then revoke the broader one only after the narrower
            // grant is committed. If issuance fails, the existing grant remains untouched.
            var replacement = await runtime.Permissions.IssueGrantAsync(
                new GrantInput(grant.PrincipalId, capabilityPattern, resourcePattern, scopes, grant.Constraints),
                runtime.OwnerContext, token).ConfigureAwait(false);
            await runtime.Permissions.RevokeGrantAsync(grant.GrantId,
                "Narrowed from Settings and replaced by " + replacement.GrantId, runtime.OwnerContext, token).ConfigureAwait(false);
            var snapshot = await ReadAsync(runtime, token).ConfigureAwait(false);
            return new(true, V10GuardianOutcomeKind.Ok,
                $"Narrowed {CallerName(runtime, grant.PrincipalId)}'s access to {capabilityPattern} on {resourcePattern}. The previous broader grant was revoked and historical completed effects are retained.", snapshot);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return Failure("The grant could not be narrowed", failure);
        }
    }

    public async Task<bool> VerifyAuditAsync(CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.Audit.VerifyIntegrityAsync(runtime.OwnerContext, token).ConfigureAwait(false);
    }

    private static V10GuardianOutcome Failure(string prefix, Exception failure) =>
        new(false, V10GuardianOutcomeKind.Failed, prefix + ": " + (failure.Message.Length == 0 ? failure.GetType().Name : failure.Message), null);

    private static async Task<V10GuardianSnapshot> ReadAsync(V10Runtime runtime, CancellationToken token)
    {
        var allGrants = await runtime.Permissions.ListGrantsAsync(null, null, runtime.OwnerContext, token).ConfigureAwait(false);
        var audit = await runtime.Audit.QueryAsync(new AuditQuery(Take: 200), runtime.OwnerContext, token).ConfigureAwait(false);
        var chainValid = await runtime.Audit.VerifyIntegrityAsync(runtime.OwnerContext, token).ConfigureAwait(false);
        var grants = allGrants.Select(grant => ToGrantView(runtime, grant)).ToArray();
        var active = grants.Where(grant => grant.State is "Effective" or "Constrained" or "Issued").ToArray();
        var blocked = grants.Where(grant => grant.State is "Revoked" or "Expired").ToArray();
        var history = audit.Events
            .Where(item => item.Action.StartsWith("approval.", StringComparison.Ordinal) ||
                item.Action is "grant.issued" or "grant.revoked" or "access.revoked")
            .Select(ToReviewView)
            .Reverse()
            .Take(60)
            .ToArray();
        var status = chainValid
            ? $"{Count(active.Length, "active grant")} · {Count(blocked.Length, "revoked or expired grant")} · {Count(audit.Total, "recorded event")} · audit chain verified"
            : $"{Count(active.Length, "active grant")} · {Count(blocked.Length, "revoked or expired grant")} · {Count(audit.Total, "recorded event")} · audit chain integrity could not be verified; do not treat this history as intact";
        return new(active, blocked, history, audit.Total, chainValid, status, DateTimeOffset.UtcNow);
    }

    private static V10GuardianGrantView ToGrantView(V10Runtime runtime, Grant grant)
    {
        var owner = IsOwnerGrant(runtime, grant);
        var (caller, kind) = CallerIdentity(runtime, grant.PrincipalId);
        var constraints = grant.Constraints;
        var trust = constraints.ExpiresAt is { } expires
            ? "Expires " + FormatTime(expires)
            : "Continuing trust";
        var conditionParts = new List<string>();
        if (constraints.DeviceId is { Length: > 0 } device) conditionParts.Add("Device " + device);
        if (constraints.ThreadId is { Length: > 0 } thread) conditionParts.Add("Thread " + thread);
        if (constraints.Purpose is { Length: > 0 } purpose) conditionParts.Add("Purpose: " + purpose);
        if (constraints.MaxUses is { } maxUses) conditionParts.Add($"{grant.Uses}/{maxUses} uses");
        if (constraints.RateLimitPerMinute is { } rate) conditionParts.Add(rate.ToString(CultureInfo.InvariantCulture) + "/min");
        var condition = conditionParts.Count == 0 ? "No extra condition" : string.Join(" · ", conditionParts);
        var exclusions = new List<string>();
        if (constraints.MaxUses is { } limited && grant.Uses >= limited) exclusions.Add("The use limit is exhausted.");
        if (constraints.ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow) exclusions.Add("The trust duration has expired.");
        if (grant.State == GrantState.Revoked) exclusions.Add("Revoked " + (grant.RevokedAt is { } revokedAt ? FormatTime(revokedAt) : "earlier") + (string.IsNullOrWhiteSpace(grant.Reason) ? "." : ": " + grant.Reason));
        var scopes = ScopeOrder.Where(scope => grant.Scopes.Contains(scope, StringComparer.Ordinal))
            .Concat(grant.Scopes.Where(scope => !ScopeOrder.Contains(scope, StringComparer.Ordinal)).OrderBy(scope => scope, StringComparer.Ordinal))
            .ToArray();
        var accessDetail = $"Action: {grant.CapabilityPattern} · Resource: {grant.ResourcePattern}";
        var exclusionsText = exclusions.Count == 0
            ? "No exclusions recorded. Evaluation remains deny-by-default for anything outside this grant."
            : string.Join(" ", exclusions);
        var times = "Created " + FormatTime(grant.IssuedAt) +
            " · Expires " + (constraints.ExpiresAt is { } at ? FormatTime(at) : "not set") +
            " · Last used " + (grant.Uses == 0 ? "not recorded" : "recorded, exact time not stored");
        var canAct = !owner && grant.State is GrantState.Effective or GrantState.Constrained or GrantState.Issued;
        return new(
            grant.GrantId,
            grant.PrincipalId,
            caller,
            kind,
            grant.PrincipalId,
            grant.CapabilityPattern,
            grant.ResourcePattern,
            grant.CapabilityPattern + " · " + ShortResource(grant.ResourcePattern),
            accessDetail,
            scopes,
            grant.State.ToString(),
            trust,
            owner ? "Device owner · full local authority" : condition,
            "Created " + FormatTime(grant.IssuedAt),
            grant.RevokedAt is { } revoked ? "Revoked " + FormatTime(revoked) : string.Empty,
            times,
            exclusionsText,
            owner,
            canAct) { HasExclusions = exclusions.Count > 0 };
    }

    private static V10GuardianReviewView ToReviewView(AuditEvent item)
    {
        var approval = item.Action.StartsWith("approval.", StringComparison.Ordinal);
        var decision = item.Action switch
        {
            "approval.requested" => "Review requested",
            "approval.decided" => "Decided " + item.Outcome,
            "approval.withdrawn" => "Withdrawn by caller",
            "approval.invalidated" => "Invalidated " + item.Outcome,
            "grant.issued" => "Grant issued",
            "grant.revoked" => "Grant revoked",
            "access.revoked" => "Access blocked",
            _ => item.Action
        };
        var scope = item.Scope.Purpose is { Length: > 0 } purpose
            ? $"{item.Scope.TenantId}/{item.Scope.WorkspaceId} · {purpose}"
            : $"{item.Scope.TenantId}/{item.Scope.WorkspaceId}";
        var receipt = $"Event {item.EventId} · recorded {FormatTime(item.OccurredAt)} · outcome {item.Outcome}" +
            (item.DecisionRef is { Length: > 0 } decisionRef ? " · decision " + decisionRef : string.Empty) +
            (item.ReceiptRef is { Length: > 0 } receiptRef ? " · receipt " + receiptRef : string.Empty) +
            " · scope " + scope;
        return new(
            item.EventId,
            item.Action,
            decision,
            item.Actor.PrincipalId,
            item.Target.IdentityKey,
            decision,
            item.Actor.PrincipalId,
            item.Outcome,
            scope,
            item.OccurredAt,
            FormatTime(item.OccurredAt),
            receipt,
            approval);
    }

    private static (string Caller, string Kind) CallerIdentity(V10Runtime runtime, string principalId)
    {
        if (string.Equals(principalId, runtime.Owner.PrincipalId, StringComparison.Ordinal))
            return ("This device owner", "Owner");
        var separator = principalId.IndexOf(':');
        if (separator <= 0) return (principalId, "Caller");
        var prefix = principalId[..separator];
        var name = principalId[(separator + 1)..];
        var kind = prefix.ToLowerInvariant() switch
        {
            "user" => "User",
            "device" => "Device",
            "service" => "Service",
            "agent" => "Agent",
            "organisation" or "org" => "Organisation",
            "guest" => "Guest",
            _ => prefix
        };
        return (name.Length == 0 ? principalId : name, kind);
    }

    private static string CallerName(V10Runtime runtime, string principalId)
    {
        var (caller, kind) = CallerIdentity(runtime, principalId);
        return kind == "Owner" ? caller : caller + " (" + principalId + ")";
    }

    private static string ShortResource(string pattern)
    {
        if (pattern.Length <= 46) return pattern;
        var slash = pattern.LastIndexOf('/');
        var tail = slash >= 0 ? pattern[(slash + 1)..] : pattern;
        return tail.Length <= 40 ? tail : tail[..37] + "…";
    }

    private static bool IsOwnerGrant(V10Runtime runtime, Grant grant) =>
        string.Equals(grant.PrincipalId, runtime.Owner.PrincipalId, StringComparison.Ordinal) &&
        grant.CapabilityPattern == "*" && grant.ResourcePattern == "*" &&
        grant.State is GrantState.Effective or GrantState.Constrained or GrantState.Issued;

    /// <summary>True when every identity matched by <paramref name="narrower"/> is also matched by
    /// <paramref name="broader"/>. The check is deliberately conservative and only accepts
    /// equality, a broader '*', or a trailing-wildcard prefix of the broader pattern.</summary>
    internal static bool IsNarrowerPattern(string broader, string narrower)
    {
        if (broader == narrower) return true;
        if (broader.Length == 0 || narrower.Length == 0) return false;
        if (broader == "*") return true;
        if (broader.EndsWith("/*", StringComparison.Ordinal) || broader.EndsWith(".*", StringComparison.Ordinal) ||
            broader.EndsWith(":*", StringComparison.Ordinal) || broader.EndsWith("-*", StringComparison.Ordinal))
            return narrower.StartsWith(broader[..^1], StringComparison.Ordinal);
        if (broader.EndsWith('*'))
            return narrower.StartsWith(broader[..^1], StringComparison.Ordinal);
        return false;
    }

    internal static string FormatTime(DateTimeOffset at) =>
        at.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Count(int count, string noun) => count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");
}
