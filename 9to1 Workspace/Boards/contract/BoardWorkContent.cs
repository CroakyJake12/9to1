using Haven.Core;

namespace CakeOS.Apps.Boards.Contract;

/// <summary>Portable selections contain only the chosen content. Board identities,
/// attachments, sidecar locators, database references and grants stay with their owner.</summary>
public static class BoardWorkContent
{
    public static NotesBlock Export(HavenRichBlock source, HavenRichStyle? style, string? itemId = null)
    {
        if (source.Kind == HavenRichBlockKind.Table && source.Table is { } table)
            return new NotesBlock { Kind = NotesBlockKind.Table, Table = ExportTable(table) };
        if (source.Kind is HavenRichBlockKind.Checklist or HavenRichBlockKind.BulletList or HavenRichBlockKind.NumberedList)
        {
            var list = new NotesListData
            {
                Kind = source.Kind switch
                {
                    HavenRichBlockKind.Checklist => NotesListKind.Checklist,
                    HavenRichBlockKind.NumberedList => NotesListKind.Numbered,
                    _ => NotesListKind.Bulleted
                }
            };
            foreach (var entry in source.Items.Where(i => itemId is null || itemId == i.Id))
                list.Items.Add(new NotesListItem { Text = entry.Text, Checked = entry.Checked, Level = entry.Level });
            if (list.Items.Count == 0) throw new InvalidDataException("The selected list item changed.");
            return new NotesBlock { Kind = NotesBlockKind.List, List = list };
        }
        if (source.Kind is not (HavenRichBlockKind.Paragraph or HavenRichBlockKind.Heading))
            throw new InvalidDataException("Choose text, a list or a table to copy.");
        var result = new NotesBlock
        {
            Kind = source.Kind == HavenRichBlockKind.Heading ? NotesBlockKind.Heading :
                source.StyleId == "quote" ? NotesBlockKind.Quote :
                source.StyleId == "code" ? NotesBlockKind.Code : NotesBlockKind.Paragraph,
            PlainText = source.PlainText,
            StyleId = source.StyleId,
            Paragraph = new NotesParagraphFormat
            {
                Alignment = Parse<NotesTextAlignment>(source.Alignment.ToString()),
                LineSpacing = source.LineSpacing > 0 ? source.LineSpacing : style?.LineSpacing > 0 ? style.LineSpacing : 1.25,
                SpaceBefore = source.SpaceBefore, SpaceAfter = source.SpaceAfter,
                IndentLeft = Math.Max(0, source.IndentLevel) * 24
            }
        };
        var inheritMarks = source.Runs.Count == 0;
        IReadOnlyList<HavenRichTextRun> runs = !inheritMarks ? source.Runs :
            [new HavenRichTextRun { Text = source.PlainText }];
        foreach (var run in runs)
            result.Runs.Add(new NotesTextRun
            {
                Text = run.Text, Bold = run.Bold || inheritMarks && style?.Bold == true, Italic = run.Italic || inheritMarks && style?.Italic == true,
                StrikeThrough = run.StrikeThrough || inheritMarks && style?.StrikeThrough == true,
                Underline = run.Underline || inheritMarks && style?.Underline == true,
                FontFamily = Value(run.FontFamily, style?.FontFamily, "Montserrat"),
                FontSize = run.FontSize > 0 ? run.FontSize : style?.FontSize > 0 ? style.FontSize : 14,
                Foreground = Value(run.Foreground, style?.Foreground, ""),
                Background = Value(run.Background, style?.Background, "#00000000")
            });
        return result;
    }

    private static string Value(string direct, string? inherited, string fallback) =>
        !string.IsNullOrWhiteSpace(direct) ? direct : !string.IsNullOrWhiteSpace(inherited) ? inherited : fallback;

    private static T Parse<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : default;

    public static NotesTableData ExportTable(HavenRichTable table)
    {
        var result = new NotesTableData
        {
            HeaderRow = table.HasHeaderRow, HasCoveredSlots = true,
            Format = new DocumentTableFormat(table.HasHeaderColumn, table.AlternatingRows, table.Background,
                table.BorderColor, table.BorderWidth, table.BorderStyle.ToString().ToLowerInvariant(),
                table.CornerRadius, table.Alignment.ToString().ToLowerInvariant(), table.Width,
                [.. table.ColumnWidths], [.. table.RowHeights])
        };
        foreach (var row in table.Rows)
        {
            var output = new NotesTableRow { IsHeader = result.Rows.Count == 0 && table.HasHeaderRow };
            result.Rows.Add(output);
            foreach (var cell in row.Cells)
                output.Cells.Add(new NotesTableCell
                {
                    Text = cell.Text, RowSpan = cell.RowSpan, ColumnSpan = cell.ColumnSpan,
                    Background = cell.Background, VerticalAlignment = cell.AlignmentV.ToString(),
                    Format = new DocumentCellFormat(cell.Bold, cell.Italic, cell.Underline, cell.Foreground,
                        cell.AlignmentH.ToString(), cell.Baseline.ToString())
                });
        }
        return result;
    }

