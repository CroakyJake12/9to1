namespace NineToOne.V10.Contracts;

/// <summary>Build Code source workspace: section ownership, Explorer/outline,
/// editor composition, diagnostics console, narrow editing, completion,
/// current/last-valid preview and embedded Sites responsibility.</summary>
public sealed record CodeSectionRequest();

public sealed record CodeCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record CodeSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<CodeCapabilityOwnerView> Capabilities,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record CodeSourceEntry(
    string EntryId,
    string Path,
    string Kind,
    int Depth,
    bool Changed = false,
    ResourceRef? Resource = null);

public sealed record CodeOutlineItem(
    string ItemId,
    string Label,
    string Kind,
    int Depth,
    int Line,
    int Column);

public sealed record CodeOutputEntry(
    string RunId,
    string Label,
    string Result,
    DateTimeOffset At,
    bool FromEarlierSuccessfulBuild = false);

public sealed record CodeOpenWorkspaceRequest(
    string ProjectId,
    string ProjectRoot,
    string Branch,
    IReadOnlyList<CodeSourceEntry> Entries,
    IReadOnlyList<CodeOutlineItem> Outline,
    ResourceRef ActiveResource,
    string ViewId,
    int ChangedFileCount = 0,
    string? SelectedEntryId = null,
    string? SelectedOutlineItemId = null,
    int CaretLine = 1,
    int CaretColumn = 1,
    int CurrentLine = 1,
    bool PendingSourceEdit = false,
    bool SplitEditor = false,
    string Encoding = "UTF-8",
    string LineEnding = "LF",
    bool Narrow = false,
    string? SelectedConfiguration = null,
    string? Viewport = null,
    string ActivePanelTab = "Problems",
    IReadOnlyList<CodeOutputEntry>? OutputEntries = null);

public sealed record CodeExplorerRowView(
    string EntryId,
    string Path,
    string Name,
    string Kind,
    string Icon,
    int Depth,
    bool Indented,
    bool CurrentFileAccentFilled,
    bool Changed,
    ResourceRef? Resource);

public sealed record CodeOutlineItemView(
    string ItemId,
    string Label,
    string Icon,
    int Depth,
    bool Indented,
    bool Selected,
    int Line,
    int Column);

public sealed record CodeExplorerView(
    string TileKind,
    string Layout,
    string ProjectRoot,
    string Branch,
    IReadOnlyList<CodeExplorerRowView> Rows,
    bool NestedFoldersAndFilesUseIndentationAndOutlineIcons,
    bool CurrentFileHasAccentFilledRow,
    string SourceControlPosition,
    bool SourceControlFollowsFileTree,
    string SourceControlBranch,
    int SourceControlChangedFileCount,
    string SourceControlChangedLabel,
    string OutlineTitle,
    bool OutlineOwnConfigurableView,
    IReadOnlyList<CodeOutlineItemView> OutlineItems,
    string? SelectedEntryId,
    ResourceRef? SelectedResource,
    int? SelectedLine,
    int? SelectedColumn,
    string? SelectedOutlineItemId,
    bool SelectedOutlineItemHighlighted,
    int? SelectedOutlineLine,
    int? SelectedOutlineColumn,
    bool SelectedOutlineItemIdentifiedOnCanvas,
    bool SelectedOutlineItemIdentifiedInPropertyInspector,
    bool SelectionAddressesFileAndSourceLocation,
    string Message,
    DateTimeOffset At);

public sealed record CodeDocumentTabView(
    string TabId,
    string DocumentId,
    string ResourceId,
    string Label,
    bool Active,
    bool PendingSourceEdit,
    bool UnsavedIndicatorVisible);

public sealed record CodePreviewView(
    string State,
    string Badge,
    string Explanation,
    string? SourceFile,
    string? Configuration,
    string? Viewport,
    string RenderedPreview,
    string? Revision,
    bool IsCurrentValidSource,
    bool IsEarlierValidRevision,
    bool CurrentDraftHasError,
    bool ErrorVisibleInProblems,
    int ProblemsCount,
    bool EarlierOutputRemainsHistory,
    bool EarlierOutputPresentedAsValidationOfInvalidDraft,
    bool MissingDependenciesVisible,
    bool UnavailableRunVisible,
    bool NotEvidenceOfSuccess,
    bool ControlsExposeViewportAndState,
    bool HasMandatoryRightHandPosition,
    bool CanMasqueradeAsTest,
    string Message,
    DateTimeOffset At);

public sealed record CodeDiagnosticsConsoleView(
    IReadOnlyList<string> Tabs,
    string SelectedTab,
    int ProblemsCount,
    string ProblemsTabLabel,
    string? SelectedConfiguration,
    bool ConfigurationAtRightOfTabRow,
    IReadOnlyList<CodeOutputEntry> OutputEntries,
    bool OutputChronological,
    bool EarlierSuccessfulLogsDistinguishableFromCurrentDraftDiagnostics,
    int CurrentDraftDiagnosticsCount,
    string PreviewLabel,
    bool PreviewSeparatelyLabelled,
    bool PreviewHasMandatoryRightHandPosition,
    bool PreviewCanMasqueradeAsTest,
    CodePreviewView Preview,
    string Message,
    DateTimeOffset At);

