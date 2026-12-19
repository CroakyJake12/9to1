using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>
/// Shared conventional/AI search task and evidence service. Retrieval and answers recheck
/// source permissions and revisions, never leak denied titles or snippets, keep search
/// read-only, and expose follow-up actions as separate labels that are not executed here.
/// </summary>
public sealed class GroundedSearchService : IGroundedSearchService
{
    private static readonly string[] FollowUps =
    [
        "Add to document",
        "Create summary",
        "Link results",
        "Open as agent task"
    ];

    private readonly JsonState<GroundedSearchState> _state;
    private readonly ISearchService _search;
    private readonly IResourceRegistry _resources;
    private readonly IPermissionAuthority _permissions;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public GroundedSearchService(
        string rootDirectory,
        ISearchService search,
        IResourceRegistry resources,
        IPermissionAuthority permissions,
        IAuditService audit)
    {
        _state = new JsonState<GroundedSearchState>(rootDirectory, "info.grounded-search");
        _search = search;
        _resources = resources;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task<GroundedSearchTask> SearchAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        Validate(request, ctx, "search");
        var now = DateTimeOffset.UtcNow;
        var sources = await RetrieveAsync(request, ctx, ct).ConfigureAwait(false);
        var task = new GroundedSearchTask(
            $"search-{Guid.NewGuid():N}",
            request.Query.Trim(),
            "search",
            "Completed",
            true,
            request.ModelRouteId,
            request.ScopeKeys.Distinct(StringComparer.Ordinal).ToArray(),
            sources,
            null,
            [],
            now,
            now);
        await SaveNewTaskAsync(task, ctx, "search.task_completed", ct).ConfigureAwait(false);
        return task;
    }

