using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of canonical scheduled-work management and the
/// Repeat detail. Every record field, state transition, check result, next
/// check, scheduler acknowledgement and recovery authority is owned by the
/// shared IScheduledWorkService; this adapter owns no schedule state.</summary>
internal sealed class V10ScheduledWorkService
{
    private readonly V10FoundationService _foundation;

    public V10ScheduledWorkService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<ScheduledWorkManagementView> RegisterAsync(ScheduledWorkRegisterRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.RegisterAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ScheduledWorkManagementView> OpenAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.OpenAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ScheduledWorkManagementView> AcknowledgeAsync(string workId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.AcknowledgeAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ScheduledWorkManagementView> PauseAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.PauseAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ScheduledWorkManagementView> ResumeAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.ResumeAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<ScheduledWorkManagementView> StopAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.StopAsync(workId, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<RepeatDetailView> OpenRepeatDetailAsync(string workId, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.OpenRepeatDetailAsync(workId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<RepeatDetailView> SaveRepeatSettingsAsync(string workId, string monitoringTarget,
        int intervalMinutes, string conditionalWork, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.SaveRepeatSettingsAsync(new RepeatSettingsRequest(
            workId, monitoringTarget, intervalMinutes, conditionalWork), runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<RepeatDetailView> StartRepeatScheduleAsync(string workId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.StartRepeatScheduleAsync(workId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<RepeatDetailView> CheckRepeatNowAsync(string workId, string observedResult,
        string? applicableAction, CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.CheckRepeatNowAsync(workId, observedResult, applicableAction,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<RepeatDetailView> StopRepeatScheduleAsync(string workId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.ScheduledWork.StopRepeatScheduleAsync(workId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }
}
