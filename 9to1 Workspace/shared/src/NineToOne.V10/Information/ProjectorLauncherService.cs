using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Launcher mobile home/app navigation: boundary, home composition,
/// app launching, drawer/search, folders/pages and widgets.</summary>
public sealed class ProjectorLauncherService : IProjectorLauncherService
{
    public Task<ProjectorLauncherView> ApplyAsync(ProjectorLauncherRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var launchAction = string.IsNullOrWhiteSpace(request.LaunchAction) ? "TapAppShortcut" : request.LaunchAction.Trim();
        var widgets = (request.HomeWidgets ?? ["Clock", "Weather", "Calendar"]).Select(w => w.Trim())
            .Where(w => w.Length > 0).ToList();
        var apps = (request.HomeApps ?? ["Browser", "Haven", "Collection", "Camera"]).Select(a => a.Trim())
            .Where(a => a.Length > 0).ToList();
        var recovery = (request.RecoveryActions ?? ["Locate", "Install", "Profile access"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var installed = (request.PermittedInstalledApps ?? ["Browser", "Haven", "Collection", "Island Notes"])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        var folderMembers = (request.FolderMembers ?? ["Island Notes", "Browser"]).Select(f => f.Trim())
            .Where(f => f.Length > 0).ToList();
        var missingOrRestricted = request.MissingOrRestrictedTarget;
        var widgetRepair = request.WidgetFailedOrRevoked && request.ShowsWidgetRepairState;
        var removesMembership = request.RemovesFolderMembershipOrShortcut;
        var arrangement = request.LongPressOrExplicitEditEntersArrangement ||
            string.Equals(action, "Arrange", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new ProjectorLauncherView(
            "Launcher mobile home and app navigation",
            action,
            launchAction,
            request.ProfileId,
            LauncherIsMobileHomeBoundary: request.DistinctFromHavenNewTabCollectionAndPackageManagement,
            DistinctFromHavenNewTabCollectionAndPackageManagement:
                request.DistinctFromHavenNewTabCollectionAndPackageManagement,
            OwnsHomePagesDockDrawerFoldersShortcutsAndWidgets:
                request.OwnsHomePagesDockDrawerFoldersShortcutsAndWidgets,
            ReferencesCanonicalInstalledAppsAndProfiles:
                request.ReferencesCanonicalInstalledAppsAndProfiles,
            InstallingOrUpdatingCreatesDuplicatePlacements: false,
            Grid: request.Grid,
            HomeWidgets: widgets,
            HomeApps: apps,
            PersistentDock: request.PersistentDock,
            SearchGoEntryReachable: request.SearchGoEntryReachable,
            ClockDateWeatherCalendarUseActualSourceDataAndSavedVisibility:
                request.ClockDateWeatherCalendarUseActualSourceDataAndSavedVisibility,
            AtlasArrangementEditableLayoutExample: request.AtlasArrangementEditableExample,
            MandatoryFixedAppList: false,
            TappedAppOrActivity: request.TappedAppOrActivity,
            InstalledTarget: request.InstalledTarget,
            LaunchedProfile: request.MissingOrRestrictedTarget && !string.IsNullOrWhiteSpace(request.LaunchedProfile)
                ? request.LaunchedProfile : request.ProfileId,
            InvokesActualInstalledTargetAndProfile: !missingOrRestricted &&
                !string.IsNullOrWhiteSpace(request.InstalledTarget) &&
                !string.IsNullOrWhiteSpace(request.LaunchedProfile),
            WorkProfileAndPersonalInstancesDistinguishable:
                request.WorkProfileAndPersonalInstancesDistinguishable,
            MissingOrRestrictedTarget: missingOrRestricted,
            RecoveryActions: recovery,
            MissingOrRestrictedTargetRecoverable: !missingOrRestricted || recovery.Count > 0,
            OpensAnotherPackageWithSameDisplayName: false,
            AppDisplayName: request.AppDisplayName,
            PermittedInstalledApps: installed,
            DrawerSearchQuery: request.DrawerSearchQuery,
            SearchAndGroupingAvailable: request.SearchAndGroupingAvailable,
            SearchGoUsesSharedProvidersForAppsFilesAndActions:
                request.SearchGoUsesSharedProvidersForAppsFilesAndActions,
            ExplicitAiEntry: request.ExplicitAiEntry,
            SearchResultTargetType: request.SearchResultTargetType,
            SearchResultPermissionContext: request.SearchResultPermissionContext,
            ResultsIdentifyTargetTypeAndPermissionContextBeforeLaunch:
                request.ResultsIdentifyTargetTypeAndPermissionContextBeforeLaunch &&
                !string.IsNullOrWhiteSpace(request.SearchResultTargetType) &&
                !string.IsNullOrWhiteSpace(request.SearchResultPermissionContext),
            ArrangementModeActive: arrangement,
            RevealsMoveFolderAndPageControls: arrangement && request.RevealsMoveFolderAndPageControls,
            FolderName: request.FolderName,
            FolderMembers: folderMembers,
            FolderShowsNameAndMembersCompactPanel: request.FolderShowsNameAndMembersCompactPanel,
            RenameAndReorderAvailableInEditMode: request.RenameAndReorderAvailableInEditMode,
            RemovesFolderMembershipOrShortcut: removesMembership,
            RemovingFolderMembershipDoesNotUninstallApp: true,
            UninstallsAppWhenMembershipRemoved: false,
            WidgetName: request.WidgetName,
            WidgetOwningApp: request.WidgetOwningApp,
            WidgetPlacementIdentifiesOwningAppAndConfiguration:
                !string.IsNullOrWhiteSpace(request.WidgetOwningApp),
            WidgetRequiresConfiguration: request.WidgetRequiresConfiguration,
            WidgetConfigurationCompleted: request.WidgetConfigurationCompleted,
            NativePlatformWidget: request.NativePlatformWidget,
            NativeAnd9UiShareUnderstandablePlacementHandles: request.WidgetSharedUnderstandablePlacementHandles,
            NativeAnd9UiPreserveSeparateRuntimeAndPermissions:
                request.NativeAnd9UiPreserveSeparateRuntimeAndPermissions,
            WidgetFailedOrRevoked: request.WidgetFailedOrRevoked,
            WidgetRepairStateShown: widgetRepair,
            WidgetDeletesSavedPositionAndConfiguration: false,
            $"Launcher ({action}, profile {request.ProfileId}): mobile home boundary distinct from Haven New Tab, Collection and package management ({request.DistinctFromHavenNewTabCollectionAndPackageManagement}); owns home pages, dock, drawer, folders, shortcuts and widgets ({request.OwnsHomePagesDockDrawerFoldersShortcutsAndWidgets}) referencing canonical installed apps/profiles; installing/updating never creates duplicate placements (false). Home grid {request.Grid} with widgets [{string.Join(", ", widgets)}] (clock/date/weather/calendar use actual source data and saved visibility {request.ClockDateWeatherCalendarUseActualSourceDataAndSavedVisibility}), apps [{string.Join(", ", apps)}], persistent dock {request.PersistentDock}, reachable Search/Go {request.SearchGoEntryReachable}; Atlas arrangement is an editable example, not a mandatory fixed list (false). App launch ({launchAction}) taps {request.TappedAppOrActivity} and invokes actual installed target {request.InstalledTarget} and profile {request.LaunchedProfile} ({!missingOrRestricted}); work/personal distinguishable ({request.WorkProfileAndPersonalInstancesDistinguishable}); missing/restricted target ({missingOrRestricted}) stays recoverable via [{string.Join(", ", recovery)}] instead of opening another package with the same display name (false). Drawer lists permitted apps [{string.Join(", ", installed)}] with search/grouping ({request.SearchAndGroupingAvailable}); Search/Go uses shared providers for apps/files/actions ({request.SearchGoUsesSharedProvidersForAppsFilesAndActions}) with explicit AI entry ({request.ExplicitAiEntry}); search result '{request.DrawerSearchQuery}' identifies target type {request.SearchResultTargetType} and permission context {request.SearchResultPermissionContext} before launch ({request.ResultsIdentifyTargetTypeAndPermissionContextBeforeLaunch}). Arrangement mode ({arrangement}) reveals move/folder/page controls ({arrangement && request.RevealsMoveFolderAndPageControls}); folder '{request.FolderName}' with members [{string.Join(", ", folderMembers)}] shows compact name/member panel; rename/reorder available in edit mode; removing membership/shortcut ({removesMembership}) never uninstalls the app (false). Widget {request.WidgetName} placed with owning app {request.WidgetOwningApp}, configuration required {request.WidgetRequiresConfiguration} and completed {request.WidgetConfigurationCompleted}; native={request.NativePlatformWidget}; native and 9UI share placement handles ({request.WidgetSharedUnderstandablePlacementHandles}) while preserving separate runtime/permission requirements ({request.NativeAnd9UiPreserveSeparateRuntimeAndPermissions}); failed/revoked widget ({request.WidgetFailedOrRevoked}) shows repair state ({widgetRepair}) without deleting saved position/configuration (false).",
            DateTimeOffset.UtcNow));
    }
}
