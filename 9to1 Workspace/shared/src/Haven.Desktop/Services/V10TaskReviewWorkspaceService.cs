using Haven.Core;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Product adapter that feeds the canonical V10 Action Log and Assumptions
/// Bank foundations from the task's actual recorded history and assumptions. The
/// canonical services own the projected views; this adapter never invents access,
/// executes an operation or edits a task record while reading.</summary>
internal sealed record V10TaskAssumptionInput(
    Guid Id,
    string Proposition,
    string Scope,
    int SourceRevision,
    string Support,
    string Review,
    string Priority,
    string RecordedBy,
    string ProjectLabel,
    string Consequence,
    string Reversibility,
    string EvidenceNote,
    bool SourceAvailable,
    string SourceUnavailableReason,
    IReadOnlyList<string> DependentSteps);

internal sealed class V10TaskReviewWorkspaceService
{
    private readonly V10FoundationService _foundation;

    public V10TaskReviewWorkspaceService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<ActionLogView?> SyncActionLogAsync(string taskId, string conversationId,
        IReadOnlyList<ExecutionEvent> events, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(taskId) || string.IsNullOrWhiteSpace(conversationId)) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var current = await runtime.ActionLogs.OpenAsync(
            new ActionLogOpenRequest(taskId, PageSize: 200), runtime.OwnerContext, token).ConfigureAwait(false);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in current.EventList)
        {
            if (entry.Event is { } item) known.Add(item.EventId);
            else if (entry.Group is { } group)
                foreach (var child in group.Children) known.Add(child.EventId);
        }
        foreach (var entry in events.OrderBy(item => item.Timestamp))
        {
            var eventId = entry.EventId.ToString("D");
            if (known.Contains(eventId)) continue;
            var state = entry.Status switch
            {
                ExecutionActionStatus.UserActionRequired => "Action required",
                ExecutionActionStatus.PendingSafeBoundary => "Waiting for a safe boundary",
                ExecutionActionStatus.Cancelled => "Stopped",
                _ => entry.Status.ToString()
            };
            var tool = entry.ComponentId ?? entry.Origin.ToString();
            var target = entry.TaskId?.ToString("D") ?? entry.ProjectId?.ToString("D") ?? entry.Name;
            var detail = entry.SafeDetail ?? entry.SafeReasoningSummary ?? string.Empty;
            try
            {
                await runtime.ActionLogs.RecordAsync(new ActionLogEventRequest(
                    eventId, taskId, conversationId, entry.Name, entry.Origin.ToString(), tool,
                    entry.Status.ToString(), entry.ExecutionId.ToString("D"), entry.ActionId.ToString("D"),
                    target,
                    $"Event {entry.EventId:D} · recorded {entry.Timestamp:O} · outcome {entry.Status}",
                    StateBadge: state, At: entry.Timestamp, DetailText: detail,
                    Input: entry.SafeMetadata is { } metadata && metadata.Count > 0
                        ? string.Join("; ", metadata.Select(pair => pair.Key + "=" + pair.Value)) : null,
                    PublicEvidenceExplanation: "Public execution evidence observed from the owning task history; private model reasoning is not included.",
                    VerificationSummary: detail.Length == 0 ? "No verification recorded." : "Recorded from the task's canonical execution history.",
                    OperationRecord: $"Task {taskId} · run {entry.ExecutionId:D} · action {entry.ActionId:D} · event {entry.EventId:D} · {entry.Name} · {entry.Status} · {entry.Timestamp:O}"),
                    runtime.OwnerContext, token).ConfigureAwait(false);
                known.Add(eventId);
            }
            catch (V10Exception conflict) when (conflict.Error.Code is "actionlog.event_exists")
            {
                known.Add(eventId);
            }
        }
        return await runtime.ActionLogs.OpenAsync(
            new ActionLogOpenRequest(taskId, PageSize: 200), runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<AssumptionBankView?> SyncAssumptionBankAsync(string taskId, string conversationId,
        string? taskTitle, string? agentName, IReadOnlyList<V10TaskAssumptionInput> assumptions,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return null;
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        var bank = await runtime.AssumptionBank.OpenAsync(
            new AssumptionBankOpenRequest(taskId, TaskTitle: taskTitle, AgentName: agentName), runtime.OwnerContext, token).ConfigureAwait(false);
        var known = new HashSet<string>(bank.Main.Cards.Select(card => card.AssumptionId), StringComparer.Ordinal);
        foreach (var assumption in assumptions)
        {
            var id = "assumption-" + assumption.Id.ToString("N");
            if (known.Contains(id)) continue;
            var scopes = string.IsNullOrWhiteSpace(assumption.Scope) ? new[] { "task" } : new[] { assumption.Scope };
            try
            {
                await runtime.AssumptionReviews.CreateAsync(new AssumptionCreateRequest(
                    id, taskId, conversationId, assumption.Proposition, assumption.Scope,
                    assumption.SourceRevision.ToString(), scopes, assumption.DependentSteps ?? [],
                    Consequence: assumption.Consequence, Reversibility: assumption.Reversibility,
                    Support: assumption.Support, Priority: assumption.Priority,
                    ProjectId: string.IsNullOrWhiteSpace(assumption.ProjectLabel) ? null : assumption.ProjectLabel,
                    RecordedBy: string.IsNullOrWhiteSpace(assumption.RecordedBy) ? null : assumption.RecordedBy,
                    SourceAvailable: assumption.SourceAvailable,
                    SourceUnavailableReason: string.IsNullOrWhiteSpace(assumption.SourceUnavailableReason) ? null : assumption.SourceUnavailableReason,
                    EvidenceExplanation: string.IsNullOrWhiteSpace(assumption.EvidenceNote) ? null : assumption.EvidenceNote,
                    BankSupport: assumption.Support), runtime.OwnerContext, token).ConfigureAwait(false);
                known.Add(id);
            }
            catch (V10Exception conflict) when (conflict.Error.Code is "assumption.exists")
            {
                known.Add(id);
            }
        }
        return await runtime.AssumptionBank.OpenAsync(
            new AssumptionBankOpenRequest(taskId, TaskTitle: taskTitle, AgentName: agentName, MoreFiltersExpanded: false),
            runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
