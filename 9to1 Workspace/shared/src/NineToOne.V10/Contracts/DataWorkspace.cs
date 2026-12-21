namespace NineToOne.V10.Contracts;

/// <summary>Data workbook workspace, cells/ranges/sheets, projections and SQL
/// identity, formula editing, bound charts and AI action review.</summary>
public sealed record DataSectionRequest();

public sealed record DataCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record DataSectionView(
    string SectionId,
    string Title,
    string Introduction,
    string WriteAuthority,
    IReadOnlyList<DataCapabilityOwnerView> Capabilities,
    bool DataIsWriteAuthorityForWorkbookAndRecordResources,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record DataCellInput(
    string Address,
    string? Expression = null,
    string? Value = null);

public sealed record DataSheetInput(
    string SheetId,
    string Name,
    IReadOnlyList<DataCellInput>? Cells = null);

public sealed record DataProjectionInput(
    string ProjectionId,
    string Kind,
    string TargetConnection,
    IReadOnlyList<string> SourceRanges,
    IReadOnlyList<string> RecordIds,
    string? TargetName = null);

public sealed record DataCreateWorkbookRequest(
    string ProjectId,
    string Name,
    IReadOnlyList<DataSheetInput>? Sheets = null,
    IReadOnlyList<DataProjectionInput>? Projections = null);

public sealed record DataWorkbookRequest(
    string WorkbookId,
    string? SheetId = null,
    string? SelectedRange = null,
    string? ActiveCell = null,
    bool Narrow = false,
    bool EditingFormula = false);

public sealed record DataSheetSummaryView(
    string SheetId,
    string Name,
    bool Active);

public sealed record DataCellView(
    string SheetId,
    string Address,
    string Expression,
    string Value,
    string? Error,
    bool IsSelected,
    bool IsActive,
    bool IsEditing);

public sealed record DataWorkbookView(
    string SectionId,
    string Title,
    string WorkbookId,
    string ProjectId,
    string WorkbookName,
    string Revision,
    IReadOnlyList<DataSheetSummaryView> Sheets,
    string ActiveSheetId,
    string ActiveSheetName,
    IReadOnlyList<DataCellView> Cells,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> Rows,
    string NameBoxText,
    string FormulaBarFxMark,
    bool FormulaBarFxItalic,
    string ActiveExpression,
    string ActiveCellAddressRight,
    string ActiveCell,
    string SelectedRange,
    bool SelectedRangeTintedFill,
    bool ActiveCellStrongerOutline,
    bool EditingUsesOwnExpressionState,
    bool CellAndRangeStatesDistinguishable,
    bool SelectingAnotherRangePreservesUnderlyingData,
    string NewSheetLabel,
    string NewSheetIcon,
    bool ActiveSheetVisibleTreatment,
    int SelectedCellCount,
    double? AggregateSum,
    double? AggregateAverage,
    bool SummaryDerivedFromSelectedData,
    bool GridIndependentlyScrollable,
    bool NarrowRetainsLegibleCellsAndScrollsHorizontally,
    bool SqueezesEveryColumnToScreen,
    bool SheetStripScrollsWhenNamesExceedSpace,
    bool DataIsWriteAuthority,
    string Message,
    DateTimeOffset At);

public sealed record DataAddSheetRequest(
    string WorkbookId,
    string Name);

public sealed record DataProjectionViewRequest(
    string WorkbookId,
    string ViewKind = "Spreadsheet",
    string? SheetId = null,
    string? SelectedRange = null);

public sealed record DataProjectionShareView(
    string ProjectionId,
    string Kind,
    string TargetConnection,
    string? TargetName,
    IReadOnlyList<string> SourceRanges,
    IReadOnlyList<string> RecordIds);

public sealed record DataProjectionView(
    string WorkbookId,
    string ViewKind,
    string ViewLabel,
    bool SqlIsSeparatelyLabelledToolbarEntry,
    bool SqlIsOrdinaryConversationalPrompt,
    IReadOnlyList<DataProjectionShareView> SharedRecords,
    bool SharesRecordsOnlyWhereExplicitProjectionConnects,
    bool SelectionAndEditingContextIdentifiable,
    bool ChangingVisibleViewSilentlyDuplicatesRecords,
    string? TargetConnection,
    IReadOnlyList<string> AffectedRecords,
    bool ConnectedDataReviewIdentifiesTargetConnectionAndAffectedRecords,
    string? ChartSourceAddress,
    bool ChartSourceAddressableBindingNotAnonymousCopy,
    string Message,
    DateTimeOffset At);

public sealed record DataReferencedRangeView(
    string Reference,
    string ColourToken,
    string Geometry,
    bool MatchingColourTokenInSheet);

public sealed record DataFunctionHelpView(
    string FunctionName,
    string TabHint,
    string ArgumentSignature,
    string Description,
    bool DirectlyBelowExpression,
    bool LeavesRestOfSheetInspectable);

public sealed record DataFormulaEditorRequest(
    string WorkbookId,
    string SheetId,
    string Address,
    string? Expression = null,
    int? CaretColumn = null,
    bool OpenFromFunctions = false);

public sealed record DataFormulaEditorView(
    bool IsOpen,
    string WorkbookId,
    string SheetId,
    string TargetCellAtLeft,
    string FormulaAndCaretCentral,
    int CaretColumn,
    IReadOnlyList<string> RightActions,
    string CancelLabel,
    string CancelIcon,
    string CommitLabel,
    string CommitIcon,
    string Expression,
    IReadOnlyList<DataReferencedRangeView> ReferencedRanges,
    bool ReferencedRangesUseMatchingColoursAndSelectionGeometry,
    DataFunctionHelpView? FunctionHelp,
    bool HelpBesideActiveExpression,
    bool RestOfSheetInspectable,
    string AnchorPosition,
    string Message,
    DateTimeOffset At);

public sealed record DataFormulaCommitRequest(
    string WorkbookId,
    string SheetId,
    string Address,
    string Expression,
    bool PressEnter = false,
    bool CommitBeforeNavigation = true);

public sealed record DataFormulaCommitView(
    string WorkbookId,
    string SheetId,
    string Address,
    string Expression,
    string Value,
    string? Error,
    bool AppliedToSameCell,
    bool ReturnsToWorkbook,
    bool EnterCommitsCellBeforeNavigation,
    bool ValueFromCalculationResult,
    bool ValueFromCalculationError,
    bool ManualEditingSeparateFromAiMutation,
    string Message,
    DateTimeOffset At);

public sealed record DataFormulaCancelRequest(
    string WorkbookId,
    string SheetId,
    string Address,
    bool ClosingEdit = false);

public sealed record DataFormulaCancelView(
    bool PendingExpressionApplied,
    bool ReturnsToWorkbook,
    bool CellExpressionUnchanged,
    bool CellValueUnchanged,
    string Address,
    string Expression,
    string Value,
    string Message,
    DateTimeOffset At);

public sealed record DataFunctionCompletionRequest(
    string WorkbookId,
    string SheetId,
    string Address,
    string CurrentExpression,
    int CaretColumn,
    string SelectedFunction);

public sealed record DataFunctionCompletionView(
    string Address,
    string ExpressionBefore,
    string ExpressionAfter,
    int CaretColumn,
    bool InsertedIntoCurrentExpression,
    bool UnrelatedCellsReplaced,
    string Message,
    DateTimeOffset At);

public sealed record DataChartPanelRequest(
    string WorkbookId,
    string SheetId,
    string? SourceRange = null,
    string ChartType = "Column",
    string CategoryAxis = "A",
    string Series = "B",
    bool UseFirstRowAsHeaders = true,
    bool ShowLegend = true);

public sealed record DataChartPanelView(
    bool IsOpen,
    bool RoundedPanelOnRight,
    bool WorkbookVisibleBehind,
    string HeaderLeftTitle,
    string HeaderLeftWorkbookSelectionDescription,
    string CloseIcon,
    string CloseAction,
    string ChartType,
    bool ChartTypeFirstInBody,
    string ChartPreviewText,
    bool BoundedChartPreview,
    string SourceRangeLabel,
    string SourceRange,
    string CategoryAxisLabel,
    string CategoryAxis,
    string SeriesLabel,
    string Series,
    bool MappingControlsStackedBelowPreview,
    bool PreviewRetainsLiveBindingToSourceRange,
    bool PreviewIncludesHeadersAndSeries,
    bool PreviewIsPastedPictureOfCurrentCells,
    string UseFirstRowAsHeadersLabel,
    bool UseFirstRowAsHeaders,
    string ShowLegendLabel,
    bool ShowLegend,
    bool SwitchStatesVisible,
    IReadOnlyList<string> FooterActions,
    bool CancelBeforeFilledInsertChart,
    bool InsertChartFilled,
    bool PreviewingSettingsInsertsPersistentChart,
    bool CancelOrXLeavesSheetWithoutNewChart,
    string Message,
    DateTimeOffset At);

public sealed record DataInsertChartRequest(
    string WorkbookId,
    string SheetId,
    string ChartType,
    string SourceRange,
    string CategoryAxis,
    string Series,
    bool UseFirstRowAsHeaders = true,
    bool ShowLegend = true,
    IReadOnlyList<string>? AuthoredColours = null);

public sealed record DataChartView(
    string ChartId,
    string WorkbookId,
    string SheetId,
    string ChartType,
    string SourceRange,
    string CategoryAxis,
    string Series,
    string SourceSheetName,
    string SourceBinding,
    bool UsesReviewedSourceCategoryAndSeries,
    bool LiveBindingToSourceRange,
    bool IncludesHeadersAndSeries,
    bool IsPastedPicture,
    IReadOnlyList<string> Headers,
    IReadOnlyList<double> SeriesValues,
    IReadOnlyList<string> Categories,
    bool UsesFirstRowAsHeaders,
    bool ShowLegend,
    IReadOnlyList<string> AuthoredColours,
    string? ApplicationTheme,
    bool ApplicationThemeChangeReplacedAuthoredColours,
    string Message,
    DateTimeOffset At);

public sealed record DataChartRequest(
    string WorkbookId,
    string SheetId,
    string ChartId);

public sealed record DataChartThemeRequest(
    string WorkbookId,
    string SheetId,
    string ChartId,
    string ThemeName);

public sealed record DataRecordChange(
    string RecordId,
    string Field,
    string BeforeValue,
    string AfterValue);

public sealed record DataDiffRowView(
    string Kind,
    string Text,
    bool Removed,
    bool Added,
    bool TintedBackground,
    bool EdgeMarker);

public sealed record DataAiReviewRequest(
    string WorkbookId,
    string TargetName,
    string ConnectionName,
    string Environment,
    int MatchingRecordCount,
    bool AgentHasWritePermission = false,
    bool RequireRecoverableBackup = false,
    bool BackupReady = true,
    string? BackupReason = null,
    IReadOnlyList<DataRecordChange>? Changes = null,
    string ProposedOperation = "Update",
    bool TablesAffected = false,
    bool SchemaAffected = false,
    string BeforeChangeCheckpoint = "before-change",
    string RestorationLocation = "Point-in-time restore");

public sealed record DataAiActionReviewView(
    string ReviewId,
    string WorkbookId,
    bool CentredRoundedDialogOverDimmedWorkbook,
    string Eyebrow,
    string Heading,
    string ProposedOperationDescription,
    string CloseIcon,
    string CloseAction,
    string ResourceIcon,
    string TargetName,
    string ConnectionName,
    string Environment,
    int MatchingRecordCount,
    string WriteAccessBadge,
    bool AgentHasWritePermission,
    bool RequiresSeparateReviewOfExactAction,
    bool DifferenceBlockCompactMonospace,
    IReadOnlyList<DataDiffRowView> DiffRows,
    bool RemovedAndAddedRowsVisiblyDistinguished,
    string ScopeCardTitle,
    string ScopeText,
    int AffectedRecordCount,
    int AffectedFieldCount,
    bool TablesAffected,
    bool SchemaAffected,
    bool ScopeNamesRecordsFieldsAndTableSchemaEffect,
    string RecoveryCardTitle,
    string BeforeChangeCheckpoint,
    string RestorationLocation,
    bool RequiresRecoverableBackup,
    bool BackupReady,
    string? BackupBlockedReason,
    bool ApprovalAvailable,
    string ApprovalLimitLine,
    IReadOnlyList<string> FooterActions,
    bool RejectFirst,
    bool ApproveEmphasised,
    string ApproveLabel,
    bool ApprovalLabelIncludesAffectedScope,
    bool DiffAndExecutionRemainSeparateStates,
    bool ApproveAuthorisesExactChangeOnly,
    bool ApproveClaimsDatabaseOperationSucceeded,
    bool ProposedAfterValuesPresentedAsSaved,
    bool RejectLeavesDataUnchanged,
    bool ClosingLeavesActionUnapproved,
    string State,
    string? ExecutionStatus,
    bool? OperationSucceeded,
    string Message,
    DateTimeOffset At);

public sealed record DataAiReviewDecisionRequest(
    string WorkbookId,
    string ReviewId);

public sealed record DataAiReviewApproveRequest(
    string WorkbookId,
    string ReviewId);

public sealed record DataAiExecutionCompleteRequest(
    string WorkbookId,
    string ReviewId,
    bool Succeeded);

public interface IDataService
{
    Task<DataSectionView> GetDataSectionAsync(DataSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataWorkbookView> CreateWorkbookAsync(DataCreateWorkbookRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataWorkbookView> OpenWorkbookAsync(DataWorkbookRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataWorkbookView> AddSheetAsync(DataAddSheetRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataProjectionView> OpenProjectionViewAsync(DataProjectionViewRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataFormulaEditorView> OpenFormulaEditorAsync(DataFormulaEditorRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataFormulaCommitView> CommitFormulaAsync(DataFormulaCommitRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataFormulaCancelView> CancelFormulaAsync(DataFormulaCancelRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataFunctionCompletionView> InsertFunctionCompletionAsync(DataFunctionCompletionRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<DataChartPanelView> OpenChartPanelAsync(DataChartPanelRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataChartView> InsertChartAsync(DataInsertChartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataChartView> GetChartAsync(DataChartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataChartView> ApplyChartThemeAsync(DataChartThemeRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataAiActionReviewView> OpenAiActionReviewAsync(DataAiReviewRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataAiActionReviewView> RejectAiActionAsync(DataAiReviewDecisionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataAiActionReviewView> CloseAiActionReviewAsync(DataAiReviewDecisionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataAiActionReviewView> ApproveAiActionAsync(DataAiReviewApproveRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<DataAiActionReviewView> CompleteAiExecutionAsync(DataAiExecutionCompleteRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
