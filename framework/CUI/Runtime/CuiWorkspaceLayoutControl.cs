using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace CakeOS.Cui.Runtime;

/// <summary>
/// Shared CUI workspace tiling surface (Build V4). Hosts tool bodies in a
/// snapped track grid. Normal mode is seamless: no frames, titles or handles,
/// each tile scrolls independently. Edit mode shows tile frames, titles and
/// corner handles; corners resize by snapped shared boundaries only, titles
/// drag to reorder or onto another title to group into tabs, and a tab drags
/// back out into its own tile. Bodies are created once per tool by the host
/// factory and retained across tab switches. State lives in
/// <see cref="Model"/>; the host persists snapshots from
/// <see cref="LayoutChanged"/>.
/// </summary>
public sealed partial class CuiWorkspaceLayoutControl : Panel, IDisposable
{
    private sealed class ResourceObserver : IObserver<object?>
    {
        private readonly Action<object?> _apply;
        public ResourceObserver(Action<object?> apply) => _apply = apply;
        public void OnNext(object? value) => _apply(value);
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    private sealed class TileView
    {
        public required string Anchor;
        public required Panel Root;
        public required Border Head;
        public required ScrollViewer Body;
        public required List<Border> Handles;
        public Rect Bounds;
        public Rect HeadBounds;
    }

    private sealed class DragState
    {
        public required string Tool;
        public required string? OriginAnchor;
        public required bool FromTab;
        public required bool FromCatalogue;
        public required Point Start;
        public required (List<string> Order, List<string> Popped, Dictionary<string, List<string>> Groups,
            Dictionary<string, string> ActiveTabs, Dictionary<int, (double[], double[])> Tracks) Snapshot;
        public bool Active;
        public string? MergeTarget;
        public IPointer? Pointer;
    }

    private sealed class ResizeState
    {
        public required int TileIndex;
        public required string Corner;
        public required int ColumnBoundary;
        public required int RowBoundary;
        public required Point Start;
        public required double[] BaseCols;
        public required double[] BaseRows;
        public required double Width;
        public required double Height;
        public IPointer? Pointer;
    }

    private readonly List<IDisposable> _subscriptions = [];
    private readonly Dictionary<string, Control> _bodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TileView> _tiles = new(StringComparer.Ordinal);
    private readonly Border _placeholder = new() { IsVisible = false, IsHitTestVisible = false };
    private readonly Border _ghost = new() { IsVisible = false, IsHitTestVisible = false };
    private readonly TextBlock _ghostTitle = new();
    private readonly Border _emptyNote = new() { IsVisible = false, IsHitTestVisible = false, Child = new TextBlock() };
    private IBrush? _panelBrush;
    private IBrush? _panel2Brush;
    private IBrush? _accentBrush;
    private IBrush? _lineBrush;
    private DragState? _drag;
    private ResizeState? _resize;
    private Point _ghostOffset;
    private Point _ghostPosition;
    private bool _disposed;

    public CuiWorkspaceLayoutControl()
    {
        Focusable = true;
        _ghost.Child = _ghostTitle;
        _ghostTitle.Margin = new Thickness(12, 8);
        Children.Add(_placeholder);
        Children.Add(_emptyNote);
        Children.Add(_ghost);
        foreach (var (key, apply) in new[]
                 {
                     ("CuiPanelBrush", (Action<object?>)(v => { _panelBrush = v as IBrush; RefreshBrushes(); })),
                     ("CuiPanel2Brush", (Action<object?>)(v => { _panel2Brush = v as IBrush; RefreshBrushes(); })),
                     ("CuiAccentTextForegroundBrush", (Action<object?>)(v => { _accentBrush = v as IBrush; RefreshBrushes(); })),
                     ("CuiLineBrush", (Action<object?>)(v => { _lineBrush = v as IBrush; RefreshBrushes(); }))
                 })
            _subscriptions.Add(this.GetResourceObservable(key).Subscribe(new ResourceObserver(apply)));
        KeyDown += OnKeyDown;
        PointerCaptureLost += OnPointerCaptureLost;
    }

