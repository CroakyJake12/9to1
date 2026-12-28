#if !ANDROID
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Haven.CUI.DevTools;

namespace Haven.Desktop.DeveloperTools;

/// <summary>Non-interactive geometry on the authored, clipped guide layer.
/// No text, user screenshot, hit target, or page contents are copied here.</summary>
internal sealed class InspectionGuide : Control
{
    private Rect[] _rectangles = [];
    private Point[] _points = [];
    private IBrush _stroke = Brushes.Transparent;
    internal void Paint(Rect[] rectangles, Point[] polygon, IBrush stroke)
    {
        _rectangles = rectangles;
        _points = polygon;
        _stroke = stroke;
        InvalidateVisual();
    }

    internal void Clear()
    {
        if (_rectangles.Length > 0 || _points.Length > 0) Paint([], [], _stroke);
    }

    public override void Render(DrawingContext context)
    {
        var pen = new Pen(_stroke, 2);
        foreach (var box in _rectangles)
        {
            using (context.PushOpacity(.18)) context.FillRectangle(_stroke, box);
            context.DrawRectangle(null, pen, box);
        }
        for (var index = 1; index < _points.Length; index++) context.DrawLine(pen, _points[index - 1], _points[index]);
        if (_points.Length >= 3)
            using (context.PushOpacity(.56)) context.DrawLine(pen, _points[^1], _points[0]);
    }
}

internal sealed partial class InspectorDock
{
    private readonly List<Point> _lasso = [];
    private IPointer? _pointer;
    private string? _hover;

