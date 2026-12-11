using Haven.Application;
using Haven.Core;

namespace Haven.Core.Tests;

/// <summary>
/// V8 Data runtime tranche (lane 02): structural-edit reference integrity,
/// pending formula commit/cancel, selection summary, live chart resolution
/// and mutation-review integrity. Managed seams only; native GUI wiring is
/// lane 01 / integrator scope.
/// </summary>
public sealed class DataRuntimeV8Tests
{
    private static DataWorkbook WorkbookWithSheet(out DataSheet sheet, string title = "Runtime", string sheetName = "Sales")
    {
        var workbook = DataWorkbook.Create(title);
        sheet = workbook.Sheets[0];
        sheet.Name = sheetName;
        workbook.Normalize();
        return workbook;
    }

    [Fact]
    public void Insert_rows_shifts_formula_named_range_chart_and_validation_bindings()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        sheet.SetCell(0, 1, "", "=SUM(A1:A2)");
        sheet.SetCell(1, 1, "", "=LOG10(A2)");
        sheet.SetCell(2, 1, "", "=\"A1 label\"&A3");
        var other = DataSheet.Create(1, "Summary");
        workbook.Sheets.Add(other);
        other.SetCell(0, 0, "", "=SUM(Sales!A1:A2)");
        workbook.NamedRanges.Add(new DataNamedRange { Name = "Inputs", RefersTo = "Sales!$A$1:$A$2" });
        workbook.Validations.Add(new DataValidationRule { SheetId = sheet.Id, Range = new DataCellRange { StartRow = 0, EndRow = 2, StartColumn = 0, EndColumn = 0 }, Kind = DataValidationKind.WholeNumber });
        var chart = new DataChartDefinition { SheetId = sheet.Id, Title = "Inputs", SourceRange = new DataCellRange { StartRow = 0, EndRow = 2, StartColumn = 0, EndColumn = 1 }, CategoryColumn = 0, SeriesColumns = [1] };
        workbook.Charts.Add(chart);
        workbook.Normalize();

        DataSpreadsheetOperations.InsertRows(sheet, 0, 1);

