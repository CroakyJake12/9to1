using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using DocumentOmnibar = Haven.UI.Components.DocumentOmnibar;
using HavenOS.Home.Core;
using BlockFocus = HavenOS.Apps.Canvas.CanvasNativeViewport.BlockFocus;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasNativeCuiSurface
{
    private const string WorkPrefix = "9to1.Canvas.Work.";
    private sealed record TableChoice(string Label, Action Execute) : CakeOS.Cui.ICuiBindingContext
    {
        public bool TryGetValue(string path, out object? value)
        {
            value = path == nameof(Label) ? Label : null;
            return value is not null;
        }
    }
    private IReadOnlyList<TableChoice> _choices = [];
    private BlockFocus? _choiceTarget;
    private long _choiceGeneration;
    private bool ShowingChoices => _tools?.Selected == CanvasPrimaryTool.Select && _choices.Count > 0 &&
        _choiceTarget == _activeBlock && _choiceGeneration == _workGeneration;

    private bool WorkBinding(string path, out object? value)
    {
        var selected = SelectedBlock;
        var edit = WorkEditable;
        var choosing = _tools?.Selected == CanvasPrimaryTool.Select;
        value = path switch
        {
            "WorkInsert" => edit && _tools?.Selected == CanvasPrimaryTool.Insert,
            "WorkSelect" => choosing && selected is null && _selection?.IsAvailable == true,
            "WorkEmptySelection" => choosing && selected is null && _selection?.IsAvailable != true && _blocks.Length > 0,
            "WorkBlock" => choosing && selected is not null,
            "WorkTable" => selected?.ObjectTypeId == "table",
            "WorkShape" => selected?.ObjectTypeId == "drawing.vector",
            "WorkList" => selected?.ObjectTypeId == "text.checklist",
            "WorkStyle" => selected is not null && selected.ObjectTypeId is not ("drawing.vector" or "text.list" or "text.checklist"),
            "WorkSelected" => HasSelection,
            "WorkReady" => edit,
            "WorkWritable" => edit && selected is not null && EditableLayer(selected.LayerId),
            "WorkHasContent" => edit && HasContent,
            "WorkHasStroke" => selectingStroke(),
            "WorkShowChoices" => ShowingChoices,
            "WorkCellMenuOpen" => ShowingChoices && _cellMenu,
            "WorkTableMenuOpen" => ShowingChoices && !_cellMenu,
            "WorkChoices" => ShowingChoices ? _choices : Array.Empty<TableChoice>(),
            "WorkTitle" => selected?.ObjectTypeId == "table" && _activeBlock is { } cell
                ? $"Row {cell.Row + 1} · Col {cell.Column + 1}" : selected?.Accessibility.Name ?? "Block",
            _ => null
        };
        return value is not null;

        bool selectingStroke() => choosing && selected is null && SelectedStroke.HasValue && edit;
    }

    private bool CanWork(string command)
    {
        if (!WorkEditable) return false;
        var selected = SelectedBlock;
        return command switch
        {
            "Paste" or "Text" or "Heading" or "Table" or "Shape" or "Checklist" => true,
            "Copy" => HasSelection,
            "Cut" => !_copyAll && (selected is not null && EditableLayer(selected.LayerId) || _selection?.CanDelete == true),
            "CopyAll" => HasContent,
            "Clear" => selected is not null,
            "Choice" => ShowingChoices,
            _ => selected is not null && EditableLayer(selected.LayerId)
        };
    }

    private ValueTask WorkCommand(string command, object? parameter, CancellationToken token)
    {
        if (!CanWork(command) || _viewport is null) return ValueTask.CompletedTask;
        if (command == "Choice")
        {
            if (parameter is TableChoice row && _choices.Any(option => ReferenceEquals(option, row)))
            {
                _choices = [];
                row.Execute();
                _bindings?.RefreshAvailability();
            }
            return ValueTask.CompletedTask;
        }
        if (parameter is not null) return ValueTask.CompletedTask;
        if (command is "Copy" or "Cut" or "CopyAll" or "Paste")
            return new(_originalWork.RunOriginalAsync(ct => ClipboardAsync(command, null, ct), token));
        _bindings?.ShowNotice(null);
        try
        {
            switch (command)
            {
                case "Text":
                    InsertBlocks([WorkTransfer.Project(NotesBlock.CreateParagraph())], true);
                    break;
                case "Heading":
                    InsertBlocks([WorkTransfer.Project(NotesBlock.Heading())], true);
                    break;
                case "Checklist":
                    InsertBlocks([WorkTransfer.Project(new NotesBlock
                    {
                        Kind = NotesBlockKind.List, List = new NotesListData
                        {
                            Kind = NotesListKind.Checklist, Items = [new NotesListItem { Text = "New item" }]
                        }
                    })], true);
                    break;
                case "Shape":
                    InsertBlocks([new HomeVectorShapeObjectHandler().Project(DocumentVectorShapes.CreateEditableStarter())]);
                    break;
                case "Table":
                    InsertBlocks([WorkTransfer.Project(new NotesBlock
                    {
                        Kind = NotesBlockKind.Table, Table = NotesTableData.Create(3, 3)
                    })], true);
                    break;
                case "TableMenu": case "CellMenu":
                    TableMenu(command == "CellMenu");
                    break;
                case "Bold": case "Italic": case "Underline": case "Align":
                    StyleSelection(command);
                    break;
                case "Header": EditTable(grid => { grid.HeaderRow = !grid.HeaderRow; return true; }); break;
                case "Bands": EditTable(grid =>
                {
                    var style = grid.Format ?? new DocumentTableFormat();
                    grid.Format = style with { AlternatingRows = !style.AlternatingRows };
                    return true;
                }); break;
                case "FillShape":
                    if (SelectedBlock is not { } vector || vector.ObjectTypeId != "drawing.vector") break;
                    var shape = HomeVectorShapeObjectHandler.ReadCanonical(CanvasWorkContent.Read(vector).Content, vector.ObjectId);
                    foreach (var path in shape.Paths.Where(path => path.Id != shape.ClippingPathId))
                    {
                        path.Fill.Kind = DocumentVectorFillKind.Solid;
                        path.Fill.Color = _tools!.InkStyle.Color;
                    }
                    ReplaceBlock(vector with { SharedPayload = System.Text.Json.JsonSerializer.SerializeToElement(
                        new HomeVectorShapeObjectHandler().Project(shape), System.Text.Json.JsonSerializerOptions.Web) });
                    break;
                case "Check":
                    if (SelectedBlock is not { } list || _activeBlock is not { } listFocus) break;
                    var content = WorkTransfer.ReadNotes(CanvasWorkContent.Read(list));
                    if (content.List is not { Kind: NotesListKind.Checklist } checks) break;
                    var box = _viewport.Blocks.Input(listFocus);
                    var index = box?.Text is { } text ? text[..Math.Min(text.Length, box.CaretIndex)].Count(ch => ch == '\n') : 0;
                    var target = checks.Items[Math.Clamp(index, 0, checks.Items.Count - 1)];
                    target.Checked = !target.Checked;
                    ReplaceBlock(CanvasWorkContent.Edit(list, content));
                    FocusBlock(listFocus, caret: box?.CaretIndex);
                    break;
                case "Delete": DeleteBlock(); break;
                case "Clear":
                    _choices = [];
                    _activeBlock = null;
                    _viewport.Focus();
                    RefreshBlockSelection();
                    break;
            }
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            _bindings?.ShowNotice(error.Message);
        }
        return ValueTask.CompletedTask;
    }

    private bool _cellMenu;
    private void TableMenu(bool cell)
    {
        if (SelectedBlock is not { ObjectTypeId: "table" } item || _activeBlock is not { } target ||
            WorkTransfer.ReadNotes(CanvasWorkContent.Read(item)).Table is not { } grid) return;
        if (ShowingChoices && cell == _cellMenu)
        {
            _choices = [];
            _bindings?.RefreshAvailability();
            return;
        }
        _cellMenu = cell;
        _choiceGeneration = _workGeneration;
        _choiceTarget = target;
        var (row, col) = (target.Row, target.Column);
        var selected = grid.Rows[row].Cells[col];
        void Clipboard(string command) => _ = ObserveClipboardAsync(
            _originalWork.RunOriginalAsync(ct => ClipboardAsync(command, null, ct), _lifetime.Token));
        void Axis(DocumentTableAxis direction, int at, bool remove) =>
            EditTable(value => DocumentTable.EditAxis(value, direction, at, remove));
        var actions = cell
            ? DocumentOmnibar.CellCommands(
                fill => EditTable(value => { value.Rows[row].Cells[col].Background = fill; return true; }),
                DocumentTable.CanMergeRight(grid, row, col)
                    ? () => EditTable(value => DocumentTable.MergeRight(value, row, col)) : null,
                selected.ColumnSpan > 1 || selected.RowSpan > 1
                    ? () => EditTable(value => DocumentTable.Split(value, row, col)) : null)
            : DocumentOmnibar.TableCommands(() => Clipboard("Copy"), () => Clipboard("Paste"),
                grid.Rows.Count < 100 ? () => Axis(DocumentTableAxis.Row, row + selected.RowSpan, false) : null,
                grid.Rows.Count > 1 ? () => Axis(DocumentTableAxis.Row, row, true) : null,
                grid.Rows[0].Cells.Count < 100 ? () => Axis(DocumentTableAxis.Column, col + selected.ColumnSpan, false) : null,
                grid.Rows[0].Cells.Count > 1 ? () => Axis(DocumentTableAxis.Column, col, true) : null);
        _choices = actions.Select(action => new TableChoice(action.Label, action.Action)).ToArray();
        _bindings?.RefreshAvailability();
    }

    private void EditTable(Func<NotesTableData, bool> change)
    {
        if (_activeBlock is not { } target || SelectedBlock is not { ObjectTypeId: "table" } item) return;
        var block = WorkTransfer.ReadNotes(CanvasWorkContent.Read(item));
        var grid = DocumentTable.Draft(block.Table!);
        var oldHeight = DocumentTable.Layout(grid, 1).Height;
        if (!change(grid)) return;
        var map = DocumentTable.Anchors(grid);
        var (row, column) = map[Math.Min(target.Row, grid.Rows.Count - 1), Math.Min(target.Column, grid.Rows[0].Cells.Count - 1)];
        block.Table = grid;
        var rect = item.Geometry;
        var newHeight = DocumentTable.Layout(grid, 1).Height;
        var revised = CanvasWorkContent.Edit(item, block);
        var focus = new BlockFocus(item.ObjectId, row, column);
        _activeBlock = focus;
        var bounds = _viewport!.Blocks.TableBounds(item, rect.Height * newHeight / oldHeight);
        ReplaceBlock(revised with { Geometry = bounds });
        FocusBlock(focus);
    }

    private void StyleSelection(string command)
    {
        if (_activeBlock is not { } target || SelectedBlock is not { } item || _viewport is null) return;
        if (item.ObjectTypeId == "table")
        {
            EditTable(grid =>
            {
                var cell = grid.Rows[target.Row].Cells[target.Column];
                var current = cell.Format ?? new DocumentCellFormat();
                cell.Format = command switch
                {
                    "Bold" => current with { Bold = !current.Bold },
                    "Italic" => current with { Italic = !current.Italic },
                    "Underline" => current with { Underline = !current.Underline },
                    "Align" => current with { Alignment = current.Alignment.ToLowerInvariant() switch
                        { "center" => "right", "right" => "left", _ => "center" } },
                    _ => current
                };
                return true;
            });
            return;
        }
        if (_viewport.Blocks.Input(target) is not { } input) return;
        var block = WorkTransfer.ReadNotes(CanvasWorkContent.Read(item));
        if (block.List is not null) return;
        var start = Math.Min(input.SelectionStart, input.SelectionEnd);
        var end = Math.Max(input.SelectionStart, input.SelectionEnd);
        var caret = input.CaretIndex;
        if (command == "Align")
            block.Paragraph.Alignment = block.Paragraph.Alignment switch
            {
                NotesTextAlignment.Center => NotesTextAlignment.Right, NotesTextAlignment.Right => NotesTextAlignment.Left,
                _ => NotesTextAlignment.Center
            };
        else
        {
            if (block.Runs.Count == 0) block.Runs.Add(new NotesTextRun { Text = block.PlainText });
            var length = block.Runs.Sum(run => run.Text.Length);
            var prefix = block.ListMarker?.Prefix().Length ?? 0;
            var from = start == end ? 0 : Math.Clamp(start - prefix, 0, length);
            var to = start == end ? length : Math.Clamp(end - prefix, 0, length);
            var body = DocumentTextEdit.Fragment(block, from, to).Runs;
            if (length == 0) body.Add(block.Runs[0]);
            var enabled = !body.All(run => command switch
            {
                "Bold" => run.Bold, "Italic" => run.Italic, "Underline" => run.Underline, _ => false
            });
            foreach (var run in body)
            {
                if (command == "Bold") { run.Bold = enabled; run.FontWeight = null; }
                if (command == "Italic") run.Italic = enabled;
                if (command == "Underline") run.Underline = enabled;
            }
            block.Runs = [.. DocumentTextEdit.Fragment(block, 0, from).Runs, .. body,
                .. DocumentTextEdit.Fragment(block, to, length).Runs];
        }
        ReplaceBlock(CanvasWorkContent.Edit(item, block));
        if (_viewport.Blocks.Input(target) is not { } next) return;
        next.Focus();
        next.CaretIndex = caret;
        next.SelectionStart = start;
        next.SelectionEnd = end;
    }

    private bool NavigateTable(BlockFocus target, bool backward, bool vertical)
    {
        if (SelectedBlock is not { ObjectTypeId: "table" } item) return false;
        var table = WorkTransfer.ReadNotes(CanvasWorkContent.Read(item)).Table!;
        var cells = DocumentTable.Layout(table, 1).Cells;
        var order = vertical ? cells.OrderBy(cell => cell.Column).ThenBy(cell => cell.Row).ToList() : cells.ToList();
        var index = order.FindIndex(cell => cell.Row == target.Row && cell.Column == target.Column);
        var next = index + (backward ? -1 : 1);
        if (next < 0 || next >= order.Count) return false;
        var hit = order[next];
        _activeBlock = new(target.Id, hit.Row, hit.Column);
        FocusBlock(_activeBlock.Value, selectAll: true);
        return true;
    }
}
