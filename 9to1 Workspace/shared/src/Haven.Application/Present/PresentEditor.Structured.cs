using Haven.Core;

namespace Haven.Application;

public sealed partial class PresentEditor
{
    public PresentElement AddTable(Guid slideId, int rows = 2, int columns = 2)
    {
        var table = PresentTable.Create(rows, columns);
        var element = new PresentElement
        {
            Kind = PresentElementKind.Table,
            X = 0.12, Y = 0.18, Width = 0.76, Height = 0.48,
            AlternativeText = $"{rows} by {columns} table"
        };
        element.WriteTable(table);
        return AddElement(slideId, element);
    }

    public bool SetTableCellText(Guid slideId, Guid elementId, int row, int column, string? text)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Table);
        var table = element.ReadTable();
        var value = text ?? string.Empty;
        if (string.Equals(table.GetCell(row, column).Text, value, StringComparison.Ordinal)) return false;
        Mutate(() => { table.GetCell(row, column).Text = value; element.WriteTable(table); });
        return true;
    }

    public bool EditTable(Guid slideId, Guid elementId, Func<NotesTableData, bool> change)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Table);
        if (element.Locked || IsLiveTextEditActive) return false;
        var grid = DocumentTable.FromPresentation(element.ReadTable());
        if (!change(grid)) return false;
        _ = DocumentTable.Anchors(grid);
        return ApplyTableEdit(element, grid);
    }

    public bool ResizeTable(Guid slideId, Guid elementId, int rows, int columns)
    {
        rows = Math.Clamp(rows, 1, 100);
        columns = Math.Clamp(columns, 1, 100);
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Table);
        var table = element.ReadTable();
        if (table.Rows == rows && table.Columns == columns) return false;

        var draft = DocumentTable.FromPresentation(table);
        DocumentTable.Resize(draft, rows, columns);
        return ApplyTableEdit(element, draft);
    }

    public bool InsertTableRow(Guid slideId, Guid elementId, int index) =>
        ChangeTableAxis(slideId, elementId, DocumentTableAxis.Row, index, false);

    public bool DeleteTableRow(Guid slideId, Guid elementId, int index) =>
        ChangeTableAxis(slideId, elementId, DocumentTableAxis.Row, index, true);

    public bool InsertTableColumn(Guid slideId, Guid elementId, int index) =>
        ChangeTableAxis(slideId, elementId, DocumentTableAxis.Column, index, false);

    public bool DeleteTableColumn(Guid slideId, Guid elementId, int index) =>
        ChangeTableAxis(slideId, elementId, DocumentTableAxis.Column, index, true);

    private bool ChangeTableAxis(Guid slideId, Guid elementId, DocumentTableAxis axis, int index, bool remove)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Table);
        var grid = DocumentTable.FromPresentation(element.ReadTable());
        if (!remove) index = Math.Clamp(index, 0, axis == DocumentTableAxis.Row ? grid.Rows.Count : grid.Rows[0].Cells.Count);
        return DocumentTable.EditAxis(grid, axis, index, remove) && ApplyTableEdit(element, grid);
    }

    private bool ApplyTableEdit(PresentElement element, NotesTableData grid)
    {
        var edited = DocumentTable.ToPresentation(grid);
        Mutate(() => element.WriteTable(edited));
        return true;
    }

    public bool UpdateTableValues(Guid slideId, Guid elementId, IReadOnlyList<string[]> values)
    {
        if (values.Count is 0 or > 100 || values.Any(row => row.Length is 0 or > 100)) return false;
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Table);
        var grid = DocumentTable.FromPresentation(element.ReadTable());
        var columns = values.Max(row => row.Length);
        var changed = grid.Rows.Count != values.Count || grid.Rows[0].Cells.Count != columns;
        if (changed) DocumentTable.Resize(grid, values.Count, columns);
        for (var row = 0; row < values.Count; row++)
        for (var column = 0; column < columns; column++)
        {
            var cell = grid.Rows[row].Cells[column];
            var text = column < values[row].Length ? values[row][column] : "";
            changed |= cell.Text != text;
            cell.Text = text;
        }
        return changed && ApplyTableEdit(element, grid);
    }

    public PresentElement AddChart(Guid slideId, PresentChartType type = PresentChartType.Column)
    {
        var chart = new PresentChart { Type = type };
        chart.Normalize();
        var element = new PresentElement
        {
            Kind = PresentElementKind.Chart,
            X = 0.14, Y = 0.16, Width = 0.72, Height = 0.56,
            AlternativeText = $"{type} chart"
        };
        element.WriteChart(chart);
        return AddElement(slideId, element);
    }

    /// <summary>s8.B.c.iii.3 connector between two objects. Endpoints follow
    /// live target geometry; deleting a target leaves the connector with its
    /// last known endpoint (unresolved) instead of retargeting neighbours.</summary>
    public PresentElement AddConnector(Guid slideId, Guid fromElementId, Guid toElementId)
    {
        var slide = RequireSlide(slideId);
        var from = slide.Elements.FirstOrDefault(element => element.Id == fromElementId)
            ?? throw new ArgumentOutOfRangeException(nameof(fromElementId));
        var to = slide.Elements.FirstOrDefault(element => element.Id == toElementId)
            ?? throw new ArgumentOutOfRangeException(nameof(toElementId));
        if (fromElementId == toElementId || from.Kind == PresentElementKind.Connector || to.Kind == PresentElementKind.Connector)
            throw new ArgumentException("A connector needs two distinct non-connector objects.");
        var fromPoint = (X: from.X + from.Width / 2, Y: from.Y + from.Height / 2);
        var toPoint = (X: to.X + to.Width / 2, Y: to.Y + to.Height / 2);
        return AddElement(slideId, new PresentElement
        {
            Kind = PresentElementKind.Connector,
            ConnectorFromId = fromElementId,
            ConnectorToId = toElementId,
            ConnectorFromX = fromPoint.X, ConnectorFromY = fromPoint.Y,
            ConnectorToX = toPoint.X, ConnectorToY = toPoint.Y,
            X = Math.Min(fromPoint.X, toPoint.X), Y = Math.Min(fromPoint.Y, toPoint.Y),
            Width = Math.Max(.01, Math.Abs(toPoint.X - fromPoint.X)),
            Height = Math.Max(.01, Math.Abs(toPoint.Y - fromPoint.Y)),
            AlternativeText = "Connector"
        });
    }

    public bool SetChartType(Guid slideId, Guid elementId, PresentChartType type)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Chart);
        var chart = element.ReadChart();
        if (chart.Type == type) return false;
        Mutate(() => { chart.Type = type; element.AlternativeText = $"{type} chart"; element.WriteChart(chart); });
        return true;
    }

    public bool SetChartData(Guid slideId, Guid elementId, IEnumerable<string> categories, IEnumerable<PresentChartSeries> series)
    {
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(series);
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Chart);
        var chart = element.ReadChart();
        var nextCategories = categories.Select(value => value ?? string.Empty).ToList();
        var nextSeries = series.Select(CloneSeries).ToList();
        Mutate(() =>
        {
            chart.Categories = nextCategories;
            chart.Series = nextSeries;
            chart.Normalize();
            element.WriteChart(chart);
        });
        return true;
    }

    /// <summary>Records the Data source binding (iii.5) without fetching:
    /// the Data owner supplies rows through SetChartData/ApplyChartSourceData.
    /// Empty workbook id clears the link back to local chart data.</summary>
    public bool SetChartSource(Guid slideId, Guid elementId, string? workbookId, string? title,
        string? sheet, string? range, PresentChartRevisionPolicy policy, long? sourceRevision)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Chart);
        var chart = element.ReadChart();
        var nextWorkbook = (workbookId ?? string.Empty).Trim();
        var nextTitle = (title ?? string.Empty).Trim();
        var nextSheet = (sheet ?? string.Empty).Trim();
        var nextRange = (range ?? string.Empty).Trim();
        if (chart.SourceWorkbookId == nextWorkbook && chart.SourceTitle == nextTitle
            && chart.SourceSheet == nextSheet && chart.SourceRange == nextRange
            && chart.RevisionPolicy == policy && chart.SourceRevision == sourceRevision) return false;
        Mutate(() =>
        {
            chart.SourceWorkbookId = nextWorkbook;
            chart.SourceTitle = nextTitle;
            chart.SourceSheet = nextSheet;
            chart.SourceRange = nextRange;
            chart.RevisionPolicy = policy;
            chart.SourceRevision = sourceRevision;
            element.WriteChart(chart);
        });
        return true;
    }

    /// <summary>Applies rows fetched by the Data owner for the recorded
    /// source, advancing the pinned revision only on an acknowledged read.</summary>
    public bool ApplyChartSourceData(Guid slideId, Guid elementId,
        IEnumerable<string> categories, IEnumerable<PresentChartSeries> series, long sourceRevision)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Chart);
        var chart = element.ReadChart();
        if (!chart.HasDataSource) return false;
        Mutate(() =>
        {
            chart.Categories = categories.Select(value => value ?? string.Empty).ToList();
            chart.Series = series.Select(CloneSeries).ToList();
            chart.Normalize();
            chart.SourceRevision = sourceRevision;
            element.WriteChart(chart);
        });
        return true;
    }

    public bool SetChartStyle(Guid slideId, Guid elementId, string? style, bool? showLegend = null)
    {
        var element = RequireStructuredElement(slideId, elementId, PresentElementKind.Chart);
        var chart = element.ReadChart();
        var nextStyle = string.IsNullOrWhiteSpace(style) ? "Haven" : style.Trim();
        var nextLegend = showLegend ?? chart.ShowLegend;
        if (string.Equals(chart.Style, nextStyle, StringComparison.Ordinal) && chart.ShowLegend == nextLegend) return false;
        Mutate(() => { chart.Style = nextStyle; chart.ShowLegend = nextLegend; element.WriteChart(chart); });
        return true;
    }

    private PresentElement RequireStructuredElement(Guid slideId, Guid elementId, PresentElementKind kind)
    {
        var element = RequireSlide(slideId).Elements.FirstOrDefault(item => item.Id == elementId && item.Kind == kind)
            ?? throw new ArgumentOutOfRangeException(nameof(elementId), $"The {kind} object does not exist on this slide.");
        if (element.Locked) throw new InvalidOperationException($"The {kind} object is locked.");
        return element;
    }

    private static PresentChartSeries CloneSeries(PresentChartSeries source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new PresentChartSeries { Name = source.Name, Values = source.Values?.ToList() ?? [] };
    }
}
