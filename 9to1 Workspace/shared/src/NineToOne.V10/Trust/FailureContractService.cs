using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Shared failure surfaces and routing. User-facing operation errors
/// route through the shared notification presentation; field validation and
/// durable state stay at the affected resource; safe diagnostic details are
/// expandable but exclude secrets and internal identifiers.</summary>
public sealed class FailureContractService : IFailureContractService
{
    private static readonly Dictionary<string, (ErrorCategory Category, bool Retryable, string NextAction)> Kinds = new(StringComparer.Ordinal)
    {
        ["invalid-input"] = (ErrorCategory.Validation, false, "Correct the invalid input and retry."),
        ["unsupported-capability"] = (ErrorCategory.Unsupported, false, "Use a supported capability or provider."),
        ["missing-dependency"] = (ErrorCategory.NotFound, false, "Install or enable the missing dependency."),
        ["permission-required"] = (ErrorCategory.Permission, true, "Review and request the required permission."),
        ["permission-denied"] = (ErrorCategory.Permission, false, "Review the denied access and request permission."),
        ["revision-conflict"] = (ErrorCategory.Conflict, true, "Reload the current revision or save a copy before retrying."),
        ["unavailable-resource"] = (ErrorCategory.Unavailable, true, "Retry when the resource is available or choose another."),
        ["quota-exceeded"] = (ErrorCategory.Unavailable, true, "Reduce usage or adjust the quota before retrying."),
        ["cancelled"] = (ErrorCategory.Cancelled, true, "Retry when ready."),
        ["unknown-outcome"] = (ErrorCategory.Timeout, false, "Reconcile with the owning service before retrying.")
    };

    private static readonly string[] Modes = ["notification", "field", "resource-state"];

    private static readonly string[] UnsafeKeyFragments =
    [
        "secret", "password", "passwd", "token", "authorization", "auth", "cookie", "credential",
        "apikey", "api-key", "private", "session", "trace", "request", "principal", "internal", "account"
    ];

    private readonly JsonState<FailureContractStore> _state;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FailureContractService(string rootDirectory, INotificationService notifications, IAuditService audit)
    {
        _state = new JsonState<FailureContractStore>(rootDirectory, "trust.failure-contract");
        _notifications = notifications;
        _audit = audit;
    }

