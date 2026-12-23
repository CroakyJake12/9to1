namespace NineToOne.V10.Contracts;

/// <summary>Canvas Layers/object-organisation section and Layers floating popup.</summary>
public sealed record CanvasLayersRequest(
    string Action = "Open",
    string DocumentId = "canvas-doc-1",
    bool LayersOpensFromSelectMoreOrLabelledControlAsFloatingRightPanelLeavingViewportIntact = true,
    bool LayersOpensBeneathOrReplacesViewport = false,
    bool HeaderContainsLayersAndClose = true,
    IReadOnlyList<string>? TreeNodeKinds = null,
    bool TreeShowsDocumentLayersGroupsObjectsWithDisclosureArrowsTypeIconsNamesVisibilityAndLockToggles = true,
    bool SelectionAccentRowIndependentOfFocus = true,
    bool SelectionAccentDependsOnFocus = false,
    string SelectedIdentity = "shape-1",
    bool ClickingNameSelectsAndRevealsIdentityWithoutMovingIt = true,
    bool ClickingNameMovesObject = false,
    bool DisclosureArrowExpandsChildrenOnly = true,
    bool DisclosureArrowChangesSelection = false,
    string CurrentSelectionDescription = "2 objects selected",
    bool FooterDescribesCurrentSelectionAndProvidesNewLayer = true,
    string ActiveTool = "Select",
    bool ClosingPopupRetainsDrawingSelectionAndTool = true,
    bool ClosingPopupClearsSelectionOrChangesTool = false,
    bool LayersAndObjectOrganisationSectionDeclared = true);

public interface ICanvasLayersService
{
    Task<CanvasLayersView> ApplyAsync(CanvasLayersRequest request, RequestContext ctx,
        CancellationToken ct = default);
}

public sealed record CanvasLayersView(
    string SectionHeading,
    string Action,
    string DocumentId,
    string LayersAndObjectOrganisationHeading,
    bool LayersAndObjectOrganisationSectionPresent,
    bool LayersOpensFromSelectMoreOrLabelledControlAsFloatingRightPanelLeavingViewportIntact,
    bool LayersOpensBeneathOrReplacesViewport,
    bool HeaderContainsLayersAndClose,
    IReadOnlyList<string> TreeNodeKinds,
    bool TreeShowsDocumentLayersGroupsObjectsWithDisclosureArrowsTypeIconsNamesVisibilityAndLockToggles,
    bool SelectionAccentRowIndependentOfFocus,
    bool SelectionAccentDependsOnFocus,
    string SelectedIdentity,
    bool ClickingNameSelectsAndRevealsIdentityWithoutMovingIt,
    bool ClickingNameMovesObject,
    bool DisclosureArrowExpandsChildrenOnly,
    bool DisclosureArrowChangesSelection,
    string CurrentSelectionDescription,
    bool FooterDescribesCurrentSelectionAndProvidesNewLayer,
    string ActiveTool,
    bool ClosingPopupRetainsDrawingSelectionAndTool,
    bool ClosingPopupClearsSelectionOrChangesTool,
    string Message,
    DateTimeOffset At);
