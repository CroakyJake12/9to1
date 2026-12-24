namespace NineToOne.V10.Contracts;

/// <summary>Sites page/component editor, page outline and canvas, responsive
/// inspector and overrides, editable source, preview and publication states.</summary>
public sealed record SitesSectionRequest();

public sealed record SitesCapabilityOwnerView(
    string CapabilityId,
    string Label,
    string OwnerService,
    bool Registered);

public sealed record SitesSectionView(
    string SectionId,
    string Title,
    string Introduction,
    IReadOnlyList<SitesCapabilityOwnerView> Capabilities,
    bool EveryNamedCapabilityHasRegisteredOwner,
    bool IntroducesUnregisteredCompetingCapability,
    bool IntroducesCompetingAuthority,
    string Message,
    DateTimeOffset At);

public sealed record SiteComponentInput(
    string ComponentId,
    string Name,
    string Kind,
    string? ParentId = null,
    int Depth = 0,
    string? Label = null,
    string Display = "stack",
    string ContentOrder = "text-before-image",
    double Gap = 16,
    double MaxWidth = 960,
    string Alignment = "start",
    double PaddingHorizontal = 24,
    double PaddingVertical = 16,
    string BackgroundToken = "surface",
    string BackgroundValue = "#ffffff",
    IReadOnlyList<string>? Swatches = null,
    string? ResponsiveRulesDescription = null);

public sealed record SiteComponentView(
    string ComponentId,
    string Name,
    string Kind,
    string TypeBadge,
    string? ParentId,
    int Depth,
    string Label,
    string Display,
    string ContentOrder,
    double Gap,
    double MaxWidth,
    string Alignment,
    double PaddingHorizontal,
    double PaddingVertical,
    string BackgroundToken,
    string BackgroundValue,
    IReadOnlyList<string> Swatches,
    string ResponsiveRulesDescription,
    bool Selected);

public sealed record SitePageSummaryView(
    string PageId,
    string Name,
    bool Active);

public sealed record SitePageComponentRowView(
    string ComponentId,
    string Name,
    string Kind,
    string Icon,
    int Depth,
    bool Indented,
    bool Selected,
    bool HighlightedInOutline,
    bool IdentifiedOnCanvas,
    bool IdentifiedInPropertyInspector,
    string? ParentId);

public sealed record SiteCanvasToolbarActionView(
    string ActionId,
    string Label,
    string Icon);

public sealed record SiteComponentInspectorView(
    string ComponentId,
    string ComponentName,
    string TypeBadge,
    string LayoutHeading,
    IReadOnlyList<string> LayoutControlsOrder,
    string Display,
    string ContentOrder,
    double Gap,
    double MaxWidth,
    string Alignment,
    double PaddingHorizontal,
    double PaddingVertical,
    bool RelatedNumericValuesPairedOnRow,
    string AppearanceHeading,
    string BackgroundToken,
    string BackgroundValue,
    string CurrentSwatch,
    IReadOnlyList<string> AvailableAuthoredSwatches,
    string ResponsiveRulesDescription,
    bool PageFontsColoursAndImageryIsolatedFromEditorChrome,
    bool ControlsAddressSelectedComponent,
    bool ConsistentWithVisualPreview,
    string OpenSourceLabel,
    string OpenSourceIcon,
    bool OpenSourceAtBottomOfComponentInspector);

public sealed record SitePageEditorView(
    string SectionId,
    string Title,
    string SiteId,
    string ProjectId,
    string SiteName,
    string PageId,
    string PageTitle,
    string Revision,
    IReadOnlyList<SitePageSummaryView> Pages,
    string? SelectedPageId,
    IReadOnlyList<SitePageComponentRowView> OutlineRows,
    string OutlineTitle,
    string AddSectionLabel,
    string AddSectionIcon,
    bool AddSectionIsLabelledPlusButtonBeneathHierarchy,
    IReadOnlyList<string> RegisteredInsertions,
    bool AddSectionOpensInsertion,
    string StatusNote,
    bool StatusDistinguishesDraftFromStaging,
    bool NewDraftHasNotBeenPublished,
    SiteComponentInspectorView? Inspector,
    IReadOnlyList<SiteCanvasToolbarActionView> ToolbarLeftActions,
    string Breadcrumb,
    string PageComponentBreadcrumb,
    IReadOnlyList<string> PreviewDeviceOptions,
    string PreviewDevice,
    int PreviewWidth,
    bool PreviewDeviceIconsBesideNumericWidth,
    bool BoundedCanvas,
    string? SelectedComponentOutline,
    string? SelectedComponentTypeLabel,
    string? SelectedComponentTypeLabelPosition,
    string FooterBreakpoint,
    string FooterZoomState,
    bool SelectionChangesInspectedComponent,
    bool PreviewSizeChangeCreatesAnotherPage,
    int PageCount,
    string Message,
    DateTimeOffset At);

