using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private static readonly string[] PermissionModeNames = Enum.GetNames<PermissionMode>();
    private static readonly string[] LearningModeNames = Enum.GetNames<BackgroundLearningMode>();
    private static readonly string[] ExtensionUpdateModeNames = Enum.GetNames<ExtensionUpdateMode>();

    private readonly TextBox _extSearch;
    private readonly TextBox _extSourceName;
    private readonly TextBox _extSourceUri;
    private readonly TextBox _extConnectedAccount;
    private readonly TextBox _customMcpUrl;
    private readonly TextBox _customMcpName;
    private readonly TextBox _learnMeCorrection;
    private bool _customModalOpen;
    private bool _customIsRepo;
    private bool _customAdvancedOpen;
    private string _connectorFilter = "all";

    private IPrivacyPreferenceStore? _privacyStore;
    private IBackgroundLearningScheduler? _learningScheduler;
    private IKnowledgeLibrary? _knowledgeLibrary;
    private IApiBank? _apiBank;
    private IKnowledgeMaintenanceService? _knowledgeMaintenance;
    private ExtensionManager? _extensionManager;
    private ProviderConnectionsViewModel? _serviceConnections;
    private HavenEventBus? _eventBus;

    private IReadOnlyList<ExtensionSource> _extSources = [];
    private IReadOnlyList<DiscoveredExtensionPackage> _extAvailable = [];
    private IReadOnlyList<InstalledExtensionPackage> _extInstalled = [];
    private IReadOnlyList<DiscoveredExtensionPackage> _extVisibleAvailable = [];
    private IReadOnlyList<InstalledExtensionPackage> _extVisibleInstalled = [];
    private sealed record InstallReview(string Key, DiscoveredExtensionPackage Package, ExtensionPermission Permissions);
    private InstallReview? _installReview;
    private Guid? _extUninstallConfirmId;

    private IReadOnlyList<KnowledgeRecord> _learnMeRecords = [];
    private IReadOnlyList<ApiBankRecord> _apiBankRecords = [];
    private IReadOnlyList<BackgroundLearningTask> _learningTasks = [];
    private Guid? _correctionTarget;
    private bool LearningAvailable => _learningScheduler != null && _knowledgeLibrary != null &&
        _apiBank != null && _knowledgeMaintenance != null;
    private bool _nativeSectionsBusy;
    private bool _nativeSectionsBound;

    private void BindNativeSectionControls()
    {
        if (_nativeSectionsBound) return;
        _nativeSectionsBound = true;

        _bindings.Set("NativePermissionModeLabels", PermissionModeNames);
        _bindings.Set("NativeLearningModeLabels", LearningModeNames);
        _bindings.Set("NativeExtUpdateModeLabels", ExtensionUpdateModeNames);
        _bindings.Set("NativeLearningTaskLabels", Array.Empty<string>());
        _bindings.Set("NativeLearnMeLabels", Array.Empty<string>());
        _bindings.Set("NativeApiBankLabels", Array.Empty<string>());
        _bindings.Set("NativeExtSourceLabels", Array.Empty<string>());
        _bindings.Set("NativeExtAvailableLabels", Array.Empty<string>());
        _bindings.Set("NativeExtInstalledLabels", Array.Empty<string>());
        _bindings.Set("NativeCalendarServices", Array.Empty<object>());
        _bindings.Set("NativeMcpConnections", Array.Empty<object>());
        _bindings.Set("NativeInstalledConnectors", Array.Empty<object>());
        _bindings.Set("NativeAvailableConnectors", Array.Empty<object>());
        _bindings.Set("NativeConnectorFilterChips", Array.Empty<object>());
        _bindings.Set("NativeConnectorsSearchPlaceholder", "Search actions & connectors");
        _bindings.Set("NativeEmptyInstalledTitle", "You haven't connected anything yet");
        _bindings.Set("NativeEmptyInstalledDescription", "Pick a connector below or use + Custom above to add your own.");
        _bindings.Set("HasNativeExtStatus", false);
        _bindings.Set("NativeNoInstalledConnectors", true);
        _bindings.Set("NativeInstalledHeading", "Installed (0)");
        _bindings.Set("NativeDiscoverHeading", "Available");
        _bindings.Set("NativeCustomModalOpen", false);
        _bindings.Set("NativeCustomIsMcp", true);
        _bindings.Set("NativeCustomIsRepo", false);
        _bindings.Set("NativeCustomAdvancedOpen", false);
        _bindings.Set("NativeCustomTitle", "Connect to an MCP server");
        _bindings.Set("NativeCustomAdvancedLabel", "Additional settings ▾");
        _bindings.Set("NativeCustomSubmitLabel", "Connect");
        _bindings.Set("NativePermFilesIndex", 0);
        _bindings.Set("NativePermCommandsIndex", 0);
        _bindings.Set("NativePermBrowserIndex", 0);
        _bindings.Set("NativePermDeviceIndex", 0);
        _bindings.Set("NativeLearningModeIndex", 1);
        _bindings.Set("NativeLearningTaskIndex", -1);
        _bindings.Set("NativeLearnMeIndex", -1);
        _bindings.Set("NativeApiBankIndex", -1);
        _bindings.Set("NativeExtSourceIndex", -1);
        _bindings.Set("NativeExtAvailableIndex", -1);
        _bindings.Set("NativeExtInstalledIndex", -1);
        _bindings.Set("NativeExtUpdateModeIndex", 1);
        _bindings.Set("NativeExtPrivate", false);
        _bindings.Set("NativeAppsCompactPercent", 80d);
        _bindings.Set("NativeAppsCompactLabel", "Compaction threshold: 80% of context window");
        ClearInstallReview();
        _bindings.Set("NativeExtToggleLabel", "Enable / disable");
        _bindings.Set("NativeExtUninstallLabel", "Uninstall");

        _bindings.PropertyChanged += (_, args) =>
        {
            if (!IsAlive || !_active) return;
            switch (args.PropertyName)
            {
                case "NativeAppsCompactPercent":
                    var pct = ReadInt("NativeAppsCompactPercent", 80);
                    _bindings.Set("NativeAppsCompactLabel", $"Compaction threshold: {pct}% of context window");
                    break;
                case "NativeExtAvailableIndex":
                    UpdateSelectedAvailableExtension();
                    break;
                case "NativeExtInstalledIndex":
                    UpdateSelectedInstalledExtension();
                    break;
                case "NativeLearnMeIndex":
                    UpdateSelectedLearnMe();
                    break;
                case "NativeApiBankIndex":
                    UpdateSelectedApiBank();
                    break;
                case "NativeLearningTaskIndex":
                    UpdateSelectedLearningTask();
                    break;
            }
        };
    }

    private void EnsureNativeSectionServices()
    {
        var services = App.Services;
        if (services is null) return;
        _privacyStore ??= services.GetService<IPrivacyPreferenceStore>();
        _learningScheduler ??= services.GetService<IBackgroundLearningScheduler>();
        _knowledgeLibrary ??= services.GetService<IKnowledgeLibrary>();
        _apiBank ??= services.GetService<IApiBank>();
        _knowledgeMaintenance ??= services.GetService<IKnowledgeMaintenanceService>();
        _extensionManager ??= services.GetService<ExtensionManager>();
        // This model refreshes account state on construction. Keep it out of unrelated settings.
        if (_category is "ai-providers" or "ai-plugins")
            _serviceConnections ??= services.GetService<ProviderConnectionsViewModel>();
        _eventBus ??= services.GetService<HavenEventBus>();
    }

    private static bool IsNativeSectionCommand(string command) =>
        command.StartsWith("NativeSettings.", StringComparison.Ordinal);

    private bool NativeSectionActionAvailable(string command)
    {
        if (!_active || !IsAlive || _unavailable || _nativeSectionsBusy) return false;
        return command switch
        {
            "NativeSettings.SaveApps" => _category == "apps-shared" && LocalPreferences is not null,
            "NativeSettings.SavePermissions" => (_category == "security-general" || (_category == "security-permissions" && V10Guardian is null)) && LocalPreferences is not null,
            "NativeSettings.SavePrivacy" or "NativeSettings.RefreshLearning" or "NativeSettings.CleanupKnowledge"
                or "NativeSettings.PauseTask" or "NativeSettings.ResumeTask" or "NativeSettings.CancelTask"
                or "NativeSettings.SaveCorrection" or "NativeSettings.PinLearnMe" or "NativeSettings.RejectLearnMe" or "NativeSettings.ForgetLearnMe"
                or "NativeSettings.PinApi" or "NativeSettings.RemoveApi"
                => _category == "security-privacy",
            "NativeSettings.ExtInstall" or "NativeSettings.CancelInstall" =>
                _category is "ai-plugins" or "ai-skills" && _installReview is not null,
            "NativeSettings.ExtAddSource" or "NativeSettings.ExtRefreshSource" or "NativeSettings.ExtRemoveSource"
                or "NativeSettings.ExtToggle" or "NativeSettings.ExtUninstall"
                or "NativeSettings.ToggleCustomModal" or "NativeSettings.CustomModeMcp" or "NativeSettings.CustomModeRepo"
                or "NativeSettings.ToggleCustomAdvanced" or "NativeSettings.SubmitCustom"
                or "NativeSettings.ConnectorAdd" or "NativeSettings.ConnectorManage"
                or "NativeSettings.FilterConnectors"
                => _category is "ai-plugins" or "ai-skills",
            "NativeSettings.RefreshConnections" or "NativeSettings.ConnectService" or "NativeSettings.DisconnectService"
                or "NativeSettings.RefreshMcp" or "NativeSettings.RemoveMcp"
                => _category == "ai-providers",
            _ => false
        };
    }

    private void RefreshNativeSections()
    {
        EnsureNativeSectionServices();
        ClearInstallReview();
        var showApps = _category == "apps-shared" && LocalPreferences is not null;
        var showPerms = (_category == "security-general" || (_category == "security-permissions" && V10Guardian is null)) && LocalPreferences is not null;
        var showPrivacy = _category == "security-privacy" && (_privacyStore != null || LearningAvailable);
        _bindings.Set("NativePrivacyAvailable", showPrivacy && _privacyStore != null);
        _bindings.Set("NativeLearningAvailable", showPrivacy && LearningAvailable);
        _bindings.Set("NativeLearningConfigurable", showPrivacy && LearningAvailable && _privacyStore != null);
        var showExtensions = _category is "ai-plugins" or "ai-skills";
        var showServiceConnections = _category == "ai-providers" && _serviceConnections != null;

        _bindings.Set("NativeAppsVisible", showApps);
        _bindings.Set("NativePermissionsVisible", showPerms);
        _bindings.Set("NativePrivacyVisible", showPrivacy);
        _bindings.Set("NativeExtensionsVisible", showExtensions);
        _bindings.Set("NativeServiceConnectionsVisible", showServiceConnections);

        if (showApps && LocalPreferences is { } prefs)
        {
            _bindings.Set("NativeAppsAutoSwitch", prefs.AutoSwitchCompatibleModels);
            _bindings.Set("NativeAppsAgenticInChat", prefs.ShowAgenticInChat);
            _bindings.Set("NativeAppsConfidence", prefs.ConfidenceMeter);
            _bindings.Set("NativeAppsAutoCompact", prefs.AutoCompactContext);
            _bindings.Set("NativeAppsCompactPercent", (double)prefs.CompactAtPercent);
            _bindings.Set("NativeAppsCompactLabel", $"Compaction threshold: {prefs.CompactAtPercent}% of context window");
            _bindings.Set("NativeAppsAdaptiveHelp", prefs.AdaptiveHelp);
            _bindings.Set("NativeAppsBrowserSide", prefs.BrowserSideAssistant);
            _bindings.Set("NativeAppsAutoWake", prefs.AutoWakeOllama);
        }

        if (showPerms && LocalPreferences is { } permPrefs)
        {
            _bindings.Set("NativePermFilesIndex", Array.IndexOf(PermissionModeNames, permPrefs.FilePermission.ToString()));
            _bindings.Set("NativePermCommandsIndex", Array.IndexOf(PermissionModeNames, permPrefs.CommandPermission.ToString()));
            _bindings.Set("NativePermBrowserIndex", Array.IndexOf(PermissionModeNames, permPrefs.BrowserPermission.ToString()));
            _bindings.Set("NativePermDeviceIndex", Array.IndexOf(PermissionModeNames, permPrefs.ComputerPermission.ToString()));
        }

        if (showPrivacy)
        {
            if (_privacyStore is not null)
            {
                _bindings.Set("NativePrivacyLocalOnly", _privacyStore.Current.LocalOnlyMode);
                _bindings.Set("NativePrivacyBackgroundLearning", _privacyStore.Current.BackgroundLearningEnabled);
                _bindings.Set("NativePrivacyModelSharing", _privacyStore.Current.ModelImprovementSharingEnabled);
            }
            _ = _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsAlive && _active && _category == "security-privacy");
                await RefreshPrivacyLearningAsync(original.Token);
            });
        }

        if (showExtensions)
        {
            _customIsRepo = _category == "ai-skills";
            // Preserve the selected filter across reactivation. Publishing the
            // catalogue already checks that it belongs to the active category.
            _bindings.Set("HasNativeExtStatus", false);
            _bindings.Set("NativeExtStatus", string.Empty);
            PublishCustomModalState();
            PublishVisualConnectors();
            _ = _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsAlive && _active && _category is "ai-plugins" or "ai-skills");
                await RefreshNativeExtensionsAsync(original.Token);
                if (_serviceConnections is not null)
                {
                    await _serviceConnections.RefreshCommand.ExecuteAsync();
                    if (!original.Token.IsCancellationRequested && IsAlive) PublishVisualConnectors();
                }
            });
        }

        if (showServiceConnections)
        {
            PublishServiceConnections("Loading connected services…");
            _ = _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsAlive && _active && _category == "ai-providers");
                await RefreshNativeServiceConnectionsAsync(original.Token);
            });
        }
    }

    private Task RunNativeSectionCommandAsync(string command, object? parameter, CancellationToken caller)
    {
        return _work.RunAsync(async original =>
        {
            var section = _category;
            original.BindPublicationGuard(() => IsAlive && _active && _category == section);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            _nativeSectionsBusy = true;
            try
            {
                await _admit(linked.Token);
                if (!original.IsPublicationCurrent || _category != section) return;
                EnsureNativeSectionServices();
                switch (command)
                {
                    case "NativeSettings.SaveApps":
                        SaveNativeApps();
                        break;
                    case "NativeSettings.SavePermissions":
                        SaveNativePermissions();
                        break;
                    case "NativeSettings.SavePrivacy":
                        await SaveNativePrivacyAsync(linked.Token);
                        break;
                    case "NativeSettings.RefreshLearning":
                        await RefreshPrivacyLearningAsync(linked.Token);
                        break;
                    case "NativeSettings.CleanupKnowledge":
                        await CleanupNativeKnowledgeAsync(linked.Token);
                        break;
                    case "NativeSettings.PauseTask":
                        await ControlNativeLearningTaskAsync("pause", linked.Token);
                        break;
                    case "NativeSettings.ResumeTask":
                        await ControlNativeLearningTaskAsync("resume", linked.Token);
                        break;
                    case "NativeSettings.CancelTask":
                        await ControlNativeLearningTaskAsync("cancel", linked.Token);
                        break;
                    case "NativeSettings.SaveCorrection":
                        await CorrectNativeLearnMeAsync(linked.Token);
                        break;
                    case "NativeSettings.PinLearnMe":
                        await TogglePinNativeLearnMeAsync(linked.Token);
                        break;
                    case "NativeSettings.RejectLearnMe":
                        await RejectNativeLearnMeAsync(linked.Token);
                        break;
                    case "NativeSettings.ForgetLearnMe":
                        await ForgetNativeLearnMeAsync(linked.Token);
                        break;
                    case "NativeSettings.PinApi":
                        await TogglePinNativeApiAsync(linked.Token);
                        break;
                    case "NativeSettings.RemoveApi":
                        await RemoveNativeApiAsync(linked.Token);
                        break;
                    case "NativeSettings.ExtAddSource":
                        await AddNativeExtensionSourceAsync(linked.Token);
                        break;
                    case "NativeSettings.ExtRefreshSource":
                        await RefreshSelectedNativeExtensionSourceAsync(linked.Token);
                        break;
                    case "NativeSettings.ExtRemoveSource":
                        await RemoveSelectedNativeExtensionSourceAsync(linked.Token);
                        break;
                    case "NativeSettings.CancelInstall":
                        ClearInstallReview();
                        break;
                    case "NativeSettings.ExtInstall":
                        if (parameter is string key) await ConfirmInstallAsync(key, linked.Token);
                        break;
                    case "NativeSettings.ExtToggle":
                        await ToggleSelectedNativeExtensionAsync(linked.Token);
                        break;
                    case "NativeSettings.ExtUninstall":
                        await UninstallSelectedNativeExtensionAsync(linked.Token);
                        break;
                    case "NativeSettings.ToggleCustomModal":
                        _customModalOpen = !_customModalOpen;
                        if (!_customModalOpen) _customAdvancedOpen = false;
                        PublishCustomModalState();
                        break;
                    case "NativeSettings.CustomModeMcp":
                        _customIsRepo = false;
                        PublishCustomModalState();
                        break;
                    case "NativeSettings.CustomModeRepo":
                        _customIsRepo = true;
                        PublishCustomModalState();
                        break;
                    case "NativeSettings.ToggleCustomAdvanced":
                        _customAdvancedOpen = !_customAdvancedOpen;
                        PublishCustomModalState();
                        break;
                    case "NativeSettings.SubmitCustom":
                        await SubmitCustomConnectorAsync(linked.Token);
                        break;
                    case "NativeSettings.ConnectorAdd":
                        if (parameter is string addKey) await HandleVisualConnectorAddAsync(addKey, linked.Token);
                        break;
                    case "NativeSettings.ConnectorManage":
                        if (parameter is string manageKey) await HandleVisualConnectorManageAsync(manageKey, linked.Token);
                        break;
                    case "NativeSettings.FilterConnectors":
                        if (parameter is string filterKey)
                        {
                            ClearInstallReview();
                            _connectorFilter = filterKey;
                            PublishVisualConnectors();
                        }
                        break;
                    case "NativeSettings.RefreshConnections":
                        await RefreshNativeServiceConnectionsAsync(linked.Token);
                        break;
                    case "NativeSettings.ConnectService":
                        if (parameter is string connectKind && Enum.TryParse<CalendarProviderKind>(connectKind, true, out var ck))
                            await ToggleCalendarServiceAsync(ck, connect: true);
                        break;
                    case "NativeSettings.DisconnectService":
                        if (parameter is string disconnectKind && Enum.TryParse<CalendarProviderKind>(disconnectKind, true, out var dk))
                            await ToggleCalendarServiceAsync(dk, connect: false);
                        break;
                    case "NativeSettings.RefreshMcp":
                        if (parameter is string refreshMcp && Guid.TryParse(refreshMcp, out var rId))
                            await ManageMcpConnectionAsync(rId, remove: false);
                        break;
                    case "NativeSettings.RemoveMcp":
                        if (parameter is string removeMcp && Guid.TryParse(removeMcp, out var dId))
                            await ManageMcpConnectionAsync(dId, remove: true);
                        break;
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (original.IsAcceptedPublicationCurrent)
                    SetNativeSectionFeedback(ex switch
                    {
                        UnauthorizedAccessException => "Check access to this profile and try again.",
                        HttpRequestException => "Could not reach the service. Check your connection and try again.",
                        ArgumentException => "Check the settings you entered and try again.",
                        _ => "Could not finish the change. Refresh to check the current settings."
                    });
            }
            finally
            {
                _nativeSectionsBusy = false;
            }
        });
    }

    private void SetNativeSectionFeedback(string message)
    {
        if (_category == "apps-shared") _bindings.Set("NativeAppsStatus", message);
        else if (_category is "security-general" or "security-permissions") _bindings.Set("NativePermissionsStatus", message);
        else if (_category == "security-privacy") _bindings.Set("NativePrivacyStatus", message);
        else if (_category is "ai-plugins" or "ai-skills") SetConnectorFeedback(message);
        else if (_category == "ai-providers") _bindings.Set("NativeServiceConnectionsStatus", message);
    }

    private bool ReadBool(string key, bool fallback = false) => _bindings.Get(key) is true || (fallback && _bindings.Get(key) is null);
    private int ReadInt(string key, int fallback = 0) => _bindings.Get(key) switch
    {
        int i => i,
        double d => (int)Math.Round(d),
        long l => (int)l,
        _ => fallback
    };

    private void SaveNativeApps()
    {
        if (LocalPreferences is null) return;
        LocalPreferences.SetFeatureOptions(
            ReadBool("NativeAppsAutoSwitch", LocalPreferences.AutoSwitchCompatibleModels),
            ReadBool("NativeAppsAgenticInChat", LocalPreferences.ShowAgenticInChat),
            LocalPreferences.VerticalTabs,
            ReadBool("NativeAppsConfidence", LocalPreferences.ConfidenceMeter),
            ReadBool("NativeAppsAutoCompact", LocalPreferences.AutoCompactContext),
            Math.Clamp(ReadInt("NativeAppsCompactPercent", LocalPreferences.CompactAtPercent), 50, 95),
            ReadBool("NativeAppsAdaptiveHelp", LocalPreferences.AdaptiveHelp),
            ReadBool("NativeAppsBrowserSide", LocalPreferences.BrowserSideAssistant),
            ReadBool("NativeAppsAutoWake", LocalPreferences.AutoWakeOllama));
        _bindings.Set("NativeAppsStatus", "Chat and app preferences saved.");
        _eventBus?.Fire("Settings.Apps.Saved");
    }

    private void SaveNativePermissions()
    {
        if (LocalPreferences is null) return;
        static PermissionMode ParseMode(int idx) => idx >= 0 && idx < PermissionModeNames.Length &&
            Enum.TryParse<PermissionMode>(PermissionModeNames[idx], true, out var mode) ? mode : PermissionMode.Ask;
        LocalPreferences.SetToolPermissions(
            ParseMode(ReadInt("NativePermFilesIndex")),
            ParseMode(ReadInt("NativePermCommandsIndex")),
            ParseMode(ReadInt("NativePermBrowserIndex")),
            ParseMode(ReadInt("NativePermDeviceIndex")));
        _bindings.Set("NativePermissionsStatus", "Permission defaults saved.");
        _eventBus?.Fire("Settings.Permissions.Saved");
    }

    private async Task SaveNativePrivacyAsync(CancellationToken token)
    {
        if (_privacyStore is null)
        {
            _bindings.Set("NativePrivacyStatus", "Privacy preferences store is unavailable.");
            return;
        }
        var updated = _privacyStore.Current with
        {
            LocalOnlyMode = ReadBool("NativePrivacyLocalOnly"),
            BackgroundLearningEnabled = LearningAvailable ? ReadBool("NativePrivacyBackgroundLearning") :
                _privacyStore.Current.BackgroundLearningEnabled,
            ModelImprovementSharingEnabled = ReadBool("NativePrivacyModelSharing")
        };
        await _privacyStore.UpdateAsync(updated, token);
        if (LearningAvailable && _learningScheduler is not null)
        {
            var modeIdx = ReadInt("NativeLearningModeIndex", 1);
            var mode = modeIdx >= 0 && modeIdx < LearningModeNames.Length &&
                Enum.TryParse<BackgroundLearningMode>(LearningModeNames[modeIdx], true, out var parsed)
                ? parsed : BackgroundLearningMode.Balanced;
            await _learningScheduler.SetGlobalEnabledAsync(updated.BackgroundLearningEnabled, token);
            await _learningScheduler.SetModeAsync(mode, token);
        }
        _bindings.Set("NativePrivacyStatus", "Privacy choices saved locally.");
        _eventBus?.Fire("Settings.Privacy.Saved");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task RefreshPrivacyLearningAsync(CancellationToken token)
    {
        if (_learningScheduler is null || _knowledgeLibrary is null || _apiBank is null || _knowledgeMaintenance is null)
        {
            _bindings.Set("NativeLearningStatus", "Background Learning services are unavailable in this session.");
            _bindings.Set("NativeLearningStorage", "Storage metrics are unavailable.");
            return;
        }
        await _learningScheduler.InitializeAsync(token);
        var snapshot = await _learningScheduler.GetSnapshotAsync(token);
        var storage = await _knowledgeMaintenance.GetStorageAsync(token);
        _learnMeRecords = await _knowledgeLibrary.SearchMetadataAsync(null, KnowledgeCategory.LearnMe, token);
        _apiBankRecords = await _apiBank.SearchAsync(null, token);
        _learningTasks = snapshot.Tasks;

        _bindings.Set("NativePrivacyBackgroundLearning", snapshot.IsGloballyEnabled);
        _bindings.Set("NativeLearningModeIndex", Array.IndexOf(LearningModeNames, snapshot.Mode.ToString()));
        _bindings.Set("NativeLearningStatus", $"{(snapshot.IsGloballyEnabled ? "Enabled" : "Disabled")} · {snapshot.Mode} · {snapshot.Tasks.Count} tracked task(s)" +
            (snapshot.LastChangedAt is { } changed ? $" · updated {changed.LocalDateTime:g}" : string.Empty));
        _bindings.Set("NativeLearningStorage",
            $"Knowledge: {FormatSizeBytes(storage.KnowledgeBytes)} of {FormatSizeBytes(storage.KnowledgeLimitBytes)} · {storage.KnowledgeCount} records ({storage.KnowledgePinnedCount} pinned). " +
            $"API Bank: {FormatSizeBytes(storage.ApiBankBytes)} of {FormatSizeBytes(storage.ApiBankLimitBytes)} · {storage.ApiBankCount} records ({storage.ApiBankPinnedCount} pinned).");

        _bindings.Set("NativeLearningTaskLabels", _learningTasks.Select(t => $"{t.Title} · {t.Status}").ToArray());
        _bindings.Set("HasNativeLearningTasks", _learningTasks.Count > 0);
        _bindings.Set("NativeLearningTaskIndex", _learningTasks.Count > 0 ? Math.Clamp(ReadInt("NativeLearningTaskIndex"), 0, _learningTasks.Count - 1) : -1);
        _bindings.Set("NativeLearnMeLabels", _learnMeRecords.Select(r => $"{r.Title} · {r.Status}").ToArray());
        _bindings.Set("HasNativeLearnMe", _learnMeRecords.Count > 0);
        _bindings.Set("NativeLearnMeIndex", _learnMeRecords.Count > 0 ? Math.Clamp(ReadInt("NativeLearnMeIndex"), 0, _learnMeRecords.Count - 1) : -1);
        _bindings.Set("NativeApiBankLabels", _apiBankRecords.Select(r => $"{r.Application} · {r.ApiName} {r.Version}").ToArray());
        _bindings.Set("HasNativeApiBank", _apiBankRecords.Count > 0);
        _bindings.Set("NativeApiBankIndex", _apiBankRecords.Count > 0 ? Math.Clamp(ReadInt("NativeApiBankIndex"), 0, _apiBankRecords.Count - 1) : -1);

        UpdateSelectedLearningTask();
        UpdateSelectedLearnMe();
        UpdateSelectedApiBank();
    }

    private void UpdateSelectedLearningTask()
    {
        var idx = ReadInt("NativeLearningTaskIndex", -1);
        if (idx < 0 || idx >= _learningTasks.Count)
        {
            _bindings.Set("NativeLearningTaskDetails", "No background-learning tasks yet.");
            return;
        }
        var task = _learningTasks[idx];
        var active = task.Status is BackgroundLearningTaskStatus.Queued or BackgroundLearningTaskStatus.Running;
        var paused = task.Status == BackgroundLearningTaskStatus.Paused;
        _bindings.Set("NativeTaskCanPause", active);
        _bindings.Set("NativeTaskCanResume", paused);
        _bindings.Set("NativeTaskCanCancel", active || paused);
        var outcome = string.IsNullOrWhiteSpace(task.Error) ? "" : " · Could not complete the task.";
        _bindings.Set("NativeLearningTaskDetails",
            $"{task.Source} · {task.Category} · {task.Status} · {task.CreatedAt.LocalDateTime:g}{outcome}");
    }

    private void UpdateSelectedLearnMe()
    {
        var idx = ReadInt("NativeLearnMeIndex", -1);
        if (idx < 0 || idx >= _learnMeRecords.Count)
        {
            _bindings.Set("NativeLearnMeDetails", "No Learn Me records stored.");
            return;
        }
        var record = _learnMeRecords[idx];
        if (_correctionTarget != record.Id)
        {
            _learnMeCorrection.Text = "";
            _correctionTarget = record.Id;
        }
        _bindings.Set("LearnMePinLabel", record.IsPinned ? "Unpin" : "Pin");
        _bindings.Set("NativeLearnMeDetails",
            $"{record.Summary}\nOrigin: {record.Origin} · Confidence: {record.Confidence:P0} · Freshness: {record.Freshness} · Status: {record.Status} · Pinned: {record.IsPinned}\n" +
            $"Why 9to1 learned this: {record.LearnedBecause}");
    }

    private void UpdateSelectedApiBank()
    {
        var idx = ReadInt("NativeApiBankIndex", -1);
        if (idx < 0 || idx >= _apiBankRecords.Count)
        {
            _bindings.Set("NativeApiBankDetails", "No API Bank records stored.");
            return;
        }
        var record = _apiBankRecords[idx];
        _bindings.Set("ApiPinLabel", record.IsPinned ? "Unpin" : "Pin");
        _bindings.Set("NativeApiBankDetails",
            $"{record.Application} — {record.ApiName} {record.Version}\n" +
            $"Auth: {record.Authentication} · Internet: {record.RequiresInternet} · Pricing: {record.Pricing} · Pinned: {record.IsPinned}\n" +
            $"Notes: {record.CapabilityNotes}");
    }

    private async Task CleanupNativeKnowledgeAsync(CancellationToken token)
    {
        if (_knowledgeMaintenance is null) return;
        var result = await _knowledgeMaintenance.CleanupAsync(token);
        _bindings.Set("NativePrivacyStatus", result.Summary);
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task ControlNativeLearningTaskAsync(string action, CancellationToken token)
    {
        var idx = ReadInt("NativeLearningTaskIndex", -1);
        if (_learningScheduler is null || idx < 0 || idx >= _learningTasks.Count) return;
        var task = _learningTasks[idx];
        var active = task.Status is BackgroundLearningTaskStatus.Queued or BackgroundLearningTaskStatus.Running;
        var paused = task.Status == BackgroundLearningTaskStatus.Paused;
        var changed = action switch
        {
            "pause" when active => await _learningScheduler.PauseAsync(task.Id, token),
            "resume" when paused => await _learningScheduler.ResumeAsync(task.Id, token),
            "cancel" when active || paused => await _learningScheduler.CancelAsync(task.Id, token),
            _ => false
        };
        _bindings.Set("NativePrivacyStatus", changed ? "Task updated." : "The task changed. Check its current status.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task CorrectNativeLearnMeAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeLearnMeIndex", -1);
        var text = _learnMeCorrection.Text?.Trim();
        if (_knowledgeLibrary is null || idx < 0 || idx >= _learnMeRecords.Count || _learnMeRecords[idx].Id != _correctionTarget) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            _bindings.Set("NativePrivacyStatus", "Enter a correction first.");
            _learnMeCorrection.Focus();
            return;
        }
        await _knowledgeLibrary.CorrectAsync(_learnMeRecords[idx].Id, text, "Corrected from Privacy & Memory", token);
        _learnMeCorrection.Text = string.Empty;
        _bindings.Set("NativePrivacyStatus", "Saved explicit correction.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task TogglePinNativeLearnMeAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeLearnMeIndex", -1);
        if (_knowledgeLibrary is null || idx < 0 || idx >= _learnMeRecords.Count) return;
        var record = _learnMeRecords[idx];
        var changed = await _knowledgeLibrary.SetPinnedAsync(record.Id, !record.IsPinned, token);
        _bindings.Set("NativePrivacyStatus", changed ? (record.IsPinned ? "Unpinned Learn Me record." : "Pinned Learn Me record.") : "The record changed. Check its current state.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task RejectNativeLearnMeAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeLearnMeIndex", -1);
        if (_knowledgeLibrary is null || idx < 0 || idx >= _learnMeRecords.Count) return;
        var changed = await _knowledgeLibrary.RejectAsync(_learnMeRecords[idx].Id, "Rejected from Privacy & Memory", token);
        _bindings.Set("NativePrivacyStatus", changed ? "Rejected inference." : "The record changed. Check its current state.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task ForgetNativeLearnMeAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeLearnMeIndex", -1);
        if (_knowledgeLibrary is null || idx < 0 || idx >= _learnMeRecords.Count) return;
        var changed = await _knowledgeLibrary.ForgetAsync(_learnMeRecords[idx].Id, token);
        _bindings.Set("NativePrivacyStatus", changed ? "Forgot Learn Me record." : "The record changed. Check its current state.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task TogglePinNativeApiAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeApiBankIndex", -1);
        if (_apiBank is null || idx < 0 || idx >= _apiBankRecords.Count) return;
        var record = _apiBankRecords[idx];
        var changed = await _apiBank.SetPinnedAsync(record.Id, !record.IsPinned, token);
        _bindings.Set("NativePrivacyStatus", changed ? (record.IsPinned ? "Unpinned API record." : "Pinned API record.") : "The record changed. Check its current state.");
        await RefreshPrivacyLearningAsync(token);
    }

    private async Task RemoveNativeApiAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeApiBankIndex", -1);
        if (_apiBank is null || idx < 0 || idx >= _apiBankRecords.Count) return;
        var changed = await _apiBank.RemoveAsync(_apiBankRecords[idx].Id, token);
        _bindings.Set("NativePrivacyStatus", changed ? "Removed API Bank record." : "The record changed. Check its current state.");
        await RefreshPrivacyLearningAsync(token);
    }

    private bool MatchesCurrentExtensionScope(ExtensionPackageType type) => _category switch
    {
        "ai-plugins" => type is ExtensionPackageType.Plugin or ExtensionPackageType.PluginAndSkills,
        "ai-skills" => type is ExtensionPackageType.Skill or ExtensionPackageType.PluginAndSkills,
        _ => true
    };

    private async Task RefreshNativeExtensionsAsync(CancellationToken token)
    {
        if (_extensionManager is null)
        {
            _bindings.Set("NativeExtStatus", "Plugin and Skill services are unavailable in this session.");
            return;
        }
        _extSources = await _extensionManager.GetSourcesAsync(token);
        _extInstalled = await _extensionManager.GetInstalledAsync(token);
        _extVisibleAvailable = _extAvailable.Where(p => MatchesCurrentExtensionScope(p.Manifest.PackageType)).ToArray();
        _extVisibleInstalled = _extInstalled.Where(p => MatchesCurrentExtensionScope(p.Manifest.PackageType)).ToArray();

        _bindings.Set("NativeExtSourceLabels", _extSources.Select(s => $"{s.DisplayName} · {s.UpdateMode}").ToArray());
        _bindings.Set("HasNativeExtSources", _extSources.Count > 0);
        _bindings.Set("NativeExtSourceIndex", _extSources.Count > 0 ? Math.Clamp(ReadInt("NativeExtSourceIndex"), 0, _extSources.Count - 1) : -1);
        _bindings.Set("NativeExtAvailableLabels", _extVisibleAvailable.Select(p => $"{p.Manifest.DisplayName} · {p.Manifest.Version} · {p.State}").ToArray());
        _bindings.Set("HasNativeExtAvailable", _extVisibleAvailable.Count > 0);
        _bindings.Set("NativeExtAvailableIndex", _extVisibleAvailable.Count > 0 ? Math.Clamp(ReadInt("NativeExtAvailableIndex"), 0, _extVisibleAvailable.Count - 1) : -1);
        _bindings.Set("NativeExtInstalledLabels", _extVisibleInstalled.Select(p => $"{p.Manifest.DisplayName} · {p.Manifest.Version}").ToArray());
        _bindings.Set("HasNativeExtInstalled", _extVisibleInstalled.Count > 0);
        _bindings.Set("NativeExtInstalledIndex", _extVisibleInstalled.Count > 0 ? Math.Clamp(ReadInt("NativeExtInstalledIndex"), 0, _extVisibleInstalled.Count - 1) : -1);
        UpdateSelectedAvailableExtension();
        UpdateSelectedInstalledExtension();
        PublishVisualConnectors();
    }

    private void SetConnectorFeedback(string message)
    {
        _bindings.Set("NativeExtStatus", message);
        _bindings.Set("HasNativeExtStatus", !string.IsNullOrWhiteSpace(message));
    }

    private void PublishCustomModalState()
    {
        _bindings.Set("NativeCustomModalOpen", _customModalOpen);
        _bindings.Set("NativeCustomIsMcp", !_customIsRepo);
        _bindings.Set("NativeCustomIsRepo", _customIsRepo);
        _bindings.Set("NativeCustomAdvancedOpen", _customAdvancedOpen);
        _bindings.Set("NativeCustomTitle", _customIsRepo ? "Add a plugin repository" : "Connect to an MCP server");
        _bindings.Set("NativeCustomAdvancedLabel", _customAdvancedOpen ? "Additional settings ▴" : "Additional settings ▾");
        _bindings.Set("NativeCustomSubmitLabel", _customIsRepo ? "Add repository" : "Connect");
    }

    private void PublishVisualConnectors()
    {
        if (!IsAlive) return;
        var isSkills = _category == "ai-skills";
        _bindings.Set("NativeConnectorsSearchPlaceholder", isSkills ? "Search skills" : "Search actions & connectors");
        _bindings.Set("NativeEmptyInstalledTitle", isSkills ? "You haven't installed any skills yet" : "You haven't connected anything yet");
        _bindings.Set("NativeEmptyInstalledDescription", isSkills
            ? "Use + Custom above to add a skill repository."
            : "Pick a connector below or use + Custom above to add your own.");

        var chips = isSkills
            ? new[] { ("all", "All"), ("installed", "Installed"), ("available", "Available") }
            : new[] { ("all", "All"), ("services", "Services"), ("mcp", "MCP"), ("plugins", "Plugins") };
        if (!chips.Any(c => c.Item1 == _connectorFilter)) _connectorFilter = "all";
        _bindings.Set("NativeConnectorFilterChips", chips.Select(c => new Dictionary<string, object?>
        {
            ["Key"] = c.Item1,
            ["Label"] = c.Item2,
            ["Selected"] = _connectorFilter == c.Item1
        }).ToArray());

        var query = _extSearch.Text?.Trim() ?? string.Empty;
        bool Matches(string name, string desc) => string.IsNullOrWhiteSpace(query)
            || name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || desc.Contains(query, StringComparison.OrdinalIgnoreCase);

        var installed = new List<Dictionary<string, object?>>();
        var available = new List<Dictionary<string, object?>>();

        if (!isSkills && _serviceConnections is not null)
        {
            if (_connectorFilter is "all" or "services")
            {
                foreach (var svc in _serviceConnections.Services)
                {
                    if (!svc.IsConnected && !svc.CanConnect) continue;
                    var desc = svc.IsConnected
                        ? $"{svc.AccountLabel} · {svc.LastSyncLabel}"
                        : svc.PermissionLabel;
                    if (!Matches(svc.DisplayName, desc)) continue;
                    if (svc.IsConnected)
                    {
                        installed.Add(new Dictionary<string, object?>
                        {
                            ["Key"] = "svc:" + svc.Kind,
                            ["Name"] = svc.DisplayName,
                            ["Description"] = desc,
                            ["Icon"] = "icon:calendar",
                            ["ActionLabel"] = "Disconnect"
                        });
                    }
                    else
                    {
                        available.Add(new Dictionary<string, object?>
                        {
                            ["Key"] = "svc:" + svc.Kind,
                            ["Name"] = svc.DisplayName,
                            ["Description"] = desc,
                            ["Icon"] = "icon:calendar",
                            ["ActionLabel"] = "Connect " + svc.DisplayName,
                            ["AccessibleAdd"] = "Connect " + svc.DisplayName
                        });
                    }
                }
            }

            if (_connectorFilter is "all" or "mcp")
            {
                foreach (var mcp in _serviceConnections.ExternalConnections)
                {
                    var desc = $"{mcp.ProviderLabel} · {mcp.ConnectionLabel}";
                    if (!Matches(mcp.DisplayName, desc)) continue;
                    installed.Add(new Dictionary<string, object?>
                    {
                        ["Key"] = "mcp:" + mcp.Id.ToString("D"),
                        ["Name"] = mcp.DisplayName,
                        ["Description"] = desc,
                        ["Icon"] = "icon:link",
                        ["ActionLabel"] = "Remove"
                    });
                }

                foreach (var sug in _serviceConnections.SuggestedConnections)
                {
                    if (!Matches(sug.DisplayName, sug.Description)) continue;
                    available.Add(new Dictionary<string, object?>
                    {
                        ["Key"] = "sug:" + sug.Key,
                        ["Name"] = sug.DisplayName,
                        ["Description"] = sug.Description,
                        ["Icon"] = sug.Key == "custom-mcp" ? "icon:plus" : "icon:link",
                        ["ActionLabel"] = sug.ActionLabel,
                        ["AccessibleAdd"] = "Add " + sug.DisplayName
                    });
                }
            }
        }

        if ((!isSkills && _connectorFilter is "all" or "plugins") || (isSkills && _connectorFilter is "all" or "installed"))
        {
            foreach (var pkg in _extVisibleInstalled)
            {
                var desc = string.IsNullOrWhiteSpace(pkg.Manifest.Description)
                    ? $"{pkg.Manifest.Version} · {(pkg.IsEnabled ? "Enabled" : "Disabled")}"
                    : pkg.Manifest.Description;
                if (!Matches(pkg.Manifest.DisplayName, desc)) continue;
                installed.Add(new Dictionary<string, object?>
                {
                    ["Key"] = "pkg-inst:" + pkg.Id.ToString("D"),
                    ["Name"] = pkg.Manifest.DisplayName,
                    ["Description"] = desc,
                    ["Icon"] = "icon:apps",
                    ["ActionLabel"] = pkg.IsEnabled ? "Disable" : "Enable"
                });
            }
        }

        if ((!isSkills && _connectorFilter is "all" or "plugins") || (isSkills && _connectorFilter is "all" or "available"))
        {
            foreach (var pkg in _extVisibleAvailable)
            {
                var desc = string.IsNullOrWhiteSpace(pkg.Manifest.Description)
                    ? $"{pkg.Manifest.Version} by {pkg.Manifest.Author}"
                    : pkg.Manifest.Description;
                if (!Matches(pkg.Manifest.DisplayName, desc)) continue;
                available.Add(new Dictionary<string, object?>
                {
                    ["Key"] = "pkg-avail:" + pkg.Manifest.PackageId,
                    ["Name"] = pkg.Manifest.DisplayName,
                    ["Description"] = desc,
                    ["Icon"] = "icon:apps",
                    ["ActionLabel"] = "Review " + pkg.Manifest.DisplayName,
                    ["AccessibleAdd"] = "Review " + pkg.Manifest.DisplayName
                });
            }
        }

        if (!isSkills && installed.Count == 0 && available.Count == 0)
        {
            _bindings.Set("NativeEmptyInstalledTitle", query.Length > 0 ? "No matching connections" : "No connections available");
            _bindings.Set("NativeEmptyInstalledDescription", query.Length > 0
                ? "Try a different search or filter." : _connectorFilter == "all"
                    ? "Use + Custom to add a connection." : "Choose All to see other types of connections.");
        }
        _bindings.Set("NativeInstalledConnectors", installed.ToArray());
        _bindings.Set("NativeAvailableConnectors", available.ToArray());
        _bindings.Set("NativeNoInstalledConnectors", installed.Count == 0);
        _bindings.Set("NativeInstalledHeading", $"Installed ({installed.Count})");
        _bindings.Set("NativeDiscoverHeading", $"Available ({available.Count})");
        _bindings.Set("HasNativeDiscoveries", available.Count > 0);
    }

    private async Task SubmitCustomConnectorAsync(CancellationToken token)
    {
        if (_customIsRepo)
        {
            var uri = _extSourceUri.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(_extSourceName.Text) && !string.IsNullOrWhiteSpace(uri))
            {
                var segments = uri.TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                _extSourceName.Text = segments.Length > 0 ? segments[^1] : "Custom repository";
            }
            await AddNativeExtensionSourceAsync(token);
            if (!string.IsNullOrWhiteSpace(uri))
            {
                _customModalOpen = false;
                PublishCustomModalState();
            }
            return;
        }

        var mcpUrl = _customMcpUrl.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(mcpUrl))
        {
            _bindings.Set("NativeExtStatus", "Enter an MCP server URL starting with https:// or http://127.0.0.1.");
            return;
        }
        var suggested = _serviceConnections?.SuggestedConnections.FirstOrDefault(s => s.Key == "custom-mcp");
        if (_serviceConnections is null || suggested is null)
        {
            _bindings.Set("NativeExtStatus", "MCP connection services are unavailable in this session.");
            return;
        }
        var displayName = _customMcpName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = Uri.TryCreate(mcpUrl, UriKind.Absolute, out var parsed) ? parsed.Host : "Custom MCP";
        suggested.Endpoint = mcpUrl;
        suggested.ConnectionName = displayName;
        await _serviceConnections.ConnectSuggestedConnectionCommand.ExecuteAsync(suggested);
        _customMcpUrl.Text = string.Empty;
        _customMcpName.Text = string.Empty;
        _customModalOpen = false;
        PublishCustomModalState();
        _bindings.Set("NativeExtStatus", _serviceConnections.ExternalConnectionsStatus);
        PublishVisualConnectors();
    }

    private async Task HandleVisualConnectorAddAsync(string key, CancellationToken token)
    {
        if (key.StartsWith("svc:", StringComparison.Ordinal) &&
            Enum.TryParse<CalendarProviderKind>(key[4..], true, out var kind))
        {
            await ToggleCalendarServiceAsync(kind, connect: true);
            PublishVisualConnectors();
            return;
        }
        if (key == "sug:custom-mcp")
        {
            _customIsRepo = false;
            _customModalOpen = true;
            PublishCustomModalState();
            return;
        }
        if (key.StartsWith("sug:", StringComparison.Ordinal) && _serviceConnections is not null)
        {
            var sugKey = key[4..];
            var suggested = _serviceConnections.SuggestedConnections.FirstOrDefault(s => s.Key == sugKey);
            if (suggested is not null)
            {
                await _serviceConnections.ConnectSuggestedConnectionCommand.ExecuteAsync(suggested);
                _bindings.Set("NativeExtStatus", _serviceConnections.ExternalConnectionsStatus);
                PublishVisualConnectors();
            }
            return;
        }
        if (key.StartsWith("pkg-avail:", StringComparison.Ordinal) && _extensionManager is not null)
        {
            var pkgId = key[10..];
            var pkg = _extVisibleAvailable.FirstOrDefault(p => p.Manifest.PackageId == pkgId);
            if (pkg is null || !MatchesCurrentExtensionScope(pkg.Manifest.PackageType)) return;
            var manifest = pkg.Manifest;
            var review = new InstallReview(Guid.NewGuid().ToString("N"), pkg, manifest.RequestedPermissions);
            _installReview = review;
            _bindings.Set("NativeInstallKey", review.Key);
            _bindings.Set("NativeInstallTitle", $"Review {manifest.DisplayName} {manifest.Version}");
            _bindings.Set("NativeInstallPublisher", $"{manifest.Publisher} · {manifest.PackageId}");
            _bindings.Set("NativeInstallPermissions", review.Permissions == ExtensionPermission.None
                ? "No permissions requested." : $"Requested access · {review.Permissions}");
            _bindings.Set("NativeInstallButton", review.Permissions == ExtensionPermission.None
                ? "Install" : "Grant access and install");
            _bindings.Set("NativeInstallVisible", true);
        }
    }

    private async Task HandleVisualConnectorManageAsync(string key, CancellationToken token)
    {
        if (key.StartsWith("svc:", StringComparison.Ordinal) &&
            Enum.TryParse<CalendarProviderKind>(key[4..], true, out var kind))
        {
            await ToggleCalendarServiceAsync(kind, connect: false);
            PublishVisualConnectors();
            return;
        }
        if (key.StartsWith("mcp:", StringComparison.Ordinal) && Guid.TryParse(key[4..], out var mcpId))
        {
            await ManageMcpConnectionAsync(mcpId, remove: true);
            PublishVisualConnectors();
            return;
        }
        if (key.StartsWith("pkg-inst:", StringComparison.Ordinal) &&
            Guid.TryParse(key[9..], out var instId) && _extensionManager is not null)
        {
            var pkg = _extVisibleInstalled.FirstOrDefault(p => p.Id == instId);
            if (pkg is not null)
            {
                await _extensionManager.SetEnabledAsync(pkg.Id, !pkg.IsEnabled, token);
                await RefreshNativeExtensionsAsync(token);
            }
        }
    }

    private void UpdateSelectedAvailableExtension()
    {
        var idx = ReadInt("NativeExtAvailableIndex", -1);
        if (idx < 0 || idx >= _extVisibleAvailable.Count)
        {
            _bindings.Set("NativeExtAvailableDetails", "Refresh a source to discover validated packages.");
            _bindings.Set("NativeExtInstallLabel", "Review permissions");
            return;
        }
        var package = _extVisibleAvailable[idx];
        var m = package.Manifest;
        _bindings.Set("NativeExtAvailableDetails",
            $"{m.DisplayName} {m.Version}\n{m.Description}\nAuthor: {m.Author} · Publisher: {m.Publisher}\nRequested permissions: {m.RequestedPermissions} · State: {package.State}");
    }

    private void UpdateSelectedInstalledExtension()
    {
        var idx = ReadInt("NativeExtInstalledIndex", -1);
        if (idx < 0 || idx >= _extVisibleInstalled.Count)
        {
            _bindings.Set("NativeExtInstalledDetails", "No installed packages.");
            _bindings.Set("NativeExtToggleLabel", "Enable / disable");
            _bindings.Set("NativeExtUninstallLabel", "Uninstall");
            return;
        }
        var package = _extVisibleInstalled[idx];
        var m = package.Manifest;
        _bindings.Set("NativeExtInstalledDetails",
            $"{m.DisplayName} {m.Version}\n{m.Description}\nGranted permissions: {package.GrantedPermissions} · Enabled: {package.IsEnabled} · State: {package.State}");
        _bindings.Set("NativeExtToggleLabel", package.IsEnabled ? "Disable" : "Enable");
        if (_extUninstallConfirmId != package.Id)
            _bindings.Set("NativeExtUninstallLabel", "Uninstall");
    }

    private async Task AddNativeExtensionSourceAsync(CancellationToken token)
    {
        if (_extensionManager is null) return;
        var name = _extSourceName.Text?.Trim() ?? string.Empty;
        var uri = _extSourceUri.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(uri))
        {
            _bindings.Set("NativeExtStatus", "A source name and GitHub repository URL are required.");
            return;
        }
        var isPrivate = ReadBool("NativeExtPrivate");
        var account = _extConnectedAccount.Text?.Trim();
        var modeIdx = ReadInt("NativeExtUpdateModeIndex", 1);
        var mode = modeIdx >= 0 && modeIdx < ExtensionUpdateModeNames.Length &&
            Enum.TryParse<ExtensionUpdateMode>(ExtensionUpdateModeNames[modeIdx], true, out var parsed)
            ? parsed : ExtensionUpdateMode.Notify;
        await _extensionManager.AddSourceAsync(new ExtensionSource(Guid.NewGuid(), ExtensionSourceType.GitHubRepository, name, uri, null,
            isPrivate, string.IsNullOrWhiteSpace(account) ? null : account, mode, true, null, null), token);
        _extSourceName.Text = string.Empty;
        _extSourceUri.Text = string.Empty;
        _extConnectedAccount.Text = string.Empty;
        await RefreshNativeExtensionsAsync(token);
        _bindings.Set("NativeExtStatus", "GitHub repository source added. Refresh it to discover packages.");
    }

    private async Task RefreshSelectedNativeExtensionSourceAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeExtSourceIndex", -1);
        if (_extensionManager is null || idx < 0 || idx >= _extSources.Count) return;
        var source = _extSources[idx];
        _bindings.Set("NativeExtStatus", "Refreshing repository manifest…");
        _extAvailable = await _extensionManager.RefreshAsync(source.Id, token);
        ClearInstallReview();
        await RefreshNativeExtensionsAsync(token);
        _bindings.Set("NativeExtStatus", $"Discovered {_extVisibleAvailable.Count} validated package(s) from {source.DisplayName}.");
    }

    private async Task RemoveSelectedNativeExtensionSourceAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeExtSourceIndex", -1);
        if (_extensionManager is null || idx < 0 || idx >= _extSources.Count) return;
        var source = _extSources[idx];
        await _extensionManager.RemoveSourceAsync(source.Id, token);
        _extAvailable = _extAvailable.Where(p => p.SourceId != source.Id).ToArray();
        await RefreshNativeExtensionsAsync(token);
    }

    private void ClearInstallReview()
    {
        _installReview = null;
        _bindings.Set("NativeInstallVisible", false);
        _bindings.Set("NativeInstallKey", string.Empty);
    }

    private async Task ConfirmInstallAsync(string key, CancellationToken token)
    {
        if (_extensionManager is null || _installReview is not { } review || review.Key != key) return;
        ClearInstallReview();
        var package = review.Package;
        // A new discovery, even with the same package ID, requires its own review.
        if (!_extVisibleAvailable.Any(p => ReferenceEquals(p, package)) ||
            !_extAvailable.Any(p => ReferenceEquals(p, package)) ||
            !_extSources.Any(s => s.Id == package.SourceId) ||
            !MatchesCurrentExtensionScope(package.Manifest.PackageType) ||
            review.Permissions != package.Manifest.RequestedPermissions)
        {
            SetConnectorFeedback("This package changed. Review it again before installing.");
            return;
        }
        token.ThrowIfCancellationRequested();
        await _extensionManager.InstallAsync(package, review.Permissions, token);
        await RefreshNativeExtensionsAsync(token);
        SetConnectorFeedback($"{package.Manifest.DisplayName} installed. Enable it separately when ready.");
    }

    private async Task ToggleSelectedNativeExtensionAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeExtInstalledIndex", -1);
        if (_extensionManager is null || idx < 0 || idx >= _extVisibleInstalled.Count) return;
        var package = _extVisibleInstalled[idx];
        await _extensionManager.SetEnabledAsync(package.Id, !package.IsEnabled, token);
        await RefreshNativeExtensionsAsync(token);
    }

    private async Task UninstallSelectedNativeExtensionAsync(CancellationToken token)
    {
        var idx = ReadInt("NativeExtInstalledIndex", -1);
        if (_extensionManager is null || idx < 0 || idx >= _extVisibleInstalled.Count) return;
        var package = _extVisibleInstalled[idx];
        if (_extUninstallConfirmId != package.Id)
        {
            _extUninstallConfirmId = package.Id;
            _bindings.Set("NativeExtUninstallLabel", "Confirm uninstall");
            _bindings.Set("NativeExtStatus", $"Confirm uninstalling {package.Manifest.DisplayName}.");
            return;
        }
        await _extensionManager.UninstallAsync(package.Id, token);
        _extUninstallConfirmId = null;
        await RefreshNativeExtensionsAsync(token);
    }

    private async Task RefreshNativeServiceConnectionsAsync(CancellationToken token)
    {
        if (_serviceConnections is null)
        {
            PublishServiceConnections("Connected service accounts are unavailable in this session.");
            return;
        }
        await _serviceConnections.RefreshCommand.ExecuteAsync();
        if (!token.IsCancellationRequested && IsAlive)
            PublishServiceConnections("Connection status is up to date.");
    }

    private async Task ToggleCalendarServiceAsync(CalendarProviderKind kind, bool connect)
    {
        if (_serviceConnections is null) return;
        var service = _serviceConnections.Services.FirstOrDefault(s => s.Kind == kind);
        if (service is null || (connect ? !service.CanConnect : !service.CanDisconnect))
        {
            SetConnectorFeedback("This connection is unavailable. Refresh your connections and try again.");
            return;
        }
        if (connect) await _serviceConnections.ConnectServiceCommand.ExecuteAsync(service);
        else await _serviceConnections.DisconnectServiceCommand.ExecuteAsync(service);
        if (!IsAlive) return;
        PublishServiceConnections(service.Status);
        SetConnectorFeedback(service.IsConnected == connect && !service.RequiresReconnect
            ? (connect ? $"Connected to {service.DisplayName}." : $"Disconnected from {service.DisplayName}.")
            : "The connection could not be updated. Check the account and try again.");
    }

    private async Task ManageMcpConnectionAsync(Guid id, bool remove)
    {
        if (_serviceConnections is null) return;
        var conn = _serviceConnections.ExternalConnections.FirstOrDefault(c => c.Id == id);
        if (conn is null) return;
        if (remove) await _serviceConnections.RemoveExternalConnectionCommand.ExecuteAsync(conn);
        else await _serviceConnections.RefreshExternalConnectionCommand.ExecuteAsync(conn);
        PublishServiceConnections(remove ? $"{conn.DisplayName} removed." : conn.Detail);
    }

    private void PublishServiceConnections(string status)
    {
        _bindings.Set("NativeServiceConnectionsStatus", status);
        var services = _serviceConnections?.Services
            .Where(s => s.IsConnected || s.IsConfigured || DebugPreferences?.Current?.Value.Enabled == true)
            .Select(s => new Dictionary<string, object?>
        {
            ["Kind"] = s.Kind.ToString(),
            ["Name"] = s.DisplayName,
            ["Summary"] = $"{s.ConnectionLabel} · {s.AccountLabel}",
            ["Status"] = s.CanConnect ? s.PermissionLabel : s.Status,
            ["Connected"] = s.CanDisconnect,
            ["ConnectLabel"] = s.ConnectActionLabel,
            ["CanConnect"] = s.CanConnect
        }).ToArray() ?? [];
        _bindings.Set("NativeCalendarServices", services);
        _bindings.Set("HasNativeCalendarServices", services.Length > 0);

        var mcps = _serviceConnections?.ExternalConnections.Select(c => new Dictionary<string, object?>
        {
            ["Id"] = c.Id.ToString("D"),
            ["Name"] = c.DisplayName,
            ["Summary"] = $"{c.ProviderLabel} · {c.ConnectionLabel} · {c.TransportLabel}",
            ["Status"] = c.Detail
        }).ToArray() ?? [];
        _bindings.Set("NativeMcpConnections", mcps);
        _bindings.Set("HasNativeMcpConnections", mcps.Length > 0);
    }

    private static string FormatSizeBytes(long bytes)
        => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GB"
            : bytes >= 1024L * 1024 ? $"{bytes / (1024d * 1024):0.##} MB"
            : $"{bytes / 1024d:0.##} KB";
}
