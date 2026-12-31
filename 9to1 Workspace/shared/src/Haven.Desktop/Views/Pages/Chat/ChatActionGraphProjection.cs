using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>Read-only projection of recorded parent links. It never infers execution,
/// scheduling prerequisites or an edge from the order of two plan records.</summary>
internal sealed class ChatActionGraphProjection
{
    internal sealed record Step(string Key, Guid ActionId, int Number, string Title, string State,
        string Relationship, string Diagnostic, int? ParentIndex)
    {
        internal string Label => $"{Number}. {Title}";
        internal string AccessibleName => $"Step {Number}: {Title}. {State}. {Relationship}" +
            (Diagnostic.Length == 0 ? string.Empty : " " + Diagnostic);
    }

    internal sealed record Link(Guid ParentId, Guid ChildId, int ParentIndex, int ChildIndex);
    internal static ChatActionGraphProjection Empty { get; } = new(null, [], []);
    internal Guid? TaskId { get; }
    internal IReadOnlyList<Step> Steps { get; }
    internal IReadOnlyList<Link> Links { get; }
    internal const double RowPitch = 80;
    internal const double NodeHeight = 60;
    internal double Height => Steps.Count * RowPitch + 16;
    internal int ProblemCount => Steps.Count(step => step.Diagnostic.Length > 0);

    private ChatActionGraphProjection(Guid? taskId, Step[] steps, Link[] links)
    {
        TaskId = taskId;
        Steps = Array.AsReadOnly(steps);
        Links = Array.AsReadOnly(links);
    }

    internal static ChatActionGraphProjection Create(TaskExecutionSnapshot? task)
    {
        if (task is null) return Empty;
        var plan = task.Plan.ToArray();
        var identities = plan.Select((step, index) => (step.ActionId, Index: index))
            .GroupBy(item => item.ActionId).ToDictionary(group => group.Key, group => group.Select(item => item.Index).ToArray());
        var parents = new int?[plan.Length];
        var notes = new string[plan.Length];
        Array.Fill(notes, string.Empty);
        for (var index = 0; index < plan.Length; index++)
        {
            var step = plan[index];
            if (step.ActionId == Guid.Empty)
                notes[index] = "The recorded action identity is missing. Its links cannot be resolved.";
            else if (identities[step.ActionId].Length != 1)
                notes[index] = "This action identity occurs more than once. Its links are ambiguous and are not drawn.";
            else if (step.ParentActionId is { } parent)
            {
                if (parent == Guid.Empty)
                    notes[index] = "The recorded parent identity is missing. Its link cannot be resolved.";
                else if (parent == step.ActionId)
                    notes[index] = "The recorded parent is this same step. This invalid link is not drawn.";
                else if (!identities.TryGetValue(parent, out var matches))
                    notes[index] = "The recorded parent is outside this plan. No substitute link is drawn.";
                else if (matches.Length != 1)
                    notes[index] = "The recorded parent identity is duplicated. This ambiguous link is not drawn.";
                else parents[index] = matches[0];
            }
        }

        // Iterative traversal avoids a stack overflow on a long recorded chain. Only
        // edges participating in the cycle are withheld; unrelated valid links remain.
        var complete = new bool[plan.Length];
        for (var start = 0; start < plan.Length; start++)
        {
            if (complete[start]) continue;
            var path = new List<int>();
            var position = new Dictionary<int, int>();
            var current = start;
            while (!complete[current] && !position.ContainsKey(current))
            {
                position.Add(current, path.Count);
                path.Add(current);
                if (parents[current] is not { } parent) { current = -1; break; }
                current = parent;
            }
            if (current >= 0 && position.TryGetValue(current, out var cycleStart))
                foreach (var index in path.Skip(cycleStart))
                {
                    notes[index] = "A cycle includes this recorded parent link. The cyclic link is not drawn.";
                    parents[index] = null;
                }
            foreach (var index in path) complete[index] = true;
        }

        var occurrences = new Dictionary<Guid, int>();
        var steps = new Step[plan.Length];
        var links = new List<Link>();
        for (var index = 0; index < plan.Length; index++)
        {
            var node = plan[index];
            var occurrence = occurrences.GetValueOrDefault(node.ActionId);
            occurrences[node.ActionId] = occurrence + 1;
            // Keep separate visible records even when damaged input repeats an ID.
            // This key is presentation identity only, never an execution identity.
            var key = node.ActionId.ToString("N") + ":" + occurrence.ToString(CultureInfo.InvariantCulture);
            var relationship = parents[index] is { } parent
                ? $"Recorded parent: step {parent + 1} → step {index + 1}."
                : node.ParentActionId is null ? "No recorded parent link." : "Recorded parent link unavailable.";
            steps[index] = new(key, node.ActionId, index + 1,
                string.IsNullOrWhiteSpace(node.Summary) ? "Untitled recorded step" : node.Summary,
                RecordedState(node.State), relationship, notes[index], parents[index]);
            if (parents[index] is { } from) links.Add(new(plan[from].ActionId, node.ActionId, from, index));
        }
        return new(task.TaskId, steps, links.ToArray());
    }

    /// <summary>Project labelled routes through the same vector renderer as
    /// action graphs. Step order controls layout only, never connectivity.</summary>
    internal static ChatActionGraphProjection FromStory(Haven.Application.StorySequence draft, Guid? selected)
    {
        var order = draft.Steps.Select((step, index) => (step.Id, Index: index))
            .ToDictionary(item => item.Id, item => item.Index);
        var links = new List<Link>();
        var nodes = draft.Steps.Select((step, index) =>
        {
            var edges = step.Routes.Select(route =>
            {
                var target = order[route.Target];
                links.Add(new(step.Id, route.Target, index, target));
                return $"{route.Label} → {target + 1}";
            }).ToArray();
            var title = step.Id == draft.Start ? $"Start · {step.Title}" : step.Title;
            var detail = edges.Length == 0 ? step.Kind.ToString() : string.Join("   ", edges);
            return new Step(step.Id.ToString("N"), step.Id, index + 1, title, detail, "", "", null);
        }).ToArray();
        return new(null, nodes, links.ToArray()) { SelectedStep = selected };
    }

