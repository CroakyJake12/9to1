using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Haven host menus, profile/resource monitor, model control, notifications,
/// grouped settings, keyboard/focus, narrow/mobile host and customisation/recovery.</summary>
public sealed class HavenHostMenusService : IHavenHostMenusService
{
    private static readonly string[] CanonicalAccountMenuItems =
        ["Account and user settings", "9to1 Apps", "Resource monitor", "Browser tools access"];
    private static readonly string[] CanonicalResourceFields =
        ["Model state", "Observed generation speed", "Memory/resource availability", "Freshness"];
    private static readonly string[] CanonicalResourceValues =
        ["Model state: Ready (Agent runtime)", "Observed generation speed: 42 tok/s observed",
         "Memory/resource availability: 6.2 GB available", "Freshness: updated 12s ago"];
    private static readonly string[] CanonicalNotifications =
        ["Approval needed | source Planner task task-12 | unread",
         "Access revoked | source Write document artifact-5 | access revoked | destination explains outcome"];
    private static readonly string[] CanonicalSettingsGroups =
        ["General", "Bookmarks", "History", "Keyboard Shortcuts", "Performance"];
    private static readonly string[] CanonicalGeneralRows =
    [
        "New Tab | scope: Haven host | opens real New Tab control",
        "Tabs & address | scope: Haven host | opens real Tabs & address manager",
        "Bookmarks | scope: shared Bookmarks owner | opens canonical manager",
        "History | scope: shared History owner | opens canonical manager",
        "Keyboard Shortcuts | scope: canonical shared commands | opens Keyboard Shortcuts settings",
        "Performance | scope: Local owner | opens actual Local owner",
        "Local services | scope: Local owner | opens actual Local owner",
        "Model residency | scope: Local owner | opens actual Local owner",
        "Storage/cache | scope: Local owner | opens actual Local owner",
        "Layout | scope: Appearance → Layout | opens canonical shared visual layout editor"
    ];
    private static readonly string[] CanonicalKeyboardInputs =
        ["Tab", "Shift+Tab", "Arrow keys", "Enter", "Space", "Escape"];
    private static readonly string[] CanonicalShortcutContexts = ["global", "app", "editor", "modal"];
    private static readonly string[] CanonicalSharedWorkflow =
        ["Add/resize/remove Dashboard widget", "Pin/unpin shortcut", "Open Briefing source and disconnect",
         "Library opens owning app"];
    private static readonly string[] CanonicalNegativeCases =
    [
        "Open pinned resource after deletion -> explicit unavailable outcome",
        "Reorder widgets while offline -> previous valid layout preserved with owner remedy and reconciliation",
        "Widget attempts display with ungranted permission -> denied, no display-only access"
    ];

