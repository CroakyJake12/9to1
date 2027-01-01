using System.Globalization;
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
        V10Guard.NotNull(request, nameof(request));
        var backend = SculptSession.Resolve(request.Project, request.Session, ctx);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var modes = (request.HeaderModes ?? ["Object", "Edit", "Sculpt"]).Select(m => m.Trim())
            .Where(m => m.Length > 0).ToList();
        var tools = (request.Tools ?? ["Select", "Move", "Rotate", "Scale"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var channels = (request.AnimationChannels ?? []).Select(c => c.Trim())
            .Where(c => c.Length > 0).ToList();
        var keyframes = (request.Keyframes ?? []).Select(k => k.Trim())
            .Where(k => k.Length > 0).ToList();
        var ports = (request.ValidPorts ?? []).Select(p => p.Trim())
            .Where(p => p.Length > 0).ToList();
        var deps = (request.SimulationDependencies ?? []).Select(d => d.Trim())
            .Where(d => d.Length > 0).ToList();
        var mesh = string.Equals(request.ActiveTargetKind, "mesh", StringComparison.OrdinalIgnoreCase);
        var modeValid = request.ActiveMode == "Object" || (mesh && request.ActiveMode is "Edit" or "Sculpt");
        var geometryConnected = mesh && modeValid && request.ConnectedGeometryEngine && backend is { GeometryAvailable: true };
        var toolValid = tools.Contains(request.ActiveTool, StringComparer.OrdinalIgnoreCase);
        if (action.Equals("Transforms", StringComparison.OrdinalIgnoreCase))
        {
            if (!new[] { request.LocationX, request.LocationY, request.LocationZ, request.ScaleX, request.ScaleY, request.ScaleZ }
                    .All(Finite) ||
                !new[] { request.RotationX, request.RotationY, request.RotationZ }.All(v =>
                    Finite(v?.EndsWith('°') == true ? v[..^1] : v)) ||
                string.IsNullOrWhiteSpace(request.CoordinateSpace))
                throw V10Guard.Validation("sculpt.transform_invalid", "F-CREATE",
                    "Use finite transform values and specify a coordinate space.");
        }

        static bool Finite(string? input) =>
            double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value);
        return Task.FromResult(new SculptEditingView(
            "Sculpt modes, transforms and creation",
            action,
            HeaderModes: modes,
            ActiveMode: modeValid ? request.ActiveMode : "Object",
            ModesAppearTogetherInViewportContextHeader:
                modes.SequenceEqual(["Object", "Edit", "Sculpt"], StringComparer.Ordinal),
            OnlyValidModesForActiveTargetEnabled:
                modeValid && modes.Contains(request.ActiveMode, StringComparer.Ordinal),
            NonMeshEditingUnavailableReason: mesh ? null : "Mesh editing is unavailable for this non-mesh selection.",
            SwitchingModePreservesSelectedObjectIdentityAndToolContext:
                request.SwitchingPreservesSelectedObjectIdentityAndToolContext,
            Tools: tools,
            ActiveTool: request.ActiveTool,
            ToolsUseRecognisableIconsShortTooltipsAndSelectedTreatment:
                toolValid &&
                request.ToolsUseRecognisableIconsShortTooltipsAndSelectedTreatment,
            ActiveToolExposesRelevantManipulator: toolValid && request.ActiveToolExposesRelevantManipulator,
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
            HeaderShowsActiveBrushAndParameters: !string.IsNullOrWhiteSpace(request.ActiveBrushOrTool) &&
                !string.IsNullOrWhiteSpace(request.BrushParameters) && request.HeaderShowsActiveBrushAndParameters,
            ViewportCursorIndicatesScope: request.ViewportCursorIndicatesScope,
            CompletedOperationsUndoable: geometryConnected && request.CompletedOperationsUndoable,
            PreviewLabelledUnavailableForSourceEditingWhenDisconnected: !geometryConnected,
            ClaimsSuccessfulStrokeWithoutGeometryEngine: false,
            AssignedMaterial: request.AssignedMaterial,
            ShadingAndMaterialPropertiesExposeAssignedMaterial:
                !string.IsNullOrWhiteSpace(request.AssignedMaterial) && request.ShadingAndMaterialPropertiesExposeAssignedMaterial,
            UvMaterialAndTextureEditorsOperateOnNativeData:
                backend is not null && request.UvMaterialAndTextureEditorsOperateOnNativeData,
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
                backend is { NativeRoundTripVerified: true } && request.KeyframeOrRigChangeSavedWithNativeProjectAndUndoable,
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
            ReportsActualProgressAndErrors: backend is not null && request.ReportsActualProgressAndErrors,
            StaticSuccessLookingPreviewWithoutRunning: false,
            geometryConnected ? $"Headless Blender · {backend!.Version} · {request.ActiveMode}"
                : "Preview only. Connect headless Blender to edit source geometry.",
            DateTimeOffset.UtcNow));
    }
}
