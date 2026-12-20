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
            ApprovalTargetAudience = string.IsNullOrWhiteSpace(request.ApprovalTargetAudience)
                ? request.Target
                : request.ApprovalTargetAudience.Trim(),
            InputRevision = string.IsNullOrWhiteSpace(request.InputRevision)
                ? (string.IsNullOrWhiteSpace(request.ExpectedRevision) ? string.Empty : request.ExpectedRevision.Trim())
                : request.InputRevision.Trim(),
            ApprovalScope = string.IsNullOrWhiteSpace(request.ApprovalScope)
                ? $"action:{request.Action}"
                : request.ApprovalScope.Trim(),
            DetailText = string.IsNullOrWhiteSpace(request.DetailText) ? request.Action : request.DetailText,
            EventState = NormalizeEventState(request.EventState, request.Outcome, request.PendingApproval),
            Input = request.Input ?? string.Empty,
            Output = request.Output ?? string.Empty,
            ExpectedRevision = request.ExpectedRevision ?? string.Empty,
            ResultingRevision = request.ResultingRevision ?? string.Empty,
            RequestId = string.IsNullOrWhiteSpace(request.RequestId)
                ? $"request-{request.EventId}"
                : request.RequestId.Trim(),
            PlanStep = string.IsNullOrWhiteSpace(request.PlanStep) ? "not-planned" : request.PlanStep.Trim(),
            PublicEvidenceExplanation = request.PublicEvidenceExplanation ??
                "Public execution evidence recorded for this action; private model reasoning is not included.",
            ReconciliationRequired = request.ReconciliationRequired,
            ApprovalOrReconciliationCallout = request.ApprovalOrReconciliationCallout,
            CalloutActionLabel = request.CalloutActionLabel,
            CalloutActionIcon = request.CalloutActionIcon,
            SavedArtifactRevision = string.IsNullOrWhiteSpace(request.SavedArtifactRevision)
                ? null
                : request.SavedArtifactRevision.Trim(),
            SavedArtifactConfirmed = request.SavedArtifactConfirmed,
            ExpectedSourceRevision = string.IsNullOrWhiteSpace(request.ExpectedSourceRevision)
                ? null
                : request.ExpectedSourceRevision.Trim(),
            ResultingSavedRevision = string.IsNullOrWhiteSpace(request.ResultingSavedRevision)
                ? null
                : request.ResultingSavedRevision.Trim(),
            InputReference = string.IsNullOrWhiteSpace(request.InputReference)
                ? string.Empty
                : request.InputReference.Trim(),
            VerificationSummary = string.IsNullOrWhiteSpace(request.VerificationSummary)
                ? "No verification recorded."
                : request.VerificationSummary.Trim(),
            OperationRecord = string.IsNullOrWhiteSpace(request.OperationRecord)
                ? BuildDefaultOperationRecord(request)
                : request.OperationRecord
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
            DateTimeOffset.UtcNow,
            RouteKind: stripVisible ? "second-route-to-same-record" : null,
            SecondRouteToSameRecord: stripVisible);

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
        var selectedEvent = selectedEventId is null
            ? null
            : matched.First(item => string.Equals(item.EventId, selectedEventId, StringComparison.Ordinal));
        var detailPane = BuildDetailPane(selectedEvent, DateTimeOffset.UtcNow);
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

    public async Task<ActionLogDetailPane> OpenEventDetailsAsync(string eventId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        var key = Key(ctx.Principal.PrincipalId, eventId);
        var item = await _state.ReadAsync(persisted =>
            persisted.Events.TryGetValue(key, out var found) ? found : null, ct).ConfigureAwait(false);
        if (item is null)
        {
            throw V10Guard.NotFound("actionlog.event_not_found", "F-INFO",
                "The action-log event does not exist for this principal.");
        }

        return BuildDetailPane(item, DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogReceiptDrawer> OpenReceiptDrawerAsync(string eventId, RequestContext ctx,
        CancellationToken ct = default)
    {
        var item = await ReadOwnedEventAsync(eventId, ctx, ct).ConfigureAwait(false);
        return new ActionLogReceiptDrawer(
            item.EventId,
            DrawerOpen: true,
            Title: "Operation receipt",
            TitleBar: "shared",
            CloseIcon: "x",
            ClosePosition: "upper-right",
            CloseAction: CloseDrawerAction(),
            OperationRecord: new ActionLogMonospaceBlock(
                string.IsNullOrWhiteSpace(item.OperationRecord)
                    ? $"operation_id: {item.EventId}\naction: {item.Action}\nactor: {item.Actor}\nreceipt: {item.Receipt}"
                    : item.OperationRecord,
                Font: "monospace",
                Scrollable: true,
                Attributable: true),
            HistoricalEffectState: item.EventState,
            EffectSucceeded: EffectSucceeded(item),
            ReExecutedOperation: false,
            CurrentPlanDescriptionAloneConfirmsEffect: false,
            Message: DrawerMessage(item),
            DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogRevisionDiffDrawer> OpenRevisionDiffAsync(string eventId, RequestContext ctx,
        CancellationToken ct = default)
    {
        var item = await ReadOwnedEventAsync(eventId, ctx, ct).ConfigureAwait(false);
        var confirmed = HasConfirmedArtifact(item);
        var expected = string.IsNullOrWhiteSpace(item.ExpectedRevision)
            ? "Not recorded"
            : item.ExpectedRevision;
        var resulting = string.IsNullOrWhiteSpace(item.ResultingRevision)
            ? "Not recorded"
            : item.ResultingRevision;
        var expectedSourceRevision = item.ExpectedSourceRevision ?? expected;
        var resultingSavedRevision = item.ResultingSavedRevision ?? item.SavedArtifactRevision ?? resulting;
        return new ActionLogRevisionDiffDrawer(
            item.EventId,
            DrawerOpen: true,
            Title: "Revision comparison",
            TitleBar: "shared",
            CloseIcon: "x",
            ClosePosition: "upper-right",
            CloseAction: CloseDrawerAction(),
            ExpectedRevisionIdentifier: expected,
            ResultingRevisionIdentifier: resulting,
            ExpectedRevisionPosition: "first",
            ResultingRevisionPosition: "second",
            PanelPairing: confirmed ? "paired-expected-resulting" : "none",
            ExpectedSourcePanel: confirmed
                ? new ActionLogRevisionDiffPanel("Expected source revision", expectedSourceRevision, true, null)
                : null,
            ResultingSavedPanel: confirmed
                ? new ActionLogRevisionDiffPanel("Resulting saved revision", resultingSavedRevision, true, null)
                : null,
            ConfirmedArtifactExists: confirmed,
            NoConfirmedArtifactCallout: confirmed
                ? null
                : "No confirmed artifact diff — no saved comparison is available for this event.",
            HistoricalEffectState: item.EventState,
            EffectSucceeded: EffectSucceeded(item),
            ReExecutedOperation: false,
            CurrentPlanDescriptionAloneConfirmsEffect: false,
            Message: DrawerMessage(item),
            DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogSourceVerificationDrawer> OpenSourceVerificationAsync(string eventId,
        RequestContext ctx, CancellationToken ct = default)
    {
        var item = await ReadOwnedEventAsync(eventId, ctx, ct).ConfigureAwait(false);
        var rows = new[]
        {
            new ActionLogPropertyRow("Request", item.RequestId),
            new ActionLogPropertyRow("Plan step", item.PlanStep),
            new ActionLogPropertyRow("Input reference", RecordedValue(item.InputReference)),
            new ActionLogPropertyRow("Target / range", item.Target),
            new ActionLogPropertyRow("Verification", RecordedValue(item.VerificationSummary))
        };
        var hasArtifact = HasSavedArtifact(item);
        var navigation = new[]
        {
            new AssumptionActionView("open-plan", "Open plan", "list-checks", true, false),
            new AssumptionActionView("open-saved-output", "Open saved output", "file", hasArtifact, true)
        };
        return new ActionLogSourceVerificationDrawer(
            item.EventId,
            DrawerOpen: true,
            Title: "Source & verification",
            TitleBar: "shared",
            CloseIcon: "x",
            ClosePosition: "upper-right",
            CloseAction: CloseDrawerAction(),
            Rows: rows,
            NavigationActions: navigation,
            NavigationPlacement: "below-rows",
            NavigationStyle: "canonical-plan-output",
            HistoricalEffectState: item.EventState,
            EffectSucceeded: EffectSucceeded(item),
            ReExecutedOperation: false,
            CurrentPlanDescriptionAloneConfirmsEffect: false,
            Message: DrawerMessage(item),
            DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogDrawerClosedView> CloseEvidenceDrawerAsync(string eventId,
        RequestContext ctx, CancellationToken ct = default)
    {
        var item = await ReadOwnedEventAsync(eventId, ctx, ct).ConfigureAwait(false);
        var at = DateTimeOffset.UtcNow;
        return new ActionLogDrawerClosedView(
            item.EventId,
            item.TaskId,
            DrawerOpen: false,
            TitleBar: "shared",
            CloseIcon: "x",
            ClosePosition: "upper-right",
            CloseAction: CloseDrawerAction(),
            SelectedEventDetails: BuildDetailPane(item, at),
            ReExecutedOperation: false,
            Message: "The evidence drawer was closed; the selected event and its recorded state remain intact.",
            at);
    }

    private async Task<StoredActionEvent> ReadOwnedEventAsync(string eventId, RequestContext ctx,
        CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        var key = Key(ctx.Principal.PrincipalId, eventId);
        var item = await _state.ReadAsync(persisted =>
            persisted.Events.TryGetValue(key, out var found) ? found : null, ct).ConfigureAwait(false);
        if (item is null)
        {
            throw V10Guard.NotFound("actionlog.event_not_found", "F-INFO",
                "The action-log event does not exist for this principal.");
        }

        return item;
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

    public async Task<ActionLogPendingApprovalDrawer> OpenPendingApprovalDrawerAsync(string eventId,
        RequestContext ctx, CancellationToken ct = default)
    {
        var item = await ReadOwnedEventAsync(eventId, ctx, ct).ConfigureAwait(false);
        if (!item.PendingApproval)
        {
            throw V10Guard.Conflict("actionlog.no_pending_approval", "F-INFO",
                "This event has no pending-approval record to review.", ctx.TraceId);
        }

        return BuildPendingApprovalDrawer(item, DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogPendingApprovalDrawer> ApproveOperationAsync(string eventId,
        ActionLogApprovalDecisionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        V10Guard.NotNull(request, nameof(request));
        ValidateApprovalRequest(request);
        var updated = await MutateOwnedEventAsync(eventId, ctx, current =>
        {
            EnsureHeldForDecision(current, request, ctx);
            var now = DateTimeOffset.UtcNow;
            current.ApprovalState = "approved";
            current.AdmissionRecorded = true;
            current.ApprovalOutcomeMessage =
                "Admission recorded for the exact held operation; the effect remains held and is not marked Completed.";
            current.ApprovalHistory.Add(new StoredApprovalDecision
            {
                DecisionId = $"approval-{current.EventId}-{current.ApprovalHistory.Count + 1}",
                Decision = "approved",
                Actor = ctx.Principal.PrincipalId,
                TargetAudience = current.ApprovalTargetAudience,
                InputRevision = current.InputRevision,
                Scope = current.ApprovalScope,
                AdmissionRecorded = true,
                CancelledBeforeExecution = false,
                EffectCompleted = false,
                HistoricalEvidence = true,
                ReusableForAnotherTargetOrRevision = false,
                At = now
            });
            return current;
        }, ct).ConfigureAwait(false);
        return BuildPendingApprovalDrawer(updated, DateTimeOffset.UtcNow);
    }

    public async Task<ActionLogPendingApprovalDrawer> DeclineOperationAsync(string eventId,
        ActionLogApprovalDecisionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(eventId, nameof(eventId));
        V10Guard.NotNull(request, nameof(request));
        ValidateApprovalRequest(request);
        var updated = await MutateOwnedEventAsync(eventId, ctx, current =>
        {
            EnsureHeldForDecision(current, request, ctx);
            var now = DateTimeOffset.UtcNow;
            current.ApprovalState = "declined";
            current.AdmissionRecorded = false;
            current.EventState = "cancelled";
            current.StateBadge = "Cancelled";
            current.ApprovalOutcomeMessage =
                "Declined; the operation is cancelled before execution and its historical record remains inspectable.";
            current.ApprovalHistory.Add(new StoredApprovalDecision
            {
                DecisionId = $"approval-{current.EventId}-{current.ApprovalHistory.Count + 1}",
                Decision = "declined",
                Actor = ctx.Principal.PrincipalId,
                TargetAudience = current.ApprovalTargetAudience,
                InputRevision = current.InputRevision,
                Scope = current.ApprovalScope,
                AdmissionRecorded = false,
                CancelledBeforeExecution = true,
                EffectCompleted = false,
                HistoricalEvidence = true,
                ReusableForAnotherTargetOrRevision = false,
                At = now
            });
            return current;
        }, ct).ConfigureAwait(false);
        return BuildPendingApprovalDrawer(updated, DateTimeOffset.UtcNow);
    }

    private static void ValidateApprovalRequest(ActionLogApprovalDecisionRequest request)
    {
        V10Guard.Required(request.ExpectedTargetAudience, nameof(request.ExpectedTargetAudience));
        V10Guard.Required(request.ExpectedInputRevision, nameof(request.ExpectedInputRevision));
        V10Guard.Required(request.ExpectedScope, nameof(request.ExpectedScope));
    }

    private static void EnsureHeldForDecision(StoredActionEvent current, ActionLogApprovalDecisionRequest request,
        RequestContext ctx)
    {
        if (!current.PendingApproval || !string.Equals(current.ApprovalState, "pending", StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("actionlog.operation_not_held", "F-TRUST",
                "Only a held operation can be approved or declined; historical approvals remain inspectable evidence and cannot be reused.", ctx.TraceId);
        }

        if (!string.Equals(current.ApprovalTargetAudience, request.ExpectedTargetAudience.Trim(), StringComparison.Ordinal) ||
            !string.Equals(current.InputRevision, request.ExpectedInputRevision.Trim(), StringComparison.Ordinal) ||
            !string.Equals(current.ApprovalScope, request.ExpectedScope.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Conflict("actionlog.exact_approval_changed", "F-TRUST",
                "The exact target, input revision or scope changed; a new review is required before this operation can be approved or declined.", ctx.TraceId);
        }
    }

    private static string ApprovalStateLabel(string approvalState) => approvalState switch
    {
        "pending" => "Pending approval",
        "approved" => "Approval recorded (admission; effect not completed)",
        "declined" => "Declined (cancelled before execution)",
        _ => approvalState
    };

    private static string PendingApprovalCurrentState(StoredActionEvent item) => item.ApprovalState switch
    {
        "approved" => "Held — admission recorded; effect not marked Completed",
        "declined" => "Cancelled before execution",
        _ => "Held"
    };

    private static ActionLogPendingApprovalDrawer BuildPendingApprovalDrawer(StoredActionEvent item,
        DateTimeOffset at)
    {
        var held = item.PendingApproval && string.Equals(item.ApprovalState, "pending", StringComparison.Ordinal);
        var currentState = PendingApprovalCurrentState(item);
        var rows = new[]
        {
            new ActionLogPropertyRow("Exact event", item.EventId),
            new ActionLogPropertyRow("Action", item.Action),
            new ActionLogPropertyRow("Target / audience", RecordedValue(item.ApprovalTargetAudience)),
            new ActionLogPropertyRow("Input revision", RecordedValue(item.InputRevision)),
            new ActionLogPropertyRow("Scope", RecordedValue(item.ApprovalScope)),
            new ActionLogPropertyRow("Current state", currentState)
        };
        var actions = new[]
        {
            new AssumptionActionView("approve-operation", "Approve this operation", "check", held, false),
            new AssumptionActionView("decline-operation", "Decline", "x", held, true)
        };
        var history = item.ApprovalHistory
            .Select(decision => new ActionLogApprovalDecisionView(
                decision.DecisionId,
                decision.Decision,
                decision.Actor,
                decision.TargetAudience,
                decision.InputRevision,
                decision.Scope,
                decision.AdmissionRecorded,
                decision.CancelledBeforeExecution,
                decision.EffectCompleted,
                decision.HistoricalEvidence,
                decision.ReusableForAnotherTargetOrRevision,
                decision.At))
            .ToArray();
        return new ActionLogPendingApprovalDrawer(
            item.EventId,
            item.TaskId,
            DrawerOpen: true,
            Title: "Review pending operation",
            PanelLocation: "right",
            CloseIcon: "x",
            ClosePosition: "header",
            CloseAction: new AssumptionActionView("close-pending-approval-drawer", "Close", "x", true, true),
            PropertyRows: rows,
            Explanation: "A changed target or revision needs a new review before this operation can proceed.",
            Actions: actions,
            Held: held,
            ActionsAvailable: held,
            ApprovalState: item.ApprovalState,
            CurrentState: currentState,
            AdmissionRecorded: item.ApprovalState == "approved",
            EffectCompleted: false,
            CancelledBeforeExecution: item.ApprovalState == "declined",
            HistoricalApprovalsInspectable: item.ApprovalHistory.Count > 0,
            HistoricalApprovalReusableForAnotherTargetOrRevision: false,
            ApprovalHistory: history,
            Message: item.ApprovalOutcomeMessage ??
                "Review this exact held operation; approving records admission without marking the effect Completed, and declining cancels it before execution.",
            at);
    }

    private async Task<StoredActionEvent> MutateOwnedEventAsync(string eventId, RequestContext ctx,
        Func<StoredActionEvent, StoredActionEvent> update, CancellationToken ct)
    {
        V10Guard.EnsureContext(ctx, ct);
        var key = Key(ctx.Principal.PrincipalId, eventId);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Events.TryGetValue(key, out var current))
                {
                    throw V10Guard.NotFound("actionlog.event_not_found", "F-INFO",
                        "The action-log event does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Events[key] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ActionLogDetailPane BuildDetailPane(StoredActionEvent? item, DateTimeOffset at)
    {
        if (item is null)
        {
            return new ActionLogDetailPane(
                "right-of-event-list",
                "Event details",
                null,
                "Select an event from the filtered list.",
                at,
                CardLayout: "wider-rounded-card",
                ExposesPublicExecutionEvidence: true,
                IncludesPrivateModelReasoning: false);
        }

        return new ActionLogDetailPane(
            "right-of-event-list",
            "Event details",
            item.EventId,
            null,
            at,
            CardLayout: "wider-rounded-card",
            ActionHeading: item.Action,
            ActionHeadingStyle: "heading",
            PublicEvidenceExplanation: item.PublicEvidenceExplanation,
            StateBadge: item.StateBadge,
            Timestamp: item.At,
            EventIdentity: item.EventId,
            StateBadgePosition: "alongside-timestamp-and-event-identity",
            DetailText: item.DetailText,
            EvidenceMarkers: BuildEvidenceMarkers(item),
            PropertyRowsLayout: "aligned-label-value",
            PropertyRows: BuildPropertyRows(item),
            EvidenceInspectionActions: BuildEvidenceInspectionActions(item),
            Callout: BuildCallout(item),
            EventState: item.EventState,
            EventStateLabel: EventStateLabel(item.EventState),
            ExposesPublicExecutionEvidence: true,
            IncludesPrivateModelReasoning: false,
            ApprovalState: item.PendingApproval ? item.ApprovalState : null,
            ApprovalStateLabel: item.PendingApproval ? ApprovalStateLabel(item.ApprovalState) : null);
    }

    private static IReadOnlyList<ActionLogEvidenceMarker> BuildEvidenceMarkers(StoredActionEvent item)
    {
        var state = item.EventState;
        var intentRecorded = state != "planned";
        var admissionRecorded = state is "admitted" or "running" or "held" or "completed" or "failed" or "uncertain";
        var effectLabel = state switch
        {
            "completed" or "failed" => "Effect confirmed",
            "uncertain" => "Effect unknown",
            _ => "No confirmed effect"
        };
        var effectRecorded = state is "completed" or "failed";
        return
        [
            new ActionLogEvidenceMarker("submitted-intent", "Submitted intent", intentRecorded,
                intentRecorded ? "check" : "circle-outline",
                intentRecorded ? "accent" : "muted"),
            new ActionLogEvidenceMarker("admission",
                admissionRecorded ? "Admission recorded" : "Not admitted",
                admissionRecorded,
                admissionRecorded ? "check" : "circle-outline",
                admissionRecorded ? "accent" : "muted"),
            new ActionLogEvidenceMarker("effect", effectLabel, effectRecorded,
                effectRecorded ? "check" : "circle-outline",
                effectRecorded ? "accent" : "muted")
        ];
    }

    private static IReadOnlyList<ActionLogPropertyRow> BuildPropertyRows(StoredActionEvent item) =>
    [
        new ActionLogPropertyRow("Task / run", $"{item.TaskId} / {item.RunId}"),
        new ActionLogPropertyRow("Actor / tool", $"{item.Actor} / {item.Tool}"),
        new ActionLogPropertyRow("Target / range", item.Target),
        new ActionLogPropertyRow("Input", RecordedValue(item.Input)),
        new ActionLogPropertyRow("Output", RecordedValue(item.Output)),
        new ActionLogPropertyRow("Expected revision", RecordedValue(item.ExpectedRevision)),
        new ActionLogPropertyRow("Resulting revision", RecordedValue(item.ResultingRevision)),
        new ActionLogPropertyRow("Request / plan step", $"{item.RequestId} / {item.PlanStep}"),
        new ActionLogPropertyRow("Receipt", item.Receipt)
    ];

    private static string RecordedValue(string value) =>
        string.IsNullOrWhiteSpace(value) ? "Not recorded" : value;

    private static IReadOnlyList<AssumptionActionView> BuildEvidenceInspectionActions(StoredActionEvent item)
    {
        var actions = new List<AssumptionActionView>
        {
            new("inspect-receipt", "Inspect receipt", "file", true, false),
            new("inspect-revision-diff", "Inspect revision diff", "comparison-arrows", true, false),
            new("source-verification", "Source & verification", "open-book", true, false)
        };
        if (HasSavedArtifact(item))
        {
            actions.Add(new AssumptionActionView("open-saved-output", "Open saved output", "file", true, true));
        }

        actions.Add(new AssumptionActionView("open-plan", "Open plan", "list-checks", true, true));
        return actions;
    }

    private static bool HasSavedArtifact(StoredActionEvent item) =>
        !string.IsNullOrWhiteSpace(item.SavedArtifactRevision);

    private static bool HasConfirmedArtifact(StoredActionEvent item) =>
        item.SavedArtifactConfirmed && HasSavedArtifact(item);

    private static bool EffectSucceeded(StoredActionEvent item) =>
        string.Equals(item.EventState, "completed", StringComparison.Ordinal);

    private static string BuildDefaultOperationRecord(ActionLogEventRequest request) =>
        string.Join('\n',
            $"operation_id: {request.EventId}",
            $"action: {request.Action}",
            $"actor: {request.Actor}",
            $"tool: {request.Tool}",
            $"task: {request.TaskId}",
            $"run: {request.RunId}",
            $"attempt: {request.AttemptId}",
            $"target: {request.Target}",
            $"receipt: {request.Receipt}",
            $"expected_revision: {(string.IsNullOrWhiteSpace(request.ExpectedRevision) ? "Not recorded" : request.ExpectedRevision)}",
            $"resulting_revision: {(string.IsNullOrWhiteSpace(request.ResultingRevision) ? "Not recorded" : request.ResultingRevision)}");

    private static AssumptionActionView CloseDrawerAction() =>
        new("close-evidence-drawer", "Close", "x", true, true);

    private static string DrawerMessage(StoredActionEvent item) =>
        "Evidence is inspected as recorded; opening or closing it does not re-execute the action, and historical evidence cannot become a successful effect merely because the current plan describes one.";

    private static ActionLogCalloutView? BuildCallout(StoredActionEvent item)
    {
        if (item.PendingApproval && string.Equals(item.ApprovalState, "pending", StringComparison.Ordinal))
        {
            return new ActionLogCalloutView(
                "approval-callout",
                "approval",
                "beneath-evidence-actions",
                item.ApprovalOrReconciliationCallout ??
                    "This operation is held for exact approval; inspecting the log does not execute it.",
                item.CalloutActionLabel ?? "Review this exact operation",
                item.CalloutActionIcon ?? "shield-check",
                ExecutesOperation: false,
                Title: "Review this exact operation",
                ButtonLabel: "Review pending approval",
                ButtonFilled: true,
                ButtonSecondary: false);
        }

        if (item.ReconciliationRequired)
        {
            return new ActionLogCalloutView(
                "reconciliation-callout",
                "reconciliation",
                "beneath-evidence-actions",
                item.ApprovalOrReconciliationCallout ??
                    "The effect is uncertain; reconcile the recorded outcome before any retry.",
                item.CalloutActionLabel ?? "Reconcile before retry",
                item.CalloutActionIcon ?? "refresh",
                ExecutesOperation: false);
        }

        return null;
    }

    private static string NormalizeEventState(string? requested, string outcome, bool pendingApproval)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var normalized = requested.Trim().ToLowerInvariant();
            if (normalized is "planned" or "admitted" or "running" or "held" or "completed" or "failed" or "cancelled" or "uncertain")
            {
                return normalized;
            }

            throw V10Guard.Validation("actionlog.event_state_invalid", "F-INFO",
                "Event state must be planned, admitted, running, held, completed, failed, cancelled or uncertain.");
        }

        if (pendingApproval)
        {
            return "held";
        }

        return outcome.Trim().ToLowerInvariant() switch
        {
            "succeeded" or "completed" or "success" => "completed",
            "failed" or "failure" or "error" => "failed",
            "pending" or "held" or "waiting" => "held",
            "cancelled" or "canceled" => "cancelled",
            "uncertain" or "unknown" => "uncertain",
            "running" or "started" => "running",
            "admitted" or "approved" => "admitted",
            _ => "planned"
        };
    }

    private static string EventStateLabel(string state) => state switch
    {
        "planned" => "Planned",
        "admitted" => "Admitted",
        "running" => "Running",
        "held" => "Held",
        "completed" => "Completed",
        "failed" => "Failed",
        "cancelled" => "Cancelled",
        "uncertain" => "Uncertain",
        _ => state
    };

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
        public string ApprovalTargetAudience { get; set; } = string.Empty;
        public string InputRevision { get; set; } = string.Empty;
        public string ApprovalScope { get; set; } = string.Empty;
        public bool AdmissionRecorded { get; set; }
        public string? ApprovalOutcomeMessage { get; set; }
        public List<StoredApprovalDecision> ApprovalHistory { get; set; } = [];
        public string DetailText { get; set; } = string.Empty;
        public string EventState { get; set; } = "planned";
        public string Input { get; set; } = string.Empty;
        public string Output { get; set; } = string.Empty;
        public string ExpectedRevision { get; set; } = string.Empty;
        public string ResultingRevision { get; set; } = string.Empty;
        public string RequestId { get; set; } = string.Empty;
        public string PlanStep { get; set; } = string.Empty;
        public string PublicEvidenceExplanation { get; set; } = string.Empty;
        public bool ReconciliationRequired { get; set; }
        public string? ApprovalOrReconciliationCallout { get; set; }
        public string? CalloutActionLabel { get; set; }
        public string? CalloutActionIcon { get; set; }
        public string? SavedArtifactRevision { get; set; }
        public bool SavedArtifactConfirmed { get; set; }
        public string? ExpectedSourceRevision { get; set; }
        public string? ResultingSavedRevision { get; set; }
        public string InputReference { get; set; } = string.Empty;
        public string VerificationSummary { get; set; } = string.Empty;
        public string OperationRecord { get; set; } = string.Empty;
    }

    private sealed class StoredApprovalDecision
    {
        public string DecisionId { get; set; } = string.Empty;
        public string Decision { get; set; } = string.Empty;
        public string Actor { get; set; } = string.Empty;
        public string TargetAudience { get; set; } = string.Empty;
        public string InputRevision { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public bool AdmissionRecorded { get; set; }
        public bool CancelledBeforeExecution { get; set; }
        public bool EffectCompleted { get; set; }
        public bool HistoricalEvidence { get; set; }
        public bool ReusableForAnotherTargetOrRevision { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
