using System.Globalization;

namespace Haven.Core;

public enum DataChartType { Column = 0, Bar = 1, Line = 2, Area = 3, Pie = 4, Scatter = 5 }
public enum DataValidationKind { Any = 0, List = 1, WholeNumber = 2, Decimal = 3, Date = 4, TextLength = 5 }
public enum DataFilterOperator { Contains = 0, Equals = 1, NotEquals = 2, GreaterThan = 3, GreaterThanOrEqual = 4, LessThan = 5, LessThanOrEqual = 6, IsBlank = 7, IsNotBlank = 8, StartsWith = 9, EndsWith = 10 }

public sealed class DataCellRange
{
    public int StartRow { get; set; }
    public int StartColumn { get; set; }
    public int EndRow { get; set; }
    public int EndColumn { get; set; }
    public int RowCount => EndRow - StartRow + 1;
    public int ColumnCount => EndColumn - StartColumn + 1;

    public void Normalize() { StartRow = Math.Max(0, StartRow); StartColumn = Math.Max(0, StartColumn); EndRow = Math.Max(StartRow, EndRow); EndColumn = Math.Max(StartColumn, EndColumn); }
    public bool Contains(int row, int column) => row >= StartRow && row <= EndRow && column >= StartColumn && column <= EndColumn;
    public DataCellRange Clone() => new() { StartRow = StartRow, StartColumn = StartColumn, EndRow = EndRow, EndColumn = EndColumn };
    public override string ToString() => $"{ColumnName(StartColumn)}{StartRow + 1}:{ColumnName(EndColumn)}{EndRow + 1}";

    public static bool TryParse(string? value, out DataCellRange range)
    {
        range = new();
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Trim().Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || !TryParseCell(parts[0], out var startRow, out var startColumn)) return false;
        var endRow = startRow; var endColumn = startColumn;
        if (parts.Length == 2 && !TryParseCell(parts[1], out endRow, out endColumn)) return false;
        range = new DataCellRange { StartRow = Math.Min(startRow, endRow), StartColumn = Math.Min(startColumn, endColumn), EndRow = Math.Max(startRow, endRow), EndColumn = Math.Max(startColumn, endColumn) };
        return true;
    }

    private static bool TryParseCell(string value, out int row, out int column)
    {
        row = column = -1; var text = value.Trim().Replace("$", string.Empty, StringComparison.Ordinal); var letterCount = 0;
        while (letterCount < text.Length && char.IsLetter(text[letterCount])) letterCount++;
        if (letterCount == 0 || letterCount == text.Length || !int.TryParse(text[letterCount..], NumberStyles.None, CultureInfo.InvariantCulture, out var oneBasedRow) || oneBasedRow < 1) return false;
        long oneBasedColumn = 0;
        foreach (var letter in text[..letterCount].ToUpperInvariant()) { if (letter is < 'A' or > 'Z') return false; oneBasedColumn = checked(oneBasedColumn * 26 + letter - 'A' + 1); if (oneBasedColumn > int.MaxValue) return false; }
        row = oneBasedRow - 1; column = (int)oneBasedColumn - 1; return true;
    }

    private static string ColumnName(int column) { column = Math.Max(0, column); var name = string.Empty; do { name = (char)('A' + column % 26) + name; column = column / 26 - 1; } while (column >= 0); return name; }
}

public sealed class DataTableFilter
{
    public int Column { get; set; }
    public DataFilterOperator Operator { get; set; } = DataFilterOperator.Contains;
    public string Value { get; set; } = string.Empty;
    public void Normalize() { Column = Math.Max(0, Column); Value ??= string.Empty; }
}

