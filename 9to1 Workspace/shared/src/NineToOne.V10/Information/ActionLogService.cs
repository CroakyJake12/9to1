using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Action Log discovery and filters. Records are scoped to their owning
/// principal; opening, inspecting, filtering and paginating action-log events is
/// read-only and never executes an operation.</summary>
public sealed class ActionLogService : IActionLogService
{
    private readonly JsonState<ActionLogStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ActionLogService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<ActionLogStore>(rootDirectory, "info.action-log");
        _audit = audit;
    }

    public async Task<ActionLogView> RecordAsync(ActionLogEventRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.EventId, nameof(request.EventId));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        V10Guard.Required(request.ConversationId, nameof(request.ConversationId));
        V10Guard.Required(request.Action, nameof(request.Action));
        V10Guard.Required(request.Actor, nameof(request.Actor));
        V10Guard.Required(request.Tool, nameof(request.Tool));
        V10Guard.Required(request.Outcome, nameof(request.Outcome));
        V10Guard.Required(request.RunId, nameof(request.RunId));
        V10Guard.Required(request.AttemptId, nameof(request.AttemptId));
        V10Guard.Required(request.Target, nameof(request.Target));
        V10Guard.Required(request.Receipt, nameof(request.Receipt));
        var at = request.At ?? DateTimeOffset.UtcNow;
        var stored = new StoredActionEvent
        {
            EventId = request.EventId,
            PrincipalId = ctx.Principal.PrincipalId,
            TaskId = request.TaskId,
            ConversationId = request.ConversationId,
            Action = request.Action,
            Actor = request.Actor,
            Tool = request.Tool,
            Outcome = request.Outcome,
            StateBadge = string.IsNullOrWhiteSpace(request.StateBadge) ? request.Outcome : request.StateBadge.Trim(),
            RunId = request.RunId,
            AttemptId = request.AttemptId,
            Target = request.Target,
            Receipt = request.Receipt,
            At = at,
            GroupId = string.IsNullOrWhiteSpace(request.GroupId) ? null : request.GroupId.Trim(),
            GroupName = string.IsNullOrWhiteSpace(request.GroupName) ? null : request.GroupName.Trim(),
            PendingApproval = request.PendingApproval,
            ApprovalState = request.PendingApproval ? "pending" : "none",
            DetailText = string.IsNullOrWhiteSpace(request.DetailText) ? request.Action : request.DetailText
        };
        var key = Key(stored.PrincipalId, stored.EventId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(persisted =>
            {
                if (persisted.Events.ContainsKey(key))
                {
                    throw V10Guard.Conflict("actionlog.event_exists", "F-INFO",
                        "An action-log event with this identity already exists for the principal.", ctx.TraceId);
                }

                persisted.Events[key] = stored;
                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId,
                "action_log.event_recorded",
                new ResourceRef(stored.EventId, stored.PrincipalId, "action_log.event"),
                stored.PrincipalId, ctx.Scope, stored.Outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
        return await OpenAsync(new ActionLogOpenRequest(request.TaskId), ctx, ct).ConfigureAwait(false);
    }

    public async Task<ActionLogView> OpenAsync(ActionLogOpenRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.TaskId, nameof(request.TaskId));
        if (request.Page < 1)
        {
            throw V10Guard.Validation("actionlog.page_invalid", "F-INFO",
                "The action-log page must be at least one.");
        }

        if (request.PageSize is < 1 or > 200)
        {
            throw V10Guard.Validation("actionlog.page_size_invalid", "F-INFO",
                "The action-log page size must be between one and two hundred.");
        }

        var events = await _state.ReadAsync(persisted =>
            persisted.Events.Values
                .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                .OrderBy(item => item.At)
                .ThenBy(item => item.EventId, StringComparer.Ordinal)
                .ToList(), ct).ConfigureAwait(false);

        var timeOptions = new[]
        {
            new ActionLogFilterOption("All", "All"),
            new ActionLogFilterOption("Today", "Today"),
            new ActionLogFilterOption("Last 7 days", "Last 7 days"),
            new ActionLogFilterOption("Last 30 days", "Last 30 days")
        };
        var taskOptions = BuildOptions(events.Select(item => item.TaskId).Append(request.TaskId));
        var runOptions = BuildOptions(events.Select(item => item.RunId));
        var attemptOptions = BuildOptions(events.Select(item => item.AttemptId));
        var actorOptions = BuildOptions(events.Select(item => item.Actor));
        var toolOptions = BuildOptions(events.Select(item => item.Tool));
        var outcomeOptions = BuildOptions(events.Select(item => item.Outcome));

        string taskFilter;
        string runFilter;
        string attemptFilter;
        string actorFilter;
        string toolFilter;
        string outcomeFilter;
        string timeFilter;
        string? searchText;
        bool groupRelated;
        IReadOnlyList<string> expandedGroupIds;
        if (request.ClearFilters)
        {
            taskFilter = request.TaskId;
            runFilter = "All";
            attemptFilter = "All";
            actorFilter = "All";
            toolFilter = "All";
            outcomeFilter = "All";
            timeFilter = "All";
            searchText = null;
            groupRelated = true;
            expandedGroupIds = [];
        }
        else
        {
            taskFilter = string.IsNullOrWhiteSpace(request.Task)
                ? request.TaskId
                : NormalizeChoice(request.Task, taskOptions, "Task", ctx.TraceId);
            runFilter = NormalizeOptional(request.Run, runOptions, "Run", ctx.TraceId);
            attemptFilter = NormalizeOptional(request.Attempt, attemptOptions, "Attempt", ctx.TraceId);
            actorFilter = NormalizeOptional(request.Actor, actorOptions, "Actor / worker", ctx.TraceId);
            toolFilter = NormalizeOptional(request.Tool, toolOptions, "Tool / app", ctx.TraceId);
            outcomeFilter = NormalizeOptional(request.Outcome, outcomeOptions, "Outcome", ctx.TraceId);
            timeFilter = NormalizeOptional(request.Time, timeOptions, "Time", ctx.TraceId);
            searchText = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();
            groupRelated = request.GroupRelatedEvents;
            expandedGroupIds = request.ExpandedGroupIds ?? [];
        }

        IEnumerable<StoredActionEvent> filtered = events;
        if (searchText is not null)
        {
            filtered = filtered.Where(item => MatchesSearch(item, searchText));
        }

        if (taskFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.TaskId, taskFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (runFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.RunId, runFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (attemptFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.AttemptId, attemptFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (actorFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.Actor, actorFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (toolFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.Tool, toolFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (outcomeFilter != "All")
        {
            filtered = filtered.Where(item =>
                string.Equals(item.Outcome, outcomeFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (timeFilter != "All")
        {
            var now = DateTimeOffset.UtcNow;
            var cutoff = timeFilter switch
            {
                "Today" => new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero),
                "Last 7 days" => now.AddDays(-7),
                "Last 30 days" => now.AddDays(-30),
                _ => now.AddYears(-100)
            };
            filtered = filtered.Where(item => item.At >= cutoff);
        }

        var matched = filtered.ToList();
        string? selectedEventId = null;
        if (matched.Count > 0)
        {
            selectedEventId = request.SelectedEventId is not null &&
                matched.Any(item => string.Equals(item.EventId, request.SelectedEventId, StringComparison.Ordinal))
                    ? request.SelectedEventId
                    : matched[0].EventId;
        }

        var rootItems = new List<ActionLogListEntry>();
        var visitedGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in matched)
        {
            if (groupRelated && item.GroupId is not null)
            {
                if (!visitedGroups.Add(item.GroupId))
                {
                    continue;
                }

                var groupEvents = matched
                    .Where(candidate => string.Equals(candidate.GroupId, item.GroupId, StringComparison.Ordinal))
                    .ToList();
                var groupName = groupEvents
                    .Select(candidate => candidate.GroupName)
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? item.GroupId;
                var expanded = expandedGroupIds.Contains(item.GroupId, StringComparer.Ordinal);
                var children = groupEvents
                    .Select(child => ToRow(child, string.Equals(child.EventId, selectedEventId, StringComparison.Ordinal),
                        indented: expanded, visible: expanded))
                    .ToArray();
                rootItems.Add(new ActionLogListEntry(
                    "group",
                    null,
                    new ActionLogGroupRow(
                        item.GroupId,
                        groupName,
                        groupEvents.Count,
                        expanded ? "chevron-down" : "chevron-right",
                        expanded ? "down" : "right",
                        expanded,
                        children)));
            }
            else
            {
                rootItems.Add(new ActionLogListEntry(
                    "event",
                    ToRow(item, string.Equals(item.EventId, selectedEventId, StringComparison.Ordinal),
                        indented: false, visible: true),
                    null));
            }
        }

        var pageCount = rootItems.Count == 0
            ? 1
            : (rootItems.Count + request.PageSize - 1) / request.PageSize;
        var page = Math.Min(request.Page, pageCount);
        var pageItems = rootItems
            .Skip((page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToArray();
        var pagination = new ActionLogPagination(
            "bottom",
            "previous-pagecount-next",
            page,
            request.PageSize,
            pageCount,
            matched.Count,
            $"Page {page} of {pageCount}",
            new AssumptionActionView("previous", "Previous", "chevron-left", page > 1, true),
            new AssumptionActionView("next", "Next", "chevron-right", page < pageCount, true),
            DateTimeOffset.UtcNow);

        var pending = events
            .Where(item => string.Equals(item.TaskId, request.TaskId, StringComparison.Ordinal))
            .Where(item => item.PendingApproval)
            .Where(item => string.Equals(item.ApprovalState, "pending", StringComparison.Ordinal))
            .OrderBy(item => item.At)
            .ThenBy(item => item.EventId, StringComparer.Ordinal)
            .FirstOrDefault();
        var stripVisible = pending is not null;
        var pendingStrip = new ActionLogPendingApprovalStrip(
            stripVisible,
            "above-event-list",
            "shield-question",
            stripVisible ? "A pending approval needs attention and is not executed by inspecting the log." : string.Empty,
            new AssumptionActionView("open-pending-approval", "Open pending approval", "shield-question",
                stripVisible, false),
            "right",
            pending?.EventId,
            DateTimeOffset.UtcNow);

        var active = searchText is not null ||
            !string.Equals(taskFilter, request.TaskId, StringComparison.Ordinal) ||
            !string.Equals(runFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(attemptFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(actorFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(toolFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(outcomeFilter, "All", StringComparison.Ordinal) ||
            !string.Equals(timeFilter, "All", StringComparison.Ordinal) ||
            !groupRelated;
        var firstRow = new[]
        {
            new ActionLogFilter("search", "Search", "search", "Action, actor, target or receipt",
                [], searchText ?? string.Empty),
            new ActionLogFilter("task", "Task", "select", null, taskOptions, taskFilter),
            new ActionLogFilter("run", "Run", "select", null, runOptions, runFilter),
            new ActionLogFilter("attempt", "Attempt", "select", null, attemptOptions, attemptFilter)
        };
        var groupingFilters = new[]
        {
            new ActionLogFilter("actor-worker", "Actor / worker", "select", null, actorOptions, actorFilter),
            new ActionLogFilter("tool-app", "Tool / app", "select", null, toolOptions, toolFilter),
            new ActionLogFilter("outcome", "Outcome", "select", null, outcomeOptions, outcomeFilter),
            new ActionLogFilter("time", "Time", "select", null, timeOptions, timeFilter)
        };
        var disclosure = new ActionLogEventFiltersDisclosure(
            "event-filters-grouping",
            "Event filters & grouping",
            InitiallyExpanded: true,
            request.EventFiltersExpanded,
            groupingFilters,
            new ActionLogCheckbox("group-related-events", "Group related events", groupRelated),
            new AssumptionActionView("clear-filters", "Clear filters", "x", active, true),
            active);
        var empty = matched.Count == 0;
        var detailPane = new ActionLogDetailPane(
            "right-of-event-list",
            "Event details",
            selectedEventId,
            selectedEventId is null ? "Select an event from the filtered list." : null,
            DateTimeOffset.UtcNow);
        return new ActionLogView(
            "task-record-workspace",
            UsesTaskRecordWorkspace: true,
            ReachableFromConversationActivity: true,
            EntryPoints: ["task-record-workspace", "conversation-activity"],
            Heading: "Action Log",
            TaskScope: request.TaskScope ?? $"task:{request.TaskId}",
            TaskScopePosition: "above-heading",
            FilterRowPosition: "below-heading",
            FirstFilterRow: firstRow,
            EventFiltersGrouping: disclosure,
            PendingApprovalStrip: pendingStrip,
            EventListPosition: "left",
            EventListWidth: "narrower",
            EventList: pageItems,
            DetailPane: detailPane,
            Pagination: pagination,
            Empty: empty,
            EmptyStateTitle: empty ? "No matching events" : null,
            EmptyStateGuidance: empty
                ? "Adjust or clear the filters to inspect matching logged events."
                : null,
            InspectionExecutedOperation: false,
            FilteringExecutedOperation: false,
            DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogPendingApprovalView> OpenPendingApprovalAsync(string taskId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var pending = await _state.ReadAsync(persisted =>
            persisted.Events.Values
                .Where(item => string.Equals(item.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                .Where(item => string.Equals(item.TaskId, taskId, StringComparison.Ordinal))
                .Where(item => item.PendingApproval &&
                    string.Equals(item.ApprovalState, "pending", StringComparison.Ordinal))
                .OrderBy(item => item.At)
                .ThenBy(item => item.EventId, StringComparer.Ordinal)
                .FirstOrDefault(), ct).ConfigureAwait(false);
        if (pending is null)
        {
            throw V10Guard.NotFound("actionlog.no_pending_approval", "F-INFO",
                "No pending approval is recorded for this task.");
        }

        return new ActionLogPendingApprovalView(
            pending.EventId,
            pending.TaskId,
            pending.Action,
            pending.StateBadge,
            pending.ApprovalState,
            "Pending approval",
            "Opening the pending approval exposes the held record for review without executing it or changing its effect.",
            ExecutedOperation: false,
            DateTimeOffset.UtcNow);
    }

    private static ActionLogEventRow ToRow(StoredActionEvent item, bool selected, bool indented, bool visible) =>
        new(
            item.EventId,
            item.Action,
            "bold",
            $"{item.Actor} / {item.At:O} / attempt {item.AttemptId}",
            "smaller",
            item.StateBadge,
            "right",
            selected,
            selected,
            selected ? "tinted" : "default",
            item.DetailText,
            indented,
            visible,
            item.At);

    private static IReadOnlyList<ActionLogFilterOption> BuildOptions(IEnumerable<string> values)
    {
        var options = new List<ActionLogFilterOption> { new("All", "All") };
        var distinct = values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase);
        options.AddRange(distinct.Select(value => new ActionLogFilterOption(value, value)));
        return options;
    }

    private static string NormalizeChoice(string value, IReadOnlyList<ActionLogFilterOption> options,
        string filterName, string? traceId)
    {
        var trimmed = value.Trim();
        var match = options.FirstOrDefault(option =>
            string.Equals(option.Value, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(option.Label, trimmed, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("actionlog.filter_invalid", "F-INFO",
                $"The {filterName} filter value is not one of the offered options.");
        }

        return match.Value;
    }

    private static string NormalizeOptional(string? value, IReadOnlyList<ActionLogFilterOption> options,
        string filterName, string? traceId) =>
        string.IsNullOrWhiteSpace(value)
            ? "All"
            : NormalizeChoice(value, options, filterName, traceId);

    private static bool MatchesSearch(StoredActionEvent item, string search) =>
        item.Action.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.EventId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Actor.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Tool.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Target.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Receipt.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Outcome.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.StateBadge.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.DetailText.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        (item.GroupName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);

    private static string Key(string principalId, string eventId) => principalId + "|" + eventId;

    private sealed class ActionLogStore
    {
        public Dictionary<string, StoredActionEvent> Events { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredActionEvent
    {
        public string EventId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string ConversationId { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string Actor { get; set; } = string.Empty;
        public string Tool { get; set; } = string.Empty;
        public string Outcome { get; set; } = string.Empty;
        public string StateBadge { get; set; } = string.Empty;
        public string RunId { get; set; } = string.Empty;
        public string AttemptId { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Receipt { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
        public string? GroupId { get; set; }
        public string? GroupName { get; set; }
        public bool PendingApproval { get; set; }
        public string ApprovalState { get; set; } = "none";
        public string DetailText { get; set; } = string.Empty;
    }
}