    private Guid? SelectedStep { get; init; }

    private static string RecordedState(TaskPlanNodeState state) => state switch
    {
        TaskPlanNodeState.Pending => "Pending", TaskPlanNodeState.Running => "Recorded: running",
        TaskPlanNodeState.Blocked => "Blocked", TaskPlanNodeState.Completed => "Completed",
        TaskPlanNodeState.Failed => "Failed", TaskPlanNodeState.Cancelled => "Stopped",
        TaskPlanNodeState.Superseded => "Replaced", TaskPlanNodeState.WaitingSafeBoundary => "Waiting",
        TaskPlanNodeState.RequiresReexecution => "Needs re-execution", _ => "Recorded state unavailable"
    };

    internal ChatActionGraphImage Draw(ChatActionGraphPalette palette, double width, double scale, Typeface? typeface = null)
    {
        var drawing = new DrawingGroup { Transform = new ScaleTransform(scale, scale) };
        var gutter = Math.Min(56, width * .2);
        var nodeWidth = Math.Max(1, width - gutter - 4);
        var padding = Math.Min(12, nodeWidth * .12);
        var linkPen = new Pen(palette.Link, 1.75);
        var nodePen = new Pen(palette.Border, 1);
        using (var context = drawing.Open())
        {
            // Reuse a lane only after its previous interval ends. Long/forked links
            // remain attributable to their actual endpoints, including upward links.
            var lanes = new List<int>();
            var paths = new List<(Link Link, int Lane)>();
            foreach (var link in Links.OrderBy(link => Math.Min(link.ParentIndex, link.ChildIndex))
                         .ThenByDescending(link => Math.Max(link.ParentIndex, link.ChildIndex)))
            {
                var first = Math.Min(link.ParentIndex, link.ChildIndex);
                var last = Math.Max(link.ParentIndex, link.ChildIndex);
                var lane = lanes.FindIndex(end => end < first);
                if (lane < 0) { lane = lanes.Count; lanes.Add(last); }
                else lanes[lane] = last;
                paths.Add((link, lane));
            }
            foreach (var (link, lane) in paths)
            {
                var left = gutter * (.12 + .55 * (lane + 1) / (lanes.Count + 1));
                var arrowLength = Math.Min(7, gutter * .35);
                var arrowHalfHeight = Math.Min(4, arrowLength * .6);
                var source = new Point(gutter, 8 + link.ParentIndex * RowPitch + NodeHeight / 2);
                var target = new Point(gutter, 8 + link.ChildIndex * RowPitch + NodeHeight / 2);
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(source, false);
                    path.LineTo(new Point(left, source.Y));
                    path.LineTo(new Point(left, target.Y));
                    path.LineTo(new Point(target.X - arrowLength / 3, target.Y));
                    path.EndFigure(false);
                }
                context.DrawGeometry(null, linkPen, geometry);
                var arrow = new StreamGeometry();
                using (var path = arrow.Open())
                {
                    path.BeginFigure(target, true);
                    path.LineTo(new Point(target.X - arrowLength, target.Y - arrowHalfHeight));
                    path.LineTo(new Point(target.X - arrowLength, target.Y + arrowHalfHeight));
                    path.EndFigure(true);
                }
                context.DrawGeometry(palette.Link, null, arrow);
            }
            foreach (var step in Steps)
            {
                var top = 8 + (step.Number - 1) * RowPitch;
                context.DrawRectangle(palette.Surface, step.ActionId == SelectedStep ? linkPen : nodePen, new Rect(gutter, top, nodeWidth, NodeHeight), 9, 9);
                Text(step.Label, 13, palette.Text, top + 10);
                Text(step.State + (step.Diagnostic.Length == 0 ? string.Empty : " · Link issue"), 11, palette.Subtle, top + 34);
            }

            void Text(string value, double size, IBrush brush, double top)
            {
                var text = new FormattedText(value.Replace('\r', ' ').Replace('\n', ' '),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface ?? Typeface.Default, size, brush)
                {
                    MaxTextWidth = Math.Max(1, nodeWidth - padding * 2),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                context.DrawText(text, new Point(gutter + padding, top));
            }
        }
        return new(this, palette, width, scale, drawing);
    }
}

/// <summary>Brushes resolved from the owning CUI host, never guessed from a global theme.</summary>
internal sealed record ChatActionGraphPalette(IBrush Surface, IBrush Border, IBrush Text, IBrush Subtle, IBrush Link);

internal sealed class ChatActionGraphImage : DrawingImage
{
    internal static IImage Empty { get; } = new EmptyGraphImage();
    internal ChatActionGraphProjection Projection { get; }
    internal ChatActionGraphPalette Palette { get; }
    internal double LogicalWidth { get; }
    internal double InterfaceScale { get; }

    internal ChatActionGraphImage(ChatActionGraphProjection projection, ChatActionGraphPalette palette,
        double width, double scale, Drawing drawing) : base(drawing)
    {
        Projection = projection; Palette = palette; LogicalWidth = width; InterfaceScale = scale;
        Viewbox = new Rect(0, 0, width * scale, projection.Height * scale);
    }

    private sealed class EmptyGraphImage : IImage
    {
        public Size Size => new(1, 1);
        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) { }
    }
}