public sealed class DataTableDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SheetId { get; set; }
    public string Name { get; set; } = "Table1";
    public DataCellRange Range { get; set; } = new();
    public bool HasHeaders { get; set; } = true;
    public int? SortColumn { get; set; }
    public bool SortDescending { get; set; }
    public List<DataTableFilter> Filters { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);
    public DataTableSchema? RelationalSchema { get; set; }
    public int RecordIdentityVersion { get; set; }
    public List<DataTableField> Fields { get; set; } = [];
    public List<DataTableRecord> Records { get; set; } = [];
    public void Normalize() { if (RelationalSchema is not null && RecordIdentityVersion != 1) throw new InvalidDataException("Relational schema requires canonical record identities."); if (RecordIdentityVersion != 0) DataTableIdentity.ValidateTable(this); if (Id == Guid.Empty && RecordIdentityVersion != 0) throw new InvalidDataException("Canonical table identity is missing."); if (Id == Guid.Empty) Id = Guid.NewGuid(); Name = string.IsNullOrWhiteSpace(Name) ? "Table1" : Name.Trim(); Range ??= new(); Range.Normalize(); if (SortColumn is < 0 || SortColumn < Range.StartColumn || SortColumn > Range.EndColumn) SortColumn = null; Filters ??= []; foreach (var filter in Filters.Where(value => value is not null)) filter.Normalize(); Filters = Filters.Where(value => value is not null && value.Column >= Range.StartColumn && value.Column <= Range.EndColumn).OrderBy(value => value.Column).ThenBy(value => value.Operator).ThenBy(value => value.Value, StringComparer.OrdinalIgnoreCase).ToList(); Metadata ??= new(StringComparer.Ordinal); Fields ??= []; Records ??= []; }
}

public sealed class DataValidationRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SheetId { get; set; }
    public DataCellRange Range { get; set; } = new();
    public DataValidationKind Kind { get; set; }
    public bool AllowBlank { get; set; } = true;
    public List<string> AllowedValues { get; set; } = [];
    public string Minimum { get; set; } = string.Empty;
    public string Maximum { get; set; } = string.Empty;
    public string InputMessage { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
    public void Normalize() { if (Id == Guid.Empty) Id = Guid.NewGuid(); Range ??= new(); Range.Normalize(); AllowedValues ??= []; AllowedValues = AllowedValues.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); Minimum ??= string.Empty; Maximum ??= string.Empty; InputMessage ??= string.Empty; ErrorMessage ??= string.Empty; }
}

public sealed record DataValidationResult(bool IsValid, Guid? RuleId = null, string Message = "")
{
    public static DataValidationResult Valid { get; } = new(true);
}

public sealed class DataChartDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SheetId { get; set; }
    public DataChartType Type { get; set; } = DataChartType.Column;
    public DataCellRange SourceRange { get; set; } = new();
    public string Title { get; set; } = "Chart";
    public string XAxisTitle { get; set; } = string.Empty;
    public string YAxisTitle { get; set; } = string.Empty;
    public bool ShowLegend { get; set; } = true;
    public bool FirstRowIsHeaders { get; set; } = true;
    public int CategoryColumn { get; set; }
    public List<int> SeriesColumns { get; set; } = [];
    /// <summary>Authored per-series colours (hex or theme-token names) in SeriesColumns order. Empty entries are dropped; a short list leaves later series to the renderer palette. Persisted with the chart so application theme changes never recolour authored output.</summary>
    public List<string> SeriesColours { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);
    public void Normalize() { if (Id == Guid.Empty) Id = Guid.NewGuid(); SourceRange ??= new(); SourceRange.Normalize(); Title = string.IsNullOrWhiteSpace(Title) ? "Chart" : Title.Trim(); XAxisTitle ??= string.Empty; YAxisTitle ??= string.Empty; CategoryColumn = Math.Max(0, CategoryColumn); SeriesColumns ??= []; SeriesColumns = SeriesColumns.Where(value => value >= 0).Distinct().ToList(); SeriesColours = (SeriesColours ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()[..Math.Min(64, value.Trim().Length)]).Take(64).ToList(); Metadata ??= new(StringComparer.Ordinal); }
}

