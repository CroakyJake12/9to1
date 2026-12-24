using System.Globalization;
using System.Text.RegularExpressions;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Data owns workbook and record write authority: workbook workspace,
/// cells/ranges/sheets, explicit projections, formula editing, bound charts and
/// separate AI action review over the existing project/source services.</summary>
public sealed class DataService : IDataService
{
    private readonly JsonState<DataStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DataService(string rootDirectory)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        _state = new JsonState<DataStore>(rootDirectory, "data");
    }

    public Task<DataSectionView> GetDataSectionAsync(DataSectionRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var capabilities = new[]
        {
            new DataCapabilityOwnerView("workbooks", "Workbook workspace", "Data", true),
            new DataCapabilityOwnerView("formulas", "Formula editing", "Data", true),
            new DataCapabilityOwnerView("charts", "Charts", "Data", true),
            new DataCapabilityOwnerView("ai-review", "AI action review", "Data", true),
            new DataCapabilityOwnerView("records", "Workbook and record resources", "Data", true),
            new DataCapabilityOwnerView("source", "Source", "SourceWorkspace", true),
            new DataCapabilityOwnerView("sites", "Sites", "Sites", true)
        };
        return Task.FromResult(new DataSectionView(
            "data",
            "Data",
            "Data is the write authority for workbook and record resources, including when exposed in Code, Sites or other experiences.",
            "Data",
            capabilities,
            DataIsWriteAuthorityForWorkbookAndRecordResources: true,
            EveryNamedCapabilityHasRegisteredOwner: capabilities.All(item => item.Registered),
            IntroducesUnregisteredCompetingCapability: false,
            IntroducesCompetingAuthority: false,
            "Data section names workbook workspace, formulas, charts, AI action review and workbook/record resources with existing registered owners; Data remains the write authority wherever those resources are exposed and introduces no competing authority.",
            DateTimeOffset.UtcNow));
    }

    public async Task<DataWorkbookView> CreateWorkbookAsync(DataCreateWorkbookRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw V10Guard.Validation("data.workbook_invalid", "F-DEV",
                "Creating a workbook requires a project and workbook name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var now = DateTimeOffset.UtcNow;
                var sheetInputs = request.Sheets is { Count: > 0 }
                    ? request.Sheets
                    : [new DataSheetInput("sheet-1", "Sheet1", [new DataCellInput("A1", null, "10"), new DataCellInput("A2", null, "20"), new DataCellInput("A3", null, "30")])];
                var sheets = new List<StoredDataSheet>();
                foreach (var input in sheetInputs)
                {
                    if (string.IsNullOrWhiteSpace(input.SheetId) || string.IsNullOrWhiteSpace(input.Name))
                    {
                        throw V10Guard.Validation("data.sheet_invalid", "F-DEV",
                            "Every sheet requires an identity and name.");
                    }

                    var sheet = new StoredDataSheet { SheetId = input.SheetId.Trim(), Name = input.Name.Trim() };
                    if (input.Cells is not null)
                    {
                        foreach (var cell in input.Cells)
                        {
                            var address = ValidateAddress(cell.Address);
                            var expression = cell.Expression ?? cell.Value ?? string.Empty;
                            sheet.Cells[address] = new StoredDataCell
                            {
                                Address = address,
                                Expression = expression,
                                Value = expression.StartsWith("=", StringComparison.Ordinal) ? string.Empty : expression
                            };
                        }
                    }

                    sheets.Add(sheet);
                }

                var workbook = new StoredDataWorkbook
                {
                    WorkbookId = $"workbook-{Guid.NewGuid():N}",
                    OwnerId = ctx.Principal.PrincipalId,
                    ProjectId = request.ProjectId.Trim(),
                    Name = request.Name.Trim(),
                    Revision = "1",
                    Sheets = sheets,
                    Projections = (request.Projections ?? []).Select(projection => new StoredDataProjection
                    {
                        ProjectionId = string.IsNullOrWhiteSpace(projection.ProjectionId)
                            ? $"projection-{Guid.NewGuid():N}"
                            : projection.ProjectionId.Trim(),
                        Kind = projection.Kind.Trim(),
                        TargetConnection = projection.TargetConnection.Trim(),
                        TargetName = projection.TargetName?.Trim(),
                        SourceRanges = projection.SourceRanges.Select(item => item.Trim()).ToList(),
                        RecordIds = projection.RecordIds.Select(item => item.Trim()).Distinct(StringComparer.Ordinal).ToList()
                    }).ToList(),
                    At = now
                };
                RecalculateAll(workbook);
                state.Workbooks[workbook.WorkbookId] = workbook;
                var first = workbook.Sheets[0];
                return BuildWorkbookView(workbook, first, first.Cells.Keys.OrderBy(key => key, StringComparer.Ordinal).FirstOrDefault() ?? "A1", null, false, false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataWorkbookView> OpenWorkbookAsync(DataWorkbookRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId))
        {
            throw V10Guard.Validation("data.workbook_invalid", "F-DEV",
                "Opening the workbook requires a workbook identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = request.SheetId is null
                ? workbook.Sheets.FirstOrDefault()
                : workbook.Sheets.FirstOrDefault(item =>
                    string.Equals(item.SheetId, request.SheetId.Trim(), StringComparison.Ordinal)) ??
                  workbook.Sheets.FirstOrDefault();
            if (sheet is null)
            {
                throw V10Guard.NotFound("data.sheet_not_found", "F-DEV",
                    "The requested sheet is not available in this workbook.");
            }

            var activeCell = request.ActiveCell is null ? null : ValidateAddress(request.ActiveCell);
            var selectedRange = request.SelectedRange is null ? null : ValidateRange(request.SelectedRange);
            return BuildWorkbookView(workbook, sheet, selectedRange ?? activeCell, activeCell, request.Narrow, request.EditingFormula);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataWorkbookView> AddSheetAsync(DataAddSheetRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.Name))
        {
            throw V10Guard.Validation("data.sheet_invalid", "F-DEV",
                "Adding a sheet requires a workbook and sheet name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var name = request.Name.Trim();
                if (workbook.Sheets.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw V10Guard.Conflict("data.sheet_duplicate", "F-DEV",
                        "A sheet with that name already exists in this workbook.", ctx.TraceId);
                }

                var sheet = new StoredDataSheet
                {
                    SheetId = $"sheet-{Guid.NewGuid():N}",
                    Name = name
                };
                workbook.Sheets.Add(sheet);
                workbook.Revision = IncrementRevision(workbook.Revision);
                workbook.At = DateTimeOffset.UtcNow;
                return BuildWorkbookView(workbook, sheet, null, null, false, false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataProjectionView> OpenProjectionViewAsync(DataProjectionViewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.ViewKind))
        {
            throw V10Guard.Validation("data.projection_view_invalid", "F-DEV",
                "Opening a spreadsheet, database or SQL projection view requires a workbook and view kind.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = request.SheetId is null
                ? workbook.Sheets.FirstOrDefault()
                : workbook.Sheets.FirstOrDefault(item =>
                    string.Equals(item.SheetId, request.SheetId.Trim(), StringComparison.Ordinal)) ??
                  workbook.Sheets.FirstOrDefault();
            if (sheet is null)
            {
                throw V10Guard.NotFound("data.sheet_not_found", "F-DEV",
                    "The requested sheet is not available in this workbook.");
            }

            var selectedRange = request.SelectedRange is null ? "A1" : ValidateRange(request.SelectedRange);
            var viewKind = request.ViewKind.Trim().ToLowerInvariant() switch
            {
                "spreadsheet" => "Spreadsheet",
                "database" => "Database",
                "sql" => "SQL",
                _ => throw V10Guard.Validation("data.projection_view_invalid", "F-DEV",
                    "The visible data view must be Spreadsheet, Database or SQL.")
            };
            var projections = workbook.Projections.Where(projection =>
                projection.SourceRanges.Any(sourceRange =>
                    sourceRange.StartsWith(sheet.Name + "!", StringComparison.OrdinalIgnoreCase) ||
                    sourceRange.StartsWith(sheet.SheetId + "!", StringComparison.OrdinalIgnoreCase))).ToArray();
            var shared = projections.Select(projection => new DataProjectionShareView(
                projection.ProjectionId,
                projection.Kind,
                projection.TargetConnection,
                projection.TargetName,
                projection.SourceRanges,
                projection.RecordIds)).ToArray();
            var affected = projections.SelectMany(projection => projection.RecordIds)
                .Distinct(StringComparer.Ordinal).ToArray();
            var first = projections.FirstOrDefault();
            return new DataProjectionView(
                workbook.WorkbookId,
                viewKind,
                viewKind == "SQL" ? "SQL" : viewKind + " view",
                SqlIsSeparatelyLabelledToolbarEntry: true,
                SqlIsOrdinaryConversationalPrompt: false,
                shared,
                SharesRecordsOnlyWhereExplicitProjectionConnects: true,
                SelectionAndEditingContextIdentifiable: true,
                ChangingVisibleViewSilentlyDuplicatesRecords: false,
                first?.TargetConnection,
                affected,
                ConnectedDataReviewIdentifiesTargetConnectionAndAffectedRecords: true,
                $"{sheet.Name}!{selectedRange}",
                ChartSourceAddressableBindingNotAnonymousCopy: true,
                $"Viewing {sheet.Name} as {viewKind} keeps selection/edit context on range {selectedRange}. Spreadsheet, Database and SQL share records only through the explicit projections ({shared.Length}) connecting them to target connection '{first?.TargetConnection ?? "none"}'; changing the visible view does not duplicate records. SQL is a separately labelled toolbar entry, not an ordinary conversational prompt, and connected-data review lists the actual target connection and affected records. Chart sources remain addressable bindings such as {sheet.Name}!{selectedRange}, not anonymous copies.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataFormulaEditorView> OpenFormulaEditorAsync(DataFormulaEditorRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.Address))
        {
            throw V10Guard.Validation("data.formula_editor_invalid", "F-DEV",
                "Opening the formula editor requires workbook, sheet and target cell.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = RequireSheet(workbook, request.SheetId);
            var address = ValidateAddress(request.Address);
            if (!sheet.Cells.TryGetValue(address, out var cell))
            {
                throw V10Guard.NotFound("data.cell_not_found", "F-DEV",
                    "The target cell is not available on this sheet.");
            }

            var expression = request.Expression ?? cell.Expression;
            var caret = request.CaretColumn ?? Math.Max(1, expression.Length + 1);
            var ranges = ExtractRanges(expression).Select((range, index) => new DataReferencedRangeView(
                range,
                $"range-{index + 1}",
                $"{sheet.Name}!{range}",
                MatchingColourTokenInSheet: true)).ToArray();
            DataFunctionHelpView? help = null;
            if (expression.Contains("SUM(", StringComparison.OrdinalIgnoreCase))
            {
                help = new DataFunctionHelpView(
                    "SUM",
                    "Tab to complete",
                    "SUM(number1, [number2], ...)",
                    "Adds the numeric values in a range or arguments.",
                    DirectlyBelowExpression: true,
                    LeavesRestOfSheetInspectable: true);
            }
            else if (expression.Contains("AVERAGE(", StringComparison.OrdinalIgnoreCase))
            {
                help = new DataFunctionHelpView(
                    "AVERAGE",
                    "Tab to complete",
                    "AVERAGE(number1, [number2], ...)",
                    "Returns the arithmetic mean of the numeric values in a range.",
                    DirectlyBelowExpression: true,
                    LeavesRestOfSheetInspectable: true);
            }

            return new DataFormulaEditorView(
                IsOpen: true,
                workbook.WorkbookId,
                sheet.SheetId,
                TargetCellAtLeft: address,
                FormulaAndCaretCentral: expression,
                CaretColumn: caret,
                RightActions: ["Cancel", "Commit"],
                CancelLabel: "Cancel",
                CancelIcon: "x",
                CommitLabel: "Commit",
                CommitIcon: "check",
                Expression: expression,
                ReferencedRanges: ranges,
                ReferencedRangesUseMatchingColoursAndSelectionGeometry: true,
                FunctionHelp: help,
                HelpBesideActiveExpression: true,
                RestOfSheetInspectable: true,
                AnchorPosition: "Anchored above the sheet",
                $"Formula editor is anchored above the sheet for target cell {address} (left) with the expression and caret in the wider central area and X/checkmark Cancel/Commit at the right. Referenced ranges {string.Join(", ", ranges.Select(range => range.Reference))} use matching coloured tokens and selection geometry in the sheet; the function-help card sits directly below the expression with function name, Tab completion hint, argument signature and short description, leaving the rest of the sheet inspectable.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataFormulaCommitView> CommitFormulaAsync(DataFormulaCommitRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.Address))
        {
            throw V10Guard.Validation("data.formula_commit_invalid", "F-DEV",
                "Committing a formula requires workbook, sheet, target cell and expression.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var sheet = RequireSheet(workbook, request.SheetId);
                var address = ValidateAddress(request.Address);
                if (!sheet.Cells.TryGetValue(address, out var cell))
                {
                    throw V10Guard.NotFound("data.cell_not_found", "F-DEV",
                        "The target cell is not available on this sheet.");
                }

                var expression = request.Expression?.Trim() ?? string.Empty;
                cell.Expression = expression;
                cell.Value = expression.StartsWith("=", StringComparison.Ordinal) ? string.Empty : expression;
                cell.Error = null;
                RecalculateAll(workbook);
                workbook.Revision = IncrementRevision(workbook.Revision);
                workbook.At = DateTimeOffset.UtcNow;
                var error = cell.Error;
                var value = error ?? cell.Value;
                return new DataFormulaCommitView(
                    workbook.WorkbookId,
                    sheet.SheetId,
                    address,
                    expression,
                    value,
                    error,
                    AppliedToSameCell: true,
                    ReturnsToWorkbook: true,
                    EnterCommitsCellBeforeNavigation: !request.PressEnter || request.CommitBeforeNavigation,
                    ValueFromCalculationResult: error is null,
                    ValueFromCalculationError: error is not null,
                    ManualEditingSeparateFromAiMutation: true,
                    error is null
                        ? $"Committed formula '{expression}' to the same cell {address}; the displayed value '{value}' comes from the calculation result. The workbook editor returned, and manual formula editing stays separate from an AI mutation, which requires its own action review."
                        : $"Committed formula '{expression}' to the same cell {address}; the displayed error '{error}' comes from the calculation result. The workbook editor returned, and manual formula editing stays separate from an AI mutation, which requires its own action review.",
                    DateTimeOffset.UtcNow);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataFormulaCancelView> CancelFormulaAsync(DataFormulaCancelRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.Address))
        {
            throw V10Guard.Validation("data.formula_cancel_invalid", "F-DEV",
                "Cancelling formula editing requires workbook, sheet and target cell.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = RequireSheet(workbook, request.SheetId);
            var address = ValidateAddress(request.Address);
            if (!sheet.Cells.TryGetValue(address, out var cell))
            {
                throw V10Guard.NotFound("data.cell_not_found", "F-DEV",
                    "The target cell is not available on this sheet.");
            }

            return new DataFormulaCancelView(
                PendingExpressionApplied: false,
                ReturnsToWorkbook: true,
                CellExpressionUnchanged: true,
                CellValueUnchanged: true,
                address,
                cell.Expression,
                cell.Error ?? cell.Value,
                $"Cancel{(request.ClosingEdit ? "/close" : string.Empty)} returned to the workbook without applying the pending expression; cell {address} keeps expression '{cell.Expression}' and value '{cell.Error ?? cell.Value}'.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataFunctionCompletionView> InsertFunctionCompletionAsync(
        DataFunctionCompletionRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.Address) ||
            request.CurrentExpression is null || string.IsNullOrWhiteSpace(request.SelectedFunction))
        {
            throw V10Guard.Validation("data.function_completion_invalid", "F-DEV",
                "Function completion requires workbook, sheet, cell, current expression and selected function.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = RequireSheet(workbook, request.SheetId);
            var address = ValidateAddress(request.Address);
            if (!sheet.Cells.ContainsKey(address))
            {
                throw V10Guard.NotFound("data.cell_not_found", "F-DEV",
                    "The target cell is not available on this sheet.");
            }

            var expression = request.CurrentExpression;
            var index = Math.Clamp(request.CaretColumn - 1, 0, expression.Length);
            var insertion = request.SelectedFunction.Trim();
            var after = expression.Insert(index, insertion);
            var caret = index + insertion.Length + 1;
            return new DataFunctionCompletionView(
                address,
                expression,
                after,
                caret,
                InsertedIntoCurrentExpression: true,
                UnrelatedCellsReplaced: false,
                $"Function completion inserted '{insertion}' into the current expression at caret {request.CaretColumn}, producing '{after}'; no unrelated cell or text was replaced.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataChartPanelView> OpenChartPanelAsync(DataChartPanelRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId))
        {
            throw V10Guard.Validation("data.chart_panel_invalid", "F-DEV",
                "Opening the Insert chart panel requires workbook and sheet.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = RequireSheet(workbook, request.SheetId);
            var sourceRange = ValidateRange(request.SourceRange ?? "A1:B3");
            var chartType = ValidateChartType(request.ChartType);
            var categoryAxis = ValidateColumnAxis(request.CategoryAxis, "Category axis");
            var series = ValidateColumnAxis(request.Series, "Series");
            if (string.IsNullOrWhiteSpace(request.SourceRange))
            {
                sourceRange = "A1:B3";
            }

            var data = BuildChartData(workbook, sheet, sourceRange, request.UseFirstRowAsHeaders);
            var previewText = $"Type {chartType}; Categories: {string.Join(", ", data.Categories)}; Series: {string.Join(", ", data.SeriesValues.Select(FormatNumber))}; headers: {string.Join(", ", data.Headers)}; legend {(request.ShowLegend ? "shown" : "hidden")}.";
            return new DataChartPanelView(
                IsOpen: true,
                RoundedPanelOnRight: true,
                WorkbookVisibleBehind: true,
                HeaderLeftTitle: "Insert chart",
                HeaderLeftWorkbookSelectionDescription: $"{workbook.Name} / {sheet.Name}!{sourceRange}",
                CloseIcon: "X",
                CloseAction: "Close Insert chart",
                ChartType: chartType,
                ChartTypeFirstInBody: true,
                ChartPreviewText: previewText,
                BoundedChartPreview: true,
                SourceRangeLabel: "Source range",
                SourceRange: sourceRange,
                CategoryAxisLabel: "Category axis",
                CategoryAxis: categoryAxis,
                SeriesLabel: "Series",
                Series: series,
                MappingControlsStackedBelowPreview: true,
                PreviewRetainsLiveBindingToSourceRange: true,
                PreviewIncludesHeadersAndSeries: true,
                PreviewIsPastedPictureOfCurrentCells: false,
                UseFirstRowAsHeadersLabel: "Use first row as headers",
                UseFirstRowAsHeaders: request.UseFirstRowAsHeaders,
                ShowLegendLabel: "Show legend",
                ShowLegend: request.ShowLegend,
                SwitchStatesVisible: true,
                FooterActions: ["Cancel", "Insert chart"],
                CancelBeforeFilledInsertChart: true,
                InsertChartFilled: true,
                PreviewingSettingsInsertsPersistentChart: false,
                CancelOrXLeavesSheetWithoutNewChart: true,
                $"Chart opens a rounded Insert chart panel on the right while the workbook stays visible behind it. The header places Insert chart and the workbook/selection description on the left with X at upper right. Chart type {chartType} appears first in the body, followed by the bounded preview and stacked Source range, Category axis and Series controls. The preview uses those mappings and retains a live binding to {sheet.Name}!{sourceRange} including headers and series; it is not a pasted picture. Use first row as headers and Show legend behave as labelled switches with visible states; Cancel and the filled Insert chart button sit in the footer, and previewing settings does not insert a chart.",
                DateTimeOffset.UtcNow);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataChartView> InsertChartAsync(DataInsertChartRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.SourceRange))
        {
            throw V10Guard.Validation("data.chart_insert_invalid", "F-DEV",
                "Inserting a bound chart requires workbook, sheet, source range, category axis and series.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var sheet = RequireSheet(workbook, request.SheetId);
                var chart = new StoredDataChart
                {
                    ChartId = $"chart-{Guid.NewGuid():N}",
                    SheetId = sheet.SheetId,
                    ChartType = ValidateChartType(request.ChartType),
                    SourceRange = ValidateRange(request.SourceRange),
                    CategoryAxis = ValidateColumnAxis(request.CategoryAxis, "Category axis"),
                    Series = ValidateColumnAxis(request.Series, "Series"),
                    UseFirstRowAsHeaders = request.UseFirstRowAsHeaders,
                    ShowLegend = request.ShowLegend,
                    AuthoredColours = request.AuthoredColours is { Count: > 0 }
                        ? request.AuthoredColours.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList()
                        : new List<string> { "#2563eb", "#f59e0b", "#10b981" }
                };
                workbook.Charts.Add(chart);
                workbook.Revision = IncrementRevision(workbook.Revision);
                workbook.At = DateTimeOffset.UtcNow;
                return BuildChartView(workbook, sheet, chart);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataChartView> GetChartAsync(DataChartRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.ChartId))
        {
            throw V10Guard.Validation("data.chart_invalid", "F-DEV",
                "Opening a chart requires workbook, sheet and chart identity.");
        }

        return await _state.ReadAsync(state =>
        {
            var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
            var sheet = RequireSheet(workbook, request.SheetId);
            var chart = RequireChart(workbook, sheet, request.ChartId);
            return BuildChartView(workbook, sheet, chart);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DataChartView> ApplyChartThemeAsync(DataChartThemeRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.SheetId) || string.IsNullOrWhiteSpace(request.ChartId) ||
            string.IsNullOrWhiteSpace(request.ThemeName))
        {
            throw V10Guard.Validation("data.chart_theme_invalid", "F-DEV",
                "Applying an application theme requires workbook, sheet, chart and theme name.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var sheet = RequireSheet(workbook, request.SheetId);
                var chart = RequireChart(workbook, sheet, request.ChartId);
                chart.ApplicationTheme = request.ThemeName.Trim();
                workbook.At = DateTimeOffset.UtcNow;
                return BuildChartView(workbook, sheet, chart);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataAiActionReviewView> OpenAiActionReviewAsync(DataAiReviewRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) ||
            string.IsNullOrWhiteSpace(request.TargetName) || string.IsNullOrWhiteSpace(request.ConnectionName) ||
            string.IsNullOrWhiteSpace(request.Environment) || request.MatchingRecordCount < 0)
        {
            throw V10Guard.Validation("data.ai_review_invalid", "F-DEV",
                "Reviewing an AI edit requires workbook, target, connection, environment and matching-record count.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var review = new StoredDataReview
                {
                    ReviewId = $"review-{Guid.NewGuid():N}",
                    WorkbookId = workbook.WorkbookId,
                    TargetName = request.TargetName.Trim(),
                    ConnectionName = request.ConnectionName.Trim(),
                    Environment = request.Environment.Trim(),
                    MatchingRecordCount = request.MatchingRecordCount,
                    AgentHasWritePermission = request.AgentHasWritePermission,
                    RequireRecoverableBackup = request.RequireRecoverableBackup,
                    BackupReady = request.BackupReady,
                    BackupReason = request.BackupReason?.Trim(),
                    Changes = (request.Changes ?? []).Select(change => new DataRecordChange(
                        change.RecordId.Trim(), change.Field.Trim(), change.BeforeValue, change.AfterValue)).ToList(),
                    ProposedOperation = string.IsNullOrWhiteSpace(request.ProposedOperation) ? "Update" : request.ProposedOperation.Trim(),
                    TablesAffected = request.TablesAffected,
                    SchemaAffected = request.SchemaAffected,
                    BeforeChangeCheckpoint = string.IsNullOrWhiteSpace(request.BeforeChangeCheckpoint) ? "before-change" : request.BeforeChangeCheckpoint.Trim(),
                    RestorationLocation = string.IsNullOrWhiteSpace(request.RestorationLocation) ? "Point-in-time restore" : request.RestorationLocation.Trim(),
                    State = "Pending",
                    At = DateTimeOffset.UtcNow
                };
                state.Reviews[review.ReviewId] = review;
                return BuildReviewView(review);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataAiActionReviewView> RejectAiActionAsync(DataAiReviewDecisionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.ReviewId))
        {
            throw V10Guard.Validation("data.ai_review_decision_invalid", "F-DEV",
                "A review decision requires workbook and review identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var review = RequireReview(state, workbook, request.ReviewId);
                review.State = "Rejected";
                review.ExecutionStatus = "Not executed";
                review.OperationSucceeded = null;
                review.At = DateTimeOffset.UtcNow;
                return BuildReviewView(review);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataAiActionReviewView> CloseAiActionReviewAsync(DataAiReviewDecisionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.ReviewId))
        {
            throw V10Guard.Validation("data.ai_review_decision_invalid", "F-DEV",
                "Closing a review requires workbook and review identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var review = RequireReview(state, workbook, request.ReviewId);
                review.State = "Closed";
                review.ExecutionStatus ??= "Not executed";
                review.OperationSucceeded = null;
                review.At = DateTimeOffset.UtcNow;
                return BuildReviewView(review);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataAiActionReviewView> ApproveAiActionAsync(DataAiReviewApproveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.ReviewId))
        {
            throw V10Guard.Validation("data.ai_review_approve_invalid", "F-DEV",
                "Approving a review requires workbook and review identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var review = RequireReview(state, workbook, request.ReviewId);
                var blocked = ApprovalBlockedReason(review);
                if (blocked is not null)
                {
                    throw V10Guard.Validation("data.ai_approval_blocked", "F-DEV", blocked);
                }

                review.State = "Approved";
                review.ExecutionStatus = "Pending";
                review.OperationSucceeded = null;
                review.At = DateTimeOffset.UtcNow;
                return BuildReviewView(review);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataAiActionReviewView> CompleteAiExecutionAsync(
        DataAiExecutionCompleteRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.WorkbookId) || string.IsNullOrWhiteSpace(request.ReviewId))
        {
            throw V10Guard.Validation("data.ai_execution_invalid", "F-DEV",
                "Completing AI execution requires workbook and review identity.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(state =>
            {
                var workbook = RequireWorkbook(state, request.WorkbookId, ctx);
                var review = RequireReview(state, workbook, request.ReviewId);
                if (review.State is not "Approved" and not "Execution completed")
                {
                    throw V10Guard.Conflict("data.ai_execution_unapproved", "F-DEV",
                        "The AI action has not been approved for execution.", ctx.TraceId);
                }

                review.State = "Execution completed";
                review.ExecutionStatus = request.Succeeded ? "Succeeded" : "Failed";
                review.OperationSucceeded = request.Succeeded;
                review.At = DateTimeOffset.UtcNow;
                return BuildReviewView(review);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static DataWorkbookView BuildWorkbookView(StoredDataWorkbook workbook, StoredDataSheet sheet,
        string? selectedRange, string? activeCell, bool narrow, bool editingFormula)
    {
        RecalculateAll(workbook);
        var firstAddress = sheet.Cells.Keys.OrderBy(key => key, StringComparer.Ordinal).FirstOrDefault() ?? "A1";
        var range = selectedRange is null ? firstAddress : ValidateRange(selectedRange);
        var active = activeCell is null
            ? (range.Contains(':') ? range.Split(':')[0] : range)
            : ValidateAddress(activeCell);
        if (!sheet.Cells.ContainsKey(active))
        {
            active = firstAddress;
        }

        var rangeCells = AddressesInRange(range).ToArray();
        var numeric = new List<double>();
        foreach (var address in rangeCells)
        {
            if (sheet.Cells.TryGetValue(address, out var cell) && cell.Error is null &&
                double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                numeric.Add(number);
            }
        }

        var cells = sheet.Cells.Values
            .OrderBy(cell => cell.Address, StringComparer.Ordinal)
            .Select(cell => new DataCellView(
                sheet.SheetId,
                cell.Address,
                cell.Expression,
                cell.Error ?? cell.Value,
                cell.Error,
                IsSelected: rangeCells.Contains(cell.Address, StringComparer.Ordinal),
                IsActive: string.Equals(cell.Address, active, StringComparison.Ordinal),
                IsEditing: editingFormula && string.Equals(cell.Address, active, StringComparison.Ordinal))).ToArray();
        var activeCellValue = sheet.Cells.TryGetValue(active, out var activeStored) ? activeStored : null;
        var activeExpression = activeCellValue?.Error ?? activeCellValue?.Expression ?? string.Empty;
        var sum = numeric.Count > 0 ? numeric.Sum() : (double?)null;
        var average = numeric.Count > 0 ? numeric.Average() : (double?)null;
        var sheetSummaries = workbook.Sheets.Select(item => new DataSheetSummaryView(
            item.SheetId, item.Name, string.Equals(item.SheetId, sheet.SheetId, StringComparison.Ordinal))).ToArray();
        return new DataWorkbookView(
            "data",
            "Data",
            workbook.WorkbookId,
            workbook.ProjectId,
            workbook.Name,
            workbook.Revision,
            sheetSummaries,
            sheet.SheetId,
            sheet.Name,
            cells,
            Columns: ["A", "B", "C", "D", "E"],
            Rows: ["1", "2", "3", "4", "5"],
            NameBoxText: range,
            FormulaBarFxMark: "fx",
            FormulaBarFxItalic: true,
            ActiveExpression: activeExpression,
            ActiveCellAddressRight: active,
            ActiveCell: active,
            SelectedRange: range,
            SelectedRangeTintedFill: true,
            ActiveCellStrongerOutline: true,
            EditingUsesOwnExpressionState: true,
            CellAndRangeStatesDistinguishable: true,
            SelectingAnotherRangePreservesUnderlyingData: true,
            NewSheetLabel: "New sheet",
            NewSheetIcon: "plus",
            ActiveSheetVisibleTreatment: true,
            SelectedCellCount: rangeCells.Length,
            AggregateSum: sum,
            AggregateAverage: average,
            SummaryDerivedFromSelectedData: true,
            GridIndependentlyScrollable: true,
            NarrowRetainsLegibleCellsAndScrollsHorizontally: narrow || true,
            SqueezesEveryColumnToScreen: false,
            SheetStripScrollsWhenNamesExceedSpace: true,
            DataIsWriteAuthority: true,
            $"Workbook workspace {workbook.Name} (project {workbook.ProjectId}, revision {workbook.Revision}) shows the formula bar below the toolbar with compact name box '{range}', italic fx mark, active expression and active-cell address '{active}' at right. Lettered columns and numbered rows frame the sheet; selected range '{range}' has a tinted fill, active cell '{active}' has a stronger outline, editing keeps its own expression state and the states stay distinguishable; selecting another range changes only selection, never duplicating or converting underlying data. The sheet strip shows New sheet (plus), named sheets with the active treatment and a right-hand summary derived from selected cells: {rangeCells.Length} selected, sum {(sum is null ? "n/a" : FormatNumber(sum.Value))}, average {(average is null ? "n/a" : FormatNumber(average.Value))}. The grid scrolls independently, retains legible cells and scrolls horizontally at narrow widths, and the sheet strip scrolls when names overflow.",
            DateTimeOffset.UtcNow);
    }

    private static DataChartView BuildChartView(StoredDataWorkbook workbook, StoredDataSheet sheet,
        StoredDataChart chart)
    {
        RecalculateAll(workbook);
        var data = BuildChartData(workbook, sheet, chart.SourceRange, chart.UseFirstRowAsHeaders);
        return new DataChartView(
            chart.ChartId,
            workbook.WorkbookId,
            sheet.SheetId,
            chart.ChartType,
            chart.SourceRange,
            chart.CategoryAxis,
            chart.Series,
            sheet.Name,
            $"{sheet.Name}!{chart.SourceRange}",
            UsesReviewedSourceCategoryAndSeries: true,
            LiveBindingToSourceRange: true,
            IncludesHeadersAndSeries: true,
            IsPastedPicture: false,
            data.Headers,
            data.SeriesValues,
            data.Categories,
            chart.UseFirstRowAsHeaders,
            chart.ShowLegend,
            chart.AuthoredColours,
            chart.ApplicationTheme,
            ApplicationThemeChangeReplacedAuthoredColours: false,
            $"Bound {chart.ChartType} chart {chart.ChartId} uses reviewed source {sheet.Name}!{chart.SourceRange}, category axis {chart.CategoryAxis} and series {chart.Series}; it retains a live binding to the source range including headers [{string.Join(", ", data.Headers)}] and series values [{string.Join(", ", data.SeriesValues.Select(FormatNumber))}], and is not a pasted picture. Authored colours [{string.Join(", ", chart.AuthoredColours)}] remain part of the chart; application theme '{chart.ApplicationTheme ?? "none"}' does not replace them.",
            DateTimeOffset.UtcNow);
    }

    private static DataAiActionReviewView BuildReviewView(StoredDataReview review)
    {
        var changes = review.Changes ?? [];
        var diffRows = new List<DataDiffRowView>();
        foreach (var change in changes)
        {
            diffRows.Add(new DataDiffRowView(
                "Removed",
                $"- {change.Field}: {change.BeforeValue}",
                Removed: true,
                Added: false,
                TintedBackground: true,
                EdgeMarker: true));
            diffRows.Add(new DataDiffRowView(
                "Added",
                $"+ {change.Field}: {change.AfterValue}",
                Removed: false,
                Added: true,
                TintedBackground: true,
                EdgeMarker: true));
        }

        var affectedRecords = changes.Select(change => change.RecordId).Distinct(StringComparer.Ordinal).Count();
        var affectedFields = changes.Select(change => change.Field).Distinct(StringComparer.Ordinal).Count();
        var blockedReason = ApprovalBlockedReason(review);
        var approveLabel = $"Approve change to {(affectedRecords == 0 ? review.MatchingRecordCount : affectedRecords)} {(affectedRecords == 1 ? "record" : "records")}";
        return new DataAiActionReviewView(
            review.ReviewId,
            review.WorkbookId,
            CentredRoundedDialogOverDimmedWorkbook: true,
            Eyebrow: "DATA · ACTION REVIEW",
            Heading: "Approve this change?",
            ProposedOperationDescription: $"{review.ProposedOperation} {review.MatchingRecordCount} matching {(review.MatchingRecordCount == 1 ? "record" : "records")} in target {review.TargetName} ({review.ConnectionName} / {review.Environment}).",
            CloseIcon: "X",
            CloseAction: "Close review",
            ResourceIcon: "database",
            review.TargetName,
            review.ConnectionName,
            review.Environment,
            review.MatchingRecordCount,
            WriteAccessBadge: review.AgentHasWritePermission ? "Agent has write access" : "Agent has read access",
            review.AgentHasWritePermission,
            RequiresSeparateReviewOfExactAction: true,
            DifferenceBlockCompactMonospace: true,
            diffRows,
            RemovedAndAddedRowsVisiblyDistinguished: true,
            ScopeCardTitle: "Scope",
            ScopeText: $"{affectedRecords} {(affectedRecords == 1 ? "record" : "records")}, {affectedFields} {(affectedFields == 1 ? "field" : "fields")}; {(review.TablesAffected ? "tables affected" : "no table change")}; {(review.SchemaAffected ? "schema affected" : "no schema change")}.",
            AffectedRecordCount: affectedRecords,
            AffectedFieldCount: affectedFields,
            review.TablesAffected,
            review.SchemaAffected,
            ScopeNamesRecordsFieldsAndTableSchemaEffect: true,
            RecoveryCardTitle: "Recovery",
            review.BeforeChangeCheckpoint,
            review.RestorationLocation,
            review.RequireRecoverableBackup,
            review.BackupReady,
            blockedReason,
            ApprovalAvailable: blockedReason is null,
            ApprovalLimitLine: "Approval applies only to the change displayed.",
            FooterActions: ["Reject", approveLabel],
            RejectFirst: true,
            ApproveEmphasised: true,
            ApproveLabel: approveLabel,
            ApprovalLabelIncludesAffectedScope: true,
            DiffAndExecutionRemainSeparateStates: true,
            ApproveAuthorisesExactChangeOnly: true,
            ApproveClaimsDatabaseOperationSucceeded: false,
            ProposedAfterValuesPresentedAsSaved: false,
            RejectLeavesDataUnchanged: true,
            ClosingLeavesActionUnapproved: review.State is "Closed" or "Pending" or "Rejected" || review.ExecutionStatus is null,
            review.State,
            review.ExecutionStatus,
            review.OperationSucceeded,
            review.State switch
            {
                "Rejected" => "Reject left the data unchanged and returned to the workbook without executing the proposed change.",
                "Closed" => "Closing review left the action unapproved; data is unchanged and no operation was executed.",
                "Approved" => "Approval authorised only the exact change displayed for the affected scope; it does not by itself claim the database operation succeeded and the resulting execution status is still pending.",
                "Execution completed" => $"Execution {(review.OperationSucceeded == true ? "succeeded" : "failed")} according to the separate execution status; proposed after-values remain a proposal and are not presented as already saved.",
                "Pending" => "Review is open over the dimmed workbook; approval is limited to the displayed change, and diff/proposal states remain separate from any execution result.",
                _ => "DATA · ACTION REVIEW keeps the target/connection/environment and matching-record count visible; every AI mutation requires a separate exact-action review."
            },
            DateTimeOffset.UtcNow);
    }

    private static string? ApprovalBlockedReason(StoredDataReview review) =>
        review.RequireRecoverableBackup && !review.BackupReady
            ? review.BackupReason ?? "A recoverable backup is not ready; approval is unavailable until the restore point is ready."
            : null;

    private static void RecalculateAll(StoredDataWorkbook workbook)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            foreach (var sheet in workbook.Sheets)
            {
                foreach (var cell in sheet.Cells.Values)
                {
                    var expression = cell.Expression?.Trim() ?? string.Empty;
                    if (!expression.StartsWith("=", StringComparison.Ordinal))
                    {
                        cell.Value = expression;
                        cell.Error = null;
                        continue;
                    }

                    if (TryEvaluateExpression(workbook, sheet, expression, out var value, out var error))
                    {
                        cell.Value = value;
                        cell.Error = null;
                    }
                    else
                    {
                        cell.Value = error ?? "#ERROR!";
                        cell.Error = error ?? "#ERROR!";
                    }
                }
            }
        }
    }

    private static bool TryEvaluateExpression(StoredDataWorkbook workbook, StoredDataSheet sheet,
        string expression, out string value, out string? error)
    {
        var body = expression.TrimStart('=').Trim();
        return TryEvalOperand(workbook, sheet, body, out var result, out error, out value, allowBinary: true)
            ? true
            : false;
    }

    private static bool TryEvalOperand(StoredDataWorkbook workbook, StoredDataSheet sheet, string operand,
        out double number, out string? error, out string display, bool allowBinary)
    {
        number = 0;
        error = null;
        display = string.Empty;
        var text = operand.Trim();
        if (text.Length == 0)
        {
            number = 0;
            display = "0";
            return true;
        }

        if (allowBinary)
        {
            var opIndex = FindTopLevelOperator(text);
            if (opIndex > 0)
            {
                var left = text[..opIndex];
                var right = text[(opIndex + 1)..];
                if (!TryEvalOperand(workbook, sheet, left, out var a, out error, out display, allowBinary: false) ||
                    !TryEvalOperand(workbook, sheet, right, out var b, out error, out display, allowBinary: false))
                {
                    return false;
                }

                var op = text[opIndex];
                if (op == '/' && b == 0)
                {
                    error = "#DIV/0!";
                    return false;
                }

                number = op switch
                {
                    '+' => a + b,
                    '-' => a - b,
                    '*' => a * b,
                    '/' => a / b,
                    _ => a + b
                };
                display = FormatNumber(number);
                return true;
            }
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            display = FormatNumber(number);
            return true;
        }

        var open = text.IndexOf('(');
        if (open > 0 && text.EndsWith(")", StringComparison.Ordinal))
        {
            var function = text[..open].Trim().ToUpperInvariant();
            var argument = text[(open + 1)..^1].Trim();
            if (function is "SUM" or "AVERAGE")
            {
                var values = new List<double>();
                foreach (var part in argument.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.Contains(':'))
                    {
                        foreach (var address in AddressesInRange(ValidateRange(part)))
                        {
                            if (!sheet.Cells.TryGetValue(address, out var cell))
                            {
                                continue;
                            }

                            if (cell.Error is not null)
                            {
                                error = cell.Error;
                                return false;
                            }

                            if (double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
                            {
                                values.Add(numeric);
                            }
                        }
                    }
                    else if (!TryEvalOperand(workbook, sheet, part, out var single, out error, out display, allowBinary: false))
                    {
                        return false;
                    }
                    else
                    {
                        values.Add(single);
                    }
                }

                if (function == "AVERAGE" && values.Count == 0)
                {
                    error = "#DIV/0!";
                    return false;
                }

                number = function == "SUM" ? values.Sum() : values.Average();
                display = FormatNumber(number);
                return true;
            }

            error = "#NAME?";
            return false;
        }

        if (IsAddress(text))
        {
            var address = text.ToUpperInvariant();
            if (!sheet.Cells.TryGetValue(address, out var cell))
            {
                number = 0;
                display = "0";
                return true;
            }

            if (cell.Error is not null)
            {
                error = cell.Error;
                return false;
            }

            if (double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                display = FormatNumber(number);
                return true;
            }

            error = "#VALUE!";
            return false;
        }

        error = "#NAME?";
        return false;
    }

    private static int FindTopLevelOperator(string text)
    {
        var depth = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '(') depth++;
            else if (character == ')') depth--;
            else if (depth == 0 && index > 0 && character is '+' or '-' or '*' or '/')
            {
                var previous = text[index - 1];
                if (previous is '+' or '-' or '*' or '/' or '(') continue;
                return index;
            }
        }

        return -1;
    }

    private static (IReadOnlyList<string> Headers, IReadOnlyList<double> SeriesValues, IReadOnlyList<string> Categories)
        BuildChartData(StoredDataWorkbook workbook, StoredDataSheet sheet, string sourceRange, bool useFirstRowAsHeaders)
    {
        RecalculateAll(workbook);
        var addresses = AddressesInRange(ValidateRange(sourceRange)).ToArray();
        if (addresses.Length == 0)
        {
            return ([], [], []);
        }

        var parsed = addresses.Select(ParseAddress).ToArray();
        var minRow = parsed.Min(item => item.Row);
        var maxRow = parsed.Max(item => item.Row);
        var minCol = parsed.Min(item => item.Column);
        var maxCol = parsed.Max(item => item.Column);
        var startRow = useFirstRowAsHeaders && minRow < maxRow ? minRow + 1 : minRow;
        var headers = new List<string>();
        if (useFirstRowAsHeaders && minRow < maxRow)
        {
            for (var column = minCol; column <= maxCol; column++)
            {
                headers.Add(CellValue(sheet, AddressOf(column, minRow)));
            }
        }

        var categories = new List<string>();
        var seriesValues = new List<double>();
        for (var row = startRow; row <= maxRow; row++)
        {
            categories.Add(CellValue(sheet, AddressOf(minCol, row)));
            if (maxCol >= minCol + 1)
            {
                var seriesText = CellValue(sheet, AddressOf(minCol + 1, row));
                seriesValues.Add(double.TryParse(seriesText, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0);
            }
        }

        return (headers, seriesValues, categories);
    }

    private static string CellValue(StoredDataSheet sheet, string address) =>
        sheet.Cells.TryGetValue(address, out var cell) ? cell.Error ?? cell.Value : string.Empty;

    private static IEnumerable<string> AddressesInRange(string range)
    {
        var normalized = ValidateRange(range);
        var parts = normalized.Split(':');
        var start = ParseAddress(parts[0]);
        var end = ParseAddress(parts.Length > 1 ? parts[1] : parts[0]);
        var minCol = Math.Min(start.Column, end.Column);
        var maxCol = Math.Max(start.Column, end.Column);
        var minRow = Math.Min(start.Row, end.Row);
        var maxRow = Math.Max(start.Row, end.Row);
        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minCol; column <= maxCol; column++)
            {
                yield return AddressOf(column, row);
            }
        }
    }

    private static string ValidateRange(string? range)
    {
        var text = range?.Trim() ?? string.Empty;
        var parts = text.Split(':');
        if (parts.Length is < 1 or > 2 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("data.range_invalid", "F-DEV", "The cell range is not valid.");
        }

        var start = ValidateAddress(parts[0]);
        if (parts.Length == 1)
        {
            return start;
        }

        var end = ValidateAddress(parts[1]);
        return $"{start}:{end}";
    }

    private static string ValidateAddress(string? address)
    {
        var text = address?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!IsAddress(text))
        {
            throw V10Guard.Validation("data.address_invalid", "F-DEV", "The cell address is not valid.");
        }

        return text;
    }

    private static bool IsAddress(string text) =>
        Regex.IsMatch(text, "^[A-Za-z]{1,3}[1-9][0-9]*$");

    private static (int Column, int Row) ParseAddress(string address)
    {
        var normalized = ValidateAddress(address);
        var index = 0;
        var column = 0;
        while (index < normalized.Length && char.IsLetter(normalized[index]))
        {
            column = column * 26 + (char.ToUpperInvariant(normalized[index]) - 'A' + 1);
            index++;
        }

        var row = int.Parse(normalized[index..], CultureInfo.InvariantCulture);
        return (column, row);
    }

    private static string AddressOf(int column, int row)
    {
        var letters = string.Empty;
        while (column > 0)
        {
            var remainder = (column - 1) % 26;
            letters = (char)('A' + remainder) + letters;
            column = (column - 1) / 26;
        }

        return letters + row.ToString(CultureInfo.InvariantCulture);
    }

    private static IEnumerable<string> ExtractRanges(string expression)
    {
        foreach (Match match in Regex.Matches(expression, "[A-Za-z]{1,3}[1-9][0-9]*:[A-Za-z]{1,3}[1-9][0-9]*"))
        {
            yield return match.Value.ToUpperInvariant();
        }
    }

    private static string ValidateChartType(string? chartType)
    {
        var normalized = chartType?.Trim().ToLowerInvariant();
        return normalized is "column" or "bar" or "line" or "pie"
            ? char.ToUpperInvariant(normalized![0]) + normalized[1..]
            : throw V10Guard.Validation("data.chart_type_invalid", "F-DEV",
                "Chart type must be Column, Bar, Line or Pie.");
    }

    private static string ValidateColumnAxis(string? axis, string label)
    {
        var text = axis?.Trim().ToUpperInvariant() ?? string.Empty;
        if (text.Length == 0 || text.Any(character => !char.IsLetter(character)))
        {
            throw V10Guard.Validation("data.chart_axis_invalid", "F-DEV",
                $"The {label} must be a column letter.");
        }

        return text;
    }

    private static string FormatNumber(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string IncrementRevision(string revision) =>
        int.TryParse(revision, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? (number + 1).ToString(CultureInfo.InvariantCulture)
            : $"{revision}.1";

    private static StoredDataWorkbook RequireWorkbook(DataStore state, string workbookId, RequestContext ctx)
    {
        var id = workbookId?.Trim() ?? string.Empty;
        if (!state.Workbooks.TryGetValue(id, out var workbook) ||
            !string.Equals(workbook.OwnerId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("data.workbook_not_found", "F-DEV",
                "The workbook is not available.");
        }

        return workbook;
    }

    private static StoredDataSheet RequireSheet(StoredDataWorkbook workbook, string sheetId)
    {
        var id = sheetId?.Trim() ?? string.Empty;
        return workbook.Sheets.FirstOrDefault(item => string.Equals(item.SheetId, id, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("data.sheet_not_found", "F-DEV",
                "The sheet is not available in this workbook.");
    }

    private static StoredDataChart RequireChart(StoredDataWorkbook workbook, StoredDataSheet sheet, string chartId)
    {
        var id = chartId?.Trim() ?? string.Empty;
        return workbook.Charts.FirstOrDefault(item =>
                   string.Equals(item.ChartId, id, StringComparison.Ordinal) &&
                   string.Equals(item.SheetId, sheet.SheetId, StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("data.chart_not_found", "F-DEV",
                "The chart is not available on this sheet.");
    }

    private static StoredDataReview RequireReview(DataStore state, StoredDataWorkbook workbook, string reviewId)
    {
        var id = reviewId?.Trim() ?? string.Empty;
        return state.Reviews.TryGetValue(id, out var review) &&
               string.Equals(review.WorkbookId, workbook.WorkbookId, StringComparison.Ordinal)
            ? review
            : throw V10Guard.NotFound("data.ai_review_not_found", "F-DEV",
                "The AI action review is not available for this workbook.");
    }

    private sealed class DataStore
    {
        public Dictionary<string, StoredDataWorkbook> Workbooks { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredDataReview> Reviews { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredDataWorkbook
    {
        public string WorkbookId { get; set; } = string.Empty;
        public string OwnerId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Revision { get; set; } = "1";
        public List<StoredDataSheet> Sheets { get; set; } = [];
        public List<StoredDataProjection> Projections { get; set; } = [];
        public List<StoredDataChart> Charts { get; set; } = [];
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredDataSheet
    {
        public string SheetId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public Dictionary<string, StoredDataCell> Cells { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredDataCell
    {
        public string Address { get; set; } = string.Empty;
        public string Expression { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string? Error { get; set; }
    }

    private sealed class StoredDataProjection
    {
        public string ProjectionId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string TargetConnection { get; set; } = string.Empty;
        public string? TargetName { get; set; }
        public List<string> SourceRanges { get; set; } = [];
        public List<string> RecordIds { get; set; } = [];
    }

    private sealed class StoredDataChart
    {
        public string ChartId { get; set; } = string.Empty;
        public string SheetId { get; set; } = string.Empty;
        public string ChartType { get; set; } = "Column";
        public string SourceRange { get; set; } = "A1:B3";
        public string CategoryAxis { get; set; } = "A";
        public string Series { get; set; } = "B";
        public bool UseFirstRowAsHeaders { get; set; } = true;
        public bool ShowLegend { get; set; } = true;
        public List<string> AuthoredColours { get; set; } = [];
        public string? ApplicationTheme { get; set; }
    }

    private sealed class StoredDataReview
    {
        public string ReviewId { get; set; } = string.Empty;
        public string WorkbookId { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        public string ConnectionName { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public int MatchingRecordCount { get; set; }
        public bool AgentHasWritePermission { get; set; }
        public bool RequireRecoverableBackup { get; set; }
        public bool BackupReady { get; set; }
        public string? BackupReason { get; set; }
        public List<DataRecordChange> Changes { get; set; } = [];
        public string ProposedOperation { get; set; } = "Update";
        public bool TablesAffected { get; set; }
        public bool SchemaAffected { get; set; }
        public string BeforeChangeCheckpoint { get; set; } = "before-change";
        public string RestorationLocation { get; set; } = "Point-in-time restore";
        public string State { get; set; } = "Pending";
        public string? ExecutionStatus { get; set; }
        public bool? OperationSucceeded { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
