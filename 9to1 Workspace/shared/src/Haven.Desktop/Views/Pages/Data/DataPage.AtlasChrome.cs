using System.Globalization;
using Haven.Application;
using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Data;

/// <summary>
/// Atlas V8 chrome for the retained native Data surface (s5.B.d.i–iv):
/// the File…Help menu row, the trailing toolbar group (Functions, Chart,
/// Filter, SQL, Review AI edit), the anchored formula-expression editor with
/// commit/cancel and function help, the named-ranges card, and the exact-action
/// AI review dialog. Every control here dispatches to the existing owning
/// DataPage operations or the canonical Haven.Application sessions
/// (<see cref="DataCellEditSession"/>, <see cref="DataMutationReview"/>);
/// nothing here owns a second workbook store.
/// </summary>
public sealed partial class DataPage
{
    private PopupMenu? _openMenu;
    private DataCellEditSession? _cellEditSession;
    private Container? _formulaEditorCard;
    private HavenText? _formulaEditorTarget;
    private Input? _formulaEditorInput;
    private HavenText? _formulaHelpText;
    private Container? _formulaTokenRow;
    private bool _syncingFormulaEditor;

    private Container? _namedRangesCard;
    private Container? _namedRangesList;
    private Input? _namedRangeNameInput;

    private Container? _aiReviewCard;
    private HavenText? _aiReviewTarget;
    private HavenText? _aiReviewDiff;
    private HavenText? _aiReviewScope;
    private HavenText? _aiReviewRecovery;
    private HavenText? _aiReviewStatus;
    private Input? _aiReviewProposedInput;
    private Input? _aiReviewInstructionInput;
    private HavenButton? _aiReviewProposeButton;
    private HavenButton? _aiReviewApproveButton;
    private HavenButton? _aiReviewRejectButton;
    private HavenButton? _aiReviewExecuteButton;
    private DataMutationReview? _aiReview;
    private (Guid SheetId, string SheetName, int Row, int Column, string Address)? _aiReviewTargetCell;
    private bool _syncingAiReview;

    private static readonly IReadOnlyDictionary<string, (string Signature, string Description)> FunctionHelp = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
    {
        ["SUM"] = ("number1, [number2], …", "Adds the values in the selected cells."),
        ["AVERAGE"] = ("number1, [number2], …", "Averages the numeric values in the selected cells."),
        ["AVG"] = ("number1, [number2], …", "Averages the numeric values in the selected cells."),
        ["MIN"] = ("number1, [number2], …", "Returns the smallest numeric value."),
        ["MAX"] = ("number1, [number2], …", "Returns the largest numeric value."),
        ["COUNT"] = ("value1, [value2], …", "Counts numeric values."),
        ["IF"] = ("condition, value_if_true, [value_if_false]", "Returns one value when the condition is true and another when it is false."),
        ["IFERROR"] = ("value, value_if_error", "Returns the fallback value when the first argument is an error."),
        ["ABS"] = ("number", "Returns the absolute value of a number."),
        ["ROUND"] = ("number, [num_digits]", "Rounds a number to the given digits."),
        ["VLOOKUP"] = ("lookup_value, table_array, col_index_num, [range_lookup]", "Looks up a value in the first column of a table and returns a column value."),
        ["INDEX"] = ("range, row_num, [column_num]", "Returns a value from a range by row and column position."),
        ["MATCH"] = ("lookup_value, lookup_range, [match_type]", "Returns the relative position of a value in a range."),
        ["TODAY"] = ("", "Returns today’s date."),
        ["CONCAT"] = ("text1, [text2], …", "Joins text from several values."),
        ["LOG10"] = ("number", "Returns the base-10 logarithm of a number."),
    };

    private void InitializeAtlasChrome()
    {
        if (_route.MenuBar.Children.Count > 0) return;
        BuildMenuBar();
        BuildTrailingToolbar();
        BuildFormulaEditor();
        BuildNamedRangesCard();
        BuildAiReviewCard();
    }

    private void DisposeAtlasChrome()
    {
        _openMenu?.Dismiss();
        _openMenu = null;
        if (_cellEditSession?.IsEditing == true) _cellEditSession.Cancel();
        _cellEditSession = null;
        if (_aiReview is { Status: DataMutationReviewStatus.Pending }) _aiReview.Cancel();
        _aiReview = null;
    }

    private void SyncAtlasChromeUi()
    {
        // A pending expression edit is pinned to one sheet/cell (s5.B.d.ii.1).
        // If the workbook moved to another sheet, discard it rather than
        // silently retargeting the commit.
        if (_cellEditSession?.Pending is { } pending && CurrentSheet is not null && pending.SheetId != CurrentSheet.Id)
        {
            _cellEditSession.Cancel();
            _cellEditSession = null;
            HideFormulaEditor();
        }
        SyncNamedRangesList();
    }

    // ---- s5.B.d.i.1 menu row -------------------------------------------------

