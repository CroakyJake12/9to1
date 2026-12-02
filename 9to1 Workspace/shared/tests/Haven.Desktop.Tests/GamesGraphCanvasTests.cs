using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Haven.Core.Games;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

public sealed class GamesGraphCanvasTests
{
    private sealed class Mounted : IDisposable
    {
        internal readonly Guid Ready = Guid.NewGuid();
        internal readonly Guid Position = Guid.NewGuid();
        internal readonly Guid Number = Guid.NewGuid();
        internal readonly Guid Text = Guid.NewGuid();
        internal readonly Guid Print = Guid.NewGuid();
        internal readonly Guid Edge = Guid.NewGuid();
        internal GamesGameplayGraph Graph { get; private set; }
        internal GamesGraphGestureToken Token { get; private set; }
        internal GamesGraphCanvas Canvas { get; }
        internal Window Window { get; }
        internal List<GamesGraphCanvasRequest> Requests { get; } = [];

        internal Mounted()
        {
            var graph = GamesGameplayGraph.Create(Guid.NewGuid());
            graph = graph.AddNode(new(Ready, GamesGameplayGraph.OnReady), new(Ready, 20, 30), graph.Graph.Revision);
            graph = graph.AddNode(new(Position, GamesGameplayGraph.SetPosition2D), new(Position, 360, 30), graph.Graph.Revision);
            graph = graph.AddNode(new(Number, GamesGameplayGraph.Number), new(Number, 20, 220, Number: 12.5), graph.Graph.Revision);
            graph = graph.AddNode(new(Text, GamesGameplayGraph.Text), new(Text, 20, 390, Text: "Actual graph text\nline two"), graph.Graph.Revision);
            graph = graph.AddNode(new(Print, GamesGameplayGraph.PrintText), new(Print, 680, 30), graph.Graph.Revision);
            Graph = graph.Connect(new(Edge, Ready, "next", Position, "in"), graph.Graph.Revision);
            Token = new("/disposable/project", "gameplay.graph.json", 8, "source-sha", "baseline-sha", Graph.Graph.GraphID, Graph.Graph.Revision);
            Canvas = new();
            Canvas.SetGraph(Graph, Token, new());
            Canvas.Requested += request =>
            {
                Requests.Add(request);
                // The real page publishes selection synchronously through SetGraph. This must not
                // cancel a drag or the output-to-input gesture when the source token is unchanged.
                if (request is GamesGraphSelectRequest select) Canvas.SetGraph(Graph, Token, select.Selection);
            };
            Window = new() { Width = 1080, Height = 680, Content = Canvas };
            Window.Show(); Pump(); Canvas.FitGraph();
        }

