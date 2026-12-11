using Haven.Core;

namespace Haven.Application;

public sealed record PresentActionsPreviewEntry(
    Guid NodeId, string Name, PresentActionNodeKind Kind,
    double ElapsedSeconds, string Outcome, string Message);

public sealed record PresentActionsPreviewResult(
    IReadOnlyList<PresentActionsPreviewEntry> Entries,
    int NavigationAdvances,
    double TotalSeconds,
    bool BudgetExceeded);

/// <summary>s8.B.c.v.6-v.7 isolated preview: executes the authored graph on a
/// copy-free read-only walk, producing an ordered log. It never mutates the
/// document, sends messages, or touches an audience session. One navigation
/// request produces exactly one slide advancement per run even when paths
/// converge; step and duration budgets stop runaway graphs visibly.</summary>
public static class PresentActionsPreview
{
    public static PresentActionsPreviewResult Run(PresentActionGraph graph, PresentDocument document,
        int maxSteps = 100, double maxSeconds = 120)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(document);
        var nodes = graph.Nodes.ToDictionary(node => node.Id);
        var predecessors = graph.Nodes.ToDictionary(node => node.Id, _ => new HashSet<Guid>());
        var successors = graph.Nodes.ToDictionary(node => node.Id, _ => new List<Guid>());
        foreach (var edge in graph.Edges)
        {
            if (!nodes.ContainsKey(edge.FromNodeId) || !nodes.ContainsKey(edge.ToNodeId)) continue;
            predecessors[edge.ToNodeId].Add(edge.FromNodeId);
            successors[edge.FromNodeId].Add(edge.ToNodeId);
        }

        var entries = new List<PresentActionsPreviewEntry>();
        var executed = new HashSet<Guid>();
        var remaining = new HashSet<Guid>(nodes.Keys);
        var elapsed = 0d;
        var navigations = 0;
        var budgetExceeded = false;

        bool Ready(Guid id) => predecessors[id].All(executed.Contains) || predecessors[id].Count == 0;
        // SlideEntry and indegree-free nodes are roots; entries prefer them.
        var ordered = graph.Nodes
            .OrderBy(node => node.Kind == PresentActionNodeKind.SlideEntry ? 0 : 1)
            .ThenBy(node => node.Y).ThenBy(node => node.X).Select(node => node.Id).ToArray();

        while (remaining.Count > 0)
        {
            if (entries.Count >= Math.Max(1, maxSteps)) { budgetExceeded = true; break; }
            var next = ordered.FirstOrDefault(id => remaining.Contains(id) && Ready(id));
            Guid current;
            if (next != Guid.Empty) current = next;
            else
            {
                // Cycle remainder: execute in authored order, still bounded
                // by the step budget above (validator flags unbounded cycles).
                current = ordered.First(id => remaining.Contains(id));
                if (entries.Count >= Math.Max(1, maxSteps)) { budgetExceeded = true; break; }
            }
            var node = nodes[current];
            remaining.Remove(current);
            executed.Add(current);
            var outcome = "Executed";
            var message = node.Kind switch
            {
                PresentActionNodeKind.SlideEntry => "Entry reached.",
                PresentActionNodeKind.NavigationRequest => navigations == 0
                    ? "One slide advancement requested."
                    : "Duplicate navigation request suppressed; one advancement per run.",
                PresentActionNodeKind.Crossfade => $"Crossfade {node.DurationSeconds:0.##}s {node.Easing}.",
                PresentActionNodeKind.Wait => $"Waited {node.DurationSeconds:0.##}s.",
                PresentActionNodeKind.Sequence => "Sequence step completed.",
                PresentActionNodeKind.AdvanceToSlide => "Advance to selected slide requested.",
                PresentActionNodeKind.ChangeProperty => $"Set {node.PropertyName} on target object.",
                PresentActionNodeKind.MediaStart => "Media start requested.",
                PresentActionNodeKind.MediaStop => "Media stop requested.",
                _ => string.Empty
            };
            if (node.Kind == PresentActionNodeKind.NavigationRequest)
            {
                if (navigations == 0) navigations++;
                else outcome = "SuppressedDuplicate";
            }
            if (node.Kind is PresentActionNodeKind.Wait or PresentActionNodeKind.Crossfade)
                elapsed += Math.Max(0, node.DurationSeconds);
            if (elapsed > maxSeconds)
            {
                entries.Add(new PresentActionsPreviewEntry(node.Id, node.Name, node.Kind,
                    elapsed, "BudgetExceeded", $"Duration budget {maxSeconds:0.##}s exceeded."));
                budgetExceeded = true;
                break;
            }
            entries.Add(new PresentActionsPreviewEntry(node.Id, node.Name, node.Kind, elapsed, outcome, message));
        }
        return new PresentActionsPreviewResult(entries, navigations, elapsed, budgetExceeded);
    }
}
