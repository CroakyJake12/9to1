using System.Globalization;
using HavenOS.Home.PermissionsTrustNotifications;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Projects permission-relevant V10 audit receipts into the Home permission activity
/// source. The V10 audit owner still decides which events are visible to this profile; this
/// projection only labels recorded receipts and never invents a caller, target or outcome.</summary>
internal static class V10PermissionActivityProjection
{
    private const int PageSize = 500;
    private const int MaxPages = 40;

    internal static bool IsPermissionActivity(string action) =>
        action.StartsWith("grant.", StringComparison.Ordinal) ||
        action.StartsWith("access.", StringComparison.Ordinal) ||
        action.StartsWith("approval.", StringComparison.Ordinal) ||
        action.StartsWith("permission.", StringComparison.Ordinal) ||
        action.StartsWith("capture.", StringComparison.Ordinal) ||
        action.StartsWith("browser.", StringComparison.Ordinal) ||
        action.StartsWith("sandbox.", StringComparison.Ordinal);

    internal static async Task<IReadOnlyList<HomePermissionAuditRecord>> ReadAsync(
        V10Runtime runtime, CancellationToken token)
    {
        var records = new List<HomePermissionAuditRecord>();
        var skip = 0;
        for (var page = 0; page < MaxPages; page++)
        {
            token.ThrowIfCancellationRequested();
            var audit = await runtime.Audit.QueryAsync(new AuditQuery(Skip: skip, Take: PageSize),
                runtime.OwnerContext, token).ConfigureAwait(false);
            foreach (var item in audit.Events)
            {
                if (!IsPermissionActivity(item.Action)) continue;
                records.Add(Project(runtime, item));
            }
            if (audit.NextCursor is null ||
                !int.TryParse(audit.NextCursor, NumberStyles.None, CultureInfo.InvariantCulture, out var next) ||
                next <= skip) break;
            skip = next;
        }
        // Newest first so a long audit history shows current decisions immediately.
        records.Reverse();
        return records;
    }

    private static HomePermissionAuditRecord Project(V10Runtime runtime, AuditEvent item)
    {
        var target = string.IsNullOrWhiteSpace(item.Target.ResourceId) ? item.Target.IdentityKey : item.Target.ResourceId;
        var receipt = string.IsNullOrWhiteSpace(item.ReceiptRef) ? item.EventId : item.ReceiptRef;
        var summary = $"{LabelFor(item.Action)} · {target} · outcome {item.Outcome} · receipt {receipt}";
        return new(item.EventId, item.OccurredAt, item.Actor.PrincipalId, CallerName(runtime, item.Actor.PrincipalId),
            item.Action, target, item.Outcome, SeverityFor(item.Outcome), summary);
    }

    private static string LabelFor(string action) => action switch
    {
        "grant.issued" => "Grant issued",
        "grant.revoked" => "Grant revoked",
        "grant.narrowed" => "Grant narrowed",
        "grant.renewed" => "Grant renewed",
        "grant.narrowing_peer_confirmed" => "Grant narrowing confirmed",
        "access.revoked" => "Access revoked",
        "approval.requested" => "Approval requested",
        "approval.decided" => "Approval decided",
        "approval.withdrawn" => "Approval withdrawn",
        "approval.invalidated" => "Approval invalidated",
        "approval.default_selected" => "Approval default selected",
        "permission.effective_evaluated" => "Permission evaluated",
        "permission.controls_evaluated" => "Permission controls evaluated",
        "capture.configured" => "Capture permission configured",
        "capture.stopped" => "Capture stopped",
        "capture.voice_overlay_changed" => "Capture overlay changed",
        "capture.voice_session_changed" => "Capture session changed",
        "browser.site_granted" => "Site permission granted",
        "browser.site_permission_denied" => "Site permission denied",
        "sandbox.created" => "Sandbox created",
        "sandbox.revoked" => "Sandbox revoked",
        "sandbox.violation" => "Sandbox violation",
        "sandbox.boundary_changed" => "Sandbox boundary changed",
        _ => action
    };

    private static string SeverityFor(string outcome) => outcome.ToLowerInvariant() is
        "denied" or "revoked" or "expired" or "terminated" or "withdrawn" or "failed" or "blocked" or "cancelled"
        ? "warning" : "info";

    private static string CallerName(V10Runtime runtime, string principalId)
    {
        if (string.Equals(principalId, runtime.Owner.PrincipalId, StringComparison.Ordinal))
            return "This device owner";
        var separator = principalId.IndexOf(':');
        if (separator <= 0 || separator == principalId.Length - 1) return principalId;
        return principalId[(separator + 1)..];
    }
}