    public async Task<FailureSurface> RecordAsync(FailureContractInput input, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(input, nameof(input));
        V10Guard.Required(input.FailureId, nameof(input.FailureId));
        V10Guard.Required(input.Kind, nameof(input.Kind));
        V10Guard.Required(input.Stage, nameof(input.Stage));
        V10Guard.Required(input.RetainedWork, nameof(input.RetainedWork));
        if (!Kinds.TryGetValue(input.Kind, out var definition))
        {
            throw V10Guard.Validation("failure.kind_invalid", "F-TRUST",
                "The failure kind must be invalid-input, unsupported-capability, missing-dependency, permission-required, permission-denied, revision-conflict, unavailable-resource, quota-exceeded, cancelled or unknown-outcome.");
        }

        var mode = string.IsNullOrWhiteSpace(input.PresentationMode) ? "notification" : input.PresentationMode;
        if (!Modes.Contains(mode, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("failure.presentation_invalid", "F-TRUST",
                "User-facing operation errors must use the shared notification presentation; field validation and durable state use the affected resource presentation.");
        }

        var nextAction = string.IsNullOrWhiteSpace(input.NextAction) ? definition.NextAction : input.NextAction.Trim();
        FieldValidationState? fieldValidation = null;
        string? notificationId = null;
        string? resourceId = input.ResourceId;
        string? durableState = input.DurableState;
        if (mode == "field")
        {
            if (input.Kind != "invalid-input")
            {
                throw V10Guard.Validation("failure.field_kind_invalid", "F-TRUST",
                    "Field-level validation is only for invalid input kept at the affected resource.");
            }

            if (string.IsNullOrWhiteSpace(input.FieldPath) || string.IsNullOrWhiteSpace(input.ResourceId))
            {
                throw V10Guard.Validation("failure.field_required", "F-TRUST",
                    "Field-level validation requires the affected resource and field path.");
            }

            fieldValidation = new FieldValidationState(input.FieldPath!, nextAction, input.ResourceId!,
                input.ResourceRevision, nextAction);
            durableState ??= input.ResourceRevision;
        }
        else if (mode == "resource-state")
        {
            if (string.IsNullOrWhiteSpace(input.ResourceId) || string.IsNullOrWhiteSpace(input.DurableState))
            {
                throw V10Guard.Validation("failure.resource_state_required", "F-TRUST",
                    "A durable resource-state failure requires the affected resource and its truthful durable state.");
            }
        }
        else
        {
            var notification = await _notifications.PresentAsync(
                new NotificationRequest(
                    "failure-contract",
                    ctx.Principal.PrincipalId,
                    "operation-error-" + input.Kind,
                    input.Kind is "revision-conflict" or "unknown-outcome" ? "high" : "normal",
                    "Operation could not complete",
                    $"Failed stage: {input.Stage}. Retained work: {input.RetainedWork}. Next: {nextAction}",
                    [new NotificationAction("details", "Details", false)],
                    input.FailureId,
                    ScopeKey: ctx.Scope.WorkspaceId), null, ctx, ct).ConfigureAwait(false);
            notificationId = notification.NotificationId;
        }

        var safeDiagnostics = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.SafeDiagnostics is not null)
        {
            foreach (var pair in input.SafeDiagnostics)
            {
                var key = pair.Key.Trim();
                var lower = key.ToLowerInvariant();
                if (key.Length == 0 || UnsafeKeyFragments.Any(fragment => lower.Contains(fragment, StringComparison.Ordinal)))
                {
                    continue;
                }

                var value = pair.Value ?? string.Empty;
                if (value.Contains("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                    value.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
                    value.Contains("internal", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                safeDiagnostics[key] = value.Length > 160 ? value[..160] : value;
            }
        }

        var surface = new FailureSurface(
            input.FailureId,
            ctx.Principal.PrincipalId,
            input.Kind,
            input.Kind,
            definition.Category,
            definition.Retryable,
            input.Stage,
            input.RetainedWork,
            nextAction,
            mode,
            notificationId,
            fieldValidation,
            resourceId,
            input.ResourceRevision,
            durableState,
            safeDiagnostics,
            SafeDiagnosticsExpandable: true,
            InternalDetailsRedacted: true,
            DateTimeOffset.UtcNow);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Failures.ContainsKey(surface.FailureId))
                {
                    throw V10Guard.Conflict("failure.exists", "F-TRUST",
                        "A failure surface with this identity already exists.", ctx.TraceId);
                }

                state.Failures[surface.FailureId] = surface;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("failure.recorded", ctx, surface.FailureId,
            surface.Kind + ":" + surface.PresentationMode, ct).ConfigureAwait(false);
        return surface;
    }

    public async Task<FailureSurface> InspectAsync(string failureId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(failureId, nameof(failureId));
        var surface = await _state.ReadAsync(state =>
            state.Failures.TryGetValue(failureId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (surface is null)
        {
            throw V10Guard.NotFound("failure.not_found", "F-TRUST", "The failure surface does not exist.");
        }

        if (!string.Equals(surface.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("failure.permission_denied", "F-TRUST",
                "The failure surface belongs to another principal.", ctx.TraceId);
        }

        return surface;
    }

    public async Task<IReadOnlyList<FailureSurface>> ListAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        return await _state.ReadAsync(state => state.Failures.Values
            .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderBy(item => item.FailureId, StringComparer.Ordinal)
            .ToArray(), ct).ConfigureAwait(false);
    }

    private async Task AuditAsync(string action, RequestContext ctx, string failureId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(failureId, ctx.Principal.PrincipalId, "failure.surface"), ctx.Principal.PrincipalId,
                ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class FailureContractStore
    {
        public Dictionary<string, FailureSurface> Failures { get; set; } = new(StringComparer.Ordinal);
    }
}
