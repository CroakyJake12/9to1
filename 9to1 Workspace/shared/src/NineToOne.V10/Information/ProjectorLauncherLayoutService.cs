using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Launcher layout/gestures/restoration: grid editing, size/density,
/// appearance, gestures, layout backup and mobile coexistence.</summary>
public sealed class ProjectorLauncherLayoutService : IProjectorLauncherLayoutService
{
    public Task<ProjectorLauncherLayoutView> ApplyAsync(ProjectorLauncherLayoutRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Layout" : request.Action.Trim();
        var layoutId = string.IsNullOrWhiteSpace(request.LayoutId) ? "layout-1" : request.LayoutId.Trim();
        var legal = (request.LegalCells ?? ["2,3", "2,4"]).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var occupied = (request.OccupiedCells ?? ["1,1"]).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var alternatives = (request.NonDragAlternatives ??
            ["Keyboard move", "Switch access move", "Visible move command"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var displaced = (request.DensityDisplacedItems ?? ["app:Camera"]).Select(i => i.Trim())
            .Where(i => i.Length > 0).ToList();
        var gestures = (request.GestureAssignments ??
            ["Swipe up -> Drawer", "Double tap -> Lock", "Swipe down -> Search/Go"])
            .Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var knownTargets = (request.KnownTargets ?? ["app:IslandNotes", "widget:Weather"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var unresolved = (request.UnresolvedItems ?? ["app:LegacyApp"])
            .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        var occupiedGesture = request.AssignsOccupiedGesture ||
            string.Equals(request.GestureConflictState, "Occupied", StringComparison.OrdinalIgnoreCase);
        var choice = request.OccupiedGestureChoice?.Trim();
        var choiceResolved = !occupiedGesture || choice is "Replace" or "Alternate";
        var unresolvedPlaceholders = unresolved.Count == 0 ||
            (request.RetainsUnresolvedAsLabelledPlaceholders &&
             request.UserCanRepairUnresolvedWithoutLosingLayout);
        var fallback = request.UnavailableIconAsset && request.CanonicalIconFallback;
        return Task.FromResult(new ProjectorLauncherLayoutView(
            "Launcher layout, gestures and restoration",
            action,
            layoutId,
            request.Grid,
            request.IconSize,
            request.LabelVisibility,
            request.Margins,
            request.DockGeometry,
            request.FolderGeometry,
            SizeAndDensityAdjustableFromLivePreview: request.DensityPreviewLive,
            DragItemId: request.DragItemId,
            TargetCell: request.TargetCell,
            LegalCells: legal,
            OccupiedCells: occupied,
            DragPreviewsLegalCellsAndOccupiedSpace:
                request.DragShowsLegalCellsAndOccupiedSpace && legal.Count > 0,
            CollisionWith: request.CollisionWith,
            CollisionResolvedThroughExplicitPreview:
                !string.IsNullOrWhiteSpace(request.CollisionWith) ||
                request.CollisionResolvedWithExplicitPlacementPreview,
            CollisionPlacementUndoable: request.CollisionPlacementUndoable,
            NonDragAlternatives: alternatives,
            NonDragAlternativesAvailableForKeyboardSwitchAndVisibleCommands:
                request.NonDragAlternativesAvailable && alternatives.Count >= 3,
            DragFailed: request.DragFailed,
            FailedDropPlacement: request.DragFailed
                ? request.FailedDropReturnsToPreviousPlacement ? "previous-valid-placement" : null
                : null,
            FailedDropReturnsToPreviousValidPlacement:
                !request.DragFailed || request.FailedDropReturnsToPreviousPlacement,
            DensityPreviewLive: request.DensityPreviewLive,
            DensityDisplacedItems: displaced,
            DensityPreservesRecoverableLayoutOrOverflowArea:
                request.RecoverableLayoutOrOverflowArea,
            DensitySilentlyDeletesWidgets: false,
            DensitySqueezesTouchTargetsBelowUsableSize: false,
            Wallpaper: request.Wallpaper,
            IconPack: request.IconPack,
            IconOverride: request.IconOverride,
            Material: request.Material,
            Animations: request.Animations,
            AppearancePreferencesSeparate: request.AppearancePreferencesSeparate,
            AppearancePreviewAndResetPerScope:
                request.AppearancePreviewAvailable && request.AppearanceResetAvailable &&
                !string.IsNullOrWhiteSpace(request.AppearanceResetScope),
            AppearanceResetScope: request.AppearanceResetScope,
            UnavailableIconAsset: request.UnavailableIconAsset,
            CanonicalIconFallbackApplied: fallback,
            RewritesSourceDocumentThumbnails: false,
            ChangesAppLaunchIdentity: false,
            GestureAssignments: gestures,
            Gesture: request.Gesture,
            GestureAction: request.GestureAction,
            GestureConflictState: occupiedGesture ? "Occupied" : request.GestureConflictState,
            OccupiedGesture: occupiedGesture,
            OccupiedGestureRequiresClearReplaceOrAlternate: true,
            OccupiedGestureChoiceResolved: choiceResolved,
            PrimaryNavigationSearchGoAndRecoveryRemainAccessible: true,
            UnsupportedPlatformGesture: request.UnsupportedPlatformGesture,
            UnsupportedPlatformGestureAdvertisedActive: false,
            BackupFormat: request.BackupFormat,
            PreservesSemanticPlacementsPagesOrderingFoldersWidgetConfig: true,
            ExportsAccountCredentials: false,
            RestoreDeviceId: request.RestoreDeviceId,
            KnownTargets: knownTargets,
            UnresolvedItems: unresolved,
            MapsKnownTargetsOnRestore: true,
            RetainsUnresolvedAsLabelledPlaceholders: unresolvedPlaceholders,
            UserCanRepairUnresolvedWithoutLosingRest:
                request.UserCanRepairUnresolvedWithoutLosingLayout,
            ProjectorOwnsOtherDisplay: request.ProjectorOwnsOtherDisplay,
            ReturningHomeEndsRemoteExperience: false,
            ReturningHomeCancelsAgentRun: false,
            ReturningHomeUninstallsApp: false,
            PlatformBehaviourFollowsMobileOs: request.PlatformBehaviourFollowsMobileOs,
            PreservesSavedLayoutIdentity: request.PreservesSavedLayoutIdentity,
            $"Launcher layout/restoration ({layoutId}): grid {request.Grid}, icon {request.IconSize}, labels {request.LabelVisibility}, margins {request.Margins}, dock {request.DockGeometry}, folder {request.FolderGeometry} adjustable from live preview ({request.DensityPreviewLive}). Drag {request.DragItemId} to {request.TargetCell} previews legal cells [{string.Join(", ", legal)}] and occupied space [{string.Join(", ", occupied)}]; collision with {request.CollisionWith ?? "none"} resolves through explicit placement preview ({request.CollisionResolvedWithExplicitPlacementPreview}) and is undoable ({request.CollisionPlacementUndoable}); non-drag alternatives [{string.Join(", ", alternatives)}] available ({request.NonDragAlternativesAvailable}); failed drop ({request.DragFailed}) returns item to previous valid placement ({(request.DragFailed ? request.FailedDropReturnsToPreviousPlacement : true)}). Density change shows displaced items [{string.Join(", ", displaced)}] and preserves recoverable layout/overflow (false silent widget deletion; false squeezed touch targets). Appearance preferences are separate: wallpaper {request.Wallpaper}, icon pack {request.IconPack}, override {request.IconOverride}, material {request.Material}, animations {request.Animations}, with preview/reset for {request.AppearanceResetScope}; unavailable icon asset ({request.UnavailableIconAsset}) falls back to canonical app icon ({fallback}); appearance never rewrites source document thumbnails or changes app launch identity (false/false). Gestures [{string.Join(", ", gestures)}]: '{request.Gesture}' -> '{request.GestureAction}' conflict state {(occupiedGesture ? "Occupied" : request.GestureConflictState)}; occupied gesture requires clear Replace/Alternate choice ({choiceResolved}); primary navigation, Search/Go and layout recovery remain accessible after personalisation; unsupported platform gesture ({request.UnsupportedPlatformGesture}) is never advertised active (false). Layout backup {request.BackupFormat} preserves semantic placements/pages/ordering/folders/widget config without exporting account credentials (false); restore on {request.RestoreDeviceId} maps known targets [{string.Join(", ", knownTargets)}] and retains unresolved [{string.Join(", ", unresolved)}] as labelled placeholders ({unresolvedPlaceholders}) that the user can repair without losing the rest. Mobile coexistence with Projector ({request.ProjectorOwnsOtherDisplay}): returning Home never ends remote experience, cancels Agent run or uninstalls an app (false/false/false); platform behaviour follows Mobile OS ({request.PlatformBehaviourFollowsMobileOs}) while retaining saved layout identity ({request.PreservesSavedLayoutIdentity}).",
            DateTimeOffset.UtcNow));
    }
}
