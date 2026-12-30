using System.Globalization;
using Avalonia.Threading;
using Dulche.Runtime;
using Haven.Application;
using CapabilityFacts = global::Haven.Core.ModelCapabilityEvidence;
using EvidenceSource = global::Haven.Core.ModelEvidenceSource;
using Haven.Desktop.Services;
using HavenOS.Home;
using HavenOS.Home.Discover;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// V7 V7 Model Hub profile editor (s13.C.3–C.4 and s13.C.14), hosted in Home's Models
/// destination. It edits the real profile-owned record and the saved context policy; it never
/// invents a provider-native level, a loaded model or an applied runtime allocation.
/// </summary>
public sealed partial class HomeDiscoverPage
{
    private readonly IHomeModelProfileRepository? _modelProfiles;
    private readonly IHomeModelContextPolicyRepository? _contextPolicies;
    private readonly IHomeModelMeshPreferenceRepository? _meshPreferences;
    private readonly IHomeModelResponsePreferenceRepository? _responsePreferences;
    private readonly IHomeModelRoleSettingsRepository? _roleSettings;
    private readonly IHomeModelInferenceSettingsRepository? _inferenceSettings;
    private readonly Func<CancellationToken, Task<HomeModelInferenceDevicePool?>>? _inferenceDevicePool;
    private readonly IHomeModelResponseSettingsRepository? _responseSettings;
    private readonly IHomeModelAdvancedInferenceSettingsRepository? _advancedInferenceSettings;
    private readonly IHomeModelPermissionSettingsRepository? _permissionSettings;
    private readonly Func<CancellationToken, Task<AuthenticatedResourceActor?>>? _currentProfile;
    private readonly IHomeModelApplicationRepository? _modelApplications;
    private readonly IHomeModelApplicationSessionSource? _applicationSessions;

    private HomeDiscoverModel? _profileModel;
    private HomeModelProfileRecord? _profileRecord;
    private HomeModelContextPolicyRecord? _profileContext;
    private HomeModelContextPolicyMode? _profileContextMode;
    private int? _profileContextTokens;
    private string? _typedContextTokens;
    private bool CanSetRemoteBudget => _profileModel?.Locality == HomeDiscoverLocality.Cloud;
    private bool ContextIsEstimated => _profileModel?.Evidence?.Context == EvidenceSource.Estimated;
    private bool CanConfigureContext => _profileModel?.ContextLimit is > 0 || CanSetRemoteBudget;
    private string _profileName = string.Empty;
    private string _profileDescription = string.Empty;
    private string _profileRoleDescription = string.Empty;
    private string _profileModelNickname = string.Empty;
    private string _profileUserNickname = string.Empty;
    private bool _profileShowInPicker = true;
    private bool? _profileTools, _profileVision;
    private bool HasCapabilityRoute => _profileModel?.Evidence?.Route is { Length: 64 };
    private bool CanRequestCapability(bool? detected) => detected == true ||
        detected is null && _profileModel?.Locality == HomeDiscoverLocality.Cloud;

    private global::Haven.Core.ModelCapabilityPreference? CapabilityDraft()
    {
        if (_profileModel?.Evidence?.Route is not { Length: 64 } key)
            return _profileRecord?.CapabilityPreference;
        if (!_profileTools.HasValue && !_profileVision.HasValue) return null;
        return new(key, _profileTools, _profileVision);
    }
    private bool _profileRoleSettingsOpen;
    private string _profilePage = "general";
    private bool _profileContextEditing;
    private bool _profileBusy;
    private string _profileDetailsOrigin = "details";
    private string? _profileStatus;
    private string? _profileContextStatus;
    private HomeModelMeshPreferenceRecord? _profileMesh;
    private bool _profileMeshSyncWeights;
    private bool _profileMeshRemoteEndpoint;
    private bool _profileMeshOpen;
    private string? _profileMeshStatus;
    private HomeModelResponsePreferenceRecord? _profileResponse;
    private HomeModelMemoryMode _profileMemory = HomeModelMemoryMode.On;
    private string _profilePersonality = string.Empty;
    private string _profileInstructions = string.Empty;
    private string? _profileResponseStatus;
    private bool _profileAdvancedRoleOpen;
    private HomeModelRoleSettingsRecord? _profileRoleSettings;
    private bool _profileRoleEnabled;
    private HomeModelRoleType _profileRoleType = HomeModelRoleType.Default;
    private string _profileRoleInstructions = string.Empty;
    private HomeModelRoleLoadTrigger _profileRoleLoadTrigger = HomeModelRoleLoadTrigger.Automatically;
    private string _profileRoleLoadCondition = string.Empty;
    private bool _profileRoleAssignment;
    private HomeModelCoordinationChoice _profileMentor = HomeModelCoordinationChoice.None;
    private HomeModelCoordinationChoice _profileCoordinator = HomeModelCoordinationChoice.None;
    private int _profileIndependence = 50;
    private HomeModelRoleReviewRequirement _profileReview = HomeModelRoleReviewRequirement.Automatically;
    private string _profileEscalation = string.Empty;
    private HomeModelRoleUnloadTrigger _profileUnloadTrigger = HomeModelRoleUnloadTrigger.Automatically;
    private int _profileInactivityMinutes = 15;
    private int _profileRolePriority = 50;
    private bool _profileResourcePreemption;
    private bool _profileBackgroundExecution;
    private int _profileMaximumInstances = 1;
    private string? _profileRoleStatus;
    private bool _profileInferenceOpen;
    private HomeModelInferenceSettingsRecord? _profileInferenceSettings;
    private HomeModelInferenceDefaultsRecord? _profileInferenceDefaults;
    private HomeModelInferenceDevicePool? _profileInferencePool;
    private bool _profileInferenceInherit = true;
    private HomeModelInferencePreferences? _inferenceOverride;
    private HomeModelInferenceEngine? _profileInferenceEngine;
    private string[] _profileInferenceDevices = [];
    private long? _profileInferenceVramLimit;
    private long? _profileInferenceRamLimit;
    private long _profileInferenceRamHeadroom;
    private long _profileInferenceVramHeadroom;
    private string? _profileInferenceStatus;
    private bool _profileInferenceUpdatingDevices;
    private HomeModelResponseSettingsRecord? _profileResponseSettings;
    private bool _profileResponseSettingsOpen;
    private long? _profileOutputLimit;
    private decimal? _profileTemperature;
    private bool _profileRepeatReasoning;
    private decimal? _profileRepetitionPenalty;
    private HomeModelSystemPromptMode _profileSystemPromptMode = HomeModelSystemPromptMode.AppDefault;
    private string _profileSystemPromptOverride = string.Empty;
    private string? _profileResponseSettingsStatus;
    private HomeModelAdvancedInferenceSettingsRecord? _profileAdvancedInferenceSettings;
    private bool _profileAdvancedInferenceOpen;
    private HomeModelKvCacheMode _profileKvCacheMode = HomeModelKvCacheMode.Auto;
    private long? _profileKvCacheLimit;
    private bool _profileExpertCache;
    private bool _profileSpeculativeDecoding;
    private bool _profileLoraEnabled;
    private string[] _profileLoraAdapters = [];
    private bool _profileOptimiseSpeeds;
    private string? _profileAdvancedInferenceStatus;
    private HomeModelPermissionSettingsRecord? _profilePermissionSettings;
    private bool _profilePermissionOpen;
    private HomeModelPermissionLists _profilePermissionLists = HomeModelPermissionLists.Empty;
    private string _profilePermissionTool = string.Empty;
    private string _profilePermissionAction = string.Empty;
    private string _profilePermissionResource = string.Empty;
    private HomeModelPermissionScope? _profilePermissionPendingScope;
    private HomeModelPermissionVerdict? _profilePermissionCurrentResult;
    private bool _profilePermissionGateVisible;
    private string? _profilePermissionStatus;
    private long _profileEpoch;
    private HomeModelApplicationAttempt? _profileApplication;
    private IReadOnlyList<HomeModelApplicationAttempt> _profileApplicationHistory = [];
    private IReadOnlyList<HomeModelApplicationSession> _profileApplicationSessions = [];
    private bool _profileApplicationAvailable;
    private bool _profileApplicationBusy;
    private string? _profileApplicationStatus;

    private bool IsProfileView => _view == "profile";
    private bool HasProfileRepositories => _modelProfiles is not null && _contextPolicies is not null && _currentProfile is not null;

    private bool ProfileModelCurrent => !_disposed && !_work.IsRetiring && _active &&
        _profileModel is { } model && _catalogueModels.Any(current => ReferenceEquals(current, model));

    private bool ProfileSaveAvailable => IsProfileView && ProfileModelCurrent && HasProfileRepositories &&
        !_profileBusy && !_profileContextEditing;

    private bool? ModelProfileActionAvailable(string command) => command switch
    {
        "models.profile" => !_disposed && !_work.IsRetiring && _active && !_profileBusy &&
            (_view is "details" or "local-details") && _inspectedModel is not null,
        "models.profile-close" => IsProfileView && !_profileBusy,
        "models.profile-general" or "models.profile-behaviour" or "models.profile-runtime" or "models.profile-access"
            => IsProfileView && !_profileBusy,
        "models.profile-role-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-show-in-picker" => ProfileSaveAvailable,
        "models.profile-tools-on" => ProfileSaveAvailable && HasCapabilityRoute &&
            CanRequestCapability(_profileModel?.Evidence?.DetectedTools),
        "models.profile-vision-on" => ProfileSaveAvailable && HasCapabilityRoute &&
            CanRequestCapability(_profileModel?.Evidence?.DetectedVision),
        "models.profile-tools-auto" or "models.profile-tools-off" or "models.profile-vision-auto" or
            "models.profile-vision-off" => ProfileSaveAvailable && HasCapabilityRoute,
        "models.profile-save" => ProfileSaveAvailable && EvaluateProfile().Succeeded &&
            EvaluateProfileNicknames().Succeeded,
        "models.profile-apply" => IsProfileView && ProfileModelCurrent && !_profileBusy &&
            !_profileApplicationBusy && _modelApplications is not null && _applicationSessions is not null &&
            _profileApplicationAvailable && _profileApplication?.Phase is not
                (HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying),
        "models.profile-application-retry" => IsProfileView && ProfileModelCurrent && !_profileBusy &&
            !_profileApplicationBusy && _modelApplications is not null && _applicationSessions is not null &&
            _profileApplicationAvailable && _profileApplication is
                { Phase: HomeModelApplicationPhase.Failed or HomeModelApplicationPhase.Partial } retry &&
            retry.HasUnresolved,
        "models.profile-context-auto" => ProfileContextChoiceAvailable && _profileModel?.ContextLimit is > 0,
        "models.profile-context-manual" => ProfileContextChoiceAvailable,
        "models.profile-context-step" => ProfileContextTokensAvailable && _profileModel?.ContextLimit is { } stepCapacity &&
            (HomeModelContextPolicy.CanStep(ProfileContextTokensValue, stepCapacity, 1) ||
             HomeModelContextPolicy.CanStep(ProfileContextTokensValue, stepCapacity, -1)),
        "models.profile-context-save" => ProfileContextSaveAvailable,
        "models.profile-context-edit" => IsProfileView && ProfileModelCurrent && HasProfileRepositories &&
            !_profileBusy && _profileContext is not null && !_profileContextEditing,
        "models.profile-context-cancel" => IsProfileView && ProfileModelCurrent && !_profileBusy && _profileContextEditing,
        "models.profile-mesh-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-mesh-weights" or "models.profile-mesh-endpoint" => IsProfileView &&
            ProfileModelCurrent && _meshPreferences is not null && !_profileBusy,
        "models.profile-memory" or "models.profile-response-save" => IsProfileView &&
            ProfileModelCurrent && _responsePreferences is not null && !_profileBusy,
        "models.profile-advanced-role-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-role-enabled" or "models.profile-role-assignment" or
            "models.profile-role-preemption" or "models.profile-role-background" or
            "models.profile-role-type" or "models.profile-role-load" or "models.profile-role-unload" or
            "models.profile-role-review" or "models.profile-role-mentor" or
            "models.profile-role-coordinator" => ProfileRoleSettingsAvailable,
        "models.profile-role-save" => ProfileRoleSettingsAvailable && EvaluateRoleSettings().Succeeded,
        "models.profile-inference-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-inference-engine" or "models.profile-inference-inherit" => ProfileInferenceAvailable,
        "models.profile-inference-save" => ProfileInferenceAvailable &&
            EvaluateInferenceSettings().Succeeded && EvaluateInferenceEngineSupport().Support !=
            HomeModelEngineSupport.Unsupported,
        "models.profile-inference-save-defaults" => ProfileInferenceAvailable &&
            EvaluateInferenceSettings().Succeeded && EvaluateInferenceEngineSupport().Support !=
            HomeModelEngineSupport.Unsupported,
        "models.profile-response-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-response-setting" => ProfileResponseSettingsAvailable,
        "models.profile-response-repeat" => ProfileResponseSettingsAvailable,
        "models.profile-response-settings-save" => ProfileResponseSettingsAvailable &&
            EvaluateResponseSettings().Succeeded,
        "models.profile-advanced-inference-settings" => IsProfileView && ProfileModelCurrent && !_profileBusy,
        "models.profile-advanced-inference-kv-cache" => AdvancedInferenceAvailable,
        "models.profile-advanced-inference-expert-cache" => AdvancedInferenceAvailable &&
            (_profileInferenceEngine == HomeModelInferenceEngine.Thunder || _profileExpertCache),
        "models.profile-advanced-inference-speculative" or
            "models.profile-advanced-inference-lora" or
            "models.profile-advanced-inference-optimise" => AdvancedInferenceAvailable,
        "models.profile-advanced-inference-save" => AdvancedInferenceAvailable &&
            EvaluateAdvancedInference().Succeeded,
        "models.profile-advanced-permission-options" => IsProfileView && ProfileModelCurrent &&
            !_profileBusy,
        "models.profile-permission-check" => PermissionSettingsAvailable,
        "models.profile-permission-gate" => PermissionSettingsAvailable &&
            _profilePermissionGateVisible && _profilePermissionPendingScope is not null,
        "models.profile-permission-save" => PermissionSettingsAvailable &&
            HomeModelPermissionSettingsEditor.Validate(_profilePermissionLists).Succeeded,
        _ => null,
    };

    private bool PermissionSettingsAvailable => IsProfileView && ProfileModelCurrent &&
        _permissionSettings is not null && !_profileBusy;

    private bool ProfileResponseSettingsAvailable => IsProfileView && ProfileModelCurrent &&
        _responseSettings is not null && !_profileBusy;

    private bool AdvancedInferenceAvailable => IsProfileView && ProfileModelCurrent &&
        _advancedInferenceSettings is not null && !_profileBusy;

    private bool ProfileInferenceAvailable => IsProfileView && ProfileModelCurrent &&
        _inferenceSettings is not null && !_profileBusy;

    private bool ProfileRoleSettingsAvailable => IsProfileView && ProfileModelCurrent &&
        _roleSettings is not null && !_profileBusy;

