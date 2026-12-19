using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Durable work state for queued/starting/running/waiting/paused/completed/
/// failed/stopped work. The task-adjacent view reports current activity or wait
/// with the relevant intervention; closing the panel is purely presentation and
/// never stops a background run.</summary>
public sealed class WorkStateService : IWorkStateService
{
    public static readonly string[] States =
    [
        "queued", "starting", "running", "waiting-user-decision", "waiting-approval",
        "paused", "completed", "failed", "stopped"
    ];

    private static readonly Dictionary<string, string[]> AllowedTransitions = new(StringComparer.Ordinal)
    {
        ["queued"] = ["starting", "failed", "stopped"],
        ["starting"] = ["running", "failed", "stopped"],
        ["running"] = ["waiting-user-decision", "waiting-approval", "paused", "completed", "failed", "stopped"],
        ["waiting-user-decision"] = ["running", "paused", "failed", "stopped"],
        ["waiting-approval"] = ["running", "paused", "failed", "stopped"],
        ["paused"] = ["running", "failed", "stopped"],
        ["completed"] = [],
        ["failed"] = [],
        ["stopped"] = []
    };

    private readonly JsonState<WorkStateStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WorkStateService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<WorkStateStore>(rootDirectory, "intel.work-state");
        _audit = audit;
    }

    public async Task<WorkStateView> RegisterAsync(WorkStateStartRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.WorkId, nameof(request.WorkId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.Title, nameof(request.Title));
        V10Guard.Required(request.Activity, nameof(request.Activity));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var created = new WorkStateView(
                request.WorkId,
                request.TaskId,
                ctx.Principal.PrincipalId,
                request.Title,
                "queued",
                PanelOpen: true,
                request.Activity,
                WaitReason: "none",
                InterventionActions(["queued"]),
                DateTimeOffset.UtcNow);
            var view = await _state.MutateAsync(persisted =>
            {
                if (persisted.Works.ContainsKey(request.WorkId))
                {
                    throw V10Guard.Conflict("work.state_exists", "F-INTEL", "Work with this identity already exists.", ctx.TraceId);
                }

                persisted.Works[created.WorkId] = created;
                return created;
            }, ct).ConfigureAwait(false);
            await AuditAsync("work.state_registered", ctx, view.WorkId, view.State, ct).ConfigureAwait(false);
            return view;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WorkStateView> TransitionAsync(string workId, string state, string? activity, string? waitReason,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(state, nameof(state));
        ValidateState(state);
        var updated = await UpdateOwnedAsync(workId, ctx, current =>
        {
            if (!AllowedTransitions[current.State].Contains(state, StringComparer.Ordinal))
            {
                throw V10Guard.Conflict("work.state_transition_invalid", "F-INTEL",
                    $"Work cannot transition from {current.State} to {state}.", ctx.TraceId);
            }

            return current with
            {
                State = state,
                Activity = string.IsNullOrWhiteSpace(activity) ? DefaultActivity(state) : activity.Trim(),
                WaitReason = state switch
                {
                    "waiting-user-decision" => string.IsNullOrWhiteSpace(waitReason) ? "user-decision" : waitReason.Trim(),
                    "waiting-approval" => string.IsNullOrWhiteSpace(waitReason) ? "approval" : waitReason.Trim(),
                    _ => "none"
                },
                InterventionActions = InterventionActions([state]),
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("work.state_transitioned", ctx, workId, updated.State, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<WorkStateView> OpenPanelAsync(string workId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await UpdateOwnedAsync(workId, ctx, current => current with { PanelOpen = true }, ct).ConfigureAwait(false);
        await AuditAsync("work.panel_opened", ctx, workId, updated.State, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<WorkStateView> ClosePanelAsync(string workId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await UpdateOwnedAsync(workId, ctx, current => current with
        {
            PanelOpen = false
        }, ct).ConfigureAwait(false);
        await AuditAsync("work.panel_closed", ctx, workId, updated.State, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<WorkStateView> InterveneAsync(string workId, string action, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(action, nameof(action));
        var updated = await UpdateOwnedAsync(workId, ctx, current =>
        {
            if (!current.InterventionActions.Contains(action, StringComparer.Ordinal))
            {
                throw V10Guard.Validation("work.intervention_invalid", "F-INTEL",
                    $"Intervention '{action}' is not available while work is {current.State}.");
            }

            var nextState = action switch
            {
                "start" => "starting",
                "pause" => "paused",
                "resume" => "running",
                "stop" => "stopped",
                "provide-decision" => "running",
                "review-approval" => "running",
                _ => throw V10Guard.Validation("work.intervention_invalid", "F-INTEL",
                    "Work intervention must be start, pause, resume, stop, provide-decision or review-approval.")
            };
            return current with
            {
                State = nextState,
                Activity = DefaultActivity(nextState),
                WaitReason = "none",
                InterventionActions = InterventionActions([nextState]),
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }, ct).ConfigureAwait(false);
        await AuditAsync("work.intervened", ctx, workId, action + ":" + updated.State, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<WorkStateView> InspectAsync(string workId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var view = await _state.ReadAsync(persisted =>
            persisted.Works.TryGetValue(workId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (view is null)
        {
            throw V10Guard.NotFound("work.state_not_found", "F-INTEL", "The work does not exist.");
        }

        if (!string.Equals(view.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.Denied("work.state_permission_denied", "F-INTEL", "The work belongs to another principal.", ctx.TraceId);
        }

        return view;
    }

    private async Task<WorkStateView> UpdateOwnedAsync(string workId, RequestContext ctx,
        Func<WorkStateView, WorkStateView> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Works.TryGetValue(workId, out var current))
                {
                    throw V10Guard.NotFound("work.state_not_found", "F-INTEL", "The work does not exist.");
                }

                if (!string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.Denied("work.state_permission_denied", "F-INTEL", "The work belongs to another principal.", ctx.TraceId);
                }

                var updated = update(current);
                persisted.Works[workId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IReadOnlyList<string> InterventionActions(string[] states)
    {
        var state = states[0];
        return state switch
        {
            "queued" => ["start", "stop"],
            "starting" => ["stop"],
            "running" => ["pause", "stop"],
            "waiting-user-decision" => ["provide-decision", "stop"],
            "waiting-approval" => ["review-approval", "stop"],
            "paused" => ["resume", "stop"],
            _ => []
        };
    }

    private static string DefaultActivity(string state) => state switch
    {
        "waiting-user-decision" => "Waiting for the user to decide",
        "waiting-approval" => "Waiting for approval",
        "queued" => "Queued",
        "starting" => "Starting",
        "running" => "Running",
        "paused" => "Paused",
        "completed" => "Completed",
        "failed" => "Failed",
        "stopped" => "Stopped",
        _ => state
    };

    private static void ValidateState(string state)
    {
        if (!States.Contains(state, StringComparer.Ordinal))
        {
            throw V10Guard.Validation("work.state_invalid", "F-INTEL",
                "Work state must be queued, starting, running, waiting-user-decision, waiting-approval, paused, completed, failed or stopped.");
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string workId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(workId, ctx.Principal.PrincipalId, "work.state"), ctx.Principal.PrincipalId, ctx.Scope,
                outcome, null, null, new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private sealed class WorkStateStore
    {
        public Dictionary<string, WorkStateView> Works { get; set; } = new(StringComparer.Ordinal);
    }
}
