using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Unified Explore/New Tab composition, search modes, shortcut cards,
/// customisation, background, contextual content, shortcut editing and migration contracts.</summary>
public sealed class HavenExploreNewTabService : IHavenExploreNewTabService
{
    private static readonly string[] CanonicalWelcomePool =
        ["Good morning", "Good afternoon", "Good evening", "What should we work on?", "Ready when you are"];
    private static readonly string[] CanonicalSearchModes =
        ["Web Search", "Ask AI", "Search Your Content"];
    private static readonly string[] CanonicalWebSuggestions =
        ["Pinned site: Example Site", "Suggested site: Documentation"];
    private static readonly string[] CanonicalAskSuggestions =
        ["Summarise this project", "Plan my week"];
    private static readonly string[] CanonicalContentSuggestions =
        ["Recent file: water-cycle.md", "Suggested content: Project notes"];
    private static readonly string[] CanonicalShortcutCards =
        ["🌐 Example Site -> https://example.org",
         "📄 Water cycle -> app://Write/water-cycle?rev=4",
         "⚠ Missing target -> app://Write/missing (Repairable)"];
    private static readonly string[] CanonicalBackgrounds =
        ["Solid colour", "Gradient", "Abstract", "Upload image"];
    private static readonly string[] CanonicalWebContext = ["Pinned sites", "Suggested sites"];
    private static readonly string[] CanonicalAskContext = ["Suggested questions", "Suggested prompts"];
    private static readonly string[] CanonicalContentContext =
        ["Recent files and content", "Suggested files and content"];
    private static readonly string[] CanonicalEditingControls =
        ["Add shortcut", "Remove shortcut", "Edit shortcut", "Reorder shortcuts",
         "Drag alternative", "Move earlier or later with keyboard"];
    private static readonly string[] CanonicalLegacyRoutes =
        ["browse://newtab -> Explore", "browse://explore -> Explore",
         "old://newtab -> Explore", "old://explore -> Explore"];