public static class DataCellFormatMetadata
{
    public const string NumberFormat = "format.number"; public const string FontFamily = "format.fontFamily"; public const string FontSize = "format.fontSize"; public const string FontWeight = "format.fontWeight"; public const string Italic = "format.italic"; public const string Underline = "format.underline"; public const string Foreground = "format.foreground"; public const string Fill = "format.fill"; public const string Border = "format.border"; public const string HorizontalAlignment = "format.horizontalAlignment";
}

public static partial class DataSpreadsheetOperations
{
    public static void FillRange(DataSheet sheet, DataCellRange range, string? value, string? formula = null) { ArgumentNullException.ThrowIfNull(sheet); ArgumentNullException.ThrowIfNull(range); range.Normalize(); for (var row = range.StartRow; row <= range.EndRow; row++) for (var column = range.StartColumn; column <= range.EndColumn; column++) sheet.SetCell(row, column, value, formula, string.IsNullOrWhiteSpace(formula) ? null : DataCellKind.Formula); }

    public static void ApplyFormat(DataSheet sheet, DataCellRange range, IReadOnlyDictionary<string, string?> properties)
    {
        ArgumentNullException.ThrowIfNull(sheet); ArgumentNullException.ThrowIfNull(range); ArgumentNullException.ThrowIfNull(properties); range.Normalize();
        for (var row = range.StartRow; row <= range.EndRow; row++) for (var column = range.StartColumn; column <= range.EndColumn; column++) { var cell = sheet.GetOrCreateCell(row, column); foreach (var (key, value) in properties) { if (string.IsNullOrWhiteSpace(value)) cell.Metadata.Remove(key); else cell.Metadata[key] = value; } }
    }

    public static void InsertRows(DataSheet sheet, int index, int count = 1) => ChangeStructure(sheet, index, count, rows: true, delete: false);
    public static void DeleteRows(DataSheet sheet, int index, int count = 1) => ChangeStructure(sheet, index, count, rows: true, delete: true);
    public static void InsertColumns(DataSheet sheet, int index, int count = 1) => ChangeStructure(sheet, index, count, rows: false, delete: false);
    public static void DeleteColumns(DataSheet sheet, int index, int count = 1) => ChangeStructure(sheet, index, count, rows: false, delete: true);

    private static void ChangeStructure(DataSheet sheet, int index, int count, bool rows, bool delete, bool validateRelational = true)
    {
        ArgumentNullException.ThrowIfNull(sheet); ValidateStructural(index, count);
        // Check the complete proposed structural change before mutating canonical cells or IDs.
        if (validateRelational && sheet.Workbook is { } workbook
            && (workbook.Relationships.Count != 0 || workbook.Tables.Any(table => table.RelationalSchema is not null)))
        {
            var candidate = System.Text.Json.JsonSerializer.Deserialize<DataWorkbook>(System.Text.Json.JsonSerializer.Serialize(workbook))!;
            candidate.Normalize();
            ChangeStructure(candidate.Sheets.Single(item => item.Id == sheet.Id), index, count, rows, delete, false);
            candidate.Normalize();
        }
        var end = checked(index + count);
        if (!delete && sheet.Cells.Any(cell => (rows ? cell.Row : cell.Column) >= index && (rows ? cell.Row : cell.Column) > int.MaxValue - count))
            throw new ArgumentOutOfRangeException(nameof(count), "The shifted cells exceed the sheet coordinate range.");
        var commitIdentities = DataTableIdentity.PrepareStructure(sheet, index, count, rows, delete);
        // Plan every dependent-reference rewrite before mutating cells, so a failure
        // in canonical-table preparation or overflow checks leaves formulas, named
        // ranges, chart bindings and validation ranges exactly as they were.
        var commitReferences = PlanWorkbookReferenceAdjustment(sheet, index, count, rows, delete, end);
        if (delete) sheet.Cells.RemoveAll(cell => (rows ? cell.Row : cell.Column) >= index && (rows ? cell.Row : cell.Column) < end);
        foreach (var cell in sheet.Cells)
        {
            var coordinate = rows ? cell.Row : cell.Column;
            if (coordinate < (delete ? end : index)) continue;
            var target = delete ? coordinate - count : checked(coordinate + count);
            if (rows) cell.Row = target; else cell.Column = target;
        }
        sheet.Normalize(sheet.Order); commitReferences(); commitIdentities();
    }