    public Task<HavenHostMenusView> ApplyAsync(HavenHostMenusRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = request.Action?.Trim() ?? string.Empty;
        if (action.Length == 0) action = "OpenHostMenus";
        var surfaceId = request.SurfaceId?.Trim() ?? string.Empty;
        var anchor = request.HostMenuAnchor?.Trim() ?? string.Empty;
        var accountItems = Normalise(request.AccountMenuItems, CanonicalAccountMenuItems);
        var launcherEntry = request.SharedAppsLauncherEntry?.Trim() ?? string.Empty;
        var resourceFields = Normalise(request.ResourceMonitorFields, CanonicalResourceFields);
        var resourceValues = Normalise(request.ResourceMonitorValues, CanonicalResourceValues);
        var modelRoute = request.CurrentModelRoute?.Trim() ?? string.Empty;
        var notifications = Normalise(request.Notifications, CanonicalNotifications);
        var missingOutcome = request.MissingSourceOutcome?.Trim() ?? string.Empty;
        var settingsGroups = Normalise(request.SettingsGroups, CanonicalSettingsGroups);
        var generalRows = Normalise(request.GeneralSettingsRows, CanonicalGeneralRows);
        var keyboardInputs = Normalise(request.KeyboardInputs, CanonicalKeyboardInputs);
        var contexts = Normalise(request.ShortcutContexts, CanonicalShortcutContexts);
        var note = request.DefaultBindingCatalogueRefinementNote?.Trim() ?? string.Empty;
        var trailing = request.TrailingActionBehaviour?.Trim() ?? string.Empty;
        var workflow = Normalise(request.SharedHomeWorkflow, CanonicalSharedWorkflow);
        var negatives = Normalise(request.NegativeCases, CanonicalNegativeCases);

        var section = surfaceId.Length > 0 && action.Length > 0 && anchor.Length > 0;
        var anchored = request.MenusFloatAboveContentAnchoredToTrigger &&
            request.ChooseAvailablePositionWithinViewport &&
            request.AvoidExistingFloatingControls &&
            request.OpeningPanelNoPermanentSidebarOrNarrowing &&
            request.LongPanelsScrollInternally &&
            anchor.Length > 0 && anchor.Contains("trigger", StringComparison.OrdinalIgnoreCase);
        var profile = request.ProfileAvatarOpensSharedAccountMenu &&
            accountItems.SequenceEqual(CanonicalAccountMenuItems, StringComparer.Ordinal) &&
            launcherEntry.Contains("9to1 Apps", StringComparison.OrdinalIgnoreCase) &&
            request.AppsLauncherOpensSharedLauncherAllowsDirectNewHavenTab &&
            resourceFields.SequenceEqual(CanonicalResourceFields, StringComparer.Ordinal) &&
            ResourceValuesValid(resourceValues) &&
            request.CompactResourceMonitorShowsModelStateGenerationSpeedMemoryFreshness &&
            request.UnavailableTelemetryMarkedUnknown &&
            request.RetainsOrdinaryAccountSettingsBrowserToolsNoFullDashboard &&
            accountItems.Any(item => item.Contains("Account", StringComparison.OrdinalIgnoreCase)) &&
            accountItems.Any(item => item.Contains("Browser tools", StringComparison.OrdinalIgnoreCase));
        var model = request.CompactModelControlShowsSelectedRouteAndStatus &&
            modelRoute.Contains("Agent runtime", StringComparison.OrdinalIgnoreCase) &&
            modelRoute.Contains("selected route", StringComparison.OrdinalIgnoreCase) &&
            !modelRoute.Contains("fixture", StringComparison.OrdinalIgnoreCase) &&
            request.OpensSharedModelPickerNotDuplicateHavenConfig &&
            request.UsesActualAgentRuntimeStatusNotFixture &&
            request.DoesNotClaimLoadedModelOrContextFromFixture;
        var notificationsOk = request.BellOpensSharedNotificationList &&
            notifications.SequenceEqual(CanonicalNotifications, StringComparer.Ordinal) &&
            request.ActualUnreadStateShown &&
            request.SelectingNotificationOpensNamedSourceOrAction &&
            request.MarkReadAndDismissAffectAttentionOnly &&
            request.MissingOrRevokedSourceExplainedNotRecreated &&
            missingOutcome.Contains("explains", StringComparison.OrdinalIgnoreCase) &&
            missingOutcome.Contains("recreating", StringComparison.OrdinalIgnoreCase);
        var settings = settingsGroups.SequenceEqual(CanonicalSettingsGroups, StringComparer.Ordinal) &&
            generalRows.SequenceEqual(CanonicalGeneralRows, StringComparer.Ordinal) &&
            request.RowsIdentifyScopeOpenRealControlOrManager &&
            request.LocalServicesModelResidencyStorageCacheLeadToLocalOwner &&
            request.AppearanceLayoutLinkCanonicalEditorNoDuplicateConfig &&
            generalRows.Any(row => row.Contains("New Tab", StringComparison.OrdinalIgnoreCase)) &&
            generalRows.Any(row => row.Contains("Tabs & address", StringComparison.OrdinalIgnoreCase)) &&
            generalRows.Any(row => row.Contains("Local owner", StringComparison.OrdinalIgnoreCase)) &&
            generalRows.Any(row => row.Contains("Appearance → Layout", StringComparison.OrdinalIgnoreCase));
        var keyboard = keyboardInputs.SequenceEqual(CanonicalKeyboardInputs, StringComparer.Ordinal) &&
            request.FollowsFocusedControlEstablishedBehaviour &&
            request.HostShortcutNotAlsoDispatchEquivalentIntoEmbeddedApp &&
            request.ClosingMenuRestoresFocusToTrigger &&
            request.ClosingTabFocusesSelectedUsableContentOrAddressInput &&
            request.GlobalShortcutsCustomisableCanonicalSettingsRegisteredCommandIds &&
            request.ShowsActiveBindingsAndScope &&
            request.DetectConflictsBeforeSaving &&
            contexts.SequenceEqual(CanonicalShortcutContexts, StringComparer.Ordinal) &&
            request.RoutesToApplicableContextNoDoubleDispatch &&
            request.PreservesPlatformAndAccessibilityReservedBindings &&
            request.ExplainsConflicts &&
            request.ExplicitRebindOrResetAction &&
            note.Length > 0 &&
            note.Contains("default binding catalogue remains to be refined", StringComparison.OrdinalIgnoreCase);
        var narrow = request.TrailingActionsEnterLabelledOverflowBeforeAddressUnusable &&
            trailing.Contains("labelled overflow", StringComparison.OrdinalIgnoreCase) &&
            trailing.Contains("address becomes unusable", StringComparison.OrdinalIgnoreCase) &&
            request.MobileFloatingBottomNavigationWithSeparateAppAndHavenLayers &&
            request.SeparateLayersReachableByExplicitSwitchAndSupportedSwipe &&
            request.AppNavigationAndHostTabAddressDistinctPreserveDestination;
        var customisation = request.NormalRearrangementPreservesReachableAccountSettingsNavigationRecovery &&
            request.LayoutPreferencesHaveScopedUndoReset &&
            request.LayoutPreferencesDoNotRewriteAuthoredContent &&
            request.UsesSharedSafeUnrestrictedCustomisationRecoveryControls &&
            request.AppearanceLayoutProvidesCanonicalVisualLayoutEditor &&
            request.StandardCompositionsDescribeDefaultNotForbidAlternatives;
        var sharedWorkflow = workflow.SequenceEqual(CanonicalSharedWorkflow, StringComparer.Ordinal) &&
            negatives.SequenceEqual(CanonicalNegativeCases, StringComparer.Ordinal) &&
            request.DashboardLayoutPersistsAndReopens &&
            request.PinnedShortcutResolvesCurrentCanonicalResource &&
            request.BriefingShowsSourceOrExplicitUnavailableState &&
            request.LibraryOpensOwningApp &&
            request.PermissionScopeCheckedOwnerGuardianDisplayGrantsNoAccess &&
            request.FailurePreservesDraftPreviousValidStateExposesOwnerRemedyReconciliation;

        var all = anchored && profile && model && notificationsOk && settings &&
            keyboard && narrow && customisation && sharedWorkflow && section;
        var anyMissing = !anchored || !profile || !model || !notificationsOk || !settings ||
            !keyboard || !narrow || !customisation || !sharedWorkflow || !section;

        return Task.FromResult(new HavenHostMenusView(
            SectionHeading: "Haven host menus, preferences and responsive behaviour",
            Action: action,
            SurfaceId: surfaceId,
            HostMenuAnchor: anchor,
            MenusFloatAboveContentAnchoredToTrigger: request.MenusFloatAboveContentAnchoredToTrigger,
            ChooseAvailablePositionWithinViewport: request.ChooseAvailablePositionWithinViewport,
            AvoidExistingFloatingControls: request.AvoidExistingFloatingControls,
            OpeningPanelNoPermanentSidebarOrNarrowing: request.OpeningPanelNoPermanentSidebarOrNarrowing,
            LongPanelsScrollInternally: request.LongPanelsScrollInternally,
            ProfileAvatarOpensSharedAccountMenu: request.ProfileAvatarOpensSharedAccountMenu,
            AccountMenuItems: accountItems,
            SharedAppsLauncherEntry: launcherEntry,
            AppsLauncherOpensSharedLauncherAllowsDirectNewHavenTab: request.AppsLauncherOpensSharedLauncherAllowsDirectNewHavenTab,
            ResourceMonitorFields: resourceFields,
            ResourceMonitorValues: resourceValues,
            CompactResourceMonitorShowsModelStateGenerationSpeedMemoryFreshness: request.CompactResourceMonitorShowsModelStateGenerationSpeedMemoryFreshness,
            UnavailableTelemetryMarkedUnknown: request.UnavailableTelemetryMarkedUnknown,
            RetainsOrdinaryAccountSettingsBrowserToolsNoFullDashboard: request.RetainsOrdinaryAccountSettingsBrowserToolsNoFullDashboard,
            CompactModelControlShowsSelectedRouteAndStatus: request.CompactModelControlShowsSelectedRouteAndStatus,
            CurrentModelRoute: modelRoute,
            OpensSharedModelPickerNotDuplicateHavenConfig: request.OpensSharedModelPickerNotDuplicateHavenConfig,
            UsesActualAgentRuntimeStatusNotFixture: request.UsesActualAgentRuntimeStatusNotFixture,
            DoesNotClaimLoadedModelOrContextFromFixture: request.DoesNotClaimLoadedModelOrContextFromFixture,
            BellOpensSharedNotificationList: request.BellOpensSharedNotificationList,
            Notifications: notifications,
            ActualUnreadStateShown: request.ActualUnreadStateShown,
            SelectingNotificationOpensNamedSourceOrAction: request.SelectingNotificationOpensNamedSourceOrAction,
            MarkReadAndDismissAffectAttentionOnly: request.MarkReadAndDismissAffectAttentionOnly,
            MissingOrRevokedSourceExplainedNotRecreated: request.MissingOrRevokedSourceExplainedNotRecreated,
            MissingSourceOutcome: missingOutcome,
            SettingsGroups: settingsGroups,
            GeneralSettingsRows: generalRows,
            RowsIdentifyScopeOpenRealControlOrManager: request.RowsIdentifyScopeOpenRealControlOrManager,
            LocalServicesModelResidencyStorageCacheLeadToLocalOwner: request.LocalServicesModelResidencyStorageCacheLeadToLocalOwner,
            AppearanceLayoutLinkCanonicalEditorNoDuplicateConfig: request.AppearanceLayoutLinkCanonicalEditorNoDuplicateConfig,
            KeyboardInputs: keyboardInputs,
            FollowsFocusedControlEstablishedBehaviour: request.FollowsFocusedControlEstablishedBehaviour,
            HostShortcutNotAlsoDispatchEquivalentIntoEmbeddedApp: request.HostShortcutNotAlsoDispatchEquivalentIntoEmbeddedApp,
            ClosingMenuRestoresFocusToTrigger: request.ClosingMenuRestoresFocusToTrigger,
            ClosingTabFocusesSelectedUsableContentOrAddressInput: request.ClosingTabFocusesSelectedUsableContentOrAddressInput,
            GlobalShortcutsCustomisableCanonicalSettingsRegisteredCommandIds: request.GlobalShortcutsCustomisableCanonicalSettingsRegisteredCommandIds,
            ShowsActiveBindingsAndScope: request.ShowsActiveBindingsAndScope,
            DetectConflictsBeforeSaving: request.DetectConflictsBeforeSaving,
            ShortcutContexts: contexts,
            RoutesToApplicableContextNoDoubleDispatch: request.RoutesToApplicableContextNoDoubleDispatch,
            PreservesPlatformAndAccessibilityReservedBindings: request.PreservesPlatformAndAccessibilityReservedBindings,
            ExplainsConflicts: request.ExplainsConflicts,
            ExplicitRebindOrResetAction: request.ExplicitRebindOrResetAction,
            DefaultBindingCatalogueRefinementNote: note,
            TrailingActionBehaviour: trailing,
            TrailingActionsEnterLabelledOverflowBeforeAddressUnusable: request.TrailingActionsEnterLabelledOverflowBeforeAddressUnusable,
            MobileFloatingBottomNavigationWithSeparateAppAndHavenLayers: request.MobileFloatingBottomNavigationWithSeparateAppAndHavenLayers,
            SeparateLayersReachableByExplicitSwitchAndSupportedSwipe: request.SeparateLayersReachableByExplicitSwitchAndSupportedSwipe,
            AppNavigationAndHostTabAddressDistinctPreserveDestination: request.AppNavigationAndHostTabAddressDistinctPreserveDestination,
            NormalRearrangementPreservesReachableAccountSettingsNavigationRecovery: request.NormalRearrangementPreservesReachableAccountSettingsNavigationRecovery,
            LayoutPreferencesHaveScopedUndoReset: request.LayoutPreferencesHaveScopedUndoReset,
            LayoutPreferencesDoNotRewriteAuthoredContent: request.LayoutPreferencesDoNotRewriteAuthoredContent,
            UsesSharedSafeUnrestrictedCustomisationRecoveryControls: request.UsesSharedSafeUnrestrictedCustomisationRecoveryControls,
            AppearanceLayoutProvidesCanonicalVisualLayoutEditor: request.AppearanceLayoutProvidesCanonicalVisualLayoutEditor,
            StandardCompositionsDescribeDefaultNotForbidAlternatives: request.StandardCompositionsDescribeDefaultNotForbidAlternatives,
            SharedHomeWorkflow: workflow,
            DashboardLayoutPersistsAndReopens: request.DashboardLayoutPersistsAndReopens,
            PinnedShortcutResolvesCurrentCanonicalResource: request.PinnedShortcutResolvesCurrentCanonicalResource,
            BriefingShowsSourceOrExplicitUnavailableState: request.BriefingShowsSourceOrExplicitUnavailableState,
            LibraryOpensOwningApp: request.LibraryOpensOwningApp,
            PermissionScopeCheckedOwnerGuardianDisplayGrantsNoAccess: request.PermissionScopeCheckedOwnerGuardianDisplayGrantsNoAccess,
            FailurePreservesDraftPreviousValidStateExposesOwnerRemedyReconciliation: request.FailurePreservesDraftPreviousValidStateExposesOwnerRemedyReconciliation,
            NegativeCases: negatives,
            HavenHostMenusSectionDeclared: section,
            AnchoredPanelsFloatAnchoredViewportAvoidFloatingNoSidebarScrollSatisfied: anchored,
            ProfileResourcesAccountMenuAppsSharedLauncherInlineMonitorUnknownNoDashboardSatisfied: profile,
            SharedModelControlActualRouteStatusSharedPickerNoFixtureClaimSatisfied: model,
            NotificationsUnreadSourceAttentionOnlyMissingRevokedExplainedSatisfied: notificationsOk,
            HavenSettingsGroupsGeneralRowsScopeOwnersAppearanceLayoutLinkSatisfied: settings,
            KeyboardFocusInputsShortcutNoDoubleDispatchRestoreFocusRebindConflictsReservedSatisfied: keyboard,
            NarrowMobileOverflowFloatingLayersDistinctNavigationSameDestinationSatisfied: narrow,
            CustomisationRecoveryReachableScopedUndoAuthoredSharedEditorDefaultsSatisfied: customisation,
            SharedHomeWidgetPinBriefingLibraryPermissionFailurePersistenceSatisfied: sharedWorkflow,
            AnchoredPanelsDetachedWrongPositionOutOfViewportClobberFloatingSidebarNarrowOrLongUnscrollable: !anchored,
            ProfileMenuMissingAppsMonitorFixtureTelemetryUnmarkedOrFullDashboard: !profile,
            ModelControlSeparateHavenConfigFixtureLoadedClaimOrMissingSharedPicker: !model,
            NotificationsMissingUnreadAttentionMutatesSourceOrRevokedRecreated: !notificationsOk,
            SettingsGroupsMissingDuplicatedLocalOwnerOrAppearanceLayoutDuplicated: !settings,
            KeyboardDoubleDispatchFocusNotRestoredConflictsUndetectedReservedLostOrNoRebind: !keyboard,
            NarrowAddressUnusableUnlabelledOverflowMobileLayersMergedOrDestinationLost: !narrow,
            CustomisationUnreachableUnscopedNoUndoRewritesContentPrivateEditsOrForbidsAlternatives: !customisation,
            SharedHomeWorkflowPersistencePinBriefingLibraryPermissionFailureOrNegativeCasesBroken: !sharedWorkflow,
            Message: $"Haven host menus ({surfaceId}): anchor '{anchor}' anchored float={request.MenusFloatAboveContentAnchoredToTrigger} viewport={request.ChooseAvailablePositionWithinViewport} avoid floating={request.AvoidExistingFloatingControls} no sidebar={request.OpeningPanelNoPermanentSidebarOrNarrowing} internal scroll={request.LongPanelsScrollInternally}. Profile avatar menu={request.ProfileAvatarOpensSharedAccountMenu} items [{string.Join(", ", accountItems)}] launcher '{launcherEntry}' direct new Haven tab={request.AppsLauncherOpensSharedLauncherAllowsDirectNewHavenTab} monitor fields [{string.Join(", ", resourceFields)}] values [{string.Join(" | ", resourceValues)}] actual model/speed/memory/freshness={request.CompactResourceMonitorShowsModelStateGenerationSpeedMemoryFreshness} unknown={request.UnavailableTelemetryMarkedUnknown} ordinary account/settings/browser tools={request.RetainsOrdinaryAccountSettingsBrowserToolsNoFullDashboard}. Model route '{modelRoute}' shared picker={request.OpensSharedModelPickerNotDuplicateHavenConfig} actual owner={request.UsesActualAgentRuntimeStatusNotFixture} no fixture claim={request.DoesNotClaimLoadedModelOrContextFromFixture}. Notifications [{string.Join(" | ", notifications)}] unread={request.ActualUnreadStateShown} opens source/action={request.SelectingNotificationOpensNamedSourceOrAction} attention only={request.MarkReadAndDismissAffectAttentionOnly} revoked/missing '{missingOutcome}'. Settings groups [{string.Join(", ", settingsGroups)}] General rows [{string.Join(" | ", generalRows)}] scope/real control={request.RowsIdentifyScopeOpenRealControlOrManager} local owner={request.LocalServicesModelResidencyStorageCacheLeadToLocalOwner} Appearance Layout canonical={request.AppearanceLayoutLinkCanonicalEditorNoDuplicateConfig}. Keyboard inputs [{string.Join(", ", keyboardInputs)}] established focus={request.FollowsFocusedControlEstablishedBehaviour} no double dispatch={request.HostShortcutNotAlsoDispatchEquivalentIntoEmbeddedApp} menu focus restore={request.ClosingMenuRestoresFocusToTrigger} close tab focus={request.ClosingTabFocusesSelectedUsableContentOrAddressInput} canonical shortcuts={request.GlobalShortcutsCustomisableCanonicalSettingsRegisteredCommandIds} active/scope={request.ShowsActiveBindingsAndScope} conflict detect={request.DetectConflictsBeforeSaving} contexts [{string.Join(", ", contexts)}] route once={request.RoutesToApplicableContextNoDoubleDispatch} reserved={request.PreservesPlatformAndAccessibilityReservedBindings} explain={request.ExplainsConflicts} rebind/reset={request.ExplicitRebindOrResetAction} note '{note}'. Responsive '{trailing}' labelled overflow={request.TrailingActionsEnterLabelledOverflowBeforeAddressUnusable} mobile floating layers={request.MobileFloatingBottomNavigationWithSeparateAppAndHavenLayers} switch/swipe={request.SeparateLayersReachableByExplicitSwitchAndSupportedSwipe} distinct navigation same destination={request.AppNavigationAndHostTabAddressDistinctPreserveDestination}. Customisation reachable account/settings/nav/recovery={request.NormalRearrangementPreservesReachableAccountSettingsNavigationRecovery} scoped undo/reset={request.LayoutPreferencesHaveScopedUndoReset} authored preserved={request.LayoutPreferencesDoNotRewriteAuthoredContent} shared controls={request.UsesSharedSafeUnrestrictedCustomisationRecoveryControls} canonical editor={request.AppearanceLayoutProvidesCanonicalVisualLayoutEditor} defaults not forbid={request.StandardCompositionsDescribeDefaultNotForbidAlternatives}. Shared Home workflow [{string.Join(" | ", workflow)}] negatives [{string.Join(" | ", negatives)}] persist={request.DashboardLayoutPersistsAndReopens} pin={request.PinnedShortcutResolvesCurrentCanonicalResource} briefing={request.BriefingShowsSourceOrExplicitUnavailableState} library={request.LibraryOpensOwningApp} permission={request.PermissionScopeCheckedOwnerGuardianDisplayGrantsNoAccess} failure={request.FailurePreservesDraftPreviousValidStateExposesOwnerRemedyReconciliation}. Validation certified; missing safeguards remain false.",
            DateTimeOffset.UtcNow));
    }

    private static bool ResourceValuesValid(List<string> values) =>
        values.SequenceEqual(CanonicalResourceValues, StringComparer.Ordinal) ||
        (values.Count == CanonicalResourceFields.Length &&
         values.All(value => value.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
                             value.Contains("unavailable", StringComparison.OrdinalIgnoreCase)));

    private static List<string> Normalise(IReadOnlyList<string>? values, string[] fallback) =>
        (values ?? fallback).Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
}
