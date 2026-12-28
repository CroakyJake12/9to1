using Haven.Core;

namespace Haven.Application;

/// <summary>The exact task and its current owning collection in the caller's admitted repository.</summary>
public sealed record PlannerTaskTarget(PlannerTask Task, PlannerCollection Collection);

/// <summary>One task target resolution for Planner, its older host, and local widgets.
/// This does not admit a profile or grant access; the caller must already be authorised
/// for its actual repository. Do not guess a task from its title, row position or first list.</summary>
public static class PlannerTaskTargets
{
    public static async Task<PlannerTaskTarget?> ReadAsync(IPlannerRepository repository, Guid taskId,
        bool includeArchived, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (taskId == Guid.Empty) return null;
        var task = await repository.GetTaskAsync(taskId, token);
        if (task is null || task.Id != taskId || task.CollectionId == Guid.Empty) return null;
        var collection = (await repository.GetCollectionsAsync(includeArchived, token))
            .SingleOrDefault(item => item.Id == task.CollectionId && (includeArchived || !item.IsArchived));
        token.ThrowIfCancellationRequested();
        return collection is null ? null : new(task, collection);
    }
}