public sealed record CodeNarrowLayoutView(
    bool IsNarrow,
    string Layout,
    bool RealScrollingEditor,
    bool LineNumbersIntact,
    bool WhitespaceIntact,
    bool LongLinesScrollWithinEditor,
    bool LongLinesWrapIntoAlteredSource,
    bool OutputPanelOwnScrollingArea,
    bool ExplorerAvailableThroughLabelledWorkspacePanel,
    bool PreviewAvailableThroughLabelledWorkspacePanel,
    IReadOnlyList<string> WorkspacePanelControls,
    string ExplorerPanelTitle,
    string ExplorerPanelCloseAction,
    string PreviewPanelTitle,
    string PreviewPanelCloseAction,
    bool BoundedPanels,
    bool RemovalFromPermanentColumnsDiscardsFile,
    bool RemovalFromPermanentColumnsDiscardsSelection,
    bool RemovalFromPermanentColumnsDiscardsSourceRevision,
    string Message,
    DateTimeOffset At);

public sealed record CodeSourceWorkspaceView(
    string SectionId,
    string Title,
    string ProjectId,
    string ProjectRoot,
    string Branch,
    string SourceIdentity,
    string? ActiveDocumentId,
    string ActiveFile,
    string WorkspaceLabel,
    CodeExplorerView Explorer,
    IReadOnlyList<CodeDocumentTabView> DocumentTabs,
    string? ActiveTabId,
    bool ActiveFileVisiblyDistinguished,
    bool SingleDocumentTabStrip,
    bool NestedSourceFileTabStrip,
    bool SplitEditorAffordanceVisible,
    string SplitEditorLabel,
    string EditorArrangement,
    string Breadcrumb,
    string ProjectPathBreadcrumb,
    string Encoding,
    string LineEnding,
    string EditorMode,
    bool LineNumberGutterVisible,
    bool MonospaceSource,
    bool SyntaxColouredTokens,
    int CaretLine,
    int CaretColumn,
    int CurrentEditingLine,
    bool CurrentEditingLineVisiblyDifferentiated,
    bool PendingSourceEdit,
    string DirtyState,
    bool UnsavedIndicatorVisible,
    bool SplitEditorChangesArrangementOnly,
    bool SplitEditorPreservesOwningProject,
    string TreeSourceIdentity,
    string ActiveTabSourceIdentity,
    string BreadcrumbSourceIdentity,
    string OutlineSourceIdentity,
    bool TreeActiveTabBreadcrumbOutlineSameSourceIdentity,
    CodeDiagnosticsConsoleView Console,
    CodePreviewView Preview,
    CodeNarrowLayoutView NarrowLayout,
    string Message,
    DateTimeOffset At);

public sealed record CodeEditorLayoutRequest(
    ResourceRef Resource,
    string ViewId,
    bool SplitEditor);

public sealed record CodeEditorLayoutView(
    string EditorArrangement,
    bool SplitEditorAffordanceVisible,
    string SplitEditorLabel,
    string OwningProjectId,
    string OwningProjectRoot,
    bool BothFilesKeepSameOwningProject,
    bool OwnedByProjectOnly,
    bool ArrangementChangePreservesOwningProject,
    bool CreatesSecondProject,
    string Message,
    DateTimeOffset At);

public sealed record CodePreviewUpdateRequest(
    ResourceRef Resource,
    string ViewId,
    string Configuration,
    string Viewport,
    string? Rendered = null,
    bool Valid = true,
    bool UpdateConfirmed = true,
    string? ErrorMessage = null,
    SourceDiagnostic? Error = null,
    bool DependenciesMissing = false,
    bool RunUnavailable = false);

public sealed record CodeDiagnosticsRequest(
    ResourceRef Resource,
    string ViewId,
    string? SelectedConfiguration = null,
    string? SelectedDiagnosticId = null,
    string? SourceErrorExpression = null,
    IReadOnlyList<CodeQuickFixOption>? QuickFixes = null);

public sealed record CodeQuickFixOption(
    string DiagnosticId,
    string Label,
    string ReplacementText,
    SourceRange Range);

public sealed record CodeProblemRowView(
    string DiagnosticId,
    string ErrorIcon,
    string Message,
    bool MessageBold,
    string File,
    int Line,
    int Column,
    string? QuickFixLabel,
    bool QuickFixButtonAtRight,
    bool QuickFixApplicable,
    string? PreviewStateExplanation);

