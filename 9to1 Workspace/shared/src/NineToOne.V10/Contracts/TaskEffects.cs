namespace NineToOne.V10.Contracts;

/// <summary>Task effect activity list. Each item is awaiting action,
/// completed or failed; a move, event update or authorised send completes
/// only after its owning service confirms it; an uncertain response shows
/// reconciliation in progress before retry; opening a completed entry
/// reveals the current item and receipt with an undo/reversal action only
/// where the owning service supports it; a failed item remains available
/// for correction without repeating completed items.</summary>
public sealed record TaskEffectTaskStartRequest(string TaskId);

public sealed record TaskEffectRequest(
    string EffectId,
    string Kind,
    string Description,
    string OwningService,
    string Item,
    string? Destination = null,
    string? ScheduledFor = null,
    IReadOnlyList<string>? Recipients = null);

public sealed record TaskEffectConfirmation(
    string OwningService,
    string CurrentItem,
    string ReceiptId,
    bool ServiceSupportsUndo = false,
    string? UndoLabel = null);

public sealed record TaskEffectUncertaintyReport(
    string OwningService,
    string Reason);

public sealed record TaskEffectReconciliationResolution(
    string Outcome,
    string? CurrentItem = null,
    string? ReceiptId = null,
    bool ServiceSupportsUndo = false,
    string? UndoLabel = null,
    string? FailureReason = null,
    string? Message = null);

public sealed record TaskEffectFailureReport(
    string OwningService,
    string Reason);

public sealed record TaskEffectCorrectionRequest(
    string CorrectionNote,
    string? Item = null,
    string? Destination = null,
    string? ScheduledFor = null,
    IReadOnlyList<string>? Recipients = null);

public sealed record TaskEffectEntryView(
    string TaskId,
    string EffectId,
    string Kind,
    string Description,
    string OwningService,
    string OriginalItem,
    string CurrentItem,
    string? Destination,
    string? ScheduledFor,
    IReadOnlyList<string> Recipients,
    string State,
    string? ReceiptId,
    bool CanUndo,
    string? UndoAction,
    string? ReconciliationState,
    string? FailureReason,
    bool AvailableForCorrection,
    bool CanRetry,
    int Attempt,
    string? CorrectionNote,
    string Message,
    DateTimeOffset UpdatedAt);

public sealed record TaskEffectActivityView(
    string TaskId,
    string PrincipalId,
    IReadOnlyList<TaskEffectEntryView> Items,
    IReadOnlyList<string> AwaitingAction,
    IReadOnlyList<string> Completed,
    IReadOnlyList<string> Failed,
    IReadOnlyList<string> Reconciling,
    string Message,
    DateTimeOffset UpdatedAt);

public interface ITaskEffectActivityService
{
    Task<TaskEffectActivityView> StartTaskAsync(TaskEffectTaskStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskEffectActivityView> OpenTaskAsync(string taskId, RequestContext ctx, CancellationToken ct = default);
    Task<TaskEffectEntryView> QueueAsync(string taskId, TaskEffectRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskEffectEntryView> OpenEntryAsync(string taskId, string effectId, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskEffectEntryView> ConfirmAsync(string taskId, string effectId, TaskEffectConfirmation confirmation,
        RequestContext ctx, CancellationToken ct = default);
    Task<TaskEffectEntryView> ReportUncertainAsync(string taskId, string effectId,
        TaskEffectUncertaintyReport report, RequestContext ctx, CancellationToken ct = default);
    Task<TaskEffectEntryView> ResolveReconciliationAsync(string taskId, string effectId,
        TaskEffectReconciliationResolution resolution, RequestContext ctx, CancellationToken ct = default);
    Task<TaskEffectEntryView> RetryAsync(string taskId, string effectId, RequestContext ctx,
        CancellationToken ct = default);
    Task<TaskEffectEntryView> ReportFailedAsync(string taskId, string effectId, TaskEffectFailureReport report,
        RequestContext ctx, CancellationToken ct = default);
    Task<TaskEffectEntryView> CorrectFailedAsync(string taskId, string effectId,
        TaskEffectCorrectionRequest request, RequestContext ctx, CancellationToken ct = default);
}
