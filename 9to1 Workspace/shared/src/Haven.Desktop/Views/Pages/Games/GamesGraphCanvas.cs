using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Haven.Core.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed record GamesGraphGestureToken(string ProjectRoot, string RelativePath, long SourceRevision,
    string SourceSha, string BaselineSha, Guid GraphId, int GraphRevision, long SourceSession = 0);
internal sealed record GamesGraphSelection(Guid? NodeId = null, Guid? ConnectionId = null);
internal abstract record GamesGraphCanvasRequest(GamesGraphGestureToken Token);
internal sealed record GamesGraphSelectRequest(GamesGraphGestureToken Token, GamesGraphSelection Selection)
    : GamesGraphCanvasRequest(Token);
internal sealed record GamesGraphMoveRequest(GamesGraphGestureToken Token, Guid NodeId, double X, double Y)
    : GamesGraphCanvasRequest(Token);
internal sealed record GamesGraphConnectRequest(GamesGraphGestureToken Token, Guid FromNodeId, string FromPort,
    Guid ToNodeId, string ToPort) : GamesGraphCanvasRequest(Token);
internal sealed record GamesGraphDeleteRequest(GamesGraphGestureToken Token, GamesGraphSelection Selection)
    : GamesGraphCanvasRequest(Token);

/// <summary>
/// Native presentation and gestures for the canonical Gameplay graph. The page owns all edits,
/// admission and persistence; this control never changes a graph, compiles it or touches a file.
/// Every proposal carries the source token captured when its gesture began.
/// </summary>
internal sealed class GamesGraphCanvas : Control
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<GamesGraphCanvas, IBrush?>(nameof(Background));
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    private const double NodeWidth = 236;
    private const double HeaderHeight = 34;
    private const double RowHeight = 26;

    // Display metadata only. GamesGameplayGraph.Connect remains the sole port/type/cycle authority.
    private enum PortKind { Flow, Number, Text }
    private sealed record Port(string Name, PortKind Kind);
    private sealed record Card(GamesGraphNode Node, GamesGameplayNodeState State, Port[] Inputs, Port[] Outputs)
    {
        internal double Height => HeaderHeight + Math.Max(Inputs.Length, Outputs.Length) * RowHeight + 14 +
            (Node.TypeName is GamesGameplayGraph.Number or GamesGameplayGraph.Text ? 30 : 0);
    }
    private sealed record PortHit(Guid NodeId, Port Port, bool Output);
    private sealed record PendingConnection(GamesGraphGestureToken Token, Guid NodeId, string Port);
    private enum DragKind { None, Pan, Node }

    private GamesGameplayGraph? _graph;
    private GamesGameplayGraph? _suppliedGraph;
    private GamesGraphGestureToken? _token;
    private GamesGraphSelection _selection = new();
    private Card[] _cards = [];
    private Card[] _cardsByX = [];
    private Dictionary<Guid, Card> _byId = [];
    private GamesGraphConnection[] _connections = [];
    private string? _admissionNotice;
    private string? _gestureNotice;
    private string? _viewNotice;
    private string? _geometryNotice;
    private bool _needsFit = true;
    private double _zoom = 1;
    private Point _viewOrigin;
    private Vector _pan;
    private DragKind _drag;
    private IPointer? _pointer;
    private GamesGraphGestureToken? _dragToken;
    private Guid _dragNodeId;
    private Point _dragStart;
    private Point _dragPosition;
    private Vector _dragPan;
    private Point? _previewPosition;
    private PendingConnection? _pendingConnection;
    private Point _lastPointer;

    public GamesGraphCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        MinHeight = 320;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        AutomationProperties.SetHelpText(this,
            "Gameplay graph. Click a node or connection to select it. Drag a node to propose its layout. " +
            "Click an output port and then an input port to propose a connection. " +
            "Arrow keys select nodes and then connections; Home and End select the first and last item. " +
            "Shift and arrows nudge a selected node. Delete proposes removing the selection. " +
            "Escape cancels a gesture. Middle or right drag pans; wheel or plus and minus zoom. " +
            "F frames a selected node, or fits the graph if no node is selected. " +
            "Changes update a draft and require the page's Save action.");
        UpdateAccessibleName();
    }

    public event Action<GamesGraphCanvasRequest>? Requested;
    public GamesGameplayGraph? Graph => _graph;
    public GamesGraphGestureToken? Token => _token;
    public GamesGraphSelection Selection => _selection;
    public string? ViewNotice => _viewNotice ?? _geometryNotice;

    public void SetGraph(GamesGameplayGraph? graph, GamesGraphGestureToken? token, GamesGraphSelection selection)
    {
        if (graph is not null && ReferenceEquals(graph, _suppliedGraph) && Equals(token, _token))
        {
            _selection = NormalizeSelection(selection);
            UpdateAccessibleName(); InvalidateVisual(); return;
        }
        var oldToken = _token;
        var wasEmpty = _cards.Length == 0;
        if (!Equals(oldToken, token)) CancelGestures();
        _admissionNotice = null; _geometryNotice = null;
        try
        {
            if (graph is null)
            {
                ClearGraph();
            }
            else
            {
                // Persistence/source admission belongs to the workspace. The canonical model
                // validates finite layout values; this view imposes no graph-size or coordinate quota.
                var captured = graph.Capture();
                if (token is null || token.GraphId != captured.Graph.GraphID || token.GraphRevision != captured.Graph.Revision)
                    throw new InvalidDataException("The graph and its source identity do not match.");
                var states = captured.States.ToDictionary(state => state.NodeID);
                _cards = captured.Graph.Nodes.Select(node => MakeCard(node, states[node.NodeID])).ToArray();
                _cardsByX = _cards.OrderBy(card => card.State.X).ToArray();
                _byId = _cards.ToDictionary(card => card.Node.NodeID);
                _connections = captured.Graph.Connections.ToArray();
                _graph = captured;
                _suppliedGraph = graph;
                _token = token;
                _selection = NormalizeSelection(selection);
                if (_drag == DragKind.Node && !_byId.ContainsKey(_dragNodeId)) CancelGestures();
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            ClearGraph();
            _admissionNotice = "Graph not displayed: " + exception.Message;
        }
        if (oldToken?.ProjectRoot != _token?.ProjectRoot || oldToken?.RelativePath != _token?.RelativePath ||
            oldToken?.GraphId != _token?.GraphId || wasEmpty && _cards.Length > 0)
        {
            _needsFit = true; _viewNotice = null; _zoom = 1; _pan = default;
            _viewOrigin = _cards.Length == 0 ? default : new(_cards[0].State.X, _cards[0].State.Y);
        }
        UpdateAccessibleName();
        InvalidateVisual();
    }

    private void ClearGraph()
    {
        CancelGestures();
        _graph = null; _suppliedGraph = null; _token = null; _cards = []; _cardsByX = []; _byId = [];
        _connections = []; _selection = new(); _viewNotice = null; _geometryNotice = null;
    }

    private static Card MakeCard(GamesGraphNode node, GamesGameplayNodeState state) => node.TypeName switch
    {
        GamesGameplayGraph.OnReady => new(node, state, [], [new("next", PortKind.Flow)]),
        GamesGameplayGraph.Number => new(node, state, [], [new("value", PortKind.Number)]),
        GamesGameplayGraph.Text => new(node, state, [], [new("value", PortKind.Text)]),
        GamesGameplayGraph.SetPosition2D => new(node, state,
            [new("in", PortKind.Flow), new("x", PortKind.Number), new("y", PortKind.Number)], [new("next", PortKind.Flow)]),
        GamesGameplayGraph.PrintText => new(node, state,
            [new("in", PortKind.Flow), new("text", PortKind.Text)], [new("next", PortKind.Flow)]),
        _ => throw new InvalidDataException("This Gameplay node has no supported canvas presentation.")
    };

    private static bool ValidPosition(double x, double y) => double.IsFinite(x) && double.IsFinite(y);
    private static bool Finite(Point point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
    private static double Distance(Point first, Point second)
    {
        var x = Math.Abs(first.X - second.X); var y = Math.Abs(first.Y - second.Y);
        var largest = Math.Max(x, y);
        if (largest == 0 || !double.IsFinite(largest)) return largest;
        // Scaling avoids overflowing intermediate squares for representable finite distances.
        var ratio = Math.Min(x, y) / largest;
        return largest * Math.Sqrt(1 + ratio * ratio);
    }
    private static bool NativePoint(Point point) => float.IsFinite((float)point.X) && float.IsFinite((float)point.Y);
    // Avalonia's native renderer uses single-precision geometry. These are representability
    // checks on a drawing transform, not limits on authored graph positions or node count.
    private static bool RepresentableScale(double scale) => double.IsFinite(scale) && scale > 0 &&
        float.IsFinite((float)(NodeWidth * scale)) && (float)(RowHeight * scale) > 0;
    private Rect DrawingArea => new(10, 34, Math.Max(0, Bounds.Width - 20), Math.Max(0, Bounds.Height - 68));
    private static double ScaledDifference(double value, double origin, double scale)
    {
        var difference = value - origin;
        return double.IsFinite(difference) ? difference * scale : value * scale - origin * scale;
    }
    private Point ToScreen(Point point) => new(DrawingArea.Center.X + _pan.X + ScaledDifference(point.X, _viewOrigin.X, _zoom),
        DrawingArea.Center.Y + _pan.Y + ScaledDifference(point.Y, _viewOrigin.Y, _zoom));
    private Point ToGraph(Point point) => new(_viewOrigin.X + (point.X - DrawingArea.Center.X - _pan.X) / _zoom,
        _viewOrigin.Y + (point.Y - DrawingArea.Center.Y - _pan.Y) / _zoom);
    private Point Position(Card card) => _drag == DragKind.Node && card.Node.NodeID == _dragNodeId &&
        _previewPosition is { } preview ? preview : new(card.State.X, card.State.Y);
    private Rect CardBounds(Card card) => new(ToScreen(Position(card)), new Size(NodeWidth * _zoom, card.Height * _zoom));
    private Point PortPoint(Card card, int index, bool output) => ToScreen(Position(card)) +
        new Vector((output ? NodeWidth : 0) * _zoom, (HeaderHeight + 13 + index * RowHeight) * _zoom);
    private bool VisibleBounds(Card card, out Rect bounds)
    {
        var position = ToScreen(Position(card));
        if (Finite(position))
        {
            bounds = new(position, new Size(NodeWidth * _zoom, card.Height * _zoom));
            if (Overlaps(bounds.Inflate(12), DrawingArea) && NativePoint(bounds.TopLeft) && NativePoint(bounds.BottomRight)) return true;
        }
        bounds = default; return false;
    }

    private IEnumerable<Card> VisibleCards()
    {
        if (_cardsByX.Length == 0) yield break;
        var area = DrawingArea.Inflate(12);
        var left = ToGraph(area.TopLeft).X - NodeWidth;
        var right = ToGraph(area.BottomRight).X;
        var low = 0; var high = _cardsByX.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_cardsByX[middle].State.X < left) low = middle + 1;
            else high = middle;
        }
        for (var index = low; index < _cardsByX.Length && _cardsByX[index].State.X <= right; index++)
        {
            var card = _cardsByX[index];
            if (card.Node.NodeID != _dragNodeId && VisibleBounds(card, out _)) yield return card;
        }
        if (_drag == DragKind.Node && _byId.TryGetValue(_dragNodeId, out var dragged) && VisibleBounds(dragged, out _)) yield return dragged;
    }

    public void FitGraph()
    {
        CancelGestures();
        _needsFit = true;
        PrepareView();
        _geometryNotice = null;
        UpdateAccessibleName();
        InvalidateVisual();
    }

    private void PrepareView()
    {
        if (!_needsFit || DrawingArea.Width < 1 || DrawingArea.Height < 1) return;
        _needsFit = false;
        if (_cards.Length == 0) { _zoom = 1; _viewOrigin = default; _pan = default; _viewNotice = null; return; }
        var left = _cards.Min(card => card.State.X); var top = _cards.Min(card => card.State.Y);
        var right = _cards.Max(card => card.State.X); var bottom = _cards.Max(card => card.State.Y);
        var tallest = _cards.Max(card => card.Height);
        var area = DrawingArea;
        // Half-spans and half-sums avoid overflowing when finite authored coordinates straddle zero.
        var scale = Math.Min(1, Math.Min(Math.Max(1, area.Width - 64) / 2 / (right / 2 - left / 2 + NodeWidth / 2),
            Math.Max(1, area.Height - 64) / 2 / (bottom / 2 - top / 2 + tallest / 2)));
        if (!RepresentableScale(scale))
        {
            _viewNotice = "The complete graph needs a scale the native renderer cannot represent. Select a node and press F to frame it.";
            return; // Retain both the full graph and the last usable local view.
        }
        var origin = new Point(left / 2 + right / 2, top / 2 + bottom / 2);
        var minX = ScaledDifference(left, origin.X, scale);
        var maxX = ScaledDifference(right, origin.X, scale) + NodeWidth * scale;
        var minY = ScaledDifference(top, origin.Y, scale);
        var maxY = _cards.Max(card => ScaledDifference(card.State.Y, origin.Y, scale) + card.Height * scale);
        var pan = new Vector(-(minX / 2 + maxX / 2), -(minY / 2 + maxY / 2));
        if (!Finite(origin) || !double.IsFinite(pan.X) || !double.IsFinite(pan.Y))
        { _viewNotice = "The complete graph cannot be framed with a finite drawing transform. Select a node and press F."; return; }
        _zoom = scale; _viewOrigin = origin; _pan = pan; _viewNotice = null;
    }

    private void FrameNode(Card card)
    {
        CancelGestures(); _needsFit = false; _zoom = 1; _viewOrigin = new(card.State.X, card.State.Y);
        _pan = new(-NodeWidth / 2, -card.Height / 2); _viewNotice = null;
        UpdateAccessibleName(); InvalidateVisual();
    }

    // Geometry queried by native/headless interaction qualification; the same geometry is drawn and hit-tested.
    internal bool TryGetNodeScreenBounds(Guid nodeId, out Rect bounds)
    {
        PrepareView();
        if (_byId.TryGetValue(nodeId, out var card) && VisibleBounds(card, out bounds)) return true;
        bounds = default; return false;
    }
    internal bool TryGetPortScreenPoint(Guid nodeId, string port, bool output, out Point point)
    {
        PrepareView();
        if (_byId.TryGetValue(nodeId, out var card))
        {
            var index = Array.FindIndex(output ? card.Outputs : card.Inputs, candidate => candidate.Name == port);
            if (index >= 0)
            {
                point = PortPoint(card, index, output);
                if (NativePoint(point) && DrawingArea.Contains(point)) return true;
            }
        }
        point = default; return false;
    }
    internal bool TryGetConnectionScreenPoint(Guid connectionId, double progress, out Point point)
    {
        PrepareView();
        var edge = _connections.FirstOrDefault(connection => connection.ConnectionID == connectionId);
        if (edge is not null && double.IsFinite(progress) && progress is >= 0 and <= 1 && EdgePoints(edge, out var start, out var end) &&
            CurveMayBeVisible(start, end, DrawingArea))
        {
            point = CurvePoint(start, end, progress);
            if (NativePoint(point) && DrawingArea.Contains(point)) return true;
        }
        point = default; return false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BackgroundProperty) InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        PrepareView();
        _geometryNotice = null;
        var light = ActualThemeVariant == ThemeVariant.Light;
        var ink = Brush("CuiTextBrush", light ? Brushes.Black : Brushes.White);
        var background = Background ?? Brush("CuiWorkspaceBrush", light ? Brushes.White : new SolidColorBrush(Color.FromRgb(24, 24, 28)));
        var panel = Brush("CuiPanelBrush", background);
        var border = Brush("CuiBorderBrush", Brush("CuiTextSoftBrush", ink));
        var soft = Brush("CuiTextSoftBrush", ink);
        var accent = Brush("CuiFocusBrush", Brush("CuiAccentPrimaryBrush", ink));
        using var clip = context.PushClip(new Rect(Bounds.Size));
        context.DrawRectangle(background, null, new Rect(Bounds.Size));
        DrawText(context, "Gameplay · " + _cards.Length + " nodes · " + _connections.Length + " connections",
            new(14, 10), ink, 13, Math.Max(0, Bounds.Width - 28));
        var area = DrawingArea;
        using (context.PushClip(area))
        {
            DrawGrid(context, border);
            foreach (var edge in _connections)
                if (EdgePoints(edge, out var start, out var end))
                    DrawCurve(context, start, end, new Pen(_selection.ConnectionId == edge.ConnectionID ? accent : soft,
                        _selection.ConnectionId == edge.ConnectionID ? 3 : 1.6));
            if (_pendingConnection is { } pending && TryGetPortScreenPoint(pending.NodeId, pending.Port, true, out var source))
                DrawCurve(context, source, _lastPointer, new Pen(accent, 2));
            foreach (var card in PaintOrder()) DrawCard(context, card, panel, ink, soft, border, accent);
            if (_cards.Length == 0)
                DrawText(context, _admissionNotice ?? (_graph is null ? "Open or create a Gameplay graph." : "Add a node from the palette."),
                    new(area.X + 20, area.Center.Y), ink, 14, Math.Max(1, area.Width - 40));
        }
        context.DrawRectangle(null, new Pen(IsFocused ? accent : border, IsFocused ? 2 : 1), area);
        var hint = _gestureNotice ?? ViewNotice ?? (_pendingConnection is not null ? "Choose an input port · Escape: cancel" :
            "Drag nodes · Output → input: connect · Wheel: zoom · Middle drag: pan · F: fit");
        if (_zoom < 0.4 && _cards.Length > 0 && _gestureNotice is null && ViewNotice is null && _pendingConnection is null)
            hint = "Zoom in to read ports · F: fit · Arrows: select nodes and connections";
        DrawText(context, hint, new(14, Math.Max(0, Bounds.Height - 24)), soft, 11, Math.Max(0, Bounds.Width - 28));
    }

    private IEnumerable<Card> PaintOrder()
    {
        foreach (var card in VisibleCards()) if (card.Node.NodeID != _selection.NodeId) yield return card;
        if (_selection.NodeId is { } id && _byId.TryGetValue(id, out var selected) && VisibleBounds(selected, out _)) yield return selected;
    }

    private void DrawGrid(DrawingContext context, IBrush brush)
    {
        var area = DrawingArea;
        var step = Math.Pow(2, Math.Ceiling(Math.Log2(32 / _zoom))) * _zoom;
        using var opacity = context.PushOpacity(0.18);
        var pen = new Pen(brush, 1);
        var offsetX = ((_pan.X % step) + step) % step;
        var offsetY = ((_pan.Y % step) + step) % step;
        for (var x = area.X + offsetX; x < area.Right; x += step) context.DrawLine(pen, new(x, area.Top), new(x, area.Bottom));
        for (var y = area.Y + offsetY; y < area.Bottom; y += step) context.DrawLine(pen, new(area.Left, y), new(area.Right, y));
    }

    private void DrawCard(DrawingContext context, Card card, IBrush panel, IBrush ink, IBrush soft, IBrush border, IBrush accent)
    {
        var bounds = CardBounds(card);
        if (!Overlaps(bounds.Inflate(12), DrawingArea)) return;
        var selected = _selection.NodeId == card.Node.NodeID;
        context.DrawRectangle(panel, new Pen(selected ? accent : border, selected ? 2 : 1), bounds, 6, 6);
        if (_zoom >= 0.4)
        {
            using (context.PushClip(bounds.Deflate(2)))
            {
                var titleSize = Math.Clamp(13 * _zoom, 11, 20);
                DrawText(context, card.Node.TypeName, bounds.Position + new Vector(12 * _zoom, 8 * _zoom), ink,
                    titleSize, bounds.Width - 24 * _zoom);
                var y = bounds.Y + HeaderHeight * _zoom;
                context.DrawLine(new Pen(border, 1), new(bounds.X + 1, y), new(bounds.Right - 1, y));
                for (var index = 0; index < card.Inputs.Length; index++)
                {
                    var port = card.Inputs[index]; var point = PortPoint(card, index, false);
                    DrawText(context, PortLabel(port), point + new Vector(12 * _zoom, -8 * _zoom), soft,
                        Math.Clamp(11 * _zoom, 10, 16), 112 * _zoom);
                }
                for (var index = 0; index < card.Outputs.Length; index++)
                {
                    var port = card.Outputs[index]; var point = PortPoint(card, index, true);
                    DrawText(context, PortLabel(port), point + new Vector(-114 * _zoom, -8 * _zoom), soft,
                        Math.Clamp(11 * _zoom, 10, 16), 102 * _zoom, TextAlignment.Right);
                }
                if (card.Node.TypeName is GamesGameplayGraph.Number or GamesGameplayGraph.Text)
                {
                    var literal = card.Node.TypeName == GamesGameplayGraph.Number
                        ? card.State.Number!.Value.ToString("G", CultureInfo.InvariantCulture)
                        : "\"" + DisplayText(card.State.Text ?? "", 96) + "\"";
                    DrawText(context, literal, new(bounds.X + 12 * _zoom, bounds.Bottom - 32 * _zoom), ink,
                        Math.Clamp(12 * _zoom, 11, 18), bounds.Width - 24 * _zoom);
                }
            }
        }
        for (var index = 0; index < card.Inputs.Length; index++)
            DrawPort(context, PortPoint(card, index, false), card.Inputs[index].Kind, panel, accent, false);
        for (var index = 0; index < card.Outputs.Length; index++)
            DrawPort(context, PortPoint(card, index, true), card.Outputs[index].Kind, panel, accent,
                _pendingConnection is { } pending && pending.NodeId == card.Node.NodeID && pending.Port == card.Outputs[index].Name);
    }

    private void DrawPort(DrawingContext context, Point point, PortKind kind, IBrush panel, IBrush accent, bool pending)
    {
        var radius = Math.Clamp(5 * _zoom, 2, 7);
        var pen = new Pen(accent, pending ? 3 : 1.5);
        var fill = pending ? accent : panel;
        if (kind == PortKind.Number) context.DrawEllipse(fill, pen, point, radius, radius);
        else if (kind == PortKind.Text)
            context.DrawRectangle(fill, pen, new Rect(point.X - radius, point.Y - radius, radius * 2, radius * 2), 1, 1);
        else
        {
            var shape = new StreamGeometry();
            using (var geometry = shape.Open())
            {
                geometry.BeginFigure(point + new Vector(0, -radius), true);
                geometry.LineTo(point + new Vector(radius, 0));
                geometry.LineTo(point + new Vector(0, radius));
                geometry.LineTo(point + new Vector(-radius, 0));
                geometry.EndFigure(true);
            }
            context.DrawGeometry(fill, pen, shape);
        }
    }

    private static string PortLabel(Port port) => port.Name + " · " + port.Kind.ToString().ToLowerInvariant();
    private IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;
    private static string DisplayText(string text, int length)
    {
        if (text.Length > length)
        {
            // A shortened label must not split an otherwise-valid Unicode surrogate pair.
            if (length > 0 && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length])) length--;
            text = text[..length] + "…";
        }
        return text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }
    private void DrawText(DrawingContext context, string text, Point point, IBrush brush, double size,
        double width, TextAlignment alignment = TextAlignment.Left)
    {
        if (width < 1) return;
        var formatted = new FormattedText(DisplayText(text, 256), CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface(Haven.Desktop.HavenUI.Tokens.HavenUiFont.Resolve("Montserrat", this)), size, brush)
        { MaxTextWidth = width, MaxTextHeight = 28, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = alignment };
        context.DrawText(formatted, point);
    }

    private bool EdgePoints(GamesGraphConnection edge, out Point start, out Point end)
    {
        start = end = default;
        if (!_byId.TryGetValue(edge.FromNodeID, out var from) || !_byId.TryGetValue(edge.ToNodeID, out var to)) return false;
        var output = Array.FindIndex(from.Outputs, port => port.Name == edge.FromPort);
        var input = Array.FindIndex(to.Inputs, port => port.Name == edge.ToPort);
        if (output < 0 || input < 0) return false;
        start = PortPoint(from, output, true); end = PortPoint(to, input, false);
        return true;
    }
    private static double Bend(Point start, Point end) => Math.Clamp(Math.Abs(end.X - start.X) * 0.5, 30, 200);
    private static Point CurvePoint(Point start, Point end, double progress)
    {
        var bend = Bend(start, end);
        var a = 1 - progress; var b = progress;
        return new(a * a * a * start.X + 3 * a * a * b * (start.X + bend) + 3 * a * b * b * (end.X - bend) + b * b * b * end.X,
            a * a * a * start.Y + 3 * a * a * b * start.Y + 3 * a * b * b * end.Y + b * b * b * end.Y);
    }
    private bool CurveMayBeVisible(Point start, Point end, Rect area)
    {
        // The routing handles extend at most 200 screen units. Cull before subtracting
        // extreme endpoints, so two far-offscreen infinities never reach a native path.
        if (Math.Max(start.X, end.X) + 200 < area.Left || Math.Min(start.X, end.X) - 200 > area.Right ||
            Math.Max(start.Y, end.Y) < area.Top || Math.Min(start.Y, end.Y) > area.Bottom) return false;
        if (!NativePoint(start) || !NativePoint(end))
        {
            _geometryNotice = "A connection crosses this view outside native drawing precision. Frame its endpoint or use Fit; the graph is retained.";
            return false;
        }
        return true;
    }
    private void DrawCurve(DrawingContext context, Point start, Point end, Pen pen)
    {
        if (!CurveMayBeVisible(start, end, DrawingArea)) return;
        var segments = VisibleCurveSegments(start, end).ToArray();
        if (segments.Length == 0) return;
        var path = new StreamGeometry();
        using (var geometry = path.Open())
            foreach (var (from, to) in segments)
            {
                geometry.BeginFigure(from, false); geometry.LineTo(to); geometry.EndFigure(false);
            }
        context.DrawGeometry(null, pen, path);
    }

    private IEnumerable<(Point From, Point To)> VisibleCurveSegments(Point start, Point end)
    {
        var bend = Bend(start, end);
        var pending = new Stack<(Point A, Point B, Point C, Point D)>();
        pending.Push((start, start + new Vector(bend, 0), end - new Vector(bend, 0), end));
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var tolerance = 0.5 / scaling; // Approximate only to half a physical pixel, not to a node/work quota.
        var area = DrawingArea;
        while (pending.TryPop(out var part))
        {
            var minX = Math.Min(Math.Min(part.A.X, part.B.X), Math.Min(part.C.X, part.D.X));
            var maxX = Math.Max(Math.Max(part.A.X, part.B.X), Math.Max(part.C.X, part.D.X));
            var minY = Math.Min(Math.Min(part.A.Y, part.B.Y), Math.Min(part.C.Y, part.D.Y));
            var maxY = Math.Max(Math.Max(part.A.Y, part.B.Y), Math.Max(part.C.Y, part.D.Y));
            if (maxX < area.Left || minX > area.Right || maxY < area.Top || minY > area.Bottom) continue;
            var flat = Math.Max(DistanceToLineSquared(part.B, part.A, part.D),
                DistanceToLineSquared(part.C, part.A, part.D)) <= tolerance * tolerance;
            if (!flat)
            {
                static Point Middle(Point a, Point b) => new(a.X / 2 + b.X / 2, a.Y / 2 + b.Y / 2);
                var ab = Middle(part.A, part.B); var bc = Middle(part.B, part.C); var cd = Middle(part.C, part.D);
                var abc = Middle(ab, bc); var bcd = Middle(bc, cd); var middle = Middle(abc, bcd);
                var left = (part.A, ab, abc, middle); var right = (middle, bcd, cd, part.D);
                // Numeric stagnation is the real terminal condition for extreme finite geometry.
                if (!left.Equals(part) && !right.Equals(part))
                { pending.Push(right); pending.Push(left); continue; }
            }
            if (ClipLine(part.A, part.D, area, out var from, out var to)) yield return (from, to);
        }
    }
    private static double DistanceToLineSquared(Point point, Point start, Point end)
    {
        var delta = end - start; var relative = point - start;
        var length = delta.X * delta.X + delta.Y * delta.Y;
        if (length == 0) return relative.X * relative.X + relative.Y * relative.Y;
        var projection = relative.X * delta.X + relative.Y * delta.Y;
        if (projection < 0) return relative.X * relative.X + relative.Y * relative.Y;
        if (projection > length)
        {
            var beyond = point - end;
            return beyond.X * beyond.X + beyond.Y * beyond.Y;
        }
        var cross = relative.X * delta.Y - relative.Y * delta.X;
        return cross * cross / length;
    }
    private static bool ClipLine(Point start, Point end, Rect area, out Point from, out Point to)
    {
        var delta = end - start; var first = 0d; var last = 1d;
        bool Clip(double p, double q)
        {
            if (p == 0) return q >= 0;
            var t = q / p;
            if (p < 0) { if (t > last) return false; first = Math.Max(first, t); }
            else { if (t < first) return false; last = Math.Min(last, t); }
            return true;
        }
        if (!Clip(-delta.X, start.X - area.Left) || !Clip(delta.X, area.Right - start.X) ||
            !Clip(-delta.Y, start.Y - area.Top) || !Clip(delta.Y, area.Bottom - start.Y))
        { from = to = default; return false; }
        Point At(double t) => new(
            Math.Clamp((1 - t) * start.X + t * end.X, area.Left, area.Right),
            Math.Clamp((1 - t) * start.Y + t * end.Y, area.Top, area.Bottom));
        from = At(first); to = At(last);
        return NativePoint(from) && NativePoint(to);
    }
    private static bool Overlaps(Rect a, Rect b) => a.Left <= b.Right && a.Right >= b.Left && a.Top <= b.Bottom && a.Bottom >= b.Top;

    private PortHit? HitPort(Point point)
    {
        foreach (var card in PaintOrder().Reverse())
        {
            PortHit? closest = null;
            var distance = 10d;
            for (var index = 0; index < card.Outputs.Length; index++)
            {
                var candidate = Distance(PortPoint(card, index, true), point);
                if (candidate <= distance) { distance = candidate; closest = new(card.Node.NodeID, card.Outputs[index], true); }
            }
            for (var index = 0; index < card.Inputs.Length; index++)
            {
                var candidate = Distance(PortPoint(card, index, false), point);
                if (candidate <= distance) { distance = candidate; closest = new(card.Node.NodeID, card.Inputs[index], false); }
            }
            if (closest is not null) return closest;
            if (CardBounds(card).Contains(point)) break; // A visible card occludes ports on cards beneath it.
        }
        return null;
    }
    private Card? HitNode(Point point) => PaintOrder().Reverse().FirstOrDefault(card => CardBounds(card).Contains(point));
    private GamesGraphConnection? HitConnection(Point point)
    {
        foreach (var edge in _connections.Reverse())
        {
            if (!EdgePoints(edge, out var start, out var end) || !CurveMayBeVisible(start, end, DrawingArea.Inflate(7))) continue;
            foreach (var (previous, next) in VisibleCurveSegments(start, end))
            {
                var delta = next - previous; var length = delta.X * delta.X + delta.Y * delta.Y;
                var relative = point - previous;
                var fraction = length <= 1e-12 ? 0 : Math.Clamp((relative.X * delta.X + relative.Y * delta.Y) / length, 0, 1);
                if (Distance(point, previous + delta * fraction) <= 7) return edge;
            }
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        if (!DrawingArea.Contains(point) || !Finite(point)) return;
        Focus(); PrepareView(); _lastPointer = point; _gestureNotice = null;
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsMiddleButtonPressed || buttons.IsRightButtonPressed)
        {
            CancelDrag(); _drag = DragKind.Pan; _dragStart = point; _dragPan = _pan;
            _pointer = e.Pointer; e.Pointer.Capture(this);
        }
        else if (buttons.IsLeftButtonPressed && _token is { } token)
        {
            if (HitPort(point) is { } port)
            {
                CancelDrag();
                var pending = _pendingConnection;
                _pendingConnection = null;
                Select(new(NodeId: port.NodeId), token);
                if (Equals(token, _token))
                {
                    if (port.Output) _pendingConnection = new(token, port.NodeId, port.Port.Name);
                    else if (pending is not null && Equals(pending.Token, token))
                        Requested?.Invoke(new GamesGraphConnectRequest(pending.Token, pending.NodeId, pending.Port, port.NodeId, port.Port.Name));
                    else _gestureNotice = "Choose an output port first, then an input port.";
                }
            }
            else if (HitNode(point) is { } card)
            {
                CancelGestures();
                Select(new(NodeId: card.Node.NodeID), token);
                // Select is synchronous, and may switch the document. Never begin a stale drag after it.
                if (Equals(token, _token) && _byId.ContainsKey(card.Node.NodeID))
                {
                    _drag = DragKind.Node; _dragNodeId = card.Node.NodeID; _dragToken = token;
                    _dragStart = point; _dragPosition = new(card.State.X, card.State.Y);
                    _pointer = e.Pointer; e.Pointer.Capture(this);
                }
            }
            else
            {
                var edge = HitConnection(point);
                CancelGestures(); Select(edge is null ? new() : new(ConnectionId: edge.ConnectionID), token);
            }
        }
        e.Handled = true; InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (!Finite(point)) return;
        _lastPointer = point;
        if (_pointer == e.Pointer && _drag != DragKind.None) { UpdateDrag(point); e.Handled = true; }
        if (_pendingConnection is not null || _drag != DragKind.None) InvalidateVisual();
    }
    private void UpdateDrag(Point point)
    {
        var delta = point - _dragStart;
        if (_drag == DragKind.Pan)
        {
            var pan = _dragPan + delta;
            if (double.IsFinite(pan.X) && double.IsFinite(pan.Y)) _pan = pan;
        }
        else if (_drag == DragKind.Node)
        {
            _previewPosition = null;
            if (Distance(point, _dragStart) < 3) { _gestureNotice = null; return; }
            var position = _dragPosition + delta / _zoom;
            if (position == _dragPosition)
                _gestureNotice = "This move is smaller than the representable precision of the authored coordinates.";
            else if (ValidPosition(position.X, position.Y))
            {
                _previewPosition = position;
                _gestureNotice = "Layout preview · Release: update draft · Escape: cancel";
            }
            else _gestureNotice = "This move cannot be represented as finite graph coordinates; no edit will be proposed.";
        }
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        if (Finite(e.GetPosition(this))) UpdateDrag(e.GetPosition(this));
        var request = _drag == DragKind.Node && _previewPosition is { } position && _dragToken is { } token &&
            Equals(token, _token) && position != _dragPosition
            ? new GamesGraphMoveRequest(token, _dragNodeId, position.X, position.Y) : null;
        CancelDrag();
        if (request is not null) Requested?.Invoke(request);
        e.Handled = true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); CancelDrag(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { CancelGestures(); base.OnDetachedFromVisualTree(e); }
    private void CancelDrag()
    {
        var pointer = _pointer;
        _pointer = null; _drag = DragKind.None; _dragToken = null; _previewPosition = null; _dragNodeId = Guid.Empty;
        _gestureNotice = null;
        if (pointer?.Captured == this) pointer.Capture(null);
        InvalidateVisual();
    }
    private void CancelGestures() { CancelDrag(); _pendingConnection = null; }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var point = e.GetPosition(this);
        if (_drag != DragKind.None || !DrawingArea.Contains(point) || !Finite(point) || !double.IsFinite(e.Delta.Y)) return;
        Zoom(Math.Exp(Math.Clamp(e.Delta.Y, -5, 5) * 0.14), point); e.Handled = true;
    }
    private void Zoom(double factor, Point around)
    {
        PrepareView();
        var scale = _zoom * factor;
        var focus = around - DrawingArea.Center;
        var pan = focus - (focus - _pan) * factor;
        if (!RepresentableScale(scale) || !double.IsFinite(pan.X) || !double.IsFinite(pan.Y))
        { _viewNotice = "This zoom cannot be represented by the native renderer. The previous view and full graph are retained."; }
        else { _zoom = scale; _pan = pan; _viewNotice = null; _geometryNotice = null; }
        UpdateAccessibleName();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { CancelGestures(); e.Handled = true; return; }
        if (_drag != DragKind.None || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;
        if (e.Key == Key.F)
        {
            if (_selection.NodeId is { } frameId && _byId.TryGetValue(frameId, out var framed)) FrameNode(framed);
            else FitGraph();
            e.Handled = true; return;
        }
        if (e.Key is Key.Add or Key.OemPlus) { Zoom(1.2, DrawingArea.Center); e.Handled = true; return; }
        if (e.Key is Key.Subtract or Key.OemMinus) { Zoom(1 / 1.2, DrawingArea.Center); e.Handled = true; return; }
        if (_token is not { } token) return;
        if (e.Key is Key.Delete or Key.Back)
        {
            if (_selection.NodeId is not null || _selection.ConnectionId is not null)
            { CancelGestures(); Requested?.Invoke(new GamesGraphDeleteRequest(token, _selection)); e.Handled = true; }
            return;
        }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _selection.NodeId is { } nodeId && _byId.TryGetValue(nodeId, out var card) &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var x = card.State.X + (e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0);
            var y = card.State.Y + (e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0);
            CancelGestures();
            if (ValidPosition(x, y) && (x != card.State.X || y != card.State.Y))
                Requested?.Invoke(new GamesGraphMoveRequest(token, nodeId, x, y));
            else _gestureNotice = "This nudge cannot change the authored coordinates at their current numeric precision.";
            e.Handled = true; return;
        }
        var count = _cards.Length + _connections.Length;
        if (count == 0) return;
        var index = _selection.NodeId is { } selectedNode ? Array.FindIndex(_cards, card => card.Node.NodeID == selectedNode) :
            _selection.ConnectionId is { } selectedEdge ? _cards.Length + Array.FindIndex(_connections, edge => edge.ConnectionID == selectedEdge) : -1;
        index = e.Key switch
        {
            Key.Home => 0, Key.End => count - 1,
            Key.Left or Key.Up => index < 0 ? count - 1 : (index + count - 1) % count,
            _ => (index + 1) % count
        };
        CancelGestures();
        Select(index < _cards.Length ? new(NodeId: _cards[index].Node.NodeID) : new(ConnectionId: _connections[index - _cards.Length].ConnectionID), token);
        if (Equals(token, _token) && _selection.NodeId is { } selected && _byId.TryGetValue(selected, out var selectedCard) &&
            !VisibleBounds(selectedCard, out _)) FrameNode(selectedCard);
        e.Handled = true;
    }

    private GamesGraphSelection NormalizeSelection(GamesGraphSelection selection) =>
        selection.NodeId is { } nodeId && _byId.ContainsKey(nodeId) ? new(NodeId: nodeId) :
        selection.ConnectionId is { } edgeId && _connections.Any(edge => edge.ConnectionID == edgeId) ? new(ConnectionId: edgeId) : new();
    private void Select(GamesGraphSelection selection, GamesGraphGestureToken token)
    {
        if (!Equals(token, _token)) return;
        _selection = NormalizeSelection(selection);
        UpdateAccessibleName(); InvalidateVisual();
        Requested?.Invoke(new GamesGraphSelectRequest(token, _selection));
    }
    private void UpdateAccessibleName()
    {
        var description = _admissionNotice ?? $"Gameplay graph canvas, {_cards.Length} nodes, {_connections.Length} connections";
        if (_selection.NodeId is { } nodeId && _byId.TryGetValue(nodeId, out var card))
            description += $", selected {card.Node.TypeName}, node {Array.IndexOf(_cards, card) + 1} of {_cards.Length}, " +
                "inputs " + (card.Inputs.Length == 0 ? "none" : string.Join(", ", card.Inputs.Select(PortLabel))) +
                ", outputs " + (card.Outputs.Length == 0 ? "none" : string.Join(", ", card.Outputs.Select(PortLabel)));
        else if (_selection.ConnectionId is { } edgeId && _connections.FirstOrDefault(edge => edge.ConnectionID == edgeId) is { } edge)
            description += $", selected connection from {_byId[edge.FromNodeID].Node.TypeName}.{edge.FromPort} to {_byId[edge.ToNodeID].Node.TypeName}.{edge.ToPort}";
        else description += ", no selection";
        if (ViewNotice is { } notice) description += ". " + notice;
        AutomationProperties.SetName(this, description);
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new GraphAutomationPeer(this);
    private sealed class GraphAutomationPeer(GamesGraphCanvas owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(GamesGraphCanvas);
    }
}
