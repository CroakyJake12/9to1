using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;

namespace HavenOS.Apps.Canvas;

public partial class CanvasNativeViewport
{
    internal WorkLayer Blocks { get; }
    internal readonly record struct BlockFocus(Guid Id, int Row = 0, int Column = 0);
    internal readonly record struct BlockPixels(CanvasRect Bounds, byte[] Png);

    /// <summary>Spatial layout for authored 9UI controls on the existing camera.
    /// No independent document, pointer view transform or undo stack.</summary>
    internal sealed class WorkLayer : Panel
    {
        private sealed record VisualBlock(CanvasObject Item, Control View, Dictionary<(int Row, int Column), TextBox> Fields);
        private readonly CanvasNativeViewport _owner;
        private readonly Dictionary<Guid, VisualBlock> _visible = [];
        private readonly CuiControlLoader _moveLoader = new(), _sizeLoader = new();
        private readonly CuiControlLoader _outlineLoader = new();
        private readonly Control _move, _size, _outline;
        private IPointer? _pointer;
        private Point _origin;
        private CanvasRect? _drag;
        private bool _resizing;
        private Guid? _active;
        private bool _editing;
        internal Func<bool>? Writable { get; set; }
        internal Action<BlockFocus, TextBox?>? Selected { get; set; }
        internal Action<BlockFocus, TextBox>? Edited { get; set; }
        internal Action<Guid, CanvasRect>? Moved { get; set; }
        internal CuiThemePreferenceContext? Preference { get; set; }

        internal WorkLayer(CanvasNativeViewport owner)
        {
            _owner = owner;
            ClipToBounds = true;
            IsHitTestVisible = false;
            _outline = _outlineLoader.LoadMarkup("""
                <Cui><Container Type="Grid" BorderColor="{Resource CuiAccentBrush}" BorderWidth="2" CornerRadius="4" /></Cui>
                """, "WorkSelection.cui").Root ?? throw new InvalidDataException("Cannot load the block outline.");
            _outline.IsHitTestVisible = false;
            _outline.IsVisible = false;
            _outline.ZIndex = 1;
            _move = Grip(_moveLoader, false);
            _size = Grip(_sizeLoader, true);
            owner.ViewChanged += Reproject;
        }

        private Control Grip(CuiControlLoader loader, bool resize)
        {
            var markup = resize
                ? """<Cui><Button Content="↘" AccessibleName="Resize selection" ToolTip="Drag to resize" Padding="0" Width="28" Height="28" MinWidth="28" MinHeight="28" CornerRadius="14" AccentRole="Primary" /></Cui>"""
                : """<Cui><Button Content="Move" AccessibleName="Move selection" ToolTip="Drag to move" Padding="8 2" Width="64" Height="28" MinHeight="28" CornerRadius="14" AccentRole="Primary" /></Cui>""";
            var grip = loader.LoadMarkup(markup, "WorkGrip.cui").Root ?? throw new InvalidDataException("Cannot load selection controls.");
            grip.IsVisible = false;
            grip.ZIndex = 2;
            grip.AddHandler(PointerPressedEvent, (_, args) =>
            {
                if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
                    _pointer is not null || Writable?.Invoke() != true || Active is null) return;
                _resizing = resize;
                _origin = args.GetPosition(this);
                _pointer = args.Pointer;
                _pointer.Capture(grip);
                args.Handled = true;
            }, RoutingStrategies.Tunnel);
            grip.AddHandler(PointerMovedEvent, (_, args) =>
            {
                if (_pointer != args.Pointer) return;
                PreviewMove(args.GetPosition(this));
                args.Handled = true;
            }, RoutingStrategies.Tunnel);
            grip.AddHandler(PointerReleasedEvent, (_, args) =>
            {
                if (_pointer != args.Pointer) return;
                PreviewMove(args.GetPosition(this));
                var changed = _drag;
                var selected = Active?.Item;
                CancelMove();
                args.Handled = true;
                if (changed is not null && selected is not null && selected.Geometry != changed && Writable?.Invoke() == true)
                    Moved?.Invoke(selected.ObjectId, changed);
            }, RoutingStrategies.Tunnel);
            grip.PointerCaptureLost += (_, _) => CancelMove();
            return grip;
        }