public sealed record SiteCreateRequest(
    string ProjectId,
    string Name,
    IReadOnlyList<SiteComponentInput>? Components = null,
    ResourceRef? SourceResource = null);

public sealed record SiteCreateView(
    string SiteId,
    string ProjectId,
    string Name,
    string PageId,
    string PageName,
    string Revision,
    string DraftSavingLabel,
    string StagingState,
    string ProductionPublicationState,
    IReadOnlyList<SitePageSummaryView> Pages,
    IReadOnlyList<SiteComponentView> Components,
    ResourceRef? SourceResource,
    string Message,
    DateTimeOffset At);

public sealed record SitePageEditorRequest(
    string SiteId,
    string PageId = "page-home",
    string? SelectedComponentId = null,
    string PreviewDevice = "Desktop",
    int? PreviewWidth = null,
    string? Breakpoint = null,
    string? ZoomOrFit = null);

public sealed record SiteInsertComponentRequest(
    string SiteId,
    string PageId,
    string Kind,
    string Name,
    string? ParentId = null);

public sealed record SiteUpdateComponentRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string? Display = null,
    string? ContentOrder = null,
    double? Gap = null,
    double? MaxWidth = null,
    string? Alignment = null,
    double? PaddingHorizontal = null,
    double? PaddingVertical = null,
    string? BackgroundToken = null,
    string? BackgroundValue = null);

public sealed record SiteResponsiveInspectorRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string Breakpoint = "Desktop",
    string? Device = null,
    int? PreviewWidth = null,
    string? Orientation = null);

public sealed record SiteResponsiveEditRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string Breakpoint,
    string Field,
    string Value);

public sealed record SiteResponsiveResetRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string Breakpoint);

public sealed record SiteResponsiveUndoRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string Breakpoint,
    string UndoToken);

public sealed record SiteResponsiveInspectorView(
    string SiteId,
    string PageId,
    string ComponentId,
    string SelectedSectionName,
    string HeaderCloseIcon,
    string HeaderCloseAction,
    IReadOnlyList<string> DeviceOptions,
    string ActiveDevice,
    string Breakpoint,
    bool ActiveBreakpointSelected,
    string WidthLabel,
    int PreviewWidth,
    string OrientationLabel,
    string Orientation,
    IReadOnlyList<string> OrientationOptions,
    bool PreviewWidthAndOrientationPairedRow,
    string HelpLine,
    bool HelpStatesWhichOverridesAreEditedAndWhichBaseLayoutIsRetained,
    string LayoutGroupHeading,
    IReadOnlyList<string> LayoutControlsOrder,
    string Display,
    string ContentOrder,
    double Gap,
    double MaxWidth,
    double PaddingHorizontal,
    double PaddingVertical,
    bool RelatedNumericFieldsPaired,
    bool IsOverridingInheritedValue,
    string? InheritedValue,
    bool InheritedOriginalValueVisible,
    string? ResetActionLabel,
    IReadOnlyList<string> ActiveOverrideFields,
    bool HeaderNavigationBelowLayoutFields,
    string NarrowNavigationLabel,
    IReadOnlyList<string> NarrowNavigationOptions,
    string NarrowNavigation,
    bool ExistingLinkLabelsAndDestinationsRetained,
    IReadOnlyList<string> BottomActions,
    bool ResetOverridesAndDoneFormBottomActionRow,
    string PreviewState,
    string BreakpointCaption,
    bool PreviewCaptionInspectorDescribeSameResponsiveState,
    bool StillDraftEdit,
    bool PublishesSite,
    string? UndoToken,
    bool Undoable,
    bool OnlyThatBreakpointRuleChanged,
    bool BaseLayoutRetained,
    bool CopiesSeparateMobilePage,
    bool RestoresInheritance,
    bool ResetRestoresIdentifiedValueWithoutCopyingMobilePage,
    string Message,
    DateTimeOffset At);