    private void BindPointers()
    {
        _window.AddHandler(InputElement.PointerMovedEvent, Move, RoutingStrategies.Tunnel);
        _window.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        _window.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel);
        _window.Deactivated += LeaveWindow;
    }

    private void UnbindPointers()
    {
        _window.RemoveHandler(InputElement.PointerMovedEvent, Move);
        _window.RemoveHandler(InputElement.PointerPressedEvent, Press);
        _window.RemoveHandler(InputElement.PointerReleasedEvent, Release);
        _window.Deactivated -= LeaveWindow;
        CancelPicking();
    }

    private void LeaveWindow(object? sender, EventArgs args)
    {
        // Focusing a completed annotation in our other window preserves the note.
        if (_floating == null || _picking || _pointer != null) CancelPicking();
    }

    internal void ChangePickMode(string command)
    {
        if (!Visible || !Current(_generation)) return;
        if (command == "inspect.endPick") CancelPicking();
        else StartPicking(true, command is "inspect.areaMode" or "inspect.rectangleMode", command == "inspect.rectangleMode");
        Update();
    }

    internal bool RectanglePick { get; private set; }

    private void RectangleTo(Point end)
    {
        if (_lasso.Count == 0) return;
        var start = _lasso[0];
        _lasso.Clear();
        _lasso.AddRange([start, new(end.X, start.Y), end, new(start.X, end.Y)]);
    }

    private void StartPicking(bool annotate, bool area, bool rectangle = false)
    {
        _tab = "Inspector";
        _picking = true;
        if (_floating is { IsVisible: true } tool)
        {
            // An owned window otherwise covers the very element being picked.
            tool.Hide();
            _window.Activate();
        }
        Annotating = annotate;
        Area = area;
        RectanglePick = rectangle;
        _hover = null;
        _lasso.Clear();
        _guide.Clear();
        _frameChanged();
        Message(rectangle ? "Drag a rectangle around elements. Esc cancels." : area ? "Draw around the elements you want to change." : "Choose an element on the page. Esc cancels.");
    }

    internal bool CancelPicking()
    {
        if (!_picking && !Annotating && _pointer is null) return false;
        Annotating = _picking = Area = RectanglePick = false;
        ReleasePointer();
        _guide.Clear();
        _hover = null;
        _frameChanged();
        _message = "";
        ReturnFromPick();
        if (Visible) Update();
        return true;
    }

    private void ReleasePointer()
    {
        if (_pointer is { } pointer && ReferenceEquals(pointer.Captured, _window)) pointer.Capture(null);
        _pointer = null;
        _lasso.Clear();
    }

    private bool InspectableGesture(PointerEventArgs args)
    {
        if (!Visible || !_picking || _closing || _target is not { } target ||
            args.Source is not Control source || !Attached(target, source)) return false;
        return Current(_generation) && new Rect(target.Root.Bounds.Size).Contains(args.GetPosition(target.Root));
    }

    private void Press(object? sender, PointerPressedEventArgs args)
    {
        if (_operationCount > 0 || _pointer != null || !InspectableGesture(args) || !args.GetCurrentPoint(_window).Properties.IsLeftButtonPressed) return;
        args.Handled = true;
        _pointer = args.Pointer;
        args.Pointer.Capture(_window);
        _lasso.Clear();
        _lasso.Add(args.GetPosition(_target!.Root));
    }

    private void Move(object? sender, PointerEventArgs args)
    {
        if (_target == null || !Visible || !_picking) return;
        if (_pointer != null && ReferenceEquals(args.Pointer, _pointer))
        {
            args.Handled = true;
            if (!Area || !Current(_generation)) return;
            var current = args.GetPosition(_target.Root);
            if (RectanglePick) RectangleTo(current);
            else if (_lasso.Count < 800 && (_lasso.Count == 0 || Math.Abs(current.X - _lasso[^1].X) + Math.Abs(current.Y - _lasso[^1].Y) > 3))
                _lasso.Add(current);
            Highlight([]);
            return;
        }
        if (!InspectableGesture(args))
        {
            if (_hover != null) { _hover = null; _guide.Clear(); }
            return;
        }
        args.Handled = true;
        if (Area) return;
        var match = At(args.GetPosition(_target.Root));
        if (match == _hover) return;
        _hover = match;
        if (match == null) _guide.Clear();
        else Highlight([match]);
    }

    private string? At(Point point) => _nodes.Where(n => CurrentBox(n.Id).Contains(point))
        .OrderByDescending(n => n.Depth).ThenBy(n => CurrentBox(n.Id).Width * CurrentBox(n.Id).Height)
        .FirstOrDefault()?.Id;

    private Rect CurrentBox(string id)
    {
        if (_native != null && _target != null && _nativeById.TryGetValue(id, out var value))
        {
            if (!Attached(_target, value.Element) || value.Element.TransformToVisual(_target.Root) is not { } transform)
                return default;
            return new Rect(value.Element.Bounds.Size).TransformToAABB(transform).Intersect(new Rect(_target.Root.Bounds.Size));
        }
        return _bounds.GetValueOrDefault(id);
    }

    private readonly Dictionary<string, CuiSurfaceNode> _nativeById = [];

    private void PickAt(Point point, bool reveal)
    {
        var key = At(point);
        if (key == null) { Message("No element in this snapshot at that position. Refresh and retry."); return; }
        _filter.Text = "";
        Select(key, true);
        if (reveal) RevealSelected(false);
    }

    private void Release(object? sender, PointerReleasedEventArgs args)
    {
        if (!ReferenceEquals(args.Pointer, _pointer) || _pointer == null) return;
        args.Handled = true;
        try
        {
            if (!_picking || _target is not { } target || !Current(_generation)) return;
            var point = args.GetPosition(target.Root);
            if (!new Rect(target.Root.Bounds.Size).Contains(point)) { Message("Select within the current page."); return; }
            if (RectanglePick && _lasso.Count > 0)
            {
                if (Math.Abs(_lasso[0].X - point.X) < 3 || Math.Abs(_lasso[0].Y - point.Y) < 3)
                { _lasso.Clear(); _guide.Clear(); Message("Drag a wider rectangle to select an area."); return; }
                RectangleTo(point);
            }
            if (Area && _lasso.Count >= 3)
            {
                // Keep the most specific hits. Otherwise a lasso around two labels also
                // selects the page, its wrappers and the app host behind the preview.
                var boxes = _nodes.Select(n => (Node: n, Box: CurrentBox(n.Id)))
                    .Where(hit => hit.Box.Width > 0 && hit.Box.Height > 0).ToArray();
                var matches = boxes.Where(hit => Inside(hit.Box.Center)).Select(hit => hit.Node).ToArray();
                if (matches.Length == 0)
                    matches = boxes.Where(hit => _lasso.Any(p => hit.Box.Contains(p))).Select(hit => hit.Node).ToArray();
                var parents = _nodes.ToDictionary(n => n.Id, n => n.Parent);
                var ancestors = new HashSet<string>(StringComparer.Ordinal);
                foreach (var hit in matches)
                {
                    var parent = hit.Parent;
                    while (parent != null && ancestors.Add(parent)) parent = parents.GetValueOrDefault(parent);
                }
                var leaves = matches.Where(n => !ancestors.Contains(n.Id)).Take(65).ToArray();
                if (leaves.Length > 64) { Message("Select a smaller area with up to 64 elements."); return; }
                if (leaves.Length == 0) { Message("Draw around the centre of an element."); return; }
                Select(leaves[0].Id, false);
                _selected.AddRange(leaves.Skip(1).Select(n => n.Id));
                _filter.Text = "";
                RevealSelected(false);
            }
            else if (target.IsWeb)
            {
                var relative = new Point(point.X / target.Root.Bounds.Width, point.Y / target.Root.Bounds.Height);
                var generation = _generation;
                Observe(RunAsync(async token =>
                {
                    if (!await _authorise(token) || !Current(generation) || !Visible || !_picking) return;
                    await CaptureAsync(token, relative);
                    if (!Current(generation) || !Visible || !_picking) return;
                    if (_web?.HitNodeId is not { } hit)
                    { CancelPicking(); Message("Choose an element in the current document."); return; }
                    _filter.Text = "";
                    _picking = false; _hover = null; _message = "";
                    Select(hit, true);
                    Update();
                    RevealSelected(false);
                    ReturnFromPick();
                    if (Annotating) _note.Focus();
                }));
                return;
            }
            else PickAt(point, true);
            _picking = false;
            _hover = null;
            _lasso.Clear();
            Highlight(_selected);
            _message = "";
            Update();
            ReleasePointer();
            ReturnFromPick();
            if (Annotating) _note.Focus();
        }
        finally { ReleasePointer(); }
    }

    private bool Inside(Point pt)
    {
        var hit = false;
        for (int i = 0, j = _lasso.Count - 1; i < _lasso.Count; j = i++)
        {
            var a = _lasso[i];
            var b = _lasso[j];
            if ((a.Y > pt.Y) != (b.Y > pt.Y) && pt.X < (b.X - a.X) * (pt.Y - a.Y) / (b.Y - a.Y) + a.X)
                hit = !hit;
        }
        return hit;
    }

    private void Highlight(IEnumerable<string> ids)
    {
        if (!Visible || _target?.Root.TransformToVisual(_guide) is not { } transform) return;
        var boxes = ids.Select(CurrentBox).Where(r => r.Width > 0 && r.Height > 0)
            .Select(r => r.TransformToAABB(transform)).ToArray();
        _guide.Paint(boxes, _lasso.Select(p => p.Transform(transform)).ToArray(),
            Ink("CuiAccentPrimaryBrush", Ink("CuiTextBrush", Brushes.Gray)));
    }

    private void PublishAnnotation()
    {
        _buildSelection = MapBuildSelection();
        _view.Set("HasBuild", _buildSelection != null);
        _view.Set("BuildRequest", _buildSelection?.Route is { } model
            ? $"Request change · {model.DisplayName} ({(model.IsLocal ? "local" : model.ProviderId)})"
            : "Review in Build");
        var selected = $"{_selected.Count} element{(_selected.Count == 1 ? "" : "s")} selected";
        if (_buildSelection is { } linked)
        {
            var range = linked.Elements[0].Range;
            selected += $" · {range.RelativePath}:{range.StartLine}:{range.StartColumn}";
        }
        _view.Set("NoteTarget", _picking ? (Area ? "Draw around elements" : "Select an element") : selected);
    }

    private string AnnotationText()
    {
        if (_target == null || _selected.Count == 0 || string.IsNullOrWhiteSpace(_note.Text)) return "";
        var output = new StringBuilder();
        output.AppendLine(_note.Text.Trim()).AppendLine(_target.Caption);
        foreach (var node in _nodes.Where(n => _selected.Contains(n.Id)).Take(64))
            output.AppendLine($"{node.Selector} · {node.Location} · {node.Bounds}");
        return output.ToString();
    }
}
#endif
