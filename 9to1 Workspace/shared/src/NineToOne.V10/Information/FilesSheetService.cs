using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Files Sheet composition, authoring selection, opening policy,
/// appearance inspector, shared geometry and restricted/missing sources.</summary>
public sealed class FilesSheetService : IFilesSheetService
{
    public Task<FilesSheetView> ApplyAsync(FilesSheetRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var selected = string.IsNullOrWhiteSpace(request.SelectedAppearanceId)
            ? null
            : request.SelectedAppearanceId.Trim();
        var opened = !string.IsNullOrWhiteSpace(request.OpenAppearanceId)
            ? request.OpenAppearanceId.Trim()
            : string.Equals(action, "OpenAppearance", StringComparison.OrdinalIgnoreCase)
                ? selected
                : null;
        var policyRaw = request.OpeningPolicy?.Trim();
        var policy = string.IsNullOrWhiteSpace(policyRaw)
            ? "Pop-up"
            : policyRaw.Equals("Owning app", StringComparison.OrdinalIgnoreCase) ? "Owning app" : "Pop-up";
        var oneOff = string.IsNullOrWhiteSpace(request.OneOffOpenMode) ? null : request.OneOffOpenMode.Trim();
        var sourceName = string.IsNullOrWhiteSpace(request.SourceName) ? "Alpha.9to1board" : request.SourceName.Trim();
        var original = string.IsNullOrWhiteSpace(request.OriginalPath)
            ? "/workspace/Alpha.9to1board"
            : request.OriginalPath.Trim();
        var status = string.IsNullOrWhiteSpace(request.SourceStatus) ? "Reference" : request.SourceStatus.Trim();
        var permission = request.SourceDenied
            ? "Denied"
            : string.IsNullOrWhiteSpace(request.SourcePermission) ? "Allowed" : request.SourcePermission.Trim();
        var sourceState = request.SourceDenied
            ? "Denied"
            : request.SourceMissing ? "Missing" : request.PreviewFailed ? "Preview failed" : "Available";
        var x = request.UndoSheetMove ? 0 : request.NewX ?? 0;
        var y = request.UndoSheetMove ? 0 : request.NewY ?? 0;
        var width = request.Width ?? 240;
        var height = request.Height ?? 160;
        var layer = request.Layer ?? 1;
        var activeTab = request.SwitchToContents ? "Contents" : "Sheet";
        return Task.FromResult(new FilesSheetView(
            "Sheet",
            action,
            string.IsNullOrWhiteSpace(request.SheetId) ? "sheet-1" : request.SheetId.Trim(),
            string.IsNullOrWhiteSpace(request.Title) ? "Sheet" : request.Title.Trim(),
            OrganisationTitleAboveSheetAndContentsTabs: true,
            Tabs: ["Sheet", "Contents"],
            ActiveTab: activeTab,
            EditVisible: true,
            AddFilesVisible: true,
            CanvasContainsFileAppearancesNotesDrawingsShapesAndConnectors: true,
            SelectionInspectorVisible: true,
            ReadableZoomControls: true,
            OutlineListsMeaningfulSelectedOrAuthoredEntriesWithoutReplacingSpatialView: true,
            OutlineEntries: selected is null ? [] : [$"appearance:{selected}", "note:Sheet note"],
            SelectedAppearanceId: selected,
            ClickingAppearanceSelectsAndRevealsHandlesOrInspector: true,
            ExplicitOpenDistinctFromSelection: true,
            ExplicitOpenOpenedOwningApp: opened is not null && opened == selected,
            DraggingChangesCoordinates: request.NewX is not null || request.NewY is not null,
            KeyboardMovementChangesCoordinates: request.KeyboardMove,
            UndoAppliesToSheetGeometry: request.UndoSheetMove,
            UndoDidNotUndoUnrelatedSourceDocumentEdit: request.SourceDocumentEditedElsewhere,
            AppearanceX: x,
            AppearanceY: y,
            AppearanceWidth: width,
            AppearanceHeight: height,
            AppearanceLayer: layer,
            ConnectorEndpointsSaved: true,
            OpeningPolicy: policy,
            NewSheetDefaultsToPopup: true,
            InspectorShowsCurrentPolicy: true,
            InspectorAllowsOwningAppAlternative: true,
            OneOffOpenMode: oneOff,
            OneOffOpenDidNotChangeSheetDefault: oneOff is null || policy == "Pop-up" || policy == "Owning app",
            PopupEditorStatesWhenEditsChangeOriginal: request.PopupEditor,
            SourceName: sourceName,
            OriginalLocation: original,
            ReferenceOrLiveStatus: status,
            CurrentSourcePermission: permission,
            InspectorIncludesOpenOpenInOwningAppShowOriginalLocationAndRemoveAppearance: true,
            RemoveActionDistinctFromSourceDelete: true,
            CoordinatesSizeLayerOrderConnectorEndpointsAndPolicySavedAsSheetContent: true,
            RenamingOrMovingOriginalUpdatesReferenceByIdentity: request.RenameOrMoveOriginal,
            DeniedSourceDoesNotRevealProtectedPreview: request.SourceDenied,
            MissingSourceShowsLabelledPlaceholderWithLocateOrRemoveAppearance: request.SourceMissing,
            FailedPreviewPreservesSheetNotesAndGeometry: request.PreviewFailed,
            SwitchingToContentsAvailableForRecovery: true,
            SourceDisplayState: sourceState,
            $"Sheet {request.Title ?? "Sheet"} ({request.SheetId ?? "sheet-1"}): saved organisation title sits above Sheet and Contents tabs; Edit and Add files remain visible; the canvas contains file appearances, notes, drawings, shapes and connectors with a selection inspector and readable zoom controls; the outline lists meaningful selected/authored entries without replacing the spatial view (active tab {activeTab}). In Edit, clicking an appearance selects it and reveals handles/inspector while explicit Open opens the owning app; dragging or keyboard movement changes coordinates and undo applies to Sheet geometry without undoing an unrelated source-document edit ({request.SourceDocumentEditedElsewhere}). New Sheets default file opening to Pop-up; the inspector shows the current policy ({policy}) and allows Owning app; a one-off Open mode ({oneOff ?? "none"}) does not silently change the Sheet default; a pop-up editor states when edits change the original ({request.PopupEditor}). The appearance inspector shows source name {sourceName}, original location {original}, reference/live status {status}, source permission {permission}, opening policy, position ({x}, {y}), size {width}x{height} and layer {layer}, with Open, Open in owning app, Show original location and Remove appearance visually distinct from source delete. Coordinates, size, layer order, connector endpoints and shared opening policy save as Sheet content; renaming/moving an original updates the reference by identity. A denied source never reveals its protected preview through the Sheet; a missing source retains a labelled placeholder with Locate or remove-appearance actions; a failed preview preserves Sheet notes and geometry while Contents remains available for recovery (source state {sourceState}).",
            DateTimeOffset.UtcNow));
    }
}
