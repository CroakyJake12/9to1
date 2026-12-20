using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Haven active-work continuation items. Active work shows task
/// icon/title, labelled state badge and smaller latest-activity line; opening
/// restores the existing workspace/pending decisions with the same task title
/// and state. Returning to another app or closing the view leaves the recorded
/// execution policy in effect. Unavailable selected machine/model/provider
/// shows interruption and preserves saved progress instead of implying the work
/// continued.</summary>
public sealed class HavenActiveWorkService : IHavenActiveWorkService
{
    private static readonly string[] States = ["running", "waiting", "paused", "completed", "failed", "interrupted"];
    private static readonly string[] ResourceKinds = ["machine", "model", "provider"];

    private readonly JsonState<HavenActiveWorkStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HavenActiveWorkService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<HavenActiveWorkStore>(rootDirectory, "platform.haven-active-work");
        _audit = audit;
    }

    public async Task<HavenActiveWorkView> StartAsync(HavenActiveWorkStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.WorkId, nameof(request.WorkId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.TaskTitle, nameof(request.TaskTitle));
        V10Guard.Required(request.TaskIcon, nameof(request.TaskIcon));
        V10Guard.Required(request.State, nameof(request.State));
        V10Guard.Required(request.LatestActivity, nameof(request.LatestActivity));
        V10Guard.Required(request.WorkspaceId, nameof(request.WorkspaceId));
        V10Guard.Required(request.SelectedPage, nameof(request.SelectedPage));
        V10Guard.Required(request.ExecutionPolicy, nameof(request.ExecutionPolicy));
        V10Guard.Required(request.SelectedMachine, nameof(request.SelectedMachine));
        V10Guard.Required(request.SelectedModel, nameof(request.SelectedModel));
        V10Guard.Required(request.SelectedProvider, nameof(request.SelectedProvider));
        V10Guard.NotNull(request.PendingDecisions, nameof(request.PendingDecisions));
        if (!States.Contains(request.State, StringComparer.OrdinalIgnoreCase))
        {
            throw V10Guard.Validation("haven-active-work.state_invalid", "F-PLAT",
                "Active-work state must be running, waiting, paused, completed, failed or interrupted.");
        }

        var state = request.State.Trim().ToLowerInvariant();
        var badge = string.IsNullOrWhiteSpace(request.StateBadge) ? TitleCase(state) : request.StateBadge.Trim();
        var item = new StoredActiveWork
        {
            WorkId = request.WorkId.Trim(),
            TaskId = request.TaskId.Trim(),
            PrincipalId = ctx.Principal.PrincipalId,
            TaskTitle = request.TaskTitle.Trim(),
            TaskIcon = request.TaskIcon.Trim(),
            State = state,
            StateBadge = badge,
            LatestActivityLine = request.LatestActivity.Trim(),
            LatestActivityStyle = "smaller",
            WorkspaceId = request.WorkspaceId.Trim(),
            CurrentApp = string.IsNullOrWhiteSpace(request.CurrentApp) ? "haven" : request.CurrentApp.Trim(),
            SelectedPage = request.SelectedPage.Trim(),
            Draft = request.Draft ?? string.Empty,
            PendingDecisions = request.PendingDecisions.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray(),
            ExecutionPolicy = request.ExecutionPolicy.Trim(),
            SelectedMachine = request.SelectedMachine.Trim(),
            SelectedModel = request.SelectedModel.Trim(),
            SelectedProvider = request.SelectedProvider.Trim(),
            MachineAvailable = true,
            ModelAvailable = true,
            ProviderAvailable = true,
            Interrupted = state == "interrupted",
            StateBeforeInterruption = state == "interrupted" ? "paused" : null,
            StateBadgeBeforeInterruption = state == "interrupted" ? badge : null,
            LatestActivityBeforeInterruption = state == "interrupted" ? request.LatestActivity.Trim() : null,
            SavedProgressPreserved = true,
            WorkContinued = state == "running",
            Message = "Active-work item recorded in Haven with its workspace and pending decisions.",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Items.ContainsKey(item.WorkId))
                {
                    throw V10Guard.Conflict("haven-active-work.exists", "F-PLAT",
                        "An active-work item with this identity already exists.", ctx.TraceId);
                }

                if (persisted.Items.Values.Any(existing =>
                    string.Equals(existing.PrincipalId, item.PrincipalId, StringComparison.Ordinal) &&
                    string.Equals(existing.TaskId, item.TaskId, StringComparison.Ordinal)))
                {
                    throw V10Guard.Conflict("haven-active-work.task_exists", "F-PLAT",
                        "An active-work item already exists for this task.", ctx.TraceId);
                }

                persisted.Items[item.WorkId] = item;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("haven_active_work.started", ctx, item, "started", ct).ConfigureAwait(false);
        return ToView(item);
    }

    public async Task<IReadOnlyList<HavenActiveWorkView>> ListAsync(RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var items = await _state.ReadAsync(persisted => persisted.Items.Values
            .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
            .OrderBy(item => item.TaskTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.WorkId, StringComparer.Ordinal)
            .Select(ToView)
            .ToArray(), ct).ConfigureAwait(false);
        return items;
    }

    public async Task<HavenActiveWorkView> InspectAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        return ToView(await ReadOwnedAsync(workId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<HavenActiveWorkView> OpenAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId, ctx, current =>
        {
            current.WorkspaceOpen = true;
            current.ViewOpen = true;
            current.CurrentApp = "haven";
            current.Message = $"Opened Haven task '{current.TaskTitle}' in its existing workspace; the same task title and state {current.StateBadge} identify the return destination and pending decisions were restored.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_active_work.opened", ctx, updated, "opened", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<HavenActiveWorkView> ReturnToAppAsync(string workId, string appId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(appId, nameof(appId));
        var updated = await MutateOwnedAsync(workId, ctx, current =>
        {
            current.WorkspaceOpen = false;
            current.ViewOpen = false;
            current.CurrentApp = appId.Trim();
            current.Message = $"Returned to app '{appId.Trim()}'; recorded execution policy '{current.ExecutionPolicy}' remains in effect and the task state is unchanged.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_active_work.returned_to_app", ctx, updated, appId.Trim(), ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<HavenActiveWorkView> CloseViewAsync(string workId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var updated = await MutateOwnedAsync(workId, ctx, current =>
        {
            current.WorkspaceOpen = false;
            current.ViewOpen = false;
            current.Message = $"Closed the Haven active-work view; recorded execution policy '{current.ExecutionPolicy}' remains in effect and saved progress is preserved.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_active_work.view_closed", ctx, updated, "closed", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<HavenActiveWorkView> ReportUnavailableAsync(string workId, string resourceKind,
        string resourceId, string reason, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        V10Guard.Required(resourceId, nameof(resourceId));
        V10Guard.Required(reason, nameof(reason));
        var kind = NormalizeResourceKind(resourceKind);
        var updated = await MutateOwnedAsync(workId, ctx, current =>
        {
            var selected = SelectedResourceId(current, kind);
            if (!string.Equals(selected, resourceId.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Validation("haven-active-work.resource_not_selected", "F-PLAT",
                    "Unavailability must identify the task's selected machine, model or provider.");
            }

            if (!current.Interrupted)
            {
                current.StateBeforeInterruption = current.State;
                current.StateBadgeBeforeInterruption = current.StateBadge;
                current.LatestActivityBeforeInterruption = current.LatestActivityLine;
            }

            SetAvailable(current, kind, false);
            current.Interrupted = true;
            current.InterruptionKind = kind;
            current.InterruptionResourceId = resourceId.Trim();
            current.InterruptionReason = reason.Trim();
            current.State = "interrupted";
            current.StateBadge = "Interrupted";
            current.WorkContinued = false;
            current.SavedProgressPreserved = true;
            current.LatestActivityStyle = "smaller";
            current.LatestActivityLine =
                $"Interrupted: selected {kind} '{resourceId.Trim()}' unavailable — saved progress preserved.";
            current.Message =
                $"Selected {kind} '{resourceId.Trim()}' is unavailable ({reason.Trim()}); the task shows an interruption and preserves saved progress rather than implying work continued.";
            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_active_work.unavailable", ctx, updated, $"{kind}:{resourceId.Trim()}", ct).ConfigureAwait(false);
        return ToView(updated);
    }

    public async Task<HavenActiveWorkView> ReportAvailableAsync(string workId, string resourceKind,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(workId, nameof(workId));
        var kind = NormalizeResourceKind(resourceKind);
        var updated = await MutateOwnedAsync(workId, ctx, current =>
        {
            SetAvailable(current, kind, true);
            if (current.Interrupted && current.MachineAvailable && current.ModelAvailable && current.ProviderAvailable)
            {
                var restoredState = current.StateBeforeInterruption ?? "paused";
                current.State = restoredState;
                current.StateBadge = current.StateBadgeBeforeInterruption ?? TitleCase(restoredState);
                current.LatestActivityLine = current.LatestActivityBeforeInterruption ??
                    $"Selected {kind} available again; saved progress preserved.";
                current.Interrupted = false;
                current.InterruptionKind = null;
                current.InterruptionResourceId = null;
                current.InterruptionReason = null;
                current.WorkContinued = restoredState == "running";
                current.SavedProgressPreserved = true;
                current.Message =
                    $"Selected {kind} is available again; saved progress is preserved and the task state returned to {current.StateBadge}.";
            }
            else if (current.Interrupted)
            {
                current.WorkContinued = false;
                current.Message =
                    $"Selected {kind} is available again, but another selected resource remains unavailable; the interruption stays in effect.";
            }
            else
            {
                current.Message = $"Selected {kind} is available.";
            }

            current.UpdatedAt = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("haven_active_work.available", ctx, updated, kind, ct).ConfigureAwait(false);
        return ToView(updated);
    }

    private static string NormalizeResourceKind(string? kind)
    {
        var match = ResourceKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("haven-active-work.resource_kind_invalid", "F-PLAT",
                "Unavailability must identify the selected machine, model or provider.");
        }

        return match;
    }

    private static string SelectedResourceId(StoredActiveWork current, string kind) => kind switch
    {
        "machine" => current.SelectedMachine,
        "model" => current.SelectedModel,
        _ => current.SelectedProvider
    };

    private static void SetAvailable(StoredActiveWork current, string kind, bool available)
    {
        switch (kind)
        {
            case "machine": current.MachineAvailable = available; break;
            case "model": current.ModelAvailable = available; break;
            default: current.ProviderAvailable = available; break;
        }
    }

    private static string TitleCase(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static HavenActiveWorkView ToView(StoredActiveWork current) =>
        new(
            current.WorkId,
            current.TaskId,
            current.PrincipalId,
            current.TaskTitle,
            current.TaskIcon,
            current.State,
            current.StateBadge,
            current.LatestActivityLine,
            current.LatestActivityStyle,
            current.WorkspaceId,
            current.CurrentApp,
            current.WorkspaceOpen,
            current.ViewOpen,
            current.Interrupted,
            current.InterruptionKind,
            current.InterruptionResourceId,
            current.InterruptionReason,
            current.WorkContinued,
            current.SavedProgressPreserved,
            current.SelectedMachine,
            current.SelectedModel,
            current.SelectedProvider,
            current.MachineAvailable,
            current.ModelAvailable,
            current.ProviderAvailable,
            current.ExecutionPolicy,
            ExecutionPolicyInEffect: true,
            new HavenRestoredWorkspace(
                current.WorkspaceId,
                current.SelectedPage,
                current.Draft,
                current.PendingDecisions,
                Restored: current.WorkspaceOpen,
                current.TaskTitle,
                current.State,
                current.StateBadge,
                RecognisableWithoutTransientStatus: true,
                current.UpdatedAt),
            current.PendingDecisions,
            current.Message,
            current.UpdatedAt);

    private async Task<StoredActiveWork> ReadOwnedAsync(string workId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Items.TryGetValue(workId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null ||
            !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("haven-active-work.not_found", "F-PLAT",
                "The Haven active-work item does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredActiveWork> MutateOwnedAsync(string workId, RequestContext ctx,
        Func<StoredActiveWork, StoredActiveWork> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Items.TryGetValue(workId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("haven-active-work.not_found", "F-PLAT",
                        "The Haven active-work item does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Items[workId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredActiveWork current,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(current.WorkId, current.PrincipalId, "haven.active-work"),
                current.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class HavenActiveWorkStore
    {
        public Dictionary<string, StoredActiveWork> Items { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredActiveWork
    {
        public string WorkId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskTitle { get; set; } = string.Empty;
        public string TaskIcon { get; set; } = string.Empty;
        public string State { get; set; } = "running";
        public string StateBadge { get; set; } = "Running";
        public string LatestActivityLine { get; set; } = string.Empty;
        public string LatestActivityStyle { get; set; } = "smaller";
        public string WorkspaceId { get; set; } = string.Empty;
        public string CurrentApp { get; set; } = "haven";
        public bool WorkspaceOpen { get; set; }
        public bool ViewOpen { get; set; }
        public string SelectedPage { get; set; } = string.Empty;
        public string Draft { get; set; } = string.Empty;
        public IReadOnlyList<string> PendingDecisions { get; set; } = [];
        public string ExecutionPolicy { get; set; } = string.Empty;
        public string SelectedMachine { get; set; } = string.Empty;
        public string SelectedModel { get; set; } = string.Empty;
        public string SelectedProvider { get; set; } = string.Empty;
        public bool MachineAvailable { get; set; } = true;
        public bool ModelAvailable { get; set; } = true;
        public bool ProviderAvailable { get; set; } = true;
        public bool Interrupted { get; set; }
        public string? InterruptionKind { get; set; }
        public string? InterruptionResourceId { get; set; }
        public string? InterruptionReason { get; set; }
        public string? StateBeforeInterruption { get; set; }
        public string? StateBadgeBeforeInterruption { get; set; }
        public string? LatestActivityBeforeInterruption { get; set; }
        public bool WorkContinued { get; set; }
        public bool SavedProgressPreserved { get; set; } = true;
        public string? Message { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