    /// <summary>
    /// Builds the dependent-binding adjustments for a structural edit without applying them.
    /// Covers cell formulas (workbook-wide, including cross-sheet references), named-range
    /// targets, chart source ranges with category/series columns, validation ranges and
    /// legacy (non-canonical) table ranges on the changed sheet. Canonical tables are
    /// adjusted separately by <see cref="DataTableIdentity.PrepareStructure"/>.
    /// </summary>
    private static Action PlanWorkbookReferenceAdjustment(DataSheet sheet, int index, int count, bool rows, bool delete, int end)
    {
        var workbook = sheet.Workbook;
        var targetSheetName = sheet.Name ?? string.Empty;
        var formulaUpdates = new List<(DataCell Cell, string Formula)>();
        var namedRangeUpdates = new List<(DataNamedRange Range, string RefersTo)>();
        var chartUpdates = new List<(DataChartDefinition Chart, DataCellRange Range, int CategoryColumn, List<int> SeriesColumns)>();
        var removedCharts = new List<DataChartDefinition>();
        var validationUpdates = new List<(DataValidationRule Rule, DataCellRange Range)>();
        var removedValidations = new List<DataValidationRule>();
        var legacyTableUpdates = new List<(DataTableDefinition Table, DataCellRange Range)>();

        void ConsiderFormulas(DataSheet owner)
        {
            foreach (var cell in owner.Cells)
            {
                if (string.IsNullOrWhiteSpace(cell.Formula)) continue;
                var rewritten = RewriteFormulaReferences(cell.Formula, owner.Name, targetSheetName, rows, index, count, delete, end);
                if (!string.Equals(rewritten, cell.Formula, StringComparison.Ordinal)) formulaUpdates.Add((cell, rewritten));
            }
        }

        if (workbook is null)
        {
            ConsiderFormulas(sheet);
        }
        else
        {
            foreach (var owner in workbook.Sheets) ConsiderFormulas(owner);
            foreach (var named in workbook.NamedRanges)
            {
                if (string.IsNullOrWhiteSpace(named.RefersTo)) continue;
                var rewritten = RewriteFormulaReferences(named.RefersTo, null, targetSheetName, rows, index, count, delete, end);
                if (!string.Equals(rewritten, named.RefersTo, StringComparison.Ordinal)) namedRangeUpdates.Add((named, rewritten));
            }
            foreach (var chart in workbook.Charts.Where(value => value is not null && value.SheetId == sheet.Id))
            {
                chart.Normalize();
                var range = AdjustRange(chart.SourceRange, rows, index, count, delete, end, out var rangeValid);
                var category = chart.CategoryColumn; var categoryValid = true;
                var series = new List<int>();
                if (!rows)
                {
                    category = AdjustSingleCoordinate(category, index, count, delete, end, out categoryValid);
                    foreach (var column in chart.SeriesColumns)
                    {
                        var adjusted = AdjustSingleCoordinate(column, index, count, delete, end, out var columnValid);
                        if (columnValid && !series.Contains(adjusted)) series.Add(adjusted);
                    }
                }
                else series.AddRange(chart.SeriesColumns);
                if (!rangeValid || !categoryValid || series.Count == 0) removedCharts.Add(chart);
                else chartUpdates.Add((chart, range, category, series));
            }
            foreach (var rule in workbook.Validations.Where(value => value is not null && value.SheetId == sheet.Id))
            {
                rule.Normalize();
                var range = AdjustRange(rule.Range, rows, index, count, delete, end, out var valid);
                if (!valid) removedValidations.Add(rule); else validationUpdates.Add((rule, range));
            }
            foreach (var table in workbook.Tables.Where(value => value is not null && value.SheetId == sheet.Id && value.RecordIdentityVersion == 0))
            {
                // Deliberately no Normalize here: legacy tables were not validated by
                // structural edits before, and their range adjustment must stay a pure
                // transform that cannot newly reject an otherwise editable workbook.
                var range = AdjustRange(table.Range ?? new DataCellRange(), rows, index, count, delete, end, out var valid);
                if (valid) legacyTableUpdates.Add((table, range));
                // A legacy table whose whole range was deleted keeps its (now empty) range
                // clamped by Normalize; removing user tables silently would lose the name.
            }
        }

        return () =>
        {
            foreach (var (cell, formula) in formulaUpdates) cell.Formula = formula;
            foreach (var (range, refersTo) in namedRangeUpdates) range.RefersTo = refersTo;
            if (workbook is not null)
            {
                foreach (var chart in removedCharts) workbook.Charts.Remove(chart);
                foreach (var (chart, range, category, series) in chartUpdates) { chart.SourceRange = range; chart.CategoryColumn = category; chart.SeriesColumns = series; }
                foreach (var rule in removedValidations) workbook.Validations.Remove(rule);
                foreach (var (rule, range) in validationUpdates) rule.Range = range;
                foreach (var (table, range) in legacyTableUpdates) table.Range = range;
            }
        };
    }

