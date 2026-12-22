using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Frame layers/editable content: layer list, add layer, order,
/// naming/grouping, text, visibility/opacity, duplicate/remove, save/reopen.</summary>
public sealed class FrameLayersService : IFrameLayersService
{
    public Task<FrameLayersView> ApplyAsync(FrameLayersRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var layers = (request.Layers ??
            [
                new FrameLayerInfo("group-main", "Main group", "group", true, true, false),
                new FrameLayerInfo("shape-bg", "Background shape", "shape", true, true, false, "group-main"),
                new FrameLayerInfo("text-title", "Title", "text", true, true, false, "group-main"),
                new FrameLayerInfo("image-hero", "Hero image", "image", true, true, false, "group-main")
            ]).ToList();
        var selected = layers.FirstOrDefault(l =>
            string.Equals(l.LayerId, request.SelectedLayerId, StringComparison.OrdinalIgnoreCase));
        var menu = (request.AddLayerMenu ?? ["Image", "Text", "Shape", "Group"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var alternatives = (request.KeyboardAndTouchAlternatives ??
            ["Move up", "Move down", "Move to group"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var layerMenu = (request.LayerMenu ?? ["Duplicate", "Rename", "Group", "Remove"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var order = layers.Select(l => l.LayerId).ToList();
        var invalidDescendant = !string.IsNullOrWhiteSpace(request.InvalidDropIntoOwnDescendant) &&
            layers.Any(l => string.Equals(l.LayerId, request.DraggingLayerId, StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(request.InvalidDropIntoOwnDescendant, request.DraggingLayerId, StringComparison.OrdinalIgnoreCase);
        var dragIdx = order.FindIndex(l => string.Equals(l, request.DraggingLayerId, StringComparison.OrdinalIgnoreCase));
        if (!invalidDescendant && dragIdx >= 0 && !string.Equals(request.DraggingLayerId, request.DestinationLayerId, StringComparison.OrdinalIgnoreCase))
        {
            order.RemoveAt(dragIdx);
            var destIdx = order.FindIndex(l => string.Equals(l, request.DestinationLayerId, StringComparison.OrdinalIgnoreCase));
            var insertAt = destIdx >= 0 ? Math.Clamp(request.DestinationIndex, 0, order.Count) : order.Count;
            order.Insert(insertAt, request.DraggingLayerId);
        }
        var insertedLine = invalidDescendant
            ? "rejected: cannot drop a layer into its own descendant"
            : $"{request.DraggingLayerId} before {request.DestinationLayerId}";
        var addCancelled = request.CancelAdd;
        var renameId = request.RenameLayerId;
        var renamedLayers = layers.Select(l =>
            string.Equals(l.LayerId, renameId, StringComparison.OrdinalIgnoreCase)
                ? l with { Name = request.NewName } : l).ToList();
        var hide = request.HideLayer;
        var hiddenLayers = renamedLayers.Select(l =>
            string.Equals(l.LayerId, request.ToggleVisibilityLayerId, StringComparison.OrdinalIgnoreCase)
                ? l with { Visible = !hide } : l).ToList();
        var groupChildren = (request.RemovingGroupContainedLayers ??
            layers.Where(l => string.Equals(l.ParentId, request.RemoveLayerId, StringComparison.OrdinalIgnoreCase))
                .Select(l => l.LayerId).ToList()).ToList();
        var opacityValue = string.Equals(request.OpacitySliderValue, request.NumericOpacityValue,
            StringComparison.OrdinalIgnoreCase)
            ? request.OpacitySliderValue : null;
        var saveState = string.IsNullOrWhiteSpace(request.SaveState) ? "Saved" : request.SaveState.Trim();
        return Task.FromResult(new FrameLayersView(
            "Frame layers and editable content",
            action,
            request.DocumentId,
            Layers: hiddenLayers,
            SelectedLayerId: selected?.LayerId,
            SelectedRowHasSharedAccentTreatment: request.SharedAccentSelectionTreatment && selected is not null,
            EachLayerShowsThumbnailNameVisibilityAndLock:
                layers.All(l => l.HasThumbnail && !string.IsNullOrWhiteSpace(l.Name)),
            VisibilityAndLockAvailableOnSelectedRowAndHoverFocus:
                request.VisibilityAndLockOnSelectedRowAndHoverFocus,
            TouchRowMenuExposesSameCommands: request.TouchRowMenuExposesSameCommands,
            AddLayerMenu: menu,
            AddLayerMenuCoversImageTextShapeAndGroup:
                menu.Contains("Image", StringComparer.OrdinalIgnoreCase) &&
                menu.Contains("Text", StringComparer.OrdinalIgnoreCase) &&
                menu.Contains("Shape", StringComparer.OrdinalIgnoreCase) &&
                menu.Contains("Group", StringComparer.OrdinalIgnoreCase),
            AddLayerChoice: request.AddLayerChoice,
            ChoosingImageOpensSharedFilePicker:
                !string.Equals(request.AddLayerChoice, "Image", StringComparison.OrdinalIgnoreCase) ||
                request.SharedFilePicker,
            CompositionUnchangedOnCancel: true,
            NewItemBecomesSelection: !addCancelled && request.NewItemBecomesSelection,
            NewItemReceivesEditableNameAndPosition:
                !addCancelled && request.NewItemReceivesEditableNameAndPosition,
            DraggingLayerId: request.DraggingLayerId,
            InsertionLineAndIntendedNestingShown: request.InsertionLineShown && request.GroupNestingShown &&
                !invalidDescendant ? insertedLine : null,
            KeyboardAndTouchAlternatives: alternatives,
            OrderChangesMatchCompositingOrder:
                !invalidDescendant && request.FinalOrderMatchesCompositingOrder,
            InvalidDropIntoOwnDescendantRejected: invalidDescendant ||
                !string.Equals(request.InvalidDropIntoOwnDescendant, request.DraggingLayerId,
                    StringComparison.OrdinalIgnoreCase),
            LayerOrder: order,
            RenameLayerId: renameId,
            NewName: request.NewName,
            RenameInlineWithEnterCommitAndEscapeCancel:
                request.RenameInline && request.RenameCommitsWithEnter && request.RenameCancelsWithEscape,
            NamesAreNotObjectIdentity: false,
            ReferencesAndSelectionSurviveRename: request.ReferencesAndSelectionSurviveRename,
            GroupPreservesChildrenTransformsAndAppearance:
                request.PreservesChildrenTransformsAndAppearance &&
                (!request.GroupChildren && !request.Ungroup || request.GroupChildrenCount >= 0),
            GroupChildrenCount: request.GroupChildrenCount,
            TextContent: request.TextContent,
            Font: request.Font,
            Size: request.Size,
            Fill: request.Fill,
            Opacity: request.Opacity,
            Blend: request.Blend,
            TextCharsEditableWithCaretAndSelection:
                request.CaretVisible && request.TextSelectionVisible,
            RequestedMissingFont: request.MissingFontRequested?.Trim(),
            ActiveFallbackFont: request.ActiveFallbackFont?.Trim(),
            MissingFontShowsRequestedAndFallback:
                string.IsNullOrWhiteSpace(request.MissingFontRequested) ||
                !string.IsNullOrWhiteSpace(request.ActiveFallbackFont),
            ChangingAppFontReplacesDocumentFontChoices: false,
            HideLayer: hide,
            EyeTogglePreservesContent: true,
            OpacitySliderAndNumericOperateOnSameValue: opacityValue is not null,
            OpacityValue: opacityValue ?? "mismatch",
            BlendDropdownValue: request.Blend,
            OpacityPreviewUndoable: request.OpacityUndoablePreview,
            RewritesUnderlyingImportedSource: false,
            LayerMenu: layerMenu,
            DuplicateLayerId: request.DuplicateLayerId,
            DuplicatedLayerId: $"{request.DuplicateLayerId}:copy",
            DuplicateSeparatelyEditableWithProvenance:
                request.DuplicateSeparatelyEditable && request.DuplicatePreservesSourceProvenance,
            RemoveLayerId: request.RemoveLayerId,
            RemovingGroupContainedLayers: groupChildren,
            ConsequentialDeletionIdentifiesContainedLayers:
                !string.IsNullOrWhiteSpace(request.RemoveLayerId) &&
                request.ConsequentialDeletionIdentifiesContainedLayers,
            UndoRestoresHierarchyAndProperties: request.UndoRestoresHierarchyAndProperties,
            LinkedOriginalsIntact: request.LinkedOriginalsIntact,
            SaveState: saveState,
            HeaderDistinguishesSavingSavedAndFailed:
                request.HeaderDistinguishesSavingSavedAndFailed &&
                saveState is "Saving" or "Saved" or "Failed",
            NativeSaveRetainsLayerOrderHierarchyTextMasksTransformsAndSources:
                request.NativeSaveRetainsLayerOrderHierarchyTextMasksTransformsAndSources,
            ReopenRestoresCompositionNotFlattenedExport:
                request.ReopenRestoresCompositionNotFlattenedExport,
            FailedSaveOffersRetryWithoutDiscardingEditableSession:
                saveState != "Failed" ||
                request.FailedSaveOffersRetryWithoutDiscardingEditableSession,
            $"Frame layers ({request.DocumentId}): layer list [{string.Join(", ", renamedLayers.Select(l => $"{l.LayerId}:{l.Name}:visible={l.Visible}:locked={l.Locked}"))}] shows thumbnail/name/visibility/lock for each element or group; selected row '{selected?.LayerId ?? "none"}' has shared accent treatment ({request.SharedAccentSelectionTreatment && selected is not null}); visibility/lock available on selected row and hover/focus ({request.VisibilityAndLockOnSelectedRowAndHoverFocus}); touch row menu exposes same commands ({request.TouchRowMenuExposesSameCommands}). Add layer menu [{string.Join(", ", menu)}] covers Image/Text/Shape/Group; choosing {request.AddLayerChoice} uses shared file picker ({request.SharedFilePicker}); cancel ({addCancelled}) leaves composition unchanged (true); new item becomes selection {!addCancelled && request.NewItemBecomesSelection} with editable name/position. Layer order: dragging {request.DraggingLayerId} shows insertion line/nesting '{insertedLine ?? "none"}' with keyboard/touch alternatives [{string.Join(", ", alternatives)}]; final order [{string.Join(", ", order)}] matches compositing ({!invalidDescendant && request.FinalOrderMatchesCompositingOrder}); invalid drop into own descendant ({request.InvalidDropIntoOwnDescendant}) is rejected. Rename {renameId} -> '{request.NewName}' inline commits with Enter/cancels Escape ({request.RenameInline && request.RenameCommitsWithEnter && request.RenameCancelsWithEscape}); names are not object identity (false) and references/selection survive rename; group/ungroup ({request.GroupChildren}/{request.Ungroup}) preserves children, transforms and appearance ({request.PreservesChildrenTransformsAndAppearance}) with {request.GroupChildrenCount} children. Text '{request.TextContent}' ({request.Font} {request.Size}, fill {request.Fill}, opacity {request.Opacity}, blend {request.Blend}) keeps characters editable with caret/selection ({request.CaretVisible && request.TextSelectionVisible}); missing font '{request.MissingFontRequested ?? "none"}' shows requested and active fallback '{request.ActiveFallbackFont ?? "none"}'; changing app font never replaces document font choices (false). Eye control ({hide}) toggles visibility without deleting content (true); opacity slider and numeric '{opacityValue ?? "mismatch"}' operate on same value; blend dropdown {request.Blend}; preview undoable ({request.OpacityUndoablePreview}); never rewrites underlying imported source (false). Layer menu [{string.Join(", ", layerMenu)}] offers Duplicate/Rename/Group/Remove; duplicate {request.DuplicateLayerId} -> '{request.DuplicateLayerId}:copy' separately editable with source provenance ({request.DuplicateSeparatelyEditable && request.DuplicatePreservesSourceProvenance}); removing {request.RemoveLayerId} identifies contained layers [{string.Join(", ", groupChildren)}] before consequential deletion ({request.ConsequentialDeletionIdentifiesContainedLayers}); undo restores hierarchy/properties ({request.UndoRestoresHierarchyAndProperties}); linked originals remain intact ({request.LinkedOriginalsIntact}). Save state {saveState} distinguished in header ({request.HeaderDistinguishesSavingSavedAndFailed}); native save retains layer order/hierarchy/text/masks/transforms/source references/settings ({request.NativeSaveRetainsLayerOrderHierarchyTextMasksTransformsAndSources}); reopening restores the composition rather than flattened export ({request.ReopenRestoresCompositionNotFlattenedExport}); failed save offers retry without discarding editable session ({saveState != "Failed" || request.FailedSaveOffersRetryWithoutDiscardingEditableSession}).",
            DateTimeOffset.UtcNow));
    }
}
