namespace HavenOS.Apps.Stacks;

/// <summary>Keep working edits that share either side of a rename together. Only the keys
/// of actual working mutations are returned, in the engine's original application order.</summary>
public static class StackWorkingSelection
{
    public static string[] Related(IReadOnlyCollection<StackMutation> edits, IEnumerable<string> paths)
    {
        var graph = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var edit in edits)
        {
            if (edit.Kind != StackMutationKind.Rename || edit.RenameTo is not { } destination) continue;
            Link(edit.Path, destination);
            Link(destination, edit.Path);
        }
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(paths);
        while (pending.TryDequeue(out var path))
        {
            if (!selected.Add(path) || !graph.TryGetValue(path, out var linked)) continue;
            foreach (var next in linked) pending.Enqueue(next);
        }
        return edits.Where(edit => selected.Contains(edit.Path)).Select(edit => edit.Path).ToArray();

        void Link(string from, string to)
        {
            if (!graph.TryGetValue(from, out var links)) graph[from] = links = [];
            links.Add(to);
        }
    }
}
