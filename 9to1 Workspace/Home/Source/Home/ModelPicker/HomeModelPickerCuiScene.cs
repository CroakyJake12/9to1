using System.ComponentModel;
using System.Text.Json;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using Dulche.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Application.Haven;
using HavenOS.Home.Core;

namespace HavenOS.Home;

public enum HomeModelPickerAction
{
    Refresh,
    RefreshCatalogue,
    AddCatalogueCandidate,
    SelectCategory,
    SelectRoute,
    SetCandidateEnabled,
    MoveCandidateUp,
    MoveCandidateDown,
    SaveRoute,
    FinishAudit,
    PreviewResolution,
    SetReasoningLevel,
    CommitReasoningLevel,
    ToggleFamily,
    DiscardRoute,
    SelectCompactRole,
    ToggleCompactSection,
    ChooseCompactModel,
    RefreshConversation,
    ChooseCompactSpecialist,
    RetryModelPreparation,
    StopModelPreparationWait,
    SelectFirstTimeContextPolicy,
    SetFirstTimeContextTokens,
    StepFirstTimeContextTokens,
    SaveFirstTimeContextPolicy,
    BeginContextPolicyEdit,
    CancelContextPolicyEdit,
}

public sealed record HomeModelPickerActionRequest(
    HomeModelPickerAction Action,
    string? Scope = null,
    string? Category = null,
    string? RouteId = null,
    string? ProviderId = null,
    string? ModelId = null,
    string? ArtifactRevision = null,
    bool? Enabled = null,
    string? Capability = null,
    string? AppId = null,
    string? AgentId = null,
    string? ReasoningLevelId = null,
    JsonElement? Context = null,
    string? FamilyKey = null,
    HomeModelPickerSpecialistSelection? SpecialistSelection = null,
    string? ContextPolicy = null,
    int? ContextTokens = null,
    int? StepDirection = null)
{
    // Native UI only. A serialised request cannot supply a Home decision.
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<string, CancellationToken, Task<bool>>? ConfirmPickerClick { get; init; }
}

/// <summary>V7 first-time context setup for one newly chosen unconfigured model. The choice is not
/// preselected; Auto/Set Manually are explicit. A saved policy is loaded from the durable default
/// profile and hides this setup rather than repeating it.</summary>
public sealed record HomeModelPickerFirstTimeContext(
    string StableKey,
    string DisplayName,
    long ModelCapacity,
    HomeModelContextPolicyMode Mode,
    int? RequestedTokens,
    int? EffectiveTokens,
    string? Explanation,
    bool HasChoice,
    long? ExpectedRevision = null)
{
    internal string? TypedTokens { get; init; }
}

/// <summary>Owns the authored Home model-picker CUI document and the typed action queue for its host.</summary>
public sealed partial class HomeModelPickerCuiSurface : ICuiBindingContext, INotifyPropertyChanged
{
    private readonly Queue<HomeModelPickerActionRequest> _actions = new();
    private readonly HashSet<string> _expandedFamilies = new(StringComparer.Ordinal);
    private HomeModelFamilyReleaseContext _familyRelease = new();
    private bool _catalogueObserved;
    private bool _catalogueReadFailed;
    private HavenModelProjectionSnapshot? _compactModel;
    private HomeModelRouteContract? _mainRoute;
    private HomeModelRouteContract? _voiceRoute;
    private readonly Dictionary<(string Role, string Section), bool> _compactSections = new();
    private readonly Dictionary<string, int> _requestedReasoningPercentages = new(StringComparer.Ordinal);
    private string? _compactStatus;
    private HomeModelPickerFirstTimeContext? _firstTimeContext;
    private HomeModelContextPolicyRecord? _savedContextPolicy;
    private bool _editingContextPolicy;
    private string? _contextPolicyStatus;

