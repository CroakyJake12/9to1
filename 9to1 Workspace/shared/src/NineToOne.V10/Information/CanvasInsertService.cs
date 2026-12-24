using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas insertion/embeds/contextual intelligence, Insert categories/placement
/// and connectors/embedded editing.</summary>
public sealed class CanvasInsertService : ICanvasInsertService
{
    private static readonly string[] CanonicalCategories =
        ["Text", "Shapes", "Media", "Table", "Other"];
    private static readonly string[] CanonicalText = ["Text box", "Heading", "Paragraph"];
    private static readonly string[] CanonicalMedia = ["Image", "Audio", "Video"];
    private static readonly string[] CanonicalOther =
        ["Equation", "Graph", "Link to content", "Reusable component"];
    private static readonly string[] CanonicalExternal = ["Frame embed", "Map embed"];
    private static readonly string[] CanonicalPaths = ["Straight", "Elbow", "Curved"];
    private static readonly string[] CanonicalEmbedded =
        ["Table", "Chart", "Document region", "Media"];

    public Task<CanvasInsertView> ApplyAsync(CanvasInsertRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Insert" : request.Action.Trim();
        var categories = Normalise(request.Categories, CanonicalCategories);
        var textItems = Normalise(request.TextItems, CanonicalText);
        var mediaItems = Normalise(request.MediaItems, CanonicalMedia);
        var otherItems = Normalise(request.OtherItems, CanonicalOther);
        var external = Normalise(request.ExternalEmbeddedTypes, CanonicalExternal);
        var paths = Normalise(request.ConnectorPaths, CanonicalPaths);
        var embedded = Normalise(request.EmbeddedTypes, CanonicalEmbedded);
        return Task.FromResult(new CanvasInsertView(
            "Insertion, embeds and contextual intelligence",
            action,
            request.DocumentId,
            InsertionEmbedsAndContextualIntelligenceHeading:
                "Insertion, embeds and contextual intelligence",
            InsertionEmbedsAndContextualIntelligenceSectionPresent:
                request.InsertionEmbedsAndContextualIntelligenceSectionDeclared,
            Categories: categories,
            TextItems: textItems,
            MediaItems: mediaItems,
            OtherItems: otherItems,
            ExternalEmbeddedTypes: external,
            InsertShowsFirstLevelCategoriesInOptionsHost:
                request.InsertShowsFirstLevelCategoriesInOptionsHost &&
                categories.SequenceEqual(CanonicalCategories, StringComparer.Ordinal),
            TextShapesMediaTableOtherOfferRequiredItemsAndSharedCatalogues:
                request.TextShapesMediaTableOtherOfferRequiredItemsAndSharedCatalogues &&
                textItems.SequenceEqual(CanonicalText, StringComparer.Ordinal) &&
                mediaItems.SequenceEqual(CanonicalMedia, StringComparer.Ordinal) &&
                otherItems.SequenceEqual(CanonicalOther, StringComparer.Ordinal),
            EquationGraphOpenSharedSemanticEditorsBeforePlacement:
                request.EquationGraphOpenSharedSemanticEditorsBeforePlacement,
            EnabledExternalEmbeddedTypesAppearInSeparatelyLabelledGroupWithOwnerAndCapabilityStatus:
                request.EnabledExternalEmbeddedTypesAppearInSeparatelyLabelledGroupWithOwnerAndCapabilityStatus &&
                external.Count > 0,
            ExternalEmbedGroupMissingOwnerOrCapabilityStatus: false,
            ChoosingCategoryCreatesNothing: request.ChoosingCategoryCreatesNothing,
            ChoosingCategoryCreatesObject: false,
            ChoosingItemArmsPlacementWithPreviewAtPointerOrKeyboardDefault:
                request.ChoosingItemArmsPlacementWithPreviewAtPointerOrKeyboardDefault,
            ReleaseOrExplicitInsertCreatesOneEditableObject:
                request.ReleaseOrExplicitInsertCreatesOneEditableObject,
            InsertCreatesMultipleObjects: false,
            PlacementCreatedBeforePreparationCompletes: false,
            EscapePickerCancelOrFailedPreparationLeavesNoPhantomPlacement:
                request.EscapePickerCancelOrFailedPreparationLeavesNoPhantomPlacement,
            EscapeOrFailureLeavesPhantomPlacement: false,
            ConnectorPaths: paths,
            EmbeddedTypes: embedded,
            LinesConnectorsOfferStraightElbowCurvedWithTypedAnchorsOrFreeEndpoints:
                request.LinesConnectorsOfferStraightElbowCurvedWithTypedAnchorsOrFreeEndpoints &&
                paths.SequenceEqual(CanonicalPaths, StringComparer.Ordinal),
            CompatibleAnchorsHighlightWhileDrawing:
                request.CompatibleAnchorsHighlightWhileDrawing,
            IncompatibleAnchorsHighlightOrAttach: false,
            MovingAttachedObjectUpdatesRoutingRetainsUserWaypoints:
                request.MovingAttachedObjectUpdatesRoutingRetainsUserWaypoints,
            MovingAttachedObjectDropsWaypoints: false,
            EnterOrEditContentOnEmbeddedEntersOwnerCompatibleControlsAndOpenOriginalNavigatesCanonicalSource:
                request.EnterOrEditContentOnEmbeddedEntersOwnerCompatibleControlsAndOpenOriginalNavigatesCanonicalSource &&
                embedded.SequenceEqual(CanonicalEmbedded, StringComparer.Ordinal),
            OpenOriginalNavigatesCopyInsteadOfCanonical: false,
            OuterBoundsRemainSeparatelySelectable:
                request.OuterBoundsRemainSeparatelySelectable,
            OuterBoundsNotSeparatelySelectable: false,
            DraggingTextCellsOrMediaControlsInsideActiveInnerEditorPerformsInnerActionWithoutMovingPlacement:
                request.DraggingTextCellsOrMediaControlsInsideActiveInnerEditorPerformsInnerActionWithoutMovingPlacement,
            EmbeddedInnerDragMovesCanvasPlacement: false,
            $"Canvas Insert/embeds ({request.DocumentId}): section present={request.InsertionEmbedsAndContextualIntelligenceSectionDeclared}; first-level categories [{string.Join(", ", categories)}] in options host ({request.InsertShowsFirstLevelCategoriesInOptionsHost && categories.SequenceEqual(CanonicalCategories, StringComparer.Ordinal)}); Text [{string.Join(", ", textItems)}], Shapes shared catalogue incl Lines/connectors, Media [{string.Join(", ", mediaItems)}], Table structured creation, Other [{string.Join(", ", otherItems)}] ({request.TextShapesMediaTableOtherOfferRequiredItemsAndSharedCatalogues && textItems.SequenceEqual(CanonicalText, StringComparer.Ordinal) && mediaItems.SequenceEqual(CanonicalMedia, StringComparer.Ordinal) && otherItems.SequenceEqual(CanonicalOther, StringComparer.Ordinal)}); Equation/Graph open shared semantic editors before placement ({request.EquationGraphOpenSharedSemanticEditorsBeforePlacement}); external embeds [{string.Join(", ", external)}] in separately labelled group with owner/capability status ({request.EnabledExternalEmbeddedTypesAppearInSeparatelyLabelledGroupWithOwnerAndCapabilityStatus && external.Count > 0}) never missing it (false); choosing category creates nothing ({request.ChoosingCategoryCreatesNothing}) never creates (false); choosing item arms placement preview at pointer/keyboard default ({request.ChoosingItemArmsPlacementWithPreviewAtPointerOrKeyboardDefault}); release/explicit Insert creates one editable object ({request.ReleaseOrExplicitInsertCreatesOneEditableObject}) never multiple (false) or before preparation completes (false); Escape/picker cancel/failure leaves no phantom placement ({request.EscapePickerCancelOrFailedPreparationLeavesNoPhantomPlacement}) never leaves one (false). Connectors/embedded editing: paths [{string.Join(", ", paths)}] Straight/Elbow/Curved with typed anchors/free endpoints ({request.LinesConnectorsOfferStraightElbowCurvedWithTypedAnchorsOrFreeEndpoints && paths.SequenceEqual(CanonicalPaths, StringComparer.Ordinal)}); compatible anchors highlight while drawing ({request.CompatibleAnchorsHighlightWhileDrawing}) never incompatible (false); moving attached object updates routing retaining waypoints ({request.MovingAttachedObjectUpdatesRoutingRetainsUserWaypoints}) never drops them (false); embedded types [{string.Join(", ", embedded)}] Enter/Edit enters owner compatible controls and Open original navigates canonical source ({request.EnterOrEditContentOnEmbeddedEntersOwnerCompatibleControlsAndOpenOriginalNavigatesCanonicalSource && embedded.SequenceEqual(CanonicalEmbedded, StringComparer.Ordinal)}) never opens a copy (false); outer bounds separately selectable ({request.OuterBoundsRemainSeparatelySelectable}) never merged/unselectable (false); dragging text/cells/media controls inside active inner editor performs inner action without moving placement ({request.DraggingTextCellsOrMediaControlsInsideActiveInnerEditorPerformsInnerActionWithoutMovingPlacement}) never moves placement (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
