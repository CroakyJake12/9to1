using System.Globalization;
using Haven.Core;

namespace Haven.Application;

/// <summary>One resolved series: current numeric values read live from the bound source range. Null entries are gaps (empty or non-numeric source cells), never invented zeroes.</summary>
public sealed record DataResolvedChartSeries(string Name, int Column, string? AuthoredColour, IReadOnlyList<double?> Values, IReadOnlyList<string> RawValues);

/// <summary>
/// The current data behind a chart definition. Resolution always re-reads the
/// sheet through the definition's addressable source-range/category/series
/// binding (Specification s5.B.d.i.4 and s5.B.d.iii), so editing a source cell
/// is reflected by the next resolution without touching the chart definition.
/// Resolving a preview definition has no workbook membership effect.
/// </summary>
public sealed record DataResolvedChart(
    DataChartDefinition Chart,
    IReadOnlyList<string> Categories,
    IReadOnlyList<DataResolvedChartSeries> Series,
    IReadOnlyList<string> Diagnostics);

public static class DataChartBindingRuntime
{
    public static DataResolvedChart Resolve(DataSheet sheet, DataChartDefinition chart)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(chart);
        chart.Normalize();
        var diagnostics = new List<string>();
        var range = chart.SourceRange;
        var firstRow = range.StartRow + (chart.FirstRowIsHeaders ? 1 : 0);
        var rowCount = Math.Max(0, range.EndRow - firstRow + 1);

        var categoryInside = chart.CategoryColumn >= range.StartColumn && chart.CategoryColumn <= range.EndColumn;
        if (!categoryInside) diagnostics.Add($"Category column {DataFormulaReferenceUtility.ColumnName(chart.CategoryColumn)} is outside the source range {range}; row positions are used instead.");
        var categories = new List<string>(rowCount);
        for (var offset = 0; offset < rowCount; offset++)
            categories.Add(categoryInside ? sheet.GetCell(firstRow + offset, chart.CategoryColumn)?.Value ?? string.Empty : (offset + 1).ToString(CultureInfo.InvariantCulture));

        var columns = chart.SeriesColumns.Count > 0
            ? chart.SeriesColumns.ToList()
            : Enumerable.Range(range.StartColumn, range.ColumnCount).Where(column => column != chart.CategoryColumn).ToList();

        var series = new List<DataResolvedChartSeries>();
        for (var position = 0; position < columns.Count; position++)
        {
            var column = columns[position];
            if (column < range.StartColumn || column > range.EndColumn)
            {
                diagnostics.Add($"Series column {DataFormulaReferenceUtility.ColumnName(column)} is outside the source range {range} and is not shown.");
                continue;
            }
            var header = chart.FirstRowIsHeaders ? sheet.GetCell(range.StartRow, column)?.Value : null;
            var name = string.IsNullOrWhiteSpace(header) ? $"Series {position + 1}" : header.Trim();
            var values = new double?[rowCount];
            var raw = new string[rowCount];
            var anyNumeric = false;
            for (var offset = 0; offset < rowCount; offset++)
            {
                raw[offset] = sheet.GetCell(firstRow + offset, column)?.Value ?? string.Empty;
                if (double.TryParse(raw[offset].Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                {
                    values[offset] = number; anyNumeric = true;
                }
            }
            if (!anyNumeric)
            {
                diagnostics.Add($"Series '{name}' has no numeric values in the source range and is not shown.");
                continue;
            }
            // Authored colours belong to the chart (s5.B.d.iii.2); a null colour
            // means the renderer may fall back to its presentation palette.
            series.Add(new DataResolvedChartSeries(
                name, column,
                position < chart.SeriesColours.Count ? chart.SeriesColours[position] : null,
                values, raw));
        }
        if (rowCount == 0) diagnostics.Add("The chart source range has no data rows below its header row.");
        return new DataResolvedChart(chart, categories, series, diagnostics);
    }
}
