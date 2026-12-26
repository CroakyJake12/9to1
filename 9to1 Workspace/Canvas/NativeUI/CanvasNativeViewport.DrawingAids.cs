using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace HavenOS.Apps.Canvas;

public partial class CanvasNativeViewport
{
    /// <summary>Transient document-space instruments for this viewport only.
    /// The overlay is separate from native ink, history and export. Pen input
    /// explicitly asks it for a constrained point during a guided stroke.</summary>
    internal sealed partial class DrawingAids : Control, IDisposable
    {
        private enum Tool { List, Measure, Guide, Colour }
        private enum Drag { None, NewPoint, Start, End, Centre, Angle }
        private readonly CanvasNativeViewport _view;
        private CanvasToolState? _tools;
        private Func<bool>? _isLive;
        private Tool _tool;
        private Drag _drag;
        private IPointer? _pointer;
        private Point _press;
        private Point? _a, _b, _preview;
        private (Point? A, Point? B) _prior;
        private Vector _offset;
        private bool _guidePen, _snap;
        private Color? _sample, _hover;
        private Point? _probe;
        private string _message = "";
        private readonly string[] _fields = ["", "", "", ""];
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        private static readonly string[] Keys = ["AidX", "AidY", "AidX2", "AidY2"];
        private bool Live => _tools is not null && _view.HasCurrentFrame() && _isLive?.Invoke() == true;
        private bool UsingTools => Live && _tools!.Selected == CanvasPrimaryTool.Tools;
        private bool CanDraw => Live && _tools!.Capability(CanvasPrimaryTool.Pen).Available;
        private bool DrawingGuide => _guidePen && _tools?.Selected == CanvasPrimaryTool.Pen;
        private Point? End => _b ?? _preview;
        private string Distance => _a is { } a && End is { } b ? $"{DistanceBetween(a, b):0.##} px" : "Pick two points";
        private Color? DisplayColour => _hover ?? _sample;
        internal event PropertyChangedEventHandler? OptionsChanged;

