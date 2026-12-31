using System.Text;

namespace Haven.Core;

public static partial class DocumentTable
{
    public static string Delimited(NotesTableData source, char delimiter)
    {
        static string Quote(string text, char separator) =>
            text.Trim().Length != text.Length || text.IndexOfAny([separator, '"', '\n', '\r']) >= 0
                ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
        var grid = Expand(source);
        return string.Join("\n", grid.Rows.Select(row =>
            row.Cells.Count == 1 && row.Cells[0].Text.Length == 0 ? "\"\"" :
                string.Join(delimiter == '|' ? " | " : delimiter.ToString(), row.Cells.Select(cell => Quote(cell.Text, delimiter)))));
    }

    /// <summary>Read the entire selection before a document transaction starts.
    /// A quoted cell may contain a separator, line break or escaped double quote.</summary>
    public static IReadOnlyList<string[]> ParseRows(string text, char separator)
    {
        if (text.Length > 1_000_000 || text.Contains('\0'))
            throw new InvalidDataException("Choose a smaller selection of text.");
        var rows = new List<string[]>();
        var row = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        var closed = false;
        void EndCell()
        {
            if (row.Count == 100) throw new InvalidDataException("The table can have up to 100 columns.");
            var field = value.ToString();
            row.Add(separator == '|' && !closed ? field.Trim() : field);
            closed = false;
            value.Clear();
        }
        void EndRow()
        {
            if (rows.Count == 100) throw new InvalidDataException("The table can have up to 100 rows.");
            EndCell();
            rows.Add(row.ToArray());
            row.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch != '"') value.Append(ch);
                else if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                else { quoted = false; closed = true; }
                continue;
            }
            if (ch == separator) EndCell();
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRow();
            }
            else if (separator == '|' && ch == ' ' && (closed || value.Length == 0)) continue;
            else if (closed) throw new InvalidDataException("Separate the quoted cell from the next value.");
            else if (ch == '"' && value.Length == 0) quoted = true;
            else value.Append(ch);
        }
        if (quoted) throw new InvalidDataException("Close the quotation marks around the cell.");
        if (closed || row.Count > 0 || value.Length > 0 || rows.Count == 0) EndRow();
        return rows;
    }
}