    private static int AdjustSingleCoordinate(int coordinate, int index, int count, bool delete, int end, out bool valid)
    {
        if (!delete) { valid = true; return coordinate >= index ? checked(coordinate + count) : coordinate; }
        if (coordinate < index) { valid = true; return coordinate; }
        if (coordinate >= end) { valid = true; return coordinate - count; }
        valid = false; return coordinate;
    }

    private static DataCellRange AdjustRange(DataCellRange source, bool rows, int index, int count, bool delete, int end, out bool valid)
    {
        var range = source.Clone();
        var start = rows ? range.StartRow : range.StartColumn;
        var last = rows ? range.EndRow : range.EndColumn;
        if (!delete)
        {
            if (start >= index) start = checked(start + count);
            if (last >= index) last = checked(last + count);
            valid = true;
        }
        else
        {
            var newStart = start < index ? start : start >= end ? start - count : index;
            var newLast = last < index ? last : last >= end ? last - count : index - 1;
            start = newStart; last = newLast;
            valid = last >= start;
            if (!valid) { last = start; }
        }
        if (rows) { range.StartRow = start; range.EndRow = last; } else { range.StartColumn = start; range.EndColumn = last; }
        return range;
    }

    internal static string RewriteFormulaReferences(string formula, string? contextSheetName, string targetSheetName, bool rows, int index, int count, bool delete, int end)
    {
        if (string.IsNullOrWhiteSpace(formula)) return formula ?? string.Empty;
        var builder = new System.Text.StringBuilder(formula.Length + 16);
        for (var i = 0; i < formula.Length;)
        {
            if (formula[i] == '"')
            {
                var start = i++;
                while (i < formula.Length)
                {
                    if (formula[i] != '"') { i++; continue; }
                    if (i + 1 < formula.Length && formula[i + 1] == '"') { i += 2; continue; }
                    i++; break;
                }
                builder.Append(formula, start, i - start); continue;
            }
            var before = i > 0 ? formula[i - 1] : (char)0;
            var match = StructuralReferencePattern().Match(formula, i);
            if (match.Success && match.Index == i
                && !char.IsLetterOrDigit(before) && before != '_' && before != '$' && before != '.'
                && IsStructuralBoundary(formula, i + match.Length))
            {
                builder.Append(RewriteStructuralToken(match, contextSheetName, targetSheetName, rows, index, count, delete, end));
                i += match.Length; continue;
            }
            builder.Append(formula[i++]);
        }
        return builder.ToString();
    }

    private static bool IsStructuralBoundary(string text, int index) =>
        index >= text.Length || (!char.IsLetterOrDigit(text[index]) && text[index] != '_' && text[index] != '(' && text[index] != '.');