    private bool ProfileContextChoiceAvailable => IsProfileView && ProfileModelCurrent && HasProfileRepositories &&
        !_profileBusy && CanConfigureContext;

    private bool ProfileContextTokensAvailable => ProfileContextChoiceAvailable &&
        _profileContextMode == HomeModelContextPolicyMode.Manual;

    private bool ProfileContextSaveAvailable => ProfileContextChoiceAvailable && !_profileBusy &&
        EvaluateProfileContext() is { Succeeded: true };

    private int ProfileContextTokensValue => _profileContextTokens ??
        HomeModelContextPolicy.InitialManualTokens(_profileModel?.ContextLimit) ?? 0;

    private HomeModelContextPolicyDecision? EvaluateProfileContext()
    {
        if (_profileModel is null || !CanConfigureContext || _profileContextMode is not { } mode) return null;
        return HomeModelContextPolicy.EvaluateProfile(new(mode,
            mode == HomeModelContextPolicyMode.Manual ? ProfileContextTokensValue : null),
            _profileModel.ContextLimit, CanSetRemoteBudget, ContextIsEstimated);
    }

    private HomeModelProfileValidation EvaluateProfile() =>
        HomeModelProfileEditor.Validate(_profileName, _profileDescription, _profileRoleDescription);

    private HomeModelNicknameValidation EvaluateProfileNicknames() =>
        HomeModelNicknameEditor.Validate(_profileModelNickname, _profileUserNickname);