    public async Task<GroundedSearchTask> BeginAskAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        Validate(request, ctx, "ask");
        var now = DateTimeOffset.UtcNow;
        var sources = await RetrieveAsync(request, ctx, ct).ConfigureAwait(false);
        var task = new GroundedSearchTask(
            $"search-{Guid.NewGuid():N}",
            request.Query.Trim(),
            "ask",
            "Running",
            true,
            request.ModelRouteId,
            request.ScopeKeys.Distinct(StringComparer.Ordinal).ToArray(),
            sources,
            null,
            [],
            now,
            null,
            sources.Count == 0 ? "No authorised indexed source matched; answer generation will report no source found." : "Authorised sources retrieved; answer generation is running.");
        await SaveNewTaskAsync(task, ctx, "search.ask_started", ct).ConfigureAwait(false);
        return task;
    }

    public async Task<GroundedSearchTask> CompleteAskAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var stored = await ReadTaskAsync(taskId, ctx, ct).ConfigureAwait(false);
        if (stored.State == "Cancelled")
        {
            return ToContract(stored);
        }

        if (stored.State != "Running" || stored.Mode != "ask")
        {
            throw V10Guard.Conflict("search.ask_not_running", "F-INFO", "Only a running Ask task can complete its answer.", ctx.TraceId);
        }

        var current = new List<GroundedSearchSource>();
        foreach (var source in stored.Sources)
        {
            current.Add(await RefreshSourceAsync(source, ctx, ct).ConfigureAwait(false));
        }

        var answer = ComposeAnswer(stored.Query, current);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var completed = await _state.MutateAsync(state =>
            {
                if (!state.Tasks.TryGetValue(taskId, out var task) || task.StartedByPrincipalId != ctx.Principal.PrincipalId)
                {
                    throw V10Guard.NotFound("search.task_not_found", "F-INFO", "The requested search task is not available.");
                }

                if (task.State == "Cancelled")
                {
                    return ToContract(task);
                }

                if (task.State != "Running" || task.Mode != "ask")
                {
                    throw V10Guard.Conflict("search.ask_not_running", "F-INFO", "Only a running Ask task can complete its answer.", ctx.TraceId);
                }

                task.Sources = current;
                task.Answer = answer;
                task.State = "Completed";
                task.CompletedAt = DateTimeOffset.UtcNow;
                task.FollowUpActions = FollowUps.ToList();
                task.Message = answer.NoSourceFound ? "No authorised source found; no answer was fabricated." : "Answered from authorised source evidence.";
                return ToContract(task);
            }, ct).ConfigureAwait(false);
            await AuditAsync("search.ask_completed", ctx, taskId, answer.NoSourceFound ? "no-source" : "source-backed", ct).ConfigureAwait(false);
            return completed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GroundedSearchTask> AskAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        var started = await BeginAskAsync(request, ctx, ct).ConfigureAwait(false);
        return await CompleteAskAsync(started.TaskId, ctx, ct).ConfigureAwait(false);
    }

    public async Task<GroundedSearchTask> GetAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        var task = await ReadTaskAsync(taskId, ctx, ct).ConfigureAwait(false);
        return ToContract(task);
    }

    public async Task<GroundedSearchTask> CancelAsync(string taskId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cancelled = await _state.MutateAsync(state =>
            {
                if (!state.Tasks.TryGetValue(taskId, out var task) || task.StartedByPrincipalId != ctx.Principal.PrincipalId)
                {
                    throw V10Guard.NotFound("search.task_not_found", "F-INFO", "The requested search task is not available.");
                }

                if (task.State is "Completed" or "Cancelled" or "Failed")
                {
                    return ToContract(task);
                }

                task.State = "Cancelled";
                task.CompletedAt = DateTimeOffset.UtcNow;
                task.Message = "Search stopped; completed retrieval results and query are preserved.";
                return ToContract(task);
            }, ct).ConfigureAwait(false);
            await AuditAsync("search.ask_cancelled", ctx, taskId, "cancelled", ct).ConfigureAwait(false);
            return cancelled;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GroundedSearchSource> OpenSourceAsync(string taskId, string resultId, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(resultId, nameof(resultId));
        var task = await ReadTaskAsync(taskId, ctx, ct).ConfigureAwait(false);
        var source = task.Sources.FirstOrDefault(item => string.Equals(item.ResultId, resultId, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("search.source_not_found", "F-INFO", "The requested search source is not present in this task.");
        var refreshed = await RefreshSourceAsync(source, ctx, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                if (state.Tasks.TryGetValue(taskId, out var stored))
                {
                    var index = stored.Sources.FindIndex(item => item.ResultId == resultId);
                    if (index >= 0) stored.Sources[index] = refreshed;
                }

                return true;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return refreshed;
    }

    public async Task<SearchModeDraft> SwitchModeAsync(string taskId, string mode, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(taskId, nameof(taskId));
        V10Guard.Required(mode, nameof(mode));
        var normalized = NormalizeMode(mode);
        var task = await ReadTaskAsync(taskId, ctx, ct).ConfigureAwait(false);
        return new SearchModeDraft(task.Query, normalized, false, DateTimeOffset.UtcNow);
    }

    private async Task<IReadOnlyList<GroundedSearchSource>> RetrieveAsync(SearchSessionRequest request, RequestContext ctx, CancellationToken ct)
    {
        var page = await _search.QueryAsync(
            new SearchQuery(request.Query.Trim(), new SearchFilter(), ctx.Scope, Math.Clamp(request.Limit, 1, 100)),
            ctx,
            ct).ConfigureAwait(false);
        var terms = QueryTerms(request.Query);
        var result = new List<GroundedSearchSource>();
        foreach (var row in page.Results)
        {
            if (!InScope(row.Resource, request.ScopeKeys))
            {
                continue;
            }

            var resolved = await _resources.ResolveAsync(row.Resource.WithoutRevision(), ctx, ct).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
            {
                continue;
            }

            var currentRevision = resolved.Resource.Ref.Revision ?? row.Revision;
            var status = string.Equals(currentRevision, row.Revision, StringComparison.Ordinal) ? "current" : "updated";
            var matchKind = terms.Count > 0 && (string.IsNullOrWhiteSpace(row.Snippet) || !terms.Any(term => row.Snippet.Contains(term, StringComparison.OrdinalIgnoreCase)))
                ? "related"
                : "direct";
            var snippet = resolved.Resource.Content is { } content && content.Length > 0
                ? Snippet(content, terms)
                : row.Snippet ?? resolved.Resource.Title;
            result.Add(new GroundedSearchSource(
                row.ResultId,
                resolved.Resource.Ref,
                row.Revision,
                resolved.Resource.Title,
                snippet,
                row.MatchedAnchor,
                row.Score,
                matchKind,
                status,
                OwnerApp(row.Resource.Type)));
        }

        return result.OrderByDescending(item => item.Score).ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<GroundedSearchSource> RefreshSourceAsync(GroundedSearchSource source, RequestContext ctx, CancellationToken ct)
    {
        var resolved = await _resources.ResolveAsync(source.Resource, ctx, ct).ConfigureAwait(false);
        if (resolved.Availability == ResourceAvailability.Denied)
        {
            return source with
            {
                Title = "",
                Snippet = "",
                MatchedAnchor = null,
                SourceRevisionStatus = "denied"
            };
        }

        if (resolved.Availability != ResourceAvailability.Available || resolved.Resource is null)
        {
            return source with
            {
                Title = "",
                Snippet = "",
                MatchedAnchor = null,
                SourceRevisionStatus = "missing"
            };
        }

        var currentRevision = resolved.Resource.Ref.Revision ?? source.IndexRevision;
        if (string.Equals(currentRevision, source.IndexRevision, StringComparison.Ordinal))
        {
            return source with { SourceRevisionStatus = "current" };
        }

        var content = resolved.Resource.Content ?? resolved.Resource.Title;
        return source with
        {
            ResultId = $"{source.Resource.IdentityKey}@{currentRevision}",
            Resource = resolved.Resource.Ref,
            Title = resolved.Resource.Title,
            Snippet = Snippet(content, QueryTerms("")),
            MatchedAnchor = null,
            MatchKind = "related",
            SourceRevisionStatus = "updated",
            OwnerApp = OwnerApp(source.Resource.Type)
        };
    }

    private static GroundedSearchAnswer ComposeAnswer(string query, IReadOnlyList<GroundedSearchSource> sources)
    {
        var current = sources.Where(item => item.SourceRevisionStatus == "current").Take(4).ToArray();
        var limitations = new List<string>();
        if (sources.Any(item => item.SourceRevisionStatus == "updated"))
        {
            limitations.Add("Updated since search; refresh the answer to use the newer source revision.");
        }

        if (sources.Any(item => item.SourceRevisionStatus is "denied" or "missing"))
        {
            limitations.Add("Some indexed sources are no longer available to this principal and were excluded.");
        }

        if (current.Length == 0)
        {
            limitations.Add("No authorised source matched the query.");
            return new GroundedSearchAnswer(
                "No authorised source was found for this query.",
                [],
                ["No direct evidence was available in the authorised scope."],
                limitations,
                true);
        }

        var terms = QueryTerms(query);
        var direct = current.Count(item => item.MatchKind == "direct");
        var uncertainties = new List<string>();
        var missingTerms = terms.Where(term => !current.Any(item =>
            item.Snippet.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            item.Title.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (missingTerms.Length > 0)
        {
            uncertainties.Add("No directly matched passage for: " + string.Join(", ", missingTerms));
        }

        if (direct == 0)
        {
            uncertainties.Add("Only related indexed content matched; no direct passage matched all query terms.");
        }

        limitations.Add($"Searched {current.Length} authorised source(s) in this scope; this is not a claim of complete index coverage.");
        var statements = current.Select((item, index) =>
            $"{Clean(item.Snippet)} [{index + 1}] ({item.Title}; {(item.MatchedAnchor is null ? "no exact anchor" : "anchor " + item.MatchedAnchor)}; revision {item.IndexRevision})");
        var text = "Authorised evidence: " + string.Join(" ", statements);
        return new GroundedSearchAnswer(text, current.Select(item => item with { }).ToArray(), uncertainties, limitations, false);
    }

    private async Task<GroundedTaskState> ReadTaskAsync(string taskId, RequestContext ctx, CancellationToken ct)
    {
        var task = await _state.ReadAsync(state => state.Tasks.TryGetValue(taskId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (task is null || (task.StartedByPrincipalId != ctx.Principal.PrincipalId && ctx.Principal.Kind != PrincipalKind.Organisation))
        {
            throw V10Guard.NotFound("search.task_not_found", "F-INFO", "The requested search task is not available.");
        }

        return task;
    }

    private async Task SaveNewTaskAsync(GroundedSearchTask task, RequestContext ctx, string action, CancellationToken ct)
    {
        var stored = new GroundedTaskState
        {
            TaskId = task.TaskId,
            Query = task.Query,
            Mode = task.Mode,
            State = task.State,
            StartedByPrincipalId = ctx.Principal.PrincipalId,
            ModelRouteId = task.ModelRouteId,
            ScopeKeys = task.ScopeKeys.ToList(),
            Sources = task.Sources.ToList(),
            Answer = task.Answer,
            FollowUpActions = task.FollowUpActions.ToList(),
            StartedAt = task.StartedAt,
            CompletedAt = task.CompletedAt,
            Message = task.Message
        };
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(state =>
            {
                state.Tasks[stored.TaskId] = stored;
                return true;
            }, ct).ConfigureAwait(false);
            await AuditAsync(action, ctx, stored.TaskId, stored.State.ToLowerInvariant(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string taskId, string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(taskId, "F-INFO", "search.task"), "F-INFO", ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx,
            ct).ConfigureAwait(false);
    }

    private static void Validate(SearchSessionRequest request, RequestContext ctx, string expectedMode)
    {
        V10Guard.EnsureContext(ctx, CancellationToken.None);
        V10Guard.NotNull(request, nameof(request));
        V10Guard.Required(request.Query, nameof(request.Query));
        V10Guard.Required(request.Mode, nameof(request.Mode));
        if (NormalizeMode(request.Mode) != expectedMode)
        {
            throw V10Guard.Validation("search.mode_mismatch", "F-INFO", $"The requested operation requires mode '{expectedMode}'.");
        }

        if (request.ScopeKeys.Count == 0)
        {
            throw V10Guard.Validation("search.scope_required", "F-INFO", "Choose at least one explicit search scope.");
        }

        if (request.Limit is < 1 or > 200)
        {
            throw V10Guard.Validation("search.limit_invalid", "F-INFO", "Search limit must be between 1 and 200.");
        }
    }

    private static string NormalizeMode(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "search" => "search",
        "ask" or "ask ai" or "ask-ai" => "ask",
        _ => throw V10Guard.Validation("search.mode_invalid", "F-INFO", "Search mode must be Search or Ask AI.")
    };

    private static bool InScope(ResourceRef resource, IReadOnlyList<string> keys) => keys.Any(key =>
        key.Equals("all", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("work", StringComparison.OrdinalIgnoreCase) ||
        key.Equals(resource.Type, StringComparison.OrdinalIgnoreCase) ||
        key.Equals("app:" + resource.Type, StringComparison.OrdinalIgnoreCase) ||
        key.Equals("owner:" + resource.Owner, StringComparison.OrdinalIgnoreCase));

    private static List<string> QueryTerms(string? query) =>
        string.IsNullOrWhiteSpace(query) ? [] :
        query.Split([' ', '\t', '\r', '\n', ',', '.', ';', ':', '!', '?'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => term.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();

    private static string Snippet(string content, IReadOnlyList<string> terms)
    {
        var index = -1;
        foreach (var term in terms)
        {
            var at = content.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && (index < 0 || at < index)) index = at;
        }

        if (index < 0) index = 0;
        var start = Math.Max(0, index - 50);
        var length = Math.Min(180, content.Length - start);
        return Clean(content.Substring(start, length));
    }

    private static string Clean(string value) => value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    private static string OwnerApp(string type) => type.ToLowerInvariant() switch
    {
        "folder" or "file" or "document" or "note" => "files",
        "board" or "canvas" or "present" => "boards",
        "thread" or "task" => "agent",
        _ => "9to1"
    };

    private static GroundedSearchTask ToContract(GroundedTaskState task) =>
        new(task.TaskId, task.Query, task.Mode, task.State, true, task.ModelRouteId, task.ScopeKeys.ToArray(),
            task.Sources.ToArray(), task.Answer, task.FollowUpActions.ToArray(), task.StartedAt, task.CompletedAt, task.Message);

    private sealed class GroundedSearchState
    {
        public Dictionary<string, GroundedTaskState> Tasks { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class GroundedTaskState
    {
        public string TaskId { get; set; } = "";
        public string Query { get; set; } = "";
        public string Mode { get; set; } = "";
        public string State { get; set; } = "";
        public string StartedByPrincipalId { get; set; } = "";
        public string? ModelRouteId { get; set; }
        public List<string> ScopeKeys { get; set; } = [];
        public List<GroundedSearchSource> Sources { get; set; } = [];
        public GroundedSearchAnswer? Answer { get; set; }
        public List<string> FollowUpActions { get; set; } = [];
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public string? Message { get; set; }
    }
}
