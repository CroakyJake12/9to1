using NineToOne.V10.Contracts;

namespace Haven.Desktop.Services;

/// <summary>Product projection of the canonical management task inventory and
/// Spaces workbench. Rows, read-only search/state filters and the restored
/// Goal/Plan/questions/history/checkpoints/outputs remain owned by
/// ITaskInventoryService.</summary>
internal sealed class V10TaskInventoryService
{
    private readonly V10FoundationService _foundation;

    public V10TaskInventoryService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<TaskInventoryRowView> RegisterAsync(TaskInventoryRegisterRequest request,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskInventory.RegisterAsync(request, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskInventoryListView> ListAsync(TaskInventoryFilter? filter,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskInventory.ListAsync(filter, runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<TaskInventoryWorkbenchView> OpenAsync(string taskId,
        CancellationToken token = default)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        return await runtime.TaskInventory.OpenAsync(taskId, runtime.OwnerContext, token).ConfigureAwait(false);
    }
}
