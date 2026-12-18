using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Interface;

/// <summary>Accessibility semantic validation, focus ownership, announcements and reduced motion.</summary>
public sealed class AccessibilityService : IAccessibilityService
{
    private readonly JsonState<AccessibilityState> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AccessibilityService(string rootDirectory)
    {
        _state = new JsonState<AccessibilityState>(rootDirectory, "interface.accessibility");
    }

    public async Task<FocusState> FocusAsync(string surfaceId, string target, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        V10Guard.Required(target, nameof(target));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var current = state.Focus.TryGetValue(surfaceId, out var existing) ? existing : new FocusState(surfaceId, null, false, [], null);
                var updated = current with { FocusedTarget = target, FocusVisible = true };
                state.Focus[surfaceId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FocusState> InspectFocusAsync(string surfaceId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.Focus.TryGetValue(surfaceId, out var existing) ? existing : new FocusState(surfaceId, null, false, [], null), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<FocusState> AnnounceAsync(string surfaceId, string message, string politeness, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(surfaceId, nameof(surfaceId));
        V10Guard.Required(message, nameof(message));
        if (politeness is not ("polite" or "assertive"))
        {
            throw V10Guard.Validation("interface.live_region_politeness", "F-IFACE", "An accessibility announcement must be polite or assertive.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var current = state.Focus.TryGetValue(surfaceId, out var existing) ? existing : new FocusState(surfaceId, null, false, [], null);
                var updated = current with { LastAnnouncement = message };
                state.Focus[surfaceId] = updated;
                state.Announcements.Add(new AnnouncementRecord($"announce-{Guid.NewGuid():N}", surfaceId, message, politeness, DateTimeOffset.UtcNow));
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> SetReducedMotionAsync(bool reduced, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                state.ReducedMotion = reduced;
                return state.ReducedMotion;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> GetReducedMotionAsync(RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(state => state.ReducedMotion, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<AccessibilityReport> ValidateTreeAsync(SemanticNode root, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(root, nameof(root));
        var issues = new List<string>();
        var count = 0;
        void Visit(SemanticNode node, string path)
        {
            count++;
            if (string.IsNullOrWhiteSpace(node.Role))
            {
                issues.Add($"{path}: missing semantic role");
            }

            if (string.IsNullOrWhiteSpace(node.Name) && node.Role is not ("presentation" or "none"))
            {
                issues.Add($"{path}: missing accessible name");
            }

            if (node.Focusable && (!node.KeyboardOperable || !node.VisibleFocus))
            {
                issues.Add($"{path}: focusable control must be keyboard operable with visible focus");
            }

            if (node.Role is "button" or "checkbox" or "link" or "textbox" && node.States.Count == 0)
            {
                issues.Add($"{path}: interactive control reports no state");
            }

            foreach (var child in node.Children)
            {
                Visit(child, $"{path}/{child.Role}:{child.Name}");
            }
        }

        Visit(root, root.Role);
        return Task.FromResult(new AccessibilityReport(issues.Count == 0, issues, count));
    }

    private sealed class AccessibilityState
    {
        public Dictionary<string, FocusState> Focus { get; set; } = new(StringComparer.Ordinal);
        public bool ReducedMotion { get; set; }
        public List<AnnouncementRecord> Announcements { get; set; } = [];
    }

    private sealed record AnnouncementRecord(string AnnouncementId, string SurfaceId, string Message, string Politeness, DateTimeOffset At);
}

/// <summary>Notification dedupe, redaction, expiry and stale-action fencing.</summary>
public sealed class NotificationService : INotificationService
{
    private readonly JsonState<NotificationState> _state;
    private readonly IPermissionAuthority _permissions;
    private readonly IOperationRuntime _operations;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, INotificationActionHandler> _handlers = new(StringComparer.Ordinal);

    public NotificationService(string rootDirectory, IPermissionAuthority permissions, IOperationRuntime operations, IAuditService audit)
    {
        _state = new JsonState<NotificationState>(rootDirectory, "interface.notifications");
        _permissions = permissions;
        _operations = operations;
        _audit = audit;
    }

    public async Task<NotificationRecord> PresentAsync(NotificationRequest request, INotificationActionHandler? handler, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Origin, nameof(request.Origin));
        V10Guard.Required(request.RecipientPrincipalId, nameof(request.RecipientPrincipalId));
        V10Guard.Required(request.Title, nameof(request.Title));
        V10Guard.Required(request.DedupeKey, nameof(request.DedupeKey));
        var decision = await _permissions.EvaluateAsync(
            new AuthorizationRequest(ctx.Principal, ctx.SessionId, "notification.present", V10Contract.Version, new ResourceRef(request.Origin, "F-IFACE", "notification"), ctx.Scope, ["use"], EffectClass.LocalWrite),
            ctx,
            ct).ConfigureAwait(false);
        if (decision.Kind != PolicyDecisionKind.Allow)
        {
            throw V10Guard.Denied("interface.notification_denied", "F-IFACE", "The principal is not authorised to present this notification.", ctx.TraceId);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.MutateAsync(state =>
            {
                var key = $"{request.RecipientPrincipalId}|{request.DedupeKey}";
                if (state.Dedupe.TryGetValue(key, out var existingId) && state.Notifications.TryGetValue(existingId, out var existing))
                {
                    return existing;
                }

                var now = DateTimeOffset.UtcNow;
                var redacted = request.ContainsSecretPayload;
                var id = $"notification-{Guid.NewGuid():N}";
                var created = new NotificationRecord(
                    id,
                    request.Origin,
                    request.RecipientPrincipalId,
                    request.Category,
                    request.Urgency,
                    request.Title,
                    redacted ? "[redacted]" : request.Body,
                    request.Actions.ToArray(),
                    request.DedupeKey,
                    request.ExpiresAt is { } expiry && expiry <= now ? "expired" : "presented",
                    request.ExpiresAt,
                    request.ExpiresAt is { } presentedExpiry && presentedExpiry <= now ? null : now,
                    Redacted: redacted);
                state.Notifications[id] = created;
                state.Dedupe[key] = id;
                return created;
            }, ct).ConfigureAwait(false);
            if (handler is not null)
            {
                _handlers[record.NotificationId] = handler;
            }

            await AuditAsync("notification.presented", ctx, record.NotificationId, record.State, ct).ConfigureAwait(false);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NotificationRecord> DismissAsync(string notificationId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(notificationId, nameof(notificationId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                if (!state.Notifications.TryGetValue(notificationId, out var record))
                {
                    throw V10Guard.NotFound("interface.notification_not_found", "F-IFACE", "The notification does not exist.");
                }

                if (record.State is "dismissed" or "actioned" or "expired")
                {
                    return record;
                }

                var dismissed = record with { State = "dismissed", AcknowledgedAt = DateTimeOffset.UtcNow };
                state.Notifications[notificationId] = dismissed;
                return dismissed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NotificationActionReceipt> ActAsync(string notificationId, string actionId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(notificationId, nameof(notificationId));
        V10Guard.Required(actionId, nameof(actionId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var record = await _state.ReadAsync(
                state => state.Notifications.TryGetValue(notificationId, out var found) ? found : throw V10Guard.NotFound("interface.notification_not_found", "F-IFACE", "The notification does not exist."), ct).ConfigureAwait(false);
            if (record.State is "dismissed" or "expired" or "actioned")
            {
                return new NotificationActionReceipt($"action-{Guid.NewGuid():N}", notificationId, actionId, false, "stale", DateTimeOffset.UtcNow, "The notification was dismissed, expired or already actioned.");
            }

            if (record.ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow)
            {
                return new NotificationActionReceipt($"action-{Guid.NewGuid():N}", notificationId, actionId, false, "expired", DateTimeOffset.UtcNow, "The notification expired before the action was invoked.");
            }

            var action = record.Actions.FirstOrDefault(item => string.Equals(item.ActionId, actionId, StringComparison.Ordinal));
            if (action is null)
            {
                throw V10Guard.NotFound("interface.notification_action_not_found", "F-IFACE", "The notification does not declare this action.");
            }

            if (action.RequiresReview)
            {
                return new NotificationActionReceipt($"action-{Guid.NewGuid():N}", notificationId, actionId, false, "review_required", DateTimeOffset.UtcNow, "The action requires an exact review through the owning operation.");
            }

            if (!_handlers.TryGetValue(notificationId, out var handler))
            {
                return new NotificationActionReceipt($"action-{Guid.NewGuid():N}", notificationId, actionId, false, "unavailable", DateTimeOffset.UtcNow, "The owning action handler is not available in this runtime.");
            }

            var operation = new OperationEnvelope(
                $"op-{Guid.NewGuid():N}",
                ctx.Principal,
                "notification.action",
                V10Contract.Version,
                new ResourceRef(notificationId, record.Origin, "notification"),
                null,
                ctx.Scope,
                EffectClass.LocalWrite,
                $"notification|{notificationId}|{actionId}|{Guid.NewGuid():N}",
                null,
                actionId,
                "notification action",
                RiskClass.Low,
                ctx.SessionId);
            var dispatch = await _operations.ExecuteAsync(operation, actionId, new NotificationOperationHandler(handler, record, action), ctx, ct).ConfigureAwait(false);
            await _state.MutateAsync(state =>
            {
                if (state.Notifications.TryGetValue(notificationId, out var current))
                {
                    state.Notifications[notificationId] = current with { State = "actioned", ActionedAt = DateTimeOffset.UtcNow, ActionedId = actionId };
                }

                return true;
            }, ct).ConfigureAwait(false);
            return new NotificationActionReceipt($"action-{Guid.NewGuid():N}", notificationId, actionId, dispatch.Receipt.IsSuccess, "actioned", DateTimeOffset.UtcNow, null, dispatch);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<NotificationRecord>> ListAsync(string recipientPrincipalId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(recipientPrincipalId, nameof(recipientPrincipalId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(
                state => state.Notifications.Values.Where(item => item.RecipientPrincipalId == recipientPrincipalId).OrderBy(item => item.PresentedAt).ToArray(),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string notificationId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action, new ResourceRef(notificationId, "F-IFACE", "notification"), "interface", ctx.Scope, outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class NotificationOperationHandler : IOperationHandler
    {
        private readonly INotificationActionHandler _handler;
        private readonly NotificationRecord _record;
        private readonly NotificationAction _action;

        public NotificationOperationHandler(INotificationActionHandler handler, NotificationRecord record, NotificationAction action)
        {
            _handler = handler;
            _record = record;
            _action = action;
        }

        public Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input, RequestContext ctx, CancellationToken ct) =>
            _handler.ExecuteAsync(_record, _action, ctx, ct);
    }

    private sealed class NotificationState
    {
        public Dictionary<string, NotificationRecord> Notifications { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Dedupe { get; set; } = new(StringComparer.Ordinal);
    }
}
