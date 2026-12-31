using System.Globalization;
using Haven.Application;
using Haven.Core;
using Microsoft.Data.Sqlite;

namespace Haven.Infrastructure;

public sealed class DataWorkbookQueryService : IDataWorkbookQueryService
{
    private readonly record struct InputCell(int Row, int Column, object Value);
    private sealed record SheetInput(string Name, int Rows, int Columns, InputCell[] Cells,
        IReadOnlyList<DataTableQuerySource> Tables);

    public async Task<DataQueryResult> ExecuteReadOnlyAsync(DataWorkbook workbook, string sql, int maxRows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        if (maxRows is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(maxRows), "Query previews support 1-1000 rows.");
        cancellationToken.ThrowIfCancellationRequested();
        var safety = DataSqlSafety.Analyze(sql);
        if (!safety.IsReadOnly) throw new InvalidOperationException(safety.Message);

        // Snapshot the bindings and scalar values without normalizing or assigning
        // identities on the caller's workbook. SQLite's async methods run synchronously.
        var input = Capture(workbook, cancellationToken);
        return await Task.Run(() => Execute(input, sql, maxRows, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static List<SheetInput> Capture(DataWorkbook workbook, CancellationToken token)
    {
        var tables = DataTableQueryProjection.Describe(workbook).ToLookup(table => table.SheetId);
        DataRelationalSchema.Validate(workbook);
        var input = new List<SheetInput>();
        foreach (var sheet in workbook.Sheets)
        {
            token.ThrowIfCancellationRequested();
            var views = tables[sheet.Id].ToArray();
            var rows = views.Select(table => table.LastRow + 1).DefaultIfEmpty(0).Max();
            var columns = views.Select(table => table.Columns[^1].SheetColumn + 1).DefaultIfEmpty(1).Max();
            var cells = new InputCell[sheet.Cells.Count];
            for (var i = 0; i < cells.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var cell = sheet.Cells[i];
                if (cell.Row is < 0 or >= DataTableQueryProjection.MaximumRows ||
                    cell.Column is < 0 or >= DataTableQueryProjection.MaximumColumns)
                    throw new InvalidDataException($"Sheet “{sheet.Name}” exceeds the local SQL preview area of 100,000 rows and 256 columns. No partial query was run.");
                rows = Math.Max(rows, cell.Row + 1);
                columns = Math.Max(columns, cell.Column + 1);
                cells[i] = new(cell.Row, cell.Column, ToSqlValue(cell));
            }
            Array.Sort(cells, (a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Column.CompareTo(b.Column));
            for (var i = 1; i < cells.Length; i++)
                if (cells[i - 1].Row == cells[i].Row && cells[i - 1].Column == cells[i].Column)
                    throw new InvalidDataException($"Sheet “{sheet.Name}” contains more than one value for the same cell.");
            input.Add(new(sheet.Name, rows, columns, cells, views));
        }
        return input;
    }

    private static DataQueryResult Execute(IReadOnlyList<SheetInput> input, string sql, int maxRows, CancellationToken token)
    {
        SqliteProviderBootstrap.EnsureInitialized();
        using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        connection.Open();
        using var interrupt = token.Register(() => SQLitePCL.raw.sqlite3_interrupt(connection.Handle!));
        try
        {
            using (var transaction = connection.BeginTransaction())
            {
                foreach (var sheet in input) Materialize(connection, transaction, sheet, token);
                transaction.Commit();
            }
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA query_only=ON;";
            command.ExecuteNonQuery();
            token.ThrowIfCancellationRequested();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            var rows = new List<IReadOnlyList<string>>();
            var truncated = false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (rows.Count >= maxRows) { truncated = true; break; }
                var values = new string[reader.FieldCount];
                for (var column = 0; column < reader.FieldCount; column++)
                    values[column] = reader.IsDBNull(column) ? string.Empty : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture) ?? string.Empty;
                rows.Add(values);
            }
            token.ThrowIfCancellationRequested();
            return new DataQueryResult(columns, rows, truncated, "Local workbook preview");
        }
        catch (SqliteException error) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException("Local SQL preview cancelled.", error, token);
        }
    }

    private static void Materialize(SqliteConnection connection, SqliteTransaction transaction, SheetInput sheet,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = Enumerable.Range(0, sheet.Columns).Select(index => Quote(DataTableQueryProjection.ColumnName(index)));
        // Untyped SQLite columns retain the storage class of each bound scalar.
        // Numeric affinity would turn a text identity such as "00042" into 42.
        command.CommandText = $"CREATE TABLE {Quote(sheet.Name)} (\"_row\" INTEGER PRIMARY KEY, {string.Join(", ", names)});";
        command.ExecuteNonQuery();
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        var rowNumber = insert.Parameters.Add("$row", SqliteType.Integer);
        var values = Enumerable.Range(0, sheet.Columns).Select(index => insert.Parameters.AddWithValue($"$c{index}", DBNull.Value)).ToArray();
        insert.CommandText = $"INSERT INTO {Quote(sheet.Name)} VALUES ($row, {string.Join(", ", values.Select(p => p.ParameterName))});";
        insert.Prepare();
        using var blank = connection.CreateCommand();
        blank.Transaction = transaction;
        blank.CommandText = $"INSERT INTO {Quote(sheet.Name)} (\"_row\") VALUES ($row);";
        var blankRow = blank.Parameters.Add("$row", SqliteType.Integer);
        blank.Prepare();

        var cursor = 0;
        for (var row = 0; row < sheet.Rows; row++)
        {
            token.ThrowIfCancellationRequested();
            if (cursor == sheet.Cells.Length || sheet.Cells[cursor].Row != row)
            {
                blankRow.Value = row + 1;
                blank.ExecuteNonQuery();
                continue;
            }
            rowNumber.Value = row + 1;
            var first = cursor;
            while (cursor < sheet.Cells.Length && sheet.Cells[cursor].Row == row)
            {
                var cell = sheet.Cells[cursor++];
                values[cell.Column].Value = cell.Value;
            }
            insert.ExecuteNonQuery();
            for (var i = first; i < cursor; i++) values[sheet.Cells[i].Column].Value = DBNull.Value;
        }

        foreach (var table in sheet.Tables)
        {
            token.ThrowIfCancellationRequested();
            var columns = table.Columns.Select(column =>
                $"{Quote(DataTableQueryProjection.ColumnName(column.SheetColumn))} AS {Quote(column.Name)}");
            command.CommandText = $"CREATE VIEW {Quote(table.Name)} AS SELECT \"_row\", {string.Join(", ", columns)} " +
                $"FROM {Quote(sheet.Name)} WHERE \"_row\" BETWEEN {table.FirstRow + 1} AND {table.LastRow + 1};";
            command.ExecuteNonQuery();
        }
    }

    private static object ToSqlValue(DataCell cell)
    {
        if (string.IsNullOrEmpty(cell.Value)) return DBNull.Value;
        if (cell.Kind is DataCellKind.Number or DataCellKind.Formula)
        {
            if (long.TryParse(cell.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) return integer;
            if (double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return number;
            if (cell.Kind == DataCellKind.Number) throw new InvalidDataException("A numeric cell has no finite value for SQL preview.");
        }
        if (cell.Kind == DataCellKind.Boolean)
        {
            if (!bool.TryParse(cell.Value, out var boolean)) throw new InvalidDataException("A Boolean cell has no valid value for SQL preview.");
            return boolean ? 1L : 0L;
        }
        return cell.Value;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
