using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Present architecture and editor controls: header/identity, title rename,
/// variant label, sharing controls, menu row and menu interaction.</summary>
public sealed class PresentWorkspaceService : IPresentWorkspaceService
{
    private static readonly string[] CanonicalMenuRow =
        ["File", "Edit", "Insert", "Slide", "Arrange", "View", "Help"];

    public Task<PresentWorkspaceView> ApplyAsync(PresentWorkspaceRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var header = request.HeaderPresentIconAndAppNameAtLeft?.Trim() ?? string.Empty;
        var title = request.PresentationTitle?.Trim() ?? string.Empty;
        var savingState = request.SavingState?.Trim() ?? string.Empty;
        var variant = request.ActiveVariantLabel?.Trim() ?? string.Empty;
        var requestedName = request.NewPresentationName?.Trim();
        var nameIsValid = !string.IsNullOrWhiteSpace(requestedName);
        var enterApplies = request.EnterAppliesValidName && nameIsValid;
        var effectiveTitle = enterApplies ? requestedName! : title;
        var labels = (request.MenuRowLabels ?? CanonicalMenuRow)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var toggleIcon = request.SlideRailToggleIcon?.Trim() ?? string.Empty;
        var toggleFirst = request.SlideRailToggleFirst && toggleIcon == "panel-left";
        var labelsMatch = labels.SequenceEqual(CanonicalMenuRow, StringComparer.Ordinal);
        var objects = (request.SelectedObjectIds ?? ["shape-1", "text-2"]).ToList();
        var scope = request.TargetScope?.Trim() ?? string.Empty;
        var reason = request.DisabledEntryReason?.Trim();
        return Task.FromResult(new PresentWorkspaceView(
            "Present architecture and editor controls",
            action,
            request.PresentationId,
            HeaderShowsPresentIconAndAppNameAtLeft: header == "Present",
            HeaderIdentity: header,
            PresentationTitle: title,
            EffectiveTitle: effectiveTitle,
            SavingState: savingState,
            TitleSelectionOpensRenameLocationAndDocumentInfo:
                request.SelectingTitleOpensRenameLocationDocumentInfo,
            RenameFocusesEditableName: request.RenameFocusesEditableName,
            EnterAppliesValidName: enterApplies,
            EscapeRetainsPreviousName: request.EscapeRetainsPreviousName,
            ActiveVariantLabel: variant,
            ActiveVariantSeparatelySelectableBesideTitle:
                request.ActiveVariantSeparatelySelectableBesideTitle &&
                !string.IsNullOrWhiteSpace(variant),
            RightSideHasCollaboratorsSharingAndPrimaryPresent:
                request.CollaboratorsSharingPrimaryPresentOnRight,
            RenamingRetainsIdentityAndReferences:
                request.RenamingRetainsIdentityAndReferences,
            OpeningTitleOrSharingPreservesSelectedSlideObjectsAndDraft:
                request.OpeningTitleOrSharingPreservesSlideObjectsDraft &&
                !string.IsNullOrWhiteSpace(request.SelectedSlideId),
            SelectedSlideId: request.SelectedSlideId,
            SelectedObjectIds: objects,
            RecoverableTextDraft: request.RecoverableTextDraft,
            MenuRowStartsWithSlideRailToggleWithPanelLeftIcon: toggleFirst,
            MenuRowLabels: labels,
            MenuRowHasPanelLeftToggleFirstThenFileEditInsertSlideArrangeViewHelp:
                toggleFirst && labelsMatch,
            EachLabelOpensAnchoredMenuBelow: request.EachLabelOpensAnchoredMenuBelow,
            ArrowKeysTraverseAvailableEntries: request.ArrowKeysTraverseEntries,
            RightEntersSubmenuLeftReturnsEscapeClosesInnermost:
                request.RightEntersSubmenuLeftReturns && request.EscapeClosesInnermostMenu,
            ClickingOutsideClosesWithoutInvokingHighlighted:
                request.ClickingOutsideClosesWithoutInvokingHighlighted,
            MenuShowsTargetScopeForFocusDependentEffects:
                request.MenuShowsTargetScopeWhenFocusDependent &&
                !string.IsNullOrWhiteSpace(scope),
            DisabledEntriesRemainLabelledWithReason:
                request.DisabledEntriesLabelledWithReason &&
                !string.IsNullOrWhiteSpace(reason),
            TargetScope: scope,
            DisabledEntryReason: reason,
            $"Present architecture/editor controls ({request.PresentationId}): header shows '{header}' at left, title '{title}', saving state '{savingState}' ({header == "Present"}); selecting title opens Rename/Location/Document information ({request.SelectingTitleOpensRenameLocationDocumentInfo}); Rename focuses editable name ({request.RenameFocusesEditableName}); Enter applies valid name ({enterApplies}) as effective title '{effectiveTitle}'; Escape retains previous name ({request.EscapeRetainsPreviousName}); active variant '{variant}' is a separately selectable label beside title ({request.ActiveVariantSeparatelySelectableBesideTitle && !string.IsNullOrWhiteSpace(variant)}); collaborators/sharing/primary Present sit right ({request.CollaboratorsSharingPrimaryPresentOnRight}); renaming retains identity/references ({request.RenamingRetainsIdentityAndReferences}); opening title/sharing preserves selected slide '{request.SelectedSlideId}', objects [{string.Join(", ", objects)}] and draft '{request.RecoverableTextDraft}' ({request.OpeningTitleOrSharingPreservesSlideObjectsDraft && !string.IsNullOrWhiteSpace(request.SelectedSlideId)}). Menu row: slide-rail toggle with '{toggleIcon}' icon first ({toggleFirst}), followed by [{string.Join(", ", labels)}] matching File/Edit/Insert/Slide/Arrange/View/Help ({labelsMatch}); each label opens anchored menu below ({request.EachLabelOpensAnchoredMenuBelow}); arrows traverse entries ({request.ArrowKeysTraverseEntries}); Right enters submenu/Left returns/Escape closes innermost ({request.RightEntersSubmenuLeftReturns && request.EscapeClosesInnermostMenu}); outside click closes without invoking highlighted item ({request.ClickingOutsideClosesWithoutInvokingHighlighted}); focus-dependent menus show target scope '{scope}' ({request.MenuShowsTargetScopeWhenFocusDependent && !string.IsNullOrWhiteSpace(scope)}); disabled entries stay labelled with reason '{reason}' ({request.DisabledEntriesLabelledWithReason && !string.IsNullOrWhiteSpace(reason)}).",
            DateTimeOffset.UtcNow));
    }
}
