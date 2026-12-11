using Haven.Core;

namespace Haven.Application;

public sealed record PresentActionDiagnostic(string Code, string Message, Guid? NodeId, bool IsError);

/// <summary>s8.B.c.v Actions authoring over the document graph. Every edit is
/// one undoable Mutate; validation never executes anything.</summary>
public sealed partial class PresentEditor
{
    public PresentActionNode AddActionNode(PresentActionNodeKind kind, string? name = null,
        Guid? targetSlideId = null, Guid? targetElementId = null, Guid? ownerSlideId = null)
    {
        PresentActionNode created = null!;
        Mutate(() =>
        {
            created = new PresentActionNode
            {
                Kind = kind,
                Name = string.IsNullOrWhiteSpace(name) ? kind.ToString() : name.Trim(),
                TargetSlideId = targetSlideId,
                TargetElementId = targetElementId,
                OwnerSlideId = ownerSlideId,
                X = Document.Actions.Nodes.Count * 24 % 720,
                Y = Document.Actions.Nodes.Count * 18 % 480
            };
            Document.Actions.Nodes.Add(created);
            Document.Actions.Revision++;
        });
        return created;
    }

    public bool ConnectActions(Guid fromNodeId, Guid toNodeId, string? fromPort = null, string? toPort = null)
    {
        var graph = Document.Actions;
        var from = graph.Nodes.FirstOrDefault(node => node.Id == fromNodeId)
            ?? throw new ArgumentOutOfRangeException(nameof(fromNodeId));
        var to = graph.Nodes.FirstOrDefault(node => node.Id == toNodeId)
            ?? throw new ArgumentOutOfRangeException(nameof(toNodeId));
        if (fromNodeId == toNodeId) return false;
        var (outPort, inPort) = (fromPort, toPort) switch
        {
            (not null, not null) => (fromPort!, toPort!),
            _ => PresentActionPorts.FirstCompatible(from.Kind, to.Kind) ?? (string.Empty, string.Empty)
        };
        if (outPort.Length == 0 || !PresentActionPorts.Compatible(from.Kind, outPort, to.Kind, inPort))
            return false;
        if (graph.Edges.Any(edge => edge.FromNodeId == fromNodeId && edge.ToNodeId == toNodeId
                && edge.FromPort == outPort && edge.ToPort == inPort)) return false;
        Mutate(() =>
        {
            graph.Edges.Add(new PresentActionEdge
            {
                FromNodeId = fromNodeId, ToNodeId = toNodeId, FromPort = outPort, ToPort = inPort
            });
            graph.Revision++;
        });
        return true;
    }

    public bool DisconnectAction(Guid edgeId)
    {
        var graph = Document.Actions;
        var edge = graph.Edges.FirstOrDefault(value => value.Id == edgeId);
        if (edge is null) return false;
        Mutate(() =>
        {
            graph.Edges.Remove(edge);
            graph.Revision++;
        });
        return true;
    }

    /// <summary>Deletes the named nodes and every attached edge; returns the
    /// number of edges removed with them.</summary>
    public int DeleteActionNodes(IEnumerable<Guid> nodeIds)
    {
        var ids = nodeIds.Distinct().ToArray();
        if (ids.Length == 0) return 0;
        var graph = Document.Actions;
        if (!ids.Any(id => graph.Nodes.Any(node => node.Id == id))) return 0;
        var removedEdges = 0;
        Mutate(() =>
        {
            removedEdges = graph.Edges.RemoveAll(edge => ids.Contains(edge.FromNodeId) || ids.Contains(edge.ToNodeId));
            graph.Nodes.RemoveAll(node => ids.Contains(node.Id));
            graph.Revision++;
        });
        return removedEdges;
    }