    private static string RewriteStructuralToken(System.Text.RegularExpressions.Match match, string? contextSheetName, string targetSheetName, bool rows, int index, int count, bool delete, int end)
    {
        var original = match.Value;
        var sheetName = UnquoteSheetName(match.Groups["sheet"].Value);
        var effectiveSheet = sheetName ?? contextSheetName;
        if (effectiveSheet is null || !string.Equals(effectiveSheet.Trim(), targetSheetName.Trim(), StringComparison.OrdinalIgnoreCase)) return original;
        var secondSheet = UnquoteSheetName(match.Groups["sheet2"].Value);
        if (match.Groups["column2"].Success && secondSheet is not null && !string.Equals(secondSheet.Trim(), targetSheetName.Trim(), StringComparison.OrdinalIgnoreCase)) return original;

        var start = ReadStructuralReference(match, suffix: string.Empty);
        if (!match.Groups["column2"].Success)
        {
            var adjusted = AdjustReferenceCoordinate(start, rows, index, count, delete, end, out var valid);
            return valid ? BuildStructuralReference(match.Groups["sheet"].Value, adjusted) : "#REF!";
        }
        var finish = ReadStructuralReference(match, suffix: "2");
        var adjustedStart = AdjustReferenceCoordinate(start, rows, index, count, delete, end, out _);
        // Range endpoints clamp into the deleted zone instead of becoming #REF! individually.
        var adjustedFinish = AdjustReferenceCoordinate(finish, rows, index, count, delete, end, out _);
        if (delete)
        {
            var startAxis = AxisOf(start, rows); var finishAxis = AxisOf(finish, rows);
            var newStart = startAxis < index ? startAxis : startAxis >= end ? startAxis - count : index;
            var newFinish = finishAxis < index ? finishAxis : finishAxis >= end ? finishAxis - count : index - 1;
            if (newFinish < newStart) return "#REF!";
            adjustedStart = WithAxis(start, rows, newStart); adjustedFinish = WithAxis(finish, rows, newFinish);
        }
        return BuildStructuralReference(match.Groups["sheet"].Value, adjustedStart) + ":" + BuildStructuralReference(match.Groups["sheet2"].Value, adjustedFinish);
    }

    private readonly record struct StructuralCellReference(string ColumnAbs, string Column, string RowAbs, string Row);

    private static StructuralCellReference ReadStructuralReference(System.Text.RegularExpressions.Match match, string suffix) => new(
        match.Groups["columnAbs" + suffix].Value, match.Groups["column" + suffix].Value,
        match.Groups["rowAbs" + suffix].Value, match.Groups["row" + suffix].Value);

    private static int AxisOf(StructuralCellReference reference, bool rows) =>
        rows ? int.Parse(reference.Row, CultureInfo.InvariantCulture) - 1 : ColumnIndexOf(reference.Column);

    private static StructuralCellReference WithAxis(StructuralCellReference reference, bool rows, int axis) => rows
        ? reference with { Row = (axis + 1).ToString(CultureInfo.InvariantCulture) }
        : reference with { Column = ColumnNameOf(axis) };

    private static StructuralCellReference AdjustReferenceCoordinate(StructuralCellReference reference, bool rows, int index, int count, bool delete, int end, out bool valid)
    {
        var axis = AxisOf(reference, rows);
        var adjusted = AdjustSingleCoordinate(axis, index, count, delete, end, out valid);
        return valid ? WithAxis(reference, rows, adjusted) : reference;
    }

    private static string BuildStructuralReference(string sheetPrefix, StructuralCellReference reference) =>
        sheetPrefix + reference.ColumnAbs + reference.Column + reference.RowAbs + reference.Row;