    private void BuildMenuBar()
    {
        AddMenuButton("Data.Menu.File", "File",
        [
            new("New workbook", () => _ = RunBusyAsync(() => CreateWorkbookAsync(CancellationToken.None), "create a workbook")),
            new("Previous workbook", () => OpenWorkbookOffset(-1)),
            new("Next workbook", () => OpenWorkbookOffset(1)),
            new("Save workbook", () => _ = SaveAsync()),
            new("Save copy (.9to1d)…", () => _ = RunBusyAsync(PickSaveAsAsync, "save a managed workbook copy")),
            new("Import .xlsx…", () => _ = RunBusyAsync(PickImportAsync, "import an XLSX workbook")),
            new("Export .xlsx…", () => _ = RunBusyAsync(PickExportAsync, "export this workbook")),
        ]);
        AddMenuButton("Data.Menu.Edit", "Edit",
        [
            new("Undo", UndoSpreadsheetEdit),
            new("Redo", RedoSpreadsheetEdit),
            new("Edit formula…", OpenFormulaEditor),
        ]);
        AddMenuButton("Data.Menu.Insert", "Insert",
        [
            new("Chart from selection", CreateChartFromSelection),
            new("Table from selection", CreateSpreadsheetTable),
            new("New sheet", AddSheet),
        ]);
        AddMenuButton("Data.Menu.Format", "Format",
        [
            new("Bold", () => ApplySelectionFormat(DataCellFormatMetadata.FontWeight, "700", "Applied bold formatting.")),
            new("Italic", () => ApplySelectionFormat(DataCellFormatMetadata.Italic, "true", "Applied italic formatting.")),
            new("Underline", () => ApplySelectionFormat(DataCellFormatMetadata.Underline, "true", "Applied underline formatting.")),
            new("Cell fill", () => ApplySelectionFormat(DataCellFormatMetadata.Fill, "AccentSubtle", "Applied cell fill.")),
            new("Align left", () => ApplySelectionFormat(DataCellFormatMetadata.HorizontalAlignment, "left", "Left-aligned selected cells.")),
            new("Align center", () => ApplySelectionFormat(DataCellFormatMetadata.HorizontalAlignment, "center", "Centered selected cells.")),
            new("Percentage", () => ApplySelectionFormat(DataCellFormatMetadata.NumberFormat, "percent", "Applied percentage number format.")),
        ]);
        AddMenuButton("Data.Menu.Data", "Data",
        [
            new("Sort A→Z", () => SortSpreadsheet(true)),
            new("Sort Z→A", () => SortSpreadsheet(false)),
            new("Filter & table options", ToggleGridToolbar),
            new("Apply filter", ApplySpreadsheetFilter),
            new("Clear filter", ClearSpreadsheetFilter),
            new("Create table", CreateSpreadsheetTable),
            new("Remove table", RemoveSpreadsheetTable),
            new("Sheet options (rename / delete)", ToggleSheetHeader),
        ]);
        AddMenuButton("Data.Menu.Tools", "Tools",
        [
            new("SQL query", ScrollToSql),
            new("Named ranges", ScrollToNamedRanges),
            new("Review AI edit…", OpenAiReview),
        ]);
        AddMenuButton("Data.Menu.View", "View",
        [
            new("Toggle sheets & fields panel", () =>
            {
                var current = _route.Explorer.GetValue(HavenProperties.Visibility, HavenValueSource.Explicit) is HavenVisibility v && v == HavenVisibility.Visible;
                _route.Explorer.SetValue(HavenProperties.Visibility, current ? HavenVisibility.Collapsed : HavenVisibility.Visible);
            }),
            new("Toggle sheet drawings", () =>
            {
                var current = _route.DrawingsCard.GetValue(HavenProperties.Visibility, HavenValueSource.Explicit) is HavenVisibility v && v == HavenVisibility.Visible;
                _route.DrawingsCard.SetValue(HavenProperties.Visibility, current ? HavenVisibility.Collapsed : HavenVisibility.Visible);
            }),
            new("Freeze panes at selected cell", FreezePanesAtSelection),
            new("Unfreeze panes", () => SpreadsheetSurface()?.SetFrozenPanes(0, 0)),
            new("Reset zoom to 100%", () => SpreadsheetSurface()?.SetZoom(1)),
        ]);
        AddMenuButton("Data.Menu.Help", "Help",
        [
            new("Functions and formula help", OpenFormulaEditor),
            new("Keyboard shortcuts", ShowKeyboardShortcuts),
        ]);
    }

    private void AddMenuButton(string name, string label, IReadOnlyList<PopupMenuItem> items)
    {
        HavenButton? button = null;
        button = RecoveredButton(name, label, () => OpenMenu(button!, label, items));
        button.Variant = ButtonVariant.Text;
        _route.MenuBar.Add(button);
    }

    private void OpenMenu(HavenButton anchor, string label, IReadOnlyList<PopupMenuItem> items)
    {
        _openMenu?.Dismiss();
        _openMenu = new PopupMenu(anchor, _route.Root, items, accessibleName: $"{label} menu");
        _route.Root.Add(_openMenu);
    }

    private void ShowKeyboardShortcuts() =>
        _route.SetStatus("Shortcuts: arrows move, Shift+arrows extend the selection, type to edit, Enter commits, Escape cancels, Ctrl+Z/Ctrl+Y undo/redo, Ctrl+A selects the used range, Ctrl+Home/End jump to the used range bounds. Copy and paste use tab-separated cells.");

    private void FreezePanesAtSelection()
    {
        var surface = SpreadsheetSurface();
        if (surface is null) return;
        var rows = surface.ActiveRow;
        var columns = surface.ActiveColumn;
        if (rows == 0 && columns == 0) rows = 1;
        surface.SetFrozenPanes(rows, columns);
        _route.SetStatus($"Panes frozen above row {rows + 1} and left of column {columns + 1}.");
    }

    // ---- s5.B.d.i.1 trailing toolbar group -----------------------------------