    public static HavenRichBlock Import(NotesBlock block)
    {
        if (block.Table is { } table)
            return new HavenRichBlock { Kind = HavenRichBlockKind.Table, Table = ImportTable(table) };
        if (block.List is { } list)
            return new HavenRichBlock
            {
                Kind = ListKind(list.Kind),
                Items = list.Items.Select(row => new HavenRichListItem
                    { Text = row.Text, Level = row.Level, Checked = row.Checked }).ToList()
            };
        if (block.ListMarker is { } marker)
        {
            var style = block.Runs.FirstOrDefault();
            return new HavenRichBlock
            {
                Kind = ListKind(marker.Kind),
                Items = [new HavenRichListItem { Text = block.PlainText, Level = marker.Level,
                    Bold = style?.Bold == true, Italic = style?.Italic == true, Underline = style?.Underline == true }]
            };
        }
        if (block.Kind is not (NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code))
            throw new InvalidDataException("This block cannot be pasted into a page.");
        var output = new HavenRichBlock
        {
            Kind = block.Kind == NotesBlockKind.Heading ? HavenRichBlockKind.Heading : HavenRichBlockKind.Paragraph,
            StyleId = block.StyleId, PlainText = block.PlainText,
            Alignment = Parse<HavenRichAlignment>(block.Paragraph.Alignment.ToString()),
            LineSpacing = block.Paragraph.LineSpacing, SpaceBefore = block.Paragraph.SpaceBefore,
            SpaceAfter = block.Paragraph.SpaceAfter, IndentLevel = (int)Math.Round(block.Paragraph.IndentLeft / 24)
        };
        foreach (var run in block.Runs)
            output.Runs.Add(new HavenRichTextRun
            {
                Text = run.Text, Bold = run.Bold, Italic = run.Italic, Underline = run.Underline,
                StrikeThrough = run.StrikeThrough, FontFamily = run.FontFamily, FontSize = run.FontSize,
                Foreground = run.Foreground == NotesTextRun.AutomaticInk ? "" : run.Foreground, Background = run.Background
            });
        if (output.Runs.Count > 0) output.PlainText = string.Concat(output.Runs.Select(run => run.Text));
        return output;
    }

    private static HavenRichBlockKind ListKind(NotesListKind kind) => kind switch
    {
        NotesListKind.Numbered => HavenRichBlockKind.NumberedList,
        NotesListKind.Checklist => HavenRichBlockKind.Checklist,
        _ => HavenRichBlockKind.BulletList
    };

    public static HavenRichTable ImportTable(NotesTableData source)
    {
        var grid = DocumentTable.Expand(source);
        var owners = DocumentTable.Anchors(grid);
        var format = grid.Format ?? new DocumentTableFormat();
        var result = new HavenRichTable
        {
            HasHeaderRow = grid.HeaderRow, HasHeaderColumn = format.HeaderColumn,
            AlternatingRows = format.AlternatingRows, Background = format.Background, BorderColor = format.BorderColor,
            BorderWidth = format.BorderWidth, BorderStyle = Parse<HavenRichBorderStyle>(format.BorderStyle),
            CornerRadius = format.CornerRadius, Alignment = Parse<HavenRichAlignment>(format.Alignment),
            Width = format.Width, ColumnWidths = [.. format.ColumnWidths ?? []], RowHeights = [.. format.RowHeights ?? []]
        };
        for (var y = 0; y < owners.GetLength(0); y++)
        {
            var row = new HavenRichTableRow();
            result.Rows.Add(row);
            for (var x = 0; x < owners.GetLength(1); x++)
            {
                var anchor = owners[y, x];
                var cell = grid.Rows[y].Cells[x];
                var style = cell.Format ?? new DocumentCellFormat();
                row.Cells.Add(new HavenRichTableCell
                {
                    Text = cell.Text, RowSpan = cell.RowSpan, ColumnSpan = cell.ColumnSpan,
                    CoveredByCellId = anchor == (y, x) ? null : result.Rows[anchor.Row].Cells[anchor.Column].Id,
                    Background = cell.Background, Foreground = style.Foreground, Bold = style.Bold, Italic = style.Italic,
                    Underline = style.Underline, Baseline = Parse<HavenRichBaseline>(style.Baseline),
                    AlignmentH = Parse<HavenRichAlignment>(style.Alignment),
                    AlignmentV = Parse<HavenRichCellVerticalAlignment>(cell.VerticalAlignment)
                });
            }
        }
        return result;
    }
}
