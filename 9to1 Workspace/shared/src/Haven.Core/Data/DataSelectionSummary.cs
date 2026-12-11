using System.Globalization;

namespace Haven.Core;

/// <summary>
/// Derived summary for a spreadsheet selection (Specification s5.B.d.i.3): the
/// selected-cell count plus applicable numeric aggregates computed from the
/// current cell values. Values are the calculated display strings stored on
/// cells, so formula results are included and formula-error text is not
/// treated as a number. This type owns no presentation formatting beyond a
/// plain invariant description; currency and localisation are UI concerns.
/// </summary>
public sealed record DataSelectionSummary(
    DataCellRange Range,
    int SelectedCells,
    int NonEmptyCells,
    int NumericCells,
    double? Sum,
    double? Average,
    double? Minimum,
    double? Maximum)
{
    public const int DefaultMaximumCells = 100_000;

    public static DataSelectionSummary FromSheet(DataSheet sheet, DataCellRange range, int maximumCells = DefaultMaximumCells)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(range);
        if (maximumCells < 1) throw new ArgumentOutOfRangeException(nameof(maximumCells));
        var normalized = range.Clone(); normalized.Normalize();
        var selected = (long)normalized.RowCount * normalized.ColumnCount;
        if (selected > maximumCells)
            throw new ArgumentOutOfRangeException(nameof(range), $"Selection summaries cover at most {maximumCells:N0} cells.");

        var nonEmpty = 0; var numeric = 0; var sum = 0d; var minimum = 0d; var maximum = 0d;
        for (var row = normalized.StartRow; row <= normalized.EndRow; row++)
        for (var column = normalized.StartColumn; column <= normalized.EndColumn; column++)
        {
            var value = sheet.GetCell(row, column)?.Value;
            if (string.IsNullOrWhiteSpace(value)) continue;
            nonEmpty++;
            if (!double.TryParse(value.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) continue;
            if (numeric == 0) { minimum = number; maximum = number; }
            else { minimum = Math.Min(minimum, number); maximum = Math.Max(maximum, number); }
            sum += number; numeric++;
        }

        return new DataSelectionSummary(
            normalized,
            (int)selected,
            nonEmpty,
            numeric,
            numeric == 0 ? null : sum,
            numeric == 0 ? null : sum / numeric,
            numeric == 0 ? null : minimum,
            numeric == 0 ? null : maximum);
    }

    /// <summary>Plain-language summary, for example "7 cells · Sum 49905.3 · Average 7129.33".</summary>
    public string Describe()
    {
        if (NumericCells == 0) return $"{SelectedCells} cell(s) selected";
        return $"{SelectedCells} cell(s) · Sum {Format(Sum!.Value)} · Average {Format(Average!.Value)}";
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