    public bool SetActionNodeDuration(Guid nodeId, double durationSeconds)
    {
        var node = RequireActionNode(nodeId);
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0 || durationSeconds > 120) return false;
        if (Math.Abs(node.DurationSeconds - durationSeconds) < .001) return false;
        Mutate(() =>
        {
            node.DurationSeconds = durationSeconds;
            Document.Actions.Revision++;
        });
        return true;
    }

    public bool SetActionNodeTargetSlide(Guid nodeId, Guid? slideId)
    {
        var node = RequireActionNode(nodeId);
        if (slideId is { } id && Document.Slides.All(slide => slide.Id != id)) return false;
        if (node.TargetSlideId == slideId) return false;
        Mutate(() =>
        {
            node.TargetSlideId = slideId;
            Document.Actions.Revision++;
        });
        return true;
    }

    public bool SetActionNodeName(Guid nodeId, string? name)
    {
        var node = RequireActionNode(nodeId);
        var next = (name ?? string.Empty).Trim();
        if (next.Length == 0 || string.Equals(node.Name, next, StringComparison.Ordinal)) return false;
        Mutate(() =>
        {
            node.Name = next;
            Document.Actions.Revision++;
        });
        return true;
    }

    /// <summary>iv.2: materializes the transition-owned subgraph
    /// (NavigationRequest → Crossfade per transitioned slide). Idempotent:
    /// existing owned nodes are updated, never duplicated. One undo step.</summary>
    public int BuildTransitionActions()
    {
        var graph = Document.Actions;
        var changed = 0;
        Mutate(() =>
        {
            foreach (var slide in Document.Slides.Where(value => value.Transition.Kind != PresentTransitionKind.None))
            {
                var navigation = graph.Nodes.FirstOrDefault(node =>
                    node.Kind == PresentActionNodeKind.NavigationRequest && node.OwnerSlideId == slide.Id);
                if (navigation is null)
                {
                    navigation = new PresentActionNode
                    {
                        Kind = PresentActionNodeKind.NavigationRequest,
                        Name = $"Navigate · {slide.Title}",
                        OwnerSlideId = slide.Id,
                        TargetSlideId = slide.Id,
                        X = slide.Order * 180, Y = 40
                    };
                    graph.Nodes.Add(navigation);
                    changed++;
                }
                var crossfade = graph.Nodes.FirstOrDefault(node =>
                    node.Kind == PresentActionNodeKind.Crossfade && node.OwnerSlideId == slide.Id);
                if (crossfade is null)
                {
                    crossfade = new PresentActionNode
                    {
                        Kind = PresentActionNodeKind.Crossfade,
                        Name = $"Crossfade · {slide.Title}",
                        OwnerSlideId = slide.Id,
                        TargetSlideId = slide.Id,
                        DurationSeconds = slide.Transition.DurationSeconds,
                        Easing = slide.Transition.Easing,
                        X = slide.Order * 180 + 90, Y = 40
                    };
                    graph.Nodes.Add(crossfade);
                    changed++;
                }
                else if (Math.Abs(crossfade.DurationSeconds - slide.Transition.DurationSeconds) > .001
                    || crossfade.Easing != slide.Transition.Easing)
                {
                    crossfade.DurationSeconds = slide.Transition.DurationSeconds;
                    crossfade.Easing = slide.Transition.Easing;
                    changed++;
                }
                if (!graph.Edges.Any(edge => edge.FromNodeId == navigation.Id && edge.ToNodeId == crossfade.Id))
                {
                    graph.Edges.Add(new PresentActionEdge
                    {
                        FromNodeId = navigation.Id, ToNodeId = crossfade.Id,
                        FromPort = "navigation", ToPort = "navigation"
                    });
                    changed++;
                }
            }
            if (changed > 0) graph.Revision++;
        });
        return changed;
    }

    /// <summary>Syncs existing transition-owned Crossfade nodes after a
    /// transition edit (called inside SetSlideTransition's transaction).</summary>
    internal void SyncTransitionOwnedNodes(PresentSlide slide)
    {
        foreach (var node in Document.Actions.Nodes.Where(value =>
                     value.Kind == PresentActionNodeKind.Crossfade && value.OwnerSlideId == slide.Id))
        {
            node.DurationSeconds = slide.Transition.DurationSeconds;
            node.Easing = slide.Transition.Easing;
        }
    }

    public IReadOnlyList<PresentActionDiagnostic> ValidateActions() =>
        PresentActionGraphValidator.Validate(Document.Actions, Document);

    private PresentActionNode RequireActionNode(Guid nodeId) =>
        Document.Actions.Nodes.FirstOrDefault(node => node.Id == nodeId)
        ?? throw new ArgumentOutOfRangeException(nameof(nodeId), "Unknown Actions node.");
}

