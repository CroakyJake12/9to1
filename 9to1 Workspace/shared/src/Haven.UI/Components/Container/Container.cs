namespace Haven.UI.Components;

public enum HavenLayout
{
    Vertical,
    Horizontal,
    Grid,
    Wrap,
    Canvas,
    Overlay
}

/// <summary>
/// Content preserves the original measured grid extent. Viewport uses the
/// final arranged inner slot for an explicitly responsive, clipped grid.
/// Scrollable grids retain their measured content extent.
/// </summary>
public enum HavenGridTrackExtent
{
    Content,
    Viewport
}

/// <summary>
/// Canonical Haven layout/framing primitive. Grid, stack and border concepts
/// are properties of Container rather than separate normal UI primitives.
/// </summary>
public class Container : HavenElement
{
    private HavenLayout _layout = HavenLayout.Vertical;
    private string _columns = "1fr";
    private string _rows = "Auto";
    private HavenGridTrackExtent _gridTrackExtent = HavenGridTrackExtent.Content;
    private double _scrollX;
    private double _scrollY;
    private bool _verticalScrollBarEnabled;
    private HavenScrollThumbState _scrollThumbState;

    public Container()
    {
        Accessibility.Role = HavenAccessibleRole.Group;
        SetValue(HavenProperties.Hover, false, HavenValueSource.Default);
        SetValue(HavenProperties.Background, "Transparent", HavenValueSource.Default);
    }

    public HavenLayout Layout
    {
        get => _layout;
        set { if (_layout == value) return; _layout = value; Invalidate(); }
    }

    public string Columns
    {
        get => _columns;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "1fr" : value;
            if (_columns == next) return;
            _columns = next;
            Invalidate();
        }
    }

    public string Rows
    {
        get => _rows;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "Auto" : value;
            if (_rows == next) return;
            _rows = next;
            Invalidate();
        }
    }

    /// <summary>Opt in to final-viewport track resolution for a responsive
    /// Grid with Overflow=Clip; the default preserves measured content.</summary>
    public HavenGridTrackExtent GridTrackExtent
    {
        get => _gridTrackExtent;
        set { if (_gridTrackExtent == value) return; _gridTrackExtent = value; Invalidate(); }
    }

    public double ScrollX
    {
        get => _scrollX;
        set => SetScrollOffset(value, _scrollY);
    }

    public double ScrollY
    {
        get => _scrollY;
        set => SetScrollOffset(_scrollX, value);
    }

    /// <summary>Opt in to an interactive retained vertical thumb in an existing
    /// right padding gutter. Overflow=Scroll and actual vertical overflow are
    /// required; this does not reserve space or change scroll metrics.</summary>
    public bool VerticalScrollBarEnabled
    {
        get => _verticalScrollBarEnabled;
        set
        {
            if (_verticalScrollBarEnabled == value) return;
            _verticalScrollBarEnabled = value;
            Invalidate(HavenInvalidationKinds.Paint);
        }
    }

    internal HavenScrollThumbState ScrollThumbState
    {
        get => _scrollThumbState;
        set
        {
            if (_scrollThumbState == value) return;
            _scrollThumbState = value;
            Invalidate(HavenInvalidationKinds.Paint);
        }
    }

    internal HavenRect ScrollViewportBounds { get; private set; }

    /// <summary>Viewport available to this container's content after padding.</summary>
    public HavenSize ViewportSize { get; private set; }

    /// <summary>Measured content extent before scroll translation.</summary>
    public HavenSize ExtentSize { get; private set; }

    public double MaxScrollX => Math.Max(0, ExtentSize.Width - ViewportSize.Width);
    public double MaxScrollY => Math.Max(0, ExtentSize.Height - ViewportSize.Height);

    internal HavenSize MeasuredContentSize { get; set; }

    public IReadOnlyList<HavenLength> ColumnTracks => ParseTracks(Columns);
    public IReadOnlyList<HavenLength> RowTracks => ParseTracks(Rows);

    public bool ScrollBy(double deltaX, double deltaY) =>
        SetScrollOffset(_scrollX + deltaX, _scrollY + deltaY);

    internal void UpdateScrollMetrics(HavenRect viewport, HavenSize extent)
    {
        ScrollViewportBounds = viewport;
        ViewportSize = new HavenSize(Math.Max(0, viewport.Width), Math.Max(0, viewport.Height));
        ExtentSize = new HavenSize(
            Math.Max(ViewportSize.Width, extent.Width),
            Math.Max(ViewportSize.Height, extent.Height));
        _scrollX = Math.Clamp(_scrollX, 0, MaxScrollX);
        _scrollY = Math.Clamp(_scrollY, 0, MaxScrollY);
    }

    public override HavenComponentMetadata Metadata => new(
        "Container",
        "Components/Container/Container.cs",
        ["Container"],
        [],
        "Layout modes and grouping defaults live here; measure/arrange lives in Layout/HavenLayoutEngine.cs.");

    private static IReadOnlyList<HavenLength> ParseTracks(string value) => value
        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(HavenLength.Parse)
        .ToArray();

    private bool SetScrollOffset(double x, double y)
    {
        var nextX = Math.Clamp(double.IsFinite(x) ? x : 0, 0, MaxScrollX);
        var nextY = Math.Clamp(double.IsFinite(y) ? y : 0, 0, MaxScrollY);
        if (Math.Abs(nextX - _scrollX) < .0001d && Math.Abs(nextY - _scrollY) < .0001d) return false;
        _scrollX = nextX;
        _scrollY = nextY;
        // Offsets change content placement, not the tree, styles or motion definitions.
        // Keep layout so clipping, hit testing and native hosts use the translated bounds.
        Invalidate(HavenInvalidationKinds.Layout | HavenInvalidationKinds.Paint);
        return true;
    }
}