    internal const string MainRole = "chat";
    internal const string VoiceRole = "voice";
    internal const string VisionRole = "vision";
    public string CompactRole { get; private set; } = MainRole;
    internal bool CanEditCompactRoute => MatchesRole(Category) &&
        State is { DraftRoute: not null, IsBusy: false, RouteRefreshRequired: false };
    private bool MatchesRole(string category) => CompactRole switch
    {
        MainRole => IsMainCategory(category),
        VoiceRole => string.Equals(category, VoiceRole, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public HomeModelPickerCuiSurface(CuiDocument document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
    }

    public CuiDocument Document { get; }
    public HomeModelPickerEditorState State { get; private set; } = HomeModelPickerEditorState.Initial;
    public string Scope { get; private set; } = "global";
    public string Category { get; private set; } = "chat";
    public string? ScopeId { get; private set; }
    public IReadOnlyList<string> EffectiveAdvertisedReasoningIds { get; private set; } = [];
    public string? EffectiveProviderId { get; private set; }
    public string? EffectiveModelId { get; private set; }
    public string? EffectiveArtifactRevision { get; private set; }
    public string? EffectiveSelectedReasoningId { get; private set; }
    public IReadOnlyList<HomeModelPickerCatalogueEntry> Catalogue { get; private set; } = [];
    public string CatalogueStatus { get; private set; } = "Refresh the model list to add a model to your route.";
    public string? PendingApprovalRequestId { get; set; }
    public string? PendingAuditRequestId { get; set; }
    public bool IsSettingsOpen { get; private set; }
    public bool ShowDiagnostics { get; set; }
    public HomeModelPickerCuiProjection Projection { get; private set; } =
        new(HomeModelPickerEditorState.Initial, "global", "chat");
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>True once a real route snapshot has been applied to this surface.</summary>
    public bool HasSnapshot => Projection.HasSnapshot;

    public bool TryGetValue(string path, out object? value)
    {
        if (TryGetRuntimeValue(path, out value)) return true;
        if (TryGetConversationValue(path, out value)) return true;
        switch (path)
        {
            case "IsSettingsOpen": value = IsSettingsOpen; return true;
            case "ShowRouteStatus": value = ShowDiagnostics || State.StatusCode != "Ready"; return true;
            case "ModelDiagnostics": value = ShowDiagnostics; return true;
            case "ShowCatalogueNotice": value = ShowDiagnostics || !_catalogueObserved || _catalogueReadFailed; return true;
            case "EmptyModelList": value = _catalogueObserved && !_catalogueReadFailed && Catalogue.Count == 0; return true;
            case "BrowseCatalogue": value = IsSectionOpen("catalogue"); return true;
            case "CatalogueChevron": value = SectionChevron("catalogue"); return true;
            case "CatalogueLabel": value = IsSectionOpen("catalogue") ? "Hide available models" : "Browse models to add"; return true;
            case "ShowModelWarning": value = CompactIdentity is not null && CompactCatalogueModel is null &&
                _catalogueObserved && !IsCompactModelResolved; return true;
            case "HasSettingsHardwareFit": value = ShowDiagnostics ||
                CompactCatalogueModel?.Presentation?.KnownHardwareMemoryBytes is > 0; return true;
            case "IsPickerOpen": value = !IsSettingsOpen; return true;
            case "CanDiscardRoute": value = CanDiscardRoute(State); return true;
            case "RouteRefreshRequired": value = State.RouteRefreshRequired; return true;
            // Expanded model settings (Atlas host-model-settings) needs the same real
            // projections as the compact picker, but with explicit truthful labels when
            // nothing is configured. These never invent a model or a route.
            case "SettingsModelSource": value = SettingsModelSourceValue; return true;
            case "SettingsModelState": value = SettingsModelStateValue; return true;
            case "SettingsRouteId": value = CompactRoute?.RouteId is { Length: > 0 } ? HumanRouteLabel : "Not configured"; return true;
            case "SettingsRouteState":
                value = !HasSnapshot ? "No route loaded"
                    : State.PendingApprovalRequestId is not null ? "Change pending review"
                    : State.PendingAuditRequestId is not null ? "Route audit pending"
                    : State.HasUnsavedChanges ? "Draft changes not saved"
                    : CompactRoute?.RouteId is { Length: > 0 } ? "· " + HumanRouteLabel
                    : "No route configured";
                return true;
            case "HasSettingsDraft": value = State.HasUnsavedChanges; return true;
            case "SettingsHardwareFit":
                value = CompactCatalogueModel is { } entry
                    ? new HomeModelPickerCatalogueRow(entry).TryGetValue("HardwareFit", out var fit) ? fit : "Not reported"
                    : "Not checked";
                return true;
            case "CanCommitReasoningLevel": value = CanCommitCompactReasoningLevel; return true;
            case "IsMainRole": value = CompactRole == MainRole; return true;
            case "CompactMainAccent": value = CompactRole == MainRole ? "Secondary" : "None"; return true;
            case "IsVoiceRole": value = CompactRole == VoiceRole; return true;
            case "CompactVoiceAccent": value = CompactRole == VoiceRole ? "Secondary" : "None"; return true;
            case "IsVisionRole": value = CompactRole == VisionRole; return true;
            case "CompactVisionAccent": value = CompactRole == VisionRole ? "Secondary" : "None"; return true;
            case "CompactContextOpen": value = IsSectionOpen("context"); return true;
            case "SetupChevron": value = SectionChevron("setup"); return true;
            case "ShowContextSetup": value = _firstTimeContext is not null && IsSectionOpen("setup"); return true;
            case "CanInspectContext": value = _firstTimeContext is null && HasSessionSelection; return true;
            case "InspectingContext": value = _firstTimeContext is null && IsSectionOpen("context"); return true;
            case "ShowSessionTile": value = CompactIdentity is not null || CompactRole == MainRole; return true;
            case "HasCurrentModel": value = HasSessionSelection; return true;
            case "ModelListLabel": value = !HasSessionSelection ? "Choose a model" : "Switch Model"; return true;
            case "CompactModelOpen": value = IsSectionOpen("model"); return true;
            case "CompactParticipantOpen": value = IsSectionOpen("participant"); return true;
            case "CompactContextChevron": value = SectionChevron("context"); return true;
            case "CompactModelChevron": value = SectionChevron("model"); return true;
            case "CompactParticipantChevron": value = SectionChevron("participant"); return true;
            case "CompactContextDisclosureName": value = SectionName("context", "Context"); return true;
            case "CompactModelDisclosureName": value = SectionName("model", (CompactRouteIsDraft ? "Pending: " : "") + CompactDisplayName); return true;
            case "CompactParticipantDisclosureName": value = SectionName("participant", "Default assistant"); return true;
            case "CompactModelName":
                value = (CompactRouteIsDraft ? "Pending: " : "") + CompactDisplayName;
                return true;
            case "CompactModelSource":
                value = CompactCatalogueModel is { IsLocal: true } || IsCompactModelResolved && _compactModel is { LocalityKnown: true, IsLocal: true }
                    ? "This device" : HomeModelLabels.Provider(CompactCatalogueModel?.ProviderName ?? CompactIdentity?.ProviderId ?? "");
                return true;
            case "HasCompactModelSource": value = CompactIdentity is not null; return true;
            case "CompactModelState":
                value = CompactModelStateValue;
                return true;
            case "CompactReasoning":
                value = CompactReasoningChoices.Count > 0 && _compactModel is { } model
                    ? HomeModelPickerReasoningLabels.LabelForLevel(model.AdvertisedReasoningIds, model.SelectedReasoningId)
                        ?? model.SelectedReasoningId ?? "Provider default"
                    : "Unavailable";
                return true;
            case "CompactReasoningChoices": value = CompactReasoningChoices; return true;
            case "HasCompactReasoningChoices": value = CompactReasoningChoices.Count > 0; return true;
            // V7 requested/effective reasoning mapping. The requested value is the 0–100 step-10
            // Quick-to-Deep scale; the effective value is the model's actual supported level.
            case "CompactRequestedReasoning": value = CompactRequestedReasoningLabel; return true;
            case "CompactRequestedReasoningPercentage": value = CompactRequestedReasoningPercentageValue; return true;
            case "HasCompactReasoningControl": value = HasCompactReasoningControl; return true;
            case "HasCompactReasoningSlider": value = HasCompactReasoningSlider; return true;
            case "IsCompactReasoningFixed": value = IsCompactReasoningFixed; return true;
            case "HasCompactReasoningUnavailable": value = HasCompactReasoningUnavailable; return true;
            case "CompactEffectiveReasoning": value = CompactEffectiveReasoningLabel; return true;
            case "HasCompactEffectiveReasoning": value = HasCompactEffectiveReasoning; return true;
            case "CompactReasoningExplanation": value = CompactReasoningExplanation; return true;
            case "CanSetCompactRequestedReasoning": value = CanSetCompactRequestedReasoning; return true;
            case "CompactContextCapacity":
                value = _savedContextPolicy is { } allocation ? $"{allocation.EffectiveTokens:N0} tokens" :
                    SessionModel?.InitialCloudBudget is > 0 and var initialBudget ? $"{initialBudget:N0} token budget" :
                    SessionModel?.ContextWindow is > 0 and var capacity
                        ? $"{capacity:N0} tokens" + (SessionModel.ContextEstimated ? " · Estimated" : "") :
                    SessionModel?.IsLocal == false ? "Provider managed" : (ShowDiagnostics ? "Capacity unknown" : "No published limit");
                return true;
            case "CompactContextDetails":
                value = SessionModel?.ContextWindow is { } reported && reported > 0
                    ? SessionModel.ContextEstimated ? $"Estimated working limit · {reported:N0} tokens"
                        : SessionModel.ProviderId == "dulche-local" ? $"Dulche runtime capacity · {reported:N0} tokens"
                        : $"Reported model capacity · {reported:N0} tokens"
                    : SessionModel?.IsLocal == false
                        ? "The provider does not report a maximum. Set your limit in the model profile."
                        : "The selected model reports no context capacity.";
                return true;
            // V7 first-time context policy (Auto / Set Manually). The setup is only exposed while a
            // real durable policy is absent for the selected model; a saved policy is read back and
            // shown without repeating setup.
            case "HasFirstTimeContextSetup": value = _firstTimeContext is not null; return true;
            case "FirstTimeContextHeading": value = _editingContextPolicy ? "Edit context" : NeedsModelSetup ? "Set up model" : "Context"; return true;
            case "FirstTimeContextName": value = _firstTimeContext?.DisplayName ?? ""; return true;
            case "FirstTimeContextCapacity": value = FirstTimeContextCapacityLabel; return true;
            case "FirstTimeContextChoiceMessage":
                value = _editingContextPolicy
                    ? "Changes apply to the next request. The saved conversation stays unchanged."
                    : "Choose how much conversation context this model should use.";
                return true;
            case "FirstTimeContextSaveLabel": value = _editingContextPolicy ? "Save context changes" : "Save context policy"; return true;
            case "CanCancelFirstTimeContextPolicy": value = _editingContextPolicy; return true;
            case "CanChooseFirstTimeContextPolicy": value = CanChooseFirstTimeContextPolicy; return true;
            case "IsFirstTimeContextAuto":
                value = _firstTimeContext is { Mode: HomeModelContextPolicyMode.Auto }; return true;
            case "IsFirstTimeContextManual":
                value = _firstTimeContext is { Mode: HomeModelContextPolicyMode.Manual }; return true;
            case "FirstTimeContextAutoAccent":
                value = _firstTimeContext is { Mode: HomeModelContextPolicyMode.Auto, HasChoice: true } ? "Secondary" : "None";
                return true;
            case "FirstTimeContextManualAccent":
                value = _firstTimeContext is { Mode: HomeModelContextPolicyMode.Manual, HasChoice: true } ? "Secondary" : "None";
                return true;
            case "FirstTimeContextTokens": value = FirstTimeContextTokensValue; return true;
            case "ContextTokenDraft":
                value = _firstTimeContext?.TypedTokens ?? FirstTimeContextTokensValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            case "CanEditFirstTimeContextTokens": value = CanEditFirstTimeContextTokens; return true;
            case "CanStepFirstTimeContextUp": value = CanStepFirstTimeContextTokens(1); return true;
            case "CanStepFirstTimeContextDown": value = CanStepFirstTimeContextTokens(-1); return true;
            case "FirstTimeContextEffective": value = FirstTimeContextEffectiveLabel; return true;
            case "HasFirstTimeContextExplanation": value = !string.IsNullOrWhiteSpace(FirstTimeContextExplanation); return true;
            case "FirstTimeContextExplanation": value = FirstTimeContextExplanation; return true;
            case "CanSaveFirstTimeContextPolicy": value = CanSaveFirstTimeContextPolicy; return true;
            case "HasSavedContextPolicyEdit": value = CanEditSavedContext; return true;
            case "ContextReadOnly": value = !CanEditSavedContext; return true;
            case "ContextEditName": value = $"Edit context limit · {SessionContextHint}"; return true;
            case "HasContextPolicyStatus": value = !string.IsNullOrWhiteSpace(_contextPolicyStatus); return true;
            case "ContextPolicyStatus": value = _contextPolicyStatus; return true;
            case "CompactCatalogue":
                value = CompactCatalogueRows();
                return true;
            case "HasCompactCatalogueMessage": value = CompactCatalogueMessage.Length > 0; return true;
            case "CompactCatalogueMessage": value = CompactCatalogueMessage; return true;
            case "HasCompactRouteMessage": value = CompactRouteMessage.Length > 0; return true;
            case "CompactRouteMessage": value = CompactRouteMessage; return true;
            case "CanChooseCompactModel": value = CanEditCompactRoute && !_preparationWaiting; return true;
            case "HasCompactRouteActions":
                value = State.HasUnsavedChanges || State.PendingAuditRequestId is not null || PendingAuditRequestId is not null;
                return true;
            case "CanSaveCompactRoute":
                value = CanEditCompactRoute && State.HasUnsavedChanges && State.PendingAuditRequestId is null;
                return true;
            case "HasCompactPendingApproval":
                value = State.PendingApprovalRequestId is not null || PendingApprovalRequestId is not null;
                return true;
            case "HasCompactPendingAudit":
                value = State.PendingAuditRequestId is not null || PendingAuditRequestId is not null;
                return true;
            case "HasCompactStatus": value = !string.IsNullOrWhiteSpace(_compactStatus); return true;
            case "CompactStatus": value = _compactStatus; return true;
            default: return Projection.TryGetValue(path, out value);
        }
    }

    // Route identities embed the profile GUID ("home.profile:{guid}:chat"); ordinary
    // settings must show the human route purpose, never the internal identifier.
    private string HumanRouteLabel => CompactRole switch
    {
        MainRole => "Chat route",
        VoiceRole => "Voice route",
        VisionRole => "Vision route",
        _ => "Configured route",
    };

    private string CompactCatalogueMessage => _catalogueReadFailed ? CatalogueStatus : !_catalogueObserved
        ? "Refresh to discover models."
        : Catalogue.Any(entry => MatchesCompactCapability(entry, CompactRole) && IsPickerVisible(entry)) ? ""
        : CompactRole == VoiceRole ? "No voice models available."
        : CompactRole == VisionRole ? "No vision models available."
        : "Add a model in Model Hub to get started.";

    private string CompactRouteMessage => CompactRole == VisionRole ? "A separate Vision route is unavailable."
        : CanEditCompactRoute || State.RouteRefreshRequired ? "" : "Select this role again to open its route.";

    private bool CompactRouteIsDraft => MatchesRole(Category) && State.HasUnsavedChanges;
    private HomeModelRouteContract? CompactRoute => CompactRouteIsDraft ? State.DraftRoute : CompactRole switch
    {
        MainRole => _mainRoute,
        VoiceRole => _voiceRoute,
        _ => null,
    };

    private HomeModelRouteCandidate? CompactIdentity => CompactRoute?.Candidates.Where(candidate => candidate.Enabled)
        .OrderBy(candidate => candidate.Order).FirstOrDefault()
        ?? (CompactRole == MainRole && !CompactRouteIsDraft && _compactModel is { ProviderId: { } provider, ModelId: { } model }
            ? new(provider, model, null, true, 0) : null);

    private bool IsCompactModelResolved => CompactRole == MainRole && CompactIdentity is { } candidate &&
        _compactModel is { } model && string.Equals(candidate.ProviderId, model.ProviderId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(candidate.ModelId, model.ModelId, StringComparison.OrdinalIgnoreCase);

    private HomeModelPickerCatalogueEntry? CompactCatalogueModel => CompactIdentity is { } identity
        ? Catalogue.FirstOrDefault(entry => StringComparer.Ordinal.Equals(entry.ProviderId, identity.ProviderId) &&
            StringComparer.Ordinal.Equals(entry.ModelId, identity.ModelId) &&
            StringComparer.Ordinal.Equals(entry.ArtifactRevision, identity.ArtifactRevision))
        : null;

    // Presentation only. Context edits, loads and persistent route mutations
    // must still use the configured identity, never an inferred conversation.
    public bool HasSessionSelection => CompactIdentity != null || ConversationModel != null;
    internal HomeModelPickerCatalogueEntry? SessionModel => CompactIdentity == null ? ConversationModel : CompactCatalogueModel;

    // A chat may already have an admitted model before the first profile
    // selection. Showing it here does not create a route or enable execution.
    private string CompactDisplayName => SessionModel is { } model
        ? HomeModelLabels.Name(model.DisplayName, model.ModelId)
        : CompactIdentity is null ? "Choose a model"
        : CompactIdentity.ProviderId == "dulche-local" ? "Saved local model"
        : HomeModelLabels.Name(null, CompactIdentity.ModelId);

    private string SettingsModelSourceValue =>
        CompactCatalogueModel is { IsLocal: true } || IsCompactModelResolved && _compactModel is { LocalityKnown: true, IsLocal: true }
            ? "This device"
            : HomeModelLabels.Provider(CompactCatalogueModel?.ProviderName ?? CompactIdentity?.ProviderId ?? "Not configured");

    private string CompactModelStateValue =>
        CompactRouteIsDraft ? "Route preference pending"
        : IsCompactModelResolved ? "Current route choice"
        : CompactIdentity is null ? ""
        : CompactCatalogueModel is null && _catalogueObserved ? "Saved preference unavailable in the catalogue"
        : "Saved route preference";

    private string SettingsModelStateValue =>
        CompactModelStateValue is { Length: > 0 } state ? state : "Not configured";

    private bool HasEffectiveReasoningModel =>
        !string.IsNullOrWhiteSpace(EffectiveProviderId) && !string.IsNullOrWhiteSpace(EffectiveModelId);

    /// <summary>The per-role V7 requested percentage. Each role keeps its own position, so choosing a
    /// model in another role never moves the requested value of this one.</summary>
    private int? RequestedReasoningPercentage =>
        _requestedReasoningPercentages.TryGetValue(CompactRole, out var value) ? value : null;

    /// <summary>The requested percentage mapped onto this model's actual advertised levels. Null when
    /// no request exists yet; an unavailable/fixed model is still reported through the state bindings.</summary>
    private ReasoningRequestMapping? RequestedReasoningMapping =>
        HasEffectiveReasoningModel && RequestedReasoningPercentage is { } requested &&
        EffectiveAdvertisedReasoningIds.Count > 0
            ? ReasoningRequestMapping.Map(requested, EffectiveAdvertisedReasoningIds)
            : null;

    private bool IsCompactVoiceNotConfigured => CompactRole == VoiceRole && !HasEffectiveReasoningModel;

    private string CompactRequestedReasoningLabel =>
        IsCompactVoiceNotConfigured ? "Not configured"
        : !HasEffectiveReasoningModel || EffectiveAdvertisedReasoningIds.Count == 0 ? "Unavailable"
        : EffectiveAdvertisedReasoningIds.Count == 1 ? "Fixed"
        : RequestedReasoningPercentage is { } requested ? $"{requested}%"
        : "Provider default";

    private double CompactRequestedReasoningPercentageValue => RequestedReasoningPercentage ?? 50;

    private bool HasCompactReasoningControl =>
        HasEffectiveReasoningModel && EffectiveAdvertisedReasoningIds.Count > 0;

    private bool HasCompactReasoningSlider =>
        HasEffectiveReasoningModel && EffectiveAdvertisedReasoningIds.Count > 1;

    private bool IsCompactReasoningFixed =>
        HasEffectiveReasoningModel && EffectiveAdvertisedReasoningIds.Count == 1;

    private bool HasCompactReasoningUnavailable =>
        IsCompactVoiceNotConfigured || (HasEffectiveReasoningModel && EffectiveAdvertisedReasoningIds.Count == 0);

    private string CompactEffectiveReasoningLabel => IsCompactVoiceNotConfigured ? "Not configured"
        : RequestedReasoningMapping switch
        {
            { State: ReasoningRequestState.Mapped } mapping => $"{mapping.EffectivePercentage}%",
            { State: ReasoningRequestState.Fixed } => "Fixed",
            { State: ReasoningRequestState.Off } => "Off",
            { State: ReasoningRequestState.Unavailable } => "Unavailable",
            _ when !HasEffectiveReasoningModel => "Not confirmed",
            _ when EffectiveAdvertisedReasoningIds.Count == 1 => "Fixed",
            _ when EffectiveAdvertisedReasoningIds.Count == 0 => "Unavailable",
            _ => "Provider default"
        };

    private bool HasCompactEffectiveReasoning => HasEffectiveReasoningModel;

    private string CompactReasoningExplanation => IsCompactVoiceNotConfigured
        ? "Not configured. Choose a voice model to set reasoning."
        : RequestedReasoningMapping?.Explanation
        ?? (!HasEffectiveReasoningModel ? "No current model route is selected."
            : EffectiveAdvertisedReasoningIds.Count == 0
                ? "This model does not advertise reasoning levels."
                : EffectiveAdvertisedReasoningIds.Count == 1
                    ? "This model has one supported reasoning level, so the request is fixed."
                    : "Move the slider to request a reasoning level for this model.");

    private bool CanCommitCompactReasoningLevel => !_preparationWaiting &&
        State is { IsBusy: false, HasUnsavedChanges: false, RouteRefreshRequired: false, PendingAuditRequestId: null };

    private bool CanSetCompactRequestedReasoning =>
        HasCompactReasoningSlider && CanCommitCompactReasoningLevel;

    private IReadOnlyList<HomeModelPickerReasoningChoice> CompactReasoningChoices =>
        IsCompactModelResolved && MatchesRole(Category) && !CompactRouteIsDraft &&
        CompactIdentity is { } candidate && _compactModel is { } model
            ? new HomeModelPickerCandidateRow(candidate, model.AdvertisedReasoningIds, model.ProviderId, model.ModelId,
                candidate.ArtifactRevision, model.SelectedReasoningId).ReasoningLevelChoices
            : [];

    internal static bool MatchesCompactCapability(HomeModelPickerCatalogueEntry entry, string role)
    {
        var required = role switch
        {
            MainRole => nameof(Haven.Core.ToolCapability.Text),
            // Audio input or output alone does not establish conversational voice support.
            VoiceRole => "Voice",
            VisionRole => nameof(Haven.Core.ToolCapability.Vision),
            _ => null,
        };
        return required is not null && entry.Capabilities?.Any(value =>
            string.Equals(value, required, StringComparison.OrdinalIgnoreCase)) == true;
    }

    internal void SetCompactRole(string role)
    {
        CompactRole = role;
        // A first-time context policy is owned by one exact role/model. Never let an Inference
        // setup leak into Voice/Vision (or vice versa); the controller reloads it for the role.
        _firstTimeContext = null;
        _savedContextPolicy = null;
        _contextPolicyStatus = null;
        NotifyChanged();
    }

    // Running models and existing profiles can use their current context
    // without repeating first-use setup. The setup section remains optional.
    private bool NeedsModelSetup => _firstTimeContext is { ExpectedRevision: null } &&
        CompactCatalogueModel is { } model && IsSavedProfileVisible(model) is null &&
        CurrentRuntime is not { IsReady: true } && CurrentRuntime?.State != "on-demand";

    private bool IsSectionOpen(string section) =>
        _compactSections.TryGetValue((CompactRole, section), out var open)
            ? open : (section is "model" or "catalogue") && !HasSessionSelection;

    public void RevealModelList()
    {
        _compactSections[(CompactRole, "model")] = true;
        NotifyChanged();
    }

    internal void FinishCompactChoice()
    {
        _compactSections[(CompactRole, "model")] = false;
        _compactSections.Remove((CompactRole, "setup"));
        _modelQuery = "";
        NotifyChanged();
    }
    private string SectionChevron(string section) => IsSectionOpen(section) ? "icon:chevron-up" : "icon:chevron-down";
    private string SectionName(string section, string label) => $"{(IsSectionOpen(section) ? "Collapse" : "Expand")} {label}";

    internal bool ToggleCompactSection(string? section)
    {
        if (section is not ("model" or "context" or "participant" or "setup" or "catalogue")) return false;
        var key = (CompactRole, section);
        _compactSections[key] = !IsSectionOpen(section);
        NotifyChanged();
        return true;
    }

    internal void SetCompactStatus(string? status)
    {
        if (string.Equals(_compactStatus, status, StringComparison.Ordinal)) return;
        _compactStatus = status;
        NotifyChanged();
    }

    private bool CanChooseFirstTimeContextPolicy => _firstTimeContext is { ModelCapacity: > 0 };

    private string FirstTimeContextCapacityLabel => _firstTimeContext is { } setup
        ? setup.ModelCapacity > 0 ? FirstTimeContextModel?.ContextEstimated == true
                ? $"Estimated working limit · {setup.ModelCapacity:N0} tokens"
                : $"Reported capacity · {setup.ModelCapacity:N0} tokens"
            : (ShowDiagnostics ? "Capacity unknown" : "No published limit")
        : "";

    private int FirstTimeContextTokensValue => _firstTimeContext is { } setup
        ? setup.RequestedTokens ?? HomeModelContextPolicy.InitialManualTokens(setup.ModelCapacity) ?? 0
        : 0;

    private bool CanEditFirstTimeContextTokens => _firstTimeContext is
        { HasChoice: true, ModelCapacity: > 0, Mode: HomeModelContextPolicyMode.Manual };

    private bool CanStepFirstTimeContextTokens(int direction) =>
        CanEditFirstTimeContextTokens && _firstTimeContext is { } setup
        && HomeModelContextPolicy.CanStep(FirstTimeContextTokensValue, setup.ModelCapacity, direction);

    private string FirstTimeContextEffectiveLabel => _firstTimeContext?.EffectiveTokens is { } tokens
        ? $"{tokens:N0} tokens" : "Not chosen";

    private string FirstTimeContextExplanation => _firstTimeContext?.Explanation ?? "";

    private bool CanSaveFirstTimeContextPolicy => _firstTimeContext is { HasChoice: true, EffectiveTokens: > 0 };

    /// <summary>Applies a durable policy read for one exact model. A saved policy hides the setup so
    /// an already configured profile never repeats first-time selection; a missing policy exposes the
    /// real choice with its reported capacity, or an explicit unavailable explanation.</summary>
    public void ApplyFirstTimeContext(string stableKey, string displayName, long modelCapacity,
        HomeModelContextPolicyRecord? existing)
    {
        _editingContextPolicy = false;
        // A saved policy is only confirmed when the current model capacity can still admit it.
        // A reduced/unknown capacity exposes a correction setup with its real revision so a save
        // replaces the stale record through the same CAS owner instead of pretending it is usable.
        if (existing is not null && existing.StableKey == stableKey &&
            HomeModelContextPolicy.ForCurrentWindow(existing, modelCapacity, FirstTimeContextModel?.IsLocal == false,
                FirstTimeContextModel?.ContextEstimated == true) is { } applied)
        {
            _savedContextPolicy = applied;
            _firstTimeContext = null;
            _contextPolicyStatus = null;
            NotifyChanged();
            return;
        }
        if (existing is not null)
        {
            _savedContextPolicy = null;
            var requested = existing.Mode == HomeModelContextPolicyMode.Manual
                ? existing.EffectiveTokens
                : HomeModelContextPolicy.InitialManualTokens(modelCapacity);
            _firstTimeContext = new(stableKey, displayName, modelCapacity, existing.Mode, requested, null,
                modelCapacity <= 0
                    ? "The selected model reports no usable context capacity, so the saved policy cannot be confirmed."
                    : $"The saved {existing.EffectiveTokens:N0}-token policy exceeds this model's reported {modelCapacity:N0}-token capacity; choose a supported allocation.",
                HasChoice: true, ExpectedRevision: existing.Revision);
            _contextPolicyStatus = null;
            NotifyChanged();
            return;
        }
        _savedContextPolicy = null;
        _firstTimeContext = new(stableKey, displayName, modelCapacity, HomeModelContextPolicyMode.Auto,
            HomeModelContextPolicy.InitialManualTokens(modelCapacity), null,
            modelCapacity > 0 ? null : "The selected model reports no usable context capacity, so a policy cannot be saved.",
            HasChoice: false);
        _contextPolicyStatus = null;
        NotifyChanged();
    }

    private HomeModelContextPolicyDecision EvaluateContext(HomeModelContextPolicyRequest request, long capacity) =>
        HomeModelContextPolicy.EvaluateProfile(request, capacity, FirstTimeContextModel?.IsLocal == false,
            FirstTimeContextModel?.ContextEstimated == true);

    public bool SelectFirstTimeContextPolicy(string? policy)
    {
        if (_firstTimeContext is not { ModelCapacity: > 0 } setup) return false;
        HomeModelContextPolicyMode mode;
        if (string.Equals(policy, "auto", StringComparison.OrdinalIgnoreCase)) mode = HomeModelContextPolicyMode.Auto;
        else if (string.Equals(policy, "manual", StringComparison.OrdinalIgnoreCase)) mode = HomeModelContextPolicyMode.Manual;
        else return false;

        var requested = mode == HomeModelContextPolicyMode.Manual
            ? setup.RequestedTokens ?? HomeModelContextPolicy.InitialManualTokens(setup.ModelCapacity)
            : null;
        var decision = EvaluateContext(new(mode, requested), setup.ModelCapacity);
        _firstTimeContext = setup with
        {
            Mode = mode,
            HasChoice = true,
            TypedTokens = mode == HomeModelContextPolicyMode.Manual ? setup.TypedTokens : null,
            RequestedTokens = requested,
            EffectiveTokens = decision.Succeeded ? decision.EffectiveTokens : null,
            Explanation = decision.Explanation
        };
        NotifyChanged();
        return true;
    }

    public bool SetContextTokenDraft(string text) => UpdateContextTokens(HomeModelContextPolicy.ParseDraft(text), text);
    public bool SetFirstTimeContextTokens(int? tokens) => UpdateContextTokens(tokens ?? 0, null);

    private bool UpdateContextTokens(int requested, string? text)
    {
        if (_firstTimeContext is not { HasChoice: true, Mode: HomeModelContextPolicyMode.Manual } setup) return false;
        // Preserve the typed value even when it is invalid so the inline explanation stays attached
        // to the same input rather than silently replacing the user's entry.
        var decision = EvaluateContext(
            new(HomeModelContextPolicyMode.Manual, requested), setup.ModelCapacity);
        _firstTimeContext = setup with
        {
            TypedTokens = text,
            RequestedTokens = requested,
            EffectiveTokens = decision.Succeeded ? decision.EffectiveTokens : null,
            Explanation = decision.Explanation
        };
        NotifyChanged();
        return true;
    }

    public bool StepFirstTimeContextTokens(int direction)
    {
        if (_firstTimeContext is not { HasChoice: true, Mode: HomeModelContextPolicyMode.Manual } setup) return false;
        var current = FirstTimeContextTokensValue;
        if (!HomeModelContextPolicy.TryStep(current, setup.ModelCapacity, direction, out var next)) return false;
        return SetFirstTimeContextTokens(next);
    }

    public HomeModelContextPolicyDecision? EvaluateFirstTimeContextPolicy()
    {
        if (_firstTimeContext is not { HasChoice: true } setup) return null;
        return EvaluateContext(new(setup.Mode,
            setup.Mode == HomeModelContextPolicyMode.Manual ? FirstTimeContextTokensValue : null), setup.ModelCapacity);
    }

    public void ApplySavedContextPolicy(HomeModelContextPolicyRecord? record)
    {
        _savedContextPolicy = record;
        _editingContextPolicy = false;
        _firstTimeContext = null;
        _contextPolicyStatus = null;
        NotifyChanged();
    }

    private bool CanEditSavedContext => _firstTimeContext is null && _savedContextPolicy is not null &&
        FirstTimeContextModel?.ContextWindow is > 0;

    /// <summary>Opens the SAME Auto/Set Manually editor for an already saved policy so context can
    /// be changed later without repeating setup. The editor is seeded with the saved mode and
    /// effective allocation and retains the saved revision for its compare-and-swap save. A model
    /// without a confirmed saved policy exposes no edit action.</summary>
    public bool BeginContextPolicyEdit()
    {
        if (!CanEditSavedContext || _savedContextPolicy is not { } saved ||
            FirstTimeContextModel is not { ContextWindow: > 0 } model) return false;
        var requested = saved.Mode == HomeModelContextPolicyMode.Manual
            ? saved.EffectiveTokens
            : HomeModelContextPolicy.InitialManualTokens(model.ContextWindow);
        _firstTimeContext = new(saved.StableKey,
            model.DisplayName,
            model.ContextWindow.Value, saved.Mode, requested, saved.EffectiveTokens, null,
            HasChoice: true, saved.Revision);
        _editingContextPolicy = true;
        // Bring the same editor into the current viewport, including when
        // opened above a long catalogue of alternative models.
        _compactSections[(CompactRole, "model")] = false;
        _compactSections[(CompactRole, "setup")] = true;
        _contextPolicyStatus = null;
        NotifyChanged();
        return true;
    }

    /// <summary>Cancels a saved-policy edit and restores the confirmed reading. The durable record
    /// is never touched until the explicit save succeeds.</summary>
    public bool CancelContextPolicyEdit()
    {
        if (!_editingContextPolicy) return false;
        _editingContextPolicy = false;
        _firstTimeContext = null;
        _contextPolicyStatus = null;
        NotifyChanged();
        return true;
    }

    internal void ClearFirstTimeContext(string? status)
    {
        _firstTimeContext = null;
        _contextPolicyStatus = status;
        NotifyChanged();
    }

    public void SetContextPolicyStatus(string? status)
    {
        if (string.Equals(_contextPolicyStatus, status, StringComparison.Ordinal)) return;
        _contextPolicyStatus = status;
        NotifyChanged();
    }

    private void NotifyChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    internal static bool CanDiscardRoute(HomeModelPickerEditorState state) => state is
        { HasUnsavedChanges: true, IsBusy: false, PendingApprovalRequestId: null, PendingAuditRequestId: null };

    public void SetSettingsOpen(bool settingsOpen)
    {
        if (IsSettingsOpen == settingsOpen) return;
        IsSettingsOpen = settingsOpen;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void ApplyCompactModel(HavenModelProjectionSnapshot? model)
    {
        _compactModel = model;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public static HomeModelPickerCuiSurface LoadDefault()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "UI", "ModelPicker.cui");
        return new HomeModelPickerCuiSurface(new CuiRichParser().ParseFile(path));
    }

    public void ApplyState(HomeModelPickerEditorState state)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        if (state.Snapshot is { } snapshot)
        {
            Scope = snapshot.Scope;
            Category = snapshot.Category;
            ScopeId = snapshot.Routes.FirstOrDefault()?.ScopeId;
            var committed = snapshot.Routes.FirstOrDefault(route => route.RouteId == state.SelectedRouteId);
            if (IsMainCategory(Category)) _mainRoute = committed;
            if (string.Equals(Category, VoiceRole, StringComparison.OrdinalIgnoreCase)) _voiceRoute = committed;
        }
        RebuildProjection();
    }

    internal static bool IsMainCategory(string category) => string.Equals(category, "chat", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(category, "active", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies the effective resolved candidate's real advertised reasoning choices and selected
    /// label (from the shared Home-owned source) for the visible personal route.</summary>
    public void ApplyEffectiveReasoning(
        IReadOnlyList<string>? advertisedReasoningIds,
        string? providerId,
        string? modelId,
        string? artifactRevision,
        string? selectedReasoningId)
    {
        EffectiveAdvertisedReasoningIds = advertisedReasoningIds ?? [];
        EffectiveProviderId = providerId;
        EffectiveModelId = modelId;
        EffectiveArtifactRevision = artifactRevision;
        EffectiveSelectedReasoningId = selectedReasoningId;
        // A first genuine selected level establishes the requested position for this role. Once the
        // user has moved the requested slider, it is retained verbatim across model changes and only
        // revalidated against the new model's actual advertised levels.
        if (advertisedReasoningIds is { Count: > 1 } advertised && !string.IsNullOrWhiteSpace(selectedReasoningId)
            && !_requestedReasoningPercentages.ContainsKey(CompactRole)
            && HomeModelPickerReasoningLabels.TryTierPercentage(advertised, selectedReasoningId, out var tier))
            _requestedReasoningPercentages[CompactRole] = tier;
        RebuildProjection();
    }

    public void ApplyCatalogue(HomeModelCataloguePage? page, string status)
    {
        Catalogue = page?.Items ?? [];
        _catalogueObserved = page is not null;
        _catalogueReadFailed = page is null;
        if (page is not null) _familyRelease = page.FamilyRelease ?? new();
        CatalogueStatus = status;
        RebuildProjection();
    }

    private void RebuildProjection()
    {
        Projection = new HomeModelPickerCuiProjection(State, Scope, Category,
            EffectiveAdvertisedReasoningIds, EffectiveProviderId, EffectiveModelId, EffectiveArtifactRevision,
            EffectiveSelectedReasoningId, PendingApprovalRequestId, Catalogue, CatalogueStatus, _familyRelease, _expandedFamilies, _catalogueObserved, _catalogueReadFailed);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public bool Request(HomeModelPickerActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action == HomeModelPickerAction.ToggleFamily && !Projection.Families.Any(group => group.Identity == request.FamilyKey))
            return false;
        if ((request.Action is HomeModelPickerAction.SelectCategory or HomeModelPickerAction.SelectCompactRole) &&
            string.IsNullOrWhiteSpace(request.Category))
            return false;
        if (request.Action == HomeModelPickerAction.SelectRoute && string.IsNullOrWhiteSpace(request.RouteId))
            return false;
        if ((request.Action is HomeModelPickerAction.SetCandidateEnabled or HomeModelPickerAction.MoveCandidateUp or HomeModelPickerAction.MoveCandidateDown or HomeModelPickerAction.SetReasoningLevel or HomeModelPickerAction.AddCatalogueCandidate or HomeModelPickerAction.ChooseCompactModel)
            && (string.IsNullOrWhiteSpace(request.ProviderId) || string.IsNullOrWhiteSpace(request.ModelId) || (request.ArtifactRevision is not null && string.IsNullOrWhiteSpace(request.ArtifactRevision))))
            return false;
        if (request.Action == HomeModelPickerAction.SetCandidateEnabled && request.Enabled is null)
            return false;
        if (request.Action == HomeModelPickerAction.SetReasoningLevel && request.ReasoningLevelId is not null && string.IsNullOrWhiteSpace(request.ReasoningLevelId))
            return false;
        if (request.Action == HomeModelPickerAction.SelectFirstTimeContextPolicy && string.IsNullOrWhiteSpace(request.ContextPolicy))
            return false;
        if (request.Action == HomeModelPickerAction.SetFirstTimeContextTokens && request.ContextTokens is null)
            return false;
        if (request.Action == HomeModelPickerAction.StepFirstTimeContextTokens && request.StepDirection is not (1 or -1))
            return false;

        _actions.Enqueue(request);
        return true;
    }

    public bool ToggleFamily(string familyKey)
    {
        if (!Projection.Families.Any(group => group.Identity == familyKey)) return false;
        if (!_expandedFamilies.Add(familyKey)) _expandedFamilies.Remove(familyKey);
        RebuildProjection();
        return true;
    }

    public bool TryDequeueAction(out HomeModelPickerActionRequest request)
    {
        if (_actions.TryDequeue(out var action))
        {
            request = action;
            return true;
        }
        request = null!;
        return false;
    }
}

/// <summary>Routes CUI picker actions through Home's shared model-provider contract.</summary>
public sealed partial class HomeModelPickerCuiController(HomeModelPickerRouteEditor editor, HomeModelPickerCuiSurface? surface = null,
    HomeModelSelectionSource? source = null, AuthenticatedResourceActor? actor = null,
    IHomeModelPickerConversationSource? conversationSource = null,
    IHomeModelPickerRuntimeSource? runtimeSource = null,
    IHomeModelContextPolicyRepository? contextPolicyRepository = null,
    IHomeModelPickerFailureSink? failureSink = null,
    IHomeModelProfileRepository? modelProfileRepository = null,
    Func<string, CancellationToken, Task>? presentApproval = null)
{
    // Resume controller continuations on the caller's UI context. The route
    // editor and providers own their off-thread I/O. A surface notification
    // here can synchronously create controls or present the review window.
    private readonly HomeModelPickerRouteEditor _editor = editor ?? throw new ArgumentNullException(nameof(editor));
    private readonly HomeModelSelectionSource? _source = source;
    private readonly AuthenticatedResourceActor? _actor = actor;
    private readonly IHomeModelPickerConversationSource? _conversationSource = conversationSource;
    private readonly SemaphoreSlim _actionGate = new(1, 1);
    private long _generation;
    private readonly IHomeModelContextPolicyRepository? _contextPolicyRepository = contextPolicyRepository;
    private readonly IHomeModelPickerFailureSink? _failureSink = failureSink;
    private readonly IHomeModelProfileRepository? _modelProfileRepository = modelProfileRepository;
    private readonly Func<string, CancellationToken, Task>? _presentApproval = presentApproval;

    public HomeModelPickerCuiSurface Surface { get; } = surface ?? HomeModelPickerCuiSurface.LoadDefault();

    /// <summary>Optional currentness/publication seam. When set, it is revalidated immediately
    /// before surface state is applied so a retired panel or an actor switch can never publish a
    /// stale result. Null (standalone callers) publishes unconditionally.</summary>
    public Func<bool>? PublicationGate { get; set; }

    private bool CanPublish() => PublicationGate is null || PublicationGate();

    public async Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> OpenAsync(
        string scope = "global",
        string category = "chat",
        CancellationToken cancellationToken = default)
    {
        var result = await _editor.RefreshAsync(scope, category, cancellationToken: cancellationToken);
        if (CanPublish())
        {
            Surface.ApplyState(_editor.Current);
            await ApplyEffectiveReasoningAsync(cancellationToken);
            if (result.Succeeded && CanPublish()) await LoadCatalogueAsync(cancellationToken);
            if (result.Succeeded && CanPublish() && _conversationSource is not null)
                await RefreshConversationAsync(cancellationToken);
            if (result.Succeeded && CanPublish()) await RefreshContextPolicyAsync(cancellationToken);
            if (result.Succeeded && CanPublish()) await ObserveRuntimeAsync(cancellationToken);
        }
        return result;
    }

    public async Task<HomeCoreOperationResult<object>> ExecuteAsync(
        HomeModelPickerActionRequest action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Action == HomeModelPickerAction.StopModelPreparationWait)
        {
            if (!CanPublish()) return Failure<object>("PickerUnavailable", "The model picker is no longer current.");
            try { _preparationObservation?.Cancel(); }
            catch (ObjectDisposedException) { /* The observed operation just settled. */ }
            return new(true, "ObservationStopped", "Stopped waiting; no model was unloaded.");
        }
        await _actionGate.WaitAsync(cancellationToken);
        try
        {
            if (!CanPublish()) return Failure<object>("PickerUnavailable", "The model picker is no longer current.");
            if (_editor.Current.RouteRefreshRequired && ChangesRoute(action.Action))
                return Failure<object>("RouteRefreshRequired", "Refresh the saved route before editing.");
            return await ExecuteCurrentAsync(action, cancellationToken);
        }
        finally { _actionGate.Release(); }
    }

    private static bool ChangesRoute(HomeModelPickerAction action) => action is
        HomeModelPickerAction.ChooseCompactModel or HomeModelPickerAction.AddCatalogueCandidate or
        HomeModelPickerAction.SetCandidateEnabled or HomeModelPickerAction.SetReasoningLevel or
        HomeModelPickerAction.MoveCandidateUp or HomeModelPickerAction.MoveCandidateDown or
        HomeModelPickerAction.CommitReasoningLevel or HomeModelPickerAction.SaveRoute;

    private async Task<HomeCoreOperationResult<object>> ExecuteCurrentAsync(
        HomeModelPickerActionRequest action, CancellationToken cancellationToken)
    {
        HomeCoreOperationResult<object> result;
        try
        {
            if (action.Action is HomeModelPickerAction.SelectFirstTimeContextPolicy
                or HomeModelPickerAction.SetFirstTimeContextTokens
                or HomeModelPickerAction.StepFirstTimeContextTokens
                or HomeModelPickerAction.SaveFirstTimeContextPolicy
                or HomeModelPickerAction.BeginContextPolicyEdit
                or HomeModelPickerAction.CancelContextPolicyEdit)
            {
                result = await ExecuteFirstTimeContextAsync(action, cancellationToken);
            }
            else if (action.Action == HomeModelPickerAction.CommitReasoningLevel)
            {
                result = await CommitReasoningLevelAsync(action, cancellationToken);
            }
            else
            {
                result = action.Action switch
                {
                    HomeModelPickerAction.RefreshConversation => await RefreshConversationAsync(cancellationToken),
                    HomeModelPickerAction.ChooseCompactSpecialist => await ChooseSpecialistAsync(action.SpecialistSelection, cancellationToken),
                    HomeModelPickerAction.RefreshCatalogue => Box(await LoadCatalogueAsync(cancellationToken)),
                    HomeModelPickerAction.RetryModelPreparation => await PrepareSelectedModelAsync(cancellationToken),
                    HomeModelPickerAction.SelectCompactRole => await SelectCompactRoleAsync(action.Category, cancellationToken),
                    HomeModelPickerAction.ToggleCompactSection => CanPublish() && Surface.ToggleCompactSection(action.FamilyKey)
                        ? new(true, "SectionToggled", "Picker section updated.")
                        : Failure<object>("SectionUnavailable", "Choose a compact picker section."),
                    HomeModelPickerAction.AddCatalogueCandidate => Box(AddCatalogueCandidate(action)),
                    HomeModelPickerAction.ChooseCompactModel => await ChooseCompactModelAsync(action, cancellationToken),
                    HomeModelPickerAction.ToggleFamily => CanPublish() && Surface.ToggleFamily(action.FamilyKey ?? "")
                        ? new(true, "FamilyToggled", "Catalogue family expansion updated.")
                        : Failure<object>("FamilyNotFound", "Choose a current catalogue family."),
                    HomeModelPickerAction.Refresh => Box(await _editor.RefreshAsync(
                        action.Scope ?? Surface.Scope,
                        action.Category ?? Surface.Category,
                        cancellationToken: cancellationToken)),
                    HomeModelPickerAction.SelectCategory => Box(await _editor.RefreshAsync(
                        action.Scope ?? Surface.Scope,
                        Required(action.Category, "capability category"),
                        cancellationToken: cancellationToken)),
                    HomeModelPickerAction.SelectRoute => Box(_editor.SelectRoute(Required(action.RouteId, "route ID"))),
                    HomeModelPickerAction.SetCandidateEnabled => Box(_editor.SetCandidateEnabled(
                        Required(action.ProviderId, "provider ID"), Required(action.ModelId, "model ID"),
                        action.ArtifactRevision, action.Enabled
                        ?? throw new ArgumentException("Candidate enabled state is required.", nameof(action)))),
                    HomeModelPickerAction.SetReasoningLevel => Box(_editor.SetCandidateReasoningLevel(
                        Required(action.ProviderId, "provider ID"), Required(action.ModelId, "model ID"),
                        action.ArtifactRevision, action.ReasoningLevelId)),
                    HomeModelPickerAction.MoveCandidateUp => Box(Move(action, -1)),
                    HomeModelPickerAction.MoveCandidateDown => Box(Move(action, 1)),
                    HomeModelPickerAction.FinishAudit => await FinishAuditAsync(cancellationToken),
                    HomeModelPickerAction.SaveRoute => await SaveRouteAsync(cancellationToken),
                    HomeModelPickerAction.DiscardRoute => HomeModelPickerCuiSurface.CanDiscardRoute(_editor.Current)
                        ? Box(await _editor.RefreshAsync(Surface.Scope, Surface.Category, discardUnsavedChanges: true,
                            cancellationToken: cancellationToken))
                        : Failure<object>("DiscardUnavailable", "There are no editable route changes to discard."),
                    HomeModelPickerAction.PreviewResolution => Box(await _editor.PreviewAsync(
                        Required(action.Capability, "required capability"), action.AppId, action.AgentId, action.Context,
                        cancellationToken)),
                    _ => Failure<object>("UnsupportedAction", "This model-picker action is not supported."),
                };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (ArgumentException exception)
        {
            result = Failure<object>("InvalidArgument", exception.Message);
        }
        if (CanPublish() && action.Action != HomeModelPickerAction.ToggleCompactSection)
        {
            Surface.ApplyState(_editor.Current);
            if (!Surface.IsSettingsOpen)
                Surface.SetCompactStatus(result.Code == "ObservationStopped" ? result.Message
                    : result.Succeeded || action.Action == HomeModelPickerAction.RefreshCatalogue ? null : result.Message);
            await ApplyEffectiveReasoningAsync(cancellationToken);
            // A model change revalidates the retained requested percentage against the new
            // model's actual levels. When that maps to a different supported level, persist the
            // mapped level through the same guarded reasoning commit so the effective row and the
            // requested value cannot silently disagree. A refusal stays a separate visible status.
            if (result.Succeeded && action.Action == HomeModelPickerAction.ChooseCompactModel && CanPublish()
                && Surface.RetainedRequestedAlignment() is { } alignment)
            {
                var aligned = await CommitReasoningLevelAsync(new HomeModelPickerActionRequest(
                    HomeModelPickerAction.CommitReasoningLevel, ProviderId: alignment.ProviderId, ModelId: alignment.ModelId,
                    ArtifactRevision: alignment.ArtifactRevision, ReasoningLevelId: alignment.ReasoningLevelId),
                    cancellationToken);
                if (CanPublish()) await ApplyEffectiveReasoningAsync(cancellationToken);
                if (CanPublish() && !aligned.Succeeded) Surface.SetCompactStatus(aligned.Message);
            }
            if (result.Succeeded && _conversationSource is not null && CanPublish() && action.Action is
                (HomeModelPickerAction.ChooseCompactModel or HomeModelPickerAction.SaveRoute or
                 HomeModelPickerAction.CommitReasoningLevel or HomeModelPickerAction.Refresh or HomeModelPickerAction.RefreshCatalogue))
                await RefreshConversationAsync(cancellationToken);
        }
        if (!result.Succeeded)
            await PublishFailureAsync(action, result, cancellationToken);
        return result;
    }

    /// <summary>Publishes a consequential picker failure through the shared Home notification owner.
    /// Delivery is best effort: a missing owner, a refused publication or a cancelled delivery never
    /// changes the owning result, and routine validation refusals are filtered by the bridge.</summary>
    private async Task PublishFailureAsync(HomeModelPickerActionRequest request,
        HomeCoreOperationResult<object> result, CancellationToken cancellationToken)
    {
        if (_failureSink is null || !CanPublish()) return;
        if (HomeModelPickerFailureBridge.TryCreate(request, result, Surface.Scope, Surface.Category) is not { } failure) return;
        try { await _failureSink.PublishAsync(failure, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch { /* A notification delivery must never fail or replace the owning operation. */ }
    }

    private async Task<HomeCoreOperationResult<object>> ExecuteFirstTimeContextAsync(
        HomeModelPickerActionRequest action, CancellationToken cancellationToken)
    {
        switch (action.Action)
        {
            case HomeModelPickerAction.SelectFirstTimeContextPolicy:
                return CanPublish() && Surface.SelectFirstTimeContextPolicy(action.ContextPolicy)
                    ? new(true, "ContextPolicySelected", "Context policy choice updated.")
                    : Failure<object>("ContextPolicyUnavailable", "Choose Auto or Set Manually for the selected model.");
            case HomeModelPickerAction.SetFirstTimeContextTokens:
                if (!CanPublish() || !Surface.SetFirstTimeContextTokens(action.ContextTokens))
                    return Failure<object>("ContextTokensUnavailable", "Choose Set Manually before entering a token allocation.");
                return Surface.EvaluateFirstTimeContextPolicy() is { Succeeded: true }
                    ? new(true, "ContextTokensUpdated", "Context allocation updated.")
                    : Failure<object>(Surface.EvaluateFirstTimeContextPolicy()?.Code ?? "ContextTokensUnsupported",
                        Surface.EvaluateFirstTimeContextPolicy()?.Explanation ?? "This model does not support that allocation.");
            case HomeModelPickerAction.StepFirstTimeContextTokens:
                return CanPublish() && Surface.StepFirstTimeContextTokens(action.StepDirection ?? 0)
                    ? new(true, "ContextTokensStepped", "Context allocation moved to the next supported level.")
                    : Failure<object>("ContextTokensUnavailable", "No supported common context level exists in that direction.");
            case HomeModelPickerAction.SaveFirstTimeContextPolicy:
                return await SaveFirstTimeContextPolicyAsync(cancellationToken);
            case HomeModelPickerAction.BeginContextPolicyEdit:
                return CanPublish() && Surface.BeginContextPolicyEdit()
                    ? new(true, "ContextPolicyEditStarted", "Saved context policy is ready to edit.")
                    : Failure<object>("ContextPolicyEditUnavailable", "No confirmed saved context policy is available to edit.");
            case HomeModelPickerAction.CancelContextPolicyEdit:
                return CanPublish() && Surface.CancelContextPolicyEdit()
                    ? new(true, "ContextPolicyEditCancelled", "The saved context policy was left unchanged.")
                    : Failure<object>("ContextPolicyEditNotOpen", "No saved context-policy edit is open.");
            default:
                return Failure<object>("UnsupportedAction", "This context-policy action is not supported.");
        }
    }

    /// <summary>Reads the durable default-profile context policy for the currently selected model.
    /// A saved policy hides first-time setup; a missing policy exposes the real choice. A store fault
    /// or invalid record is surfaced as a concrete status, never silently presented as configured.</summary>
    private async Task RefreshContextPolicyAsync(CancellationToken cancellationToken)
    {
        if (_contextPolicyRepository is null || !CanPublish()) return;
        if (_actor is not { ProfileId: { Length: > 0 } profileId }) return;
        if (Surface.SessionModel is not { } model
            || string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.ModelId))
            return;
        var stableKey = HomeModelContextPolicyRepository.ProfileKey(profileId,
            new ModelIdentity(model.ProviderId, model.ModelId).StableKey);
        var capacity = model.ContextWindow is > 0 ? (long)model.ContextWindow.Value : 0;
        try
        {
            var existing = await _contextPolicyRepository.GetAsync(stableKey, cancellationToken);
            if (!CanPublish()) return;
            // Revalidate the exact model after the awaited read: a role/model switch during the read
            // must not publish a policy for the previous selection.
            if (Surface.SessionModel is not { } current
                || !string.Equals(current.ProviderId, model.ProviderId, StringComparison.Ordinal)
                || !string.Equals(current.ModelId, model.ModelId, StringComparison.Ordinal)
                || current.IsLocal != model.IsLocal || current.ContextWindow != model.ContextWindow ||
                current.ContextEstimated != model.ContextEstimated)
                return;
            // Conversation-only selections are read-only. For an unreported cloud
            // maximum the profile editor owns the manual budget, never Auto.
            if (Surface.FirstTimeContextModel is null || (current.IsLocal == false && capacity == 0))
                Surface.ApplySavedContextPolicy(existing?.StableKey == stableKey
                    ? HomeModelContextPolicy.ForCurrentWindow(existing, capacity, current.IsLocal == false, current.ContextEstimated)
                    : null);
            else
                Surface.ApplyFirstTimeContext(stableKey, model.DisplayName, capacity, existing);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            if (CanPublish()) Surface.SetContextPolicyStatus(
                "The saved context policy could not be read and was left unchanged. Set it again.");
        }
        catch (InvalidOperationException)
        {
            if (CanPublish()) Surface.SetContextPolicyStatus(
                "The saved context policy is unavailable right now. Retry when Home state is reachable.");
        }
    }

    private async Task<HomeCoreOperationResult<object>> SaveFirstTimeContextPolicyAsync(CancellationToken cancellationToken)
    {
        if (_contextPolicyRepository is null || !CanPublish())
            return Failure<object>("ContextPolicyUnavailable", "This host cannot save a model context policy.");
        if (Surface.FirstTimeContextSetup is not { } setup)
            return Failure<object>("ContextPolicyNotOffered", "No unconfigured model is awaiting context setup.");
        var model = Surface.FirstTimeContextModel;
        if (model is null || model.ContextWindow != setup.ModelCapacity || _actor?.ProfileId is not { Length: > 0 } profile ||
            setup.StableKey != HomeModelContextPolicyRepository.ProfileKey(profile, new ModelIdentity(model.ProviderId, model.ModelId).StableKey))
            return Failure<object>("ContextPolicyConflict", "The model changed. Reopen the picker to review its limit.");
        var decision = Surface.EvaluateFirstTimeContextPolicy();
        if (decision is null)
            return Failure<object>("ContextPolicyChoiceRequired", "Choose Auto or Set Manually before saving.");
        if (!decision.Succeeded || decision.EffectiveTokens is not { } effective)
            return Failure<object>(decision.Code, decision.Explanation);

        var record = new HomeModelContextPolicyRecord(setup.StableKey, decision.Mode,
            effective, decision.ModelCapacity ?? 0, (setup.ExpectedRevision ?? 0) + 1)
            { CloudBudgetOnly = model.IsLocal == false && decision.ModelCapacity is null };
        HomeModelContextPolicyRecord? saved;
        try
        {
            saved = await _contextPolicyRepository.SaveAsync(record, expectedRevision: setup.ExpectedRevision ?? 0,
                cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException)
        {
            return Failure<object>("ContextPolicyInvalid", "The saved context policy is invalid and was left unchanged.");
        }
        catch (InvalidOperationException)
        {
            return Failure<object>("ContextPolicyUnavailable", "The context-policy store is unavailable right now.");
        }
        if (!CanPublish()) return Failure<object>("PickerUnavailable", "The model picker is no longer current.");
        if (saved is null)
            return Failure<object>("ContextPolicyConflict",
                "The saved context policy changed. Reopen the picker and try again.");

        if (!ReferenceEquals(Surface.FirstTimeContextSetup, setup) || Surface.FirstTimeContextModel is not { } current ||
            current.ProviderId != model.ProviderId || current.ModelId != model.ModelId || current.IsLocal != model.IsLocal ||
            current.ContextWindow != model.ContextWindow || current.ContextEstimated != model.ContextEstimated ||
            _actor?.ProfileId != profile)
            return new(true, "ContextPolicySaved", "Context policy saved to the original model profile.");
        Surface.ApplySavedContextPolicy(saved);
        Surface.SetContextPolicyStatus("Context policy saved to this model profile.");
        // V7 s13.C: the first selection of a newly downloaded model creates a default
        // profile after setup. The context policy is the setup step; an existing profile is
        // never overwritten. Failure to create the profile does not undo the saved policy.
        if (model is not null &&
            (await EnsureDefaultModelProfileAsync(model, cancellationToken)) is
                HomeDefaultProfileOutcome.Created)
            await LoadModelProfilesAsync(cancellationToken);
        return new(true, "ContextPolicySaved", "Context policy saved to this model profile.");
    }

    private enum HomeDefaultProfileOutcome { Created, AlreadyConfigured, Unavailable }

    /// <summary>Creates the default model profile after first-time setup. A saved profile is
    /// retained untouched; a missing profile repository or store fault reports unavailable rather
    /// than claiming a profile exists.</summary>
    private async Task<HomeDefaultProfileOutcome> EnsureDefaultModelProfileAsync(
        HomeModelPickerCatalogueEntry model, CancellationToken cancellationToken)
    {
        if (_modelProfileRepository is null || _actor?.ProfileId is not { Length: > 0 } profileId
            || string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.ModelId))
            return HomeDefaultProfileOutcome.Unavailable;
        var modelKey = new ModelIdentity(model.ProviderId, model.ModelId).StableKey;
        var stableKey = HomeModelProfileRepository.ProfileKey(profileId, modelKey);
        try
        {
            if (await _modelProfileRepository.GetAsync(stableKey, cancellationToken) is not null)
                return HomeDefaultProfileOutcome.AlreadyConfigured;
            var displayName = string.IsNullOrWhiteSpace(model.DisplayName) ? model.ModelId : model.DisplayName;
            var saved = await _modelProfileRepository.SaveAsync(new(stableKey, profileId, modelKey,
                displayName, string.Empty, string.Empty, ShowInPicker: true, Revision: 1),
                expectedRevision: 0, cancellationToken);
            return saved is null ? HomeDefaultProfileOutcome.Unavailable : HomeDefaultProfileOutcome.Created;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return HomeDefaultProfileOutcome.Unavailable; }
    }

    private async Task<HomeCoreOperationResult<object>> SelectCompactRoleAsync(string? role, CancellationToken cancellationToken)
    {
        if (role is not (HomeModelPickerCuiSurface.MainRole or HomeModelPickerCuiSurface.VoiceRole or HomeModelPickerCuiSurface.VisionRole))
            return Failure<object>("RoleUnavailable", "Choose Inference, Vision or Voice.");
        // Expanded model settings (Atlas host-model-settings) owns the same role tabs as
        // the compact picker, so role selection is valid in both views. Unsaved route
        // changes still require an explicit save or discard before switching.
        if (!CanPublish())
            return Failure<object>("PickerUnavailable", "The model picker is no longer current.");
        if (_editor.Current.HasUnsavedChanges && (Surface.CompactRole != role || !Surface.CanEditCompactRoute))
            return Failure<object>("UnsavedChanges", "Save or discard the current route changes before switching roles.");

        var result = role == HomeModelPickerCuiSurface.VisionRole || Surface.CompactRole == role && Surface.CanEditCompactRoute
            ? new HomeCoreOperationResult<object>(true, "RoleSelected", "Picker role updated.")
            : Box(await _editor.RefreshAsync(Surface.Scope, role, cancellationToken: cancellationToken));
        if (result.Succeeded && CanPublish())
        {
            Surface.SetCompactRole(role);
            await RefreshContextPolicyAsync(cancellationToken);
        }
        return result;
    }

    private async Task<HomeCoreOperationResult<HomeModelCataloguePage>> LoadCatalogueAsync(CancellationToken cancellationToken)
    {
        var result = await _editor.GetCatalogueAsync(cancellationToken: cancellationToken);
        if (CanPublish()) Surface.ApplyCatalogue(result.Value, result.Message);
        if (CanPublish()) await LoadModelProfilesAsync(cancellationToken);
        return result;
    }

    /// <summary>Reads the authenticated profile's saved Model Hub profiles so the compact list
    /// honours each profile's Show in picker choice. A read fault keeps the retained visibility
    /// and says so, rather than silently showing a profile the user hid.</summary>
    private async Task LoadModelProfilesAsync(CancellationToken cancellationToken)
    {
        if (_modelProfileRepository is null || _actor?.ProfileId is not { Length: > 0 } profileId)
        {
            if (CanPublish()) Surface.ApplyModelProfiles(null);
            return;
        }
        try
        {
            var profiles = await _modelProfileRepository.ListAsync(profileId, cancellationToken);
            if (CanPublish()) Surface.ApplyModelProfiles(profiles);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (CanPublish())
                Surface.SetCompactStatus("Saved picker visibility is unavailable; showing the retained entries.");
        }
    }

    private HomeCoreOperationResult<HomeModelRouteContract> AddCatalogueCandidate(HomeModelPickerActionRequest action)
    {
        var entry = FindCatalogueEntry(action);
        if (entry is null)
            return Failure<HomeModelRouteContract>("CatalogueEntryNotLoaded", "Refresh the authorised catalogue and choose one of its current entries.");
        return _editor.AddCandidate(entry);
    }

    private async Task<HomeCoreOperationResult<object>> ChooseCompactModelAsync(HomeModelPickerActionRequest action, CancellationToken cancellationToken)
    {
        if (!CanPublish() || Surface.IsSettingsOpen || !Surface.CanEditCompactRoute ||
            !string.Equals(action.Category, Surface.CompactRole, StringComparison.Ordinal))
            return Failure<object>("RouteUnavailable", "Open the corresponding route before choosing a model.");

        var entry = FindCatalogueEntry(action);
        if (entry is null || !HomeModelPickerCuiSurface.MatchesCompactCapability(entry, Surface.CompactRole)
            || !Surface.IsPickerVisible(entry))
            return Failure<object>("CatalogueEntryUnavailable",
                "Choose a downloaded model or a saved picker-visible profile for this role.");
        // The compact picker chooses one exact model. Persist through the same
        // guarded route owner; advanced route editing retains its explicit Save.
        Surface.SetPreparationWaiting(true, "Saving model selection…");
        try
        {
            var confirm = _editor.Current.HasUnsavedChanges ? null : action.ConfirmPickerClick;
            var choice = _editor.PreferCandidate(entry, exactSelection: true);
            if (!choice.Succeeded) return Box(choice);
            if (_editor.Current.HasUnsavedChanges)
            {
                var saved = await SaveRouteAsync(cancellationToken, entry, confirm);
                if (!saved.Succeeded) return saved;
            }
            if (CanPublish()) Surface.ApplyState(_editor.Current);
        }
        finally { if (CanPublish()) Surface.SetPreparationWaiting(false); }
        // Preference and residency are distinct. Only the explicit Load
        // command may ask the runtime for resources. Selecting the next
        // model must not displace one serving another task.
        if (CanPublish()) await ObserveRuntimeAsync(cancellationToken);
        if (CanPublish()) await RefreshContextPolicyAsync(cancellationToken);
        if (CanPublish()) Surface.FinishCompactChoice();
        return new(true, "ModelSelected", "Model selected for new work.");
    }

    private HomeModelPickerCatalogueEntry? FindCatalogueEntry(HomeModelPickerActionRequest action) =>
        Surface.Catalogue.FirstOrDefault(item =>
            string.Equals(item.ProviderId, action.ProviderId, StringComparison.Ordinal) &&
            string.Equals(item.ModelId, action.ModelId, StringComparison.Ordinal) &&
            string.Equals(item.ArtifactRevision, action.ArtifactRevision, StringComparison.Ordinal));

    /// <summary>The canonical picker commit path: persists the chosen advertised reasoning-level default
    /// through the shared Home-owned source (guarded route CAS when wired; otherwise the retained memory
    /// API). Refusals surface as a typed non-success with no state mutation.</summary>
    private async Task<HomeCoreOperationResult<object>> CommitReasoningLevelAsync(
        HomeModelPickerActionRequest action, CancellationToken cancellationToken)
    {
        if (_source is null || _actor is null)
            return Failure<object>("SourceUnavailable", "No selected-reasoning source/actor is available to commit a level.");
        var state = _editor.Current;
        if (state.HasUnsavedChanges)
            return Failure<object>("UnsavedChanges", "Save or discard the current route changes before saving a reasoning level.");
        if (state.PendingAuditRequestId is not null)
            return Failure<object>("AuditPending", "Finish the original route audit before saving a reasoning level.");
        if (state.Snapshot is not { } routeSnapshot || !HomeModelPickerCuiSurface.IsMainCategory(routeSnapshot.Category))
            return Failure<object>("RouteUnavailable", "Open the Inference route before saving a reasoning level.");

        var providerId = Required(action.ProviderId, "provider ID");
        var modelId = Required(action.ModelId, "model ID");
        var surfaceScope = $"{Surface.Scope}:{Surface.ScopeId}";
        var stableKey = new ModelIdentity(providerId, modelId).StableKey;
        var result = await _source.CommitSelectionAsync(
            _actor, modelId, stableKey, surfaceScope, Required(action.ReasoningLevelId, "reasoning level ID"), cancellationToken);
        if (CanPublish())
        {
            // Reflect the retained review (or its clearance) on the surface, gated by currentness. A
            // success clears the pending line; a genuine approval-pending refusal surfaces it so the
            // authored picker shows "Change pending review in Home".
            Surface.PendingApprovalRequestId = result.Succeeded
                ? null
                : _source.GetPendingApprovalRequestId(_actor.ProfileId, stableKey, surfaceScope);
            // Surface the source-owned pending route-audit handle (SavedAuditPending / OutcomeUnconfirmed)
            // alongside the approval line so the host can finish/retry it through that SAME source owner.
            Surface.PendingAuditRequestId = _source.GetPendingAuditRequestId(_actor.ProfileId, stableKey, surfaceScope);
            if (result.Succeeded)
            {
                // The selection source writes through its own actor-scoped route owner. Reload this
                // editor's canonical baseline before any queued model or route draft can use it.
                _editor.RequireRouteRefresh();
                Surface.ApplyState(_editor.Current);
                var refreshed = await _editor.RefreshAsync(routeSnapshot.Scope, routeSnapshot.Category,
                    cancellationToken: cancellationToken);
                if (!refreshed.Succeeded)
                    return new(true, "ReasoningSavedRouteRefreshRequired",
                        "Reasoning level saved. Refresh the route to continue editing.", result.Value);
            }
        }
        return result.Succeeded
            ? new HomeCoreOperationResult<object>(true, "Succeeded", "Reasoning level saved.", result.Value)
            : new HomeCoreOperationResult<object>(false, result.Error?.Code.ToString() ?? "HomeOperationFailed",
                result.Error?.Message ?? "The reasoning-level commit failed.");
    }

    /// <summary>Resolves the effective visible route candidate's advertised reasoning choices and selected
    /// label from the shared source so the authored picker renders real, ordered LevelID choices. Advertised
    /// tiers are bound only to the Chat/Active personal route's effective model; other categories/models never
    /// show Chat tiers. A truthful unknown (no source, no resolved projection) leaves the surface's advertised
    /// scale empty.</summary>
    private async Task ApplyEffectiveReasoningAsync(CancellationToken cancellationToken)
    {
        if (_source is null || _actor is null) return;
        if (!HomeModelPickerCuiSurface.IsMainCategory(Surface.Category))
        {
            // Non-Chat/Active surfaces never carry Chat-tier choices or a pending Home review; clear
            // any stale effective state so Chat choices can never leak into another category/view.
            Surface.ApplyEffectiveReasoning([], null, null, null, null);
            Surface.PendingApprovalRequestId = null;
            Surface.PendingAuditRequestId = null;
            return;
        }
        var snapshot = await _source.ResolveAsync(Interlocked.Increment(ref _generation), cancellationToken);
        // Recheck currentness after the awaited projection: a retired panel or actor switch must not
        // publish a stale selected tier or stale pending review.
        if (!CanPublish()) return;
        Surface.ApplyCompactModel(snapshot);
        if (snapshot is null)
        {
            Surface.ApplyEffectiveReasoning([], null, null, null, null);
            Surface.PendingApprovalRequestId = null;
            Surface.PendingAuditRequestId = null;
            return;
        }
        var surfaceScope = $"{Surface.Scope}:{Surface.ScopeId}";
        var stableKey = new ModelIdentity(snapshot.ProviderId ?? "", snapshot.ModelId ?? "").StableKey;
        Surface.ApplyEffectiveReasoning(snapshot.AdvertisedReasoningIds,
            snapshot.ProviderId, snapshot.ModelId, null, snapshot.SelectedReasoningId);
        Surface.PendingApprovalRequestId = _source.GetPendingApprovalRequestId(_actor.ProfileId, stableKey, surfaceScope);
        Surface.PendingAuditRequestId = _source.GetPendingAuditRequestId(_actor.ProfileId, stableKey, surfaceScope);
    }

    /// <summary>Finishes a retained route audit. When the shared source is wired it is finished through
    /// that SAME owning provider/broker (never CAS), and the surface line is refreshed from the source;
    /// otherwise it falls back to the route editor's own audit finish.</summary>
    private async Task<HomeCoreOperationResult<object>> FinishAuditAsync(CancellationToken cancellationToken)
    {
        if (_source is not null && _actor is not null && !string.IsNullOrWhiteSpace(Surface.PendingAuditRequestId))
        {
            var result = await _source.FinishAuditAsync(Surface.PendingAuditRequestId, cancellationToken);
            if (CanPublish())
            {
                var scope = $"{Surface.Scope}:{Surface.ScopeId}";
                var stableKey = new ModelIdentity(Surface.EffectiveProviderId ?? "", Surface.EffectiveModelId ?? "").StableKey;
                Surface.PendingAuditRequestId = _source.GetPendingAuditRequestId(_actor.ProfileId, stableKey, scope);
            }
            return Box(result);
        }
        return Box(await _editor.FinishAuditAsync(cancellationToken));
    }

    /// <summary>Saves the current route edit. A protected Home route change requires the
    /// canonical Home approval: the first save creates the exact pending review, the surface
    /// presents that same request inline, and an approved decision resumes the SAME route edit
    /// rather than minting another review. A denied/cancelled review publishes the canonical
    /// refusal and leaves the draft for correction.</summary>
    private async Task<HomeCoreOperationResult<object>> SaveRouteAsync(CancellationToken cancellationToken,
        HomeModelPickerCatalogueEntry? choice = null, Func<string, CancellationToken, Task<bool>>? confirm = null)
    {
        // Selecting a model can request approval and retain the exact pending review without
        // presenting it. Resuming Save route presents that SAME request before submitting its
        // retained approval identity; never mint a second review or claim it before the decision.
        if (_presentApproval is { } pendingPresenter &&
            _editor.Current.PendingApprovalRequestId is { Length: > 0 } pendingRequestId)
        {
            await pendingPresenter(pendingRequestId, cancellationToken);
            if (!CanPublish()) return Failure<object>("PickerUnavailable", "Reopen the model menu to finish this change.");
        }
        var result = await _editor.SaveAsync(cancellationToken);
        for (var attempt = 0; attempt < 2 && !result.Succeeded && result.Code == "ApprovalRequired" &&
            _presentApproval is { } present && _editor.Current.PendingApprovalRequestId is { Length: > 0 } requestId; attempt++)
        {
            if (!CanPublish()) return Box(result);
            // Both sides must name the SAME live row and the SAME pending
            // request. Advanced edits and delegated requests retain review.
            if (attempt != 0 || choice is null || confirm is null ||
                result.Value?.PendingApprovalRequestId != requestId ||
                !ReferenceEquals(result.Value.PersonalChoice, choice) ||
                !await confirm(requestId, cancellationToken))
                await present(requestId, cancellationToken);
            if (!CanPublish()) return Box(result);
            // Resume the SAME reviewed edit with its retained approval identity. The provider
            // revalidates the current actor, route revision and exact approval state before CAS.
            result = await _editor.SaveAsync(cancellationToken);
        }
        return Box(result);
    }

    private HomeCoreOperationResult<HomeModelRouteContract> Move(HomeModelPickerActionRequest action, int direction)
    {
        var candidate = _editor.Current.Candidates.FirstOrDefault(item =>
            item.ProviderId == action.ProviderId && item.ModelId == action.ModelId && item.ArtifactRevision == action.ArtifactRevision);
        if (candidate is null) return Failure<HomeModelRouteContract>("CandidateNotFound", "That model is not in the selected route.");
        return _editor.MoveCandidate(candidate.ProviderId, candidate.ModelId, candidate.ArtifactRevision, candidate.Order + direction);
    }

    private static string Required(string? value, string label) => string.IsNullOrWhiteSpace(value)
        ? throw new ArgumentException($"A {label} is required.")
        : value;

    private static HomeCoreOperationResult<object> Box<T>(HomeCoreOperationResult<T> result) =>
        new(result.Succeeded, result.Code, result.Message, result.Value, result.Recoverable, result.Revision);

    private static HomeCoreOperationResult<T> Failure<T>(string code, string message) => new(false, code, message);
}