    public CuiWorkspaceLayoutModel Model { get; } = new();

    /// <summary>Creates (once) and returns the retained body for a tool id.</summary>
    public Func<string, Control>? ContentFactory { get; set; }

    /// <summary>Display title for a tool id; defaults to the id itself.</summary>
    public Func<string, string>? TitleFactory { get; set; }

    /// <summary>Original editor bodies with their own scroll hosts need a finite viewport.</summary>
    public bool BodiesOwnScrolling { get; init; }
    public bool Editing { get; private set; }

    public event EventHandler? LayoutChanged;

    public void SetEditing(bool editing)
    {
        if (Editing == editing) return;
        Editing = editing;
        RebuildTiles();
        InvalidateArrange();
    }

    public string TitleOf(string tool) => TitleFactory?.Invoke(tool) ?? tool;

    /// <summary>Rebuilds tile visuals from the model. Bodies are retained.</summary>
    public void Refresh() => RebuildTiles();

    /// <summary>Detaches a retained body so the host can restore it to its
    /// original parent (leaving workspace mode). The next factory call for
    /// the tool recreates the cache entry around the restored control.</summary>
    public void ReleaseBody(string tool)
    {
        CloseDetached(tool);
        if (!_bodies.TryGetValue(tool, out var body)) return;
        foreach (var tile in _tiles.Values)
            if (ReferenceEquals(tile.Body.Content, body)) tile.Body.Content = null;
        if (body.Parent is Panel panel) panel.Children.Remove(body);
        else if (body.Parent is ContentControl content && ReferenceEquals(content.Content, body)) content.Content = null;
        else if (body.Parent is Decorator decorator && ReferenceEquals(decorator.Child, body)) decorator.Child = null;
        _bodies.Remove(tool);
    }

    private Control BodyFor(string tool)
    {
        if (!_bodies.TryGetValue(tool, out var body))
        {
            body = ContentFactory?.Invoke(tool) ?? new TextBlock { Text = TitleOf(tool) };
            _bodies[tool] = body;
        }
        return body;
    }

    private void RaiseLayoutChanged() => LayoutChanged?.Invoke(this, EventArgs.Empty);

    private void RefreshBrushes()
    {
        foreach (var tile in _tiles.Values) ApplyBrushes(tile);
        _placeholder.BorderBrush = _accentBrush;
        _placeholder.Background = _panel2Brush;
        _ghost.Background = _panel2Brush;
        _ghost.BorderBrush = _lineBrush;
    }

    private void ApplyBrushes(TileView tile)
    {
        var editing = Editing;
        tile.Root.Background = editing ? _panelBrush : null;
        tile.Head.Background = editing ? _panel2Brush : null;
        tile.Head.BorderBrush = _lineBrush;
    }