    private static string? UnquoteSheetName(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.EndsWith('!')) value = value[..^1];
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return value;
    }

    private static int ColumnIndexOf(string column)
    {
        var result = 0;
        foreach (var character in column.ToUpperInvariant()) { if (character is < 'A' or > 'Z') return -1; result = result * 26 + (character - 'A' + 1); }
        return result - 1;
    }

    private static string ColumnNameOf(int column)
    {
        var value = column + 1; var result = string.Empty;
        while (value > 0) { value--; result = (char)('A' + value % 26) + result; value /= 26; }
        return result;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<sheet>(?:'(?:[^']|'')+'|[A-Za-z_][A-Za-z0-9_ .]*)!)?(?<columnAbs>\$?)(?<column>[A-Za-z]{1,4})(?<rowAbs>\$?)(?<row>[1-9][0-9]*)(?::(?<sheet2>(?:'((?:[^']|'')+)'|[A-Za-z_][A-Za-z0-9_ .]*)!)?(?<columnAbs2>\$?)(?<column2>[A-Za-z]{1,4})(?<rowAbs2>\$?)(?<row2>[1-9][0-9]*))?", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex StructuralReferencePattern();

    public static void SortRange(DataSheet sheet, DataCellRange range, int keyColumn, bool descending = false, bool hasHeader = true)
    {
        ArgumentNullException.ThrowIfNull(sheet); ArgumentNullException.ThrowIfNull(range); range.Normalize(); if (keyColumn < range.StartColumn || keyColumn > range.EndColumn) throw new ArgumentOutOfRangeException(nameof(keyColumn));
        DataTableIdentity.ValidateSort(sheet, range, hasHeader);
        var firstDataRow = checked(range.StartRow + (hasHeader ? 1 : 0)); if (firstDataRow > range.EndRow) return;
        var rows = Enumerable.Range(firstDataRow, range.EndRow - firstDataRow + 1).Select(row => new RowSnapshot(row, Enumerable.Range(range.StartColumn, range.ColumnCount).Select(column => Clone(sheet.GetCell(row, column), row, column)).ToArray(), sheet.GetCell(row, keyColumn)?.Value ?? string.Empty)).ToList();
        rows.Sort((left, right) => { var result = Compare(left.Key, right.Key); if (result == 0) return left.SourceRow.CompareTo(right.SourceRow); return descending ? -result : result; });
        sheet.Cells.RemoveAll(cell => cell.Row >= firstDataRow && cell.Row <= range.EndRow && cell.Column >= range.StartColumn && cell.Column <= range.EndColumn);
        for (var offset = 0; offset < rows.Count; offset++) { var targetRow = firstDataRow + offset; foreach (var cell in rows[offset].Cells.Where(cell => cell is not null)) { cell!.Row = targetRow; sheet.Cells.Add(cell); } }
        sheet.Normalize(sheet.Order);
        DataTableIdentity.ApplySort(sheet, range, rows.Select((row, offset) => (row.SourceRow, Target: firstDataRow + offset)).ToDictionary(item => item.SourceRow, item => item.Target));
    }

    public static IReadOnlyList<int> FilterRows(DataSheet sheet, DataCellRange range, IReadOnlyList<DataTableFilter> filters, bool hasHeader = true)
    {
        ArgumentNullException.ThrowIfNull(sheet); ArgumentNullException.ThrowIfNull(range); ArgumentNullException.ThrowIfNull(filters); range.Normalize(); var firstDataRow = range.StartRow + (hasHeader ? 1 : 0); if (firstDataRow > range.EndRow) return []; return Enumerable.Range(firstDataRow, range.EndRow - firstDataRow + 1).Where(row => filters.All(filter => Matches(sheet.GetCell(row, filter.Column)?.Value ?? string.Empty, filter))).ToArray();
    }

    public static DataValidationResult ValidateValue(IEnumerable<DataValidationRule> rules, Guid sheetId, int row, int column, string? value)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules.Where(rule => rule is not null && rule.SheetId == sheetId && rule.Range.Contains(row, column))) { if (IsValid(rule, value)) continue; var message = string.IsNullOrWhiteSpace(rule.ErrorMessage) ? $"Value does not satisfy {rule.Kind} validation for {rule.Range}." : rule.ErrorMessage; return new DataValidationResult(false, rule.Id, message); }
        return DataValidationResult.Valid;
    }

    public static bool IsValid(DataValidationRule rule, string? value)
    {
        ArgumentNullException.ThrowIfNull(rule); rule.Normalize(); value ??= string.Empty; if (value.Length == 0) return rule.AllowBlank || rule.Kind == DataValidationKind.Any;
        return rule.Kind switch { DataValidationKind.Any => true, DataValidationKind.List => rule.AllowedValues.Contains(value, StringComparer.OrdinalIgnoreCase), DataValidationKind.WholeNumber => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) && InNumericBounds(whole, rule), DataValidationKind.Decimal => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && InNumericBounds(number, rule), DataValidationKind.Date => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date) && InDateBounds(date, rule), DataValidationKind.TextLength => InNumericBounds(value.Length, rule), _ => false };
    }

    private static void ValidateStructural(int index, int count) { if (index < 0) throw new ArgumentOutOfRangeException(nameof(index)); if (count < 1) throw new ArgumentOutOfRangeException(nameof(count)); }
    private static bool Matches(string value, DataTableFilter filter) { filter.Normalize(); var comparison = StringComparison.OrdinalIgnoreCase; return filter.Operator switch { DataFilterOperator.Contains => value.Contains(filter.Value, comparison), DataFilterOperator.Equals => value.Equals(filter.Value, comparison), DataFilterOperator.NotEquals => !value.Equals(filter.Value, comparison), DataFilterOperator.StartsWith => value.StartsWith(filter.Value, comparison), DataFilterOperator.EndsWith => value.EndsWith(filter.Value, comparison), DataFilterOperator.IsBlank => string.IsNullOrWhiteSpace(value), DataFilterOperator.IsNotBlank => !string.IsNullOrWhiteSpace(value), DataFilterOperator.GreaterThan => Compare(value, filter.Value) > 0, DataFilterOperator.GreaterThanOrEqual => Compare(value, filter.Value) >= 0, DataFilterOperator.LessThan => Compare(value, filter.Value) < 0, DataFilterOperator.LessThanOrEqual => Compare(value, filter.Value) <= 0, _ => false }; }
    private static int Compare(string left, string right) { if (double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out var leftNumber) && double.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out var rightNumber)) return leftNumber.CompareTo(rightNumber); if (DateTimeOffset.TryParse(left, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var leftDate) && DateTimeOffset.TryParse(right, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var rightDate)) return leftDate.CompareTo(rightDate); return string.Compare(left, right, StringComparison.OrdinalIgnoreCase); }
    private static bool InNumericBounds(double value, DataValidationRule rule) { if (!string.IsNullOrWhiteSpace(rule.Minimum) && double.TryParse(rule.Minimum, NumberStyles.Float, CultureInfo.InvariantCulture, out var minimum) && value < minimum) return false; if (!string.IsNullOrWhiteSpace(rule.Maximum) && double.TryParse(rule.Maximum, NumberStyles.Float, CultureInfo.InvariantCulture, out var maximum) && value > maximum) return false; return true; }
    private static bool InDateBounds(DateTimeOffset value, DataValidationRule rule) { if (!string.IsNullOrWhiteSpace(rule.Minimum) && DateTimeOffset.TryParse(rule.Minimum, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var minimum) && value < minimum) return false; if (!string.IsNullOrWhiteSpace(rule.Maximum) && DateTimeOffset.TryParse(rule.Maximum, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var maximum) && value > maximum) return false; return true; }
    private static DataCell? Clone(DataCell? cell, int row, int column) => cell is null ? null : new DataCell { Row = row, Column = column, Kind = cell.Kind, Value = cell.Value, Formula = cell.Formula, Metadata = new Dictionary<string, string>(cell.Metadata, StringComparer.Ordinal) };
    private sealed record RowSnapshot(int SourceRow, DataCell?[] Cells, string Key);
}