    private void BuildTrailingToolbar()
    {
        var toolbar = _route.WorkbookToolbar;
        // History moves to the workbook toolbar per the Atlas grouping; the
        // retained grid-toolbar buttons keep their names and handlers.
        foreach (var button in new[] { _spreadsheetUndoButton, _spreadsheetRedoButton })
        {
            if (button?.Parent is { } parent) parent.Remove(button);
        }
        var ordered = toolbar.Children.ToArray();
        foreach (var child in ordered) toolbar.Remove(child);
        if (_spreadsheetUndoButton is not null) toolbar.Add(_spreadsheetUndoButton);
        if (_spreadsheetRedoButton is not null) toolbar.Add(_spreadsheetRedoButton);
        toolbar.Add(AtlasButton("Data.Toolbar.Format", "Format", ToggleFormatToolbar));
        foreach (var child in ordered) toolbar.Add(child);

        // The chart entry created by InitializeCharting joins the trailing
        // group instead of living only at the end of the grid toolbar.
        var chartButton = _route.Root.DescendantsAndSelf().OfType<HavenButton>().FirstOrDefault(element => element.Name == "Data.Chart.Create");
        if (chartButton?.Parent is { } chartParent)
        {
            chartParent.Remove(chartButton);
            toolbar.Add(DataHavenScene.StyleToolbarButton(chartButton));
        }

        toolbar.Add(AtlasButton("Data.Toolbar.Functions", "∑ Functions", OpenFormulaEditor));
        toolbar.Add(AtlasButton("Data.Toolbar.Filter", "Filter", ToggleGridToolbar));
        toolbar.Add(AtlasButton("Data.Toolbar.Sql", "SQL", ScrollToSql));
        var review = new HavenButton { Name = "Data.Toolbar.ReviewAi", Content = "Review AI edit", Variant = ButtonVariant.Secondary };
        review.Accessibility.AccessibleName = "Review AI edit";
        review.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(7)));
        review.SetValue(HavenProperties.Padding, HavenThickness.Parse("0px 12px"));
        review.SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
        review.SetValue(HavenProperties.FontSize, 12d);
        review.SetValue(HavenProperties.FontWeight, 650);
        review.Invoked += (_, _) => OpenAiReview();
        toolbar.Add(review);
    }

    private static HavenButton AtlasButton(string name, string label, Action action)
    {
        var button = new HavenButton { Name = name, Content = label, Variant = ButtonVariant.Ghost };
        button.Accessibility.AccessibleName = label;
        DataHavenScene.StyleToolbarButton(button);
        button.Invoked += (_, _) => action();
        return button;
    }

    private void OpenWorkbookOffset(int delta) =>
        _ = RunBusyAsync(() => MoveWorkbookAsync(delta), delta < 0 ? "open the previous workbook" : "open the next workbook");

    private void ToggleFormatToolbar() => ToggleDataStrip("Data.Format.Toolbar", "Data.Grid.Toolbar", "Data.Sheet.Header",
        "Format: adjust fonts, alignment, borders, number format or validation.");

    private void ToggleGridToolbar() => ToggleDataStrip("Data.Grid.Toolbar", "Data.Format.Toolbar", "Data.Sheet.Header",
        "Filter & table: sort, create tables, filter the active column, freeze panes or zoom.");

    private void ToggleSheetHeader() => ToggleDataStrip("Data.Sheet.Header", "Data.Format.Toolbar", "Data.Grid.Toolbar",
        "Sheet options: rename, add or delete sheets.");

    private void ToggleDataStrip(string targetName, string other1, string other2, string openedStatus)
    {
        var target = _route.Root.DescendantsAndSelf().OfType<Container>().FirstOrDefault(element => element.Name == targetName);
        if (target is null) return;
        var nextOpen = target.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible;
        target.SetValue(HavenProperties.Visibility, nextOpen ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        if (nextOpen)
        {
            foreach (var name in new[] { other1, other2 })
            {
                var other = _route.Root.DescendantsAndSelf().OfType<Container>().FirstOrDefault(element => element.Name == name);
                other?.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
            }
            _route.SetStatus(openedStatus);
        }
    }

    private void ScrollToSql()
    {
        _route.QueryPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        ScrollEditorToDeferred(_route.SqlInput);
        _route.SetStatus("SQL: sheets are exposed as read-only tables with columns A, B, C… and a _row column. Run a SELECT to preview; writes are refused.");
    }

    private void ScrollToNamedRanges()
    {
        if (_namedRangesCard is null) return;
        _namedRangesCard.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        ScrollEditorToDeferred(_namedRangesCard);
    }

    // Scroll after the next layout pass: a just-shown card still has collapsed
    // bounds at synchronous call time, and scrolling on those stale bounds
    // previously jumped to the very bottom (MaxScrollY fallback).
    private void ScrollEditorToDeferred(HavenElement element) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollEditorTo(element));

    private void ScrollEditorTo(HavenElement element)
    {
        var editor = _route.Editor;
        if (element.Bounds.Height <= 0 || editor.Bounds.Height <= 0) return;
        var contentY = element.Bounds.Y - editor.Bounds.Y + editor.ScrollY - 12;
        editor.ScrollY = Math.Clamp(contentY, 0, editor.MaxScrollY);
    }

    // ---- s5.B.d.ii formula-expression editor ---------------------------------

    private void BuildFormulaEditor()
    {
        _formulaEditorCard = RecoveredCard("Data.FormulaEditor");
        _formulaEditorCard.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _formulaEditorCard.Accessibility.AccessibleName = "Formula expression editor";

        var row = new Container { Name = "Data.FormulaEditor.Row", Layout = HavenLayout.Grid, Columns = "70px 1fr Auto Auto", Rows = "Auto" };
        row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
        _formulaEditorTarget = new HavenText("") { Name = "Data.FormulaEditor.Target", Level = TextLevel.Caption };
        _formulaEditorTarget.SetValue(HavenProperties.Column, 0);
        _formulaEditorTarget.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        row.Add(_formulaEditorTarget);

        _formulaEditorInput = RecoveredInput("Data.FormulaEditor.Input", "Formula expression", "");
        _formulaEditorInput.SetValue(HavenProperties.Column, 1);
        _formulaEditorInput.SetValue(HavenProperties.FontFamily, "Code");
        _formulaEditorInput.TextChanged += (_, _) => OnFormulaEditorTextChanged();
        row.Add(_formulaEditorInput);

        var cancel = AtlasButton("Data.FormulaEditor.Cancel", "✕ Cancel", CancelFormulaEditor);
        cancel.SetValue(HavenProperties.Column, 2);
        row.Add(cancel);
        var commit = AtlasButton("Data.FormulaEditor.Commit", "✓ Commit", CommitFormulaEditor);
        commit.Variant = ButtonVariant.Primary;
        commit.SetValue(HavenProperties.Column, 3);
        row.Add(commit);
        _formulaEditorCard.Add(row);

        var insertRow = RecoveredToolbar("Data.FormulaEditor.InsertFunctions");
        foreach (var function in new[] { "SUM", "AVERAGE", "MIN", "MAX", "COUNT", "IF" })
        {
            var captured = function;
            insertRow.Add(AtlasButton($"Data.FormulaEditor.Insert.{captured}", $"Insert {captured}", () => InsertFunctionIntoEditor(captured)));
        }
        _formulaEditorCard.Add(insertRow);

        _formulaHelpText = new HavenText("") { Name = "Data.FormulaEditor.Help", Level = TextLevel.Caption };
        _formulaHelpText.Accessibility.AccessibleName = "Function help for the active expression";
        _formulaEditorCard.Add(_formulaHelpText);

        // Referenced ranges as coloured token chips (s5.B.d.ii.1): same palette
        // cycle per token position; activating a chip selects that range.
        _formulaTokenRow = RecoveredToolbar("Data.FormulaEditor.Tokens");
        _formulaTokenRow.Accessibility.AccessibleName = "Referenced ranges in the active expression";
        _formulaEditorCard.Add(_formulaTokenRow);

        InsertEditorChildAfter("Data.Grid.FormulaBar", _formulaEditorCard);
    }

    private void InsertEditorChildAfter(string anchorName, HavenElement child)
    {
        var editor = _route.Editor;
        var children = editor.Children.ToArray();
        foreach (var existing in children) editor.Remove(existing);
        var inserted = false;
        foreach (var existing in children)
        {
            editor.Add(existing);
            if (!inserted && existing.Name == anchorName)
            {
                editor.Add(child);
                inserted = true;
            }
        }
        if (!inserted) editor.Add(child);
    }

    private void OpenFormulaEditor()
    {
        if (_disposed || Workbook is null || CurrentSheet is null) { _route.SetStatus("Open a workbook before editing a formula."); return; }
        var surface = SpreadsheetSurface();
        var row = surface?.ActiveRow ?? _selectedRow;
        var column = surface?.ActiveColumn ?? _selectedColumn;
        if (_cellEditSession?.IsEditing == true)
        {
            if (_cellEditSession.Pending!.SheetId == CurrentSheet.Id && _cellEditSession.Pending.Row == row && _cellEditSession.Pending.Column == column)
            {
                ShowFormulaEditorCard();
                return;
            }
            _cellEditSession.Cancel();
        }
        _cellEditSession ??= new DataCellEditSession(Workbook, _formulaEngine);
        if (!ReferenceEquals(_cellEditSession.Workbook, Workbook)) _cellEditSession = new DataCellEditSession(Workbook, _formulaEngine);
        var pending = _cellEditSession.BeginEdit(CurrentSheet, row, column);
        _syncingFormulaEditor = true;
        try
        {
            if (_formulaEditorTarget is not null) _formulaEditorTarget.Content = pending.Address;
            if (_formulaEditorInput is not null) _formulaEditorInput.Text = pending.PendingText;
        }
        finally { _syncingFormulaEditor = false; }
        RefreshFormulaHelp(pending.PendingText);
        ShowFormulaEditorCard();
        _route.SetStatus($"Editing {CurrentSheet.Name}!{pending.Address}. Commit applies to this cell only; Cancel leaves it unchanged.");
    }

    private void ShowFormulaEditorCard()
    {
        _formulaEditorCard?.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        if (_formulaEditorCard is not null) ScrollEditorToDeferred(_formulaEditorCard);
    }

    private void HideFormulaEditor() => _formulaEditorCard?.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

    private void OnFormulaEditorTextChanged()
    {
        if (_syncingFormulaEditor || _cellEditSession?.IsEditing != true) return;
        var text = _formulaEditorInput?.Text ?? string.Empty;
        _cellEditSession.UpdatePendingText(text);
        RefreshFormulaHelp(text);
    }

    private void InsertFunctionIntoEditor(string functionName)
    {
        if (_cellEditSession?.IsEditing != true) return;
        try
        {
            var pending = _cellEditSession.InsertFunction(functionName);
            _syncingFormulaEditor = true;
            try { if (_formulaEditorInput is not null) _formulaEditorInput.Text = pending.PendingText; }
            finally { _syncingFormulaEditor = false; }
            RefreshFormulaHelp(pending.PendingText);
        }
        catch (Exception ex) { _route.SetStatus("Couldn’t insert the function: " + ex.Message); }
    }

    private static readonly string[] FormulaTokenColours = ["Accent", "AccentSecondary", "Warning", "Danger", "TextSecondary"];

    private void RefreshFormulaHelp(string text)
    {
        if (_formulaHelpText is null) return;
        var function = DetectFunctionAtCaret(text);
        var tokens = CurrentSheet is null ? [] : DataFormulaReferenceUtility.ExtractReferenceTokens(text, CurrentSheet.Name);
        RebuildFormulaTokenChips(tokens);
        var references = tokens.Count == 0 ? string.Empty : $"  References: {string.Join(", ", tokens.Select(token => token.Text))}.";
        if (function is null)
        {
            _formulaHelpText.Content = $"Type an expression, or insert a function below.{references}";
            return;
        }
        var (signature, description) = FunctionHelp.TryGetValue(function, out var help)
            ? help
            : ($"arguments for {function}", $"Calculated by the workbook formula engine.{references}");
        _formulaHelpText.Content = $"{function.ToUpperInvariant()}  ·  Tab to complete — or use Insert {function.ToUpperInvariant()}\n{signature}\n{description}{references}";
    }

    private void RebuildFormulaTokenChips(IReadOnlyList<DataFormulaReferenceToken> tokens)
    {
        if (_formulaTokenRow is null) return;
        _formulaTokenRow.Children.ToList().ForEach(child => _formulaTokenRow.Remove(child));
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var chip = AtlasButton($"Data.FormulaEditor.Token.{i}", token.Text, () => NavigateToToken(token));
            chip.SetValue(HavenProperties.Foreground, FormulaTokenColours[i % FormulaTokenColours.Length]);
            _formulaTokenRow.Add(chip);
        }
    }

    private void NavigateToToken(DataFormulaReferenceToken token)
    {
        if (Workbook is null || CurrentSheet is null) return;
        if (!string.IsNullOrWhiteSpace(token.SheetName) && !token.SheetName.Equals(CurrentSheet.Name, StringComparison.OrdinalIgnoreCase))
        {
            var index = Workbook.Sheets.FindIndex(sheet => sheet.Name.Equals(token.SheetName, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                _route.SetStatus($"Referenced sheet ‘{token.SheetName}’ is not in this workbook.");
                return;
            }
            OnSheetSelected(index);
        }
        var surface = SpreadsheetSurface();
        if (surface is null) return;
        surface.SelectRange(token.Range.StartRow, token.Range.StartColumn, token.Range.EndRow, token.Range.EndColumn);
        _route.SetStatus($"Selected referenced range {token.Text} from the active expression.");
    }

    /// <summary>
    /// Tab completion for the expression editor (s5.B.d.ii.1). The Haven input
    /// router moves focus on Tab before any Input handling, so DataPage
    /// intercepts Tab in the Avalonia tunnel phase while the editor is open:
    /// a completable function word at the caret is completed (and the key
    /// handled); otherwise Tab keeps its normal focus behaviour.
    /// </summary>
    internal bool TryCompleteFunctionWithTab()
    {
        if (_cellEditSession?.IsEditing != true || _formulaEditorInput is null ||
            _formulaEditorCard?.GetValue(HavenProperties.Visibility) != HavenVisibility.Visible)
            return false;
        var input = _formulaEditorInput;
        var text = input.Text;
        var caret = Math.Clamp(input.CaretIndex, 0, text.Length);
        var start = caret;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '_')) start--;
        if (start == caret) return false;
        var word = text[start..caret];
        if (!char.IsLetter(word[0])) return false;
        if (caret < text.Length && text[caret] == '(') return false;
        var candidates = FunctionHelp.Keys
            .Where(key => key.StartsWith(word, StringComparison.OrdinalIgnoreCase))
            .OrderBy(key => key.Length).ThenBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0) return false;
        string replacement;
        if (candidates.Length == 1)
        {
            replacement = candidates[0].ToUpperInvariant() + "(";
        }
        else
        {
            var common = candidates[0];
            foreach (var candidate in candidates.Skip(1))
            {
                var length = 0;
                while (length < common.Length && length < candidate.Length &&
                       char.ToUpperInvariant(common[length]) == char.ToUpperInvariant(candidate[length])) length++;
                common = common[..length];
            }
            if (common.Length <= word.Length)
            {
                if (_formulaHelpText is not null)
                    _formulaHelpText.Content = $"Tab to complete {word} — candidates: {string.Join(", ", candidates.Select(candidate => candidate.ToUpperInvariant()))}. Keep typing to narrow, or use an Insert button.";
                _route.SetStatus($"Multiple functions start with ‘{word}’: {string.Join(", ", candidates.Select(candidate => candidate.ToUpperInvariant()))}. Keep typing to narrow the completion.");
                return true;
            }
            replacement = common.ToUpperInvariant();
        }
        var updated = text[..start] + replacement + text[caret..];
        _cellEditSession.UpdatePendingText(updated);
        _syncingFormulaEditor = true;
        try { input.Text = updated; }
        finally { _syncingFormulaEditor = false; }
        var newCaret = start + replacement.Length;
        input.SetSelection(newCaret, newCaret);
        RefreshFormulaHelp(updated);
        return true;
    }

    private static string? DetectFunctionAtCaret(string text)
    {
        var open = text.LastIndexOf('(');
        if (open <= 0) return null;
        var start = open;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '_')) start--;
        if (start == open) return null;
        var name = text[start..open];
        return name.StartsWith("=", StringComparison.Ordinal) ? null : name;
    }

    private void CommitFormulaEditor()
    {
        if (_disposed || _cellEditSession?.Pending is not { } pending || Workbook is null || CurrentSheet is null) return;
        if (pending.SheetId != CurrentSheet.Id) { CancelFormulaEditor(); return; }
        var text = _formulaEditorInput?.Text ?? pending.PendingText;
        _cellEditSession.UpdatePendingText(text);
        if (!text.TrimStart().StartsWith("=", StringComparison.Ordinal))
        {
            var validation = ValidateCellValue(CurrentSheet, pending.Row, pending.Column, text);
            if (!validation.IsValid)
            {
                _route.SetStatus($"Validation blocked the edit: {validation.Message} Your expression was kept for correction.");
                return;
            }
        }
        CaptureSpreadsheetUndo();
        DataCellEditCommitResult committed;
        try { committed = _cellEditSession.Commit(); }
        catch (Exception ex) { _route.SetStatus("Couldn’t commit the formula: " + ex.Message); return; }
        RecalculateWorkbook();
        _lastQueryResult = null;
        MarkDirty();
        HideFormulaEditor();
        RenderCurrent();
        _route.SetStatus(committed.IsError
            ? $"Committed {pending.SheetName}!{pending.Address} with calculation error {committed.DisplayedValue}."
            : $"Committed {pending.SheetName}!{pending.Address}: {committed.DisplayedValue}.");
    }

    private void CancelFormulaEditor()
    {
        if (_cellEditSession?.Pending is { } pending)
        {
            _cellEditSession.Cancel();
            HideFormulaEditor();
            RenderCurrent();
            _route.SetStatus($"Formula edit cancelled. {pending.SheetName}!{pending.Address} is unchanged.");
        }
        else HideFormulaEditor();
    }

    // ---- Named ranges ---------------------------------------------------------

    private void BuildNamedRangesCard()
    {
        _namedRangesCard = RecoveredCard("Data.NamedRanges");
        _namedRangesCard.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _namedRangesCard.Accessibility.AccessibleName = "Named ranges";
        _namedRangesCard.Add(new HavenText("Named ranges") { Name = "Data.NamedRanges.Heading", Level = TextLevel.H2 });
        _namedRangesCard.Add(new HavenText("Create a name for the current selection, then use it in formulas such as =SUM(Inputs).") { Name = "Data.NamedRanges.Caption", Level = TextLevel.Caption });

        var row = RecoveredToolbar("Data.NamedRanges.Actions");
        _namedRangeNameInput = RecoveredInput("Data.NamedRanges.Name", "New named range name", "Inputs");
        _namedRangeNameInput.SetValue(HavenProperties.MaxWidth, HavenLength.Px(220));
        row.Add(_namedRangeNameInput);
        row.Add(AtlasButton("Data.NamedRanges.Create", "Create named range from selection", CreateNamedRangeFromSelection));
        _namedRangesCard.Add(row);

        _namedRangesList = new Container { Name = "Data.NamedRanges.List", Layout = HavenLayout.Vertical };
        _namedRangesList.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        _namedRangesCard.Add(_namedRangesList);

        InsertEditorChildAfter("Data.Explorer", _namedRangesCard);
        SyncNamedRangesList();
    }

    private void SyncNamedRangesList()
    {
        if (_namedRangesList is null) return;
        _namedRangesList.Children.ToList().ForEach(child => _namedRangesList.Remove(child));
        if (Workbook is null || Workbook.NamedRanges.Count == 0)
        {
            _namedRangesList.Add(new HavenText("No named ranges yet. Select cells, type a name above, and choose Create named range from selection.") { Name = "Data.NamedRanges.Empty", Level = TextLevel.Caption });
            return;
        }
        foreach (var range in Workbook.NamedRanges)
        {
            var captured = range;
            var row = new Container { Name = $"Data.NamedRanges.Row.{captured.Name}", Layout = HavenLayout.Horizontal };
            row.SetValue(HavenProperties.Gap, HavenLength.Px(8));
            var open = AtlasButton($"Data.NamedRanges.Open.{captured.Name}", $"{captured.Name} → {captured.RefersTo}", () => NavigateToNamedRange(captured));
            open.SetValue(HavenProperties.MinWidth, HavenLength.Px(260));
            row.Add(open);
            row.Add(AtlasButton($"Data.NamedRanges.Delete.{captured.Name}", $"Delete {captured.Name}", () => DeleteNamedRange(captured)));
            _namedRangesList.Add(row);
        }
    }

    private void CreateNamedRangeFromSelection()
    {
        if (_disposed || Workbook is null || CurrentSheet is null) return;
        var name = (_namedRangeNameInput?.Text ?? string.Empty).Trim();
        var surface = SpreadsheetSurface();
        var selection = surface?.Selection ?? new DataSpreadsheetRange(_selectedRow, _selectedColumn, _selectedRow, _selectedColumn);
        if (!IsValidNamedRangeName(name, out var error))
        {
            _route.SetStatus($"Couldn’t create the named range: {error} Your name was kept for correction.");
            return;
        }
        if (Workbook.NamedRanges.Any(value => value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            _route.SetStatus($"A named range called ‘{name}’ already exists. Choose another name or delete the existing range.");
            return;
        }
        var refersTo = $"{QuoteSheetName(CurrentSheet.Name)}!{AbsoluteAddress(selection.StartRow, selection.StartColumn)}:{AbsoluteAddress(selection.EndRow, selection.EndColumn)}";
        if (selection.RowCount == 1 && selection.ColumnCount == 1)
            refersTo = $"{QuoteSheetName(CurrentSheet.Name)}!{AbsoluteAddress(selection.StartRow, selection.StartColumn)}";
        CaptureSpreadsheetUndo();
        Workbook.NamedRanges.Add(new DataNamedRange { Name = name, RefersTo = refersTo });
        MarkDirty();
        RenderCurrent();
        _route.SetStatus($"Created named range ‘{name}’ for {refersTo}. Use it in formulas, for example =SUM({name}).");
    }

    private void DeleteNamedRange(DataNamedRange range)
    {
        if (_disposed || Workbook is null || !Workbook.NamedRanges.Contains(range)) return;
        CaptureSpreadsheetUndo();
        Workbook.NamedRanges.Remove(range);
        MarkDirty();
        RenderCurrent();
        _route.SetStatus($"Deleted named range ‘{range.Name}’. Formulas using it now report an unknown name until corrected.");
    }

    private void NavigateToNamedRange(DataNamedRange range)
    {
        if (Workbook is null || CurrentSheet is null) return;
        if (!TryParseNamedRangeRefersTo(range.RefersTo, out var sheetIndex, out var selection))
        {
            _route.SetStatus($"Named range ‘{range.Name}’ refers to ‘{range.RefersTo}’, which this sheet view can’t navigate to.");
            return;
        }
        if (sheetIndex != _sheetIndex) OnSheetSelected(sheetIndex);
        SpreadsheetSurface()?.SelectRange(selection.StartRow, selection.StartColumn, selection.EndRow, selection.EndColumn);
        SyncNamedRangesList();
        _route.SetStatus($"Selected named range ‘{range.Name}’ ({range.RefersTo}).");
    }

    private bool TryParseNamedRangeRefersTo(string? refersTo, out int sheetIndex, out DataSpreadsheetRange selection)
    {
        sheetIndex = -1;
        selection = default;
        if (Workbook is null || string.IsNullOrWhiteSpace(refersTo)) return false;
        var bang = LastBangOutsideQuotes(refersTo.Trim());
        if (bang < 0) return false;
        var sheetPart = refersTo.Trim()[..bang].Trim();
        if (sheetPart.StartsWith('\'') && sheetPart.EndsWith('\'') && sheetPart.Length >= 2)
            sheetPart = sheetPart[1..^1].Replace("''", "'", StringComparison.Ordinal);
        sheetIndex = Workbook.Sheets.FindIndex(sheet => sheet.Name.Equals(sheetPart, StringComparison.OrdinalIgnoreCase));
        if (sheetIndex < 0) return false;
        var addressPart = refersTo.Trim()[(bang + 1)..].Replace("$", string.Empty, StringComparison.Ordinal);
        var parts = addressPart.Split(':');
        if (parts.Length is < 1 or > 2) return false;
        if (!TryParseCellAddress(parts[0], out var startRow, out var startColumn)) return false;
        if (parts.Length == 1) { selection = new DataSpreadsheetRange(startRow, startColumn, startRow, startColumn); return true; }
        if (!TryParseCellAddress(parts[1], out var endRow, out var endColumn)) return false;
        selection = DataSpreadsheetRange.Normalize(startRow, startColumn, endRow, endColumn);
        return true;
    }

    private static int LastBangOutsideQuotes(string text)
    {
        var inQuotes = false;
        var last = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\'') inQuotes = !inQuotes;
            else if (text[i] == '!' && !inQuotes) last = i;
        }
        return last;
    }

    private static bool TryParseCellAddress(string text, out int row, out int column)
    {
        row = column = 0;
        var value = (text ?? string.Empty).Trim();
        var split = 0;
        while (split < value.Length && char.IsLetter(value[split])) split++;
        if (split == 0 || split == value.Length || !int.TryParse(value[split..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var oneBasedRow) || oneBasedRow < 1) return false;
        long oneBasedColumn = 0;
        for (var i = 0; i < split; i++)
        {
            var letter = char.ToUpperInvariant(value[i]);
            if (letter is < 'A' or > 'Z') return false;
            oneBasedColumn = oneBasedColumn * 26 + (letter - 'A' + 1);
            if (oneBasedColumn > DataSpreadsheetSurface.MaximumColumns) return false;
        }
        row = oneBasedRow - 1;
        column = (int)oneBasedColumn - 1;
        return true;
    }

    private static string AbsoluteAddress(int row, int column) =>
        $"${DataFormulaReferenceUtility.ColumnName(column)}${(row + 1).ToString(CultureInfo.InvariantCulture)}";

    private static string QuoteSheetName(string sheetName)
    {
        if (sheetName.Length > 0 && sheetName.All(character => char.IsLetterOrDigit(character) || character == '_' || character == '.') && !char.IsDigit(sheetName[0]))
            return sheetName;
        return "'" + sheetName.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static bool IsValidNamedRangeName(string name, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(name)) { error = "enter a name such as Inputs."; return false; }
        if (!(char.IsLetter(name[0]) || name[0] == '_' || name[0] == '\\'))
        {
            error = "names start with a letter, underscore or backslash."; return false;
        }
        if (name.Any(character => !(char.IsLetterOrDigit(character) || character is '_' or '.' or '\\')))
        {
            error = "names contain only letters, digits, underscores and periods."; return false;
        }
        // A1/R1C1-style names would be ambiguous with cell references.
        var looksLikeCell = name.Length >= 2 && name.TakeWhile(char.IsLetter).Count() is >= 1 and <= 3 && int.TryParse(name[name.TakeWhile(char.IsLetter).Count()..], NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (looksLikeCell && int.TryParse(name[name.TakeWhile(char.IsLetter).Count()..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rowNumber) && rowNumber >= 1)
        {
            error = "‘" + name + "’ looks like a cell address; choose a name such as Inputs.";
            return false;
        }
        return true;
    }

    // ---- s5.B.d.iv AI action review ------------------------------------------

    private void BuildAiReviewCard()
    {
        _aiReviewCard = RecoveredCard("Data.AiReview");
        _aiReviewCard.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        _aiReviewCard.SetValue(HavenProperties.Background, "SurfaceRaised");
        _aiReviewCard.Accessibility.AccessibleName = "Review AI edit";
        _aiReviewCard.Add(new HavenText("DATA · ACTION REVIEW") { Name = "Data.AiReview.Caption", Level = TextLevel.Caption });
        _aiReviewCard.Add(new HavenText("Approve this change?") { Name = "Data.AiReview.Title", Level = TextLevel.H2 });

        _aiReviewTarget = new HavenText("") { Name = "Data.AiReview.Target", Level = TextLevel.Caption };
        _aiReviewCard.Add(_aiReviewTarget);

        var instructionRow = RecoveredToolbar("Data.AiReview.Instruction.Row");
        _aiReviewInstructionInput = RecoveredInput("Data.AiReview.Instruction", "Instruction for the Agent proposal", "e.g. Normalise category names");
        instructionRow.Add(_aiReviewInstructionInput);
        _aiReviewProposeButton = AtlasButton("Data.AiReview.ProposeWithAgent", "Propose with Agent", ProposeWithAgent);
        instructionRow.Add(_aiReviewProposeButton);
        _aiReviewCard.Add(instructionRow);

        var proposedRow = RecoveredToolbar("Data.AiReview.Proposed.Row");
        proposedRow.Add(new HavenText("Proposed value (from Agent)") { Name = "Data.AiReview.Proposed.Label", Level = TextLevel.Caption });
        _aiReviewProposedInput = RecoveredInput("Data.AiReview.ProposedValue", "Proposed value from the Agent", "New value or =SUM(A1:A3)");
        _aiReviewProposedInput.TextChanged += (_, _) => OnAiReviewProposedChanged();
        proposedRow.Add(_aiReviewProposedInput);
        _aiReviewCard.Add(proposedRow);

        _aiReviewDiff = new HavenText("") { Name = "Data.AiReview.Diff", Level = TextLevel.Caption };
        _aiReviewDiff.SetValue(HavenProperties.FontFamily, "Code");
        _aiReviewCard.Add(_aiReviewDiff);

        _aiReviewScope = new HavenText("") { Name = "Data.AiReview.Scope", Level = TextLevel.Caption };
        _aiReviewCard.Add(_aiReviewScope);
        _aiReviewRecovery = new HavenText("") { Name = "Data.AiReview.Recovery", Level = TextLevel.Caption };
        _aiReviewCard.Add(_aiReviewRecovery);
        _aiReviewStatus = new HavenText("Not executed — proposed change only.") { Name = "Data.AiReview.Status", Level = TextLevel.Caption };
        _aiReviewCard.Add(_aiReviewStatus);

        _aiReviewCard.Add(new HavenText("This approval applies only to the change shown above.") { Name = "Data.AiReview.AppliesOnly", Level = TextLevel.Caption });

        var footer = RecoveredToolbar("Data.AiReview.Footer");
        var close = AtlasButton("Data.AiReview.Close", "✕ Close", CloseAiReview);
        footer.Add(close);
        _aiReviewRejectButton = AtlasButton("Data.AiReview.Reject", "Reject", RejectAiReview);
        footer.Add(_aiReviewRejectButton);
        _aiReviewApproveButton = AtlasButton("Data.AiReview.Approve", "Approve 1-cell update", ApproveAiReview);
        _aiReviewApproveButton.Variant = ButtonVariant.Primary;
        footer.Add(_aiReviewApproveButton);
        _aiReviewExecuteButton = AtlasButton("Data.AiReview.Execute", "Execute approved change", ExecuteAiReview);
        _aiReviewExecuteButton.SetValue(HavenProperties.Enabled, false);
        footer.Add(_aiReviewExecuteButton);
        _aiReviewCard.Add(footer);

        InsertEditorChildAfter("Data.Sheet.Tabs", _aiReviewCard);
    }

    private void OpenAiReview()
    {
        if (_disposed || Workbook is null || CurrentSheet is null) { _route.SetStatus("Open a workbook before reviewing an AI edit."); return; }
        var surface = SpreadsheetSurface();
        var row = surface?.ActiveRow ?? _selectedRow;
        var column = surface?.ActiveColumn ?? _selectedColumn;
        var address = Address(row, column);

        if (_aiReview is { Status: DataMutationReviewStatus.Approved } && _aiReviewTargetCell is { } approvedTarget
            && approvedTarget.SheetId == CurrentSheet.Id && approvedTarget.Row == row && approvedTarget.Column == column)
        {
            ShowAiReviewCard();
            return;
        }

        _aiReviewTargetCell = (CurrentSheet.Id, CurrentSheet.Name, row, column, address);
        var cell = CurrentSheet.GetCell(row, column);
        var proposed = !string.IsNullOrWhiteSpace(cell?.Formula) ? cell!.Formula : cell?.Value ?? string.Empty;
        _syncingAiReview = true;
        try { if (_aiReviewProposedInput is not null) _aiReviewProposedInput.Text = proposed; }
        finally { _syncingAiReview = false; }
        RebuildAiReview(proposed);
        ShowAiReviewCard();
        _route.SetStatus($"AI edit review for {CurrentSheet.Name}!{address}: nothing has changed until you approve and execute this exact change.");
    }

    // Live Agent proposal (s5.B.d.iv producer side): the injected canonical
    // Dulche/model-provider source drafts exactly one proposed value for the
    // pinned target; the result only fills the proposed-value field and still
    // needs Reject/Approve/Execute review below. Hosts without a connected
    // model provider get an honest unavailable message (standalone host).
    private async void ProposeWithAgent()
    {
        if (_disposed || Workbook is null || CurrentSheet is null || _aiReviewTargetCell is not { } target) return;
        if (_aiReview is { Status: DataMutationReviewStatus.Approved })
        {
            _route.SetStatus("This change is already approved. Reject or close the review before proposing a different change.");
            return;
        }
        if (_agentProposals is null)
        {
            _route.SetStatus("Agent proposals are not connected in this host. Enter the proposed value directly, then review it below.");
            return;
        }
        var instruction = (_aiReviewInstructionInput?.Text ?? string.Empty).Trim();
        if (instruction.Length == 0)
        {
            _route.SetStatus("Describe the change you want the Agent to propose, then choose Propose with Agent.");
            return;
        }
        var cell = CurrentSheet.GetCell(target.Row, target.Column);
        var request = new DataAgentProposalRequest(instruction, Workbook.Id, Workbook.Title,
            target.SheetId, target.SheetName, target.Row, target.Column, target.Address,
            cell?.Value ?? string.Empty, cell?.Formula ?? string.Empty);
        _aiReviewProposeButton?.SetValue(HavenProperties.Enabled, false);
        _route.SetStatus("Asking the Agent for a proposal…");
        if (_aiReviewStatus is not null) _aiReviewStatus.Content = "Waiting for the Agent proposal…";
        try
        {
            var result = await _agentProposals.ProposeAsync(request, CancellationToken.None);
            _route.SetStatus(result.Message);
            if (result.Supported && result.ProposedText is not null && _aiReviewProposedInput is not null)
                _aiReviewProposedInput.Text = result.ProposedText;
        }
        catch (Exception ex)
        {
            _route.SetStatus("Agent proposal failed: " + ex.Message);
        }
        finally
        {
            if (!_disposed) _aiReviewProposeButton?.SetValue(HavenProperties.Enabled, true);
        }
    }

    private void ShowAiReviewCard()
    {
        _aiReviewCard?.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
        if (_aiReviewCard is not null) ScrollEditorToDeferred(_aiReviewCard);
    }

    private void HideAiReview() => _aiReviewCard?.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);

    private void OnAiReviewProposedChanged()
    {
        if (_syncingAiReview) return;
        if (_aiReview is { Status: DataMutationReviewStatus.Pending }) RebuildAiReview(_aiReviewProposedInput?.Text ?? string.Empty);
    }

    private void RebuildAiReview(string proposedText)
    {
        if (Workbook is null || CurrentSheet is null || _aiReviewTargetCell is not { } target) return;
        if (_aiReview is { Status: DataMutationReviewStatus.Pending }) _aiReview.Cancel();
        var isFormula = proposedText.TrimStart().StartsWith("=", StringComparison.Ordinal);
        try
        {
            _aiReview = DataMutationReview.Propose(
                Workbook,
                $"Update one cell in {Workbook.Title}",
                [(target.SheetId, target.Row, target.Column, isFormula ? string.Empty : proposedText, isFormula ? proposedText.Trim() : string.Empty)]);
        }
        catch (Exception ex)
        {
            _route.SetStatus("Couldn’t build the AI edit review: " + ex.Message);
            return;
        }
        var change = _aiReview.Changes[0];
        if (_aiReviewTarget is not null)
            _aiReviewTarget.Content = $"Local workbook · {Workbook.Title} / {target.SheetName}!{target.Address} · 1 matching cell · Write access";
        if (_aiReviewDiff is not null) _aiReviewDiff.Content = change.DescribeDifference();
        if (_aiReviewScope is not null)
            _aiReviewScope.Content = $"Scope checked — {_aiReview.ScopeSummary} Linked views refresh after execution.";
        if (_aiReviewRecovery is not null)
            _aiReviewRecovery.Content = $"Recovery — {_aiReview.RecoverySummary} Before executing, Data writes a checkpoint revision when there are unsaved changes; execution is refused if that checkpoint cannot be written.";
        if (_aiReviewStatus is not null)
            _aiReviewStatus.Content = _aiReview.CanApprove
                ? "Not executed — proposed change only."
                : $"Approval unavailable: {_aiReview.BackupUnavailableReason ?? "the required recoverable backup is not ready."}";
        if (_aiReviewApproveButton is not null)
        {
            _aiReviewApproveButton.Content = $"Approve {_aiReview.AffectedRecordCount}-cell update";
            _aiReviewApproveButton.SetValue(HavenProperties.Enabled, _aiReview.CanApprove);
        }
        _aiReviewRejectButton?.SetValue(HavenProperties.Enabled, true);
        _aiReviewExecuteButton?.SetValue(HavenProperties.Enabled, false);
    }

    private void ApproveAiReview()
    {
        if (_aiReview is not { Status: DataMutationReviewStatus.Pending } review || _aiReviewTargetCell is not { } target) return;
        try { review.Approve(); }
        catch (Exception ex)
        {
            if (_aiReviewStatus is not null) _aiReviewStatus.Content = $"Approval unavailable: {ex.Message}";
            _route.SetStatus($"AI edit not approved: {ex.Message}");
            return;
        }
        _aiReviewApproveButton?.SetValue(HavenProperties.Enabled, false);
        _aiReviewRejectButton?.SetValue(HavenProperties.Enabled, false);
        _aiReviewExecuteButton?.SetValue(HavenProperties.Enabled, true);
        var before = review.Changes[0].BeforeFormula.Length > 0 ? review.Changes[0].BeforeFormula : review.Changes[0].BeforeValue;
        if (_aiReviewStatus is not null)
            _aiReviewStatus.Content = $"Approved only — not executed. {target.SheetName}!{target.Address} still shows ‘{before}’. Execute applies exactly the change shown above.";
        _route.SetStatus($"Approved the AI edit for {target.SheetName}!{target.Address}. It has not executed yet.");
    }

    private async void ExecuteAiReview()
    {
        if (_aiReview is not { Status: DataMutationReviewStatus.Approved } review || Workbook is null || CurrentSheet is null || _aiReviewTargetCell is not { } target) return;
        // Backup gate for the local-workbook route (s5.B.d.iv.2): execution
        // requires a recoverable checkpoint. Unsaved changes are saved first
        // (the repository retains the previous revision); if that checkpoint
        // cannot be written, execution is refused and nothing changes. The
        // runtime-level live-database gate (DataMutationReview.CanApprove)
        // remains the authority for any future live connection.
        if (_dirty && !await SaveAsync("Checkpoint before AI edit execution"))
        {
            if (_aiReviewStatus is not null)
                _aiReviewStatus.Content = "Execution blocked: the before-change checkpoint could not be saved, so the approved change was not applied. Retry after saving finishes.";
            _route.SetStatus("AI edit execution blocked: checkpoint save failed. No data changed; the approved change remains unexecuted.");
            return;
        }
        CaptureSpreadsheetUndo();
        var ok = review.Execute(Workbook, _formulaEngine);
        _aiReviewExecuteButton?.SetValue(HavenProperties.Enabled, false);
        if (_aiReviewStatus is not null) _aiReviewStatus.Content = review.ExecutionMessage ?? (ok ? "Executed." : "Execution failed.");
        if (!ok)
        {
            _route.SetStatus($"AI edit execution refused: {review.ExecutionMessage} No data changed.");
            return;
        }
        _lastQueryResult = null;
        MarkDirty();
        RenderCurrent();
        _route.SetStatus($"Executed approved AI edit for {target.SheetName}!{target.Address}.");
    }

    private void RejectAiReview()
    {
        if (_aiReview is not { Status: DataMutationReviewStatus.Pending } review || _aiReviewTargetCell is not { } target) return;
        review.Reject();
        HideAiReview();
        _route.SetStatus($"Rejected the AI edit for {target.SheetName}!{target.Address}; data is unchanged.");
    }

    private void CloseAiReview()
    {
        if (_aiReview is { Status: DataMutationReviewStatus.Pending } review)
        {
            review.Cancel();
            _route.SetStatus("AI edit review closed; the action is unapproved and data is unchanged.");
            HideAiReview();
            return;
        }
        HideAiReview();
        _route.SetStatus("AI edit review closed.");
    }
}