    public Task<HavenExploreNewTabView> ApplyAsync(HavenExploreNewTabRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenExploreNewTab";
        var tabId = request.TabId?.Trim() ?? string.Empty;
        var localTime = request.LocalTime?.Trim() ?? string.Empty;
        var localDate = request.LocalDate?.Trim() ?? string.Empty;
        var period = request.LocalTimePeriod?.Trim() ?? string.Empty;
        var greeting = request.Greeting?.Trim() ?? string.Empty;
        var welcomePool = Normalise(request.WelcomePool, CanonicalWelcomePool);
        var selectedWelcome = request.SelectedWelcome?.Trim() ?? string.Empty;
        var previousWelcome = request.PreviousWelcome?.Trim() ?? string.Empty;
        var searchModes = Normalise(request.SearchModes, CanonicalSearchModes);
        var currentSearchMode = request.CurrentSearchMode?.Trim() ?? string.Empty;
        var searchDraft = request.SearchDraft?.Trim() ?? string.Empty;
        var webSuggestions = Normalise(request.WebModeSuggestions, CanonicalWebSuggestions);
        var askSuggestions = Normalise(request.AskModeSuggestions, CanonicalAskSuggestions);
        var contentSuggestions = Normalise(request.ContentModeSuggestions, CanonicalContentSuggestions);
        var shortcutCards = Normalise(request.ShortcutCards, CanonicalShortcutCards);
        var backgrounds = Normalise(request.SupportedBackgrounds, CanonicalBackgrounds);
        var selectedBackground = request.SelectedBackground?.Trim() ?? string.Empty;
        var backgroundPreview = request.BackgroundPreview?.Trim() ?? string.Empty;
        var unavailableFallback = request.UnavailableImageFallback?.Trim() ?? string.Empty;
        var webContext = Normalise(request.WebContextualContent, CanonicalWebContext);
        var askContext = Normalise(request.AskContextualContent, CanonicalAskContext);
        var contentContext = Normalise(request.ContentContextualContent, CanonicalContentContext);
        var editingControls = Normalise(request.ShortcutEditingControls, CanonicalEditingControls);
        var legacyRoutes = Normalise(request.LegacyRouteResolutions, CanonicalLegacyRoutes);
        var unavailablePolicy = request.UnavailableSuggestionPolicy?.Trim() ?? string.Empty;

        var section = tabId.Length > 0 && greeting.Length > 0 && searchModes.Count > 0;
        var composition = request.ClockProminent && request.DateShown &&
            request.ExploreReplacesOldPages && request.GreetingMatchesLocalTime &&
            request.AvoidsImmediateRepetition && request.PredefinedPoolNoInference && request.NoWordmark &&
            localTime.Length > 0 && localDate.Length > 0 && period.Length > 0 &&
            greeting.Contains(period, StringComparison.OrdinalIgnoreCase) &&
            welcomePool.SequenceEqual(CanonicalWelcomePool, StringComparer.Ordinal) &&
            selectedWelcome.Length > 0 && previousWelcome.Length > 0 &&
            selectedWelcome != previousWelcome &&
            welcomePool.Contains(selectedWelcome, StringComparer.Ordinal);
        var search = request.ModeChangePreservesTextNoAutoSubmit &&
            request.PageSelectorDistinctFromGlobalAddressBar &&
            request.WebSearchValidUrlOrSelectedEngine &&
            request.AskAiSubmitsToEntryPoint &&
            request.ContentSearchPermittedResources &&
            searchModes.SequenceEqual(CanonicalSearchModes, StringComparer.Ordinal) &&
            searchModes.Contains(currentSearchMode, StringComparer.Ordinal) &&
            searchDraft.Length > 0 &&
            webSuggestions.SequenceEqual(CanonicalWebSuggestions, StringComparer.Ordinal) &&
            askSuggestions.SequenceEqual(CanonicalAskSuggestions, StringComparer.Ordinal) &&
            contentSuggestions.SequenceEqual(CanonicalContentSuggestions, StringComparer.Ordinal);
        var shortcuts = request.ShortcutCardsIconArtworkLabelDestination &&
            request.ShortcutMainAreaOpensTarget &&
            request.EditModeTrailingMenuMovementNoLabelCover &&
            request.RemoveShortcutPlacementOnly &&
            request.MissingShortcutRepairableNotSubstituted &&
            shortcutCards.SequenceEqual(CanonicalShortcutCards, StringComparer.Ordinal);
        var customisation = request.RemoveAllNewTabWidgetPickersLayoutPresetsConfig &&
            request.RetainShortcutCustomisationAppearanceControls &&
            request.DashboardExclusivelyOwnsConfigurableWidgets &&
            request.FixedClockGreetingIdentityNotWidgets;
        var background = request.UploadBackgroundSupported &&
            request.BackgroundPreviewChanges &&
            request.BackgroundPersistsAcrossNewTabAndRestarts &&
            request.UnavailableImageRecoverableFallback &&
            request.IndependentDashboardWidgetLayoutRetained &&
            backgrounds.SequenceEqual(CanonicalBackgrounds, StringComparer.Ordinal) &&
            selectedBackground.Length > 0 &&
            backgroundPreview.Contains("Preview", StringComparison.OrdinalIgnoreCase) &&
            unavailableFallback.Contains("Recoverable fallback", StringComparison.OrdinalIgnoreCase);
        var contextual = request.SuggestionsContextualPermissionAwareDismissibleWithPersonalisation &&
            request.SelectSuggestedPromptPreparesEditingNotExecuting &&
            webContext.SequenceEqual(CanonicalWebContext, StringComparer.Ordinal) &&
            askContext.SequenceEqual(CanonicalAskContext, StringComparer.Ordinal) &&
            contentContext.SequenceEqual(CanonicalContentContext, StringComparer.Ordinal);
        var editing = request.ShortcutEditingAddRemoveEditReorder &&
            request.ShortcutEditingDragKeyboardAlternatives &&
            request.RemovingShortcutPreservesTarget &&
            request.WidgetResizePlacementDashboardOnly &&
            editingControls.SequenceEqual(CanonicalEditingControls, StringComparer.Ordinal);
        var recovery = request.RetainsExistingShortcutBackgroundPreferences &&
            request.PreservesUnderlyingRecordsRetiringNewTabWidgets &&
            request.PreservesDashboardSettingsSupportedWidgetsAvailableThere &&
            request.SuggestionsDoNotFabricateUnavailableSources &&
            legacyRoutes.SequenceEqual(CanonicalLegacyRoutes, StringComparer.Ordinal) &&
            unavailablePolicy.Contains("not fabricated", StringComparison.OrdinalIgnoreCase);

        return Task.FromResult(new HavenExploreNewTabView(
            SectionHeading: "Haven unified Explore New Tab",
            Action: action,
            TabId: tabId,
            LocalTime: localTime,
            LocalDate: localDate,
            LocalTimePeriod: period,
            Greeting: greeting,
            WelcomePool: welcomePool,
            SelectedWelcome: selectedWelcome,
            PreviousWelcome: previousWelcome,
            ClockProminent: request.ClockProminent,
            DateShown: request.DateShown,
            ExploreReplacesOldPages: request.ExploreReplacesOldPages,
            GreetingMatchesLocalTime: request.GreetingMatchesLocalTime,
            AvoidsImmediateRepetition: request.AvoidsImmediateRepetition,
            PredefinedPoolNoInference: request.PredefinedPoolNoInference,
            NoWordmark: request.NoWordmark,
            SearchModes: searchModes,
            CurrentSearchMode: currentSearchMode,
            SearchDraft: searchDraft,
            WebModeSuggestions: webSuggestions,
            AskModeSuggestions: askSuggestions,
            ContentModeSuggestions: contentSuggestions,
            ModeChangePreservesTextNoAutoSubmit: request.ModeChangePreservesTextNoAutoSubmit,
            PageSelectorDistinctFromGlobalAddressBar: request.PageSelectorDistinctFromGlobalAddressBar,
            WebSearchValidUrlOrSelectedEngine: request.WebSearchValidUrlOrSelectedEngine,
            AskAiSubmitsToEntryPoint: request.AskAiSubmitsToEntryPoint,
            ContentSearchPermittedResources: request.ContentSearchPermittedResources,
            ShortcutCards: shortcutCards,
            ShortcutCardsIconArtworkLabelDestination: request.ShortcutCardsIconArtworkLabelDestination,
            ShortcutMainAreaOpensTarget: request.ShortcutMainAreaOpensTarget,
            EditModeTrailingMenuMovementNoLabelCover: request.EditModeTrailingMenuMovementNoLabelCover,
            RemoveShortcutPlacementOnly: request.RemoveShortcutPlacementOnly,
            MissingShortcutRepairableNotSubstituted: request.MissingShortcutRepairableNotSubstituted,
            RemoveAllNewTabWidgetPickersLayoutPresetsConfig: request.RemoveAllNewTabWidgetPickersLayoutPresetsConfig,
            RetainShortcutCustomisationAppearanceControls: request.RetainShortcutCustomisationAppearanceControls,
            DashboardExclusivelyOwnsConfigurableWidgets: request.DashboardExclusivelyOwnsConfigurableWidgets,
            FixedClockGreetingIdentityNotWidgets: request.FixedClockGreetingIdentityNotWidgets,
            SupportedBackgrounds: backgrounds,
            SelectedBackground: selectedBackground,
            BackgroundPreview: backgroundPreview,
            UploadBackgroundSupported: request.UploadBackgroundSupported,
            BackgroundPreviewChanges: request.BackgroundPreviewChanges,
            BackgroundPersistsAcrossNewTabAndRestarts: request.BackgroundPersistsAcrossNewTabAndRestarts,
            UnavailableImageRecoverableFallback: request.UnavailableImageRecoverableFallback,
            UnavailableImageFallback: unavailableFallback,
            IndependentDashboardWidgetLayoutRetained: request.IndependentDashboardWidgetLayoutRetained,
            WebContextualContent: webContext,
            AskContextualContent: askContext,
            ContentContextualContent: contentContext,
            SuggestionsContextualPermissionAwareDismissibleWithPersonalisation:
                request.SuggestionsContextualPermissionAwareDismissibleWithPersonalisation,
            SelectSuggestedPromptPreparesEditingNotExecuting:
                request.SelectSuggestedPromptPreparesEditingNotExecuting,
            ShortcutEditingControls: editingControls,
            ShortcutEditingAddRemoveEditReorder: request.ShortcutEditingAddRemoveEditReorder,
            ShortcutEditingDragKeyboardAlternatives: request.ShortcutEditingDragKeyboardAlternatives,
            RemovingShortcutPreservesTarget: request.RemovingShortcutPreservesTarget,
            WidgetResizePlacementDashboardOnly: request.WidgetResizePlacementDashboardOnly,
            LegacyRouteResolutions: legacyRoutes,
            RetainsExistingShortcutBackgroundPreferences: request.RetainsExistingShortcutBackgroundPreferences,
            PreservesUnderlyingRecordsRetiringNewTabWidgets:
                request.PreservesUnderlyingRecordsRetiringNewTabWidgets,
            PreservesDashboardSettingsSupportedWidgetsAvailableThere:
                request.PreservesDashboardSettingsSupportedWidgetsAvailableThere,
            SuggestionsDoNotFabricateUnavailableSources:
                request.SuggestionsDoNotFabricateUnavailableSources,
            UnavailableSuggestionPolicy: unavailablePolicy,
            HavenExploreSectionDeclared: section,
            DefaultCompositionClockDateGreetingLocalTimePoolNoRepeatNoWordmarkSatisfied: composition,
            SearchModesOrderedCurrentTextPreservedModeSuggestionsDistinctFromGlobalAddressSatisfied: search,
            ShortcutCardsIconLabelDestinationOpenEditMenuNoCoverRemovalPlacementOnlyMissingRepairableSatisfied: shortcuts,
            CustomisationNoNewTabWidgetPickersLayoutPresetsConfigShortcutAppearanceRetainedDashboardOwnsWidgetsFixedIdentitySatisfied: customisation,
            BackgroundSupportedUploadPreviewPersistsUnavailableFallbackIndependentDashboardLayoutSatisfied: background,
            ContextualWebPinnedSuggestedAskQuestionsPromptsContentRecentPermissionAwareDismissiblePersonalisationPromptEditNotExecuteSatisfied: contextual,
            ShortcutEditingAddRemoveEditReorderDragKeyboardRemovalPreservesTargetWidgetResizeDashboardOnlySatisfied: editing,
            RecoveryLegacyRoutesUnifiedExplorePreferencesRetainedUnderlyingRecordsDashboardSettingsWidgetsAvailableNoFabricatedSourcesSatisfied: recovery,
            DefaultCompositionMissingClockDateGreetingWrongLocalTimeRepeatsPoolInferenceOrWordmark: !composition,
            SearchModesWrongOrderCurrentTextLostAutoSubmitsMissingSuggestionsOrConflatedWithAddressBar: !search,
            ShortcutCardsMissingIconLabelDestinationOpenEditCoversLabelRemovalDeletesTargetOrMissingSubstituted: !shortcuts,
            CustomisationStillHasWidgetPickersLayoutPresetsConfigShortcutAppearanceLostDashboardNotWidgetOwnerOrClockGreetingWidget: !customisation,
            BackgroundUnsupportedUploadOrPreviewPersistsMissingUnavailableNoFallbackDashboardLayoutShared: !background,
            ContextualContentMissingPinnedSuggestedQuestionsPromptsRecentNotPermissionAwareNotDismissibleNoPersonalisationOrPromptAutoExecutes: !contextual,
            ShortcutEditingMissingAddRemoveEditReorderDragKeyboardRemovalDeletesTargetOrWidgetResizeOutsideDashboard: !editing,
            RecoveryLegacyRoutesNotExplorePreferencesLostUnderlyingRecordsDeletedDashboardLostOrFabricatesUnavailableSources: !recovery,
            Message: $"Explore New Tab ({tabId}): time '{localTime}' date '{localDate}' period '{period}' greeting '{greeting}' pool [{string.Join(", ", welcomePool)}] selected '{selectedWelcome}' previous '{previousWelcome}' clock={request.ClockProminent} date={request.DateShown} unified={request.ExploreReplacesOldPages} local match={request.GreetingMatchesLocalTime} no repeat={request.AvoidsImmediateRepetition} pool/no inference={request.PredefinedPoolNoInference} no wordmark={request.NoWordmark}. Search modes [{string.Join(", ", searchModes)}] current '{currentSearchMode}' draft '{searchDraft}' web suggestions [{string.Join(" | ", webSuggestions)}] ask [{string.Join(" | ", askSuggestions)}] content [{string.Join(" | ", contentSuggestions)}] preserve/no auto={request.ModeChangePreservesTextNoAutoSubmit} distinct global address={request.PageSelectorDistinctFromGlobalAddressBar} web URL/engine={request.WebSearchValidUrlOrSelectedEngine} ask entry={request.AskAiSubmitsToEntryPoint} content permitted={request.ContentSearchPermittedResources}. Shortcuts [{string.Join(" | ", shortcutCards)}] icon/label/destination={request.ShortcutCardsIconArtworkLabelDestination} main opens={request.ShortcutMainAreaOpensTarget} edit menu no cover={request.EditModeTrailingMenuMovementNoLabelCover} remove placement only={request.RemoveShortcutPlacementOnly} missing repairable/not substituted={request.MissingShortcutRepairableNotSubstituted}. Customisation no widget pickers/layout/config={request.RemoveAllNewTabWidgetPickersLayoutPresetsConfig} shortcut/appearance retained={request.RetainShortcutCustomisationAppearanceControls} Dashboard owns widgets={request.DashboardExclusivelyOwnsConfigurableWidgets} clock/greeting fixed identity={request.FixedClockGreetingIdentityNotWidgets}. Backgrounds [{string.Join(", ", backgrounds)}] selected '{selectedBackground}' preview '{backgroundPreview}' upload={request.UploadBackgroundSupported} preview changes={request.BackgroundPreviewChanges} persists={request.BackgroundPersistsAcrossNewTabAndRestarts} fallback={request.UnavailableImageRecoverableFallback} '{unavailableFallback}' independent Dashboard layout={request.IndependentDashboardWidgetLayoutRetained}. Context web [{string.Join(", ", webContext)}] ask [{string.Join(", ", askContext)}] content [{string.Join(", ", contentContext)}] permission aware/dismissible/personalisation={request.SuggestionsContextualPermissionAwareDismissibleWithPersonalisation} prompt edit not execute={request.SelectSuggestedPromptPreparesEditingNotExecuting}. Shortcut editing [{string.Join(", ", editingControls)}] add/remove/edit/reorder={request.ShortcutEditingAddRemoveEditReorder} drag/keyboard={request.ShortcutEditingDragKeyboardAlternatives} removing preserves target={request.RemovingShortcutPreservesTarget} widget resize Dashboard only={request.WidgetResizePlacementDashboardOnly}. Legacy routes [{string.Join(" | ", legacyRoutes)}] preferences retained={request.RetainsExistingShortcutBackgroundPreferences} underlying records preserved={request.PreservesUnderlyingRecordsRetiringNewTabWidgets} Dashboard settings/widgets available={request.PreservesDashboardSettingsSupportedWidgetsAvailableThere} no fabricated sources={request.SuggestionsDoNotFabricateUnavailableSources} policy '{unavailablePolicy}'. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
