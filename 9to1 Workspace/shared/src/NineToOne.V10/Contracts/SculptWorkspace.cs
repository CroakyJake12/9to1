namespace NineToOne.V10.Contracts;

public sealed record SculptProjectReference(string ProjectId, string Revision, string NativeFile);

/// <summary>Reported by the headless Blender integration for an opened native project.</summary>
public sealed record HeadlessBlenderSession(
    Scope Owner, SculptProjectReference Project, string SessionId, string Version, bool IsHeadless,
    bool GeometryAvailable = false, bool NativeRoundTripVerified = false)
{
    public const string Backend = "Headless Blender";
}

/// <summary>Sculpt workspace and native project: scope, workspace layout, native
/// project, Outliner, panel controls and view navigation.</summary>
public sealed record SculptWorkspaceRequest(
    string Action = "Open",
    IReadOnlyList<string>? RetainedScope = null,
    IReadOnlyList<string>? InitialWorkspaceTabs = null,
    IReadOnlyList<string>? RemainingWorkspaces = null,
    string WorkspaceSelector = "Workspace selector",
    string DonorVersion = "",
    bool DonorAdaptationsRecordedAgainstPinnedVersion = false,
    bool ScopeExtendsBeyondInitialTabsAndGamesAssets = true,
    string Layout = "Viewport central; Outliner and Properties right; Asset Browser lower edge when open",
    string ProjectName = "",
    string SaveRevisionState = "",
    bool HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks = true,
    IReadOnlyList<string>? SceneTree = null,
    bool OpenAndSavePreserveNativeBlendStructureAndLinkedAppendedData = true,
    bool ScenesCollectionsObjectsDataBlocksMaterialsRetainIdentities = true,
    IReadOnlyList<string>? UnsupportedData = null,
    bool UnsupportedDataExplicitlyIdentifiedAndRecoverable = true,
    bool SilentlyDropsUnsupportedDataOnSave = false,
    string SelectedObjectId = "",
    string SelectedOutlinerId = "",
    bool OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons = true,
    bool OutlinerSelectedRowTreatment = true,
    bool SelectingOutlinerSelectsSameObjectInViewportAndProperties = true,
    bool OutlinerRenameVisibilityHierarchyCommandsOperateOnNamedObject = true,
    bool HasKeyboardAlternativesToDragging = true,
    bool PropertiesPanelOpen = true,
    bool AssetsPanelOpen = true,
    bool PanelControlsShowOrHideWithoutChangingProject = true,
    bool PanelActiveStateVisible = true,
    string? ReopenedPanelSelection = null,
    bool ClosingPanelDeletesInspectedObjectOrAsset = false,
    IReadOnlyList<string>? ViewOrientations = null,
    bool OrbitAndZoomAvailable = true,
    bool CompactAxisIndicatorShowsOrientation = true,
    string CurrentOrientation = "Front",
    bool WireAndViewportDisplayControlsAlterDisplayOnly = true,
    bool DisplayControlsCreateSourceRevisionsOrChangeTransforms = false,
    SculptProjectReference? Project = null,
    HeadlessBlenderSession? Session = null);

public interface ISculptWorkspaceService
{
    Task<SculptWorkspaceView> ApplyAsync(SculptWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record SculptWorkspaceView(
    string SectionHeading,
    string Action,
    IReadOnlyList<string> RetainedScope,
    bool RetainsFullCompatibleBlenderDerivedScope,
    bool ScopeExtendsBeyondInitialVisibleTabsAndGamesAssets,
    string DonorVersion,
    bool DeliberateDonorAdaptationsRecordedAgainstPinnedVersion,
    IReadOnlyList<string> InitialWorkspaceTabs,
    IReadOnlyList<string> RemainingWorkspaces,
    string WorkspaceSelector,
    string Layout,
    bool InitialLayoutPlacesViewportCentrallyOutlinerPropertiesRightAssetBrowserLowerEdge,
    string ProjectName,
    string SaveRevisionState,
    bool HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks,
    IReadOnlyList<string> SceneTree,
    bool OpenAndSavePreserveNativeBlendStructureAndLinkedAppendedDataSemantics,
    bool ScenesCollectionsObjectsDataBlocksMaterialsRetainIdentities,
    IReadOnlyList<string> UnsupportedData,
    bool UnsupportedDataExplicitlyIdentifiedAndRecoverable,
    bool SilentlyDropsUnsupportedDataOnSave,
    string SelectedObjectId,
    string SelectedOutlinerId,
    bool OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons,
    bool OutlinerSelectedRowTreatment,
    bool SelectingOutlinerSelectsSameObjectInViewportAndProperties,
    bool OutlinerRenameVisibilityHierarchyOperateOnNamedObject,
    bool OutlinerHasKeyboardAlternativesToDragging,
    bool PropertiesPanelOpen,
    bool AssetsPanelOpen,
    bool PanelControlsShowOrHideWithoutChangingProject,
    bool PanelActiveStateVisible,
    string? ReopenedPanelSelection,
    bool ClosingPanelDeletesInspectedObjectOrAsset,
    IReadOnlyList<string> ViewOrientations,
    bool ViewControlsExposeNamedOrientationsOrbitAndZoom,
    bool OrbitAndZoomAvailable,
    bool CompactAxisIndicatorShowsOrientation,
    string CurrentOrientation,
    bool DisplayControlsAlterDisplayOnly,
    bool DisplayControlsCreateSourceRevisionsOrChangeTransforms,
    bool BackendReady,
    string Message,
    DateTimeOffset At);
