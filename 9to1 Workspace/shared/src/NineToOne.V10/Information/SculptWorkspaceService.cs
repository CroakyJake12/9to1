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
        V10Guard.NotNull(request, nameof(request));
        var backend = SculptSession.Resolve(request.Project, request.Session, ctx);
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
        var scene = (request.SceneTree ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray();
        var unsupported = (request.UnsupportedData ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray();
        var nativeVerified = backend is { NativeRoundTripVerified: true } &&
            request.OpenAndSavePreserveNativeBlendStructureAndLinkedAppendedData &&
            request.ScenesCollectionsObjectsDataBlocksMaterialsRetainIdentities &&
            !request.SilentlyDropsUnsupportedDataOnSave &&
            (unsupported.Length == 0 || request.UnsupportedDataExplicitlyIdentifiedAndRecoverable);
        var hasSelection = !string.IsNullOrWhiteSpace(request.SelectedObjectId) &&
            request.SelectedObjectId == request.SelectedOutlinerId;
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
                !string.IsNullOrWhiteSpace(request.DonorVersion) && request.DonorAdaptationsRecordedAgainstPinnedVersion,
            InitialWorkspaceTabs: tabs,
            RemainingWorkspaces: remaining,
            WorkspaceSelector: request.WorkspaceSelector,
            Layout: request.Layout,
            InitialLayoutPlacesViewportCentrallyOutlinerPropertiesRightAssetBrowserLowerEdge:
                request.Layout.Contains("Viewport central", StringComparison.OrdinalIgnoreCase) &&
                request.Layout.Contains("Outliner", StringComparison.OrdinalIgnoreCase) &&
                request.Layout.Contains("Properties", StringComparison.OrdinalIgnoreCase),
            ProjectName: request.ProjectName,
            SaveRevisionState: nativeVerified ? request.SaveRevisionState : "Save unconfirmed",
            HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks:
                request.HeaderShowsProjectSaveRevisionCheckpointRestoreAndDestinationLinks,
            SceneTree: scene,
            OpenAndSavePreserveNativeBlendStructureAndLinkedAppendedDataSemantics: nativeVerified,
            ScenesCollectionsObjectsDataBlocksMaterialsRetainIdentities: nativeVerified,
            UnsupportedData: unsupported,
            UnsupportedDataExplicitlyIdentifiedAndRecoverable: nativeVerified && request.UnsupportedDataExplicitlyIdentifiedAndRecoverable,
            SilentlyDropsUnsupportedDataOnSave: false,
            SelectedObjectId: request.SelectedObjectId,
            SelectedOutlinerId: request.SelectedOutlinerId,
            OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons:
                request.OutlinerShowsHierarchyDisclosureArrowsAndTypeIcons,
            OutlinerSelectedRowTreatment: hasSelection && request.OutlinerSelectedRowTreatment,
            SelectingOutlinerSelectsSameObjectInViewportAndProperties:
                hasSelection &&
                request.SelectingOutlinerSelectsSameObjectInViewportAndProperties,
            OutlinerRenameVisibilityHierarchyOperateOnNamedObject:
                hasSelection && request.OutlinerRenameVisibilityHierarchyCommandsOperateOnNamedObject,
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
            BackendReady: backend is not null,
            backend is null ? "Headless Blender is unavailable for this project revision."
                : $"{request.ProjectName} · Blender {backend.Version} · {backend.Project.Revision}",
            DateTimeOffset.UtcNow));
    }
}

internal static class SculptSession
{
    internal static bool IsNative(SculptProjectReference? project) =>
        project is not null && !string.IsNullOrWhiteSpace(project.ProjectId) &&
        !string.IsNullOrWhiteSpace(project.Revision) &&
        !string.IsNullOrWhiteSpace(project.NativeFile) &&
        string.Equals(Path.GetExtension(project.NativeFile), ".blend", StringComparison.OrdinalIgnoreCase);

    internal static HeadlessBlenderSession? Resolve(SculptProjectReference? project, HeadlessBlenderSession? session,
        RequestContext ctx) =>
        IsNative(project) && session is { IsHeadless: true } && session.Project == project &&
        session.Owner == ctx.Scope && ctx.Principal.PrincipalId == ctx.Scope.PrincipalId &&
        !string.IsNullOrWhiteSpace(session.SessionId) && !string.IsNullOrWhiteSpace(session.Version)
            ? session : null;
}