public sealed record SiteResponsiveFinishRequest(
    string SiteId,
    string PageId,
    string ComponentId,
    string Breakpoint,
    string? NarrowNavigation = null);

public sealed record SiteResponsiveFinishView(
    string ActionRowLabel,
    IReadOnlyList<string> BottomActions,
    bool ResetOverridesAndDoneFormBottomActionRow,
    string NarrowNavigation,
    IReadOnlyList<string> NarrowNavigationOptions,
    bool ExistingLinkLabelsAndDestinationsRetained,
    string BreakpointCaption,
    string PreviewState,
    bool PreviewCaptionInspectorDescribeSameResponsiveState,
    bool ReturnsToPageEditor,
    bool StillDraftEdit,
    bool PublishesSite,
    string Message,
    DateTimeOffset At);

public sealed record SiteOpenSourceRequest(
    string SiteId,
    string PageId,
    string? ComponentId = null,
    string? LastViewedCodeProjectId = null,
    string ViewId = "sites-source");

public sealed record SiteSourceOpenView(
    string ActionLabel,
    string ActionIcon,
    string? SelectedComponentId,
    string SiteId,
    string PageId,
    string ProjectId,
    string Revision,
    string SourceIdentity,
    bool OpensWithinSameProjectAndRevision,
    bool SubstitutesOtherProject,
    bool VisualHierarchyRetained,
    bool EditableSourceLinked,
    bool ReturningRestoresVisualPageContext,
    bool SharesProjectReview,
    bool SourceAndSitesLinkedViews,
    string? LastViewedCodeProjectId,
    string Message,
    DateTimeOffset At);

public sealed record SitePreviewRequest(
    string SiteId,
    string PageId,
    string Device = "Desktop",
    int Width = 1280);

public sealed record SitePreviewView(
    bool IsOpen,
    bool ShowsResponsiveViewOfCurrentPage,
    string SiteId,
    string PageId,
    string Device,
    int Width,
    string DraftSavingLabel,
    string StagingState,
    string ProductionPublicationState,
    bool DraftSavingStagingProductionSeparateAndReadable,
    bool SelectingViewportPublishes,
    bool EditingComponentPublishes,
    bool ClosingPreviewPublishes,
    bool PreviewPresentedAsUpdatedSite,
    string PageRevision,
    string SiteRevision,
    string? PublishedRevision,
    string Message,
    DateTimeOffset At);

public sealed record SitePublishRequest(
    string SiteId,
    string PageId,
    string TargetEnvironment = "Production",
    bool ReviewConfirmed = false,
    bool PublicationCompletes = true);

public sealed record SitePublishView(
    bool BeginsWithReview,
    string TargetEnvironment,
    IReadOnlyList<string> ProposedChanges,
    bool ReviewConfirmed,
    bool CommittedPublication,
    string State,
    string DraftSavingLabel,
    string StagingState,
    string ProductionPublicationState,
    bool DraftRemainsAvailable,
    bool SiteLabelledUpdated,
    bool PreviewBasisForUpdate,
    string SiteId,
    string ProjectId,
    string? PublishedRevision,
    bool RevisionAssociatedWithSameSiteAndProject,
    string Message,
    DateTimeOffset At);

public interface ISitesService
{
    Task<SitesSectionView> GetSitesSectionAsync(SitesSectionRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SiteCreateView> CreateSiteAsync(SiteCreateRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SitePageEditorView> OpenPageEditorAsync(SitePageEditorRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SitePageEditorView> InsertComponentAsync(SiteInsertComponentRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SitePageEditorView> UpdateComponentAsync(SiteUpdateComponentRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SiteResponsiveInspectorView> OpenResponsiveInspectorAsync(SiteResponsiveInspectorRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<SiteResponsiveInspectorView> UpdateResponsiveOverrideAsync(SiteResponsiveEditRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<SiteResponsiveInspectorView> ResetResponsiveOverridesAsync(SiteResponsiveResetRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<SiteResponsiveInspectorView> UndoResponsiveEditAsync(SiteResponsiveUndoRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<SiteResponsiveFinishView> FinishResponsiveAsync(SiteResponsiveFinishRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<SiteSourceOpenView> OpenSourceAsync(SiteOpenSourceRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SitePreviewView> OpenPreviewAsync(SitePreviewRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SitePublishView> PublishAsync(SitePublishRequest request, RequestContext ctx,
        CancellationToken ct = default);
}