public sealed record CodeDiagnosticsView(
    string SelectedTab,
    bool ProblemsSelected,
    int ProblemsCount,
    string ProblemsTabLabel,
    string? SelectedConfiguration,
    bool SourceErrorMarksAffectedExpression,
    string? MarkedExpression,
    int? MarkedLine,
    int? MarkedColumn,
    IReadOnlyList<CodeProblemRowView> Rows,
    bool ErrorIconAtLeftOfRow,
    bool BoldDiagnosticMessage,
    bool FileLineColumnBeneathMessage,
    string? SelectedDiagnosticId,
    bool NavigatesToActualSourceLocation,
    bool RetainsFileIdentity,
    bool RetainsSelectionContext,
    string? NavigatedFile,
    int? NavigatedLine,
    int? NavigatedColumn,
    CodePreviewView Preview,
    bool DiagnosticErrorRemainsUntilResolvedAndChecked,
    string Message,
    DateTimeOffset At);

public sealed record CodeQuickFixRequest(
    ResourceRef Resource,
    string ViewId,
    string DiagnosticId,
    string Label,
    string ReplacementText,
    SourceRange Range);

public sealed record CodeQuickFixView(
    bool Applied,
    bool ExplicitUndoableEdit,
    bool LabelDescribesCorrection,
    bool SilentlyRegeneratesFile,
    string UndoToken,
    string DraftContent,
    string DirtyState,
    int ProblemsCount,
    string File,
    int Line,
    int Column,
    string Message,
    DateTimeOffset At);

public sealed record CodeCompletionCandidate(
    string CandidateId,
    string Name,
    string KindLabel,
    string SymbolIcon,
    string QualifiedSymbol,
    string Explanation,
    string InsertionText);

public sealed record CodeCompletionRequest(
    ResourceRef Resource,
    string ViewId,
    int Line,
    int Column,
    string Fragment,
    IReadOnlyList<CodeCompletionCandidate> Candidates,
    string? SelectedCandidateId = null,
    string? Signature = null);

public sealed record CodeCompletionView(
    bool IsOpen,
    bool CompactRoundedCardBesideCurrentExpression,
    string CandidateId,
    string CandidateName,
    string TypeKindLabel,
    string SymbolIcon,
    string QualifiedSymbol,
    string Explanation,
    string Fragment,
    IReadOnlyList<string> FooterKeys,
    bool TabInserts,
    bool EnterAccepts,
    bool EscapeCloses,
    string DocumentId,
    string SourceRevision,
    string SemanticSymbolRevision,
    string? Signature,
    string Message,
    DateTimeOffset At);

public sealed record CodeCompletionAcceptRequest(
    ResourceRef Resource,
    string ViewId,
    int Line,
    int Column,
    string Fragment,
    string InsertionText,
    string? ExpectedRevision = null);

public sealed record CodeEditResultView(
    bool Accepted,
    bool SingleUndoableEdit,
    bool AppliedAtCurrentExpression,
    string UndoToken,
    string Content,
    string DirtyState,
    int UndoCount,
    string SourceRevision,
    string Message,
    DateTimeOffset At);

public sealed record CodeCompletionDismissRequest(
    ResourceRef Resource,
    string ViewId);

public sealed record CodeCompletionDismissView(
    bool Closed,
    bool ReturnedToEditor,
    bool UnrelatedTextReplaced,
    bool ContentUnchanged,
    string Content,
    string SourceRevision,
    string Message,
    DateTimeOffset At);

public sealed record CodeUndoRequest(
    ResourceRef Resource,
    string ViewId,
    string? UndoToken = null);

public sealed record CodeUndoView(
    bool Undone,
    string? UndoneToken,
    string Content,
    string DirtyState,
    int RemainingUndoCount,
    string SourceRevision,
    string Message,
    DateTimeOffset At);

public sealed record CodeEmbeddedSitesRequest(
    string? PageId = null);

public sealed record CodeEmbeddedSitesView(
    bool EmbeddedInCode,
    string Domain,
    string PresentationOwner,
    bool SitesOwnsResponsiveMarkup,
    bool SitesOwnsPublicationIntent,
    bool UsesCanonicalSitesDomain,
    bool SubstitutesDocumentStore,
    bool SubstitutesVisualAuthoringStack,
    string RegisteredOwnerService,
    bool NoUnregisteredCompetingAuthority,
    string? PageId,
    string Message,
    DateTimeOffset At);

public interface ICodeWorkspaceService
{
    Task<CodeSectionView> GetCodeSectionAsync(CodeSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeSourceWorkspaceView> OpenWorkspaceAsync(CodeOpenWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeEditorLayoutView> SetSplitEditorAsync(CodeEditorLayoutRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodePreviewView> UpdatePreviewAsync(CodePreviewUpdateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeDiagnosticsView> OpenDiagnosticsAsync(CodeDiagnosticsRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeQuickFixView> ApplyQuickFixAsync(CodeQuickFixRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeCompletionView> OpenCompletionAsync(CodeCompletionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeEditResultView> AcceptCompletionAsync(CodeCompletionAcceptRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeCompletionDismissView> DismissCompletionAsync(CodeCompletionDismissRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeUndoView> UndoEditAsync(CodeUndoRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<CodeEmbeddedSitesView> OpenEmbeddedSitesAsync(CodeEmbeddedSitesRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