        internal void Pump() { Dispatcher.UIThread.RunJobs(); Window.UpdateLayout(); }
        internal Rect Bounds(Guid node)
        {
            Assert.True(Canvas.TryGetNodeScreenBounds(node, out var bounds));
            return bounds;
        }
        internal Point ToWindow(Point point) => Canvas.TranslatePoint(point, Window)!.Value;
        internal Point NodePoint(Guid node) => ToWindow(Bounds(node).Center);
        internal Point PortPoint(Guid node, string port, bool output)
        {
            Assert.True(Canvas.TryGetPortScreenPoint(node, port, output, out var point));
            return ToWindow(point);
        }
        internal void Click(Point point)
        {
            Window.MouseMove(point); Window.MouseDown(point, MouseButton.Left); Window.MouseUp(point, MouseButton.Left); Pump();
        }
        internal void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Window.KeyRelease(key, modifiers, PhysicalKey.None, null); Pump();
        }
        internal void Rebind(GamesGameplayGraph graph, GamesGraphGestureToken token)
        {
            Graph = graph; Token = token; Canvas.SetGraph(graph, token, Canvas.Selection); Pump();
        }
        public void Dispose() => Window.Close();
    }

    [AvaloniaFact]
    public void Five_canonical_node_types_expose_their_actual_typed_ports_and_accessible_selection()
    {
        using var host = new Mounted();
        foreach (var (node, port, output) in new[]
        {
            (host.Ready, "next", true), (host.Number, "value", true), (host.Text, "value", true),
            (host.Position, "in", false), (host.Position, "x", false), (host.Position, "y", false),
            (host.Position, "next", true), (host.Print, "in", false), (host.Print, "text", false), (host.Print, "next", true)
        }) Assert.True(host.Canvas.TryGetPortScreenPoint(node, port, output, out _));
        Assert.False(host.Canvas.TryGetPortScreenPoint(host.Ready, "in", false, out _));
        Assert.False(host.Canvas.TryGetPortScreenPoint(host.Number, "value", false, out _));
        Assert.False(host.Canvas.TryGetPortScreenPoint(host.Position, "text", false, out _));
        host.Click(host.NodePoint(host.Position));
        Assert.Equal(new GamesGraphSelection(NodeId: host.Position), host.Canvas.Selection);
        Assert.Contains("selected SetPosition2D", AutomationProperties.GetName(host.Canvas));
        Assert.Contains("x · number", AutomationProperties.GetName(host.Canvas));
        Assert.Contains("next · flow", AutomationProperties.GetName(host.Canvas));
    }

    [AvaloniaFact]
    public void Drag_preview_survives_same_token_selection_redraw_and_proposes_exactly_once_on_release()
    {
        using var host = new Mounted();
        var before = host.Graph.Serialize(); var originalToken = host.Token;
        var originalBounds = host.Bounds(host.Position);
        var start = host.NodePoint(host.Position); var delta = new Vector(42, 26); var end = start + delta;
        host.Window.MouseMove(start); host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end);
        host.Canvas.SetGraph(host.Graph, host.Token with { }, host.Canvas.Selection);
        Assert.Empty(host.Requests.OfType<GamesGraphMoveRequest>());
        var preview = host.Bounds(host.Position);
        Assert.InRange(preview.X - originalBounds.X, 41.999, 42.001);
        Assert.InRange(preview.Y - originalBounds.Y, 25.999, 26.001);
        Assert.Equal(before, host.Graph.Serialize());
        host.Window.MouseUp(end, MouseButton.Left);
        var move = Assert.Single(host.Requests.OfType<GamesGraphMoveRequest>());
        Assert.Equal(originalToken, move.Token); Assert.Equal(host.Position, move.NodeId);
        Assert.Equal(before, host.Graph.Serialize());
        Assert.Equal(before, host.Canvas.Graph!.Serialize());
        Assert.Equal(originalBounds, host.Bounds(host.Position)); // Preview disappears until the owner admits the edit.

        var state = host.Graph.States.Single(node => node.NodeID == move.NodeId);
        var applied = host.Graph.SetNodeState(state with { X = move.X, Y = move.Y }, host.Graph.Graph.Revision);
        host.Rebind(applied, host.Token with { SourceRevision = 9, SourceSha = "new-source", GraphRevision = applied.Graph.Revision });
        var admittedBounds = host.Bounds(host.Position);
        Assert.InRange(admittedBounds.X - originalBounds.X, 41.999, 42.001);
        Assert.InRange(admittedBounds.Y - originalBounds.Y, 25.999, 26.001);
    }

    [AvaloniaFact]
    public void Escape_and_source_token_changes_cancel_unfinished_node_moves()
    {
        using var host = new Mounted();
        var source = host.Graph.Serialize();
        foreach (var cancellation in new[] { "escape", "baseline", "reopened-session" })
        {
            var start = host.NodePoint(host.Position); var end = start + new Vector(30, 20);
            host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end);
            Assert.Empty(host.Requests.OfType<GamesGraphMoveRequest>());
            if (cancellation == "escape") host.Key(Key.Escape);
            else if (cancellation == "baseline") host.Rebind(host.Graph, host.Token with { BaselineSha = "changed-disk-baseline" });
            else host.Rebind(host.Graph, host.Token with { SourceSession = host.Token.SourceSession + 1 });
            host.Window.MouseUp(end, MouseButton.Left);
            Assert.Empty(host.Requests.OfType<GamesGraphMoveRequest>());
        }
        Assert.Equal(source, host.Graph.Serialize());
    }

    [AvaloniaFact]
    public void Connection_gesture_carries_exact_endpoints_and_leaves_validation_to_the_core()
    {
        using var host = new Mounted();
        var source = host.Graph.Serialize();
        host.Click(host.PortPoint(host.Number, "value", true));
        host.Canvas.SetGraph(host.Graph, host.Token with { }, host.Canvas.Selection);
        Assert.Empty(host.Requests.OfType<GamesGraphConnectRequest>());
        host.Click(host.PortPoint(host.Position, "x", false));
        var connect = Assert.Single(host.Requests.OfType<GamesGraphConnectRequest>());
        Assert.Equal(host.Token, connect.Token);
        Assert.Equal((host.Number, "value", host.Position, "x"),
            (connect.FromNodeId, connect.FromPort, connect.ToNodeId, connect.ToPort));
        Assert.Equal(source, host.Graph.Serialize());
        Assert.Equal(source, host.Canvas.Graph!.Serialize());

        host.Requests.Clear();
        host.Click(host.PortPoint(host.Number, "value", true));
        host.Click(host.PortPoint(host.Print, "text", false));
        var incompatible = Assert.Single(host.Requests.OfType<GamesGraphConnectRequest>());
        Assert.Throws<InvalidOperationException>(() => host.Graph.Connect(new(Guid.NewGuid(), incompatible.FromNodeId,
            incompatible.FromPort, incompatible.ToNodeId, incompatible.ToPort), host.Graph.Graph.Revision));
        Assert.Equal(source, host.Graph.Serialize());
    }

    [AvaloniaFact]
    public void Escape_and_source_changes_cancel_pending_port_connections()
    {
        using var host = new Mounted();
        host.Click(host.PortPoint(host.Text, "value", true));
        host.Key(Key.Escape);
        host.Click(host.PortPoint(host.Print, "text", false));
        Assert.Empty(host.Requests.OfType<GamesGraphConnectRequest>());
        host.Click(host.PortPoint(host.Text, "value", true));
        host.Rebind(host.Graph, host.Token with { SourceSha = "different-current-source" });
        host.Click(host.PortPoint(host.Print, "text", false));
        Assert.Empty(host.Requests.OfType<GamesGraphConnectRequest>());
    }

    [AvaloniaFact]
    public void A_document_switch_during_synchronous_selection_cannot_begin_a_stale_drag()
    {
        using var host = new Mounted();
        host.Canvas.Requested += request =>
        {
            if (request is GamesGraphSelectRequest)
                host.Rebind(host.Graph, host.Token with { ProjectRoot = "/different/project", SourceRevision = 1 });
        };
        var start = host.NodePoint(host.Position); var end = start + new Vector(40, 20);
        host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end); host.Window.MouseUp(end, MouseButton.Left);
        Assert.Empty(host.Requests.OfType<GamesGraphMoveRequest>());
    }

    [AvaloniaFact]
    public void Existing_curve_is_selectable_and_delete_is_only_a_captured_owner_request()
    {
        using var host = new Mounted();
        var original = host.Graph.Serialize();
        Assert.True(host.Canvas.TryGetConnectionScreenPoint(host.Edge, 0.5, out var middle));
        host.Click(host.ToWindow(middle));
        Assert.Equal(new GamesGraphSelection(ConnectionId: host.Edge), host.Canvas.Selection);
        Assert.Contains("connection from OnReady.next to SetPosition2D.in", AutomationProperties.GetName(host.Canvas));
        host.Key(Key.Delete);
        var deletion = Assert.Single(host.Requests.OfType<GamesGraphDeleteRequest>());
        Assert.Equal(host.Token, deletion.Token); Assert.Equal(host.Canvas.Selection, deletion.Selection);
        Assert.Equal(original, host.Graph.Serialize());
        Assert.Equal(original, host.Canvas.Graph!.Serialize());
    }

    [AvaloniaFact]
    public void Keyboard_selects_nodes_and_edges_and_nudges_by_graph_units()
    {
        using var host = new Mounted();
        Assert.True(host.Canvas.Focus());
        host.Key(Key.Home); Assert.Equal(host.Ready, host.Canvas.Selection.NodeId);
        host.Key(Key.Right); Assert.Equal(host.Position, host.Canvas.Selection.NodeId);
        host.Key(Key.Right, RawInputModifiers.Shift);
        var move = Assert.Single(host.Requests.OfType<GamesGraphMoveRequest>());
        Assert.Equal(host.Position, move.NodeId); Assert.Equal(361, move.X); Assert.Equal(30, move.Y);
        host.Key(Key.End); Assert.Equal(host.Edge, host.Canvas.Selection.ConnectionId);
        host.Key(Key.Left); Assert.Equal(host.Print, host.Canvas.Selection.NodeId);
    }

    [AvaloniaFact]
    public void Pan_and_fit_only_change_the_view_and_never_propose_source_edits()
    {
        using var host = new Mounted();
        var before = host.Graph.Serialize(); var bounds = host.Bounds(host.Position);
        var start = new Point(500, 500); var end = start + new Vector(37, 23);
        host.Window.MouseDown(start, MouseButton.Middle); host.Window.MouseMove(end); host.Window.MouseUp(end, MouseButton.Middle);
        var moved = host.Bounds(host.Position);
        Assert.InRange(moved.X - bounds.X, 36.999, 37.001); Assert.InRange(moved.Y - bounds.Y, 22.999, 23.001);
        host.Canvas.FitGraph();
        Assert.Equal(bounds, host.Bounds(host.Position));
        Assert.Empty(host.Requests); Assert.Equal(before, host.Graph.Serialize());
    }

    [AvaloniaFact]
    public void Nonfinite_authored_layouts_fail_without_partial_hit_targets()
    {
        using var host = new Mounted();
        foreach (var x in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var invalid = host.Graph with
            { States = host.Graph.States.Select(state => state.NodeID == host.Position ? state with { X = x } : state).ToArray() };
            host.Canvas.SetGraph(invalid, host.Token, new(NodeId: host.Position));
            Assert.Null(host.Canvas.Graph); Assert.Null(host.Canvas.Token);
            Assert.False(host.Canvas.TryGetNodeScreenBounds(host.Ready, out _));
            Assert.Contains("Graph not displayed", AutomationProperties.GetName(host.Canvas));
        }
        Assert.Empty(host.Requests);
    }

    [AvaloniaFact]
    public void A_large_graph_with_far_coordinates_is_retained_and_offscreen_cards_are_culled()
    {
        using var host = new Mounted();
        var ids = Enumerable.Range(0, 600).Select(_ => Guid.NewGuid()).ToArray();
        var large = GamesGameplayGraph.Create(Guid.NewGuid());
        large = large with
        {
            Graph = large.Graph with { Nodes = ids.Select(id => new GamesGraphNode(id, GamesGameplayGraph.Number)).ToArray() },
            States = ids.Select((id, index) => new GamesGameplayNodeState(id, 2_000_000 + 300 * index, 0, Number: 1)).ToArray()
        };
        host.Rebind(large, host.Token with { GraphId = large.Graph.GraphID, GraphRevision = large.Graph.Revision });
        host.Canvas.FitGraph();
        Assert.Equal(600, host.Canvas.Graph!.Graph.Nodes.Count);
        Assert.Equal(large.Serialize(), host.Canvas.Graph.Serialize());
        Assert.Null(host.Canvas.ViewNotice);
        Assert.True(host.Canvas.Focus()); host.Key(Key.Home); host.Key(Key.F);
        Assert.True(host.Canvas.TryGetNodeScreenBounds(ids[0], out _));
        Assert.False(host.Canvas.TryGetNodeScreenBounds(ids[^1], out _));
        var start = host.NodePoint(ids[0]); var end = start + new Vector(23, 17);
        host.Window.MouseDown(start, MouseButton.Left); host.Window.MouseMove(end); host.Window.MouseUp(end, MouseButton.Left);
        var move = Assert.Single(host.Requests.OfType<GamesGraphMoveRequest>());
        Assert.Equal(ids[0], move.NodeId); Assert.Equal(2_000_023, move.X); Assert.Equal(17, move.Y);
        Assert.Equal(large.Serialize(), host.Canvas.Graph.Serialize());
    }

    [AvaloniaFact]
    public void Unrepresentable_full_extent_keeps_every_node_and_can_frame_each_finite_endpoint()
    {
        using var host = new Mounted();
        var left = Guid.NewGuid(); var right = Guid.NewGuid();
        var extreme = GamesGameplayGraph.Create(Guid.NewGuid());
        extreme = extreme.AddNode(new(left, GamesGameplayGraph.Number), new(left, -double.MaxValue, 0, Number: 1), extreme.Graph.Revision);
        extreme = extreme.AddNode(new(right, GamesGameplayGraph.Number), new(right, double.MaxValue, 0, Number: 2), extreme.Graph.Revision);
        host.Rebind(extreme, host.Token with { GraphId = extreme.Graph.GraphID, GraphRevision = extreme.Graph.Revision });
        host.Canvas.FitGraph();
        Assert.Equal(extreme.Serialize(), host.Canvas.Graph!.Serialize());
        Assert.Contains("native renderer cannot represent", host.Canvas.ViewNotice);
        Assert.True(host.Canvas.Focus()); host.Key(Key.Home); host.Key(Key.F);
        var local = host.Bounds(left);
        Assert.True(float.IsFinite((float)local.X)); Assert.True(float.IsFinite((float)local.Right));
        Assert.Null(host.Canvas.ViewNotice);
        Assert.False(host.Canvas.TryGetNodeScreenBounds(right, out _));
        host.Key(Key.Right); // Keyboard navigation frames an otherwise offscreen node.
        Assert.Equal(right, host.Canvas.Selection.NodeId);
        Assert.True(host.Canvas.TryGetNodeScreenBounds(right, out _));
        Assert.False(host.Canvas.TryGetNodeScreenBounds(left, out _));
        host.Key(Key.Right, RawInputModifiers.Shift); // +1 cannot change double.MaxValue: no invented edit.
        Assert.Empty(host.Requests.OfType<GamesGraphMoveRequest>());
        Assert.Equal(extreme.Serialize(), host.Canvas.Graph.Serialize());
    }
}
