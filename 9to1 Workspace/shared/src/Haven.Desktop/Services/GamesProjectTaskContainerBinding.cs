using System.Text.Json;
using System.Runtime.CompilerServices;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>Original repository metadata only. A container selects a saved project; it
/// issues no project input, Task, Run, model permission or source-write authority.</summary>
internal sealed class GamesProjectTaskContainerBinding(IContainerRepository containers)
{
    private sealed class Attempt(ContainerDefinition container)
    {
        internal readonly ContainerDefinition Container = container;
        internal bool Entered;
    }
    private sealed class RepositoryWrites
    {
        internal readonly Dictionary<string, Attempt> Attempts = new(StringComparer.Ordinal);
        internal readonly SemaphoreSlim Serial = new(1, 1);
    }
    // The registered repository remains the sole durable owner. Games tabs coordinate only
    // their get/create metadata attempts over that exact instance; a path is not an owner key.
    private static readonly ConditionalWeakTable<IContainerRepository, RepositoryWrites> Writes = new();
    private readonly RepositoryWrites _writes = Writes.GetValue(containers, _ => new());

    internal async Task<ContainerDefinition> GetOrCreateAsync(DeveloperResolvedProject project,
        Func<CancellationToken, Task> admitCurrent, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(project); ArgumentNullException.ThrowIfNull(admitCurrent);
        var context = JsonSerializer.Serialize(project.Reference);
        var root = GamesProjectTaskContext.CanonicalRoot(project.Root.Location);
        await _writes.Serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await admitCurrent(token).ConfigureAwait(false);
            var actual = await containers.GetByModeAsync(HavenMode.Tasks, token).ConfigureAwait(false);
            await admitCurrent(token).ConfigureAwait(false);
            if (_writes.Attempts.TryGetValue(context, out var pending))
            {
                var retained = actual.SingleOrDefault(row => row.Id == pending.Container.Id);
                if (retained is not null)
                {
                    if (retained != pending.Container)
                        throw new InvalidOperationException("The retained project Tasks container changed. Its original ID was preserved; no replacement was written.");
                    DemandMatches(project, retained);
                    _writes.Attempts.Remove(context); return retained;
                }
                if (pending.Entered)
                    throw new InvalidOperationException("The original project container write needs inspection: " + pending.Container.Id.ToString("D") +
                        ". No replacement or automatic write retry was made.");
            }
            var matching = actual.Where(row => row.Mode == HavenMode.Tasks && !row.IsArchived
                && GamesProjectTaskContext.SameRoot(row.RootPath, root) && row.Context == context).ToArray();
            if (matching.Length > 1)
                throw new InvalidOperationException("More than one Tasks container selects this exact project. Resolve that selection in Build or Spaces before binding Games.");
            if (matching.Length == 1) { DemandMatches(project, matching[0]); return matching[0]; }

            if (pending is null)
            {
                var now = DateTimeOffset.UtcNow;
                pending = new(new ContainerDefinition(Guid.NewGuid(), HavenMode.Tasks, "Games · " + project.Project.Name,
                    root, context, "", now, now));
                _writes.Attempts.Add(context, pending); // Once-created metadata ID, retained before any write callback.
            }
            await admitCurrent(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested(); pending.Entered = true;
            await containers.UpsertAsync(pending.Container, token).ConfigureAwait(false);
            // The acknowledged metadata is retained even if cancellation/currentness or readback
            // fails next. A subsequent user retry reconciles this same ID before doing anything.
            var readback = await containers.GetByModeAsync(HavenMode.Tasks, token).ConfigureAwait(false);
            var saved = readback.SingleOrDefault(row => row.Id == pending.Container.Id);
            if (saved is null || saved != pending.Container)
                throw new InvalidOperationException("The project Tasks container was written, but exact readback failed. Its original ID is retained for inspection.");
            await admitCurrent(token).ConfigureAwait(false);
            DemandMatches(project, saved);
            _writes.Attempts.Remove(context); return saved;
        }
        finally { _writes.Serial.Release(); }
    }

    internal static void DemandMatches(DeveloperResolvedProject project, ContainerDefinition container)
    {
        if (container.Id == Guid.Empty || container.Mode != HavenMode.Tasks || container.IsArchived
            || !GamesProjectTaskContext.SameRoot(container.RootPath, project.Root.Location)
            || container.Context != JsonSerializer.Serialize(project.Reference))
            throw new InvalidOperationException("The actual Tasks container no longer selects the same saved project revision.");
    }
}
