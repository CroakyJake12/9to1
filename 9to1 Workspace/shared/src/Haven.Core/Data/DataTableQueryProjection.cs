namespace Haven.Core;

public sealed record DataTableQueryColumn(Guid? FieldId, int SheetColumn, string Name);

public sealed record DataTableQuerySource(Guid TableId, Guid SheetId, string Name, int FirstRow, int LastRow,
    IReadOnlyList<DataTableQueryColumn> Columns);

/// <summary>Describes SQL views on explicitly authored sheet tables. Imported schema
/// metadata alone never creates a data source or establishes a link to a sheet.</summary>
public static class DataTableQueryProjection
{
    public const int MaximumRows = 100_000;
    public const int MaximumColumns = 256;

    public static IReadOnlyList<DataTableQuerySource> Describe(DataWorkbook workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        var sheets = new Dictionary<Guid, DataSheet>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in workbook.Sheets)
        {
            if (sheet.Id == Guid.Empty || !sheets.TryAdd(sheet.Id, sheet)
                || !ValidName(sheet.Name) || !names.Add(sheet.Name))
                throw new InvalidDataException("Local SQL needs uniquely named sheets with distinct identities.");
        }

        var authoredNames = workbook.Tables.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<DataTableQuerySource>();
        var tableIds = new HashSet<Guid>();
        foreach (var table in workbook.Tables)
        {
            if (table.Id == Guid.Empty || !tableIds.Add(table.Id) || !ValidName(table.Name)
                || !sheets.TryGetValue(table.SheetId, out var sheet))
                throw new InvalidDataException("A table is missing its name, identity or source sheet.");
            var range = table.Range;
            if (range is null || range.StartColumn < 0 || range.StartRow < 0 ||
                range.EndColumn < range.StartColumn || range.EndRow < range.StartRow ||
                range.EndColumn >= MaximumColumns || range.EndRow >= MaximumRows)
                throw new InvalidDataException($"Table “{table.Name}” is outside the local SQL preview area of 100,000 rows and 256 columns.");

            if (table.RecordIdentityVersion != 0) DataTableIdentity.ValidateTable(table);
            var fieldIds = table.Fields.ToDictionary(field => field.SheetColumn, field => field.FieldID);
            var definitions = new Dictionary<Guid, DataFieldDefinition>();
            if (table.RelationalSchema is { } schema)
            {
                if (schema.Fields is null || schema.Fields.Count != table.Fields.Count || table.RecordIdentityVersion != 1)
                    throw new InvalidDataException($"The field bindings for “{table.Name}” are incomplete.");
                foreach (var field in schema.Fields)
                    if (field is null || string.IsNullOrWhiteSpace(field.Name) || !definitions.TryAdd(field.FieldID, field))
                        throw new InvalidDataException($"The field bindings for “{table.Name}” are invalid.");
            }
            var columns = new List<DataTableQueryColumn>();
            for (var column = range.StartColumn; column <= range.EndColumn; column++)
            {
                Guid? id = fieldIds.TryGetValue(column, out var fieldId) ? fieldId : null;
                string? name;
                if (table.RelationalSchema is not null)
                {
                    if (id is null || !definitions.TryGetValue(id.Value, out var definition))
                        throw new InvalidDataException($"A field in “{table.Name}” no longer has a source column.");
                    name = definition.Name;
                }
                else name = table.HasHeaders ? sheet.GetCell(range.StartRow, column)?.Value.Trim() : null;
                if (string.IsNullOrWhiteSpace(name)) name = ColumnName(column);
                if (name.Contains('\0')) throw new InvalidDataException($"A column in “{table.Name}” has an invalid name.");
                columns.Add(new(id, column, name));
            }
            var labels = columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "_row" };
            for (var i = 0; i < columns.Count; i++)
                columns[i] = columns[i] with { Name = UniqueName(columns[i].Name, aliases, labels) };
            result.Add(new(table.Id, sheet.Id, UniqueName(table.Name, names, authoredNames),
                range.StartRow + (table.HasHeaders ? 1 : 0), range.EndRow, columns));
        }
        return result;
    }

    private static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && !name.Contains('\0')
        && !name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

    // Sheets keep their existing SQL names. Blank, repeated or reserved headers
    // receive a deterministic alias shared by the query builder and SQL view.
    private static string UniqueName(string name, HashSet<string> names, HashSet<string> authored)
    {
        if (names.Add(name)) return name;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = FormattableString.Invariant($"{name}_{suffix}");
            if (!authored.Contains(candidate) && names.Add(candidate)) return candidate;
        }
    }

    public static string ColumnName(int column)
    {
        if (column < 0) throw new ArgumentOutOfRangeException(nameof(column));
        var value = (long)column + 1;
        var result = string.Empty;
        while (value > 0) { value--; result = (char)('A' + value % 26) + result; value /= 26; }
        return result;
    }
}
