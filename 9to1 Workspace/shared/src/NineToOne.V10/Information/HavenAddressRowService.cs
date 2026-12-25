using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven address-row composition, modes, location, history, load,
/// document and bookmark contracts.</summary>
public sealed class HavenAddressRowService : IHavenAddressRowService
{
    private static readonly string[] CanonicalLeading = ["Back", "Forward", "Reload"];
    private static readonly string[] CanonicalTrailing = ["Document tools", "Compact shared model control", "Notifications", "Account/profile avatar"];
    private static readonly string[] CanonicalModes = ["🧭 Explore", "🌐 Web", "📁 Files", "✨ Ask"];
    private static readonly string[] CanonicalExplore =
        ["I want to build a game -> Games", "YouTube -> https://youtube.com", "Explore Games hub (disambiguation)"];
    private static readonly string[] CanonicalWeb = ["History: youtube.com", "Bookmark: YouTube", "Search suggestions: youtube"];
    private static readonly string[] CanonicalShortcuts = ["Ctrl+L focuses address bar", "Alt+1 Explore", "Alt+2 Web", "Alt+3 Files", "Alt+4 Ask", "Escape dismisses suggestions"];
    private static readonly string[] CanonicalSaveStates = ["Saving", "Saved", "Local changes", "Sync pending", "Save failed"];
    private static readonly string[] CanonicalSecondary = ["Share", "Export", "Properties"];

