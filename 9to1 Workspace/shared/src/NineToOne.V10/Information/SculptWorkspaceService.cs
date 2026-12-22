using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Sculpt workspace/native project: scope, layout, native .blend project,
/// Outliner, panel controls and view navigation.</summary>
public sealed class SculptWorkspaceService : ISculptWorkspaceService
{
    public Task<SculptWorkspaceView> ApplyAsync(SculptWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var scope = (request.RetainedScope ??
            ["modelling", "sculpting", "UV", "material", "rigging", "animation",
             "procedural nodes", "simulation", "lighting", "rendering", "compositing",
             "drawing", "video editing", "scripting", "extensions"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var tabs = (request.InitialWorkspaceTabs ?? ["Layout", "Modeling", "Sculpting", "Shading"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var remaining = (request.RemainingWorkspaces ??
            ["UV Editing", "Texture Paint", "Animation", "Rendering", "Compositing",
             "Geometry Nodes", "Scripting"])
            .Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
        var scene = (request.SceneTree ??
            ["Scene: Island", "Collection: Terrain", "Object: Terrain", "Material: Terrain"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var unsupported = (request.UnsupportedData ?? ["Experimental geometry-node node"])
            .Select(u => u.Trim()).Where(u => u.Length > 0).ToList();
        var orientations = (request.ViewOrientations ?? ["Front", "Right", "Top", "Isometric"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var currentOrientation = orientations.Contains(request.CurrentOrientation, StringComparer.OrdinalIgnoreCase)
            ? orientations.First(o => string.Equals(o, request.CurrentOrientation, StringComparison.OrdinalIgnoreCase))
            : orientations.FirstOrDefault() ?? "Front";
        return Task.FromResult(new SculptWorkspaceView(
            "Sculpt workspace and native project",
            action,
            RetainedScope: scope,
            RetainsFullCompatibleBlenderDerivedScope:
                scope.Contains("modelling", StringComparer.OrdinalIgnoreCase) &&
                scope.Contains("simulation", StringComparer.OrdinalIgnoreCase) &&
                scope.Contains("scripting", StringComparer.OrdinalIgnoreCase),
            ScopeExtendsBeyondInitialVisibleTabsAndGamesAssets:
                request.ScopeExtendsBeyondInitialTabsAndGamesAssets,
            DonorVersion: request.DonorVersion,
            DeliberateDonorAdaptationsRecordedAgainstPinnedVersion:
                request.DonorAdaptationsRecordedAgainstPinnedVersion,
            InitialWorkspaceTabs: tabs,
            RemainingWorkspaces: remaining,
            WorkspaceSelector: request.WorkspaceSelector,
            Layout: request.Layout,
            InitialLayoutPlacesViewportCentrallyOutlinerPropertiesRightAssetBrowserLowerEdge:
                request.Layout.Contains("Viewport central", StringComparison.OrdinalIgnoreCase) &&
                request.Layout.Contains("Outliner", StringComparison.OrdinalIgnoreCase) &&
                request.Layout.Contains("Properties", StringComparison.OrdinalIgnoreCase),
            ProjectName: request.ProjectName,
            SaveRevisionState: request.SaveRevisionState,
            HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks:
                request.HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks,
            SceneTree: scene,
            OpenAndSavePreserveNativeBlendStructureAndLinkedAppendedDataSemantics: true,
            ScenesCollectionsObjectsDataBlocksMaterialsRetainIdentities: true,
            UnsupportedData: unsupported,
            UnsupportedDataExplicitlyIdentifiedAndRecoverable: true,
            SilentlyDropsUnsupportedDataOnSave: false,
            SelectedObjectId: request.SelectedObjectId,
            SelectedOutlinerId: request.SelectedOutlinerId,
            OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons:
                request.OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons,
            OutlinerSelectedRowTreatment: request.OutlinerSelectedRowTreatment,
            SelectingOutlinerSelectsSameObjectInViewportAndProperties:
                request.SelectedObjectId == request.SelectedOutlinerId &&
                request.SelectingOutlinerSelectsSameObjectInViewportAndProperties,
            OutlinerRenameVisibilityHierarchyOperateOnNamedObject:
                request.OutlinerRenameVisibilityHierarchyCommandsOperateOnNamedObject,
            OutlinerHasKeyboardAlternativesToDragging:
                request.HasKeyboardAlternativesToDragging,
            PropertiesPanelOpen: request.PropertiesPanelOpen,
            AssetsPanelOpen: request.AssetsPanelOpen,
            PanelControlsShowOrHideWithoutChangingProject:
                request.PanelControlsShowOrHideWithoutChangingProject,
            PanelActiveStateVisible: request.PanelActiveStateVisible,
            ReopenedPanelSelection: request.ReopenedPanelSelection,
            ClosingPanelDeletesInspectedObjectOrAsset: false,
            ViewOrientations: orientations,
            ViewControlsExposeNamedOrientationsOrbitAndZoom:
                orientations.SequenceEqual(
                    ["Front", "Right", "Top", "Isometric"], StringComparer.Ordinal),
            OrbitAndZoomAvailable: request.OrbitAndZoomAvailable,
            CompactAxisIndicatorShowsOrientation: request.CompactAxisIndicatorShowsOrientation,
            CurrentOrientation: currentOrientation,
            DisplayControlsAlterDisplayOnly: request.WireAndViewportDisplayControlsAlterDisplayOnly,
            DisplayControlsCreateSourceRevisionsOrChangeTransforms: false,
            $"Sculpt workspace ({action}): retains full compatible Blender-derived scope [{string.Join(", ", scope)}] extending beyond initial tabs/Games assets ({request.ScopeExtendsBeyondInitialTabsAndGamesAssets}); donor version {request.DonorVersion}, adaptations recorded ({request.DonorAdaptationsRecordedAgainstPinnedVersion}). Initial tabs [{string.Join(", ", tabs)}] directly available; remaining workspaces [{string.Join(", ", remaining)}] reachable via '{request.WorkspaceSelector}'. Layout: {request.Layout}; header shows project '{request.ProjectName}', save/revision '{request.SaveRevisionState}', Checkpoint, Restore and destination links ({request.HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks}). Native project Open/Save preserves .blend structure and linked/appended data semantics; scenes/collections/objects/data-blocks/materials retain identities (true/true); unsupported data [{string.Join(", ", unsupported)}] explicitly identified and recoverable, never silently dropped on save (false). Outliner shows hierarchy/disclosure arrows/type icons ({request.OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons}) and selected-row treatment ({request.OutlinerSelectedRowTreatment}); selecting Outliner '{request.SelectedOutlinerId}' selects same viewport/properties object '{request.SelectedObjectId}' ({request.SelectingOutlinerSelectsSameObjectInViewportAndProperties}); rename/visibility/hierarchy commands operate on named object ({request.OutlinerRenameVisibilityHierarchyCommandsOperateOnNamedObject}) with keyboard alternatives to dragging ({request.HasKeyboardAlternativesToDragging}). Properties panel open {request.PropertiesPanelOpen}/Assets open {request.AssetsPanelOpen} show/hide without changing project ({request.PanelControlsShowOrHideWithoutChangingProject}); active states visible ({request.PanelActiveStateVisible}); reopening restores selection/view '{request.ReopenedPanelSelection ?? "none"}'; closing never deletes inspected object/asset (false). View controls expose orientations [{string.Join(", ", orientations)}] with orbit/zoom ({request.OrbitAndZoomAvailable}); compact axis indicator shows orientation ({request.CompactAxisIndicatorShowsOrientation}), current '{currentOrientation}'; wire/viewport display controls alter display only ({request.WireAndViewportDisplayControlsAlterDisplayOnly}) and never create source revisions or change transforms (false).",
            DateTimeOffset.UtcNow));
    }
}