    private void RebuildTiles()
    {
        foreach (var tile in _tiles.Values)
        {
            if (tile.Body.Content is Control current) tile.Body.Content = null;
            Children.Remove(tile.Root);
            foreach (var handle in tile.Handles) Children.Remove(handle);
        }
        _tiles.Clear();
        SynchronizeDetached();

        var anchors = Model.Order;
        for (var i = 0; i < anchors.Count; i++)
        {
            var anchor = anchors[i];
            var root = new Panel();
            var head = new Border
            {
                Height = 48,
                Padding = new Thickness(Editing ? 12 : 4, 3, 4, 5),
                BorderThickness = new Thickness(0)
            };
            var body = new ScrollViewer
            {
                VerticalScrollBarVisibility = BodiesOwnScrolling ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = BodiesOwnScrolling ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            var dock = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            dock.Children.Add(new Border { Child = body, CornerRadius = new CornerRadius(16), ClipToBounds = true });
            root.Children.Add(dock);
            AutomationProperties.SetName(head, TitleOf(anchor) + " window");

            var view = new TileView { Anchor = anchor, Root = root, Head = head, Body = body, Handles = [] };
            _tiles[anchor] = view;
            Children.Add(root);
            BuildHead(view);
            SyncBody(view);
            ApplyBrushes(view);

            // Corner handles are top-level children positioned by Arrange.
            foreach (var corner in new[] { "nw", "ne", "sw", "se" })
            {
                var handle = new Border
                {
                    Width = 18, Height = 18,
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(corner switch { "nw" => StandardCursorType.TopLeftCorner, "se" => StandardCursorType.BottomRightCorner, "ne" => StandardCursorType.TopRightCorner, _ => StandardCursorType.BottomLeftCorner })
                };
                var glyph = new TextBlock { Text = corner == "se" ? "◢" : corner == "sw" ? "◣" : corner == "ne" ? "◥" : "◤", Foreground = _accentBrush, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                handle.Child = glyph;
                AutomationProperties.SetName(handle, $"Resize {TitleOf(anchor)} {corner} corner");
                var capturedCorner = corner;
                var capturedAnchor = anchor;
                handle.PointerPressed += (_, e) => StartResize(e, capturedAnchor, capturedCorner);
                view.Handles.Add(handle);
                Children.Add(handle);
            }
        }
        _emptyNote.IsVisible = anchors.Count == 0;
        if (_emptyNote.Child is TextBlock note)
            note.Text = Editing ? "Drag a window from the catalogue to begin." : "No windows in this layout.";
        UpdateHeadVisibility();
        InvalidateMeasure();
    }

    private void BuildHead(TileView view)
    {
        var anchor = view.Anchor;
        var members = Model.MembersOf(anchor);
        var head = view.Head;
        head.Child = null;
        head.PointerPressed -= HeadPressed;
        head.KeyDown -= HeadKeyDown;

        if (members.Count > 1)
        {
            var active = Model.ActiveToolOf(anchor);
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var tool in members)
            {
                var isActive = tool == active;
                var tab = new Button
                {
                    Content = TitleOf(tool),
                    Template = new Avalonia.Controls.Templates.FuncControlTemplate<Button>((owner, _) =>
                    {
                        var pill = new Border
                        {
                            CornerRadius = new CornerRadius(18),
                            Padding = new Thickness(13, 8),
                            Child = new TextBlock
                            {
                                Text = TitleOf(tool), FontSize = 13,
                                FontWeight = isActive ? FontWeight.Bold : FontWeight.Medium,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        };
                        void Paint() => pill.Background = isActive ? _panel2Brush : owner.IsPointerOver ? _panelBrush : Brushes.Transparent;
                        Paint();
                        owner.PointerEntered += (_, _) => Paint();
                        owner.PointerExited += (_, _) => Paint();
                        return pill;
                    }),
                    Background = isActive ? _panel2Brush : Brushes.Transparent,
                    CornerRadius = new CornerRadius(14),
                    FontSize = 12.5,
                    FontWeight = isActive ? FontWeight.Bold : FontWeight.Medium,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 5),
                    MinHeight = 28,
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(tab, TitleOf(tool) + (isActive ? " tab, selected" : " tab"));
                var capturedTool = tool;
                var capturedAnchor = anchor;
                tab.Click += (_, _) =>
                {
                    if (!Editing) { Model.SetActiveTab(capturedAnchor, capturedTool); RebuildTiles(); RaiseLayoutChanged(); }
                };
                // In layout mode the workspace must own capture before Button handles the press.
                tab.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                {
                    if (Editing) StartDrag(e, capturedTool, capturedAnchor, fromTab: true, fromCatalogue: false);
                }, RoutingStrategies.Tunnel);
                var marker = new Border { Child = tab, BorderThickness = new Thickness(0, 0, 0, 2) };
                if (isActive)
                    marker.Bind(Border.BorderBrushProperty, marker.GetResourceObservable("CuiAccentTextForegroundBrush"));
                panel.Children.Add(marker);
            }
            if (Editing)
            {
                var menuButton = new Button { Content = "▾", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6, 2), MinHeight = 28, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(menuButton, TitleOf(active) + " menu");
                menuButton.Click += (_, _) => ShowTileMenu(active, menuButton);
                panel.Children.Add(menuButton);
            }
            head.Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel
            };
            head.Cursor = Editing ? new Cursor(StandardCursorType.SizeAll) : new Cursor(StandardCursorType.Arrow);
        }
        else
        {
            var tool = members[0];
            var label = new TextBlock
            {
                Text = "≡  " + TitleOf(tool),
                FontSize = 13, FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            };
            // The title remains a drag handle. Give ungrouped tools the same
            // discoverable menu and keyboard access as a tabbed tile.
            var dock = new DockPanel();
            var menu = new Button
            {
                Content = "⋯", Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 2), MinHeight = 28, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(menu, TitleOf(tool) + " menu");
            menu.Click += (_, _) => ShowTileMenu(tool, menu);
            DockPanel.SetDock(menu, Dock.Right);
            dock.Children.Add(menu);
            dock.Children.Add(label);
            head.Child = dock;
            head.Focusable = Editing;
            head.Cursor = Editing ? new Cursor(StandardCursorType.SizeAll) : new Cursor(StandardCursorType.Arrow);
            head.PointerPressed += HeadPressed;
            head.KeyDown += HeadKeyDown;
            head.Tag = tool;
        }
        UpdateHeadVisibility();
    }