public static class PresentActionGraphValidator
{
    public static IReadOnlyList<PresentActionDiagnostic> Validate(PresentActionGraph graph, PresentDocument document)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(document);
        var diagnostics = new List<PresentActionDiagnostic>();
        var nodes = graph.Nodes.ToDictionary(node => node.Id);
        var slideIds = document.Slides.Select(slide => slide.Id).ToHashSet();
        foreach (var node in graph.Nodes)
        {
            if (node.TargetSlideId is { } slideId && !slideIds.Contains(slideId))
                diagnostics.Add(new("MissingTarget", $"{node.Name}: target slide no longer exists.", node.Id, true));
            if (node.TargetElementId is { } elementId
                && document.Slides.All(slide => slide.Elements.All(element => element.Id != elementId)))
                diagnostics.Add(new("MissingTarget", $"{node.Name}: target object no longer exists.", node.Id, true));
            var requiresSlide = node.Kind is PresentActionNodeKind.Crossfade or PresentActionNodeKind.AdvanceToSlide;
            if (requiresSlide && node.TargetSlideId is null && node.OwnerSlideId is null)
                diagnostics.Add(new("MissingInput", $"{node.Name}: no target slide selected.", node.Id, true));
            if (node.Kind is PresentActionNodeKind.MediaStart or PresentActionNodeKind.MediaStop
                    or PresentActionNodeKind.ChangeProperty
                && node.TargetElementId is null)
                diagnostics.Add(new("MissingInput", $"{node.Name}: no target object selected.", node.Id, true));
        }
        foreach (var edge in graph.Edges)
        {
            if (!nodes.TryGetValue(edge.FromNodeId, out var from) || !nodes.TryGetValue(edge.ToNodeId, out var to))
            {
                diagnostics.Add(new("UnknownNode", "An action connection references a missing node.", null, true));
                continue;
            }
            if (!PresentActionPorts.Compatible(from.Kind, edge.FromPort, to.Kind, edge.ToPort))
                diagnostics.Add(new("IncompatiblePort",
                    $"{from.Name} ({edge.FromPort}) cannot connect to {to.Name} ({edge.ToPort}).", from.Id, true));
        }
        foreach (var cycle in FindCycles(graph))
        {
            var hasWait = cycle.Any(id => nodes[id].Kind == PresentActionNodeKind.Wait);
            diagnostics.Add(hasWait
                ? new("BoundedCycle", "Cycle includes a Wait node; preview budgets bound its execution.", cycle[0], false)
                : new("UnboundedCycle", "Cycle has no Wait node and would retrigger without bound.", cycle[0], true));
        }
        return diagnostics;
    }

    private static IEnumerable<IReadOnlyList<Guid>> FindCycles(PresentActionGraph graph)
    {
        var adjacency = graph.Nodes.ToDictionary(node => node.Id, _ => new List<Guid>());
        foreach (var edge in graph.Edges)
            if (adjacency.ContainsKey(edge.FromNodeId) && adjacency.ContainsKey(edge.ToNodeId))
                adjacency[edge.FromNodeId].Add(edge.ToNodeId);
        var state = new Dictionary<Guid, int>(); // 1 = in stack, 2 = done
        var stack = new List<Guid>();
        var cycles = new List<IReadOnlyList<Guid>>();
        void Visit(Guid current)
        {
            state[current] = 1;
            stack.Add(current);
            foreach (var next in adjacency[current])
            {
                if (!state.TryGetValue(next, out var mark)) Visit(next);
                else if (mark == 1)
                {
                    var start = stack.IndexOf(next);
                    if (start >= 0) cycles.Add(stack.Skip(start).ToArray());
                }
            }
            stack.RemoveAt(stack.Count - 1);
            state[current] = 2;
        }
        foreach (var node in graph.Nodes)
            if (!state.ContainsKey(node.Id)) Visit(node.Id);
        return cycles;
    }
}