    private ValueTask DispatchModelProfileAsync(string command, object? parameter, CancellationToken token) =>
        new(RunDiscoverAsync(async cancellation =>
        {
            if (_disposed || !_active || _work.IsRetiring) return;
            switch (command)
            {
                case "models.profile":
                    // The local Details page also has a model selector. Bind
                    // the profile to its current identity, never the last card.
                    if (_view == "local-details")
                        _inspectedModel = _catalogueModels.FirstOrDefault(item =>
                            item.Identity.ProviderId == DulcheSocketModelProvider.ProviderId &&
                            item.Identity.ModelId == _dulche?.CurrentModelId);
                    var model = parameter as HomeDiscoverModel ?? _inspectedModel;
                    if (model is null || !_catalogueModels.Any(current => ReferenceEquals(current, model)) ||
                        !ReferenceEquals(model, _inspectedModel))
                    { SetDiscoverValue(_status, "Text", "This model entry changed. Inspect its current details again."); return; }
                    PrepareModelProfile(model, _view);
                    ShowView("profile");
                    await ReadModelProfileAsync(++_profileEpoch, cancellation);
                    break;
                case "models.profile-open":
                    if (parameter is SavedProfileRow savedRow) await OpenSavedProfileAsync(savedRow, cancellation);
                    break;
                case "models.profile-close":
                    _profileEpoch++;
                    _profileContextEditing = false;
                    _profileBusy = false;
                    ShowView(_profileDetailsOrigin);
                    break;
                case "models.profile-general":
                case "models.profile-behaviour":
                case "models.profile-runtime":
                case "models.profile-access":
                    _profilePage = command["models.profile-".Length..];
                    RefreshModelProfile();
                    break;
                case "models.profile-role-settings":
                    _profileRoleSettingsOpen = !_profileRoleSettingsOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-tools-auto" or "models.profile-tools-on" or "models.profile-tools-off":
                case "models.profile-vision-auto" or "models.profile-vision-on" or "models.profile-vision-off":
                    if (ModelProfileActionAvailable(command) != true) break;
                    bool? choice = command.EndsWith("-auto", StringComparison.Ordinal) ? null :
                        command.EndsWith("-on", StringComparison.Ordinal);
                    if (command.StartsWith("models.profile-tools-", StringComparison.Ordinal)) _profileTools = choice;
                    else _profileVision = choice;
                    _profileStatus = "Choose Save profile to apply these preferences for this connection.";
                    RefreshModelProfile();
                    break;
                case "models.profile-show-in-picker":
                    _profileShowInPicker = !_profileShowInPicker;
                    RefreshModelProfile();
                    break;
                case "models.profile-save":
                    await SaveModelProfileAsync(cancellation);
                    break;
                case "models.profile-context-auto":
                    SelectProfileContextMode(HomeModelContextPolicyMode.Auto);
                    break;
                case "models.profile-context-manual":
                    SelectProfileContextMode(HomeModelContextPolicyMode.Manual);
                    break;
                case "models.profile-context-step":
                    if (HomeModelContextPolicy.TryReadStep(parameter, out var direction)) StepProfileContext(direction);
                    break;
                case "models.profile-context-save":
                    await SaveProfileContextAsync(cancellation);
                    break;
                case "models.profile-context-edit":
                    BeginProfileContextEdit();
                    break;
                case "models.profile-context-cancel":
                    CancelProfileContextEdit();
                    break;
                case "models.profile-apply":
                    await StartProfileApplicationAsync(cancellation);
                    break;
                case "models.profile-application-retry":
                    await RetryProfileApplicationAsync(cancellation);
                    break;
                case "models.profile-mesh-settings":
                    _profileMeshOpen = !_profileMeshOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-mesh-weights":
                    _profileMeshSyncWeights = !_profileMeshSyncWeights;
                    await SaveProfileMeshAsync(cancellation);
                    break;
                case "models.profile-mesh-endpoint":
                    _profileMeshRemoteEndpoint = !_profileMeshRemoteEndpoint;
                    await SaveProfileMeshAsync(cancellation);
                    break;
                case "models.profile-memory":
                    if (parameter is string modeName && Enum.TryParse<HomeModelMemoryMode>(modeName, out var mode) &&
                        Enum.IsDefined(mode))
                    {
                        _profileMemory = mode;
                        _profileResponseStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-response-save":
                    await SaveProfileResponseAsync(cancellation);
                    break;
                case "models.profile-advanced-role-settings":
                    _profileAdvancedRoleOpen = !_profileAdvancedRoleOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-role-enabled":
                    _profileRoleEnabled = !_profileRoleEnabled;
                    _profileRoleStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-role-assignment":
                    _profileRoleAssignment = !_profileRoleAssignment;
                    _profileRoleStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-role-preemption":
                    _profileResourcePreemption = !_profileResourcePreemption;
                    _profileRoleStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-role-background":
                    _profileBackgroundExecution = !_profileBackgroundExecution;
                    _profileRoleStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-role-type":
                    if (parameter is string typeName && Enum.TryParse<HomeModelRoleType>(typeName, out var roleType) &&
                        Enum.IsDefined(roleType))
                    {
                        _profileRoleType = roleType;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-load":
                    if (parameter is string loadName &&
                        Enum.TryParse<HomeModelRoleLoadTrigger>(loadName, out var loadTrigger) &&
                        Enum.IsDefined(loadTrigger))
                    {
                        _profileRoleLoadTrigger = loadTrigger;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-unload":
                    if (parameter is string unloadName &&
                        Enum.TryParse<HomeModelRoleUnloadTrigger>(unloadName, out var unloadTrigger) &&
                        Enum.IsDefined(unloadTrigger))
                    {
                        _profileUnloadTrigger = unloadTrigger;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-review":
                    if (parameter is string reviewName &&
                        Enum.TryParse<HomeModelRoleReviewRequirement>(reviewName, out var review) &&
                        Enum.IsDefined(review))
                    {
                        _profileReview = review;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-mentor":
                    if (parameter is string mentorName &&
                        Enum.TryParse<HomeModelCoordinationChoice>(mentorName, out var mentor) &&
                        Enum.IsDefined(mentor))
                    {
                        _profileMentor = mentor;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-coordinator":
                    if (parameter is string coordinatorName &&
                        Enum.TryParse<HomeModelCoordinationChoice>(coordinatorName, out var coordinator) &&
                        Enum.IsDefined(coordinator))
                    {
                        _profileCoordinator = coordinator;
                        _profileRoleStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-role-save":
                    await SaveProfileRoleSettingsAsync(cancellation);
                    break;
                case "models.profile-inference-settings":
                    _profileInferenceOpen = !_profileInferenceOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-inference-engine":
                    if (!ProfileInferenceAvailable || parameter is not string engineName) break;
                    if (engineName == "Automatic") SetInferencePreference(ref _profileInferenceEngine, null);
                    else if (Enum.TryParse<HomeModelInferenceEngine>(engineName, out var engine) &&
                        Enum.IsDefined(engine) && CanRequestEngine(engine))
                        SetInferencePreference(ref _profileInferenceEngine, engine);
                    RefreshModelProfile();
                    break;
                case "models.profile-inference-inherit":
                    if (!ProfileInferenceAvailable) break;
                    if (_profileInferenceInherit)
                    {
                        _profileInferenceInherit = false;
                        if (_inferenceOverride is not null) LoadInferenceFields(_inferenceOverride);
                    }
                    else
                    {
                        if (EvaluateInferenceSettings().Succeeded)
                            _inferenceOverride = BuildProfileInferencePreferences();
                        _profileInferenceInherit = true;
                        LoadInferenceFields(_profileInferenceDefaults?.Preferences ?? HomeModelInferenceSettingsEditor.EmptyPreferences);
                    }
                    _profileInferenceStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-inference-save":
                    await SaveProfileInferenceAsync(cancellation);
                    break;
                case "models.profile-inference-save-defaults":
                    await SaveProfileInferenceDefaultsAsync(cancellation);
                    break;
                case "models.profile-response-settings":
                    _profileResponseSettingsOpen = !_profileResponseSettingsOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-response-setting":
                    if (parameter is string settingName &&
                        Enum.TryParse<HomeModelSystemPromptMode>(settingName, out var promptMode) &&
                        Enum.IsDefined(promptMode))
                    {
                        _profileSystemPromptMode = promptMode;
                        _profileResponseSettingsStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-response-settings-save":
                    await SaveProfileResponseSettingsAsync(cancellation);
                    break;
                case "models.profile-response-repeat":
                    _profileRepeatReasoning = !_profileRepeatReasoning;
                    _profileResponseSettingsStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-advanced-inference-settings":
                    _profileAdvancedInferenceOpen = !_profileAdvancedInferenceOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-advanced-inference-kv-cache":
                    if (parameter is string cacheName &&
                        Enum.TryParse<HomeModelKvCacheMode>(cacheName, out var cacheMode) &&
                        Enum.IsDefined(cacheMode))
                    {
                        _profileKvCacheMode = cacheMode;
                        _profileAdvancedInferenceStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-advanced-inference-expert-cache":
                    if (AdvancedInferenceAvailable &&
                        (_profileInferenceEngine == HomeModelInferenceEngine.Thunder || _profileExpertCache))
                    {
                        _profileExpertCache = !_profileExpertCache;
                        _profileAdvancedInferenceStatus = null;
                        RefreshModelProfile();
                    }
                    break;
                case "models.profile-advanced-inference-speculative":
                    _profileSpeculativeDecoding = !_profileSpeculativeDecoding;
                    _profileAdvancedInferenceStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-advanced-inference-lora":
                    _profileLoraEnabled = !_profileLoraEnabled;
                    _profileAdvancedInferenceStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-advanced-inference-optimise":
                    _profileOptimiseSpeeds = !_profileOptimiseSpeeds;
                    _profileAdvancedInferenceStatus = null;
                    RefreshModelProfile();
                    break;
                case "models.profile-advanced-inference-save":
                    await SaveProfileAdvancedInferenceAsync(cancellation);
                    break;
                case "models.profile-advanced-permission-options":
                    _profilePermissionOpen = !_profilePermissionOpen;
                    RefreshModelProfile();
                    break;
                case "models.profile-permission-check":
                    CheckProfilePermission();
                    break;
                case "models.profile-permission-gate":
                    if (parameter is string gateName &&
                        Enum.TryParse<HomeModelPermissionGateChoice>(gateName, out var gateChoice) &&
                        Enum.IsDefined(gateChoice))
                        ResolveProfilePermissionGate(gateChoice);
                    break;
                case "models.profile-permission-save":
                    await SaveProfilePermissionSettingsAsync(cancellation);
                    break;
            }
        }, token));

    private void PrepareModelProfile(HomeDiscoverModel model, string origin)
    {
        _profileDetailsOrigin = origin;
        _typedContextTokens = null;
        _profilePage = "general";
        _profileRoleSettingsOpen = false;
        _profileModel = model;
        _profileRecord = null;
        _profileContext = null;
        _profileContextMode = null;
        _profileContextTokens = null;
        _profileContextEditing = false;
        _profileName = model.DisplayName ?? model.Name;
        _profileDescription = string.Empty;
        _profileRoleDescription = string.Empty;
        _profileModelNickname = string.Empty;
        _profileUserNickname = string.Empty;
        _profileShowInPicker = true;
        _profileTools = _profileVision = null;
        _profileStatus = null;
        _profileContextStatus = null;
        _profileMesh = null;
        _profileMeshSyncWeights = false;
        _profileMeshRemoteEndpoint = false;
        _profileMeshStatus = null;
        _profileResponse = null;
        _profileMemory = HomeModelMemoryMode.On;
        _profilePersonality = string.Empty;
        _profileInstructions = string.Empty;
        _profileResponseStatus = null;
        _profileAdvancedRoleOpen = false;
        _profileRoleSettings = null;
        _profileRoleEnabled = false;
        _profileRoleType = HomeModelRoleType.Default;
        _profileRoleInstructions = string.Empty;
        _profileRoleLoadTrigger = HomeModelRoleLoadTrigger.Automatically;
        _profileRoleLoadCondition = string.Empty;
        _profileRoleAssignment = false;
        _profileMentor = HomeModelCoordinationChoice.None;
        _profileCoordinator = HomeModelCoordinationChoice.None;
        _profileIndependence = 50;
        _profileReview = HomeModelRoleReviewRequirement.Automatically;
        _profileEscalation = string.Empty;
        _profileUnloadTrigger = HomeModelRoleUnloadTrigger.Automatically;
        _profileInactivityMinutes = 15;
        _profileRolePriority = 50;
        _profileResourcePreemption = false;
        _profileBackgroundExecution = false;
        _profileMaximumInstances = 1;
        _profileRoleStatus = null;
        _profileInferenceOpen = false;
        _profileInferenceSettings = null;
        _profileInferenceDefaults = null;
        _profileInferencePool = null;
        _profileInferenceInherit = true;
        _inferenceOverride = null;
        _profileInferenceEngine = null;
        _profileInferenceDevices = [];
        _profileInferenceVramLimit = null;
        _profileInferenceRamLimit = null;
        _profileInferenceRamHeadroom = 0;
        _profileInferenceVramHeadroom = 0;
        _profileInferenceStatus = null;
        _profileResponseSettings = null;
        _profileResponseSettingsOpen = false;
        _profileOutputLimit = null;
        _profileTemperature = null;
        _profileRepeatReasoning = false;
        _profileRepetitionPenalty = null;
        _profileSystemPromptMode = HomeModelSystemPromptMode.AppDefault;
        _profileSystemPromptOverride = string.Empty;
        _profileResponseSettingsStatus = null;
        _profileAdvancedInferenceSettings = null;
        _profileAdvancedInferenceOpen = false;
        _profileKvCacheMode = HomeModelKvCacheMode.Auto;
        _profileKvCacheLimit = null;
        _profileExpertCache = false;
        _profileSpeculativeDecoding = false;
        _profileLoraEnabled = false;
        _profileLoraAdapters = [];
        _profileOptimiseSpeeds = false;
        _profileAdvancedInferenceStatus = null;
        _profilePermissionSettings = null;
        _profilePermissionOpen = false;
        _profilePermissionLists = HomeModelPermissionLists.Empty;
        _profilePermissionTool = string.Empty;
        _profilePermissionAction = string.Empty;
        _profilePermissionResource = string.Empty;
        _profilePermissionPendingScope = null;
        _profilePermissionCurrentResult = null;
        _profilePermissionGateVisible = false;
        _profilePermissionStatus = null;
        _profileApplication = null;
        _profileApplicationHistory = [];
        _profileApplicationSessions = [];
        _profileApplicationAvailable = false;
        _profileApplicationBusy = false;
        _profileApplicationStatus = null;
    }

    private async Task ReadModelProfileAsync(long epoch, CancellationToken token)
    {
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var model = _profileModel;
            if (model is null || !HasProfileRepositories)
            {
                _profileStatus = "Model profiles are unavailable in this view.";
                return;
            }
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (epoch != _profileEpoch || !_active) return;
            if (actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profileStatus = "Sign in to a local profile before editing a model profile.";
                return;
            }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var profileKey = HomeModelProfileRepository.ProfileKey(profileId, modelKey);
            _profileRecord = await AwaitDiscoverSourceAsync(_modelProfiles!.GetAsync(profileKey, token));
            if (epoch != _profileEpoch || !_active) return;
            ApplyProfileDraft(model);
            if (_meshPreferences is not null)
            {
                var meshKey = HomeModelMeshPreferenceRepository.ProfileKey(profileId, modelKey);
                try { _profileMesh = await AwaitDiscoverSourceAsync(_meshPreferences.GetAsync(meshKey, token)); }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException) { _profileMesh = null; _profileMeshStatus = "The saved Mesh preferences are invalid and were left unchanged."; }
                catch (InvalidOperationException) { _profileMesh = null; _profileMeshStatus = "Mesh preference state is unavailable right now."; }
                if (epoch != _profileEpoch || !_active) return;
            }
            ApplyProfileMesh();
            if (_responsePreferences is not null)
            {
                var responseKey = HomeModelResponsePreferenceRepository.ProfileKey(profileId, modelKey);
                try { _profileResponse = await AwaitDiscoverSourceAsync(_responsePreferences.GetAsync(responseKey, token)); }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException) { _profileResponse = null; _profileResponseStatus = "The saved response preferences are invalid and were left unchanged."; }
                catch (InvalidOperationException) { _profileResponse = null; _profileResponseStatus = "Response-preference state is unavailable right now."; }
                if (epoch != _profileEpoch || !_active) return;
            }
            ApplyProfileResponse();
            if (_roleSettings is not null)
            {
                var roleKey = HomeModelRoleSettingsRepository.ProfileKey(profileId, modelKey);
                try { _profileRoleSettings = await AwaitDiscoverSourceAsync(_roleSettings.GetAsync(roleKey, token)); }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException) { _profileRoleSettings = null; _profileRoleStatus = "The saved role settings are invalid and were left unchanged."; }
                catch (InvalidOperationException) { _profileRoleSettings = null; _profileRoleStatus = "Role-settings state is unavailable right now."; }
                if (epoch != _profileEpoch || !_active) return;
            }
            ApplyProfileRoleSettings();
            if (_inferenceSettings is not null)
            {
                var inferenceSettingsKey =
                    HomeModelInferenceSettingsRepository.ProfileKey(profileId, modelKey);
                var inferenceDefaultsKey =
                    HomeModelInferenceSettingsRepository.DefaultsKey(profileId);
                try
                {
                    _profileInferenceDefaults = await AwaitDiscoverSourceAsync(
                        _inferenceSettings.GetDefaultsAsync(inferenceDefaultsKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileInferenceDefaults = null;
                    _profileInferenceStatus =
                        "The saved global inference defaults are invalid and were left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profileInferenceDefaults = null;
                    _profileInferenceStatus = "Global inference-default state is unavailable right now.";
                }
                try
                {
                    _profileInferenceSettings = await AwaitDiscoverSourceAsync(
                        _inferenceSettings.GetAsync(inferenceSettingsKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileInferenceSettings = null;
                    _profileInferenceStatus =
                        "The saved inference settings are invalid and were left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profileInferenceSettings = null;
                    _profileInferenceStatus = "Inference-settings state is unavailable right now.";
                }
                if (_inferenceDevicePool is not null)
                {
                    try
                    {
                        _profileInferencePool = await AwaitDiscoverSourceAsync(
                            _inferenceDevicePool(token));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (InvalidOperationException)
                    {
                        _profileInferencePool = null;
                        _profileInferenceStatus =
                            "The eligible device pool could not be observed; no capacity is claimed.";
                    }
                    catch (IOException)
                    {
                        _profileInferencePool = null;
                        _profileInferenceStatus =
                            "The eligible device pool could not be observed; no capacity is claimed.";
                    }
                }
                if (epoch != _profileEpoch || !_active) return;
                ApplyProfileInference();
            }
            if (_responseSettings is not null)
            {
                var responseSettingsKey =
                    HomeModelResponseSettingsRepository.ProfileKey(profileId, modelKey);
                try
                {
                    _profileResponseSettings = await AwaitDiscoverSourceAsync(
                        _responseSettings.GetAsync(responseSettingsKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileResponseSettings = null;
                    _profileResponseSettingsStatus =
                        "The saved advanced response settings are invalid and were left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profileResponseSettings = null;
                    _profileResponseSettingsStatus =
                        "Advanced-response setting state is unavailable right now.";
                }
                if (epoch != _profileEpoch || !_active) return;
                ApplyProfileResponseSettings();
            }
            if (_advancedInferenceSettings is not null)
            {
                var advancedKey =
                    HomeModelAdvancedInferenceSettingsRepository.ProfileKey(profileId, modelKey);
                try
                {
                    _profileAdvancedInferenceSettings = await AwaitDiscoverSourceAsync(
                        _advancedInferenceSettings.GetAsync(advancedKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileAdvancedInferenceSettings = null;
                    _profileAdvancedInferenceStatus =
                        "The saved advanced inference settings are invalid and were left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profileAdvancedInferenceSettings = null;
                    _profileAdvancedInferenceStatus =
                        "Advanced-inference setting state is unavailable right now.";
                }
                if (epoch != _profileEpoch || !_active) return;
                ApplyProfileAdvancedInference();
            }
            if (_permissionSettings is not null)
            {
                var permissionKey =
                    HomeModelPermissionSettingsRepository.ProfileKey(profileId, modelKey);
                try
                {
                    _profilePermissionSettings = await AwaitDiscoverSourceAsync(
                        _permissionSettings.GetAsync(permissionKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profilePermissionSettings = null;
                    _profilePermissionStatus =
                        "The saved permission lists are invalid and were left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profilePermissionSettings = null;
                    _profilePermissionStatus = "Permission-list state is unavailable right now.";
                }
                if (epoch != _profileEpoch || !_active) return;
                ApplyProfilePermissionSettings();
            }
            if (model.ContextLimit is > 0 || model.Locality == HomeDiscoverLocality.Cloud)
            {
                var contextKey = HomeModelContextPolicyRepository.ProfileKey(profileId, modelKey);
                try
                {
                    _profileContext = await AwaitDiscoverSourceAsync(
                        _contextPolicies!.GetAsync(contextKey, token));
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileContext = null;
                    _profileContextStatus = "The saved context policy could not be read and was left unchanged. Set it again.";
                }
                catch (InvalidOperationException)
                {
                    _profileContext = null;
                    _profileContextStatus = "The saved context policy is unavailable right now. Retry when Home state is reachable.";
                }
                if (epoch != _profileEpoch || !_active) return;
                ApplyProfileContext(model);
            }
            if (_modelApplications is not null)
            {
                try
                {
                    _profileApplicationHistory = await AwaitDiscoverSourceAsync(
                        _modelApplications.ListAsync(profileId, modelKey, token));
                    _profileApplication = _profileApplicationHistory.FirstOrDefault(item =>
                            item.Phase is HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying)
                        ?? _profileApplicationHistory.FirstOrDefault();
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileApplicationHistory = [];
                    _profileApplication = null;
                    _profileApplicationStatus =
                        "The saved application history is invalid and was left unchanged.";
                }
                catch (InvalidOperationException)
                {
                    _profileApplicationHistory = [];
                    _profileApplication = null;
                    _profileApplicationStatus = "Application history is unavailable right now.";
                }
                if (epoch != _profileEpoch || !_active) return;
            }
            if (_applicationSessions is null)
            {
                _profileApplicationSessions = [];
                _profileApplicationAvailable = false;
                _profileApplicationStatus ??=
                    "No connected inference runtime reports affected sessions; nothing can be applied.";
            }
            else
            {
                try
                {
                    _profileApplicationSessions = await AwaitDiscoverSourceAsync(
                        _applicationSessions.ReadAffectedAsync(modelKey, "chat", token));
                    _profileApplicationAvailable = _profileApplicationSessions.Count > 0;
                    if (!_profileApplicationAvailable)
                        _profileApplicationStatus ??=
                            "No connected inference runtime reports affected sessions; nothing can be applied.";
                }
                catch (OperationCanceledException) { throw; }
                catch (InvalidDataException)
                {
                    _profileApplicationSessions = [];
                    _profileApplicationAvailable = false;
                    _profileApplicationStatus =
                        "The connected runtime reported an invalid affected scope; nothing was applied.";
                }
                catch (InvalidOperationException)
                {
                    _profileApplicationSessions = [];
                    _profileApplicationAvailable = false;
                    _profileApplicationStatus =
                        "The inference runtime is unavailable; no affected session was reported.";
                }
                if (epoch != _profileEpoch || !_active) return;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            if (epoch == _profileEpoch) _profileStatus = "The saved model profile is invalid and was left unchanged.";
        }
        catch (InvalidOperationException)
        {
            if (epoch == _profileEpoch) _profileStatus = "Model-profile state is unavailable right now.";
        }
        finally
        {
            if (epoch == _profileEpoch)
            {
                _profileBusy = false;
                RefreshModelProfile();
            }
        }
    }

    private void ApplyProfileDraft(HomeDiscoverModel model)
    {
        _profileName = _profileRecord?.DisplayName ?? model.DisplayName ?? model.Name;
        _profileDescription = _profileRecord?.Description ?? string.Empty;
        _profileRoleDescription = _profileRecord?.RoleDescription ?? string.Empty;
        _profileModelNickname = _profileRecord?.ModelNickname ?? string.Empty;
        _profileUserNickname = _profileRecord?.UserNickname ?? string.Empty;
        _profileShowInPicker = _profileRecord?.ShowInPicker ?? true;
        var choice = _profileRecord?.CapabilityPreference;
        if (choice?.Route != model.Evidence?.Route) choice = null;
        _profileTools = choice?.Tools;
        _profileVision = choice?.Vision;
        _profileContextEditing = false;
        _profileStatus = null;
    }

    private void ApplyProfileResponse()
    {
        _profileMemory = _profileResponse?.Memory ?? HomeModelMemoryMode.On;
        _profilePersonality = _profileResponse?.Personality ?? string.Empty;
        _profileInstructions = _profileResponse?.CustomInstructions ?? string.Empty;
    }

    private void ApplyProfileRoleSettings()
    {
        var saved = _profileRoleSettings;
        _profileRoleEnabled = saved?.RoleEnabled ?? false;
        _profileRoleType = saved?.RoleType ?? HomeModelRoleType.Default;
        _profileRoleInstructions = saved?.CustomRoleInstructions ?? string.Empty;
        _profileRoleLoadTrigger = saved?.LoadTrigger ?? HomeModelRoleLoadTrigger.Automatically;
        _profileRoleLoadCondition = saved?.CustomLoadCondition ?? string.Empty;
        _profileRoleAssignment = saved?.AllowModelAssignment ?? false;
        _profileMentor = saved?.PreferredMentor ?? HomeModelCoordinationChoice.None;
        _profileCoordinator = saved?.PreferredCoordinator ?? HomeModelCoordinationChoice.None;
        _profileIndependence = saved?.Independence ?? 50;
        _profileReview = saved?.ReviewRequirements ?? HomeModelRoleReviewRequirement.Automatically;
        _profileEscalation = saved?.EscalationConditions ?? string.Empty;
        _profileUnloadTrigger = saved?.UnloadTrigger ?? HomeModelRoleUnloadTrigger.Automatically;
        _profileInactivityMinutes = saved?.InactivityMinutes ?? 15;
        _profileRolePriority = saved?.RolePriority ?? 50;
        _profileResourcePreemption = saved?.AllowResourcePreemption ?? false;
        _profileBackgroundExecution = saved?.AllowBackgroundExecution ?? false;
        _profileMaximumInstances = saved?.MaximumInstances ?? 1;
    }

    private HomeModelRoleSettingsRecord BuildProfileRoleSettings(string profileId, string modelKey, long revision) =>
        new(HomeModelRoleSettingsRepository.ProfileKey(profileId, modelKey), profileId, modelKey,
            _profileRoleEnabled, _profileRoleType, _profileRoleInstructions, _profileRoleLoadTrigger,
            _profileRoleLoadCondition, _profileRoleAssignment, _profileMentor, _profileCoordinator,
            _profileIndependence, _profileReview, _profileEscalation, _profileUnloadTrigger,
            _profileInactivityMinutes, _profileRolePriority, _profileResourcePreemption,
            _profileBackgroundExecution, _profileMaximumInstances, revision);

    private HomeModelRoleSettingsValidation EvaluateRoleSettings()
    {
        var saved = _profileRoleSettings;
        return HomeModelRoleSettingsEditor.Validate(BuildProfileRoleSettings(
            saved?.ProfileId ?? string.Empty, saved?.ModelStableKey ?? string.Empty, saved?.Revision ?? 1));
    }

    private async Task SaveProfileRoleSettingsAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _roleSettings is null || _profileBusy) return;
        var draft = EvaluateRoleSettings();
        if (!draft.Succeeded) { _profileRoleStatus = draft.Explanation; RefreshModelProfile(); return; }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileRoleStatus = "Sign in to a local profile before saving advanced role settings."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var expected = _profileRoleSettings?.Revision ?? 0;
            var settings = BuildProfileRoleSettings(profileId, modelKey, expected + 1);
            var saved = await AwaitDiscoverSourceAsync(_roleSettings.SaveAsync(settings, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileRoleStatus = "The role settings changed elsewhere. Reopen the profile editor and try again.";
                ApplyProfileRoleSettings();
                return;
            }
            _profileRoleSettings = saved;
            ApplyProfileRoleSettings();
            _profileAdvancedRoleOpen = true;
            _profileRoleStatus = "Advanced role settings saved for this local profile. " +
                "Assignment and execution remain with the scheduler and runtime owners.";
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException) { _profileRoleStatus = "The saved role settings are invalid and were left unchanged."; }
        catch (InvalidOperationException) { _profileRoleStatus = "Role-settings state is unavailable right now."; }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private void ApplyProfileInference()
    {
        var effective = HomeModelInferenceSettingsEditor.Resolve(
            _profileInferenceSettings, _profileInferenceDefaults);
        _profileInferenceInherit = effective.Inherited;
        _inferenceOverride = _profileInferenceSettings?.Preferences;
        LoadInferenceFields(effective.Preferences);
        _profileInferenceOpen = false;
    }

    private void SetInferencePreference<T>(ref T current, T requested)
    {
        if (EqualityComparer<T>.Default.Equals(current, requested)) return;
        current = requested;
        _profileInferenceInherit = false;
        _profileInferenceStatus = null;
    }

    private void LoadInferenceFields(HomeModelInferencePreferences preferences)
    {
        _profileInferenceEngine = preferences.Engine;
        _profileInferenceDevices = preferences.IncludedDeviceIds ?? [];
        _profileInferenceVramLimit = preferences.VramLimitBytes;
        _profileInferenceRamLimit = preferences.SystemRamLimitBytes;
        _profileInferenceRamHeadroom = preferences.MinimumRamHeadroomBytes;
        _profileInferenceVramHeadroom = preferences.MinimumVramHeadroomBytes;
        if (_profileInferenceInherit && _profileInferenceDefaults is null &&
            _profileInferenceDevices.Length == 0 && _profileInferencePool is { } pool)
            _profileInferenceDevices = pool.Gpus.Select(gpu => gpu.DeviceId).ToArray();
    }

    private HomeModelInferencePreferences BuildProfileInferencePreferences() =>
        new(_profileInferenceEngine, _profileInferenceDevices, _profileInferenceVramLimit,
            _profileInferenceRamLimit, _profileInferenceRamHeadroom, _profileInferenceVramHeadroom);

    private HomeModelInferenceSettingsValidation EvaluateInferenceSettings() =>
        HomeModelInferenceSettingsEditor.Validate(BuildProfileInferencePreferences(),
            _profileInferencePool);

    private global::Haven.Core.ModelRuntimeAssignment? RuntimeAssignment =>
        _profileModel is { Locality: HomeDiscoverLocality.Local } model &&
        model.Identity.ProviderId == DulcheSocketModelProvider.ProviderId ? model.Evidence?.Assignment : null;

    private bool CanRequestEngine(HomeModelInferenceEngine engine) =>
        RuntimeAssignment is not { FixedEngine: true } route || route.Engine == engine.ToString();

    private HomeModelEngineDecision EvaluateInferenceEngineSupport()
    {
        var assignment = RuntimeAssignment;
        if (_profileInferenceEngine is not { } engine)
            return new(HomeModelEngineSupport.Unknown, assignment is { FixedEngine: true }
                ? $"Automatic uses {assignment.Engine}. This managed model has a fixed engine."
                : "Automatic uses the engine provided by the current connection.");
        if (assignment is { FixedEngine: true })
        {
            var allowed = HomeModelInferenceSettingsEditor.EngineOrder.Where(CanRequestEngine).ToArray();
            return HomeModelInferenceSettingsEditor.EvaluateEngine(engine, new HomeModelInferenceCapability(allowed));
        }
        if (assignment is { Loaded: true } && assignment.Engine == engine.ToString())
            return new(HomeModelEngineSupport.Supported, $"Dulche reports this model loaded with {engine}.");
        return HomeModelInferenceSettingsEditor.EvaluateEngine(engine, null);
    }

    private async Task SaveProfileInferenceAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _inferenceSettings is null || _profileBusy) return;
        var validation = EvaluateInferenceSettings();
        var engine = EvaluateInferenceEngineSupport();
        if (!validation.Succeeded || engine.Support == HomeModelEngineSupport.Unsupported)
        {
            _profileInferenceStatus = !validation.Succeeded ? validation.Explanation : engine.Explanation;
            RefreshModelProfile();
            return;
        }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profileInferenceStatus = "Sign in to a local profile before saving inference settings.";
                return;
            }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var key = HomeModelInferenceSettingsRepository.ProfileKey(profileId, modelKey);
            var expected = _profileInferenceSettings?.Revision ?? 0;
            // Retain a deliberate override when the user switches back to
            // inherited values. The active settings still follow the defaults.
            var requested = _profileInferenceInherit && _inferenceOverride is not null
                ? _inferenceOverride : BuildProfileInferencePreferences();
            var record = new HomeModelInferenceSettingsRecord(key, profileId, modelKey,
                _profileInferenceInherit, requested, expected + 1);
            var saved = await AwaitDiscoverSourceAsync(
                _inferenceSettings.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileInferenceStatus =
                    "The inference settings changed elsewhere. Reopen the profile editor and try again.";
                ApplyProfileInference();
                return;
            }
            _profileInferenceSettings = saved;
            ApplyProfileInference();
            _profileInferenceOpen = true;
            _profileInferenceStatus = _profileInferenceInherit
                ? "Saved. This model follows the global defaults."
                : "Saved for this model. Existing jobs keep their settings.";
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _profileInferenceStatus =
                "The saved inference settings are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _profileInferenceStatus = "Inference-settings state is unavailable right now.";
        }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private async Task SaveProfileInferenceDefaultsAsync(CancellationToken token)
    {
        if (_inferenceSettings is null || _profileBusy) return;
        var validation = EvaluateInferenceSettings();
        var engine = EvaluateInferenceEngineSupport();
        if (!validation.Succeeded || engine.Support == HomeModelEngineSupport.Unsupported)
        {
            _profileInferenceStatus = !validation.Succeeded ? validation.Explanation : engine.Explanation;
            RefreshModelProfile();
            return;
        }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profileInferenceStatus = "Sign in to a local profile before saving inference defaults.";
                return;
            }
            var key = HomeModelInferenceSettingsRepository.DefaultsKey(profileId);
            var expected = _profileInferenceDefaults?.Revision ?? 0;
            var record = new HomeModelInferenceDefaultsRecord(key, profileId,
                BuildProfileInferencePreferences(), expected + 1);
            var saved = await AwaitDiscoverSourceAsync(
                _inferenceSettings.SaveDefaultsAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileInferenceStatus =
                    "The global inference defaults changed elsewhere. Try again at a safe boundary.";
                ApplyProfileInference();
                return;
            }
            _profileInferenceDefaults = saved;
            ApplyProfileInference();
            _profileInferenceOpen = true;
            _profileInferenceStatus = "9to1 global inference defaults saved for this profile. " +
                HomeModelInferenceSettingsEditor.InheritanceExplanation;
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _profileInferenceStatus =
                "The saved global inference defaults are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _profileInferenceStatus = "Global inference-default state is unavailable right now.";
        }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private void ApplyProfileResponseSettings()
    {
        var saved = _profileResponseSettings;
        _profileOutputLimit = saved?.OutputLimitTokens;
        _profileTemperature = saved?.Temperature;
        _profileRepeatReasoning = saved?.RepeatReasoning ?? false;
        _profileRepetitionPenalty = saved?.RepetitionPenalty;
        _profileSystemPromptMode = saved?.SystemPromptMode ?? HomeModelSystemPromptMode.AppDefault;
        _profileSystemPromptOverride = saved?.SystemPromptOverride ?? string.Empty;
        _profileResponseSettingsOpen = false;
    }

    private void ApplyProfileAdvancedInference()
    {
        var preferences = _profileAdvancedInferenceSettings?.Preferences ??
            HomeModelAdvancedInferencePreferences.Empty;
        _profileKvCacheMode = preferences.KvCacheMode;
        _profileKvCacheLimit = preferences.KvCacheLimitTokens;
        _profileExpertCache = preferences.ExpertCacheEnabled;
        _profileSpeculativeDecoding = preferences.SpeculativeDecodingEnabled;
        _profileLoraEnabled = preferences.LoraAdaptersEnabled;
        _profileLoraAdapters = HomeModelAdvancedInferenceSettingsEditor.NormalizeAdapters(
            preferences.LoraAdapters);
        _profileOptimiseSpeeds = preferences.OptimiseSpeeds;
        _profileAdvancedInferenceOpen = false;
    }

    private HomeModelAdvancedInferencePreferences BuildProfileAdvancedInferencePreferences() =>
        new(_profileKvCacheMode, _profileKvCacheLimit, _profileExpertCache,
            _profileSpeculativeDecoding, _profileLoraEnabled, _profileLoraAdapters,
            _profileOptimiseSpeeds);

    private HomeModelAdvancedInferenceValidation EvaluateAdvancedInference() =>
        HomeModelAdvancedInferenceSettingsEditor.Validate(
            BuildProfileAdvancedInferencePreferences(), _profileInferenceEngine,
            new HomeModelAdvancedInferenceCapability(), _profileModel?.ContextLimit);

    private async Task SaveProfileAdvancedInferenceAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _advancedInferenceSettings is null || _profileBusy) return;
        var validation = EvaluateAdvancedInference();
        if (!validation.Succeeded)
        {
            _profileAdvancedInferenceStatus = validation.Explanation;
            RefreshModelProfile();
            return;
        }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profileAdvancedInferenceStatus =
                    "Sign in to a local profile before saving advanced inference settings.";
                return;
            }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var key = HomeModelAdvancedInferenceSettingsRepository.ProfileKey(profileId, modelKey);
            var expected = _profileAdvancedInferenceSettings?.Revision ?? 0;
            var record = new HomeModelAdvancedInferenceSettingsRecord(key, profileId, modelKey,
                _profileInferenceEngine, BuildProfileAdvancedInferencePreferences(),
                expected + 1);
            var saved = await AwaitDiscoverSourceAsync(
                _advancedInferenceSettings.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileAdvancedInferenceStatus =
                    "The advanced inference settings changed elsewhere. Reopen the profile editor " +
                    "and try again.";
                ApplyProfileAdvancedInference();
                return;
            }
            _profileAdvancedInferenceSettings = saved;
            ApplyProfileAdvancedInference();
            _profileAdvancedInferenceOpen = true;
            _profileAdvancedInferenceStatus =
                "Advanced inference settings saved for this local profile. " +
                HomeModelAdvancedInferenceSettingsEditor.KvCacheBoundary + " " +
                HomeModelAdvancedInferenceSettingsEditor.LoraBoundary;
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _profileAdvancedInferenceStatus =
                "The saved advanced inference settings are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _profileAdvancedInferenceStatus =
                "Advanced-inference setting state is unavailable right now.";
        }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private void ApplyProfilePermissionSettings()
    {
        _profilePermissionLists = HomeModelPermissionSettingsEditor.Normalize(
            _profilePermissionSettings?.Lists ?? HomeModelPermissionLists.Empty);
        _profilePermissionOpen = false;
        _profilePermissionPendingScope = null;
        _profilePermissionCurrentResult = null;
        _profilePermissionGateVisible = false;
        _profilePermissionStatus = null;
    }

    private HomeModelPermissionSettingsRecord BuildProfilePermissionSettings(string profileId,
        string modelKey, long revision) =>
        new(HomeModelPermissionSettingsRepository.ProfileKey(profileId, modelKey), profileId,
            modelKey, _profilePermissionLists, revision);

    private HomeModelPermissionValidation EvaluatePermissionSettings() =>
        HomeModelPermissionSettingsEditor.Validate(_profilePermissionLists);

    private void CheckProfilePermission()
    {
        if (!PermissionSettingsAvailable) return;
        var scope = new HomeModelPermissionScope(_profilePermissionTool.Trim(),
            _profilePermissionAction.Trim(), _profilePermissionResource.Trim());
        if (!HomeModelPermissionSettingsEditor.TryParse(
                HomeModelPermissionSettingsEditor.EntryKey(scope), out var normalized))
        {
            _profilePermissionPendingScope = null;
            _profilePermissionCurrentResult = null;
            _profilePermissionGateVisible = false;
            _profilePermissionStatus =
                "Name the requested tool, action and resource before checking a permission.";
            RefreshModelProfile();
            return;
        }
        var decision = HomeModelPermissionSettingsEditor.Evaluate(
            _profilePermissionLists, normalized);
        _profilePermissionPendingScope = normalized;
        _profilePermissionCurrentResult = decision.Verdict;
        _profilePermissionGateVisible = decision.Verdict == HomeModelPermissionVerdict.Ask;
        _profilePermissionStatus = decision.Explanation;
        RefreshModelProfile();
    }

    private void ResolveProfilePermissionGate(HomeModelPermissionGateChoice choice)
    {
        if (!PermissionSettingsAvailable || _profilePermissionPendingScope is not { } scope) return;
        var resolved = HomeModelPermissionSettingsEditor.ResolveGate(
            _profilePermissionLists, scope, choice);
        _profilePermissionLists = resolved.Lists;
        _profilePermissionCurrentResult = resolved.CurrentResult;
        _profilePermissionGateVisible = false;
        _profilePermissionStatus = resolved.Explanation;
        RefreshModelProfile();
    }

    private async Task SaveProfilePermissionSettingsAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _permissionSettings is null || _profileBusy) return;
        var validation = EvaluatePermissionSettings();
        if (!validation.Succeeded)
        {
            _profilePermissionStatus = validation.Explanation;
            RefreshModelProfile();
            return;
        }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profilePermissionStatus =
                    "Sign in to a local profile before saving permission lists.";
                return;
            }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var expected = _profilePermissionSettings?.Revision ?? 0;
            var record = BuildProfilePermissionSettings(profileId, modelKey, expected + 1);
            var saved = await AwaitDiscoverSourceAsync(
                _permissionSettings.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profilePermissionStatus =
                    "The permission lists changed elsewhere. Reopen the profile editor and try " +
                    "again.";
                ApplyProfilePermissionSettings();
                return;
            }
            _profilePermissionSettings = saved;
            ApplyProfilePermissionSettings();
            _profilePermissionOpen = true;
            _profilePermissionStatus =
                "Permission lists saved for this local profile. " +
                HomeModelPermissionSettingsEditor.Boundary + " " +
                HomeModelPermissionSettingsEditor.GateBoundary;
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _profilePermissionStatus =
                "The saved permission lists are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _profilePermissionStatus = "Permission-list state is unavailable right now.";
        }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private HomeModelResponseSettingsRecord BuildProfileResponseSettings(string profileId,
        string modelKey, long revision) =>
        new(HomeModelResponseSettingsRepository.ProfileKey(profileId, modelKey), profileId, modelKey,
            _profileOutputLimit, _profileTemperature, _profileRepeatReasoning,
            _profileRepetitionPenalty, _profileSystemPromptMode, _profileSystemPromptOverride,
            revision);

    private HomeModelResponseSettingsValidation EvaluateResponseSettings()
    {
        var saved = _profileResponseSettings;
        return HomeModelResponseSettingsEditor.Validate(BuildProfileResponseSettings(
            saved?.ProfileId ?? string.Empty, saved?.ModelStableKey ?? string.Empty,
            saved?.Revision ?? 1), new HomeModelResponseSettingsCapability());
    }

    private async Task SaveProfileResponseSettingsAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _responseSettings is null || _profileBusy) return;
        var validation = EvaluateResponseSettings();
        if (!validation.Succeeded)
        {
            _profileResponseSettingsStatus = validation.Explanation;
            RefreshModelProfile();
            return;
        }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            {
                _profileResponseSettingsStatus =
                    "Sign in to a local profile before saving advanced response settings.";
                return;
            }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var expected = _profileResponseSettings?.Revision ?? 0;
            var record = BuildProfileResponseSettings(profileId, modelKey, expected + 1);
            var saved = await AwaitDiscoverSourceAsync(
                _responseSettings.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileResponseSettingsStatus =
                    "The advanced response settings changed elsewhere. Reopen the profile editor and try again.";
                ApplyProfileResponseSettings();
                return;
            }
            _profileResponseSettings = saved;
            ApplyProfileResponseSettings();
            _profileResponseSettingsOpen = true;
            _profileResponseSettingsStatus = "Saved for this model. Existing replies keep their settings.";
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            _profileResponseSettingsStatus =
                "The saved advanced response settings are invalid and were left unchanged.";
        }
        catch (InvalidOperationException)
        {
            _profileResponseSettingsStatus = "Advanced-response setting state is unavailable right now.";
        }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private void ApplyProfileMesh()
    {
        _profileMeshSyncWeights = _profileMesh?.SyncWeightsAndProfile ?? false;
        _profileMeshRemoteEndpoint = _profileMesh?.RemoteEndpoint ?? false;
        _profileMeshOpen = false;
    }

    private void ApplyProfileContext(HomeDiscoverModel model)
    {
        var capacity = model.ContextLimit;
        _typedContextTokens = null;
        if (HomeModelContextPolicy.ForCurrentWindow(_profileContext, capacity, CanSetRemoteBudget, ContextIsEstimated) is { } saved)
        {
            _profileContext = saved;
            _profileContextMode = saved.Mode;
            _profileContextTokens = saved.Mode == HomeModelContextPolicyMode.Manual ? saved.EffectiveTokens : null;
            _profileContextEditing = false;
            _profileContextStatus = null;
            return;
        }
        // A policy that no longer fits the model's reported capacity is not confirmed here.
        // It is exposed as a correction choice with its real allocation and explanation.
        var manual = CanSetRemoteBudget && (capacity is not > 0 || model.InitialCloudBudget.HasValue);
        _profileContextMode = manual ? HomeModelContextPolicyMode.Manual :
            _profileContext?.Mode ?? HomeModelContextPolicyMode.Auto;
        _profileContextTokens = _profileContext is { Mode: HomeModelContextPolicyMode.Manual } stale
            ? stale.EffectiveTokens
            : model.InitialCloudBudget ?? HomeModelContextPolicy.InitialManualTokens(capacity);
        _profileContextEditing = false;
        _profileContextStatus = _profileContext is null ? null
            : capacity is > 0
                ? $"The saved {_profileContext.EffectiveTokens:N0}-token policy exceeds this model's reported {capacity.Value:N0}-token capacity; choose a supported allocation."
                : "The selected model reports no usable context capacity, so the saved policy cannot be confirmed.";
    }

    private void SelectProfileContextMode(HomeModelContextPolicyMode mode)
    {
        if (!CanConfigureContext || (mode == HomeModelContextPolicyMode.Auto && _profileModel?.ContextLimit is not > 0)) return;
        _profileContextEditing = _profileContext is not null;
        _profileContextMode = mode;
        if (mode == HomeModelContextPolicyMode.Manual)
            _profileContextTokens ??= HomeModelContextPolicy.InitialManualTokens(_profileModel?.ContextLimit);
        _profileContextStatus = null;
        RefreshModelProfile();
    }

    private void SetProfileContextTokens(int? tokens, string? text = null)
    {
        if (_profileContextMode != HomeModelContextPolicyMode.Manual) return;
        // Preserve the typed value even when it is unsupported so the explanation stays attached
        // to the same input rather than silently replacing the user's entry.
        _typedContextTokens = text;
        _profileContextTokens = tokens;
        _profileContextStatus = null;
        RefreshModelProfile();
    }

    private void StepProfileContext(int direction)
    {
        if (_profileModel?.ContextLimit is not > 0 || _profileContextMode != HomeModelContextPolicyMode.Manual) return;
        if (!HomeModelContextPolicy.TryStep(ProfileContextTokensValue, _profileModel.ContextLimit, direction, out var next)) return;
        SetProfileContextTokens(next);
    }

    private void BeginProfileContextEdit()
    {
        if (_profileContext is null) return;
        _typedContextTokens = null;
        _profileContextMode = _profileContext.Mode;
        _profileContextTokens = _profileContext.Mode == HomeModelContextPolicyMode.Manual
            ? _profileContext.EffectiveTokens
            : HomeModelContextPolicy.InitialManualTokens(_profileContext.ModelCapacity);
        _profileContextEditing = true;
        _profileContextStatus = null;
        RefreshModelProfile();
    }

    private void CancelProfileContextEdit()
    {
        _profileContextEditing = false;
        _profileContextStatus = null;
        if (_profileModel is { } model) ApplyProfileContext(model);
        RefreshModelProfile();
    }

    private async Task SaveProfileResponseAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _responsePreferences is null || _profileBusy) return;
        var validation = HomeModelResponsePreferenceEditor.Validate(
            _profileMemory, _profilePersonality, _profileInstructions);
        if (!validation.Succeeded)
        { _profileResponseStatus = validation.Explanation; RefreshModelProfile(); return; }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileResponseStatus = "Sign in to a local profile before saving response preferences."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var key = HomeModelResponsePreferenceRepository.ProfileKey(profileId, modelKey);
            var expected = _profileResponse?.Revision ?? 0;
            var record = new HomeModelResponsePreferenceRecord(key, profileId, modelKey, _profileMemory,
                validation.Personality ?? string.Empty, validation.CustomInstructions ?? string.Empty,
                expected + 1);
            var saved = await AwaitDiscoverSourceAsync(_responsePreferences.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileResponseStatus = "The response preferences changed elsewhere. Reopen the profile editor and try again.";
                ApplyProfileResponse();
                return;
            }
            _profileResponse = saved;
            ApplyProfileResponse();
            _profileResponseStatus = "Response preferences saved for this local profile.";
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException) { _profileResponseStatus = "The saved response preferences are invalid and were left unchanged."; }
        catch (InvalidOperationException) { _profileResponseStatus = "Response-preference state is unavailable right now."; }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private async Task SaveProfileMeshAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _meshPreferences is null || _profileBusy) return;
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileMeshStatus = "Sign in to a local profile before changing Mesh preferences."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var key = HomeModelMeshPreferenceRepository.ProfileKey(profileId, modelKey);
            var expected = _profileMesh?.Revision ?? 0;
            var record = new HomeModelMeshPreferenceRecord(key, profileId, modelKey,
                _profileMeshSyncWeights, _profileMeshRemoteEndpoint, expected + 1);
            var saved = await AwaitDiscoverSourceAsync(_meshPreferences.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileMeshStatus = "The Mesh preferences changed elsewhere. Reopen the profile editor and try again.";
                // Restore the durable choice rather than leaving a toggle that was never saved.
                ApplyProfileMesh();
                return;
            }
            _profileMesh = saved;
            ApplyProfileMesh();
            _profileMeshOpen = true;
            _profileMeshStatus = "Mesh preferences saved. " + HomeModelMeshPreferenceEditor
                .Validate(saved.SyncWeightsAndProfile, saved.RemoteEndpoint, false).Explanation;
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException) { _profileMeshStatus = "The saved Mesh preferences are invalid and were left unchanged."; }
        catch (InvalidOperationException) { _profileMeshStatus = "Mesh preference state is unavailable right now."; }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private async Task SaveModelProfileAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || !HasProfileRepositories || _profileBusy) return;
        var validation = EvaluateProfile();
        var nicknames = EvaluateProfileNicknames();
        if (!validation.Succeeded) { _profileStatus = validation.Explanation; RefreshModelProfile(); return; }
        if (!nicknames.Succeeded) { _profileStatus = nicknames.Explanation; RefreshModelProfile(); return; }
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileStatus = "Sign in to a local profile before saving a model profile."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var stableKey = HomeModelProfileRepository.ProfileKey(profileId, modelKey);
            var expected = _profileRecord?.Revision ?? 0;
            var record = new HomeModelProfileRecord(stableKey, profileId, modelKey,
                validation.DisplayName!, validation.Description ?? string.Empty,
                validation.RoleDescription ?? string.Empty, _profileShowInPicker, expected + 1,
                nicknames.ModelNickname, nicknames.UserNickname)
                { CapabilityPreference = CapabilityDraft() };
            var saved = await AwaitDiscoverSourceAsync(
                _modelProfiles!.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileStatus = "The model profile changed elsewhere. Reopen the profile editor and try again.";
                return;
            }
            _profileRecord = saved;
            ApplyProfileDraft(model);
            _profileStatus = "Profile saved. Refresh the catalogue to see the updated model capabilities.";
            await ReadSavedProfilesAsync(++_savedProfilesEpoch, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException) { _profileStatus = "The model profile is invalid and was left unchanged."; }
        catch (InvalidOperationException) { _profileStatus = "Model-profile state is unavailable right now."; }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private async Task SaveProfileContextAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || !HasProfileRepositories || _profileBusy) return;
        var decision = EvaluateProfileContext();
        if (decision is not { Succeeded: true, EffectiveTokens: { } effective })
        { _profileContextStatus = decision?.Explanation ?? "Choose Auto or Set Manually."; RefreshModelProfile(); return; }
        if (model.ContextLimit is not > 0 && !CanSetRemoteBudget) return;
        _profileBusy = true;
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileContextStatus = "Sign in to a local profile before saving a context policy."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var stableKey = HomeModelContextPolicyRepository.ProfileKey(profileId, modelKey);
            var expected = _profileContext?.Revision ?? 0;
            if (!ReferenceEquals(model, _profileModel) || !ProfileModelCurrent) return;
            var record = new HomeModelContextPolicyRecord(stableKey, decision.Mode,
                effective, decision.ModelCapacity ?? 0, expected + 1)
                { CloudBudgetOnly = !decision.ModelCapacity.HasValue && CanSetRemoteBudget };
            var saved = await AwaitDiscoverSourceAsync(
                _contextPolicies!.SaveAsync(record, expected, token));
            if (!_active) return;
            if (saved is null)
            {
                _profileContextStatus = "The saved context policy changed elsewhere. Reopen the profile editor and try again.";
                return;
            }
            if (!ReferenceEquals(model, _profileModel) || !ProfileModelCurrent) return;
            _catalogueLimits[modelKey] = saved;
            _profileContext = saved;
            _profileContextEditing = false;
            _typedContextTokens = null;
            _profileContextStatus = "Context limit saved for this model.";
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException) { _profileContextStatus = "The saved context policy is invalid and was left unchanged."; }
        catch (InvalidOperationException) { _profileContextStatus = "The context-policy store is unavailable right now."; }
        finally
        {
            _profileBusy = false;
            RefreshModelProfile();
        }
    }

    private bool TrySetModelProfileValue(string path, object? value)
    {
        if (!IsProfileView || _profileBusy || !ProfileModelCurrent) return false;
        switch (path)
        {
            case "profile.name": _profileName = value?.ToString() ?? string.Empty; break;
            case "profile.description": _profileDescription = value?.ToString() ?? string.Empty; break;
            case "profile.roleDescription": _profileRoleDescription = value?.ToString() ?? string.Empty; break;
            case "profile.modelNickname": _profileModelNickname = value?.ToString() ?? string.Empty; break;
            case "profile.userNickname": _profileUserNickname = value?.ToString() ?? string.Empty; break;
            case "profile.personality": _profilePersonality = value?.ToString() ?? string.Empty;
                _profileResponseStatus = null; break;
            case "profile.instructions": _profileInstructions = value?.ToString() ?? string.Empty;
                _profileResponseStatus = null; break;
            case "profile.roleInstructions": _profileRoleInstructions = value?.ToString() ?? string.Empty;
                _profileRoleStatus = null; break;
            case "profile.roleLoadCondition": _profileRoleLoadCondition = value?.ToString() ?? string.Empty;
                _profileRoleStatus = null; break;
            case "profile.roleEscalation": _profileEscalation = value?.ToString() ?? string.Empty;
                _profileRoleStatus = null; break;
            case "profile.roleIndependence": _profileIndependence = ReadWholeNumber(value);
                _profileRoleStatus = null; break;
            case "profile.rolePriority": _profileRolePriority = ReadWholeNumber(value);
                _profileRoleStatus = null; break;
            case "profile.roleMaxInstances": _profileMaximumInstances = ReadWholeNumber(value);
                _profileRoleStatus = null; break;
            case "profile.roleInactivity": _profileInactivityMinutes = ReadWholeNumber(value);
                _profileRoleStatus = null; break;
            case "profile.inferenceVramLimit":
                SetInferencePreference(ref _profileInferenceVramLimit, ReadOptionalGigabytes(value)); break;
            case "profile.inferenceRamLimit":
                SetInferencePreference(ref _profileInferenceRamLimit, ReadOptionalGigabytes(value)); break;
            case "profile.inferenceRamHeadroom":
                SetInferencePreference(ref _profileInferenceRamHeadroom, ReadHeadroomGigabytes(value)); break;
            case "profile.inferenceVramHeadroom":
                SetInferencePreference(ref _profileInferenceVramHeadroom, ReadHeadroomGigabytes(value)); break;
            case "profile.responseOutputLimit":
                _profileOutputLimit = ReadOptionalWholeNumber(value);
                _profileResponseSettingsStatus = null; break;
            case "profile.responseTemperature":
                _profileTemperature = ReadOptionalDecimal(value);
                _profileResponseSettingsStatus = null; break;
            case "profile.responsePenalty":
                _profileRepetitionPenalty = ReadOptionalDecimal(value);
                _profileResponseSettingsStatus = null; break;
            case "profile.responseSystemPromptOverride":
                _profileSystemPromptOverride = value?.ToString() ?? string.Empty;
                _profileResponseSettingsStatus = null; break;
            case "profile.advancedKvCacheLimit":
                _profileKvCacheLimit = ReadOptionalWholeNumber(value);
                _profileAdvancedInferenceStatus = null; break;
            case "profile.advancedLoraAdapters":
                _profileLoraAdapters = ParseAdapters(value);
                _profileAdvancedInferenceStatus = null; break;
            case "profile.permissionWhitelist":
                _profilePermissionLists = HomeModelPermissionSettingsEditor.WithEntries(
                    _profilePermissionLists, HomeModelPermissionList.Whitelist,
                    ParsePermissionLines(value));
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.permissionGreylist":
                _profilePermissionLists = HomeModelPermissionSettingsEditor.WithEntries(
                    _profilePermissionLists, HomeModelPermissionList.Greylist,
                    ParsePermissionLines(value));
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.permissionBlacklist":
                _profilePermissionLists = HomeModelPermissionSettingsEditor.WithEntries(
                    _profilePermissionLists, HomeModelPermissionList.Blacklist,
                    ParsePermissionLines(value));
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.permissionRequestTool":
                _profilePermissionTool = value?.ToString() ?? string.Empty;
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.permissionRequestAction":
                _profilePermissionAction = value?.ToString() ?? string.Empty;
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.permissionRequestResource":
                _profilePermissionResource = value?.ToString() ?? string.Empty;
                _profilePermissionPendingScope = null;
                _profilePermissionCurrentResult = null;
                _profilePermissionGateVisible = false;
                _profilePermissionStatus = null; break;
            case "profile.contextTokens":
                var typed = value?.ToString() ?? "";
                var integer = int.TryParse(typed.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var requested) ? requested : 0;
                SetProfileContextTokens(integer, typed);
                return true;
            default: return false;
        }
        RefreshModelProfile();
        return true;
    }

    private static int ReadWholeNumber(object? value) => value switch
    {
        int number => number,
        long number => (int)Math.Clamp(number, 0, int.MaxValue),
        decimal number => (int)Math.Clamp(number, 0, int.MaxValue),
        string text when int.TryParse(text, out var parsed) => parsed,
        _ => 0,
    };

    private static string Gigabytes(long? bytes) => bytes.HasValue
        ? (bytes.Value / (decimal)HomeModelInferenceSettingsEditor.GiB).ToString("0.############", CultureInfo.InvariantCulture)
        : string.Empty;

    private static long? ReadOptionalGigabytes(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Only a blank removes a limit. Invalid numbers must reach the
        // validation message rather than silently relaxing a saved constraint.
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) return -1;
        if (number >= long.MaxValue / (decimal)HomeModelInferenceSettingsEditor.GiB) return long.MaxValue;
        if (number <= long.MinValue / (decimal)HomeModelInferenceSettingsEditor.GiB) return long.MinValue;
        return (long)decimal.Round(number * HomeModelInferenceSettingsEditor.GiB);
    }

    private static long ReadHeadroomGigabytes(object? value) =>
        ReadOptionalGigabytes(value) ?? 0;

    private static long? ReadOptionalWholeNumber(object? value)
    {
        var text = value?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        // A nonempty fractional or zero count is invalid, never an omitted limit.
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }

    private static decimal? ReadOptionalDecimal(object? value)
    {
        var text = value?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? number : null;
    }

    private static string[] ParseAdapters(object? value) =>
        value?.ToString()?.Split(['\n', '\r', ','],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static string[] ParsePermissionLines(object? value) =>
        value?.ToString()?.Split(['\n', '\r'],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    private void RefreshModelProfile()
    {
        var visible = IsProfileView;
        var model = _profileModel;
        var capacity = model?.ContextLimit;
        var validation = EvaluateProfile();
        var nicknames = EvaluateProfileNicknames();
        var context = EvaluateProfileContext();
        var confirmed = _profileContext is { } saved &&
            HomeModelContextPolicy.AppliesTo(saved, capacity, CanSetRemoteBudget, ContextIsEstimated) && !_profileContextEditing;
        _bindings.Set("models.profileVisible", visible);
        _bindings.Set("profile.canCheckTools", visible && _cloud is not null &&
            model is { Locality: HomeDiscoverLocality.Cloud } && DesktopCloudModels.Ids.Contains(model.Identity.ProviderId));
        foreach (var page in new[] { "general", "behaviour", "runtime", "access" })
            _bindings.Set("profile.page." + page, visible && _profilePage == page);
        _bindings.Set("profile.showApplication", _profileApplicationAvailable || _profileApplication is not null);
        _bindings.Set("profile.hasValidation", !validation.Succeeded || !nicknames.Succeeded);
        _bindings.Set("profile.summary", capacity is > 0
            ? $"{capacity:N0} tokens" + (ContextIsEstimated ? " · Estimated" : "")
            : model?.Locality == HomeDiscoverLocality.Cloud ? "Provider managed" : "Auto");
        _bindings.Set("profile.name", _profileName);
        _bindings.Set("profile.model", model is null ? string.Empty
            : $"{model.DisplayName ?? model.Name} · {model.Identity.ProviderId} · {model.Identity.ModelId}");
        _bindings.Set("profile.description", _profileDescription);
        _bindings.Set("profile.roleDescription", _profileRoleDescription);
        _bindings.Set("profile.modelNickname", _profileModelNickname);
        _bindings.Set("profile.userNickname", _profileUserNickname);
        _bindings.Set("profile.nicknameExplanation", nicknames.Explanation);
        _bindings.Set("profile.roleSettingsOpen", _profileRoleSettingsOpen);
        _bindings.Set("profile.roleSettingsChevron", _profileRoleSettingsOpen ? "⌃" : "⌄");
        _bindings.Set("profile.showInPicker", _profileShowInPicker);
        _bindings.Set("profile.showInPickerLabel", _profileShowInPicker ? "Shown in picker" : "Hidden from picker");
        _bindings.Set("profile.status", _profileStatus ?? (HasProfileRepositories
            ? _profileRecord is null ? "This model has no saved profile yet. Saving creates its default profile." : ""
            : "Model profiles are unavailable in this view."));
        _bindings.Set("profile.hasStatus", !string.IsNullOrWhiteSpace(_profileStatus) || !HasProfileRepositories);
        _bindings.Set("profile.canSave", ProfileSaveAvailable && validation.Succeeded && nicknames.Succeeded);
        _bindings.Set("profile.saveReason", !HasProfileRepositories ? "Model profiles are unavailable in this view."
            : _profileBusy ? "Wait for the current profile action."
            : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
            : _profileContextEditing ? "Save or cancel the context policy first."
            : !validation.Succeeded ? validation.Explanation
            : nicknames.Explanation);
        _bindings.Set("profile.validation", !validation.Succeeded ? validation.Explanation :
            !nicknames.Succeeded ? nicknames.Explanation : "");
        _bindings.Set("profile.contextVisible", CanConfigureContext && HasProfileRepositories);
        _bindings.Set("profile.hasCapacity", capacity is > 0 && HasProfileRepositories);
        _bindings.Set("profile.showContextModes", capacity is > 0 && HasProfileRepositories && !confirmed);
        _bindings.Set("profile.contextUnavailable", !CanConfigureContext || !HasProfileRepositories);
        _bindings.Set("profile.contextUnavailableReason", !HasProfileRepositories
            ? "Model profiles and context policies are unavailable in this view."
            : model is null
                ? "Choose a current model to edit its context policy."
                : "The runtime hasn’t reported a context limit. Refresh the model to check again.");
        _bindings.Set("profile.contextAuto", _profileContextMode == HomeModelContextPolicyMode.Auto);
        _bindings.Set("profile.contextManual", _profileContextMode == HomeModelContextPolicyMode.Manual);
        _bindings.Set("profile.contextAutoAccent", _profileContextMode == HomeModelContextPolicyMode.Auto ? "Secondary" : "None");
        _bindings.Set("profile.contextManualAccent", _profileContextMode == HomeModelContextPolicyMode.Manual ? "Secondary" : "None");
        var evidence = model?.Evidence;
        _bindings.Set("profile.canChooseCapabilities", HasCapabilityRoute);
        _bindings.Set("profile.canRequestTools", CanRequestCapability(evidence?.DetectedTools));
        _bindings.Set("profile.canRequestVision", CanRequestCapability(evidence?.DetectedVision));
        void PublishChoice(string name, bool? choice)
        {
            _bindings.Set($"profile.{name}.auto", !choice.HasValue);
            _bindings.Set($"profile.{name}.on", choice == true);
            _bindings.Set($"profile.{name}.off", choice == false);
        }
        PublishChoice("tools", _profileTools);
        PublishChoice("vision", _profileVision);
        var defaultSource = model?.Locality == HomeDiscoverLocality.Local
            ? EvidenceSource.Runtime : EvidenceSource.Provider;
        string Capability(string label, string key, EvidenceSource? source)
        {
            var supported = model?.Capabilities?.Contains(key) == true;
            if (HasCapabilityRoute && evidence is not null && key is "Tools" or "Vision")
            {
                var preset = key == "Tools" ? _profileTools : _profileVision;
                var raw = key == "Tools" ? evidence.DetectedTools : evidence.DetectedVision;
                source = key == "Tools" ? evidence.DetectedToolSource : evidence.DetectedVisionSource;
                if (preset == false) return $"{label} · Off (User Override)";
                if (preset == true) return CanRequestCapability(raw) ?
                    $"{label} · On (User Override)" : $"{label} · Override unavailable ({CapabilityFacts.Label(source.Value)})";
                supported = raw == true;
            }
            var origin = source ?? (supported ? defaultSource : EvidenceSource.Unknown);
            var availability = origin == EvidenceSource.Unknown ? "Unknown" :
                supported ? key == "Tools" && evidence?.ToolFormatAccepted == true ? "Schema accepted" : "Supported" : "Unavailable";
            return origin == EvidenceSource.Unknown ? $"{label} · {availability}" :
                $"{label} · {availability} ({CapabilityFacts.Label(origin)})";
        }
        var facts = new List<string>
        {
            Capability("Tool calling", "Tools", evidence?.Tools),
            Capability("Image input", "Vision", evidence?.Vision)
        };
        foreach (var flag in (model?.Capabilities ?? new HashSet<string>()).Order(StringComparer.Ordinal))
            if (flag is not ("Tools" or "Vision"))
                facts.Add(Capability(flag switch { "UsageReporting" => "Usage reporting", "StructuredOutput" => "Structured output", _ => flag },
                    flag, null));
        _bindings.Set("profile.capabilityEvidence", string.Join(Environment.NewLine,
            facts.Chunk(2).Select(pair => string.Join("    •    ", pair))));
        var source = evidence?.Context ?? defaultSource;
        var loaded = evidence?.LoadedContext is { } actual && actual != capacity ? $"  ·  Loaded {actual:N0}" : "";
        var trained = evidence?.TrainedContext is { } maximum && maximum != capacity ? $"  ·  Trained {maximum:N0}" : "";
        _bindings.Set("profile.contextCapacity", capacity is > 0
            ? $"{(source == EvidenceSource.Estimated ? "Working limit" : "Model capacity")} · {capacity.Value:N0} tokens ({CapabilityFacts.Label(source)}){loaded}{trained}"
            : "The provider hasn’t published a capacity. You can set a limit for this model.");
        _bindings.Set("profile.contextTokens", _typedContextTokens ?? (ProfileContextTokensValue > 0
            ? ProfileContextTokensValue.ToString(CultureInfo.InvariantCulture) : ""));
        _bindings.Set("profile.contextCanEditTokens", !confirmed && ProfileContextTokensAvailable);
        _bindings.Set("profile.contextCanStepUp", ProfileContextTokensAvailable && capacity is > 0 &&
            HomeModelContextPolicy.CanStep(ProfileContextTokensValue, capacity, 1));
        _bindings.Set("profile.contextCanStepDown", ProfileContextTokensAvailable && capacity is > 0 &&
            HomeModelContextPolicy.CanStep(ProfileContextTokensValue, capacity, -1));
        _bindings.Set("profile.contextEffective", confirmed
            ? $"{_profileContext!.EffectiveTokens:N0} tokens" + (_profileContext.Mode == HomeModelContextPolicyMode.Manual
                ? " · User Override" : " · Auto")
            : context is { Succeeded: true, EffectiveTokens: { } effective } ? $"{effective:N0} tokens" : "Not chosen");
        _bindings.Set("profile.contextExplanation", confirmed
            ? CanSetRemoteBudget && ContextIsEstimated
                ? _profileContext!.Mode == HomeModelContextPolicyMode.Manual
                    ? "Your saved limit takes precedence over the estimate. A measured provider limit still applies."
                    : "Auto uses the estimated working limit. The provider may accept fewer tokens."
                : $"Confirmed {(_profileContext!.Mode == HomeModelContextPolicyMode.Auto ? "Auto" : "User Override")} allocation. Device and runtime admission remain separate."
            : context?.Explanation ?? _profileContextStatus ?? "Choose Auto or Set Manually to set this model's context policy.");
        _bindings.Set("profile.contextHasStatus", !string.IsNullOrWhiteSpace(_profileContextStatus));
        _bindings.Set("profile.contextStatus", _profileContextStatus ?? "");
        _bindings.Set("profile.hasConfirmedContext", confirmed);
        _bindings.Set("profile.showContextExplanation",
            CanSetRemoteBudget && ContextIsEstimated ||
            !confirmed && context is { Succeeded: false } && (_typedContextTokens is not null || _profileContextTokens.HasValue));
        _bindings.Set("profile.showAllocation", !confirmed && capacity is > 0 && HasProfileRepositories);
        _bindings.Set("profile.confirmedContext", confirmed
            ? $"{(_profileContext!.Mode == HomeModelContextPolicyMode.Auto ? "Auto" : "User Override")} · {_profileContext.EffectiveTokens:N0} tokens"
            : "");
        _bindings.Set("profile.showContextSave", !confirmed && CanConfigureContext && HasProfileRepositories);
        _bindings.Set("profile.canSaveContext", !confirmed && ProfileContextSaveAvailable && !_profileBusy);
        _bindings.Set("profile.contextSaveLabel", _profileContext is null ? "Save limit" : "Save changes");
        _bindings.Set("profile.contextEditing", _profileContextEditing);
        _bindings.Set("profile.contextCanEdit", IsProfileView && ProfileModelCurrent && HasProfileRepositories &&
            !_profileBusy && _profileContext is not null && !_profileContextEditing);
        _bindings.Set("profile.contextCanCancel", IsProfileView && ProfileModelCurrent && !_profileBusy && _profileContextEditing);
        var meshExplanation = HomeModelMeshPreferenceEditor.Validate(
            _profileMeshSyncWeights, _profileMeshRemoteEndpoint, false).Explanation;
        _bindings.Set("profile.meshOpen", _profileMeshOpen);
        _bindings.Set("profile.meshChevron", _profileMeshOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.meshSyncWeights", _profileMeshSyncWeights);
        _bindings.Set("profile.meshRemoteEndpoint", _profileMeshRemoteEndpoint);
        _bindings.Set("profile.meshExplanation", meshExplanation);
        _bindings.Set("profile.meshStatus", _profileMeshStatus ?? string.Empty);
        _bindings.Set("profile.hasMeshStatus", !string.IsNullOrWhiteSpace(_profileMeshStatus));
        _bindings.Set("profile.meshAvailable", _meshPreferences is not null);
        _bindings.Set("profile.meshUnavailableVisible", _meshPreferences is null);
        _bindings.Set("profile.meshUnavailableReason", _meshPreferences is null
            ? "Mesh preferences are unavailable in this view."
            : "");
        var responseValidation = HomeModelResponsePreferenceEditor.Validate(
            _profileMemory, _profilePersonality, _profileInstructions);
        _bindings.Set("profile.memoryOn", _profileMemory == HomeModelMemoryMode.On);
        _bindings.Set("profile.memorySeparate", _profileMemory == HomeModelMemoryMode.Separate);
        _bindings.Set("profile.memoryOff", _profileMemory == HomeModelMemoryMode.Off);
        _bindings.Set("profile.memoryExplanation", HomeModelResponsePreferenceEditor.Description(_profileMemory) +
            " A memory choice does not grant access to other accounts, devices, assistants or data.");
        _bindings.Set("profile.personality", _profilePersonality);
        _bindings.Set("profile.instructions", _profileInstructions);
        _bindings.Set("profile.responseExplanation", responseValidation.Explanation);
        _bindings.Set("profile.responseStatus", _profileResponseStatus ?? string.Empty);
        _bindings.Set("profile.hasResponseStatus", !string.IsNullOrWhiteSpace(_profileResponseStatus));
        _bindings.Set("profile.responseAvailable", _responsePreferences is not null);
        _bindings.Set("profile.responseUnavailableVisible", _responsePreferences is null);
        _bindings.Set("profile.canSaveResponse", IsProfileView && ProfileModelCurrent &&
            _responsePreferences is not null && !_profileBusy && responseValidation.Succeeded);
        var roleValidation = EvaluateRoleSettings();
        _bindings.Set("profile.advancedRoleOpen", _profileAdvancedRoleOpen);
        _bindings.Set("profile.roleBodyVisible", _profileAdvancedRoleOpen && _roleSettings is not null);
        _bindings.Set("profile.advancedRoleChevron", _profileAdvancedRoleOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.roleAvailable", _roleSettings is not null);
        _bindings.Set("profile.roleUnavailableVisible", _roleSettings is null);
        _bindings.Set("profile.roleUnavailableReason", _roleSettings is null
            ? "Advanced role settings are unavailable in this view."
            : "");
        _bindings.Set("profile.roleEnabled", _profileRoleEnabled);
        _bindings.Set("profile.roleTypeDefault", _profileRoleType == HomeModelRoleType.Default);
        _bindings.Set("profile.roleTypeMentor", _profileRoleType == HomeModelRoleType.Mentor);
        _bindings.Set("profile.roleTypeCoordinator", _profileRoleType == HomeModelRoleType.Coordinator);
        _bindings.Set("profile.roleTypeWorker", _profileRoleType == HomeModelRoleType.Worker);
        _bindings.Set("profile.roleTypeSwarmWorker", _profileRoleType == HomeModelRoleType.SwarmWorker);
        _bindings.Set("profile.roleTypeReview", _profileRoleType == HomeModelRoleType.Review);
        _bindings.Set("profile.roleTypeSafety", _profileRoleType == HomeModelRoleType.Safety);
        _bindings.Set("profile.roleInstructions", _profileRoleInstructions);
        _bindings.Set("profile.roleLoadAutomatically", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.Automatically);
        _bindings.Set("profile.roleLoadOnDemand", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.OnDemand);
        _bindings.Set("profile.roleLoadOnStartup", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.OnStartup);
        _bindings.Set("profile.roleLoadWhenIdle", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.WhenIdle);
        _bindings.Set("profile.roleLoadWhenAssigned", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.WhenAssigned);
        _bindings.Set("profile.roleLoadOnFailover", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.OnFailover);
        _bindings.Set("profile.roleLoadManually", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.Manually);
        _bindings.Set("profile.roleLoadPlanRequirement", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.PlanRequirement);
        _bindings.Set("profile.roleLoadCustom", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.Custom);
        _bindings.Set("profile.roleLoadCustomVisible", _profileRoleLoadTrigger == HomeModelRoleLoadTrigger.Custom);
        _bindings.Set("profile.roleLoadCondition", _profileRoleLoadCondition);
        _bindings.Set("profile.roleAssignment", _profileRoleAssignment);
        _bindings.Set("profile.roleMentorAuto", _profileMentor == HomeModelCoordinationChoice.Automatic);
        _bindings.Set("profile.roleMentorNone", _profileMentor == HomeModelCoordinationChoice.None);
        _bindings.Set("profile.roleCoordinatorAuto", _profileCoordinator == HomeModelCoordinationChoice.Automatic);
        _bindings.Set("profile.roleCoordinatorNone", _profileCoordinator == HomeModelCoordinationChoice.None);
        _bindings.Set("profile.roleIndependence", _profileIndependence);
        _bindings.Set("profile.roleReviewAutomatically", _profileReview == HomeModelRoleReviewRequirement.Automatically);
        _bindings.Set("profile.roleReviewAlways", _profileReview == HomeModelRoleReviewRequirement.AlwaysReview);
        _bindings.Set("profile.roleReviewConsequential", _profileReview == HomeModelRoleReviewRequirement.ConsequentialActions);
        _bindings.Set("profile.roleReviewFinal", _profileReview == HomeModelRoleReviewRequirement.FinalOutput);
        _bindings.Set("profile.roleReviewNone", _profileReview == HomeModelRoleReviewRequirement.None);
        _bindings.Set("profile.roleEscalation", _profileEscalation);
        _bindings.Set("profile.roleUnloadAutomatically", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.Automatically);
        _bindings.Set("profile.roleUnloadAfterTask", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.AfterTaskCompletion);
        _bindings.Set("profile.roleUnloadAfterInactivity", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.AfterInactivity);
        _bindings.Set("profile.roleUnloadResources", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.WhenResourcesNeeded);
        _bindings.Set("profile.roleUnloadNever", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.Never);
        _bindings.Set("profile.roleInactivityVisible", _profileUnloadTrigger == HomeModelRoleUnloadTrigger.AfterInactivity);
        _bindings.Set("profile.roleInactivity", _profileInactivityMinutes);
        _bindings.Set("profile.rolePriority", _profileRolePriority);
        _bindings.Set("profile.rolePreemption", _profileResourcePreemption);
        _bindings.Set("profile.roleBackground", _profileBackgroundExecution);
        _bindings.Set("profile.roleMaxInstances", _profileMaximumInstances);
        _bindings.Set("profile.roleValidation", roleValidation.Explanation);
        _bindings.Set("profile.roleStatus", _profileRoleStatus ?? string.Empty);
        _bindings.Set("profile.hasRoleStatus", !string.IsNullOrWhiteSpace(_profileRoleStatus));
        _bindings.Set("profile.canSaveRole", ProfileRoleSettingsAvailable && roleValidation.Succeeded);
        _bindings.Set("profile.roleSaveReason", !ProfileRoleSettingsAvailable
            ? "Advanced role settings are unavailable in this view."
            : _profileBusy ? "Wait for the current profile action."
            : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
            : roleValidation.Explanation);
        var inferenceValidation = EvaluateInferenceSettings();
        var engineDecision = EvaluateInferenceEngineSupport();
        var engineBlocked = engineDecision.Support == HomeModelEngineSupport.Unsupported;
        var assignment = RuntimeAssignment;
        var deviceChoices = HomeModelInferenceSettingsEditor.ProjectDevices(
            _profileInferencePool, _profileInferenceDevices);
        _bindings.Set("profile.inferenceOpen", _profileInferenceOpen);
        _bindings.Set("profile.inferenceBodyVisible", _profileInferenceOpen && _inferenceSettings is not null);
        _bindings.Set("profile.inferenceChevron", _profileInferenceOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.inferenceAvailable", _inferenceSettings is not null);
        _bindings.Set("profile.inferenceUnavailableVisible", _inferenceSettings is null);
        _bindings.Set("profile.inferenceUnavailableReason", _inferenceSettings is null
            ? "Inference settings are unavailable in this view."
            : "");
        _bindings.Set("profile.hasRuntimeAssignment", assignment is not null);
        _bindings.Set("profile.runtimeAssignment", assignment is null ? string.Empty :
            $"Dulche · {assignment.Engine}" + (assignment.Device is { } device ? " · " + device : "") +
                (assignment.Loaded ? " · Loaded" : " · Unloaded"));
        _bindings.Set("profile.inferenceEngineAuto", _profileInferenceEngine is null);
        foreach (var engine in HomeModelInferenceSettingsEditor.EngineOrder)
        {
            _bindings.Set("profile.inferenceEngine" + engine, _profileInferenceEngine == engine);
            _bindings.Set("profile.canRequest" + engine, ProfileInferenceAvailable && CanRequestEngine(engine));
        }
        _bindings.Set("profile.inferenceEngineExplanation", engineDecision.Explanation);
        _bindings.Set("profile.inferencePool", HomeModelInferenceSettingsEditor.DescribePool(_profileInferencePool));
        _bindings.Set("profile.inferencePoolUnavailableVisible",
            _profileInferencePool is null || !_profileInferencePool.HasObservation);
        _bindings.Set("profile.inferencePoolBoundary", HomeModelInferenceSettingsEditor.PoolBoundary);
        var deviceNote = HomeModelInferenceSettingsEditor.DeviceExplanation(deviceChoices);
        _bindings.Set("profile.inferenceDevicesExplanation", deviceNote);
        _bindings.Set("profile.hasDeviceExplanation", !string.IsNullOrEmpty(deviceNote));
        _bindings.Set("profile.inferenceInherit", _profileInferenceInherit);
        _bindings.Set("profile.inferenceInheritance", _profileInferenceInherit
            ? "This model follows global defaults. Editing a setting creates a model preference."
            : "This model has its own settings. Global changes will leave them in place.");
        _bindings.Set("profile.inferenceVramLimit", Gigabytes(_profileInferenceVramLimit));
        _bindings.Set("profile.inferenceRamLimit", Gigabytes(_profileInferenceRamLimit));
        _bindings.Set("profile.inferenceRamHeadroom", Gigabytes(_profileInferenceRamHeadroom));
        _bindings.Set("profile.inferenceVramHeadroom", Gigabytes(_profileInferenceVramHeadroom));
        _bindings.Set("profile.inferenceValidation", inferenceValidation.Explanation);
        _bindings.Set("profile.showInferenceValidation", !inferenceValidation.Succeeded || _profileInferenceDevices.Length == 0);
        _bindings.Set("profile.canSaveInference", ProfileInferenceAvailable &&
            inferenceValidation.Succeeded && !engineBlocked);
        _bindings.Set("profile.inferenceSaveReason", !ProfileInferenceAvailable
            ? "Inference settings are unavailable in this view."
            : _profileBusy ? "Wait for the current profile action."
            : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
            : engineBlocked ? engineDecision.Explanation
            : inferenceValidation.Explanation);
        _bindings.Set("profile.canSaveInferenceDefaults", ProfileInferenceAvailable &&
            inferenceValidation.Succeeded && !engineBlocked);
        _bindings.Set("profile.inferenceStatus", _profileInferenceStatus ?? string.Empty);
        _bindings.Set("profile.hasInferenceStatus", !string.IsNullOrWhiteSpace(_profileInferenceStatus));
        _profileInferenceUpdatingDevices = true;
        try
        {
            _inferenceDevices.ItemsSource = deviceChoices;
            _inferenceDevices.SelectedItems?.Clear();
            foreach (var choice in deviceChoices.Where(choice => choice.Included))
                _inferenceDevices.SelectedItems?.Add(choice);
        }
        finally { _profileInferenceUpdatingDevices = false; }
        var responseSettingsValidation = EvaluateResponseSettings();
        var supportsPenalty = model?.Evidence?.CanRequestRepetitionPenalty == true;
        _bindings.Set("profile.canRequestPenalty", supportsPenalty);
        _bindings.Set("profile.penaltyUnavailable", !supportsPenalty);
        _bindings.Set("profile.responseSettingsOpen", _profileResponseSettingsOpen);
        _bindings.Set("profile.responseSettingsBodyVisible",
            _profileResponseSettingsOpen && _responseSettings is not null);
        _bindings.Set("profile.responseSettingsChevron", _profileResponseSettingsOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.responseSettingsAvailable", _responseSettings is not null);
        _bindings.Set("profile.responseSettingsUnavailableVisible", _responseSettings is null);
        _bindings.Set("profile.responseSettingsUnavailableReason", _responseSettings is null
            ? "Advanced response settings are unavailable in this view."
            : "");
        _bindings.Set("profile.responseOutputLimit", _profileOutputLimit is { } outputLimit
            ? outputLimit.ToString(CultureInfo.InvariantCulture) : string.Empty);
        _bindings.Set("profile.responseTemperature", _profileTemperature is { } temperature
            ? temperature.ToString(CultureInfo.InvariantCulture) : string.Empty);
        _bindings.Set("profile.responseRepeatReasoning", _profileRepeatReasoning);
        _bindings.Set("profile.responsePenalty", _profileRepetitionPenalty is { } penalty
            ? penalty.ToString(CultureInfo.InvariantCulture) : string.Empty);
        _bindings.Set("profile.responseSystemPromptAppDefault",
            _profileSystemPromptMode == HomeModelSystemPromptMode.AppDefault);
        _bindings.Set("profile.responseSystemPromptOverrideMode",
            _profileSystemPromptMode == HomeModelSystemPromptMode.Override);
        _bindings.Set("profile.responseSystemPromptOverride", _profileSystemPromptOverride);
        _bindings.Set("profile.responseSystemPromptOverrideVisible",
            _profileSystemPromptMode == HomeModelSystemPromptMode.Override);
        _bindings.Set("profile.responseCapability",
            "Chat uses the saved temperature and output limit on new requests. Some providers count reasoning towards the same limit." +
            (_profileRepeatReasoning ? " Single Model includes a tool-free answer review when available." : "") +
            (_profileSystemPromptMode == HomeModelSystemPromptMode.Override
                ? " This profile stores the override. Chat continues to use its own system instructions." : ""));
        _bindings.Set("profile.responseValidation", responseSettingsValidation.Explanation);
        _bindings.Set("profile.showResponseValidation", !responseSettingsValidation.Succeeded);
        _bindings.Set("profile.canSaveResponseSettings",
            ProfileResponseSettingsAvailable && responseSettingsValidation.Succeeded);
        _bindings.Set("profile.responseSettingsSaveReason", !ProfileResponseSettingsAvailable
            ? "Advanced response settings are unavailable in this view."
            : _profileBusy ? "Wait for the current profile action."
            : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
            : responseSettingsValidation.Explanation);
        _bindings.Set("profile.responseSettingsStatus", _profileResponseSettingsStatus ?? string.Empty);
        _bindings.Set("profile.hasResponseSettingsStatus",
            !string.IsNullOrWhiteSpace(_profileResponseSettingsStatus));
        var advancedValidation = EvaluateAdvancedInference();
        var expertCacheAvailable = _profileInferenceEngine == HomeModelInferenceEngine.Thunder;
        _bindings.Set("profile.advancedInferenceOpen", _profileAdvancedInferenceOpen);
        _bindings.Set("profile.advancedInferenceBodyVisible",
            _profileAdvancedInferenceOpen && _advancedInferenceSettings is not null);
        _bindings.Set("profile.advancedInferenceChevron",
            _profileAdvancedInferenceOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.advancedInferenceAvailable",
            _advancedInferenceSettings is not null);
        _bindings.Set("profile.advancedInferenceUnavailableVisible",
            _advancedInferenceSettings is null);
        _bindings.Set("profile.advancedInferenceUnavailableReason",
            _advancedInferenceSettings is null
                ? "Advanced inference settings are unavailable in this view."
                : "");
        _bindings.Set("profile.advancedKvCacheAuto",
            _profileKvCacheMode == HomeModelKvCacheMode.Auto);
        _bindings.Set("profile.advancedKvCacheOn",
            _profileKvCacheMode == HomeModelKvCacheMode.On);
        _bindings.Set("profile.advancedKvCacheOff",
            _profileKvCacheMode == HomeModelKvCacheMode.Off);
        _bindings.Set("profile.advancedKvCacheLimit", _profileKvCacheLimit is { } cacheLimit
            ? cacheLimit.ToString(CultureInfo.InvariantCulture) : string.Empty);
        _bindings.Set("profile.advancedExpertCache", _profileExpertCache);
        _bindings.Set("profile.advancedExpertCacheToggleAvailable",
            AdvancedInferenceAvailable && (expertCacheAvailable || _profileExpertCache));
        _bindings.Set("profile.advancedExpertCacheExplanation", expertCacheAvailable
            ? "Expert Cache Settings are available because Thunder is selected. They affect cache " +
                "behaviour, not model weights or quantisation."
            : _profileExpertCache
                ? "Saved Expert Cache is unavailable while Thunder is not selected. Choose Thunder " +
                    "or turn Expert Cache off."
                : "Expert Cache Settings are available only when Thunder is selected.");
        _bindings.Set("profile.advancedSpeculativeDecoding", _profileSpeculativeDecoding);
        _bindings.Set("profile.advancedLoraEnabled", _profileLoraEnabled);
        _bindings.Set("profile.advancedLoraAdapters",
            string.Join("\n", _profileLoraAdapters));
        _bindings.Set("profile.advancedOptimiseSpeeds", _profileOptimiseSpeeds);
        _bindings.Set("profile.advancedOptimiseSpeedsExplanation",
            HomeModelAdvancedInferenceSettingsEditor.NoSpeedEvidence);
        _bindings.Set("profile.advancedInferenceExplanation",
            advancedValidation.Explanation);
        _bindings.Set("profile.advancedInferenceValidation",
            advancedValidation.Explanation);
        _bindings.Set("profile.canSaveAdvancedInference",
            AdvancedInferenceAvailable && advancedValidation.Succeeded);
        _bindings.Set("profile.advancedInferenceSaveReason",
            !AdvancedInferenceAvailable
                ? "Advanced inference settings are unavailable in this view."
                : _profileBusy ? "Wait for the current profile action."
                : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
                : advancedValidation.Explanation);
        _bindings.Set("profile.advancedInferenceStatus",
            _profileAdvancedInferenceStatus ?? string.Empty);
        _bindings.Set("profile.hasAdvancedInferenceStatus",
            !string.IsNullOrWhiteSpace(_profileAdvancedInferenceStatus));
        var permissionValidation = EvaluatePermissionSettings();
        var permissionCurrent = _profilePermissionCurrentResult switch
        {
            HomeModelPermissionVerdict.Allow => "Allowed for this request.",
            HomeModelPermissionVerdict.Ask => "Always Ask: the scoped permission gate is shown.",
            HomeModelPermissionVerdict.Block => "Blocked. The request cannot proceed.",
            HomeModelPermissionVerdict.Deny => "Denied for this request.",
            _ => string.Empty,
        };
        _bindings.Set("profile.permissionOpen", _profilePermissionOpen);
        _bindings.Set("profile.permissionBodyVisible",
            _profilePermissionOpen && _permissionSettings is not null);
        _bindings.Set("profile.permissionChevron",
            _profilePermissionOpen ? "\u2303" : "\u2304");
        _bindings.Set("profile.permissionAvailable", _permissionSettings is not null);
        _bindings.Set("profile.permissionUnavailableVisible", _permissionSettings is null);
        _bindings.Set("profile.permissionUnavailableReason", _permissionSettings is null
            ? "Advanced permission options are unavailable in this view."
            : "");
        _bindings.Set("profile.permissionWhitelist",
            string.Join("\n", _profilePermissionLists.AlwaysAllow));
        _bindings.Set("profile.permissionGreylist",
            string.Join("\n", _profilePermissionLists.AlwaysAsk));
        _bindings.Set("profile.permissionBlacklist",
            string.Join("\n", _profilePermissionLists.AlwaysBlock));
        _bindings.Set("profile.permissionRequestTool", _profilePermissionTool);
        _bindings.Set("profile.permissionRequestAction", _profilePermissionAction);
        _bindings.Set("profile.permissionRequestResource", _profilePermissionResource);
        _bindings.Set("profile.permissionGateVisible",
            PermissionSettingsAvailable && _profilePermissionGateVisible &&
            _profilePermissionPendingScope is not null);
        _bindings.Set("profile.permissionCurrentResult", permissionCurrent);
        _bindings.Set("profile.hasPermissionCurrentResult",
            permissionCurrent.Length > 0);
        _bindings.Set("profile.permissionBoundary",
            HomeModelPermissionSettingsEditor.Boundary + " " +
            HomeModelPermissionSettingsEditor.SparseBoundary + " " +
            HomeModelPermissionSettingsEditor.GateBoundary);
        _bindings.Set("profile.permissionValidation", permissionValidation.Explanation);
        _bindings.Set("profile.canSavePermission",
            PermissionSettingsAvailable && permissionValidation.Succeeded);
        _bindings.Set("profile.permissionSaveReason",
            !PermissionSettingsAvailable
                ? "Advanced permission options are unavailable in this view."
                : _profileBusy ? "Wait for the current profile action."
                : !ProfileModelCurrent ? "Refresh the catalogue before saving this model."
                : permissionValidation.Explanation);
        _bindings.Set("profile.permissionStatus", _profilePermissionStatus ?? string.Empty);
        _bindings.Set("profile.hasPermissionStatus",
            !string.IsNullOrWhiteSpace(_profilePermissionStatus));
        RefreshProfileApplication();
    }

    private void RefreshProfileApplication()
    {
        var attempt = _profileApplication;
        var phase = attempt?.Phase ?? HomeModelApplicationPhase.NoPending;
        var available = _modelApplications is not null && _applicationSessions is not null &&
            ProfileModelCurrent && _profileApplicationAvailable && !_profileBusy && !_profileApplicationBusy;
        _bindings.Set("profile.applicationBadge", HomeModelApplicationEditor.PhaseLabel(phase));
        _bindings.Set("profile.applicationWarning", phase is HomeModelApplicationPhase.Failed
            or HomeModelApplicationPhase.Partial);
        _bindings.Set("profile.applicationExplanation", attempt?.Outcome ??
            (_applicationSessions is null
                ? "No connected inference runtime reports affected sessions; nothing can be applied."
                : _profileApplicationAvailable
                    ? "No application has been attempted for this profile. Apply captures the requested value and names every affected session."
                    : "No affected inference session is reported; nothing can be applied."));
        _bindings.Set("profile.applicationRequest", attempt is null ? string.Empty
            : $"Attempt {attempt.Request.AttemptNumber:N0} · {attempt.Request.RequestedTokens:N0} tokens · " +
              $"{attempt.Request.Role} · {attempt.Request.Scope}");
        _bindings.Set("profile.applicationHasRequest", attempt is not null);
        var sessions = attempt?.Sessions ?? [];
        _bindings.Set("profile.applicationSessions", sessions);
        _bindings.Set("profile.applicationHasSessions", sessions.Count > 0);
        _bindings.Set("profile.applicationHistory",
            $"{(attempt is null ? 0 : _profileApplicationHistory.Count):N0} recorded attempt(s) retained.");
        _bindings.Set("profile.applicationHasHistory", _profileApplicationHistory.Count > 1);
        _bindings.Set("profile.applicationCanApply", available &&
            phase is not (HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying));
        _bindings.Set("profile.applicationApplyReason", _modelApplications is null || _applicationSessions is null
            ? "No connected inference runtime reports affected sessions; nothing can be applied."
            : _profileApplicationBusy ? "Wait for the current application attempt."
            : !ProfileModelCurrent ? "Refresh the catalogue before applying this model."
            : !_profileApplicationAvailable ? "No affected inference session is reported; nothing can be applied."
            : phase is HomeModelApplicationPhase.Validating or HomeModelApplicationPhase.Applying
                ? "The retained request cannot be submitted twice."
                : "Apply the retained requested value to every reported session.");
        _bindings.Set("profile.applicationCanRetry", available && attempt is
        { Phase: HomeModelApplicationPhase.Failed or HomeModelApplicationPhase.Partial } && attempt.HasUnresolved);
        _bindings.Set("profile.applicationStatus", _profileApplicationStatus ?? string.Empty);
        _bindings.Set("profile.hasApplicationStatus",
            !string.IsNullOrWhiteSpace(_profileApplicationStatus));
        _bindings.Set("profile.applicationUnavailableVisible",
            _modelApplications is null || _applicationSessions is null);
        _bindings.Set("profile.applicationUnavailableReason", _modelApplications is null
            ? "Application state is unavailable in this view."
            : _applicationSessions is null
                ? "No connected inference runtime reports affected sessions. Connect a runtime before applying an allocation."
                : string.Empty);
    }

    private async Task StartProfileApplicationAsync(CancellationToken token)
    {
        var model = _profileModel;
        if (model is null || _modelApplications is null || _applicationSessions is null ||
            !ProfileModelCurrent || _profileBusy || _profileApplicationBusy) return;
        _profileApplicationBusy = true;
        _profileApplicationStatus = "Reading the affected sessions…";
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileApplicationStatus = "Sign in to a local profile before applying a model setting."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var affected = await AwaitDiscoverSourceAsync(
                _applicationSessions.ReadAffectedAsync(modelKey, "chat", token));
            if (!_active) return;
            _profileApplicationSessions = affected;
            _profileApplicationAvailable = affected.Count > 0;
            var attemptNumber = _profileApplicationHistory.Count == 0 ? 1
                : _profileApplicationHistory.Max(item => item.Request.AttemptNumber) + 1;
            var begun = HomeModelApplicationEditor.Begin(new(profileId, modelKey, "chat",
                ProfileRequestedTokensValue(), "scope:" + modelKey, attemptNumber), affected, DateTimeOffset.UtcNow);
            if (!begun.Succeeded || begun.Attempt is null)
            { _profileApplicationStatus = begun.Explanation; return; }
            var applying = HomeModelApplicationEditor.Advance(begun.Attempt);
            if (!applying.Succeeded || applying.Attempt is null)
            { _profileApplicationStatus = applying.Explanation; return; }
            _profileApplication = applying.Attempt;
            _profileApplicationStatus = applying.Explanation;
            RefreshModelProfile();
            await _modelApplications.AppendAsync(profileId, modelKey, applying.Attempt, token);
            if (!_active) return;
            var results = await AwaitDiscoverSourceAsync(_applicationSessions.ApplyAsync(applying.Attempt, token));
            if (!_active) return;
            var tracked = applying.Attempt;
            foreach (var result in results)
            {
                var acknowledged = HomeModelApplicationEditor.Acknowledge(tracked, result.SessionId,
                    result.Succeeded, result.ConfirmedTokens, result.Explanation);
                if (acknowledged.Attempt is { } next) tracked = next;
            }
            var completed = HomeModelApplicationEditor.Complete(tracked,
                results.Count == 0 ? "No session acknowledged the retained request; it remains unresolved." : null);
            if (completed.Attempt is not { } finished)
            { _profileApplicationStatus = completed.Explanation; return; }
            _profileApplication = finished;
            _profileApplicationStatus = completed.Explanation;
            await _modelApplications.AppendAsync(profileId, modelKey, finished, token);
            if (!_active) return;
            _profileApplicationHistory = await AwaitDiscoverSourceAsync(
                _modelApplications.ListAsync(profileId, modelKey, token));
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        { _profileApplicationStatus = "The runtime reported an invalid outcome; the last confirmed allocation is retained."; }
        catch (InvalidOperationException)
        { _profileApplicationStatus = "The inference runtime or application store is unavailable right now."; }
        finally
        {
            _profileApplicationBusy = false;
            RefreshModelProfile();
        }
    }

    private int ProfileRequestedTokensValue() =>
        _profileContext?.EffectiveTokens
        ?? HomeModelContextPolicy.InitialManualTokens(_profileModel?.ContextLimit ?? 0)
        ?? 4_000;

    private async Task RetryProfileApplicationAsync(CancellationToken token)
    {
        var model = _profileModel;
        var previous = _profileApplication;
        if (model is null || previous is null || _modelApplications is null || _applicationSessions is null ||
            !ProfileModelCurrent || _profileBusy || _profileApplicationBusy) return;
        _profileApplicationBusy = true;
        _profileApplicationStatus = "Retrying only the unresolved sessions…";
        RefreshModelProfile();
        try
        {
            var actor = await AwaitDiscoverSourceAsync(_currentProfile!(token));
            if (!_active || actor?.ProfileId is not { Length: > 0 } profileId)
            { _profileApplicationStatus = "Sign in to a local profile before retrying an application."; return; }
            var modelKey = new ModelIdentity(model.Identity.ProviderId, model.Identity.ModelId).StableKey;
            var retry = HomeModelApplicationEditor.RetryUnresolved(previous, DateTimeOffset.UtcNow);
            if (!retry.Succeeded || retry.Attempt is not { } retrying)
            { _profileApplicationStatus = retry.Explanation; return; }
            _profileApplication = retrying;
            _profileApplicationStatus = retry.Explanation;
            RefreshModelProfile();
            await _modelApplications.AppendAsync(profileId, modelKey, retrying, token);
            if (!_active) return;
            var results = await AwaitDiscoverSourceAsync(_applicationSessions.ApplyAsync(retrying, token));
            if (!_active) return;
            var tracked = retrying;
            foreach (var result in results)
            {
                var acknowledged = HomeModelApplicationEditor.Acknowledge(tracked, result.SessionId,
                    result.Succeeded, result.ConfirmedTokens, result.Explanation);
                if (acknowledged.Attempt is { } next) tracked = next;
            }
            var completed = HomeModelApplicationEditor.Complete(tracked);
            if (completed.Attempt is not { } finished)
            { _profileApplicationStatus = completed.Explanation; return; }
            _profileApplication = finished;
            _profileApplicationStatus = completed.Explanation;
            await _modelApplications.AppendAsync(profileId, modelKey, finished, token);
            if (!_active) return;
            _profileApplicationHistory = await AwaitDiscoverSourceAsync(
                _modelApplications.ListAsync(profileId, modelKey, token));
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        { _profileApplicationStatus = "The runtime reported an invalid recovery outcome; confirmed allocations are retained."; }
        catch (InvalidOperationException)
        { _profileApplicationStatus = "The inference runtime or application store is unavailable right now."; }
        finally
        {
            _profileApplicationBusy = false;
            RefreshModelProfile();
        }
    }

    private bool TrySetProfileApplicationValue(string path, object? value) => false;
}
