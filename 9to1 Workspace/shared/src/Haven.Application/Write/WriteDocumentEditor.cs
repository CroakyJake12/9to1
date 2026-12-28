using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public enum WriteCharacterFormat { Bold, Italic, Underline, StrikeThrough }
public sealed record WriteFindResult(Guid BlockId, string Kind, string Snippet, int Offset);

/// <summary>Framework-neutral word-processing operations over Haven's persisted Notes document model.</summary>
public sealed partial class WriteDocumentEditor
{
    private const int HistoryLimit = 50;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private sealed record HistoryEntry(NotesDocument Content, WriteDocumentPosition Caret, WriteDocumentPosition? Anchor, Guid? Selected);
    private readonly List<HistoryEntry> _undo = [];
    private readonly List<HistoryEntry> _redo = [];
    private HistoryEntry Capture() => new(Clone(Document), DocumentCaret, DocumentAnchor, SelectedBlockId);

    public WriteDocumentEditor(NotesDocument document) : this(document, null) { }

    public WriteDocumentEditor(NotesDocument document, Guid? pageScopeId) : this(document, pageScopeId, false) { }

    /// <summary>Explicit selection-only initialization for read/navigation surfaces.
    /// This changes no permission or edit capability and never normalizes live source runs.</summary>
    public WriteDocumentEditor(NotesDocument document, Guid? pageScopeId, bool initializeWithoutNormalization)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        if (pageScopeId is { } pageId && !document.Sections.SelectMany(section => section.Pages).Any(page => page.Id == pageId))
            throw new ArgumentException("The editor page must belong to this document.", nameof(pageScopeId));
        PageScopeId = pageScopeId;
        if (Blocks().FirstOrDefault() is { } first)
        {
            if (initializeWithoutNormalization) SelectWithoutNormalization(first, 0, 0);
            else SelectBlock(first.Id); // Existing constructor behavior remains unchanged.
        }
    }

    public event EventHandler? Changed;
    public NotesDocument Document { get; }

    /// <summary>
    /// Current editing mode (Specification V8 s8.B.b.i.5). Defaults to Edit so
    /// existing hosts keep their behaviour until they opt in.
    /// </summary>
    public WriteEditingMode Mode { get; private set; } = WriteEditingMode.Edit;

    /// <summary>True only in Edit mode, where authorised changes apply directly.</summary>
    public bool AllowsDirectEdit => Mode == WriteEditingMode.Edit;

    /// <summary>
    /// Changes the editing mode, retaining the document, caret, selection,
    /// pending suggestions and comments (s8.B.b.i.5). Mode is session state,
    /// not document content, so it adds no undo entry and does not dirty the
    /// document.
    /// </summary>
    public bool SetMode(WriteEditingMode mode)
    {
        if (!Enum.IsDefined(mode) || Mode == mode) return false;
        _typingFormat = null;
        Mode = mode;
        return true;
    }

    /// <summary>
    /// Current document view (s8.B.b.ii.4), derived from the persisted layout
    /// so a view chosen in any host is restored on open.
    /// </summary>
    public WriteDocumentView View => WriteDocumentViewMapping.GetView(Document);

    /// <summary>
    /// Selects Continuous, Pages or Book. Preserves the document, current
    /// section, caret or range, comments and review state because it changes
    /// presentation state only, and it never creates another document. The
    /// view is persisted with the document so reopening restores it
    /// (s8.B.b.i.2). Not an undoable content edit.
    /// </summary>
    public bool SetView(WriteDocumentView view)
    {
        if (!Enum.IsDefined(view) || View == view) return false;
        WriteDocumentViewMapping.Apply(Document, view);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
    /// <summary>Optional presentation scope. The canonical document and save identity remain unchanged.</summary>
    public Guid? PageScopeId { get; }
    public Guid? SelectedBlockId { get; private set; }
    public Guid? SelectedTableCellId { get; private set; }
    public int ActiveRunIndex { get; private set; }
    public int CaretIndex { get; private set; }
    public int SelectionStart { get; private set; }
    public int SelectionEnd { get; private set; }
    public bool HasSelection => SelectionEnd > SelectionStart;
    public string SelectedText => SelectedBlock is { } block && HasSelection ? EditableText(block).Substring(SelectionStart, SelectionEnd - SelectionStart) : SelectedBlock is { } selected ? EditableText(selected) : string.Empty;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public NotesBlock? SelectedBlock => SelectedBlockId is { } id ? Blocks().FirstOrDefault(block => block.Id == id) : null;
    public NotesTextRun? ActiveRun => SelectedBlock is { } block ? RunAt(block, ActiveRunIndex) : null;
    public NotesStatistics Statistics => NotesTextStatistics.Calculate(Document);
    public IReadOnlyList<NotesBlock> Blocks() => Document.Sections.SelectMany(section => section.Pages)
        .Where(page => PageScopeId is null || page.Id == PageScopeId).SelectMany(page => page.Blocks.OrderBy(block => block.Order)).ToArray();

    public void SelectBlock(Guid blockId, int caretIndex = 0, int? selectionStart = null, int? selectionEnd = null)
    {
        var block = Blocks().FirstOrDefault(candidate => candidate.Id == blockId);
        if (block is null) return;
        var length = EditableText(block).Length;
        _typingFormat = null;
        SelectedTableCellId = null;
        SelectedBlockId = block.Id;
        CaretIndex = Math.Clamp(caretIndex, 0, length);
        var start = Math.Clamp(selectionStart ?? CaretIndex, 0, length);
        var end = Math.Clamp(selectionEnd ?? CaretIndex, 0, length);
        SelectionStart = Math.Min(start, end);
        SelectionEnd = Math.Max(start, end);
        ActiveRunIndex = RunIndexAtCaret(block, CaretIndex);
        _documentCaret = new WriteDocumentPosition(block.Id, CaretIndex);
        _documentAnchor = null;
    }

    public void SelectTableCell(Guid blockId, Guid cellId)
    {
        var block = Blocks().FirstOrDefault(candidate => candidate.Id == blockId);
        if (block?.Table?.Rows.SelectMany(row => row.Cells).Any(cell => cell.Id == cellId) != true) return;
        _typingFormat = null;
        SelectedBlockId = block.Id; SelectedTableCellId = cellId; SelectionStart = SelectionEnd = CaretIndex = 0; ActiveRunIndex = 0;
        _documentCaret = new WriteDocumentPosition(block.Id, 0);
        _documentAnchor = null;
    }

    public void SetTitle(string title)
    {
        var next = string.IsNullOrWhiteSpace(title) ? "Untitled document" : title;
        if (Document.Title == next) return;
        Mutate(() => Document.Title = next, "Changed title");
    }

    public void ReplaceSelectedText(string text, int caretIndex)
    {
        if (SelectedBlock is not { } block || block.Kind is not (NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code)) return;
        if (Mode == WriteEditingMode.View) return;
        if (Mode == WriteEditingMode.Suggest)
        {
            var nextText = text ?? string.Empty;
            var current = EditableText(block);
            if (current != nextText) ProposeBlockTextCore(block, nextText);
            return;
        }
        var next = text ?? string.Empty;
        if (EditableText(block) == next) { CaretIndex = Math.Max(0, caretIndex); ActiveRunIndex = RunIndexAtCaret(block, CaretIndex); return; }
        Mutate(() => ReplaceTextPreservingRuns(block, next), "Edited text");
        CaretIndex = Math.Clamp(caretIndex, 0, next.Length); SelectionStart = SelectionEnd = CaretIndex; ActiveRunIndex = RunIndexAtCaret(block, CaretIndex);
    }

    public void ApplyStyle(string styleId)
    {
        if (!AllowsDirectEdit) return;
        var style = AvailableStyles.FirstOrDefault(value => value.Id.Equals(styleId, StringComparison.OrdinalIgnoreCase));
        var blocks = ParagraphsInSelection().ToArray();
        if (style is null || blocks.Length == 0) return;
        Mutate(() =>
        {
            _typingFormat = null;
            RegisterStyle(style);
            foreach (var block in blocks) WriteNamedStyleOperations.Apply(block, style);
        }, "Applied style " + style.Name);
    }

    public void ToggleCharacter(WriteCharacterFormat format)
    {
        if (Mode == WriteEditingMode.View) return;
        if (Mode == WriteEditingMode.Suggest) { ProposeToggleCharacter(format); return; }
        if (HasDocumentSelection)
        {
            var current = SelectedRuns().ToArray();
            if (current.Length == 0) return;
            var enable = format switch
            {
                WriteCharacterFormat.Bold => current.Any(run => !run.Bold),
                WriteCharacterFormat.Italic => current.Any(run => !run.Italic),
                WriteCharacterFormat.Underline => current.Any(run => !run.Underline),
                WriteCharacterFormat.StrikeThrough => current.Any(run => !run.StrikeThrough),
                _ => true
            };
            Mutate(() =>
            {
                foreach (var selected in SelectedRuns(splitBoundaries: true))
                {
                    switch (format)
                    {
                        case WriteCharacterFormat.Bold: selected.Bold = enable; break;
                        case WriteCharacterFormat.Italic: selected.Italic = enable; break;
                        case WriteCharacterFormat.Underline: selected.Underline = enable; break;
                        case WriteCharacterFormat.StrikeThrough: selected.StrikeThrough = enable; break;
                    }
                }
            }, "Changed character formatting");
            return;
        }
        SetRun(run => SetCharacter(run, format, !CharacterEnabled(run, format)), "Changed character formatting");
    }

    public void ToggleSelectionCharacter(WriteCharacterFormat format)
    {
        if (Mode == WriteEditingMode.Suggest) { ProposeToggleCharacter(format); return; }
        if (HasDocumentSelection || !HasSelection) { ToggleCharacter(format); return; }
        if (SelectedBlock is not { } block || !TryActiveRun(out var run)) return;
        // Decide from the whole range before splitting, so mixed marks enable
        // consistently and the undo preimage retains its original run boundaries.
        var value = SelectedFormattingRuns(block, splitBoundaries: false)
            .Any(selected => !CharacterEnabled(selected, format));
        Mutate(() =>
        {
            ApplyCharacterFormatting(block, run, format, value);
            ActiveRunIndex = RunIndexAtCaret(block, CaretIndex);
        }, nameof(ToggleSelectionCharacter));
    }

    public void SetFontFamily(string value) => SetRun(run => run.FontFamily = string.IsNullOrWhiteSpace(value) ? "Montserrat" : value.Trim(), "Changed font");
    public void SetFontFace(string family, int weight)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        if (weight is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(weight));
        SetRun(run =>
        {
            run.FontFamily = family.Trim();
            run.Bold = weight >= 600;
            run.FontWeight = weight;
        }, "Changed font weight");
    }
    public void SetFontSize(double value) => SetRun(run => run.FontSize = Math.Clamp(Finite(value, run.FontSize), 4, 300), "Changed font size");
    public void SetForeground(string value) => SetRun(run => run.Foreground = NormaliseColour(value, run.Foreground), "Changed text colour");
    public void SetBackground(string value) => SetRun(run => run.Background = NormaliseColour(value, run.Background), "Changed highlight");
    public void SetLink(string? value)
    {
        var destination = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (destination != null && SafeLink(destination) == null) return;
        SetRun(run => run.Link = destination, "Changed link");
    }

    public bool SplitRunAtCaret()
    {
        if (SelectedBlock is not { } block) return false; EnsureRuns(block); ActiveRunIndex = RunIndexAtCaret(block, CaretIndex); var start = block.Runs.Take(ActiveRunIndex).Sum(run => run.Text.Length); var run = block.Runs[ActiveRunIndex]; var local = Math.Clamp(CaretIndex - start, 0, run.Text.Length); if (local <= 0 || local >= run.Text.Length) return false;
        Mutate(() => { var after = CloneRun(run); after.Id = Guid.NewGuid(); after.Text = run.Text[local..]; run.Text = run.Text[..local]; block.Runs.Insert(ActiveRunIndex + 1, after); block.PlainText = string.Concat(block.Runs.Select(value => value.Text)); ActiveRunIndex++; }, "Split formatted text run"); return true;
    }

    public bool MergeRunWithPrevious()
    {
        if (SelectedBlock is not { } block) return false; EnsureRuns(block); if (ActiveRunIndex <= 0 || ActiveRunIndex >= block.Runs.Count) return false;
        Mutate(() => { var previous = block.Runs[ActiveRunIndex - 1]; previous.Text += block.Runs[ActiveRunIndex].Text; block.Runs.RemoveAt(ActiveRunIndex); ActiveRunIndex--; block.PlainText = string.Concat(block.Runs.Select(value => value.Text)); }, "Merged formatted text runs"); return true;
    }

    public void SetAlignment(NotesTextAlignment value) => SetParagraph(format => format.Alignment = value, "Changed paragraph alignment");
    public void SetLineSpacing(double value) => SetParagraph(format => format.LineSpacing = Math.Clamp(Finite(value, format.LineSpacing), .5, 10), "Changed line spacing");
    public void SetLeftIndent(double value) => SetParagraph(format => format.IndentLeft = Math.Clamp(Finite(value, format.IndentLeft), 0, 1000), "Changed left indent");
    public void SetFirstLineIndent(double value) => SetParagraph(format => format.FirstLineIndent = Math.Clamp(Finite(value, format.FirstLineIndent), -1000, 1000), "Changed first-line indent");
    public void SetSpaceAfter(double value) => SetParagraph(format => format.SpaceAfter = Math.Clamp(Finite(value, format.SpaceAfter), 0, 1000), "Changed paragraph spacing");
    public void SetSpaceBefore(double value) => SetParagraph(format => format.SpaceBefore = Math.Clamp(Finite(value, format.SpaceBefore), 0, 1000), "Changed paragraph spacing before");
    public void SetKeepWithNext(bool value) => SetParagraph(format => format.KeepWithNext = value, value ? "Kept paragraph with next" : "Released paragraph from next");
    public void SetKeepLinesTogether(bool value) => SetParagraph(format => format.KeepLinesTogether = value, value ? "Kept paragraph lines together" : "Released paragraph lines");
    public void SetWidowOrphanControl(bool value) => SetParagraph(format => format.WidowOrphanControl = value, value ? "Enabled widow/orphan control" : "Disabled widow/orphan control");

    public NotesBlock InsertBlock(NotesBlockKind kind, NotesListKind listKind = NotesListKind.Bulleted)
    {
        var page = PageForSelection(); var index = SelectedBlock is { } selected ? page.Blocks.IndexOf(selected) + 1 : page.Blocks.Count;
        var block = kind switch { NotesBlockKind.Heading => NotesBlock.Heading("Heading"), NotesBlockKind.Quote => new NotesBlock { Kind = NotesBlockKind.Quote, StyleId = "quote", PlainText = "Quote" }, NotesBlockKind.Code => new NotesBlock { Kind = NotesBlockKind.Code, StyleId = "code", PlainText = "Code" }, NotesBlockKind.List => new NotesBlock { Kind = NotesBlockKind.List, List = new NotesListData { Kind = listKind, Items = [new NotesListItem { Text = "List item" }] } }, NotesBlockKind.Table => NotesBlock.TableBlock(3, 3), NotesBlockKind.Equation => NotesBlock.EquationBlock(), NotesBlockKind.Divider => new NotesBlock { Kind = NotesBlockKind.Divider }, _ => NotesBlock.CreateParagraph() };
        Mutate(() => { page.Blocks.Insert(Math.Clamp(index, 0, page.Blocks.Count), block); Renumber(page); SelectedBlockId = block.Id; ActiveRunIndex = 0; CaretIndex = 0; }, "Inserted " + kind); return block;
    }

    public NotesBlock InsertTable(int rows, int columns)
    {
        var safeRows = Math.Clamp(rows, 1, 100); var safeColumns = Math.Clamp(columns, 1, 50); var page = PageForSelection(); var index = SelectedBlock is { } selected ? page.Blocks.IndexOf(selected) + 1 : page.Blocks.Count; var block = NotesBlock.TableBlock(safeRows, safeColumns);
        Mutate(() => { page.Blocks.Insert(Math.Clamp(index, 0, page.Blocks.Count), block); Renumber(page); SelectedBlockId = block.Id; SelectedTableCellId = block.Table?.Rows.FirstOrDefault()?.Cells.FirstOrDefault()?.Id; }, $"Inserted table {safeRows}x{safeColumns}"); return block;
    }

    public NotesBlock InsertPageBreak()
    {
        var page = PageForSelection(); var index = SelectedBlock is { } selected ? page.Blocks.IndexOf(selected) + 1 : page.Blocks.Count;
        var block = NotesBlock.CreateParagraph(); block.Paragraph.PageBreakBefore = true;
        Mutate(() => { page.Blocks.Insert(Math.Clamp(index, 0, page.Blocks.Count), block); Renumber(page); SelectedBlockId = block.Id; ActiveRunIndex = 0; CaretIndex = SelectionStart = SelectionEnd = 0; }, "Inserted page break");
        return block;
    }

    public NotesBlock InsertMedia(NotesMediaData media)
    {
        ArgumentNullException.ThrowIfNull(media); var page = PageForSelection(); var index = SelectedBlock is { } selected ? page.Blocks.IndexOf(selected) + 1 : page.Blocks.Count; var block = new NotesBlock { Kind = NotesBlockKind.Image, Media = media }; Mutate(() => { page.Blocks.Insert(Math.Clamp(index, 0, page.Blocks.Count), block); Renumber(page); SelectedBlockId = block.Id; }, "Inserted image"); return block;
    }

    public NotesBlock InsertCustomShape(DocumentVectorShape shape, Guid? gallerySourceId = null)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var page = PageForSelection();
        var index = SelectedBlock is { } selected ? page.Blocks.IndexOf(selected) + 1 : page.Blocks.Count;
        var block = new NotesBlock { Kind = NotesBlockKind.Shape, VectorShape = DocumentVectorShapes.CloneForInsertion(shape, gallerySourceId) };
        Mutate(() => { page.Blocks.Insert(Math.Clamp(index, 0, page.Blocks.Count), block); Renumber(page); SelectedBlockId = block.Id; ActiveRunIndex = 0; CaretIndex = 0; }, "Inserted custom vector shape");
        return block;
    }

    public bool UpdateSelectedCustomShape(Action<DocumentVectorShapeEditor> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (SelectedBlock?.VectorShape is not { } shape) return false;
        var vectorEditor = new DocumentVectorShapeEditor(DocumentVectorShapes.Clone(shape));
        edit(vectorEditor);
        Mutate(() => SelectedBlock!.VectorShape = DocumentVectorShapes.Clone(vectorEditor.Shape), "Edited custom vector shape");
        return true;
    }

    public bool DeleteSelected() { if (SelectedBlock is not { } block) return false; var page = PageFor(block); if (page.Blocks.Count <= 1) return false; var index = page.Blocks.IndexOf(block); Mutate(() => { page.Blocks.Remove(block); Renumber(page); SelectedBlockId = page.Blocks[Math.Clamp(index - 1, 0, page.Blocks.Count - 1)].Id; }, "Deleted block"); return true; }
    public bool MoveSelected(int direction) { if (SelectedBlock is not { } block || direction == 0) return false; var page = PageFor(block); var index = page.Blocks.IndexOf(block); var target = Math.Clamp(index + Math.Sign(direction), 0, page.Blocks.Count - 1); if (target == index) return false; Mutate(() => { page.Blocks.RemoveAt(index); page.Blocks.Insert(target, block); Renumber(page); }, direction < 0 ? "Moved block up" : "Moved block down"); return true; }

    public void SetListKind(NotesListKind kind) { if (SelectedBlock?.List is not { } list) return; Mutate(() => list.Kind = kind, "Changed list type"); }
    public void SetListStart(int startNumber) { if (SelectedBlock?.List is not { } list) return; Mutate(() => list.StartNumber = Math.Clamp(startNumber, 1, 100000), "Changed list start value"); }
    public void AddListItem() { if (SelectedBlock?.List is not { } list) return; Mutate(() => list.Items.Add(new NotesListItem { Text = "New item" }), "Added list item"); }
    public void UpdateListItem(Guid itemId, string text) { if (SelectedBlock?.List?.Items.FirstOrDefault(value => value.Id == itemId) is not { } item || item.Text == text) return; Mutate(() => item.Text = text ?? string.Empty, "Edited list item"); }
    public void ToggleListItem(Guid itemId, bool value) { if (SelectedBlock?.List?.Items.FirstOrDefault(item => item.Id == itemId) is not { } item || item.Checked == value) return; Mutate(() => item.Checked = value, "Changed checklist item"); }
    public void SetListItemLevel(Guid itemId, int level) { if (SelectedBlock?.List?.Items.FirstOrDefault(item => item.Id == itemId) is not { } item) return; var next = Math.Clamp(level, 0, 8); if (item.Level == next) return; Mutate(() => item.Level = next, "Changed list nesting"); }

    private (int Row, int Column) TableCellPosition(NotesTableData table) { if (SelectedTableCellId is { } selected) for (var row = 0; row < table.Rows.Count; row++) for (var column = 0; column < table.Rows[row].Cells.Count; column++) if (table.Rows[row].Cells[column].Id == selected) return (row, column); return (Math.Max(0, table.Rows.Count - 1), Math.Max(0, table.Rows.FirstOrDefault()?.Cells.Count - 1 ?? 0)); }

    public void UpdateTableCell(Guid cellId, string text) { if (SelectedBlock?.Table?.Rows.SelectMany(row => row.Cells).FirstOrDefault(cell => cell.Id == cellId) is not { } cell) return; SelectedTableCellId = cellId; if (cell.Text == text) return; Mutate(() => cell.Text = text ?? string.Empty, "Edited table cell"); }
    public void AddTableRow()
    {
        if (SelectedBlock?.Table is not { } table || table.Rows.Count == 0) return;
        var (rowIndex, _) = TableCellPosition(table);
        Mutate(() =>
        {
            var row = new NotesTableRow();
            var columns = table.Rows.Max(value => value.Cells.Count);
            for (var i = 0; i < columns; i++) row.Cells.Add(new NotesTableCell());
            table.Rows.Insert(Math.Clamp(rowIndex + 1, 0, table.Rows.Count), row);
            SelectedTableCellId = row.Cells.FirstOrDefault()?.Id;
        }, "Added table row");
    }

    public void AddTableColumn()
    {
        if (SelectedBlock?.Table is not { } table || table.Rows.Count == 0) return;
        var (_, columnIndex) = TableCellPosition(table);
        Mutate(() =>
        {
            foreach (var row in table.Rows)
            {
                var insertion = Math.Clamp(columnIndex + 1, 0, row.Cells.Count);
                row.Cells.Insert(insertion, new NotesTableCell());
            }
            SelectedTableCellId = table.Rows[0].Cells[Math.Clamp(columnIndex + 1, 0, table.Rows[0].Cells.Count - 1)].Id;
        }, "Added table column");
    }

    public void RemoveTableRow()
    {
        if (SelectedBlock?.Table is not { Rows.Count: > 1 } table) return;
        var (rowIndex, columnIndex) = TableCellPosition(table);
        Mutate(() =>
        {
            table.Rows.RemoveAt(Math.Clamp(rowIndex, 0, table.Rows.Count - 1));
            var nextRow = Math.Clamp(rowIndex, 0, table.Rows.Count - 1);
            SelectedTableCellId = table.Rows[nextRow].Cells[Math.Clamp(columnIndex, 0, table.Rows[nextRow].Cells.Count - 1)].Id;
        }, "Removed table row");
    }

    public void RemoveTableColumn()
    {
        if (SelectedBlock?.Table is not { } table || table.Rows.Count == 0 || table.Rows.Any(row => row.Cells.Count <= 1)) return;
        var (rowIndex, columnIndex) = TableCellPosition(table);
        Mutate(() =>
        {
            foreach (var row in table.Rows) row.Cells.RemoveAt(Math.Clamp(columnIndex, 0, row.Cells.Count - 1));
            var nextRow = Math.Clamp(rowIndex, 0, table.Rows.Count - 1);
            SelectedTableCellId = table.Rows[nextRow].Cells[Math.Clamp(columnIndex, 0, table.Rows[nextRow].Cells.Count - 1)].Id;
        }, "Removed table column");
    }

    public bool MergeTableCellRight()
    {
        if (SelectedBlock?.Table is not { } table) return false;
        var (rowIndex, columnIndex) = TableCellPosition(table);
        if (rowIndex < 0 || rowIndex >= table.Rows.Count || columnIndex < 0 || columnIndex + 1 >= table.Rows[rowIndex].Cells.Count) return false;
        var row = table.Rows[rowIndex];
        var cell = row.Cells[columnIndex];
        var next = row.Cells[columnIndex + 1];
        Mutate(() =>
        {
            if (!string.IsNullOrWhiteSpace(next.Text))
                cell.Text = string.IsNullOrWhiteSpace(cell.Text) ? next.Text : cell.Text + " " + next.Text;
            cell.ColumnSpan = Math.Max(1, cell.ColumnSpan) + Math.Max(1, next.ColumnSpan);
            row.Cells.RemoveAt(columnIndex + 1);
            SelectedTableCellId = cell.Id;
        }, "Merged table cells");
        return true;
    }

    public bool SplitTableCell()
    {
        if (SelectedBlock?.Table is not { } table) return false;
        var (rowIndex, columnIndex) = TableCellPosition(table);
        if (rowIndex < 0 || rowIndex >= table.Rows.Count || columnIndex < 0 || columnIndex >= table.Rows[rowIndex].Cells.Count) return false;
        var row = table.Rows[rowIndex];
        var cell = row.Cells[columnIndex];
        if (cell.ColumnSpan <= 1) return false;
        var span = cell.ColumnSpan;
        Mutate(() =>
        {
            cell.ColumnSpan = 1;
            for (var i = 1; i < span; i++) row.Cells.Insert(columnIndex + i, new NotesTableCell());
            SelectedTableCellId = cell.Id;
        }, "Split table cell");
        return true;
    }

    public void UpdateEquation(string source, string alternative) { if (SelectedBlock?.Equation is not { } equation) return; if (equation.Source == source && equation.AccessibleAlternative == alternative) return; Mutate(() => { equation.Source = source ?? string.Empty; equation.AccessibleAlternative = alternative ?? string.Empty; equation.RenderedText = equation.Source; equation.Error = string.Empty; }, "Edited equation"); }
    public void UpdateMedia(string alt, string caption, string wrapping) { if (SelectedBlock?.Media is not { } media) return; Mutate(() => { media.AltText = alt ?? string.Empty; media.Caption = caption ?? string.Empty; if (!string.IsNullOrWhiteSpace(wrapping)) media.Wrapping = wrapping; }, "Edited image properties"); }

    public bool ResizeSelectedMedia(double width, double height)
    {
        if (SelectedBlock?.Media is not { } media) return false;
        var nextWidth = Math.Clamp(Finite(width, media.Width), 24, 10_000);
        var nextHeight = Math.Clamp(Finite(height, media.Height), 24, 10_000);
        if (Math.Abs(nextWidth - media.Width) < .001 && Math.Abs(nextHeight - media.Height) < .001) return false;
        Mutate(() => { media.Width = nextWidth; media.Height = nextHeight; }, "Resized media");
        return true;
    }

    public bool RotateSelectedMedia(double deltaDegrees)
    {
        if (SelectedBlock?.Media is not { } media || !double.IsFinite(deltaDegrees) || Math.Abs(deltaDegrees) < .001) return false;
        Mutate(() =>
        {
            var next = (media.Rotation + deltaDegrees) % 360;
            if (next > 180) next -= 360;
            if (next <= -180) next += 360;
            media.Rotation = next;
        }, "Rotated media");
        return true;
    }

    public bool SetSelectedMediaCrop(double left, double top, double right, double bottom)
    {
        if (SelectedBlock?.Media is not { } media) return false;
        left = Math.Clamp(Finite(left, media.CropLeft), 0, .95);
        top = Math.Clamp(Finite(top, media.CropTop), 0, .95);
        right = Math.Clamp(Finite(right, media.CropRight), 0, .95);
        bottom = Math.Clamp(Finite(bottom, media.CropBottom), 0, .95);
        if (left + right >= .99 || top + bottom >= .99) return false;
        if (Math.Abs(left - media.CropLeft) < .001 && Math.Abs(top - media.CropTop) < .001 && Math.Abs(right - media.CropRight) < .001 && Math.Abs(bottom - media.CropBottom) < .001) return false;
        Mutate(() => { media.CropLeft = left; media.CropTop = top; media.CropRight = right; media.CropBottom = bottom; }, "Cropped media");
        return true;
    }

    public bool MergeTableCellRight(Guid cellId)
    {
        if (SelectedBlock?.Table is not { } table) return false;
        foreach (var row in table.Rows)
        {
            var index = row.Cells.FindIndex(cell => cell.Id == cellId);
            if (index < 0 || index >= row.Cells.Count - 1) continue;
            var cell = row.Cells[index];
            var next = row.Cells[index + 1];
            Mutate(() =>
            {
                cell.ColumnSpan = Math.Clamp(cell.ColumnSpan + Math.Max(1, next.ColumnSpan), 1, 50);
                if (!string.IsNullOrWhiteSpace(next.Text)) cell.Text = string.IsNullOrWhiteSpace(cell.Text) ? next.Text : cell.Text + Environment.NewLine + next.Text;
                row.Cells.RemoveAt(index + 1);
            }, "Merged table cells");
            return true;
        }
        return false;
    }

    public bool SplitTableCell(Guid cellId)
    {
        if (SelectedBlock?.Table is not { } table) return false;
        foreach (var row in table.Rows)
        {
            var index = row.Cells.FindIndex(cell => cell.Id == cellId);
            if (index < 0) continue;
            var cell = row.Cells[index];
            if (cell.ColumnSpan <= 1) return false;
            Mutate(() =>
            {
                cell.ColumnSpan--;
                row.Cells.Insert(index + 1, new NotesTableCell { Background = cell.Background, VerticalAlignment = cell.VerticalAlignment });
            }, "Split table cell");
            return true;
        }
        return false;
    }

    public bool SetTableCellBackground(Guid cellId, string colour)
    {
        if (SelectedBlock?.Table?.Rows.SelectMany(row => row.Cells).FirstOrDefault(cell => cell.Id == cellId) is not { } cell) return false;
        var next = NormaliseColour(colour, cell.Background);
        if (cell.Background.Equals(next, StringComparison.OrdinalIgnoreCase)) return false;
        Mutate(() => cell.Background = next, "Changed table cell background");
        return true;
    }

    public void SetPagePreset(string preset) => Mutate(() => { if (preset.Equals("Letter", StringComparison.OrdinalIgnoreCase)) { Document.PageSetup.WidthPoints = 612; Document.PageSetup.HeightPoints = 792; } else { Document.PageSetup.WidthPoints = 595; Document.PageSetup.HeightPoints = 842; } ApplyOrientation(Document.PageSetup.Orientation); }, "Changed page size");
    public void SetOrientation(string orientation) => Mutate(() => ApplyOrientation(orientation), "Changed page orientation");
    public void SetMargins(double points) => Mutate(() => { var value = Math.Clamp(Finite(points, 72), 0, 1000); Document.PageSetup.MarginTopPoints = value; Document.PageSetup.MarginRightPoints = value; Document.PageSetup.MarginBottomPoints = value; Document.PageSetup.MarginLeftPoints = value; }, "Changed page margins");
    /// <summary>Sets individual page margins in points (s8.B.b.ii.7); each value is clamped to the supported range and the change is one undoable edit.</summary>
    public void SetMargins(double topPoints, double bottomPoints, double leftPoints, double rightPoints) => Mutate(() => { Document.PageSetup.MarginTopPoints = Math.Clamp(Finite(topPoints, Document.PageSetup.MarginTopPoints), 0, 1000); Document.PageSetup.MarginBottomPoints = Math.Clamp(Finite(bottomPoints, Document.PageSetup.MarginBottomPoints), 0, 1000); Document.PageSetup.MarginLeftPoints = Math.Clamp(Finite(leftPoints, Document.PageSetup.MarginLeftPoints), 0, 1000); Document.PageSetup.MarginRightPoints = Math.Clamp(Finite(rightPoints, Document.PageSetup.MarginRightPoints), 0, 1000); }, "Changed page margins");
    /// <summary>Applies a complete page layout (size, orientation, margins) as one undoable change (s8.B.b.ii.7). Returns false without changing anything when dimensions are outside the supported range.</summary>
    public bool ApplyPageLayout(double widthPoints, double heightPoints, string orientation, double topPoints, double bottomPoints, double leftPoints, double rightPoints)
    {
        if (!double.IsFinite(widthPoints) || !double.IsFinite(heightPoints) || widthPoints < 72 || heightPoints < 72 || widthPoints > 5760 || heightPoints > 5760) return false;
        Mutate(() =>
        {
            Document.PageSetup.WidthPoints = widthPoints;
            Document.PageSetup.HeightPoints = heightPoints;
            Document.PageSetup.MarginTopPoints = Math.Clamp(Finite(topPoints, Document.PageSetup.MarginTopPoints), 0, 1000);
            Document.PageSetup.MarginBottomPoints = Math.Clamp(Finite(bottomPoints, Document.PageSetup.MarginBottomPoints), 0, 1000);
            Document.PageSetup.MarginLeftPoints = Math.Clamp(Finite(leftPoints, Document.PageSetup.MarginLeftPoints), 0, 1000);
            Document.PageSetup.MarginRightPoints = Math.Clamp(Finite(rightPoints, Document.PageSetup.MarginRightPoints), 0, 1000);
            ApplyOrientation(orientation);
        }, "Changed page layout");
        return true;
    }
    /// <summary>Effective page setup for a section: its own setup when set, otherwise the document setup (s8.B.b.ii.7).</summary>
    public NotesPageSetup EffectivePageSetup(NotesSection section) =>
        section?.PageSetup ?? Document.PageSetup;

    /// <summary>Applies a complete page layout to one section as one undoable change (s8.B.b.ii.7 scope = selected section). Returns false without changing anything for invalid dimensions or an unknown section.</summary>
    public bool ApplyPageLayoutToSection(Guid sectionId, double widthPoints, double heightPoints, string orientation, double topPoints, double bottomPoints, double leftPoints, double rightPoints)
    {
        var section = Document.Sections.FirstOrDefault(value => value.Id == sectionId);
        if (section is null) return false;
        if (!double.IsFinite(widthPoints) || !double.IsFinite(heightPoints) || widthPoints < 72 || heightPoints < 72 || widthPoints > 5760 || heightPoints > 5760) return false;
        Mutate(() =>
        {
            section.PageSetup ??= ClonePageSetup(Document.PageSetup);
            section.PageSetup.WidthPoints = widthPoints;
            section.PageSetup.HeightPoints = heightPoints;
            section.PageSetup.MarginTopPoints = Math.Clamp(Finite(topPoints, section.PageSetup.MarginTopPoints), 0, 1000);
            section.PageSetup.MarginBottomPoints = Math.Clamp(Finite(bottomPoints, section.PageSetup.MarginBottomPoints), 0, 1000);
            section.PageSetup.MarginLeftPoints = Math.Clamp(Finite(leftPoints, section.PageSetup.MarginLeftPoints), 0, 1000);
            section.PageSetup.MarginRightPoints = Math.Clamp(Finite(rightPoints, section.PageSetup.MarginRightPoints), 0, 1000);
            var landscape = orientation.Equals("Landscape", StringComparison.OrdinalIgnoreCase);
            section.PageSetup.Orientation = landscape ? "Landscape" : "Portrait";
            var shortSide = Math.Min(section.PageSetup.WidthPoints, section.PageSetup.HeightPoints);
            var longSide = Math.Max(section.PageSetup.WidthPoints, section.PageSetup.HeightPoints);
            section.PageSetup.WidthPoints = landscape ? longSide : shortSide;
            section.PageSetup.HeightPoints = landscape ? shortSide : longSide;
        }, "Changed section page layout");
        return true;
    }

    private static NotesPageSetup ClonePageSetup(NotesPageSetup source) => new()
    {
        WidthPoints = source.WidthPoints,
        HeightPoints = source.HeightPoints,
        MarginTopPoints = source.MarginTopPoints,
        MarginRightPoints = source.MarginRightPoints,
        MarginBottomPoints = source.MarginBottomPoints,
        MarginLeftPoints = source.MarginLeftPoints,
        Orientation = source.Orientation,
        ColumnWeights = source.ColumnWeights?.ToArray(),
        ColumnGapPoints = source.ColumnGapPoints,
        Background = source.Background,
        ShowPageNumbers = source.ShowPageNumbers,
        PageNumberFormat = source.PageNumberFormat,
        PageNumberStart = source.PageNumberStart
    };

    /// <summary>Sets a custom page size in points (s8.B.b.ii.7); unsupported dimensions stay editable values in the Layout pane rather than being discarded here beyond the supported clamp.</summary>
    public bool SetPageSize(double widthPoints, double heightPoints) { if (!double.IsFinite(widthPoints) || !double.IsFinite(heightPoints) || widthPoints < 72 || heightPoints < 72 || widthPoints > 5760 || heightPoints > 5760) return false; Mutate(() => { Document.PageSetup.WidthPoints = widthPoints; Document.PageSetup.HeightPoints = heightPoints; ApplyOrientation(Document.PageSetup.Orientation); }, "Changed page size"); return true; }
    /// <summary>Sets the document page background colour (Document tools theme presets, s8.B.b.i.4); authored content is unchanged.</summary>
    public void SetPageBackground(string? color)
    {
        var next = NormaliseColour(color ?? string.Empty, Document.PageSetup.Background);
        if (Document.PageSetup.Background == next) return;
        Mutate(() => Document.PageSetup.Background = next, "Changed page background");
    }

    public void SetPageNumbers(bool value) { if (Document.PageSetup.ShowPageNumbers == value) return; Mutate(() => Document.PageSetup.ShowPageNumbers = value, "Changed page numbers"); }
    public void SetLayout(NotesLayoutMode value) { if (Document.LayoutMode == value) return; Mutate(() => Document.LayoutMode = value, "Changed document layout"); }

    public IReadOnlyList<WriteFindResult> Find(string query) => Find(query, int.MaxValue);

    /// <summary>The same canonical search text, offsets and ordering with a strict result bound.</summary>
    public IReadOnlyList<WriteFindResult> Find(string query, int maximumResults)
    {
        if (maximumResults < 1) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        if (string.IsNullOrWhiteSpace(query)) return [];
        var results = new List<WriteFindResult>();
        foreach (var block in Blocks())
        {
            var text = SearchText(block); var start = 0;
            while ((start = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var left = Math.Max(0, start - 25); var length = Math.Min(text.Length - left, query.Length + 50);
                results.Add(new WriteFindResult(block.Id, block.Kind.ToString(), text.Substring(left, length), start));
                if (results.Count == maximumResults) return results;
                start += Math.Max(1, query.Length);
            }
        }
        return results;
    }

    /// <summary>Rechecks an actual current match before semantic navigation. Search
    /// observations are not grants. List/table/media matches select the whole block;
    /// text matches select their exact range without initializing or splitting runs.</summary>
    public bool SelectFindResult(WriteFindResult result, string query)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (string.IsNullOrWhiteSpace(query)) return false;
        var block = Blocks().FirstOrDefault(value => value.Id == result.BlockId);
        if (block is null || result.Kind != block.Kind.ToString()) return false;
        var text = SearchText(block);
        if (result.Offset < 0 || query.Length > text.Length || result.Offset > text.Length - query.Length ||
            !text.AsSpan(result.Offset, query.Length).Equals(query.AsSpan(), StringComparison.OrdinalIgnoreCase)) return false;
        if (IsTextBlock(block)) SelectWithoutNormalization(block, result.Offset, result.Offset + query.Length);
        else SelectWithoutNormalization(block, 0, 0);
        return true;
    }

    private void SelectWithoutNormalization(NotesBlock block, int start, int end)
    {
        SelectedBlockId = block.Id; SelectedTableCellId = null;
        CaretIndex = end; SelectionStart = start; SelectionEnd = end;
        ActiveRunIndex = 0; var offset = 0;
        for (var index = 0; index < block.Runs.Count; index++)
        {
            offset += block.Runs[index].Text.Length; ActiveRunIndex = index;
            if (end <= offset) break;
        }
        _documentCaret = new WriteDocumentPosition(block.Id, end); _documentAnchor = null;
    }

    public int ReplaceAll(string query, string replacement)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0; var count = Find(query).Count; if (count == 0) return 0;
        Mutate(() =>
        {
            foreach (var block in Blocks())
            {
                if (block.Kind is NotesBlockKind.Paragraph or NotesBlockKind.Heading or NotesBlockKind.Quote or NotesBlockKind.Code) ReplaceTextPreservingRuns(block, ReplaceIgnoreCase(EditableText(block), query, replacement ?? string.Empty));
                if (block.List is not null) foreach (var item in block.List.Items) item.Text = ReplaceIgnoreCase(item.Text, query, replacement ?? string.Empty);
                if (block.Table is not null) foreach (var cell in block.Table.Rows.SelectMany(row => row.Cells)) cell.Text = ReplaceIgnoreCase(cell.Text, query, replacement ?? string.Empty);
                if (block.Equation is not null) block.Equation.Source = ReplaceIgnoreCase(block.Equation.Source, query, replacement ?? string.Empty);
            }
        }, "Replaced text"); return count;
    }

    /// <summary>Comments are separate review records. The native format stores
    /// one block per anchor, so expose the same passage to both preview and save.</summary>
    public (Guid BlockId, int Start, int End, string Passage)? CommentTarget()
    {
        if (SelectedBlock is not { } block) return null;
        int start = HasSelection ? SelectionStart : 0;
        int end = HasSelection ? SelectionEnd : EditableText(block).Length;
        if (TryOrderedSelection(out var from, out var to))
        {
            block = TextBlocks().First(b => b.Id == from.BlockId);
            start = from.Offset;
            end = from.BlockId == to.BlockId ? to.Offset : EditableText(block).Length;
        }
        var content = EditableText(block);
        if (start < 0 || end < start || end > content.Length) return null;
        return (block.Id, start, end, content[start..end]);
    }

    public void AddComment(string text)
    {
        if (CommentTarget() is not { } target || string.IsNullOrWhiteSpace(text)) return;
        MutateCore(() => Document.Comments.Add(new NotesComment
        {
            BlockId = target.BlockId, StartOffset = target.Start, EndOffset = target.End, Text = text.Trim()
        }), "Added comment");
    }

    public bool ReplyToComment(Guid commentId, string? text) { var comment = Document.Comments.FirstOrDefault(value => value.Id == commentId); if (comment is null || string.IsNullOrWhiteSpace(text)) return false; MutateCore(() => comment.Replies.Add(new NotesCommentReply { Text = text.Trim() }), "Replied to comment"); return true; }
    public bool SetCommentResolved(Guid commentId, bool resolved) { var comment = Document.Comments.FirstOrDefault(value => value.Id == commentId); if (comment is null) return false; MutateCore(() => { comment.State = resolved ? NotesCommentState.Resolved : NotesCommentState.Reopened; comment.ResolvedAt = resolved ? DateTimeOffset.UtcNow : null; }, resolved ? "Resolved comment" : "Reopened comment"); return true; }
    public bool EditComment(Guid commentId, string? text)
    {
        var comment = Document.Comments.FirstOrDefault(value => value.Id == commentId);
        var next = text?.Trim() ?? string.Empty;
        if (comment is null || next.Length == 0 || comment.Text == next) return false;
        MutateCore(() => comment.Text = next, "Edited comment");
        return true;
    }
    /// <summary>Reattaches a comment to a host-chosen range whose current text equals the expected excerpt (s8.B.b.iv.5); never retargets on mismatch.</summary>
    public bool ReattachComment(Guid commentId, Guid blockId, int startOffset, int endOffset, string? expectedText)
    {
        var comment = Document.Comments.FirstOrDefault(value => value.Id == commentId);
        var block = TextBlocks().FirstOrDefault(candidate => candidate.Id == blockId);
        if (comment is null || block is null) return false;
        var current = EditableText(block);
        if (startOffset < 0 || endOffset < startOffset || endOffset > current.Length) return false;
        if (!string.Equals(current[startOffset..endOffset], expectedText, StringComparison.Ordinal)) return false;
        MutateCore(() =>
        {
            comment.BlockId = blockId;
            comment.StartOffset = startOffset;
            comment.EndOffset = endOffset;
        }, "Reattached comment");
        return true;
    }

    public bool DeleteComment(Guid commentId) { var comment = Document.Comments.FirstOrDefault(value => value.Id == commentId); if (comment is null) return false; MutateCore(() => Document.Comments.Remove(comment), "Deleted comment"); return true; }
    public static string PassageDigest(NotesBlock block) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(EditableText(block))));

    public bool ApplyAiChange(NotesAiChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!AllowsDirectEdit || change.Status != NotesAiChangeStatus.Proposed) return false;
        var block = change.BlockId is { } blockId ? Blocks().FirstOrDefault(value => value.Id == blockId) : SelectedBlock;
        if (block is null || block.Equation is null && !IsTextBlock(block)) return false;
        var current = block.Equation?.Source ?? EditableText(block);
        var start = change.SelectionStart ?? 0;
        var original = change.OriginalContent;
        if (start < 0 || start > current.Length || original.Length > current.Length - start ||
            current.AsSpan(start, original.Length).SequenceEqual(original) == false) return false;
        if (change.SelectionStart is null || block.Equation is not null)
        {
            if (current != original) return false;
        }
        else if (PassageDigest(block) != change.SourceTextDigest) return false;
        Mutate(() =>
        {
            if (block.Equation is not null)
            {
                block.Equation.Source = block.Equation.RenderedText = change.ProposedContent;
                block.Equation.Error = string.Empty;
            }
            else
            {
                var format = RunAt(block, RunIndexAtCaret(block, Math.Min(current.Length, start + 1)));
                SetDocumentCaret(block.Id, start);
                SetDocumentCaret(block.Id, start + original.Length, true);
                if (HasDocumentSelection) DeleteDocumentSelectionCore();
                _typingFormat = WithText(format, string.Empty);
                InsertLines(block, start, change.ProposedContent.ReplaceLineEndings("\n").Split('\n'));
            }
            change.Status = NotesAiChangeStatus.Applied;
            change.ReviewedAt = DateTimeOffset.UtcNow;
            change.ReviewedBy = Environment.UserName;
            change.UserConsentRecorded = true;
            Document.Revisions.Add(new NotesRevision { Kind = NotesRevisionKind.AiApplied, BlockId = block.Id,
                Summary = "Applied reviewed AI proposal: " + change.Instruction, Author = Environment.UserName });
        }, "Applied reviewed AI proposal");
        return change.Status == NotesAiChangeStatus.Applied;
    }

    public bool RejectAiChange(NotesAiChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!AllowsDirectEdit || change.Status != NotesAiChangeStatus.Proposed) return false;
        Mutate(() => { change.Status = NotesAiChangeStatus.Rejected; change.ReviewedAt = DateTimeOffset.UtcNow; change.ReviewedBy = Environment.UserName; }, "Rejected AI proposal"); return true;
    }

    /// <summary>Adds a named collaborator with viewer or editor role to the document record (s8.B.b.iv.6). Local document state only; presence stays with the shared collaboration owner.</summary>
    public bool AddCollaborator(string? displayName, string? role)
    {
        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length == 0) return false;
        if (Document.Collaboration.Collaborators.Any(value => value.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        var normalizedRole = string.Equals(role, "Editor", StringComparison.OrdinalIgnoreCase) ? "Editor" : "Viewer";
        MutateCore(() => Document.Collaboration.Collaborators.Add(new NotesCollaborator { Id = Guid.NewGuid().ToString("N"), DisplayName = name, Role = normalizedRole }), "Added collaborator");
        return true;
    }
    public bool RemoveCollaborator(string collaboratorId)
    {
        var collaborator = Document.Collaboration.Collaborators.FirstOrDefault(value => value.Id == collaboratorId);
        if (collaborator is null) return false;
        MutateCore(() => Document.Collaboration.Collaborators.Remove(collaborator), "Removed collaborator");
        return true;
    }
    public bool SetCollaboratorRole(string collaboratorId, string? role)
    {
        var collaborator = Document.Collaboration.Collaborators.FirstOrDefault(value => value.Id == collaboratorId);
        if (collaborator is null) return false;
        var next = string.Equals(role, "Editor", StringComparison.OrdinalIgnoreCase) ? "Editor" : "Viewer";
        if (collaborator.Role == next) return false;
        MutateCore(() => collaborator.Role = next, "Changed collaborator role");
        return true;
    }

    /// <summary>Inserts a footnote at the document caret (s8.B.b.iii.8). Edit mode only: in Suggest/View the host explains the limitation instead of silently bypassing it.</summary>
    public NotesFootnote? InsertFootnote(string? text) => InsertNote(text, isEndnote: false);
    /// <summary>Inserts an endnote at the caret; endnotes renumber in their own sequence (s8.B.b.iii.8).</summary>
    public NotesFootnote? InsertEndnote(string? text) => InsertNote(text, isEndnote: true);
    private NotesFootnote? InsertNote(string? text, bool isEndnote)
    {
        var noteText = text?.Trim() ?? string.Empty;
        if (!AllowsDirectEdit || noteText.Length == 0) return null;
        var caret = DocumentCaret;
        var blockId = caret.BlockId != Guid.Empty ? caret.BlockId : SelectedBlockId ?? Guid.Empty;
        if (blockId == Guid.Empty) return null;
        var footnote = new NotesFootnote { BlockId = blockId, Offset = Math.Max(0, caret.Offset), Text = noteText, IsEndnote = isEndnote };
        Mutate(() => Document.Footnotes.Add(footnote), isEndnote ? "Inserted endnote" : "Inserted footnote");
        return footnote;
    }
    /// <summary>Footnotes in document order; marker numbers are 1-based positions in this order and renumber automatically (ii.8/iii.8).</summary>
    public IReadOnlyList<NotesFootnote> FootnotesInDocumentOrder() => NotesInDocumentOrder(isEndnote: false);
    public IReadOnlyList<NotesFootnote> EndnotesInDocumentOrder() => NotesInDocumentOrder(isEndnote: true);
    private IReadOnlyList<NotesFootnote> NotesInDocumentOrder(bool isEndnote)
    {
        var order = Blocks().Select((block, index) => (block.Id, Index: index)).ToDictionary(value => value.Id, value => value.Index);
        return Document.Footnotes
            .Where(footnote => footnote.IsEndnote == isEndnote)
            .OrderBy(footnote => order.GetValueOrDefault(footnote.BlockId, int.MaxValue))
            .ThenBy(footnote => footnote.Offset)
            .ToArray();
    }
    public int FootnoteMarker(NotesFootnote footnote)
    {
        var ordered = NotesInDocumentOrder(footnote.IsEndnote);
        for (var index = 0; index < ordered.Count; index++)
            if (ordered[index].Id == footnote.Id) return index + 1;
        return 0;
    }
    /// <summary>Sets page-number format and starting number for the document or one section scope (s8.B.b.ii.9), as one undoable change. Unknown formats normalize to Decimal.</summary>
    public bool SetPageNumbering(string? format, int start, Guid? sectionId = null)
    {
        var normalized = format switch
        {
            "LowerRoman" => "LowerRoman",
            "UpperRoman" => "UpperRoman",
            "LowerAlpha" => "LowerAlpha",
            "UpperAlpha" => "UpperAlpha",
            _ => "Decimal"
        };
        var clampedStart = Math.Clamp(start, 1, 100000);
        if (sectionId is { } id)
        {
            var section = Document.Sections.FirstOrDefault(value => value.Id == id);
            if (section is null) return false;
            Mutate(() =>
            {
                section.PageSetup ??= ClonePageSetup(Document.PageSetup);
                section.PageSetup.PageNumberFormat = normalized;
                section.PageSetup.PageNumberStart = clampedStart;
            }, "Changed page numbering");
            return true;
        }
        Mutate(() =>
        {
            Document.PageSetup.PageNumberFormat = normalized;
            Document.PageSetup.PageNumberStart = clampedStart;
        }, "Changed page numbering");
        return true;
    }
    public bool UpdateFootnoteText(Guid footnoteId, string? text)
    {
        var footnote = Document.Footnotes.FirstOrDefault(value => value.Id == footnoteId);
        var next = text?.Trim() ?? string.Empty;
        if (footnote is null || next.Length == 0 || footnote.Text == next) return false;
        Mutate(() => footnote.Text = next, "Edited footnote");
        return true;
    }
    public bool DeleteFootnote(Guid footnoteId)
    {
        var footnote = Document.Footnotes.FirstOrDefault(value => value.Id == footnoteId);
        if (footnote is null) return false;
        Mutate(() => Document.Footnotes.Remove(footnote), "Deleted footnote and its marker");
        return true;
    }

    public void AddCitation(string title, string authors, string url) { if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(url)) return; Mutate(() => Document.Citations.Add(new NotesCitation { Key = "ref" + (Document.Citations.Count + 1), Title = title?.Trim() ?? string.Empty, Authors = authors?.Trim() ?? string.Empty, Url = url?.Trim() ?? string.Empty, AccessedAt = DateTimeOffset.UtcNow }), "Added citation"); }

    public bool Undo() { if (Mode == WriteEditingMode.View || _undo.Count == 0) return false; _redo.Add(Capture()); var restored = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); RestoreEntry(restored); Changed?.Invoke(this, EventArgs.Empty); return true; }
    public bool Redo() { if (Mode == WriteEditingMode.View || _redo.Count == 0) return false; _undo.Add(Capture()); var restored = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); RestoreEntry(restored); Changed?.Invoke(this, EventArgs.Empty); return true; }

    private IReadOnlyList<NotesTextRun> SelectedFormattingRuns(NotesBlock block, bool splitBoundaries = true)
    {
        EnsureRuns(block);
        if (splitBoundaries)
        {
            SplitRunBoundary(block, SelectionEnd);
            SplitRunBoundary(block, SelectionStart);
        }
        var result = new List<NotesTextRun>();
        var offset = 0;
        foreach (var run in block.Runs)
        {
            var end = offset + run.Text.Length;
            if (offset < SelectionEnd && end > SelectionStart) result.Add(run);
            offset = end;
        }
        return result;
    }
    private void ApplyCharacterFormatting(NotesBlock block, NotesTextRun run, WriteCharacterFormat format, bool value) { if (!HasSelection) { SetCharacter(run, format, value); return; } foreach (var selected in SelectedFormattingRuns(block)) SetCharacter(selected, format, value); }
    private static bool CharacterEnabled(NotesTextRun run, WriteCharacterFormat format) => format switch { WriteCharacterFormat.Bold => run.Bold, WriteCharacterFormat.Italic => run.Italic, WriteCharacterFormat.Underline => run.Underline, WriteCharacterFormat.StrikeThrough => run.StrikeThrough, _ => false };
    private static void SetCharacter(NotesTextRun run, WriteCharacterFormat format, bool value) { switch (format) { case WriteCharacterFormat.Bold: run.FontWeight = null; run.Bold = value; break; case WriteCharacterFormat.Italic: run.Italic = value; break; case WriteCharacterFormat.Underline: run.Underline = value; break; case WriteCharacterFormat.StrikeThrough: run.StrikeThrough = value; break; } }
    private void SetRun(Action<NotesTextRun> apply, string reason)
    {
        if (HasDocumentSelection)
        {
            if (!SelectedRuns().Any()) return;
            Mutate(() => { foreach (var selected in SelectedRuns(splitBoundaries: true)) apply(selected); }, reason);
            return;
        }
        if (HasSelection && SelectedBlock is { } block)
        {
            Mutate(() => { foreach (var selected in SelectedFormattingRuns(block)) apply(selected); }, reason);
            return;
        }
        if (!AllowsDirectEdit || SelectedBlock is not { } active || !IsTextBlock(active) || !TryActiveRun(out var run)) return;
        _typingFormat ??= WithText(run, string.Empty);
        apply(_typingFormat);
    }
    private void SetParagraph(Action<NotesParagraphFormat> apply, string reason)
    {
        var blocks = ParagraphsInSelection().ToArray();
        if (blocks.Length == 0) return;
        Mutate(() => { foreach (var block in blocks) apply(block.Paragraph); }, reason);
    }
    private bool TryActiveRun(out NotesTextRun run) { run = null!; if (SelectedBlock is not { } block) return false; EnsureRuns(block); ActiveRunIndex = Math.Clamp(ActiveRunIndex, 0, block.Runs.Count - 1); run = block.Runs[ActiveRunIndex]; return true; }
    private void Mutate(Action action, string reason)
    {
        // View blocks every authored edit and Suggest never applies directly;
        // suggestions are recorded through the review-owned MutateCore path.
        if (!AllowsDirectEdit) return;
        MutateCore(action, reason);
    }
    private void MutateCore(Action action, string reason) { _undo.Add(Capture()); if (_undo.Count > HistoryLimit) _undo.RemoveAt(0); _redo.Clear(); action(); Document.UpdatedAt = DateTimeOffset.UtcNow; Changed?.Invoke(this, EventArgs.Empty); }
    private NotesPage PageForSelection() => SelectedBlock is { } block ? PageFor(block) :
        Document.Sections.SelectMany(section => section.Pages).First(page => PageScopeId is null || page.Id == PageScopeId);
    private NotesPage PageFor(NotesBlock block) => Document.Sections.SelectMany(section => section.Pages).First(page => page.Blocks.Contains(block));
    private static void Renumber(NotesPage page) { for (var index = 0; index < page.Blocks.Count; index++) page.Blocks[index].Order = index; }
    private static string EditableText(NotesBlock block) => block.Runs.Count > 0 ? string.Concat(block.Runs.Select(run => run.Text)) : block.PlainText;
    private static string SearchText(NotesBlock block) => block.Kind switch
    {
        NotesBlockKind.List when block.List is not null => string.Join(Environment.NewLine, block.List.Items.Select(item => item.Text)),
        NotesBlockKind.Table when block.Table is not null => string.Join(Environment.NewLine, block.Table.Rows.SelectMany(row => row.Cells).Select(cell => cell.Text)),
        NotesBlockKind.Equation when block.Equation is not null => block.Equation.Source + " " + block.Equation.AccessibleAlternative,
        NotesBlockKind.Image or NotesBlockKind.Audio or NotesBlockKind.Video when block.Media is not null => JoinSearchText(EditableText(block), block.Media.OriginalName, block.Media.AltText, block.Media.Caption),
        NotesBlockKind.Shape when block.VectorShape is not null => JoinSearchText(EditableText(block), block.VectorShape.Name),
        _ => EditableText(block)
    };
    private static string JoinSearchText(params string?[] values) => string.Join(Environment.NewLine, values.Where(value => !string.IsNullOrWhiteSpace(value)));
    private static void EnsureRuns(NotesBlock block) => WriteNamedStyleOperations.EnsureRuns(block);
    private static NotesTextRun RunAt(NotesBlock block, int index) { EnsureRuns(block); return block.Runs[Math.Clamp(index, 0, block.Runs.Count - 1)]; }
    private static int RunIndexAtCaret(NotesBlock block, int caret) { EnsureRuns(block); var offset = 0; for (var index = 0; index < block.Runs.Count; index++) { offset += block.Runs[index].Text.Length; if (caret <= offset) return index; } return block.Runs.Count - 1; }
    private static void ReplaceTextPreservingRuns(NotesBlock block, string newText)
    {
        EnsureRuns(block);
        var oldText = EditableText(block);
        if (oldText == newText) return;
        var prefix = CommonPrefix(oldText, newText);
        var suffix = CommonSuffix(oldText, newText, prefix);
        var oldEnd = oldText.Length - suffix;
        var inserted = newText[prefix..(newText.Length - suffix)];
        // At a run boundary an insertion continues the preceding run.
        // A replacement inherits the first changed character instead.
        var target = RunIndexAtCaret(block, oldEnd > prefix ? prefix + 1 : prefix);
        int offset = 0;
        for (int i = 0; i < block.Runs.Count; i++)
        {
            var run = block.Runs[i];
            var end = offset + run.Text.Length;
            var left = Math.Max(prefix, offset);
            var right = Math.Min(oldEnd, end);
            if (right > left) run.Text = run.Text.Remove(left - offset, right - left);
            if (i == target && inserted.Length > 0)
                run.Text = run.Text.Insert(Math.Clamp(prefix - offset, 0, run.Text.Length), inserted);
            offset = end;
        }
        block.PlainText = EditableText(block);
    }

    private static int CommonPrefix(string a, string b) { var n = 0; while (n < Math.Min(a.Length, b.Length) && a[n] == b[n]) n++; return n; }
    private static int CommonSuffix(string a, string b, int prefix) { var n = 0; var limit = Math.Min(a.Length, b.Length) - prefix; while (n < limit && a[^(n + 1)] == b[^(n + 1)]) n++; return n; }
    private static NotesTextRun CloneRun(NotesTextRun run) => new() { Id = run.Id, Text = run.Text, FontFamily = run.FontFamily, FontSize = run.FontSize, Bold = run.Bold, FontWeight = run.FontWeight, Italic = run.Italic, Underline = run.Underline, StrikeThrough = run.StrikeThrough, Foreground = run.Foreground, Background = run.Background, Link = run.Link, Language = run.Language };


    private static NotesDocument Clone(NotesDocument document) => JsonSerializer.Deserialize<NotesDocument>(JsonSerializer.Serialize(document, JsonOptions), JsonOptions) ?? throw new InvalidDataException("Write document state could not be cloned.");
    private void RestoreEntry(HistoryEntry entry)
    {
        var readingView = View;
        Restore(entry.Content);
        WriteDocumentViewMapping.Apply(Document, readingView);
        _typingFormat = null;
        _documentAnchor = entry.Anchor;
        if (entry.Caret.BlockId != Guid.Empty) SetCaretState(entry.Caret);
        if (entry.Selected is { } selected && selected != entry.Caret.BlockId) SelectBlock(selected);
    }

    private void Restore(NotesDocument source) { if (source.Id != Document.Id) throw new InvalidOperationException("Write history belongs to a different document."); /* Content undo retains the current acknowledged repository version. */ Document.SchemaVersion = source.SchemaVersion; Document.Id = source.Id; Document.Title = source.Title; Document.Language = source.Language; Document.CreatedAt = source.CreatedAt; Document.UpdatedAt = source.UpdatedAt; Document.LayoutMode = source.LayoutMode; Document.PageSetup = source.PageSetup; Document.Sections = source.Sections; Document.Styles = source.Styles; Document.Fields = source.Fields; Document.Bookmarks = source.Bookmarks; Document.Citations = source.Citations; Document.Comments = source.Comments; Document.Revisions = source.Revisions; Document.AiChanges = source.AiChanges; Document.FlashcardReviews = source.FlashcardReviews; Document.Collaboration = source.Collaboration; Document.Suggestions = source.Suggestions; Document.Footnotes = source.Footnotes; /* Recovery is repository custody, not undoable content. */ Document.Metadata = source.Metadata; if (SelectedBlockId is { } selected && Blocks().All(block => block.Id != selected)) SelectedBlockId = Blocks().FirstOrDefault()?.Id; }
    private void ApplyOrientation(string orientation) { var landscape = orientation.Equals("Landscape", StringComparison.OrdinalIgnoreCase); Document.PageSetup.Orientation = landscape ? "Landscape" : "Portrait"; var shortSide = Math.Min(Document.PageSetup.WidthPoints, Document.PageSetup.HeightPoints); var longSide = Math.Max(Document.PageSetup.WidthPoints, Document.PageSetup.HeightPoints); Document.PageSetup.WidthPoints = landscape ? longSide : shortSide; Document.PageSetup.HeightPoints = landscape ? shortSide : longSide; }
    private static string NormaliseColour(string value, string fallback) { if (string.IsNullOrWhiteSpace(value)) return fallback; var text = value.Trim(); return text.StartsWith('#') && (text.Length == 7 || text.Length == 9) ? text.ToUpperInvariant() : fallback; }
    private static double Finite(double value, double fallback) => double.IsNaN(value) || double.IsInfinity(value) ? fallback : value;
    private static string ReplaceIgnoreCase(string source, string search, string replacement) { if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(search)) return source; var result = new System.Text.StringBuilder(); var start = 0; while (true) { var index = source.IndexOf(search, start, StringComparison.OrdinalIgnoreCase); if (index < 0) { result.Append(source, start, source.Length - start); break; } result.Append(source, start, index - start).Append(replacement); start = index + search.Length; } return result.ToString(); }
}
