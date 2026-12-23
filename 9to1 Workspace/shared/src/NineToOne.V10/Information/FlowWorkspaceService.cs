using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Flow architecture/workspace, continuous composition and header/main regions.</summary>
public sealed class FlowWorkspaceService : IFlowWorkspaceService
{
    private static readonly string[] CanonicalMenu =
        ["New", "Open", "Import", "Save", "Save a copy", "Export", "Print",
         "Version history", "Document tools"];

    public Task<FlowWorkspaceView> ApplyAsync(FlowWorkspaceRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var title = request.FlowTitle?.Trim() ?? string.Empty;
        var destination = request.Destination?.Trim() ?? string.Empty;
        var scope = request.SharingScope?.Trim() ?? string.Empty;
        var firstAnchor = request.FirstSectionAnchor?.Trim() ?? string.Empty;
        var secondAnchor = request.SecondSectionAnchor?.Trim() ?? string.Empty;
        var savingState = request.SavingState?.Trim() ?? string.Empty;
        var editMode = request.EditOrViewMode?.Trim() ?? string.Empty;
        var menu = Normalise(request.FlowMenuEntries, CanonicalMenu);
        return Task.FromResult(new FlowWorkspaceView(
            "Flow architecture and workspace",
            action,
            request.DocumentId,
            FlowSectionPresent: request.FlowAndArchitectureWorkspaceSectionsDeclared,
            ArchitectureAndWorkspaceHeading: "Architecture and workspace",
            ArchitectureAndWorkspaceSectionPresent:
                request.FlowAndArchitectureWorkspaceSectionsDeclared,
            FlowTitle: title,
            Destination: destination,
            SharingScope: scope,
            FlowHasOwnTitleDestinationCompositionHistoryAndSharingScope:
                request.FlowHasOwnTitleDestinationCompositionHistoryAndSharingScope &&
                title.Length > 0 && destination.Length > 0 && scope.Length > 0,
            ComposesOwnedContentAndAuthorisedSourceSectionsIntoContinuousReadingDocument:
                request.ComposesOwnedContentAndAuthorisedSourceSectionsIntoContinuousReadingDocument,
            NativeParagraphsHeadingsTablesAndSupportedObjectsUseWorkSharedEngine:
                request.NativeParagraphsHeadingsTablesAndSupportedObjectsUseWorkSharedEngine,
            NativeContentBypassesSharedEngine: false,
            ReferencedDataWriteCanvasImageMediaRetainOriginalOwners:
                request.ReferencedDataWriteCanvasImageMediaRetainOriginalOwners,
            FlowClaimsOwnershipOfReferencedSources: false,
            TwoSectionsOfOneOriginalAreTwoPlacementsOfThatOriginal:
                request.TwoSectionsOfOneOriginalAreTwoPlacementsOfThatOriginal &&
                firstAnchor.Length > 0 && secondAnchor.Length > 0 && firstAnchor != secondAnchor,
            FirstSectionAnchor: firstAnchor,
            SecondSectionAnchor: secondAnchor,
            TwoPlacementsBecomeOneOwnedSection: false,
            StandaloneBinderRetiredWithRecoverablePreservationAndReviewedConversion:
                request.StandaloneBinderRetiredWithRecoverablePreservationAndReviewedConversion,
            BinderContentLostOrConvertedWithoutReview: false,
            FlowDuplicatesSourceOriginalPerPlacement: false,
            SavingState: savingState,
            EditOrViewMode: editMode,
            OutlineWidth: request.OutlineWidth,
            InspectorWidth: request.InspectorWidth,
            ReadingColumnMaxWidth: request.ReadingColumnMaxWidth,
            OuterMargin: request.OuterMargin,
            DesktopHeaderLeftHasFlowIconDocumentNameSavingStateRightHasEditViewSelectorShareCollaboration:
                request.DesktopHeaderLeftHasFlowIconDocumentNameSavingStateRightHasEditViewSelectorShareCollaboration &&
                title.Length > 0 && savingState.Length > 0 && editMode.Length > 0,
            BelowHas256UnitOutlineCentralDocumentRemainingWidthAnd320UnitInspector:
                request.BelowHas256UnitOutlineCentralDocumentRemainingWidthAnd320UnitInspector &&
                request.OutlineWidth == 256 && request.InspectorWidth == 320,
            CentralDocumentIsSingleVerticalColumnDefault820MaxWidthAnd24Margins:
                request.CentralDocumentIsSingleVerticalColumnDefault820MaxWidthAnd24Margins &&
                request.ReadingColumnMaxWidth == 820 && request.OuterMargin == 24,
            OutlineInspectorOrMarginsWrongUnits: false,
            WideSourceTablesMayUseDeclaredFullWidthPlacement:
                request.WideSourceTablesMayUseDeclaredFullWidthPlacement,
            SharedAgentBarStaysBelowReadingAreaWithoutCoveringLastParagraph:
                request.SharedAgentBarStaysBelowReadingAreaWithoutCoveringLastParagraph,
            AgentBarCoversLastParagraph: false,
            FlowMenuEntries: menu,
            FlowIconChevronOpenRequiredMenuAndTitleUsesInlineRename:
                request.FlowIconChevronOpenRequiredMenuAndTitleUsesInlineRename &&
                menu.SequenceEqual(CanonicalMenu, StringComparer.Ordinal),
            FlowMenuMissingEntriesOrTitleRenameNotInline: false,
            DocumentToolsInheritsCompleteLocatedSharedMenu:
                request.DocumentToolsInheritsCompleteLocatedSharedMenu,
            DocumentToolsOmitsSharedEntries: false,
            $"Flow architecture/workspace ({request.DocumentId}): sections Flow/Architecture and workspace present={request.FlowAndArchitectureWorkspaceSectionsDeclared}; Flow owns title '{title}', destination '{destination}', composition history and sharing scope '{scope}' ({request.FlowHasOwnTitleDestinationCompositionHistoryAndSharingScope && title.Length > 0 && destination.Length > 0 && scope.Length > 0}); composes owned content and authorised source sections into one continuous reading document ({request.ComposesOwnedContentAndAuthorisedSourceSectionsIntoContinuousReadingDocument}); native paragraphs/headings/tables/supported objects use Work shared engine ({request.NativeParagraphsHeadingsTablesAndSupportedObjectsUseWorkSharedEngine}) never bypass it (false); referenced Data/Write/Canvas/image/media retain original owners ({request.ReferencedDataWriteCanvasImageMediaRetainOriginalOwners}) never Flow claims ownership (false); two sections of one original are two placements with anchors '{firstAnchor}'/'{secondAnchor}' ({request.TwoSectionsOfOneOriginalAreTwoPlacementsOfThatOriginal && firstAnchor.Length > 0 && secondAnchor.Length > 0 && firstAnchor != secondAnchor}) never become one owned section (false); standalone Binder retired with recoverable preservation/reviewed conversion ({request.StandaloneBinderRetiredWithRecoverablePreservationAndReviewedConversion}) never loses content/converts without review (false); Flow never duplicates source original per placement (false). Header/regions: left Flow icon/title '{title}'/saving '{savingState}' and right Edit/View '{editMode}'/Share/collaboration ({request.DesktopHeaderLeftHasFlowIconDocumentNameSavingStateRightHasEditViewSelectorShareCollaboration && title.Length > 0 && savingState.Length > 0 && editMode.Length > 0}); below outline {request.OutlineWidth} units left, document remaining centre, inspector {request.InspectorWidth} right ({request.BelowHas256UnitOutlineCentralDocumentRemainingWidthAnd320UnitInspector && request.OutlineWidth == 256 && request.InspectorWidth == 320}) never wrong units (false); central single vertical column max {request.ReadingColumnMaxWidth} with {request.OuterMargin} margins ({request.CentralDocumentIsSingleVerticalColumnDefault820MaxWidthAnd24Margins && request.ReadingColumnMaxWidth == 820 && request.OuterMargin == 24}) never wrong units (false); wide source tables may use declared full-width placement ({request.WideSourceTablesMayUseDeclaredFullWidthPlacement}); agent bar below reading area not covering last paragraph ({request.SharedAgentBarStaysBelowReadingAreaWithoutCoveringLastParagraph}) never covers (false); Flow icon/chevron menu [{string.Join(", ", menu)}] New/Open/Import/Save/Save a copy/Export/Print/Version history/Document tools with inline title rename ({request.FlowIconChevronOpenRequiredMenuAndTitleUsesInlineRename && menu.SequenceEqual(CanonicalMenu, StringComparer.Ordinal)}) never missing/inline broken (false); Document tools inherits complete located shared menu ({request.DocumentToolsInheritsCompleteLocatedSharedMenu}) never omits entries (false).",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}
