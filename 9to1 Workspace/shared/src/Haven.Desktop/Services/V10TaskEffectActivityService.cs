using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical task-effect activity. Awaiting,
/// completed, failed and reconciling entries, owning-service confirmation,
/// receipts, undo eligibility, reconciliation-before-retry and failed-item
/// correction belong to ITaskEffectActivityService; this adapter owns no task
/// activity state and never repeats a completed effect.</summary>
internal sealed class V10TaskEffectActivityService
{
    private readonly V10FoundationService _foundation;

    public V10TaskEffectActivityService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<TaskEffectActivityView> StartTaskAsync(TaskEffectTaskStartRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.StartTaskAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskEffectActivityView> OpenTaskAsync(string taskId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.OpenTaskAsync(taskId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> QueueAsync(string taskId, TaskEffectRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.QueueAsync(taskId, request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> OpenEntryAsync(string taskId, string effectId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.OpenEntryAsync(taskId, effectId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> ConfirmAsync(string taskId, string effectId,
        TaskEffectConfirmation confirmation, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.ConfirmAsync(taskId, effectId, confirmation, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> ReportUncertainAsync(string taskId, string effectId,
        TaskEffectUncertaintyReport report, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.ReportUncertainAsync(taskId, effectId, report, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> ResolveReconciliationAsync(string taskId, string effectId,
        TaskEffectReconciliationResolution resolution, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.ResolveReconciliationAsync(taskId, effectId, resolution,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> RetryAsync(string taskId, string effectId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.RetryAsync(taskId, effectId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> ReportFailedAsync(string taskId, string effectId,
        TaskEffectFailureReport report, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.ReportFailedAsync(taskId, effectId, report, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<TaskEffectEntryView> CorrectFailedAsync(string taskId, string effectId,
        TaskEffectCorrectionRequest request, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskEffects.CorrectFailedAsync(taskId, effectId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