    public Task<HavenAddressRowView> ApplyAsync(HavenAddressRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenAddressRow";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var leading = Normalise(request.LeadingControls, CanonicalLeading);
        var fieldShape = request.AddressFieldShape?.Trim() ?? string.Empty;
        var trailing = Normalise(request.TrailingGroup, CanonicalTrailing);
        var modes = Normalise(request.AddressModes, CanonicalModes);
        var currentMode = request.CurrentMode?.Trim() ?? string.Empty;
        var typed = request.TypedText?.Trim() ?? string.Empty;
        var explore = Normalise(request.ExploreSuggestions, CanonicalExplore);
        var exploreDest = request.ExploreResolvedDestination?.Trim() ?? string.Empty;
        var webAddress = request.WebAddress?.Trim() ?? string.Empty;
        var webSuggestions = Normalise(request.WebSuggestions, CanonicalWeb);
        var askDest = request.AskDestination?.Trim() ?? string.Empty;
        var defaultMode = request.DefaultMode?.Trim() ?? string.Empty;
        var modePref = request.ModePreference?.Trim() ?? string.Empty;
        var shortcuts = Normalise(request.Shortcuts, CanonicalShortcuts);
        var locationCommitted = request.LocationCommitted?.Trim() ?? string.Empty;
        var locationDraft = request.LocationDraft?.Trim() ?? string.Empty;
        var backgroundUpdate = request.BackgroundViewUpdate?.Trim() ?? string.Empty;
        var enter = request.EnterBehavior?.Trim() ?? string.Empty;
        var escape = request.EscapeBehavior?.Trim() ?? string.Empty;
        var failed = request.FailedResolution?.Trim() ?? string.Empty;
        var back = request.BackAvailability?.Trim() ?? string.Empty;
        var forward = request.ForwardAvailability?.Trim() ?? string.Empty;
        var tabSwitch = request.TabSwitchResult?.Trim() ?? string.Empty;
        var historyMove = request.HistoryMovementResult?.Trim() ?? string.Empty;
        var reloadState = request.ReloadState?.Trim() ?? string.Empty;
        var cancelLoad = request.CancelLoadResult?.Trim() ?? string.Empty;
        var engineFailure = request.EngineFailureMessage?.Trim() ?? string.Empty;
        var httpError = request.HttpError?.Trim() ?? string.Empty;
        var docTitle = request.DocumentTabTitle?.Trim() ?? string.Empty;
        var saveState = request.SaveState?.Trim() ?? string.Empty;
        var saveStates = Normalise(request.SaveStates, CanonicalSaveStates);
        var primary = request.PrimaryDocumentAction?.Trim() ?? string.Empty;
        var tools = request.SecondaryToolsDisclosure?.Trim() ?? string.Empty;
        var secondary = Normalise(request.SecondaryActions, CanonicalSecondary);
        var bookmarkDest = request.BookmarkDestination?.Trim() ?? string.Empty;
        var bookmarkRecord = request.BookmarkRecord?.Trim() ?? string.Empty;
        var bookmarkTitle = request.BookmarkTitle?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && leading.Count > 0 && modes.Count > 0;
        var composition = request.CompositionLeadingAddressCentreTrailingNoObscuring &&
            leading.SequenceEqual(CanonicalLeading, StringComparer.Ordinal) &&
            fieldShape.Contains("Rounded", StringComparison.OrdinalIgnoreCase) &&
            fieldShape.Contains("centre", StringComparison.OrdinalIgnoreCase) &&
            trailing.SequenceEqual(CanonicalTrailing, StringComparer.Ordinal);
        var modeOk = request.ModesOrderedLabelledCurrentMarked &&
            request.ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit &&
            request.ExploreFirstTimeDefaultConfigureableOrLastUsed &&
            request.ExploreSearchesEcosystemResolvesNaturalLanguageDeterministicPreferenceAmbiguousAiDisambiguation &&
            request.WebDirectOrSelectedEngineSearchWithHistoryBookmarkSearchSuggestions &&
            request.FilesSearchesPermittedLocalCloudProjectNativeWithInfoPreviewContextualActions &&
            request.AskSubmitsThroughAgentEntryPointNotOnModeSwitchHavenNotAi &&
            modes.SequenceEqual(CanonicalModes, StringComparer.Ordinal) &&
            (modes.Contains(currentMode, StringComparer.Ordinal) ||
             modes.Any(mode => mode.EndsWith(" " + currentMode, StringComparison.Ordinal))) &&
            typed.Length > 0 && explore.Count > 0 && exploreDest.Length > 0 &&
            webAddress.Length > 0 && webSuggestions.Count > 0 && askDest.Length > 0 &&
            defaultMode.Length > 0 && modePref.Length > 0 &&
            shortcuts.SequenceEqual(CanonicalShortcuts, StringComparer.Ordinal);
        var location = request.LocationFocusEditableClearOutline &&
            !request.BackgroundViewUpdateOverwritesDraft &&
            request.FailedResolutionKeepsEditableTextWithSpecificReason &&
            locationCommitted.Length > 0 && locationDraft.Length > 0 &&
            locationDraft != locationCommitted && backgroundUpdate.Length > 0 &&
            enter.Contains("Resolve and submit", StringComparison.OrdinalIgnoreCase) &&
            escape.Contains("Restore committed", StringComparison.OrdinalIgnoreCase) &&
            failed.Length > 0 &&
            (failed.Contains("Missing", StringComparison.OrdinalIgnoreCase) ||
             failed.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
             failed.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
             failed.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        var history = request.PerTabHistoryAvailabilityAndAddressReplacedOnSwitch &&
            request.HistoryMovementRestoresContextWithoutRepeatingAction &&
            back.Length > 0 && forward.Length > 0 && tabSwitch.Length > 0 &&
            historyMove.Length > 0 &&
            historyMove.Contains("without repeating", StringComparison.OrdinalIgnoreCase);
        var load = request.ReloadCircularArrowBecomesStopDuringLoad &&
            request.CancellingStopsLoadAndRetainsContentOrDestination &&
            request.EngineFailureAndHttpErrorDistinctMessagesAndRecovery &&
            reloadState.Length > 0 && cancelLoad.Length > 0 &&
            engineFailure.Length > 0 && httpError.Length > 0 &&
            engineFailure.Contains("Engine failure", StringComparison.OrdinalIgnoreCase) &&
            httpError.Contains("HTTP/site error", StringComparison.OrdinalIgnoreCase) &&
            reloadState.Contains("Circular arrow", StringComparison.OrdinalIgnoreCase) &&
            reloadState.Contains("stop", StringComparison.OrdinalIgnoreCase) &&
            engineFailure != httpError;
        var document = request.SaveStateFromOwner && !request.CloudSyncDelayReplacesLocalSaveTruth &&
            docTitle.Length > 0 && saveStates.SequenceEqual(CanonicalSaveStates, StringComparer.Ordinal) &&
            saveStates.Contains(saveState, StringComparer.Ordinal);
        var actions = request.OpeningToolsPreservesDocumentAndSelectionContext &&
            request.BoardsSidebarFileIdentityAndActionsRetainedWithoutDuplicateHostControls &&
            primary.Length > 0 && tools.Contains("Tools", StringComparison.OrdinalIgnoreCase) &&
            secondary.Count > 0;
        var bookmark = request.BookmarkReflectsExactDestinationAndUsesSharedRecord &&
            request.BookmarkTitleChangeDoesNotRetargetByMatchingName &&
            bookmarkDest.Length > 0 && bookmarkRecord.Contains("Shared", StringComparison.OrdinalIgnoreCase) &&
            bookmarkTitle.Length > 0;

        return Task.FromResult(new HavenAddressRowView(
            SectionHeading: "Haven address row and browser controls",
            Action: action,
            TabId: tabId,
            LeadingControls: leading,
            AddressFieldShape: fieldShape,
            TrailingGroup: trailing,
            CompositionLeadingAddressCentreTrailingNoObscuring: composition,
            AddressModes: modes,
            CurrentMode: currentMode,
            TypedText: typed,
            ExploreSuggestions: explore,
            ExploreResolvedDestination: exploreDest,
            WebAddress: webAddress,
            WebSuggestions: webSuggestions,
            AskDestination: askDest,
            DefaultMode: defaultMode,
            ModePreference: modePref,
            Shortcuts: shortcuts,
            ModesOrderedLabelledCurrentMarked: request.ModesOrderedLabelledCurrentMarked,
            ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit:
                request.ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit,
            ExploreFirstTimeDefaultConfigureableOrLastUsed:
                request.ExploreFirstTimeDefaultConfigureableOrLastUsed,
            ExploreSearchesEcosystemResolvesNaturalLanguageDeterministicPreferenceAmbiguousAiDisambiguation:
                request.ExploreSearchesEcosystemResolvesNaturalLanguageDeterministicPreferenceAmbiguousAiDisambiguation,
            WebDirectOrSelectedEngineSearchWithHistoryBookmarkSearchSuggestions:
                request.WebDirectOrSelectedEngineSearchWithHistoryBookmarkSearchSuggestions,
            FilesSearchesPermittedLocalCloudProjectNativeWithInfoPreviewContextualActions:
                request.FilesSearchesPermittedLocalCloudProjectNativeWithInfoPreviewContextualActions,
            AskSubmitsThroughAgentEntryPointNotOnModeSwitchHavenNotAi:
                request.AskSubmitsThroughAgentEntryPointNotOnModeSwitchHavenNotAi,
            LocationFocusEditableClearOutline: request.LocationFocusEditableClearOutline,
            LocationCommitted: locationCommitted,
            LocationDraft: locationDraft,
            BackgroundViewUpdate: backgroundUpdate,
            BackgroundViewUpdateOverwritesDraft: request.BackgroundViewUpdateOverwritesDraft,
            EnterBehavior: enter,
            EscapeBehavior: escape,
            FailedResolution: failed,
            FailedResolutionKeepsEditableTextWithSpecificReason:
                request.FailedResolutionKeepsEditableTextWithSpecificReason,
            BackAvailability: back,
            ForwardAvailability: forward,
            TabSwitchResult: tabSwitch,
            HistoryMovementResult: historyMove,
            PerTabHistoryAvailabilityAndAddressReplacedOnSwitch:
                request.PerTabHistoryAvailabilityAndAddressReplacedOnSwitch,
            HistoryMovementRestoresContextWithoutRepeatingAction:
                request.HistoryMovementRestoresContextWithoutRepeatingAction,
            ReloadState: reloadState,
            CancelLoadResult: cancelLoad,
            EngineFailureMessage: engineFailure,
            HttpError: httpError,
            ReloadCircularArrowBecomesStopDuringLoad:
                request.ReloadCircularArrowBecomesStopDuringLoad,
            CancellingStopsLoadAndRetainsContentOrDestination:
                request.CancellingStopsLoadAndRetainsContentOrDestination,
            EngineFailureAndHttpErrorDistinctMessagesAndRecovery:
                request.EngineFailureAndHttpErrorDistinctMessagesAndRecovery,
            DocumentTabTitle: docTitle,
            SaveState: saveState,
            SaveStates: saveStates,
            SaveStateFromOwner: request.SaveStateFromOwner,
            CloudSyncDelayReplacesLocalSaveTruth: request.CloudSyncDelayReplacesLocalSaveTruth,
            PrimaryDocumentAction: primary,
            SecondaryToolsDisclosure: tools,
            SecondaryActions: secondary,
            OpeningToolsPreservesDocumentAndSelectionContext:
                request.OpeningToolsPreservesDocumentAndSelectionContext,
            BoardsSidebarFileIdentityAndActionsRetainedWithoutDuplicateHostControls:
                request.BoardsSidebarFileIdentityAndActionsRetainedWithoutDuplicateHostControls,
            BookmarkDestination: bookmarkDest,
            BookmarkSaved: request.BookmarkSaved,
            BookmarkRecord: bookmarkRecord,
            BookmarkTitle: bookmarkTitle,
            BookmarkReflectsExactDestinationAndUsesSharedRecord:
                request.BookmarkReflectsExactDestinationAndUsesSharedRecord,
            BookmarkTitleChangeDoesNotRetargetByMatchingName:
                request.BookmarkTitleChangeDoesNotRetargetByMatchingName,
            HavenAddressSectionDeclared: section,
            AddressCompositionLeadingBackForwardReloadCentreFieldTrailingGroupSatisfied: composition,
            AddressModesOrderedMarkedSwitchPreservesTextExploreWebFilesAskSemanticsShortcutsSatisfied: modeOk,
            LocationFocusDraftBackgroundNonOverwriteEnterEscapeFailedResolutionSpecificReasonSatisfied: location,
            PerTabHistoryBackForwardAvailabilityTabSwitchContextRestoreNoBusinessActionRepeatSatisfied: history,
            ReloadLoadingStopCancelRetainsEngineVsHttpDistinctSatisfied: load,
            DocumentTitleOwnerSaveStatesTruthCloudDelayNotReplacingSatisfied: document,
            DocumentActionsPrimaryReachableToolsDisclosurePreservesContextBoardsRetainedNoDuplicatesSatisfied: actions,
            BookmarkReflectsExactDestinationSharedRecordNativeRouteTitleChangeNoRetargetSatisfied: bookmark,
            CompositionMissingLeadingCentreTrailingOrObscuresAddressPage: !composition,
            ModesOrderWrongUnmarkedModeSwitchNavigatesOrSubmitsExploreFirstDefaultBrokenSemanticsMissingShortcutsMissingHavenMisnamedAi: !modeOk,
            LocationFocusNoEditDraftOverwrittenEnterEscapeBrokenFailedResolutionLosesTextOrReason: !location,
            PerTabHistoryArrowsWrongTabSwitchKeepsOldHistoryOrRepeatsBusinessAction: !history,
            ReloadNotStopDuringLoadCancelLosesContentEngineAndHttpErrorsConflated: !load,
            DocumentTitleWrongSaveStatesMissingNotOwnerCloudDelayReplacesLocal: !document,
            DocumentPrimaryUnreachableToolsMissingLosesContextDuplicatesBoardsControlsOrSidebarLost: !actions,
            BookmarkStateWrongDifferentStoreNativeRouteLostTitleChangeRetargets: !bookmark,
            Message: $"Haven address row ({tabId} mode '{currentMode}' default '{defaultMode}' preference '{modePref}'): leading [{string.Join(", ", leading)}] field '{fieldShape}' trailing [{string.Join(", ", trailing)}] comp={request.CompositionLeadingAddressCentreTrailingNoObscuring} modes [{string.Join(", ", modes)}] text '{typed}' explore [{string.Join(" | ", explore)}] dest '{exploreDest}' web '{webAddress}' web suggestions [{string.Join(" | ", webSuggestions)}] ask '{askDest}' shortcuts [{string.Join(" | ", shortcuts)}] ordered/marked={request.ModesOrderedLabelledCurrentMarked} switch preserves={request.ModeChangePreservesTypedTextNoImmediateNavigationOrSubmit} default/last={request.ExploreFirstTimeDefaultConfigureableOrLastUsed} explore semantics={request.ExploreSearchesEcosystemResolvesNaturalLanguageDeterministicPreferenceAmbiguousAiDisambiguation} web semantics={request.WebDirectOrSelectedEngineSearchWithHistoryBookmarkSearchSuggestions} files semantics={request.FilesSearchesPermittedLocalCloudProjectNativeWithInfoPreviewContextualActions} ask semantics/host name={request.AskSubmitsThroughAgentEntryPointNotOnModeSwitchHavenNotAi}. Location editable/outline={request.LocationFocusEditableClearOutline} committed '{locationCommitted}' draft '{locationDraft}' background '{backgroundUpdate}' overwrites={request.BackgroundViewUpdateOverwritesDraft} enter '{enter}' escape '{escape}' failed '{failed}' keeps editable/reason={request.FailedResolutionKeepsEditableTextWithSpecificReason}. History back '{back}' forward '{forward}' tab switch '{tabSwitch}' move '{historyMove}' per-tab switch={request.PerTabHistoryAvailabilityAndAddressReplacedOnSwitch} no repeat={request.HistoryMovementRestoresContextWithoutRepeatingAction}. Load state '{reloadState}' cancel '{cancelLoad}' engine '{engineFailure}' http '{httpError}' reload/stop={request.ReloadCircularArrowBecomesStopDuringLoad} cancel keeps={request.CancellingStopsLoadAndRetainsContentOrDestination} distinct={request.EngineFailureAndHttpErrorDistinctMessagesAndRecovery}. Document title '{docTitle}' save state '{saveState}' states [{string.Join(", ", saveStates)}] owner={request.SaveStateFromOwner} cloud replaces local={request.CloudSyncDelayReplacesLocalSaveTruth} primary '{primary}' tools '{tools}' secondary [{string.Join(", ", secondary)}] preserves context={request.OpeningToolsPreservesDocumentAndSelectionContext} Boards sideways retained={request.BoardsSidebarFileIdentityAndActionsRetainedWithoutDuplicateHostControls}. Bookmark dest '{bookmarkDest}' saved={request.BookmarkSaved} record '{bookmarkRecord}' title '{bookmarkTitle}' exact/shared={request.BookmarkReflectsExactDestinationAndUsesSharedRecord} no retarget={request.BookmarkTitleChangeDoesNotRetargetByMatchingName}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