        private VisualBlock? Active => _active is { } id ? _visible.GetValueOrDefault(id) : null;
        internal bool Dragging => _pointer is not null;
        internal IEnumerable<Rect> Extents => _visible.Values.Select(block => BoundsOf(block.Item.Geometry));
        private static Rect BoundsOf(CanvasRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
        internal TextBox? Input(BlockFocus focus) => _visible.GetValueOrDefault(focus.Id)?.Fields.GetValueOrDefault((focus.Row, focus.Column));
        internal bool Owns(TextBox input) => _visible.Values.Any(block => block.Fields.ContainsValue(input));

        private void PreviewMove(Point point)
        {
            if (Active?.Item is not { } item || !_owner.TryProjection(out var projection, out _)) return;
            var start = item.Geometry;
            var units = CanvasWorkContent.Units(item);
            var deltaX = (point.X - _origin.X) / projection.M11;
            var deltaY = (point.Y - _origin.Y) / projection.M22;
            _drag = _resizing ? start with
            {
                Width = Math.Clamp(start.Width + deltaX, Math.Min(96 * units, start.Width), Math.Max(Math.Min(16384, 16384 * units), start.Width)),
                Height = Math.Clamp(start.Height + deltaY, Math.Min(40 * units, start.Height), Math.Max(Math.Min(16384, 16384 * units), start.Height))
            } : start with { X = Math.Clamp(start.X + deltaX, -100000, 100000), Y = Math.Clamp(start.Y + deltaY, -100000, 100000) };
            if (!_owner._document.ExpandsWithContent && _owner._frame is { } frame)
            {
                var rect = _drag;
                var width = Math.Min(rect.Width, frame.Width);
                var height = Math.Min(rect.Height, frame.Height);
                _drag = rect with
                {
                    X = Math.Clamp(rect.X, frame.X, frame.X + (frame.Width - width)),
                    Y = Math.Clamp(rect.Y, frame.Y, frame.Y + (frame.Height - height)),
                    Width = width, Height = height
                };
            }
            InvalidateArrange();
            InvalidateVisual();
        }

        internal void CancelMove()
        {
            var pointer = _pointer;
            _pointer = null;
            _drag = null;
            pointer?.Capture(null);
            InvalidateArrange();
            InvalidateVisual();
        }

        private void Reproject(object? sender, EventArgs args)
        {
            if (_pointer is not null) CancelMove();
            InvalidateArrange();
            InvalidateVisual();
        }

        internal void Interact(bool editable, Guid? selected)
        {
            if (_active != selected || !editable) CancelMove();
            _editing = editable;
            IsHitTestVisible = editable;
            _active = selected;
            // Keep dormant handles out of the projected tree, including after
            // deleting a block or switching to a drawing tool during a draft.
            var show = Active is not null && editable;
            if (show != Children.Contains(_outline))
            {
                if (show)
                {
                    Children.Add(_outline);
                    Children.Add(_move);
                    Children.Add(_size);
                }
                else
                {
                    Children.Remove(_size);
                    Children.Remove(_move);
                    Children.Remove(_outline);
                }
            }
            _move.IsVisible = _size.IsVisible = _outline.IsVisible = show;
            InvalidateArrange();
            InvalidateVisual();
        }

        internal (double Units, double Width, double Height) InsertionArea()
        {
            if (!_owner.TryProjection(out var map, out var bounds) || !map.HasInverse)
                throw new InvalidOperationException("Wait for your drawing to open.");
            var screen = new Rect(Bounds.Size);
            var visible = _owner._document.ExpandsWithContent ? screen : bounds.Intersect(screen);
            if (visible.Width < 80 || visible.Height < 40) throw new InvalidOperationException("Fit the drawing before inserting an item.");
            var suggested = bounds.Intersect(screen).Width;
            if (suggested < 144 && _owner._document.ExpandsWithContent) suggested = visible.Width;
            return (1 / map.M11, Math.Min(640, suggested - 28), visible.Height - 20);
        }

        // Pick a free rectangle near the current view centre. Search the sheet
        // before using its sides, so an ordinary paste does not create an extra
        // print page when it fits between existing items.
        internal Rect Place(double width, double height, double gap, IReadOnlyList<Rect> strokes)
        {
            if (!_owner.TryProjection(out var map, out var bounds) || !map.TryInvert(out var inverse))
                throw new InvalidOperationException("Wait for your drawing to open.");
            var screen = new Rect(Bounds.Size);
            var visible = _owner._document.ExpandsWithContent ? screen : bounds.Intersect(screen);
            Rect ToCanvas(Rect pixels) => new(pixels.TopLeft.Transform(inverse), pixels.BottomRight.Transform(inverse));
            var space = ToCanvas(visible);
            var paper = ToCanvas(visible.Intersect(bounds));
            var target = space.Center;
            var occupied = Extents.Concat(_owner.InkDraft.Extents).Concat(strokes).Select(rect => rect.Inflate(gap))
                .Where(rect => rect.Intersects(space)).OrderBy(rect => rect.Top).ToArray();

            Rect? Find(Rect area)
            {
                if (width > area.Width || height > area.Height) return null;
                var xs = occupied.SelectMany(rect => new[] { rect.Left - width, rect.Right })
                    .Append(target.X - width / 2)
                    .Select(x => Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)))
                    .Distinct().OrderBy(x => Math.Abs(x + width / 2 - target.X));
                Rect? best = null;
                var distance = double.PositiveInfinity;
                foreach (var x in xs)
                {
                    var dx = Math.Abs(x + width / 2 - target.X);
                    if (dx >= distance) break;
                    var y = area.Top;
                    void Consider(double end)
                    {
                        if (end - y < height) return;
                        var top = Math.Clamp(target.Y - height / 2, y, Math.Max(y, end - height));
                        var cost = dx + Math.Abs(top + height / 2 - target.Y);
                        if (cost >= distance) return;
                        best = new Rect(x, top, width, height);
                        distance = cost;
                    }
                    foreach (var other in occupied)
                    {
                        if (other.Left >= x + width || other.Right <= x || other.Bottom <= y) continue;
                        Consider(Math.Min(other.Top, area.Bottom));
                        y = other.Bottom;
                        if (y >= area.Bottom) break;
                    }
                    Consider(area.Bottom);
                }
                return best;
            }
            if (Find(paper) is { } first) return first;
            if (_owner._document.ExpandsWithContent)
            {
                if (Find(space) is { } open) return open;
                // Keep the grip reachable for a tall group. Fit can reveal all
                // remaining rows without changing their authored proportions.
                return new Rect(target.X - width / 2, Math.Max(space.Top, target.Y - height / 2), width, height);
            }
            // A fixed page may already be covered by a picture or annotation.
            // Preserve intentional layering while keeping the new block on paper.
            if (height <= space.Height && width <= space.Width)
                return new Rect(target.X - width / 2, target.Y - height / 2, width, height);
            throw new InvalidOperationException("Zoom out to make room for the whole selection.");
        }

        internal CanvasRect TableBounds(CanvasObject item, double height)
        {
            var current = item.Geometry;
            var proposed = current with { Height = height };
            if (height <= current.Height) return proposed;
            var previous = BoundsOf(current);
            bool Available(CanvasRect proposal)
            {
                var rect = BoundsOf(proposal);
                if (!_owner._document.ExpandsWithContent && _owner._frame is { } f &&
                    !new Rect(f.X, f.Y, f.Width, f.Height).Contains(rect)) return false;
                return !_visible.Values.Any(other => other.Item.ObjectId != item.ObjectId &&
                    !BoundsOf(other.Item.Geometry).Intersects(previous) && BoundsOf(other.Item.Geometry).Intersects(rect));
            }
            if (Available(proposed)) return proposed;
            var above = proposed with { Y = current.Y + current.Height - height };
            return Available(above) ? above : current;
        }

        internal void Display(IReadOnlyList<CanvasObject> items, Guid? keepInput = null)
        {
            var ids = items.Select(item => item.ObjectId).ToHashSet();
            foreach (var id in _visible.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                Children.Remove(_visible[id].View);
                _visible.Remove(id);
            }
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (_visible.TryGetValue(item.ObjectId, out var old))
                {
                    if (ReferenceEquals(old.Item, item)) continue;
                    if (keepInput == item.ObjectId || Nullable.Equals(old.Item.SharedPayload, item.SharedPayload))
                    {
                        _visible[item.ObjectId] = old with { Item = item };
                        continue;
                    }
                    Children.Remove(old.View);
                }
                var visual = Create(item);
                _visible[item.ObjectId] = visual;
                visual.View.RenderTransformOrigin = RelativePoint.TopLeft;
                Children.Insert(i, visual.View);
            }
            Interact(_editing, _active);
            InvalidateMeasure();
        }

        private VisualBlock Create(CanvasObject item, CuiControlLoader? printing = null)
        {
            var value = CanvasWorkContent.Read(item);
            var fields = new Dictionary<(int, int), TextBox>();
            Control view;
            if (value.ObjectType == "drawing.vector")
                view = WorkBlockView.CreateShape(HomeVectorShapeObjectHandler.ReadCanonical(value.Content, value.ObjectId));
            else
            {
                var loader = printing ?? new CuiControlLoader();
                loader.SetSurface("Canvas", "app.canvas");
                if (Preference is not null) loader.SetThemePreferenceContext(Preference);
                var block = WorkTransfer.ReadNotes(value);
                if (block.Table is { } grid)
                    view = WorkTableView.Create(grid, loader, (box, cell) => Bind(box, cell.Row, cell.Column), fillFrame: true);
                else
                {
                    var text = WorkBlockView.CreateText(block, loader);
                    Bind(text, 0, 0);
                    view = text;
                }
            }
            if (printing is null)
            {
                view.AddHandler(PointerPressedEvent, (_, args) =>
                {
                    if (!_editing || !args.GetCurrentPoint(view).Properties.IsLeftButtonPressed) return;
                    if (value.ObjectType != "table") Selected?.Invoke(new(item.ObjectId), fields.GetValueOrDefault((0, 0)));
                }, RoutingStrategies.Tunnel);
                view.AddHandler(PointerPressedEvent, (_, args) =>
                {
                    if (_editing && args.GetCurrentPoint(view).Properties.IsLeftButtonPressed) args.Handled = true;
                }, RoutingStrategies.Bubble);
            }
            return new(item, view, fields);

            void Bind(TextBox field, int row, int column)
            {
                fields[(row, column)] = field;
                if (printing is not null)
                {
                    CuiControlTemplates.PrepareDocumentText(field);
                    return;
                }
                var target = new BlockFocus(item.ObjectId, row, column);
                field.ClearSelectionOnLostFocus = false;
                field.IsInactiveSelectionHighlightEnabled = false;
                field.GotFocus += (_, _) => { if (_editing) Selected?.Invoke(target, field); };
                field.AddHandler(PointerPressedEvent, (_, _) =>
                {
                    if (_editing) Selected?.Invoke(target, field);
                }, RoutingStrategies.Tunnel);
                field.PropertyChanged += (_, change) =>
                {
                    if (change.Property == TextBox.TextProperty && ReferenceEquals(field, Input(target)))
                        Edited?.Invoke(target, field);
                };
            }
        }

        private static Size ContentSize(CanvasObject item, CanvasRect rect)
        {
            var unit = CanvasWorkContent.Units(item);
            return new(rect.Width / unit, rect.Height / unit);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var block in _visible.Values)
                block.View.Measure(ContentSize(block.Item, GeometryOf(block.Item)));
            if (_editing && Active is not null)
            {
                _outline.Measure(availableSize);
                _move.Measure(new Size(64, 28));
                _size.Measure(new Size(28, 28));
            }
            return default;
        }

        private CanvasRect GeometryOf(CanvasObject item) =>
            _active == item.ObjectId && _drag is not null ? _drag : item.Geometry;

        private Rect Project(CanvasObject item, Matrix map)
        {
            var rect = GeometryOf(item);
            var pos = new Point(rect.X, rect.Y).Transform(map);
            return new(pos.X, pos.Y, rect.Width * map.M11, rect.Height * map.M22);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!_owner.TryProjection(out var map, out _)) return finalSize;
            foreach (var block in _visible.Values)
            {
                var rect = Project(block.Item, map);
                var size = ContentSize(block.Item, GeometryOf(block.Item));
                block.View.RenderTransform = new ScaleTransform(rect.Width / size.Width, rect.Height / size.Height);
                block.View.Arrange(new Rect(rect.Position, size));
            }
            if (Active is { } selected && _editing)
            {
                var rect = Project(selected.Item, map);
                _outline.Arrange(rect.Inflate(3));
                _move.Arrange(new Rect(Math.Max(0, rect.X), Math.Max(0, rect.Y - 33), 64, 28));
                _size.Arrange(new Rect(rect.Right - 6, rect.Bottom - 6, 28, 28));
            }
            return finalSize;
        }

        // Recreate only document content. Never capture the pointer, editor
        // selection, handles or any other on-screen UI in an exported page.
        internal IReadOnlyList<BlockPixels> CaptureForExport(IReadOnlyList<CanvasObject> items)
        {
            var result = new List<BlockPixels>();
            long remaining = 24_000_000;
            foreach (var item in items)
            {
                var logical = ContentSize(item, item.Geometry);
                var scale = Math.Min(2, 4096 / Math.Max(logical.Width, logical.Height));
                var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(logical.Width * scale)),
                    Math.Max(1, (int)Math.Ceiling(logical.Height * scale)));
                remaining -= (long)size.Width * size.Height;
                if (remaining < 0) throw new InvalidDataException("This layout is too large. Export the editable Canvas copy.");
                using var loader = new CuiControlLoader();
                var content = Create(item, loader).View;
                content.Measure(logical);
                content.Arrange(new Rect(logical));
                using var capture = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
                capture.Render(content);
                using var encoded = new MemoryStream();
                capture.Save(encoded);
                result.Add(new(item.Geometry, encoded.ToArray()));
            }
            return result;
        }

        internal void Release()
        {
            _owner.ViewChanged -= Reproject;
            CancelMove();
            Children.Clear();
            _visible.Clear();
            _sizeLoader.Dispose();
            _moveLoader.Dispose();
            _outlineLoader.Dispose();
        }
    }
}
