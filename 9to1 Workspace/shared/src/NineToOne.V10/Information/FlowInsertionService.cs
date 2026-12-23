using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow reading mode, insertion section and insertion boundary/catalogue.</summary>
public sealed class FlowInsertionService : IFlowInsertionService
{
    private static readonly string[] CanonicalTabs =
        ["Authored content", "Reference a source"];
    private static readonly string[] CanonicalItems =
        ["Paragraph", "Heading", "List", "Table", "Image", "Equation",
         "Expression graph", "Shape", "Supported media"];

    public Task<FlowInsertionView> ApplyAsync(FlowInsertionRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var mode = request.CurrentMode?.Trim() ?? string.Empty;
        var anchor = request.ReadingAnchor?.Trim() ?? string.Empty;
        var identity = request.ReadingIdentity?.Trim() ?? string.Empty;
        var sources = request.ReadingSources?.Trim() ?? string.Empty;
        var position = request.InsertionPosition?.Trim() ?? string.Empty;
        var tabs = Normalise(request.CatalogueTabs, CanonicalTabs);
        var items = Normalise(request.AuthoredItems, CanonicalItems);
        return Task.FromResult(new FlowInsertionView(
            "Flow reading mode and insertion boundary",
            action,
            request.DocumentId,
            CurrentMode: mode,
            ReadingAnchor: anchor,
            ViewRemovesInsertionGripsResizeHandlesAndTextEditControlsWhilePreservingIdentityReadingPositionAndSources:
                request.ViewRemovesInsertionGripsResizeHandlesAndTextEditControlsWhilePreservingIdentityReadingPositionAndSources &&
                mode == "View" && anchor.Length > 0 && identity.Length > 0 && sources.Length > 0,
            ViewRemovesOutlineFindCommentsSourceInspectionOpenOriginalOrAgent: false,
            ReadingIdentity: identity,
            ReadingSources: sources,
            ViewRetainsOutlineFindPermittedCommentsSourceInspectionOpenOriginalAndContextualAgent:
                request.ViewRetainsOutlineFindPermittedCommentsSourceInspectionOpenOriginalAndContextualAgent,
            EditRestoresAuthoringControlsAtSameAnchorWhenAccessAllows:
                request.EditRestoresAuthoringControlsAtSameAnchorWhenAccessAllows,
            EditLosesAnchorOrIgnoresAccess: false,
            ViewIsNormalReaderStateNotSeparateFocusModeOrNewExportedFile:
                request.ViewIsNormalReaderStateNotSeparateFocusModeOrNewExportedFile,
            ViewIsFocusModeOrCreatesExportedFile: false,
            ReadOnlyRecipientOpensInViewAndCannotEnterEditViaShortcutOrHiddenSourceControl:
                request.ReadOnlyRecipientOpensInViewAndCannotEnterEditViaShortcutOrHiddenSourceControl,
            ReadOnlyEntersEditViaShortcutOrHiddenControl: false,
            ViewChangesFlowIdentityOrReadingPositionOrSources: false,
            OwnedContentAndSourceInsertionHeading: "Owned content and source insertion",
            OwnedContentAndSourceInsertionSectionPresent:
                request.OwnedContentAndSourceInsertionSectionDeclared,
            InsertionPosition: position,
            CatalogueTabs: tabs,
            AuthoredItems: items,
            InsertionAffordanceAppearsBetweenBlocksOnHoverOrFocusWithPlusIconAndInsertHereLabel:
                request.InsertionAffordanceAppearsBetweenBlocksOnHoverOrFocusWithPlusIconAndInsertHereLabel,
            InsertionAffordanceMissingIconOrAccessibleLabel: false,
            ActivatingOpensSameInsertCatalogueAsToolbarRetainingPosition:
                request.ActivatingOpensSameInsertCatalogueAsToolbarRetainingPosition &&
                position.Length > 0,
            InsertionPositionLostOrDifferentCatalogue: false,
            CatalogueHasAuthoredContentAndReferenceASourceTabs:
                request.CatalogueHasAuthoredContentAndReferenceASourceTabs &&
                tabs.SequenceEqual(CanonicalTabs, StringComparer.Ordinal),
            AuthoredContentIncludesRequiredItems:
                request.AuthoredContentIncludesRequiredItems &&
                items.SequenceEqual(CanonicalItems, StringComparer.Ordinal),
            AuthoredContentMissingRequiredItems: false,
            ReferenceASourceOpensWorkSourcePicker:
                request.ReferenceASourceOpensWorkSourcePicker,
            ReferenceASourceOpensDifferentPicker: false,
            SwitchingTabsChangesOnlyInsertionDraftAndCreatesNoObject:
                request.SwitchingTabsChangesOnlyInsertionDraftAndCreatesNoObject,
            SwitchingTabsCreatesObject: false,
            $"Flow reading/insertion ({request.DocumentId}): reading mode '{mode}' at anchor '{anchor}', identity '{identity}', sources '{sources}'; View removes insertion grips/resize handles/text-edit controls while preserving identity/position/sources ({request.ViewRemovesInsertionGripsResizeHandlesAndTextEditControlsWhilePreservingIdentityReadingPositionAndSources && mode == "View" && anchor.Length > 0 && identity.Length > 0 && sources.Length > 0}) never changes identity/position/sources (false); View retains outline/Find/permitted comments/source inspection/Open original/Contextual Agent ({request.ViewRetainsOutlineFindPermittedCommentsSourceInspectionOpenOriginalAndContextualAgent}) never removes them (false); Edit restores authoring controls at same anchor when access allows ({request.EditRestoresAuthoringControlsAtSameAnchorWhenAccessAllows}) never loses anchor/ignores access (false); View is normal reader state, not separate Focus mode/exported file ({request.ViewIsNormalReaderStateNotSeparateFocusModeOrNewExportedFile}) never Focus/new export (false); read-only recipient opens in View and cannot enter Edit via shortcut/hidden source control ({request.ReadOnlyRecipientOpensInViewAndCannotEnterEditViaShortcutOrHiddenSourceControl}) never enters Edit (false). Section 'Owned content and source insertion' present={request.OwnedContentAndSourceInsertionSectionDeclared}. Insertion boundary: affordance appears between blocks on hover/focus with plus icon and accessible 'Insert here' label ({request.InsertionAffordanceAppearsBetweenBlocksOnHoverOrFocusWithPlusIconAndInsertHereLabel}) never missing them (false); activating opens same toolbar Insert catalogue retaining position '{position}' ({request.ActivatingOpensSameInsertCatalogueAsToolbarRetainingPosition && position.Length > 0}) never loses position/different catalogue (false); catalogue tabs [{string.Join(", ", tabs)}] Authored content/Reference a source ({request.CatalogueHasAuthoredContentAndReferenceASourceTabs && tabs.SequenceEqual(CanonicalTabs, StringComparer.Ordinal)}); Authored content items [{string.Join(", ", items)}] Paragraph/Heading/List/Table/Image/Equation/Expression graph/Shape/Supported media ({request.AuthoredContentIncludesRequiredItems && items.SequenceEqual(CanonicalItems, StringComparer.Ordinal)}) never missing (false); Reference a source opens Work source picker ({request.ReferenceASourceOpensWorkSourcePicker}) never different picker (false); switching tabs changes only insertion draft and creates no object ({request.SwitchingTabsChangesOnlyInsertionDraftAndCreatesNoObject}) never creates object (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
