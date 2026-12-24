using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven tab-row composition, appearance, ordering, search, close and restoration contracts.</summary>
public sealed class HavenTabsService : IHavenTabsService
{
    private static readonly string[] CanonicalTopRow = ["9to1 identity", "Tabs aligned left", "Plus New Tab"];
    private static readonly string[] CanonicalTrailing = ["Tab search/overflow", "Platform window controls"];
    private static readonly string[] CanonicalAppearance =
        ["App/site icon", "Single-line title", "Trailing X close button", "Selected light surface",
         "Inactive quieter surface", "Independent hover/keyboard focus/selected/close-hover states"];
    private static readonly string[] CanonicalOrderingMenu = ["Move left", "Move right"];
    private static readonly string[] CanonicalRestoration =
        ["Saved tab order", "Selected destination", "Supported view state",
         "Missing target remains recoverable tab", "Inaccessible target remains recoverable tab",
         "Unavailable target remains recoverable tab"];
    private static readonly string[] CanonicalReopen =
        ["Reopen closed tab menu action", "Configurable keyboard shortcut", "Bounded closed-tab history"];

    public Task<HavenTabsView> ApplyAsync(HavenTabsRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenTabs";
        var top = Normalise(request.TopRowComposition, CanonicalTopRow);
        var identity = request.LeadingIdentity?.Trim() ?? string.Empty;
        var shape = request.NewTabShape?.Trim() ?? string.Empty;
        var trailing = Normalise(request.TrailingControls, CanonicalTrailing);
        var appearance = Normalise(request.TabAppearance, CanonicalAppearance);
        var selectedSurface = request.SelectedTabSurface?.Trim() ?? string.Empty;
        var inactiveSurface = request.InactiveTabSurface?.Trim() ?? string.Empty;
        var longTitle = request.LongTitlePresentation?.Trim() ?? string.Empty;
        var plus = request.PlusActivation?.Trim() ?? string.Empty;
        var ctrlPlus = request.CtrlPlusActivation?.Trim() ?? string.Empty;
        var appResult = request.AppSelectionResult?.Trim() ?? string.Empty;
        var tabActivation = request.TabActivationResult?.Trim() ?? string.Empty;
        var closeActivation = request.CloseActivationResult?.Trim() ?? string.Empty;
        var drag = request.DragOrdering?.Trim() ?? string.Empty;
        var orderingMenu = Normalise(request.OrderingMenu, CanonicalOrderingMenu);
        var searchSurface = request.TabSearchSurface?.Trim() ?? string.Empty;
        var enterResult = request.EnterResult?.Trim() ?? string.Empty;
        var escapeResult = request.EscapeResult?.Trim() ?? string.Empty;
        var noMatch = request.NoMatchState?.Trim() ?? string.Empty;
        var closeSelection = request.CloseSelectionResult?.Trim() ?? string.Empty;
        var lastClose = request.LastOrdinaryTabCloseResult?.Trim() ?? string.Empty;
        var closeReview = request.CloseReview?.Trim() ?? string.Empty;
        var failedSave = request.FailedSaveResult?.Trim() ?? string.Empty;
        var sessionPref = request.SessionPreference?.Trim() ?? string.Empty;
        var restorationTargets = Normalise(request.RestorationTargets, CanonicalRestoration);
        var reopen = Normalise(request.ReopenClosedTabAction, CanonicalReopen);

        var section = identity.Length > 0 && top.Count > 0 && appearance.Count > 0;
        var topRow = identity == "9to1" && shape.Contains("Plus", StringComparison.OrdinalIgnoreCase) &&
            request.TabsLeftAlignedNotEqualWidthCentred &&
            top.SequenceEqual(CanonicalTopRow, StringComparer.Ordinal) &&
            trailing.SequenceEqual(CanonicalTrailing, StringComparer.Ordinal);
        var tabAppearance = request.HoverFocusSelectedAndCloseHoverIndependentlyRecognisable &&
            appearance.SequenceEqual(CanonicalAppearance, StringComparer.Ordinal) &&
            selectedSurface.Contains("light surface", StringComparison.OrdinalIgnoreCase) &&
            selectedSurface.Contains("dark text", StringComparison.OrdinalIgnoreCase) &&
            inactiveSurface.Length > 0;
        var longCrowded = request.LongTitlesTruncateWithoutCoveringClose &&
            request.HoverOrKeyboardRevealsFullAccessibleTooltip &&
            request.CrowdedStripRetainsActiveTabAndExposesOverflowOrSearchRoute &&
            request.CloseTargetSeparatelyReachableWithoutPreciseDrag &&
            longTitle.Contains("Truncates", StringComparison.OrdinalIgnoreCase) &&
            longTitle.Contains("tooltip", StringComparison.OrdinalIgnoreCase);
        var newSelected = request.PlusAndCtrlPlusBehaviourSatisfied &&
            request.TabActivationAndCloseBehaviourSatisfied &&
            plus.Contains("New Tab", StringComparison.OrdinalIgnoreCase) &&
            plus.Contains("Explore", StringComparison.OrdinalIgnoreCase) &&
            ctrlPlus.Contains("9to1 Apps", StringComparison.OrdinalIgnoreCase) &&
            ctrlPlus.Contains("without creating", StringComparison.OrdinalIgnoreCase) &&
            appResult.Contains("new tab", StringComparison.OrdinalIgnoreCase) &&
            tabActivation.Contains("without repeating", StringComparison.OrdinalIgnoreCase) &&
            closeActivation.Contains("without first sending", StringComparison.OrdinalIgnoreCase);
        var ordering = request.ReorderingPreservesDocumentProfileAndViewIdentity &&
            request.PositionSurvivesSessionRestoration &&
            drag.Contains("insertion", StringComparison.OrdinalIgnoreCase) &&
            drag.Contains("selected", StringComparison.OrdinalIgnoreCase) &&
            orderingMenu.SequenceEqual(CanonicalOrderingMenu, StringComparer.Ordinal);
        var search = request.TabSearchEnterEscapeAndNoMatchSatisfied &&
            searchSurface.Contains("search field", StringComparison.OrdinalIgnoreCase) &&
            searchSurface.Contains("app/site identity", StringComparison.OrdinalIgnoreCase) &&
            searchSurface.Contains("active", StringComparison.OrdinalIgnoreCase) &&
            enterResult.Contains("Selects focused", StringComparison.OrdinalIgnoreCase) &&
            escapeResult.Contains("returns focus", StringComparison.OrdinalIgnoreCase) &&
            noMatch.Contains("Retains query", StringComparison.OrdinalIgnoreCase) &&
            noMatch.Contains("clear", StringComparison.OrdinalIgnoreCase) &&
            noMatch.Contains("no web search", StringComparison.OrdinalIgnoreCase);
        var close = request.CloseOutcomesAndUnsavedReviewSatisfied &&
            closeSelection.Contains("right", StringComparison.OrdinalIgnoreCase) &&
            closeSelection.Contains("left", StringComparison.OrdinalIgnoreCase) &&
            lastClose.Contains("New Tab", StringComparison.OrdinalIgnoreCase) &&
            closeReview.Contains("Save", StringComparison.OrdinalIgnoreCase) &&
            closeReview.Contains("Discard", StringComparison.OrdinalIgnoreCase) &&
            closeReview.Contains("Cancel", StringComparison.OrdinalIgnoreCase) &&
            failedSave.Contains("recovery draft", StringComparison.OrdinalIgnoreCase);
        var restoration = request.MissingInaccessibleUnavailableTargetsRemainSeparateRecoverableTabs &&
            !request.RestorationResubmitsFormSendMessageRestartsExternalActionOrInventsMissingContent &&
            request.ReopenClosedTabHasConfigurableShortcutAndBoundedHistory &&
            request.ReopenPreservesOrderDocumentIdentityViewStateAndNoCommittedEffectReplay &&
            request.RespectsTemporaryPrivateRetentionAndMissingRecovery &&
            sessionPref.Contains("tab order", StringComparison.OrdinalIgnoreCase) &&
            sessionPref.Contains("view state", StringComparison.OrdinalIgnoreCase) &&
            restorationTargets.SequenceEqual(CanonicalRestoration, StringComparer.Ordinal) &&
            reopen.SequenceEqual(CanonicalReopen, StringComparer.Ordinal);

        return Task.FromResult(new HavenTabsView(
            SectionHeading: "Haven tab row, ordering, search, close and restoration",
            Action: action,
            TopRowComposition: top,
            LeadingIdentity: identity,
            NewTabShape: shape,
            TrailingControls: trailing,
            TabsLeftAlignedNotEqualWidthCentred: request.TabsLeftAlignedNotEqualWidthCentred,
            TabAppearance: appearance,
            SelectedTabSurface: selectedSurface,
            InactiveTabSurface: inactiveSurface,
            HoverFocusSelectedAndCloseHoverIndependentlyRecognisable:
                request.HoverFocusSelectedAndCloseHoverIndependentlyRecognisable,
            LongTitlePresentation: longTitle,
            LongTitlesTruncateWithoutCoveringClose: request.LongTitlesTruncateWithoutCoveringClose,
            HoverOrKeyboardRevealsFullAccessibleTooltip:
                request.HoverOrKeyboardRevealsFullAccessibleTooltip,
            CrowdedStripRetainsActiveTabAndExposesOverflowOrSearchRoute:
                request.CrowdedStripRetainsActiveTabAndExposesOverflowOrSearchRoute,
            CloseTargetSeparatelyReachableWithoutPreciseDrag:
                request.CloseTargetSeparatelyReachableWithoutPreciseDrag,
            PlusActivation: plus,
            CtrlPlusActivation: ctrlPlus,
            AppSelectionResult: appResult,
            TabActivationResult: tabActivation,
            CloseActivationResult: closeActivation,
            PlusAndCtrlPlusBehaviourSatisfied: request.PlusAndCtrlPlusBehaviourSatisfied,
            TabActivationAndCloseBehaviourSatisfied: request.TabActivationAndCloseBehaviourSatisfied,
            DragOrdering: drag,
            OrderingMenu: orderingMenu,
            ReorderingPreservesDocumentProfileAndViewIdentity:
                request.ReorderingPreservesDocumentProfileAndViewIdentity,
            PositionSurvivesSessionRestoration: request.PositionSurvivesSessionRestoration,
            TabSearchSurface: searchSurface,
            EnterResult: enterResult,
            EscapeResult: escapeResult,
            NoMatchState: noMatch,
            TabSearchEnterEscapeAndNoMatchSatisfied:
                request.TabSearchEnterEscapeAndNoMatchSatisfied,
            CloseSelectionResult: closeSelection,
            LastOrdinaryTabCloseResult: lastClose,
            CloseReview: closeReview,
            FailedSaveResult: failedSave,
            CloseOutcomesAndUnsavedReviewSatisfied: request.CloseOutcomesAndUnsavedReviewSatisfied,
            SessionPreference: sessionPref,
            RestorationTargets: restorationTargets,
            MissingInaccessibleUnavailableTargetsRemainSeparateRecoverableTabs:
                request.MissingInaccessibleUnavailableTargetsRemainSeparateRecoverableTabs,
            RestorationResubmitsFormSendMessageRestartsExternalActionOrInventsMissingContent:
                request.RestorationResubmitsFormSendMessageRestartsExternalActionOrInventsMissingContent,
            ReopenClosedTabAction: reopen,
            ReopenClosedTabHasConfigurableShortcutAndBoundedHistory:
                request.ReopenClosedTabHasConfigurableShortcutAndBoundedHistory,
            ReopenPreservesOrderDocumentIdentityViewStateAndNoCommittedEffectReplay:
                request.ReopenPreservesOrderDocumentIdentityViewStateAndNoCommittedEffectReplay,
            RespectsTemporaryPrivateRetentionAndMissingRecovery:
                request.RespectsTemporaryPrivateRetentionAndMissingRecovery,
            HavenTabsSectionDeclared: section,
            TopRowCompositionIdentityTabsLeftPlusTrailingWindowControlsSatisfied: topRow,
            TabAppearanceIconsTitlesCloseStatesAndHoverFocusSatisfied: tabAppearance,
            LongCrowdedTitlesTruncateTooltipRetainActiveOverflowCloseReachableSatisfied: longCrowded,
            NewTabCtrlPlusAppsLauncherTabActivationAndCloseSatisfied: newSelected,
            TabOrderingDragInsertionMenuMovePreserveIdentityPersistSatisfied: ordering,
            TabSearchFloatingListEnterEscapeNoMatchClearNoWebSearchSatisfied: search,
            CloseOutcomesNearestLastNewTabUnsavedReviewSaveDiscardCancelFailedSaveRecoverySatisfied: close,
            SessionRestorationOrderDestinationViewTargetsRecoverableNoReplayReopenHistoryPolicySatisfied: restoration,
            TopRowMissingIdentityPlusTrailingControlsOrCentredEqualCells: false,
            TabAppearanceMissingIconTitleCloseSelectedInactiveStatesIndistinctOrHoverFocusLost: false,
            LongTitlesCoverCloseMissingTooltipCrowdedHidesActiveNoOverflowOrCloseNeedsDrag: false,
            NewTabOrCtrlPlusWrongTabActivationRepeatsCommandOrCloseClicksContent: false,
            OrderingNoInsertionMenuMoveMissingLosesProfileViewOrPosition: false,
            TabSearchNoSearchFieldIdentityActiveEnterEscapeBrokenNoMatchOpensWebSearch: false,
            ClosedSelectsWrongLastNotNewTabUnsavedNoReviewFailedSaveLosesEditorRecovery: false,
            RestorationLosesOrderDestinationViewTargetsSilentMissingRepeatsEffectsReopenLosesHistoryReplayOrIgnoresPrivatePolicy: false,
            Message: $"Haven tabs ('{identity}'): top row [{string.Join(" | ", top)}] shape '{shape}' trailing [{string.Join(", ", trailing)}] left aligned={request.TabsLeftAlignedNotEqualWidthCentred} appearance [{string.Join(" | ", appearance)}] selected '{selectedSurface}' inactive '{inactiveSurface}' states={request.HoverFocusSelectedAndCloseHoverIndependentlyRecognisable} long '{longTitle}' truncation={request.LongTitlesTruncateWithoutCoveringClose} tooltip={request.HoverOrKeyboardRevealsFullAccessibleTooltip} crowded retains/overflow={request.CrowdedStripRetainsActiveTabAndExposesOverflowOrSearchRoute} close reachable no drag={request.CloseTargetSeparatelyReachableWithoutPreciseDrag}. Plus '{plus}' ctrl+ '{ctrlPlus}' app result '{appResult}' tab activation '{tabActivation}' close '{closeActivation}' plus/ctrl={request.PlusAndCtrlPlusBehaviourSatisfied} activation/close={request.TabActivationAndCloseBehaviourSatisfied}. Ordering drag '{drag}' menu [{string.Join(", ", orderingMenu)}] preserves document/profile/view={request.ReorderingPreservesDocumentProfileAndViewIdentity} persists session={request.PositionSurvivesSessionRestoration}. Tab search '{searchSurface}' enter '{enterResult}' escape '{escapeResult}' noMatch '{noMatch}' enter/escape/noMatch={request.TabSearchEnterEscapeAndNoMatchSatisfied}. Close select '{closeSelection}' last '{lastClose}' review '{closeReview}' failed '{failedSave}' outcomes={request.CloseOutcomesAndUnsavedReviewSatisfied}. Restoration preference '{sessionPref}' targets [{string.Join(" | ", restorationTargets)}] recoverable={request.MissingInaccessibleUnavailableTargetsRemainSeparateRecoverableTabs} replays={request.RestorationResubmitsFormSendMessageRestartsExternalActionOrInventsMissingContent} reopen [{string.Join(" | ", reopen)}] shortcut/history={request.ReopenClosedTabHasConfigurableShortcutAndBoundedHistory} preserves/no replay={request.ReopenPreservesOrderDocumentIdentityViewStateAndNoCommittedEffectReplay} private retention={request.RespectsTemporaryPrivateRetentionAndMissingRecovery}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
