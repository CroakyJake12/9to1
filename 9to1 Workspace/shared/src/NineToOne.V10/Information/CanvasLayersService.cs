using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Canvas Layers/object-organisation section and Layers floating popup.</summary>
public sealed class CanvasLayersService : ICanvasLayersService
{
    private static readonly string[] CanonicalKinds =
        ["Document", "Layer", "Group", "Object"];

    public Task<CanvasLayersView> ApplyAsync(CanvasLayersRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var kinds = (request.TreeNodeKinds ?? CanonicalKinds)
            .Select(k => k.Trim()).Where(k => k.Length > 0).ToList();
        var identity = request.SelectedIdentity?.Trim() ?? string.Empty;
        var selectionDescription = request.CurrentSelectionDescription?.Trim() ?? string.Empty;
        var tool = request.ActiveTool?.Trim() ?? string.Empty;
        return Task.FromResult(new CanvasLayersView(
            "Layers and object organisation",
            action,
            request.DocumentId,
            LayersAndObjectOrganisationHeading: "Layers and object organisation",
            LayersAndObjectOrganisationSectionPresent:
                request.LayersAndObjectOrganisationSectionDeclared,
            LayersOpensFromSelectMoreOrLabelledControlAsFloatingRightPanelLeavingViewportIntact:
                request.LayersOpensFromSelectMoreOrLabelledControlAsFloatingRightPanelLeavingViewportIntact,
            LayersOpensBeneathOrReplacesViewport: false,
            HeaderContainsLayersAndClose: request.HeaderContainsLayersAndClose,
            TreeNodeKinds: kinds,
            TreeShowsDocumentLayersGroupsObjectsWithDisclosureArrowsTypeIconsNamesVisibilityAndLockToggles:
                request.TreeShowsDocumentLayersGroupsObjectsWithDisclosureArrowsTypeIconsNamesVisibilityAndLockToggles &&
                kinds.SequenceEqual(CanonicalKinds, StringComparer.Ordinal),
            SelectionAccentRowIndependentOfFocus:
                request.SelectionAccentRowIndependentOfFocus,
            SelectionAccentDependsOnFocus: false,
            SelectedIdentity: identity,
            ClickingNameSelectsAndRevealsIdentityWithoutMovingIt:
                request.ClickingNameSelectsAndRevealsIdentityWithoutMovingIt &&
                identity.Length > 0,
            ClickingNameMovesObject: false,
            DisclosureArrowExpandsChildrenOnly:
                request.DisclosureArrowExpandsChildrenOnly,
            DisclosureArrowChangesSelection: false,
            CurrentSelectionDescription: selectionDescription,
            FooterDescribesCurrentSelectionAndProvidesNewLayer:
                request.FooterDescribesCurrentSelectionAndProvidesNewLayer &&
                selectionDescription.Length > 0,
            ActiveTool: tool,
            ClosingPopupRetainsDrawingSelectionAndTool:
                request.ClosingPopupRetainsDrawingSelectionAndTool && tool.Length > 0,
            ClosingPopupClearsSelectionOrChangesTool: false,
            $"Canvas Layers ({request.DocumentId}): Layers section present={request.LayersAndObjectOrganisationSectionDeclared}; Layers opens from Select > More or labelled control as floating right panel leaving viewport intact ({request.LayersOpensFromSelectMoreOrLabelledControlAsFloatingRightPanelLeavingViewportIntact}) never beneath/replacing viewport (false); header contains Layers/Close ({request.HeaderContainsLayersAndClose}); tree kinds [{string.Join(", ", kinds)}] show document/layers/groups/objects with disclosure arrows/type icons/names/visibility/lock toggles ({request.TreeShowsDocumentLayersGroupsObjectsWithDisclosureArrowsTypeIconsNamesVisibilityAndLockToggles && kinds.SequenceEqual(CanonicalKinds, StringComparer.Ordinal)}); selection accent row independent of focus ({request.SelectionAccentRowIndependentOfFocus}) never focus-dependent (false); clicking name selects/reveals identity '{identity}' without moving it ({request.ClickingNameSelectsAndRevealsIdentityWithoutMovingIt && identity.Length > 0}) never moves object (false); disclosure arrow expands children only ({request.DisclosureArrowExpandsChildrenOnly}) never changes selection (false); footer describes '{selectionDescription}' and provides New layer ({request.FooterDescribesCurrentSelectionAndProvidesNewLayer && selectionDescription.Length > 0}); closing retains drawing selection and tool '{tool}' ({request.ClosingPopupRetainsDrawingSelectionAndTool && tool.Length > 0}) never clears selection/changes tool (false).",
            DateTimeOffset.UtcNow));
    }
}