        Assert.Equal("=SUM(A2:A3)", sheet.GetCell(1, 1)?.Formula);
        Assert.Equal("=LOG10(A3)", sheet.GetCell(2, 1)?.Formula);
        Assert.Equal("=\"A1 label\"&A4", sheet.GetCell(3, 1)?.Formula);
        Assert.Equal("=SUM(Sales!A2:A3)", other.GetCell(0, 0)?.Formula);
        Assert.Equal("Sales!$A$2:$A$3", workbook.NamedRanges.Single().RefersTo);
        Assert.Equal(new DataCellRange { StartRow = 1, EndRow = 3, StartColumn = 0, EndColumn = 0 }.ToString(), workbook.Validations.Single().Range.ToString());
        Assert.Equal("A2:B4", chart.SourceRange.ToString());
        Assert.Equal(0, chart.CategoryColumn);
        Assert.Equal([1], chart.SeriesColumns);
    }

    [Fact]
    public void Insert_rows_then_recalculate_still_totals_the_original_cells()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        sheet.SetCell(0, 1, "", "=SUM(A1:A2)");
        workbook.Normalize();
        new DataFormulaEngine().Recalculate(workbook);
        Assert.Equal("5", sheet.GetCell(0, 1)?.Value);

        DataSpreadsheetOperations.InsertRows(sheet, 0, 1);
        new DataFormulaEngine().Recalculate(workbook);

        Assert.Equal("=SUM(A2:A3)", sheet.GetCell(1, 1)?.Formula);
        Assert.Equal("5", sheet.GetCell(1, 1)?.Value);
        Assert.Equal("2", sheet.GetCell(1, 0)?.Value);
        Assert.Equal("3", sheet.GetCell(2, 0)?.Value);
    }

    [Fact]
    public void Delete_rows_turns_deleted_single_references_to_REF_and_shrinks_ranges()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 1, "", "=A2");
        sheet.SetCell(2, 1, "", "=SUM(A1:A5)");
        sheet.SetCell(4, 1, "", "=A5");
        workbook.Normalize();

        DataSpreadsheetOperations.DeleteRows(sheet, 1, 1);

        Assert.Equal("=#REF!", sheet.GetCell(0, 1)?.Formula);
        Assert.Equal("=SUM(A1:A4)", sheet.GetCell(1, 1)?.Formula);
        Assert.Equal("=A4", sheet.GetCell(3, 1)?.Formula);
    }

    [Fact]
    public void Delete_columns_removes_deleted_series_and_chart_when_category_is_deleted()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        var chart = new DataChartDefinition { SheetId = sheet.Id, Title = "T", SourceRange = new DataCellRange { StartRow = 0, EndRow = 3, StartColumn = 0, EndColumn = 2 }, CategoryColumn = 0, SeriesColumns = [1, 2] };
        var doomed = new DataChartDefinition { SheetId = sheet.Id, Title = "Category in B", SourceRange = new DataCellRange { StartRow = 0, EndRow = 3, StartColumn = 0, EndColumn = 2 }, CategoryColumn = 1, SeriesColumns = [2] };
        workbook.Charts.Add(chart); workbook.Charts.Add(doomed);
        workbook.Normalize();

        DataSpreadsheetOperations.DeleteColumns(sheet, 1, 1);

        var remaining = Assert.Single(workbook.Charts);
        Assert.Equal("T", remaining.Title);
        Assert.Equal("A1:B4", remaining.SourceRange.ToString());
        Assert.Equal([1], remaining.SeriesColumns);
        Assert.Equal(0, remaining.CategoryColumn);
    }

    [Fact]
    public void Structural_edit_on_standalone_sheet_still_rewrites_its_own_formulas()
    {
        var sheet = DataSheet.Create(0, "Alone");
        sheet.SetCell(0, 0, "", "=A2+1");
        DataSpreadsheetOperations.InsertRows(sheet, 0, 2);
        Assert.Equal("=A4+1", sheet.GetCell(2, 0)?.Formula);
    }

    [Fact]
    public void Selection_summary_counts_cells_and_derives_sum_and_average_from_current_values()
    {
        var sheet = DataSheet.Create(0, "Sales");
        sheet.SetCell(2, 0, "10", kind: DataCellKind.Number);
        sheet.SetCell(3, 0, "20", kind: DataCellKind.Number);
        sheet.SetCell(4, 0, "Revenue", kind: DataCellKind.Text);
        sheet.SetCell(5, 0, "#DIV/0!", kind: DataCellKind.Formula);

        var summary = DataSelectionSummary.FromSheet(sheet, new DataCellRange { StartRow = 2, EndRow = 5, StartColumn = 0, EndColumn = 1 });

        Assert.Equal(8, summary.SelectedCells);
        Assert.Equal(4, summary.NonEmptyCells);
        Assert.Equal(2, summary.NumericCells);
        Assert.Equal(30, summary.Sum);
        Assert.Equal(15, summary.Average);
        Assert.Equal(10, summary.Minimum);
        Assert.Equal(20, summary.Maximum);
        Assert.Contains("Sum 30", summary.Describe());
        Assert.Contains("Average 15", summary.Describe());
    }

    [Fact]
    public void Cancel_pending_formula_edit_leaves_workbook_untouched_and_commit_after_cancel_throws()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        sheet.SetCell(0, 1, "5", "=SUM(A1:A2)");
        workbook.Normalize();
        var session = new DataCellEditSession(workbook, new DataFormulaEngine());

        session.BeginEdit(sheet, 0, 1);
        Assert.Equal("=SUM(A1:A2)", session.Pending!.PendingText);
        session.UpdatePendingText("=SUM(A1:A9)");
        session.InsertFunction("average");
        Assert.Equal("=SUM(A1:A9)AVERAGE(", session.Pending.PendingText);
        var cancelled = session.Cancel();

        Assert.Equal("=SUM(A1:A2)", cancelled.OriginalFormula);
        Assert.Equal("=SUM(A1:A2)", sheet.GetCell(0, 1)?.Formula);
        Assert.Equal("5", sheet.GetCell(0, 1)?.Value);
        Assert.False(session.IsEditing);
        Assert.Throws<InvalidOperationException>(() => session.Commit());
        Assert.Throws<InvalidOperationException>(() => session.Cancel());
    }

    [Fact]
    public void Commit_pending_formula_applies_to_pinned_cell_and_reports_calculated_result_or_error()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        workbook.Normalize();
        var session = new DataCellEditSession(workbook, new DataFormulaEngine());

        session.BeginEdit(sheet, 0, 1);
        session.UpdatePendingText("=SUM(A1:A2)");
        var committed = session.Commit();

        Assert.Equal("=SUM(A1:A2)", committed.Formula);
        Assert.Equal("5", committed.DisplayedValue);
        Assert.False(committed.IsError);
        Assert.Equal("5", sheet.GetCell(0, 1)?.Value);
        Assert.False(session.IsEditing);

        session.BeginEdit(sheet, 1, 1);
        session.UpdatePendingText("=1/0");
        var errored = session.Commit();
        Assert.Equal("#DIV/0!", errored.DisplayedValue);
        Assert.True(errored.IsError);
        Assert.Single(errored.Issues);

        // Clearing a formula retains its last calculated value as a literal captured at Begin.
        session.BeginEdit(sheet, 0, 1);
        session.UpdatePendingText("");
        var cleared = session.Commit();
        Assert.Equal(string.Empty, cleared.Formula);
        Assert.Equal("5", cleared.DisplayedValue);
        Assert.Equal(DataCellKind.Number, sheet.GetCell(0, 1)!.Kind);
    }

    [Fact]
    public void Insert_function_into_empty_and_plain_pending_edits()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        workbook.Normalize();
        var session = new DataCellEditSession(workbook);

        session.BeginEdit(sheet, 0, 0);
        Assert.Equal("=SUM(", session.InsertFunction("sum").PendingText);
        session.Cancel();

        sheet.SetCell(0, 0, "7", kind: DataCellKind.Number);
        session.BeginEdit(sheet, 0, 0);
        Assert.Equal("=ABS(7", session.InsertFunction("ABS").PendingText);
        session.Cancel();
        Assert.Throws<ArgumentException>(() => { session.BeginEdit(sheet, 0, 0); session.InsertFunction("BAD NAME"); });
        session.Cancel();
    }

    [Fact]
    public void Formula_reference_tokens_follow_the_same_parser_as_calculation()
    {
        var tokens = DataFormulaReferenceUtility.ExtractReferenceTokens("=SUM(Sales!A1:B3)+Other!C2+\"A9\"", "Sales");
        Assert.Equal(2, tokens.Count);
        Assert.Equal("Sales!A1:Sales!B3", tokens[0].Text);
        Assert.True(tokens[0].IsRange);
        Assert.Equal("A1:B3", tokens[0].Range.ToString());
        Assert.Equal("Other!C2", tokens[1].Text);
        Assert.Empty(DataFormulaReferenceUtility.ExtractReferenceTokens("=SUM("));
    }

    [Fact]
    public void Chart_resolution_is_live_and_preview_does_not_insert()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "Day"); sheet.SetCell(0, 1, "Revenue"); sheet.SetCell(0, 2, "Cost");
        sheet.SetCell(1, 0, "Mon"); sheet.SetCell(1, 1, "10", kind: DataCellKind.Number); sheet.SetCell(1, 2, "4", kind: DataCellKind.Number);
        sheet.SetCell(2, 0, "Tue"); sheet.SetCell(2, 1, "not-a-number"); sheet.SetCell(2, 2, "6", kind: DataCellKind.Number);
        workbook.Normalize();
        var chart = new DataChartDefinition
        {
            SheetId = sheet.Id, Title = "Weekly", SourceRange = new DataCellRange { StartRow = 0, EndRow = 2, StartColumn = 0, EndColumn = 2 },
            FirstRowIsHeaders = true, CategoryColumn = 0, SeriesColumns = [1, 2], SeriesColours = ["#3a9b76"]
        };

        var preview = DataChartBindingRuntime.Resolve(sheet, chart);
        Assert.Empty(workbook.Charts);
        Assert.Equal(["Mon", "Tue"], preview.Categories);
        Assert.Equal(2, preview.Series.Count);
        Assert.Equal("Revenue", preview.Series[0].Name);
        Assert.Equal("#3a9b76", preview.Series[0].AuthoredColour);
        Assert.Null(preview.Series[1].AuthoredColour);
        Assert.Equal(10, preview.Series[0].Values[0]);
        Assert.Null(preview.Series[0].Values[1]);

        sheet.SetCell(2, 1, "25", kind: DataCellKind.Number);
        var resolved = DataChartBindingRuntime.Resolve(sheet, chart);
        Assert.Equal(25, resolved.Series[0].Values[1]);
        Assert.Empty(workbook.Charts);
    }

    [Fact]
    public void Chart_resolution_reports_series_outside_range_and_non_numeric_series()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "10", kind: DataCellKind.Number);
        sheet.SetCell(1, 1, "text", kind: DataCellKind.Text);
        workbook.Normalize();
        var chart = new DataChartDefinition
        {
            SheetId = sheet.Id, SourceRange = new DataCellRange { StartRow = 0, EndRow = 1, StartColumn = 0, EndColumn = 1 },
            FirstRowIsHeaders = false, CategoryColumn = 0, SeriesColumns = [1, 5]
        };
        var resolved = DataChartBindingRuntime.Resolve(sheet, chart);
        Assert.Empty(resolved.Series);
        Assert.Contains(resolved.Diagnostics, value => value.Contains("outside the source range"));
        Assert.Contains(resolved.Diagnostics, value => value.Contains("no numeric values"));
    }

    [Fact]
    public void Mutation_review_reject_and_cancel_leave_data_unchanged()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "old", kind: DataCellKind.Text);
        workbook.Normalize();
        foreach (var decide in new[] { "reject", "cancel" })
        {
            var review = DataMutationReview.Propose(workbook, "Rename category", [(sheet.Id, 0, 0, "new", string.Empty)]);
            Assert.Equal("old", review.Changes[0].BeforeValue);
            Assert.Contains("- Sales!A1 = old", review.Changes[0].DescribeDifference());
            Assert.Contains("+ Sales!A1 = new", review.Changes[0].DescribeDifference());
            if (decide == "reject") review.Reject(); else review.Cancel();
            Assert.Throws<InvalidOperationException>(() => review.Execute(workbook));
            Assert.Equal("old", sheet.GetCell(0, 0)?.Value);
        }
    }

    [Fact]
    public void Mutation_review_approve_is_not_execution_and_backup_gate_blocks_approval()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "old", kind: DataCellKind.Text);
        workbook.Normalize();

        var gated = DataMutationReview.Propose(workbook, "Live update", [(sheet.Id, 0, 0, "new", string.Empty)], requiresBackup: true, backupReady: false, backupUnavailableReason: "the before-change snapshot is not ready");
        Assert.False(gated.CanApprove);
        Assert.Throws<InvalidOperationException>(() => gated.Approve());
        Assert.Equal(DataMutationReviewStatus.Pending, gated.Status);
        Assert.Equal("old", sheet.GetCell(0, 0)?.Value);

        var review = DataMutationReview.Propose(workbook, "Rename category", [(sheet.Id, 0, 0, "new", string.Empty)]);
        review.Approve();
        Assert.Equal(DataMutationReviewStatus.Approved, review.Status);
        Assert.False(review.HasExecuted);
        Assert.Equal("old", sheet.GetCell(0, 0)?.Value);

        Assert.True(review.Execute(workbook));
        Assert.Equal(DataMutationReviewStatus.Executed, review.Status);
        Assert.Equal("new", sheet.GetCell(0, 0)?.Value);
    }

    [Fact]
    public void Mutation_review_refuses_when_before_value_moved_after_review()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "old", kind: DataCellKind.Text);
        workbook.Normalize();
        var review = DataMutationReview.Propose(workbook, "Rename category", [(sheet.Id, 0, 0, "new", string.Empty)]);
        review.Approve();
        sheet.SetCell(0, 0, "someone-else", kind: DataCellKind.Text);

        Assert.False(review.Execute(workbook));
        Assert.Equal(DataMutationReviewStatus.Failed, review.Status);
        Assert.Contains("changed after this review", review.ExecutionMessage);
        Assert.Equal("someone-else", sheet.GetCell(0, 0)?.Value);
    }

    [Fact]
    public async Task Xlsx_round_trip_preserves_named_ranges_used_by_formulas()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        sheet.SetCell(0, 1, "5", "=SUM(Inputs)");
        workbook.NamedRanges.Add(new DataNamedRange { Name = "Inputs", RefersTo = "Sales!$A$1:$A$2" });
        workbook.NamedRanges.Add(new DataNamedRange { Name = "Not A1", RefersTo = "Sales!$A$1" });
        workbook.Normalize();

        var path = Path.Combine(Path.GetTempPath(), $"data-runtime-v8-{Guid.NewGuid():N}.xlsx");
        try
        {
            var service = new Haven.Infrastructure.DataXlsxFormatService();
            await service.ExportAsync(workbook, path, CancellationToken.None);
            var imported = await service.ImportAsync(path, CancellationToken.None);

            var named = Assert.Single(imported.NamedRanges);
            Assert.Equal("Inputs", named.Name);
            Assert.Equal("Sales!$A$1:$A$2", named.RefersTo);
            Assert.Equal("=SUM(Inputs)", imported.Sheets[0].GetCell(0, 1)?.Formula);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Mutation_review_formula_change_recalculates_after_execution()
    {
        var workbook = WorkbookWithSheet(out var sheet);
        sheet.SetCell(0, 0, "2", kind: DataCellKind.Number);
        sheet.SetCell(1, 0, "3", kind: DataCellKind.Number);
        sheet.SetCell(0, 1, "0", "=SUM(A1:A1)");
        workbook.Normalize();
        var review = DataMutationReview.Propose(workbook, "Widen total", [(sheet.Id, 0, 1, string.Empty, "=SUM(A1:A2)")]);
        review.Approve();

        Assert.True(review.Execute(workbook, new DataFormulaEngine()));
        Assert.Equal("5", sheet.GetCell(0, 1)?.Value);
        Assert.Equal("=SUM(A1:A2)", sheet.GetCell(0, 1)?.Formula);
    }
}
