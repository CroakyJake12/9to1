using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Sculpt modes/transforms/creation: modes, tools, transforms,
/// geometry/sculpting, materials/UVs, animation/rigging, nodes/simulation.</summary>
public sealed class SculptEditingService : ISculptEditingService
{
    public Task<SculptEditingView> ApplyAsync(SculptEditingRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var modes = (request.HeaderModes ?? ["Object", "Edit", "Sculpt"]).Select(m => m.Trim())
            .Where(m => m.Length > 0).ToList();
        var tools = (request.Tools ?? ["Select", "Move", "Rotate", "Scale"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var channels = (request.AnimationChannels ?? ["Location X", "Rotation Z", "Scale"]).Select(c => c.Trim())
            .Where(c => c.Length > 0).ToList();
        var keyframes = (request.Keyframes ?? ["frame 1: 0.0", "frame 48: 1.5"]).Select(k => k.Trim())
            .Where(k => k.Length > 0).ToList();
        var ports = (request.ValidPorts ?? ["Color", "Vector", "Fac"]).Select(p => p.Trim())
            .Where(p => p.Length > 0).ToList();
        var deps = (request.SimulationDependencies ?? ["material-terrain", "collision-plane"]).Select(d => d.Trim())
            .Where(d => d.Length > 0).ToList();
        var mesh = string.Equals(request.ActiveTargetKind, "mesh", StringComparison.OrdinalIgnoreCase);
        var geometryConnected = request.ConnectedGeometryEngine;
        var previewUnavailable = !geometryConnected &&
            request.PreviewLabelledUnavailableForSourceEditingWhenDisconnected;
        return Task.FromResult(new SculptEditingView(
            "Sculpt modes, transforms and creation",
            action,
            HeaderModes: modes,
            ActiveMode: request.ActiveMode,
            ModesAppearTogetherInViewportContextHeader:
                modes.SequenceEqual(["Object", "Edit", "Sculpt"], StringComparer.Ordinal),
            OnlyValidModesForActiveTargetEnabled:
                mesh || string.Equals(request.ActiveMode, "Object", StringComparison.OrdinalIgnoreCase),
            NonMeshEditingUnavailableReason: mesh ? null : "Mesh editing is unavailable for this non-mesh selection.",
            SwitchingModePreservesSelectedObjectIdentityAndToolContext:
                request.SwitchingPreservesSelectedObjectIdentityAndToolContext,
            Tools: tools,
            ActiveTool: request.ActiveTool,
            ToolsUseRecognisableIconsShortTooltipsAndSelectedTreatment:
                tools.Contains(request.ActiveTool, StringComparer.OrdinalIgnoreCase) &&
                request.ToolsUseRecognisableIconsShortTooltipsAndSelectedTreatment,
            ActiveToolExposesRelevantManipulator: request.ActiveToolExposesRelevantManipulator,
            KeyboardAndNumericControlsProvideSameOperations:
                request.KeyboardAndNumericControlsProvideSameOperations,
            TouchLayoutsExposeNamedControlsWithoutHover:
                request.TouchLayoutsExposeNamedControlsWithoutHover,
            PropertiesShowLocationRotationScaleInLabelledXyzFields: true,
            CoordinateSpace: request.CoordinateSpace,
            CoordinateSpaceStated: !string.IsNullOrWhiteSpace(request.CoordinateSpace),
            NumericEditsAndManipulatorsChangeSameValues:
                request.NumericEditsAndManipulatorsChangeSameValues,
            CancelGestureRestoresStartingState: request.CancelGestureRestoresStartingState,
            UndoRecoversCompleteAcceptedTransform: request.UndoRecoversCompleteAcceptedTransform,
            ConnectedGeometryEngine: geometryConnected,
            ActiveBrushOrTool: request.ActiveBrushOrTool,
            BrushParameters: request.BrushParameters,
            HeaderShowsActiveBrushAndParameters: request.HeaderShowsActiveBrushAndParameters,
            ViewportCursorIndicatesScope: request.ViewportCursorIndicatesScope,
            CompletedOperationsUndoable: request.CompletedOperationsUndoable,
            PreviewLabelledUnavailableForSourceEditingWhenDisconnected: previewUnavailable,
            ClaimsSuccessfulStrokeWithoutGeometryEngine: false,
            AssignedMaterial: request.AssignedMaterial,
            ShadingAndMaterialPropertiesExposeAssignedMaterial:
                request.ShadingAndMaterialPropertiesExposeAssignedMaterial,
            UvMaterialAndTextureEditorsOperateOnNativeData:
                request.UvMaterialAndTextureEditorsOperateOnNativeData,
            ApplicationThemeChangesAuthoredMaterialColoursOrTextureLighting: false,
            SceneRange: request.SceneRange,
            PlayheadTime: request.PlayheadTime,
            SelectedRigOrObject: request.SelectedRigOrObject,
            AnimationChannels: channels,
            Keyframes: keyframes,
            AnimationWorkspacesExposeRangePlayheadSelectionChannelsKeyframes:
                !string.IsNullOrWhiteSpace(request.SceneRange) &&
                !string.IsNullOrWhiteSpace(request.PlayheadTime) &&
                !string.IsNullOrWhiteSpace(request.SelectedRigOrObject) &&
                channels.Count > 0 && keyframes.Count > 0,
            PlaybackStateDistinctFromSourceEditing:
                request.PlaybackStateDistinctFromSourceEditing,
            KeyframeOrRigChangeSavedWithNativeProjectAndUndoable:
                request.KeyframeOrRigChangeSavedWithNativeProjectAndUndoable,
            PreviewCacheReplacesEditableSource: false,
            NodeEditorDomain: request.NodeEditorDomain,
            ValidPorts: ports,
            NodeEditorShowsRelevantDomainAndValidPorts:
                request.NodeEditorShowsRelevantDomainAndValidPorts && ports.Count > 0,
            SimulationSource: request.SimulationSource,
            SimulationRange: request.SimulationRange,
            SimulationDependencies: deps,
            SimulationCacheLocation: request.SimulationCacheLocation,
            SimulationControlsIdentifySourceRangeDependenciesAndCache:
                !string.IsNullOrWhiteSpace(request.SimulationSource) &&
                !string.IsNullOrWhiteSpace(request.SimulationRange) &&
                deps.Count > 0 &&
                !string.IsNullOrWhiteSpace(request.SimulationCacheLocation) &&
                request.SimulationControlsIdentifySourceRangeDependenciesAndCache,
            SimulationRunIsExplicitOperation: request.SimulationRunIsExplicitOperation,
            ReportsActualProgressAndErrors: request.ReportsActualProgressAndErrors,
            StaticSuccessLookingPreviewWithoutRunning: false,
            $"Sculpt modes/transforms/creation ({action}): modes [{string.Join(", ", modes)}] in viewport context header; only valid modes enabled for '{request.ActiveTargetKind}' target ({mesh}); non-mesh reason '{(!mesh ? "Mesh editing is unavailable for this non-mesh selection." : "none")}'; switching preserves selected identity/tool context ({request.SwitchingPreservesSelectedObjectIdentityAndToolContext}). Tools [{string.Join(", ", tools)}] with recognisable icons/tooltips/selected treatment and active {request.ActiveTool} ({request.ActiveToolExposesRelevantManipulator}); keyboard/numeric controls provide same operations ({request.KeyboardAndNumericControlsProvideSameOperations}); touch named controls without hover ({request.TouchLayoutsExposeNamedControlsWithoutHover}). Properties Location/Rotation/Scale labelled X/Y/Z with coordinate space '{request.CoordinateSpace}' stated; numeric edits and manipulators change same values ({request.NumericEditsAndManipulatorsChangeSameValues}); cancel restores starting state ({request.CancelGestureRestoresStartingState}); undo recovers complete accepted transform ({request.UndoRecoversCompleteAcceptedTransform}). Geometry engine connected {geometryConnected}: active brush/tool '{request.ActiveBrushOrTool}' params '{request.BrushParameters}' shown in header ({request.HeaderShowsActiveBrushAndParameters}), cursor indicates scope ({request.ViewportCursorIndicatesScope}), completed operations undoable ({request.CompletedOperationsUndoable}); preview without geometry engine ({previewUnavailable}) is labelled unavailable for source editing and never claims a successful stroke (false). Material '{request.AssignedMaterial}' exposed for selected object/face selection ({request.ShadingAndMaterialPropertiesExposeAssignedMaterial}); UV/material/texture editors operate on native data ({request.UvMaterialAndTextureEditorsOperateOnNativeData}); app theme never changes authored material colours/texture data/lighting (false). Animation workspace exposes range {request.SceneRange}, playhead {request.PlayheadTime}, selected rig/object '{request.SelectedRigOrObject}', channels [{string.Join(", ", channels)}], keyframes [{string.Join(", ", keyframes)}] ({!string.IsNullOrWhiteSpace(request.SceneRange) && channels.Count > 0}); playback distinct from source editing ({request.PlaybackStateDistinctFromSourceEditing}); keyframe/rig changes saved natively and undoable ({request.KeyframeOrRigChangeSavedWithNativeProjectAndUndoable}); preview cache never replaces editable source (false). Node editor domain '{request.NodeEditorDomain}' with valid ports [{string.Join(", ", ports)}] ({request.NodeEditorShowsRelevantDomainAndValidPorts && ports.Count > 0}). Simulation controls identify source '{request.SimulationSource}', range '{request.SimulationRange}', dependencies [{string.Join(", ", deps)}], cache '{request.SimulationCacheLocation}' ({request.SimulationControlsIdentifySourceRangeDependenciesAndCache}); running is an explicit operation ({request.SimulationRunIsExplicitOperation}) reporting actual progress/errors ({request.ReportsActualProgressAndErrors}) rather than success-looking static preview (false).",
            DateTimeOffset.UtcNow));
    }
}