        internal DrawingAids(CanvasNativeViewport owner)
        {
            _view = owner;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        internal void Attach(CanvasToolState tools, Func<bool> isLive)
        {
            _tools = tools;
            _isLive = isLive;
            tools.Changed += OnTool;
            _view.PointerPressed += Press;
            _view.PointerMoved += Move;
            _view.PointerReleased += Release;
            _view.PointerCaptureLost += Lost;
            _view.PointerExited += Leave;
            _view.SizeChanged += OnSize;
            _view.DetachedFromVisualTree += Detached;
        }

        private void OnSize(object? sender, SizeChangedEventArgs e)
        {
            if ((e.NewSize.Width >= 740) != (e.PreviousSize.Width >= 740)) Changed();
        }

        private void OnTool(object? sender, EventArgs args)
        {
            if (_tools?.Selected is CanvasPrimaryTool.Tools)
            {
                if (_guidePen) _guidePen = false;
                Changed();
            }
            else if (!DrawingGuide && (_tool != Tool.List || _pointer is not null))
                Clear();
        }

        internal bool TryGet(string key, out object? value)
        {
            var index = Array.IndexOf(Keys, key);
            if (index >= 0) { value = _fields[index]; return true; }
            value = key switch
            {
                // Full-width editors have room next to the primary tool row.
                // Embedded/narrow views keep zoom near the top of the page.
                "AidZoomRow" => _view.Bounds.Width >= 740 ? 2 : 1,
                "AidZoomAlignment" => _view.Bounds.Width >= 740 ? "Bottom" : "Top",
                "AidZoomMargin" => _view.Bounds.Width >= 740 ? "0 0 10 17" : "0 10 10 0",
                "AidGuideActive" => DrawingGuide,
                "AidTools" => _tools?.Selected == CanvasPrimaryTool.Tools,
                "AidList" => _tool == Tool.List,
                "AidFields" => _tool != Tool.List && !DrawingGuide,
                "AidPair" => _tool is Tool.Guide or Tool.Measure,
                "AidMeasure" => _tool == Tool.Measure,
                "AidGuide" => _tool == Tool.Guide,
                "AidColour" => _tool == Tool.Colour,
                "AidFirst" => _tool == Tool.Measure ? "Start X" : "X",
                "AidSecond" => _tool == Tool.Measure ? "Start Y" : "Y",
                "AidThird" => _tool == Tool.Guide ? "Angle °" : "End X",
                "AidFourth" => _tool == Tool.Guide ? "Length" : "End Y",
                "AidDistance" => Distance,
                "AidCopy" => CanInvoke("Copy"),
                "AidCanDraw" => CanDraw,
                "AidCanUseColour" => CanDraw && _sample.HasValue,
                "AidCanClear" => _a.HasValue || _sample.HasValue,
                "AidSwatch" => "color:" + (DisplayColour?.ToString() ?? "#00000000"),
                "AidRGBA" => DisplayColour is { } c ? $"RGBA  {c.R}, {c.G}, {c.B}, {c.A}" : "Point at a colour",
                "AidMessage" => _message, "AidMessageVisible" => _message.Length != 0,
                _ => null
            };
            return value is not null;
        }

        internal bool TrySet(string key, object? value)
        {
            var index = Array.IndexOf(Keys, key);
            if (index < 0 || !UsingTools || _tool == Tool.List || value is not string text || text.Length > 30) return false;
            if (_fields[index] != text) _message = "";
            _fields[index] = text;
            return true;
        }

        internal bool CanInvoke(string action) => action == "Remove" ? DrawingGuide && Live :
            UsingTools && action switch
            {
                "Measure" or "Guide" or "Colour" => _tool == Tool.List,
                "Apply" or "Back" => _tool != Tool.List,
                "Clear" => _tool == Tool.Measure && _a.HasValue || _tool == Tool.Colour && _sample.HasValue,
                "Draw" => _tool == Tool.Guide && _a.HasValue && _b.HasValue && CanDraw,
                "Use" => _tool == Tool.Colour && _sample.HasValue && CanDraw,
                "Copy" => _tool == Tool.Measure && _b.HasValue || _tool == Tool.Colour && _sample.HasValue,
                _ => false
            };

        internal async ValueTask InvokeAsync(string action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CanInvoke(action)) return;
            _message = "";
            switch (action)
            {
                case "Measure": _tool = Tool.Measure; break;
                case "Guide":
                    if (!TryFrame(out var frame)) return;
                    var centre = _view.ToDocumentPoint(new(_view.Bounds.Width / 2, _view.Bounds.Height / 2))
                        ?? new Point(frame.X + frame.Width / 2, frame.Y + frame.Height / 2);
                    SetGuide(centre, 0, frame.Width * .62);
                    _tool = Tool.Guide;
                    SyncFields();
                    break;
                case "Colour": _tool = Tool.Colour; break;
                case "Apply": ApplyFields(); return;
                case "Back" or "Remove": Clear(); _view.Focus(); return;
                case "Clear":
                    CancelPointer();
                    _a = _b = _preview = _probe = null;
                    _sample = _hover = null;
                    Array.Fill(_fields, "");
                    break;
                case "Draw":
                    if (!ApplyFields()) return;
                    _guidePen = true;
                    _tools!.Select(CanvasPrimaryTool.Pen);
                    break;
                case "Use":
                    var colour = _sample!.Value;
                    _tools!.SetInkStyle(_tools.InkStyle with { Color = $"#{colour.A:X2}{colour.R:X2}{colour.G:X2}{colour.B:X2}", Opacity = 1 });
                    _tools.Select(CanvasPrimaryTool.Pen);
                    break;
                case "Copy":
                    if (TopLevel.GetTopLevel(_view)?.Clipboard is not { } clipboard)
                    { _message = "The clipboard is unavailable."; break; }
                    var text = _sample is { } c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}" : Distance;
                    try
                    {
                        await _view._originalWork.ObserveOriginalAsync(clipboard.SetTextAsync(text));
                        if (!UsingTools || token.IsCancellationRequested) return;
                        _message = "Copied";
                    }
                    catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException)
                    { _message = "Couldn’t copy the value."; }
                    break;
            }
            Changed();
            _view.Focus();
        }

        internal bool UseKey(Key key)
        {
            if (!UsingTools && !DrawingGuide) return false;
            if (key == Key.Enter && UsingTools && _tool != Tool.List) { ApplyFields(); return true; }
            if (key != Key.Escape) return false;
            if (_pointer is not null) CancelPointer();
            else if (_tool == Tool.Measure && _a is not null && _b is null)
            { _a = _preview = null; Array.Fill(_fields, ""); }
            else if (_tool != Tool.List) Clear();
            else _tools!.Select(CanvasPrimaryTool.Pan);
            Changed();
            _view.Focus();
            return true;
        }

        private bool ApplyFields()
        {
            var values = new double[4];
            for (var i = 0; i < (_tool == Tool.Colour ? 2 : 4); i++)
            {
                var text = _fields[i].Trim();
                if (!(_tool == Tool.Guide && i == 2) && text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
                    text = text[..^2].TrimEnd();
                if (!double.TryParse(text, NumberStyles.Float, Culture, out values[i]) ||
                    !double.IsFinite(values[i]) || Math.Abs(values[i]) > 1_000_000)
                    return Hint("Enter a number for each coordinate.");
            }
            var point = new Point(values[0], values[1]);
            if (!InFrame(point)) return Hint("Use coordinates inside the drawing.");
            if (_tool == Tool.Colour)
            {
                if (!Sample(point, true)) return Hint("Cannot sample here.");
            }
            else if (_tool == Tool.Guide)
            {
                if (values[3] < 1) return Hint("Length must be at least 1 px.");
                SetGuide(point, values[2], values[3]);
            }
            else
            {
                var end = new Point(values[2], values[3]);
                if (!InFrame(end)) return Hint("Use coordinates inside the drawing.");
                _a = point; _b = end; _preview = null;
            }
            _message = "";
            SyncFields(); Changed();
            _view.Focus();
            return true;
        }

        private bool Hint(string message) { _message = message; Changed(); return false; }
        private void SetGuide(Point centre, double degrees, double length)
        {
            var angle = Math.PI * degrees / 180;
            var delta = new Vector(Math.Cos(angle), Math.Sin(angle)) * (length / 2);
            _a = centre - delta; _b = centre + delta;
        }
        private static string Num(double value) => value.ToString("0.##", Culture);
        private void SyncFields()
        {
            if (_a is not { } a) return;
            if (_tool == Tool.Guide && _b is { } b)
            {
                Vector vector = b - a;
                var centre = a + vector / 2;
                _fields[0] = Num(centre.X); _fields[1] = Num(centre.Y);
                _fields[2] = Num(Math.Atan2(vector.Y, vector.X) * 180 / Math.PI);
                _fields[3] = Num(vector.Length);
            }
            else
            {
                _fields[0] = Num(a.X); _fields[1] = Num(a.Y);
                _fields[2] = _b is { } end ? Num(end.X) : "";
                _fields[3] = _b is { } other ? Num(other.Y) : "";
            }
        }

        private bool TryFrame(out Rect frame)
        {
            frame = default;
            if (!_view.HasCurrentFrame() || _view._frame is not { } f) return false;
            frame = new Rect(f.X, f.Y, f.Width, f.Height);
            return true;
        }
        private bool InFrame(Point p) => TryFrame(out var f) && p.X >= f.X && p.X <= f.Right && p.Y >= f.Y && p.Y <= f.Bottom;
        private void Changed()
        {
            InvalidateVisual();
            OptionsChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        internal void Clear()
        {
            CancelPointer();
            _tool = Tool.List;
            _a = _b = _preview = _probe = null;
            _sample = _hover = null;
            _message = "";
            _guidePen = _snap = false;
            Array.Fill(_fields, "");
            Changed();
        }

        public void Dispose()
        {
            _view.PointerPressed -= Press; _view.PointerMoved -= Move; _view.PointerReleased -= Release;
            _view.SizeChanged -= OnSize;
            _view.PointerExited -= Leave;
            _view.PointerCaptureLost -= Lost; _view.DetachedFromVisualTree -= Detached;
            if (_tools is not null) _tools.Changed -= OnTool;
            _tools = null;
            _isLive = null;
            OptionsChanged = null;
            CancelPointer();
        }
    }
}
