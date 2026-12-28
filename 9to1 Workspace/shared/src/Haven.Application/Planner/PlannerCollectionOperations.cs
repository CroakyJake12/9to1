using Haven.Core;

namespace Haven.Application;

/// <summary>Additional narrow capability of the same admitted Planner store.
/// Collection mutations cannot be simulated by raw upserts: reordering and
/// archiving must check exact captured records and the active-list invariant
/// atomically. No collection deletion or task rewriting is part of this API.</summary>
public interface IPlannerCollectionMutationRepository
{
    Task<PlannerCollection> CreateListAsync(Guid newId, string name, CancellationToken token);
    Task<PlannerCollection> RenameListAsync(PlannerCollection expected, string name, CancellationToken token);
    Task<PlannerCollection> SetListArchivedAsync(PlannerCollection expected, bool archive, CancellationToken token);
    Task<PlannerCollection> MoveActiveListAsync(IReadOnlyList<PlannerCollection> expectedOrder,
        Guid targetId, int direction, CancellationToken token);
}

/// <summary>Shared local list management for canonical and legacy Planner.
/// This does not grant a new profile/store or alter any task's ownership.
/// Archived lists and tasks remain in the original repository.</summary>
public static class PlannerCollectionOperations
{
    private static IPlannerCollectionMutationRepository DemandAtomic(IPlannerRepository repository) =>
        repository as IPlannerCollectionMutationRepository ??
        throw new InvalidOperationException("The current Planner store does not support safe list management.");

    /// <summary>Active planning projections exclude archived lists without
    /// filtering or deleting the underlying task/history records. Explicit
    /// archived detail/restore callers still read the full existing repository.</summary>
    public static IReadOnlyList<PlannerTask> ActiveTasks(IEnumerable<PlannerTask> tasks,
        IEnumerable<PlannerCollection> collections)
    {
        var activeListIds = collections.Where(list => !list.IsArchived).Select(list => list.Id).ToHashSet();
        return tasks.Where(task => activeListIds.Contains(task.CollectionId)).ToArray();
    }

    public static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Enter a list name.", nameof(name));
        return name.Trim();
    }

    public static Task<PlannerCollection> CreateAsync(IPlannerRepository repository, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return DemandAtomic(repository).CreateListAsync(Guid.NewGuid(), ValidateName(name), token);
    }

    public static Task<PlannerCollection> RenameAsync(IPlannerRepository repository, PlannerCollection expected,
        string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected.Id == Guid.Empty || expected.IsArchived) throw new InvalidOperationException("Choose an active list.");
        return DemandAtomic(repository).RenameListAsync(expected, ValidateName(name), token);
    }

    public static Task<PlannerCollection> ArchiveAsync(IPlannerRepository repository, PlannerCollection expected,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected.Id == Guid.Empty || expected.IsArchived) throw new InvalidOperationException("Choose an active list.");
        return DemandAtomic(repository).SetListArchivedAsync(expected, true, token);
    }

    public static Task<PlannerCollection> RestoreAsync(IPlannerRepository repository, PlannerCollection expected,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected.Id == Guid.Empty || !expected.IsArchived) throw new InvalidOperationException("Choose an archived list.");
        return DemandAtomic(repository).SetListArchivedAsync(expected, false, token);
    }

    public static Task<PlannerCollection> MoveAsync(IPlannerRepository repository, IReadOnlyList<PlannerCollection> expectedOrder,
        PlannerCollection expected, int direction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Retain exactly the displayed complete active order. A later refresh
        // must not turn a chosen adjacent move into a different operation.
        var snapshot = expectedOrder.ToArray();
        var index = Array.IndexOf(snapshot, expected);
        if (direction is not (-1 or 1) || expected.IsArchived || index < 0 ||
            index + direction < 0 || index + direction >= snapshot.Length ||
            snapshot.Any(list => list.Id == Guid.Empty || list.IsArchived) ||
            snapshot.Select(list => list.Id).Distinct().Count() != snapshot.Length)
            throw new InvalidOperationException("Choose an adjacent active list in the current order.");
        return DemandAtomic(repository).MoveActiveListAsync(snapshot, expected.Id, direction, token);
    }
}