    private void HeadPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: string tool } head || !Editing || e.Handled) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            ShowTileMenu(tool, head);
            e.Handled = true;
            return;
        }
        StartDrag(e, tool, Model.AnchorOf(tool), fromTab: false, fromCatalogue: false);
    }

    private void HeadKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Editing) return;
        if (e.Key is Key.Enter or Key.Space && sender is Border { Tag: string tool } head)
        {
            e.Handled = true;
            ShowTileMenu(tool, head);
        }
    }

    private void UpdateHeadVisibility()
    {
        foreach (var view in _tiles.Values)
        {
            var grouped = Model.MembersOf(view.Anchor).Count > 1;
            view.Head.IsVisible = Editing || grouped;
        }
    }

    private void SyncBody(TileView view)
    {
        var active = Model.ActiveToolOf(view.Anchor);
        var body = BodyFor(active);
        if (view.Body.Content != body)
        {
            view.Body.Content = body;
        }
        AutomationProperties.SetName(view.Body, TitleOf(active));
    }

    private void ShowTileMenu(string tool, Control anchorControl)
    {
        if (_disposed || !Editing || Model.AnchorOf(tool) is null) return;
        var menu = new ContextMenu();
        bool Current() => !_disposed && Editing && IsEffectivelyVisible &&
            TopLevel.GetTopLevel(anchorControl) == TopLevel.GetTopLevel(this) && Model.AnchorOf(tool) is not null;
        if (TopLevel.GetTopLevel(this) is Window)
        {
            var pop = new MenuItem { Header = "Pop out" };
            pop.Click += (_, _) =>
            {
                if (!Current()) return;
                Model.PopOut(tool);
                RebuildTiles();
                RaiseLayoutChanged();
            };
            menu.Items.Add(pop);
        }
        var delete = new MenuItem { Header = "Delete" };
        delete.Click += (_, _) =>
        {
            if (!Current()) return;
            Model.DeleteTool(tool);
            RebuildTiles();
            RaiseLayoutChanged();
        };
        menu.Items.Add(delete);
        menu.Open(anchorControl);
    }

    // ---- Drag (reorder / group / ungroup / catalogue) ----

    private (List<string>, List<string>, Dictionary<string, List<string>>, Dictionary<string, string>, Dictionary<int, (double[], double[])>) Snapshot() =>
        Model.Snapshot();

    private void RestoreSnapshot((List<string> Order, List<string> Popped, Dictionary<string, List<string>> Groups,
        Dictionary<string, string> ActiveTabs, Dictionary<int, (double[], double[])> Tracks) snapshot) =>
        Model.LoadState(Model.StateKey, snapshot.Order, snapshot.Popped, snapshot.Groups, snapshot.ActiveTabs, snapshot.Tracks);

    private void StartDrag(PointerPressedEventArgs e, string tool, string? originAnchor, bool fromTab, bool fromCatalogue)
    {
        if (!Editing || _resize is not null || _drag is not null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(this);
        _drag = new DragState
        {
            Tool = tool, OriginAnchor = originAnchor, FromTab = fromTab, FromCatalogue = fromCatalogue,
            Start = point, Snapshot = Snapshot(), Pointer = e.Pointer
        };
        _ghostOffset = new Point(12, 10);
        _ghostPosition = point;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <summary>Catalogue drag entry: the host forwards card pointer events.</summary>
    public void BeginCatalogueDrag(string tool, IPointer pointer, Point startInControl)
    {
        if (!Editing || _drag is not null) return;
        _drag = new DragState
        {
            Tool = tool, OriginAnchor = Model.AnchorOf(tool), FromTab = false, FromCatalogue = true,
            Start = startInControl, Snapshot = Snapshot(), Pointer = pointer
        };
        _ghostOffset = new Point(12, 10);
        _ghostPosition = startInControl;
        pointer.Capture(this);
    }

    public void DragPointerMoved(IPointer pointer, Point pointInControl) => OnDragMoved(pointer, pointInControl);

    public void DragPointerReleased(IPointer pointer, Point pointInControl) => OnDragReleased(pointer, pointInControl, commit: true);

    public void DragPointerCancelled() => CancelDrag();

    private void ActivateDrag()
    {
        var drag = _drag!;
        drag.Active = true;
        if (drag.FromTab && drag.OriginAnchor is { } anchor && Model.MembersOf(anchor).Count > 1)
            Model.RemoveMember(drag.Tool);
        if (!drag.FromCatalogue && Model.AnchorOf(drag.Tool) is null)
        {
            Model.AddTool(drag.Tool);
        }
        if (drag.FromCatalogue)
        {
            Model.Popped.Remove(drag.Tool);
            if (Model.AnchorOf(drag.Tool) is null) Model.AddTool(drag.Tool);
        }
        _ghostTitle.Text = TitleOf(drag.Tool);
        _ghost.IsVisible = true;
        _placeholder.IsVisible = true;
        RebuildTiles();
    }

    private void OnDragMoved(IPointer pointer, Point point)
    {
        var drag = _drag;
        if (drag is null || drag.Pointer != pointer) return;
        if (!drag.Active)
        {
            if (Math.Abs(point.X - drag.Start.X) < 5 && Math.Abs(point.Y - drag.Start.Y) < 5) return;
            ActivateDrag();
            drag = _drag!;
        }
        _ghostPosition = point;
        drag.MergeTarget = null;
        foreach (var view in _tiles.Values)
        {
            var onTitle = view.Head.IsVisible && point.X >= view.HeadBounds.X && point.X <= view.HeadBounds.Right &&
                          point.Y >= view.HeadBounds.Y && point.Y <= view.HeadBounds.Bottom &&
                          view.Anchor != drag.Tool;
            view.Head.BorderThickness = onTitle ? new Thickness(0, 0, 0, 3) : new Thickness(0, 0, 0, 1);
            if (onTitle) drag.MergeTarget = view.Anchor;
        }
        if (drag.MergeTarget is null && Bounds.Width > 0)
        {
            var targetIndex = -1;
            var i = 0;
            foreach (var view in _tiles.Values)
            {
                if (view.Anchor != drag.Tool && point.X >= view.Bounds.X && point.X <= view.Bounds.Right &&
                    point.Y >= view.Bounds.Y && point.Y <= view.Bounds.Bottom)
                {
                    targetIndex = i;
                    break;
                }
                i++;
            }
            if (targetIndex >= 0 && Model.AnchorOf(drag.Tool) is { } anchor)
            {
                Model.MoveOrder(anchor, targetIndex);
                RebuildTiles();
            }
        }
        InvalidateArrange();
    }

    private void OnDragReleased(IPointer pointer, Point point, bool commit)
    {
        var drag = _drag;
        if (drag is null || drag.Pointer != pointer) return;
        EndDrag(commit, drag, point);
    }

    private void EndDrag(bool commit, DragState drag, Point point)
    {
        _drag = null;
        _ghost.IsVisible = false;
        _placeholder.IsVisible = false;
        pointerRelease();
        if (!drag.Active)
        {
            if (commit && drag.FromCatalogue) { Model.ToggleTool(drag.Tool); RebuildTiles(); RaiseLayoutChanged(); }
            else if (commit && drag.FromTab && drag.OriginAnchor is { } anchor) { Model.SetActiveTab(anchor, drag.Tool); RebuildTiles(); RaiseLayoutChanged(); }
            return;
        }
        var inside = point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;
        if (!commit || !inside)
        {
            RestoreSnapshot(drag.Snapshot);
        }
        else if (drag.MergeTarget is { } target && target != drag.Tool)
        {
            Model.MergeInto(drag.Tool, target);
        }
        RebuildTiles();
        RaiseLayoutChanged();

        void pointerRelease() { try { drag.Pointer?.Capture(null); } catch { } }
    }

    private void CancelDrag()
    {
        var drag = _drag;
        if (drag is null) return;
        EndDrag(false, drag, drag.Start);
    }

    // ---- Corner resize (editor-only, snapped) ----

    private void StartResize(PointerPressedEventArgs e, string anchor, string corner)
    {
        if (!Editing || _drag is not null || _resize is not null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var index = Model.Order.IndexOf(anchor);
        if (index < 0) return;
        var (columnBoundary, rowBoundary) = Model.ResizeAxes(index, corner);
        if (columnBoundary == 0 && rowBoundary == 0) return;
        var (cols, rows) = Model.TracksFor(Model.Order.Count);
        _resize = new ResizeState
        {
            TileIndex = index, Corner = corner,
            ColumnBoundary = columnBoundary, RowBoundary = rowBoundary,
            Start = e.GetPosition(this),
            BaseCols = cols.ToArray(), BaseRows = rows.ToArray(),
            Width = Bounds.Width, Height = Bounds.Height,
            Pointer = e.Pointer
        };
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnResizeMoved(IPointer pointer, Point point)
    {
        var resize = _resize;
        if (resize is null || resize.Pointer != pointer) return;
        var (cols, rows) = Model.TracksFor(Model.Order.Count);
        var gapTotalX = Math.Max(0, cols.Length - 1) * Gap;
        var gapTotalY = Math.Max(0, rows.Length - 1) * Gap;
        if (resize.ColumnBoundary > 0)
        {
            var updated = CuiWorkspaceLayoutModel.ResizePair(resize.BaseCols, resize.ColumnBoundary,
                (point.X - resize.Start.X) / Math.Max(resize.Width - gapTotalX, 1), resize.Width - gapTotalX, CuiWorkspaceLayoutModel.MinimumColumnPixels);
            Array.Copy(updated, cols, Math.Min(updated.Length, cols.Length));
        }
        if (resize.RowBoundary > 0)
        {
            var updated = CuiWorkspaceLayoutModel.ResizePair(resize.BaseRows, resize.RowBoundary,
                (point.Y - resize.Start.Y) / Math.Max(resize.Height - gapTotalY, 1), resize.Height - gapTotalY, CuiWorkspaceLayoutModel.MinimumRowPixels);
            Array.Copy(updated, rows, Math.Min(updated.Length, rows.Length));
        }
        InvalidateArrange();
    }

    private void EndResize(bool commit)
    {
        var resize = _resize;
        if (resize is null) return;
        _resize = null;
        try { resize.Pointer?.Capture(null); } catch { }
        if (!commit)
        {
            var (cols, rows) = Model.TracksFor(Model.Order.Count);
            Array.Copy(resize.BaseCols, cols, Math.Min(resize.BaseCols.Length, cols.Length));
            Array.Copy(resize.BaseRows, rows, Math.Min(resize.BaseRows.Length, rows.Length));
        }
        InvalidateArrange();
        if (commit) RaiseLayoutChanged();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_resize is not null) { EndResize(false); e.Handled = true; }
        else if (_drag is not null) { CancelDrag(); e.Handled = true; }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_resize is not null) OnResizeMoved(e.Pointer, point);
        else if (_drag is not null) OnDragMoved(e.Pointer, point);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var point = e.GetPosition(this);
        if (_resize is not null && _resize.Pointer == e.Pointer) EndResize(true);
        else if (_drag is not null) OnDragReleased(e.Pointer, point, commit: true);
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_resize is not null && _resize.Pointer == e.Pointer) EndResize(false);
        else if (_drag is not null && _drag.Pointer == e.Pointer && _drag.Active) CancelDrag();
    }

    private double Gap => Editing ? 10 : 12;

    protected override Size MeasureOverride(Size availableSize)
    {
        var desired = new Size();
        var cells = ComputeCells(availableSize.Width, availableSize.Height);
        foreach (var view in _tiles.Values)
        {
            var cell = cells.TryGetValue(view.Anchor, out var rect) ? rect.Size : availableSize;
            view.Root.Measure(double.IsFinite(cell.Width) && double.IsFinite(cell.Height) ? cell : Size.Infinity);
            desired = new Size(Math.Max(desired.Width, view.Root.DesiredSize.Width), Math.Max(desired.Height, view.Root.DesiredSize.Height));
        }
        _ghost.Measure(new Size(220, 44));
        _placeholder.Measure(new Size(120, 80));
        return double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height) ? availableSize : desired;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cells = ComputeCells(finalSize.Width, finalSize.Height);
        foreach (var view in _tiles.Values)
        {
            var rect = cells[view.Anchor];
            view.Bounds = rect;
            view.Root.Arrange(rect);
            var headHeight = view.Head.IsVisible ? view.Head.Height : 0;
            view.HeadBounds = new Rect(rect.X, rect.Y, rect.Width, headHeight);
            var handles = view.Handles;
            var showHandles = Editing && _drag is null;
            for (var i = 0; i < handles.Count; i++)
            {
                var corner = i switch { 0 => "nw", 1 => "ne", 2 => "sw", _ => "se" };
                var (cb, rb) = Model.ResizeAxes(Model.Order.IndexOf(view.Anchor), corner);
                var visible = showHandles && (cb > 0 || rb > 0);
                handles[i].IsVisible = visible;
                if (!visible) continue;
                var x = corner.Contains('w') ? rect.X : rect.Right - 18;
                var y = corner.Contains('n') ? rect.Y : rect.Bottom - 18;
                handles[i].Arrange(new Rect(x, y, 18, 18));
            }
            if (_drag is { Active: true } drag && view.Anchor == drag.Tool)
            {
                _placeholder.IsVisible = true;
                _placeholder.Arrange(rect);
            }
        }
        _emptyNote.IsVisible = Model.Order.Count == 0;
        if (_emptyNote.IsVisible) _emptyNote.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        if (_ghost.IsVisible)
        {
            var x = Math.Clamp(_ghostPosition.X - _ghostOffset.X, 0, Math.Max(finalSize.Width - 220, 0));
            var y = Math.Clamp(_ghostPosition.Y - _ghostOffset.Y, 0, Math.Max(finalSize.Height - 44, 0));
            _ghost.Arrange(new Rect(x, y, 220, 44));
        }
        return finalSize;
    }

    private Dictionary<string, Rect> ComputeCells(double width, double height)
    {
        var result = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var count = Model.Order.Count;
        if (count == 0 || width <= 0 || height <= 0) return result;
        var gap = Gap;
        var (cols, rows) = Model.TracksFor(count);
        var totalWidth = Math.Max(width - gap * Math.Max(vals(cols) - 1, 0), 0);
        var totalHeight = Math.Max(height - gap * Math.Max(rows.Length - 1, 0), 0);
        double X(int c) => cols.Take(c).Sum() * totalWidth + c * gap;
        double Y(int r) => rows.Take(r).Sum() * totalHeight + r * gap;
        for (var i = 0; i < count; i++)
        {
            var row = i / 2;
            var col = i % 2;
            var spansPair = count % 2 == 1 && i == count - 1 && count > 1;
            var w = spansPair ? width : cols[col] * totalWidth;
            var h = rows[row] * totalHeight;
            result[Model.Order[i]] = new Rect(X(spansPair ? 0 : col), Y(row), w, h);
        }
        return result;

        static int vals(double[] values) => values.Length;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopObservingOwner();
        foreach (var tool in _bodies.Keys.ToArray()) ReleaseBody(tool);
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }
}
